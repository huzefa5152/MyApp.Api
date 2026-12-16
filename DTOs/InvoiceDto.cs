namespace MyApp.Api.DTOs
{
    /// <summary>
    /// One billed line and how much of it is still to be delivered. Powers the
    /// "Create Delivery Challan" dialog on a bill.
    /// </summary>
    public class InvoiceChallanLineDto
    {
        public int InvoiceItemId { get; set; }
        public int? ItemTypeId { get; set; }
        public int? NonInventoryItemId { get; set; }
        public string Description { get; set; } = "";
        public string Unit { get; set; } = "";

        /// <summary>Quantity on the bill.</summary>
        public decimal BilledQuantity { get; set; }

        /// <summary>Already covered by challans raised from this bill.</summary>
        public decimal DeliveredQuantity { get; set; }

        /// <summary>Billed minus delivered, floored at zero.</summary>
        public decimal RemainingQuantity { get; set; }
    }

    /// <summary>
    /// What the dialog needs to open: the bill's lines with their remaining
    /// quantities, and the challans already raised against it.
    /// </summary>
    public class InvoiceChallanPlanDto
    {
        public int InvoiceId { get; set; }
        public int InvoiceNumber { get; set; }
        public string ClientName { get; set; } = "";
        public List<InvoiceChallanLineDto> Lines { get; set; } = new();

        /// <summary>Challan numbers already raised from this bill.</summary>
        public List<int> ExistingChallanNumbers { get; set; } = new();

        /// <summary>True when every line is fully delivered — the button hides.</summary>
        public bool FullyDelivered { get; set; }
    }

    /// <summary>One line to put on the challan being created.</summary>
    public class DeliverInvoiceLineDto
    {
        public int InvoiceItemId { get; set; }
        public decimal Quantity { get; set; }
    }

    /// <summary>
    /// Create a delivery challan covering some or all of a bill's remaining
    /// quantity. An EMPTY line list means "everything still outstanding", which
    /// is the one-click case; otherwise only the lines given are delivered, at
    /// the quantities given. Mirrors CreateChallanFromOrderDto.
    /// </summary>
    public class CreateChallanFromInvoiceDto
    {
        public DateTime? DeliveryDate { get; set; }

        /// <summary>Delivery site; falls through to the challan as-is.</summary>
        public string? Site { get; set; }

        public List<DeliverInvoiceLineDto>? Lines { get; set; }
    }

    public class InvoiceDto
    {
        public int Id { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public string CompanyName { get; set; } = "";
        public int? DivisionId { get; set; }
        public string? DivisionName { get; set; }
        public int ClientId { get; set; }
        public string ClientName { get; set; } = "";
        public decimal Subtotal { get; set; }
        public bool AllowNonFbrBills { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public string AmountInWords { get; set; } = "";
        public string? PaymentTerms { get; set; }

        // ── Withholding tax (income-tax, Manager.io parity) ──
        // Input on create/update AND echoed on read. Rate non-null → % mode
        // (amount derived on gross); rate null & amount > 0 → fixed-amount mode.
        // WHT reduces BalanceDue (= GrandTotal − WithholdingTaxAmount − AmountPaid)
        // but never GrandTotal/GSTAmount or the FBR payload.
        public decimal? WithholdingTaxRate { get; set; }

        // -- Advance income tax collected from the buyer (236G / 236H) --
        // Optional. The section plus whether the buyer is on FBR's Active
        // Taxpayer List picks the rate (Helpers/AdvanceTaxRates); the amount
        // is charged on the total INCLUDING sales tax and ADDS to what is
        // collectible. Both empty means no advance tax.
        public string? AdvanceTaxSection { get; set; }
        public bool? AdvanceTaxFilerActive { get; set; }

        /// <summary>Server-computed rate, stored so a bill keeps the rate it
        /// was issued at when the published rates change.</summary>
        public decimal? AdvanceTaxRate { get; set; }
        public decimal AdvanceTaxAmount { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage, or null when none
        /// applies. Unlike the two income taxes this one is part of the supply's
        /// tax, so it sits INSIDE GrandTotal.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Derived: subtotal x rate / 100 (Helpers/FurtherTaxCalculator).</summary>
        public decimal FurtherTaxAmount { get; set; }

        // ── Payments / Receipts (design §11.5) ──
        // DueDate is operator-set; AmountPaid is synced by the receipt flow;
        // BalanceDue/PaymentStatus/DaysOverdue are derived at read time so
        // "Overdue" stays correct without a write. PaymentStatus is one of
        // "Unpaid" | "PartiallyPaid" | "Paid" | "Overdue".
        public DateTime? DueDate { get; set; }
        public decimal AmountPaid { get; set; }
        public decimal BalanceDue { get; set; }
        public string PaymentStatus { get; set; } = "Unpaid";
        public int DaysOverdue { get; set; }

        public int? DocumentType { get; set; }
        public string? PaymentMode { get; set; }
        public string? FbrInvoiceNumber { get; set; }
        public string? FbrIRN { get; set; }
        public string? FbrStatus { get; set; }
        public DateTime? FbrSubmittedAt { get; set; }
        public bool FbrFiledManually { get; set; }
        public string? FbrErrorMessage { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool IsEditable { get; set; }
        /// <summary>
        /// True when this is the LATEST (highest-numbered) bill for its
        /// company — only the latest bill can be deleted. Earlier bills
        /// must be edited instead to keep the numbering sequence gap-free.
        /// </summary>
        public bool IsLatest { get; set; }
        /// <summary>
        /// When true, the bulk Validate All / Submit All buttons skip this
        /// bill. Per-bill Validate / Submit remain available — the toggle
        /// is strictly about bulk opt-out.
        /// </summary>
        public bool IsFbrExcluded { get; set; }

        /// <summary>
        /// True for a document brought in by an import rather than issued here.
        /// It carries totals but NO line items, so anything that recomputes a
        /// total from its items would zero it -- which is why editing one is
        /// refused, and why the view must show the stored figures.
        /// </summary>
        public bool IsMigrated { get; set; }

        /// <summary>
        /// Total quantity on this bill still not covered by a challan raised
        /// from it. Zero means every line is delivered, which is when the
        /// "Create Delivery Challan" action disappears from the card and the
        /// table. A quantity rather than a flag, so a PARTIALLY delivered bill
        /// still offers the action for what is left.
        /// </summary>
        public decimal ChallanRemainingQuantity { get; set; }

        /// <summary>
        /// What this bill sold, gathered by HS code -- one entry per distinct
        /// code with the quantity and the money against it.
        ///
        /// On the list, so a card can say which codes a document covers without
        /// opening it. Filled by a single batched query for the whole page, not
        /// per row. Empty for a migrated document, which has no line items, and
        /// lines carrying no code are gathered under an empty one rather than
        /// dropped -- an unclassified line is exactly what the operator needs
        /// to see.
        /// </summary>
        public List<InvoiceHsSummaryDto> HsBreakdown { get; set; } = new();

        /// <summary>
        /// The reference the document had in the books it came from ("AA-51").
        /// That, not our invoice number, is what the operator recognises: an
        /// imported document is numbered from a reserved band precisely so it
        /// does not spend the company's own sequence.
        /// </summary>
        public string? MigratedReference { get; set; }
        /// <summary>
        /// True when this bill has been voided/cancelled. The bill keeps its
        /// number (no gap) but is excluded from KPIs and can no longer be
        /// edited or sent to FBR. The UI shows a "Cancelled" badge and hides
        /// the edit / FBR / void actions.
        /// </summary>
        public bool IsCancelled { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancelReason { get; set; }

        // Cancelled at the FBR portal (their 72-hour window). NOT a void: the
        // bill stays visible and keeps its number and IRN, but stops counting
        // as a sale. Null = still filed.
        public DateTime? FbrCancelledAt { get; set; }
        public string? FbrCancelledReason { get; set; }

        // True when a live Credit Note reverses this bill IN FULL. Drives the
        // "reversed" marker, and is why the bill drops out of the Sales Report.
        public bool IsFullyReversed { get; set; }

        // ── Credit / Debit Note linkage (2026-07-01) ─────────────────────
        /// <summary>Local id of the original invoice this note reverses/adjusts (null for ordinary sale invoices).</summary>
        public int? OriginalInvoiceId { get; set; }
        /// <summary>Local id of the invoice this delta bill supplements (post-correction flow); null for ordinary bills.</summary>
        public int? SupplementsInvoiceId { get; set; }
        /// <summary>True when a LIVE (non-cancelled) supplementary delta bill already exists against this invoice — the UI hides the Correct action so no duplicate correction is created.</summary>
        public bool HasSupplement { get; set; }
        /// <summary>Human-facing bill number of the original invoice (for the "against #123" line). Null for ordinary invoices.</summary>
        public int? OriginalInvoiceNumber { get; set; }
        /// <summary>The original invoice's FBR IRN this note references (sent to FBR as invoiceRefNo).</summary>
        public string? OriginalInvoiceRefIRN { get; set; }
        /// <summary>FBR reason for the note.</summary>
        public string? NoteReason { get; set; }
        /// <summary>Remarks (required by FBR when reason is "Others").</summary>
        public string? NoteReasonRemarks { get; set; }
        /// <summary>Notes only: whether this note moves inventory (Credit Note → IN, Debit Note → OUT). Null on sale invoices.</summary>
        public bool? NoteAffectsStock { get; set; }
        /// <summary>Per-invoice print grouping (null = legacy default). See Invoice model. Independent per document.</summary>
        public bool? PrintGroupBillByItemType { get; set; }
        public bool? PrintGroupTaxInvoiceByItemType { get; set; }
        /// <summary>
        /// If this invoice has a LIVE (non-cancelled) CREDIT NOTE (return /
        /// reversal) against it, that note's number in the credit-note
        /// sequence — the UI hides the Reverse action and shows "Reversed by
        /// CN #N". Null when none exists.
        /// </summary>
        public int? ReversedByCreditNoteNumber { get; set; }
        /// <summary>
        /// If this invoice has a LIVE DEBIT NOTE (upward adjustment) against
        /// it, that note's number in the debit-note sequence. Null when none.
        /// </summary>
        public int? AdjustedByDebitNoteNumber { get; set; }
        /// <summary>
        /// True when every item has HSCode + SaleType + UOM (either FbrUOMId or a non-empty UOM string),
        /// meaning the bill has enough data to be validated/submitted to FBR.
        /// </summary>
        public bool FbrReady { get; set; }
        /// <summary>
        /// Human-readable list of what's missing for FBR submission. Empty when FbrReady == true.
        /// </summary>
        public List<string> FbrMissing { get; set; } = new();

        /// <summary>
        /// Lines whose sales tax rate disagrees with the rate the company's own
        /// records say the goods came in at (Helpers/ImportedTaxRate). Filled by
        /// a batched pass on list and detail reads. <c>Enforce</c> marks
        /// unambiguous evidence — the kind create and edit refuse without a
        /// written reason; the rest is contradictory evidence to review.
        /// </summary>
        public List<TaxRateWarningDto> TaxRateWarnings { get; set; } = new();

        /// <summary>The operator's reason for charging a rate the records
        /// disagree with. Null when none was needed or given.</summary>
        public string? TaxRateOverrideReason { get; set; }
        /// <summary>
        /// Inventory Overlay only. True when the filing book exists but no
        /// longer sums to the bill it was reconciled against — i.e. the bill
        /// was edited after the consultant adjusted it, so the decomposition
        /// is out of date. <see cref="FbrReady"/> is forced false while this
        /// holds and FbrService blocks validate AND submit on the same test,
        /// so a stale filing cannot be sent from anywhere.
        ///
        /// Detected by comparing the two books' totals rather than by a
        /// version number or a hash: if they disagree, the adjustment is stale
        /// by definition, and no extra column can drift out of step with that.
        /// </summary>
        public bool FbrAdjustmentStale { get; set; }
        /// <summary>The subtotal the FILING book carries. Null when the
        /// document has no overlay. Shown beside the bill's own total so the
        /// operator can see both figures in the warning.</summary>
        public decimal? FbrAdjustedSubtotal { get; set; }
        /// <summary>
        /// Copy lineage — when this document was produced by the Copy action,
        /// the type and id of the document it was copied from. Null otherwise.
        /// </summary>
        public string? CopiedFromType { get; set; }
        public int? CopiedFromId { get; set; }

        public List<InvoiceItemDto> Items { get; set; } = new();
        public List<int> ChallanNumbers { get; set; } = new();
        // Header link to the source Sales Order (null = not order-linked). Lets the
        // bill-edit UI distinguish "SO-linked" from "plain standalone" for item add/remove.
        public int? SalesOrderId { get; set; }

        // Aggregated from the linked DeliveryChallans — bills don't
        // store these directly because a single bill can roll up
        // multiple challans, but the bill list / view UI wants to
        // show "PO 553, Indent A-12, Site Unit-2" at a glance.
        // Strings are joined with "; " when multiple distinct values
        // exist across the linked challans (rare in practice — most
        // bills cover one challan).
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }
        public string? IndentNo { get; set; }
        public string? Site { get; set; }
    }

    public class InvoiceItemDto
    {
        public int Id { get; set; }
        public int? DeliveryItemId { get; set; }
        /// <summary>FK to ItemType (FBR catalog entry) driving HS/UOM/Sale Type on this line.</summary>
        public int? ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        /// <summary>FK to a per-company NonInventoryItem (GL-account shortcut). Mutually exclusive with ItemTypeId.</summary>
        public int? NonInventoryItemId { get; set; }
        /// <summary>Display name of the linked NonInventoryItem (read-only projection).</summary>
        public string? NonInventoryItemName { get; set; }
        /// <summary>Per-line GL income account this line posts to (design §3.3);
        /// null = derived at post time. Shown in the bill/invoice form's Account
        /// column when GL posting is on.</summary>
        public int? AccountId { get; set; }
        public string? AccountName { get; set; }
        public string Description { get; set; } = "";
        // Decimal — see DeliveryItemDto.Quantity for the formatting contract.
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        public string? HSCode { get; set; }
        public bool KeepInStock { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>The SRO reference the line files under (FBR 0077 / 0078).</summary>
        public string? SroScheduleNo { get; set; }
        public string? SroItemSerialNo { get; set; }
        /// <summary>
        /// 3rd Schedule retail price (MRP × qty). Required when SaleType is
        /// "3rd Schedule Goods" to satisfy FBR error 0090.
        /// </summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
        /// <summary>What the line takes out of stock when that is not <see cref="Quantity"/>
        /// (a line priced from an amount). Null = the billed quantity.</summary>
        public decimal? StockQuantity { get; set; }
        /// <summary>
        /// Optional dual-book overlay (2026-05-11). When present, the
        /// frontend's Invoice-mode view should render the AdjustedXxx
        /// values as "current" while keeping the row above as the
        /// bill-mode source-of-truth. Bill print always uses the row
        /// directly; ignore this field there.
        /// </summary>
        public InvoiceItemAdjustmentDto? Adjustment { get; set; }
    }

    /// <summary>
    /// Wire-shape mirror of <c>Models.InvoiceItemAdjustment</c>. All
    /// adjusted fields are optional — NULL means "use the InvoiceItem
    /// value." Surfaced on every <see cref="InvoiceItemDto"/> when an
    /// overlay exists for that line.
    /// 2026-05-11: added.
    /// </summary>
    public class InvoiceItemAdjustmentDto
    {
        public int Id { get; set; }
        public decimal? AdjustedQuantity { get; set; }
        public decimal? AdjustedUnitPrice { get; set; }
        public decimal? AdjustedLineTotal { get; set; }
        public int? AdjustedItemTypeId { get; set; }
        public string? AdjustedItemTypeName { get; set; }
        public string? AdjustedDescription { get; set; }
        public string? AdjustedUOM { get; set; }
        public int? AdjustedFbrUOMId { get; set; }
        public string? AdjustedHSCode { get; set; }
        public string? AdjustedSaleType { get; set; }
        public string Reason { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public class CreateInvoiceDto
    {
        /// <summary>
        /// Set when the invoice was already filed by hand on FBR's portal: it is
        /// recorded as filed in the same save (needs invoices.fbr.reset).
        /// </summary>
        public ManualFbrFilingDto? ManualFbrFiling { get; set; }

        /// <summary>
        /// Why this bill charges a rate the company's own GD / opening stock
        /// records disagree with. Required to save such a bill; ignored when the
        /// rates agree. See Helpers/ImportedTaxRate.
        /// </summary>
        public string? TaxRateOverrideReason { get; set; }
        /// <summary>Optional Bill-print grouping for the new bill (true = grouped
        /// by item type; null/false = individual, the default). The Tax Invoice
        /// grouping is independent and set later on the Invoices tab.</summary>
        public bool? PrintGroupBillByItemType { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public int? DivisionId { get; set; }
        public int ClientId { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public string? PaymentTerms { get; set; }
        /// <summary>FBR document type: 4 = Sale Invoice (default), 9 = Debit Note, 10 = Credit Note.</summary>
        public int? DocumentType { get; set; }
        /// <summary>Optional payment mode (Cash / Credit / Bank Transfer / Cheque / Online).</summary>
        public string? PaymentMode { get; set; }
        public List<int> ChallanIds { get; set; } = new();
        /// <summary>Withholding-tax rate % (null = amount-mode or none). Reduces the customer's balance due; never sent to FBR.</summary>
        public decimal? WithholdingTaxRate { get; set; }

        // -- Advance income tax collected from the buyer (236G / 236H) --
        // Optional. The section plus whether the buyer is on FBR's Active
        // Taxpayer List picks the rate (Helpers/AdvanceTaxRates); the amount
        // is charged on the total INCLUDING sales tax and ADDS to what is
        // collectible. Both empty means no advance tax.
        public string? AdvanceTaxSection { get; set; }
        public bool? AdvanceTaxFilerActive { get; set; }
        /// <summary>WHT amount (PKR) — used directly in fixed-amount mode; recomputed from rate on gross in rate mode.</summary>
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage; null = none.
        /// The amount is derived from the subtotal, never taken from the caller.</summary>
        public decimal? FurtherTaxRate { get; set; }
        public List<CreateInvoiceItemDto> Items { get; set; } = new();
        public Dictionary<int, DateTime> PoDateUpdates { get; set; } = new();
        /// <summary>
        /// Customer PO for the bill. When null/blank the server prefills it from
        /// the linked Sales Order (CustomerPoNumber) or the source challan(s); a
        /// value entered on the form overrides that prefill.
        /// </summary>
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }
        /// <summary>
        /// Operator-chosen bill / invoice number. NULL (the default, and what
        /// the form sends in "Auto" mode) keeps the automatic per-company
        /// sequence. A value here is issued VERBATIM: if it is already in use
        /// the create fails with a plain message rather than quietly landing a
        /// different number than the one on the operator's screen.
        /// </summary>
        public int? InvoiceNumber { get; set; }
    }

    public class CreateInvoiceItemDto : INewItemTypeLine
    {
        public int DeliveryItemId { get; set; }
        public decimal UnitPrice { get; set; }
        public string? Description { get; set; }
        /// <summary>
        /// Optional ItemType (FBR catalog) link picked at bill time. Takes
        /// precedence over the challan line's inherited ItemType so the
        /// classification made on the bill form persists onto the invoice
        /// line (visible on the Invoices tab afterwards).
        /// </summary>
        public int? ItemTypeId { get; set; }
        /// <summary>
        /// A catalog item to make for this line when the invoice is saved
        /// (importer, 2026-10-28). Sent instead of <see cref="ItemTypeId"/>
        /// for an FBR HS code the company has no item for; the controller
        /// creates or adopts it inside the invoice's own transaction and
        /// fills ItemTypeId. Needs itemtypes.manage.create.
        /// </summary>
        public NewItemTypeDto? NewItemType { get; set; }
        /// <summary>Optional NonInventoryItem link (GL-account shortcut line). Mutually exclusive with ItemTypeId.</summary>
        public int? NonInventoryItemId { get; set; }
        /// <summary>Optional per-line GL income account override (design §4 step 1).
        /// Validated server-side against the bill's company CoA; a foreign/inactive
        /// id is dropped to null (engine derives).</summary>
        public int? AccountId { get; set; }
        /// <summary>Optional override of the delivery item's UOM (e.g. the FBR-matched UOM).</summary>
        public string? UOM { get; set; }
        public string? HSCode { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>3rd Schedule retail price (MRP × qty) — required for "3rd Schedule Goods" sale type.</summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
    }

    /// <summary>
    /// DTO for the "Create Bill Without Challan" flow. Mirrors
    /// <see cref="CreateInvoiceDto"/> but drops the ChallanIds requirement
    /// and lets the operator type each line directly. Used for FBR-only
    /// flows where no delivery challan was issued (service invoices,
    /// retail sales, ad-hoc billing).
    ///
    /// Bill numbering shares the regular sequence (not IsDemo) so it
    /// flows through the same Bills page, FBR Validate / Submit, and
    /// Item Rate History as challan-linked bills.
    /// </summary>
    /// <summary>
    /// "Already filed by hand on FBR's portal", chosen while creating an invoice
    /// (2026-10-29). Same effect as the reset valve's mode recordManual.
    /// </summary>
    public class ManualFbrFilingDto
    {
        /// <summary>The invoice number used on FBR's portal.</summary>
        public string PortalInvoiceNumber { get; set; } = "";
        /// <summary>HS codes on the invoice whose goods stay in stock.</summary>
        public List<string>? KeepInStockHsCodes { get; set; }
        public string? Reason { get; set; }
    }

    public class CreateStandaloneInvoiceDto
    {
        /// <summary>
        /// Set when the invoice was already filed by hand on FBR's portal: it is
        /// recorded as filed in the same save (needs invoices.fbr.reset).
        /// </summary>
        public ManualFbrFilingDto? ManualFbrFiling { get; set; }

        /// <summary>
        /// Why this bill charges a rate the company's own GD / opening stock
        /// records disagree with. Required to save such a bill; ignored when the
        /// rates agree. See Helpers/ImportedTaxRate.
        /// </summary>
        public string? TaxRateOverrideReason { get; set; }
        /// <summary>Optional Bill-print grouping for the new bill (true = grouped
        /// by item type; null/false = individual, the default). The Tax Invoice
        /// grouping is independent and set later on the Invoices tab.</summary>
        public bool? PrintGroupBillByItemType { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public int? DivisionId { get; set; }
        public int ClientId { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public string? PaymentTerms { get; set; }
        /// <summary>FBR document type: 4 = Sale Invoice (default), 9 = Debit Note, 10 = Credit Note.</summary>
        public int? DocumentType { get; set; }
        /// <summary>Optional payment mode (Cash / Credit / Bank Transfer / Cheque / Online).</summary>
        public string? PaymentMode { get; set; }
        /// <summary>
        /// FBR scenario code (SN001 / SN002 / SN008 / SN026 / SN027 / SN028 / etc).
        /// When set, the server prepends "[SNxxx] " to PaymentTerms so that
        /// FbrService routes the bill to the correct scenarioId at submit time.
        /// Optional — bills without a scenario tag rely on auto-detection from
        /// items.
        /// </summary>
        public string? ScenarioId { get; set; }
        /// <summary>
        /// Optional Sales Order this bill fulfils. Company-validated server-side
        /// (never trusted). When set, the bill's PO prefills from the order's
        /// CustomerPoNumber/Date unless <see cref="PoNumber"/> is supplied.
        /// </summary>
        public int? SalesOrderId { get; set; }
        /// <summary>Customer PO for the bill — manual entry, or prefilled from the linked order.</summary>
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }
        public decimal? WithholdingTaxRate { get; set; }

        // -- Advance income tax collected from the buyer (236G / 236H) --
        // Optional. The section plus whether the buyer is on FBR's Active
        // Taxpayer List picks the rate (Helpers/AdvanceTaxRates); the amount
        // is charged on the total INCLUDING sales tax and ADDS to what is
        // collectible. Both empty means no advance tax.
        public string? AdvanceTaxSection { get; set; }
        public bool? AdvanceTaxFilerActive { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage; null = none.
        /// The amount is derived from the subtotal, never taken from the caller.</summary>
        public decimal? FurtherTaxRate { get; set; }

        /// <summary>
        /// Operator-chosen bill / invoice number. NULL (the default, and what
        /// the form sends in "Auto" mode) keeps the automatic per-company
        /// sequence. A value here is issued VERBATIM: if it is already in use
        /// the create fails with a plain message rather than quietly landing a
        /// different number than the one on the operator's screen.
        /// </summary>
        public int? InvoiceNumber { get; set; }
        public List<CreateStandaloneInvoiceItemDto> Items { get; set; } = new();
    }

    public class CreateStandaloneInvoiceItemDto : INewItemTypeLine
    {
        /// <summary>Free-text item description (typed by operator or picked from autocomplete).</summary>
        public string Description { get; set; } = "";
        /// <summary>Quantity. Server-side decimal-quantity validation applies based on the picked UOM.</summary>
        public decimal Quantity { get; set; }
        /// <summary>Unit of measure (e.g. "Pcs", "KG"). Either typed or inherited from the picked ItemType.</summary>
        public string? UOM { get; set; }
        public decimal UnitPrice { get; set; }
        /// <summary>Optional ItemType (FBR catalog) link — when set, server re-derives HS / UOM / SaleType / FbrUOMId from the catalog.</summary>
        public int? ItemTypeId { get; set; }
        /// <summary>
        /// A catalog item to make for this line when the invoice is saved
        /// (importer, 2026-10-28). Sent instead of <see cref="ItemTypeId"/>
        /// for an FBR HS code the company has no item for; the controller
        /// creates or adopts it inside the invoice's own transaction and
        /// fills ItemTypeId. Needs itemtypes.manage.create.
        /// </summary>
        public NewItemTypeDto? NewItemType { get; set; }
        /// <summary>Optional NonInventoryItem link (GL-account shortcut line, no stock/FBR). Mutually exclusive with ItemTypeId.</summary>
        public int? NonInventoryItemId { get; set; }
        /// <summary>Optional per-line GL income account override (design §4 step 1).</summary>
        public int? AccountId { get; set; }
        public string? HSCode { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>3rd Schedule retail price (MRP × qty) — required for SN008 / SN027.</summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
        /// <summary>
        /// The quantity the line's amount buys from stock, when the line was
        /// priced from an amount and the billed quantity is its whole-number
        /// rounding. Must be within one unit of Quantity. Omit it and the
        /// billed quantity leaves stock.
        /// </summary>
        public decimal? StockQuantity { get; set; }
        /// <summary>SRO Schedule reference — required for non-18 % rates (SN028, FBR rule 0077).</summary>
        public string? SroScheduleNo { get; set; }
        /// <summary>Serial number within the referenced SRO/Schedule — required when SroScheduleNo is set (FBR rule 0078).</summary>
        public string? SroItemSerialNo { get; set; }
    }

    /// <summary>
    /// What the bill-create forms need to offer "Auto" numbering, and — when
    /// <c>check</c> is supplied — whether one hand-typed number is free.
    ///
    /// The availability answer is ADVISORY: it is read outside the per-company
    /// allocation lock, so a number that reads free here can still be taken by
    /// the time the bill is saved. The create path re-checks under the lock and
    /// the UNIQUE (CompanyId, NoteKind, InvoiceNumber) index is the backstop —
    /// this exists so the operator is told BEFORE they fill in a whole bill.
    /// </summary>
    public class NextInvoiceNumberDto
    {
        /// <summary>The number an Auto bill would be issued under right now.</summary>
        public int NextNumber { get; set; }

        /// <summary>The company's invoice-number prefix, if it has one.</summary>
        public string? Prefix { get; set; }

        /// <summary>Prefix + <see cref="NextNumber"/> — what the document will print.</summary>
        public string FormattedNext { get; set; } = "";

        /// <summary>
        /// False when the company has no StartingInvoiceNumber, which is the one
        /// case where creating a bill fails before it starts. The form says so
        /// rather than offering a meaningless "next number".
        /// </summary>
        public bool StartingNumberSet { get; set; }

        /// <summary>Highest number a custom entry may take (the demo range starts above it).</summary>
        public int MaxAllowed { get; set; }

        /// <summary>Echo of the number asked about, when one was.</summary>
        public int? Checked { get; set; }

        /// <summary>Prefix + <see cref="Checked"/> — what a custom bill would print.</summary>
        public string? FormattedChecked { get; set; }

        /// <summary>True when <see cref="Checked"/> is usable.</summary>
        public bool? CheckedAvailable { get; set; }

        /// <summary>Why <see cref="Checked"/> is not usable — operator-facing.</summary>
        public string? CheckedError { get; set; }
    }

    /// <summary>
    /// Request to reverse an FBR-submitted invoice by auto-generating the
    /// correct adjustment note (Credit Note for a return/reversal — the usual
    /// case — or Debit Note for an upward correction). The generated note is
    /// created UNSUBMITTED so the operator can Validate it, then Submit it to
    /// FBR exactly like an ordinary invoice.
    /// </summary>
    public class CreateReversalNoteDto
    {
        /// <summary>
        /// FBR reason for the note (e.g. "Goods Returned", "Order Cancellation",
        /// "Post-Sale Discount", "Others"). Required by FBR (0027).
        /// </summary>
        public string? Reason { get; set; }

        /// <summary>Free-text remarks — required by FBR when <see cref="Reason"/> is "Others" (0028).</summary>
        public string? Remarks { get; set; }

        /// <summary>
        /// Optional override of the auto-detected note type: 10 = Credit Note
        /// (reversal / return), 9 = Debit Note (upward correction). When null,
        /// a full reversal defaults to a Credit Note.
        /// </summary>
        public int? DocumentType { get; set; }
    }

    /// <summary>
    /// Manual Credit / Debit Note creation referencing an existing FBR-submitted
    /// invoice. Supports PARTIAL notes: when <see cref="Lines"/> is non-empty,
    /// only the listed lines (at the given return quantities) are included;
    /// when empty, the whole invoice is reversed. The note is created
    /// UNSUBMITTED so it can be validated then submitted to FBR.
    /// </summary>
    public class CreateNoteDto
    {
        /// <summary>The FBR-submitted invoice this note references.</summary>
        public int OriginalInvoiceId { get; set; }
        /// <summary>
        /// 10 = CREDIT NOTE — the return / reversal / reduction document
        /// (goods returned, cancellation, post-sale discount). 9 = DEBIT NOTE
        /// — the upward adjustment (undercharge, rate change, extra goods).
        /// Each type runs its own numbering sequence.
        /// </summary>
        public int DocumentType { get; set; } = 10;
        /// <summary>
        /// FBR reason — one of IRIS's enumerated values: "Cancellation of
        /// supply", "Return of goods", "Change in nature of supply", "Change
        /// in value of supply", "Change in amount of tax", "Others",
        /// "Adjustment given to Steel Melters". Required (0027).
        /// </summary>
        public string? Reason { get; set; }
        /// <summary>Remarks — required when <see cref="Reason"/> is "Others" (0028).</summary>
        public string? Remarks { get; set; }
        /// <summary>
        /// Whether the note moves inventory (Credit Note → stock IN, Debit
        /// Note → stock OUT). Null = derive from the reason: goods-moving
        /// reasons ("Return of goods", "Cancellation of supply") default
        /// true for credit notes; value-only reasons default false.
        /// </summary>
        public bool? AffectsStock { get; set; }
        /// <summary>
        /// Optional note date. Defaults to today, clamped to be ≥ the original
        /// invoice date. FBR also enforces a 180-day ceiling (0034) at submit.
        /// </summary>
        public DateTime? Date { get; set; }
        /// <summary>
        /// Line selection for a PARTIAL note. Empty = full reversal of every
        /// line. Each entry names an original InvoiceItem and the quantity to
        /// return/adjust (capped at the original line's quantity).
        /// </summary>
        public List<NoteLineDto> Lines { get; set; } = new();
    }

    public class NoteLineDto
    {
        /// <summary>Id of the line on the ORIGINAL invoice being returned/adjusted.</summary>
        public int InvoiceItemId { get; set; }
        /// <summary>Quantity to return/adjust on this line (must be &gt; 0 and ≤ the original line quantity).</summary>
        public decimal Quantity { get; set; }
        /// <summary>
        /// DEBIT NOTES ONLY: optional per-unit value for the adjustment — an
        /// undercharge note carries the price DELTA per unit rather than the
        /// original price. Ignored on credit notes (refunds are always at the
        /// original invoice rate, per FBR 0068).
        /// </summary>
        public decimal? UnitPrice { get; set; }
    }

    /// <summary>
    /// Correction: bill quantity under-reported on a corrected original as a new
    /// UNCLASSIFIED delta bill (+ optional cloned challan). Eligibility depends on
    /// the company's FBR setting — an FBR-submitted original (FBR on) or a fully
    /// paid original (FBR off). The delta bill flows through the normal
    /// bill → (classify) → FBR pipeline.
    /// </summary>
    public class CreateSupplementaryInvoiceDto
    {
        /// <summary>Lines to bill. InvoiceItemId = the ORIGINAL line; Quantity = the DELTA quantity to add (&gt; 0). UnitPrice optional (defaults to the original line's price).</summary>
        public List<NoteLineDto> Lines { get; set; } = new();
        /// <summary>Clone + link the original's delivery challan(s) at the delta qty so the delta bill prints the same DC#/PO. Default true.</summary>
        public bool CarryChallan { get; set; } = true;
        /// <summary>Optional note for the audit trail (e.g. "Balance quantity delivered").</summary>
        public string? Reason { get; set; }
        /// <summary>Delta bill date; defaults to today, never before the original.</summary>
        public DateTime? Date { get; set; }
    }

    /// <summary>
    /// DTO for editing an existing invoice (bill) before FBR submission.
    /// Users can update prices, descriptions, GST rate, FBR fields, and even
    /// quantity if an item's source challan item was also updated.
    /// </summary>
    /// <summary>
    /// Body for PATCH /invoices/{id}/print-grouping — set one or both per-document
    /// print-grouping flags (only non-null values are applied, so the two documents
    /// stay independent). Display-only: never touches items, totals, stock, or the
    /// FBR payload, so it is allowed regardless of FBR status or editability.
    /// </summary>
    /// <summary>
    /// New wording for some lines of an invoice already filed with FBR. Only the
    /// description changes: FBR is sent a blank description (FbrService,
    /// 2026-10-06), so the filing is untouched.
    /// </summary>
    /// <summary>The buyer's PO number and date on a bill. A blank number clears both.</summary>
    public class UpdateInvoicePoDto
    {
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }
    }

    public class UpdateLineDescriptionsDto
    {
        public List<LineDescriptionDto> Lines { get; set; } = new();
    }

    public class LineDescriptionDto
    {
        public int InvoiceItemId { get; set; }
        public string? Description { get; set; }
    }

    public class SetPrintGroupingDto
    {
        public bool? PrintGroupBillByItemType { get; set; }
        public bool? PrintGroupTaxInvoiceByItemType { get; set; }
    }

    public class UpdateInvoiceDto
    {
        /// <summary>
        /// Why this bill charges a rate the company's own GD / opening stock
        /// records disagree with. <c>null</c> = not mentioned, so the bill keeps
        /// the reason it already has; <c>""</c> = clear it. Required to save
        /// when the rates disagree and the bill carries no reason.
        /// </summary>
        public string? TaxRateOverrideReason { get; set; }
        /// <summary>
        /// Optional new bill date. When null, the existing date is preserved.
        /// Future dates are accepted (a bill may be raised ahead of its billing
        /// date); FBR rule [0043] still blocks SUBMITTING a future-dated bill —
        /// see <see cref="MyApp.Api.Helpers.PakistanClock"/>.
        /// </summary>
        public DateTime? Date { get; set; }
        /// <summary>null keeps the bill's saved treatment (FBR / SRB / NoTax).</summary>
        public string? TaxTreatment { get; set; }
        public decimal GSTRate { get; set; }
        public string? PaymentTerms { get; set; }
        public int? DocumentType { get; set; }
        public string? PaymentMode { get; set; }
        /// <summary>
        /// Optional new buyer. Only honoured on STANDALONE bills (those with
        /// no linked DeliveryChallan) — challan-linked bills inherit the buyer
        /// from the challan and changing it would put the bill out of sync
        /// with the source challan, so the service rejects the change.
        /// When null, the existing client is preserved.
        /// </summary>
        public int? ClientId { get; set; }

        /// <summary>
        /// Re-home the bill to a different division (2026-07-14). Only applied
        /// when <see cref="UpdateDivision"/> is true — otherwise the stored
        /// division is preserved (a bare null here would otherwise be
        /// indistinguishable from "move to company-level"). <see cref="DivisionId"/>
        /// null + flag true = move to company-level (no division). The service
        /// validates the target belongs to the company and blocks a move that
        /// would collide with an existing number in the target division; the GL
        /// entry and stock movements are re-tagged with the new division on save.
        /// </summary>
        public bool UpdateDivision { get; set; }
        public int? DivisionId { get; set; }

        public decimal? WithholdingTaxRate { get; set; }

        // -- Advance income tax collected from the buyer (236G / 236H) --
        // Optional. The section plus whether the buyer is on FBR's Active
        // Taxpayer List picks the rate (Helpers/AdvanceTaxRates); the amount
        // is charged on the total INCLUDING sales tax and ADDS to what is
        // collectible. Both empty means no advance tax.
        public string? AdvanceTaxSection { get; set; }
        public bool? AdvanceTaxFilerActive { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage. null leaves the
        /// stored rate alone; 0 clears it -- the same absent-vs-none distinction
        /// AdvanceTaxSection makes, so an API client editing only the items
        /// cannot silently drop the charge.</summary>
        public decimal? FurtherTaxRate { get; set; }

        /// Optional new bill / invoice number. NULL means "leave it alone" — an
        /// API client editing only line data must not have to restate it — and a
        /// value equal to the current number is a no-op.
        ///
        /// Only accepted while the bill could still be submitted to FBR
        /// (see <see cref="MyApp.Api.Helpers.FbrSubmissionStatus.IsSubmittable"/>)
        /// and holds no IRN: once a number has gone to PRAL, our record of it has
        /// to keep matching theirs.
        /// </summary>
        public int? InvoiceNumber { get; set; }

        public List<UpdateInvoiceItemDto> Items { get; set; } = new();
    }

    public class UpdateInvoiceItemDto : INewItemTypeLine
    {
        public int Id { get; set; }  // 0 for new items, >0 for existing
        public int? DeliveryItemId { get; set; }
        /// <summary>
        /// When set, the server re-derives HS Code / UOM / Sale Type / FbrUOMId
        /// from this ItemType — overriding whatever was on the line before.
        /// The UOM/HSCode/SaleType fields in this DTO are ignored when ItemTypeId is set.
        /// </summary>
        public int? ItemTypeId { get; set; }
        /// <summary>
        /// A catalog item to make for this line when the invoice is saved
        /// (importer, 2026-10-28). Sent instead of <see cref="ItemTypeId"/>
        /// for an FBR HS code the company has no item for; the controller
        /// creates or adopts it inside the invoice's own transaction and
        /// fills ItemTypeId. Needs itemtypes.manage.create.
        /// </summary>
        public NewItemTypeDto? NewItemType { get; set; }
        /// <summary>Optional NonInventoryItem link (GL-account shortcut line). Mutually exclusive with ItemTypeId.</summary>
        public int? NonInventoryItemId { get; set; }
        /// <summary>Optional per-line GL income account override (design §4 step 1).</summary>
        public int? AccountId { get; set; }
        public string Description { get; set; } = "";
        // Decimal — see InvoiceItemDto.Quantity for the formatting contract.
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public string? HSCode { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>3rd Schedule retail price (MRP × qty) — required for "3rd Schedule Goods" sale type.</summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
        /// <summary>
        /// The quantity the line's amount buys from stock, when the line was
        /// priced from an amount and the billed quantity is its whole-number
        /// rounding. Must be within one unit of Quantity. Omit it and the
        /// billed quantity leaves stock.
        /// </summary>
        public decimal? StockQuantity { get; set; }
        /// <summary>SRO Schedule reference — required when rate ≠ 18 % per FBR rule 0077.</summary>
        public string? SroScheduleNo { get; set; }
        /// <summary>Serial number within the referenced SRO/Schedule — FBR rule 0078.</summary>
        public string? SroItemSerialNo { get; set; }
    }

    /// <summary>
    /// Narrow edit DTO for the `invoices.manage.update.itemtype` and
    /// `invoices.manage.update.itemtype.qty` flows.
    ///
    /// Default flow (.itemtype): the operator can change which ItemType
    /// each existing line points at; the service re-derives HS Code /
    /// UOM / Sale Type / FbrUOMId from the catalog. Quantity is ignored
    /// even if sent.
    ///
    /// Superset flow (.itemtype.qty): same as above, plus the Quantity
    /// field is honoured. Server-side validation still rejects fractional
    /// qty for integer-only UOMs.
    ///
    /// No other field on the bill can be changed via either path.
    /// </summary>
    public class UpdateInvoiceItemTypesDto
    {
        public List<UpdateInvoiceItemTypeRow> Items { get; set; } = new();

        /// <summary>
        /// Why this bill charges a rate the company's own GD / opening stock
        /// records disagree with — needed when a reclassified line points at such
        /// an item. <c>null</c> keeps the bill's existing reason; <c>""</c> clears it.
        /// </summary>
        public string? TaxRateOverrideReason { get; set; }

        /// <summary>Re-home the bill to a different division on the narrow
        /// (Invoices-tab) edit path too. Same semantics as
        /// <see cref="UpdateInvoiceDto.UpdateDivision"/> / <see cref="UpdateInvoiceDto.DivisionId"/>.</summary>
        public bool UpdateDivision { get; set; }
        public int? DivisionId { get; set; }

        /// <summary>
        /// Dual-book mode flag (2026-05-11):
        ///   • "bill" (default) — every honoured field on each row is
        ///     written directly to the underlying InvoiceItem. The
        ///     bill print and the FBR view both see the new values.
        ///     This is how Bill mode saves work.
        ///   • "adjustment" — InvoiceItem stays UNTOUCHED. Any field
        ///     that diverges from InvoiceItem is recorded on an
        ///     InvoiceItemAdjustment overlay (upserted). If a row's
        ///     values match InvoiceItem, any existing overlay for it
        ///     is deleted (operator reverted). This is how Invoice
        ///     mode saves work — the printed bill stays at real
        ///     qty/price while the FBR claim sees the optimized
        ///     decomposition.
        /// Honoured only on the <c>.qty</c> endpoint. The plain
        /// <c>.itemtype</c> endpoint always behaves like "bill".
        /// </summary>
        public string? WriteMode { get; set; }
    }

    public class UpdateInvoiceItemTypeRow
    {
        public int Id { get; set; }                  // existing InvoiceItem.Id
        public int? ItemTypeId { get; set; }         // null clears the link
        /// <summary>Optional NonInventoryItem link (GL-account shortcut). Mutually
        /// exclusive with ItemTypeId — setting it clears the item type + FBR fields.</summary>
        public int? NonInventoryItemId { get; set; }
        /// <summary>Optional per-line GL income account override (design §4 step 1).
        /// Honoured on both the .itemtype and .itemtype.qty narrow-edit paths.</summary>
        public int? AccountId { get; set; }
        /// <summary>
        /// Optional quantity update. Honoured ONLY when the controller
        /// is the .qty endpoint (gated by invoices.manage.update.itemtype.qty);
        /// silently ignored on the plain .itemtype endpoint to keep that
        /// flow strictly to type re-classification.
        /// </summary>
        public decimal? Quantity { get; set; }
        /// <summary>
        /// Optional unit-price update. Honoured ONLY on the .qty path
        /// (same gate as Quantity). The service then enforces a total-
        /// preservation rule: Σ (qty × unitPrice) across the new lines
        /// must equal the bill's original Subtotal within a small
        /// tolerance (configurable, default 2 PKR). This lets the
        /// operator re-distribute quantities and prices across lines
        /// (a common move during FBR classification — splitting one
        /// purchase into multiple HS-coded lines) without changing the
        /// total amount the buyer was actually billed.
        /// </summary>
        public decimal? UnitPrice { get; set; }
        /// <summary>
        /// Optional unit-of-measure update. Honoured ONLY on the .qty path.
        ///
        /// The UOM normally arrives with the item type and is not editable
        /// inline, which is right for a catalogued item. It is editable on the
        /// Invoices tab because that is where a line gets classified, and a
        /// line can need a different unit from the one its catalog row carries
        /// (the same goods billed by weight on one document and by piece on
        /// another). Applied AFTER the item type has set its default, so an
        /// explicit unit wins; blank or absent leaves the catalog unit alone.
        /// </summary>
        public string? Uom { get; set; }
    }

    /// <summary>One HS code's share of a bill: how much of it, and for how much.</summary>
    public class InvoiceHsSummaryDto
    {
        /// <summary>Empty string when the line carries no code yet.</summary>
        public string HsCode { get; set; } = "";
        public decimal Quantity { get; set; }
        /// <summary>Unit, when every line under this code shares one; else null.</summary>
        public string? Uom { get; set; }
        /// <summary>Sum of the lines' totals, excluding tax.</summary>
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// One row in the Item Rate History view — a flattened InvoiceItem
    /// projection that lets the operator answer "what rate did I bill for
    /// this item last time, and to whom". The grid groups rows by item but
    /// each row is a single bill-line snapshot.
    /// </summary>
    public class ItemRateHistoryRowDto
    {
        public int InvoiceItemId { get; set; }
        public int InvoiceId { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public int ClientId { get; set; }
        public string ClientName { get; set; } = "";
        public int? ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        // Decimal — Item Rate History row mirrors InvoiceItem precision.
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
    }

    /// <summary>
    /// Aggregate response for the Item Rate History page — paged rows plus
    /// a summary band (count / avg / min / max rate) computed across the
    /// FULL filtered set (not just the current page) so the operator sees
    /// the rate band at a glance.
    /// </summary>
    public class ItemRateHistoryResultDto
    {
        public List<ItemRateHistoryRowDto> Items { get; set; } = new();
        public int TotalCount { get; set; }
        public int Page { get; set; }
        public int PageSize { get; set; }
        public decimal? AvgUnitPrice { get; set; }
        public decimal? MinUnitPrice { get; set; }
        public decimal? MaxUnitPrice { get; set; }
    }

    /// <summary>
    /// Most-recent unit price for a single delivery-item, used to pre-fill
    /// the InvoiceForm when the operator clicks "Generate Bill" on a
    /// challan card. Matching strategy: prefer the item's catalog ItemTypeId,
    /// fall back to exact case-insensitive Description match.
    /// </summary>
    public class LastRateDto
    {
        public int DeliveryItemId { get; set; }
        public decimal? LastUnitPrice { get; set; }
        public int? LastInvoiceNumber { get; set; }
        public DateTime? LastInvoiceDate { get; set; }
        public string? LastClientName { get; set; }
        /// <summary>
        /// Source of the match: "ItemType" (matched by catalog id) or
        /// "Description" (fallback). Surfaced to the UI so the operator
        /// can judge how trustworthy the suggested rate is.
        /// </summary>
        public string? MatchedBy { get; set; }
    }

    /// <summary>One line's rate disagreement, as the bill list and forms show it.</summary>
    public class TaxRateWarningDto
    {
        public int? ItemTypeId { get; set; }
        /// <summary>True for unambiguous evidence — refused without a reason.</summary>
        public bool Enforce { get; set; }
        public string Message { get; set; } = "";
    }

    /// <summary>
    /// What the company's own records say about one item's sales tax rate,
    /// measured against the rate the bill form is about to charge.
    /// </summary>
    /// <summary>One rate FBR publishes for a scenario's sale type: the value
    /// the invoice carries, and FBR's own wording of it.</summary>
    public class ScenarioRateDto
    {
        public decimal Value { get; set; }
        public string Description { get; set; } = "";
    }

    /// <summary>One SRO schedule in FBR's own spelling, and its item serials.</summary>
    public class ScenarioSroDto
    {
        public string ScheduleNo { get; set; } = "";
        public List<string> Serials { get; set; } = new();
    }

    public class ImportedTaxRateDto
    {
        public int ItemTypeId { get; set; }
        /// <summary>The rate the goods came in at; null when nothing says.</summary>
        public decimal? Rate { get; set; }
        /// <summary>Every distinct rate the item's records carry.</summary>
        public List<decimal> Rates { get; set; } = new();
        public bool Mixed { get; set; }
        /// <summary>Where <see cref="Rate"/> comes from, e.g. "GD XXXX-HC-0001 of 01-01-2026" (a fictitious example: this repository is public).</summary>
        public string? Source { get; set; }
        /// <summary>Set when a GD line under the item carries another HS code.</summary>
        public string? HsConflict { get; set; }
        /// <summary>The finding for the bill rate asked about; null when the rates agree.</summary>
        public TaxRateWarningDto? Warning { get; set; }
    }

    /// <summary>A line that may ask for a catalog item to be made on save.</summary>
    public interface INewItemTypeLine
    {
        int? ItemTypeId { get; set; }
        NewItemTypeDto? NewItemType { get; set; }
    }

    /// <summary>
    /// An item picked from the FBR HS codes, made when the invoice is saved.
    /// PlaceholderId is the tariff row the picker offered; Name unchanged from
    /// it means "use that row", an edited Name means "make my own item".
    /// </summary>
    public class NewItemTypeDto
    {
        public int? PlaceholderId { get; set; }
        public string Name { get; set; } = "";
        public string HsCode { get; set; } = "";
        public string? Uom { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
    }
}
