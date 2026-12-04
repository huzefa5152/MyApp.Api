// Which bills take a note, and when the FBR exclusion toggle is hidden (offline).
import assert from "node:assert/strict";
import { fbrExclusionLocked, takesNote } from "../src/utils/takesNote.js";

const cases = [
  ["filed bill with IRN takes a note", takesNote({ fbrStatus: "Submitted", fbrIRN: "X" }), true],
  ["filed bill without IRN does not", takesNote({ fbrStatus: "Submitted" }), false],
  ["excluded bill takes a note", takesNote({ isFbrExcluded: true }), true],
  ["unfiled bill does not", takesNote({}), false],
  [
    "bill with a live credit note is locked",
    fbrExclusionLocked({ reversedByCreditNoteNumber: 2 }),
    true,
  ],
  [
    "bill with a live debit note is locked",
    fbrExclusionLocked({ adjustedByDebitNoteNumber: 1 }),
    true,
  ],
  [
    "note on an excluded bill is locked",
    fbrExclusionLocked({ documentType: 10, isFbrExcluded: true }),
    true,
  ],
  [
    "excluded note on a filed bill is not",
    fbrExclusionLocked({ documentType: 10, isFbrExcluded: true, originalInvoiceRefIRN: "X" }),
    false,
  ],
  [
    "plain excluded bill is not",
    fbrExclusionLocked({ documentType: 4, isFbrExcluded: true }),
    false,
  ],
];
for (const [name, got, want] of cases) assert.equal(got, want, name);
console.log(`${cases.length}/${cases.length} checks passed`);
