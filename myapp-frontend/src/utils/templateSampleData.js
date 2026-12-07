/**
 * Shared print-template metadata + preview machinery.
 *
 * Single source of truth for: the document-type list, per-type sample merge
 * data, the built-in default template per type, and the branding-enriched
 * preview builder. Consumed by the Template Editor, the Starter Gallery, and
 * the Apply-Starter comparison — so a live preview renders identically
 * wherever it appears.
 */
import { mergeTemplate } from "./templateEngine";
import {
  defaultChallanTemplate, defaultBillTemplate, defaultTaxInvoiceTemplate,
} from "./defaultTemplates";
import { defaultQuoteTemplate, defaultOrderTemplate } from "./salesDocTemplates";
import {
  defaultCreditNoteTemplate, defaultDebitNoteTemplate,
  defaultPurchaseBillTemplate, defaultGoodsReceiptTemplate,
} from "./purchaseNoteDocTemplates";
import {
  defaultReceiptTemplate, defaultPaymentTemplate, defaultTransferTemplate,
  defaultJournalEntryTemplate, defaultWithholdingTaxTemplate,
} from "./accountingDocTemplates";

// Placeholder line photos for the Sales Quote preview — inline SVG data URIs
// so the starter gallery / editor preview shows the Image column without
// depending on any uploaded file. Deliberately different aspect ratios: they
// prove a template letterboxes photos instead of stretching rows.
const SAMPLE_LINE_PHOTO = "data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIzMjAiIGhlaWdodD0iMjQwIiB2aWV3Qm94PSIwIDAgMzIwIDI0MCI+PHJlY3Qgd2lkdGg9IjMyMCIgaGVpZ2h0PSIyNDAiIHJ4PSI2IiBmaWxsPSJyZ2IoMzgsODYsMTQ1KSIvPjxjaXJjbGUgY3g9IjEwMiIgY3k9Ijg2IiByPSIyNiIgZmlsbD0icmdiYSgyNTUsMjU1LDI1NSwuNzUpIi8+PHBhdGggZD0iTTM4IDE5NiBMMTM0IDExMCBMMTk4IDE2MyBMMjQzIDEzMiBMMjg4IDE5NiBaIiBmaWxsPSJyZ2JhKDI1NSwyNTUsMjU1LC44NSkiLz48dGV4dCB4PSI1MCUiIHk9IjIyOCIgdGV4dC1hbmNob3I9Im1pZGRsZSIgZm9udC1mYW1pbHk9IkFyaWFsIiBmb250LXNpemU9IjMxIiBmaWxsPSJyZ2JhKDI1NSwyNTUsMjU1LC45NSkiPlNBTVBMRSBQSE9UTzwvdGV4dD48L3N2Zz4=";
const SAMPLE_LINE_PHOTO_TALL = "data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIyMDAiIGhlaWdodD0iMzAwIiB2aWV3Qm94PSIwIDAgMjAwIDMwMCI+PHJlY3Qgd2lkdGg9IjIwMCIgaGVpZ2h0PSIzMDAiIHJ4PSI2IiBmaWxsPSJyZ2IoMTUwLDcyLDQyKSIvPjxjaXJjbGUgY3g9IjY0IiBjeT0iMTA4IiByPSIyMiIgZmlsbD0icmdiYSgyNTUsMjU1LDI1NSwuNzUpIi8+PHBhdGggZD0iTTI0IDI0NSBMODQgMTM4IEwxMjQgMjA0IEwxNTIgMTY1IEwxODAgMjQ1IFoiIGZpbGw9InJnYmEoMjU1LDI1NSwyNTUsLjg1KSIvPjx0ZXh0IHg9IjUwJSIgeT0iMjg1IiB0ZXh0LWFuY2hvcj0ibWlkZGxlIiBmb250LWZhbWlseT0iQXJpYWwiIGZvbnQtc2l6ZT0iMjYiIGZpbGw9InJnYmEoMjU1LDI1NSwyNTUsLjk1KSI+VEFMTCBQSE9UTzwvdGV4dD48L3N2Zz4=";

// The importer prints one sales document, the Invoice (TemplateType
// "TaxInvoice"). "Bill" is hidden from every list, editor and gallery — hidden,
// not deleted: existing Bill rows stay in the database and a portal set to one
// keeps printing it.
export const TEMPLATE_TYPES = [
  { value: "Challan", label: "Delivery Challan" },
  { value: "TaxInvoice", label: "Invoice" },
  { value: "SalesQuote", label: "Sales Quote" },
  { value: "SalesOrder", label: "Sales Order" },
  { value: "CreditNote", label: "Credit Note" },
  { value: "DebitNote", label: "Debit Note" },
  { value: "PurchaseBill", label: "Purchase Bill" },
  { value: "GoodsReceipt", label: "Goods Receipt" },
  { value: "Receipt", label: "Receipt Voucher" },
  { value: "Payment", label: "Payment Voucher" },
  { value: "Transfer", label: "Fund Transfer" },
  { value: "JournalEntry", label: "Journal Voucher" },
  { value: "WithholdingTaxReceipt", label: "Withholding Tax Receipt" },
];

// Whether a template type is offered on this line (Bill is not).
export const isOfferedTemplateType = (type) => TEMPLATE_TYPES.some((t) => t.value === type);

export const TEMPLATE_TYPE_LABEL = {
  ...Object.fromEntries(TEMPLATE_TYPES.map((t) => [t.value, t.label])),
  Bill: "Bill (retired)",
};

const SAMPLE_BRANDING = {
  companyBrandName: "SAMPLE COMPANY",
  companyLogoPath: "",
  companyAddress: "123 Business Street,\nCity, Country",
  companyPhone: "0300-1234567",
  companyNTN: "1234567-8",
  companySTRN: "1234567890123",
};

export const SAMPLE_DATA = {
  Receipt: {
    ...SAMPLE_BRANDING,
    reference: "RCV-12",
    date: new Date().toISOString(),
    contactType: "Client",
    contactName: "Sample Client Pvt Ltd",
    contactAddress: "Client Address,\nCity",
    contactPhone: "0321-7654321",
    method: "Bank Transfer",
    bankAccountName: "Meezan Bank — Current 0123",
    chequeNumber: "004521",
    chequeDate: new Date().toISOString(),
    description: "Payment received against outstanding invoices",
    amount: 177000,
    amountInWords: "One Hundred Seventy Seven Thousand Rupees Only",
    allocations: [
      { sNo: 1, documentLabel: "Invoice #501", date: new Date().toISOString(), amount: 100000 },
      { sNo: 2, documentLabel: "Invoice #498", date: new Date().toISOString(), amount: 77000 },
    ],
  },
  Payment: {
    ...SAMPLE_BRANDING,
    reference: "PMT-8",
    date: new Date().toISOString(),
    contactType: "Supplier",
    contactName: "Sample Supplier Co.",
    contactAddress: "Supplier Address,\nCity",
    contactPhone: "0300-1112223",
    method: "Cheque",
    bankAccountName: "HBL — Current 9988",
    chequeNumber: "778812",
    chequeDate: new Date().toISOString(),
    description: "Payment made against purchase bills",
    amount: 250000,
    amountInWords: "Two Hundred Fifty Thousand Rupees Only",
    allocations: [
      { sNo: 1, documentLabel: "Bill #45", date: new Date().toISOString(), amount: 150000 },
      { sNo: 2, documentLabel: "Bill #52", date: new Date().toISOString(), amount: 100000 },
    ],
  },
  Transfer: {
    ...SAMPLE_BRANDING,
    reference: "TRF-7",
    date: new Date().toISOString(),
    fromAccountName: "Cash in Hand",
    toAccountName: "Meezan Bank — Current 0123",
    description: "Cash deposited to bank",
    amount: 500000,
    amountInWords: "Five Hundred Thousand Rupees Only",
  },
  JournalEntry: {
    ...SAMPLE_BRANDING,
    reference: "JE-14",
    entryNo: 14,
    date: new Date().toISOString(),
    narration: "Depreciation charged for the month of June",
    totalDebit: 45000,
    totalCredit: 45000,
    lines: [
      { sNo: 1, accountCode: "5200", accountName: "Depreciation Expense", description: "Monthly depreciation", debit: 45000, credit: 0 },
      { sNo: 2, accountCode: "1500", accountName: "Accumulated Depreciation", description: "", debit: 0, credit: 45000 },
    ],
  },
  WithholdingTaxReceipt: {
    ...SAMPLE_BRANDING,
    receiptNumber: 23,
    date: new Date().toISOString(),
    customerName: "Sample Client Pvt Ltd",
    customerAddress: "Client Address,\nCity",
    customerNTN: "9876543-2",
    customerSTRN: "9876543210987",
    description: "Tax withheld on supply of goods under section 153(1)",
    amount: 8850,
    amountInWords: "Eight Thousand Eight Hundred Fifty Rupees Only",
  },
  Challan: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street,\nCity, Country",
    companyPhone: "Contact Person\n0300-1234567",
    challanNumber: 1001,
    deliveryDate: new Date().toISOString(),
    clientName: "Sample Client Pvt Ltd",
    clientAddress: "Client Address",
    poNumber: "PO-2025-001",
    items: [
      { quantity: 10, description: "Sample Item One" },
      { quantity: 5, description: "Sample Item Two" },
      { quantity: 8, description: "Sample Item Three" },
    ],
  },
  Bill: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street, City",
    companyPhone: "0300-1234567",
    companyNTN: "1234567-8",
    companySTRN: "1234567890123",
    invoiceNumber: 501,
    fbrInvoiceNumber: "INV-501",
    date: new Date().toISOString(),
    challanNumbers: [1001, 1002],
    challanDates: [new Date().toISOString()],
    poNumber: "PO-2025-001",
    poDate: new Date().toISOString(),
    clientName: "Sample Client Pvt Ltd",
    clientNTN: "9876543-2",
    clientSTRN: "9876543210987",
    concernDepartment: "Main Office",
    subtotal: 150000,
    gstRate: 18,
    gstAmount: 27000,
    // All three taxes carry a value so the starter gallery and the editor
    // preview show every block a design can render (2026-09-11). Templates
    // print each only when its amount is non-zero. The figures tie up:
    //   further tax s.3(1A)  4%   of 150,000            =  6,000
    //   grand total          150,000 + 27,000 + 6,000   = 183,000
    //   withholding s.153    4.5% of 150,000            =  6,750  (deducted)
    //   advance tax 236G     0.1% of 183,000            =    183  (added)
    //   collectible          183,000 - 6,750 + 183      = 176,433
    furtherTaxRate: 4,
    furtherTaxAmount: 6000,
    totalBeforeFurtherTax: 177000,
    grandTotal: 183000,
    withholdingTaxRate: 4.5,
    withholdingTaxAmount: 6750,
    balanceDueAfterWht: 176250,
    advanceTaxSection: "236G",
    advanceTaxFilerActive: true,
    advanceTaxRate: 0.1,
    advanceTaxAmount: 183,
    advanceTaxLabel: "Advanced Income Tax 236-G",
    totalWithAdvanceTax: 183183,
    collectible: 176433,
    // Whole-rupee variants the rounded designs bind.
    subtotalRounded: 150000,
    gstAmountRounded: 27000,
    totalBeforeFurtherTaxRounded: 177000,
    grandTotalRounded: 183000,
    collectibleRounded: 176433,
    amountInWords: "One Hundred Eighty Three Thousand Rupees Only",
    amountInWordsRounded: "One Hundred Eighty Three Thousand Rupees Only",
    items: [
      { sNo: 1, quantity: 10, description: "Sample Item One", itemTypeName: "Pneumatic", hsCode: "8412.3900", unitPrice: 8000, lineTotal: 80000, valueExclTax: 80000, gstRate: 18, gstAmount: 14400, totalInclTax: 94400 },
      { sNo: 2, quantity: 5, description: "Sample Item Two", itemTypeName: "Pneumatic", hsCode: "8412.3900", unitPrice: 14000, lineTotal: 70000, valueExclTax: 70000, gstRate: 18, gstAmount: 12600, totalInclTax: 82600 },
    ],
    // FBR digital invoicing -- preview values so the {{#if fbrIRN}} block
    // actually draws in the editor. Real values come from the print DTO.
    fbrIRN: "4230193299489DISAMPLE0000001",
    fbrStatus: "Submitted",
    fbrSubmittedAt: "2026-09-08T10:15:00",
    fbrQrPngDataUrl: "data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='96' height='96'%3E%3Crect width='96' height='96' fill='%23fff'/%3E%3Crect x='6' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='66' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='6' y='66' width='24' height='24' fill='%23000'/%3E%3Crect x='42' y='42' width='12' height='12' fill='%23000'/%3E%3Ctext x='48' y='88' font-size='9' text-anchor='middle' font-family='sans-serif'%3Esample QR%3C/text%3E%3C/svg%3E",
    fbrLogoUrl: "images/fbr-logo.png",
  },
  TaxInvoice: {
    supplierName: "SAMPLE COMPANY",
    supplierAddress: "123 Business Street, City",
    supplierPhone: "0300-1234567",
    supplierNTN: "1234567-8",
    supplierSTRN: "1234567890123",
    buyerName: "Sample Client Pvt Ltd",
    buyerAddress: "Client Address, City",
    buyerNTN: "9876543-2",
    buyerSTRN: "9876543210987",
    invoiceNumber: 501,
    fbrInvoiceNumber: "INV-501",
    date: new Date().toISOString(),
    challanNumbers: [1001, 1002],
    poNumber: "PO-2025-001",
    poDate: new Date().toISOString(),
    subtotal: 150000,
    gstRate: 18,
    gstAmount: 27000,
    // All three taxes carry a value so the starter gallery and the editor
    // preview show every block a design can render (2026-09-11). Templates
    // print each only when its amount is non-zero. The figures tie up:
    //   further tax s.3(1A)  4%   of 150,000            =  6,000
    //   grand total          150,000 + 27,000 + 6,000   = 183,000
    //   withholding s.153    4.5% of 150,000            =  6,750  (deducted)
    //   advance tax 236G     0.1% of 183,000            =    183  (added)
    //   collectible          183,000 - 6,750 + 183      = 176,433
    furtherTaxRate: 4,
    furtherTaxAmount: 6000,
    totalBeforeFurtherTax: 177000,
    grandTotal: 183000,
    withholdingTaxRate: 4.5,
    withholdingTaxAmount: 6750,
    balanceDueAfterWht: 176250,
    advanceTaxSection: "236G",
    advanceTaxFilerActive: true,
    advanceTaxRate: 0.1,
    advanceTaxAmount: 183,
    advanceTaxLabel: "Advanced Income Tax 236-G",
    totalWithAdvanceTax: 183183,
    collectible: 176433,
    // Whole-rupee variants the rounded designs bind.
    subtotalRounded: 150000,
    gstAmountRounded: 27000,
    totalBeforeFurtherTaxRounded: 177000,
    grandTotalRounded: 183000,
    collectibleRounded: 176433,
    amountInWords: "One Hundred Eighty Three Thousand Rupees Only",
    amountInWordsRounded: "One Hundred Eighty Three Thousand Rupees Only",
    items: [
      { quantity: 10, uom: "Pcs", description: "Sample Item One", itemTypeName: "Pneumatic", valueExclTax: 80000, gstRate: 18, gstAmount: 14400, totalInclTax: 94400, valueExclTaxRounded: 80000, gstAmountRounded: 14400, totalInclTaxRounded: 94400 },
      { quantity: 5, uom: "Pcs", description: "Sample Item Two", itemTypeName: "Hydraulic", valueExclTax: 70000, gstRate: 18, gstAmount: 12600, totalInclTax: 82600, valueExclTaxRounded: 70000, gstAmountRounded: 12600, totalInclTaxRounded: 82600 },
    ],
    // FBR digital invoicing -- preview values so the {{#if fbrIRN}} block
    // actually draws in the editor. Real values come from the print DTO.
    fbrIRN: "4230193299489DISAMPLE0000001",
    fbrStatus: "Submitted",
    fbrSubmittedAt: "2026-09-08T10:15:00",
    fbrQrPngDataUrl: "data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='96' height='96'%3E%3Crect width='96' height='96' fill='%23fff'/%3E%3Crect x='6' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='66' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='6' y='66' width='24' height='24' fill='%23000'/%3E%3Crect x='42' y='42' width='12' height='12' fill='%23000'/%3E%3Ctext x='48' y='88' font-size='9' text-anchor='middle' font-family='sans-serif'%3Esample QR%3C/text%3E%3C/svg%3E",
    fbrLogoUrl: "images/fbr-logo.png",
  },
  SalesQuote: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street, City",
    companyPhone: "0300-1234567",
    companyNTN: "1234567-8",
    companySTRN: "1234567890123",
    divisionName: "NORTH DIVISION",
    divisionBrandName: "NORTH DIVISION",
    divisionLogoPath: "",
    divisionAddress: "Division Office, City",
    divisionPhone: "0300-7654321",
    divisionNTN: "1112223-4",
    divisionSTRN: "1112223334445",
    divisionEmail: "sales@northdivision.example",
    quoteNumber: 12,
    date: new Date().toISOString(),
    validUntil: new Date().toISOString(),
    customerEnquiryRef: "RFQ-2026-045",
    enquiryDate: new Date().toISOString(),
    clientName: "Sample Client Pvt Ltd",
    clientAddress: "Client Address, City",
    clientNTN: "9876543-2",
    clientSTRN: "9876543210987",
    subtotal: 150000,
    gstRate: 18,
    gstAmount: 27000,
    grandTotal: 177000,
    amountInWords: "One Hundred Seventy Seven Thousand Rupees Only",
    notes: "Prices valid for 15 days. Delivery within 2 weeks of confirmed order.",
    hasLineImages: true,
    items: [
      { sNo: 1, description: "Sample Item One", quantity: 10, uom: "Pcs", unitPrice: 8000, lineTotal: 80000, imagePath: SAMPLE_LINE_PHOTO },
      { sNo: 2, description: "Sample Item Two", quantity: 5, uom: "Pcs", unitPrice: 14000, lineTotal: 70000, imagePath: SAMPLE_LINE_PHOTO_TALL },
    ],
  },
  SalesOrder: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street, City",
    companyPhone: "0300-1234567",
    salesOrderNumber: 7,
    orderDate: new Date().toISOString(),
    requiredDate: new Date().toISOString(),
    customerPoNumber: "PO-2026-001",
    customerPoDate: new Date().toISOString(),
    status: "Partially Delivered",
    clientName: "Sample Client Pvt Ltd",
    clientAddress: "Client Address, City",
    site: "Main Warehouse",
    items: [
      { sNo: 1, description: "Sample Item One", quantity: 10, uom: "Pcs", deliveredQuantity: 6, remainingQuantity: 4 },
      { sNo: 2, description: "Sample Item Two", quantity: 5, uom: "Pcs", deliveredQuantity: 5, remainingQuantity: 0 },
    ],
  },
  CreditNote: {
    supplierName: "SAMPLE COMPANY",
    supplierAddress: "123 Business Street, City",
    supplierPhone: "0300-1234567",
    supplierNTN: "1234567-8",
    supplierSTRN: "1234567890123",
    supplierLogoPath: "",
    buyerName: "Sample Client Pvt Ltd",
    buyerAddress: "Client Address, City",
    buyerPhone: "0300-8887766",
    buyerNTN: "9876543-2",
    buyerSTRN: "9876543210987",
    invoiceNumber: 3,
    fbrInvoiceNumber: "INV-CN-3",
    date: new Date().toISOString(),
    noteKindLabel: "Credit Note",
    originalInvoiceNumber: 501,
    originalInvoiceDate: new Date().toISOString(),
    originalInvoiceRefIRN: "3541DI7500892DI21",
    noteReason: "Goods returned by buyer",
    noteReasonRemarks: "",
    subtotal: 50000,
    gstRate: 18,
    gstAmount: 9000,
    grandTotal: 59000,
    // Withholding income tax (s.153): the preview must show the block
    // templates render only when withholdingTaxAmount is non-zero.
    withholdingTaxRate: 4.5,
    withholdingTaxAmount: 2655,
    balanceDueAfterWht: 56345,
    amountInWords: "Fifty Nine Thousand Rupees Only",
    items: [
      { quantity: 5, uom: "Pcs", description: "Sample Item One", itemTypeName: "Pneumatic", hsCode: "8481.1000", valueExclTax: 40000, gstRate: 18, gstAmount: 7200, totalInclTax: 47200 },
      { quantity: 2, uom: "Pcs", description: "Sample Item Two", itemTypeName: "Hydraulic", hsCode: "8412.2100", valueExclTax: 10000, gstRate: 18, gstAmount: 1800, totalInclTax: 11800 },
    ],
    // FBR digital invoicing -- preview values so the {{#if fbrIRN}} block
    // actually draws in the editor. Real values come from the print DTO.
    fbrIRN: "4230193299489DISAMPLE0000001",
    fbrStatus: "Submitted",
    fbrSubmittedAt: "2026-09-08T10:15:00",
    fbrQrPngDataUrl: "data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='96' height='96'%3E%3Crect width='96' height='96' fill='%23fff'/%3E%3Crect x='6' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='66' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='6' y='66' width='24' height='24' fill='%23000'/%3E%3Crect x='42' y='42' width='12' height='12' fill='%23000'/%3E%3Ctext x='48' y='88' font-size='9' text-anchor='middle' font-family='sans-serif'%3Esample QR%3C/text%3E%3C/svg%3E",
    fbrLogoUrl: "images/fbr-logo.png",
  },
  DebitNote: {
    supplierName: "SAMPLE COMPANY",
    supplierAddress: "123 Business Street, City",
    supplierPhone: "0300-1234567",
    supplierNTN: "1234567-8",
    supplierSTRN: "1234567890123",
    supplierLogoPath: "",
    buyerName: "Sample Client Pvt Ltd",
    buyerAddress: "Client Address, City",
    buyerPhone: "0300-8887766",
    buyerNTN: "9876543-2",
    buyerSTRN: "9876543210987",
    invoiceNumber: 2,
    fbrInvoiceNumber: "INV-DN-2",
    date: new Date().toISOString(),
    noteKindLabel: "Debit Note",
    originalInvoiceNumber: 501,
    originalInvoiceDate: new Date().toISOString(),
    originalInvoiceRefIRN: "3541DI7500892DI21",
    noteReason: "Price escalation per contract",
    noteReasonRemarks: "",
    subtotal: 25000,
    gstRate: 18,
    gstAmount: 4500,
    grandTotal: 29500,
    // Withholding income tax (s.153): the preview must show the block
    // templates render only when withholdingTaxAmount is non-zero.
    withholdingTaxRate: 4.5,
    withholdingTaxAmount: 1327.5,
    balanceDueAfterWht: 28172.5,
    amountInWords: "Twenty Nine Thousand Five Hundred Rupees Only",
    items: [
      { quantity: 10, uom: "Pcs", description: "Sample Item One", itemTypeName: "Pneumatic", hsCode: "8481.1000", valueExclTax: 25000, gstRate: 18, gstAmount: 4500, totalInclTax: 29500 },
    ],
    // FBR digital invoicing -- preview values so the {{#if fbrIRN}} block
    // actually draws in the editor. Real values come from the print DTO.
    fbrIRN: "4230193299489DISAMPLE0000001",
    fbrStatus: "Submitted",
    fbrSubmittedAt: "2026-09-08T10:15:00",
    fbrQrPngDataUrl: "data:image/svg+xml;utf8,%3Csvg xmlns='http://www.w3.org/2000/svg' width='96' height='96'%3E%3Crect width='96' height='96' fill='%23fff'/%3E%3Crect x='6' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='66' y='6' width='24' height='24' fill='%23000'/%3E%3Crect x='6' y='66' width='24' height='24' fill='%23000'/%3E%3Crect x='42' y='42' width='12' height='12' fill='%23000'/%3E%3Ctext x='48' y='88' font-size='9' text-anchor='middle' font-family='sans-serif'%3Esample QR%3C/text%3E%3C/svg%3E",
    fbrLogoUrl: "images/fbr-logo.png",
  },
  PurchaseBill: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street, City",
    companyPhone: "0300-1234567",
    companyNTN: "1234567-8",
    companySTRN: "1234567890123",
    supplierName: "Sample Supplier & Co",
    supplierAddress: "Supplier Market, City",
    supplierPhone: "0321-9876543",
    supplierNTN: "5556667-8",
    supplierSTRN: "5556667778889",
    purchaseBillNumber: 42,
    date: new Date().toISOString(),
    supplierBillNumber: "INV-8834",
    supplierIRN: "3541DI7500892DI21",
    paymentTerms: "30 Days",
    dueDate: new Date().toISOString(),
    goodsReceiptNumbers: [15, 16],
    linkedSaleBillNumbers: [501],
    subtotal: 120000,
    gstRate: 18,
    gstAmount: 21600,
    grandTotal: 141600,
    // Withholding income tax (s.153): the preview must show the block
    // templates render only when withholdingTaxAmount is non-zero.
    withholdingTaxRate: 4.5,
    withholdingTaxAmount: 6372,
    balanceDueAfterWht: 135228,
    amountInWords: "One Hundred Forty One Thousand Six Hundred Rupees Only",
    items: [
      { sNo: 1, itemTypeName: "Pneumatic", description: "Sample Item One", quantity: 20, uom: "Pcs", unitPrice: 4000, lineTotal: 80000, hsCode: "8481.1000" },
      { sNo: 2, itemTypeName: "Hydraulic", description: "Sample Item Two", quantity: 10, uom: "Pcs", unitPrice: 4000, lineTotal: 40000, hsCode: "8412.2100" },
    ],
  },
  GoodsReceipt: {
    companyBrandName: "SAMPLE COMPANY",
    companyLogoPath: "",
    companyAddress: "123 Business Street, City",
    companyPhone: "0300-1234567",
    supplierName: "Sample Supplier & Co",
    supplierAddress: "Supplier Market, City",
    supplierPhone: "0321-9876543",
    goodsReceiptNumber: 15,
    receiptDate: new Date().toISOString(),
    supplierChallanNumber: "DC-2291",
    purchaseBillNumber: 42,
    site: "Main Warehouse",
    status: "Pending",
    items: [
      { sNo: 1, itemTypeName: "Pneumatic", description: "Sample Item One", quantity: 20, unit: "Pcs" },
      { sNo: 2, itemTypeName: "Hydraulic", description: "Sample Item Two", quantity: 10, unit: "Pcs" },
    ],
  },
};

export const DEFAULT_TEMPLATES = {
  Challan: defaultChallanTemplate,
  Bill: defaultBillTemplate,
  TaxInvoice: defaultTaxInvoiceTemplate,
  SalesQuote: defaultQuoteTemplate,
  SalesOrder: defaultOrderTemplate,
  CreditNote: defaultCreditNoteTemplate,
  DebitNote: defaultDebitNoteTemplate,
  PurchaseBill: defaultPurchaseBillTemplate,
  GoodsReceipt: defaultGoodsReceiptTemplate,
  Receipt: defaultReceiptTemplate,
  Payment: defaultPaymentTemplate,
  Transfer: defaultTransferTemplate,
  JournalEntry: defaultJournalEntryTemplate,
  WithholdingTaxReceipt: defaultWithholdingTaxTemplate,
};

/**
 * Merge a template body with the type's sample data, overlaying the REAL
 * branding of the selected company (and division scope, when given) so the
 * preview shows what will actually print rather than the static "SAMPLE
 * COMPANY" fixture (Jorbai logo-less-preview fix, 2026-06-27). Returns a
 * self-contained HTML string; on a template error returns a red error block
 * instead of throwing, so callers can drop it straight into an iframe.
 */
export function buildTemplatePreviewHtml(templateType, html, { company, division } = {}) {
  try {
    const base = SAMPLE_DATA[templateType] || {};
    const previewData = {
      ...base,
      companyBrandName: company?.brandName || company?.name || base.companyBrandName,
      companyLogoPath: company?.logoPath || "",
      companyAddress: company?.fullAddress || base.companyAddress,
      companyPhone: company?.phone || base.companyPhone,
      companyNTN: company?.ntn || base.companyNTN,
      companySTRN: company?.strn || base.companySTRN,
      divisionName: division?.name || "",
      divisionBrandName: division?.brandName || division?.name || "",
      divisionLogoPath: division?.logoPath || "",
      divisionAddress: division?.fullAddress || "",
      divisionPhone: division?.phone || "",
      divisionNTN: division?.ntn || "",
      divisionSTRN: division?.strn || "",
      divisionEmail: division?.email || "",
    };
    return mergeTemplate(html || "", previewData);
  } catch (e) {
    return `<div style="color:#c62828;padding:20px;font-family:sans-serif"><h3>Template Error</h3><pre style="white-space:pre-wrap">${e.message}</pre></div>`;
  }
}
