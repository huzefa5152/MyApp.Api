namespace MyApp.Api.DTOs
{
    // Data for printing a Delivery Challan
    public class PrintChallanDto
    {
        // The document's division (null = company-level). Carried so the Excel
        // export can resolve a division-scoped template, falling back to company.
        public int? DivisionId { get; set; }
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public int ChallanNumber { get; set; }
        public DateTime? DeliveryDate { get; set; }
        public string ClientName { get; set; } = "";
        public string? ClientAddress { get; set; }
        public string? ClientSite { get; set; }
        public string PoNumber { get; set; } = "";
        public DateTime? PoDate { get; set; }
        public string? IndentNo { get; set; }
        public List<PrintChallanItemDto> Items { get; set; } = new();
    }

    public class PrintChallanItemDto
    {
        public decimal Quantity { get; set; }
        public string Description { get; set; } = "";
        public string Unit { get; set; } = "";
    }

    // Data for printing a Bill (Invoice)
    public class PrintBillDto
    {
        public string TaxTreatment { get; set; } = "FBR";
        public string TaxLabel => MyApp.Api.Helpers.BillTaxTreatment.Label(TaxTreatment);
        // See PrintChallanDto.DivisionId — drives division-aware Excel export.
        public int? DivisionId { get; set; }
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public string? CompanyNTN { get; set; }
        public string? CompanySTRN { get; set; }
        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public List<int> ChallanNumbers { get; set; } = new();
        public List<DateTime?> ChallanDates { get; set; } = new();
        public string PoNumber { get; set; } = "";
        public DateTime? PoDate { get; set; }
        public string ClientName { get; set; } = "";
        public string? ClientAddress { get; set; }
        public string? ConcernDepartment { get; set; }
        public string? ClientNTN { get; set; }
        public string? ClientSTRN { get; set; }
        public decimal Subtotal { get; set; }
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public string AmountInWords { get; set; } = "";

        // ── Advance income tax collected from the buyer (236G / 236H) ──
        // Zero when the operator did not pick a section, so a template renders
        // the row only when there is something to charge -- the same shape the
        // withholding-tax line above uses.
        public string? AdvanceTaxSection { get; set; }
        public decimal? AdvanceTaxRate { get; set; }
        public decimal AdvanceTaxAmount { get; set; }

        /// <summary>
        /// Ready-made row label, e.g. "Advanced Income Tax 236-G", so the
        /// template does not have to assemble it. Empty when none applies.
        /// </summary>
        public string AdvanceTaxLabel { get; set; } = "";

        /// <summary>
        /// GrandTotal + AdvanceTaxAmount -- the client's "Total" row, which
        /// comes after Including and the advance-tax line on their format.
        /// Equal to GrandTotal when no advance tax applies.
        /// </summary>
        public decimal TotalWithAdvanceTax { get; set; }

        // Withholding tax (income-tax) — 0 when none. Templates render the WHT
        // line + net payable only when WithholdingTaxAmount > 0.
        public decimal? WithholdingTaxRate { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        public decimal BalanceDueAfterWht { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage, 0/null when none.
        /// A template must format it with {{fmtQty}}: {{fmt}} would print a
        /// fractional rate as 0%.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Further tax charged. Already INSIDE GrandTotal -- it is part
        /// of the supply's tax, not an adjustment sitting outside it.</summary>
        public decimal FurtherTaxAmount { get; set; }
        /// <summary>
        /// Subtotal + sales tax: what the item column adds up to, WITHOUT
        /// further tax. A totals block's "Including" line uses this, because
        /// GrandTotal now carries further tax as well and would double-count
        /// it against the Further Tax line beneath.
        /// </summary>
        public decimal TotalBeforeFurtherTax { get; set; }
        /// <summary>
        /// What the buyer actually pays: GrandTotal (which already includes
        /// further tax) less withholding, plus advance tax. Neither
        /// BalanceDueAfterWht (ignores advance tax) nor TotalWithAdvanceTax
        /// (ignores withholding) is that figure on a document carrying both.
        /// </summary>
        public decimal Collectible { get; set; }
        public string? PaymentTerms { get; set; }

        // ── FBR Digital Invoicing ────────────────────────────────────────
        // A Bill and a Tax Invoice are the SAME Invoice row printed through
        // two different templates, so a bill can perfectly well carry an IRN.
        // These mirror PrintTaxInvoiceDto exactly -- same names, same
        // semantics -- so one FBR block works in either template type and an
        // operator moving a design between them does not have to relearn the
        // fields. Null on a bill that was never filed, which is what keeps
        // {{#if fbrIRN}} from rendering an empty box.
        public string? FbrIRN { get; set; }

        /// <summary>
        /// The document's FBR reference number — the company's
        /// InvoiceNumberPrefix plus the document number, e.g. "PTC-52". A
        /// SEPARATE thing from InvoiceNumber (the internal sequence) and from
        /// FbrIRN (what FBR issues on acceptance). This is the reference the
        /// customer sees, so it prints and exports.
        /// </summary>
        public string? FbrInvoiceNumber { get; set; }
        public string? FbrStatus { get; set; }
        public DateTime? FbrSubmittedAt { get; set; }
        /// <summary>Verify-URL QR as a base64 PNG. See
        /// PrintTaxInvoiceDto.FbrQrPngDataUrl -- inlined so the printed PDF
        /// needs no external fetch. Merge field: {{{fbrQrPngDataUrl}}}
        /// (triple braces, or Handlebars escapes the data URI).</summary>
        public string? FbrQrPngDataUrl { get; set; }
        /// <summary>RELATIVE with no leading slash, for the reason
        /// PrintTaxInvoiceDto.FbrLogoUrl records at length: this installation
        /// mounts the ERP under /admin/, and a root-relative path 404s there.
        /// Merge field: {{fbrLogoUrl}}.</summary>
        public string FbrLogoUrl { get; set; } = "images/fbr-logo.png";

        public List<PrintBillItemDto> Items { get; set; } = new();
    }

    public class PrintBillItemDto
    {
        public int SNo { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        // Display-only columns for detailed commercial invoice layouts.
        public string? HSCode { get; set; }
        public decimal GSTRate { get; set; }
        public decimal ValueExclTax => LineTotal;
        public decimal GSTAmount => Math.Round(LineTotal * GSTRate / 100m, 2);
        public decimal TotalInclTax => LineTotal + GSTAmount;

    }

    // Data for printing a Sales Tax Invoice
    public class PrintTaxInvoiceDto
    {
        public string TaxTreatment { get; set; } = "FBR";
        public string TaxLabel => MyApp.Api.Helpers.BillTaxTreatment.Label(TaxTreatment);
        // See PrintChallanDto.DivisionId — drives division-aware Excel export.
        public int? DivisionId { get; set; }
        // Supplier (company) details
        public string SupplierName { get; set; } = "";
        public string? SupplierAddress { get; set; }
        public string? SupplierNTN { get; set; }
        public string? SupplierSTRN { get; set; }
        public string? SupplierPhone { get; set; }
        public string? SupplierLogoPath { get; set; }

        // The SAME issuer (our company / its division), ALSO exposed under the
        // company*/division* token names. TaxInvoice / Credit-Note / Debit-Note
        // templates all share this DTO, and a template may print the letterhead
        // logo via {{companyLogoPath}} / {{divisionLogoPath}} rather than
        // {{supplierLogoPath}} (e.g. the hand-authored Al-Qahera "Default"
        // templates do). Populating both makes the logo + letterhead render
        // regardless of which convention the active template was authored with.
        // (Cause of the "logo missing on Sales Tax Invoice print" bug — the
        // template referenced {{companyLogoPath}} but the DTO only filled
        // {{supplierLogoPath}}.) DivisionLogoPath is null for a company-level
        // invoice so a {{#if divisionLogoPath}}…{{else}}{{companyLogoPath}}…
        // {{/if}} falls back to the company logo.
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public string? CompanyNTN { get; set; }
        public string? CompanySTRN { get; set; }
        public string? DivisionName { get; set; }
        public string? DivisionBrandName { get; set; }
        public string? DivisionLogoPath { get; set; }
        public string? DivisionAddress { get; set; }
        public string? DivisionPhone { get; set; }
        public string? DivisionNTN { get; set; }
        public string? DivisionSTRN { get; set; }

        // Buyer (client) details
        public string BuyerName { get; set; } = "";
        public string? BuyerAddress { get; set; }
        public string? BuyerPhone { get; set; }
        public string? BuyerNTN { get; set; }
        public string? BuyerSTRN { get; set; }

        public int InvoiceNumber { get; set; }
        public DateTime Date { get; set; }
        public List<int> ChallanNumbers { get; set; } = new();
        public string PoNumber { get; set; } = "";
        public DateTime? PoDate { get; set; }
        public decimal Subtotal { get; set; }
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }

        // Whole-rupee totals for a template that prints the tax invoice
        // rounded. These are the SUM OF THE ROUNDED LINES, not the rounded
        // totals -- rounding n lines can drift from a separately-rounded total
        // by up to n/2 rupees, and a tax invoice whose column does not add up
        // is what a buyer's accountant rings about. Set by the builder, which
        // is the only place that can see the lines.
        public decimal SubtotalRounded { get; set; }
        public decimal GSTAmountRounded { get; set; }
        public decimal GrandTotalRounded { get; set; }
        /// <summary>
        /// Subtotal + sales tax in whole rupees -- what the item columns add
        /// up to, WITHOUT further tax. A template's TOTAL row uses this in the
        /// "Value Incl. Tax" column so that column sums to the lines above,
        /// then shows further tax on its own row and
        /// <see cref="GrandTotalRounded"/> as the document total beneath.
        /// </summary>
        public decimal TotalBeforeFurtherTaxRounded { get; set; }
        /// <summary>
        /// Subtotal + sales tax to the paisa -- the exact counterpart of
        /// <see cref="TotalBeforeFurtherTaxRounded"/>, for a template that prints
        /// 2dp rather than whole rupees. Needed for the same reason: a TOTAL row
        /// showing GrandTotal in the "Value Incl. Tax" column no longer sums to
        /// the lines above it once further tax is inside that total.
        /// </summary>
        public decimal TotalBeforeFurtherTax { get; set; }

        // Withholding tax (income-tax, s.153) -- 0 when none. The same three
        // fields PrintBillDto has carried all along; the tax invoice never
        // exposed them, so a template could not print the WHT line even though
        // the invoice stored it. Nothing is recomputed: the rate and amount are
        // the stored ones and the net comes from WithholdingTaxCalculator,
        // which is the only place the collectible balance is worked out.
        //
        // The rate is a DECIMAL percentage (0.1, 0.5, 2, 2.5), so a template
        // must format it with a helper that keeps decimals -- {{fmtQty}} -- and
        // not {{fmt}}, which rounds 0.1% to 0%.
        public decimal? WithholdingTaxRate { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        /// <summary>GrandTotal - WithholdingTaxAmount: what the buyer actually
        /// pays once the withheld slice goes to FBR. Equal to GrandTotal when
        /// no withholding applies.</summary>
        public decimal BalanceDueAfterWht { get; set; }
        /// <summary>Further tax (s.3(1A)) rate as a percentage, 0/null when none.
        /// A template must format it with {{fmtQty}}: {{fmt}} would print a
        /// fractional rate as 0%.</summary>
        public decimal? FurtherTaxRate { get; set; }
        /// <summary>Further tax charged. Already INSIDE GrandTotal -- it is part
        /// of the supply's tax, not an adjustment sitting outside it.</summary>
        public decimal FurtherTaxAmount { get; set; }

        /// <summary>
        /// What the buyer actually pays with BOTH income taxes applied:
        /// GrandTotal - WithholdingTaxAmount + AdvanceTaxAmount (CLAUDE.md
        /// 5b-5). Withholding is deducted and advance tax is collected, so a
        /// document carrying both is served by neither BalanceDueAfterWht
        /// (ignores advance tax) nor TotalWithAdvanceTax (ignores
        /// withholding) -- a template using either printed a wrong final
        /// total on any invoice that had both.
        /// </summary>
        public decimal Collectible { get; set; }

        /// <summary>
        /// Collectible for a template printing whole rupees, built from the
        /// ROUNDED parts: GrandTotalRounded, less the rounded withholding,
        /// plus the rounded advance tax. So the figures on the page add up to
        /// the figure at the bottom, which is the arithmetic a reader checks.
        /// </summary>
        public decimal CollectibleRounded { get; set; }
        /// <summary>
        /// AmountInWords for <see cref="GrandTotalRounded"/>. A rounded template
        /// must use this one: AmountInWords is the words for the exact total
        /// rounded once, which can sit a rupee above the sum of the rounded
        /// lines, and a document whose words contradict its own total row is
        /// worse than one that shows paisa.
        /// </summary>
        public string AmountInWordsRounded { get; set; } = "";
        public string AmountInWords { get; set; } = "";

        // ── Advance income tax collected from the buyer (236G / 236H) ──
        // Zero when the operator did not pick a section, so a template renders
        // the row only when there is something to charge -- the same shape the
        // withholding-tax line above uses.
        public string? AdvanceTaxSection { get; set; }
        public decimal? AdvanceTaxRate { get; set; }
        public decimal AdvanceTaxAmount { get; set; }

        /// <summary>
        /// Ready-made row label, e.g. "Advanced Income Tax 236-G", so the
        /// template does not have to assemble it. Empty when none applies.
        /// </summary>
        public string AdvanceTaxLabel { get; set; } = "";

        /// <summary>
        /// GrandTotal + AdvanceTaxAmount -- the client's "Total" row, which
        /// comes after Including and the advance-tax line on their format.
        /// Equal to GrandTotal when no advance tax applies.
        /// </summary>
        public decimal TotalWithAdvanceTax { get; set; }


        // FBR Digital Invoicing
        public string? FbrIRN { get; set; }

        /// <summary>
        /// The document's FBR reference number — the company's
        /// InvoiceNumberPrefix plus the document number, e.g. "PTC-52". A
        /// SEPARATE thing from InvoiceNumber (the internal sequence) and from
        /// FbrIRN (what FBR issues on acceptance). This is the reference the
        /// customer sees, so it prints and exports.
        /// </summary>
        public string? FbrInvoiceNumber { get; set; }
        public string? FbrStatus { get; set; }
        public DateTime? FbrSubmittedAt { get; set; }
        /// <summary>
        /// Pre-rendered QR PNG encoded as a `data:image/png;base64,...` URI.
        /// Populated by InvoiceService when FbrIRN is set so the print
        /// template can embed the QR inline (no external HTTP, works in
        /// PDF + offline, no IRN leak to a third-party renderer).
        /// Merge field: {{{fbrQrPngDataUrl}}} (triple braces to avoid HTML
        /// escaping the data URI).
        /// </summary>
        public string? FbrQrPngDataUrl { get; set; }
        /// <summary>
        /// Path to the deployed FBR logo asset, served by app.UseStaticFiles()
        /// from wwwroot/ — it does not depend on the gitignored runtime data/
        /// folder. Merge field: {{fbrLogoUrl}}.
        ///
        /// RELATIVE, with no leading slash, on purpose (CLAUDE.md 5c-2). The
        /// file ships in the frontend bundle, so it is served under the app's
        /// base path, and this installation mounts the ERP at "/admin/". While
        /// this was root-relative it resolved to {origin}/images/fbr-logo.png
        /// and 404'd, so the FBR logo was missing from every printed tax
        /// invoice here; the same string works at either mount point once the
        /// base href mergeTemplate injects is allowed to apply to it.
        ///
        /// Only ever rendered in the browser through mergeTemplate, which is
        /// what supplies that base — no server-side renderer reads this.
        /// </summary>
        public string FbrLogoUrl { get; set; } = "images/fbr-logo.png";

        // ── Credit / Debit note fields ───────────────────────────────────
        // Populated only when the printed row is a note (DocumentType 9/10);
        // null on ordinary sales invoices so existing TaxInvoice templates
        // are unaffected. CreditNote/DebitNote templates bind these via
        // {{originalInvoiceNumber}}, {{noteReason}}, {{noteKindLabel}}, etc.
        public string? NoteKindLabel { get; set; }        // "Credit Note" | "Debit Note"
        public int? OriginalInvoiceNumber { get; set; }
        public DateTime? OriginalInvoiceDate { get; set; }
        public string? OriginalInvoiceRefIRN { get; set; }
        public string? NoteReason { get; set; }
        public string? NoteReasonRemarks { get; set; }

        public List<PrintTaxItemDto> Items { get; set; } = new();
    }

    public class PrintTaxItemDto
    {
        public string ItemTypeName { get; set; } = "";
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>Net unit price (pre-tax). Lets the tax-invoice template render a
        /// "Unit price" column like Manager's; = line ValueExclTax / Quantity.</summary>
        public decimal UnitPrice { get; set; }
        public decimal ValueExclTax { get; set; }
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal TotalInclTax { get; set; }

        // Whole-rupee versions of the three money columns, for a template that
        // prints the tax invoice rounded. Derived, never stored, so they cannot
        // drift from the exact figures beside them. The document's totals are
        // the SUM of these (see PrintTaxInvoiceDto.SubtotalRounded), which is
        // what keeps the printed column adding up.
        public decimal ValueExclTaxRounded => Math.Round(ValueExclTax, 0, MidpointRounding.AwayFromZero);
        public decimal GSTAmountRounded    => Math.Round(GSTAmount,    0, MidpointRounding.AwayFromZero);
        public decimal TotalInclTaxRounded => ValueExclTaxRounded + GSTAmountRounded;
        /// <summary>
        /// HS Code copied from the InvoiceItem (which inherits it from
        /// the ItemType picked on the line). Null/empty when the row is
        /// against an un-classified item type. Surfaced in tax-invoice
        /// templates as {{this.hsCode}} so the template can render
        /// "&lt;hsCode&gt; - &lt;description&gt;" when present, falling
        /// back to plain "&lt;description&gt;" when the line has no HS
        /// Code (typical guard: {{#if this.hsCode}}{{this.hsCode}} -
        /// {{this.description}}{{else}}{{this.description}}{{/if}}).
        /// </summary>
        public string? HSCode { get; set; }
    }

    // Data for printing a Sales Quote (priced — mirrors PrintBillDto)
    public class PrintQuoteDto
    {
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public string? CompanyNTN { get; set; }
        public string? CompanySTRN { get; set; }
        // Division ("sub-company") branding — filled from the quote's Division
        // when one is tagged; null for company-level quotes (templates can fall
        // back to the company fields via {{#if divisionLogoPath}}…{{else}}…).
        public string? DivisionName { get; set; }
        public string? DivisionBrandName { get; set; }
        public string? DivisionLogoPath { get; set; }
        public string? DivisionAddress { get; set; }
        public string? DivisionPhone { get; set; }
        public string? DivisionNTN { get; set; }
        public string? DivisionSTRN { get; set; }
        public string? DivisionEmail { get; set; }
        public int QuoteNumber { get; set; }
        public DateTime Date { get; set; }
        public DateTime? ValidUntil { get; set; }
        public string? CustomerEnquiryRef { get; set; }
        public DateTime? EnquiryDate { get; set; }
        public string ClientName { get; set; } = "";
        public string? ClientAddress { get; set; }
        public string? ClientNTN { get; set; }
        public string? ClientSTRN { get; set; }
        public decimal Subtotal { get; set; }
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public string AmountInWords { get; set; } = "";
        public string? Notes { get; set; }
        /// <summary>
        /// True when at least one line carries a product photo. Templates wrap
        /// the image column in {{#if hasLineImages}} so a photo-free quote
        /// prints exactly as it did before the feature existed.
        /// </summary>
        public bool HasLineImages { get; set; }
        public List<PrintQuoteItemDto> Items { get; set; } = new();
    }

    public class PrintQuoteItemDto
    {
        public int SNo { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        public decimal Quantity { get; set; }
        // Named "Uom" (not "UOM") so the default camelCase JSON key is a clean
        // "uom" — matching the {{this.uom}} merge token in the templates.
        public string Uom { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        /// <summary>
        /// Relative URL of this line's product photo, or null. Rendered as
        /// {{this.imagePath}} — resolves against the &lt;base href&gt; the print
        /// popup injects, same as the company logo.
        /// </summary>
        public string? ImagePath { get; set; }
    }

    // Data for printing a Sales Order (quantity-only — mirrors PrintChallanDto
    // plus the delivered/remaining fulfilment columns)
    public class PrintOrderDto
    {
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public int SalesOrderNumber { get; set; }
        public DateTime OrderDate { get; set; }
        public DateTime? RequiredDate { get; set; }
        public string? CustomerPoNumber { get; set; }
        public DateTime? CustomerPoDate { get; set; }
        /// <summary>Fulfilment roll-up shown on the printed order ({{status}}).</summary>
        public string Status { get; set; } = "";
        public string ClientName { get; set; } = "";
        public string? ClientAddress { get; set; }
        public string? Site { get; set; }
        public List<PrintOrderItemDto> Items { get; set; } = new();
    }

    public class PrintOrderItemDto
    {
        public int SNo { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        public decimal Quantity { get; set; }
        // See PrintQuoteItemDto.Uom — clean camelCase "uom" key.
        public string Uom { get; set; } = "";
        public decimal DeliveredQuantity { get; set; }
        public decimal RemainingQuantity { get; set; }
    }

    // Data for printing a Purchase Bill (priced — the tenant company is the
    // BUYER; supplier* fields carry the vendor party, company* the tenant)
    public class PrintPurchaseBillDto
    {
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public string? CompanyNTN { get; set; }
        public string? CompanySTRN { get; set; }
        // Division ("sub-company") branding — null for company-level bills.
        public string? DivisionName { get; set; }
        public string? DivisionBrandName { get; set; }
        public string? DivisionLogoPath { get; set; }
        public string? DivisionAddress { get; set; }
        public string? DivisionPhone { get; set; }
        public string? DivisionNTN { get; set; }
        public string? DivisionSTRN { get; set; }
        public string? DivisionEmail { get; set; }
        public string SupplierName { get; set; } = "";
        public string? SupplierAddress { get; set; }
        public string? SupplierPhone { get; set; }
        public string? SupplierNTN { get; set; }
        public string? SupplierSTRN { get; set; }
        public int PurchaseBillNumber { get; set; }
        public DateTime Date { get; set; }
        public string? SupplierBillNumber { get; set; }
        public string? SupplierIRN { get; set; }
        public string? PaymentTerms { get; set; }
        public DateTime? DueDate { get; set; }
        public List<int> GoodsReceiptNumbers { get; set; } = new();
        public List<int> LinkedSaleBillNumbers { get; set; } = new();
        public decimal Subtotal { get; set; }
        public decimal GSTRate { get; set; }
        public decimal GSTAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public string AmountInWords { get; set; } = "";
        // Withholding tax (income-tax) — 0 when none.
        public decimal? WithholdingTaxRate { get; set; }
        public decimal WithholdingTaxAmount { get; set; }
        public decimal BalanceDueAfterWht { get; set; }
        public List<PrintPurchaseBillItemDto> Items { get; set; } = new();
    }

    public class PrintPurchaseBillItemDto
    {
        public int SNo { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        public decimal Quantity { get; set; }
        public string UOM { get; set; } = "";
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        public string? HSCode { get; set; }
    }

    // Data for printing a Goods Receipt Note (quantity-only — mirrors
    // PrintChallanDto on the purchase side)
    public class PrintGoodsReceiptDto
    {
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        // Division ("sub-company") branding — null for company-level receipts.
        public string? DivisionName { get; set; }
        public string? DivisionBrandName { get; set; }
        public string? DivisionLogoPath { get; set; }
        public string? DivisionAddress { get; set; }
        public string? DivisionPhone { get; set; }
        public string? DivisionNTN { get; set; }
        public string? DivisionSTRN { get; set; }
        public string? DivisionEmail { get; set; }
        public string SupplierName { get; set; } = "";
        public string? SupplierAddress { get; set; }
        public string? SupplierPhone { get; set; }
        public int GoodsReceiptNumber { get; set; }
        public DateTime ReceiptDate { get; set; }
        public string? SupplierChallanNumber { get; set; }
        public int? PurchaseBillNumber { get; set; }
        public string? Site { get; set; }
        public string Status { get; set; } = "";
        public List<PrintGoodsReceiptItemDto> Items { get; set; } = new();
    }

    public class PrintGoodsReceiptItemDto
    {
        public int SNo { get; set; }
        public string ItemTypeName { get; set; } = "";
        public string Description { get; set; } = "";
        public int Quantity { get; set; }
        // Matches the Challan item convention — templates bind {{this.unit}}.
        public string Unit { get; set; } = "";
    }

    // Data for printing a PURCHASE (supplier-side) Debit Note. It reuses the
    // existing "DebitNote" print template, so the field names mirror that
    // template's merge model: the letterhead/issuer block binds the {{supplier*}}
    // tokens (= OUR company / division), and the counterparty block binds the
    // {{buyer*}} tokens (= the supplier we're debiting). {{invoiceNumber}} is the
    // note's own number. FBR tokens stay empty — a purchase debit note isn't an
    // FBR document.
    public class PrintPurchaseDebitNoteDto
    {
        // Issuer letterhead — our company (or its division) → template {{supplier*}}
        public string SupplierName { get; set; } = "";
        public string? SupplierLogoPath { get; set; }
        public string? SupplierAddress { get; set; }
        public string? SupplierPhone { get; set; }
        public string? SupplierNTN { get; set; }
        public string? SupplierSTRN { get; set; }
        // The SAME issuer, ALSO exposed under the company*/division* token names.
        // The "DebitNote" print template type is shared: the built-in starter binds
        // the issuer via {{supplier*}}, but hand-authored/company templates (e.g. the
        // Al-Qahera "Default", which prints the logo via {{companyLogoPath}}) use the
        // company-letterhead convention. Populating both makes the logo + issuer
        // block render regardless of which convention the active template uses.
        // (Was the cause of the "logo missing on purchase debit note print" bug —
        // the template referenced {{companyLogoPath}} but the DTO only filled
        // {{supplierLogoPath}}.) DivisionLogoPath stays null for a company-level note
        // so a {{#if divisionLogoPath}}…{{else}}{{companyLogoPath}}…{{/if}} falls back.
        public int? DivisionId { get; set; }
        public string CompanyBrandName { get; set; } = "";
        public string? CompanyLogoPath { get; set; }
        public string? CompanyAddress { get; set; }
        public string? CompanyPhone { get; set; }
        public string? CompanyNTN { get; set; }
        public string? CompanySTRN { get; set; }
        public string? DivisionName { get; set; }
        public string? DivisionBrandName { get; set; }
        public string? DivisionLogoPath { get; set; }
        public string? DivisionAddress { get; set; }
        public string? DivisionPhone { get; set; }
        public string? DivisionNTN { get; set; }
        public string? DivisionSTRN { get; set; }
        // Counterparty — the supplier being debited → template {{buyer*}}
        public string BuyerName { get; set; } = "";
        public string? BuyerAddress { get; set; }
        public string? BuyerPhone { get; set; }
        public string? BuyerNTN { get; set; }
        public string? BuyerSTRN { get; set; }
        // The note itself
        public string InvoiceNumber { get; set; } = "";     // the debit-note number
        public DateTime Date { get; set; }
        public decimal Subtotal { get; set; }
        public decimal GstRate { get; set; }
        public decimal GstAmount { get; set; }
        public decimal GrandTotal { get; set; }
        public string AmountInWords { get; set; } = "";
        public string? OriginalInvoiceNumber { get; set; }  // supplier's own reference
        public string NoteKindLabel { get; set; } = "Debit Note";
        public List<PrintPurchaseDebitNoteItemDto> Items { get; set; } = new();
    }

    public class PrintPurchaseDebitNoteItemDto
    {
        public string? ItemTypeName { get; set; }
        public decimal Quantity { get; set; }
        public string? Uom { get; set; }
        public string Description { get; set; } = "";
        public string? HsCode { get; set; }
        public decimal ValueExclTax { get; set; }
        public decimal GstRate { get; set; }
        public decimal GstAmount { get; set; }
        public decimal TotalInclTax { get; set; }
    }
}
