/**
 * Further tax on a printed document.
 *
 * Further tax is inside the grand total, so a document that prints
 * "Subtotal, GST, Grand Total" and no further tax line does not add up. Saved
 * templates were made before the tax existed here, so the line is added while
 * printing (mergeTemplate), only when the document carries further tax and the
 * template does not already print it. No saved template is rewritten.
 */
import {
  TR_RE,
  GRAND_RE,
  tdsOf,
  openTag,
  innerOf,
  colspanOf,
  withColspan,
} from "./withholdingBlock.js";

const GST_RE = /\{\{\s*(fmt|fmtDec|fmtPrice)\s+gstAmount(?:Rounded)?\s*\}\}/;
const LABEL = "Further Tax{{#if furtherTaxRate}} ({{fmtQty furtherTaxRate}}%){{/if}}";

/** A row like `row`, its last cell holding the further tax in that cell's own format. */
function rowLike(row, moneyRe) {
  const tds = tdsOf(row);
  const valueTd = tds.find((td) => moneyRe.test(td));
  if (!valueTd || tds.length < 2) return null;
  const inner = innerOf(valueTd);
  const value = inner.match(moneyRe);
  const prefix = inner.slice(0, value.index).replace(/<[^>]+>/g, "");
  const span = tds.slice(0, tds.indexOf(valueTd)).reduce((n, td) => n + colspanOf(td), 0);
  const after = tds.slice(tds.indexOf(valueTd) + 1).map((td) => `${openTag(td)}</td>`);
  return (
    `${openTag(row)}${withColspan(openTag(tds[0]), span)}${LABEL}</td>` +
    `${openTag(valueTd)}${prefix}{{${value[1]} furtherTaxAmount}}</td>${after.join("")}</tr>`
  );
}

export function injectFurtherTaxRow(html) {
  if (!html || /furtherTaxAmount/.test(html)) return html;
  const rows = html.match(TR_RE) || [];

  // Label | value totals: straight after the GST line, dressed like it.
  const gstRow = rows.find((r) => GST_RE.test(r) && tdsOf(r).length === 2);
  if (gstRow) {
    const at = html.indexOf(gstRow) + gstRow.length;
    return html.slice(0, at) + rowLike(gstRow, GST_RE) + html.slice(at);
  }

  // One wide totals row under the items: a line of its own above it.
  const grandRow = rows.find((r) => GRAND_RE.test(r));
  const line = grandRow && rowLike(grandRow, GRAND_RE);
  if (!line) return html;
  const at = html.indexOf(grandRow);
  return html.slice(0, at) + line + html.slice(at);
}
