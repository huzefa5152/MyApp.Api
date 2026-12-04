namespace MyApp.Api.Models
{
    public class Invoice
    {
        [System.ComponentModel.DataAnnotations.ConcurrencyCheck]
        public string? TaxFilingRowsJson { get; set; }
        public bool GroupTaxInvoiceByItemType { get; set; }
        public string? Notes { get; set; }
        public int Id { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public int CompanyId { get; set; }
        public int ClientId { get; set; }
        public decimal Subtotal { get; set; }
        public string TaxTreatment { get; set; } = "FBR";
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        // Commercial charge only: excluded from GST, tax totals and FBR filing.
        public decimal FreightCharges { get; set; }
        public string AmountInWords { get; set; } = "";
        public string? PaymentTerms { get; set; }

        // ── AR subledger (receipts) ──────────────────────────────────────
        // Σ of non-cancelled receipt allocations against this invoice,
        // reflowed by PaymentService. BalanceDue / payment status are derived
        // at read time from (GrandTotal, AmountPaid, DueDate) — see
        // PaymentStatusCalculator. DueDate is optional (net terms).
        public decimal AmountPaid { get; set; }
        public DateTime? DueDate { get; set; }

        // ── Further tax (Sales Tax Act s.3(1A)) ──
        // Charged on a supply — typically to a buyer with no sales-tax
        // registration — and owed to FBR alongside the output tax.
        //
        // This one IS part of the supply's tax: same base as sales tax (the net
        // value of supply), on the sales-tax invoice, and INSIDE the grand
        // total:
        //     GrandTotal = Subtotal + GSTAmount + FurtherTaxAmount
        // It posts to its own liability account (ControlType.FurtherTaxPayable)
        // rather than into Output Sales Tax, so that account keeps reconciling
        // to GST on sales for the tax reports.
        //
        // DEFAULT IS NONE. A null rate means the operator did not select further
        // tax, which is how every document written before this existed reads and
        // how every new one starts — nothing is charged on a guess. Resolved by
        // Helpers/FurtherTaxCalculator, and the RESOLVED rate is stored so a
        // document keeps the rate it was actually issued at.
        public decimal? FurtherTaxRate { get; set; }
        public decimal FurtherTaxAmount { get; set; }

        // ── Withholding income tax (s.153) ──
        // Tax the CUSTOMER withholds at source when paying this invoice and
        // remits to FBR on our behalf. It sits on top of sales tax and is NOT on
        // the FBR sales-tax invoice — GrandTotal, GSTAmount and the PRAL payload
        // are unchanged. It only reduces what the customer pays:
        //     Collectible = GrandTotal − WithholdingTaxAmount
        // and posts Dr "WHT receivable", because the withheld slice is
        // reclaimable from FBR rather than lost.
        //
        // DEFAULT IS NONE, on the same reasoning as further tax. Mode is
        // implicit: a rate means rate mode, a null rate with an amount means
        // fixed-amount mode. See Helpers/WithholdingTaxCalculator.
        public decimal? WithholdingTaxRate { get; set; }
        public decimal WithholdingTaxAmount { get; set; }

        // FBR Digital Invoicing
        public int? DocumentType { get; set; }
        public string? PaymentMode { get; set; }
        public string? FbrInvoiceNumber { get; set; }
        public string? FbrIRN { get; set; }
        public DateTime? FbrReviewRequiredAt { get; set; }
        public DateTime? FbrReviewedAt { get; set; }
        public string? FbrStatus { get; set; }
        public DateTime? FbrSubmittedAt { get; set; }
        public string? FbrErrorMessage { get; set; }

        /// <summary>
        /// When true, this bill is excluded from the Validate All / Submit All
        /// bulk buttons. Operators toggle this for bills they deliberately
        /// don't want to report to FBR (e.g. internal sample invoices,
        /// cancelled-but-retained records). The per-bill Validate / Submit
        /// buttons still work — the flag gates BULK actions.
        /// 2026-07-02: the flag now ALSO gates inventory — an excluded bill
        /// holds no stock movements (its deduction is reversed on exclude and
        /// re-recorded on re-include, classified HS-coded lines only). The
        /// toggle is rejected once the bill is FBR-submitted.
        /// </summary>
        public bool IsFbrExcluded { get; set; }

        /// <summary>
        /// A credit or debit note can stand against a bill filed through our
        /// FBR link (it has an IRN) or one excluded from it, which the operator
        /// may have uploaded to FBR by hand. A note on an excluded bill is
        /// excluded too: it moves no stock and is never sent to FBR.
        /// </summary>
        public bool TakesNote => NoteAllowed(FbrStatus, FbrIRN, IsFbrExcluded);

        public static bool NoteAllowed(string? fbrStatus, string? fbrIrn, bool fbrExcluded) =>
            fbrStatus == "Submitted" && !string.IsNullOrWhiteSpace(fbrIrn) || fbrExcluded;

        /// <summary>
        /// True when this bill was created via the FBR Sandbox tab (used to
        /// validate scenarios against PRAL without consuming the company's
        /// real bill numbering). Demo bills:
        ///  • Use a separate number range starting at 900000+ so they never
        ///    collide with real bills.
        ///  • Do NOT bump the company's CurrentInvoiceNumber.
        ///  • Are filtered out of the regular Bills page by default.
        ///  • Are listed only in the FBR Sandbox tab.
        /// </summary>
        public bool IsDemo { get; set; }

        /// <summary>
        /// True when this bill has been VOIDED/CANCELLED. A cancelled bill
        /// keeps its <see cref="InvoiceNumber"/> (so the sequence stays
        /// gap-free — no renumbering), but is treated as a non-document
        /// everywhere it matters:
        ///   • Excluded from every dashboard KPI (like <see cref="IsDemo"/>).
        ///   • Cannot be edited or sent to FBR.
        ///   • Its linked delivery challans are released back to a billable
        ///     state so they can be re-billed.
        /// Only non-FBR-submitted bills can be cancelled — a submitted bill
        /// must be reversed with a Credit Note, never voided.
        /// </summary>
        public bool IsCancelled { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancelReason { get; set; }

        // ── Cancelled at the FBR portal (2026-09-03) ─────────────────────
        //
        // FBR allows a submitted invoice to be cancelled on their own portal
        // within 72 hours of filing. That happens THERE, not here, so this
        // records what the operator did rather than performing it: the IRN is
        // withdrawn at FBR and the document stops being a sale.
        //
        // Deliberately NOT IsCancelled. A void hides the bill; this one stays
        // visible and keeps its number, its IRN and its history, carrying a
        // marker that says the filing was withdrawn. It is dropped from the
        // Sales Report the same way a fully credit-noted invoice is.
        //
        // Null = still filed. Set = withdrawn at FBR on that date.
        public DateTime? FbrCancelledAt { get; set; }
        public string? FbrCancelledReason { get; set; }
        public string? FbrCancelledBy { get; set; }

        // ── Credit / Debit Note linkage (2026-07-01) ─────────────────────
        // A Credit Note (DocumentType 10) or Debit Note (DocumentType 9) is
        // itself an Invoice row that ADJUSTS an earlier FBR-submitted sale.
        // These fields link the note back to the original invoice.
        //
        // IMPORTANT: FbrIRN above always means "THIS document's own IRN"
        // (a note gets its own IRN when submitted). The *reference* to the
        // original invoice's IRN is stored separately here so submitting the
        // note never clobbers the reference. FbrService reads
        // OriginalInvoiceRefIRN for the FBR `invoiceRefNo` field on notes.

        /// <summary>Local FK to the original invoice this note reverses/adjusts. Null for ordinary sale invoices.</summary>
        public int? OriginalInvoiceId { get; set; }

        /// <summary>
        /// Local FK to the invoice this bill SUPPLEMENTS — a delta bill that
        /// bills quantity under-reported on an FBR-submitted original (see the
        /// post-submission correction flow). Null for ordinary bills and notes.
        /// Distinct from <see cref="OriginalInvoiceId"/>, which links a
        /// Credit/Debit note to the invoice it adjusts.
        /// </summary>
        public int? SupplementsInvoiceId { get; set; }

        /// <summary>
        /// The ORIGINAL invoice's FBR IRN (22 digits NTN / 28 digits CNIC).
        /// Sent to FBR as `invoiceRefNo` for Debit/Credit Notes (FBR 0026).
        /// Distinct from <see cref="FbrIRN"/>, which is this note's own IRN.
        /// </summary>
        public string? OriginalInvoiceRefIRN { get; set; }

        /// <summary>FBR reason for the note (goods returned, cancellation, etc). Required for notes (FBR 0027).</summary>
        public string? NoteReason { get; set; }

        /// <summary>Free-text remarks — required by FBR when the reason is "Others" (FBR 0028).</summary>
        public string? NoteReasonRemarks { get; set; }

        /// <summary>
        /// PERSISTED COMPUTED column (see AppDbContext): 0 = sale invoice,
        /// 1 = Debit Note (DocumentType 9), 2 = Credit Note (DocumentType 10).
        /// Each kind numbers from its own per-company sequence, so the
        /// (CompanyId, InvoiceNumber) uniqueness is scoped per kind — the
        /// unique index is (CompanyId, NoteKind, InvoiceNumber). Never set
        /// from code.
        /// </summary>
        public byte NoteKind { get; private set; }

        /// <summary>
        /// Notes only (null on sale invoices): whether this note moves
        /// inventory. Industry pattern (SAP returns-vs-credit-memo, Zoho
        /// restock-vs-credit-only): a goods return (Credit Note, reason
        /// "Return of goods"/"Cancellation of supply") re-enters stock; a
        /// value-only adjustment (discount, rate change, undercharge Debit
        /// Note) must NOT touch stock. Derived from the reason at creation,
        /// operator-overridable. Direction when true: Credit Note → IN,
        /// Debit Note → OUT (extra goods shipped).
        /// </summary>
        public bool? NoteAffectsStock { get; set; }

        // ── Purchase order (standalone bills) ────────────────────────────
        // For a challan-linked bill the PO is DERIVED from the linked
        // challans. A STANDALONE (no-challan) bill — including one billed
        // directly from a Sales Order — has no challan to carry the PO, so it
        // is stored here and set at bill time. Null for challan-linked bills
        // (their DTO PoNumber still derives from the challans).
        [System.ComponentModel.DataAnnotations.MaxLength(100)]
        public string? ManualChallanNumber { get; set; }

        /// <summary>
        /// Site / department of a STANDALONE bill, picked from the client's sites
        /// on the bill form. A challan-linked bill shows its challans' sites
        /// instead (Helpers/BillSite); this stays null for it.
        /// </summary>
        [System.ComponentModel.DataAnnotations.MaxLength(200)]
        public string? Site { get; set; }
        public string? PoNumber { get; set; }
        public DateTime? PoDate { get; set; }

        // ── Customer Document Handover (2026-08) ─────────────────────────
        // Tracks whether the printed customer copies (Bill + two Tax Invoice
        // copies) were PHYSICALLY handed to the customer — a business event,
        // distinct from FBR submission and from print history (operators
        // reprint, preview PDFs, print today / deliver tomorrow). Meaningful
        // only once FbrStatus == "Submitted"; the display status
        // (Pending / Delivered / —) is DERIVED at read time, never stored
        // (mirrors how payment status derives from AmountPaid). All three
        // columns are additive + nullable and touch no existing write path.
        // See FEATURE_CUSTOMER_DOC_HANDOVER.md.
        /// <summary>When the customer documents were handed over. Null = not yet handed over.</summary>
        public DateTime? HandoverAt { get; set; }
        /// <summary>Operator who marked handover. Null = system backfill (migrated) — so a migrated row shows no fabricated operator name.</summary>
        public int? HandoverByUserId { get; set; }
        /// <summary>Optional free-text handover note ("received by Ali at gate", "TCS #123"). Max 300 chars.</summary>
        public string? HandoverRemark { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Navigation
        public Company Company { get; set; } = null!;
        public Client Client { get; set; } = null!;
        public ICollection<InvoiceItem> Items { get; set; } = new List<InvoiceItem>();
        public ICollection<DeliveryChallan> DeliveryChallans { get; set; } = new List<DeliveryChallan>();

        /// <summary>Self-reference to the original invoice a Credit/Debit Note adjusts. Null for ordinary invoices.</summary>
        public Invoice? OriginalInvoice { get; set; }

        /// <summary>Self-reference to the invoice this delta bill supplements. Null for ordinary invoices.</summary>
        public Invoice? SupplementsInvoice { get; set; }

        /// <summary>Operator who marked the customer-document handover. Null when not yet handed over OR a system backfill (migrated).</summary>
        public User? HandoverBy { get; set; }
    }
}
