using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Middleware;
using MyApp.Api.Models;
using MyApp.Api.Services.Implementations;
using MyApp.Api.Services.Interfaces;

namespace MyApp.Api.Controllers
{
    /// <summary>
    /// Inventory dashboard, movement audit feed, opening-balance setup, and
    /// manual adjustments. All endpoints scoped per company.
    /// </summary>
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class StockController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IStockService _stock;
        private readonly IInventoryReadService _inventory;
        private readonly IAuditLogService _audit;
        private readonly ICompanyAccessGuard _access;
        private readonly IDivisionAccessGuard _divisionAccess;
        private readonly IPermissionService _permission;
        private readonly IStockCostAuditService _costAudit;
        private readonly IPostingService _posting;
        private readonly MyApp.Api.Services.Implementations.StockRecordService _records;
        private readonly StockRestatementService _restatements;
        private readonly ILogger<StockController> _logger;
        private readonly int _defaultPageSize;

        public StockController(AppDbContext context, IStockService stock, IInventoryReadService inventory,
            IAuditLogService audit, ICompanyAccessGuard access,
            IDivisionAccessGuard divisionAccess, IPermissionService permission,
            IStockCostAuditService costAudit, IPostingService posting,
            MyApp.Api.Services.Implementations.StockRecordService records,
            StockRestatementService restatements,
            ILogger<StockController> logger, IConfiguration configuration)
        {
            _restatements = restatements;
            _records = records;
            _context = context;
            _stock = stock;
            _inventory = inventory;
            _audit = audit;
            _access = access;
            _divisionAccess = divisionAccess;
            _permission = permission;
            _costAudit = costAudit;
            _posting = posting;
            _logger = logger;
            _defaultPageSize = configuration.GetValue<int>("Pagination:DefaultPageSize", 10);
        }

        private int CurrentUserId =>
            int.TryParse(
                User.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? User.FindFirstValue(ClaimTypes.NameIdentifier),
                out var id) ? id : 0;

        /// <summary>
        /// On-hand grid for the dashboard. Returns one row per ItemType the
        /// company has any data for (movements OR opening balance), sorted
        /// by item name.
        /// </summary>
        // Also the Adjust and Opening dialogs on the stock screen, which list
        // the items and their on-hand to adjust from.
        [HttpGet("company/{companyId}/onhand")]
        [HasAnyPermission("stock.dashboard.view", "stock.adjust.create", "stock.opening.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<StockOnHandRowDto>>> GetOnHand(int companyId)
        {
            var (rows, _) = await BuildOnHandAsync(companyId, withMovements: false);
            await AttachGdNumbersAsync(companyId, rows);
            return Ok(rows);
        }

        /// <summary>Fills each row's GD numbers from the same source rows the
        /// GD drill-down shows, ordered by declaration date.</summary>
        private async Task<List<StockGdDetailDto>> AttachGdNumbersAsync(
            int companyId, List<StockOnHandRowDto> rows)
        {
            var details = await BuildGdDetailsAsync(companyId, rows.Select(r => r.ItemTypeId).ToList());
            var byItem = details.GroupBy(d => d.ItemTypeId).ToDictionary(g => g.Key, g => g
                .OrderBy(d => d.GdDate ?? DateTime.MaxValue).ThenBy(d => d.GdNumber)
                .Select(d => d.GdNumber).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            foreach (var r in rows)
                r.GdNumbers = byItem.TryGetValue(r.ItemTypeId, out var gds) ? gds : new();
            return details;
        }

        /// <summary>GD source rows behind an item's company-level opening position.
        /// Cost-only backfills carry no added quantity; later sales are never
        /// allocated to a GD without a recorded lot issue.</summary>
        [HttpGet("company/{companyId}/gd-details")]
        [HasPermission("stock.dashboard.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<StockGdDetailDto>>> GetGdDetails(
            int companyId, [FromQuery] int? itemTypeId = null)
        {
            if (itemTypeId is <= 0) return BadRequest(new { error = "Choose a valid item." });
            var rows = await BuildGdDetailsAsync(companyId,
                itemTypeId.HasValue ? new List<int> { itemTypeId.Value } : null);
            // Landed cost is gated like every other actual-cost figure.
            if (!await _permission.HasPermissionAsync(CurrentUserId, "stock.actualcost.view"))
                foreach (var r in rows) r.ActualCostExcludingTax = null;
            return Ok(rows);
        }

        /// <summary>
        /// Each invoice line's amount beside the stock value it took out
        /// (2026-11-15). A consultant's stock sheet takes the INVOICE AMOUNT off
        /// the stock; the books take the FIFO cost of the quantity that left.
        /// The two agree while an amount buys about a whole number of units and
        /// part company when a small amount is billed against one costly unit
        /// (Rs 30,000 of a machine held as 1 Pcs worth 250,000 took the whole
        /// machine). This lists the lines where they differ, largest first, so a
        /// gap against the sheet is traced to its invoices in one read.
        /// Read-only; FIFO by GD only, because only there is a sale costed line
        /// by line. Totals cover every line in the period, not just those listed.
        /// </summary>
        [HttpGet("company/{companyId}/bill-cost-check")]
        [HasPermission("stock.dashboard.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockBillCostCheckDto>> GetBillCostCheck(
            int companyId, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null,
            [FromQuery] decimal minGap = 100m)
        {
            var today = PakistanClock.Today;
            var start = (from ?? new DateTime(today.Year, today.Month, 1)).Date;
            var end = (to ?? today).Date;
            if (end < start) return BadRequest(new { message = "The period ends before it starts." });
            if (!await StockCostingMethod.IsGdFifoAsync(_context, companyId))
                return BadRequest(new { message = "This check needs FIFO-by-GD costing: under the weighted average a sale is not costed line by line." });
            if (minGap < 0m) minGap = 0m;

            var result = new StockBillCostCheckDto { From = start, To = end, MinGap = minGap };
            var ids = await _context.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && m.SourceType == StockMovementSourceType.Invoice
                         && m.Direction == StockMovementDirection.Out
                         && m.MovementDate >= start && m.MovementDate < end.AddDays(1))
                .Select(m => m.ItemTypeId).Distinct().ToListAsync();
            var walk = await FifoResultsBeforeAsync(companyId, ids, end.AddDays(1));
            if (walk == null) return Ok(result);

            // What each invoice took out, per item: quantity and FIFO cost.
            var taken = walk.Value.Movements.Values
                .Where(m => m.SourceType == StockMovementSourceType.Invoice && m.SourceId.HasValue
                         && m.Direction == StockMovementDirection.Out && m.MovementDate >= start)
                .GroupBy(m => (InvoiceId: m.SourceId!.Value, m.ItemTypeId))
                .ToDictionary(g => g.Key, g => (
                    Quantity: g.Sum(m => m.Quantity),
                    Cost: g.Sum(m => walk.Value.Results[m.ItemTypeId].Takes.TryGetValue(m.Id, out var t) ? t.Sum(x => x.Value) : 0m)));
            if (taken.Count == 0) return Ok(result);

            var invoiceIds = taken.Keys.Select(k => k.InvoiceId).Distinct().ToList();
            var lines = await _context.InvoiceItems.AsNoTracking()
                .Where(i => invoiceIds.Contains(i.InvoiceId) && i.ItemTypeId != null && !i.KeepInStock)
                .Select(i => new
                {
                    i.InvoiceId,
                    ItemTypeId = i.ItemTypeId!.Value,
                    i.Quantity,
                    i.StockQuantity,
                    i.LineTotal,
                    i.UOM,
                    i.HSCode,
                    i.Invoice.InvoiceNumber,
                    i.Invoice.Date,
                    i.Invoice.DocumentType,
                    Name = i.ItemType!.Name,
                })
                .ToListAsync();

            var rows = new List<StockBillCostCheckRowDto>();
            foreach (var g in lines.GroupBy(l => (l.InvoiceId, l.ItemTypeId)))
            {
                if (!taken.TryGetValue(g.Key, out var t)) continue;
                var first = g.First();
                var billed = g.Sum(l => l.LineTotal);
                var billedQty = g.Sum(l => l.Quantity);
                var gap = Math.Round(t.Cost - billed, 2, MidpointRounding.AwayFromZero);
                result.BilledExcludingTax += billed;
                result.StockCostOut += t.Cost;
                if (Math.Abs(gap) < minGap) continue;
                var ownQuantity = g.Any(l => l.StockQuantity.HasValue);
                rows.Add(new StockBillCostCheckRowDto
                {
                    InvoiceId = first.InvoiceId,
                    InvoiceNumber = first.InvoiceNumber,
                    Date = first.Date,
                    IsDebitNote = first.DocumentType == 9,
                    ItemTypeId = first.ItemTypeId,
                    ItemName = first.Name,
                    HsCode = first.HSCode,
                    Uom = first.UOM,
                    BilledQuantity = billedQty,
                    StockQuantity = t.Quantity,
                    BilledAmount = billed,
                    StockCost = Math.Round(t.Cost, 2, MidpointRounding.AwayFromZero),
                    Gap = gap,
                    Note = ownQuantity
                        ? "The invoice shows whole units; stock gave up what the amount buys. The cost differs because the GD costs have changed since the invoice was priced."
                        : billedQty <= 1m && t.Cost > billed * 1.5m
                            ? "A whole unit left stock for an amount that buys only part of one. Open the invoice and enter the amount again, so stock gives up only what was billed."
                            : gap > 0m
                                ? "Sold below the cost the stock carries, or the quantity was typed by hand."
                                : "Sold above the cost the stock carries, or the quantity was typed by hand.",
                });
            }
            result.Gap = Math.Round(result.StockCostOut - result.BilledExcludingTax, 2, MidpointRounding.AwayFromZero);
            result.StockCostOut = Math.Round(result.StockCostOut, 2, MidpointRounding.AwayFromZero);
            result.InvoiceCount = invoiceIds.Count;
            result.LinesOverGap = rows.Count;
            result.Rows = rows.OrderByDescending(r => Math.Abs(r.Gap)).ThenBy(r => r.InvoiceNumber).Take(200).ToList();
            result.Truncated = rows.Count > result.Rows.Count;
            return Ok(result);
        }

        /// <summary>
        /// Month watch (2026-12-11): what in a month will make the books differ
        /// from the consultant's stock sheet, found as it happens. Each list is a
        /// cause of a real mismatch (AY, Oct 2026): entries dated in a matched
        /// month but typed after the match, hand adjustments, invoice lines whose
        /// goods read like another item, invoice lines whose stock cost is far
        /// from their amount, and items below zero. Read-only; the sheet itself is
        /// compared on Reconcile to stock sheet. MCP `check_month_watch`.
        /// </summary>
        [HttpGet("company/{companyId}/month-watch")]
        [HasPermission("stock.dashboard.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockMonthWatchDto>> GetMonthWatch(int companyId, [FromQuery] string? month = null)
        {
            var today = PakistanClock.Today;
            DateTime start;
            if (string.IsNullOrWhiteSpace(month)) start = new DateTime(today.Year, today.Month, 1);
            else if (!DateTime.TryParseExact(month, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                         System.Globalization.DateTimeStyles.None, out start))
                return BadRequest(new { message = "Month must be yyyy-MM." });
            var end = start.AddMonths(1).AddDays(-1);
            var result = new StockMonthWatchDto { MonthStart = start, MonthEnd = end };
            var names = await _context.ItemTypes.AsNoTracking()
                .Where(i => _context.StockMovements.Any(m => m.CompanyId == companyId && m.ItemTypeId == i.Id)
                         || _context.OpeningStockBalances.Any(o => o.CompanyId == companyId && o.ItemTypeId == i.Id))
                .Select(i => new { i.Id, i.Name, i.HSCode }).ToListAsync();
            var own = await CompanyItemNames.ForCompanyAsync(_context, companyId, names.Select(n => n.Id));
            string Name(int id) => names.FirstOrDefault(n => n.Id == id) is { } n ? CompanyItemNames.Pick(own, id, n.Name) : $"item #{id}";

            // 1. The latest stock-sheet match on or before the month's end, and
            //    what was typed after it but dated on or before it.
            var match = await _context.StockRestatementLines.AsNoTracking()
                .Where(l => l.CompanyId == companyId && l.SourceFile != null && l.StockMovement.MovementDate <= end)
                .Select(l => new { l.StockMovementId, l.StockMovement.MovementDate, l.StockMovement.CreatedAt, l.SourceFile })
                .OrderByDescending(x => x.MovementDate).ThenByDescending(x => x.StockMovementId).FirstOrDefaultAsync();
            var restatementIds = _context.StockRestatementLines.Where(l => l.CompanyId == companyId).Select(l => l.StockMovementId);
            if (match != null)
            {
                result.LastMatch = new StockMonthWatchMatchDto { Date = match.MovementDate, EnteredAt = match.CreatedAt, SourceFile = match.SourceFile };
                var lastOnDate = await _context.StockMovements.AsNoTracking()
                    .Where(m => m.CompanyId == companyId && m.MovementDate == match.MovementDate && restatementIds.Contains(m.Id))
                    .MaxAsync(m => m.Id);
                var late = await _context.StockMovements.AsNoTracking()
                    .Where(m => m.CompanyId == companyId && m.Id > lastOnDate && m.MovementDate <= match.MovementDate
                             && !restatementIds.Contains(m.Id)
                             && (m.Quantity != 0m || (m.ValueAdjustmentExcludingTax ?? 0m) != 0m))
                    .OrderBy(m => m.MovementDate).ThenBy(m => m.Id).Take(500).ToListAsync();
                result.EnteredAfterMatch = await EntriesAsync(companyId, late, Name);
            }

            // 2. Hand adjustments dated in the month.
            var hand = await _context.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && m.MovementDate >= start && m.MovementDate <= end
                         && (m.SourceType == StockMovementSourceType.Adjustment
                             || (m.SourceType == StockMovementSourceType.Revaluation && !restatementIds.Contains(m.Id))))
                .OrderBy(m => m.MovementDate).ThenBy(m => m.Id).Take(500).ToListAsync();
            result.HandAdjustments = await EntriesAsync(companyId, hand, Name);

            // 3. Invoice lines whose description reads like another of the
            //    company's items (ProductNameMatch, the rule the invoice form warns with).
            var lines = await _context.InvoiceItems.AsNoTracking()
                .Where(i => i.Invoice.CompanyId == companyId && i.ItemTypeId != null
                         && i.Invoice.Date >= start && i.Invoice.Date <= end
                         && !i.Invoice.IsCancelled && !i.Invoice.IsDemo && i.Invoice.FbrCancelledAt == null
                         && i.Description != null && i.Description != "")
                .Where(i => !(i.Invoice.ExternalRef ?? "").StartsWith(ClientOpeningBalance.Prefix))
                .Select(i => new { i.InvoiceId, i.Invoice.InvoiceNumber, i.Invoice.Date, i.Description, i.LineTotal, ItemTypeId = i.ItemTypeId!.Value })
                .ToListAsync();
            if (lines.Count > 0)
            {
                var (byItem, items) = await ItemGoods.LoadAsync(_context, companyId, lines.Select(l => l.ItemTypeId));
                foreach (var l in lines.OrderBy(l => l.Date).ThenBy(l => l.InvoiceNumber))
                {
                    var (fits, better, _) = ProductNameMatch.BestItem(l.Description, l.ItemTypeId, byItem);
                    if (fits || better is not int b || !items.TryGetValue(b, out var bi)) continue;
                    result.WrongItemLines.Add(new StockMonthWatchLineDto
                    {
                        InvoiceId = l.InvoiceId,
                        InvoiceNumber = l.InvoiceNumber,
                        Date = l.Date,
                        Description = l.Description!,
                        Amount = l.LineTotal,
                        ItemTypeId = l.ItemTypeId,
                        ItemTypeName = Name(l.ItemTypeId),
                        BetterItemTypeId = b,
                        BetterItemTypeName = bi.Name,
                        BetterHsCode = bi.HsCode,
                    });
                }
            }

            // 4. Invoice lines whose stock cost is far from what they billed.
            if (await StockCostingMethod.IsGdFifoAsync(_context, companyId))
            {
                var cost = await GetBillCostCheck(companyId, start, end < today ? end : today, 100m);
                if ((cost.Result as OkObjectResult)?.Value is StockBillCostCheckDto c) result.CostGapLines = c.Rows;
                else if (cost.Value is StockBillCostCheckDto v) result.CostGapLines = v.Rows;
            }
            else result.Notes.Add("Invoice stock cost is not checked: the company values stock at the weighted average.");

            // 5. Items below zero now: sold before their GD came in.
            var held = names.Select(n => n.Id).ToList();
            var values = await _stock.GetValuationsAsync(companyId, held);
            result.BelowZero = values
                .Where(kv => kv.Value.Quantity < -0.0001m || kv.Value.ValueExcludingTax < -0.005m)
                .Select(kv => new StockMonthWatchItemDto
                {
                    ItemTypeId = kv.Key,
                    ItemTypeName = Name(kv.Key),
                    HsCode = names.FirstOrDefault(n => n.Id == kv.Key)?.HSCode,
                    Quantity = kv.Value.Quantity,
                    ValueExcludingTax = kv.Value.ValueExcludingTax,
                })
                .OrderBy(i => i.ValueExcludingTax).ToList();

            result.Notes.Add("A GD revised from a sheet changes lines already on the books and is not listed here; compare the month on Reconcile to stock sheet after any revision.");
            result.IssueCount = result.EnteredAfterMatch.Count + result.HandAdjustments.Count + result.WrongItemLines.Count
                              + result.CostGapLines.Count + result.BelowZero.Count;
            return Ok(result);
        }

        /// <summary>Movements as month-watch rows: kind, the invoice or GD
        /// number they belong to, and the value an adjustment moved.</summary>
        private async Task<List<StockMonthWatchEntryDto>> EntriesAsync(
            int companyId, List<StockMovement> moves, Func<int, string> name)
        {
            if (moves.Count == 0) return new();
            var invoiceIds = moves.Where(m => m.SourceType == StockMovementSourceType.Invoice && m.SourceId.HasValue)
                .Select(m => m.SourceId!.Value).Distinct().ToList();
            var invoices = await _context.Invoices.AsNoTracking().Where(i => i.CompanyId == companyId && invoiceIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.InvoiceNumber);
            var moveIds = moves.Select(m => m.Id).ToList();
            var gds = await _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.StockMovementId != null && moveIds.Contains(l.StockMovementId.Value))
                .Select(l => new { Id = l.StockMovementId!.Value, l.ImportConsignment.GdNumber })
                .ToDictionaryAsync(x => x.Id, x => x.GdNumber);
            return moves.Select(m => new StockMonthWatchEntryDto
            {
                MovementId = m.Id,
                MovementDate = m.MovementDate,
                EnteredAt = m.CreatedAt,
                Kind = m.SourceType switch
                {
                    StockMovementSourceType.Invoice => m.Direction == StockMovementDirection.Out ? "Invoice" : "Credit note",
                    StockMovementSourceType.ImportConsignment => "GD arrival",
                    StockMovementSourceType.Adjustment => "Stock adjustment",
                    StockMovementSourceType.Revaluation => "Value correction",
                    StockMovementSourceType.PurchaseBill => "Purchase bill",
                    StockMovementSourceType.GoodsReceipt => "Goods receipt",
                    _ => m.SourceType.ToString(),
                },
                Reference = m.SourceType == StockMovementSourceType.Invoice && m.SourceId is int iid && invoices.TryGetValue(iid, out var no)
                    ? $"Invoice {no}" : gds.TryGetValue(m.Id, out var gd) ? gd : null,
                ItemTypeId = m.ItemTypeId,
                ItemTypeName = name(m.ItemTypeId),
                Quantity = m.Direction == StockMovementDirection.Out ? -m.Quantity : m.Quantity,
                ValueChangeExcludingTax = m.LockedValueExcludingTax is decimal lv
                    ? (m.Direction == StockMovementDirection.Out ? -lv : lv)
                    : m.ValueAdjustmentExcludingTax ?? 0m,
                Notes = m.Notes,
            }).ToList();
        }

        /// <summary>Record the period actually filed for a GD. It is distinct
        /// from the declaration date and may remain unknown.</summary>
        [HttpPut("company/{companyId}/gd-claim-month")]
        [HasPermission("stock.opening.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> SetGdClaimMonth(int companyId, [FromBody] SetGdClaimMonthDto dto)
        {
            // A claim month changes company-level stock costing (FIFO order), so
            // a division-restricted user may not write it (policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, companyId, null);
            try { await _records.SetGdClaimMonthAsync(companyId, dto.GdNumber, dto.ClaimMonth, User.Identity?.Name); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
            return NoContent();
        }

        /// <summary>Record the claimed month of ONE GD line — an opening-sheet
        /// line or a GD-import line. A GD's items are often claimed in
        /// different returns, so this is the figure the sheet itself carries;
        /// it wins over the GD-level month.</summary>
        [HttpPut("company/{companyId}/line-claim-month")]
        [HasPermission("stock.opening.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> SetLineClaimMonth(int companyId, [FromBody] SetLineClaimMonthDto dto)
        {
            // A claim month changes company-level stock costing (FIFO order), so
            // a division-restricted user may not write it (policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, companyId, null);
            try { await _records.SetLineClaimMonthAsync(companyId, dto.LotId, dto.ConsignmentLineId, dto.ClaimMonth, User.Identity?.Name); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
            catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
            return NoContent();
        }

        /// <summary>
        /// The FIFO-by-GD walk for each item -- its pools and what every
        /// movement took from them -- or null when the company values stock at
        /// the weighted average. Same inputs, division scope and walk as the
        /// on-hand grid, so a GD's consumed figure cannot disagree with it.
        /// </summary>
        private async Task<Dictionary<int, GdFifoValuation.Result>?> FifoResultsAsync(
            int companyId, List<int> itemTypeIds)
            => (await FifoResultsBeforeAsync(companyId, itemTypeIds, null))?.Results;

        /// <summary>
        /// The same walk over only the movements dated before
        /// <paramref name="before"/> (all of them when null) -- the position on
        /// that morning. Returns the movements walked, by id, so a caller can
        /// date each take.
        /// </summary>
        private async Task<(Dictionary<int, GdFifoValuation.Result> Results, Dictionary<int, StockMovement> Movements)?>
            FifoResultsBeforeAsync(int companyId, List<int> itemTypeIds, DateTime? before)
        {
            if (itemTypeIds.Count == 0 || !await StockCostingMethod.IsGdFifoAsync(_context, companyId))
                return null;
            var costing = await StockCosting.LoadAsync(_context, companyId, itemTypeIds);
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var openings = await _context.OpeningStockBalances.AsNoTracking()
                .Where(o => o.CompanyId == companyId && itemTypeIds.Contains(o.ItemTypeId))
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new
                {
                    ItemTypeId = g.Key,
                    Qty = g.Sum(o => o.Quantity),
                    Value = g.Sum(o => o.ValueExcludingTax),
                    ActualCost = g.Sum(o => o.ActualCostExcludingTax),
                    Rate = g.Max(o => o.SalesTaxRate),
                })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x);
            var q = _context.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && itemTypeIds.Contains(m.ItemTypeId));
            if (divScope != null)
                q = q.Where(m => m.DivisionId == null || divScope.Contains(m.DivisionId.Value));
            if (before.HasValue)
                q = q.Where(m => m.MovementDate < before.Value);
            var all = await q.ToListAsync();
            var byItem = all.GroupBy(m => m.ItemTypeId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var result = new Dictionary<int, GdFifoValuation.Result>();
            foreach (var id in itemTypeIds)
            {
                var open = openings.GetValueOrDefault(id);
                result[id] = costing.Detailed(id, open?.Qty ?? 0m, open?.Value ?? 0m,
                    open?.ActualCost ?? 0m, open?.Rate ?? 0m,
                    byItem.GetValueOrDefault(id) ?? new List<StockMovement>());
            }
            return (result, all.ToDictionary(m => m.Id));
        }

        /// <summary>What a pool is called on screen and in the sheet.</summary>
        private static string PoolLabel(GdFifoValuation.Pool? p, string key) => key switch
        {
            GdFifoValuation.ShortfallKey => "Not covered by a GD",
            GdFifoValuation.UntracedKey => "Opening — not traced to a GD",
            _ when p?.GdNumber is { Length: > 0 } gd => $"GD {gd}",
            _ => "Other stock in",
        };

        /// <summary>
        /// FIFO by GD: one export row per GD (lots of one GD summed), plus the
        /// opening stock no GD explains, other stock in, and any sale not yet
        /// covered by stock -- each with what came in, what sales took, and
        /// what is left, in the order a sale drains them.
        /// </summary>
        private static List<StockExportGdLineDto> FifoBreakdown(
            GdFifoValuation.Result res, List<StockGdDetailDto> details)
        {
            string? Claim(string gd)
            {
                var months = details.Where(d => string.Equals(d.GdNumber, gd, StringComparison.OrdinalIgnoreCase)
                        && d.Quantity.HasValue)
                    .Select(d => d.ClaimMonth).Distinct().OrderBy(m => m ?? DateTime.MaxValue).ToList();
                if (months.Count == 0 || months.All(m => m == null)) return null;
                return string.Join(" / ", months.Select(m => m?.ToString("MMM yyyy",
                    System.Globalization.CultureInfo.InvariantCulture) ?? "-"));
            }
            StockExportGdLineDto Line(string gd, IEnumerable<GdFifoValuation.Pool> pools, string? description)
            {
                var list = pools.ToList();
                var inValue = list.Sum(p => p.InValue);
                return new StockExportGdLineDto
                {
                    GdNumber = gd,
                    GdDate = list.Where(p => p.GdNumber != null).Min(p => p.OrderDate),
                    ClaimText = list.Any(p => p.GdNumber != null) ? Claim(gd) : null,
                    Description = description ?? string.Join(" / ", list.Select(p => p.Description)
                        .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)),
                    Quantity = list.Sum(p => p.InQuantity),
                    ValueExcludingTax = Money(inValue),
                    SalesTaxRate = inValue > 0m ? Math.Round(list.Sum(p => p.InValue * p.Rate) / inValue, 4)
                        : list.FirstOrDefault()?.Rate,
                    ConsumedQuantity = list.Sum(p => p.ConsumedQuantity),
                    ConsumedValueExcludingTax = Money(list.Sum(p => p.ConsumedValue)),
                    BalanceQuantity = list.Sum(p => p.Quantity),
                    BalanceValueExcludingTax = Money(list.Sum(p => p.Value)),
                };
            }

            var lines = new List<StockExportGdLineDto>();
            // Pools a restatement replaced describe stock no longer held; the
            // restated lines (and anything since) are the item's GDs now. A
            // pool the restatement KEPT part of (stock dated before it but
            // entered after it) is still held, so it still shows.
            foreach (var g in res.Pools.Where(p => p.GdNumber != null && p.InQuantity > 0m && (p.RestatedAwayQuantity == 0m || p.Quantity > 0m))
                         .GroupBy(p => p.GdNumber!, StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Min(p => p.OrderDate) ?? DateTime.MaxValue).ThenBy(g => g.Key))
                lines.Add(Line(g.Key, g, null));
            var untraced = res.Pools.Where(p => p.Kind == GdFifoValuation.PoolKind.OpeningUntraced && (p.RestatedAwayQuantity == 0m || p.Quantity > 0m)).ToList();
            if (untraced.Count > 0) lines.Add(Line("-", untraced, "Opening — not traced to a GD"));
            var inward = res.Pools.Where(p => p.Kind == GdFifoValuation.PoolKind.Inward && p.InQuantity > 0m && (p.RestatedAwayQuantity == 0m || p.Quantity > 0m)).ToList();
            if (inward.Count > 0) lines.Add(Line("-", inward, "Other stock in (purchase / receipt / adjustment)"));
            if (res.ShortfallQuantity > 0m)
                lines.Add(new StockExportGdLineDto
                {
                    GdNumber = "-",
                    Description = "Sold beyond stock — not covered by a GD yet",
                    ConsumedQuantity = res.ShortfallQuantity,
                    ConsumedValueExcludingTax = res.ShortfallValue,
                    BalanceQuantity = -res.ShortfallQuantity,
                    BalanceValueExcludingTax = -res.ShortfallValue,
                });
            return lines;
        }

        /// <summary>A movement's FIFO slices, labelled for the screen.</summary>
        private static List<StockMovementAllocationDto> AllocationsFor(
            GdFifoValuation.Result result, int movementId, DateTime movementDate)
        {
            if (!result.Takes.TryGetValue(movementId, out var takes)) return new();
            var pools = result.Pools.ToDictionary(p => p.Key);
            var month = new DateTime(movementDate.Year, movementDate.Month, 1);
            return takes.Select(t =>
            {
                pools.TryGetValue(t.PoolKey, out var p);
                return new StockMovementAllocationDto
                {
                    GdNumber = p?.GdNumber,
                    Label = PoolLabel(p, t.PoolKey),
                    GdDate = p?.OrderDate,
                    Claimed = p != null && GdFifoValuation.ClaimedFor(p, month),
                    Quantity = t.Quantity,
                    ValueExcludingTax = t.Value,
                };
            }).ToList();
        }

        private async Task<List<StockGdDetailDto>> BuildGdDetailsAsync(int companyId, List<int>? itemTypeIds)
        {
            if (itemTypeIds is { Count: 0 }) return new();
            var lotsQuery = _context.OpeningStockLots.AsNoTracking()
                .Where(l => l.OpeningStockBalance.CompanyId == companyId
                    && l.LotRef != null && l.LotRef != "");
            var linesQuery = _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ImportConsignment.CompanyId == companyId
                    && l.ItemTypeId != null
                    && (l.Disposition == GdCostingDisposition.CostOnly
                        || l.Disposition == GdCostingDisposition.StockPosted));
            if (itemTypeIds != null)
            {
                lotsQuery = lotsQuery.Where(l => itemTypeIds.Contains(l.OpeningStockBalance.ItemTypeId));
                linesQuery = linesQuery.Where(l => itemTypeIds.Contains(l.ItemTypeId!.Value));
            }

            var lots = await lotsQuery.Select(l => new
            {
                ItemTypeId = l.OpeningStockBalance.ItemTypeId,
                l.Id,
                l.ClaimMonth,
                l.SourceRow,
                l.ItemNameOnSheet,
                l.HsCode,
                l.LotRef,
                l.LotDate,
                l.BalanceQuantity,
                l.BalanceValueExcludingTax,
                l.BalanceSalesTaxRate,
            }).ToListAsync();
            var lines = await linesQuery.Select(l => new
            {
                ItemTypeId = l.ItemTypeId!.Value,
                l.Id,
                l.ClaimMonth,
                l.SourceRow,
                l.DescriptionOnSheet,
                l.HsCode,
                l.Quantity,
                l.SellingValueExcludingTax,
                l.SalesTaxRate,
                l.Disposition,
                l.ImportConsignment.Mode,
                l.ImportConsignment.GdNumber,
                l.ImportConsignment.GdDate,
            }).ToListAsync();
            var restateItemQ = _context.StockRestatementLines.AsNoTracking().Where(l => l.CompanyId == companyId);
            if (itemTypeIds != null) restateItemQ = restateItemQ.Where(l => itemTypeIds.Contains(l.ItemTypeId));
            var restateItemIds = await restateItemQ.Select(l => l.ItemTypeId).Distinct().ToListAsync();
            var ids = lots.Select(l => l.ItemTypeId).Concat(lines.Select(l => l.ItemTypeId))
                .Concat(restateItemIds).Distinct().ToList();
            if (ids.Count == 0) return new();
            var names = await _context.ItemTypes.AsNoTracking()
                .Where(i => ids.Contains(i.Id) && !i.IsDeleted)
                .Select(i => new { i.Id, i.Name })
                .ToDictionaryAsync(i => i.Id, i => i.Name);
            foreach (var (id, own) in await CompanyItemNames.ForCompanyAsync(_context, companyId, ids))
                if (names.ContainsKey(id)) names[id] = own;
            var claimRows = await _context.GdClaimPeriods.AsNoTracking()
                .Where(x => x.CompanyId == companyId)
                .Select(x => new { x.GdNumber, x.ClaimMonth }).ToListAsync();
            var claims = claimRows.ToDictionary(x => x.GdNumber.Trim(), x => x.ClaimMonth,
                StringComparer.OrdinalIgnoreCase);
            DateTime? ClaimFor(string gd) => claims.TryGetValue(gd, out var month) ? month : null;

            var result = new List<StockGdDetailDto>();
            foreach (var l in lots)
            {
                if (!names.TryGetValue(l.ItemTypeId, out var name)) continue;
                var gd = l.LotRef!.Trim();
                result.Add(new StockGdDetailDto
                {
                    ItemTypeId = l.ItemTypeId,
                    ItemTypeName = name,
                    HsCode = l.HsCode,
                    Source = "Opening sheet",
                    GdNumber = gd,
                    GdDate = l.LotDate,
                    LotId = l.Id,
                    // The line's own month first; the GD-level month covers a
                    // line imported before lines carried one.
                    ClaimMonth = l.ClaimMonth ?? ClaimFor(gd),
                    SourceRow = l.SourceRow,
                    Description = l.ItemNameOnSheet,
                    Quantity = l.BalanceQuantity,
                    ValueExcludingTax = l.BalanceValueExcludingTax,
                    SalesTaxRate = l.BalanceSalesTaxRate,
                });
            }
            foreach (var l in lines)
            {
                if (!names.TryGetValue(l.ItemTypeId, out var name)) continue;
                var arrival = l.Mode == GdCostingImportModeNames.NewArrivals;
                var gd = l.GdNumber.Trim();
                result.Add(new StockGdDetailDto
                {
                    ItemTypeId = l.ItemTypeId,
                    ItemTypeName = name,
                    HsCode = l.HsCode,
                    Source = arrival ? "GD new arrival" : "Cost-only backfill",
                    GdNumber = gd,
                    GdDate = l.GdDate,
                    ConsignmentLineId = l.Id,
                    ClaimMonth = l.ClaimMonth ?? ClaimFor(gd),
                    SourceRow = l.SourceRow,
                    Description = l.DescriptionOnSheet,
                    Quantity = arrival ? l.Quantity : null,
                    ValueExcludingTax = arrival ? l.SellingValueExcludingTax : null,
                    SalesTaxRate = l.SalesTaxRate,
                });
            }
            // A stock-sheet restatement (CLAUDE.md 5b-17) is now what explains
            // the item's position: its latest restatement's lines replace the
            // older source rows, which describe stock that was restated away.
            var restateQ = _context.StockRestatementLines.AsNoTracking().Where(l => l.CompanyId == companyId);
            if (itemTypeIds != null) restateQ = restateQ.Where(l => itemTypeIds.Contains(l.ItemTypeId));
            var restated = (await restateQ.ToListAsync())
                .GroupBy(l => l.ItemTypeId)
                .ToDictionary(g => g.Key, g => g.Where(l => l.StockMovementId == g.Max(x => x.StockMovementId)).ToList());
            if (restated.Count > 0)
            {
                var missing = restated.Keys.Where(k => !names.ContainsKey(k)).ToList();
                if (missing.Count > 0)
                    foreach (var extra in await _context.ItemTypes.AsNoTracking()
                                 .Where(i => missing.Contains(i.Id) && !i.IsDeleted)
                                 .Select(i => new { i.Id, i.Name }).ToListAsync())
                        names[extra.Id] = extra.Name;
                result.RemoveAll(r => restated.ContainsKey(r.ItemTypeId));
                foreach (var (itemId, rlines) in restated)
                {
                    if (!names.TryGetValue(itemId, out var name)) continue;
                    foreach (var l in rlines)
                        result.Add(new StockGdDetailDto
                        {
                            ItemTypeId = itemId,
                            ItemTypeName = name,
                            Source = "Stock sheet restatement",
                            GdNumber = l.GdNumber,
                            GdDate = l.GdDate,
                            ClaimMonth = l.ClaimMonth,
                            RestatementLineId = l.Id,
                            SourceRow = l.SourceRow,
                            Description = l.Description,
                            Quantity = l.Quantity,
                            ValueExcludingTax = l.ValueExcludingTax,
                            SalesTaxRate = l.SalesTaxRate,
                        });
                }
            }

            // FIFO by GD: each stock line says what sales took from it and what
            // it still holds. A cost-only backfill line added no stock, so it
            // has no pool and stays as it was.
            var fifo = await FifoResultsAsync(companyId, ids);
            if (fifo != null)
            {
                foreach (var r in result)
                {
                    if (!fifo.TryGetValue(r.ItemTypeId, out var res)) continue;
                    var key = r.RestatementLineId is int rid ? $"restate-{rid}"
                        : r.LotId is int lid ? $"lot-{lid}"
                        : r.ConsignmentLineId is int cid && r.Quantity.HasValue ? $"arrival-{cid}" : null;
                    var pool = key == null ? null : res.Pools.FirstOrDefault(p => p.Key == key);
                    if (pool == null) continue;
                    // What the line handed straight to sales made before it
                    // arrived (owed or oversold): that went to sales too, so it
                    // is consumed -- the panel showed 0 against a GD that paid
                    // 29,000 of an earlier sale (Prime demo, Nov 2026).
                    var handed = pool.MovementId is int mid && res.Takes.TryGetValue(mid, out var own)
                        ? own.Where(t => t.PoolKey == GdFifoValuation.ShortfallKey).ToList()
                        : new List<GdFifoValuation.Take>();
                    r.ConsumedQuantity = pool.ConsumedQuantity + handed.Sum(t => t.Quantity);
                    r.ConsumedValueExcludingTax = Money(pool.ConsumedValue + handed.Sum(t => t.Value));
                    r.RemainingQuantity = pool.Quantity;
                    r.RemainingValueExcludingTax = Money(pool.Value);
                    // What the line's goods cost, sold and still held: a GD costing
                    // imported after the goods came in reaches the pool later, so
                    // InActualValue alone can read zero on a costed line.
                    r.ActualCostExcludingTax = Money(pool.ConsumedActualValue + pool.ActualValue + handed.Sum(t => t.ActualValue));
                }
            }

            return result.OrderBy(r => r.ItemTypeName).ThenBy(r => r.GdDate)
                .ThenBy(r => r.GdNumber).ThenBy(r => r.SourceRow).ToList();
        }

        /// <summary>
        /// The dashboard's on-hand grid, and optionally the movement history
        /// behind every row.
        ///
        /// One method for both because the two answers come out of the SAME
        /// walk: a movement's cost is the weighted average standing when it
        /// happened, so the per-movement money only exists as a by-product of
        /// computing the item's position. Working them out twice would be two
        /// chances to disagree, and the export would then contradict the screen
        /// it was taken from.
        /// </summary>
        private async Task<(List<StockOnHandRowDto> Rows,
                            Dictionary<int, List<StockMovementRowDto>> Movements)>
            BuildOnHandAsync(int companyId, bool withMovements)
        {
            // Division RBAC: restricted users see company-level movements plus
            // their divisions' (policy D1); other divisions' traffic is
            // excluded from every aggregate below. Openings stay unfiltered —
            // they're company-level by design.
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            IQueryable<StockMovement> ScopedMovements() =>
                divScope == null
                    ? _context.StockMovements.Where(m => m.CompanyId == companyId)
                    : _context.StockMovements.Where(m => m.CompanyId == companyId
                        && (m.DivisionId == null || divScope.Contains(m.DivisionId.Value)));

            var empty = new Dictionary<int, List<StockMovementRowDto>>();

            // Items that have ever moved or have an opening balance.
            var movItemIds = await ScopedMovements()
                .Select(m => m.ItemTypeId)
                .Distinct()
                .ToListAsync();
            var openItemIds = await _context.OpeningStockBalances
                .Where(o => o.CompanyId == companyId)
                .Select(o => o.ItemTypeId)
                .Distinct()
                .ToListAsync();
            var ids = movItemIds.Union(openItemIds).Distinct().ToList();
            if (ids.Count == 0) return (new List<StockOnHandRowDto>(), empty);

            // Exclude soft-deleted item types: a deleted catalog row keeps its
            // StockMovements (delete doesn't block on movements — see
            // ItemTypeService.DeleteAsync), so without this filter a deleted
            // item still surfaced on the on-hand grid. Missing ids fall through
            // to `it == null → continue` below and drop out of the dashboard.
            var itemTypes = await _context.ItemTypes
                .Where(it => ids.Contains(it.Id) && !it.IsDeleted)
                .ToDictionaryAsync(it => it.Id);
            // The company's own names win over the shared catalog's.
            var ownNames = await CompanyItemNames.ForCompanyAsync(_context, companyId, ids);

            var openings = await _context.OpeningStockBalances
                .Where(o => o.CompanyId == companyId && ids.Contains(o.ItemTypeId))
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new
                {
                    ItemTypeId = g.Key,
                    Qty = g.Sum(o => o.Quantity),
                    Value = g.Sum(o => o.ValueExcludingTax),
                    ActualCost = g.Sum(o => o.ActualCostExcludingTax),
                    Rate = g.Max(o => o.SalesTaxRate),
                })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x);

            // Valuation needs the movements THEMSELVES, in order, not a sum per
            // direction: an outward movement is costed at the weighted average
            // standing at that moment, which only exists if you walk them.
            var movements = await ScopedMovements()
                .Where(m => ids.Contains(m.ItemTypeId))
                .AsNoTracking()
                .ToListAsync();
            var movementsByItem = movements
                .GroupBy(m => m.ItemTypeId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var lastDates = await ScopedMovements()
                .Where(m => ids.Contains(m.ItemTypeId))
                .GroupBy(m => m.ItemTypeId)
                .Select(g => new { ItemTypeId = g.Key, Last = g.Max(m => m.MovementDate) })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x.Last);

            // Weighted average or FIFO by GD, per the company's costing method.
            var costing = await StockCosting.LoadAsync(_context, companyId, ids);

            var rows = new List<StockOnHandRowDto>();
            var traced = withMovements ? new Dictionary<int, List<StockMovementRowDto>>() : empty;

            foreach (var id in ids)
            {
                var it = itemTypes.GetValueOrDefault(id);
                if (it == null) continue;
                // 2026-05-12: decimal opening + totalIn/Out matches the
                // promoted StockMovement / OpeningStockBalance columns.
                var open = openings.GetValueOrDefault(id);
                decimal opening = open?.Qty ?? 0m;
                var itemMovements = movementsByItem.GetValueOrDefault(id) ?? new List<StockMovement>();

                // The trace is only collected when someone is going to read it —
                // the dashboard's own grid does not need per-movement money, and
                // building a Step for every movement in the company would be
                // pure waste on the hot path.
                var trace = withMovements ? new List<StockValuation.Step>() : null;

                var position = costing.Compute(id,
                    opening,
                    open?.Value ?? 0m,
                    open?.ActualCost ?? 0m,
                    open?.Rate ?? 0m,
                    itemMovements,
                    trace);

                rows.Add(new StockOnHandRowDto
                {
                    ItemTypeId = id,
                    ItemTypeName = CompanyItemNames.Pick(ownNames, id, it.Name),
                    HSCode = it.HSCode,
                    UOM = it.UOM,
                    OpeningBalance = opening,
                    TotalIn = position.TotalIn,
                    TotalOut = position.TotalOut,
                    OnHand = position.Quantity,
                    ValueExcludingTax = position.ValueExcludingTax,
                    SalesTaxRate = position.SalesTaxRate,
                    SalesTax = position.SalesTax,
                    ValueIncludingTax = position.ValueIncludingTax,
                    UnitCost = Math.Round(position.UnitCost, 4),
                    // The opening's own value, straight from the stored opening
                    // balance -- the same figure fed into the walk above, so the
                    // column cannot disagree with what the valuation used.
                    OpeningValueExcludingTax = open?.Value ?? 0m,
                    // Already computed by the walk (StockValuation.Position):
                    // an inward movement's value is its stated cost or the
                    // running average, an outward movement's is the average
                    // standing when it happened. Never recomputed here.
                    ValueIn = position.ValueIn,
                    ValueOut = position.ValueOut,
                    // Actual-cost pool, from the SAME walk -- depletes as stock
                    // sells exactly like ValueExcludingTax does. Margin /
                    // MarginPercent are derived on the DTO itself.
                    ActualCostExcludingTax = position.ActualValueExcludingTax,
                    ActualUnitCost = Math.Round(position.ActualUnitCost, 4),
                    // The opening's own landed cost, straight from the stored
                    // balance -- the same figure fed into the walk above, so the
                    // two cannot disagree. With it, opening minus on-hand is the
                    // cost of what has gone out.
                    OpeningActualCostExcludingTax = open?.ActualCost ?? 0m,
                    LastMovementAt = lastDates.TryGetValue(id, out var d) ? d : null,
                });

                if (!withMovements) continue;

                var steps = trace!.ToDictionary(st => st.MovementId);
                // Oldest first, in the SAME order the walk applied them, so the
                // running figures on each line follow on from the one above.
                traced[id] = itemMovements
                    .OrderBy(m => m.MovementDate).ThenBy(m => m.Id)
                    .Select(m => new StockMovementRowDto
                    {
                        Id = m.Id,
                        ItemTypeId = m.ItemTypeId,
                        ItemTypeName = CompanyItemNames.Pick(ownNames, id, it.Name),
                        Direction = m.Direction.ToString(),
                        Quantity = m.Quantity,
                        SourceType = m.SourceType.ToString(),
                        SourceId = m.SourceId,
                        MovementDate = m.MovementDate,
                        Notes = m.Notes,
                        UnitCost = steps.TryGetValue(m.Id, out var st)
                            ? Math.Round(st.UnitCost, 4, MidpointRounding.AwayFromZero) : 0m,
                        Value = steps.TryGetValue(m.Id, out var sv) ? sv.Amount : 0m,
                        RunningQuantity = steps.TryGetValue(m.Id, out var sq) ? sq.RunningQuantity : 0m,
                        RunningValue = steps.TryGetValue(m.Id, out var sr) ? sr.RunningValue : 0m,
                        ActualUnitCost = steps.TryGetValue(m.Id, out var sa)
                            ? Math.Round(sa.ActualUnitCost, 4, MidpointRounding.AwayFromZero) : 0m,
                        RunningActualValue = steps.TryGetValue(m.Id, out var sra) ? sra.RunningActualValue : 0m,
                        ActualValue = steps.TryGetValue(m.Id, out var sav)
                            ? Math.Round(sav.ActualUnitCost * m.Quantity, 2, MidpointRounding.AwayFromZero) : 0m,
                    })
                    .ToList();
            }

            if (withMovements)
                await AttachSourceNumbersAsync(traced.Values.SelectMany(v => v).ToList());

            // Actual (landed) cost and margin are gated SEPARATELY from seeing
            // stock at all (stock.actualcost.view — CLAUDE.md 5b-2/PermissionCatalog:
            // "somebody who prices and sells does not automatically see the
            // margin"). The grid, the Excel export and the movements
            // drill-down (GetMovements, below) all ultimately read from here or
            // share the same walk, so redacting once, on the DTOs themselves,
            // reaches every surface rather than trusting each caller to ask.
            // Nulled, not zeroed: zero already means "no actual cost imported"
            // (see the DTO's own doc comment), and zeroing here would make
            // Margin read as the full selling value -- a redacted row must not
            // look like a 100% margin.
            if (!await _permission.HasPermissionAsync(CurrentUserId, "stock.actualcost.view"))
            {
                foreach (var row in rows)
                {
                    row.ActualCostExcludingTax = null;
                    row.OpeningActualCostExcludingTax = null;
                    row.ActualUnitCost = null;
                }
                if (withMovements)
                {
                    foreach (var list in traced.Values)
                        foreach (var m in list)
                        {
                            m.ActualUnitCost = null;
                            m.RunningActualValue = null;
                            m.ActualValue = null;
                        }
                }
            }

            return (rows.OrderBy(r => r.ItemTypeName).ToList(), traced);
        }

        /// <summary>
        /// Fill in the human-facing document number for each movement's source.
        /// <c>SourceId</c> is the internal PK and must never be shown, so this
        /// resolves it in one batched query per source type.
        /// </summary>
        private async Task AttachSourceNumbersAsync(List<StockMovementRowDto> rows)
        {
            if (rows.Count == 0) return;

            var invoiceIds = rows.Where(r => r.SourceType == nameof(StockMovementSourceType.Invoice) && r.SourceId.HasValue)
                                 .Select(r => r.SourceId!.Value).Distinct().ToList();
            var billIds = rows.Where(r => r.SourceType == nameof(StockMovementSourceType.PurchaseBill) && r.SourceId.HasValue)
                              .Select(r => r.SourceId!.Value).Distinct().ToList();
            var grIds = rows.Where(r => r.SourceType == nameof(StockMovementSourceType.GoodsReceipt) && r.SourceId.HasValue)
                            .Select(r => r.SourceId!.Value).Distinct().ToList();

            var invNums = invoiceIds.Count == 0 ? new Dictionary<int, int>()
                : await _context.Invoices.Where(i => invoiceIds.Contains(i.Id))
                    .Select(i => new { i.Id, i.InvoiceNumber })
                    .ToDictionaryAsync(x => x.Id, x => x.InvoiceNumber);
            var billNums = billIds.Count == 0 ? new Dictionary<int, int>()
                : await _context.PurchaseBills.Where(p => billIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.PurchaseBillNumber })
                    .ToDictionaryAsync(x => x.Id, x => x.PurchaseBillNumber);
            var grNums = grIds.Count == 0 ? new Dictionary<int, int>()
                : await _context.GoodsReceipts.Where(g => grIds.Contains(g.Id))
                    .Select(g => new { g.Id, g.GoodsReceiptNumber })
                    .ToDictionaryAsync(x => x.Id, x => x.GoodsReceiptNumber);
            // A GD arrival names its GD, the reference the operator files under.
            var gdLineIds = rows.Where(r => r.SourceType == nameof(StockMovementSourceType.ImportConsignment) && r.SourceId.HasValue)
                                .Select(r => r.SourceId!.Value).Distinct().ToList();
            var gdNums = gdLineIds.Count == 0 ? new Dictionary<int, string>()
                : await _context.ImportConsignmentLines.Where(l => gdLineIds.Contains(l.Id))
                    .Select(l => new { l.Id, l.ImportConsignment.GdNumber })
                    .ToDictionaryAsync(x => x.Id, x => x.GdNumber);

            foreach (var r in rows)
            {
                if (!r.SourceId.HasValue) continue;
                if (r.SourceType == nameof(StockMovementSourceType.Invoice) && invNums.TryGetValue(r.SourceId.Value, out var iNo))
                    r.SourceDocNumber = iNo.ToString();
                else if (r.SourceType == nameof(StockMovementSourceType.PurchaseBill) && billNums.TryGetValue(r.SourceId.Value, out var pNo))
                    r.SourceDocNumber = pNo.ToString();
                else if (r.SourceType == nameof(StockMovementSourceType.GoodsReceipt) && grNums.TryGetValue(r.SourceId.Value, out var gNo))
                    r.SourceDocNumber = gNo.ToString();
                else if (r.SourceType == nameof(StockMovementSourceType.ImportConsignment) && gdNums.TryGetValue(r.SourceId.Value, out var gd))
                    r.SourceDocNumber = gd;
            }
        }

        /// <summary>
        /// The whole on-hand dashboard as a styled .xlsx: one row per item with
        /// Opening / In / Out / On-Hand and the money behind them (Excluding,
        /// Tax Rate, Sales Tax, Including), each item's movement history nested
        /// underneath as a COLLAPSED Excel outline group.
        ///
        /// Exports the whole filtered set, not a page — the grid is client-paged
        /// precisely because one request already values every row, so there is
        /// nothing to page through here either.
        ///
        /// Movement detail is a separate capability from seeing the totals, so
        /// it is included only when the caller also holds
        /// <c>stock.movements.view</c>; the workbook says on its face when it
        /// was left out, rather than shipping bare rows that look complete.
        /// </summary>
        [HttpGet("company/{companyId}/onhand/excel")]
        [HasPermission("stock.dashboard.export")]
        [AuthorizeCompany]
        public async Task<IActionResult> ExportOnHand(int companyId, [FromQuery] string? search = null)
        {
            // The workbook is the client's customs-lot stock sheet — one row per
            // item, no movement drill-down — so the walk is asked for totals
            // only. That also drops the old stock.movements.view split: there is
            // no movement detail in the sheet for a second permission to gate.
            var (rows, _) = await BuildOnHandAsync(companyId, withMovements: false);
            await AttachGdNumbersAsync(companyId, rows);

            // Same match the dashboard's search box makes (name, HS code OR GD
            // number), so an operator who filtered the screen gets the sheet
            // they can see.
            var term = (search ?? "").Trim();
            if (term.Length > 0)
            {
                rows = rows
                    .Where(r => r.ItemTypeName.Contains(term, StringComparison.OrdinalIgnoreCase)
                             || (r.HSCode ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                             || r.GdNumbers.Any(g => g.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            var company = await _context.Companies.AsNoTracking()
                .Where(c => c.Id == companyId)
                .Select(c => new { c.Name, c.BrandName })
                .FirstOrDefaultAsync();

            var filters = new List<string> { $"As at {PakistanClock.Today:dd-MM-yyyy}" };
            if (term.Length > 0) filters.Add($"Search: \"{term}\"");
            // Say so when the figures are a division's share rather than the
            // company's: a restricted user's export is a subset, and a sheet
            // that does not admit that is a wrong number waiting to be quoted.
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            if (divScope != null) filters.Add("Scope: your divisions only");

            var gdDetails = await BuildGdDetailsAsync(companyId, rows.Select(r => r.ItemTypeId).ToList());
            // FIFO by GD: what every GD gave up and still holds, so each ↳ row
            // can carry its own Consumed and Balance.
            var fifo = await FifoResultsAsync(companyId, rows.Select(r => r.ItemTypeId).ToList());
            if (fifo != null) filters.Add("Costing: FIFO by GD (claimed GDs first)");
            // Every GD behind an item, one entry per declaration in date order.
            // Stock sources first; an item priced only by a cost-only backfill
            // still names that GD rather than leaving the cell blank.
            var lots = gdDetails
                .GroupBy(d => d.ItemTypeId)
                .ToDictionary(g => g.Key, g =>
                {
                    var src = g.Any(d => d.Quantity.HasValue) ? g.Where(d => d.Quantity.HasValue) : g;
                    return src.GroupBy(d => d.GdNumber, StringComparer.OrdinalIgnoreCase)
                        .Select(x => (Gd: x.Key, Date: x.Min(d => d.GdDate), Claim: ClaimText(x)))
                        .OrderBy(x => x.Date ?? DateTime.MaxValue).ThenBy(x => x.Gd)
                        .ToList();
                });

            var data = new StockExportDto
            {
                CompanyName = company?.BrandName is { Length: > 0 } b ? b : company?.Name ?? "",
                Title = "Stock Valuation Report",
                GeneratedAt = PakistanClock.Now,
                FiltersApplied = filters,
                GdDetails = gdDetails,
                Items = rows.Select(r =>
                {
                    lots.TryGetValue(r.ItemTypeId, out var gds);
                    gds ??= new();
                    var item = new StockExportItemDto
                    {
                        Summary = r,
                        LotRef = gds.Count == 0 ? null : string.Join(", ", gds.Select(g => g.Gd)),
                    };
                    if (gds.Count == 1)
                    {
                        item.LotDate = gds[0].Date;
                        item.ClaimMonthsText = gds[0].Claim;
                    }
                    else if (gds.Count > 1)
                    {
                        // One breakdown row per GD, from the stock sources only
                        // — a cost-only backfill added no quantity to break down.
                        item.GdBreakdown = gdDetails
                            .Where(d => d.ItemTypeId == r.ItemTypeId && d.Quantity.HasValue)
                            .GroupBy(d => d.GdNumber, StringComparer.OrdinalIgnoreCase)
                            .Select(x => new StockExportGdLineDto
                            {
                                GdNumber = x.Key,
                                GdDate = x.Min(d => d.GdDate),
                                ClaimText = ClaimText(x),
                                Description = string.Join(" / ", x.Select(d => d.Description)
                                    .Where(n => !string.IsNullOrWhiteSpace(n))
                                    .Distinct(StringComparer.OrdinalIgnoreCase)),
                                Quantity = x.Sum(d => d.Quantity ?? 0m),
                                ValueExcludingTax = x.Sum(d => d.ValueExcludingTax ?? 0m),
                                SalesTaxRate = x.Select(d => d.SalesTaxRate).FirstOrDefault(v => v.HasValue),
                            })
                            .OrderBy(x => x.GdDate ?? DateTime.MaxValue).ThenBy(x => x.GdNumber)
                            .ToList();

                        // Unclaimed / undated GDs show as "-" so every position
                        // still lines up with its GD number.
                        item.LotDatesText = gds.Any(g => g.Date.HasValue)
                            ? string.Join(", ", gds.Select(g => g.Date?.ToString("dd-MM-yyyy") ?? "-"))
                            : null;
                        item.ClaimMonthsText = gds.Any(g => g.Claim != null)
                            ? string.Join(", ", gds.Select(g => g.Claim ?? "-"))
                            : null;
                    }
                    if (fifo != null && fifo.TryGetValue(r.ItemTypeId, out var res))
                    {
                        var breakdown = FifoBreakdown(res, gdDetails.Where(d => d.ItemTypeId == r.ItemTypeId).ToList());
                        // A single source needs no breakdown: the item row IS it.
                        if (breakdown.Count > 1) item.GdBreakdown = breakdown;
                    }
                    return item;
                }).ToList(),
            };

            byte[] bytes;
            try
            {
                bytes = StockExcelBuilder.Build(data);
            }
            catch (Exception ex)
            {
                // Never surface the exception text — it can carry schema detail.
                _logger.LogError(ex, "Stock Excel export failed for company {CompanyId}", companyId);
                return StatusCode(500, new { message = "Could not build the Excel file. Please try again." });
            }

            var fileName = $"stock-report-{PakistanClock.Today:yyyy-MM-dd}.xlsx";

            // One item's lines under one GD can be claimed in different months;
            // every distinct month is named ("Jun 2026 / Jul 2026"), with a
            // dash when some of those lines are not claimed yet.
            static string? ClaimText(IEnumerable<StockGdDetailDto> lines)
            {
                var months = lines.Select(d => d.ClaimMonth).Distinct().OrderBy(m => m ?? DateTime.MaxValue).ToList();
                if (months.All(m => m == null)) return null;
                return string.Join(" / ", months.Select(m => m?.ToString("MMM yyyy",
                    System.Globalization.CultureInfo.InvariantCulture) ?? "-"));
            }
            return File(bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        /// <summary>
        /// The client's MONTHLY stock sheet: one row per GD line (GD x product),
        /// with the HS code and value against it. Opening is the line's position
        /// on the first of the month plus anything that arrived during it,
        /// Consumed is what that month's outward movements took from it (FIFO
        /// cost, the same figure the ledger posts), Balance is its position at
        /// month end. Two walks over the same rows, cut at the two dates, so a
        /// month's Balance is the next month's Opening by construction.
        /// FIFO by GD only: under the weighted average a sale is not allocated
        /// to a GD, so a per-GD consumed figure would be invented.
        /// </summary>
        [HttpGet("company/{companyId}/onhand/excel/monthly")]
        [HasPermission("stock.dashboard.export")]
        [AuthorizeCompany]
        public async Task<IActionResult> ExportMonthly(int companyId, [FromQuery] string? month,
            [FromQuery] string? search = null)
        {
            var (error, data) = await BuildMonthlyDataAsync(companyId, month, search);
            if (error != null) return error;
            byte[] bytes;
            try
            {
                bytes = StockExcelBuilder.BuildMonthly(data);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Monthly stock Excel export failed for company {CompanyId}", companyId);
                return StatusCode(500, new { message = "Could not build the Excel file. Please try again." });
            }
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"stock-sheet-{data!.Month:yyyy-MM}.xlsx");
        }

        /// <summary>
        /// Annex-H1 (SRO 55(I)/2025) for a month: the monthly GD sheet's lines
        /// rolled up per HS code x unit x rate, at cost (stock value excluding
        /// tax). Built from the SAME data as the monthly sheet, so the two -- and
        /// the stock screen -- cannot disagree. See <see cref="AnnexH1"/>.
        /// </summary>
        [HttpGet("company/{companyId}/annex-h1/excel")]
        [HasPermission("stock.dashboard.export")]
        [AuthorizeCompany]
        public async Task<IActionResult> ExportAnnexH1(int companyId, [FromQuery] string? month)
        {
            var (error, data) = await BuildMonthlyDataAsync(companyId, month, null);
            if (error != null) return error;
            var rows = AnnexH1.Build(data!.Lines);
            var notes = new List<string>(data.FiltersApplied);
            if (data.LaterLinesOmitted > 0)
                notes.Add($"{data.LaterLinesOmitted} GD line(s) dated after this month are not included.");
            if (data.RestatedInMonth)
                notes.Add("A stock-sheet restatement was applied this month; its value change is in Other.");
            byte[] bytes;
            try
            {
                bytes = AnnexH1.BuildWorkbook(data.CompanyName, data.Month, rows, notes);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Annex-H1 export failed for company {CompanyId}", companyId);
                return StatusCode(500, new { message = "Could not build the Excel file. Please try again." });
            }
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"annex-h1-{data.Month:yyyy-MM}.xlsx");
        }

        /// <summary>The monthly sheet's data for <paramref name="month"/> -- or the
        /// request's error. Shared by the monthly sheet and Annex-H1.</summary>
        private async Task<(IActionResult? Error, StockMonthlyExportDto? Data)> BuildMonthlyDataAsync(
            int companyId, string? month, string? search)
        {
            if (!DateTime.TryParseExact(month ?? "", "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var monthStart))
                return (BadRequest(new { message = "Choose a month (yyyy-MM)." }), null);
            var today = PakistanClock.Today;
            if (monthStart > new DateTime(today.Year, today.Month, 1))
                return (BadRequest(new { message = "That month has not started yet." }), null);
            if (!await StockCostingMethod.IsGdFifoAsync(_context, companyId))
                return (BadRequest(new
                {
                    message =
                    "The monthly GD sheet needs FIFO-by-GD costing: under the weighted average a sale is not allocated to a GD."
                }), null);
            var monthEnd = monthStart.AddMonths(1);

            var (rows, _) = await BuildOnHandAsync(companyId, withMovements: false);
            var term = (search ?? "").Trim();
            if (term.Length > 0)
            {
                await AttachGdNumbersAsync(companyId, rows);
                rows = rows
                    .Where(r => r.ItemTypeName.Contains(term, StringComparison.OrdinalIgnoreCase)
                             || (r.HSCode ?? "").Contains(term, StringComparison.OrdinalIgnoreCase)
                             || r.GdNumbers.Any(g => g.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }
            var ids = rows.Select(r => r.ItemTypeId).ToList();

            var atStart = await FifoResultsBeforeAsync(companyId, ids, monthStart);
            var atEnd = await FifoResultsBeforeAsync(companyId, ids, monthEnd);
            var canSeeActual = await _permission.HasPermissionAsync(CurrentUserId, "stock.actualcost.view");

            // Each GD line's own HS code: two products under one item can be
            // filed under different codes, and the sheet states the line's.
            var lotHs = await _context.OpeningStockLots.AsNoTracking()
                .Where(l => l.OpeningStockBalance.CompanyId == companyId)
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);
            var lineHs = await _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ImportConsignment.CompanyId == companyId)
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);

            var data = new StockMonthlyExportDto { Month = monthStart, GeneratedAt = PakistanClock.Now };
            if (atStart != null && atEnd != null)
            {
                var movesInMonth = atEnd.Value.Movements.Values
                    .Where(m => m.MovementDate >= monthStart && m.MovementDate < monthEnd).ToList();
                var revalIds = movesInMonth.Where(m => m.SourceType == StockMovementSourceType.Revaluation)
                    .Select(m => m.Id).ToList();
                data.RestatedInMonth = revalIds.Count > 0 && await _context.StockRestatementLines.AsNoTracking()
                    .AnyAsync(l => l.CompanyId == companyId && revalIds.Contains(l.StockMovementId));

                var sheet = StockMonthlySheet.Build(monthStart,
                    rows.Select(r => new StockMonthlySheet.ItemInfo(r.ItemTypeId, r.ItemTypeName, r.HSCode, r.UOM, r.SalesTaxRate)),
                    atStart.Value.Results, atEnd.Value.Results, movesInMonth, lotHs, lineHs, canSeeActual);
                data.Lines = sheet.Lines;
                data.LaterLinesOmitted = sheet.LaterLinesOmitted;
                data.LaterLinesValue = sheet.LaterLinesValue;
            }

            var company = await _context.Companies.AsNoTracking()
                .Where(c => c.Id == companyId).Select(c => new { c.Name, c.BrandName }).FirstOrDefaultAsync();
            data.CompanyName = company?.BrandName is { Length: > 0 } b ? b : company?.Name ?? "";
            data.FiltersApplied.Add("Costing: FIFO by GD (claimed GDs first)");
            if (term.Length > 0) data.FiltersApplied.Add($"Search: \"{term}\"");
            if (await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId) != null)
                data.FiltersApplied.Add("Scope: your divisions only");
            if (monthEnd > today) data.FiltersApplied.Add($"Month in progress: movements to {today:dd-MM-yyyy}");

            return (null, data);
        }

        /// <summary>
        /// The month-end tie-out (2026-10-05): the stock screen, the general
        /// ledger and the Annex-H1 statement must tell one story, and what the
        /// company owes on its GDs must agree with the Import Clearing account.
        /// Read-only. Each figure is taken from where its own screen takes it --
        /// the FIFO walk to the month's end, the Inventory and Import Clearing
        /// accounts' balances on that date, the H1 roll-up of the monthly sheet,
        /// and the consignments less the payments dated by then -- so a
        /// difference here is a difference an auditor would find.
        /// </summary>
        [HttpGet("company/{companyId}/tie-out")]
        [HasPermission("importcosting.taxdesk.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockTieOutDto>> GetTieOut(int companyId, [FromQuery] string? month)
        {
            if (await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId) != null)
                return StatusCode(403, new { message = "The tie-out covers the whole company, so it needs access to every division." });
            var (error, data) = await BuildMonthlyDataAsync(companyId, month, null);
            if (error != null) return (ActionResult)error;
            var monthStart = data!.Month;
            var monthEnd = monthStart.AddMonths(1);
            var dto = new StockTieOutDto { Month = monthStart, Fifo = true, LedgerOn = await _posting.IsEnabledAsync(companyId) };

            var ids = await _context.OpeningStockBalances.AsNoTracking().Where(o => o.CompanyId == companyId)
                .Select(o => o.ItemTypeId)
                .Union(_context.StockMovements.AsNoTracking().Where(m => m.CompanyId == companyId).Select(m => m.ItemTypeId))
                .Distinct().ToListAsync();
            var atEnd = await FifoResultsBeforeAsync(companyId, ids, monthEnd);
            dto.StockValue = Money(atEnd?.Results.Values.Sum(r => r.Position.ValueExcludingTax) ?? 0m);
            dto.AnnexH1Closing = Money(AnnexH1.Build(data.Lines).Sum(r => r.ClosingValue) + data.LaterLinesValue);
            dto.StockVsAnnexH1 = Money(dto.StockValue - dto.AnnexH1Closing.Value);

            var credited = await _context.ImportConsignments.AsNoTracking()
                .Where(c => c.CompanyId == companyId && c.GdDate < monthEnd).SumAsync(c => (decimal?)c.ImportClearingCredited) ?? 0m;
            var settled = await _context.PaymentAllocations.AsNoTracking()
                .Where(a => a.ImportConsignmentId != null && a.ImportConsignment!.CompanyId == companyId
                         && !a.Payment.IsCancelled && a.Payment.Date < monthEnd)
                .SumAsync(a => (decimal?)(a.Amount + a.AdjustmentAmount)) ?? 0m;
            dto.ConsignmentsOutstanding = Money(credited - settled);

            if (dto.LedgerOn)
            {
                // The ledger's own balance (account opening balance + journal
                // lines to the month's last day), never a second sum of lines.
                var gl = HttpContext.RequestServices.GetRequiredService<IGeneralLedgerService>();
                var balances = await gl.GetAccountBalancesAsync(companyId, monthEnd.AddDays(-1));
                var roles = await _context.Accounts.AsNoTracking().Where(x => x.CompanyId == companyId)
                    .Select(x => new { x.Id, x.ControlType }).ToListAsync();
                decimal Balance(MyApp.Api.Models.Accounting.ControlType role) =>
                    roles.Where(x => x.ControlType == role).Sum(x => balances.GetValueOrDefault(x.Id));
                dto.LedgerInventory = Money(Balance(MyApp.Api.Models.Accounting.ControlType.Inventory));
                dto.LedgerImportClearing = Money(-Balance(MyApp.Api.Models.Accounting.ControlType.ImportClearing));
                dto.StockVsLedger = Money(dto.StockValue - dto.LedgerInventory.Value);
                // A New Arrivals GD posted before 2026-10-05 debited Inventory at
                // its LANDED cost while the stock walk carries DECLARED value; one
                // posted since debits declared value. Measured from what each GD
                // entry ACTUALLY debited, so a GD not yet re-posted shows here and
                // a re-posted one does not.
                var arrivalIds = await _context.ImportConsignments.AsNoTracking()
                    .Where(c => c.CompanyId == companyId && c.Mode == GdCostingImportModeNames.NewArrivals
                             && c.ImportClearingCredited > 0m && c.GdDate < monthEnd)
                    .Select(c => c.Id).ToListAsync();
                // Declared = what the stock walk received for each line: its
                // movement's qty x stored unit cost, else the line's value.
                var declaredRows = await _context.ImportConsignmentLines.AsNoTracking()
                    .Where(l => arrivalIds.Contains(l.ImportConsignmentId)
                             && (l.Disposition == GdCostingDisposition.CostOnly || l.Disposition == GdCostingDisposition.StockPosted))
                    .Select(l => new
                    {
                        l.SellingValueExcludingTax,
                        Qty = l.StockMovementId != null ? _context.StockMovements.Where(m => m.Id == l.StockMovementId).Select(m => (decimal?)m.Quantity).FirstOrDefault() : null,
                        Unit = l.StockMovementId != null ? _context.StockMovements.Where(m => m.Id == l.StockMovementId).Select(m => m.UnitCostExcludingTax).FirstOrDefault() : null,
                    })
                    .ToListAsync();
                var declared = declaredRows.Sum(r => r.Qty is decimal q && r.Unit is decimal u ? Money(q * u) : r.SellingValueExcludingTax);
                var inventoryIds = roles.Where(x => x.ControlType == MyApp.Api.Models.Accounting.ControlType.Inventory)
                    .Select(x => x.Id).ToList();
                var debited = await _context.JournalLines.AsNoTracking()
                    .Where(l => l.JournalEntry.CompanyId == companyId
                             && l.JournalEntry.SourceDocType == MyApp.Api.Models.Accounting.SourceDocType.ImportConsignment
                             && l.JournalEntry.SourceDocId != null && arrivalIds.Contains(l.JournalEntry.SourceDocId.Value)
                             && inventoryIds.Contains(l.AccountId))
                    .SumAsync(l => (decimal?)(l.Debit - l.Credit)) ?? 0m;
                dto.ArrivalsBasisGap = Money(declared - debited);
                dto.UnexplainedLedgerDifference = Money(dto.StockVsLedger.Value - dto.ArrivalsBasisGap);
                dto.ClearingDifference = Money(dto.ConsignmentsOutstanding - dto.LedgerImportClearing.Value);
            }
            else
                dto.Notes.Add("The general ledger is off for this company, so only the stock screen and Annex-H1 are compared.");

            bool Off(decimal? d) => d is decimal v && Math.Abs(v) > 1m;
            if (Off(dto.StockVsAnnexH1))
                dto.Notes.Add("Annex-H1 does not equal the stock screen. Annex-H1 is built from the monthly GD sheet, so an item "
                    + "holding stock with no GD line behind it is the usual cause: restate it from the stock sheet.");
            if (Off(dto.StockVsLedger) && dto.ArrivalsBasisGap != 0m)
                dto.Notes.Add($"{dto.ArrivalsBasisGap:N2} of the difference is new-arrival GDs still booked at their landed "
                    + "cost (posted before arrivals moved to declared value). Accounting > re-post arrivals books them at declared value.");
            if (Off(dto.UnexplainedLedgerDifference))
                dto.Notes.Add(monthEnd > PakistanClock.Today
                    ? "The month is still running: the cost of goods sold for it is posted when the month closes, so the "
                      + "Inventory account catches up then."
                    : "The Inventory account does not equal the stock screen. Check for journal entries posted to Inventory "
                      + "by hand, a GL lock date that stopped the month's cost-of-sales entry, or GDs imported while the "
                      + "ledger was off (rebuild the ledger).");
            if (Off(dto.ClearingDifference))
                dto.Notes.Add("Import Clearing does not equal what the consignments still owe. Look for a GD payment entered "
                    + "as an ordinary bank payment instead of Settle on the Consignments screen, or a journal to Import Clearing.");
            dto.Agrees = !Off(dto.StockVsAnnexH1) && !Off(dto.StockVsLedger) && !Off(dto.ClearingDifference);
            dto.AgreesOnceExplained = !Off(dto.StockVsAnnexH1) && !Off(dto.UnexplainedLedgerDifference) && !Off(dto.ClearingDifference);
            return Ok(dto);
        }

        /// <summary>Audit feed of every movement, newest first.</summary>
        [HttpGet("company/{companyId}/movements")]
        [HasPermission("stock.movements.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<PagedResult<StockMovementRowDto>>> GetMovements(
            int companyId,
            [FromQuery] int page = 1,
            [FromQuery] int? pageSize = null,
            [FromQuery] int? itemTypeId = null,
            [FromQuery] string? sourceType = null,
            [FromQuery] DateTime? dateFrom = null,
            [FromQuery] DateTime? dateTo = null)
        {
            // Resolve page size: caller can override via ?pageSize=NN, otherwise
            // fall back to Pagination:DefaultPageSize from appsettings — same
            // convention DeliveryChallans + InvoicesController follow so the
            // operator's tuned default value flows through here too.
            // Audit C-11 (2026-05-13): clamp to a sane upper bound.
            var size = PaginationHelper.Clamp(pageSize, _defaultPageSize);
            var clampedPage = PaginationHelper.ClampPage(page);

            var q = _context.StockMovements
                .Include(m => m.ItemType)
                .Where(m => m.CompanyId == companyId);
            // Division RBAC: restricted users only see company-level movements
            // plus their own divisions' (policy D1).
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            if (divScope != null)
                q = q.Where(m => m.DivisionId == null || divScope.Contains(m.DivisionId.Value));
            if (itemTypeId.HasValue) q = q.Where(m => m.ItemTypeId == itemTypeId.Value);
            if (!string.IsNullOrWhiteSpace(sourceType)
                && Enum.TryParse<StockMovementSourceType>(sourceType, true, out var src))
            {
                q = q.Where(m => m.SourceType == src);
            }
            if (dateFrom.HasValue) q = q.Where(m => m.MovementDate >= dateFrom.Value);
            if (dateTo.HasValue) q = q.Where(m => m.MovementDate <= dateTo.Value);

            var total = await q.CountAsync();
            var rows = await q
                .OrderByDescending(m => m.MovementDate)
                .ThenByDescending(m => m.Id)
                .Skip((clampedPage - 1) * size)
                .Take(size)
                .Select(m => new StockMovementRowDto
                {
                    Id = m.Id,
                    ItemTypeId = m.ItemTypeId,
                    ItemTypeName = m.ItemType.Name,
                    Direction = m.Direction.ToString(),
                    Quantity = m.Quantity,
                    SourceType = m.SourceType.ToString(),
                    SourceId = m.SourceId,
                    MovementDate = m.MovementDate,
                    Notes = m.Notes,
                })
                .ToListAsync();

            var movementNames = await CompanyItemNames.ForCompanyAsync(
                _context, companyId, rows.Select(r => r.ItemTypeId));
            foreach (var row in rows)
                row.ItemTypeName = CompanyItemNames.Pick(movementNames, row.ItemTypeId, row.ItemTypeName);

            // Resolve human-facing document numbers for the source rows — one
            // batched query per source type, shared with the Excel export so
            // the two cannot label the same movement differently.
            await AttachSourceNumbersAsync(rows);

            // Money per movement. The cost of any one movement is the average
            // standing at that instant, so the only way to fill these in is to
            // replay each item's full history — the page's rows alone can't say
            // what a sale cost. Bounded by the page's distinct items.
            var pageItemIds = rows.Select(r => r.ItemTypeId).Distinct().ToList();
            if (pageItemIds.Count > 0)
            {
                var histOpenings = await _context.OpeningStockBalances
                    .Where(o => o.CompanyId == companyId && pageItemIds.Contains(o.ItemTypeId))
                    .GroupBy(o => o.ItemTypeId)
                    .Select(g => new
                    {
                        ItemTypeId = g.Key,
                        Qty = g.Sum(o => o.Quantity),
                        Value = g.Sum(o => o.ValueExcludingTax),
                        ActualCost = g.Sum(o => o.ActualCostExcludingTax),
                        Rate = g.Max(o => o.SalesTaxRate),
                    })
                    .ToDictionaryAsync(x => x.ItemTypeId, x => x);

                // Same division scope as the listing itself, or the running
                // totals would be computed over rows the caller cannot see.
                var histQuery = _context.StockMovements
                    .Where(m => m.CompanyId == companyId && pageItemIds.Contains(m.ItemTypeId));
                if (divScope != null)
                    histQuery = histQuery.Where(m => m.DivisionId == null || divScope.Contains(m.DivisionId.Value));
                var history = await histQuery.AsNoTracking().ToListAsync();

                var costing = await StockCosting.LoadAsync(_context, companyId, pageItemIds);
                var steps = new Dictionary<int, StockValuation.Step>();
                var fifo = new Dictionary<int, GdFifoValuation.Result>();
                foreach (var grp in history.GroupBy(m => m.ItemTypeId))
                {
                    var open = histOpenings.GetValueOrDefault(grp.Key);
                    var trace = new List<StockValuation.Step>();
                    if (costing.IsFifo)
                        fifo[grp.Key] = costing.Detailed(grp.Key, open?.Qty ?? 0m, open?.Value ?? 0m,
                            open?.ActualCost ?? 0m, open?.Rate ?? 0m, grp.ToList(), trace);
                    else
                        StockValuation.Compute(open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m,
                                               open?.Rate ?? 0m, grp.ToList(), trace);
                    foreach (var st in trace) steps[st.MovementId] = st;
                }

                foreach (var r in rows)
                {
                    if (fifo.TryGetValue(r.ItemTypeId, out var res))
                        r.Allocations = AllocationsFor(res, r.Id, r.MovementDate);
                    if (!steps.TryGetValue(r.Id, out var st)) continue;
                    r.UnitCost = Math.Round(st.UnitCost, 4, MidpointRounding.AwayFromZero);
                    r.Value = st.Amount;
                    r.RunningQuantity = st.RunningQuantity;
                    r.RunningValue = st.RunningValue;
                    r.ActualUnitCost = Math.Round(st.ActualUnitCost, 4, MidpointRounding.AwayFromZero);
                    r.RunningActualValue = st.RunningActualValue;
                    r.ActualValue = Math.Round(st.ActualUnitCost * r.Quantity, 2, MidpointRounding.AwayFromZero);
                }
            }

            // Same stock.actualcost.view gate BuildOnHandAsync applies to the
            // grid and the export — this is the movements drill-down's own,
            // separate code path (it does not call BuildOnHandAsync), so it
            // needs its own redaction. Nulled, never zeroed — see the note in
            // BuildOnHandAsync.
            if (!await _permission.HasPermissionAsync(CurrentUserId, "stock.actualcost.view"))
            {
                foreach (var r in rows)
                {
                    r.ActualUnitCost = null;
                    r.RunningActualValue = null;
                    r.ActualValue = null;
                }
            }

            return Ok(new PagedResult<StockMovementRowDto>
            {
                Items = rows,
                TotalCount = total,
                Page = clampedPage,
                PageSize = size,
            });
        }

        /// <summary>
        /// An item's cost history — every recorded change to its actual cost,
        /// quantity and selling value, newest first. The drill-down behind the
        /// On-Hand tab's Actual Cost column.
        ///
        /// Gated on <c>stock.actualcost.view</c>, not on seeing stock: the rows
        /// ARE landed cost and margin, so anything softer would hand out through
        /// the history exactly what the grid redacts (the defect fixed in
        /// b1cb30d). Omitting <paramref name="itemTypeId"/> gives the whole
        /// company's history — that is how a bad import is found when the
        /// operator does not yet know which item went wrong.
        /// </summary>
        [HttpGet("company/{companyId}/cost-changes")]
        [HasPermission("stock.actualcost.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<PagedResult<StockCostChangeDto>>> GetCostChanges(
            int companyId, [FromQuery] int? itemTypeId = null,
            [FromQuery] int page = 1, [FromQuery] int? pageSize = null)
        {
            await _access.AssertAccessAsync(CurrentUserId, companyId);
            return Ok(await _costAudit.GetPagedAsync(companyId, itemTypeId, page, pageSize));
        }

        /// <summary>List opening balances for a company.</summary>
        [HttpGet("company/{companyId}/opening")]
        [HasPermission("stock.opening.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<OpeningStockBalanceDto>>> GetOpeningBalances(int companyId)
        {
            var rows = await _context.OpeningStockBalances
                .Include(o => o.ItemType)
                .Where(o => o.CompanyId == companyId)
                .OrderBy(o => o.ItemType!.Name)
                .Select(o => new OpeningStockBalanceDto
                {
                    Id = o.Id,
                    CompanyId = o.CompanyId,
                    ItemTypeId = o.ItemTypeId,
                    ItemTypeName = o.ItemType!.Name,
                    Quantity = o.Quantity,
                    ValueExcludingTax = o.ValueExcludingTax,
                    SalesTaxRate = o.SalesTaxRate,
                    ActualCostExcludingTax = o.ActualCostExcludingTax,
                    AsOfDate = o.AsOfDate,
                    Notes = o.Notes,
                })
                .ToListAsync();
            var openingNames = await CompanyItemNames.ForCompanyAsync(
                _context, companyId, rows.Select(r => r.ItemTypeId));
            foreach (var row in rows)
                row.ItemTypeName = CompanyItemNames.Pick(openingNames, row.ItemTypeId, row.ItemTypeName);
            return Ok(rows);
        }

        /// <summary>
        /// Upsert an opening balance row. There is at most one row per
        /// (Company, ItemType) — see the unique index. Posting the same
        /// pair twice updates the existing row instead of creating a new
        /// one. The movement log uses these via its own
        /// OpeningBalance source-type when computing on-hand.
        /// </summary>
        [HttpPost("opening")]
        [HasPermission("stock.opening.manage")]
        public async Task<ActionResult<OpeningStockBalanceDto>> UpsertOpeningBalance(
            [FromBody] UpsertOpeningBalanceDto dto)
        {
            await _access.AssertAccessAsync(CurrentUserId, dto.CompanyId);
            // Opening balances are company-level inventory state — a
            // division-restricted user may not write that scope (policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, dto.CompanyId, null);
            try { return Ok(await _records.UpsertOpeningBalanceAsync(dto, CurrentUserId)); }
            catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpDelete("opening/{id}")]
        [HasPermission("stock.opening.manage")]
        public async Task<IActionResult> DeleteOpeningBalance(int id)
        {
            var row = await _context.OpeningStockBalances.FindAsync(id);
            if (row == null) return NotFound();
            await _access.AssertAccessAsync(CurrentUserId, row.CompanyId);
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, row.CompanyId, null);

            // Recorded BEFORE the row goes: once it is removed there is nothing
            // left to read the figures off, and "where did this item's opening
            // cost go" is precisely the question this table answers.
            await _costAudit.RecordAsync(
                row.CompanyId, row.ItemTypeId, row.Id, CurrentUserId,
                StockCostChangeSources.OpeningBalanceDelete, "Deleted",
                new StockFigures(row.Quantity, row.ActualCostExcludingTax, row.ValueExcludingTax),
                new StockFigures(0m, 0m, 0m),
                note: "Opening balance row deleted.");

            _context.OpeningStockBalances.Remove(row);
            await _context.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>
        /// Manual stock adjustment — count corrections, write-offs, or
        /// breakage. Always emits a single signed movement; positive Delta =
        /// In, negative = Out. Works even when InventoryTrackingEnabled is
        /// false on the company so back-fill before flipping the flag is
        /// possible too.
        /// </summary>
        [HttpPost("adjust")]
        [HasPermission("stock.adjust.create")]
        public async Task<IActionResult> AdjustStock([FromBody] CreateStockAdjustmentDto dto)
        {
            await _access.AssertAccessAsync(CurrentUserId, dto.CompanyId);
            // Adjustments correct company-level inventory — blocked for
            // division-restricted users (policy D2).
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, dto.CompanyId, null);
            // The item must already be one this company may see (CLAUDE.md
            // §5b-2b). Writing a balance or movement against another tenant's
            // item would REGISTER it here and pull it into this company's pickers.
            if (!await ItemTypeMembership.IsVisibleAsync(_context, dto.ItemTypeId, new[] { dto.CompanyId }))
                return NotFound(new { error = "Item type not found." });

            var mode = string.Equals(dto.Mode, StockAdjustmentModes.Set, StringComparison.OrdinalIgnoreCase)
                ? StockAdjustmentModes.Set
                : StockAdjustmentModes.Delta;

            // Where the item stands right now, valued the one way stock is ever
            // valued. Needed by BOTH modes: "set" subtracts from it to find the
            // change, and "delta" checks the result against it.
            var current = await CurrentPositionAsync(dto.CompanyId, dto.ItemTypeId);

            decimal qtyDelta;
            decimal valueDelta;
            decimal actualValueDelta;
            decimal? unitCost = null;
            decimal? actualUnitCost = null;
            decimal? rate = null;
            // What each pool holds once the QUANTITY movement is in, which is
            // what the money change is applied to. "set" predicts it; "delta"
            // states its money change against the position as it stands.
            var valueAfterMovement = current.ValueExcludingTax;
            var actualAfterMovement = current.ActualValueExcludingTax;

            if (mode == StockAdjustmentModes.Set)
            {
                if (dto.TargetQuantity is null && dto.TargetValueExcludingTax is null
                    && dto.TargetActualCostExcludingTax is null)
                    return BadRequest(new { error = "Say what the quantity, the value, or the actual cost should be." });

                var targetQty = dto.TargetQuantity ?? current.Quantity;
                var targetValue = dto.TargetValueExcludingTax ?? current.ValueExcludingTax;
                var targetActualCost = dto.TargetActualCostExcludingTax ?? current.ActualValueExcludingTax;

                if (targetQty < 0) return BadRequest(new { error = "On-hand cannot be negative." });
                if (targetValue < 0) return BadRequest(new { error = "Stock value cannot be negative." });
                if (targetActualCost < 0) return BadRequest(new { error = "Actual cost cannot be negative." });

                // Stock that has run out is worth exactly nothing, so a target
                // pairing zero quantity with money left over is refused rather
                // than silently discarded (CLAUDE.md 5b-4). Both pools keep the
                // same invariant, independently of each other.
                if (targetQty == 0 && targetValue > 0)
                    return BadRequest(new
                    {
                        error = "An on-hand of zero must be worth zero. Set the value to 0 as well, "
                              + "or give the quantity that is actually there."
                    });
                if (targetQty == 0 && targetActualCost > 0)
                    return BadRequest(new
                    {
                        error = "An on-hand of zero must have zero actual cost. Set the actual cost to 0 as well, "
                              + "or give the quantity that is actually there."
                    });

                qtyDelta = Round4(targetQty - current.Quantity);

                // A quantity movement changes the VALUE too, so the money the
                // revaluation still has to make up is measured against where
                // the quantity movement will leave things — not against where
                // they stand now. Getting this wrong took the value down twice
                // when a correction lowered both figures at once.
                var average = current.Quantity > 0m
                    ? current.ValueExcludingTax / current.Quantity
                    : 0m;
                decimal predictedValue;

                if (qtyDelta > 0m && targetValue > current.ValueExcludingTax)
                {
                    // Adding stock AND value: the operator's own two figures say
                    // what the addition cost, so carry it on the movement and the
                    // average lands exactly where they said it should.
                    unitCost = (targetValue - current.ValueExcludingTax) / qtyDelta;
                    predictedValue = targetValue;
                }
                else if (qtyDelta > 0m)
                {
                    // Adding stock while the value stays put or falls: the
                    // movement states no cost, so the walk values it at the
                    // running average and the revaluation corrects the rest.
                    predictedValue = current.ValueExcludingTax + (qtyDelta * average);
                }
                else if (qtyDelta < 0m)
                {
                    // Stock leaving is costed at the average, and an emptied bin
                    // is worth exactly zero — the same rule the walk applies.
                    predictedValue = targetQty <= 0m
                        ? 0m
                        : current.ValueExcludingTax - (-qtyDelta * average);
                }
                else
                {
                    predictedValue = current.ValueExcludingTax;
                }

                valueDelta = Money(targetValue - Money(predictedValue));

                // MIRROR of the four branches above, against the ACTUAL pool's
                // own average — never the selling pool's. The two pools carry
                // different opening costs and different revaluation history, so
                // one predicted value cannot stand in for both; sharing the
                // selling pool's `average`/`predictedValue` here would silently
                // reproduce the exact bug CLAUDE.md 5b-4 already records once
                // (measuring against the CURRENT figure instead of the
                // post-movement one takes the pool down twice).
                var actualAverage = current.Quantity > 0m
                    ? current.ActualValueExcludingTax / current.Quantity
                    : 0m;
                decimal predictedActualValue;

                if (qtyDelta > 0m && targetActualCost > current.ActualValueExcludingTax)
                {
                    // Adding stock AND actual cost: the operator's own two
                    // figures say what the addition actually cost, so carry it
                    // on the movement and the actual average lands exactly
                    // where they said it should.
                    actualUnitCost = (targetActualCost - current.ActualValueExcludingTax) / qtyDelta;
                    predictedActualValue = targetActualCost;
                }
                else if (qtyDelta > 0m)
                {
                    // Adding stock while the actual cost stays put or falls: the
                    // movement states no actual cost, so the walk values it at
                    // the running actual average and the revaluation corrects
                    // the rest.
                    predictedActualValue = current.ActualValueExcludingTax + (qtyDelta * actualAverage);
                }
                else if (qtyDelta < 0m)
                {
                    // Stock leaving is costed at the actual average, and an
                    // emptied bin actually cost exactly zero — the same rule the
                    // walk applies to this pool too.
                    predictedActualValue = targetQty <= 0m
                        ? 0m
                        : current.ActualValueExcludingTax - (-qtyDelta * actualAverage);
                }
                else
                {
                    predictedActualValue = current.ActualValueExcludingTax;
                }

                actualValueDelta = Money(targetActualCost - Money(predictedActualValue));
                valueAfterMovement = Money(predictedValue);
                actualAfterMovement = Money(predictedActualValue);

                // FIFO by GD: the quantity movement is NOT valued at the average
                // -- stock leaves from the GD pools in claim order, and cost-less
                // stock arrives at the average of what is held -- so the
                // prediction above would land the correction on the wrong
                // figure. Predict it by running the company's own walk with the
                // movement added; the revaluation then closes the exact gap.
                if (qtyDelta != 0m && await StockCostingMethod.IsGdFifoAsync(_context, dto.CompanyId))
                {
                    var (fifoValue, fifoActual) = await PredictAfterMovementAsync(
                        dto.CompanyId, dto.ItemTypeId, qtyDelta, unitCost, actualUnitCost, dto.MovementDate.Date);
                    valueDelta = Money(targetValue - Money(fifoValue));
                    actualValueDelta = Money(targetActualCost - Money(fifoActual));
                    valueAfterMovement = Money(fifoValue);
                    actualAfterMovement = Money(fifoActual);
                }

                if (qtyDelta == 0m && valueDelta == 0m && actualValueDelta == 0m
                    && !(dto.SalesTaxRate is >= 0m and <= 100m && dto.SalesTaxRate != current.SalesTaxRate))
                    return BadRequest(new { error = "Those are already the figures on record — nothing to correct." });
            }
            else
            {
                qtyDelta = dto.Delta;
                valueDelta = Money(dto.ValueDelta ?? 0m);
                actualValueDelta = Money(dto.ActualValueDelta ?? 0m);

                if (qtyDelta == 0m && valueDelta == 0m && actualValueDelta == 0m)
                    return BadRequest(new { error = "Give a quantity change, a value change, an actual-cost change, or some combination." });

                if (qtyDelta > 0m && dto.UnitCostExcludingTax is > 0m)
                    unitCost = dto.UnitCostExcludingTax.Value;

                if (qtyDelta > 0m && dto.ActualUnitCostExcludingTax is > 0m)
                    actualUnitCost = dto.ActualUnitCostExcludingTax.Value;
            }

            var tracking = await _stock.IsTrackingEnabledAsync(dto.CompanyId);

            // A negative quantity change cannot drive on-hand below zero. A
            // tracking-disabled company still bypasses this: its dashboard is
            // allowed to be half-set until the flag goes on.
            if (qtyDelta < 0m && tracking && current.Quantity + qtyDelta < 0m)
            {
                return BadRequest(new
                {
                    error = $"Adjustment would drive on-hand to {current.Quantity + qtyDelta} "
                          + $"(current {current.Quantity}). Increase the on-hand first, or reduce the decrease."
                });
            }

            // Nor may a value change drive the stock value below zero. The floor
            // is measured where the quantity movement leaves the pool: units
            // added at the running cost bring money in, and the change that
            // takes it back off is larger than the value held before them. A
            // count raised from 330 to 1,000 at an unchanged value was refused
            // while it ended exactly where it started.
            if (valueDelta < 0m && valueAfterMovement + valueDelta < -0.005m)
            {
                return BadRequest(new
                {
                    error = $"That would take the stock value below zero (currently "
                          + $"{current.ValueExcludingTax:N2}). Reduce the decrease."
                });
            }

            // Same floor on the actual-cost pool, independently.
            if (actualValueDelta < 0m && actualAfterMovement + actualValueDelta < -0.005m)
            {
                return BadRequest(new
                {
                    error = $"That would take the actual cost below zero (currently "
                          + $"{current.ActualValueExcludingTax:N2}). Reduce the decrease."
                });
            }

            // Every adjustment says why (2026-12-08: 33 of 71 hand adjustments
            // on the importer carried no note, and nobody could say later what
            // they had corrected). A change of stock VALUE dated in a later
            // month than the item's last stock-sheet match is also confirmed: a
            // correction to that sheet belongs on its date, or the sheet's month
            // stays wrong (AY, 4 Dec 2026: an October value fixed in December).
            if (string.IsNullOrWhiteSpace(dto.Notes))
                return BadRequest(new { error = "Say why the stock changes (Notes)." });
            if (valueDelta != 0m)
            {
                if (!dto.ConfirmAfterStockSheet)
                {
                    var match = await _context.StockRestatementLines.AsNoTracking()
                        .Where(l => l.CompanyId == dto.CompanyId && l.ItemTypeId == dto.ItemTypeId && l.SourceFile != null)
                        .Select(l => new { l.StockMovement.MovementDate, l.StockMovementId, l.SourceFile })
                        .OrderByDescending(x => x.MovementDate).ThenByDescending(x => x.StockMovementId).FirstOrDefaultAsync();
                    if (match != null && StockSheetDates.MonthEnd(dto.MovementDate) > StockSheetDates.MonthEnd(match.MovementDate))
                        return Conflict(new
                        {
                            code = "after_stock_sheet",
                            stockSheetDate = match.MovementDate,
                            sourceFile = match.SourceFile,
                            error = $"This item was matched to the stock sheet \"{match.SourceFile}\" on {match.MovementDate:dd-MM-yyyy}. "
                                  + $"If this corrects that sheet, date it {match.MovementDate:dd-MM-yyyy}. Dated {dto.MovementDate:dd-MM-yyyy}, "
                                  + $"it changes {dto.MovementDate:MMMM yyyy} instead; confirm to keep this date.",
                        });
                }
            }

            if (dto.SalesTaxRate is >= 0m and <= 100m)
                rate = Math.Round(dto.SalesTaxRate.Value, 2, MidpointRounding.AwayFromZero);

            var written = new List<string>();
            StockMovement? qtyMove = null;

            // Bypass the IsTrackingEnabled gate by writing directly: an explicit
            // adjustment is the operator's deliberate act, and it should land on
            // the ledger so it shows up as soon as tracking is turned on.
            if (qtyDelta != 0m)
            {
                _context.StockMovements.Add(qtyMove = new StockMovement
                {
                    CompanyId = dto.CompanyId,
                    ItemTypeId = dto.ItemTypeId,
                    Direction = qtyDelta > 0m ? StockMovementDirection.In : StockMovementDirection.Out,
                    Quantity = Math.Abs(qtyDelta),
                    SourceType = StockMovementSourceType.Adjustment,
                    SourceId = null,
                    MovementDate = dto.MovementDate.Date,
                    Notes = dto.Notes,
                    IsValuationCorrection = dto.IsValuationCorrection,
                    // Only an increase can state a cost. Stock leaving is always
                    // costed at the running average — see StockValuation.
                    UnitCostExcludingTax = qtyDelta > 0m && unitCost is > 0m
                        ? Math.Round(unitCost.Value, 4, MidpointRounding.AwayFromZero)
                        : null,
                    SalesTaxRate = qtyDelta > 0m && unitCost is > 0m ? rate : null,
                    // Actual-cost mirror of UnitCostExcludingTax above, under the
                    // identical contract: only an increase may state one, and
                    // only when a positive figure was actually given — stock
                    // leaving is always costed at the running ACTUAL average,
                    // never a stated figure (same invariant, own pool).
                    ActualUnitCostExcludingTax = qtyDelta > 0m && actualUnitCost is > 0m
                        ? Math.Round(actualUnitCost.Value, 4, MidpointRounding.AwayFromZero)
                        : null,
                    CreatedAt = DateTime.UtcNow,
                });
                written.Add(qtyDelta > 0m
                    ? $"quantity up {Math.Abs(qtyDelta):0.####}"
                    : $"quantity down {Math.Abs(qtyDelta):0.####}");
            }

            // A value-only (or actual-cost-only) correction: no goods moved, so
            // it is a revaluation row with zero quantity carrying the signed
            // money. The two pools are corrected independently — this row may
            // carry either delta, both, or neither (falling through to the rate
            // -only case below).
            if (valueDelta != 0m || actualValueDelta != 0m
                || (qtyDelta == 0m && rate.HasValue && rate != current.SalesTaxRate))
            {
                _context.StockMovements.Add(new StockMovement
                {
                    CompanyId = dto.CompanyId,
                    ItemTypeId = dto.ItemTypeId,
                    // The enum has no "neither" and the row carries no quantity,
                    // so the direction simply records which way the money went —
                    // the selling delta when it moved, else the actual delta, so
                    // an actual-only correction is not mislabelled by a zero
                    // selling delta that never changed.
                    Direction = (valueDelta != 0m ? valueDelta : actualValueDelta) >= 0m
                        ? StockMovementDirection.In : StockMovementDirection.Out,
                    Quantity = 0m,
                    SourceType = StockMovementSourceType.Revaluation,
                    SourceId = null,
                    MovementDate = dto.MovementDate.Date,
                    Notes = dto.Notes,
                    IsValuationCorrection = dto.IsValuationCorrection,
                    ValueAdjustmentExcludingTax = valueDelta,
                    ActualValueAdjustmentExcludingTax = actualValueDelta,
                    SalesTaxRate = rate,
                    CreatedAt = DateTime.UtcNow,
                });
                if (valueDelta != 0m)
                    written.Add($"value {(valueDelta > 0m ? "up" : "down")} {Math.Abs(valueDelta):N2}");
                if (actualValueDelta != 0m)
                    written.Add($"actual cost {(actualValueDelta > 0m ? "up" : "down")} {Math.Abs(actualValueDelta):N2}");
                if (valueDelta == 0m && actualValueDelta == 0m)
                    written.Add($"rate set to {rate:0.##}%");
            }

            if (written.Count == 0)
                return BadRequest(new { error = "Nothing to record." });

            // One transaction around the movements AND their audit record. The
            // record has to state the position the walk actually reached, and
            // that can only be read back after the movements are persisted --
            // so this is two SaveChanges, which is exactly the multi-step write
            // CLAUDE.md 4 says to wrap. Predicting the after-position instead
            // would put a figure in the history that no query can reproduce.
            // Joins a caller's transaction when there is one (Reconcile to sheet
            // runs adjustments and the restatement as ONE unit); otherwise its own.
            await using var costTx = _context.Database.CurrentTransaction == null
                ? await _context.Database.BeginTransactionAsync() : null;
            await _context.SaveChangesAsync();
            // Fix the adjustment at the value it moved today: a month's
            // invoices are typed in the next month and would re-cost it.
            if (qtyMove != null)
            {
                await AdjustmentValueLock.LockAsSavedAsync(_context, qtyMove);
                await _context.SaveChangesAsync();
            }

            var after = await CurrentPositionAsync(dto.CompanyId, dto.ItemTypeId);

            await _costAudit.RecordAsync(
                dto.CompanyId, dto.ItemTypeId, null, CurrentUserId,
                StockCostChangeSources.StockAdjustment, mode,
                new StockFigures(current.Quantity, current.ActualValueExcludingTax, current.ValueExcludingTax),
                new StockFigures(after.Quantity, after.ActualValueExcludingTax, after.ValueExcludingTax),
                note: string.IsNullOrWhiteSpace(dto.Notes)
                    ? "Stock adjustment: " + string.Join(", ", written) + "."
                    : "Stock adjustment: " + string.Join(", ", written) + $". {dto.Notes}");
            await _context.SaveChangesAsync();

            // An adjustment or revaluation changes what stock is worth, so the
            // Inventory account has to follow it or it drifts above the walk.
            // Inside the transaction, so a rollback takes the entry with it.
            await _stock.RepostInventoryPeriodsAsync(dto.CompanyId, dto.MovementDate.Date);

            if (costTx != null) await costTx.CommitAsync();

            return Ok(new
            {
                message = "Adjustment recorded: " + string.Join(", ", written) + ".",
                quantity = after.Quantity,
                valueExcludingTax = after.ValueExcludingTax,
                salesTaxRate = after.SalesTaxRate,
                salesTax = after.SalesTax,
                valueIncludingTax = after.ValueIncludingTax,
                // Actual-cost pool, from the SAME position the response above
                // already reads — so the dialog's post-save figures can show
                // the resulting margin without a second round trip.
                actualCostExcludingTax = after.ActualValueExcludingTax,
                actualUnitCost = Math.Round(after.ActualUnitCost, 4, MidpointRounding.AwayFromZero),
                margin = after.Margin,
            });
        }

        /// <summary>
        /// Where one item stands right now — quantity and money — through the
        /// same weighted-average walk the dashboard uses, so an adjustment is
        /// measured against exactly what the operator can see.
        /// </summary>
        private async Task<StockValuation.Position> CurrentPositionAsync(int companyId, int itemTypeId)
        {
            // Delegates: the valuation walk lives in the stock service so the
            // dashboard, an adjustment and the bill form all read one figure.
            var byItem = await _stock.GetValuationsAsync(companyId, new[] { itemTypeId });
            return byItem.TryGetValue(itemTypeId, out var p) ? p : default;
        }

        /// <summary>
        /// Where one item's value and landed cost would stand after a quantity
        /// movement recorded now -- by running the company's own costing walk
        /// with that movement appended, so FIFO by GD predicts exactly what the
        /// walk will then do. Company-wide: adjustments are refused to
        /// division-restricted users, so there is no scope to apply.
        /// </summary>
        private async Task<(decimal Value, decimal Actual)> PredictAfterMovementAsync(
            int companyId, int itemTypeId, decimal qtyDelta, decimal? unitCost, decimal? actualUnitCost,
            DateTime movementDate)
        {
            var p = await AdjustmentValueLock.WalkItemAsync(_context, companyId, itemTypeId, null, new StockMovement
            {
                Id = int.MaxValue,
                CompanyId = companyId,
                ItemTypeId = itemTypeId,
                Direction = qtyDelta > 0m ? StockMovementDirection.In : StockMovementDirection.Out,
                Quantity = Math.Abs(qtyDelta),
                SourceType = StockMovementSourceType.Adjustment,
                MovementDate = movementDate,
                UnitCostExcludingTax = qtyDelta > 0m ? unitCost : null,
                ActualUnitCostExcludingTax = qtyDelta > 0m ? actualUnitCost : null,
            }, null);
            return (p.ValueExcludingTax, p.ActualValueExcludingTax);
        }

        private static decimal Money(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
        private static decimal Round4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);

        /// <summary>
        /// Inventory summary (V2 derived read model): one row per item type with
        /// OnHand / Committed / ToDeliver / Delivered / Available / Incoming,
        /// computed live from documents. Backs the central inventory summary on
        /// the Item Types screen and the stock dashboard buckets.
        /// </summary>
        [HttpGet("company/{companyId}/summary")]
        [HasPermission("stock.dashboard.view")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<InventoryBucketRow>>> GetInventorySummary(int companyId)
        {
            // Division RBAC scope (policy D1) — same shape the on-hand grid uses.
            var divScope = await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId);
            var rows = await _inventory.GetBucketsAsync(companyId, null, divScope);
            return Ok(rows);
        }

        /// <summary>
        /// Switch a company between inventory tracking versions:
        /// 1 = V1 legacy (only HS-coded item types tracked) and 2 = V2
        /// (all item types are inventory; HS code is FBR metadata only).
        /// Reversible and audited — safe because the derived read model
        /// persists no bucket snapshots, so a flip requires no data migration
        /// or cleanup (Q8). Gated by stock.policy.manage (admin).
        /// </summary>
        /// <summary>How this company values stock: WeightedAverage or GdFifo.</summary>
        [HttpGet("company/{companyId}/costing-method")]
        [HasPermission("stock.dashboard.view")]
        [AuthorizeCompany]
        public async Task<IActionResult> GetCostingMethod(int companyId)
            => Ok(new { companyId, method = await StockCostingMethod.GetAsync(_context, companyId) });

        /// <summary>
        /// What switching method would do to this company's figures, item by
        /// item: the weighted-average position beside the FIFO-by-GD one. Reads
        /// only -- nothing is stored -- so it is safe to ask before switching.
        /// </summary>
        [HttpGet("company/{companyId}/costing-compare")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> CompareCostingMethods(int companyId)
        {
            var openings = await _context.OpeningStockBalances.AsNoTracking()
                .Where(o => o.CompanyId == companyId)
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new
                {
                    ItemTypeId = g.Key,
                    Qty = g.Sum(o => o.Quantity),
                    Value = g.Sum(o => o.ValueExcludingTax),
                    ActualCost = g.Sum(o => o.ActualCostExcludingTax),
                    Rate = g.Max(o => o.SalesTaxRate),
                })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x);
            var byItem = (await _context.StockMovements.AsNoTracking()
                    .Where(m => m.CompanyId == companyId).ToListAsync())
                .GroupBy(m => m.ItemTypeId).ToDictionary(g => g.Key, g => g.ToList());
            var ids = openings.Keys.Union(byItem.Keys).Distinct().ToList();
            var names = await _context.ItemTypes.AsNoTracking()
                .Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Name, i.HSCode })
                .ToDictionaryAsync(i => i.Id);

            // FIFO books are built directly: the compare is asked BEFORE the
            // company is switched, when LoadAsync would answer weighted average.
            var fifo = await StockCosting.LoadForCompareAsync(_context, companyId, ids);
            var items = new List<object>();
            decimal waValue = 0m, fifoValue = 0m, waOut = 0m, fifoOut = 0m, waActual = 0m, fifoActual = 0m;
            foreach (var id in ids)
            {
                var open = openings.GetValueOrDefault(id);
                var moves = byItem.GetValueOrDefault(id) ?? new List<StockMovement>();
                var wa = StockValuation.Compute(open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m,
                    open?.Rate ?? 0m, moves);
                var fr = fifo.Detailed(id, open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m,
                    open?.Rate ?? 0m, moves);
                var f = fr.Position;
                waValue += wa.ValueExcludingTax; fifoValue += f.ValueExcludingTax;
                waOut += wa.ValueOut; fifoOut += f.ValueOut;
                waActual += wa.ActualValueExcludingTax; fifoActual += f.ActualValueExcludingTax;
                if (wa.Quantity != f.Quantity || wa.ValueExcludingTax != f.ValueExcludingTax
                    || wa.ActualValueExcludingTax != f.ActualValueExcludingTax)
                {
                    names.TryGetValue(id, out var n);
                    items.Add(new
                    {
                        itemTypeId = id,
                        itemTypeName = n?.Name,
                        hsCode = n?.HSCode,
                        quantity = wa.Quantity,
                        fifoQuantity = f.Quantity,
                        weightedAverageValue = wa.ValueExcludingTax,
                        fifoValue = f.ValueExcludingTax,
                        weightedAverageActual = wa.ActualValueExcludingTax,
                        fifoActual = f.ActualValueExcludingTax,
                        weightedAverageValueOut = wa.ValueOut,
                        fifoValueOut = f.ValueOut,
                        gdPools = fr.Pools.Count(p => p.GdNumber != null),
                        shortfallQuantity = fr.ShortfallQuantity,
                    });
                }
            }
            return Ok(new
            {
                companyId,
                method = await StockCostingMethod.GetAsync(_context, companyId),
                itemCount = ids.Count,
                changedItemCount = items.Count,
                weightedAverageValue = Money(waValue),
                fifoValue = Money(fifoValue),
                weightedAverageValueOut = Money(waOut),
                fifoValueOut = Money(fifoOut),
                weightedAverageActual = Money(waActual),
                fifoActual = Money(fifoActual),
                items,
            });
        }

        public record SetCostingMethodRequest(string Method);

        /// <summary>
        /// Switch how this company values stock. Reversible: both methods are
        /// derived from the same movements, so nothing stored changes -- except
        /// the monthly cost-of-goods relief, which is re-posted on the new basis
        /// (the same rebuild an opening-stock import runs).
        /// </summary>
        [HttpPut("company/{companyId}/costing-method")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> SetCostingMethod(int companyId, [FromBody] SetCostingMethodRequest req)
        {
            var method = req?.Method switch
            {
                var m when string.Equals(m, StockCostingMethod.GdFifo, StringComparison.OrdinalIgnoreCase)
                    => StockCostingMethod.GdFifo,
                var m when string.Equals(m, StockCostingMethod.WeightedAverage, StringComparison.OrdinalIgnoreCase)
                    => StockCostingMethod.WeightedAverage,
                _ => null,
            };
            if (method == null)
                return BadRequest(new { error = "Method must be WeightedAverage or GdFifo." });
            if (!await _context.Companies.AnyAsync(c => c.Id == companyId)) return NotFound();

            var previous = await StockCostingMethod.GetAsync(_context, companyId);
            if (previous == method) return Ok(new { companyId, method, changed = false });

            // FIFO BY GD IS ONE-WAY (maintainer's decision, 2026-09-28). A company
            // holding stock on FIFO never goes back to the weighted average: its
            // GD attribution, restatements and posted cost of goods are built on
            // FIFO. Only a company that has never held stock -- no opening, no
            // movement, so nothing to re-value -- may still choose the average.
            if (previous == StockCostingMethod.GdFifo && method == StockCostingMethod.WeightedAverage
                && (await _context.OpeningStockBalances.AnyAsync(o => o.CompanyId == companyId)
                    || await _context.StockMovements.AnyAsync(m => m.CompanyId == companyId)))
                return BadRequest(new
                {
                    error = "This company values stock FIFO by GD and cannot be moved back to the weighted average."
                });

            await StockCostingMethod.SetAsync(_context, companyId, method, CurrentUserId);

            // Cost of goods sold already posted was worked out on the old
            // basis; re-post it on the new one so the ledger keeps agreeing with
            // the stock screen. Respects the GL lock date like every rebuild.
            await _posting.PostInventoryPeriodsAsync(companyId, null);

            await _audit.LogAsync(new AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Information",
                UserName = User.Identity?.Name,
                HttpMethod = "PUT",
                RequestPath = $"/api/stock/company/{companyId}/costing-method",
                StatusCode = 200,
                ExceptionType = "STOCK_COSTING_METHOD_CHANGE",
                Message = $"Stock costing method changed {previous} → {method} for company {companyId}",
                CompanyId = companyId,
            });
            return Ok(new { companyId, method, changed = true, previous });
        }

        /// <summary>
        /// Restate items to a stock sheet's GD lines under FIFO by GD (CLAUDE.md
        /// 5b-17): from today each listed item holds exactly those lines, so its
        /// value and every GD's balance equal the sheet. Quantity never moves --
        /// an item whose sheet quantity is not its on-hand is refused. Preview
        /// unless <c>Commit</c>; a commit writes one value-only movement per item
        /// (which also lands the weighted average on the sheet's value), its
        /// lines, re-posts the month's COGS relief, and is audited.
        /// </summary>
        [HttpPost("company/{companyId}/fifo-restatement")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<FifoRestatementResultDto>> RestateFifo(
            int companyId, [FromBody] FifoRestatementRequestDto req)
        {
            try { return Ok(await _restatements.RestateAsync(companyId, CurrentUserId, User.Identity?.Name, req)); }
            catch (StockRestatementRefusedException ex) { return StatusCode(ex.Status, new { error = ex.Message, message = ex.Message }); }
        }

        /// <summary>
        /// Reconcile to my stock sheet -- PLAN (writes nothing). Takes the sheet's
        /// rows as the opening-stock layout reader returned them, matches each to
        /// an item, and says per item what Apply would do: a quantity correction
        /// where the sheet's counted quantity differs, and the GD lines the item
        /// will hold. See <see cref="StockSheetReconciler"/>.
        /// </summary>
        [HttpPost("company/{companyId}/reconcile/plan")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockReconcilePlanDto>> PlanReconcile(
            int companyId, [FromBody] StockReconcileRequestDto req)
        {
            var (error, plan) = await BuildReconcilePlanAsync(companyId, req);
            return error ?? Ok(plan);
        }

        /// <summary>
        /// Reconcile to my stock sheet -- APPLY. Re-plans from the rows (never
        /// trusts a plan from the client), then in ONE transaction: each chosen
        /// quantity correction as a dated adjustment, then the FIFO restatement
        /// to the sheet's GD lines. All or nothing.
        /// </summary>
        [HttpPost("company/{companyId}/reconcile/apply")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockReconcilePlanDto>> ApplyReconcile(
            int companyId, [FromBody] StockReconcileRequestDto req)
        {
            if (req != null) req.UseSheetQuantityItemTypeIds ??= new List<int>();
            var (error, plan) = await BuildReconcilePlanAsync(companyId, req!);
            if (error != null) return error;
            if (!plan!.CanApply)
                return BadRequest(new { message = "Resolve every highlighted row and item first.", plan });
            var adjust = plan.Items.Where(i => i.UseSheetQuantity && Math.Abs(i.SheetQuantity - i.OnHand) > 0.00005m).ToList();
            if (adjust.Count > 0 && !await _permission.HasPermissionAsync(CurrentUserId, "stock.adjust.create"))
                return StatusCode(403, new { message = "Correcting quantities needs the stock adjustment permission." });

            var file = string.IsNullOrWhiteSpace(req!.SourceFile) ? "stock sheet" : Path.GetFileName(req.SourceFile.Trim());
            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                foreach (var item in adjust)
                {
                    // The change is measured AS AT the sheet's date: item.OnHand is
                    // the walk's quantity on that day. "Set" would measure it
                    // against today, so stock moved since (Pak Trade, 3 Dec 2026:
                    // +641 after the October sheet) would land in the month-end
                    // figure. The restatement below then sets the value.
                    var r = await AdjustStock(new CreateStockAdjustmentDto
                    {
                        CompanyId = companyId,
                        ItemTypeId = item.ItemTypeId,
                        Mode = StockAdjustmentModes.Delta,
                        Delta = Math.Round(item.SheetQuantity - item.OnHand, 4, MidpointRounding.AwayFromZero),
                        MovementDate = plan.AsOf,
                        Notes = $"Reconciled to {file}",
                        IsValuationCorrection = req.QuantityDifferencesAreCorrections,
                        ConfirmAfterStockSheet = true,
                    });
                    if (r is not OkObjectResult)
                        throw new InvalidOperationException($"The quantity of \"{item.ItemTypeName}\" could not be corrected: {DescribeResult(r)}.");
                }
                var restate = new FifoRestatementRequestDto
                {
                    SourceFile = file,
                    Commit = true,
                    AsOf = plan.AsOf,
                    Lines = plan.Items.Where(i => i.Error == null).SelectMany(i => i.Lines.Select(l => new FifoRestatementLineDto
                    {
                        ItemTypeId = i.ItemTypeId,
                        GdNumber = l.GdNumber,
                        GdDate = l.GdDate,
                        ClaimMonth = l.ClaimMonth is { } cm ? new DateTime(cm.Year, cm.Month, 1) : null,
                        SourceRow = l.SourceRow,
                        Description = l.Description,
                        Quantity = l.Quantity,
                        ValueExcludingTax = l.ValueExcludingTax,
                        SalesTaxRate = l.SalesTaxRate,
                    })).ToList(),
                };
                var rr = await RestateFifo(companyId, restate);
                var res = (rr.Result as OkObjectResult)?.Value as FifoRestatementResultDto ?? rr.Value;
                if (res == null || !res.Committed)
                    throw new InvalidOperationException("The GD lines could not be restated: "
                        + (res == null ? DescribeResult(rr.Result)
                           : string.Join("; ", res.Items.Where(i => i.Error != null).Select(i => $"{i.ItemTypeName}: {i.Error}"))) + ".");
                await tx.CommitAsync();
            }
            catch (InvalidOperationException ex)
            {
                await tx.RollbackAsync();
                return BadRequest(new { message = ex.Message + " Nothing was changed." });
            }
            plan.Applied = true;
            plan.Messages.Add($"{adjust.Count} quantity correction(s) and {plan.Items.Count(i => i.Error == null)} item(s) restated to the sheet.");
            await _audit.LogAsync(new AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Information",
                UserName = User.Identity?.Name,
                HttpMethod = "POST",
                RequestPath = $"/api/stock/company/{companyId}/reconcile/apply",
                StatusCode = 200,
                ExceptionType = "STOCK_RECONCILE_APPLY",
                // Each is its own action: never folded into an earlier row by
                // the 24h dedup (built for error floods).
                Fingerprint = Guid.NewGuid().ToString("N"),
                Message = $"Reconciled company {companyId} to {file} as at {plan.AsOf:yyyy-MM-dd}: " +
                          $"{adjust.Count} quantity correction(s), {plan.Items.Count(i => i.Error == null)} item(s) restated",
                CompanyId = companyId,
            });
            return Ok(plan);
        }

        /// <summary>
        /// Items whose latest stock-sheet match is missing a GD entered after it
        /// but dated on or before it AND whose value that leaves wrong
        /// (Helpers.BackdatedGdRestatement). An item the walk already values
        /// right is not listed. Read only.
        /// </summary>
        [HttpGet("company/{companyId}/backdated-gds")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<BackdatedGdItemDto>>> GetBackdatedGds(int companyId)
        {
            LateGdPlan plan;
            try { plan = await _restatements.PlanLateGdsAsync(companyId, CurrentUserId); }
            catch (StockRestatementRefusedException ex) { return StatusCode(ex.Status, new { error = ex.Message, message = ex.Message }); }
            return Ok(plan.Affected.Select(a => new BackdatedGdItemDto
            {
                ItemTypeId = a.ItemTypeId,
                ItemTypeName = plan.Items.FirstOrDefault(i => i.ItemTypeId == a.ItemTypeId)?.ItemTypeName ?? "",
                MatchedOn = a.Restatement.Date,
                AfterValueCorrection = !a.Restatement.IsSheetMatch,
                Lines = a.Lines.Select(l => new BackdatedGdLineDto
                {
                    GdNumber = l.GdNumber,
                    GdDate = l.GdDate,
                    Quantity = l.Quantity,
                    ValueExcludingTax = l.ValueExcludingTax,
                }).ToList(),
            }).OrderBy(x => x.ItemTypeName).ToList());
        }

        /// <summary>
        /// "Add these GDs to the last stock-sheet match": restates every listed
        /// item again ON THE MATCH DATE with that match's lines plus the late GD
        /// lines, through the ordinary restatement (same checks, same audit).
        /// Preview unless Commit; all items in one transaction. Quantity never
        /// moves.
        /// </summary>
        [HttpPost("company/{companyId}/backdated-gds/restate")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<BackdatedGdRestateResultDto>> RestateBackdatedGds(
            int companyId, [FromBody] BackdatedGdRestateRequestDto? req)
        {
            try { return Ok(await _restatements.RestateLateGdsAsync(companyId, CurrentUserId, User.Identity?.Name, req?.Commit == true)); }
            catch (StockRestatementRefusedException ex) { return StatusCode(ex.Status, new { error = ex.Message, message = ex.Message }); }
        }

        private static string DescribeResult(IActionResult? r) => r switch
        {
            ObjectResult o => System.Text.Json.JsonSerializer.Serialize(o.Value),
            null => "no answer",
            _ => r.GetType().Name,
        };

        /// <summary>The books as the planner needs them: every item with stock,
        /// its on-hand and value, and its FIFO GD pools.</summary>
        private async Task<(ActionResult? Error, StockReconcilePlanDto? Plan)> BuildReconcilePlanAsync(
            int companyId, StockReconcileRequestDto req)
        {
            if (req?.Rows == null || req.Rows.Count == 0)
                return (BadRequest(new { message = "Upload the stock sheet first." }), null);
            if (req.Rows.Count > 5000)
                return (BadRequest(new { message = "Too many rows for one reconciliation." }), null);
            if (req.AsOf == default)
                return (BadRequest(new { message = "Choose the date the sheet describes." }), null);
            if (!await StockCostingMethod.IsGdFifoAsync(_context, companyId))
                return (BadRequest(new { message = "Reconciling to GD lines needs FIFO-by-GD costing." }), null);
            if (await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId) != null)
                return (StatusCode(403, new { message = "Reconciling stock needs access to every division." }), null);

            if (req.AsOf.Date > PakistanClock.Today)
                return (BadRequest(new { message = "The sheet's date is in the future." }), null);
            if (!req.IsStockCount && req.AsOf.Date != StockSheetDates.MonthEnd(req.AsOf))
                return (BadRequest(new { message = StockSheetDates.NotMonthEndMessage(req.AsOf) }), null);
            var (rows, _) = await BuildOnHandAsync(companyId, withMovements: false);
            var ids = rows.Select(r => r.ItemTypeId).ToList();
            // The books as they stood on the sheet's date -- the same cut the
            // restatement Apply writes is dated at.
            var fifo = (await FifoResultsBeforeAsync(companyId, ids, req.AsOf.Date.AddDays(1)))?.Results
                       ?? new Dictionary<int, GdFifoValuation.Result>();
            var lotHs = await _context.OpeningStockLots.AsNoTracking()
                .Where(l => l.OpeningStockBalance.CompanyId == companyId)
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);
            var lineHs = await _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ImportConsignment.CompanyId == companyId)
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);

            var items = rows.Select(r =>
            {
                fifo.TryGetValue(r.ItemTypeId, out var res);
                var all = res?.Pools ?? new List<GdFifoValuation.Pool>();
                var pools = all.Where(p => p.Quantity > 0m || p.Value != 0m).Select(p =>
                    new StockSheetReconciler.Pool(p.GdNumber,
                        p.LotId is int lid && lotHs.TryGetValue(lid, out var lh) ? lh
                        : p.ConsignmentLineId is int cid && lineHs.TryGetValue(cid, out var ch) ? ch : r.HSCode,
                        p.Quantity, p.Value)).ToList();
                var names = all.Select(p => p.Description ?? "").Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return new StockSheetReconciler.Item(r.ItemTypeId, r.ItemTypeName, r.HSCode, r.UOM,
                    res?.Position.Quantity ?? 0m, res?.Position.ValueExcludingTax ?? 0m, pools, names);
            }).ToList();

            // The GD lines as the books recorded them, to catch a sheet that
            // values a GD differently (AY, Oct 2026).
            var recorded = await _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ImportConsignment.CompanyId == companyId && l.Quantity > 0m)
                .Select(l => new StockSheetReconciler.RecordedGdLine(l.ImportConsignment.GdNumber, l.HsCode,
                    l.DescriptionOnSheet, l.Quantity, l.SellingValueExcludingTax))
                .ToListAsync();
            var plan = StockSheetReconciler.Plan(req, items, recorded);

            // A month reconciled already: say to which sheet, and make the
            // operator confirm this one replaces it.
            var asOf = req.AsOf.Date;
            plan.EarlierReconciles = await _context.StockRestatementLines.AsNoTracking()
                .Where(l => l.CompanyId == companyId && l.StockMovement.MovementDate == asOf && l.SourceFile != null)
                .GroupBy(l => new { l.SourceFile, l.StockMovement.CreatedAt })
                .Select(g => new StockReconcileEarlierDto
                {
                    SourceFile = g.Key.SourceFile,
                    EnteredAt = g.Key.CreatedAt,
                    ItemCount = g.Select(x => x.ItemTypeId).Distinct().Count(),
                })
                .ToListAsync();
            plan.EarlierReconciles = plan.EarlierReconciles
                .GroupBy(e => e.SourceFile)
                .Select(g => new StockReconcileEarlierDto
                {
                    SourceFile = g.Key,
                    EnteredAt = g.Min(x => x.EnteredAt),
                    ItemCount = g.Sum(x => x.ItemCount),
                })
                .OrderBy(e => e.EnteredAt).ToList();
            if (plan.EarlierReconciles.Count > 0 && !req.ReplaceEarlierReconcile)
            {
                plan.CanApply = false;
                plan.Messages.Add($"{asOf:dd-MM-yyyy} was already reconciled to "
                    + string.Join(", ", plan.EarlierReconciles.Select(e => $"\"{e.SourceFile}\" ({e.EnteredAt:dd-MM-yyyy})"))
                    + ". Confirm this sheet replaces it: every item on this sheet takes this sheet's values.");
            }

            // The hand adjustments entered since the last reconcile, so the
            // operator sees what this sheet is about to overwrite (2026-12-08:
            // 71 of them between the importer's monthly reconciles, 33 unexplained).
            var last = await _context.StockRestatementLines.AsNoTracking()
                .Where(l => l.CompanyId == companyId && l.SourceFile != null)
                .OrderByDescending(l => l.StockMovementId)
                .Select(l => new { l.StockMovementId, l.StockMovement.CreatedAt })
                .FirstOrDefaultAsync();
            plan.LastReconciledAt = last?.CreatedAt;
            var sinceId = last?.StockMovementId ?? 0;
            var onSheet = plan.Items.Select(i => i.ItemTypeId).ToHashSet();
            var itemNames = rows.ToDictionary(r => r.ItemTypeId, r => r.ItemTypeName);
            plan.AdjustmentsSinceLastReconcile = (await _context.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && m.Id > sinceId
                    && (m.SourceType == StockMovementSourceType.Adjustment
                        || (m.SourceType == StockMovementSourceType.Revaluation
                            && !_context.StockRestatementLines.Any(l => l.StockMovementId == m.Id))))
                .OrderBy(m => m.Id)
                .ToListAsync())
                .Select(m => new StockReconcileAdjustmentDto
                {
                    MovementId = m.Id,
                    ItemTypeId = m.ItemTypeId,
                    ItemTypeName = itemNames.GetValueOrDefault(m.ItemTypeId) ?? $"item #{m.ItemTypeId}",
                    MovementDate = m.MovementDate,
                    EnteredAt = m.CreatedAt,
                    Quantity = m.Direction == StockMovementDirection.Out ? -m.Quantity : m.Quantity,
                    ValueChangeExcludingTax = m.ValueAdjustmentExcludingTax ?? 0m,
                    Notes = m.Notes,
                    OnThisSheet = onSheet.Contains(m.ItemTypeId),
                }).ToList();
            return (null, plan);
        }

        /// <summary>The GD lines an item holds now (its FIFO pools), for the
        /// merged-item split tool.</summary>
        [HttpGet("company/{companyId}/split/lines")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<StockSplitLineDto>>> GetSplitLines(int companyId, [FromQuery] int itemTypeId)
        {
            var pools = await SplitPoolsAsync(companyId, itemTypeId);
            if (pools == null) return BadRequest(new { message = "Splitting by GD line needs FIFO-by-GD costing." });
            return Ok(pools);
        }

        /// <summary>The items whose stock sits on GD lines of more than one
        /// product (2026-12-08), most value first: a sale from such an item
        /// draws whichever product's GD comes first, at that product's cost.
        /// Read-only; the split itself stays the operator's.</summary>
        [HttpGet("company/{companyId}/split/candidates")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<StockSplitCandidateDto>>> GetSplitCandidates(int companyId)
        {
            if (!await StockCostingMethod.IsGdFifoAsync(_context, companyId))
                return BadRequest(new { message = "Splitting by GD line needs FIFO-by-GD costing." });
            var ids = await _context.OpeningStockBalances.AsNoTracking().Where(o => o.CompanyId == companyId).Select(o => o.ItemTypeId)
                .Union(_context.StockMovements.AsNoTracking().Where(m => m.CompanyId == companyId).Select(m => m.ItemTypeId))
                .ToListAsync();
            var fifo = await FifoResultsAsync(companyId, ids) ?? new();
            var names = await _context.ItemTypes.AsNoTracking().Where(i => ids.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Name);
            var own = await CompanyItemNames.ForCompanyAsync(_context, companyId, ids);
            var list = new List<StockSplitCandidateDto>();
            foreach (var (id, res) in fifo)
            {
                var held = res.Pools.Where(p => p.Quantity > 0.00005m).ToList();
                var groups = ProductNameMatch.Group(held.Select(p => p.Description).ToList());
                var products = groups.Select((g, i) => (g, i)).Where(x => x.g >= 0).GroupBy(x => x.g)
                    .Select(g => held[g.First().i].Description!.Trim()).ToList();
                if (products.Count < 2) continue;
                list.Add(new StockSplitCandidateDto
                {
                    ItemTypeId = id,
                    ItemTypeName = CompanyItemNames.Pick(own, id, names.GetValueOrDefault(id) ?? $"item #{id}"),
                    Products = products,
                    Quantity = held.Sum(p => p.Quantity),
                    ValueExcludingTax = Money(held.Sum(p => p.Value)),
                });
            }
            return Ok(list.OrderByDescending(c => c.ValueExcludingTax).ToList());
        }

        /// <summary>
        /// Split a merged item (2026-10-03, maintainer's decision: operator-driven).
        /// The chosen GD lines -- with their quantity, value, landed cost, GD,
        /// date and claim month -- move to another item, existing or new. In ONE
        /// transaction: a dated adjustment out of the source and into the target
        /// (so quantities and the ledger follow), then a FIFO restatement of both
        /// so each holds exactly its GD lines. Past sales stay on the source.
        /// </summary>
        [HttpPost("company/{companyId}/split")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<StockSplitResultDto>> SplitItem(int companyId, [FromBody] StockSplitRequestDto req)
        {
            if (req == null || req.SourceItemTypeId <= 0 || req.PoolKeys == null || req.PoolKeys.Count == 0)
                return BadRequest(new { message = "Choose the item and the GD lines to move." });
            if (req.TargetItemTypeId == req.SourceItemTypeId)
                return BadRequest(new { message = "Move the lines to a different item." });
            if (await _divisionAccess.GetAccessibleDivisionIdsAsync(CurrentUserId, companyId) != null)
                return StatusCode(403, new { message = "Splitting stock needs access to every division." });
            if (!await _permission.HasPermissionAsync(CurrentUserId, "stock.adjust.create"))
                return StatusCode(403, new { message = "Splitting an item needs the stock adjustment permission." });

            var source = await SplitPoolsAsync(companyId, req.SourceItemTypeId);
            if (source == null) return BadRequest(new { message = "Splitting by GD line needs FIFO-by-GD costing." });
            if (source.Count == 0) return BadRequest(new { message = "That item holds no stock to split." });
            var keys = req.PoolKeys.ToHashSet(StringComparer.Ordinal);
            var moving = source.Where(p => keys.Contains(p.PoolKey)).ToList();
            if (moving.Count != keys.Count)
                return BadRequest(new { message = "Some chosen lines no longer exist. Reload and choose again." });
            if (moving.Count == source.Count)
                return BadRequest(new { message = "Leave at least one line on the item -- to move everything, rename the item instead." });

            var srcPos = await CurrentPositionAsync(companyId, req.SourceItemTypeId);
            var srcName = await _context.ItemTypes.AsNoTracking().Where(i => i.Id == req.SourceItemTypeId)
                .Select(i => new { i.Name, i.HSCode, i.UOM }).FirstOrDefaultAsync();
            if (srcName == null) return NotFound(new { message = "Item not found." });

            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                int targetId;
                if (req.TargetItemTypeId is int tid && tid > 0)
                {
                    if (!await ItemTypeMembership.IsVisibleAsync(_context, tid, new[] { companyId }))
                        throw new InvalidOperationException("The target item is not one of this company's items.");
                    targetId = tid;
                }
                else
                {
                    var name = (req.NewItemName ?? "").Trim();
                    if (name.Length == 0) throw new InvalidOperationException("Name the new item, or choose an existing one.");
                    var items = HttpContext.RequestServices.GetRequiredService<IItemTypeService>();
                    var created = await items.CreateAsync(new ItemTypeDto
                    {
                        Name = name.Length <= 300 ? name : name[..300],
                        HSCode = moving.Select(m => m.HsCode).FirstOrDefault(h => !string.IsNullOrWhiteSpace(h)) ?? srcName.HSCode,
                        UOM = string.IsNullOrWhiteSpace(req.NewItemUnit) ? srcName.UOM : req.NewItemUnit!.Trim(),
                        IsFavorite = true,
                    }, companyId);
                    targetId = created.Id;
                }
                var tgtPos = await CurrentPositionAsync(companyId, targetId);
                var target = await SplitPoolsAsync(companyId, targetId) ?? new();

                var mQty = moving.Sum(m => m.Quantity);
                var mVal = Money(moving.Sum(m => m.ValueExcludingTax));
                var mAct = Money(moving.Sum(m => m.ActualValueExcludingTax));
                var note = $"Split {srcName.Name}: {moving.Count} GD line(s) moved";

                foreach (var (item, qty, val, act) in new[]
                {
                    (req.SourceItemTypeId, srcPos.Quantity - mQty, Money(srcPos.ValueExcludingTax - mVal), Money(srcPos.ActualValueExcludingTax - mAct)),
                    (targetId, tgtPos.Quantity + mQty, Money(tgtPos.ValueExcludingTax + mVal), Money(tgtPos.ActualValueExcludingTax + mAct)),
                })
                {
                    var r = await AdjustStock(new CreateStockAdjustmentDto
                    {
                        CompanyId = companyId,
                        ItemTypeId = item,
                        Mode = StockAdjustmentModes.Set,
                        TargetQuantity = qty,
                        TargetValueExcludingTax = val,
                        TargetActualCostExcludingTax = act,
                        MovementDate = PakistanClock.Today,
                        Notes = note,
                        ConfirmAfterStockSheet = true,
                        // Value moves between two items and nets to nil: a
                        // reclassification, never a loss.
                        IsValuationCorrection = true,
                    });
                    if (r is not OkObjectResult)
                        throw new InvalidOperationException("The stock could not be moved: " + DescribeResult(r) + ".");
                }

                FifoRestatementLineDto Line(int itemId, StockSplitLineDto p, int row) => new()
                {
                    ItemTypeId = itemId,
                    SourceRow = row,
                    GdNumber = string.IsNullOrWhiteSpace(p.GdNumber) ? "Opening (no GD)" : p.GdNumber!,
                    GdDate = p.GdDate,
                    ClaimMonth = p.ClaimMonth,
                    Description = p.Description,
                    Quantity = p.Quantity,
                    ValueExcludingTax = p.ValueExcludingTax,
                    SalesTaxRate = p.SalesTaxRate,
                };
                var lines = new List<FifoRestatementLineDto>();
                var n = 1;
                foreach (var p in source.Where(p => !keys.Contains(p.PoolKey))) lines.Add(Line(req.SourceItemTypeId, p, n++));
                foreach (var p in target.Concat(moving)) lines.Add(Line(targetId, p, n++));
                var rr = await RestateFifo(companyId, new FifoRestatementRequestDto
                {
                    SourceFile = $"split of item {req.SourceItemTypeId}",
                    Commit = true,
                    Lines = lines,
                });
                var res = (rr.Result as OkObjectResult)?.Value as FifoRestatementResultDto ?? rr.Value;
                if (res == null || !res.Committed)
                    throw new InvalidOperationException("The GD lines could not be moved: "
                        + (res == null ? DescribeResult(rr.Result)
                           : string.Join("; ", res.Items.Where(i => i.Error != null).Select(i => $"{i.ItemTypeName}: {i.Error}"))) + ".");
                await tx.CommitAsync();

                var targetName = await _context.ItemTypes.AsNoTracking().Where(i => i.Id == targetId).Select(i => i.Name).FirstAsync();
                return Ok(new StockSplitResultDto
                {
                    SourceItemTypeId = req.SourceItemTypeId,
                    TargetItemTypeId = targetId,
                    TargetItemTypeName = targetName,
                    LinesMoved = moving.Count,
                    QuantityMoved = mQty,
                    ValueMoved = mVal,
                });
            }
            catch (InvalidOperationException ex)
            {
                await tx.RollbackAsync();
                return BadRequest(new { message = ex.Message + " Nothing was changed." });
            }
        }

        /// <summary>An item's FIFO pools that hold stock, as split lines; null
        /// when the company is not on FIFO. A shortfall (sold past stock) is not
        /// a line and blocks nothing here -- the restatement clears it.</summary>
        private async Task<List<StockSplitLineDto>?> SplitPoolsAsync(int companyId, int itemTypeId)
        {
            if (!await StockCostingMethod.IsGdFifoAsync(_context, companyId)) return null;
            var fifo = await FifoResultsAsync(companyId, new List<int> { itemTypeId });
            if (fifo == null || !fifo.TryGetValue(itemTypeId, out var res)) return new();
            var itemHs = await _context.ItemTypes.AsNoTracking().Where(i => i.Id == itemTypeId).Select(i => i.HSCode).FirstOrDefaultAsync();
            var lotIds = res.Pools.Where(p => p.LotId != null).Select(p => p.LotId!.Value).ToList();
            var lineIds = res.Pools.Where(p => p.ConsignmentLineId != null).Select(p => p.ConsignmentLineId!.Value).ToList();
            var lotHs = await _context.OpeningStockLots.AsNoTracking().Where(l => lotIds.Contains(l.Id))
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);
            var lineHs = await _context.ImportConsignmentLines.AsNoTracking().Where(l => lineIds.Contains(l.Id))
                .Select(l => new { l.Id, l.HsCode }).ToDictionaryAsync(l => l.Id, l => l.HsCode);
            var held = res.Pools.Where(p => p.Quantity > 0.00005m).ToList();
            var groups = ProductNameMatch.Group(held.Select(p => p.Description).ToList());
            return held.Select((p, i) => new StockSplitLineDto
            {
                ProductGroup = groups[i],
                PoolKey = p.Key,
                GdNumber = p.GdNumber,
                GdDate = p.GdNumber != null ? p.OrderDate : null,
                ClaimMonth = p.ClaimMonth,
                Description = p.Description,
                HsCode = p.LotId is int l && lotHs.TryGetValue(l, out var a) ? a
                    : p.ConsignmentLineId is int c && lineHs.TryGetValue(c, out var b) ? b : itemHs,
                Quantity = p.Quantity,
                ValueExcludingTax = Money(p.Value),
                ActualValueExcludingTax = Money(p.ActualValue),
                SalesTaxRate = p.Rate,
            }).ToList();
        }

        [HttpPost("company/{companyId}/flow-version")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> SetFlowVersion(int companyId, [FromBody] SetInventoryFlowVersionRequest req)
        {
            if (req == null || (req.Version != 1 && req.Version != 2))
                return BadRequest(new { error = "Version must be 1 (legacy HS-gated) or 2 (standard inventory)." });

            var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == companyId);
            if (company == null) return NotFound();

            var previous = company.InventoryFlowVersion;

            // V2 IS ONE-WAY (2026-09-08). Under V2 every item type is inventory,
            // so a company accumulates stock positions on items V1 does not track
            // at all. Going back would not untrack them -- it would leave their
            // movements recorded and their on-hand invisible, which reads as
            // stock vanishing. There is no safe automatic reverse, so the answer
            // is not to offer one; a genuine mistake is a support job with the
            // data in front of you, not a toggle.
            if (previous >= (byte)InventoryFlowVersion.V2Standard && req.Version < previous)
                return BadRequest(new
                {
                    error = "This company is on V2 inventory and cannot be moved back to V1. " +
                            "Under V2 every item type is stock-tracked, so returning to V1 would hide " +
                            "positions that still exist rather than removing them."
                });
            if (previous == req.Version)
                return Ok(new { companyId, inventoryFlowVersion = previous, changed = false });

            company.InventoryFlowVersion = req.Version;
            // StockGuardHardBlock is NEVER touched here. The hard oversell block
            // is opt-in: it may only ever be turned on by the operator ticking it
            // on the company form and saving. Changing the inventory tracking
            // version must not silently start blocking a company's billing —
            // that is exactly what stranded ABBAS ALI & SONS (a V2 switch had
            // auto-enabled the block, so every bill for a zero-stock item 409'd).
            await _context.SaveChangesAsync();

            await _audit.LogAsync(new AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Information",
                UserName = User.Identity?.Name,
                HttpMethod = "POST",
                RequestPath = $"/api/stock/company/{companyId}/flow-version",
                StatusCode = 200,
                ExceptionType = "INVENTORY_POLICY_CHANGE",
                Message = $"Inventory flow version changed {previous} → {req.Version} for company {companyId}",
                CompanyId = companyId,
            });

            return Ok(new { companyId, inventoryFlowVersion = req.Version, changed = true, previous });
        }

        /// <summary>
        /// Set (upsert) a per-company inventory policy override for one item
        /// type: Mode (0 = follow the company default, 1 = force-tracked,
        /// 2 = FBR-only / excluded from inventory) and an optional reorder
        /// level. Since ItemType is a global catalog, this per-company override
        /// is the only place tracking can be tuned per item. Gated by
        /// stock.policy.manage.
        /// </summary>
        /// <summary>
        /// The item types this company actually tracks stock for -- ids only.
        ///
        /// The stock modals need it because "which items can hold a stock
        /// position" is a SERVER rule (StockService.GetStockTrackedItemTypeIdsAsync):
        /// V1 tracks HS-coded item types, V2 tracks all of them, and a per-company
        /// CompanyItemTypeSetting overrides either. The dashboard used to guess,
        /// and its guess and its own on-screen hint had already drifted apart --
        /// the hint promised HS-less items were hidden while both pickers offered
        /// all 335 of them. Ask the rule instead of restating it.
        ///
        /// Read-only, so it rides the dashboard permission rather than the
        /// policy-management one.
        /// </summary>
        [HttpGet("company/{companyId}/tracked-itemtypes")]
        [HasAnyPermission("stock.dashboard.view", "stock.adjust.create", "stock.opening.manage")]
        [AuthorizeCompany]
        public async Task<ActionResult<List<int>>> GetTrackedItemTypes(int companyId)
        {
            var allIds = await _context.ItemTypes
                .Where(it => !it.IsDeleted)
                .Select(it => it.Id)
                .ToListAsync();
            var tracked = await _stock.GetStockTrackedItemTypeIdsAsync(companyId, allIds);
            return Ok(tracked.OrderBy(i => i).ToList());
        }

        [HttpPost("company/{companyId}/itemtype-policy")]
        [HasPermission("stock.policy.manage")]
        [AuthorizeCompany]
        public async Task<IActionResult> SetItemTypePolicy(int companyId, [FromBody] SetItemTypePolicyRequest req)
        {
            if (req == null || req.ItemTypeId <= 0)
                return BadRequest(new { error = "itemTypeId is required." });
            if (req.Mode > 2)
                return BadRequest(new { error = "mode must be 0 (default), 1 (tracked) or 2 (FBR-only)." });
            // Company-level policy: a division-restricted user may not write it,
            // and the item must be one this company may already see -- a policy
            // row would otherwise register another tenant's item here.
            await _divisionAccess.AssertWriteAccessAsync(CurrentUserId, companyId, null);
            if (!await ItemTypeMembership.IsVisibleAsync(_context, req.ItemTypeId, new[] { companyId }))
                return NotFound(new { error = "Item type not found." });

            var setting = await _context.CompanyItemTypeSettings
                .FirstOrDefaultAsync(s => s.CompanyId == companyId && s.ItemTypeId == req.ItemTypeId);
            if (setting == null)
            {
                setting = new CompanyItemTypeSetting
                {
                    CompanyId = companyId,
                    ItemTypeId = req.ItemTypeId,
                    CreatedAt = DateTime.UtcNow,
                };
                _context.CompanyItemTypeSettings.Add(setting);
            }
            setting.Mode = (InventoryItemMode)req.Mode;
            setting.ReorderLevel = req.ReorderLevel;
            setting.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            return Ok(new { companyId, itemTypeId = req.ItemTypeId, mode = req.Mode, reorderLevel = req.ReorderLevel });
        }
    }

    /// <summary>Request body for POST company/{id}/flow-version.</summary>
    public record SetInventoryFlowVersionRequest(byte Version);

    /// <summary>Request body for POST company/{id}/itemtype-policy.</summary>
    public record SetItemTypePolicyRequest(int ItemTypeId, byte Mode, decimal? ReorderLevel);
}
