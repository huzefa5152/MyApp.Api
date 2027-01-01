using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Models;
using MyApp.Api.Repositories.Interfaces;
using MyApp.Api.Services.Interfaces;

namespace MyApp.Api.Services.Implementations
{
    public class DeliveryChallanService : IDeliveryChallanService
    {
        private readonly IDeliveryChallanRepository _repository;
        private readonly AppDbContext _context;
        private readonly IStockService _stock;
        private readonly IPostingService _posting;
        private readonly IInvoiceService _invoices;
        private readonly LocalPurchaseSyncService _purchases;
        private readonly ILogger<DeliveryChallanService> _logger;

        public DeliveryChallanService(IDeliveryChallanRepository repository, AppDbContext context, IStockService stock, IPostingService posting, IInvoiceService invoices, LocalPurchaseSyncService purchases, ILogger<DeliveryChallanService> logger)
        {
            _purchases = purchases;
            _posting = posting;
            _invoices = invoices;
            _repository = repository;
            _context = context;
            _stock = stock;
            _logger = logger;
        }

        /// <summary>
        /// Defence-in-depth check: reject fractional quantities (e.g. 2.5
        /// Pcs) for any line whose UOM has AllowsDecimalQuantity = false.
        /// The frontend gates this via step="1" on the input, but a hand-
        /// rolled API call could still POST a fraction — this is the
        /// last-line guard. Throws InvalidOperationException so the
        /// controller layer surfaces a 400 with a clear message.
        /// </summary>
        private async Task ValidateDecimalQuantitiesAsync<T>(IEnumerable<T> items,
            Func<T, string?> getUnit, Func<T, decimal> getQty)
        {
            var unitNames = items
                .Select(getUnit)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()!;
            if (unitNames.Count == 0) return;

            // Build a lookup: lowercase unit name → AllowsDecimalQuantity
            var unitConfig = await _context.Units
                .Where(u => unitNames.Contains(u.Name))
                .Select(u => new { u.Name, u.AllowsDecimalQuantity })
                .ToListAsync();
            var allowsDecimal = unitConfig.ToDictionary(
                u => u.Name, u => u.AllowsDecimalQuantity,
                StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                var unit = getUnit(item) ?? "";
                var qty = getQty(item);
                // If the unit isn't in the table, skip — operator-typed
                // ad-hoc unit, no config to enforce. If qty is whole, skip.
                if (qty == Math.Truncate(qty)) continue;
                if (!allowsDecimal.TryGetValue(unit, out var allows) || !allows)
                {
                    throw new InvalidOperationException(
                        $"Quantity '{qty}' for unit '{unit}' must be a whole number. " +
                        $"Enable decimal quantity for this unit on the Units admin page if fractions are allowed.");
                }
            }
        }

        /// <summary>
        /// Private procurement details on challan lines (optional supplier and
        /// actual unit cost) — the supplier must belong to the challan's company.
        /// </summary>
        private async Task ValidatePrivateCostsAsync(int companyId, IEnumerable<DeliveryItemDto> items)
        {
            var lines = items.ToList();
            if (lines.Any(i => i.ActualUnitCost < 0))
                throw new InvalidOperationException("Actual unit cost cannot be negative.");
            var typeIds = lines.Where(i => i.ItemTypeId.HasValue).Select(i => i.ItemTypeId!.Value).Distinct().ToList();
            var allowedTypes = await _context.ItemTypes.AsNoTracking().Where(t => t.CompanyId == companyId && typeIds.Contains(t.Id)).Select(t => t.Id).ToListAsync();
            if (typeIds.Any(id => !allowedTypes.Contains(id)))
                throw new InvalidOperationException("An item type does not belong to this document's company.");
            var supplierIds = lines.Where(i => i.SupplierId.HasValue).Select(i => i.SupplierId!.Value).Distinct().ToList();
            if (supplierIds.Count == 0) return;
            var validIds = await _context.Suppliers.AsNoTracking()
                .Where(s => s.CompanyId == companyId && supplierIds.Contains(s.Id))
                .Select(s => s.Id).ToListAsync();
            if (supplierIds.Any(id => !validIds.Contains(id)))
                throw new InvalidOperationException("A selected supplier does not belong to this company.");
        }

        /// <summary>
        /// Before a challan is cancelled or deleted: its open automatic supplier
        /// purchases go with it, but goods already on a paid, credited or
        /// manually entered supplier bill keep the challan in place.
        /// </summary>
        private async Task ReleasePurchasesAsync(DeliveryChallan dc)
        {
            var ids = dc.Items.Select(i => i.Id).ToList();
            var (fixedByLine, _) = await _purchases.FixedAsync(dc.CompanyId, ids, Array.Empty<int>());
            if (fixedByLine.Values.Any(q => q > 0))
                throw new InvalidOperationException("This challan has goods on a paid, credited or manually entered supplier bill. Remove or credit that supplier bill first.");
            await _purchases.ReleaseLinesAsync(dc.CompanyId, ids, Array.Empty<int>());
        }

        public async Task<DeliveryChallanDto?> UpdatePrivateCostsAsync(int challanId, ChallanPrivateCostsDto dto)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return null;
            if (dc.Status == "Cancelled")
                throw new InvalidOperationException("Cannot edit a cancelled challan.");
            if (string.IsNullOrWhiteSpace(dto.Version) || dto.Version != DeliveryVersion(dc))
                throw new InvalidOperationException("This challan changed after you opened it. Reload before saving.");
            if (dto.Items == null || dto.Items.Count != dc.Items.Count ||
                dto.Items.Select(i => i.Id).Distinct().Count() != dto.Items.Count ||
                dto.Items.Any(i => !dc.Items.Any(line => line.Id == i.Id)))
                throw new InvalidOperationException("Costs must reference the existing lines of this challan.");

            await ValidatePrivateCostsAsync(dc.CompanyId, dto.Items.Select(i => new DeliveryItemDto
            {
                SupplierId = i.SupplierId,
                ActualUnitCost = i.ActualUnitCost
            }));
            foreach (var line in dc.Items)
            {
                var cost = dto.Items.Single(i => i.Id == line.Id);
                line.SupplierId = cost.SupplierId;
                line.ActualUnitCost = cost.ActualUnitCost;
            }
            await _context.SaveChangesAsync();
            await _purchases.SyncChallanAsync(dc.Id);
            await transaction.CommitAsync();
            return await GetByIdAsync(challanId);
        }

        private async Task MarkAutoPurchaseBillsAsync(List<DeliveryChallanDto> dtos)
        {
            var ids = dtos.Select(d => d.Id).ToList();
            if (ids.Count == 0) return;
            var linked = (await _context.PurchaseBills.AsNoTracking()
                .Where(p => p.SourceDeliveryChallanId.HasValue && ids.Contains(p.SourceDeliveryChallanId.Value))
                .Select(p => p.SourceDeliveryChallanId!.Value).Distinct().ToListAsync()).ToHashSet();
            foreach (var dto in dtos) dto.HasAutoPurchaseBills = linked.Contains(dto.Id);

            // Partially billed: the challan's rows (same number, split on billing)
            // are not all on a bill, nor all off one.
            var roots = dtos.Select(d => d.SplitFromChallanId ?? d.Id).Distinct().ToList();
            var rows = await _context.DeliveryChallans.AsNoTracking()
                .Where(c => (roots.Contains(c.Id) || (c.SplitFromChallanId != null && roots.Contains(c.SplitFromChallanId.Value))) && c.Status != "Cancelled")
                .Select(c => new { Root = c.SplitFromChallanId ?? c.Id, Billed = c.InvoiceId != null }).ToListAsync();
            var partial = rows.GroupBy(r => r.Root).Where(g => g.Any(r => r.Billed) && g.Any(r => !r.Billed)).Select(g => g.Key).ToHashSet();
            foreach (var dto in dtos) dto.IsPartiallyBilled = partial.Contains(dto.SplitFromChallanId ?? dto.Id);
        }

        /// <summary>Check if company+client have all required FBR fields filled.</summary>
        private static bool IsFbrReady(Company company, Client client) =>
            FbrSetupRules.IsReady(company, client);

        private static DeliveryChallanDto ToDto(DeliveryChallan dc)
        {
            var dto = new DeliveryChallanDto
            {
                CostingLineCount = dc.Items.Count,
                CostedLineCount = dc.Items.Count(i => i.ActualUnitCost.HasValue),
                Id = dc.Id,
                ChallanNumber = dc.ChallanNumber,
                CompanyId = dc.CompanyId,
                ClientId = dc.ClientId,
                ClientName = dc.Client?.Name ?? "",
                PoNumber = dc.PoNumber,
                PoDate = dc.PoDate,
                IndentNo = dc.IndentNo,
                DeliveryDate = dc.DeliveryDate,
                Site = dc.Site,
                Notes = dc.Notes,
                Status = dc.Status,
                InvoiceId = dc.InvoiceId,
                InvoiceNumber = dc.Invoice?.InvoiceNumber,
                InvoiceFbrStatus = dc.Invoice?.FbrStatus,
                Version = DeliveryVersion(dc),
                IsEditable = IsEditable(dc),
                IsImported = dc.IsImported,
                DuplicatedFromId = dc.DuplicatedFromId,
                SplitFromChallanId = dc.SplitFromChallanId,
                DuplicatedFromChallanNumber = dc.DuplicatedFrom?.ChallanNumber,
                SalesOrderId = dc.SalesOrderId,
                SalesOrderNumber = dc.SalesOrder?.SalesOrderNumber,
                Items = dc.Items.Select(i =>
                {
                    // Selling price for the private profit columns: the billed
                    // line's price when the challan is billed, else the ordered
                    // line's price. Never printed — internal view only.
                    var billedPrice = dc.Invoice?.Items?.FirstOrDefault(ii => ii.DeliveryItemId == i.Id)?.UnitPrice;
                    var sellingPrice = billedPrice > 0 ? billedPrice : i.SalesOrderItem?.UnitPrice;
                    return new DeliveryItemDto
                    {
                        Id = i.Id,
                        ItemTypeId = i.ItemTypeId,
                        ItemTypeName = i.ItemType?.Name ?? "",
                        SalesOrderItemId = i.SalesOrderItemId,
                        Description = i.Description,
                        Quantity = i.Quantity,
                        PhysicalQuantity = i.Quantity,
                        Unit = i.Unit,
                        ActualUnitCost = i.ActualUnitCost,
                        SupplierId = i.SupplierId,
                        SupplierName = i.Supplier?.Name,
                        SellingUnitPrice = sellingPrice > 0 ? sellingPrice : null,
                        UnitProfit = sellingPrice > 0 && i.ActualUnitCost.HasValue
                            ? sellingPrice.Value - i.ActualUnitCost.Value : null,
                        TotalProfit = sellingPrice > 0 && i.ActualUnitCost.HasValue
                            ? Math.Round((sellingPrice.Value - i.ActualUnitCost.Value) * i.Quantity, 2) : null
                    };
                }).ToList()
            };

            // Compute warnings for missing FBR fields
            var company = dc.Company;
            var client = dc.Client;
            if (company != null)
            {
                if (string.IsNullOrWhiteSpace(company.NTN)) dto.Warnings.Add("Company NTN missing");
                if (company.FbrProvinceCode == null) dto.Warnings.Add("Company FBR Province missing");
                if (string.IsNullOrWhiteSpace(company.FbrBusinessActivity)) dto.Warnings.Add("Company Business Activity missing");
                if (string.IsNullOrWhiteSpace(company.FbrSector)) dto.Warnings.Add("Company Sector missing");
                if (string.IsNullOrWhiteSpace(company.FbrToken)) dto.Warnings.Add("Company FBR Token missing");
                if (string.IsNullOrWhiteSpace(company.FbrEnvironment)) dto.Warnings.Add("Company FBR Environment missing");
            }
            if (client != null)
            {
                if (string.IsNullOrWhiteSpace(client.NTN)) dto.Warnings.Add("Client NTN missing");
                if (string.IsNullOrWhiteSpace(client.RegistrationType)) dto.Warnings.Add("Client Registration Type missing");
                if (client.FbrProvinceCode == null) dto.Warnings.Add("Client FBR Province missing");
                if ((client.RegistrationType == "Unregistered" || client.RegistrationType == "CNIC")
                    && string.IsNullOrWhiteSpace(client.CNIC)) dto.Warnings.Add("Client CNIC missing");
            }

            return dto;
        }

        /// <summary>
        /// Returns true if the challan is in an editable state.
        /// Editable: Pending, Imported, No PO, Setup Required, OR Invoiced
        /// (as long as linked invoice has NOT been successfully submitted to FBR).
        /// Only blocked for: Cancelled, or Invoiced with FbrStatus == "Submitted".
        ///
        /// "Imported" is the counterpart of "Pending" for historical challans
        /// loaded via the bulk Excel import. Both statuses are billable.
        /// </summary>
        private static string DeliveryVersion(DeliveryChallan dc) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
            {
                dc.Id,
                dc.CompanyId,
                dc.ClientId,
                dc.ChallanNumber,
                dc.PoNumber,
                PoDate = dc.PoDate?.ToString("yyyy-MM-ddTHH:mm:ss.fffffff"),
                dc.Site,
                dc.Notes,
                dc.IndentNo,
                DeliveryDate = dc.DeliveryDate?.ToString("yyyy-MM-ddTHH:mm:ss.fffffff"),
                dc.Status,
                dc.InvoiceId,
                dc.SalesOrderId,
                FbrStatus = dc.Invoice?.FbrStatus,
                FbrIRN = dc.Invoice?.FbrIRN,
                Items = dc.Items.OrderBy(i => i.Id).Select(i => new { i.Id, i.Description, Quantity = i.Quantity.ToString("G29", System.Globalization.CultureInfo.InvariantCulture), i.Unit, i.ItemTypeId, i.SalesOrderItemId, i.SupplierId, ActualUnitCost = i.ActualUnitCost?.ToString("G29", System.Globalization.CultureInfo.InvariantCulture) })
            })));

        private static bool IsEditable(DeliveryChallan dc) => dc.Status != "Cancelled"
            && (dc.InvoiceId != null ? dc.Invoice != null && SalesDocumentRules.BillEditable(dc.Invoice)
                : ChallanBillingRules.Statuses.Contains(dc.Status));

        /// <summary>
        /// Native-created challans settle at "Pending" when FBR-ready + PO.
        /// Historical/imported challans settle at "Imported" in the same
        /// situation so reports can tell the two populations apart. Both are
        /// billable.
        ///
        /// Detection: (a) the explicit IsImported flag set by the bulk import
        /// flow OR (b) the challan's number is below the company's current
        /// starting number — which is the definition of "historical" per the
        /// operator. The fallback (b) covers legacy rows that predate the
        /// IsImported column; without it, editing an old challan to add a PO
        /// would incorrectly demote it to "Pending".
        /// </summary>
        private static string ReadyStatusFor(DeliveryChallan dc)
        {
            if (dc.IsImported) return "Imported";
            var company = dc.Company;
            if (company != null
                && company.StartingChallanNumber > 0
                && dc.ChallanNumber > 0
                && dc.ChallanNumber < company.StartingChallanNumber)
                return "Imported";
            return "Pending";
        }

        public async Task<List<DeliveryChallanDto>> GetDeliveryChallansByCompanyAsync(int companyId)
        {
            var challans = await _repository.GetDeliveryChallansByCompanyAsync(companyId);
            var dtos = challans.Select(ToDto).ToList();
            await MarkAutoPurchaseBillsAsync(dtos);
            return dtos;
        }

        public async Task<PagedResult<DeliveryChallanDto>> GetPagedByCompanyAsync(
            int companyId, int page, int pageSize,
            string? search = null, string? status = null,
            int? clientId = null, DateTime? dateFrom = null, DateTime? dateTo = null,
            int? salesOrderId = null, string? costingStatus = null)
        {
            // Auto-clear "Setup Required" challans where FBR is now ready (runs once per page load)
            await ReEvaluateSetupRequiredAsync(companyId);

            var (items, totalCount) = await _repository.GetPagedByCompanyAsync(
                companyId, page, pageSize, search, status, clientId, dateFrom, dateTo, salesOrderId, costingStatus);

            // Gate the Delete button client-side — only the highest-numbered
            // challan for this company is deletable.
            var maxNumber = await _context.DeliveryChallans
                .Where(c => c.CompanyId == companyId)
                .MaxAsync(c => (int?)c.ChallanNumber) ?? 0;

            var dtos = items.Select(ToDto).ToList();
            await MarkAutoPurchaseBillsAsync(dtos);
            foreach (var d in dtos)
                d.IsLatest = d.ChallanNumber == maxNumber;

            return new PagedResult<DeliveryChallanDto>
            {
                Items = dtos,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<DeliveryChallanDto?> GetByIdAsync(int id)
        {
            var dc = await _repository.GetByIdAsync(id);
            if (dc == null) return null;
            var dto = ToDto(dc);
            await MarkAutoPurchaseBillsAsync(new List<DeliveryChallanDto> { dto });
            var (locked, _) = await _purchases.FixedAsync(dc.CompanyId, dc.Items.Select(i => i.Id), Array.Empty<int>());
            foreach (var line in dto.Items) line.LockedPurchaseQuantity = locked.GetValueOrDefault(line.Id);
            return dto;
        }

        /// <summary>
        /// Cross-tenant link guard for the Sales Order links a NEW challan
        /// carries. The order rolls up its delivered quantities from these
        /// links and the challan reads the order's number and selling prices
        /// back, so a forged id from another company would both leak that
        /// company's prices and corrupt its order. The order must belong to
        /// this company, and every linked order line must belong to one of this
        /// company's orders (to the linked order, when there is one).
        /// </summary>
        private async Task ValidateSalesOrderLinksAsync(int companyId, DeliveryChallanDto dto)
        {
            var lineIds = (dto.Items ?? Enumerable.Empty<DeliveryItemDto>())
                .Where(i => i.SalesOrderItemId.HasValue).Select(i => i.SalesOrderItemId!.Value).Distinct().ToList();
            if (dto.SalesOrderId.HasValue
                && !await _context.SalesOrders.AnyAsync(o => o.Id == dto.SalesOrderId.Value && o.CompanyId == companyId))
                throw new InvalidOperationException("The linked sales order was not found for this company.");
            if (lineIds.Count == 0) return;
            var valid = await _context.SalesOrderItems
                .Where(it => lineIds.Contains(it.Id) && it.SalesOrder.CompanyId == companyId
                    && (!dto.SalesOrderId.HasValue || it.SalesOrderId == dto.SalesOrderId.Value))
                .CountAsync();
            if (valid != lineIds.Count)
                throw new InvalidOperationException("A challan line references a sales-order line that does not belong to the linked order.");
        }

        public async Task<DeliveryChallanDto> CreateDeliveryChallanAsync(int companyId, DeliveryChallanDto dto)
        {
            // Make sure any new unit name typed by the operator gets a
            // Units row so it shows up on the Units admin screen (default
            // integer-only; admin flips the decimal flag if needed).
            // Runs BEFORE the decimal validation so the validation lookup
            // sees the row we just inserted.
            await UnitRegistry.EnsureNamesAsync(_context, dto.Items?.Select(i => i.Unit) ?? Enumerable.Empty<string>());

            // Reject fractional qty for integer-only UOMs before any other
            // work — keeps the early failure path cheap and clear.
            await ValidateDecimalQuantitiesAsync(dto.Items, i => i.Unit, i => i.Quantity);

            var hasPo = !string.IsNullOrWhiteSpace(dto.PoNumber);

            // Determine status based on FBR readiness
            var company = await _context.Companies.FindAsync(companyId);
            var client = await _context.Clients.FindAsync(dto.ClientId);
            // Cross-tenant link guard — without this a forged dto.ClientId
            // from another tenant could be persisted on this challan
            // (CLAUDE.md "data integrity" — cross-tenant entity links).
            if (client == null)
                throw new KeyNotFoundException("Client not found.");
            if (client.CompanyId != companyId)
                throw new InvalidOperationException("Client does not belong to this company.");
            await ValidatePrivateCostsAsync(companyId, dto.Items ?? Enumerable.Empty<DeliveryItemDto>());
            await ValidateSalesOrderLinksAsync(companyId, dto);
            var fbrReady = company != null && IsFbrReady(company, client);

            string status;
            if (!fbrReady)
                status = "Setup Required";
            else if (hasPo)
                status = "Pending";
            else
                status = "No PO";

            var deliveryChallan = new DeliveryChallan
            {
                CompanyId = companyId,
                ClientId = dto.ClientId,
                Site = dto.Site,
                Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                PoNumber = dto.PoNumber?.Trim() ?? "",
                PoDate = hasPo ? dto.PoDate : null,
                IndentNo = string.IsNullOrWhiteSpace(dto.IndentNo) ? null : dto.IndentNo.Trim(),
                DeliveryDate = dto.DeliveryDate,
                Status = status,
                // Link to the Sales Order this challan fulfils (null for ad-hoc
                // challans). Per-line SalesOrderItemId ties each line to its
                // ordered line so delivered-vs-ordered quantities roll up.
                SalesOrderId = dto.SalesOrderId,
                Items = dto.Items.Select(i => new DeliveryItem
                {
                    ItemTypeId = i.ItemTypeId,
                    SalesOrderItemId = i.SalesOrderItemId,
                    Description = i.Description,
                    Quantity = i.Quantity,
                    Unit = i.Unit,
                    ActualUnitCost = i.ActualUnitCost,
                    SupplierId = i.SupplierId
                }).ToList()
            };

            await _purchases.AssertCanBookAsync(companyId, (dto.DeliveryDate ?? DateTime.UtcNow).Date,
                dto.Items.Any(i => i.SupplierId.HasValue && i.ActualUnitCost.HasValue));
            var created = await _repository.CreateDeliveryChallanAsync(deliveryChallan, dto.CustomNumber);
            string? purchaseWarning = null;
            try { await _purchases.SyncChallanAsync(created.Id); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Challan {ChallanId} saved but its supplier purchases could not be booked", created.Id);
                purchaseWarning = "The challan was saved, but its supplier purchases were not booked. Open the challan and save it again.";
            }

            // Upsert ItemDescription rows for any new item names. This makes
            // PO-imported items immediately visible in the bill form's
            // SmartItemAutocomplete dropdown — operators no longer have to
            // edit the challan and re-pick each item from the catalog before
            // the items show up. Existing ItemDescription rows are left
            // untouched (we don't want to clobber saved FBR defaults).
            //
            // CRITICAL: this MUST be non-fatal. The repository above has
            // already committed the challan in its own inner transaction.
            // If a unique-index race on ItemDescriptions.Name throws here,
            // the exception would bubble to the controller, which would
            // return 500 "Could not create the challan" — but the challan
            // is already in the database. The operator sees an error and
            // clicks Save again → another challan row gets created with
            // the next number → duplicates. Swallow + log; autocomplete
            // staleness is recoverable, duplicate challans are not.
            try
            {
                await EnsureItemDescriptionsAsync(dto.Items.Select(i => i.Description));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Challan #{ChallanNumber} (company {CompanyId}) created OK but item-description upsert failed; autocomplete may miss new names until the next save.",
                    created.ChallanNumber, created.CompanyId);
            }

            var result = ToDto(created);
            result.PurchaseWarning = purchaseWarning;
            return result;
        }

        private async Task EnsureItemDescriptionsAsync(IEnumerable<string?> descriptions)
        {
            var names = descriptions
                .Select(d => d?.Trim() ?? "")
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count == 0) return;

            // Trim the projection result. SQL Server uses ANSI PadSpace
            // semantics on (n)varchar, so 'X' = 'X ' is TRUE and the unique
            // index on ItemDescriptions.Name treats them as the same key.
            // Without the Trim() here, a stored "X " comes back un-trimmed,
            // the HashSet (Ordinal+IgnoreCase but space-sensitive) misses
            // the candidate "X", we try to INSERT "X", and SQL Server fires
            // a duplicate-key violation against the padded row. Discovered
            // 2026-05-25 editing challan #1101 — ItemDescriptions row for
            // "WATER POSTER MARKING COLOUR 500ML" was stored with a trailing
            // space, silently blocking every challan edit through this path.
            var existing = (await _context.ItemDescriptions
                .Where(it => names.Contains(it.Name))
                .Select(it => it.Name)
                .ToListAsync())
                .Select(n => (n ?? "").Trim());
            var existingSet = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            var toAdd = names.Where(n => !existingSet.Contains(n))
                             .Select(n => new ItemDescription { Name = n })
                             .ToList();
            if (toAdd.Count == 0) return;

            _context.ItemDescriptions.AddRange(toAdd);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Lost the race with a concurrent insert OR PadSpace
                // equality matched a row our in-memory check didn't.
                // Same recovery pattern UnitRegistry.EnsureNamesAsync uses:
                // detach the batch, fall back to per-row inserts so the
                // genuinely-new names still land. Catalog staleness is
                // recoverable; crashing the caller's edit is not.
                foreach (var d in toAdd)
                    _context.Entry(d).State = EntityState.Detached;

                foreach (var d in toAdd)
                {
                    if (await _context.ItemDescriptions.AnyAsync(x => x.Name == d.Name)) continue;
                    _context.ItemDescriptions.Add(d);
                    try
                    {
                        await _context.SaveChangesAsync();
                    }
                    catch (DbUpdateException)
                    {
                        _context.Entry(d).State = EntityState.Detached;
                    }
                }
            }
        }

        public async Task<BilledChallanEditContextDto?> GetBilledEditContextAsync(int challanId)
        {
            var challan = await GetByIdAsync(challanId);
            if (challan == null) return null;
            if (challan.InvoiceId == null || !challan.IsEditable)
                throw new InvalidOperationException("This delivery cannot be edited. Check the bill status.");
            var options = await _invoices.GetBillChallanOptionsAsync(challan.InvoiceId.Value, null)
                ?? throw new InvalidOperationException("Linked bill not found.");
            if (options.Bill.CompanyId != challan.CompanyId)
                throw new InvalidOperationException("The linked bill does not belong to this company.");
            return new BilledChallanEditContextDto { Challan = challan, Bill = options.Bill, BillVersion = options.Version };
        }

        public async Task<DeliveryChallanDto?> UpdateBilledItemsAsync(int challanId, BilledChallanEditDto dto)
        {
            var challan = await GetByIdAsync(challanId);
            if (challan == null) return null;
            if (!challan.IsEditable)
                throw new InvalidOperationException("This delivery cannot be edited. Check the bill status.");
            if (challan.InvoiceId == null || string.IsNullOrWhiteSpace(dto.Version) || string.IsNullOrWhiteSpace(dto.BillVersion))
                throw new InvalidOperationException("Reload the linked challan and bill before editing delivery.");
            if (dto.Items == null || dto.Items.Count == 0 || dto.Items.Count > 500 || dto.Items.Any(i =>
                string.IsNullOrWhiteSpace(i.Description) || i.Quantity <= 0 || string.IsNullOrWhiteSpace(i.Unit)
                || i.BillUnitPrice == null || i.BillUnitPrice < 0 || i.BillUnitPrice >= 1000000))
                throw new InvalidOperationException("Keep at least one valid delivery item and enter each bill rate, including 0 for a free item.");
            var typeIds = dto.Items.Where(i => i.ItemTypeId.HasValue).Select(i => i.ItemTypeId!.Value).Distinct().ToList();
            var allowedTypes = await _context.ItemTypes.AsNoTracking().Where(t => t.CompanyId == challan.CompanyId && typeIds.Contains(t.Id)).Select(t => t.Id).ToListAsync();
            if (typeIds.Any(id => !allowedTypes.Contains(id)))
                throw new InvalidOperationException("An item type does not belong to this document's company.");
            var bill = await _invoices.GetByIdAsync(challan.InvoiceId.Value);
            if (bill == null || bill.CompanyId != challan.CompanyId)
                throw new InvalidOperationException("The linked bill does not belong to this company.");
            challan.Version = dto.Version;
            challan.BillEditVersion = dto.BillVersion;
            challan.Items = dto.Items;
            if (dto.PoNumber != null)
            {
                challan.PoNumber = dto.PoNumber.Trim();
                challan.PoDate = dto.PoDate?.Date;
            }
            var result = await UpdateChallanAsync(challanId, challan);
            if (result != null)
            {
                var effectiveTypes = await _context.InvoiceItems.AsNoTracking().Where(i => i.InvoiceId == challan.InvoiceId.Value)
                    .Select(i => i.Adjustment != null ? i.Adjustment.AdjustedItemTypeId ?? i.ItemTypeId : i.ItemTypeId)
                    .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToListAsync();
                result.StockWarnings = await _stock.GetNegativePositionsAsync(challan.CompanyId, effectiveTypes);
            }
            return result;
        }

        public async Task<DeliveryChallanDto?> UpdateItemsAsync(int challanId, List<DeliveryItemDto> items)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return null;
            if (!IsEditable(dc))
            {
                if (dc.Status == "Invoiced" && dc.Invoice?.FbrStatus == "Submitted")
                    throw new InvalidOperationException("Cannot edit items on a challan whose bill has been submitted to FBR.");
                if (dc.Status == "Cancelled")
                    throw new InvalidOperationException("Cannot edit items on a cancelled challan.");
                throw new InvalidOperationException("Challan is not in an editable state.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (dc.InvoiceId.HasValue) await _invoices.AssertCommercialBillMutationAsync(dc.InvoiceId.Value);
                await ApplyItemsDiffAsync(dc, items);
                await _repository.UpdateAsync(dc);
                await _purchases.SyncChallanAsync(dc.Id);

                await SalesDocumentRules.RefreshOrdersAsync(_context, dc.CompanyId);
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UpdateItemsAsync transaction failed for challan {ChallanId}", challanId);
                await transaction.RollbackAsync();
                throw;
            }

            // Catalog upsert AFTER commit so a catalog hiccup can't roll
            // back the operator's item edits. Same pattern as the create
            // flow and UpdateChallanAsync.
            try
            {
                await EnsureItemDescriptionsAsync(items.Select(i => i.Description));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Challan {ChallanId} items updated OK but item-description upsert failed; autocomplete may miss new names until the next save.",
                    challanId);
            }

            var reloaded = await _repository.GetByIdAsync(challanId);
            return reloaded == null ? null : ToDto(reloaded);
        }

        /// <summary>
        /// Diff-then-sync items update. Computes additions/updates/removals
        /// against <paramref name="dc"/>.Items, mutates existing rows in place,
        /// adds new rows to dc.Items, syncs the linked invoice (when one is
        /// linked and not yet FBR-submitted), then hard-deletes the removed
        /// rows via the repository.
        ///
        /// Callers own the surrounding transaction and the final
        /// <c>UpdateAsync(dc)</c>. Two callers — <see cref="UpdateItemsAsync"/>
        /// (items-only PUT) and <see cref="UpdateChallanAsync"/> (whole-
        /// challan PUT) — share this helper so both paths sync the bill the
        /// same way. Before this consolidation, UpdateChallanAsync did a
        /// blanket RemoveRange + rebuild that orphaned linked InvoiceItems
        /// (FK cascade SET NULL) without ever creating matching items on the
        /// bill — bills got stuck out of sync with their challans.
        /// </summary>
        private async Task ApplyItemsDiffAsync(DeliveryChallan dc, List<DeliveryItemDto> items)
        {
            // Cross-tenant link guard — validate against the STORED CompanyId,
            // never anything from the incoming DTO.
            await ValidatePrivateCostsAsync(dc.CompanyId, items);

            if (items.Where(i => i.Id > 0).GroupBy(i => i.Id).Any(g => g.Count() > 1)
                || items.Any(i => i.Id > 0 && !dc.Items.Any(d => d.Id == i.Id)))
                throw new InvalidOperationException("Each existing item must belong to this challan and appear only once.");
            var orderLines = dc.SalesOrderId == null ? new List<SalesOrderItem>()
                : await _context.SalesOrderItems.Where(i => i.SalesOrderId == dc.SalesOrderId).ToListAsync();
            var updatedIds = items.Where(i => i.Id > 0).Select(i => i.Id).ToHashSet();
            var toRemove = dc.Items.Where(i => !updatedIds.Contains(i.Id)).ToList();
            var removedDeliveryItemIds = toRemove.Select(i => i.Id).ToList();

            var quantityChanges = new Dictionary<int, decimal>(); // deliveryItemId → newQuantity
            var newItems = new List<DeliveryItem>();
            var billRates = new Dictionary<DeliveryItem, decimal>();
            var classificationChanges = new HashSet<int>();

            foreach (var itemDto in items)
            {
                var existing = dc.Items.FirstOrDefault(i => i.Id == itemDto.Id && itemDto.Id > 0);
                if (existing != null)
                {
                    if (existing.Quantity != itemDto.Quantity ||
                        existing.Description != itemDto.Description ||
                        existing.Unit != itemDto.Unit || existing.ItemTypeId != itemDto.ItemTypeId)
                    {
                        quantityChanges[existing.Id] = itemDto.Quantity;
                    }
                    if (existing.ItemTypeId != itemDto.ItemTypeId) classificationChanges.Add(existing.Id);
                    existing.ItemTypeId = itemDto.ItemTypeId;
                    existing.Description = itemDto.Description;
                    existing.Quantity = itemDto.Quantity;
                    existing.Unit = itemDto.Unit;
                    existing.ActualUnitCost = itemDto.ActualUnitCost;
                    existing.SupplierId = itemDto.SupplierId;
                    if (itemDto.BillUnitPrice.HasValue) billRates[existing] = itemDto.BillUnitPrice.Value;
                }
                else
                {
                    int? orderLineId = null;
                    if (dc.SalesOrderId != null)
                    {
                        var matches = orderLines.Where(i => itemDto.SalesOrderItemId != null
                            ? i.Id == itemDto.SalesOrderItemId
                            : i.Description.Trim().Equals(itemDto.Description.Trim(), StringComparison.OrdinalIgnoreCase)
                                && i.Unit.Equals(itemDto.Unit, StringComparison.OrdinalIgnoreCase) && i.ItemTypeId == itemDto.ItemTypeId).ToList();
                        if (matches.Count != 1)
                            throw new InvalidOperationException("A new delivery item needs one matching sales-order line. Add the ordered item first, or create a challan from the order to select its line.");
                        orderLineId = matches[0].Id;
                    }
                    var newItem = new DeliveryItem
                    {
                        SalesOrderItemId = orderLineId,
                        DeliveryChallanId = dc.Id,
                        ItemTypeId = itemDto.ItemTypeId,
                        Description = itemDto.Description,
                        Quantity = itemDto.Quantity,
                        Unit = itemDto.Unit,
                        ActualUnitCost = itemDto.ActualUnitCost,
                        SupplierId = itemDto.SupplierId
                    };
                    dc.Items.Add(newItem);
                    newItems.Add(newItem);
                    if (itemDto.BillUnitPrice.HasValue) billRates[newItem] = itemDto.BillUnitPrice.Value;
                }
            }

            // ── Sync linked invoice items BEFORE deleting delivery items ──
            // EF's FK cascade (SET NULL on InvoiceItem.DeliveryItemId) would
            // otherwise null the FKs and prevent the sync from matching items.
            if (dc.InvoiceId.HasValue && dc.Invoice != null && dc.Invoice.FbrStatus != "Submitted")
            {
                await SyncInvoiceItemsForChallanEditAsync(dc, removedDeliveryItemIds, quantityChanges, newItems, billRates, classificationChanges);
            }

            // Removed lines leave their open automatic purchases first (no
            // cascade on that link); a fixed supplier bill refuses the removal.
            await _purchases.ReleaseLinesAsync(dc.CompanyId, removedDeliveryItemIds, Array.Empty<int>());

            // Now it's safe to delete removed delivery items
            foreach (var item in toRemove)
                await _repository.DeleteItemAsync(item);
        }

        /// <summary>
        /// Syncs invoice items when the linked challan's items change:
        ///  - removes invoice items whose delivery item was deleted
        ///  - updates quantity/description/uom where the delivery item changed
        ///  - adds new invoice items with explicit bill rates, or zero on the legacy path
        /// Recalculates subtotal, GST, grand total and amount-in-words.
        ///
        /// IMPORTANT: Must run BEFORE EF deletes the removed DeliveryItems, because
        /// the FK cascade sets InvoiceItem.DeliveryItemId = NULL on delete, which
        /// prevents matching removed items afterwards.
        /// For newly-added DeliveryItems, their Id may be 0 at this point if the
        /// caller hasn't saved them yet — in that case we use the reference identity
        /// to populate FK once EF assigns IDs on SaveChangesAsync().
        /// </summary>
        private async Task SyncInvoiceItemsForChallanEditAsync(
            DeliveryChallan dc,
            List<int> removedDeliveryItemIds,
            Dictionary<int, decimal> quantityChanges,
            List<DeliveryItem> newlyAddedDeliveryItems,
            Dictionary<DeliveryItem, decimal>? billRates = null,
            HashSet<int>? classificationChanges = null)
        {
            var invoice = await _context.Invoices
                .Include(i => i.Items).ThenInclude(i => i.Adjustment)
                .FirstOrDefaultAsync(i => i.Id == dc.InvoiceId!.Value);
            if (invoice == null) return;
            var previousFilingSource = TaxFilingProjection.SourceVersion(invoice);
            var hadConsultantWork = TaxFilingProjection.HasConsultantWork(invoice);
            if (invoice.Items.Any(i => i.Adjustment != null && i.DeliveryItemId.HasValue && removedDeliveryItemIds.Contains(i.DeliveryItemId.Value)))
                TaxFilingProjection.PreserveLegacyFiling(invoice);

            // Remove invoice items linked to deleted delivery items
            if (removedDeliveryItemIds.Count > 0)
            {
                var toRemove = invoice.Items
                    .Where(ii => ii.DeliveryItemId.HasValue && removedDeliveryItemIds.Contains(ii.DeliveryItemId.Value))
                    .ToList();
                foreach (var ii in toRemove)
                {
                    _context.InvoiceItems.Remove(ii);
                    invoice.Items.Remove(ii);
                }
            }

            // Update invoice items whose delivery items had quantity/description changed
            foreach (var (deliveryItemId, newQty) in quantityChanges)
            {
                var invItem = invoice.Items.FirstOrDefault(ii => ii.DeliveryItemId == deliveryItemId);
                var deliveryItem = dc.Items.FirstOrDefault(di => di.Id == deliveryItemId);
                if (invItem != null && deliveryItem != null)
                {
                    invItem.Quantity = newQty;
                    invItem.UOM = deliveryItem.Unit;
                    invItem.Description = deliveryItem.Description;
                    if (classificationChanges?.Contains(deliveryItemId) == true)
                    {
                        invItem.ItemTypeId = deliveryItem.ItemTypeId;
                        var type = deliveryItem.ItemTypeId == null ? null : await _context.ItemTypes.FindAsync(deliveryItem.ItemTypeId);
                        invItem.ItemTypeName = type?.Name ?? "";
                        invItem.HSCode = type?.HSCode;
                        invItem.FbrUOMId = type?.FbrUOMId;
                        invItem.SaleType = type?.SaleType ?? invItem.SaleType;
                    }
                    invItem.LineTotal = Math.Round(newQty * invItem.UnitPrice, 2);
                }
            }

            if (billRates != null)
                foreach (var (deliveryItem, rate) in billRates)
                {
                    var line = invoice.Items.FirstOrDefault(i => i.DeliveryItemId == deliveryItem.Id && deliveryItem.Id > 0);
                    if (line == null) continue;
                    line.UnitPrice = rate;
                    line.LineTotal = Math.Round(line.Quantity * rate, 2);
                }

            // New lines carry the explicit bill rate; legacy callers still default to zero.
            // Use navigation property instead of DeliveryItemId so EF auto-populates the FK
            // when IDs are assigned on SaveChangesAsync.
            foreach (var newDi in newlyAddedDeliveryItems)
            {
                var type = newDi.ItemTypeId == null ? null : await _context.ItemTypes.FindAsync(newDi.ItemTypeId);
                invoice.Items.Add(new InvoiceItem
                {
                    InvoiceId = invoice.Id,
                    DeliveryItem = newDi,  // navigation → EF picks up the generated FK
                    ItemTypeName = type?.Name ?? "",
                    HSCode = type?.HSCode,
                    FbrUOMId = type?.FbrUOMId,
                    SaleType = type?.SaleType,
                    Description = newDi.Description,
                    Quantity = newDi.Quantity,
                    UOM = newDi.Unit,
                    UnitPrice = billRates?.GetValueOrDefault(newDi) ?? 0m,
                    LineTotal = Math.Round(newDi.Quantity * (billRates?.GetValueOrDefault(newDi) ?? 0m), 2),
                    ItemTypeId = newDi.ItemTypeId
                });
            }

            await _invoices.ReconcileChallanBillAsync(invoice.Id, previousFilingSource, hadConsultantWork);
        }

        public async Task<bool> CancelAsync(int challanId)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return false;
            if (!dc.InvoiceId.HasValue && !IsEditable(dc))
                throw new InvalidOperationException("Can only cancel Pending, No PO, or Setup Required challans.");
            await ReleasePurchasesAsync(dc);
            // Remove a billed challan through the atomic bill reconciliation path.
            if (dc.InvoiceId.HasValue)
            {
                await _invoices.RemoveBilledChallanAsync(challanId, false);
                return true;
            }
            if (!IsEditable(dc))
                throw new InvalidOperationException("Can only cancel Pending, No PO, or Setup Required challans.");

            await using var transaction = await _context.Database.BeginTransactionAsync();
            dc.Status = "Cancelled";
            await _repository.UpdateAsync(dc);
            await SalesDocumentRules.RefreshOrdersAsync(_context, dc.CompanyId);
            await transaction.CommitAsync();
            return true;
        }

        public async Task<bool> DeleteAsync(int challanId)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return false;
            if (!dc.InvoiceId.HasValue && !IsEditable(dc))
                throw new InvalidOperationException("Can only delete Pending, No PO, or Setup Required challans.");
            if (dc.InvoiceId.HasValue)
            {
                await ReleasePurchasesAsync(dc);
                await _invoices.RemoveBilledChallanAsync(challanId, true);
                return true;
            }
            if (!IsEditable(dc))
                throw new InvalidOperationException("Can only delete Pending, No PO, or Setup Required challans.");

            // 2026-05-08: carve-out for duplicates. They share the parent's
            // ChallanNumber, so deleting a duplicate doesn't create a gap in
            // the numbering sequence — the original keeps the number. The
            // max-number rule below only applies to canonical (non-duplicate)
            // challans.
            // A row split off a partial bill shares its number too.
            var isDuplicate = dc.DuplicatedFromId != null || dc.SplitFromChallanId != null;
            if (!isDuplicate)
            {
                // Only the LAST challan (highest number) can be deleted so the
                // numbering sequence stays gap-free. If someone tries to delete
                // an earlier one, they should edit it instead.
                var maxNumber = await _context.DeliveryChallans
                    .Where(c => c.CompanyId == dc.CompanyId)
                    .MaxAsync(c => (int?)c.ChallanNumber) ?? 0;
                if (dc.ChallanNumber != maxNumber)
                    throw new InvalidOperationException(
                        $"Only the latest challan can be deleted (currently #{maxNumber}). " +
                        $"To change challan #{dc.ChallanNumber}, edit it instead — " +
                        "deleting earlier challans would leave gaps in the numbering.");
            }

            await ReleasePurchasesAsync(dc);
            var companyId = dc.CompanyId;
            await using var transaction = await _context.Database.BeginTransactionAsync();
            await _repository.DeleteAsync(dc);
            await SalesDocumentRules.RefreshOrdersAsync(_context, companyId);
            await transaction.CommitAsync();

            // If this was the last challan for the company, reset the counter
            // so the operator can re-seed challan numbering. Same rationale as
            // the equivalent invoice-delete reset — keeps the "Starting number"
            // UI field semantically honest once unlocked.
            //
            // CRITICAL: must be non-fatal. The repo delete above has already
            // committed; if this counter reset throws (transient DB error,
            // concurrent challan create racing the AnyAsync) the controller's
            // generic catch returns 500 but the challan is already gone.
            // Operator sees a misleading error. Swallow + log.
            try
            {
                var anyChallansLeft = await _context.DeliveryChallans.AnyAsync(x => x.CompanyId == companyId);
                if (!anyChallansLeft)
                {
                    var company = await _context.Companies.FindAsync(companyId);
                    if (company != null && company.CurrentChallanNumber != 0)
                    {
                        company.CurrentChallanNumber = 0;
                        _context.Companies.Update(company);
                        await _context.SaveChangesAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Challan {ChallanId} (company {CompanyId}) deleted OK but CurrentChallanNumber counter reset failed; will self-correct on next delete or company edit.",
                    challanId, companyId);
            }

            return true;
        }

        public Task<int?> GetInvoiceForItemAsync(int itemId) => _context.DeliveryItems
            .Where(i => i.Id == itemId).Select(i => i.DeliveryChallan.InvoiceId).SingleOrDefaultAsync();

        public async Task<int?> GetCompanyForItemAsync(int itemId)
        {
            // Lightweight lookup used by the controller for tenant
            // authorization before delete (audit H-2). Returns null when
            // the item doesn't exist.
            var item = await _repository.GetItemByIdAsync(itemId);
            if (item == null) return null;
            var dc = await _repository.GetByIdAsync(item.DeliveryChallanId);
            return dc?.CompanyId;
        }

        public async Task<bool> DeleteItemAsync(int itemId)
        {
            var item = await _repository.GetItemByIdAsync(itemId);
            if (item == null) return false;
            // Reload with Invoice included for proper edit check
            var dc = await _repository.GetByIdAsync(item.DeliveryChallanId);
            if (dc == null) return false;
            if (!IsEditable(dc))
            {
                if (dc.Status == "Invoiced" && dc.Invoice?.FbrStatus == "Submitted")
                    throw new InvalidOperationException("Cannot delete items from a challan whose bill has been submitted to FBR.");
                throw new InvalidOperationException("Challan is not in an editable state.");
            }

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (dc.InvoiceId.HasValue) await _invoices.AssertCommercialBillMutationAsync(dc.InvoiceId.Value);
                // IMPORTANT: Sync invoice BEFORE deleting the delivery item — otherwise
                // EF's FK cascade (SET NULL) would null out InvoiceItem.DeliveryItemId and
                // the sync would no longer find the matching invoice items.
                if (dc.InvoiceId.HasValue && dc.Invoice != null && dc.Invoice.FbrStatus != "Submitted")
                {
                    await SyncInvoiceItemsForChallanEditAsync(
                        dc,
                        new List<int> { itemId },
                        new Dictionary<int, decimal>(),
                        new List<DeliveryItem>());
                }

                await _purchases.ReleaseLinesAsync(dc.CompanyId, new[] { itemId }, Array.Empty<int>());
                await _repository.DeleteItemAsync(item);
                await _purchases.SyncChallanAsync(dc.Id);

                await SalesDocumentRules.RefreshOrdersAsync(_context, dc.CompanyId);
                await transaction.CommitAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DeleteItemAsync transaction failed for challan {ChallanId} item {ItemId}", dc.Id, itemId);
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// Consolidated edit flow for a challan. Accepts any of:
        ///   • ClientId          — switch to a different buyer
        ///   • Site              — new delivery site (from client's site list)
        ///   • DeliveryDate      — corrected/rescheduled delivery
        ///   • PoNumber          — set/update/CLEAR (empty string → transitions to "No PO")
        ///   • PoDate            — paired with PO number
        ///   • Items             — full replacement of line items
        ///
        /// Status handling mirrors creation:
        ///   • If challan is already linked to a SUBMITTED bill        → refuse
        ///   • If Cancelled                                            → refuse
        ///   • Otherwise recompute from (FBR readiness + hasPo):
        ///         FBR-ready + hasPo  → Pending
        ///         FBR-ready + no-po  → No PO
        ///         !FBR-ready         → Setup Required
        ///     Invoiced (with non-submitted bill) keeps status = "Invoiced" so
        ///     the bill relationship isn't silently invalidated; the bill
        ///     inherits the edits via existing delivery-item sync logic.
        /// </summary>
        public async Task<DeliveryChallanDto?> UpdateChallanAsync(int challanId, DeliveryChallanDto dto)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return null;

            // Editability guard (same rules as IsEditable() but explicit here so
            // the operator gets a useful error instead of a silent no-op).
            if (dc.Status == "Cancelled")
                throw new InvalidOperationException("Cannot edit a cancelled challan.");
            if (!IsEditable(dc))
                throw new InvalidOperationException("This challan is locked because its bill is cancelled or FBR submission has started.");

            if (!string.IsNullOrWhiteSpace(dto.Version) && dto.Version != DeliveryVersion(dc))
                throw new InvalidOperationException("This challan changed after you opened it. Reload before saving.");

            // Auto-register any new unit names so they appear on the Units
            // admin screen, then reject fractional qty for integer-only UOMs.
            if (dto.Items != null && dto.Items.Any())
            {
                await UnitRegistry.EnsureNamesAsync(_context, dto.Items.Select(i => i.Unit));
                await ValidateDecimalQuantitiesAsync(dto.Items, i => i.Unit, i => i.Quantity);
            }

            // Validate the incoming client — must exist and belong to the same company
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (dto.Items?.Any(i => i.BillUnitPrice < 0 || i.BillUnitPrice >= 1000000) == true)
                    throw new InvalidOperationException("Bill rates must be non-negative and below 1,000,000.");
                if (dto.Items?.Any(i => i.BillUnitPrice.HasValue) == true && string.IsNullOrWhiteSpace(dto.BillEditVersion))
                    throw new InvalidOperationException("Reload the bill before saving priced delivery items.");
                if (dc.InvoiceId.HasValue) await _invoices.AssertCommercialBillMutationAsync(dc.InvoiceId.Value, dto.BillEditVersion);
                if (dto.BillEditVersion != null)
                {
                    await _context.Database.SqlQuery<int>($"SELECT [Id] AS [Value] FROM [DeliveryChallans] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {challanId}").ToListAsync();
                    var fresh = await _context.DeliveryChallans.AsNoTracking().Include(c => c.Items).Include(c => c.Invoice).SingleAsync(c => c.Id == challanId);
                    if (dto.Version != DeliveryVersion(fresh))
                        throw new InvalidOperationException("This challan changed after you opened it. Reload before saving.");
                }

                if (dto.ClientId > 0 && dto.ClientId != dc.ClientId)
                {
                    if (dc.InvoiceId != null || dc.SalesOrderId != null)
                        throw new InvalidOperationException("The customer cannot change on a challan linked to an order or bill.");
                }
                if (dto.ClientId > 0 && dto.ClientId != dc.ClientId)
                {
                    var newClient = await _context.Clients.FindAsync(dto.ClientId);
                    if (newClient == null)
                        throw new InvalidOperationException($"Client {dto.ClientId} not found.");
                    if (newClient.CompanyId != dc.CompanyId)
                        throw new InvalidOperationException($"Client {dto.ClientId} does not belong to this company.");
                    dc.ClientId = dto.ClientId;
                    dc.Client = newClient;
                }

                if (dto.DeliveryDate.HasValue) dc.DeliveryDate = dto.DeliveryDate.Value;

                // Site: null or empty string clears it
                dc.Site = string.IsNullOrWhiteSpace(dto.Site) ? null : dto.Site.Trim();
                dc.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();

                // PO: empty/whitespace = operator wants to clear the PO (→ No PO status)
                var poNumber = (dto.PoNumber ?? "").Trim();
                var hasPo = !string.IsNullOrWhiteSpace(poNumber);
                var poDate = hasPo ? dto.PoDate : null;
                var poChanged = poNumber != (dc.PoNumber ?? "").Trim() || poDate != dc.PoDate;
                dc.PoNumber = poNumber;
                dc.PoDate = poDate;
                if (poChanged && dc.Invoice != null)
                {
                    await _context.Entry(dc.Invoice).Collection(i => i.DeliveryChallans).LoadAsync();
                    BillPo.Sync(dc.Invoice);
                }

                // Indent No is independent of PO — operators may set/clear it
                // even when there's no PO (e.g. internal indents that pre-date
                // a customer PO). Empty string clears it back to null so the
                // print template's {{#if indentNo}} block hides correctly.
                dc.IndentNo = string.IsNullOrWhiteSpace(dto.IndentNo) ? null : dto.IndentNo.Trim();


                await CompanyDocumentNumbers.RenumberAsync(_context, dc.CompanyId, "challan", dc.Id, dc.ChallanNumber, dto.CustomNumber, dc.ClientId);
                if (dto.CustomNumber.HasValue) dc.ChallanNumber = dto.CustomNumber.Value;

                // Items: diff-based update so the linked bill stays in sync.
                // Earlier this block did a blanket RemoveRange + rebuild that
                // silently broke any linked InvoiceItems (FK cascade SET NULL)
                // without ever adding matching rows to the bill — challan and
                // bill drifted apart. ApplyItemsDiffAsync mirrors what
                // UpdateItemsAsync does so both endpoints behave identically.
                if (dto.Items != null && dto.Items.Any())
                {
                    await ApplyItemsDiffAsync(dc, dto.Items);
                }

                // Recompute status — preserve "Invoiced" for challans already billed
                if (dc.Status != "Invoiced")
                {
                    var fbrReady = IsFbrReady(dc.Company, dc.Client);
                    dc.Status = !fbrReady ? "Setup Required"
                              : hasPo ? ReadyStatusFor(dc)
                                          : "No PO";
                }

                await _repository.UpdateAsync(dc);
                // Date, lines and costs may all have moved; the purchases follow.
                await _purchases.SyncChallanAsync(dc.Id);

                await SalesDocumentRules.RefreshOrdersAsync(_context, dc.CompanyId);
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UpdateAsync transaction failed for challan {ChallanId}", challanId);
                await transaction.RollbackAsync();
                throw;
            }

            // Catalog upsert runs AFTER the commit — same rationale as
            // CreateDeliveryChallanAsync. The operator's edit is durably
            // saved at this point; a hiccup adding new names to the
            // ItemDescriptions catalog (PadSpace match, unique-index race,
            // anything else) must not roll back the edit. Autocomplete
            // staleness is recoverable; a lost edit is not.
            try
            {
                await EnsureItemDescriptionsAsync(dto.Items?.Select(i => i.Description) ?? Enumerable.Empty<string?>());
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Challan {ChallanId} updated OK but item-description upsert failed; autocomplete may miss new names until the next save.",
                    challanId);
            }

            var reloaded = await _repository.GetByIdAsync(challanId);
            return reloaded == null ? null : ToDto(reloaded);
        }

        public async Task<DeliveryChallanDto?> UpdatePoAsync(int challanId, string poNumber, DateTime? poDate)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return null;
            if (dc.Status != "No PO" && dc.Status != "Setup Required")
                throw new InvalidOperationException("Can only add PO details to 'No PO' or 'Setup Required' challans.");

            dc.PoNumber = poNumber.Trim();
            dc.PoDate = poDate;

            // Only transition to ready state if FBR is ready. Imported challans
            // go to "Imported"; native ones go to "Pending".
            if (dc.Status == "Setup Required")
            {
                var fbrReady = IsFbrReady(dc.Company, dc.Client);
                dc.Status = fbrReady ? ReadyStatusFor(dc) : "Setup Required";
            }
            else
            {
                dc.Status = ReadyStatusFor(dc);
            }

            await _repository.UpdateAsync(dc);
            var reloaded = await _repository.GetByIdAsync(challanId);
            return reloaded == null ? null : ToDto(reloaded);
        }

        public async Task<List<DeliveryChallanDto>> GetPendingChallansByCompanyAsync(int companyId)
        {
            var challans = await _repository.GetPendingChallansByCompanyAsync(companyId);
            var dtos = challans.Select(ToDto).ToList();
            await MarkAutoPurchaseBillsAsync(dtos);
            return dtos;
        }

        public async Task<PrintChallanDto?> GetPrintDataAsync(int challanId)
        {
            var dc = await _repository.GetByIdAsync(challanId);
            if (dc == null) return null;

            return new PrintChallanDto
            {
                CompanyBrandName = dc.Company?.BrandName ?? dc.Company?.Name ?? "",
                CompanyLogoPath = dc.Company?.LogoPath,
                CompanyAddress = dc.Company?.FullAddress,
                CompanyPhone = dc.Company?.Phone,
                ChallanNumber = dc.ChallanNumber,
                DeliveryDate = dc.DeliveryDate,
                ClientName = dc.Client?.Name ?? "",
                ClientAddress = dc.Client?.Address,
                ClientSite = dc.Site,
                PoNumber = dc.PoNumber,
                PoDate = dc.PoDate,
                IndentNo = dc.IndentNo,
                Notes = dc.Notes,
                Items = dc.Items.Select((i, index) => new PrintChallanItemDto
                {
                    SerialNo = index + 1,
                    Quantity = i.Quantity,
                    Description = i.Description,
                    Unit = i.Unit
                }).ToList()
            };
        }

        public async Task<int> GetTotalCountAsync()
        {
            return await _repository.GetTotalCountAsync();
        }

        public async Task<int> GetCountByCompanyAsync(int companyId)
        {
            return await _repository.GetCountByCompanyAsync(companyId);
        }

        public async Task<int> ReEvaluateSetupRequiredAsync(int companyId, int? clientId = null)
        {
            var challans = await _repository.GetSetupRequiredChallansAsync(companyId, clientId);
            var transitioned = 0;

            foreach (var dc in challans)
            {
                if (!IsFbrReady(dc.Company, dc.Client)) continue;

                var hasPo = !string.IsNullOrWhiteSpace(dc.PoNumber);
                // Imported challans go to "Imported" when they become ready;
                // native ones go to "Pending".
                dc.Status = hasPo ? ReadyStatusFor(dc) : "No PO";
                await _repository.UpdateAsync(dc);
                transitioned++;
            }

            return transitioned;
        }

        public async Task<ChallanImportResultDto> ImportHistoricalAsync(int companyId, ChallanImportPreviewDto dto)
        {
            var result = new ChallanImportResultDto
            {
                FileName = dto.FileName,
                ChallanNumber = dto.ChallanNumber,
                Success = false
            };

            // ── Validation ───────────────────────────────────────────────────
            if (dto.ChallanNumber <= 0)
            {
                result.Error = "Challan number is missing or invalid.";
                return result;
            }
            if (dto.ClientId == null || dto.ClientId <= 0)
            {
                result.Error = "Client is required.";
                return result;
            }

            var client = await _context.Clients.FindAsync(dto.ClientId.Value);
            if (client == null || client.CompanyId != companyId)
            {
                result.Error = $"Client {dto.ClientId} does not belong to this company.";
                return result;
            }

            if (await _repository.ChallanNumberExistsAsync(companyId, dto.ChallanNumber))
            {
                result.Error = $"Challan #{dto.ChallanNumber} already exists for this company.";
                return result;
            }

            // Historical imports settle at:
            //   • "Imported"        — FBR-ready and a PO is known (billable, same as Pending)
            //   • "No PO"           — FBR-ready but no PO known (will move to "Imported" when PO added)
            //   • "Setup Required"  — FBR fields incomplete (will move to "Imported"/"No PO" when fixed)
            // "Pending" is intentionally NOT used — it's reserved for natively-
            // created challans so reports can distinguish the two populations.
            var company = await _context.Companies.FindAsync(companyId);
            var fbrReady = company != null && IsFbrReady(company, client);
            var hasPo = !string.IsNullOrWhiteSpace(dto.PoNumber);
            string status = !fbrReady ? "Setup Required" : (hasPo ? "Imported" : "No PO");

            // Auto-register any new unit names that came in via the Excel
            // import so the operator can immediately configure them on the
            // Units admin screen.
            await UnitRegistry.EnsureNamesAsync(_context, dto.Items?.Select(i => i.Unit) ?? Enumerable.Empty<string>());

            var challan = new DeliveryChallan
            {
                CompanyId = companyId,
                ClientId = dto.ClientId.Value,
                ChallanNumber = dto.ChallanNumber,
                Site = string.IsNullOrWhiteSpace(dto.Site) ? null : dto.Site.Trim(),
                PoNumber = (dto.PoNumber ?? "").Trim(),
                PoDate = hasPo ? dto.PoDate : null,
                // IndentNo intentionally left null for bulk Excel imports —
                // legacy import sheets don't have an indent column. Operators
                // can fill it in afterwards via the Edit dialog if needed.
                DeliveryDate = dto.DeliveryDate,
                Status = status,
                IsImported = true,
                Items = dto.Items.Select(i => new DeliveryItem
                {
                    ItemTypeId = i.ItemTypeId,
                    Description = i.Description,
                    Quantity = i.Quantity,
                    Unit = i.Unit ?? ""
                }).ToList()
            };

            try
            {
                var inserted = await _repository.CreateImportedChallanAsync(challan);
                result.Success = true;
                result.InsertedId = inserted.Id;
            }
            catch (Exception ex)
            {
                // Audit H10: log server-side; don't hand raw ex.Message (DB/EF text)
                // back to the client in the import result.
                _logger.LogError(ex, "Historical challan import failed for one row");
                result.Error = "Import failed due to an unexpected error. See server logs.";
            }
            return result;
        }

        public async Task<DeliveryChallanDto?> DuplicateAsync(int sourceId)
        {
            var clones = await DuplicateAsync(sourceId, 1);
            return clones.FirstOrDefault();
        }

        /// <summary>
        /// Create N duplicates of a single source challan in one transaction.
        /// Returns the freshly-loaded DTO for each clone in creation order.
        ///
        /// 2026-05-08 UX upgrade: previously the operator had to click
        /// Duplicate N times (and the laggy first-click let them double-fire
        /// the request). The N-at-once flow plus the in-flight guard on the
        /// frontend resolves both issues.
        /// </summary>
        public async Task<List<DeliveryChallanDto>> DuplicateAsync(int sourceId, int count)
        {
            if (count <= 0) count = 1;
            // Hard cap so an accidental "999" entry doesn't lock the DB
            // creating a bulk run that would later need cleanup. 20 is
            // generous for any realistic same-PO-different-batch flow.
            if (count > 20) count = 20;

            var source = await _repository.GetByIdAsync(sourceId);
            if (source == null) return new();

            // Only billable-but-not-yet-billed statuses can be duplicated.
            // Cancelled / Invoiced / Setup Required / No PO are intentionally
            // excluded — duplicating those would create rows in inconsistent
            // states.
            if (source.Status != "Pending" && source.Status != "Imported")
                throw new InvalidOperationException(
                    $"Only Pending or Imported challans can be duplicated (this one is '{source.Status}').");

            // Demo (FBR sandbox) challans live in their own world — they
            // don't belong on the regular Challans page so duplicating one
            // makes no sense.
            if (source.IsDemo)
                throw new InvalidOperationException("Demo (sandbox) challans cannot be duplicated.");

            // 2026-05-08: forbid duplicating a duplicate. The original is the
            // only canonical "Challan #N" — operators can request N copies of
            // it directly via the count parameter. Letting duplicates spawn
            // their own duplicates fragments the lineage and confuses the
            // "Duplicate of #N" subtitle on the cards.
            if (source.DuplicatedFromId != null)
                throw new InvalidOperationException(
                    $"This challan is already a duplicate of #{source.ChallanNumber}. " +
                    "Open the original challan to create more copies.");

            // Audit M-13 (2026-05-13): wrap the N-at-once duplicate loop
            // in one transaction. Pre-fix, a mid-loop failure left some
            // clones persisted and others not, leaving the operator with
            // partial copies and no clean rollback.
            await using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                var clones = new List<DeliveryChallanDto>(count);
                for (int i = 0; i < count; i++)
                {
                    var clone = await _repository.DuplicateAsync(source);
                    var refreshed = await _repository.GetByIdAsync(clone.Id);
                    if (refreshed != null) clones.Add(ToDto(refreshed));
                }
                await tx.CommitAsync();
                return clones;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "DuplicateAsync transaction rolled back for source challan {SourceId} (requested count {Count})",
                    sourceId, count);
                await tx.RollbackAsync();
                throw;
            }
        }
    }
}
