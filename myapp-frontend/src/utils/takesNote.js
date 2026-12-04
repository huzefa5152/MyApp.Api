// Mirrors Invoice.TakesNote on the server: a credit or debit note stands
// against a bill filed through FBR, or one excluded from FBR (which the
// operator may have uploaded to FBR by hand).
export const takesNote = (inv) =>
  (inv.fbrStatus === "Submitted" && !!inv.fbrIRN) || !!inv.isFbrExcluded;

// The server refuses to change FBR exclusion on a bill while a note stands
// against it, and on a note raised against an excluded bill (it has no IRN to
// reference), so neither shows the toggle.
export const fbrExclusionLocked = (inv) =>
  !!(inv.reversedByCreditNoteNumber || inv.adjustedByDebitNoteNumber) ||
  ((inv.documentType === 9 || inv.documentType === 10) &&
    !!inv.isFbrExcluded &&
    !inv.originalInvoiceRefIRN);
