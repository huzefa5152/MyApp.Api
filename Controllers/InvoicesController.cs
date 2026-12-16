using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Middleware;
using MyApp.Api.Services.Interfaces;
using MyApp.Api.Services.Tax;

namespace MyApp.Api.Controllers
{
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class InvoicesController : ControllerBase
    {
        private readonly IInvoiceService _service;
        private readonly ICompanyAccessGuard _access;
        private readonly IDivisionAccessGuard _divisionAccess;
        // Stock pricing for a bill line is READ from the stock service, so the
        // bill form, the dashboard and an adjustment share one valuation.
        private readonly IStockService _stock;
        private readonly AppDbContext _context;
        private readonly IItemTypeService _itemTypes;
        private readonly IPermissionService _permissions;
        private readonly IFbrService _fbr;
        private readonly int _defaultPageSize;

        public InvoicesController(IInvoiceService service, ICompanyAccessGuard access,
            IDivisionAccessGuard divisionAccess, IStockService stock,
            AppDbContext context, IConfiguration configuration,
            IItemTypeService itemTypes, IPermissionService permissions, IFbrService fbr)
        {
            _fbr = fbr;
            _itemTypes = itemTypes;
            _permissions = permissions;
            _service = service;
            _access = access;
            _divisionAccess = divisionAccess;
            _stock = stock;
            _context = context;
            _defaultPageSize = configuration.GetValue<int>("Pagination:DefaultPageSize", 10);
        }

        private int CurrentUserId =>
            int.TryParse(
                User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
                out var id) ? id : 0;

        /// <summary>
        /// A line that asks for a new catalog item (NewItemType) needs the
        /// catalog's own create right on top of the invoice right: making an
        /// item is a catalog write. Re-checked here because the form hiding
        /// the "add as new item" group is not the control.
        /// </summary>
        private async Task<bool> MayMakeItemsAsync(IEnumerable<INewItemTypeLine>? lines)
            => !NewItemTypes.Any(lines) || await _permissions.HasPermissionAsync(CurrentUserId, "itemtypes.manage.create");

        /// <summary>
        /// "Already filed by hand on FBR's portal" chosen on the create form: the
        /// same right as the reset valve that records it, and a portal number.
        /// </summary>
        private async Task<ObjectResult?> RefuseManualFilingAsync(ManualFbrFilingDto? filing)
        {
            if (filing == null) return null;
            if (!await _permissions.HasPermissionAsync(CurrentUserId, "invoices.fbr.reset"))
                return StatusCode(403, new { error = "Recording an invoice as filed on FBR's portal needs the FBR reset permission." });
            if (string.IsNullOrWhiteSpace(filing.PortalInvoiceNumber))
                return BadRequest(new { error = "Enter the invoice number used on FBR's portal." });
            return null;
        }

        /// <summary>Records the new invoice as filed by hand, inside the create transaction.</summary>
        private Task<FbrResetResult> RecordManualFilingAsync(int invoiceId, ManualFbrFilingDto filing) =>
            _fbr.ResetSubmissionAsync(invoiceId, "recordManual", null,
                string.IsNullOrWhiteSpace(filing.Reason) ? "Filed by hand on FBR's portal; recorded when the invoice was created." : filing.Reason.Trim(),
                User.Identity?.Name, filing.PortalInvoiceNumber, filing.KeepInStockHsCodes);

        private ObjectResult NoItemCreateRight() =>
            StatusCode(403, new { error = "Making a new item needs the Item Catalog \"Add\" permission. Pick an item from your catalog instead." });

        [HttpGet("count")]
        [HasAnyPermission("bills.list.view", "invoices.list.view")]
        public async Task<ActionResult<int>> GetTotalCount([FromQuery] int? companyId)
        {
            if (companyId.HasValue)
            {
                await _access.AssertAccessAsync(CurrentUserId, companyId.Value);
                var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId.Value);
                return Ok(await _service.GetCountByCompanyAsync(companyId.Value, divScope));
            }
            // Total across companies — only seed admin / users who can
            // access every company should see this; others get the sum
            // restricted to their accessible set.
            var allowed = await _access.GetAccessibleCompanyIdsAsync(CurrentUserId);
            var byCompany = 0;
            foreach (var cid in allowed)
            {
                var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, cid);
                byCompany += await _service.GetCountByCompanyAsync(cid, divScope);
            }
            return Ok(byCompany);
        }

        // Also the credit/debit note screen, which picks the bill to reverse.
        [HttpGet("company/{companyId}")]
        [HasAnyPermission("bills.list.view", "invoices.list.view", "invoices.note.create")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<InvoiceDto>>> GetByCompany(int companyId)
        {
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var invoices = await _service.GetByCompanyAsync(companyId, divScope);
            return Ok(invoices);
        }

        /// <summary>Sales-invoice count per client (clientId → count) — powers the
        /// clickable count on the Clients page.</summary>
        [HttpGet("company/{companyId}/counts-by-client")]
        [HasAnyPermission("bills.list.view", "invoices.list.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<Dictionary<int, int>>> GetCountsByClient(int companyId)
        {
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            return Ok(await _service.GetInvoiceCountsByClientAsync(companyId, divScope));
        }

        [HttpGet("company/{companyId}/paged")]
        [HasAnyPermission("bills.list.view", "invoices.list.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<PagedResult<InvoiceDto>>> GetPagedByCompany(
            int companyId,
            [FromQuery] int page = 1,
            [FromQuery] int? pageSize = null,
            [FromQuery] string? search = null,
            [FromQuery] int? clientId = null,
            [FromQuery] DateTime? dateFrom = null,
            [FromQuery] DateTime? dateTo = null,
            [FromQuery] string? type = null,
            [FromQuery] int? divisionId = null)
        {
            var size = PaginationHelper.Clamp(pageSize, _defaultPageSize);
            var clampedPage = PaginationHelper.ClampPage(page);
            // type=debitnotes → Debit Notes only; type=creditnotes → Credit
            // Notes only (each tab has its own numbering sequence). Anything
            // else → sale bills only.
            int? noteType = string.Equals(type, "debitnotes", StringComparison.OrdinalIgnoreCase) ? 9
                          : string.Equals(type, "creditnotes", StringComparison.OrdinalIgnoreCase) ? 10
                          : null;
            // Division RBAC: an explicit divisionId filter must be one the
            // caller can access; without a filter, restricted users get their
            // scope applied inside the query (company-level rows included).
            if (divisionId.HasValue)
                await _divisionAccess.AssertAccessAsync(CurrentUserId, companyId, divisionId.Value);
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var result = await _service.GetPagedByCompanyAsync(
                companyId, clampedPage, size, search, clientId, dateFrom, dateTo, noteType, divisionId, divScope);
            return Ok(result);
        }

        /// <summary>
        /// One client's bills, as the Record Receipt form needs them to settle
        /// money against: number, date and what is still owed. A picker, not a
        /// screen — gated on the receipt audience so a cashier without the
        /// Bills screen can still apply a payment. A client is REQUIRED, so this
        /// never lists the company's bills wholesale, and the company and
        /// division scope are the same as the Bills list.
        /// </summary>
        [HttpGet("company/{companyId}/for-receipt")]
        [HasAnyPermission("accounting.receipts.create", "accounting.receipts.view")]
        [AuthorizeCompany]
        public async Task<IActionResult> GetForReceipt(int companyId, [FromQuery] int clientId)
        {
            if (clientId <= 0) return BadRequest(new { error = "Select a client." });
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var result = await _service.GetPagedByCompanyAsync(
                companyId, 1, PaginationHelper.Clamp(100, _defaultPageSize), null, clientId, null, null, null, null, divScope);

            // The bill list leaves out the customer's opening balance (it is not a
            // bill), but money can be applied to it -- first, as the oldest debt.
            var opening = await _context.Invoices.AsNoTracking().OnlyOpening()
                .Where(i => i.CompanyId == companyId && i.ClientId == clientId
                         && i.DocumentType == null && !i.IsCancelled && !i.IsDemo)
                .Select(i => new { i.Id, i.InvoiceNumber, i.Date, i.GrandTotal, i.AmountPaid })
                .FirstOrDefaultAsync();
            var items = result.Items.Select(i => new
            {
                i.Id,
                i.InvoiceNumber,
                i.Date,
                i.GrandTotal,
                i.AmountPaid,
                i.BalanceDue,
                i.IsCancelled,
                IsOpening = false,
            }).ToList();
            if (opening != null)
                items.Insert(0, new
                {
                    opening.Id,
                    opening.InvoiceNumber,
                    opening.Date,
                    opening.GrandTotal,
                    opening.AmountPaid,
                    BalanceDue = opening.GrandTotal - opening.AmountPaid,
                    IsCancelled = false,
                    IsOpening = true,
                });
            return Ok(new { items });
        }

        [HttpGet("{id}")]
        [HasAnyPermission("bills.list.view", "invoices.list.view")]
        public async Task<ActionResult<InvoiceDto>> GetById(int id)
        {
            var invoice = await _service.GetByIdAsync(id);
            if (invoice == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, invoice.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, invoice.CompanyId, invoice.DivisionId);
            return Ok(invoice);
        }

        /// <summary>
        /// Flat search across a company's bill lines — answers "what rate did
        /// I bill for this item last time, and to whom?". Filter by an
        /// ItemType id (preferred — exact catalog match) OR by free-text
        /// search (matches description and ItemType.Name). Optional client/
        /// date filters narrow further. Result also carries avg/min/max unit
        /// price across the full filtered set.
        /// </summary>
        [HttpGet("company/{companyId}/item-rate-history")]
        [HasPermission("itemratehistory.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<ItemRateHistoryResultDto>> GetItemRateHistory(
            int companyId,
            [FromQuery] int page = 1,
            [FromQuery] int? pageSize = null,
            [FromQuery] int? itemTypeId = null,
            [FromQuery] string? search = null,
            [FromQuery] int? clientId = null,
            [FromQuery] DateTime? dateFrom = null,
            [FromQuery] DateTime? dateTo = null)
        {
            var size = PaginationHelper.Clamp(pageSize, _defaultPageSize);
            var clampedPage = PaginationHelper.ClampPage(page);
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var result = await _service.GetItemRateHistoryAsync(
                companyId, clampedPage, size, itemTypeId, search, clientId, dateFrom, dateTo, divScope);
            return Ok(result);
        }

        /// <summary>
        /// Per-item last billed rate for every line on a challan. Powers the
        /// "Generate Bill" shortcut's auto-fill behaviour. Gated by the same
        /// invoices.manage.create permission required to create a bill — if
        /// you can't make a bill, you don't need rate suggestions.
        /// </summary>
        [HttpGet("company/{companyId}/last-rates")]
        [HasPermission("bills.manage.create")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<LastRateDto>>> GetLastRatesForChallan(
            int companyId, [FromQuery] int challanId)
        {
            if (challanId <= 0)
                return BadRequest(new { error = "challanId is required." });
            var rows = await _service.GetLastRatesForChallanAsync(companyId, challanId);
            return Ok(rows);
        }

        /// <summary>
        /// A bill's lines with how much of each is still to be delivered, and
        /// the challans already raised from it. Powers the "Create Delivery
        /// Challan" dialog. Gated by the challan-create permission, since that
        /// is the artifact the dialog goes on to produce.
        /// </summary>
        [HttpGet("{id:int}/challan-plan")]
        [HasPermission("challans.manage.create")]
        public async Task<ActionResult<InvoiceChallanPlanDto>> GetChallanPlan(int id)
        {
            var plan = await _service.GetChallanPlanAsync(id);
            if (plan == null) return NotFound();
            var invoice = await _service.GetByIdAsync(id);
            if (invoice == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, invoice.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, invoice.CompanyId, invoice.DivisionId);
            return Ok(plan);
        }

        /// <summary>
        /// Raise a delivery challan against this bill. An empty line list
        /// delivers everything still outstanding; otherwise the given lines at
        /// the given quantities -- so one line can be delivered across several
        /// challans, and one challan can cover every line.
        /// </summary>
        [HttpPost("{id:int}/create-challan")]
        [HasPermission("challans.manage.create")]
        public async Task<ActionResult<DeliveryChallanDto>> CreateChallanFromInvoice(
            int id, [FromBody] CreateChallanFromInvoiceDto dto)
        {
            var invoice = await _service.GetByIdAsync(id);
            if (invoice == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, invoice.CompanyId);
            // The challan inherits the bill's division, so write access to that
            // division is the right gate for raising it.
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, invoice.CompanyId, invoice.DivisionId);
            try
            {
                return Ok(await _service.CreateChallanFromInvoiceAsync(id, dto));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (KeyNotFoundException) { return NotFound(); }
        }

        /// <summary>
        /// The items this company imported UNAMBIGUOUSLY at <paramref name="rate"/>
        /// — every record agrees, and no GD line under the item carries another HS
        /// code. The bill forms use it to widen the item picker under a
        /// non-standard scenario: under SN024 the picker keeps only items whose
        /// sale type IS the SRO 297 sale type, and the goods that came in at 25%
        /// carry none, so the scenario an operator must use offered nothing to bill.
        /// </summary>
        [HttpGet("company/{companyId}/imported-tax-rates/items")]
        [HasAnyPermission("bills.manage.create", "bills.manage.create.standalone", "bills.manage.update",
            "invoices.manage.update.itemtype", "invoices.manage.update.itemtype.qty")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<int>>> GetItemsImportedAt(int companyId, [FromQuery] decimal rate)
        {
            if (rate <= 0m) return Ok(new List<int>());
            var verdicts = await _stock.GetImportedTaxRatesAsync(companyId, null);
            return Ok(verdicts.Values
                .Where(v => v.IsUnambiguous && v.Rate == rate)
                .Select(v => v.ItemTypeId)
                .OrderBy(id => id)
                .ToList());
        }

        /// <summary>
        /// The percentage rates FBR publishes for a scenario's sale type on the
        /// invoice's date, so a reduced-rate invoice (SN005: solar panels at 10%,
        /// say) can carry the rate the goods are taxed at instead of the
        /// scenario's headline 5%. Read from FBR, never typed in a list here
        /// (CLAUDE.md §10: never guess a rate). Fixed amounts ("Rs.700/MT") are
        /// left out: an invoice's GST rate is a percentage. Empty when FBR
        /// cannot be asked; the form then lets the operator type the rate.
        /// </summary>
        [HttpGet("company/{companyId}/scenario-rates")]
        [HasAnyPermission("bills.manage.create", "bills.manage.create.standalone", "bills.manage.update")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<ScenarioRateDto>>> GetScenarioRates(
            int companyId, [FromQuery] string? scenario, [FromQuery] DateTime? date)
        {
            var sc = TaxScenarios.Find(scenario);
            if (sc == null) return Ok(new List<ScenarioRateDto>());
            var rates = await _fbr.GetRatesForSaleTypeAsync(companyId, sc.SaleType, date?.Date ?? PakistanClock.Today);
            return Ok(rates
                .Where(r => r.RATE_VALUE > 0m && (r.RATE_DESC ?? "").Trim().EndsWith('%'))
                .GroupBy(r => r.RATE_VALUE)
                .Select(g => new ScenarioRateDto { Value = g.Key, Description = g.First().RATE_DESC.Trim() })
                .OrderBy(r => r.Value)
                .ToList());
        }

        /// <summary>
        /// The SRO schedules and item serials FBR publishes for a scenario's
        /// sale type at the rate the invoice charges, so the operator picks the
        /// serial of THESE goods rather than keeping the scenario's default
        /// (solar panels at 10% went out under the 5% serial and were
        /// refused [0078]). Empty when FBR cannot be asked.
        /// </summary>
        [HttpGet("company/{companyId}/scenario-sro")]
        [HasAnyPermission("bills.manage.create", "bills.manage.create.standalone", "bills.manage.update")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<ScenarioSroDto>>> GetScenarioSro(
            int companyId, [FromQuery] string? scenario, [FromQuery] decimal rate, [FromQuery] DateTime? date)
        {
            var sc = TaxScenarios.Find(scenario);
            if (sc is not { RequiresSroReference: true }) return Ok(new List<ScenarioSroDto>());
            return Ok(await _fbr.GetSroOptionsAsync(companyId, sc.SaleType, rate, date?.Date ?? PakistanClock.Today));
        }

        /// <summary>
        /// What this company's own GD lines, opening stock and stock received
        /// say each item's sales tax rate is — measured against the rate the bill
        /// form is about to charge (<paramref name="billRate"/>), so the form can
        /// warn, offer the matching scenario, or ask for a reason BEFORE saving.
        /// The rule and its wording are <see cref="ImportedTaxRate"/>, the same one
        /// the create / edit guard enforces, so what warns here is what refuses on
        /// save.
        ///
        /// Company-scoped by construction: another company's GD is never
        /// evidence, and an item this company holds no record of comes back with
        /// no rate. Open to whoever can raise or edit a bill, including the
        /// Invoices tab's classification roles, because each of those screens
        /// sets the item a line carries.
        /// </summary>
        [HttpGet("company/{companyId}/imported-tax-rates")]
        [HasAnyPermission("bills.manage.create", "bills.manage.create.standalone", "bills.manage.update",
            "invoices.manage.update.itemtype", "invoices.manage.update.itemtype.qty")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<ImportedTaxRateDto>>> GetImportedTaxRates(
            int companyId, [FromQuery] string? itemTypeIds, [FromQuery] decimal? billRate)
        {
            var ids = (itemTypeIds ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out var v) ? v : 0)
                .Where(x => x > 0)
                .Distinct()
                .Take(200)
                .ToList();
            if (ids.Count == 0)
                return Ok(new List<ImportedTaxRateDto>());

            var verdicts = await _stock.GetImportedTaxRatesAsync(companyId, ids);
            var names = await _context.ItemTypes.AsNoTracking()
                .Where(it => ids.Contains(it.Id))
                .Select(it => new { it.Id, it.Name })
                .ToDictionaryAsync(x => x.Id, x => x.Name);

            return Ok(ids.Where(verdicts.ContainsKey).Select(id =>
            {
                var v = verdicts[id];
                var finding = billRate is { } rate
                    ? ImportedTaxRate.Check(v, names.GetValueOrDefault(id) ?? "", rate)
                    : null;
                return new ImportedTaxRateDto
                {
                    ItemTypeId = id,
                    Rate = v.Rate,
                    Rates = v.Rates.ToList(),
                    Mixed = v.Mixed,
                    Source = v.Source,
                    HsConflict = v.HsConflict,
                    Warning = finding == null ? null : new TaxRateWarningDto
                    {
                        ItemTypeId = id,
                        Enforce = finding.Enforce,
                        Message = finding.Message,
                    },
                };
            }).ToList());
        }

        /// <summary>
        /// What the chosen items' stock is worth, so the bill form can turn a
        /// line TOTAL into a quantity: the operator knows the amount they are
        /// billing, not the number of units it works out to.
        ///
        ///     UnitPrice = stock value excluding tax / stock quantity
        ///     Quantity  = line total / UnitPrice
        ///
        /// The unit price is the weighted-average cost from
        /// <see cref="MyApp.Api.Helpers.StockValuation"/> — the figure the stock
        /// dashboard shows. This endpoint only reads it; there is no second
        /// valuation anywhere.
        ///
        /// Gated by the same permission needed to create a bill, exactly as
        /// last-rates is: if you cannot make a bill, you do not need its
        /// pricing.
        /// </summary>
        [HttpGet("company/{companyId}/stock-pricing")]
        [HasPermission("bills.manage.create")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<StockLinePricingDto>>> GetStockPricing(
            int companyId, [FromQuery] string? itemTypeIds, [FromQuery] DateTime? date = null)
        {
            var ids = (itemTypeIds ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => int.TryParse(x, out var v) ? v : 0)
                .Where(x => x > 0)
                .Distinct()
                .Take(200)
                .ToList();
            // A company that keeps no stock prices nothing from stock: the
            // forms then fall back to quantity x rate typed by hand.
            if (ids.Count == 0 || !await _stock.IsTrackingEnabledAsync(companyId))
                return Ok(new List<StockLinePricingDto>());

            // Division-restricted users see their own divisions' movements only,
            // so they must be priced on the stock they can actually see.
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var positions = await _stock.GetValuationsAsync(companyId, ids, divScope);
            // FIFO by GD: the order a sale ON THE INVOICE'S DATE drains this
            // stock in -- a GD counts as claimed only from its claim month, so
            // pricing a back-dated invoice as of today put a GD claimed later
            // first (Prime demo: 50.6 units quoted, 47.6 left).
            var tiers = await _stock.GetFifoPriceTiersAsync(companyId, ids, date?.Date ?? PakistanClock.Today, divScope);

            var names = await _context.ItemTypes
                .Where(it => ids.Contains(it.Id))
                .Select(it => new { it.Id, it.Name, it.UOM })
                .ToDictionaryAsync(x => x.Id, x => x);

            var rows = new List<StockLinePricingDto>();
            foreach (var id in ids)
            {
                positions.TryGetValue(id, out var pos);
                var meta = names.GetValueOrDefault(id);
                var canPrice = pos.Quantity > 0m && pos.ValueExcludingTax > 0m;
                var itemTiers = tiers?.GetValueOrDefault(id)?.Where(t => t.Quantity > 0m).ToList();
                rows.Add(new StockLinePricingDto
                {
                    ItemTypeId = id,
                    ItemTypeName = meta?.Name ?? "",
                    Uom = meta?.UOM,
                    AvailableQuantity = pos.Quantity,
                    AvailableValueExcludingTax = pos.ValueExcludingTax,
                    UnitCost = !canPrice ? 0m
                        : itemTiers is { Count: > 0 } && itemTiers[0].UnitCost > 0m ? itemTiers[0].UnitCost
                        : Math.Round(pos.UnitCost, 4, MidpointRounding.AwayFromZero),
                    Tiers = canPrice && itemTiers is { Count: > 0 } ? itemTiers : null,
                    SalesTaxRate = pos.SalesTaxRate,
                    CanPrice = canPrice,
                    Note = canPrice ? null
                        : pos.Quantity <= 0m
                            ? "Nothing on hand, so a unit price cannot be worked out."
                            : "This stock carries no value yet, so a unit price cannot be worked out.",
                    Products = ProductsHeld(itemTiers),
                });
            }
            return Ok(rows);
        }

        private static List<string>? ProductsHeld(List<StockPriceTierDto>? tiers)
        {
            if (tiers is not { Count: > 1 }) return null;
            var groups = ProductNameMatch.Group(tiers.Select(t => t.Description).ToList());
            var names = groups.Select((g, i) => (g, i)).Where(x => x.g >= 0).GroupBy(x => x.g)
                .Select(g => tiers[g.First().i].Description!).ToList();
            return names.Count > 1 ? names : null;
        }

        /// <summary>
        /// Does an invoice line's description fit the item it is on, or does it
        /// read like another item's goods (2026-12-08)? AY invoice 75 described
        /// V-belts on a conveyor-belt item, and the stock sheet and the books
        /// then disagreed on two HS codes by equal and opposite amounts. An
        /// item's goods are its name and the product names on its lots and GD
        /// lines, among the company's items only. Read-only, same key as
        /// stock-pricing.
        /// </summary>
        [HttpGet("company/{companyId}/line-goods")]
        [HasPermission("bills.manage.create")]
        [AuthorizeCompany]
        public async Task<ActionResult<InvoiceLineGoodsDto>> GetLineGoods(
            int companyId, [FromQuery] int itemTypeId, [FromQuery] string? description)
        {
            var desc = (description ?? "").Trim();
            if (itemTypeId <= 0 || desc.Length == 0) return Ok(new InvoiceLineGoodsDto { FitsItem = true });
            if (desc.Length > 500) desc = desc[..500];

            var (byItem, items) = await ItemGoods.LoadAsync(_context, companyId, new[] { itemTypeId });
            var (fits, better, product) = ProductNameMatch.BestItem(desc, itemTypeId, byItem);
            var b = better is int id ? items.GetValueOrDefault(id) : null;
            return Ok(new InvoiceLineGoodsDto
            {
                FitsItem = fits || b == null,
                BetterItemTypeId = b?.Id,
                BetterItemTypeName = b?.Name,
                BetterHsCode = b?.HsCode,
                MatchedProduct = b == null ? null : product,
            });
        }

        /// <summary>
        /// Sale bills that need procurement — picker for the "Purchase
        /// Against Sale Bill" flow. Returns only bills that have at least
        /// one HSCode-empty line with remaining qty AND every line on the
        /// bill has an ItemTypeId set (so the procurement form can group
        /// cleanly).
        /// </summary>
        [HttpGet("company/{companyId}/awaiting-purchase")]
        [HasPermission("purchasebills.manage.create")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<AwaitingPurchaseInvoiceDto>>> GetAwaitingPurchase(int companyId)
        {
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            return Ok(await _service.GetAwaitingPurchaseAsync(companyId, divScope));
        }

        /// <summary>
        /// Per-line procurement template for one sale bill — HSCode-empty
        /// lines grouped by ItemType, with sold/procured/remaining qty.
        /// Drives the PurchaseBillForm in "Purchase Against Sale" mode.
        /// </summary>
        [HttpGet("{invoiceId}/purchase-template")]
        [HasPermission("purchasebills.manage.create")]
        public async Task<ActionResult<PurchaseTemplateDto>> GetPurchaseTemplate(int invoiceId)
        {
            var inv = await _service.GetByIdAsync(invoiceId);
            if (inv == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, inv.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, inv.CompanyId, inv.DivisionId);
            var dto = await _service.GetPurchaseTemplateAsync(invoiceId);
            if (dto == null) return NotFound();
            return Ok(dto);
        }

        /// <summary>
        /// Feeds the "Bill / Invoice No." control on BOTH create forms: the number
        /// an Auto bill would take, and — with <c>check</c> — whether a number the
        /// operator typed is free.
        ///
        /// Gated by EITHER create permission rather than a new key: a role granted
        /// only the standalone flow still has to number its bills, and a role with
        /// neither has nothing to number. Advisory only — it writes nothing and
        /// the create path resolves the number again when the bill is saved.
        /// </summary>
        [HttpGet("company/{companyId}/next-number")]
        [HasAnyPermission("bills.manage.create", "bills.manage.create.standalone")]
        [AuthorizeCompany]
        public async Task<ActionResult<NextInvoiceNumberDto>> GetNextNumber(
            int companyId, [FromQuery] int? divisionId, [FromQuery] int? check)
        {
            // Numbering is per division, so this answers about ONE sequence —
            // and a division-restricted user may only ask about theirs.
            if (divisionId.HasValue)
                await _divisionAccess.AssertAccessAsync(CurrentUserId, companyId, divisionId.Value);
            try
            {
                return Ok(await _service.GetNextInvoiceNumberAsync(companyId, divisionId, check));
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
            }
        }

        [HttpPost]
        [HasPermission("bills.manage.create")]
        public async Task<ActionResult<InvoiceDto>> Create([FromBody] CreateInvoiceDto dto)
        {
            await _access.AssertAccessAsync(CurrentUserId, dto.CompanyId);
            // Division-restricted users must tag the bill with one of their
            // divisions (write-assert also rejects null — policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, dto.CompanyId, dto.DivisionId);
            try
            {
                if (dto.ChallanIds == null || !dto.ChallanIds.Any())
                    return BadRequest(new { error = "At least one challan must be selected." });
                if (dto.Items == null || !dto.Items.Any())
                    return BadRequest(new { error = "At least one item with unit price is required." });
                if (dto.Items.Any(i => i.UnitPrice <= 0))
                    return BadRequest(new { error = "All items must have a positive unit price." });
                if (dto.GSTRate < 0 || dto.GSTRate > 100)
                    return BadRequest(new { error = "GST rate must be between 0 and 100." });
                if (!await MayMakeItemsAsync(dto.Items)) return NoItemCreateRight();
                if (await RefuseManualFilingAsync(dto.ManualFbrFiling) is { } refused) return refused;

                // New catalog items, the invoice and a hand filing land together
                // or not at all: the service joins this transaction.
                await using var tx = NewItemTypes.Any(dto.Items) || dto.ManualFbrFiling != null
                    ? await _context.Database.BeginTransactionAsync() : null;
                if (NewItemTypes.Any(dto.Items)) await NewItemTypes.ResolveAsync(_context, _itemTypes, dto.CompanyId, dto.Items);
                var created = await _service.CreateAsync(dto);
                if (dto.ManualFbrFiling != null)
                {
                    var filed = await RecordManualFilingAsync(created.Id, dto.ManualFbrFiling);
                    if (!filed.Success) return BadRequest(new { error = filed.Message });   // tx rolls back
                    created = await _service.GetByIdAsync(created.Id) ?? created;
                }
                if (tx != null) await tx.CommitAsync();
                return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Create a bill WITHOUT a linked delivery challan — for FBR-only
        /// flows (service invoices, retail walk-ins, ad-hoc billing) where
        /// no challan was issued. Bill numbering shares the regular
        /// sequence; the bill flows through the same Bills page, FBR
        /// Validate / Submit, and Item Rate History as challan-linked
        /// bills.
        ///
        /// RBAC: gated by the dedicated <c>invoices.manage.create.standalone</c>
        /// permission so a role can be granted ONLY this without also
        /// gaining the regular create-from-challan flow, or vice-versa.
        /// </summary>
        [HttpPost("standalone")]
        [HasPermission("bills.manage.create.standalone")]
        public async Task<ActionResult<InvoiceDto>> CreateStandalone([FromBody] CreateStandaloneInvoiceDto dto)
        {
            await _access.AssertAccessAsync(CurrentUserId, dto.CompanyId);
            // Division-restricted users must tag the bill with one of their
            // divisions (write-assert also rejects null — policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, dto.CompanyId, dto.DivisionId);
            try
            {
                if (dto.Items == null || !dto.Items.Any())
                    return BadRequest(new { error = "At least one item is required." });
                if (dto.Items.Any(i => i.UnitPrice <= 0))
                    return BadRequest(new { error = "All items must have a positive unit price." });
                if (dto.Items.Any(i => i.Quantity <= 0))
                    return BadRequest(new { error = "Quantity must be greater than zero." });
                if (dto.GSTRate < 0 || dto.GSTRate > 100)
                    return BadRequest(new { error = "GST rate must be between 0 and 100." });
                if (!await MayMakeItemsAsync(dto.Items)) return NoItemCreateRight();
                if (await RefuseManualFilingAsync(dto.ManualFbrFiling) is { } refused) return refused;

                await using var tx = NewItemTypes.Any(dto.Items) || dto.ManualFbrFiling != null
                    ? await _context.Database.BeginTransactionAsync() : null;
                if (NewItemTypes.Any(dto.Items)) await NewItemTypes.ResolveAsync(_context, _itemTypes, dto.CompanyId, dto.Items);
                var created = await _service.CreateStandaloneAsync(dto);
                if (dto.ManualFbrFiling != null)
                {
                    var filed = await RecordManualFilingAsync(created.Id, dto.ManualFbrFiling);
                    if (!filed.Success) return BadRequest(new { error = filed.Message });   // tx rolls back
                    created = await _service.GetByIdAsync(created.Id) ?? created;
                }
                if (tx != null) await tx.CommitAsync();
                return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpPut("{id}")]
        [HasPermission("bills.manage.update")]
        public async Task<ActionResult<InvoiceDto>> Update(int id, [FromBody] UpdateInvoiceDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                if (dto.Items == null || !dto.Items.Any())
                    return BadRequest(new { error = "At least one item is required." });
                if (dto.Items.Any(i => i.UnitPrice < 0))
                    return BadRequest(new { error = "Unit price cannot be negative." });
                if (dto.Items.Any(i => i.Quantity <= 0))
                    return BadRequest(new { error = "Quantity must be greater than zero." });
                if (dto.GSTRate < 0 || dto.GSTRate > 100)
                    return BadRequest(new { error = "GST rate must be between 0 and 100." });
                if (!await MayMakeItemsAsync(dto.Items)) return NoItemCreateRight();

                // The company is the STORED one asserted above, never the body's.
                await using var tx = NewItemTypes.Any(dto.Items) ? await _context.Database.BeginTransactionAsync() : null;
                if (tx != null) await NewItemTypes.ResolveAsync(_context, _itemTypes, existing.CompanyId, dto.Items);
                var updated = await _service.UpdateAsync(id, dto);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                if (tx != null) await tx.CommitAsync();
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Narrow edit path — re-classify each line by picking a different
        /// ItemType. Service re-derives HS Code / UOM / Sale Type from the
        /// catalog; every other field on the bill is left alone.
        ///
        /// RBAC: requires `invoices.manage.update.itemtype`. Users with the
        /// broader `invoices.manage.update` permission can use this endpoint
        /// too (a superset has access to the narrow flow), but operationally
        /// they'd just hit PUT /{id} for a full edit.
        /// </summary>
        [HttpPatch("{id}/itemtypes")]
        [HasPermission("invoices.manage.update.itemtype")]
        public async Task<ActionResult<InvoiceDto>> UpdateItemTypes(
            int id, [FromBody] UpdateInvoiceItemTypesDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                // allowQuantityEdit=false — qty fields in payload are ignored
                var updated = await _service.UpdateItemTypesAsync(id, dto, allowQuantityEdit: false, actorUserName: User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Slightly broader narrow edit — Item Type AND Quantity per line.
        /// Everything else on the bill (price / desc / GST / dates / payment
        /// terms / doc type / SRO) stays read-only. Decimal validation
        /// applies: fractional qty rejected for integer-only UOMs.
        ///
        /// RBAC: requires `invoices.manage.update.itemtype.qty`. Strict
        /// superset of `invoices.manage.update.itemtype` — the startup
        /// migration in Program.cs auto-grants it to anyone holding the
        /// broader `invoices.manage.update`.
        /// </summary>
        [HttpPatch("{id}/itemtypes-and-qty")]
        [HasPermission("invoices.manage.update.itemtype.qty")]
        public async Task<ActionResult<InvoiceDto>> UpdateItemTypesAndQty(
            int id, [FromBody] UpdateInvoiceItemTypesDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var updated = await _service.UpdateItemTypesAsync(id, dto, allowQuantityEdit: true, actorUserName: User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Set the per-document print grouping (Bill and/or Tax Invoice). Display-
        /// only: never edits items, totals, stock, or the FBR payload, so it is
        /// allowed for FBR-off companies and on submitted bills. This is how the
        /// Invoices tab lets an FBR-off operator switch grouping WITHOUT the
        /// item/qty edit path (which stays blocked for FBR-off to protect stock).
        /// </summary>
        [HttpPatch("{id}/print-grouping")]
        [HasPermission("invoices.print.view")]
        public async Task<ActionResult<InvoiceDto>> SetPrintGrouping(
            int id, [FromBody] SetPrintGroupingDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            var updated = await _service.SetPrintGroupingAsync(id, dto.PrintGroupBillByItemType, dto.PrintGroupTaxInvoiceByItemType);
            if (updated == null) return NotFound(new { error = "Bill not found." });
            return Ok(updated);
        }

        /// <summary>
        /// Change only the line descriptions of an invoice filed with FBR (its
        /// Edit is closed). FBR is sent a blank description, so nothing filed
        /// changes. Same key as Edit: it is part of making invoices.
        /// </summary>
        [HttpPatch("{id}/descriptions")]
        [HasPermission("bills.manage.update")]
        public async Task<ActionResult<InvoiceDto>> UpdateLineDescriptions(
            int id, [FromBody] UpdateLineDescriptionsDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Invoice not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var updated = await _service.UpdateLineDescriptionsAsync(id, dto?.Lines ?? new(), User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Invoice not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Set the buyer's PO number and date on a bill with no challan, filed
        /// with FBR or not (FBR is not sent the PO). Same key as Edit.
        /// </summary>
        [HttpPatch("{id}/po")]
        [HasPermission("bills.manage.update")]
        public async Task<ActionResult<InvoiceDto>> UpdatePo(int id, [FromBody] UpdateInvoicePoDto dto)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Invoice not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var updated = await _service.UpdatePoAsync(id, dto?.PoNumber, dto?.PoDate, User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Invoice not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpDelete("{id}")]
        [HasPermission("bills.manage.delete")]
        public async Task<IActionResult> Delete(int id)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var deleted = await _service.DeleteAsync(id);
                if (!deleted) return NotFound(new { error = "Bill not found." });
                return Ok(new { message = "Bill deleted and challans reverted." });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Void (cancel) a bill that has NOT been submitted to FBR. Unlike
        /// Delete (which only works on the trailing bill and removes the row),
        /// Cancel works on ANY non-submitted bill: it keeps the bill number so
        /// the sequence stays gap-free, flags the bill cancelled, and releases
        /// its linked delivery challans back to a billable state so they can be
        /// re-billed.
        ///
        /// Gated by its own `bills.manage.void` permission (distinct from
        /// `bills.manage.delete`) so a role can be allowed to void bills
        /// without also being trusted to hard-delete the trailing bill.
        /// </summary>
        [HttpPost("{id}/cancel")]
        [HasPermission("bills.manage.void")]
        public async Task<ActionResult<InvoiceDto>> Cancel(int id, [FromBody] CancelBillRequest? body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var updated = await _service.CancelAsync(id, body?.Reason, User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        public class CancelBillRequest
        {
            /// <summary>Optional free-text reason for the void (audit trail).</summary>
            public string? Reason { get; set; }
        }

        /// <summary>
        /// Record that this filed invoice was cancelled on the FBR portal.
        ///
        /// FBR lets a submitted invoice be withdrawn there within 72 hours. The
        /// withdrawal happens on THEIR portal; this records it and does what it
        /// implies here — the bill stops counting as a sale, its delivery
        /// challans return to the billable pool, and its stock comes back unless
        /// a credit note already returned it. The bill itself stays visible with
        /// its number and IRN, carrying the marker. No note document is created.
        ///
        /// Gated by `bills.manage.void`: it is the same class of act as voiding
        /// — undoing a document — and anyone trusted with one is trusted with
        /// the other.
        /// </summary>
        [HttpPost("{id}/fbr-cancelled")]
        [HasPermission("bills.manage.void")]
        public async Task<ActionResult<InvoiceDto>> MarkFbrCancelled(
            int id, [FromBody] CancelBillRequest? body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            try
            {
                var updated = await _service.MarkFbrCancelledAsync(id, body?.Reason, User.Identity?.Name);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Reverse an FBR-SUBMITTED invoice by auto-generating the correct
        /// adjustment note (Credit Note for a return/reversal — the default —
        /// or Debit Note for an upward correction). The note is created
        /// UNSUBMITTED and appears in the Bills list so the operator can
        /// Validate it, then Submit it to FBR just like an ordinary invoice.
        ///
        /// Gated by `invoices.note.create` (distinct from create/void) so the
        /// right to reverse a submitted document can be granted independently.
        /// </summary>
        [HttpPost("{id}/reverse")]
        [HasPermission("invoices.note.create")]
        public async Task<ActionResult<InvoiceDto>> Reverse(int id, [FromBody] CreateReversalNoteDto? body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            // The note inherits the original invoice's division, so read
            // access to that division is the right gate for the reversal.
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var note = await _service.CreateReversalNoteAsync(
                    id, body?.Reason, body?.Remarks, body?.DocumentType, User.Identity?.Name);
                if (note == null) return NotFound(new { error = "Bill not found." });
                return Ok(note);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Manually create a Credit / Debit Note referencing an FBR-submitted
        /// invoice, with optional PARTIAL line selection (subset of lines /
        /// reduced quantities). Powers the dedicated Credit/Debit Note screen.
        /// The note is created UNSUBMITTED, then validated + submitted like an
        /// ordinary bill. Gated by `invoices.note.create`.
        /// </summary>
        [HttpPost("notes")]
        [HasPermission("invoices.note.create")]
        public async Task<ActionResult<InvoiceDto>> CreateNote([FromBody] CreateNoteDto body)
        {
            if (body == null || body.OriginalInvoiceId <= 0)
                return BadRequest(new { error = "An original invoice must be selected." });
            var existing = await _service.GetByIdAsync(body.OriginalInvoiceId);
            if (existing == null) return NotFound(new { error = "Original invoice not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            // The note inherits the original invoice's division, so read
            // access to that division is the right gate for creating it.
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var note = await _service.CreateNoteAsync(body, User.Identity?.Name);
                if (note == null) return NotFound(new { error = "Original invoice not found." });
                return Ok(note);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Correction: bill quantity under-reported on a corrected original as a
        /// new UNCLASSIFIED delta bill (+ optional cloned challan). Eligible when
        /// the original is FBR-submitted (FBR on) or fully paid (FBR off). The
        /// delta bill then flows through the normal bill → (classify) → FBR
        /// pipeline. Gated by invoices.note.create.
        /// </summary>
        [HttpPost("{id}/supplement")]
        [HasPermission("invoices.note.create")]
        public async Task<ActionResult<InvoiceDto>> Supplement(int id, [FromBody] CreateSupplementaryInvoiceDto body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            // The delta bill inherits the original's division, so read access to
            // that division is the right gate for creating the correction.
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var bill = await _service.CreateSupplementaryInvoiceAsync(id, body, User.Identity?.Name);
                if (bill == null) return NotFound(new { error = "Bill not found." });
                return Ok(bill);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Flip the FBR-exclusion flag on a bill. Excluded bills are skipped
        /// by Validate All / Submit All; per-bill validate/submit still work.
        /// Returns the updated DTO so the UI can re-render without a refetch.
        ///
        /// Gated by the dedicated invoices.fbr.exclude permission rather
        /// than the broader invoices.manage.update so a role can be granted
        /// the toggle without also gaining edit rights on prices / items /
        /// dates of the bill itself.
        /// </summary>
        [HttpPut("{id}/fbr-excluded")]
        [HasPermission("invoices.fbr.exclude")]
        public async Task<ActionResult<InvoiceDto>> SetFbrExcluded(int id, [FromBody] SetFbrExcludedRequest body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            try
            {
                var updated = await _service.SetFbrExcludedAsync(id, body.Excluded);
                if (updated == null) return NotFound(new { error = "Bill not found." });
                return Ok(updated);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        public class SetFbrExcludedRequest
        {
            public bool Excluded { get; set; }
        }

        /// <summary>Set/clear the invoice's payment due date (drives the
        /// Overdue/Coming-due status). Gated by the receipts permission — the
        /// due date is an AR concern, set by whoever manages collections.</summary>
        [HttpPut("{id}/due-date")]
        [HasPermission("accounting.receipts.create")]
        public async Task<ActionResult<InvoiceDto>> SetDueDate(int id, [FromBody] SetDueDateRequest body)
        {
            var existing = await _service.GetByIdAsync(id);
            if (existing == null) return NotFound(new { error = "Bill not found." });
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            var updated = await _service.SetDueDateAsync(id, body.DueDate);
            if (updated == null) return NotFound(new { error = "Bill not found." });
            return Ok(updated);
        }

        public class SetDueDateRequest
        {
            public DateTime? DueDate { get; set; }
        }

        [HttpGet("{id}/print/bill")]
        [HasPermission("bills.print.view")]
        public async Task<ActionResult<PrintBillDto>> GetPrintBill(int id)
        {
            var existing = await _context.Invoices.AsNoTracking()
                .Where(i => i.Id == id)
                .Select(i => new { i.CompanyId, i.DivisionId })
                .FirstOrDefaultAsync();
            if (existing == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            var dto = await _service.GetPrintBillAsync(id);
            if (dto == null) return NotFound();
            return Ok(dto);
        }

        [HttpGet("{id}/print/tax-invoice")]
        [HasPermission("invoices.print.view")]
        public async Task<ActionResult<PrintTaxInvoiceDto>> GetPrintTaxInvoice(int id)
        {
            var existing = await _context.Invoices.AsNoTracking()
                .Where(i => i.Id == id)
                .Select(i => new { i.CompanyId, i.DivisionId })
                .FirstOrDefaultAsync();
            if (existing == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, existing.CompanyId);
            await _divisionAccess.AssertAccessAsync(CurrentUserId, existing.CompanyId, existing.DivisionId);
            var dto = await _service.GetPrintTaxInvoiceAsync(id);
            if (dto == null) return NotFound();
            return Ok(dto);
        }
    }
}
