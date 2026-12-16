import httpClient from "./httpClient";

export const getInvoicesByCompany = (companyId) => httpClient.get(`/invoices/company/${companyId}`);

export const getPagedInvoicesByCompany = (companyId, params = {}) =>
  httpClient.get(`/invoices/company/${companyId}/paged`, { params });

// One client's bills for the Record Receipt form — needs only a receipt
// permission, not the Bills screen.
export const getInvoicesForReceipt = (companyId, clientId) =>
  httpClient.get(`/invoices/company/${companyId}/for-receipt`, { params: { clientId } });

// Sales-invoice count per client (clientId -> count) for the Clients page chip.
export const getInvoiceCountsByClient = (companyId) =>
  httpClient.get(`/invoices/company/${companyId}/counts-by-client`);

export const getInvoiceById = (id) => httpClient.get(`/invoices/${id}`);

export const createInvoice = (payload) => httpClient.post("/invoices", payload);

// Create a bill WITHOUT a linked delivery challan — for FBR-only flows
// (service invoices, retail walk-ins, ad-hoc billing) where no challan
// was issued. Bill numbering shares the regular sequence so the bill
// shows up on the same Bills page as challan-linked bills.
// Gated server-side by `invoices.manage.create.standalone`.
export const createStandaloneInvoice = (payload) =>
  httpClient.post("/invoices/standalone", payload);

export const updateInvoice = (id, payload) => httpClient.put(`/invoices/${id}`, payload);

// Narrow-permission edit path — only re-classifies each line by ItemType.
// Server re-derives HS Code / UOM / Sale Type from the catalog and refuses
// to touch any other field on the bill. Used when the operator has
// invoices.manage.update.itemtype but NOT the broader invoices.manage.update.
export const updateInvoiceItemTypes = (id, items, extra = {}) =>
  httpClient.patch(`/invoices/${id}/itemtypes`, { items, ...extra });

// Slightly broader narrow edit path — Item Type AND Quantity per line.
// Server still refuses to change price / desc / GST / dates / payment terms
// / SRO etc. Decimal validation applies (fractional qty rejected for
// integer-only UOMs). Gated by invoices.manage.update.itemtype.qty.
//
// writeMode (2026-05-11) — "bill" (default) writes straight to InvoiceItem,
// "adjustment" persists changes as an InvoiceItemAdjustment overlay,
// leaving the underlying bill row untouched. Use "adjustment" from
// Invoice-mode saves so the printed bill stays at real qty/price while
// the FBR-side claim math reads the optimized decomposition.
export const updateInvoiceItemTypesAndQty = (id, items, writeMode = "bill", extra = {}) =>
  httpClient.patch(`/invoices/${id}/itemtypes-and-qty`, { items, writeMode, ...extra });

// Set the per-document print grouping (Bill and/or Tax Invoice). Display-only —
// no item / stock / FBR impact; this is how the Invoices tab persists the choice
// (especially for FBR-off companies, where item/qty editing is blocked). Pass only
// the flag(s) being changed, e.g. { printGroupTaxInvoiceByItemType: true }.
// Only the line descriptions of an invoice filed with FBR (its Edit is closed).
export const updateInvoiceLineDescriptions = (id, lines) =>
  httpClient.patch(`/invoices/${id}/descriptions`, { lines });
export const updateInvoicePo = (id, poNumber, poDate) =>
  httpClient.patch(`/invoices/${id}/po`, { poNumber, poDate });
export const setPrintGrouping = (id, flags) =>
  httpClient.patch(`/invoices/${id}/print-grouping`, flags);

export const deleteInvoice = (id) => httpClient.delete(`/invoices/${id}`);

// Void (cancel) a non-FBR-submitted bill. Unlike delete (trailing bill only,
// removes the row), cancel works on ANY non-submitted bill: it keeps the bill
// number so the sequence stays gap-free, flags the bill cancelled, and reverts
// its linked delivery challans back to Pending so they can be re-billed.
// Gated server-side by `bills.manage.delete`.
export const cancelInvoice = (id, reason) =>
  httpClient.post(`/invoices/${id}/cancel`, { reason: reason ?? null });

// Reverse an FBR-SUBMITTED bill. The server auto-generates the correct
// adjustment note — a Credit Note (return/reversal, the default) or a Debit
// Note (upward correction, docType=9) — as a new UNSUBMITTED bill that then
// flows through the normal Validate → Submit-to-FBR path. Returns the new note.
// Gated server-side by `invoices.note.create`.
export const reverseInvoice = (id, { reason, remarks, documentType } = {}) =>
  httpClient.post(`/invoices/${id}/reverse`, {
    reason: reason ?? null,
    remarks: remarks ?? null,
    documentType: documentType ?? null,
  });

// Manually create a Credit/Debit Note referencing an FBR-submitted invoice,
// with optional PARTIAL line selection. Powers the Credit/Debit Note screen.
// payload: { originalInvoiceId, documentType (9|10), reason, remarks, date?,
//            lines: [{ invoiceItemId, quantity }] }  (empty lines = full reversal)
// Gated server-side by `invoices.note.create`.
export const createNote = (payload) => httpClient.post("/invoices/notes", payload);

// Correction: bill quantity under-reported on a corrected original as a new
// UNCLASSIFIED delta bill (+ optional cloned challan). Eligible when the
// original is FBR-submitted (FBR on) or fully paid (FBR off).
// payload: { lines: [{ invoiceItemId, quantity, unitPrice? }], carryChallan?, reason?, date? }
// Gated server-side by `invoices.note.create`.
export const supplementInvoice = (id, payload) =>
  httpClient.post(`/invoices/${id}/supplement`, payload);

// Toggle the "exclude from FBR bulk actions" flag on a bill.
// When excluded=true, Validate All / Submit All skip this bill.
// Per-bill Validate / Submit buttons still work regardless.
export const setInvoiceFbrExcluded = (id, excluded) =>
  httpClient.put(`/invoices/${id}/fbr-excluded`, { excluded });

export const getInvoicePrintBill = (invoiceId) =>
  httpClient.get(`/invoices/${invoiceId}/print/bill`);

export const getInvoicePrintTaxInvoice = (invoiceId) =>
  httpClient.get(`/invoices/${invoiceId}/print/tax-invoice`);

// Record that a filed bill was cancelled on the FBR portal (their 72-hour
// window). Not a void: the bill stays visible with its number and IRN, stops
// counting as a sale, hands its challans back for re-billing, and gets its
// stock back unless a credit note already returned it.
export const markInvoiceFbrCancelled = (invoiceId, reason) =>
  httpClient.post(`/invoices/${invoiceId}/fbr-cancelled`, { reason: reason || null });

export const getInvoicesCount = (companyId) =>
  httpClient.get("/invoices/count", { params: companyId ? { companyId } : {} });

// Flat search across a company's bill lines for the Item Rate History page.
// params: { itemTypeId?, search?, clientId?, dateFrom?, dateTo?, page?, pageSize? }
export const getItemRateHistory = (companyId, params = {}) =>
  httpClient.get(`/invoices/company/${companyId}/item-rate-history`, { params });

// Per-item last-billed rate for every line on a challan. Used by the
// "Generate Bill" shortcut to pre-fill unit prices in the InvoiceForm.
// Returns an array of { deliveryItemId, lastUnitPrice, lastInvoiceNumber,
// lastInvoiceDate, lastClientName, matchedBy } — items without history
// have nulls so the UI can leave them blank.
export const getLastRatesForChallan = (companyId, challanId) =>
  httpClient.get(`/invoices/company/${companyId}/last-rates`, { params: { challanId } });

// Sale bills awaiting procurement — picker for the "Purchase Against
// Sale Bill" flow. Returns bills that have HSCode-empty lines with
// remaining qty AND every line has an ItemType set.
export const getAwaitingPurchase = (companyId) =>
  httpClient.get(`/invoices/company/${companyId}/awaiting-purchase`);

// Per-line procurement template for one sale bill. Lines grouped by
// ItemType so 28 "Medicines" entries collapse to one procurement row.
export const getPurchaseTemplate = (invoiceId) =>
  httpClient.get(`/invoices/${invoiceId}/purchase-template`);

// What the picked items' stock is worth, so a bill line's TOTAL can be turned
// into a quantity. The unit price is the stock's weighted-average cost, read
// from the server's one valuation walk -- the same figure the stock dashboard
// shows. Gated by the bill-create permission, like getLastRatesForChallan.
// `date` is the invoice's own date (yyyy-mm-dd): FIFO by GD counts a GD as
// claimed only from its claim month, so a back-dated invoice is priced on the
// GDs claimed by then, not today.
export const getStockPricing = (companyId, itemTypeIds, date) =>
  httpClient.get(`/invoices/company/${companyId}/stock-pricing`, {
    // The endpoint binds ONE comma-separated string. Handing it an array made
    // axios send `itemTypeIds[]=84`, which binds to nothing and comes back as
    // an empty list with a 200 -- so a line amount silently stopped pricing
    // itself from stock, with no error anywhere to say why.
    params: {
      itemTypeIds: Array.isArray(itemTypeIds) ? itemTypeIds.join(",") : itemTypeIds,
      ...(date ? { date } : {}),
    },
  });

// Does a line's description fit the item it is on, or read like another of
// the company's items (the server's ProductNameMatch rule)? Read only.
export const getLineGoods = (companyId, itemTypeId, description) =>
  httpClient.get(`/invoices/company/${companyId}/line-goods`, {
    params: { itemTypeId, description },
  });

// What this company's own GD lines / opening stock say each item's sales tax
// rate is, measured against the rate the bill is about to charge. The warning
// text comes from the server's rule (Helpers/ImportedTaxRate) — the same one
// the save guard enforces — so the form never words or decides it differently.
export const getImportedTaxRates = (companyId, itemTypeIds, billRate) =>
  httpClient.get(`/invoices/company/${companyId}/imported-tax-rates`, {
    // One comma-separated string, for the reason getStockPricing gives above.
    params: {
      itemTypeIds: Array.isArray(itemTypeIds) ? itemTypeIds.join(",") : itemTypeIds,
      ...(billRate == null || billRate === "" ? {} : { billRate }),
    },
  });

// The items this company imported, unambiguously, at `rate`. Widens the item
// picker under a non-standard scenario (SN024 at 25%), whose sale-type filter
// otherwise hides every item that carries no sale type of its own.
export const getItemsImportedAt = (companyId, rate) =>
  httpClient.get(`/invoices/company/${companyId}/imported-tax-rates/items`, { params: { rate } });

// The percentage rates FBR publishes for a scenario's sale type on a date.
export const getScenarioRates = (companyId, scenario, date) =>
  httpClient.get(`/invoices/company/${companyId}/scenario-rates`, { params: { scenario, date } });

// FBR's SRO schedules and item serials for a scenario at a rate.
export const getScenarioSro = (companyId, scenario, rate, date) =>
  httpClient.get(`/invoices/company/${companyId}/scenario-sro`, {
    params: { scenario, rate, date },
  });

// A bill's lines with how much of each is still to be delivered, and the
// challans already raised from it.
export const getInvoiceChallanPlan = (invoiceId) =>
  httpClient.get(`/invoices/${invoiceId}/challan-plan`);

// Raise a delivery challan against a bill. Omit `lines` to deliver everything
// still outstanding; pass [{ invoiceItemId, quantity }] to deliver part of it,
// which is what lets one line be delivered across several challans.
export const createChallanFromInvoice = (invoiceId, payload) =>
  httpClient.post(`/invoices/${invoiceId}/create-challan`, payload);

/**
 * Resolve the batch of invoices to render for a bulk download or consolidated
 * print. Company comes from the ROUTE and is asserted server-side; clientId /
 * divisionId / search in the body only narrow the set, and templateId is
 * refused unless it belongs to that company.
 */
export const resolveInvoiceBulk = (companyId, body) =>
  httpClient.post(`/invoices/bulk/company/${companyId}`, body);

// Numbering for the bill-create forms: what an "Auto" bill would be numbered
// right now, and — when `check` is given — whether that hand-typed number is
// free. Advisory: the server re-resolves under the per-company allocation lock
// when the bill is actually saved.
export const getNextInvoiceNumber = (companyId, { divisionId, check } = {}) =>
  httpClient.get(`/invoices/company/${companyId}/next-number`, {
    params: {
      // Numbering is PER DIVISION, so a division-tagged bill draws from its
      // own sequence — omitting this asks about the company-level one.
      ...(divisionId ? { divisionId } : {}),
      ...(check == null ? {} : { check }),
    },
  });
