// Mirrors Invoice.TakesNote on the server: a credit or debit note stands
// against a bill filed through FBR, or one excluded from FBR (which the
// operator may have uploaded to FBR by hand).
export const takesNote = (inv) =>
  (inv.fbrStatus === "Submitted" && !!inv.fbrIRN) || !!inv.isFbrExcluded;
