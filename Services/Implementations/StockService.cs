using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Models;
using MyApp.Api.Services.Interfaces;

namespace MyApp.Api.Services.Implementations
{
    public class StockService : IStockService
    {
        private readonly AppDbContext _context;
        private readonly IPostingService _posting;
        private readonly ILogger<StockService> _logger;

        public StockService(AppDbContext context, IPostingService posting, ILogger<StockService> logger)
        {
            _context = context;
            _posting = posting;
            _logger = logger;
        }

        /// <summary>
        /// Rewrites the monthly stock-relief entries after stock has moved, so
        /// the Inventory control account keeps matching what the stock walk says
        /// the goods are worth.
        ///
        /// Callers that write movements or opening balances OUTSIDE
        /// <see cref="SyncInvoiceStockMovementsAsync"/> — the adjust endpoint,
        /// the purchase paths, the two spreadsheet importers — call this once
        /// when their document is complete, not per line.
        ///
        /// No-op when the ledger is off for the company.
        /// </summary>
        public Task RepostInventoryPeriodsAsync(int companyId, DateTime? changedFrom = null) =>
            _posting.PostInventoryPeriodsAsync(companyId, changedFrom);

        public async Task<bool> IsTrackingEnabledAsync(int companyId)
        {
            return await _context.Companies
                .Where(c => c.Id == companyId)
                .Select(c => c.InventoryTrackingEnabled)
                .FirstOrDefaultAsync();
        }

        /// <summary>
        /// Returns the subset of the supplied ItemType ids that are
        /// stock-tracked for <paramref name="companyId"/>, per the company's
        /// InventoryFlowVersion:
        ///
        ///   • V1 (legacy, default): tracked iff the ItemType has a non-empty
        ///     HSCode. Un-classified ItemTypes (no HSCode) are drafts and live
        ///     outside stock tracking on both the IN and OUT side. This is the
        ///     exact pre-2026-07 predicate — with no CompanyItemTypeSetting
        ///     override rows it is byte-identical, so the pinned reflow suite
        ///     and the two live tenants are unaffected.
        ///   • V2 (redesign): ALL non-deleted ItemTypes are inventory (HS code
        ///     is FBR metadata only), minus any the company marks FbrOnly.
        ///
        /// A per-company CompanyItemTypeSetting override wins in either version
        /// (Tracked forces in, FbrOnly forces out). Policy is loaded here so no
        /// caller can mis-gate by passing a mismatched company.
        ///
        /// 2026-05-13: the HS gate was added symmetrically to prevent phantom
        /// inventory (IN recording while OUT didn't, or vice-versa). 2026-07:
        /// generalised to the per-company flow version.
        /// </summary>
        public async Task<HashSet<int>> GetStockTrackedItemTypeIdsAsync(int companyId, IEnumerable<int> itemTypeIds)
        {
            var ids = itemTypeIds?.Where(i => i > 0).Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return new HashSet<int>();

            var flowVersion = await _context.Companies
                .Where(c => c.Id == companyId)
                .Select(c => c.InventoryFlowVersion)
                .FirstOrDefaultAsync(); // 0 for a missing company → V1 predicate below

            // Per-company overrides (honoured by both versions). Empty for the
            // reflow suite's ephemeral company, which is what keeps V1 identical.
            var overrides = await _context.CompanyItemTypeSettings
                .Where(s => s.CompanyId == companyId
                         && ids.Contains(s.ItemTypeId)
                         && s.Mode != InventoryItemMode.Default)
                .Select(s => new { s.ItemTypeId, s.Mode })
                .ToListAsync();
            var forcedTracked = overrides.Where(o => o.Mode == InventoryItemMode.Tracked)
                                         .Select(o => o.ItemTypeId).ToHashSet();
            var forcedFbrOnly = overrides.Where(o => o.Mode == InventoryItemMode.FbrOnly)
                                         .Select(o => o.ItemTypeId).ToHashSet();

            HashSet<int> tracked;
            if (flowVersion >= (byte)InventoryFlowVersion.V2Standard)
            {
                // V2: every non-deleted item type is inventory.
                tracked = (await _context.ItemTypes
                        .Where(it => ids.Contains(it.Id) && !it.IsDeleted)
                        .Select(it => it.Id)
                        .ToListAsync())
                    .ToHashSet();
            }
            else
            {
                // V1: only HS-coded item types (verbatim the old query — no
                // IsDeleted filter, so byte-identical to pre-redesign).
                tracked = (await _context.ItemTypes
                        .Where(it => ids.Contains(it.Id)
                                  && it.HSCode != null
                                  && it.HSCode != "")
                        .Select(it => it.Id)
                        .ToListAsync())
                    .ToHashSet();
            }

            tracked.UnionWith(forcedTracked);
            tracked.ExceptWith(forcedFbrOnly);
            return tracked;
        }

        /// <summary>
        /// Inserts a StockMovement row. Audit C-5 (2026-05-08): the inner
        /// SaveChangesAsync is intentional — it makes the row visible to
        /// the surrounding transaction immediately so subsequent reads
        /// (e.g. on-hand checks) see consistent state. All callers run
        /// inside their own BeginTransactionAsync block; failure here
        /// rolls back atomically with the parent bill / receipt.
        ///
        /// Future work (audit H-1): wrap this SaveChanges in a Polly
        /// retry policy keyed on SqlException 1205 (deadlock). Today a
        /// deadlock here aborts the whole bill creation. Out of scope
        /// for the C-2/C-4/C-5 batch.
        /// </summary>
        public async Task RecordMovementAsync(
            int companyId,
            int itemTypeId,
            StockMovementDirection direction,
            decimal quantity,
            StockMovementSourceType sourceType,
            int? sourceId,
            DateTime movementDate,
            string? notes = null,
            int? divisionId = null,
            decimal? unitCostExcludingTax = null,
            decimal? salesTaxRate = null)
        {
            if (quantity <= 0m) return;
            if (!await IsTrackingEnabledAsync(companyId)) return;

            // A cost only means something on the way in. Storing one against
            // an outward movement would let a sale set its own cost of goods,
            // so it is dropped here rather than trusted from the caller.
            var costIn = direction == StockMovementDirection.In && unitCostExcludingTax is > 0m
                ? Math.Round(unitCostExcludingTax.Value, 4, MidpointRounding.AwayFromZero)
                : (decimal?)null;
            var rateIn = direction == StockMovementDirection.In && salesTaxRate is >= 0m and <= 100m && costIn.HasValue
                ? Math.Round(salesTaxRate.Value, 2, MidpointRounding.AwayFromZero)
                : (decimal?)null;

            _context.StockMovements.Add(new StockMovement
            {
                CompanyId = companyId,
                DivisionId = divisionId,
                ItemTypeId = itemTypeId,
                Direction = direction,
                Quantity = quantity,
                SourceType = sourceType,
                SourceId = sourceId,
                MovementDate = movementDate,
                Notes = notes,
                UnitCostExcludingTax = costIn,
                SalesTaxRate = rateIn,
                CreatedAt = DateTime.UtcNow,
            });

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                // Surface a structured log line before letting the caller's
                // outer transaction roll back. Pre-fix this was silent —
                // the caller's catch was the only trail.
                _logger.LogError(ex,
                    "StockMovement insert failed for company={CompanyId} item={ItemTypeId} dir={Direction} qty={Qty} source={SourceType}#{SourceId}",
                    companyId, itemTypeId, direction, quantity, sourceType, sourceId);
                throw;
            }
        }

        public async Task<Dictionary<int, StockValuation.Position>> GetValuationsAsync(
            int companyId,
            IEnumerable<int> itemTypeIds,
            HashSet<int>? allowedDivisionIds = null)
        {
            var ids = itemTypeIds?.Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return new Dictionary<int, StockValuation.Position>();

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

            // The movements THEMSELVES, not a sum: an outward movement is costed
            // at the average standing when it happened, which only exists if the
            // walk sees them in order.
            var query = _context.StockMovements
                .Where(m => m.CompanyId == companyId && ids.Contains(m.ItemTypeId));
            if (allowedDivisionIds != null)
                query = query.Where(m => m.DivisionId == null || allowedDivisionIds.Contains(m.DivisionId.Value));
            var movements = await query.AsNoTracking().ToListAsync();
            var byItem = movements.GroupBy(m => m.ItemTypeId)
                .ToDictionary(g => g.Key, g => g.ToList());

            // Weighted average or FIFO by GD, per the company's costing method.
            var costing = await StockCosting.LoadAsync(_context, companyId, ids);
            var result = new Dictionary<int, StockValuation.Position>();
            foreach (var id in ids)
            {
                var open = openings.GetValueOrDefault(id);
                result[id] = costing.Compute(id,
                    open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m, open?.Rate ?? 0m,
                    byItem.GetValueOrDefault(id) ?? new List<StockMovement>());
            }
            return result;
        }

        public async Task<Dictionary<int, List<StockPriceTierDto>>?> GetFifoPriceTiersAsync(
            int companyId,
            IEnumerable<int> itemTypeIds,
            DateTime asOf,
            HashSet<int>? allowedDivisionIds = null)
        {
            var ids = itemTypeIds?.Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return null;
            var costing = await StockCosting.LoadAsync(_context, companyId, ids);
            if (!costing.IsFifo) return null;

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
            var query = _context.StockMovements
                .Where(m => m.CompanyId == companyId && ids.Contains(m.ItemTypeId));
            if (allowedDivisionIds != null)
                query = query.Where(m => m.DivisionId == null || allowedDivisionIds.Contains(m.DivisionId.Value));
            var byItem = (await query.AsNoTracking().ToListAsync())
                .GroupBy(m => m.ItemTypeId).ToDictionary(g => g.Key, g => g.ToList());

            var month = new DateTime(asOf.Year, asOf.Month, 1);
            var result = new Dictionary<int, List<StockPriceTierDto>>();
            foreach (var id in ids)
            {
                var open = openings.GetValueOrDefault(id);
                var r = costing.Detailed(id, open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m,
                    open?.Rate ?? 0m, byItem.GetValueOrDefault(id) ?? new List<StockMovement>());
                result[id] = GdFifoValuation.NextConsumption(r, asOf)
                    .Select(p => new StockPriceTierDto
                    {
                        GdNumber = p.GdNumber,
                        Claimed = GdFifoValuation.ClaimedFor(p, month),
                        Quantity = p.Quantity,
                        ValueExcludingTax = Math.Round(p.Value, 2, MidpointRounding.AwayFromZero),
                        UnitCost = p.Quantity > 0m
                            ? Math.Round(p.Value / p.Quantity, 4, MidpointRounding.AwayFromZero) : 0m,
                        Description = p.Description?.Trim(),
                    })
                    .ToList();
            }
            return result;
        }

        public async Task<Dictionary<int, ImportedTaxRate.Verdict>> GetImportedTaxRatesAsync(
            int companyId,
            IEnumerable<int>? itemTypeIds)
        {
            // Null asks for every item this company holds a rate record for.
            var ids = itemTypeIds?.Where(i => i > 0).Distinct().ToList();
            var result = new Dictionary<int, ImportedTaxRate.Verdict>();
            if (ids is { Count: 0 }) return result;

            // A company that keeps no stock has no GD or opening records: the
            // item's own sale type says its rate (18% standard, 25% SRO 297).
            // With no ids there is nothing to list -- the pickers already keep
            // SRO 297 items under SN024 by their sale type.
            var company = await _context.Companies.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == companyId);
            if (company is { InventoryTrackingEnabled: false })
            {
                if (ids == null) return result;
                var items = await _context.ItemTypes.AsNoTracking()
                    .Where(it => ids.Contains(it.Id))
                    .Select(it => new { it.Id, it.HSCode, it.SaleType })
                    .ToListAsync();
                foreach (var it in items)
                {
                    var rate = ImportedTaxRate.RateOfSaleType(FbrSaleTypeDefaults.Resolve(it.SaleType, company));
                    if (rate == null) continue;
                    result[it.Id] = ImportedTaxRate.Resolve(it.Id, it.HSCode,
                        new[] { new ImportedTaxRate.Evidence(ImportedTaxRate.EvidenceKind.SaleType, rate.Value) });
                }
                return result;
            }

            var openingQ = _context.OpeningStockBalances.AsNoTracking()
                .Where(o => o.CompanyId == companyId && o.SalesTaxRate > 0m);
            // GD lines of THIS company's consignments only. An Ambiguous line matched
            // more than one balance and no guess was made, so its item link is not
            // evidence of anything.
            var gdQ = _context.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ItemTypeId != null
                         && l.ImportConsignment.CompanyId == companyId
                         && l.Disposition != GdCostingDisposition.Ambiguous
                         && l.SalesTaxRate > 0m);
            // Goods genuinely taken IN: purchases and goods receipts. Never the
            // sale side — a credit note returning goods is an inward movement too,
            // and counting it would let an item wrongly sold at 18% and then
            // credited turn its own record "mixed", disarming the very check
            // that should have stopped the sale. Adjustments are corrections, not
            // intake; the GD costing import posts through opening balances.
            var receivedQ = _context.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId
                         && m.Direction == StockMovementDirection.In
                         && (m.SourceType == StockMovementSourceType.PurchaseBill
                             || m.SourceType == StockMovementSourceType.GoodsReceipt)
                         && m.SalesTaxRate != null && m.SalesTaxRate > 0m);
            if (ids != null)
            {
                openingQ = openingQ.Where(o => ids.Contains(o.ItemTypeId));
                gdQ = gdQ.Where(l => ids.Contains(l.ItemTypeId!.Value));
                receivedQ = receivedQ.Where(m => ids.Contains(m.ItemTypeId));
            }

            var openings = await openingQ
                .Select(o => new { o.ItemTypeId, o.SalesTaxRate })
                .Distinct()
                .ToListAsync();
            var gdLines = await gdQ
                .Select(l => new
                {
                    ItemTypeId = l.ItemTypeId!.Value,
                    l.SalesTaxRate,
                    l.HsCode,
                    l.ImportConsignment.GdNumber,
                    l.ImportConsignment.GdDate,
                })
                .ToListAsync();
            // A company that buys a lot has many receipts per item; only the
            // distinct rates matter here.
            var received = await receivedQ
                .Select(m => new { m.ItemTypeId, Rate = m.SalesTaxRate!.Value })
                .Distinct()
                .ToListAsync();

            var itemIds = ids ?? openings.Select(o => o.ItemTypeId)
                .Concat(gdLines.Select(g => g.ItemTypeId))
                .Concat(received.Select(r => r.ItemTypeId))
                .Distinct()
                .ToList();
            if (itemIds.Count == 0) return result;

            // The item's own code, to check each GD line against. Only the code is
            // read, and nothing about the item is returned, so an id the caller
            // cannot see discloses nothing: it simply has no records here.
            var hsByItem = await _context.ItemTypes.AsNoTracking()
                .Where(it => itemIds.Contains(it.Id))
                .Select(it => new { it.Id, it.HSCode })
                .ToDictionaryAsync(x => x.Id, x => x.HSCode);

            var gdByItem = gdLines.ToLookup(g => g.ItemTypeId);
            var openByItem = openings.ToLookup(o => o.ItemTypeId);
            var recvByItem = received.ToLookup(r => r.ItemTypeId);
            foreach (var id in itemIds)
            {
                var evidence = new List<ImportedTaxRate.Evidence>();
                evidence.AddRange(gdByItem[id].Select(g =>
                    new ImportedTaxRate.Evidence(ImportedTaxRate.EvidenceKind.Gd, g.SalesTaxRate,
                        g.HsCode, g.GdNumber, g.GdDate)));
                evidence.AddRange(openByItem[id].Select(o =>
                    new ImportedTaxRate.Evidence(ImportedTaxRate.EvidenceKind.Opening, o.SalesTaxRate)));
                evidence.AddRange(recvByItem[id].Select(r =>
                    new ImportedTaxRate.Evidence(ImportedTaxRate.EvidenceKind.Received, r.Rate)));
                result[id] = ImportedTaxRate.Resolve(id, hsByItem.GetValueOrDefault(id), evidence);
            }
            return result;
        }

        public async Task<decimal> GetOnHandAsync(int companyId, int itemTypeId, DateTime? asOfDate = null,
            HashSet<int>? allowedDivisionIds = null)
        {
            var dict = await GetOnHandBulkAsync(companyId, new[] { itemTypeId }, asOfDate, allowedDivisionIds);
            return dict.TryGetValue(itemTypeId, out var qty) ? qty : 0m;
        }

        public async Task<Dictionary<int, decimal>> GetOnHandBulkAcrossCompaniesAsync(
            IEnumerable<int> companyIds,
            IEnumerable<int> itemTypeIds,
            DateTime? asOfDate = null,
            Dictionary<int, HashSet<int>>? divisionRestrictionsByCompany = null)
        {
            var cids = companyIds?.Distinct().ToList() ?? new List<int>();
            var iids = itemTypeIds?.Distinct().ToList() ?? new List<int>();
            if (cids.Count == 0 || iids.Count == 0) return new Dictionary<int, decimal>();

            // Filter to tracking-enabled companies up front. Companies with
            // tracking off contribute nothing (no opening balances or
            // movements are authored when the flag is off; reads still
            // exist for any data already in those tables, but operationally
            // an admin-toggled-off company has zero meaningful inventory
            // state to report).
            var trackedCids = await _context.Companies
                .Where(c => cids.Contains(c.Id) && c.InventoryTrackingEnabled)
                .Select(c => c.Id)
                .ToListAsync();
            if (trackedCids.Count == 0) return new Dictionary<int, decimal>();

            // Single SQL trip each for opening balances and movements,
            // grouped by ItemTypeId across the tracked-company subset.
            // Openings are company-level and never division-filtered (D1).
            var openingQ = _context.OpeningStockBalances
                .Where(o => trackedCids.Contains(o.CompanyId) && iids.Contains(o.ItemTypeId));
            if (asOfDate.HasValue)
                openingQ = openingQ.Where(o => o.AsOfDate <= asOfDate.Value);
            var openings = await openingQ
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new { ItemTypeId = g.Key, Qty = g.Sum(o => o.Quantity) })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x.Qty);

            // Movements: companies where the caller is division-restricted
            // need a per-company division filter, which one grouped query
            // can't express — split them out (one extra query per restricted
            // company; the common case has zero).
            var restrictions = divisionRestrictionsByCompany ?? new Dictionary<int, HashSet<int>>();
            var openCids = trackedCids.Where(c => !restrictions.ContainsKey(c)).ToList();
            var moves = new List<(int ItemTypeId, StockMovementDirection Direction, decimal Qty)>();

            if (openCids.Count > 0)
            {
                var movQ = _context.StockMovements
                    .Where(m => openCids.Contains(m.CompanyId) && iids.Contains(m.ItemTypeId));
                if (asOfDate.HasValue)
                    movQ = movQ.Where(m => m.MovementDate <= asOfDate.Value);
                moves.AddRange((await movQ
                    .GroupBy(m => new { m.ItemTypeId, m.Direction })
                    .Select(g => new { g.Key.ItemTypeId, g.Key.Direction, Qty = g.Sum(m => m.Quantity) })
                    .ToListAsync())
                    .Select(x => (x.ItemTypeId, x.Direction, x.Qty)));
            }
            foreach (var cid in trackedCids.Where(restrictions.ContainsKey))
            {
                var allowed = restrictions[cid];
                var movQ = _context.StockMovements
                    .Where(m => m.CompanyId == cid && iids.Contains(m.ItemTypeId)
                             && (m.DivisionId == null || allowed.Contains(m.DivisionId.Value)));
                if (asOfDate.HasValue)
                    movQ = movQ.Where(m => m.MovementDate <= asOfDate.Value);
                moves.AddRange((await movQ
                    .GroupBy(m => new { m.ItemTypeId, m.Direction })
                    .Select(g => new { g.Key.ItemTypeId, g.Key.Direction, Qty = g.Sum(m => m.Quantity) })
                    .ToListAsync())
                    .Select(x => (x.ItemTypeId, x.Direction, x.Qty)));
            }

            var result = new Dictionary<int, decimal>();
            foreach (var id in iids)
            {
                decimal onHand = openings.TryGetValue(id, out var op) ? op : 0m;
                foreach (var m in moves.Where(x => x.ItemTypeId == id))
                {
                    onHand += m.Direction == StockMovementDirection.In ? m.Qty : -m.Qty;
                }
                result[id] = onHand;
            }
            return result;
        }

        public async Task<Dictionary<int, decimal>> GetOnHandBulkAsync(
            int companyId,
            IEnumerable<int> itemTypeIds,
            DateTime? asOfDate = null,
            HashSet<int>? allowedDivisionIds = null)
        {
            var ids = itemTypeIds?.Distinct().ToList() ?? new List<int>();
            if (ids.Count == 0) return new Dictionary<int, decimal>();

            // Opening balances bucketed by item type — these are unconditional,
            // they exist independent of tracking-enabled. The flag only gates
            // *writes*, not reads, so the dashboard works the moment a company
            // turns tracking on (given the opening balances are already entered).
            // Opening balances are company-level by design and stay visible to
            // division-restricted users (policy D1) — no division filter here.
            var openingQ = _context.OpeningStockBalances
                .Where(o => o.CompanyId == companyId && ids.Contains(o.ItemTypeId));
            if (asOfDate.HasValue)
                openingQ = openingQ.Where(o => o.AsOfDate <= asOfDate.Value);
            var openings = await openingQ
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new { ItemTypeId = g.Key, Qty = g.Sum(o => o.Quantity) })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x.Qty);

            // Net of In − Out from the movement log. Division-RBAC scope:
            // restricted callers see company-level movements plus their own
            // divisions' — other divisions' traffic is excluded from the sum.
            var movQ = _context.StockMovements
                .Where(m => m.CompanyId == companyId && ids.Contains(m.ItemTypeId));
            if (allowedDivisionIds != null)
                movQ = movQ.Where(m => m.DivisionId == null || allowedDivisionIds.Contains(m.DivisionId.Value));
            if (asOfDate.HasValue)
                movQ = movQ.Where(m => m.MovementDate <= asOfDate.Value);
            var moves = await movQ
                .GroupBy(m => new { m.ItemTypeId, m.Direction })
                .Select(g => new { g.Key.ItemTypeId, g.Key.Direction, Qty = g.Sum(m => m.Quantity) })
                .ToListAsync();

            var result = new Dictionary<int, decimal>();
            foreach (var id in ids)
            {
                decimal onHand = openings.TryGetValue(id, out var op) ? op : 0m;
                foreach (var m in moves.Where(x => x.ItemTypeId == id))
                {
                    onHand += m.Direction == StockMovementDirection.In ? m.Qty : -m.Qty;
                }
                result[id] = onHand;
            }
            return result;
        }

        /// <summary>
        /// Syncs the document's movements, then reposts the affected months.
        ///
        /// The repost is deliberately OUTSIDE the sync body: that body returns
        /// early on several paths — an FBR-excluded bill, a cancelled one, a
        /// value-only note, a demo bill — and every one of those PURGES
        /// movements, which changes stock just as much as adding them does.
        /// Putting the call at each return was how a path would eventually be
        /// missed.
        /// </summary>
        public async Task SyncInvoiceStockMovementsAsync(Invoice invoice)
        {
            if (invoice == null) return;
            var priorDate = await SyncInvoiceStockMovementsCoreAsync(invoice);
            // A bill re-dated LATER still left its old month's relief behind,
            // so the repost starts at whichever of the two dates is earlier.
            var from = priorDate.HasValue && priorDate.Value < invoice.Date ? priorDate.Value : invoice.Date;
            await RepostInventoryPeriodsAsync(invoice.CompanyId, from);
        }

        /// <summary>Returns the earliest date this invoice's movements carried
        /// before the sync, when the sync moved them; null otherwise.</summary>
        private async Task<DateTime?> SyncInvoiceStockMovementsCoreAsync(Invoice invoice)
        {
            if (!await IsTrackingEnabledAsync(invoice.CompanyId)) return null;

            // 2026-07-02: an FBR-EXCLUDED document must hold NO stock
            // movements — exclusion marks the bill as not a real supply
            // (internal sample, duplicate, retained-but-void record), so any
            // deduction it made is reversed here. Re-including the bill runs
            // this sync again and re-inserts the movements below (only for
            // classified item types with quantity, per the tracked-item gate).
            // Cancelled bills are handled the same way defensively —
            // CancelAsync purges too, but this keeps the invariant local.
            if (invoice.IsFbrExcluded || invoice.IsCancelled)
            {
                var purge = await _context.StockMovements
                    .Where(m => m.CompanyId == invoice.CompanyId
                             && m.SourceType == StockMovementSourceType.Invoice
                             && m.SourceId == invoice.Id)
                    .ToListAsync();
                if (purge.Count > 0)
                {
                    _context.StockMovements.RemoveRange(purge);
                    await _context.SaveChangesAsync();
                }
                return purge.Count > 0 ? purge.Min(m => m.MovementDate) : null;
            }

            // Notes move goods ONLY when NoteAffectsStock is set (industry
            // pattern: physical return is separate from the financial
            // adjustment — a discount/rate-change note must not touch
            // inventory). A value-only note is purged like an excluded bill.
            var isNote = invoice.DocumentType == 9 || invoice.DocumentType == 10;
            if (isNote && invoice.NoteAffectsStock != true)
            {
                var valueOnly = await _context.StockMovements
                    .Where(m => m.CompanyId == invoice.CompanyId
                             && m.SourceType == StockMovementSourceType.Invoice
                             && m.SourceId == invoice.Id)
                    .ToListAsync();
                if (valueOnly.Count > 0)
                {
                    _context.StockMovements.RemoveRange(valueOnly);
                    await _context.SaveChangesAsync();
                }
                return valueOnly.Count > 0 ? valueOnly.Min(m => m.MovementDate) : null;
            }

            // Direction depends on the document type:
            //   • Sale Invoice (4/null) → OUT (goods leave)
            //   • Credit Note (10)      → IN  (a sales return — goods come back)
            //   • Debit Note (9)        → OUT (extra goods shipped beyond the
            //     original invoice — the upward-adjustment case with goods)
            // Notes reuse SourceType.Invoice + SourceId=note.Id so the existing
            // cancel/delete purges (which filter by SourceId) clean them up.
            var dir = invoice.DocumentType == 10
                ? StockMovementDirection.In
                : StockMovementDirection.Out;

            // Demo (sandbox) bills never represent real shipments — make sure
            // they hold no movements for this direction, then stop.
            if (invoice.IsDemo)
            {
                var demoStale = await _context.StockMovements
                    .Where(m => m.CompanyId == invoice.CompanyId
                             && m.SourceType == StockMovementSourceType.Invoice
                             && m.SourceId == invoice.Id
                             && m.Direction == dir)
                    .ToListAsync();
                if (demoStale.Count > 0)
                {
                    _context.StockMovements.RemoveRange(demoStale);
                    await _context.SaveChangesAsync();
                }
                return demoStale.Count > 0 ? demoStale.Min(m => m.MovementDate) : null;
            }

            // 2026-05-12: use the FBR-facing adjusted qty when an overlay
            // exists. Pre-fix this used InvoiceItem.Quantity (the real
            // bill qty), but the operator's stock ledger needs to align
            // with what they're filing — if 116 was reported to FBR for
            // a row, 116 should leave inventory, not the 1 unit on the
            // printed bill. The decomposition was a tax-claim choice;
            // the dashboard reflects that choice consistently.
            //
            // Load adjustments fresh from the DB to avoid relying on EF
            // nav-property fixup — the calling save may have just added
            // the overlay row in the same transaction.
            var overlayQtyByItemId = await _context.InvoiceItemAdjustments
                .Where(a => a.InvoiceId == invoice.Id && a.AdjustedQuantity != null)
                .ToDictionaryAsync(a => a.InvoiceItemId, a => a.AdjustedQuantity!.Value);

            // 2026-05-13: gate stock OUT on the ItemType being classified
            // (HSCode non-empty). Un-classified ItemTypes are drafts —
            // saving a bill against one must not decrement inventory.
            // See GetStockTrackedItemTypeIdsAsync for the policy.
            var trackedItemTypeIds = await GetStockTrackedItemTypeIdsAsync(
                invoice.CompanyId,
                invoice.Items.Where(i => i.ItemTypeId.HasValue).Select(i => i.ItemTypeId!.Value));

            // Desired net per ItemType from the current lines (overlay-aware,
            // classified-only) — exactly what the movements below would hold.
            var desired = new Dictionary<int, decimal>();
            foreach (var item in invoice.Items)
            {
                if (!item.ItemTypeId.HasValue) continue;
                if (!trackedItemTypeIds.Contains(item.ItemTypeId.Value)) continue;
                if (item.KeepInStock) continue;   // filed by hand, operator kept it in stock
                var q = overlayQtyByItemId.TryGetValue(item.Id, out var adjQty) ? adjQty : StockOutQuantity.Of(item.StockQuantity, item.Quantity);
                if (q <= 0m) continue;
                desired.TryGetValue(item.ItemTypeId.Value, out var cur);
                desired[item.ItemTypeId.Value] = cur + q;
            }

            // What this invoice already posted (this direction), per ItemType.
            var postedRows = await _context.StockMovements
                .Where(m => m.CompanyId == invoice.CompanyId
                         && m.SourceType == StockMovementSourceType.Invoice
                         && m.SourceId == invoice.Id
                         && m.Direction == dir)
                .ToListAsync();
            var posted = postedRows.GroupBy(m => m.ItemTypeId)
                .ToDictionary(g => g.Key, g => g.Sum(m => m.Quantity));
            DateTime? priorDate = postedRows.Count > 0 ? postedRows.Min(m => m.MovementDate) : null;

            // No-op guard: if the current lines would post exactly what's
            // already on the ledger, the movements stay -- but they must still
            // carry the bill's DATE and division. A bill entered with today's
            // date and corrected afterwards changes no quantity, and testing
            // quantities alone left its stock leaving in the month it was typed
            // (2026-10-03: 18 importer movements, 13 in the wrong month, which
            // moved sales between monthly stock sheets and COGS reliefs).
            if (desired.Count == posted.Count
                && desired.All(kv => posted.TryGetValue(kv.Key, out var q) && q == kv.Value))
            {
                var drifted = postedRows
                    .Where(m => m.MovementDate != invoice.Date || m.DivisionId != invoice.DivisionId)
                    .ToList();
                if (drifted.Count == 0) return null;
                foreach (var m in drifted)
                {
                    m.MovementDate = invoice.Date;
                    m.DivisionId = invoice.DivisionId;
                }
                await _context.SaveChangesAsync();
                return priorDate;
            }

            // Something changed — rebuild this invoice's movements 1:1 with the
            // current lines: delete the prior set (this direction) and re-insert
            // fresh. Keeping movements scoped to the invoice's current state
            // keeps on-hand math simple and avoids stale rows accumulating.
            if (postedRows.Count > 0)
            {
                _context.StockMovements.RemoveRange(postedRows);
            }

            foreach (var item in invoice.Items)
            {
                if (!item.ItemTypeId.HasValue) continue;
                if (!trackedItemTypeIds.Contains(item.ItemTypeId.Value)) continue;
                if (item.KeepInStock) continue;   // filed by hand, operator kept it in stock
                var effectiveQty = overlayQtyByItemId.TryGetValue(item.Id, out var adjQty)
                    ? adjQty
                    : StockOutQuantity.Of(item.StockQuantity, item.Quantity);
                if (effectiveQty <= 0) continue;

                var hasOverlay = overlayQtyByItemId.ContainsKey(item.Id);
                var docLabel = invoice.DocumentType == 10 ? "Credit Note"
                             : invoice.DocumentType == 9 ? "Debit Note"
                             : "Bill";
                _context.StockMovements.Add(new StockMovement
                {
                    CompanyId = invoice.CompanyId,
                    DivisionId = invoice.DivisionId,
                    ItemTypeId = item.ItemTypeId.Value,
                    Direction = dir,
                    // 2026-05-12: stored at full decimal(18,4) precision.
                    // Previously truncated to int (lost fractional KG /
                    // Liter / Carat sales).
                    Quantity = effectiveQty,
                    SourceType = StockMovementSourceType.Invoice,
                    SourceId = invoice.Id,
                    MovementDate = invoice.Date,
                    Notes = hasOverlay
                        ? $"{docLabel} #{invoice.InvoiceNumber} saved (FBR-adjusted qty {effectiveQty:0.####}, row qty {item.Quantity:0.####})"
                        : item.StockQuantity.HasValue
                            ? $"{docLabel} #{invoice.InvoiceNumber} saved ({effectiveQty:0.####} of {item.Quantity:0.####} {item.UOM} billed: what the amount buys)"
                            : $"{docLabel} #{invoice.InvoiceNumber} saved",
                    CreatedAt = DateTime.UtcNow,
                });
            }

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                _logger.LogError(ex,
                    "SyncInvoiceStockMovements failed for invoice={InvoiceId} company={CompanyId}",
                    invoice.Id, invoice.CompanyId);
                throw;
            }
            return priorDate;
        }

        public async Task<List<StockShortage>> CheckAvailabilityAsync(
            int companyId,
            IEnumerable<StockRequirement> required)
        {
            // When tracking is off, the operator hasn't opted in to the guard.
            // No blocking — they can still post bills to FBR exactly as before.
            if (!await IsTrackingEnabledAsync(companyId))
                return new List<StockShortage>();

            // Sum requirements per ItemTypeId — the same item type can appear
            // on multiple lines, and we need the TOTAL demand to compare
            // against on-hand. Without this aggregation, a 30-then-30
            // split would each pass individually but jointly oversell.
            var demand = required
                .Where(r => r.ItemTypeId > 0 && r.Quantity > 0)
                .GroupBy(r => r.ItemTypeId)
                .Select(g => new
                {
                    ItemTypeId = g.Key,
                    Quantity = g.Sum(x => x.Quantity),
                    ItemName = g.First().ItemName ?? "",
                })
                .ToList();
            if (demand.Count == 0) return new List<StockShortage>();

            // 2026-05-13: skip un-classified ItemTypes (HSCode empty).
            // Stock OUT will not be recorded for them either (see
            // SyncInvoiceStockMovementsAsync), so it would be wrong to
            // block the save on an availability check that the save
            // itself won't honor.
            var tracked = await GetStockTrackedItemTypeIdsAsync(companyId, demand.Select(d => d.ItemTypeId));
            demand = demand.Where(d => tracked.Contains(d.ItemTypeId)).ToList();
            if (demand.Count == 0) return new List<StockShortage>();

            var onHand = await GetOnHandBulkAsync(companyId, demand.Select(d => d.ItemTypeId));

            var shortages = new List<StockShortage>();
            foreach (var d in demand)
            {
                var have = onHand.TryGetValue(d.ItemTypeId, out var q) ? q : 0m;
                if (have < d.Quantity)
                {
                    shortages.Add(new StockShortage(
                        ItemTypeId: d.ItemTypeId,
                        ItemName: d.ItemName,
                        RequiredQuantity: d.Quantity,
                        OnHandQuantity: have,
                        ShortBy: d.Quantity - have));
                }
            }
            return shortages;
        }
    }
}
