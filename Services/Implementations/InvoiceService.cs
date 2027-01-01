using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Models;
using MyApp.Api.Repositories.Interfaces;
using MyApp.Api.Services.Interfaces;
using MyApp.Api.Services.Tax;

namespace MyApp.Api.Services.Implementations
{
    public partial class InvoiceService : IInvoiceService
    {
        public async Task<bool> SetTaxInvoiceGroupingAsync(int id, bool grouped)
        {
            return await _context.Invoices.Where(i => i.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.GroupTaxInvoiceByItemType, grouped)) > 0;
        }

        private readonly IInvoiceRepository _invoiceRepo;
        private readonly IDeliveryChallanRepository _challanRepo;
        private readonly ICompanyRepository _companyRepo;
        private readonly IClientRepository _clientRepo;
        private readonly AppDbContext _context;
        private readonly Microsoft.Extensions.Configuration.IConfiguration _config;
        // Max Rs. the FBR (overlay) subtotal / a narrow edit may differ from the
        // delivery-bill subtotal before it is treated as a real total change:
        // an "out of date" adjustment (badge + blocked Validate/Submit) or a
        // rejected narrow edit. The tax consultant's qty / unit-price tweaks
        // round a few rupees away from the bill; that is acceptable and must not
        // block submission. Operator-tunable via Invoice:NarrowEditTotalTolerancePkr
        // (appsettings.json, default 10). FbrService reads the same key so its
        // Validate/Submit gate always agrees with this flag.
        private readonly decimal _totalTolerancePkr;
        private readonly IAuditLogService _auditLog;
        // 2026-05-12: injected so every invoice save (create / update /
        // narrow-edit) can sync the StockMovement rows for the bill.
        // The deduction now happens on save, not on FBR submit, so the
        // next bill picking the same Item Type sees reduced on-hand
        // (and the availability pre-flight kicks in) without waiting
        // for the operator to validate / submit.
        private readonly IStockService _stock;
        private readonly IPostingService _posting;
        // 2026-05-13: used by the standalone + update paths to auto-fill
        // the FBR-recommended UOM when the operator picked an HSCode but
        // left UOM blank. Also lets the server reject "no UOM AND no
        // HSCode" combos with a clear message instead of silently
        // falling back to the company default.
        private readonly ITaxMappingEngine _taxEngine;
        private readonly ILogger<InvoiceService> _logger;
        private readonly IItemTypeService _itemTypes;
        private readonly IFbrService _filingFbr;

        private readonly LocalPurchaseSyncService _purchases;

        public InvoiceService(
            IInvoiceRepository invoiceRepo,
            IDeliveryChallanRepository challanRepo,
            ICompanyRepository companyRepo,
            IClientRepository clientRepo,
            AppDbContext context,
            Microsoft.Extensions.Configuration.IConfiguration config,
            IAuditLogService auditLog,
            IStockService stock,
            ITaxMappingEngine taxEngine,
            IPostingService posting,
            ILogger<InvoiceService> logger,
            IItemTypeService itemTypes,
            IFbrService filingFbr,
            LocalPurchaseSyncService purchases)
        {
            _purchases = purchases;
            _invoiceRepo = invoiceRepo;
            _challanRepo = challanRepo;
            _companyRepo = companyRepo;
            _clientRepo = clientRepo;
            _context = context;
            _config = config;
            _totalTolerancePkr = config.GetValue<decimal?>("Invoice:NarrowEditTotalTolerancePkr") ?? 10m;
            _logger = logger;
            _auditLog = auditLog;
            _stock = stock;
            _taxEngine = taxEngine;
            _posting = posting;
            _itemTypes = itemTypes;
            _filingFbr = filingFbr;
        }

        /// <summary>
        /// UOM resolution policy applied to invoice / standalone-invoice
        /// lines (2026-05-13).
        ///
        /// Rules:
        ///   • If the operator typed a UOM, use it (after registering it
        ///     in the Units table for the autocomplete to pick up).
        ///   • If a linked ItemType carries a UOM, inherit it.
        ///   • If an HSCode is provided but UOM is blank, ask the tax
        ///     engine for the FBR-recommended UOM and use that (also
        ///     register it in Units).
        ///   • Otherwise — neither operator UOM, ItemType UOM, nor HSCode —
        ///     throw. Pre-fix the silent fallback to a company default
        ///     hid missing-UOM bugs that later failed FBR submission.
        /// </summary>
        private async Task<(string Uom, int? FbrUomId)> ResolveUomAsync(
            int companyId,
            string? operatorUom,
            int? operatorFbrUomId,
            ItemType? linkedItemType,
            string? hsCode,
            string itemDescription)
        {
            if (!string.IsNullOrWhiteSpace(operatorUom))
            {
                await UnitRegistry.EnsureNamesAsync(_context, new[] { operatorUom });
                return (operatorUom!, operatorFbrUomId ?? linkedItemType?.FbrUOMId);
            }
            if (!string.IsNullOrWhiteSpace(linkedItemType?.UOM))
                return (linkedItemType!.UOM!, operatorFbrUomId ?? linkedItemType.FbrUOMId);

            if (!string.IsNullOrWhiteSpace(hsCode))
            {
                try
                {
                    var suggested = await _taxEngine.SuggestDefaultUomAsync(companyId, hsCode!);
                    if (suggested != null && !string.IsNullOrWhiteSpace(suggested.Description))
                    {
                        await UnitRegistry.EnsureNamesAsync(_context, new[] { suggested.Description });
                        return (suggested.Description, suggested.UOM_ID);
                    }
                }
                catch
                {
                    // FBR token missing / network down — fall through to
                    // the required-UOM error below. Operator can still
                    // save by typing a UOM explicitly.
                }
            }

            throw new InvalidOperationException(
                $"UOM is required for item '{itemDescription}'. " +
                "Pick a UOM from the autocomplete, OR pick an HS Code so " +
                "the FBR-recommended UOM can be auto-filled.");
        }

        /// <summary>
        /// Reject fractional quantities (e.g. 2.5 Pcs) for any line whose
        /// UOM has AllowsDecimalQuantity = false. Same contract as the
        /// matching helper in DeliveryChallanService — the bill-edit form
        /// gates this client-side, this is the server-side guard.
        /// </summary>
        private async Task ValidateUpdateItemDecimalQuantitiesAsync(List<UpdateInvoiceItemDto> items)
        {
            var unitNames = items
                .Select(i => i.UOM)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unitNames.Count == 0) return;

            var unitConfig = await _context.Units
                .Where(u => unitNames.Contains(u.Name))
                .Select(u => new { u.Name, u.AllowsDecimalQuantity })
                .ToListAsync();
            var allowsDecimal = unitConfig.ToDictionary(
                u => u.Name, u => u.AllowsDecimalQuantity,
                StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                if (item.Quantity == Math.Truncate(item.Quantity)) continue;
                var unit = item.UOM ?? "";
                if (!allowsDecimal.TryGetValue(unit, out var allows) || !allows)
                {
                    throw new InvalidOperationException(
                        $"Quantity '{item.Quantity}' for unit '{unit}' must be a whole number. " +
                        $"Enable decimal quantity for this unit on the Units admin page if fractions are allowed.");
                }
            }
        }

        /// <summary>
        /// Invoice (bill) is editable until it has been successfully submitted to FBR.
        /// A cancelled (voided) bill is locked too — it is kept only as a
        /// numbered record and must never be re-opened for editing.
        /// </summary>
        private static bool IsInvoiceEditable(Invoice inv) => SalesDocumentRules.BillEditable(inv);

        // A note copies its bill's lines and amounts when it is made. A bill
        // excluded from FBR stays editable, so once a note stands against it
        // the bill is frozen until the note is voided.
        private async Task AssertNoLiveNoteAsync(int invoiceId, string action)
        {
            if (await _context.Invoices.AnyAsync(n => n.OriginalInvoiceId == invoiceId && !n.IsCancelled))
                throw new InvalidOperationException($"This bill has a live credit or debit note. Void the note before you {action}.");
        }

        /// <summary>
        /// Computes which per-item FBR fields are missing so the UI can show a
        /// friendly "FBR Setup Incomplete" status with actionable details.
        /// </summary>
        private static List<string> ComputeFbrMissing(Invoice inv)
        {
            var missing = new List<string>();
            if (inv.Company == null || inv.Client == null || !FbrSetupRules.IsReady(inv.Company, inv.Client))
                missing.Add("Seller or buyer FBR setup");
            if (inv.Items == null || !inv.Items.Any()) return missing;
            var items = TaxFilingProjection.Lines(inv);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                var n = i + 1;
                // Dual-book (2026-07-15): FBR readiness is judged on the
                // EFFECTIVE line — the Invoice-mode overlay when present,
                // else the bill row — because that is exactly what Validate /
                // Submit send. A bill whose base line carries a non-HS
                // "declared" type but was reclassified to an HS-coded type in
                // the overlay is FBR-ready; reading the base would wrongly
                // flag it "missing HS Code". Mirrors
                // FbrService.ApplyAdjustmentOverlay's precedence.
                var a = it.Adjustment;
                var hsCode = a?.AdjustedHSCode ?? it.HSCode;
                var saleType = a?.AdjustedSaleType ?? it.SaleType;
                var uom = a?.AdjustedUOM ?? it.UOM;
                var fbrUomId = a?.AdjustedFbrUOMId ?? it.FbrUOMId;
                var unitPrice = a?.AdjustedUnitPrice ?? it.UnitPrice;
                if (string.IsNullOrWhiteSpace(hsCode))
                    missing.Add($"Item {n}: HS Code");
                if (string.IsNullOrWhiteSpace(saleType))
                    missing.Add($"Item {n}: Sale Type");
                if (fbrUomId == null && string.IsNullOrWhiteSpace(uom))
                    missing.Add($"Item {n}: UOM");
                if (unitPrice <= 0)
                    missing.Add($"Item {n}: Unit Price");
            }
            return missing;
        }

        /// <summary>
        /// The FBR-facing effective line value for PRINT/DISPLAY: the tax
        /// consultant's adjusted line total ONLY when they numerically adjusted
        /// the line (changed qty or unit price); otherwise the live bill line
        /// total. This keeps the printed value consistent with the printed
        /// quantity (AdjustedQuantity ?? Quantity) even after a later bill edit
        /// — the frozen AdjustedLineTotal snapshot (always stored now) is a
        /// drift-detection reference only, never a standalone print value.
        /// </summary>
        private static decimal EffectivePrintLineTotal(InvoiceItem ii)
        {
            var a = ii.Adjustment;
            if (a != null && (a.AdjustedQuantity.HasValue || a.AdjustedUnitPrice.HasValue))
                return a.AdjustedLineTotal ?? ii.LineTotal;
            return ii.LineTotal;
        }

        /// <summary>What the customer actually pays: the grand total less
        /// anything they withhold at source and remit to FBR on our behalf.
        /// Equal to the grand total on every invoice that withholds nothing,
        /// which is all of them until an operator says otherwise.</summary>
        private static decimal Collectible(Invoice inv) =>
            CommercialTotalCalculator.Collectible(inv.GrandTotal, inv.WithholdingTaxAmount, inv.FreightCharges);

        /// <summary>Allocate tax pennies so grouped and individual layouts retain the same total.</summary>
        private static void ReconcilePrintTaxes(List<PrintTaxItemDto> rows, decimal rate)
        {
            static void Allocate(List<PrintTaxItemDto> rows, decimal rate, bool invoiceChoice)
            {
                if (rows.Count == 0) return;
                decimal Value(PrintTaxItemDto r) => invoiceChoice ? r.InvoiceValueExclTax : r.ValueExclTax;
                var target = Math.Round(rows.Sum(Value) * rate / 100m, 2);
                var amounts = rows.Select(r => Math.Floor(Value(r) * rate) / 100m).ToArray();
                var pennies = (int)Math.Round((target - amounts.Sum()) * 100m);
                var order = Enumerable.Range(0, rows.Count)
                    .OrderByDescending(i => Value(rows[i]) * rate / 100m - amounts[i]).ToArray();
                for (var n = 0; n < pennies; n++) amounts[order[n % order.Length]] += 0.01m;
                for (var i = 0; i < rows.Count; i++)
                    if (invoiceChoice)
                    {
                        rows[i].InvoiceGstAmount = amounts[i];
                        rows[i].InvoiceTotalInclTax = rows[i].InvoiceValueExclTax + amounts[i];
                    }
                    else
                    {
                        rows[i].GSTAmount = amounts[i];
                        rows[i].TotalInclTax = rows[i].ValueExclTax + amounts[i];
                    }
            }
            Allocate(rows, rate, false);
            Allocate(rows, rate, true);
        }

        private static PrintTaxItemDto AddPrintChoices(PrintTaxItemDto row, IEnumerable<InvoiceItem> lines, decimal gstRate)
            => PrintItemChoices.Apply(row, lines.Select(ii => new PrintItemSource(
                ii.Quantity, ii.Adjustment?.AdjustedQuantity ?? ii.Quantity,
                ii.ItemTypeName, ii.Adjustment?.AdjustedItemTypeName ?? ii.ItemTypeName,
                ii.UOM, ii.Adjustment?.AdjustedUOM ?? ii.UOM,
                EffectivePrintLineTotal(ii))), gstRate);

        private InvoiceDto ToDto(Invoice inv)
        {
            var missing = ComputeFbrMissing(inv);
            // Dual-book "adjustment out of date" detection: an overlay exists
            // but its effective subtotal no longer matches the bill subtotal
            // (the bill was edited after the consultant reconciled it). The
            // FbrService gate blocks Validate/Submit on the same condition;
            // here we surface it to the UI (badge + Invoice-mode banner).
            bool anyOverlay = inv.Items != null && inv.Items.Any(ii => ii.Adjustment != null);
            decimal? fbrAdjustedSubtotal = anyOverlay
                ? inv.Items!.Sum(ii => ii.Adjustment != null && ii.Adjustment.AdjustedLineTotal.HasValue
                        ? ii.Adjustment.AdjustedLineTotal.Value
                        : ii.LineTotal)
                : (decimal?)null;
            bool adjustmentStale = anyOverlay
                && Math.Abs(fbrAdjustedSubtotal!.Value - inv.Subtotal) > _totalTolerancePkr;
            if (inv.TaxFilingRowsJson != null)
            {
                fbrAdjustedSubtotal = TaxFilingProjection.Lines(inv).Sum(i => i.LineTotal);
                adjustmentStale = TaxFilingProjection.IsStale(inv);
            }
            return new InvoiceDto
            {
                CostingLineCount = inv.Items.Count,
                CostedLineCount = inv.Items.Count(i => (i.DeliveryItemId.HasValue ? i.DeliveryItem?.ActualUnitCost : i.ActualUnitCost).HasValue),
                Id = inv.Id,
                HasTaxFilingRows = inv.TaxFilingRowsJson != null,
                InvoiceNumber = inv.InvoiceNumber,
                Date = inv.Date,
                CompanyId = inv.CompanyId,
                CompanyName = inv.Company?.Name ?? "",
                ClientId = inv.ClientId,
                ClientName = inv.Client?.Name ?? "",
                Subtotal = inv.Subtotal,
                GSTRate = inv.GSTRate,
                GSTAmount = inv.GSTAmount,
                GrandTotal = inv.GrandTotal,
                FreightCharges = inv.FreightCharges,
                AmountInWords = inv.AmountInWords,
                GroupTaxInvoiceByItemType = inv.GroupTaxInvoiceByItemType,
                PaymentTerms = inv.PaymentTerms,
                Notes = inv.Notes,
                DocumentType = inv.DocumentType,
                PaymentMode = inv.PaymentMode,
                FbrInvoiceNumber = inv.FbrInvoiceNumber,
                FbrIRN = inv.FbrIRN,
                FbrStatus = inv.FbrStatus,
                FbrSubmittedAt = inv.FbrSubmittedAt,
                FbrErrorMessage = inv.FbrErrorMessage,
                CreatedAt = inv.CreatedAt,
                IsEditable = IsInvoiceEditable(inv),
                CanCreateSalesOrder = !inv.IsCancelled && !inv.IsDemo && inv.DocumentType == 4
                && inv.OriginalInvoiceId == null && inv.SupplementsInvoiceId == null
                && inv.DeliveryChallans.Any() && inv.DeliveryChallans.All(c => c.SalesOrderId == null),
                SalesOrders = inv.DeliveryChallans.Where(c => c.SalesOrderId != null).GroupBy(c => c.SalesOrderId!.Value)
                .Select(g => new BillSalesOrderLinkDto { Id = g.Key, Number = g.First().SalesOrder?.SalesOrderNumber ?? 0 }).ToList(),
                AllowNonFbrBills = inv.Company?.AllowNonFbrBills ?? false,
                TaxInvoiceUseOriginalBillLines = inv.Company?.TaxInvoiceUseOriginalBillLines ?? false,
                FbrOmitProductDescription = inv.Company?.FbrOmitProductDescription ?? false,
                TaxTreatment = inv.TaxTreatment,
                IsFbrExcluded = inv.IsFbrExcluded,
                IsCancelled = inv.IsCancelled,
                CancelledAt = inv.CancelledAt,
                CancelReason = inv.CancelReason,
                FbrCancelledAt = inv.FbrCancelledAt,
                FbrCancelledReason = inv.FbrCancelledReason,
                // IsFullyReversed is filled by AttachReversalInfoAsync, which
                // already fetches this bill's notes in one batched query.
                OriginalInvoiceId = inv.OriginalInvoiceId,
                OriginalInvoiceNumber = inv.OriginalInvoice?.InvoiceNumber,
                OriginalInvoiceRefIRN = inv.OriginalInvoiceRefIRN,
                SupplementsInvoiceId = inv.SupplementsInvoiceId,
                SupplementsInvoiceNumber = inv.SupplementsInvoice?.InvoiceNumber,
                NoteReason = inv.NoteReason,
                NoteReasonRemarks = inv.NoteReasonRemarks,
                NoteAffectsStock = inv.NoteAffectsStock,
                FbrReady = !BillTaxTreatment.IsOutsideFbr(inv.TaxTreatment) && missing.Count == 0 && !adjustmentStale && !TaxFilingProjection.NeedsReReview(inv) && !TaxFilingProjection.NeedsInitialAdjustment(inv),
                FbrAdjustmentRequired = !BillTaxTreatment.IsOutsideFbr(inv.TaxTreatment) && TaxFilingProjection.NeedsInitialAdjustment(inv),
                FbrReviewRequired = !BillTaxTreatment.IsOutsideFbr(inv.TaxTreatment) && TaxFilingProjection.NeedsReReview(inv),
                FbrReviewRequiredAt = inv.FbrReviewRequiredAt,
                FbrReviewedAt = inv.FbrReviewedAt,
                FbrReviewVersion = BillChallanVersion(inv),
                FbrMissing = missing,
                FbrAdjustmentStale = adjustmentStale,
                FbrAdjustedSubtotal = fbrAdjustedSubtotal,
                // AR subledger: AmountPaid is stored; balance/status/days-overdue
                // are derived at read time (Pakistan calendar) so "Overdue" flips
                // correctly without a write.
                DueDate = inv.DueDate,
                AmountPaid = inv.AmountPaid,
                // Measured against the COLLECTIBLE, not the grand total: the
                // customer only ever pays GrandTotal minus what they withhold, so an
                // invoice with withholding on it would otherwise never read as paid.
                // Identical to the grand total whenever nothing is withheld.
                FurtherTaxRate = inv.FurtherTaxRate,
                FurtherTaxAmount = inv.FurtherTaxAmount,
                WithholdingTaxRate = inv.WithholdingTaxRate,
                WithholdingTaxAmount = inv.WithholdingTaxAmount,
                Collectible = Collectible(inv),
                BalanceDue = MyApp.Api.Helpers.PaymentStatusCalculator.BalanceDue(Collectible(inv), inv.AmountPaid),
                PaymentStatus = MyApp.Api.Helpers.PaymentStatusCalculator.Status(Collectible(inv), inv.AmountPaid, inv.DueDate).ToString(),
                DaysOverdue = MyApp.Api.Helpers.PaymentStatusCalculator.DaysOverdue(Collectible(inv), inv.AmountPaid, inv.DueDate),
                // Customer document handover — DERIVED, never stored. Gated to
                // FBR-submitted, non-cancelled, non-demo bills; everything else is
                // "—" (NotApplicable). Independent of FBR/payment/print events.
                HandoverStatus = (inv.IsCancelled || inv.IsDemo || inv.FbrStatus != "Submitted")
                ? "NotApplicable"
                : (inv.HandoverAt == null ? "Pending" : "Delivered"),
                HandoverAt = inv.HandoverAt,
                HandoverByName = inv.HandoverBy?.FullName is { Length: > 0 } fn ? fn : inv.HandoverBy?.Username,
                HandoverRemark = inv.HandoverRemark,
                Items = inv.Items.Select(ii => new InvoiceItemDto
                {
                    Id = ii.Id,
                    DeliveryItemId = ii.DeliveryItemId,
                    ItemTypeId = ii.ItemTypeId,
                    ItemTypeName = ii.ItemType?.Name ?? ii.ItemTypeName,
                    Description = ii.Description,
                    Quantity = ii.Quantity,
                    UOM = ii.UOM,
                    UnitPrice = ii.UnitPrice,
                    LineTotal = ii.LineTotal,
                    HSCode = ii.HSCode,
                    FbrUOMId = ii.FbrUOMId,
                    SaleType = ii.SaleType,
                    RateId = ii.RateId,
                    FixedNotifiedValueOrRetailPrice = ii.FixedNotifiedValueOrRetailPrice,
                    // Dual-book overlay (2026-05-11). Null when no overlay
                    // exists for this line — frontend treats the row above
                    // as both bill-mode and invoice-mode values. Non-null
                    // means Invoice-mode view should render AdjustedXxx as
                    // "current" with the row's own fields as "original".
                    Adjustment = ii.Adjustment == null ? null : new InvoiceItemAdjustmentDto
                    {
                        Id = ii.Adjustment.Id,
                        AdjustedQuantity = ii.Adjustment.AdjustedQuantity,
                        AdjustedUnitPrice = ii.Adjustment.AdjustedUnitPrice,
                        AdjustedLineTotal = ii.Adjustment.AdjustedLineTotal,
                        AdjustedItemTypeId = ii.Adjustment.AdjustedItemTypeId,
                        AdjustedItemTypeName = ii.Adjustment.AdjustedItemTypeName,
                        AdjustedDescription = ii.Adjustment.AdjustedDescription,
                        AdjustedUOM = ii.Adjustment.AdjustedUOM,
                        AdjustedFbrUOMId = ii.Adjustment.AdjustedFbrUOMId,
                        AdjustedHSCode = ii.Adjustment.AdjustedHSCode,
                        AdjustedSaleType = ii.Adjustment.AdjustedSaleType,
                        Reason = ii.Adjustment.Reason,
                        CreatedAt = ii.Adjustment.CreatedAt,
                        UpdatedAt = ii.Adjustment.UpdatedAt,
                    },
                }).ToList(),
                ManualChallanNumber = inv.ManualChallanNumber,
                ChallanNumbers = inv.DeliveryChallans.Select(dc => dc.ChallanNumber).ToList(),
                // Aggregate Site / IndentNo / PoNumber from linked challans
                // — joined with "; " when distinct values exist (covers
                // multi-challan bills rolling up two different POs / sites).
                // Empty / whitespace-only entries are dropped before the
                // join so a single-challan bill with a blank PO doesn't
                // surface "" in the card.
                // A standalone bill stores its own PO (no challan to derive from);
                // challan-linked bills roll it up from the linked challans.
                PoNumber = !string.IsNullOrWhiteSpace(inv.PoNumber)
                ? inv.PoNumber
                : string.Join("; ", inv.DeliveryChallans
                    .Select(dc => dc.PoNumber)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct()),
                PoDate = inv.PoDate ?? inv.DeliveryChallans.Select(dc => dc.PoDate).FirstOrDefault(d => d.HasValue),
                PoVariesByChallan = BillPo.Varies(inv),
                IndentNo = string.Join("; ", inv.DeliveryChallans
                .Select(dc => dc.IndentNo)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct()),
                Site = BillSite.Of(inv, "; "),
            };
        }

        public async Task<List<InvoiceDto>> GetByCompanyAsync(int companyId)
        {
            var invoices = await _invoiceRepo.GetByCompanyAsync(companyId);
            var dtos = invoices.Select(ToDto).ToList();
            await AttachReversalInfoAsync(dtos);
            return dtos;
        }

        /// <summary>
        /// Stamp each sale invoice with the numbers of any LIVE notes against
        /// it: the Credit Note (return/reversal — hides the Reverse action,
        /// shows "Reversed by CN #N") and the Debit Note (upward adjustment).
        /// One round-trip for the whole page.
        /// </summary>
        private async Task AttachReversalInfoAsync(List<InvoiceDto> dtos)
        {
            var ids = dtos
                .Where(d => d.DocumentType != 9 && d.DocumentType != 10)
                .Select(d => d.Id)
                .ToList();
            if (ids.Count == 0) return;
            var noteMap = await _context.Invoices
                .Where(n => (n.DocumentType == 9 || n.DocumentType == 10) && !n.IsCancelled
                         && n.OriginalInvoiceId != null && ids.Contains(n.OriginalInvoiceId.Value))
                .Select(n => new { OriginalId = n.OriginalInvoiceId!.Value, n.DocumentType, n.InvoiceNumber, n.GrandTotal })
                .ToListAsync();
            foreach (var d in dtos)
            {
                d.ReversedByCreditNoteNumber = noteMap
                    .Where(n => n.OriginalId == d.Id && n.DocumentType == 10)
                    .Select(n => (int?)n.InvoiceNumber).Max();
                d.AdjustedByDebitNoteNumber = noteMap
                    .Where(n => n.OriginalId == d.Id && n.DocumentType == 9)
                    .Select(n => (int?)n.InvoiceNumber).Max();
                // Reversed IN FULL: a credit note for at least the bill's own
                // total. Same test the Sales Report uses to drop the bill, so
                // the marker on screen and the report always agree.
                d.IsFullyReversed = d.GrandTotal > 0 && noteMap
                    .Where(n => n.OriginalId == d.Id && n.DocumentType == 10)
                    .Any(n => n.GrandTotal >= d.GrandTotal);
            }
        }

        public async Task<PagedResult<InvoiceDto>> GetPagedByCompanyAsync(
            int companyId, int page, int pageSize,
            string? search = null, int? clientId = null,
            DateTime? dateFrom = null, DateTime? dateTo = null,
            int? noteType = null, string? fbrFilter = null, string? handoverFilter = null, string? costingStatus = null)
        {
            var (items, totalCount) = await _invoiceRepo.GetPagedByCompanyAsync(
                companyId, page, pageSize, search, clientId, dateFrom, dateTo, noteType, fbrFilter, handoverFilter, costingStatus);

            // Gate the Delete button client-side — only the highest-numbered
            // bill for this company is deletable. Earlier bills must be edited.
            // EXCLUDE demo bills (FBR Sandbox) from the max — they live in
            // their own 900000+ range and would otherwise prevent any real
            // bill from being marked IsLatest. Scoped to the requested group
            // (sale bills / debit notes / credit notes), which each run their
            // own sequence.
            var maxNumber = await _context.Invoices
                .Where(i => i.CompanyId == companyId && !i.IsDemo
                         && (noteType == null
                              ? (i.DocumentType != 9 && i.DocumentType != 10)
                              : i.DocumentType == noteType))
                .MaxAsync(i => (int?)i.InvoiceNumber) ?? 0;

            var dtos = items.Select(ToDto).ToList();
            foreach (var d in dtos)
                d.IsLatest = d.InvoiceNumber == maxNumber;
            await AttachReversalInfoAsync(dtos);

            return new PagedResult<InvoiceDto>
            {
                Items = dtos,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize
            };
        }

        public async Task<InvoiceDto?> GetByIdAsync(int id)
        {
            var inv = await _invoiceRepo.GetByIdAsync(id);
            if (inv == null) return null;
            var dto = ToDto(inv);
            await AttachReversalInfoAsync(new List<InvoiceDto> { dto });
            return dto;
        }

        /// <summary>
        /// Serialize per-company invoice-number allocation. All three create
        /// paths (challan bill, standalone bill, credit/debit note) draw the
        /// next number from the same per-company MAX(InvoiceNumber) sequence,
        /// so they share ONE application-lock resource and run one-at-a-time
        /// per company — removing the MAX+1 read/INSERT race that intermittently
        /// surfaced as SQL 2601 (duplicate key), 1205 (deadlock), or an EF
        /// "affected 0 rows" concurrency error (2026-07-24). Exclusive and
        /// transaction-owned, so it auto-releases on commit/rollback; different
        /// companies use different resources and never block each other. Must
        /// be called inside an open transaction. A negative return value is a
        /// lock-acquire timeout, surfaced as an exception rather than letting
        /// an unserialized create proceed.
        /// </summary>
        private Task AcquireInvoiceNumberLockAsync(int companyId) =>
            _context.Database.ExecuteSqlRawAsync(
                "DECLARE @invAllocLock int; " +
                "EXEC @invAllocLock = sp_getapplock @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000; " +
                "IF @invAllocLock < 0 THROW 51000, 'Could not acquire invoice-number allocation lock', 1;",
                $"invoice-alloc-{companyId}");

        /// <summary>
        /// Lowest number a hand-typed bill number may NOT take. The FBR Sandbox
        /// issues its demo bills from 900000 up (FbrSandboxService.DemoBaseNumber)
        /// and normal bills must stay outside that reserved range.
        /// </summary>
        private const int DemoInvoiceNumberBase = 900000;

        /// <summary>
        /// The number a new SALE bill is issued under — the ONE place both bill
        /// creation paths resolve it, so Auto and Custom cannot drift apart.
        ///
        /// A null <paramref name="requested"/> is Auto: continue the company cursor
        /// and skip numbers already reserved by custom bills. Custom does not
        /// advance that cursor. Demo bills remain outside the normal sequence.
        ///
        /// A requested number is issued VERBATIM and is checked here for being
        /// free. Both the MAX read and the in-use probe are check-then-insert
        /// races on their own, so this MUST be called inside the per-company
        /// app-lock (<see cref="AcquireInvoiceNumberLockAsync"/>); the UNIQUE
        /// (CompanyId, NoteKind, InvoiceNumber) index is the backstop.
        ///
        /// <paramref name="excludeInvoiceId"/> is the row being RENUMBERED, left
        /// out of the probe so a bill does not report itself as a clash.
        /// </summary>
        private async Task<int> ResolveSaleInvoiceNumberAsync(
            int companyId, Company company, int? requested, int? excludeInvoiceId = null)
        {
            if (requested is null)
            {
                var cursor = await _context.Companies.AsNoTracking()
                    .Where(c => c.Id == companyId).Select(c => c.CurrentInvoiceNumber).SingleAsync();
                return await CompanyDocumentNumbers.NextAvailableAsync(
                    _context.Invoices.Where(i => i.CompanyId == companyId && !i.IsDemo && i.NoteKind == 0)
                        .Select(i => i.InvoiceNumber), company.StartingInvoiceNumber, cursor, DemoInvoiceNumberBase - 1);
            }

            var number = requested.Value;
            if (number <= 0)
                throw new InvalidOperationException("Bill number must be a positive whole number.");
            if (number >= DemoInvoiceNumberBase)
                throw new InvalidOperationException(
                    $"Bill number must be below {DemoInvoiceNumberBase:N0} — that range is reserved for FBR Sandbox test bills.");

            // A sale bill is NoteKind 0 and shares the unique key with this
            // company's demo bills, so the probe deliberately covers them too.
            var taken = await _context.Invoices
                .AsNoTracking()
                .AnyAsync(i => i.CompanyId == companyId && i.NoteKind == 0 && i.InvoiceNumber == number
                               && (excludeInvoiceId == null || i.Id != excludeInvoiceId));
            if (taken)
                throw new InvalidOperationException(
                    $"Bill #{number} already exists for this company. Pick another number.");

            if (excludeInvoiceId == null && _context.Database.CurrentTransaction != null
                && !await _context.Invoices.AnyAsync(i => i.CompanyId == companyId && !i.IsDemo && i.NoteKind == 0))
                company.CurrentInvoiceNumber = 0;

            return number;
        }

        /// <inheritdoc />
        public async Task<NextInvoiceNumberDto> GetNextInvoiceNumberAsync(int companyId, int? check)
        {
            var company = await _companyRepo.GetByIdAsync(companyId)
                ?? throw new KeyNotFoundException("Company not found.");

            var next = await ResolveSaleInvoiceNumberAsync(companyId, company, null);

            var result = new NextInvoiceNumberDto
            {
                NextNumber = next,
                Prefix = company.InvoiceNumberPrefix,
                FormattedNext = FormatInvoiceNumber(company.InvoiceNumberPrefix, next),
                StartingNumberSet = company.StartingInvoiceNumber > 0,
                MaxAllowed = DemoInvoiceNumberBase - 1
            };

            if (check is int wanted)
            {
                result.Checked = wanted;
                result.FormattedChecked = FormatInvoiceNumber(company.InvoiceNumberPrefix, wanted);
                if (wanted <= 0)
                    result.CheckedError = "Bill number must be a positive whole number.";
                else if (wanted >= DemoInvoiceNumberBase)
                    result.CheckedError =
                        $"Bill number must be below {DemoInvoiceNumberBase:N0} — that range is reserved for FBR Sandbox test bills.";
                else if (await _context.Invoices.AsNoTracking()
                             .AnyAsync(i => i.CompanyId == companyId && i.NoteKind == 0 && i.InvoiceNumber == wanted))
                    result.CheckedError = $"Bill #{wanted} already exists for this company.";
                result.CheckedAvailable = result.CheckedError == null;
            }

            return result;
        }

        /// <summary>
        /// The printed document number: the company's prefix, if any, in front of
        /// the sequence number. Mirrors what both create paths store on
        /// <c>Invoice.FbrInvoiceNumber</c>, so the form previews exactly what the
        /// bill will carry.
        /// </summary>
        private static string FormatInvoiceNumber(string? prefix, int number) =>
            string.IsNullOrEmpty(prefix) ? number.ToString() : $"{prefix}{number}";

        public async Task<InvoiceDto> CreateAsync(CreateInvoiceDto dto)
        {
            var freightCharges = CommercialTotalCalculator.Validate(dto.FreightCharges);
            var company = await _companyRepo.GetByIdAsync(dto.CompanyId);
            if (company == null) throw new KeyNotFoundException("Company not found.");
            var taxTreatment = BillTaxTreatment.Validate(dto.TaxTreatment, company, dto.GSTRate);
            if (BillTaxTreatment.IsOutsideFbr(taxTreatment) && dto.FurtherTaxRate.GetValueOrDefault() != 0)
                throw new InvalidOperationException("Further tax is only available for FBR bills.");

            // Cross-tenant link guard: the buyer must belong to the same company
            // as the bill. Without this, a forged dto.ClientId from CompanyB
            // could be saved on a CompanyA invoice (CLAUDE.md "data integrity"
            // — cross-tenant entity links). The standalone-bill path and the
            // update path already do this; the challan-based create did not.
            var buyer = await _context.Clients.FindAsync(dto.ClientId);
            if (buyer == null) throw new KeyNotFoundException("Client not found.");
            if (buyer.CompanyId != dto.CompanyId)
                throw new InvalidOperationException("Client does not belong to this company.");

            // FBR [0043]: a bill can't be dated in the future. Evaluated against
            // TODAY IN PAKISTAN (PakistanClock) so it holds on any server time
            // zone (the MonsterASP host is not PKT). Manual future-dating is
            // disallowed here; deferring a bill to a later month is done via the
            // Tax Sheet "Transfer to next month" flow, not a manual future date.
            if (PakistanClock.IsFutureInvoiceDate(dto.Date))
                throw new InvalidOperationException(FutureDateMessage(dto.Date));

            // Batch the read; keep validation in the submitted order.
            var challanMap = (await _challanRepo.GetByIdsAsync(dto.ChallanIds)).ToDictionary(c => c.Id);
            var challans = new List<DeliveryChallan>();
            foreach (var challanId in dto.ChallanIds)
            {
                challanMap.TryGetValue(challanId, out var dc);
                // Another company's challan answers exactly like a missing one, and
                // is checked FIRST: its number and status are that company's data.
                if (dc == null || dc.CompanyId != dto.CompanyId) throw new KeyNotFoundException($"Challan {challanId} not found.");
                // Commercial billing permits an optional PO. Billed and cancelled
                // challans stay outside the pool.
                if (!ChallanBillingRules.IsBillable(dc.Status, dc.InvoiceId))
                    throw new InvalidOperationException($"Challan {dc.ChallanNumber} is not in a billable status (got '{dc.Status}').");
                if (dc.ClientId != dto.ClientId) throw new InvalidOperationException($"Challan {dc.ChallanNumber} belongs to a different client than this bill.");
                challans.Add(dc);
            }

            // Preload any ItemTypes the operator picked per-line on the bill
            // form. The pick OVERRIDES whatever type was on the source challan
            // line — the operator classifies (or corrects) FBR classification
            // at bill time. Mirrors CreateStandaloneAsync / UpdateAsync, which
            // both read itemDto.ItemTypeId. Without this the pick was silently
            // lost: the created bill line kept the challan's type (or none),
            // so Invoice-mode view/edit showed no type and the Tax Invoice
            // print couldn't group by item type. ItemTypes are not
            // company-scoped (no CompanyId column), so no tenant filter here —
            // same as UpdateAsync.
            var referencedTypeIds = dto.Items
                .Where(i => i.ItemTypeId.HasValue)
                .Select(i => i.ItemTypeId!.Value)
                .Distinct()
                .ToList();
            var typeMap = referencedTypeIds.Count == 0
                ? new Dictionary<int, ItemType>()
                : await _context.ItemTypes
                    .Where(t => referencedTypeIds.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id);

            // Partial billing: a line of a selected challan that is not on the bill
            // is LEFT OUT — it moves to a new row of the same challan that stays
            // billable (InvoiceService.PartialBilling). Before this it was
            // stranded: the whole challan was marked billed anyway.
            if (dto.Items.Select(i => i.DeliveryItemId).Distinct().Count() != dto.Items.Count)
                throw new InvalidOperationException("A delivery line appears twice on this bill.");
            var billedDeliveryIds = dto.Items.Select(i => i.DeliveryItemId).ToHashSet();
            var leaveOut = challans
                .Select(dc => (Challan: dc, Ids: dc.Items.Where(i => !billedDeliveryIds.Contains(i.Id)).Select(i => i.Id).ToList()))
                .Where(x => x.Ids.Count > 0).ToList();
            var emptied = leaveOut.FirstOrDefault(x => x.Ids.Count == x.Challan.Items.Count);
            if (emptied.Challan != null)
                throw new InvalidOperationException($"Challan #{emptied.Challan.ChallanNumber} has no line on this bill. Untick the whole challan instead.");

            // Build invoice items from delivery items + user-provided unit prices
            var invoiceItems = new List<InvoiceItem>();
            foreach (var itemDto in dto.Items)
            {
                // Find the delivery item across all selected challans
                DeliveryItem? deliveryItem = null;
                foreach (var dc in challans)
                {
                    deliveryItem = dc.Items.FirstOrDefault(i => i.Id == itemDto.DeliveryItemId);
                    if (deliveryItem != null) break;
                }
                if (deliveryItem == null)
                    throw new KeyNotFoundException($"Delivery item {itemDto.DeliveryItemId} not found in selected challans.");

                var description = !string.IsNullOrWhiteSpace(itemDto.Description)
                    ? itemDto.Description
                    : deliveryItem.Description;
                var lineTotal = deliveryItem.Quantity * itemDto.UnitPrice;

                // ── Inherit FBR fields from the ItemType (user's catalog) if not
                //    explicitly supplied on this line. This is the whole point of
                //    the Item Catalog: each FBR item in the catalog carries its
                //    HS Code / UOM / SaleType, and bill lines referencing it pick
                //    those up automatically so the user doesn't re-enter them.
                //
                // The operator's bill-form pick (itemDto.ItemTypeId) wins over
                // the type on the source challan line; fall back to the
                // delivery item's own ItemType when no explicit pick was sent.
                ItemType? itemType =
                    (itemDto.ItemTypeId.HasValue && typeMap.TryGetValue(itemDto.ItemTypeId.Value, out var pickedType))
                        ? pickedType
                        : deliveryItem.ItemType;

                // ── Per-company FBR defaults (configurable via Company settings) ──
                //
                // Precedence, first non-empty wins:
                //   1. Explicit field on the incoming DTO  (operator's current edit)
                //   2. ItemType catalog entry              (picked on the delivery item)
                //   3. DeliveryItem.Unit                   (the unit that was written
                //                                          on the challan originally)
                //   4. Company.FbrDefault*                 (editable per-company on
                //                                          the Company Settings page)
                //   5. Built-in seed value                 (backstop for pre-migration
                //                                          companies that haven't set
                //                                          a default yet — "Numbers,
                //                                          pieces, units" / "Goods at
                //                                          Standard Rate (default)",
                //                                          same as FBR reference docs)
                //
                // 3rd-schedule / reduced-rate / zero-rate sales are opt-in per line
                // via the ItemType catalog entry or direct edit, so the default only
                // covers the common-case SN001/SN002/SN026 standard-rate flow.
                var companyDefaultUOM = !string.IsNullOrWhiteSpace(company.FbrDefaultUOM)
                    ? company.FbrDefaultUOM
                    : "Numbers, pieces, units";
                var companyDefaultSaleType = !string.IsNullOrWhiteSpace(company.FbrDefaultSaleType)
                    ? company.FbrDefaultSaleType
                    : "Goods at Standard Rate (default)";

                var effectiveUOM = !string.IsNullOrWhiteSpace(itemDto.UOM)
                    ? itemDto.UOM!
                    : !string.IsNullOrWhiteSpace(itemType?.UOM)
                        ? itemType!.UOM!
                        : !string.IsNullOrWhiteSpace(deliveryItem.Unit)
                            ? deliveryItem.Unit
                            : companyDefaultUOM;
                var effectiveHSCode = !string.IsNullOrWhiteSpace(itemDto.HSCode)
                    ? itemDto.HSCode
                    : itemType?.HSCode;
                var effectiveFbrUOMId = itemDto.FbrUOMId ?? itemType?.FbrUOMId;
                var effectiveSaleType = !string.IsNullOrWhiteSpace(itemDto.SaleType)
                    ? itemDto.SaleType
                    : !string.IsNullOrWhiteSpace(itemType?.SaleType)
                        ? itemType!.SaleType
                        : companyDefaultSaleType;

                invoiceItems.Add(new InvoiceItem
                {
                    DeliveryItemId = deliveryItem.Id,
                    ItemTypeId = itemType?.Id,        // flow the catalog linkage through
                    ItemTypeName = itemType?.Name ?? "",
                    Description = description,
                    Quantity = deliveryItem.Quantity,
                    UOM = effectiveUOM,
                    UnitPrice = itemDto.UnitPrice,
                    LineTotal = lineTotal,
                    HSCode = effectiveHSCode,
                    FbrUOMId = effectiveFbrUOMId,
                    SaleType = effectiveSaleType,
                    RateId = itemDto.RateId,
                    FixedNotifiedValueOrRetailPrice = itemDto.FixedNotifiedValueOrRetailPrice
                });

                // Bump usage counter on the ItemType so favorites dropdowns show
                // most-used items first.
                if (itemType != null)
                {
                    itemType.UsageCount += 1;
                    itemType.LastUsedAt = DateTime.UtcNow;
                    _context.ItemTypes.Update(itemType);
                }
            }

            // ── Bill-header defaults ──
            //
            //   DocumentType  → 4 (Sale Invoice). Never defaults to 9 (Debit
            //                   Note) or 10 (Credit Note); those require a
            //                   reference IRN and the operator always picks
            //                   them explicitly.
            //   PaymentMode   → if the operator left it blank, look up the
            //                   company's configured default for this buyer's
            //                   registration type (Registered uses
            //                   FbrDefaultPaymentModeRegistered, Unregistered
            //                   uses FbrDefaultPaymentModeUnregistered).
            //                   If neither is set on the company we fall back
            //                   to the sensible seed values: Registered →
            //                   "Credit" (B2B wholesale), Unregistered →
            //                   "Cash" (typical walk-in retail).
            //
            //   GSTRate is NOT defaulted here — a literal 0 is a valid choice
            //   for SN006 exempt goods / SN007 zero-rated. Frontend sets 18
            //   as the sensible starting value in the bill form.
            const int SeededDefaultDocType = 4;  // Sale Invoice
            var effectiveDocType = dto.DocumentType ?? SeededDefaultDocType;

            string? effectivePaymentMode = dto.PaymentMode;
            if (string.IsNullOrWhiteSpace(effectivePaymentMode))
            {
                // buyer was loaded + tenant-checked at the top of CreateAsync.
                var isRegistered = buyer.RegistrationType == "Registered";
                effectivePaymentMode = isRegistered
                    ? (!string.IsNullOrWhiteSpace(company.FbrDefaultPaymentModeRegistered)
                        ? company.FbrDefaultPaymentModeRegistered
                        : "Credit")
                    : (!string.IsNullOrWhiteSpace(company.FbrDefaultPaymentModeUnregistered)
                        ? company.FbrDefaultPaymentModeUnregistered
                        : "Cash");
            }

            var subtotal = invoiceItems.Sum(i => i.LineTotal);
            var gstAmount = Math.Round(subtotal * dto.GSTRate / 100, 2);
            // Further tax defaults to NONE: a null rate resolves to 0 and the
            // grand total is the same two-term sum it has always been. Routed
            // through the calculator so the third term cannot be forgotten.
            var furtherTaxRate = FurtherTaxCalculator.Resolve(dto.FurtherTaxRate, subtotal) > 0m ? dto.FurtherTaxRate : null;
            var furtherTaxAmount = FurtherTaxCalculator.Resolve(furtherTaxRate, subtotal);
            var grandTotal = FurtherTaxCalculator.GrandTotal(subtotal, gstAmount, furtherTaxAmount);
            // Withholding never moves the grand total — it is worked out FROM it
            // and only changes what the customer actually pays.
            var withholdingTaxRate = dto.WithholdingTaxRate;
            var withholdingTaxAmount = WithholdingTaxCalculator.Resolve(
                withholdingTaxRate, grandTotal, dto.WithholdingTaxAmount ?? 0m);

            // Audit C-14 (2026-05-13): pre-save stock availability check.
            // Only blocks when Company.StockGuardHardBlock = true; with
            // tracking disabled or hard-block off, CheckAvailabilityAsync
            // is a no-op. Two concurrent bills consuming the last 10
            // units now get one accepted + one rejected instead of both
            // succeeding and driving on-hand negative.
            if (company.InventoryTrackingEnabled && company.StockGuardHardBlock)
            {
                var requirements = invoiceItems
                    .Where(i => i.ItemTypeId.HasValue)
                    .Select(i => new StockRequirement(
                        i.ItemTypeId!.Value,
                        i.ItemTypeName ?? "",
                        i.Quantity))
                    .ToList();
                if (requirements.Count > 0)
                {
                    var shortages = await _stock.CheckAvailabilityAsync(dto.CompanyId, requirements);
                    if (shortages.Count > 0)
                    {
                        var names = string.Join(", ", shortages.Select(s =>
                            $"{s.ItemName} (need {s.RequiredQuantity}, have {s.OnHandQuantity})"));
                        throw new InvalidOperationException(
                            "Insufficient stock to issue this bill: " + names);
                    }
                }
            }

            // Generate next invoice number per company
            if (company.StartingInvoiceNumber == 0)
                throw new InvalidOperationException("Starting invoice number has not been set for this company. Please set it first.");

            // Audit C-8 (2026-05-13): wrap the create in a retry loop so two
            // concurrent saves can't both land the same InvoiceNumber. The
            // new UNIQUE (CompanyId, InvoiceNumber) index now blocks the
            // second writer with a SQL 2601/2627; the retry recomputes
            // MAX(InvoiceNumber)+1 from a fresh read and tries again.
            //
            // 2026-07-24: the retry alone was not enough. Two bills created at
            // the same instant for one company (operator double-click / client
            // auto-retry) raced between the MAX(InvoiceNumber) read and the
            // INSERT and surfaced intermittently as SQL 2601 (duplicate key),
            // 1205 (deadlock), 544 (explicit IDENTITY_INSERT from a reused
            // entity graph) or an EF "affected 0 rows" DbUpdateConcurrencyException
            // — none of which the 2601/2627-only retry recovered, so the
            // operator got a 500 "cannot create bill". Fix has two parts:
            //   1. Serialize the allocation + insert per company with a
            //      transaction-scoped sp_getapplock so the critical section
            //      runs one-at-a-time per tenant (removes 2601 / 1205 races).
            //   2. Build the invoice lines FRESH per attempt with no EF
            //      navigation references, so a retry can never drag the
            //      tracked challan graph into the invoice INSERT (removes
            //      544 / the affected-0 concurrency error).
            const int maxAttempts = NumberAllocationRetry.DefaultMaxAttempts;
            DbUpdateException? lastConflict = null;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                // Wrap invoice creation + challan transitions + company update in a single transaction
                int nextInvoiceNumber = 0;
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    // Serialize same-company allocation before reading MAX (see helper).
                    await AcquireInvoiceNumberLockAsync(dto.CompanyId);

                    // Audit H3: re-assert challan billable status INSIDE the locked
                    // section. The load-time check above is a TOCTOU — a concurrent
                    // Create for the same challan may have billed it between load and
                    // here. The per-company app-lock serialises us, so a fresh read
                    // now sees the other request's committed "Invoiced" status. The
                    // Select projection reads the DB (not the tracked/stale entity).
                    if (dto.ChallanIds != null && dto.ChallanIds.Count > 0)
                    {
                        var freshStatuses = await _context.DeliveryChallans
                            .AsNoTracking()
                            .Where(dc => dto.ChallanIds.Contains(dc.Id))
                            .Select(dc => new { dc.Status, dc.ChallanNumber, dc.InvoiceId, dc.CompanyId, dc.ClientId })
                            .ToListAsync();
                        var conflict = freshStatuses.FirstOrDefault(dc => !ChallanBillingRules.IsBillable(dc.Status, dc.InvoiceId) || dc.CompanyId != dto.CompanyId || dc.ClientId != dto.ClientId);
                        if (conflict != null)
                            throw new InvalidOperationException(
                                $"Challan {conflict.ChallanNumber} was just billed by another request — refresh and try again.");
                    }

                    // Auto (dto.InvoiceNumber null) or the operator's own number.
                    // Resolved under the app-lock so neither the MAX read nor the
                    // in-use probe can go stale between here and the INSERT.
                    nextInvoiceNumber = await ResolveSaleInvoiceNumberAsync(dto.CompanyId, company, dto.InvoiceNumber);
                    if (!dto.InvoiceNumber.HasValue) company.CurrentInvoiceNumber = nextInvoiceNumber;

                    // Fresh, navigation-free line clones for THIS attempt. The
                    // canonical invoiceItems were built once above; reusing the
                    // same instances let EF relationship-fixup wire each line to
                    // the tracked DeliveryItem/ItemType (and through them the
                    // DeliveryChallan + Company). On a rolled-back-then-retried
                    // attempt that graph could be re-inserted with explicit
                    // identity values (SQL 544) or trigger a phantom UPDATE (the
                    // affected-0 error). Copying scalars only guarantees the
                    // invoice INSERT touches Invoices/InvoiceItems and nothing else.
                    var itemsForAttempt = invoiceItems.Select(src => new InvoiceItem
                    {
                        ActualUnitCost = src.ActualUnitCost,
                        SupplierId = src.SupplierId,
                        DeliveryItemId = src.DeliveryItemId,
                        ItemTypeId = src.ItemTypeId,
                        ItemTypeName = src.ItemTypeName,
                        Description = src.Description,
                        Quantity = src.Quantity,
                        UOM = src.UOM,
                        UnitPrice = src.UnitPrice,
                        LineTotal = src.LineTotal,
                        HSCode = src.HSCode,
                        FbrUOMId = src.FbrUOMId,
                        SaleType = src.SaleType,
                        RateId = src.RateId,
                        FixedNotifiedValueOrRetailPrice = src.FixedNotifiedValueOrRetailPrice
                    }).ToList();

                    var invoice = new Invoice
                    {
                        InvoiceNumber = nextInvoiceNumber,
                        Date = dto.Date,
                        CompanyId = dto.CompanyId,
                        ClientId = dto.ClientId,
                        Subtotal = subtotal,
                        TaxTreatment = taxTreatment,
                        GSTRate = dto.GSTRate,
                        GSTAmount = gstAmount,
                        FurtherTaxRate = furtherTaxRate,
                        FurtherTaxAmount = furtherTaxAmount,
                        WithholdingTaxRate = withholdingTaxRate,
                        WithholdingTaxAmount = withholdingTaxAmount,
                        GrandTotal = grandTotal,
                        FreightCharges = freightCharges,
                        AmountInWords = NumberToWordsConverter.Convert(grandTotal),
                        GroupTaxInvoiceByItemType = dto.GroupTaxInvoiceByItemType ?? company.DefaultGroupTaxInvoiceByItemType,
                        PaymentTerms = dto.PaymentTerms,
                        Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                        DocumentType = effectiveDocType,
                        PaymentMode = effectivePaymentMode,
                        // Optional bill-time PO override (blank → the DTO derives the
                        // PO from the linked challans instead). FBR ignores the PO.
                        PoNumber = string.IsNullOrWhiteSpace(dto.PoNumber) ? null : dto.PoNumber.Trim(),
                        PoDate = dto.PoDate,
                        FbrInvoiceNumber = string.IsNullOrEmpty(company.InvoiceNumberPrefix)
                            ? nextInvoiceNumber.ToString()
                            : $"{company.InvoiceNumberPrefix}{nextInvoiceNumber}",
                        Items = itemsForAttempt
                    };

                    // 2026-07-24: insert the invoice AND link the challans (AND
                    // flush the company number bump) in ONE SaveChanges.
                    // Prod (SQL Server 2025 + MARS) does NOT reliably let a SECOND
                    // SaveChanges see rows a FIRST SaveChanges inserted inside the
                    // same user transaction, so the previous "insert invoice, then
                    // UPDATE DeliveryChallans.InvoiceId in a separate save" failed
                    // the FK — the challan UPDATE couldn't see the just-inserted
                    // invoice (FK_DeliveryChallans_Invoices_InvoiceId, SQL 547;
                    // prod #828/#829/#830). Linking each challan to the invoice via
                    // its navigation and saving ONCE lets EF order INSERT(invoice →
                    // new key) → UPDATE(challan FK) itself, with no cross-save
                    // dependency. Setting properties on the already-tracked challans
                    // marks only those columns (no full-graph DbSet.Update cascade);
                    // company (CurrentInvoiceNumber) and any ItemType usage bump are
                    // already tracked-Modified and flush in this same save.
                    // Move the left-out lines to their own billable rows first, so the
                    // challans linked below hold only what this bill carries.
                    var splitIds = new List<int>();
                    foreach (var (challan, ids) in leaveOut) splitIds.Add(await SplitOffAsync(challan, ids));

                    _context.Invoices.Add(invoice);
                    foreach (var dc in challans)
                    {
                        if (_context.Entry(dc).State == EntityState.Detached)
                            _context.Attach(dc);   // only after a rolled-back retry cleared the tracker
                        if (!string.IsNullOrWhiteSpace(dto.PoNumber))
                            dc.PoNumber = dto.PoNumber.Trim();
                        if (dto.PoDate.HasValue)
                            dc.PoDate = dto.PoDate.Value;
                        else if (dto.PoDateUpdates.TryGetValue(dc.Id, out var poDate))
                            dc.PoDate = poDate;
                        dc.Status = "Invoiced";
                        dc.Invoice = invoice;      // nav link → EF fills InvoiceId with the new key in THIS save
                    }
                    await _context.SaveChangesAsync();
                    var created = invoice;         // Id populated by the save above

                    // Auto-save new item descriptions for autocomplete. The unique
                    // index IX_ItemDescriptions_Name uses a CI + trailing-space-
                    // insensitive SQL collation, so we MUST dedup the same way
                    // (Trim + OrdinalIgnoreCase). A plain C# Contains let an
                    // existing row differing only by trailing space/case (e.g.
                    // stored "…Klinger " vs typed "…Klinger") slip through: we
                    // INSERTed a "duplicate", hit SQL 2601, and the outer
                    // number-allocation retry loop mis-read that as an invoice-
                    // number collision and failed the whole bill with "Could not
                    // allocate a unique invoice number." (prod 2026-07-24)
                    var newDescs = dto.Items
                        .Where(i => !string.IsNullOrWhiteSpace(i.Description))
                        .Select(i => i.Description!.Trim())
                        .Where(d => d.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (newDescs.Any())
                    {
                        var existing = (await _context.ItemDescriptions
                                .Where(d => newDescs.Contains(d.Name))
                                .Select(d => d.Name)
                                .ToListAsync())
                            .Select(n => n.Trim())
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var addedDesc = false;
                        foreach (var desc in newDescs.Where(d => !existing.Contains(d)))
                        {
                            _context.ItemDescriptions.Add(new ItemDescription { Name = desc });
                            addedDesc = true;
                        }
                        if (addedDesc) await _context.SaveChangesAsync();
                    }

                    // 2026-05-12: stock-out on save (create path).
                    await _stock.SyncInvoiceStockMovementsAsync(created);
                    // Post to the ledger from the same places stock reflows: those are
                    // exactly the points where the bill changed. A no-op while the
                    // company's ledger is not live, and replace-on-edit otherwise.
                    await _posting.PostInvoiceAsync(created);
                    await SalesDocumentRules.RefreshOrdersAsync(_context, created.CompanyId);
                    if (splitIds.Count > 0)
                    {
                        // Re-join with any earlier unbilled row of the same challan,
                        // and rebook open supplier purchases on the rows they now sit on.
                        await MergeUnbilledSplitsAsync(splitIds);
                        foreach (var id in leaveOut.Select(x => x.Challan.Id).Concat(splitIds)) await _purchases.SyncChallanAsync(id);
                    }
                    await transaction.CommitAsync();

                    // Reload with includes
                    var loaded = await _invoiceRepo.GetByIdAsync(created.Id);
                    return ToDto(loaded!);
                }
                catch (DbUpdateException dupEx) when (NumberAllocationRetry.IsUniqueViolation(dupEx))
                {
                    // Another concurrent create won the race for this
                    // number. Roll back, detach tracked entities so the
                    // next iteration starts clean, and retry.
                    lastConflict = dupEx;
                    _logger.LogWarning(
                        "Invoice number {Number} for company {CompanyId} collided with a concurrent create; retrying (attempt {Attempt}).",
                        nextInvoiceNumber, dto.CompanyId, attempt);
                    await transaction.RollbackAsync();
                    // A hand-typed number is the OPERATOR's choice, so a collision
                    // is reported, never retried: recomputing MAX + 1 here would
                    // quietly issue a different number than the one on their
                    // screen, which is the one failure this feature must not have.
                    if (dto.InvoiceNumber.HasValue)
                        throw new InvalidOperationException(
                            $"Bill #{dto.InvoiceNumber.Value} already exists for this company. Pick another number.", dupEx);

                    // Full reset so no rolled-back tracked entity (invoice,
                    // items, company, or the challan graph re-attached during
                    // the transition step) leaks into the next attempt and gets
                    // re-inserted with an explicit key or phantom-updated.
                    _context.ChangeTracker.Clear();
                    if (attempt < maxAttempts)
                        await Task.Delay(10 * attempt);
                    continue;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "InvoiceService: transaction rolled back");
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            throw new InvalidOperationException(
                "Could not allocate a unique invoice number after " + maxAttempts +
                " attempts. Please retry the request.", lastConflict);
        }

        // ── Standalone bill creation (no linked delivery challan) ─────────
        //
        // For FBR-only flows where the operator never issued a challan
        // (service invoices, retail walk-ins, ad-hoc billing). Re-uses the
        // regular bill numbering sequence so these bills appear on the same
        // Bills page and feed Item Rate History identically. The major
        // differences from CreateAsync above:
        //
        //   • No ChallanIds — operator types items directly. InvoiceItems
        //     are persisted with DeliveryItemId = null (the column is
        //     already nullable on the model).
        //   • No DeliveryChallans navigation gets populated, so no challan
        //     transitions, no PO-date updates, no DeliveryItem usage-count
        //     bump.
        //   • UnitRegistry.EnsureNamesAsync registers any new UOM strings
        //     the operator typed (matches what UpdateAsync already does
        //     for the edit path), then fractional-qty validation runs
        //     against the picked UOMs.
        public async Task<InvoiceDto> CreateStandaloneAsync(CreateStandaloneInvoiceDto dto)
        {
            var freightCharges = CommercialTotalCalculator.Validate(dto.FreightCharges);
            var company = await _companyRepo.GetByIdAsync(dto.CompanyId);
            if (company == null) throw new KeyNotFoundException("Company not found.");
            var taxTreatment = BillTaxTreatment.Validate(dto.TaxTreatment, company, dto.GSTRate);
            if (BillTaxTreatment.IsOutsideFbr(taxTreatment) && dto.FurtherTaxRate.GetValueOrDefault() != 0)
                throw new InvalidOperationException("Further tax is only available for FBR bills.");

            var client = await _context.Clients.FindAsync(dto.ClientId);
            if (client == null) throw new KeyNotFoundException("Client not found.");
            if (client.CompanyId != dto.CompanyId)
                throw new InvalidOperationException("Client does not belong to this company.");

            if (dto.Items == null || dto.Items.Count == 0)
                throw new InvalidOperationException("At least one item is required.");
            if (dto.Items.Any(i => i.Quantity <= 0))
                throw new InvalidOperationException("Quantity must be greater than zero.");
            if (dto.Items.Any(i => i.UnitPrice <= 0))
                throw new InvalidOperationException("All items must have a positive unit price.");
            if (dto.GSTRate < 0 || dto.GSTRate > 100)
                throw new InvalidOperationException("GST rate must be between 0 and 100.");

            // FBR [0043]: no future-dated bills. Evaluated against today in
            // Pakistan (PakistanClock) so it's correct on any server time zone
            // (the MonsterASP host is not PKT) — the old end-of-today-UTC cap
            // wrongly rejected "today" for the first ~5 hours of a Karachi day.
            if (PakistanClock.IsFutureInvoiceDate(dto.Date))
                throw new InvalidOperationException(FutureDateMessage(dto.Date));

            // Register any newly-typed UOM names + reject fractional qty
            // for integer-only UOMs. Mirrors the contract on the regular
            // create path (which inherits UOM from the challan's DeliveryItem
            // and is already validated upstream).
            await UnitRegistry.EnsureNamesAsync(_context, dto.Items.Select(i => i.UOM));
            await ValidateStandaloneItemDecimalQuantitiesAsync(dto.Items);

            // Preload referenced ItemTypes in a single round-trip
            var referencedTypeIds = dto.Items
                .Where(i => i.ItemTypeId.HasValue)
                .Select(i => i.ItemTypeId!.Value)
                .Distinct()
                .ToList();
            var typeMap = referencedTypeIds.Count == 0
                ? new Dictionary<int, ItemType>()
                : await _context.ItemTypes
                    .Where(t => referencedTypeIds.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id);

            // Per-company FBR defaults — same precedence chain as CreateAsync
            // minus step 3 (DeliveryItem.Unit), since there's no challan.
            var companyDefaultUOM = !string.IsNullOrWhiteSpace(company.FbrDefaultUOM)
                ? company.FbrDefaultUOM
                : "Numbers, pieces, units";
            var companyDefaultSaleType = !string.IsNullOrWhiteSpace(company.FbrDefaultSaleType)
                ? company.FbrDefaultSaleType
                : "Goods at Standard Rate (default)";

            var invoiceItems = new List<InvoiceItem>();
            foreach (var itemDto in dto.Items)
            {
                ItemType? itemType = null;
                if (itemDto.ItemTypeId.HasValue)
                    typeMap.TryGetValue(itemDto.ItemTypeId.Value, out itemType);

                var effectiveHSCode = !string.IsNullOrWhiteSpace(itemDto.HSCode)
                    ? itemDto.HSCode
                    : itemType?.HSCode;

                // 2026-05-13: ResolveUomAsync enforces:
                //   - typed UOM wins (and is registered in Units),
                //   - else inherit from ItemType,
                //   - else fetch FBR-recommended UOM for the HSCode,
                //   - else throw "UOM required" (no silent fallback).
                var (effectiveUOM, effectiveFbrUOMId) = await ResolveUomAsync(
                    dto.CompanyId,
                    itemDto.UOM,
                    itemDto.FbrUOMId,
                    itemType,
                    effectiveHSCode,
                    itemDto.Description ?? "(unnamed)");

                var effectiveSaleType = !string.IsNullOrWhiteSpace(itemDto.SaleType)
                    ? itemDto.SaleType
                    : !string.IsNullOrWhiteSpace(itemType?.SaleType)
                        ? itemType!.SaleType
                        : companyDefaultSaleType;

                var lineTotal = itemDto.Quantity * itemDto.UnitPrice;

                invoiceItems.Add(new InvoiceItem
                {
                    ActualUnitCost = itemDto.ActualUnitCost,
                    SupplierId = itemDto.SupplierId,
                    DeliveryItemId = null,            // standalone — no source line
                    ItemTypeId = itemType?.Id,
                    ItemTypeName = itemType?.Name ?? "",
                    Description = itemDto.Description ?? "",
                    Quantity = itemDto.Quantity,
                    UOM = effectiveUOM,
                    UnitPrice = itemDto.UnitPrice,
                    LineTotal = lineTotal,
                    HSCode = effectiveHSCode,
                    FbrUOMId = effectiveFbrUOMId,
                    SaleType = effectiveSaleType,
                    RateId = itemDto.RateId,
                    FixedNotifiedValueOrRetailPrice = itemDto.FixedNotifiedValueOrRetailPrice,
                    // SRO refs flow through directly — they're scenario-driven
                    // (only SN028-style reduced-rate bills set them) and are
                    // never derived from the catalog.
                    SroScheduleNo = string.IsNullOrWhiteSpace(itemDto.SroScheduleNo) ? null : itemDto.SroScheduleNo,
                    SroItemSerialNo = string.IsNullOrWhiteSpace(itemDto.SroItemSerialNo) ? null : itemDto.SroItemSerialNo,
                });

                if (itemType != null)
                {
                    itemType.UsageCount += 1;
                    itemType.LastUsedAt = DateTime.UtcNow;
                    _context.ItemTypes.Update(itemType);
                }
            }

            await new CommercialCostService(_context, _purchases).ValidateAsync(dto.CompanyId,
                dto.Items.Select(i => new ChallanPrivateCostLineDto { SupplierId = i.SupplierId, ActualUnitCost = i.ActualUnitCost }));

            // Bill-header defaults — identical to CreateAsync.
            const int SeededDefaultDocType = 4;
            var effectiveDocType = dto.DocumentType ?? SeededDefaultDocType;

            string? effectivePaymentMode = dto.PaymentMode;
            if (string.IsNullOrWhiteSpace(effectivePaymentMode))
            {
                var isRegistered = client.RegistrationType == "Registered";
                effectivePaymentMode = isRegistered
                    ? (!string.IsNullOrWhiteSpace(company.FbrDefaultPaymentModeRegistered)
                        ? company.FbrDefaultPaymentModeRegistered
                        : "Credit")
                    : (!string.IsNullOrWhiteSpace(company.FbrDefaultPaymentModeUnregistered)
                        ? company.FbrDefaultPaymentModeUnregistered
                        : "Cash");
            }

            var subtotal = invoiceItems.Sum(i => i.LineTotal);
            var gstAmount = Math.Round(subtotal * dto.GSTRate / 100, 2);
            // Further tax defaults to NONE: a null rate resolves to 0 and the
            // grand total is the same two-term sum it has always been. Routed
            // through the calculator so the third term cannot be forgotten.
            var furtherTaxRate = FurtherTaxCalculator.Resolve(dto.FurtherTaxRate, subtotal) > 0m ? dto.FurtherTaxRate : null;
            var furtherTaxAmount = FurtherTaxCalculator.Resolve(furtherTaxRate, subtotal);
            var grandTotal = FurtherTaxCalculator.GrandTotal(subtotal, gstAmount, furtherTaxAmount);
            // Withholding never moves the grand total — it is worked out FROM it
            // and only changes what the customer actually pays.
            var withholdingTaxRate = dto.WithholdingTaxRate;
            var withholdingTaxAmount = WithholdingTaxCalculator.Resolve(
                withholdingTaxRate, grandTotal, dto.WithholdingTaxAmount ?? 0m);

            // Audit C-14 (2026-05-13): same pre-save availability check
            // as the regular CreateAsync — only blocks under hard-block.
            if (company.InventoryTrackingEnabled && company.StockGuardHardBlock)
            {
                var requirements = invoiceItems
                    .Where(i => i.ItemTypeId.HasValue)
                    .Select(i => new StockRequirement(
                        i.ItemTypeId!.Value,
                        i.ItemTypeName ?? "",
                        i.Quantity))
                    .ToList();
                if (requirements.Count > 0)
                {
                    var shortages = await _stock.CheckAvailabilityAsync(dto.CompanyId, requirements);
                    if (shortages.Count > 0)
                    {
                        var names = string.Join(", ", shortages.Select(s =>
                            $"{s.ItemName} (need {s.RequiredQuantity}, have {s.OnHandQuantity})"));
                        throw new InvalidOperationException(
                            "Insufficient stock to issue this bill: " + names);
                    }
                }
            }

            if (company.StartingInvoiceNumber == 0)
                throw new InvalidOperationException("Starting invoice number has not been set for this company. Please set it first.");

            // Auto-tag PaymentTerms with the scenario code so FbrService can
            // route Validate / Submit calls to the correct scenarioId without
            // the operator having to type "[SNxxx]" themselves. Pattern matches
            // what InvoiceForm already does on the regular create path.
            //   • If dto.ScenarioId is set AND the existing PaymentTerms
            //     doesn't already start with "[SNxxx]", prepend it.
            //   • If neither is set, PaymentTerms passes through untouched.
            string? finalPaymentTerms = dto.PaymentTerms;
            if (!string.IsNullOrWhiteSpace(dto.ScenarioId))
            {
                var existing = (finalPaymentTerms ?? "").TrimStart();
                var hasTag = existing.StartsWith("[") && existing.Contains("]");
                if (!hasTag)
                    finalPaymentTerms = $"[{dto.ScenarioId.Trim()}] {finalPaymentTerms ?? ""}".Trim();
            }

            // Audit C-8 (2026-05-13): same retry-on-conflict shape as the
            // regular CreateAsync above. The UNIQUE (CompanyId,
            // InvoiceNumber) index now catches concurrent collisions; we
            // recompute MAX(InvoiceNumber)+1 and retry up to 3 times.
            const int maxAttempts = NumberAllocationRetry.DefaultMaxAttempts;
            DbUpdateException? lastConflict = null;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                int nextInvoiceNumber = 0;
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    // Serialize same-company allocation before reading MAX (see helper).
                    await AcquireInvoiceNumberLockAsync(dto.CompanyId);

                    // Share the regular numbering sequence — standalone bills are
                    // real bills, not demos — and the same Auto / Custom resolver
                    // as the challan-linked path.
                    nextInvoiceNumber = await ResolveSaleInvoiceNumberAsync(dto.CompanyId, company, dto.InvoiceNumber);
                    if (!dto.InvoiceNumber.HasValue) company.CurrentInvoiceNumber = nextInvoiceNumber;

                    // Fresh, navigation-free line clones per attempt (see CreateAsync).
                    var itemsForAttempt = invoiceItems.Select(src => new InvoiceItem
                    {
                        ActualUnitCost = src.ActualUnitCost,
                        SupplierId = src.SupplierId,
                        DeliveryItemId = src.DeliveryItemId,
                        ItemTypeId = src.ItemTypeId,
                        ItemTypeName = src.ItemTypeName,
                        Description = src.Description,
                        Quantity = src.Quantity,
                        UOM = src.UOM,
                        UnitPrice = src.UnitPrice,
                        LineTotal = src.LineTotal,
                        HSCode = src.HSCode,
                        FbrUOMId = src.FbrUOMId,
                        SaleType = src.SaleType,
                        RateId = src.RateId,
                        FixedNotifiedValueOrRetailPrice = src.FixedNotifiedValueOrRetailPrice
                    }).ToList();

                    var invoice = new Invoice
                    {
                        InvoiceNumber = nextInvoiceNumber,
                        Date = dto.Date,
                        CompanyId = dto.CompanyId,
                        ClientId = dto.ClientId,
                        Subtotal = subtotal,
                        TaxTreatment = taxTreatment,
                        GSTRate = dto.GSTRate,
                        GSTAmount = gstAmount,
                        FurtherTaxRate = furtherTaxRate,
                        FurtherTaxAmount = furtherTaxAmount,
                        WithholdingTaxRate = withholdingTaxRate,
                        WithholdingTaxAmount = withholdingTaxAmount,
                        GrandTotal = grandTotal,
                        FreightCharges = freightCharges,
                        AmountInWords = NumberToWordsConverter.Convert(grandTotal),
                        GroupTaxInvoiceByItemType = dto.GroupTaxInvoiceByItemType ?? company.DefaultGroupTaxInvoiceByItemType,
                        PaymentTerms = finalPaymentTerms,
                        Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim(),
                        DocumentType = effectiveDocType,
                        PaymentMode = effectivePaymentMode,
                        // Standalone bill has no challan to carry the PO — store it
                        // on the invoice when set at bill time (e.g. from a Sales Order).
                        ManualChallanNumber = string.IsNullOrWhiteSpace(dto.ManualChallanNumber) ? null : dto.ManualChallanNumber.Trim(),
                        Site = BillSite.Clean(dto.Site),
                        PoNumber = string.IsNullOrWhiteSpace(dto.PoNumber) ? null : dto.PoNumber.Trim(),
                        PoDate = dto.PoDate,
                        FbrInvoiceNumber = string.IsNullOrEmpty(company.InvoiceNumberPrefix)
                            ? nextInvoiceNumber.ToString()
                            : $"{company.InvoiceNumberPrefix}{nextInvoiceNumber}",
                        Items = itemsForAttempt
                    };

                    var created = await _invoiceRepo.CreateAsync(invoice);
                    await _companyRepo.UpdateAsync(company);

                    // Auto-save typed item descriptions for autocomplete — mirrors
                    // CreateAsync. Dedup Trim + OrdinalIgnoreCase to match the
                    // CI/trailing-space-insensitive IX_ItemDescriptions_Name index,
                    // else an existing "…name " vs typed "…name" slips past C#
                    // Contains → INSERT dup → 2601 → the number-retry loop mis-reads
                    // it and fails the bill with "Could not allocate…" (prod 2026-07-24).
                    var newDescs = dto.Items
                        .Where(i => !string.IsNullOrWhiteSpace(i.Description))
                        .Select(i => i.Description!.Trim())
                        .Where(d => d.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (newDescs.Count > 0)
                    {
                        var existing = (await _context.ItemDescriptions
                                .Where(d => newDescs.Contains(d.Name))
                                .Select(d => d.Name)
                                .ToListAsync())
                            .Select(n => n.Trim())
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                        var addedDesc = false;
                        foreach (var desc in newDescs.Where(d => !existing.Contains(d)))
                        {
                            _context.ItemDescriptions.Add(new ItemDescription { Name = desc });
                            addedDesc = true;
                        }
                        if (addedDesc) await _context.SaveChangesAsync();
                    }

                    // 2026-05-12: stock-out on save (standalone create path).
                    await _stock.SyncInvoiceStockMovementsAsync(created);
                    // Post to the ledger from the same places stock reflows: those are
                    // exactly the points where the bill changed. A no-op while the
                    // company's ledger is not live, and replace-on-edit otherwise.
                    await _posting.PostInvoiceAsync(created);
                    await SalesDocumentRules.RefreshOrdersAsync(_context, created.CompanyId);
                    await _purchases.SyncBillAsync(created.Id);
                    await transaction.CommitAsync();

                    var loaded = await _invoiceRepo.GetByIdAsync(created.Id);
                    return ToDto(loaded!);
                }
                catch (DbUpdateException dupEx) when (NumberAllocationRetry.IsUniqueViolation(dupEx))
                {
                    lastConflict = dupEx;
                    _logger.LogWarning(
                        "Standalone invoice number {Number} for company {CompanyId} collided with a concurrent create; retrying (attempt {Attempt}).",
                        nextInvoiceNumber, dto.CompanyId, attempt);
                    await transaction.RollbackAsync();
                    // A hand-typed number is the OPERATOR's choice, so a collision
                    // is reported, never retried: recomputing MAX + 1 here would
                    // quietly issue a different number than the one on their
                    // screen, which is the one failure this feature must not have.
                    if (dto.InvoiceNumber.HasValue)
                        throw new InvalidOperationException(
                            $"Bill #{dto.InvoiceNumber.Value} already exists for this company. Pick another number.", dupEx);

                    // Full reset — no rolled-back tracked entity leaks into the next attempt.
                    _context.ChangeTracker.Clear();
                    if (attempt < maxAttempts)
                        await Task.Delay(10 * attempt);
                    continue;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "InvoiceService: transaction rolled back");
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            throw new InvalidOperationException(
                "Could not allocate a unique invoice number after " + maxAttempts +
                " attempts. Please retry the request.", lastConflict);
        }

        /// <summary>
        /// Same fractional-qty contract as ValidateUpdateItemDecimalQuantitiesAsync
        /// but for the standalone-create DTO shape.
        /// </summary>
        private async Task ValidateStandaloneItemDecimalQuantitiesAsync(List<CreateStandaloneInvoiceItemDto> items)
        {
            var unitNames = items
                .Select(i => i.UOM)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (unitNames.Count == 0) return;

            var unitConfig = (await _context.Units
                .Where(u => unitNames.Contains(u.Name))
                .Select(u => new { u.Name, u.AllowsDecimalQuantity })
                .ToListAsync())
                .ToDictionary(u => u.Name, u => u.AllowsDecimalQuantity, StringComparer.OrdinalIgnoreCase);

            foreach (var it in items)
            {
                if (string.IsNullOrWhiteSpace(it.UOM)) continue;
                if (it.Quantity == Math.Truncate(it.Quantity)) continue;
                if (!unitConfig.TryGetValue(it.UOM!, out var allows) || !allows)
                    throw new InvalidOperationException(
                        $"Quantity '{it.Quantity}' for unit '{it.UOM}' must be a whole number. " +
                        $"Enable decimal quantity for this unit on the Units admin page if fractions are allowed.");
            }
        }

        /// <summary>
        /// Stock guard for the edit paths (2026-09-11). Runs AFTER
        /// <see cref="IStockService.SyncInvoiceStockMovementsAsync"/> has
        /// rewritten this invoice's OUT rows, inside the same transaction, and
        /// asks the ledger which of the invoice's effective item types now
        /// stand below zero. Company.StockGuardHardBlock = true → throw, so the
        /// caller's transaction rolls the save back (mirrors bill creation).
        /// Otherwise the list is returned for the client to show — the
        /// operator already confirmed on the form, this is the record of it.
        /// Effective type = Adjusted ?? physical, the same resolution the
        /// stock sync uses.
        /// </summary>
        private async Task<List<StockWarningDto>> EnforceStockGuardAfterSyncAsync(Invoice invoice)
        {
            var flags = await _context.Companies
                .AsNoTracking()
                .Where(c => c.Id == invoice.CompanyId)
                .Select(c => new { c.InventoryTrackingEnabled, c.StockGuardHardBlock })
                .FirstOrDefaultAsync();
            if (flags == null || !flags.InventoryTrackingEnabled)
                return new List<StockWarningDto>();

            var effectiveTypeIds = invoice.Items
                .Select(ii => ii.Adjustment?.AdjustedItemTypeId ?? ii.ItemTypeId)
                .Where(t => t.HasValue)
                .Select(t => t!.Value)
                .Distinct()
                .ToList();
            if (effectiveTypeIds.Count == 0) return new List<StockWarningDto>();

            var negatives = await _stock.GetNegativePositionsAsync(invoice.CompanyId, effectiveTypeIds);
            if (negatives.Count == 0) return negatives;

            if (flags.StockGuardHardBlock)
            {
                var names = string.Join(", ", negatives.Select(n =>
                    $"{n.ItemTypeName} (on-hand would be {n.OnHand:0.####})"));
                throw new InvalidOperationException(
                    "Insufficient stock to save this invoice: " + names +
                    ". Reduce the quantity or receive stock first.");
            }
            return negatives;
        }

        public async Task<InvoiceDto?> UpdateAsync(int id, UpdateInvoiceDto dto)
        {
            var invoice = await _invoiceRepo.GetByIdAsync(id);
            if (invoice == null) return null;
            var taxCompany = await _companyRepo.GetByIdAsync(invoice.CompanyId) ?? throw new KeyNotFoundException("Company not found.");
            var taxTreatment = BillTaxTreatment.Validate(dto.TaxTreatment, taxCompany, dto.GSTRate, invoice.TaxTreatment);
            if (BillTaxTreatment.IsOutsideFbr(taxTreatment) && dto.FurtherTaxRate.GetValueOrDefault() != 0)
                throw new InvalidOperationException("Further tax is only available for FBR bills.");
            var freightCharges = dto.FreightCharges.HasValue
                ? CommercialTotalCalculator.Validate(dto.FreightCharges.Value) : invoice.FreightCharges;

            if (!IsInvoiceEditable(invoice))
                throw new InvalidOperationException(invoice.IsCancelled
                    ? "Cannot edit a cancelled bill."
                    : "Cannot edit a bill that has been submitted to FBR.");
            await AssertNoLiveNoteAsync(invoice.Id, "edit the bill");

            // Debit/Credit Notes are immutable after creation: their lines were
            // derived from (and value-capped at) the original invoice, and a
            // free edit here could raise them past the FBR 0067 cap. To change
            // a note, void it and generate a new one from the Returns screen.
            if (invoice.DocumentType == 9 || invoice.DocumentType == 10)
                throw new InvalidOperationException(
                    "A Debit/Credit Note cannot be edited. Void it and create a new return from the Return Invoices screen.");

            // ...and the reverse flip: a sale bill can never be converted INTO
            // a note via edit — notes live in a separate numbering sequence
            // and stock direction, so a flip would corrupt both. (The Reverse
            // action is the only way to create a note.)
            if (dto.DocumentType == 9 || dto.DocumentType == 10)
                throw new InvalidOperationException(
                    "A bill cannot be converted into a Debit/Credit Note. Use the Reverse action on a submitted invoice instead.");

            if (dto.GSTRate < 0 || dto.GSTRate > 100)
                throw new InvalidOperationException("GST rate must be between 0 and 100.");
            if (dto.Items == null || dto.Items.Count == 0)
                throw new InvalidOperationException("At least one item is required.");

            // Auto-register any new UOM names typed on the bill (e.g. an
            // operator overrides UOM on a line) so they appear in the
            // Units admin screen, then reject fractional quantities for
            // integer-only UOMs.
            await MyApp.Api.Helpers.UnitRegistry.EnsureNamesAsync(_context, dto.Items.Select(i => i.UOM));
            await ValidateUpdateItemDecimalQuantitiesAsync(dto.Items);

            // A bill's items cannot be added or removed from here — that must happen on the
            // linked delivery challan (which auto-syncs). Reject any attempt to add or drop items.
            var incomingIds = dto.Items.Select(i => i.Id).ToHashSet();
            if (dto.Items.Any(i => i.Id <= 0))
                throw new InvalidOperationException(
                    "Cannot add new items directly to a bill. Add the item to the linked delivery challan instead.");

            var existingIds = invoice.Items.Select(ii => ii.Id).ToHashSet();
            var missingFromPayload = existingIds.Except(incomingIds).ToList();
            if (missingFromPayload.Count > 0)
                throw new InvalidOperationException(
                    "Cannot remove items directly from a bill. Remove the item from the linked delivery challan instead.");

            var extrasInPayload = incomingIds.Except(existingIds).ToList();
            if (extrasInPayload.Count > 0)
                throw new InvalidOperationException(
                    $"Bill item id(s) [{string.Join(", ", extrasInPayload)}] do not belong to this bill.");

            await using var transaction = _context.Database.CurrentTransaction == null
                ? await _context.Database.BeginTransactionAsync() : null;
            try
            {
                await AssertBillSnapshotCurrentAsync(invoice);
                var commercialSnapshot = TaxFilingProjection.SourceVersion(invoice);
                var previouslyAdjusted = TaxFilingProjection.HasConsultantWork(invoice);
                // Update invoice-level fields
                if (dto.Date.HasValue)
                {
                    var newDate = dto.Date.Value;
                    // FBR [0043]: no future-dated bills — evaluated against today
                    // in Pakistan (PakistanClock), correct on any server zone.
                    // Block only a CHANGE to a future date: an invoice already
                    // dated in the future by the Tax Sheet "Transfer to next
                    // month" flow may be edited/classified without re-dating, so
                    // we compare date-only against the stored value and let an
                    // unchanged future date through.
                    if (PakistanClock.IsFutureInvoiceDate(newDate) && newDate.Date != invoice.Date.Date)
                        throw new InvalidOperationException(FutureDateMessage(newDate));
                    invoice.Date = newDate;
                }
                // ── Renumbering ──────────────────────────────────────
                // Null means the caller did not mention the number, and the same
                // number is a no-op, so an ordinary edit never reaches any of this.
                if (dto.InvoiceNumber.HasValue && dto.InvoiceNumber.Value != invoice.InvoiceNumber)
                {
                    // Deliberately TIGHTER than IsInvoiceEditable, which allows an
                    // edit while a submit is in flight or its outcome is unknown.
                    // Editing line data then is one thing; changing the NUMBER is
                    // another: "Submitting" means a POST carrying the current
                    // number is on the wire, and "Uncertain" means FBR may already
                    // hold the bill under it. Renumbering in either state leaves
                    // our record disagreeing with FBR's filing, with nothing on
                    // our side able to reconcile it.
                    if (!FbrSubmissionStatus.IsSubmittable(invoice.FbrStatus)
                        || !string.IsNullOrEmpty(invoice.FbrIRN))
                        throw new InvalidOperationException(
                            "This bill's number cannot be changed — it has been sent to FBR. " +
                            "Reset its FBR submission first if the filing was never accepted.");

                    // Same serialization as the create paths, so a renumber and a
                    // concurrent create cannot both land on the number.
                    await AcquireInvoiceNumberLockAsync(invoice.CompanyId);

                    var numberingCompany = await _context.Companies
                        .FirstOrDefaultAsync(c => c.Id == invoice.CompanyId)
                        ?? throw new InvalidOperationException("Company not found for this bill.");

                    var renumbered = await ResolveSaleInvoiceNumberAsync(
                        invoice.CompanyId, numberingCompany, dto.InvoiceNumber, excludeInvoiceId: invoice.Id);

                    invoice.InvoiceNumber = renumbered;
                    // The printed document number follows the sequence number, the
                    // same way both create paths derive it.
                    invoice.FbrInvoiceNumber = string.IsNullOrEmpty(numberingCompany.InvoiceNumberPrefix)
                        ? renumbered.ToString()
                        : $"{numberingCompany.InvoiceNumberPrefix}{renumbered}";
                }

                if (invoice.TaxTreatment != taxTreatment)
                {
                    invoice.TaxFilingRowsJson = null;
                    invoice.FbrReviewedAt = null;
                    invoice.FbrReviewRequiredAt = null;
                    invoice.FbrStatus = null;
                    invoice.FbrErrorMessage = null;
                }
                invoice.TaxTreatment = taxTreatment;
                invoice.GSTRate = dto.GSTRate;
                // Both taxes are re-stated on every full edit, so clearing the
                // selection genuinely clears the tax rather than leaving the
                // previous rate stuck on the document. The AMOUNTS are derived
                // below from the recalculated totals — a client-supplied amount
                // is never trusted, only the fixed-amount withholding figure,
                // and even that is clamped.
                invoice.FurtherTaxRate = dto.FurtherTaxRate is > 0m ? dto.FurtherTaxRate : null;
                invoice.FreightCharges = freightCharges;
                invoice.WithholdingTaxRate = dto.WithholdingTaxRate;
                invoice.WithholdingTaxAmount = dto.WithholdingTaxAmount ?? 0m;
                if (dto.GroupTaxInvoiceByItemType.HasValue)
                    invoice.GroupTaxInvoiceByItemType = dto.GroupTaxInvoiceByItemType.Value;
                invoice.PaymentTerms = dto.PaymentTerms;
                if (dto.ManualChallanNumber != null)
                {
                    if (invoice.DeliveryChallans.Count > 0 && !string.IsNullOrWhiteSpace(dto.ManualChallanNumber))
                        throw new InvalidOperationException("Manual challan references are only available on bills without linked challans.");
                    invoice.ManualChallanNumber = string.IsNullOrWhiteSpace(dto.ManualChallanNumber) ? null : dto.ManualChallanNumber.Trim();
                }
                if (dto.Site != null)
                {
                    // A challan-linked bill shows its challans' sites; its site is changed on the challan.
                    if (invoice.DeliveryChallans.Count > 0 && !string.IsNullOrWhiteSpace(dto.Site))
                        throw new InvalidOperationException("This bill takes its site from its delivery challans. Change the site on the challan.");
                    invoice.Site = BillSite.Clean(dto.Site);
                }
                if (dto.PoNumber != null)
                {
                    if (invoice.DeliveryChallans.Count == 0)
                    {
                        invoice.PoNumber = string.IsNullOrWhiteSpace(dto.PoNumber) ? null : dto.PoNumber.Trim();
                        invoice.PoDate = invoice.PoNumber == null ? null : dto.PoDate?.Date;
                    }
                    else
                    {
                        // One PO from here would overwrite the others.
                        if (BillPo.Varies(invoice))
                            throw new InvalidOperationException("This bill's delivery challans have different POs. Change the PO on each challan.");
                        BillPo.SetOnAll(invoice, dto.PoNumber, dto.PoDate);
                    }
                }
                invoice.Notes = string.IsNullOrWhiteSpace(dto.Notes) ? null : dto.Notes.Trim();
                invoice.DocumentType = dto.DocumentType ?? invoice.DocumentType;
                invoice.PaymentMode = dto.PaymentMode;

                // Allow buyer reassignment ONLY on standalone bills (no
                // linked delivery challan). For challan-linked bills the
                // buyer is owned by the challan; changing it here would
                // put the bill out of sync with its source challan, so
                // we surface a clear error instead of silently accepting.
                if (dto.ClientId.HasValue && dto.ClientId.Value != invoice.ClientId)
                {
                    if (invoice.DeliveryChallans != null && invoice.DeliveryChallans.Any())
                        throw new InvalidOperationException(
                            "Cannot change the buyer on a challan-linked bill. " +
                            "Edit the buyer on the linked delivery challan, or recreate the bill.");
                    var newClient = await _context.Clients.FindAsync(dto.ClientId.Value);
                    if (newClient == null)
                        throw new InvalidOperationException($"Client {dto.ClientId.Value} not found.");
                    if (newClient.CompanyId != invoice.CompanyId)
                        throw new InvalidOperationException("Client does not belong to this company.");
                    invoice.ClientId = newClient.Id;
                }

                // Preload any referenced ItemTypes in one round-trip
                var referencedTypeIds = dto.Items
                    .Where(i => i.ItemTypeId.HasValue)
                    .Select(i => i.ItemTypeId!.Value)
                    .Distinct()
                    .ToList();
                var typeMap = referencedTypeIds.Count == 0
                    ? new Dictionary<int, ItemType>()
                    : await _context.ItemTypes
                        .Where(t => referencedTypeIds.Contains(t.Id))
                        .ToDictionaryAsync(t => t.Id);

                // Update existing items. If the line has an ItemTypeId set, re-derive
                // UOM / HS Code / Sale Type / FbrUOMId from that ItemType — the user
                // edits these indirectly by picking a different ItemType on the bill.
                foreach (var itemDto in dto.Items)
                {
                    var existing = invoice.Items.First(ii => ii.Id == itemDto.Id);
                    // AwayFromZero to match the narrow-edit path (:1617), the
                    // overlay snapshot, and the SQL backfill — otherwise a
                    // ".xx5" midpoint rounds differently here (banker's ToEven)
                    // and the stored LineTotal drifts one paisa from the
                    // snapshot with no real edit, tripping the drift guard.
                    var lineTotal = Math.Round(itemDto.Quantity * itemDto.UnitPrice, 2, MidpointRounding.AwayFromZero);

                    ItemType? pickedType = null;
                    if (itemDto.ItemTypeId.HasValue && typeMap.TryGetValue(itemDto.ItemTypeId.Value, out var t))
                        pickedType = t;

                    existing.Description = itemDto.Description;
                    existing.Quantity = itemDto.Quantity;
                    existing.UnitPrice = itemDto.UnitPrice;
                    existing.LineTotal = lineTotal;
                    existing.RateId = itemDto.RateId;
                    // 3rd-schedule retail price is always edit-driven (never inherited
                    // from the ItemType catalog), so it's applied the same way in both
                    // branches below.
                    existing.FixedNotifiedValueOrRetailPrice = itemDto.FixedNotifiedValueOrRetailPrice;
                    // SRO references — same: edit-driven, not catalog-inherited.
                    // Required for non-18 % rates (FBR rules 0077 / 0078).
                    if (itemDto.SroScheduleNo != null)
                        existing.SroScheduleNo = itemDto.SroScheduleNo;
                    if (itemDto.SroItemSerialNo != null)
                        existing.SroItemSerialNo = itemDto.SroItemSerialNo;

                    if (pickedType != null)
                    {
                        // Item Type drives the FBR classification fields (HS Code,
                        // Sale Type). The UOM, however, follows what the caller sent —
                        // the bill's own challan/physical unit — and only falls back to
                        // the Item Type's UOM when the caller left it blank. Picking an
                        // Item Type on the Bills tab must NOT change the unit; the Item
                        // Type's UOM is adopted on the Invoices tab (UpdateItemTypesAsync).
                        existing.ItemTypeId = pickedType.Id;
                        existing.ItemTypeName = pickedType.Name;
                        existing.UOM = !string.IsNullOrWhiteSpace(itemDto.UOM)
                            ? itemDto.UOM!
                            : (pickedType.UOM ?? "");
                        existing.FbrUOMId = itemDto.FbrUOMId ?? pickedType.FbrUOMId;
                        existing.HSCode = pickedType.HSCode;
                        existing.SaleType = pickedType.SaleType ?? itemDto.SaleType ?? existing.SaleType;
                    }
                    else
                    {
                        // No ItemType on the line → resolve UOM via the
                        // same policy used on the standalone create path
                        // (2026-05-13). Throws when neither UOM nor
                        // HSCode is provided, auto-fills from FBR's
                        // recommendation when HSCode is given but UOM
                        // is blank.
                        var (resolvedUom, resolvedFbrUomId) = await ResolveUomAsync(
                            invoice.CompanyId,
                            itemDto.UOM,
                            itemDto.FbrUOMId,
                            null,
                            itemDto.HSCode,
                            itemDto.Description ?? "(unnamed)");
                        existing.ItemTypeId = null;
                        existing.UOM = resolvedUom;
                        existing.HSCode = itemDto.HSCode;
                        existing.FbrUOMId = resolvedFbrUomId;
                        existing.SaleType = itemDto.SaleType;
                    }
                }

                // Recalculate totals
                invoice.Subtotal = invoice.Items.Sum(ii => ii.LineTotal);
                invoice.GSTAmount = Math.Round(invoice.Subtotal * invoice.GSTRate / 100, 2);
                // The stored further-tax RATE survives an edit; the amount is
                // always re-derived from the new subtotal, never carried over.
                invoice.FurtherTaxAmount = FurtherTaxCalculator.Resolve(invoice.FurtherTaxRate, invoice.Subtotal);
                invoice.GrandTotal = FurtherTaxCalculator.GrandTotal(
                    invoice.Subtotal, invoice.GSTAmount, invoice.FurtherTaxAmount);
                invoice.WithholdingTaxAmount = WithholdingTaxCalculator.Resolve(
                    invoice.WithholdingTaxRate, invoice.GrandTotal, invoice.WithholdingTaxAmount);
                if (dto.FreightCharges.HasValue && invoice.AmountPaid > CommercialTotalCalculator.Collectible(invoice.GrandTotal, invoice.WithholdingTaxAmount, invoice.FreightCharges))
                    throw new InvalidOperationException("The commercial bill total cannot be less than receipts already allocated to this bill.");
                invoice.AmountInWords = NumberToWordsConverter.Convert(invoice.GrandTotal);

                TaxFilingProjection.RecordCommercialChange(invoice, commercialSnapshot, previouslyAdjusted);

                RecalculateBillTotals(invoice);

                // Any edit invalidates a previous validation
                if (invoice.FbrStatus != "Submitted")
                {
                    invoice.FbrStatus = null;
                    invoice.FbrErrorMessage = null;
                }

                // Keep the underlying delivery item in sync with the bill's changes
                // (description, quantity, UOM) so the challan reflects the same edits.
                await SyncDeliveryItemsFromInvoiceEditAsync(invoice);

                await _context.SaveChangesAsync();
                // 2026-05-12: stock-out on save (full-edit path).
                // See UpdateItemTypesAsync for rationale.
                await _stock.SyncInvoiceStockMovementsAsync(invoice);
                // Post to the ledger from the same places stock reflows: those are
                // exactly the points where the bill changed. A no-op while the
                // company's ledger is not live, and replace-on-edit otherwise.
                await _posting.PostInvoiceAsync(invoice);
                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                // Stock guard (2026-09-11): hard-block rolls back here,
                // soft mode rides back on the DTO as warnings.
                var stockWarnings = await EnforceStockGuardAfterSyncAsync(invoice);
                await _purchases.SyncInvoiceSourcesAsync(invoice.Id);
                await LocalPurchaseAllocations.AssertSourcesCoverPurchasesAsync(_context, invoice.CompanyId, invoice.Id);
                if (transaction != null) await transaction.CommitAsync();

                var reloaded = await _invoiceRepo.GetByIdAsync(id);
                if (reloaded == null) return null;
                var dtoOut = ToDto(reloaded);
                if (stockWarnings.Count > 0) dtoOut.StockWarnings = stockWarnings;
                return dtoOut;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InvoiceService: transaction rolled back");
                if (transaction != null) await transaction.RollbackAsync();
                throw;
            }
        }

        // ── Narrow edit path: Item Type re-classification (+ optional Qty + Price) ─
        //
        // Two permission flows feed this method, distinguished by the
        // allowQuantityEdit flag (set by the controller from the request's
        // permission gate):
        //
        //   • allowQuantityEdit = false  → invoices.manage.update.itemtype
        //       Operator can only change which ItemType each line points
        //       at. Quantity / UnitPrice values in the payload are
        //       ignored. Used by the FBR-classification helper role.
        //
        //   • allowQuantityEdit = true   → invoices.manage.update.itemtype.qty
        //       Item Type + Quantity + UnitPrice. Common during FBR
        //       classification: operator splits one line into multiple
        //       HS-coded lines, redistributing qty and price. The total-
        //       preservation guard below ensures the bill's bottom line
        //       stays equal to what the buyer was actually billed —
        //       within a small tolerance (configurable, default 2 PKR)
        //       to absorb rounding noise from the rebalance.
        //
        // GST rate, dates, payment terms, doc type, SRO refs, etc. are
        // still ignored on both paths.
        public async Task<InvoiceDto?> UpdateItemTypesAsync(int id, UpdateInvoiceItemTypesDto dto, bool allowQuantityEdit = false, string? actorUserName = null)
        {
            var invoice = await _invoiceRepo.GetByIdAsync(id);
            if (invoice == null) return null;
            if (invoice.TaxFilingRowsJson != null)
                throw new InvalidOperationException("This invoice uses tax filing rows. Edit its classifications in Tax filing rows to preserve the original bill.");

            if (!IsInvoiceEditable(invoice))
                throw new InvalidOperationException(invoice.IsCancelled
                    ? "Cannot edit a cancelled bill."
                    : "Cannot edit a bill that has been submitted to FBR.");
            await AssertNoLiveNoteAsync(invoice.Id, "edit the bill");

            // Notes are immutable (see UpdateAsync) — the narrow edit paths
            // could equally push a note past its original-invoice cap.
            if (invoice.DocumentType == 9 || invoice.DocumentType == 10)
                throw new InvalidOperationException(
                    "A Debit/Credit Note cannot be edited. Void it and create a new return from the Return Invoices screen.");

            if (dto.Items == null || dto.Items.Count == 0)
                throw new InvalidOperationException("At least one item is required.");

            var asAdjustment = allowQuantityEdit
                && string.Equals(dto.WriteMode, "adjustment", StringComparison.OrdinalIgnoreCase);

            // Restriction F: zero unit price not allowed when the .qty
            // path is active (operator is editing prices, not just
            // classifying). Negative is also blocked. Zero unit price on
            // an FBR-imported bill would imply giveaway items, which is
            // a real-business workaround not a tax-claim adjustment.
            if (allowQuantityEdit)
            {
                var badPriceRows = dto.Items
                    .Where(r => r.UnitPrice.HasValue && r.UnitPrice.Value <= 0m)
                    .Select(r => r.Id).ToList();
                if (badPriceRows.Count > 0)
                    throw new InvalidOperationException(
                        $"Unit price must be greater than zero. Bill item id(s) [{string.Join(", ", badPriceRows)}] " +
                        $"have zero or negative unit price.");

                var badQtyRows = dto.Items
                    .Where(r => r.Quantity.HasValue && r.Quantity.Value <= 0m)
                    .Select(r => r.Id).ToList();
                if (badQtyRows.Count > 0)
                    throw new InvalidOperationException(
                        $"Quantity must be greater than zero. Bill item id(s) [{string.Join(", ", badQtyRows)}] " +
                        $"have zero or negative quantity.");
            }

            if (dto.Items.Select(r => r.Id).Distinct().Count() != dto.Items.Count)
                throw new InvalidOperationException("Each bill item may appear only once in an adjustment.");

            // Capture before-state for the audit log. Snapshot the
            // current values BEFORE we mutate them, so the log can show
            // exactly what changed.
            var beforeSnapshot = invoice.Items.ToDictionary(
                ii => ii.Id,
                ii => new
                {
                    ii.ItemTypeId,
                    ItemTypeName = ii.ItemTypeName,
                    ii.Quantity,
                    ii.UnitPrice,
                    ii.LineTotal,
                });
            var beforeSubtotal = invoice.Subtotal;
            var beforeGrandTotal = invoice.GrandTotal;

            // Reject any incoming ItemId that doesn't exist on the bill
            // (mirror the safety check in UpdateAsync — operator cannot add /
            // remove lines through this path either).
            var existingIds = invoice.Items.Select(ii => ii.Id).ToHashSet();
            var unknownIds = dto.Items.Where(i => i.Id <= 0 || !existingIds.Contains(i.Id))
                                       .Select(i => i.Id).ToList();
            if (unknownIds.Count > 0)
                throw new InvalidOperationException(
                    $"Bill item id(s) [{string.Join(", ", unknownIds)}] do not belong to this bill.");

            // ── "Exact Line Total" adjustment method (2026-09-16) ────────────
            // The operator states what a line must COME TO and the unit price is
            // derived, instead of typing a price and hoping it multiplies back.
            // The grouped view sums several lines into one row, so the caller
            // allocates its target across those lines and states each line's
            // share; resolving it here (rather than trusting a client-computed
            // price) is what makes SUM(LineTotal) land on the target exactly.
            //
            // Normalising into row.UnitPrice deliberately keeps every path below
            // untouched: the overlay writer, the bill writer and the subtotal
            // recompute all continue to read Quantity x UnitPrice.
            // Which unit each row will END UP on, and whether that unit carries
            // fractions. Needed by the exact-line-total rule below: a quantity
            // like 1.61 KG is a real thing to file, and refusing every fraction
            // outright stopped a consultant filing one against a 1,565 line even
            // though KG is configured decimal-allowed (INV-3922, 2026-09-23).
            var exactTypeIds = dto.Items.Where(i => i.ItemTypeId.HasValue)
                .Select(i => i.ItemTypeId!.Value).Distinct().ToList();
            var exactTypeUoms = exactTypeIds.Count == 0
                ? new Dictionary<int, string>()
                : (await _context.ItemTypes
                    .Where(t => exactTypeIds.Contains(t.Id))
                    .Select(t => new { t.Id, t.UOM })
                    .ToListAsync())
                  .ToDictionary(t => t.Id, t => t.UOM ?? "");

            string RowUom(UpdateInvoiceItemTypeRow r)
            {
                if (r.ItemTypeId.HasValue && exactTypeUoms.TryGetValue(r.ItemTypeId.Value, out var u))
                    return u;
                return invoice.Items.FirstOrDefault(ii => ii.Id == r.Id)?.UOM ?? "";
            }

            var exactUnitNames = dto.Items.Select(RowUom)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var exactDecimalUnits = exactUnitNames.Count == 0
                ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                : (await _context.Units
                    .Where(u => exactUnitNames.Contains(u.Name))
                    .Select(u => new { u.Name, u.AllowsDecimalQuantity })
                    .ToListAsync())
                  .ToDictionary(u => u.Name, u => u.AllowsDecimalQuantity, StringComparer.OrdinalIgnoreCase);

            bool UnitAllowsDecimal(string unit) =>
                !string.IsNullOrWhiteSpace(unit)
                && exactDecimalUnits.TryGetValue(unit, out var allows) && allows;

            if (allowQuantityEdit)
            {
                var existingById = invoice.Items.ToDictionary(ii => ii.Id);
                foreach (var row in dto.Items)
                {
                    // A price beyond the column's scale would be silently
                    // rounded on save, so the bill would not reproduce what the
                    // operator was shown. Refuse it instead.
                    if (row.UnitPrice.HasValue && decimal.Round(row.UnitPrice.Value, 12) != row.UnitPrice.Value)
                        throw new InvalidOperationException(
                            $"Unit price for bill item id {row.Id} has more than 12 decimal places.");

                    if (!row.ExactLineTotal.HasValue) continue;

                    var target = row.ExactLineTotal.Value;
                    if (target <= 0m)
                        throw new InvalidOperationException(
                            $"Exact line total for bill item id {row.Id} must be greater than zero.");
                    if (decimal.Round(target, 2) != target)
                        throw new InvalidOperationException(
                            $"Exact line total for bill item id {row.Id} must be a rupee amount with at most 2 decimal places.");

                    var qty = row.Quantity ?? existingById[row.Id].Quantity;
                    if (qty <= 0m)
                        throw new InvalidOperationException(
                            $"Exact line total for bill item id {row.Id} needs a quantity greater than zero.");
                    // The reproduction check just below is the real guard \u2014 it proves
                    // the derived rate divides back into the target at the stored
                    // precision. A fraction only has to be refused when the UNIT
                    // itself does not carry one.
                    if (!asAdjustment && qty != decimal.Truncate(qty) && !UnitAllowsDecimal(RowUom(row)))
                        throw new InvalidOperationException(
                            $"Exact line total for bill item id {row.Id} needs a whole-number quantity (got {qty}). " +
                            $"Enable decimal quantity for unit '{RowUom(row)}' on the Units admin page if fractions are allowed.");

                    // 12dp is the column's scale, so this is the most precise
                    // rate that survives the round trip.
                    var derived = decimal.Round(target / qty, 12, MidpointRounding.AwayFromZero);
                    var reproduced = decimal.Round(qty * derived, 2, MidpointRounding.AwayFromZero);
                    if (reproduced != target)
                        throw new InvalidOperationException(
                            $"Bill item id {row.Id}: {target:N2} cannot be reproduced exactly from a whole quantity of " +
                            $"{qty:N0} at the stored precision (closest is {reproduced:N2}). " +
                            $"Adjust the quantity or the target amount.");

                    row.UnitPrice = derived;
                    row.Quantity ??= qty;
                }
            }

            var referencedTypeIds = dto.Items.Where(i => i.ItemTypeId.HasValue)
                .Select(i => i.ItemTypeId!.Value)
                .Concat(invoice.Items.Where(i => i.ItemTypeId.HasValue).Select(i => i.ItemTypeId!.Value))
                .Concat(invoice.Items.Where(i => i.Adjustment?.AdjustedItemTypeId != null)
                    .Select(i => i.Adjustment!.AdjustedItemTypeId!.Value))
                .Distinct().ToList();
            var typeMap = referencedTypeIds.Count == 0
                ? new Dictionary<int, ItemType>()
                : await _context.ItemTypes
                    .Where(t => referencedTypeIds.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id);

            // If the .qty path is active, validate fractional qty against
            // the (possibly newly-derived) UOM. We project the would-be UOM
            // for each row first so the validation lookup uses the final
            // unit name, not the stale one.
            if (allowQuantityEdit)
            {
                // Overlay shares are internal allocations; validate the whole
                // effective FBR group, including lines omitted by partial requests.
                var requested = dto.Items.ToDictionary(r => r.Id);
                var projected = invoice.Items.Select(existing =>
                {
                    requested.TryGetValue(existing.Id, out var row);
                    var typeId = row != null ? row.ItemTypeId ?? existing.ItemTypeId : existing.Adjustment?.AdjustedItemTypeId ?? existing.ItemTypeId;
                    typeMap.TryGetValue(typeId ?? 0, out var picked);
                    var reclassified = row != null && picked != null && picked.Id != existing.ItemTypeId;
                    var overlay = row == null ? existing.Adjustment : null;
                    return new InvoiceItem
                    {
                        Id = existing.Id,
                        ItemTypeId = reclassified ? picked!.Id : overlay?.AdjustedItemTypeId ?? existing.ItemTypeId,
                        ItemTypeName = reclassified ? picked!.Name : overlay?.AdjustedItemTypeName ?? existing.ItemTypeName,
                        UOM = reclassified ? picked!.UOM ?? "" : overlay?.AdjustedUOM ?? (existing.ItemType?.UOM ?? existing.UOM),
                        HSCode = reclassified ? picked!.HSCode : overlay?.AdjustedHSCode ?? existing.HSCode,
                        SaleType = reclassified ? picked!.SaleType : overlay?.AdjustedSaleType ?? existing.SaleType,
                        RateId = existing.RateId,
                        SroScheduleNo = existing.SroScheduleNo,
                        SroItemSerialNo = existing.SroItemSerialNo,
                        Quantity = row?.Quantity ?? overlay?.AdjustedQuantity ?? existing.Quantity
                    };
                }).ToList();
                var rowsToValidate = asAdjustment
                    ? projected.GroupBy(TaxInvoiceGrouping.Key)
                        .Select(g => new { Qty = g.Sum(i => i.Quantity), Unit = g.First().UOM }).ToList()
                    : dto.Items.Where(r => r.Quantity.HasValue).Select(r => new
                    {
                        Qty = r.Quantity!.Value,
                        Unit = r.ItemTypeId.HasValue && typeMap.TryGetValue(r.ItemTypeId.Value, out var t)
                            ? t.UOM ?? "" : invoice.Items.First(i => i.Id == r.Id).UOM
                    }).ToList();
                if (rowsToValidate.Count > 0)
                {
                    var unitNames = rowsToValidate.Select(r => r.Unit)
                        .Where(u => !string.IsNullOrWhiteSpace(u))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    var unitConfig = unitNames.Count == 0
                        ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                        : (await _context.Units
                            .Where(u => unitNames.Contains(u.Name))
                            .Select(u => new { u.Name, u.AllowsDecimalQuantity })
                            .ToListAsync())
                          .ToDictionary(u => u.Name, u => u.AllowsDecimalQuantity, StringComparer.OrdinalIgnoreCase);

                    foreach (var row in rowsToValidate)
                    {
                        if (row.Qty == Math.Truncate(row.Qty)) continue;
                        if (!unitConfig.TryGetValue(row.Unit, out var allows) || !allows)
                            throw new InvalidOperationException(
                                $"Quantity '{row.Qty}' for unit '{row.Unit}' must be a whole number. " +
                                $"Enable decimal quantity for this unit on the Units admin page if fractions are allowed.");
                    }
                }
            }

            // Dual-book write-mode (2026-05-11):
            //   "adjustment" — only honoured on the .qty path. Each row's
            //                  honoured fields are persisted to an
            //                  InvoiceItemAdjustment overlay (upsert).
            //                  InvoiceItem rows stay untouched, so the
            //                  printed bill keeps its real qty/price.
            //   "bill" (default) — existing behaviour: mutate InvoiceItem
            //                  directly. Both the bill print and the FBR
            //                  view reflect the change.
            //
            // The plain .itemtype endpoint always behaves like "bill"
            // because dto.WriteMode is ignored when allowQuantityEdit is
            // false — Item Type re-classification belongs on the bill
            // proper, not in a tax-filing overlay.
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await AssertBillSnapshotCurrentAsync(invoice);
                var commercialSnapshot = TaxFilingProjection.SourceVersion(invoice);
                var previouslyAdjusted = TaxFilingProjection.HasConsultantWork(invoice);
                if (dto.CompleteConsultantReview && !asAdjustment)
                    throw new InvalidOperationException("Complete review from the Invoices screen with consultant adjustment permission.");
                if (asAdjustment && (dto.CompleteConsultantReview || !string.IsNullOrEmpty(dto.ReviewVersion))
                    && dto.ReviewVersion != BillChallanVersion(invoice))
                    throw new InvalidOperationException("This bill changed after you opened it. Reload and review the latest items before saving.");
                if (dto.CompleteConsultantReview && (dto.Items.Select(i => i.Id).Distinct().Count() != dto.Items.Count
                    || !dto.Items.Select(i => i.Id).ToHashSet().SetEquals(invoice.Items.Select(i => i.Id))))
                    throw new InvalidOperationException("Review every current bill item before completing consultant review.");
                // Pre-load existing overlays for these items so we upsert
                // in one shot (no per-row roundtrip).
                Dictionary<int, InvoiceItemAdjustment> existingOverlays =
                    asAdjustment
                        ? await _context.InvoiceItemAdjustments
                            .Where(a => a.InvoiceId == invoice.Id)
                            .ToDictionaryAsync(a => a.InvoiceItemId)
                        : new Dictionary<int, InvoiceItemAdjustment>();

                foreach (var row in dto.Items)
                {
                    var existing = invoice.Items.First(ii => ii.Id == row.Id);

                    if (asAdjustment)
                    {
                        // ── Dual-book adjustment path (2026-07-15) ──
                        // The bill / delivery line (InvoiceItem) is LEFT
                        // UNTOUCHED so the printed bill keeps the operator's
                        // DECLARED item type (often a non-HS "product family"
                        // like "Hardware Items") plus the real qty / price.
                        //
                        // Everything the tax consultant changes in Invoice
                        // mode lands on the InvoiceItemAdjustment overlay:
                        //   • the FBR reclassification — Item Type → HS Code /
                        //     Sale Type / UOM / FbrUOMId
                        //   • the qty / unit-price decomposition
                        // Validate / Submit (FbrService.ApplyAdjustmentOverlay)
                        // and the Tax-Invoice print read the overlay
                        // (Adjusted* ?? base). The bill print never does.
                        ItemType? picked = null;
                        if (row.ItemTypeId.HasValue)
                            typeMap.TryGetValue(row.ItemTypeId.Value, out picked);

                        // Item-type divergence is measured against the BASE
                        // line (existing.ItemTypeId), which we never mutate
                        // here. A null/unknown picked type means "no override"
                        // — the FBR view falls back to the bill's own type.
                        bool itemTypeDiverges = picked != null && picked.Id != existing.ItemTypeId;

                        // Numerical decomposition. Always compute the effective
                        // (filed) line total — the consultant's adjusted
                        // qty×price when set, else the bill's — and snapshot it
                        // onto the overlay below EVEN when it equals the bill.
                        // That snapshot is what keeps the "adjustment out of
                        // date" check robust across REPEATED bill edits: any
                        // later change to this line's bill value diverges from
                        // the snapshot, even after the consultant accepted the
                        // bill's numbers on a prior round (which would otherwise
                        // leave AdjustedLineTotal null and defeat detection).
                        decimal? newQty = row.Quantity.HasValue && row.Quantity.Value > 0 ? row.Quantity.Value : (decimal?)null;
                        decimal? newPrice = row.UnitPrice.HasValue && row.UnitPrice.Value >= 0 ? row.UnitPrice.Value : (decimal?)null;
                        var qtyEff = newQty ?? existing.Quantity;
                        var priceEff = newPrice ?? existing.UnitPrice;
                        var snapshotLineTotal = Math.Round(qtyEff * priceEff, 2, MidpointRounding.AwayFromZero);

                        bool qtyDiverges = newQty.HasValue && newQty.Value != existing.Quantity;
                        bool priceDiverges = newPrice.HasValue && newPrice.Value != existing.UnitPrice;
                        bool lineTotalDiverges = snapshotLineTotal != existing.LineTotal;
                        bool anyNumDivergence = qtyDiverges || priceDiverges || lineTotalDiverges;
                        bool anyDivergence = itemTypeDiverges || anyNumDivergence;

                        existingOverlays.TryGetValue(existing.Id, out var overlay);
                        if (!anyDivergence)
                        {
                            // Invoice view is identical to the bill on every
                            // field (operator reverted qty/price AND the item
                            // type matches the bill's own) — drop any overlay.
                            if (overlay != null)
                            {
                                _context.InvoiceItemAdjustments.Remove(overlay);
                                existingOverlays.Remove(existing.Id);
                            }
                            continue;
                        }

                        if (overlay == null)
                        {
                            overlay = new InvoiceItemAdjustment
                            {
                                InvoiceItemId = existing.Id,
                                InvoiceId = invoice.Id,
                                Reason = "tax-claim-optimization",
                                CreatedAt = DateTime.UtcNow,
                            };
                            _context.InvoiceItemAdjustments.Add(overlay);
                            // Keep the in-memory map in sync so the
                            // total-preservation guard below sees this
                            // newly-created overlay's AdjustedLineTotal.
                            existingOverlays[existing.Id] = overlay;
                        }
                        else
                        {
                            overlay.UpdatedAt = DateTime.UtcNow;
                        }

                        // Qty / unit price → overlay only when they diverge
                        // (keeps a partial edit minimal). Line total is ALWAYS
                        // snapshotted (see above) so drift detection survives
                        // repeated bill edits.
                        overlay.AdjustedQuantity = qtyDiverges ? newQty : null;
                        overlay.AdjustedUnitPrice = priceDiverges ? newPrice : null;
                        overlay.AdjustedLineTotal = snapshotLineTotal;

                        // FBR reclassification → overlay, but ONLY when the
                        // consultant picked a type different from the bill's.
                        // When it matches, null the columns so the FBR view
                        // falls back to the bill row (and any stale override
                        // from a previous save is cleared).
                        if (itemTypeDiverges)
                        {
                            overlay.AdjustedItemTypeId = picked!.Id;
                            overlay.AdjustedItemTypeName = picked.Name;
                            overlay.AdjustedHSCode = picked.HSCode;
                            overlay.AdjustedSaleType = picked.SaleType;
                            overlay.AdjustedUOM = picked.UOM;
                            overlay.AdjustedFbrUOMId = picked.FbrUOMId;
                        }
                        else
                        {
                            overlay.AdjustedItemTypeId = null;
                            overlay.AdjustedItemTypeName = null;
                            overlay.AdjustedHSCode = null;
                            overlay.AdjustedSaleType = null;
                            overlay.AdjustedUOM = null;
                            overlay.AdjustedFbrUOMId = null;
                        }
                        overlay.AdjustedDescription = null;
                        continue;
                    }

                    // ── Bill path (legacy) ──
                    if (row.ItemTypeId.HasValue && typeMap.TryGetValue(row.ItemTypeId.Value, out var t2))
                    {
                        existing.ItemTypeId = t2.Id;
                        existing.ItemTypeName = t2.Name;
                        existing.UOM = t2.UOM ?? "";
                        existing.FbrUOMId = t2.FbrUOMId;
                        existing.HSCode = t2.HSCode;
                        existing.SaleType = t2.SaleType;
                    }
                    else if (!row.ItemTypeId.HasValue)
                    {
                        // When the operator clears the Item Type, also blank
                        // the FBR-classification fields the catalog had been
                        // driving (HSCode, UOM, FbrUOMId, SaleType,
                        // ItemTypeName). Otherwise the row keeps stale data
                        // that came from the now-removed catalog row, and
                        // the bill silently stays "FBR-ready" with values
                        // the operator no longer endorses — they'd ship the
                        // wrong HSCode / SaleType to FBR on the next submit.
                        // Mirrors what EditBillForm.updateItemType already
                        // does on the frontend.
                        existing.ItemTypeId = null;
                        existing.ItemTypeName = "";
                        existing.UOM = "";
                        existing.FbrUOMId = null;
                        existing.HSCode = null;
                        existing.SaleType = null;
                    }

                    // Quantity / UnitPrice edits only on the .qty perm path.
                    // We recompute LineTotal from whichever fields the row
                    // touches, so the bill's totals stay self-consistent.
                    // Both fields are independently optional — the operator
                    // might change just qty, just price, or both per row.
                    if (allowQuantityEdit)
                    {
                        if (row.Quantity.HasValue && row.Quantity.Value > 0)
                            existing.Quantity = row.Quantity.Value;
                        if (row.UnitPrice.HasValue && row.UnitPrice.Value >= 0)
                            existing.UnitPrice = row.UnitPrice.Value;
                        if (row.Quantity.HasValue || row.UnitPrice.HasValue)
                            existing.LineTotal = Math.Round(existing.Quantity * existing.UnitPrice, 2, MidpointRounding.AwayFromZero);
                    }
                }

                // Total-preservation guard.
                //   Bill mode: subtotal driven by InvoiceItem.LineTotal.
                //   Adjustment mode: subtotal driven by overlay.AdjustedLineTotal
                //                    (when present) falling back to InvoiceItem.LineTotal.
                //                    Invoice header totals are NOT mutated in
                //                    adjustment mode — the bill total stays
                //                    locked to the underlying InvoiceItem sum.
                if (allowQuantityEdit && dto.Items.Any(r => r.Quantity.HasValue || r.UnitPrice.HasValue))
                {
                    var originalSubtotal = invoice.Subtotal;
                    decimal newSubtotal;
                    if (asAdjustment)
                    {
                        newSubtotal = invoice.Items.Sum(ii =>
                            existingOverlays.TryGetValue(ii.Id, out var ov) && ov.AdjustedLineTotal.HasValue
                                ? ov.AdjustedLineTotal.Value
                                : ii.LineTotal);
                    }
                    else
                    {
                        newSubtotal = invoice.Items.Sum(ii => ii.LineTotal);
                    }
                    var tolerance = _totalTolerancePkr;
                    var diff = Math.Abs(newSubtotal - originalSubtotal);
                    if (diff > tolerance)
                    {
                        throw new InvalidOperationException(
                            $"New bill subtotal Rs. {newSubtotal:N2} differs from the original Rs. {originalSubtotal:N2} " +
                            $"by Rs. {diff:N2} — exceeds the Rs. {tolerance:N2} rounding tolerance. " +
                            $"Adjust qty / unit price so the totals match (within Rs. {tolerance:N0}), " +
                            $"or use the full-edit path if you genuinely need to change the bill amount.");
                    }

                    if (!asAdjustment)
                    {
                        invoice.Subtotal = newSubtotal;
                        invoice.GSTAmount = Math.Round(newSubtotal * (invoice.GSTRate / 100m), 2, MidpointRounding.AwayFromZero);
                        // Re-derive further tax from the new subtotal. Leaving
                        // the old two-term sum here would have DROPPED it from
                        // the grand total on every narrow edit.
                        invoice.FurtherTaxAmount = FurtherTaxCalculator.Resolve(invoice.FurtherTaxRate, newSubtotal);
                        invoice.GrandTotal = FurtherTaxCalculator.GrandTotal(
                            newSubtotal, invoice.GSTAmount, invoice.FurtherTaxAmount);
                        invoice.WithholdingTaxAmount = WithholdingTaxCalculator.Resolve(
                            invoice.WithholdingTaxRate, invoice.GrandTotal, invoice.WithholdingTaxAmount);
                    }
                }

                if (!asAdjustment) TaxFilingProjection.RecordCommercialChange(invoice, commercialSnapshot, previouslyAdjusted);
                if (dto.CompleteConsultantReview)
                {
                    var reviewItems = invoice.Items.Select(ii =>
                    {
                        existingOverlays.TryGetValue(ii.Id, out var ov);
                        return new InvoiceItem
                        {
                            HSCode = ov?.AdjustedHSCode ?? ii.HSCode,
                            SaleType = ov?.AdjustedSaleType ?? ii.SaleType,
                            UOM = ov?.AdjustedUOM ?? ii.UOM,
                            FbrUOMId = ov?.AdjustedFbrUOMId ?? ii.FbrUOMId,
                            UnitPrice = ov?.AdjustedUnitPrice ?? ii.UnitPrice,
                            LineTotal = ov?.AdjustedLineTotal ?? ii.LineTotal
                        };
                    }).ToList();
                    var missing = ComputeFbrMissing(new Invoice { Company = invoice.Company, Client = invoice.Client, Items = reviewItems });
                    if (missing.Count > 0)
                        throw new InvalidOperationException("Complete the FBR details before finishing review: " + string.Join("; ", missing));
                    if (Math.Abs(reviewItems.Sum(i => i.LineTotal) - invoice.Subtotal) > _totalTolerancePkr)
                        throw new InvalidOperationException("Reconcile the adjusted total to the commercial bill before completing review.");
                    invoice.FbrReviewRequiredAt = null;
                    invoice.FbrReviewedAt = DateTime.UtcNow;
                }

                if (dto.GroupTaxInvoiceByItemType.HasValue)
                    invoice.GroupTaxInvoiceByItemType = dto.GroupTaxInvoiceByItemType.Value;

                // Any edit invalidates a previous validation. Don't touch
                // FbrStatus when the bill was already submitted (PreValidate
                // refuses re-edit anyway thanks to IsInvoiceEditable above).
                if (invoice.FbrStatus != "Submitted")
                {
                    invoice.FbrStatus = null;
                    invoice.FbrErrorMessage = null;
                }

                await _context.SaveChangesAsync();
                // 2026-05-12: stock-out on save. Idempotent — re-syncs
                // the StockMovement rows for this invoice's current item
                // state. Adjustment-mode saves don't change
                // InvoiceItem.Quantity, but we still run the sync so any
                // bill that didn't have movements yet (e.g. created
                // before this code shipped) gets them now. No-op when
                // inventory tracking is off for the company.
                await _stock.SyncInvoiceStockMovementsAsync(invoice);
                // Post to the ledger from the same places stock reflows: those are
                // exactly the points where the bill changed. A no-op while the
                // company's ledger is not live, and replace-on-edit otherwise.
                await _posting.PostInvoiceAsync(invoice);
                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                // Stock guard (2026-09-11): the consultant's classification is
                // what actually takes HS stock out, so this is where an
                // oversell is caught. Hard-block → exception → rollback →
                // 400 at the controller. Soft → warnings on the response;
                // the client has already asked the operator to confirm.
                var stockWarnings = await EnforceStockGuardAfterSyncAsync(invoice);
                await _purchases.SyncInvoiceSourcesAsync(invoice.Id);
                await LocalPurchaseAllocations.AssertSourcesCoverPurchasesAsync(_context, invoice.CompanyId, invoice.Id);
                await transaction.CommitAsync();
                await transaction.DisposeAsync();
                if (dto.CompleteConsultantReview)
                    await _auditLog.LogAsync(new AuditLog
                    {
                        CompanyId = invoice.CompanyId,
                        UserName = actorUserName,
                        ExceptionType = "BILL_FBR_REVIEW_COMPLETED",
                        Level = "Information",
                        Message = $"Bill #{invoice.InvoiceNumber}: all current items reviewed.",
                        Timestamp = DateTime.UtcNow,
                        OccurrenceCount = 1
                    });

                // ── Audit log (after commit so we don't log a rolled-back op) ──
                // Per-row before/after snapshot for the narrow-edit path.
                // Stored as JSON in RequestBody; the AuditLogs page can
                // pretty-print it. Audit failures must never break the
                // save itself — wrap in try/swallow.
                try
                {
                    var changedRows = new List<object>();
                    foreach (var current in invoice.Items)
                    {
                        if (!beforeSnapshot.TryGetValue(current.Id, out var before)) continue;
                        var changed =
                            before.ItemTypeId != current.ItemTypeId
                         || before.ItemTypeName != current.ItemTypeName
                         || before.Quantity != current.Quantity
                         || before.UnitPrice != current.UnitPrice
                         || before.LineTotal != current.LineTotal;
                        if (!changed) continue;
                        changedRows.Add(new
                        {
                            invoiceItemId = current.Id,
                            previousItemTypeId = before.ItemTypeId,
                            previousItemType = before.ItemTypeName,
                            newItemTypeId = current.ItemTypeId,
                            newItemType = current.ItemTypeName,
                            previousQuantity = before.Quantity,
                            newQuantity = current.Quantity,
                            previousUnitPrice = before.UnitPrice,
                            newUnitPrice = current.UnitPrice,
                            previousLineTotal = before.LineTotal,
                            newLineTotal = current.LineTotal,
                        });
                    }
                    if (changedRows.Count > 0)
                    {
                        var payload = System.Text.Json.JsonSerializer.Serialize(new
                        {
                            invoiceId = invoice.Id,
                            invoiceNumber = invoice.InvoiceNumber,
                            companyId = invoice.CompanyId,
                            mode = allowQuantityEdit ? "itemtype+qty+price" : "itemtype-only",
                            previousSubtotal = beforeSubtotal,
                            newSubtotal = invoice.Subtotal,
                            previousGrandTotal = beforeGrandTotal,
                            newGrandTotal = invoice.GrandTotal,
                            differenceAmount = Math.Abs(invoice.Subtotal - beforeSubtotal),
                            rows = changedRows,
                        });

                        await _auditLog.LogAsync(new AuditLog
                        {
                            Level = "Info",
                            UserName = actorUserName,
                            HttpMethod = "PATCH",
                            RequestPath = $"/invoices/{invoice.Id}/{(allowQuantityEdit ? "itemtypes-and-qty" : "itemtypes")}",
                            StatusCode = 200,
                            ExceptionType = "Invoice.NarrowEdit",
                            Message = $"Bill #{invoice.InvoiceNumber}: {changedRows.Count} line(s) edited "
                                          + $"({(allowQuantityEdit ? "itemtype+qty+price" : "itemtype-only")}). "
                                          + $"Subtotal {beforeSubtotal:N2} → {invoice.Subtotal:N2} "
                                          + $"(diff Rs. {Math.Abs(invoice.Subtotal - beforeSubtotal):N2}).",
                            RequestBody = payload.Length > 4000 ? payload[..4000] : payload,
                        });
                    }
                }
                catch { /* audit must never break the save */ }

                var reloaded = await _invoiceRepo.GetByIdAsync(id);
                if (reloaded == null) return null;
                var dtoOut = ToDto(reloaded);
                if (stockWarnings.Count > 0) dtoOut.StockWarnings = stockWarnings;
                return dtoOut;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InvoiceService: transaction rolled back");
                await transaction.RollbackAsync();
                throw;
            }
        }

        /// <summary>
        /// When a bill's items are edited, propagate description/quantity/UOM changes back
        /// to the source delivery items so the challan stays in sync with the bill.
        /// Price/HS code/sale type are bill-specific and are not synced back.
        /// </summary>
        private async Task SyncDeliveryItemsFromInvoiceEditAsync(Invoice invoice)
        {
            var deliveryItemIds = invoice.Items
                .Where(ii => ii.DeliveryItemId.HasValue)
                .Select(ii => ii.DeliveryItemId!.Value)
                .ToList();
            if (deliveryItemIds.Count == 0) return;

            var deliveryItems = await _context.DeliveryItems
                .Where(di => deliveryItemIds.Contains(di.Id))
                .ToListAsync();

            foreach (var di in deliveryItems)
            {
                var invItem = invoice.Items.First(ii => ii.DeliveryItemId == di.Id);
                di.Description = invItem.Description;
                di.Quantity = invItem.Quantity;
                di.Unit = invItem.UOM;
            }
        }

        /// <summary>
        /// Puts a bill's delivery challans back into the billable pool and
        /// returns their numbers.
        ///
        /// The transition is not simply "Pending": an imported challan goes back
        /// to "Imported" and one with no PO to "No PO", which is the same table
        /// DeleteAsync and CancelAsync have always used. The InvoiceId must be
        /// cleared too — the bill form's picker filters on BOTH the status and
        /// a null InvoiceId, so a challan with either one still set never
        /// reappears.
        ///
        /// Caller owns the transaction and the SaveChanges.
        /// </summary>
        private List<int> ReleaseChallans(Invoice invoice)
        {
            var released = new List<int>();
            foreach (var dc in invoice.DeliveryChallans)
            {
                var hasPo = !string.IsNullOrWhiteSpace(dc.PoNumber);
                dc.Status = hasPo ? (dc.IsImported ? "Imported" : "Pending") : "No PO";
                dc.InvoiceId = null;
                _context.DeliveryChallans.Update(dc);
                released.Add(dc.ChallanNumber);
            }
            return released;
        }

        /// <summary>
        /// True when a LIVE credit note against this bill has already put the
        /// goods back — i.e. it was raised with "affects stock" ticked, so its
        /// inward movements already cancel the bill's outward ones.
        ///
        /// This is what stops the stock being returned twice: withdrawing the
        /// filing after such a note must NOT also purge the bill's movements,
        /// or the note's inward half would be left unmatched and on-hand would
        /// climb by the quantity sold.
        /// </summary>
        private async Task<bool> StockAlreadyReturnedByNoteAsync(int invoiceId)
            => await _context.Invoices.AnyAsync(cn =>
                   cn.OriginalInvoiceId == invoiceId
                && cn.DocumentType == 10
                && !cn.IsCancelled
                && cn.NoteAffectsStock == true);

        /// <summary>
        /// Records that the operator cancelled this invoice on the FBR portal.
        ///
        /// FBR allows a submitted invoice to be withdrawn there within 72 hours
        /// of filing. That action happens on THEIR portal; this records it, and
        /// then does the three things the withdrawal implies here:
        ///
        ///   * the bill stops counting as a sale (the Sales Report drops it)
        ///   * its delivery challans go back into the billable pool, so the
        ///     goods can be re-billed on a fresh number
        ///   * the stock it consumed comes back — unless a credit note with
        ///     "affects stock" has already returned it
        ///
        /// It is NOT a void. The row keeps its number, its IRN and its history
        /// and stays visible, carrying a marker that says the filing was
        /// withdrawn. Voiding a filed bill is refused precisely because it would
        /// desync us from what FBR recorded; this is the honest alternative.
        ///
        /// No credit note is created. That is the point: inside the 72-hour
        /// window the filing is withdrawn outright and the customer never
        /// receives a note.
        /// </summary>
        public async Task<InvoiceDto?> MarkFbrCancelledAsync(
            int id, string? reason, string? actorUserName = null)
        {
            var invoice = await _context.Invoices
                .Include(i => i.DeliveryChallans)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            if (invoice.DocumentType == 9 || invoice.DocumentType == 10)
                throw new InvalidOperationException(
                    "A Credit/Debit Note cannot be marked cancelled at FBR here. "
                  + "Withdraw the note itself, or the invoice it adjusts.");

            if (invoice.FbrStatus != "Submitted" || string.IsNullOrWhiteSpace(invoice.FbrIRN))
                throw new InvalidOperationException(
                    "This bill was never filed with FBR, so there is nothing to cancel there. "
                  + "Void it instead.");

            if (invoice.IsCancelled)
                throw new InvalidOperationException("This bill is already cancelled.");

            if (invoice.FbrCancelledAt != null)
                throw new InvalidOperationException(
                    $"This bill was already marked cancelled at FBR on {invoice.FbrCancelledAt:d MMM yyyy}.");

            var released = new List<int>();
            var stockReturned = false;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var releasedIds = invoice.DeliveryChallans.Select(c => c.Id).ToList();
                released.AddRange(ReleaseChallans(invoice));

                // Give the goods back, unless a credit note already did.
                if (!await StockAlreadyReturnedByNoteAsync(invoice.Id))
                {
                    var movements = await _context.StockMovements
                        .Where(m => m.CompanyId == invoice.CompanyId
                                 && m.SourceType == StockMovementSourceType.Invoice
                                 && m.SourceId == invoice.Id)
                        .ToListAsync();
                    if (movements.Count > 0)
                    {
                        _context.StockMovements.RemoveRange(movements);
                        stockReturned = true;
                    }
                }

                invoice.FbrCancelledAt = DateTime.UtcNow;
                invoice.FbrCancelledReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
                invoice.FbrCancelledBy = actorUserName;

                await _context.SaveChangesAsync();
                // Rows of a partly billed challan that are now all unbilled become one row again.
                await MergeUnbilledSplitsAsync(releasedIds);
                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }

            await _auditLog.LogAsync(new AuditLog
            {
                Level = "Info",
                UserName = actorUserName,
                HttpMethod = "POST",
                RequestPath = $"/invoices/{invoice.Id}/fbr-cancelled",
                StatusCode = 200,
                ExceptionType = "Invoice.FbrCancelled",
                Message = $"Bill #{invoice.InvoiceNumber} (IRN {invoice.FbrIRN}) marked cancelled at the FBR portal"
                              + (released.Count > 0 ? $"; challans {string.Join(", ", released)} released for re-billing" : "")
                              + (stockReturned ? "; stock returned" : "; stock already returned by a credit note")
                              + (string.IsNullOrWhiteSpace(reason) ? "" : $"; reason: {reason.Trim()}"),
            });

            return await GetByIdAsync(invoice.Id);
        }

        public async Task<InvoiceDto?> SetFbrExcludedAsync(int id, bool excluded)
        {
            // Tracked fetch via DbContext so EF picks up the flag change —
            // the repository's GetByIdAsync uses AsNoTracking for performance
            // which would silently drop the update.
            var invoice = await _context.Invoices
                .Include(i => i.Items)
                .Include(i => i.Company)
                .Include(i => i.Client)
                .Include(i => i.DeliveryChallans)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            // 2026-07-02: the flag now carries STOCK semantics (an excluded
            // bill holds no inventory movements), so flipping it on a bill
            // that already reached FBR would desync stock from a real filed
            // supply. Submitted bills are skipped by bulk actions anyway.
            if (invoice.FbrStatus == "Submitted" && invoice.IsFbrExcluded != excluded)
                throw new InvalidOperationException(
                    "Cannot change FBR exclusion on a bill that has been submitted to FBR.");
            if (invoice.IsFbrExcluded != excluded)
            {
                await AssertNoLiveNoteAsync(invoice.Id, "change its FBR exclusion");
                if (invoice.OriginalInvoiceId is int originalId
                    && await _context.Invoices.AnyAsync(o => o.Id == originalId && o.IsFbrExcluded))
                    throw new InvalidOperationException("A note on a bill excluded from FBR stays excluded.");
            }

            var wasExcluded = invoice.IsFbrExcluded;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                invoice.IsFbrExcluded = excluded;
                await _context.SaveChangesAsync();

                // Excluded → purge the bill's stock movements (goods return
                // to on-hand). Re-included → re-insert OUT movements for
                // every classified (HS-coded) item line with quantity. The
                // sync reads IsFbrExcluded off the entity, so one call
                // handles both directions idempotently.
                await _stock.SyncInvoiceStockMovementsAsync(invoice);
                // Post to the ledger from the same places stock reflows: those are
                // exactly the points where the bill changed. A no-op while the
                // company's ledger is not live, and replace-on-edit otherwise.
                await _posting.PostInvoiceAsync(invoice);
                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InvoiceService: FBR-exclusion toggle rolled back");
                await transaction.RollbackAsync();
                throw;
            }

            // Audit — the toggle now moves inventory, which is a financial
            // state change. Never let audit failure surface.
            if (wasExcluded != excluded)
            {
                try
                {
                    await _auditLog.LogAsync(new AuditLog
                    {
                        Level = "Info",
                        HttpMethod = "PUT",
                        RequestPath = $"/invoices/{invoice.Id}/fbr-excluded",
                        StatusCode = 200,
                        ExceptionType = "Invoice.FbrExcluded",
                        Message = excluded
                            ? $"Bill #{invoice.InvoiceNumber} EXCLUDED from FBR — its stock movements were reversed (on-hand restored)."
                            : $"Bill #{invoice.InvoiceNumber} re-INCLUDED in FBR — stock re-deducted for classified item lines.",
                    });
                }
                catch { /* audit must never break the operation */ }
            }

            return ToDto(invoice);
        }

        // ── Customer document handover (2026-08) ─────────────────────────
        // Isolated, additive write path — touches ONLY the three Handover
        // columns. No stock, no FBR, no totals, no numbering (safety boundary,
        // FEATURE_CUSTOMER_DOC_HANDOVER.md §9). Controller asserts tenant access
        // before every call; bulk additionally filters by the caller's
        // accessible-company set.

        public async Task<InvoiceDto?> MarkHandoverAsync(int id, int userId, string? remark = null)
        {
            var invoice = await _context.Invoices.FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            EnsureHandoverEligible(invoice);   // throws for non-submitted / cancelled / demo
            if (invoice.HandoverAt != null)
                throw new InvalidOperationException("These documents are already marked delivered.");

            invoice.HandoverAt = DateTime.UtcNow;
            invoice.HandoverByUserId = userId;
            invoice.HandoverRemark = TruncateRemark(remark);
            await _context.SaveChangesAsync();

            await AuditHandoverAsync(invoice, delivered: true);
            return await GetByIdAsync(id);   // re-read so HandoverBy (operator name) is populated
        }

        public async Task<InvoiceDto?> RevertHandoverAsync(int id)
        {
            var invoice = await _context.Invoices.FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            if (invoice.HandoverAt == null)
                throw new InvalidOperationException("These documents are not marked delivered — nothing to revert.");

            invoice.HandoverAt = null;
            invoice.HandoverByUserId = null;
            invoice.HandoverRemark = null;
            await _context.SaveChangesAsync();

            await AuditHandoverAsync(invoice, delivered: false);
            return await GetByIdAsync(id);
        }

        public async Task<HandoverBulkResult> BulkMarkHandoverAsync(
            IEnumerable<int> ids, int userId, string? remark, ISet<int> accessibleCompanyIds)
        {
            var result = new HandoverBulkResult();
            var distinctIds = ids?.Distinct().ToList() ?? new List<int>();
            if (distinctIds.Count == 0) return result;

            var invoices = await _context.Invoices
                .Where(i => distinctIds.Contains(i.Id))
                .ToListAsync();
            var byId = invoices.ToDictionary(i => i.Id);
            var trimmedRemark = TruncateRemark(remark);
            var now = DateTime.UtcNow;
            bool anyChanged = false;

            foreach (var reqId in distinctIds)
            {
                void Skip(string msg, int number = 0)
                {
                    result.Skipped++;
                    result.Rows.Add(new HandoverBulkRow { Id = reqId, InvoiceNumber = number, Success = false, Message = msg });
                }

                if (!byId.TryGetValue(reqId, out var inv)) { Skip("Not found."); continue; }
                // Cross-tenant guard — never touch a bill outside the caller's set.
                if (!accessibleCompanyIds.Contains(inv.CompanyId)) { Skip("No access.", inv.InvoiceNumber); continue; }
                if (inv.IsCancelled || inv.IsDemo || inv.FbrStatus != "Submitted") { Skip("Not an FBR-submitted bill.", inv.InvoiceNumber); continue; }
                if (inv.HandoverAt != null) { Skip("Already delivered.", inv.InvoiceNumber); continue; }

                inv.HandoverAt = now;
                inv.HandoverByUserId = userId;
                inv.HandoverRemark = trimmedRemark;
                anyChanged = true;
                result.Delivered++;
                result.Rows.Add(new HandoverBulkRow { Id = reqId, InvoiceNumber = inv.InvoiceNumber, Success = true });
            }

            if (anyChanged)
            {
                await _context.SaveChangesAsync();
                try
                {
                    await _auditLog.LogAsync(new AuditLog
                    {
                        Level = "Info",
                        HttpMethod = "POST",
                        RequestPath = "/invoices/handover/bulk",
                        StatusCode = 200,
                        ExceptionType = "Invoice.Handover",
                        Message = $"Bulk customer-document handover: {result.Delivered} invoice(s) marked delivered by user {userId}.",
                    });
                }
                catch { /* audit must never break the operation */ }
            }
            return result;
        }

        // Shared future-date rejection message for the create/edit save paths.
        // Points the operator at the sanctioned way to defer a bill (Tax Sheet
        // "Transfer to next month") rather than a manual future date.
        private static string FutureDateMessage(DateTime date) =>
            $"Bill date {date:dd-MMM-yyyy} is in the future. A bill can't be dated ahead of today in Pakistan. " +
            "To move it to next month, use the Tax Sheet's \"Transfer to next month\" instead of setting a future date.";

        // Handover eligibility (single mark). Bulk does its own inline skip —
        // it summarises per id and must not throw.
        private static void EnsureHandoverEligible(Invoice inv)
        {
            if (inv.IsDemo)
                throw new InvalidOperationException("Demo bills have no customer document handover.");
            if (inv.IsCancelled)
                throw new InvalidOperationException("A cancelled bill has no customer document handover.");
            if (inv.FbrStatus != "Submitted")
                throw new InvalidOperationException("Documents can only be marked delivered once the invoice is submitted to FBR.");
        }

        private static string? TruncateRemark(string? s)
            => string.IsNullOrWhiteSpace(s) ? null : (s.Trim().Length <= 300 ? s.Trim() : s.Trim()[..300]);

        private async Task AuditHandoverAsync(Invoice inv, bool delivered)
        {
            try
            {
                await _auditLog.LogAsync(new AuditLog
                {
                    Level = "Info",
                    HttpMethod = "POST",
                    RequestPath = $"/invoices/{inv.Id}/handover{(delivered ? "" : "/revert")}",
                    StatusCode = 200,
                    ExceptionType = "Invoice.Handover",
                    Message = delivered
                        ? $"Bill #{inv.InvoiceNumber}: customer documents marked DELIVERED."
                        : $"Bill #{inv.InvoiceNumber}: customer document handover REVERTED to pending.",
                });
            }
            catch { /* audit must never break the operation */ }
        }

        /// <summary>Set/clear the invoice's AR payment due date — drives the
        /// Overdue/Coming-due status the receipt flow surfaces. Pure metadata:
        /// touches no totals, no stock, no FBR state.</summary>
        public async Task<InvoiceDto?> SetDueDateAsync(int id, DateTime? dueDate)
        {
            // Tracked fetch (repo uses AsNoTracking) with the includes ToDto needs.
            var invoice = await _context.Invoices
                .Include(i => i.Items).ThenInclude(it => it.ItemType)
                .Include(i => i.Items).ThenInclude(it => it.Adjustment)
                .Include(i => i.Company)
                .Include(i => i.Client)
                .Include(i => i.DeliveryChallans)
                .Include(i => i.OriginalInvoice)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            invoice.DueDate = dueDate?.Date;
            await _context.SaveChangesAsync();
            return ToDto(invoice);
        }

        public async Task<bool> DeleteAsync(int id, string? actorUserName = null)
        {
            var invoice = await _invoiceRepo.GetByIdAsync(id);
            if (invoice == null) return false;

            var ownLineIds = await _context.InvoiceItems.Where(i => i.InvoiceId == id && !i.DeliveryItemId.HasValue).Select(i => i.Id).ToListAsync();
            var (_, fixedByLine) = await _purchases.FixedAsync(invoice.CompanyId, Array.Empty<int>(), ownLineIds);
            if (fixedByLine.Values.Any(q => q > 0))
                throw new InvalidOperationException("This bill has supplier purchases. Void the bill to preserve the supplier ledger.");

            // A refused delete leaves no trace: the controller catches the
            // InvalidOperationException and returns 400, and GlobalException-
            // Middleware audits only 5xx. The operator then reports "I cannot
            // delete this bill" and the log has nothing to say. Record the
            // refusal so the next complaint is answerable from the audit trail
            // rather than a database dig.
            async Task RefuseAsync(string reason)
            {
                try
                {
                    await _auditLog.LogAsync(new AuditLog
                    {
                        Level = "Info",
                        UserName = actorUserName,
                        HttpMethod = "DELETE",
                        RequestPath = $"/invoices/{invoice.Id}",
                        StatusCode = 400,
                        CompanyId = invoice.CompanyId,
                        ExceptionType = "Invoice.DeleteRefused",
                        Message = $"Delete of bill #{invoice.InvoiceNumber} refused: {reason}",
                    });
                }
                catch { /* audit must never break the operation */ }
            }

            // Cannot delete FBR-submitted invoices
            if (invoice.FbrStatus == "Submitted")
            {
                const string filedReason = "Cannot delete a bill that has been submitted to FBR.";
                await RefuseAsync(filedReason);
                throw new InvalidOperationException(filedReason);
            }

            if (await _context.Invoices.AnyAsync(n => n.OriginalInvoiceId == invoice.Id && !n.IsCancelled))
            {
                const string noteReason = "This bill has a live credit or debit note. Void the note before you delete the bill.";
                await RefuseAsync(noteReason);
                throw new InvalidOperationException(noteReason);
            }

            // Only the LAST bill (highest invoice number) can be deleted so
            // numbering stays gap-free. Earlier bills must be edited in place.
            // Demo bills (FBR Sandbox) live in their own 900000+ range and
            // are excluded so the latest-real-bill rule isn't blocked by
            // demo numbers. Demo deletes are gated by FbrSandboxService.
            // 2026-07-02: Credit Notes and Debit Notes each run their own
            // sequence, so the "latest" comparison is scoped to the
            // document's own TYPE — Credit Note #3 is deletable even while
            // sale bills sit at #3800+ or debit notes at #7.
            var isNoteDoc = invoice.DocumentType == 9 || invoice.DocumentType == 10;
            var maxNumber = invoice.IsDemo
                ? await _context.Invoices
                    .Where(i => i.CompanyId == invoice.CompanyId && i.IsDemo)
                    .MaxAsync(i => (int?)i.InvoiceNumber) ?? 0
                : isNoteDoc
                    ? await _context.Invoices
                        .Where(i => i.CompanyId == invoice.CompanyId && !i.IsDemo
                                 && i.DocumentType == invoice.DocumentType)
                        .MaxAsync(i => (int?)i.InvoiceNumber) ?? 0
                    : await _context.Invoices
                        .Where(i => i.CompanyId == invoice.CompanyId && !i.IsDemo
                                 && i.DocumentType != 9 && i.DocumentType != 10)
                        .MaxAsync(i => (int?)i.InvoiceNumber) ?? 0;
            if (invoice.InvoiceNumber != maxNumber)
            {
                var notLatestReason =
                    $"Only the latest bill can be deleted (currently #{maxNumber}). " +
                    $"To change bill #{invoice.InvoiceNumber}, edit it instead — " +
                    "deleting earlier bills would leave gaps in the numbering.";
                await RefuseAsync(notLatestReason);
                throw new InvalidOperationException(notLatestReason);
            }

            var companyId = invoice.CompanyId;

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await _purchases.ReleaseLinesAsync(invoice.CompanyId, Array.Empty<int>(), ownLineIds);
                // Revert linked challans from "Invoiced" → their billable state.
                // - Imported challans revert to "Imported" (or "No PO" if PO was cleared)
                // - Native challans revert to "Pending" (or "No PO")
                // Note: GetByIdAsync tracks these; we use tracked updates to stay consistent
                // and avoid issues with ExecuteDelete + tracked entities in same transaction.
                var releasedIds = invoice.DeliveryChallans.Select(c => c.Id).ToList();
                foreach (var dc in invoice.DeliveryChallans)
                {
                    var hasPo = !string.IsNullOrWhiteSpace(dc.PoNumber);
                    dc.Status = hasPo ? (dc.IsImported ? "Imported" : "Pending") : "No PO";
                    dc.InvoiceId = null;
                    _context.DeliveryChallans.Update(dc);
                }

                // 2026-05-12: stock movements for this bill need to be
                // purged before the row goes — otherwise the on-hand
                // calculation keeps treating the (now-deleted) bill as
                // a live deduction. SourceId references aren't FKs so
                // EF won't cascade these; we delete explicitly.
                var staleMovements = await _context.StockMovements
                    .Where(m => m.CompanyId == invoice.CompanyId
                             && m.SourceType == StockMovementSourceType.Invoice
                             && m.SourceId == invoice.Id)
                    .ToListAsync();
                if (staleMovements.Count > 0)
                    _context.StockMovements.RemoveRange(staleMovements);

                // Same reasoning for the ledger: a journal entry references its
                // document by SourceDocId, which is not a foreign key, so
                // nothing cascades it away. Removed here, in the same
                // transaction that removes the bill.
                await _posting.RemoveForSourceAsync(
                    invoice.CompanyId, MyApp.Api.Models.Accounting.SourceDocType.Invoice, invoice.Id);

                // Remove all invoice items via tracked delete (avoids conflict with loaded graph)
                foreach (var item in invoice.Items.ToList())
                {
                    _context.InvoiceItems.Remove(item);
                }

                // Remove the invoice itself
                _context.Invoices.Remove(invoice);

                await _context.SaveChangesAsync();
                // Rows of a partly billed challan that are now all unbilled become one row again.
                await MergeUnbilledSplitsAsync(releasedIds);

                // ── If this was the LAST invoice for the company, reset the
                // counter so the operator can re-seed numbering and new bills
                // start from StartingInvoiceNumber again. Without this, the
                // Starting field stays unlocked but the next bill still uses
                // (last + 1) — confusing UX.
                var anyInvoicesLeft = await _context.Invoices.AnyAsync(i => i.CompanyId == companyId);
                if (!anyInvoicesLeft)
                {
                    var company = await _companyRepo.GetByIdAsync(companyId);
                    if (company != null && company.CurrentInvoiceNumber != 0)
                    {
                        company.CurrentInvoiceNumber = 0;
                        _context.Companies.Update(company);
                        await _context.SaveChangesAsync();
                    }
                }

                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                await transaction.CommitAsync();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InvoiceService: transaction rolled back");
                await transaction.RollbackAsync();
                throw;
            }
        }

        public async Task<InvoiceDto?> CancelAsync(int id, string? reason, string? actorUserName = null)
        {
            // Tracked load (NOT the AsNoTracking repo path) so the flag
            // changes + challan reverts are picked up by SaveChanges.
            var invoice = await _context.Invoices
                .Include(i => i.DeliveryChallans)
                .FirstOrDefaultAsync(i => i.Id == id);
            if (invoice == null) return null;

            // A bill that reached FBR cannot be voided — it must be reversed
            // with a Credit Note that references the original IRN. Voiding it
            // locally would desync us from what FBR already recorded.
            if (invoice.FbrStatus == "Submitted")
                throw new InvalidOperationException(
                    "Cannot cancel a bill that has been submitted to FBR. " +
                    "Issue a Credit Note against it instead.");

            if (invoice.IsCancelled)
                throw new InvalidOperationException("This bill is already cancelled.");
            await AssertNoLiveNoteAsync(invoice.Id, "void the bill");

            var revertedChallans = new List<int>();

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // Release the linked challans back to a billable state so each
                // DC re-appears in the pending list and can be re-billed.
                // Same transition table as DeleteAsync — imported challans
                // revert to "Imported", native ones to "Pending", and any
                // PO-less challan to "No PO".
                var revertedIds = invoice.DeliveryChallans.Select(c => c.Id).ToList();
                revertedChallans.AddRange(ReleaseChallans(invoice));

                // A voided bill must stop deducting stock — purge its movements
                // so on-hand reflects reality and the re-bill can re-deduct
                // cleanly. SourceId isn't an FK, so EF won't cascade these.
                var staleMovements = await _context.StockMovements
                    .Where(m => m.CompanyId == invoice.CompanyId
                             && m.SourceType == StockMovementSourceType.Invoice
                             && m.SourceId == invoice.Id)
                    .ToListAsync();
                if (staleMovements.Count > 0)
                    _context.StockMovements.RemoveRange(staleMovements);

                // Keep the row + its InvoiceNumber (gap-free sequence) — just
                // flag it cancelled. IsInvoiceEditable() and the FBR submit
                // guard both key off IsCancelled from here on.
                invoice.IsCancelled = true;
                invoice.CancelledAt = DateTime.UtcNow;
                invoice.CancelReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

                await _context.SaveChangesAsync();
                // Rows of a partly billed challan that are now all unbilled become one row again.
                await MergeUnbilledSplitsAsync(revertedIds);
                // A voided bill is not a sale. Re-posting it removes its entry,
                // which is what the engine does with a cancelled document — no
                // reversing entry, because the bill itself carries the void and
                // a reversal would double the paper trail.
                await _posting.PostInvoiceAsync(invoice);
                await SalesDocumentRules.RefreshOrdersAsync(_context, invoice.CompanyId);
                await _purchases.SyncBillAsync(invoice.Id);
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "InvoiceService: cancel transaction rolled back");
                await transaction.RollbackAsync();
                throw;
            }

            // Audit the void — a financial state change. Mirrors the
            // narrow-edit audit shape; never let an audit failure surface.
            try
            {
                await _auditLog.LogAsync(new AuditLog
                {
                    Level = "Info",
                    UserName = actorUserName,
                    HttpMethod = "POST",
                    RequestPath = $"/invoices/{invoice.Id}/cancel",
                    StatusCode = 200,
                    ExceptionType = "Invoice.Cancelled",
                    Message = $"Bill #{invoice.InvoiceNumber} cancelled. "
                                  + (revertedChallans.Count > 0
                                        ? $"Reverted challan(s) #{string.Join(", #", revertedChallans)} to billable. "
                                        : "")
                                  + (string.IsNullOrWhiteSpace(reason) ? "" : $"Reason: {reason.Trim()}"),
                });
            }
            catch { /* audit must never break the operation */ }

            var reloaded = await _invoiceRepo.GetByIdAsync(id);
            return reloaded == null ? null : ToDto(reloaded);
        }

        // Quick full reversal (the "Reverse" button). Delegates to the general
        // note builder with no line selection = every line, full quantity.
        // A reversal is a CREDIT NOTE (docType 10) — the industry- and
        // law-standard return/reduction document (Rule 21(2) STR 2006; SAP
        // credit memo, Odoo credit note, Tally sales return). FBR currently
        // gates credit-note POSTING per taxpayer (0071 / Commissioner
        // approval), so the note may sit unsubmitted until enablement — the
        // document itself is correct either way.
        public Task<InvoiceDto?> CreateReversalNoteAsync(
            int originalInvoiceId, string? reason, string? remarks,
            int? documentTypeOverride = null, string? actorUserName = null)
            => CreateNoteAsync(new CreateNoteDto
            {
                OriginalInvoiceId = originalInvoiceId,
                DocumentType = documentTypeOverride == 9 ? 9 : 10,
                Reason = string.IsNullOrWhiteSpace(reason) ? "Return of goods" : reason,
                Remarks = remarks,
                Lines = new(),   // empty = full reversal
            }, actorUserName);

        public async Task<InvoiceDto?> CreateNoteAsync(CreateNoteDto dto, string? actorUserName = null)
        {
            // Snapshot the original (read-only) with its items. AsNoTracking so
            // the retry loop below can safely detach on a numbering collision
            // without disturbing the source rows.
            var original = await _context.Invoices
                .AsNoTracking()
                .Include(i => i.Items)
                .FirstOrDefaultAsync(i => i.Id == dto.OriginalInvoiceId);
            if (original == null) return null;

            // A note may only reference a real, FBR-accepted SALE invoice.
            if (original.DocumentType == 9 || original.DocumentType == 10)
                throw new InvalidOperationException("A Credit/Debit Note cannot itself be reversed. Reference the original invoice instead.");
            if (original.IsCancelled)
                throw new InvalidOperationException("This bill is cancelled — there is nothing to reverse at FBR.");
            if (original.IsDemo)
                throw new InvalidOperationException("Sandbox (demo) bills cannot be reversed — they exist only for FBR scenario testing.");
            if (!original.TakesNote)
                throw new InvalidOperationException("Only a bill submitted to FBR or excluded from FBR can have a note issued against it. Any other bill should be edited or voided instead.");

            // 10 = CREDIT NOTE (return / reversal / reduction — the default);
            // 9 = DEBIT NOTE (upward adjustment: undercharge, rate change,
            // extra goods). Both are first-class documents with their own
            // numbering sequences and their own tabs.
            var docType = dto.DocumentType == 9 ? 9 : 10;
            var label = docType == 10 ? "Credit Note" : "Debit Note";
            var reasonProblem = NoteReasonRule.Problem(label, dto.Reason, dto.Remarks);
            if (reasonProblem != null) throw new InvalidOperationException(reasonProblem);

            // FBR 0064: only one live note of a given type per original invoice.
            var alreadyExists = await _context.Invoices.AnyAsync(i =>
                i.OriginalInvoiceId == original.Id &&
                i.DocumentType == docType &&
                !i.IsCancelled);
            if (alreadyExists)
                throw new InvalidOperationException($"A {label} already exists against bill #{original.InvoiceNumber}. FBR allows only one per invoice. Cancel the existing note first if it hasn't been submitted.");

            // Project each original line to its FBR-EFFECTIVE values (dual-book
            // overlay applied) — that's what was filed to FBR and what moved
            // stock, so a note must reverse exactly those, INCLUDING the item type
            // (audit H1, 2026-07-27): the original OUT was recorded against the
            // effective type AdjustedItemTypeId ?? ItemTypeId (StockService), so a
            // note keyed to the physical base would restock the wrong (often
            // untracked non-HS "family") item and leave the sold item depleted.
            var overlays = await _context.InvoiceItemAdjustments
                .AsNoTracking()
                .Where(a => a.InvoiceId == original.Id)
                .ToDictionaryAsync(a => a.InvoiceItemId, a => a);

            InvoiceItem BuildLine(InvoiceItem src, decimal qty, decimal unitPrice, decimal lineTotal)
            {
                overlays.TryGetValue(src.Id, out var ov);
                return new InvoiceItem
                {
                    ItemTypeId = ov?.AdjustedItemTypeId ?? src.ItemTypeId,
                    ItemTypeName = ov?.AdjustedItemTypeName ?? src.ItemTypeName,
                    Description = ov?.AdjustedDescription ?? src.Description,
                    Quantity = qty,
                    UOM = src.UOM,
                    UnitPrice = unitPrice,
                    LineTotal = lineTotal,
                    HSCode = ov?.AdjustedHSCode ?? src.HSCode,
                    FbrUOMId = src.FbrUOMId,
                    SaleType = ov?.AdjustedSaleType ?? src.SaleType,
                    RateId = src.RateId,
                    FixedNotifiedValueOrRetailPrice = src.FixedNotifiedValueOrRetailPrice,
                    SroScheduleNo = src.SroScheduleNo,
                    SroItemSerialNo = src.SroItemSerialNo,
                    DeliveryItemId = null,   // a note isn't tied to challan lines
                };
            }

            decimal EffQty(InvoiceItem src) => overlays.TryGetValue(src.Id, out var ov) && ov.AdjustedQuantity != null ? ov.AdjustedQuantity.Value : src.Quantity;
            decimal EffPrice(InvoiceItem src) => overlays.TryGetValue(src.Id, out var ov) && ov.AdjustedUnitPrice != null ? ov.AdjustedUnitPrice.Value : src.UnitPrice;
            decimal EffTotal(InvoiceItem src) => overlays.TryGetValue(src.Id, out var ov) && ov.AdjustedLineTotal != null ? ov.AdjustedLineTotal.Value : src.LineTotal;

            var noteItems = new List<InvoiceItem>();
            var noteSourceIds = new List<int>();
            var partial = dto.Lines != null && dto.Lines.Count > 0;
            // Filled when a full credit note hands the bill's challans back.
            var releasedChallans = new List<int>();
            if (!partial)
            {
                // Full reversal — every line at its full effective quantity.
                foreach (var src in original.Items)
                {
                    noteItems.Add(BuildLine(src, EffQty(src), EffPrice(src), EffTotal(src)));
                    noteSourceIds.Add(src.Id);
                }
            }
            else
            {
                // Partial — only the selected lines, quantity capped at the
                // original's effective quantity; line total recomputed.
                var byId = original.Items.ToDictionary(i => i.Id);
                foreach (var sel in dto.Lines)
                {
                    if (!byId.TryGetValue(sel.InvoiceItemId, out var src)) continue;
                    var maxQty = EffQty(src);
                    var qty = sel.Quantity;
                    if (qty <= 0) continue;
                    if (qty > maxQty)
                        throw new InvalidOperationException($"Return quantity {qty:0.####} for \"{src.Description}\" exceeds the invoiced quantity {maxQty:0.####}.");
                    // Credit notes always refund at the ORIGINAL rate (FBR
                    // 0068 rejects a mismatched rate). Debit notes may carry
                    // a per-unit DELTA value (undercharge / rate-change
                    // adjustments) — never above the original rate, so the
                    // note stays within the FBR 0067 cap.
                    var unitPrice = EffPrice(src);
                    if (docType == 9 && sel.UnitPrice.HasValue)
                    {
                        if (sel.UnitPrice.Value <= 0)
                            throw new InvalidOperationException($"Adjustment rate for \"{src.Description}\" must be greater than zero.");
                        if (sel.UnitPrice.Value > unitPrice)
                            throw new InvalidOperationException($"Adjustment rate {sel.UnitPrice.Value:0.##} for \"{src.Description}\" cannot exceed the invoiced rate {unitPrice:0.##}. [FBR 0067]");
                        unitPrice = sel.UnitPrice.Value;
                    }
                    noteItems.Add(BuildLine(src, qty, unitPrice, Math.Round(qty * unitPrice, 2)));
                    noteSourceIds.Add(src.Id);
                }
            }
            if (noteItems.Count == 0)
                throw new InvalidOperationException("Select at least one line (with a quantity greater than zero) for the note.");
            var noteFilingRows = original.TaxFilingRowsJson == null ? null
                : await BuildNoteFilingRowsAsync(original, noteItems, noteSourceIds, partial);

            // Header totals. For a FULL reversal, mirror the original's stored
            // totals exactly — re-summing effective line totals can drift by a
            // few paise from the original's stored Subtotal (the original's own
            // lines may not sum to its rounded header), which would falsely trip
            // FBR 0036. For a PARTIAL note, recompute from the selected lines.
            var gstRate = original.GSTRate;
            decimal subtotal, gstAmount, grandTotal;
            if (!partial)
            {
                subtotal = original.Subtotal;
                gstAmount = original.GSTAmount;
                grandTotal = original.GrandTotal;
            }
            else
            {
                subtotal = noteItems.Sum(i => i.LineTotal);
                gstAmount = Math.Round(subtotal * gstRate / 100m, 2);
                // A partial note carries the original's further-tax rate, so the
                // reversal is proportionate to what was charged.
                grandTotal = FurtherTaxCalculator.GrandTotal(
                    subtotal, gstAmount, FurtherTaxCalculator.Resolve(original.FurtherTaxRate, subtotal));
            }

            // A reference note's value cannot exceed the original invoice
            // (Debit Note → FBR 0067, Credit Note → FBR 0036). Allow a 1-rupee
            // tolerance so per-line rounding noise never blocks a valid note.
            if (subtotal - original.Subtotal > 1.00m)
            {
                var code = docType == 10 ? "0036" : "0067";
                throw new InvalidOperationException($"{label} value ({subtotal:0.##}) cannot exceed the original invoice value ({original.Subtotal:0.##}). [FBR {code}]");
            }

            var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == original.CompanyId);
            if (company == null) throw new InvalidOperationException("Company not found for the original invoice.");

            // Note date: caller-supplied or today, never before the original
            // (FBR 0035). 180-day ceiling (0034) is enforced at FBR pre-validate.
            var baseDate = (dto.Date ?? DateTime.UtcNow).Date;
            var noteDate = baseDate < original.Date.Date ? original.Date.Date : baseDate;
            var reason = dto.Reason;
            var remarks = dto.Remarks;

            // Stock semantics (industry pattern: separate the physical return
            // from the financial adjustment — SAP returns-vs-credit-memo,
            // Zoho restock-vs-credit-only). Derived from the reason unless
            // the operator overrides: goods physically move only for
            // "Return of goods" / "Cancellation of supply" on a CREDIT note;
            // every value-only reason (discount, rate change, tax change) and
            // debit-note adjustments default to NO stock movement.
            var goodsReasons = new[] { "Return of goods", "Cancellation of supply" };
            var affectsStock = dto.AffectsStock
                ?? (docType == 10 && goodsReasons.Contains((reason ?? "").Trim(), StringComparer.OrdinalIgnoreCase));

            const int maxAttempts = NumberAllocationRetry.DefaultMaxAttempts;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                int nextInvoiceNumber = 0;
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    // Serialize same-company allocation before reading MAX (see helper).
                    await AcquireInvoiceNumberLockAsync(original.CompanyId);

                    // 2026-07-02: each note TYPE runs its own per-company
                    // sequence (Credit Note #1…, Debit Note #1…) — reversing
                    // bill #3821 must NOT consume sale-invoice number #3822.
                    // Uniqueness is enforced by the (CompanyId, NoteKind,
                    // InvoiceNumber) index, so Credit Note #1, Debit Note #1
                    // and sale bill #1 never collide.
                    int maxExistingNote = await _context.Invoices
                        .Where(i => i.CompanyId == original.CompanyId && !i.IsDemo
                                 && i.DocumentType == docType)
                        .MaxAsync(i => (int?)i.InvoiceNumber) ?? 0;
                    var startingNumber = docType == 10
                        ? (company.StartingCreditNoteNumber > 0 ? company.StartingCreditNoteNumber : 1)
                        : (company.StartingDebitNoteNumber > 0 ? company.StartingDebitNoteNumber : 1);
                    nextInvoiceNumber = maxExistingNote > 0 ? maxExistingNote + 1 : startingNumber;
                    if (docType == 10) company.CurrentCreditNoteNumber = nextInvoiceNumber;
                    else company.CurrentDebitNoteNumber = nextInvoiceNumber;

                    // Fresh line entities each attempt (a rolled-back attempt detaches them).
                    var attemptItems = noteItems
                        .Select(i => BuildLine(
                            new InvoiceItem
                            {
                                Id = 0,
                                ItemTypeId = i.ItemTypeId,
                                ItemTypeName = i.ItemTypeName,
                                Description = i.Description,
                                Quantity = i.Quantity,
                                UOM = i.UOM,
                                UnitPrice = i.UnitPrice,
                                LineTotal = i.LineTotal,
                                HSCode = i.HSCode,
                                FbrUOMId = i.FbrUOMId,
                                SaleType = i.SaleType,
                                RateId = i.RateId,
                                FixedNotifiedValueOrRetailPrice = i.FixedNotifiedValueOrRetailPrice,
                                SroScheduleNo = i.SroScheduleNo,
                                SroItemSerialNo = i.SroItemSerialNo
                            },
                            i.Quantity, i.UnitPrice, i.LineTotal))
                        .ToList();

                    var note = new Invoice
                    {
                        InvoiceNumber = nextInvoiceNumber,
                        Date = noteDate,
                        CompanyId = original.CompanyId,
                        ClientId = original.ClientId,
                        Subtotal = subtotal,
                        TaxTreatment = original.TaxTreatment,
                        GSTRate = gstRate,
                        GSTAmount = gstAmount,
                        // A note reverses (or adds to) a sale that carried
                        // further tax, so it carries the same rate; the amount
                        // is already inside grandTotal above.
                        FurtherTaxRate = original.FurtherTaxRate,
                        FurtherTaxAmount = FurtherTaxCalculator.Resolve(original.FurtherTaxRate, subtotal),
                        GrandTotal = grandTotal,
                        FreightCharges = !partial && docType == 10 ? original.FreightCharges : 0m,
                        AmountInWords = NumberToWordsConverter.Convert(grandTotal),
                        PaymentTerms = original.PaymentTerms,   // carries [SNxxx] scenario tag
                        DocumentType = docType,
                        PaymentMode = original.PaymentMode,
                        OriginalInvoiceId = original.Id,
                        OriginalInvoiceRefIRN = original.FbrIRN,
                        NoteReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
                        NoteReasonRemarks = string.IsNullOrWhiteSpace(remarks) ? null : remarks.Trim(),
                        NoteAffectsStock = affectsStock,
                        // The original is outside our FBR link, so its note is too.
                        IsFbrExcluded = original.IsFbrExcluded,
                        // "CN-"/"DN-" marks the per-type note sequence so the
                        // display number can never be read as a sale-invoice number.
                        FbrInvoiceNumber = string.IsNullOrEmpty(company.InvoiceNumberPrefix)
                            ? $"{(docType == 10 ? "CN" : "DN")}-{nextInvoiceNumber}"
                            : $"{company.InvoiceNumberPrefix}{(docType == 10 ? "CN" : "DN")}-{nextInvoiceNumber}",
                        Items = attemptItems,
                    };

                    var created = await _invoiceRepo.CreateAsync(note);
                    if (noteFilingRows != null)
                    {
                        var mapped = System.Text.Json.JsonSerializer.Deserialize<List<TaxFilingRowDto>>(
                            System.Text.Json.JsonSerializer.Serialize(noteFilingRows))!;
                        foreach (var row in mapped) row.SourceLineIds = row.SourceLineIds
                            .Select(source => created.Items.ElementAt(noteSourceIds.IndexOf(source)).Id).ToList();
                        created.TaxFilingRowsJson = System.Text.Json.JsonSerializer.Serialize(new TaxFilingPlan
                        {
                            SourceVersion = TaxFilingProjection.SourceVersion(created),
                            Rows = mapped,
                            SavedAt = DateTime.UtcNow
                        });
                        await _context.SaveChangesAsync();
                    }
                    await _companyRepo.UpdateAsync(company);

                    // Stock reflow: only when NoteAffectsStock (goods actually
                    // move) — Credit Note → IN (return), Debit Note → OUT
                    // (extra goods). Value-only notes leave inventory alone.
                    await _stock.SyncInvoiceStockMovementsAsync(created);
                    // Post to the ledger from the same places stock reflows: those are
                    // exactly the points where the bill changed. A no-op while the
                    // company's ledger is not live, and replace-on-edit otherwise.
                    await _posting.PostInvoiceAsync(created);
                    await SalesDocumentRules.RefreshOrdersAsync(_context, created.CompanyId);

                    // A CREDIT note that reverses the bill IN FULL puts the goods
                    // back, so the delivery challans behind it are undelivered
                    // business again and must return to the billable pool —
                    // otherwise the goods can never be re-billed on a fresh
                    // number and the challans sit "Invoiced" against a bill that
                    // has been reversed to nothing. (Found in production on two
                    // consecutive bills: three challans stranded that way.)
                    //
                    // Only a FULL credit note, and only a credit note: a partial
                    // reversal still leaves part of the bill standing, and a
                    // DEBIT note increases the bill rather than reversing it.
                    if (docType == 10 && !partial)
                    {
                        var originalWithChallans = await _context.Invoices
                            .Include(i => i.DeliveryChallans)
                            .FirstOrDefaultAsync(i => i.Id == original.Id);
                        if (originalWithChallans != null)
                        {
                            var releasedIds = originalWithChallans.DeliveryChallans.Select(c => c.Id).ToList();
                            releasedChallans = ReleaseChallans(originalWithChallans);
                            if (releasedChallans.Count > 0) await _context.SaveChangesAsync();
                            // Rows of a partly billed challan that are now all unbilled become one row again.
                            await MergeUnbilledSplitsAsync(releasedIds);
                        }
                    }

                    await transaction.CommitAsync();

                    try
                    {
                        await _auditLog.LogAsync(new AuditLog
                        {
                            Level = "Info",
                            UserName = actorUserName,
                            HttpMethod = "POST",
                            RequestPath = $"/invoices/{original.Id}/reverse",
                            StatusCode = 200,
                            ExceptionType = "Invoice.ReversalNote",
                            Message = $"{label} #{nextInvoiceNumber} ({(partial ? "partial" : "full")}) created against bill #{original.InvoiceNumber} (IRN {original.FbrIRN}). "
                                          + (string.IsNullOrWhiteSpace(reason) ? "" : $"Reason: {reason!.Trim()}. ")
                                          + (releasedChallans.Count > 0
                                              ? $"Challans {string.Join(", ", releasedChallans)} released for re-billing. "
                                              : "")
                                          + "Awaiting FBR validate/submit.",
                        });
                    }
                    catch { /* audit must never break the operation */ }

                    var loaded = await _invoiceRepo.GetByIdAsync(created.Id);
                    return loaded == null ? null : ToDto(loaded);
                }
                catch (DbUpdateException dupEx) when (NumberAllocationRetry.IsUniqueViolation(dupEx))
                {
                    _logger.LogWarning(
                        "Note number {Number} for company {CompanyId} collided; retrying (attempt {Attempt}).",
                        nextInvoiceNumber, original.CompanyId, attempt);
                    await transaction.RollbackAsync();
                    // Full reset — no rolled-back tracked entity leaks into the next attempt.
                    _context.ChangeTracker.Clear();
                    if (attempt < maxAttempts)
                        await Task.Delay(10 * attempt);
                    continue;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "InvoiceService: note transaction rolled back");
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            throw new InvalidOperationException(
                "Could not allocate a unique invoice number after " + maxAttempts + " attempts.");
        }

        public async Task<InvoiceDto?> CreateSupplementaryInvoiceAsync(
            int originalInvoiceId, CreateSupplementaryInvoiceDto dto, string? actorUserName = null)
        {
            // Snapshot the original (read-only) with items + linked challans.
            var original = await _context.Invoices
                .AsNoTracking()
                .Include(i => i.Items)
                .Include(i => i.DeliveryChallans).ThenInclude(dc => dc.Items)
                .FirstOrDefaultAsync(i => i.Id == originalInvoiceId);
            if (original == null) return null;

            if (original.DocumentType == 9 || original.DocumentType == 10)
                throw new InvalidOperationException("A Credit/Debit Note cannot be supplemented. Reference the original sale invoice instead.");
            if (original.IsCancelled)
                throw new InvalidOperationException("This bill is cancelled — there is nothing to supplement.");
            if (original.IsDemo)
                throw new InvalidOperationException("Sandbox (demo) bills cannot be supplemented.");
            if (original.FbrStatus != "Submitted" || string.IsNullOrWhiteSpace(original.FbrIRN))
                throw new InvalidOperationException("Only an FBR-submitted invoice can be supplemented. A non-submitted bill should be edited directly.");
            if (dto.Lines == null || dto.Lines.Count == 0)
                throw new InvalidOperationException("Select at least one line with a delta quantity greater than zero.");

            var companyInfo = await _context.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == original.CompanyId)
                ?? throw new InvalidOperationException("Company not found for the original invoice.");
            if (companyInfo.StartingInvoiceNumber == 0)
                throw new InvalidOperationException("Starting invoice number has not been set for this company. Please set it first.");

            // UNCLASSIFIED delta lines from the base (bill-mode) invoice lines —
            // base ItemTypeId ("Rubber"), NO HS / SaleType / overlay. The tax
            // consultant classifies + tax-optimises downstream, same as any bill.
            var byId = original.Items.ToDictionary(i => i.Id);
            var plannedLines = new List<(int? ItemTypeId, string ItemTypeName, string Description, string UOM, decimal Quantity, decimal UnitPrice, decimal LineTotal)>();
            foreach (var sel in dto.Lines)
            {
                if (!byId.TryGetValue(sel.InvoiceItemId, out var src)) continue;
                var qty = sel.Quantity;
                if (qty <= 0) continue;
                var unitPrice = sel.UnitPrice.HasValue && sel.UnitPrice.Value > 0 ? sel.UnitPrice.Value : src.UnitPrice;
                plannedLines.Add((src.ItemTypeId, src.ItemTypeName, src.Description, src.UOM, qty, unitPrice, Math.Round(qty * unitPrice, 2)));
            }
            if (plannedLines.Count == 0)
                throw new InvalidOperationException("No positive delta quantity to bill.");

            var subtotal = plannedLines.Sum(l => l.LineTotal);
            var gstRate = original.GSTRate;
            var gstAmount = Math.Round(subtotal * gstRate / 100m, 2);
            var supplementFurtherTax = FurtherTaxCalculator.Resolve(original.FurtherTaxRate, subtotal);
            var grandTotal = FurtherTaxCalculator.GrandTotal(subtotal, gstAmount, supplementFurtherTax);

            // Which original challans to clone, matched to delta lines by description.
            var plannedChallans = new List<(DeliveryChallan Src, List<(int? ItemTypeId, string Description, string Unit, decimal Quantity)> Items)>();
            if (dto.CarryChallan)
            {
                foreach (var srcChallan in original.DeliveryChallans)
                {
                    var items = new List<(int? ItemTypeId, string Description, string Unit, decimal Quantity)>();
                    foreach (var ci in srcChallan.Items)
                    {
                        var key = (ci.Description ?? "").Trim();
                        var match = plannedLines.FirstOrDefault(l => string.Equals((l.Description ?? "").Trim(), key, StringComparison.OrdinalIgnoreCase));
                        if (match.Description == null) continue;   // no delta line for this challan item
                        items.Add((ci.ItemTypeId, ci.Description, ci.Unit, match.Quantity));
                    }
                    if (items.Count > 0)
                        plannedChallans.Add((srcChallan, items));
                }
            }

            var baseDate = (dto.Date ?? DateTime.UtcNow).Date;
            var billDate = baseDate < original.Date.Date ? original.Date.Date : baseDate;
            // A challan carries the PO; if none is cloned, keep the original's PO on the bill so it still prints.
            var billPoNumber = plannedChallans.Count > 0 ? null : original.PoNumber;

            const int maxAttempts = NumberAllocationRetry.DefaultMaxAttempts;
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                int nextInvoiceNumber = 0;
                await using var transaction = await _context.Database.BeginTransactionAsync();
                try
                {
                    await AcquireInvoiceNumberLockAsync(original.CompanyId);

                    // Tracked reload each attempt so the number bump flushes in this
                    // save even after a rolled-back attempt cleared the tracker.
                    var company = await _context.Companies.FirstOrDefaultAsync(c => c.Id == original.CompanyId)
                        ?? throw new InvalidOperationException("Company not found for the original invoice.");

                    nextInvoiceNumber = await ResolveSaleInvoiceNumberAsync(original.CompanyId, company, null);
                    company.CurrentInvoiceNumber = nextInvoiceNumber;

                    var invoice = new Invoice
                    {
                        InvoiceNumber = nextInvoiceNumber,
                        Date = billDate,
                        CompanyId = original.CompanyId,
                        ClientId = original.ClientId,
                        Subtotal = subtotal,
                        TaxTreatment = original.TaxTreatment,
                        GSTRate = gstRate,
                        GSTAmount = gstAmount,
                        // A supplement bills the delta at the ORIGINAL's rate.
                        FurtherTaxRate = original.FurtherTaxRate,
                        FurtherTaxAmount = supplementFurtherTax,
                        GrandTotal = grandTotal,
                        AmountInWords = NumberToWordsConverter.Convert(grandTotal),
                        PaymentTerms = original.PaymentTerms,
                        DocumentType = original.DocumentType,
                        PaymentMode = original.PaymentMode,
                        SupplementsInvoiceId = original.Id,
                        PoNumber = billPoNumber,
                        FbrInvoiceNumber = string.IsNullOrEmpty(company.InvoiceNumberPrefix)
                            ? nextInvoiceNumber.ToString()
                            : $"{company.InvoiceNumberPrefix}{nextInvoiceNumber}",
                        Items = plannedLines.Select(l => new InvoiceItem
                        {
                            ItemTypeId = l.ItemTypeId,
                            ItemTypeName = l.ItemTypeName,
                            Description = l.Description,
                            Quantity = l.Quantity,
                            UOM = l.UOM,
                            UnitPrice = l.UnitPrice,
                            LineTotal = l.LineTotal,
                            DeliveryItemId = null,
                            // UNCLASSIFIED: no HSCode / SaleType / RateId — consultant sets these.
                        }).ToList(),
                    };
                    _context.Invoices.Add(invoice);

                    // Clone + link the challan(s) in the SAME SaveChanges (SQL 2025
                    // read-back rule — see CreateAsync). Same ChallanNumber (non-unique
                    // by design), DuplicatedFromId = root, no counter bump, no SO link.
                    foreach (var pc in plannedChallans)
                    {
                        var clone = new DeliveryChallan
                        {
                            CompanyId = pc.Src.CompanyId,
                            ChallanNumber = pc.Src.ChallanNumber,
                            ClientId = pc.Src.ClientId,
                            PoNumber = pc.Src.PoNumber,
                            PoDate = pc.Src.PoDate,
                            IndentNo = pc.Src.IndentNo,
                            DeliveryDate = pc.Src.DeliveryDate,
                            Site = pc.Src.Site,
                            Status = "Invoiced",
                            IsImported = pc.Src.IsImported,
                            IsDemo = pc.Src.IsDemo,
                            DuplicatedFromId = pc.Src.DuplicatedFromId ?? pc.Src.Id,
                            SalesOrderId = null,
                            Invoice = invoice,   // nav → EF fills InvoiceId with the new key in THIS save
                            Items = pc.Items.Select(it => new DeliveryItem
                            {
                                ItemTypeId = it.ItemTypeId,
                                Description = it.Description,
                                Unit = it.Unit,
                                Quantity = it.Quantity,
                            }).ToList(),
                        };
                        _context.DeliveryChallans.Add(clone);
                    }

                    await _context.SaveChangesAsync();
                    var created = invoice;

                    // Stock: same pipeline as a normal bill. An unclassified (no-HS)
                    // line records no movement until it is classified downstream.
                    await _stock.SyncInvoiceStockMovementsAsync(created);
                    // Post to the ledger from the same places stock reflows: those are
                    // exactly the points where the bill changed. A no-op while the
                    // company's ledger is not live, and replace-on-edit otherwise.
                    await _posting.PostInvoiceAsync(created);
                    await SalesDocumentRules.RefreshOrdersAsync(_context, created.CompanyId);
                    await transaction.CommitAsync();

                    try
                    {
                        await _auditLog.LogAsync(new AuditLog
                        {
                            Level = "Info",
                            UserName = actorUserName,
                            HttpMethod = "POST",
                            RequestPath = $"/invoices/{original.Id}/supplement",
                            StatusCode = 200,
                            ExceptionType = "Invoice.Supplement",
                            Message = $"Delta bill #{nextInvoiceNumber} created supplementing bill #{original.InvoiceNumber} (IRN {original.FbrIRN}); "
                                          + $"{plannedLines.Count} line(s), {(dto.CarryChallan ? plannedChallans.Count : 0)} challan(s) cloned. Awaiting tax-consultant classification.",
                        });
                    }
                    catch { /* audit must never break the operation */ }

                    var loaded = await _invoiceRepo.GetByIdAsync(created.Id);
                    return loaded == null ? null : ToDto(loaded);
                }
                catch (DbUpdateException dupEx) when (NumberAllocationRetry.IsUniqueViolation(dupEx))
                {
                    _logger.LogWarning(
                        "Supplementary bill number {Number} for company {CompanyId} collided; retrying (attempt {Attempt}).",
                        nextInvoiceNumber, original.CompanyId, attempt);
                    await transaction.RollbackAsync();
                    _context.ChangeTracker.Clear();
                    if (attempt < maxAttempts)
                        await Task.Delay(10 * attempt);
                    continue;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "InvoiceService: supplementary bill transaction rolled back");
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            throw new InvalidOperationException(
                "Could not allocate a unique invoice number after " + maxAttempts + " attempts.");
        }

        public async Task<PrintBillDto?> GetPrintBillAsync(int invoiceId)
        {
            var inv = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (inv == null) return null;

            var submitted = inv.FbrStatus == "Submitted" && !string.IsNullOrWhiteSpace(inv.FbrIRN);

            // A STANDALONE bill has no challan to carry a PO, so it keeps its
            // own on Invoice.PoNumber — set on the bill form. Taking the PO
            // from the challans alone printed nothing for those bills, however
            // carefully the operator filled the field in. Same precedence as
            // InvoiceDto: the invoice's own PO wins, else roll up the challans'.
            var poNumbers = !string.IsNullOrWhiteSpace(inv.PoNumber)
                ? new List<string> { inv.PoNumber!.Trim() }
                : inv.DeliveryChallans
                    .Select(dc => dc.PoNumber)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct()
                    .ToList()!;

            // The code each ORIGINAL line is filed under: its saved filing row (a combined row gives every line the same code).
            // Only for a company that prints original lines; every other company's bill keeps reading the line's own code.
            var filedHs = inv.Company?.TaxInvoiceUseOriginalBillLines == true
                ? TaxFilingProjection.HsCodeByLine(inv) : new Dictionary<int, string?>();
            return new PrintBillDto
            {
                TaxTreatment = inv.TaxTreatment,
                FbrStatus = inv.FbrStatus,
                FbrIRN = submitted ? inv.FbrIRN : null,
                FbrSubmittedAt = submitted ? inv.FbrSubmittedAt : null,
                FbrQrPngDataUrl = submitted ? FbrQrCodeGenerator.BuildVerifyQrDataUrl(inv.FbrIRN) : null,
                FbrLogoUrl = submitted ? FbrLogoAsset.DataUrl : null,
                CompanyBrandName = inv.Company?.BrandName ?? inv.Company?.Name ?? "",
                CompanyLogoPath = inv.Company?.LogoPath,
                CompanyAddress = inv.Company?.FullAddress,
                CompanyPhone = inv.Company?.Phone,
                CompanyNTN = inv.Company?.NTN,
                CompanySTRN = inv.Company?.STRN,
                InvoiceNumber = inv.InvoiceNumber,
                Date = inv.Date,
                ManualChallanNumber = inv.ManualChallanNumber,
                ChallanNumbers = inv.DeliveryChallans.Select(dc => dc.ChallanNumber).ToList(),
                ChallanDates = inv.DeliveryChallans.Select(dc => dc.DeliveryDate).ToList(),
                PoNumber = string.Join(", ", poNumbers),
                Site = BillSite.Of(inv, ", "),
                // Same fallback as the number above: a standalone bill's PO
                // date lives on the invoice.
                PoDate = inv.PoDate ?? inv.DeliveryChallans.Select(dc => dc.PoDate).FirstOrDefault(),
                ClientName = inv.Client?.Name ?? "",
                ClientAddress = inv.Client?.Address,
                ClientPhone = inv.Client?.Phone,
                ConcernDepartment = BillSite.Of(inv, ", "),
                ClientNTN = inv.Client?.NTN,
                ClientSTRN = inv.Client?.STRN,
                Subtotal = inv.Subtotal,
                GSTRate = inv.GSTRate,
                GSTAmount = inv.GSTAmount,
                FurtherTaxRate = inv.FurtherTaxRate,
                FurtherTaxAmount = inv.FurtherTaxAmount,
                // Round to whole rupees for the printed bill so the displayed
                // grand total matches AmountInWords. Stored DB value keeps
                // 2-dp precision; this is purely a print transformation.
                FreightCharges = inv.FreightCharges,
                TotalBeforeFreight = inv.GrandTotal,
                CommercialTotal = CommercialTotalCalculator.Total(inv.GrandTotal, inv.FreightCharges),
                GrandTotal = NumberToWordsConverter.RoundForDisplay(CommercialTotalCalculator.Total(inv.GrandTotal, inv.FreightCharges)),
                // Recompute words at print time so old bills (whose stored
                // AmountInWords was written under the prior ceil rule) stay in
                // sync with the rounded total without needing a re-save.
                AmountInWords = NumberToWordsConverter.Convert(CommercialTotalCalculator.Total(inv.GrandTotal, inv.FreightCharges)),
                PaymentTerms = inv.PaymentTerms,
                Notes = inv.Notes,
                Items = MergeSameBillLines(inv, filedHs).Select((g, idx) => new PrintBillItemDto
                {
                    SNo = idx + 1,
                    ItemTypeName = g[0].ItemTypeName,
                    Description = g[0].Description,
                    Quantity = g.Sum(ii => ii.Quantity),
                    UOM = g[0].UOM,
                    UnitPrice = g[0].UnitPrice,
                    LineTotal = g.Sum(ii => ii.LineTotal),
                    GSTRate = inv.GSTRate,
                    // The ONLY field on this document that reads the overlay.
                    // The Bills tab has no item-type picker, so a bill row's own
                    // HSCode is usually empty and the consultant's Invoices-tab
                    // classification is the only code that exists. Quantity,
                    // rate and line total deliberately stay the bill's own: this
                    // is the delivery document the buyer signs for goods
                    // received, and it must keep matching what shipped.
                    HSCode = BillLineHsCode(g[0], filedHs)
                }).ToList()
            };
        }

        private static string? BillLineHsCode(InvoiceItem ii, IReadOnlyDictionary<int, string?> filedHs) =>
            filedHs.TryGetValue(ii.Id, out var code) && !string.IsNullOrWhiteSpace(code) ? code : ii.Adjustment?.AdjustedHSCode ?? ii.HSCode;

        /// <summary>
        /// The same item delivered on several challans of one PO prints as ONE
        /// row with the quantities and amounts added. The bill keeps one line per
        /// challan line underneath (stock, challan edits, notes and supplier
        /// purchases all key on that link); this only changes what the buyer
        /// sees. Lines merge only when PO, description, unit, rate, item type and
        /// HS code all match, so a different rate or PO always stays its own row.
        /// </summary>
        private static List<List<InvoiceItem>> MergeSameBillLines(Invoice inv, IReadOnlyDictionary<int, string?> filedHs)
        {
            var poByChallan = inv.DeliveryChallans.ToDictionary(c => c.Id, c => c.PoNumber?.Trim() ?? "");
            static string Norm(string? s) => string.Join(' ', (s ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
            string Po(InvoiceItem ii) => ii.DeliveryItem != null && poByChallan.TryGetValue(ii.DeliveryItem.DeliveryChallanId, out var po)
                ? po : inv.PoNumber?.Trim() ?? "";
            return inv.Items
                .GroupBy(ii => (Norm(Po(ii)), Norm(ii.Description), Norm(ii.UOM), ii.UnitPrice, Norm(ii.ItemTypeName), Norm(BillLineHsCode(ii, filedHs))))
                .Select(g => g.ToList()).ToList();
        }

        public Task<Dictionary<int, int>> GetCompanyIdsAsync(IEnumerable<int> invoiceIds) =>
            _invoiceRepo.GetCompanyIdsAsync(invoiceIds);

        public async Task<PrintTaxInvoiceDto?> GetPrintTaxInvoiceAsync(int invoiceId)
        {
            var inv = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (inv == null) return null;

            // A STANDALONE bill has no challan to carry a PO, so it keeps its
            // own on Invoice.PoNumber — set on the bill form. Taking the PO
            // from the challans alone printed nothing for those bills, however
            // carefully the operator filled the field in. Same precedence as
            // InvoiceDto: the invoice's own PO wins, else roll up the challans'.
            var poNumbers = !string.IsNullOrWhiteSpace(inv.PoNumber)
                ? new List<string> { inv.PoNumber!.Trim() }
                : inv.DeliveryChallans
                    .Select(dc => dc.PoNumber)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct()
                    .ToList()!;

            var result = new PrintTaxInvoiceDto
            {
                TaxTreatment = inv.TaxTreatment,
                Notes = inv.Notes,
                SupplierName = inv.Company?.BrandName ?? inv.Company?.Name ?? "",
                SupplierAddress = inv.Company?.FullAddress,
                SupplierNTN = inv.Company?.NTN,
                SupplierSTRN = inv.Company?.STRN,
                SupplierPhone = inv.Company?.Phone,
                SupplierLogoPath = inv.Company?.LogoPath,
                // Same issuer, ALSO under the company* token names so templates
                // authored against {{companyLogoPath}} (rather than {{supplierLogoPath}})
                // still render the letterhead. Credit/Debit note templates share
                // this DTO and commonly use the company* convention.
                CompanyBrandName = inv.Company?.BrandName ?? inv.Company?.Name ?? "",
                CompanyLogoPath = inv.Company?.LogoPath,
                CompanyAddress = inv.Company?.FullAddress,
                CompanyPhone = inv.Company?.Phone,
                CompanyNTN = inv.Company?.NTN,
                CompanySTRN = inv.Company?.STRN,
                BuyerName = inv.Client?.Name ?? "",
                BuyerAddress = inv.Client?.Address,
                BuyerPhone = inv.Client?.Phone,
                BuyerNTN = inv.Client?.NTN,
                BuyerSTRN = inv.Client?.STRN,
                InvoiceNumber = inv.InvoiceNumber,
                Date = inv.Date,
                ManualChallanNumber = inv.ManualChallanNumber,
                ChallanNumbers = inv.DeliveryChallans.Select(dc => dc.ChallanNumber).ToList(),
                PoNumber = string.Join(", ", poNumbers),
                Site = BillSite.Of(inv, ", "),
                Subtotal = inv.Subtotal,
                GSTRate = inv.GSTRate,
                GSTAmount = inv.GSTAmount,
                FurtherTaxRate = inv.FurtherTaxRate,
                FurtherTaxAmount = inv.FurtherTaxAmount,
                // Round whole-rupees to keep the printed total in sync with
                // the in-words line — same transformation as PrintBillDto.
                GrandTotal = NumberToWordsConverter.RoundForDisplay(inv.GrandTotal),
                // Recompute words at print time so old bills stay in sync.
                AmountInWords = NumberToWordsConverter.Convert(inv.GrandTotal),
                FbrIRN = inv.FbrIRN,
                FbrStatus = inv.FbrStatus,
                FbrSubmittedAt = inv.FbrSubmittedAt,
                // Pre-render the verify-URL QR as a base64 PNG. Inlined into
                // the template via {{{fbrQrPngDataUrl}}} so the printed PDF
                // doesn't depend on external image fetches (previous template
                // pulled https://quickchart.io which broke under strict CSP /
                // air-gapped networks and leaked the IRN to a third party).
                FbrQrPngDataUrl = FbrQrCodeGenerator.BuildVerifyQrDataUrl(inv.FbrIRN),
                // Credit / Debit note fields — populated only when this invoice is
                // a note (NoteKind 1 = Debit, 2 = Credit; 0 = ordinary sale, leaves
                // these null so plain TaxInvoice templates are unaffected). The
                // CreditNote/DebitNote print templates bind these.
                NoteKindLabel = inv.NoteKind == 1 ? "Debit Note"
                              : inv.NoteKind == 2 ? "Credit Note" : null,
                OriginalInvoiceNumber = inv.OriginalInvoice?.InvoiceNumber,
                OriginalInvoiceDate = inv.OriginalInvoice?.Date,
                OriginalInvoiceRefIRN = inv.OriginalInvoiceRefIRN,
                NoteReason = inv.NoteKind != 0 ? inv.NoteReason : null,
                NoteReasonRemarks = inv.NoteKind != 0 ? inv.NoteReasonRemarks : null,
                // 2026-05-29: Tax Invoice print reads the
                // InvoiceItemAdjustment overlay for Quantity / UnitPrice /
                // LineTotal — same fallback shape FbrService uses when it
                // builds the PRAL submit payload (Adjusted* ?? real). The
                // Tax Invoice is the FBR-aligned document (carries the IRN
                // + QR) so it MUST show the same decomposition that was
                // filed: if the operator filed "54 units × Rs. 298.15"
                // for tax-claim optimization, the printed Tax Invoice
                // shows 54 units, not the printed-bill's 5.
                //
                // The customer-facing Bill print (GetPrintBillAsync above)
                // still uses real bill values — that's the delivery
                // document the buyer signs for goods received, so it
                // matches what physically shipped.
                //
                // Reverses the 2026-05-13 decision (which kept Tax
                // Invoice on real values). The earlier reasoning — "both
                // printed documents in agreement with each other" — was
                // wrong: the two documents have different audiences (the
                // Tax Invoice is for FBR + buyer's Annexure-A, the Bill
                // is for the warehouse + delivery), and they SHOULD
                // diverge when the operator runs the §8B optimization.
                //
                // Dual-book (2026-07-15): the Tax Invoice is the FBR-aligned
                // document, so it groups + renders by the EFFECTIVE item type /
                // HS Code / UOM — the reclassification the tax consultant filed
                // in Invoice mode (overlay) — falling back to the bill row when
                // no overlay exists. Numeric fields already read the overlay
                // (Adjusted* ?? base). The customer-facing Bill print
                // (GetPrintBillAsync) still renders the bill row verbatim, so
                // the delivery document keeps the operator's declared type.
                Items = inv.GroupTaxInvoiceByItemType
                    ? inv.Items
                        .GroupBy(ii => new
                        {
                            ItemTypeName = ii.Adjustment?.AdjustedItemTypeName ?? ii.ItemTypeName,
                            ItemTypeId = ii.Adjustment?.AdjustedItemTypeId ?? ii.ItemTypeId,
                            ii.SroScheduleNo,
                            ii.SroItemSerialNo,
                            HSCode = ii.Adjustment?.AdjustedHSCode ?? ii.HSCode,
                            SaleType = ii.Adjustment?.AdjustedSaleType ?? ii.SaleType,
                            UOM = TaxInvoiceGrouping.Uom(ii, string.IsNullOrWhiteSpace(inv.FbrIRN) && inv.FbrSubmittedAt == null),
                            ii.RateId,
                            Singleton = !(ii.Adjustment?.AdjustedItemTypeId ?? ii.ItemTypeId).HasValue || string.IsNullOrWhiteSpace(ii.Adjustment?.AdjustedItemTypeName ?? ii.ItemTypeName) ? ii.Id : 0
                        })
                        .Select(g =>
                        {
                            var totalQty = g.Sum(ii =>
                                ii.Adjustment?.AdjustedQuantity ?? ii.Quantity);
                            var totalValue = g.Sum(EffectivePrintLineTotal);
                            var gstAmt = Math.Round(totalValue * inv.GSTRate / 100, 2);
                            return AddPrintChoices(new PrintTaxItemDto
                            {
                                ItemTypeName = g.Key.ItemTypeName,
                                Quantity = totalQty,
                                UnitPrice = totalQty != 0 ? Math.Round(totalValue / totalQty, 2) : 0m,
                                UOM = g.Key.UOM,
                                Description = g.Key.ItemTypeName,
                                ValueExclTax = totalValue,
                                GSTRate = inv.GSTRate,
                                GSTAmount = gstAmt,
                                TotalInclTax = totalValue + gstAmt,
                                // All rows in a group share an (effective)
                                // ItemTypeName, which drives the HSCode at
                                // write-time, so they should all carry the same
                                // code. Pick the first non-empty effective value
                                // defensively in case a legacy row was blank.
                                HSCode = g.Select(x => x.Adjustment?.AdjustedHSCode ?? x.HSCode)
                                          .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                            }, g, inv.GSTRate);
                        }).ToList()
                    : inv.Items.Select(ii =>
                        {
                            var lineTotal = EffectivePrintLineTotal(ii);
                            var qty = ii.Adjustment?.AdjustedQuantity ?? ii.Quantity;
                            var gstAmt = Math.Round(lineTotal * inv.GSTRate / 100, 2);
                            return AddPrintChoices(new PrintTaxItemDto
                            {
                                ItemTypeName = ii.Adjustment?.AdjustedItemTypeName ?? ii.ItemTypeName,
                                Quantity = qty,
                                UnitPrice = qty != 0 ? Math.Round(lineTotal / qty, 2) : 0m,
                                UOM = TaxInvoiceGrouping.Uom(ii, string.IsNullOrWhiteSpace(inv.FbrIRN) && inv.FbrSubmittedAt == null),
                                Description = ii.Description,
                                ValueExclTax = lineTotal,
                                GSTRate = inv.GSTRate,
                                GSTAmount = gstAmt,
                                TotalInclTax = lineTotal + gstAmt,
                                HSCode = ii.Adjustment?.AdjustedHSCode ?? ii.HSCode
                            }, new[] { ii }, inv.GSTRate);
                        }).ToList(),

                // The BILL's own view of the same invoice (2026-09-16), for a
                // Sales Tax Invoice template that must show what the customer
                // was billed rather than what was filed: grouped by the bill's
                // item type, summing the bill's quantity and line total, with
                // NO overlay applied anywhere. The commercial item type usually
                // carries no HS code, which is exactly why this cannot be
                // derived from Items above.
                //
                // The saved layout applies to both template loops. Unclassified
                // lines and incompatible units or tax classifications stay separate.
                BillItems = inv.GroupTaxInvoiceByItemType
                    ? inv.Items
                        .GroupBy(ii => new { ii.ItemTypeId, ii.ItemTypeName, ii.UOM, ii.HSCode, ii.SaleType, ii.RateId, Singleton = !ii.ItemTypeId.HasValue || string.IsNullOrWhiteSpace(ii.ItemTypeName) ? ii.Id : 0 })
                        .Select(g =>
                        {
                            var totalQty = g.Sum(ii => ii.Quantity);
                            var totalValue = g.Sum(ii => ii.LineTotal);
                            var gstAmt = Math.Round(totalValue * inv.GSTRate / 100, 2);
                            return AddPrintChoices(new PrintTaxItemDto
                            {
                                ItemTypeName = g.Key.ItemTypeName,
                                Quantity = totalQty,
                                // 2dp: this is a printed money column, and the
                                // stored rate can now carry 12 (the exact-line-
                                // total edit). The value, not the rate, is what
                                // has to tie out on the page.
                                UnitPrice = totalQty != 0 ? Math.Round(totalValue / totalQty, 2) : 0m,
                                UOM = g.Select(x => x.UOM).FirstOrDefault(u => !string.IsNullOrWhiteSpace(u)) ?? "",
                                Description = g.Key.ItemTypeName,
                                ValueExclTax = totalValue,
                                GSTRate = inv.GSTRate,
                                GSTAmount = gstAmt,
                                TotalInclTax = totalValue + gstAmt,
                                HSCode = g.Select(x => x.HSCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                            }, g, inv.GSTRate);
                        }).ToList()
                    : inv.Items.Select(ii =>
                        {
                            var gstAmt = Math.Round(ii.LineTotal * inv.GSTRate / 100, 2);
                            return AddPrintChoices(new PrintTaxItemDto
                            {
                                ItemTypeName = ii.ItemTypeName,
                                Quantity = ii.Quantity,
                                UnitPrice = ii.Quantity != 0 ? Math.Round(ii.LineTotal / ii.Quantity, 2) : 0m,
                                UOM = ii.UOM,
                                Description = ii.Description,
                                ValueExclTax = ii.LineTotal,
                                GSTRate = inv.GSTRate,
                                GSTAmount = gstAmt,
                                TotalInclTax = ii.LineTotal + gstAmt,
                                HSCode = ii.HSCode
                            }, new[] { ii }, inv.GSTRate);
                        }).ToList()
            };
            // Rows saved against an older bill (a direct bill edit after the consultant's save) are not
            // printed: the invoice shows the current lines until the consultant reviews again.
            if (inv.TaxFilingRowsJson != null && !TaxFilingProjection.IsStale(inv))
            {
                var filing = TaxFilingProjection.Plan(inv)!;
                var lines = TaxFilingProjection.Lines(inv);
                var taxes = FurtherTaxCalculator.Allocate(inv.GSTAmount, lines.Select(i =>
                    string.Equals(i.SaleType, "3rd Schedule Goods", StringComparison.OrdinalIgnoreCase)
                        ? i.FixedNotifiedValueOrRetailPrice ?? 0m : i.LineTotal).ToArray());
                result.Items = lines.Select((i, n) => new PrintTaxItemDto
                {
                    ItemTypeName = i.ItemTypeName,
                    Description = i.Description,
                    HSCode = i.HSCode,
                    UOM = i.UOM,
                    Quantity = i.Quantity,
                    UnitPrice = Math.Round(i.UnitPrice, 12),
                    ValueExclTax = i.LineTotal,
                    GSTRate = inv.GSTRate,
                    GSTAmount = taxes[n],
                    TotalInclTax = i.LineTotal + taxes[n],
                    InvoiceItemTypeName = i.ItemTypeName,
                    InvoiceUom = i.UOM,
                    InvoiceQuantity = i.Quantity,
                    InvoiceUnitPrice = Math.Round(i.UnitPrice, 12),
                    InvoiceValueExclTax = i.LineTotal,
                    InvoiceGstAmount = taxes[n],
                    InvoiceTotalInclTax = i.LineTotal + taxes[n],
                    BillQuantity = inv.Items.Where(s => filing.Rows[n].SourceLineIds.Contains(s.Id)).Sum(s => s.Quantity),
                    BillItemTypeName = string.Join(" / ", inv.Items.Where(s => filing.Rows[n].SourceLineIds.Contains(s.Id)).Select(s => s.ItemTypeName).Distinct()),
                    BillUom = string.Join(" / ", inv.Items.Where(s => filing.Rows[n].SourceLineIds.Contains(s.Id)).Select(s => s.UOM).Distinct())
                }).ToList();
            }
            else ReconcilePrintTaxes(result.Items, inv.GSTRate);
            if (inv.Company?.TaxInvoiceUseOriginalBillLines == true)
            {
                var filedHsByLine = TaxFilingProjection.HsCodeByLine(inv);
                result.Items = inv.Items.Select(ii => PrintItemChoices.Apply(new PrintTaxItemDto
                {
                    ItemTypeName = ii.ItemTypeName,
                    Description = ii.Description,
                    Quantity = ii.Quantity,
                    UnitPrice = ii.UnitPrice,
                    // The line stays the bill's own; only its code follows the consultant's classification (empty until classified).
                    UOM = ii.UOM,
                    HSCode = filedHsByLine.TryGetValue(ii.Id, out var filedCode) && !string.IsNullOrWhiteSpace(filedCode) ? filedCode : ii.Adjustment?.AdjustedHSCode ?? ii.HSCode,
                    ValueExclTax = ii.LineTotal,
                    GSTRate = inv.GSTRate,
                    GSTAmount = Math.Round(ii.LineTotal * inv.GSTRate / 100, 2),
                    TotalInclTax = ii.LineTotal + Math.Round(ii.LineTotal * inv.GSTRate / 100, 2)
                }, new[] { new PrintItemSource(ii.Quantity, ii.Quantity, ii.ItemTypeName, ii.ItemTypeName, ii.UOM, ii.UOM, ii.LineTotal) }, inv.GSTRate)).ToList();
                result.BillItems = result.Items;
                ReconcilePrintTaxes(result.Items, inv.GSTRate);
            }
            ReconcilePrintTaxes(result.BillItems, inv.GSTRate);
            return result;
        }

        /// <summary>
        /// Legacy helper retained for any external caller — Tax Invoice
        /// rendering as of 2026-05-13 no longer applies the overlay
        /// (operator policy: printed docs always reflect real bill qty;
        /// only the FBR digital payload sent to PRAL uses the
        /// optimization overlay). Kept private so nothing else picks
        /// it up.
        /// </summary>
        private static InvoiceItem ApplyOverlayForPrint(InvoiceItem ii)
        {
            if (ii.Adjustment == null) return ii;
            var a = ii.Adjustment;
            return new InvoiceItem
            {
                Id = ii.Id,
                InvoiceId = ii.InvoiceId,
                DeliveryItemId = ii.DeliveryItemId,
                ItemTypeId = ii.ItemTypeId,
                ItemTypeName = ii.ItemTypeName,
                Description = ii.Description,
                Quantity = a.AdjustedQuantity ?? ii.Quantity,
                UOM = ii.UOM,
                UnitPrice = a.AdjustedUnitPrice ?? ii.UnitPrice,
                LineTotal = a.AdjustedLineTotal ?? ii.LineTotal,
                HSCode = ii.HSCode,
                FbrUOMId = ii.FbrUOMId,
                SaleType = ii.SaleType,
                RateId = ii.RateId,
                FixedNotifiedValueOrRetailPrice = ii.FixedNotifiedValueOrRetailPrice,
                SroScheduleNo = ii.SroScheduleNo,
                SroItemSerialNo = ii.SroItemSerialNo,
                ItemType = ii.ItemType,
            };
        }

        public async Task<int> GetTotalCountAsync()
        {
            return await _invoiceRepo.GetTotalCountAsync();
        }

        public async Task<int> GetCountByCompanyAsync(int companyId)
        {
            return await _invoiceRepo.GetCountByCompanyAsync(companyId);
        }

        public async Task<List<AwaitingPurchaseInvoiceDto>> GetAwaitingPurchaseAsync(int companyId)
        {
            // A bill qualifies for the "Purchase Against Sale Bill" picker if:
            //   • not yet submitted to FBR (still mutable)
            //   • EVERY line on it has an ItemTypeId set (so grouping works)
            //   • at least one line has empty HSCode (= needs procurement)
            //   • that line still has remaining qty (sold − already procured)
            //
            // Bills with mixed-classification lines (some with ItemTypeId,
            // some without) are excluded — operator must classify all
            // lines first so the procurement form can show clean groups.

            // Sum of "already procured" qty per InvoiceItem, computed from
            // the join table.
            var procuredPerItem = _context.PurchaseItemSourceLines
                .Join(_context.PurchaseItems,
                      psl => psl.PurchaseItemId,
                      pi => pi.Id,
                      (psl, pi) => new { psl.InvoiceItemId, pi.Quantity });

            // We need raw item rows to compute the per-bill qualification
            // server-side. EF will translate the LINQ to a single query.
            var rawLines = await (
                from i in _context.Invoices
                join ii in _context.InvoiceItems on i.Id equals ii.InvoiceId
                where i.CompanyId == companyId
                   && i.FbrStatus != "Submitted"
                   && !i.IsDemo
                   && !i.IsCancelled
                   // Notes are reversals — nothing to procure against them.
                   && i.DocumentType != 9 && i.DocumentType != 10
                select new
                {
                    i.Id,
                    i.InvoiceNumber,
                    i.Date,
                    i.ClientId,
                    ClientName = i.Client.Name,
                    InvoiceItemId = ii.Id,
                    ii.HSCode,
                    ii.ItemTypeId,
                    SoldQty = ii.Quantity,
                    PurchasedQty = procuredPerItem
                        .Where(p => p.InvoiceItemId == ii.Id)
                        .Sum(p => (int?)p.Quantity) ?? 0,
                }).ToListAsync();

            var grouped = rawLines.GroupBy(x => new
            {
                x.Id,
                x.InvoiceNumber,
                x.Date,
                x.ClientId,
                x.ClientName
            });

            var result = new List<AwaitingPurchaseInvoiceDto>();
            foreach (var bill in grouped)
            {
                var lines = bill.ToList();
                // Every line must have ItemTypeId — bills with stragglers
                // are filtered out per the user's rule ("if no item type
                // is selected on bill, that bill doesn't show").
                if (lines.Any(l => l.ItemTypeId == null)) continue;

                var awaiting = lines
                    .Where(l => string.IsNullOrWhiteSpace(l.HSCode)
                             && (l.SoldQty - l.PurchasedQty) > 0)
                    .ToList();
                if (awaiting.Count == 0) continue;

                result.Add(new AwaitingPurchaseInvoiceDto
                {
                    InvoiceId = bill.Key.Id,
                    InvoiceNumber = bill.Key.InvoiceNumber,
                    Date = bill.Key.Date,
                    ClientId = bill.Key.ClientId,
                    ClientName = bill.Key.ClientName,
                    LinesAwaiting = awaiting.Count,
                    TotalQtyRemaining = awaiting.Sum(l => l.SoldQty - l.PurchasedQty),
                });
            }
            return result.OrderByDescending(x => x.Date)
                         .ThenByDescending(x => x.InvoiceNumber)
                         .ToList();
        }

        public async Task<PurchaseTemplateDto?> GetPurchaseTemplateAsync(int invoiceId)
        {
            var invoice = await _context.Invoices
                .Include(i => i.Client)
                .Include(i => i.Items)
                    .ThenInclude(ii => ii.ItemType)
                .FirstOrDefaultAsync(i => i.Id == invoiceId);
            if (invoice == null) return null;

            var lineIds = invoice.Items.Select(x => x.Id).ToList();

            // Pre-compute already-procured qty per InvoiceItem in one query.
            var procuredMap = await _context.PurchaseItemSourceLines
                .Where(psl => lineIds.Contains(psl.InvoiceItemId))
                .Join(_context.PurchaseItems,
                      psl => psl.PurchaseItemId,
                      pi => pi.Id,
                      (psl, pi) => new { psl.InvoiceItemId, pi.Quantity })
                .GroupBy(x => x.InvoiceItemId)
                .Select(g => new { InvoiceItemId = g.Key, Total = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.InvoiceItemId, x => x.Total);

            // Group HSCode-empty lines by ItemTypeId. Lines without
            // ItemTypeId would have disqualified the bill at picker
            // level, so we shouldn't see any here — but defensively skip.
            var groups = invoice.Items
                .Where(ii => string.IsNullOrWhiteSpace(ii.HSCode) && ii.ItemTypeId.HasValue)
                .GroupBy(ii => ii.ItemTypeId!.Value)
                .Select(g =>
                {
                    var sample = g.First();
                    var soldQty = g.Sum(x => x.Quantity);
                    var procuredQty = g.Sum(x => procuredMap.GetValueOrDefault(x.Id));
                    var remaining = soldQty - procuredQty;
                    var firstDesc = g.First().Description;
                    var moreCount = g.Count() - 1;
                    return new PurchaseTemplateLineDto
                    {
                        ItemTypeId = g.Key,
                        ItemTypeName = sample.ItemType?.Name ?? sample.ItemTypeName,
                        InvoiceItemIds = g.Select(x => x.Id).ToList(),
                        LineCount = g.Count(),
                        Description = moreCount > 0
                            ? $"{firstDesc} (+ {moreCount} more)"
                            : firstDesc,
                        SoldQty = soldQty,
                        PurchasedQty = procuredQty,
                        RemainingQty = remaining,
                        SaleUom = g.GroupBy(x => x.UOM)
                            .OrderByDescending(g2 => g2.Count())
                            .Select(g2 => g2.Key)
                            .FirstOrDefault(),
                        AvgSaleUnitPrice = g.Average(x => x.UnitPrice),
                    };
                })
                .Where(line => line.RemainingQty > 0)
                .OrderBy(line => line.ItemTypeName)
                .ToList();

            return new PurchaseTemplateDto
            {
                InvoiceId = invoice.Id,
                InvoiceNumber = invoice.InvoiceNumber,
                Date = invoice.Date,
                ClientId = invoice.ClientId,
                ClientName = invoice.Client?.Name ?? "",
                Items = groups,
            };
        }

        public async Task<ItemRateHistoryResultDto> GetItemRateHistoryAsync(
            int companyId, int page, int pageSize,
            int? itemTypeId, string? search,
            int? clientId, DateTime? dateFrom, DateTime? dateTo)
        {
            // Flat InvoiceItem projection scoped to one company. We project
            // to the row DTO directly so EF translates the whole thing into
            // a single SQL query — no in-memory filtering.
            //
            // Demo bills (IsDemo=true, generated by the FBR Sandbox tab) are
            // EXCLUDED — they're synthetic rates that don't reflect what the
            // user actually charged a real customer, so leaving them in
            // would skew the avg/min/max summary band and mislead quoting.
            var q = _context.InvoiceItems
                // Debit/Credit Note lines are RETURNS — excluding them keeps
                // rate suggestions based on actual sales only.
                .Where(ii => ii.Invoice.CompanyId == companyId && !ii.Invoice.IsDemo && !ii.Invoice.IsCancelled
                          && ii.Invoice.DocumentType != 9 && ii.Invoice.DocumentType != 10);

            if (itemTypeId.HasValue && itemTypeId.Value > 0)
            {
                q = q.Where(ii => ii.ItemTypeId == itemTypeId.Value);
            }
            else if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.ToLower();
                q = q.Where(ii =>
                    ii.Description.ToLower().Contains(term) ||
                    (ii.ItemType != null && ii.ItemType.Name.ToLower().Contains(term)));
            }

            if (clientId.HasValue && clientId.Value > 0)
                q = q.Where(ii => ii.Invoice.ClientId == clientId.Value);
            if (dateFrom.HasValue)
                q = q.Where(ii => ii.Invoice.Date >= dateFrom.Value);
            if (dateTo.HasValue)
                q = q.Where(ii => ii.Invoice.Date <= dateTo.Value);

            var totalCount = await q.CountAsync();

            // Compute summary band over the FULL filtered set (not the page).
            // Avg/Min/Max sit in the result header so the operator sees the
            // rate range without paging through. EF will SUM/MIN/MAX server-side.
            decimal? avg = null, min = null, max = null;
            if (totalCount > 0)
            {
                avg = await q.AverageAsync(ii => ii.UnitPrice);
                min = await q.MinAsync(ii => ii.UnitPrice);
                max = await q.MaxAsync(ii => ii.UnitPrice);
            }

            var rows = await q
                .OrderByDescending(ii => ii.Invoice.Date)
                .ThenByDescending(ii => ii.Invoice.InvoiceNumber)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(ii => new ItemRateHistoryRowDto
                {
                    InvoiceItemId = ii.Id,
                    InvoiceId = ii.InvoiceId,
                    InvoiceNumber = ii.Invoice.InvoiceNumber,
                    Date = ii.Invoice.Date,
                    ClientId = ii.Invoice.ClientId,
                    ClientName = ii.Invoice.Client.Name,
                    ItemTypeId = ii.ItemTypeId,
                    ItemTypeName = ii.ItemType != null ? ii.ItemType.Name : ii.ItemTypeName,
                    Description = ii.Description,
                    Quantity = ii.Quantity,
                    UOM = ii.UOM,
                    UnitPrice = ii.UnitPrice,
                    LineTotal = ii.LineTotal
                })
                .ToListAsync();

            return new ItemRateHistoryResultDto
            {
                Items = rows,
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
                AvgUnitPrice = avg,
                MinUnitPrice = min,
                MaxUnitPrice = max
            };
        }

        public Task<List<LastRateDto>> GetLastRatesForChallanAsync(int companyId, int challanId)
            => MyApp.Api.Services.Queries.ChallanLastRateQuery.ExecuteAsync(_context, companyId, challanId);
    }
}
