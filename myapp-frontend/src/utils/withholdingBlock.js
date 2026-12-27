/**
 * Withholding income tax (s.153) on a printed document.
 *
 * Customer-facing Bill and Tax Invoice templates omit the withholding
 * breakdown. The Print Templates page can still add it to supplier bills and
 * adjustment notes, where the rate uses decimal-safe `fmtQty` formatting.
 */

/** Any of the three merge fields already present -> the template has the block (or its own). */
export function hasWithholdingBlock(html) {
  return /withholdingTaxAmount|balanceDueAfterWht/.test(html || "");
}

/** Document types where the operator can add a printed withholding block. */
export const WITHHOLDING_TEMPLATE_TYPES = ["PurchaseBill", "CreditNote", "DebitNote"];

export const TR_RE = /<tr\b[^>]*>[\s\S]*?<\/tr>/gi;
// The grand total is `grandTotal`, or `grandTotalRounded` on designs that
// print whole rupees (the further-tax tax-invoice starters).
export const GRAND_RE = /\{\{\s*(fmt|fmtDec|fmtPrice)\s+grandTotal(?:Rounded)?\s*\}\}/;

export function tdsOf(tr) {
  return tr.match(/<td\b[^>]*>[\s\S]*?<\/td>/gi) || [];
}
export function openTag(el) {
  return el.match(/^<[a-z]+\b[^>]*>/i)[0];
}
export function innerOf(td) {
  return td.replace(/^<td\b[^>]*>/i, "").replace(/<\/td>$/i, "");
}
export function colspanOf(td) {
  const m = openTag(td).match(/colspan\s*=\s*"?(\d+)"?/i);
  return m ? Number(m[1]) : 1;
}
export function withColspan(open, n) {
  const stripped = open.replace(/\s+colspan\s*=\s*"?\d+"?/i, "");
  return n > 1 ? stripped.replace(/^<td/i, `<td colspan="${n}"`) : stripped;
}

/** Net Handlebars `{{#if}}` depth of a fragment: opens minus closes. */
function countIf(fragment) {
  const opens = (fragment.match(/\{\{#if\b/g) || []).length;
  const closes = (fragment.match(/\{\{\/if\}\}/g) || []).length;
  return opens - closes;
}

/** Index just after the `{{/if}}` that brings `depth` back below its value at `from`. */
function closingIfAfter(html, from, depth) {
  const tag = /\{\{(#if\b|\/if\}\})/g;
  tag.lastIndex = from;
  let d = depth,
    m;
  while ((m = tag.exec(html))) {
    if (m[1].startsWith("#if")) d++;
    else if (--d < depth) return m.index + m[0].length;
  }
  return -1;
}

/**
 * Adds the withholding rows straight after the row that prints the grand
 * total, cloning that row's own tags so the block inherits the template's
 * borders, fonts and shading. Two shapes are recognised:
 *
 *   - a two-cell totals row  (label | value)         -> Bill / Purchase Bill / note starters
 *   - a multi-cell footer row (colspan label ... total) -> Tax Invoice starters
 *
 * Returns { html, anchor, changed }. `anchor` names what was matched
 * ("totals-row", "footer-row", "already-present", "no-totals-row") so a caller
 * can tell the operator what happened.
 */
export function injectWithholdingBlock(html) {
  if (!html) return { html, anchor: "empty", changed: false };
  if (hasWithholdingBlock(html)) return { html, anchor: "already-present", changed: false };

  const rows = html.match(TR_RE) || [];
  const grandRow = rows.find((r) => GRAND_RE.test(r));
  if (!grandRow) return { html, anchor: "no-totals-row", changed: false };

  const helper = grandRow.match(GRAND_RE)[1];
  const tds = tdsOf(grandRow);
  const valueTd = tds.find((td) => GRAND_RE.test(td));
  if (!valueTd || tds.length < 2) return { html, anchor: "no-totals-row", changed: false };

  const trOpen = openTag(grandRow);
  const valueOpen = openTag(valueTd);
  // Whatever sits before the figure in the value cell ("Rs ", "Rs", "PKR ") is
  // the template's currency prefix -- keep it.
  const valueInner = innerOf(valueTd);
  const prefix = valueInner
    .slice(0, valueInner.search(GRAND_RE))
    .replace(/<[^>]+>/g, "")
    .trimEnd();
  const money = (expr) => `${prefix}${prefix ? " " : ""}{{${helper} ${expr}}}`.replace(/^\s+/, "");
  const rateSuffix = "{{#if withholdingTaxRate}} ({{fmtQty withholdingTaxRate}}%){{/if}}";

  let block;
  if (tds.length === 2) {
    const labelOpen = openTag(tds[0]);
    block =
      `{{#if withholdingTaxAmount}}` +
      `${trOpen}${labelOpen}Withholding Income Tax${rateSuffix}</td>${valueOpen}(-) ${money("withholdingTaxAmount")}</td></tr>` +
      `${trOpen}${labelOpen}Net Payable</td>${valueOpen}${money("balanceDueAfterWht")}</td></tr>` +
      `{{/if}}`;
  } else {
    // Footer row: everything but the last cell collapses into one label cell.
    const span = tds.slice(0, -1).reduce((n, td) => n + colspanOf(td), 0);
    const labelOpen = withColspan(openTag(tds[0]), span);
    block =
      `{{#if withholdingTaxAmount}}` +
      `${trOpen}${labelOpen}Withholding Income Tax${rateSuffix} :</td>${valueOpen}(-) ${money("withholdingTaxAmount")}</td></tr>` +
      `${trOpen}${labelOpen}Net Payable :</td>${valueOpen}${money("balanceDueAfterWht")}</td></tr>` +
      `{{/if}}`;
  }

  // A grand-total row may sit INSIDE a conditional -- the further-tax designs
  // print "TOTAL", then `{{#if furtherTaxAmount}} Further Tax / GRAND TOTAL {{/if}}`.
  // Inserting inside that block would show withholding only when further tax
  // applies, so the block goes after the conditional's closing {{/if}} instead.
  const rowStart = html.indexOf(grandRow);
  let at = rowStart + grandRow.length;
  const depthBefore = countIf(html.slice(0, rowStart));
  if (depthBefore > 0) {
    const close = closingIfAfter(html, at, depthBefore);
    if (close > at) at = close;
  }
  return {
    html: html.slice(0, at) + block + html.slice(at),
    anchor: tds.length === 2 ? "totals-row" : "footer-row",
    changed: true,
  };
}
