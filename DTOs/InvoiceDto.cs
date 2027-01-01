namespace MyApp.Api.DTOs
{
    public class TaxInvoiceGroupingDto
    {
        [System.ComponentModel.DataAnnotations.Required]
        public bool? GroupTaxInvoiceByItemType { get; set; }
    }

    public class InvoiceDto
    {
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? ManualChallanNumber { get; set; }
        public bool HasTaxFilingRows { get; set; }
        public bool CanCreateSalesOrder { get; set; }
        public List<BillSalesOrderLinkDto> SalesOrders { get; set; } = new();
        public bool GroupTaxInvoiceByItemType { get; set; }
        public string? Notes { get; set; }
        public int CostedLineCount { get; set; }
        public int CostingLineCount { get; set; }
        public int Id { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public string CompanyName { get; set; } = "";
        public int ClientId { get; set; }
        public string ClientName { get; set; } = "";
        public decimal Subtotal { get; set; }
        public bool AllowNonFbrBills { get; set; }
        /// <summary>The company prints its original bill lines on every Tax Invoice, so the adjust screen offers no grouping.</summary>
        public bool TaxInvoiceUseOriginalBillLines { get; set; }
        /// <summary>The company sends FBR a blank product description, so a filing row's name stays on our documents only.</summary>
        public bool FbrOmitProductDescription { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public decimal FreightCharges { get; set; }
        public decimal CommercialTotal => GrandTotal + FreightCharges;
        public string CommercialAmountInWords => MyApp.Api.Helpers.NumberToWordsConverter.Convert(CommercialTotal);
        // ── Document taxes ──
        // Both default to NONE: a null rate means the operator did not select
        // the tax, which is how every existing document reads.
        /// <summary>Further tax (s.3(1A)) rate %, or null when not charged. The
        /// amount is INSIDE GrandTotal.</summary>
        public decimal? FurtherTaxRate { get; set; }
        public decimal FurtherTaxAmount { get; set; }
        /// <summary>Withholding income tax (s.153) rate %, or null in
        /// fixed-amount mode / when not withheld. NEVER part of GrandTotal.</summary>
        public decimal? WithholdingTaxRate { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>What the customer actually pays: GrandTotal − withholding.
        /// Equal to GrandTotal whenever nothing is withheld.</summary>
        public decimal Collectible { get; set; }
        public string AmountInWords { get; set; } = "";
        public string? PaymentTerms { get; set; }
        public int? DocumentType { get; set; }
        public string? PaymentMode { get; set; }
        public string? FbrInvoiceNumber { get; set; }
        public string? FbrIRN { get; set; }
        public string? FbrStatus { get; set; }
        public DateTime? FbrSubmittedAt { get; set; }
        public string? FbrErrorMessage { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool IsEditable { get; set; }

        /// <summary>
        /// Item types this save drove below zero on-hand (2026-09-11). Null
        /// on reads and on saves that left stock non-negative; populated only
        /// by the edit / adjustment paths when the company's stock guard is
        /// soft. Additive — existing consumers ignore it.
        /// </summary>
        public List<StockWarningDto>? StockWarnings { get; set; }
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
        /// <summary>Human-facing bill number of the original invoice (for the "against #123" line). Null for ordinary invoices.</summary>
        public int? OriginalInvoiceNumber { get; set; }
        /// <summary>The original invoice's FBR IRN this note references (sent to FBR as invoiceRefNo).</summary>
        public string? OriginalInvoiceRefIRN { get; set; }

        /// <summary>FK to the invoice this delta bill supplements (post-FBR-submission correction). Null for ordinary bills/notes.</summary>
        public int? SupplementsInvoiceId { get; set; }
        /// <summary>The supplemented invoice's number, for a "Supplements #N" badge.</summary>
        public int? SupplementsInvoiceNumber { get; set; }
        /// <summary>FBR reason for the note.</summary>
        public string? NoteReason { get; set; }
        /// <summary>Remarks (required by FBR when reason is "Others").</summary>
        public string? NoteReasonRemarks { get; set; }
        /// <summary>Notes only: whether this note moves inventory (Credit Note → IN, Debit Note → OUT). Null on sale invoices.</summary>
        public bool? NoteAffectsStock { get; set; }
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
        /// True when a dual-book FBR adjustment (InvoiceItemAdjustment overlay)
        /// exists but its total no longer matches the delivery-bill total —
        /// i.e. the bill was edited after the tax consultant reconciled it, so
        /// the FBR decomposition is out of date. Validate/Submit are blocked
        /// until the consultant re-adjusts in Invoice mode. FbrReady is forced
        /// false while this is true.
        /// </summary>
        public bool FbrReviewRequired { get; set; }
        public bool FbrAdjustmentRequired { get; set; }
        public DateTime? FbrReviewRequiredAt { get; set; }
        public DateTime? FbrReviewedAt { get; set; }
        public string FbrReviewVersion { get; set; } = "";
        public bool FbrAdjustmentStale { get; set; }
        /// <summary>
        /// The effective (overlay-applied) subtotal that would be filed to FBR.
        /// Null when no overlay exists. When it differs from <see cref="Subtotal"/>
        /// (the bill total) by more than the tolerance, <see cref="FbrAdjustmentStale"/>
        /// is true and the UI shows the "re-adjust" banner with both figures.
        /// </summary>
        public decimal? FbrAdjustedSubtotal { get; set; }

        // ── AR subledger (receipts) ──────────────────────────────────────
        // DueDate is operator-set; AmountPaid is synced by the receipt flow;
        // BalanceDue / PaymentStatus / DaysOverdue are derived at read time so
        // "Overdue" stays correct without a write. PaymentStatus is one of
        // Unpaid / PartiallyPaid / Paid / Overdue (see PaymentStatusCalculator).
        public DateTime? DueDate { get; set; }
        // Payment fields are NULLED server-side for callers without payment
        // visibility (accounting.paymentstatus.view / receipts.*), so the data
        // is genuinely access-controlled — not just hidden in the UI. See
        // InvoicesController.ScrubPaymentIfDenied.
        public decimal? AmountPaid { get; set; }
        public decimal? BalanceDue { get; set; }
        public string? PaymentStatus { get; set; }
        public int? DaysOverdue { get; set; }

        // ── Customer Document Handover (2026-08) ─────────────────────────
        /// <summary>
        /// Derived (never stored): "NotApplicable" for non-submitted /
        /// cancelled / demo bills (UI shows "—"), else "Pending" (submitted,
        /// not handed over) or "Delivered" (HandoverAt set). Answers only
        /// "were the printed customer copies physically handed over?" —
        /// independent of FBR / payment / print state.
        /// </summary>
        public string HandoverStatus { get; set; } = "NotApplicable";
        /// <summary>When the documents were handed over. Null unless Delivered.</summary>
        public DateTime? HandoverAt { get; set; }
        /// <summary>Operator who marked it. Null = system backfill (migrated) — UI shows "Delivered (migrated)".</summary>
        public string? HandoverByName { get; set; }
        /// <summary>Optional handover note.</summary>
        public string? HandoverRemark { get; set; }

        public List<InvoiceItemDto> Items { get; set; } = new();
        public List<int> ChallanNumbers { get; set; } = new();

        // Aggregated from the linked DeliveryChallans — bills don't
        // store these directly because a single bill can roll up
        // multiple challans, but the bill list / view UI wants to
        // show "PO 553, Indent A-12, Site Unit-2" at a glance.
        // Strings are joined with "; " when multiple distinct values
        // exist across the linked challans (rare in practice — most
        // bills cover one challan).
        public string? PoNumber { get; set; }
        /// <summary>The bill's own PO date, else its challans'.</summary>
        public DateTime? PoDate { get; set; }
        /// <summary>The linked challans carry different POs, so each is changed on its challan.</summary>
        public bool PoVariesByChallan { get; set; }
        public string? IndentNo { get; set; }
        public string? Site { get; set; }
    }

    /// <summary>Request body for marking customer-document handover (single or bulk).</summary>
    public class HandoverRequest
    {
        /// <summary>Optional free-text handover note (max 300 chars).</summary>
        public string? Remark { get; set; }
    }

    /// <summary>Request body for the bulk customer-document handover endpoint.</summary>
    public class BulkHandoverRequest
    {
        public List<int> Ids { get; set; } = new();
        public string? Remark { get; set; }
    }

    /// <summary>Per-id outcome summary of a bulk customer-document handover.</summary>
    public class HandoverBulkResult
    {
        public int Delivered { get; set; }
        public int Skipped { get; set; }
        public List<HandoverBulkRow> Rows { get; set; } = new();
    }

    public class HandoverBulkRow
    {
        public int Id { get; set; }
        public int InvoiceNumber { get; set; }
        public bool Success { get; set; }
        public string? Message { get; set; }
    }

    public class InvoiceItemDto
    {
        public int Id { get; set; }
        public int? DeliveryItemId { get; set; }
        /// <summary>FK to ItemType (FBR catalog entry) driving HS/UOM/Sale Type on this line.</summary>
        public int? ItemTypeId { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        // Decimal — see DeliveryItemDto.Quantity for the formatting contract.
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        public string? HSCode { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>
        /// 3rd Schedule retail price (MRP × qty). Required when SaleType is
        /// "3rd Schedule Goods" to satisfy FBR error 0090.
        /// </summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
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
        public decimal FreightCharges { get; set; }
        public bool? GroupTaxInvoiceByItemType { get; set; }
        public string? Notes { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public int ClientId { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public string? PaymentTerms { get; set; }
        /// <summary>FBR document type: 4 = Sale Invoice (default), 9 = Debit Note, 10 = Credit Note.</summary>
        public int? DocumentType { get; set; }
        /// <summary>Optional payment mode (Cash / Credit / Bank Transfer / Cheque / Online).</summary>
        public string? PaymentMode { get; set; }
        public List<int> ChallanIds { get; set; } = new();
        public List<CreateInvoiceItemDto> Items { get; set; } = new();
        public Dictionary<int, DateTime> PoDateUpdates { get; set; } = new();
        /// <summary>Optional PO number/date set at bill time. When provided it's
        /// stored on the bill and backfilled to every selected challan in the same
        /// transaction. Blank fields preserve existing challan details.</summary>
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

        // ── Document taxes — both optional, both default to NONE ──
        /// <summary>Further tax (s.3(1A)) rate %. Null or 0 = not charged. The
        /// server resolves the amount from the subtotal and adds it to the
        /// grand total; a client-supplied amount is never trusted.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Withholding income tax (s.153) rate %. Null with an amount
        /// means fixed-amount mode; null with no amount means nothing is
        /// withheld. The server resolves and clamps the amount.</summary>
        public decimal? WithholdingTaxRate { get; set; }
        public decimal? WithholdingTaxAmount { get; set; }
    }

    public class CreateInvoiceItemDto
    {
        public int DeliveryItemId { get; set; }
        public decimal UnitPrice { get; set; }
        public string? Description { get; set; }
        /// <summary>
        /// Optional ItemType (FBR catalog) link picked on the bill-create form.
        /// When set it OVERRIDES whatever type was on the source challan line —
        /// the operator classifies (or re-classifies) at bill time and the
        /// server re-derives HS Code / Sale Type / UOM / FbrUOMId from the
        /// catalog. Mirrors <see cref="CreateStandaloneInvoiceItemDto.ItemTypeId"/>
        /// and the Bills-tab edit path. Falls back to the delivery item's own
        /// ItemType when left null.
        /// </summary>
        public int? ItemTypeId { get; set; }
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
    public class CreateStandaloneInvoiceDto
    {
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? ManualChallanNumber { get; set; }
        /// <summary>Site / department, usually one of the client's sites. Optional.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(200)]
        public string? Site { get; set; }
        public decimal FreightCharges { get; set; }
        public bool? GroupTaxInvoiceByItemType { get; set; }
        // ── Document taxes — both optional, both default to NONE ──
        /// <summary>Further tax (s.3(1A)) rate %. Null or 0 = not charged. The
        /// server resolves the amount from the subtotal and adds it to the
        /// grand total; a client-supplied amount is never trusted.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Withholding income tax (s.153) rate %. Null with an amount
        /// means fixed-amount mode; null with no amount means nothing is
        /// withheld. The server resolves and clamps the amount.</summary>
        public decimal? WithholdingTaxRate { get; set; }
        public decimal? WithholdingTaxAmount { get; set; }

        public string? Notes { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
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
        /// <summary>Optional PO number/date set at bill time (a standalone bill has
        /// no challan to carry the PO — e.g. billing directly from a Sales Order).</summary>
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
        public List<CreateStandaloneInvoiceItemDto> Items { get; set; } = new();
    }

    public class CreateStandaloneInvoiceItemDto
    {
        public decimal? ActualUnitCost { get; set; }
        public int? SupplierId { get; set; }
        /// <summary>Free-text item description (typed by operator or picked from autocomplete).</summary>
        public string Description { get; set; } = "";
        /// <summary>Quantity. Server-side decimal-quantity validation applies based on the picked UOM.</summary>
        public decimal Quantity { get; set; }
        /// <summary>Unit of measure (e.g. "Pcs", "KG"). Either typed or inherited from the picked ItemType.</summary>
        public string? UOM { get; set; }
        public decimal UnitPrice { get; set; }
        /// <summary>Optional ItemType (FBR catalog) link — when set, server re-derives HS / UOM / SaleType / FbrUOMId from the catalog.</summary>
        public int? ItemTypeId { get; set; }
        public string? HSCode { get; set; }
        public int? FbrUOMId { get; set; }
        public string? SaleType { get; set; }
        public int? RateId { get; set; }
        /// <summary>3rd Schedule retail price (MRP × qty) — required for SN008 / SN027.</summary>
        public decimal? FixedNotifiedValueOrRetailPrice { get; set; }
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
    /// Request to bill the quantity under-reported on an FBR-submitted invoice.
    /// Creates a plain UNCLASSIFIED delta bill (bill-mode item type, no HS /
    /// overlay) that re-enters the normal bill→tax-consultant→FBR pipeline, and
    /// clones the original's delivery challan(s) at the delta quantity.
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
    public class UpdateInvoiceDto
    {
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? ManualChallanNumber { get; set; }
        /// <summary>Standalone bills only. Null leaves it as it is; blank clears it.</summary>
        [System.ComponentModel.DataAnnotations.MaxLength(200)]
        public string? Site { get; set; }
        /// <summary>
        /// Null leaves PO number AND date as they are; any other value, blank
        /// included, sets both, so the form sends the pair together. On a bill made
        /// from challans it is saved on every one of them; refused when they carry
        /// different POs.
        /// </summary>
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }
        public decimal? FreightCharges { get; set; }
        public bool? GroupTaxInvoiceByItemType { get; set; }
        // ── Document taxes — both optional, both default to NONE ──
        /// <summary>Further tax (s.3(1A)) rate %. Null or 0 = not charged. The
        /// server resolves the amount from the subtotal and adds it to the
        /// grand total; a client-supplied amount is never trusted.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Withholding income tax (s.153) rate %. Null with an amount
        /// means fixed-amount mode; null with no amount means nothing is
        /// withheld. The server resolves and clamps the amount.</summary>
        public decimal? WithholdingTaxRate { get; set; }
        public decimal? WithholdingTaxAmount { get; set; }

        public string? Notes { get; set; }
        /// <summary>
        /// Optional new bill date. When null, the existing date is preserved.
        /// FBR rejects future dates with [0043], so the service caps this at
        /// today (UTC) before persisting.
        /// </summary>
        public DateTime? Date { get; set; }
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

    public class UpdateInvoiceItemDto
    {
        public int Id { get; set; }  // 0 for new items, >0 for existing
        public int? DeliveryItemId { get; set; }
        /// <summary>
        /// When set, the server re-derives HS Code / UOM / Sale Type / FbrUOMId
        /// from this ItemType — overriding whatever was on the line before.
        /// The UOM/HSCode/SaleType fields in this DTO are ignored when ItemTypeId is set.
        /// </summary>
        public int? ItemTypeId { get; set; }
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
        public bool CompleteConsultantReview { get; set; }
        public string? ReviewVersion { get; set; }
        public bool? GroupTaxInvoiceByItemType { get; set; }
        public List<UpdateInvoiceItemTypeRow> Items { get; set; } = new();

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
        /// tolerance (configurable via Invoice:NarrowEditTotalTolerancePkr,
        /// default 10 PKR — the same window the FBR "out of date" gate
        /// accepts, so a re-adjustment the gate would pass can also be
        /// saved). This lets the
        /// operator re-distribute quantities and prices across lines
        /// (a common move during FBR classification — splitting one
        /// purchase into multiple HS-coded lines) without changing the
        /// total amount the buyer was actually billed.
        /// </summary>
        public decimal? UnitPrice { get; set; }
        /// <summary>
        /// Optional EXACT line total for this row, in rupees at 2dp — the
        /// "Exact Line Total" adjustment method. Honoured only on the .qty
        /// path, alongside Quantity.
        ///
        /// When present it is AUTHORITATIVE for this line: the service derives
        /// UnitPrice = ExactLineTotal / Quantity itself rather than trusting
        /// the client's arithmetic, and refuses the save if the stored
        /// precision cannot reproduce the figure (rather than silently booking
        /// a different amount).
        ///
        /// It exists because the grouped view sums several lines into one row,
        /// and a per-line unit price rounded independently cannot be relied on
        /// to re-sum to the operator's target: the caller allocates the group's
        /// target across its lines and states each line's share here, so
        /// SUM(LineTotal) lands on the target exactly.
        /// </summary>
        public decimal? ExactLineTotal { get; set; }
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
    public class BillSalesOrderLinkDto
    {
        public int Id { get; set; }
        public int Number { get; set; }
    }

}
