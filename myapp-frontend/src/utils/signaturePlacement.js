/**
 * Where a document's signature is, and what has to stay with it.
 *
 * The templates push the signature down with `min-height:100vh` and
 * `margin-top:auto`, which only works on one page. On a longer document it
 * followed the last line wherever that fell, and at some lengths it was the
 * only thing on the last page. exportUtils.js marks such a document with
 * markLongDocument() and lays it out with the letterhead page planner, which
 * puts the signature at the foot of the last page. One-page documents are never
 * marked, so they print exactly as designed.
 */
const SIGNATURES =
  ".print-signature,.sig-row,.sigs,.signature-row,.signatures,.sig-table,.sig-box,.sig-cell," +
  ".sig-stamp,.sig-block,.company_signature,.signature,.sign,.sign-row,.sig";
const FOOTERS =
  ".print-signature,.footer-section,.footer-sect,.doc-footer,.page-footer,.footer-lh,.footer,.foot," +
  ".sigs,.sig-row,.sign-row,.signature-row,.signatures,.sig-table,.sig-box";
const CLOSING = "table,.totals,.totals-wrap,.ttbl,.grand,.words,.amount-words,.fbr,.fbr-block";

const textLength = (el) => (el.textContent || "").replace(/\s+/g, " ").trim().length;

/** The whole signature block: the outermost footer holding nothing but signatures. */
export function findSignature(root) {
  const marks = root.querySelectorAll(SIGNATURES);
  const last = marks[marks.length - 1];
  if (!last || last.closest("table")) return null;
  let block = last;
  for (let el = last.parentElement; el && el !== root; el = el.parentElement) {
    if (el.querySelector(CLOSING) || textLength(el) > textLength(last) + 200) break;
    if (el.matches(FOOTERS)) block = el;
  }
  // One that pins itself to the page already has a place of its own.
  const { position } = block.ownerDocument.defaultView?.getComputedStyle(block) ?? {};
  if (position === "fixed" || position === "absolute") return null;
  return textLength(block) || block.querySelector("img") ? block : null;
}

/** The last item row before the signature: the least that may share its page. */
export function lastItemRow(root, signature) {
  const tables = Array.from(root.querySelectorAll("table")).filter(
    (table) =>
      table.tBodies.length &&
      !table.parentElement.closest("table") &&
      table.compareDocumentPosition(signature) & Node.DOCUMENT_POSITION_FOLLOWING,
  );
  const items = tables.reduce(
    (best, table) => (best && best.rows.length > table.rows.length ? best : table),
    null,
  );
  const rows = items ? Array.from(items.tBodies).flatMap((body) => Array.from(body.rows)) : [];
  return rows.filter((row) => row.getBoundingClientRect().height > 0).pop() || null;
}

const MM_PER = { mm: 1, cm: 10, in: 25.4, pt: 25.4 / 72, px: 25.4 / 96 };

/**
 * The paper margins a template asks for in mm, or null when it is not A4
 * portrait. `first` is the height its first page has to print on.
 */
export function pageMargins(css) {
  const mm = (value) => {
    const m = /^([\d.]+)(mm|cm|in|pt|px)?$/i.exec(value);
    return m ? parseFloat(m[1]) * (MM_PER[(m[2] || "px").toLowerCase()] || 1) : 0;
  };
  const read = (selector, fallback) => {
    const rule = new RegExp(`@page\\s*${selector}\\s*\\{([^}]*)\\}`, "i").exec(css)?.[1] ?? "";
    if (/size\s*:[^;]*(landscape|a[0-35-9]|letter|legal)/i.test(rule)) return null;
    const given = /margin\s*:\s*([^;!]+)/i.exec(rule)?.[1];
    if (!given) return fallback;
    const [top, right = top, bottom = top, left = right] = given.trim().split(/\s+/).map(mm);
    return { top, right, bottom, left };
  };
  const page = read("", { top: 12, right: 12, bottom: 12, left: 12 });
  if (!page) return null;
  const first = read(":first", page) ?? page;
  return { ...page, first: 297 - first.top - first.bottom };
}

/**
 * Hand a document to the page planner: its margins, its closing block and the
 * row that stays with it. Whatever follows the signature (thank-you lines, a
 * colour band) is part of that block and keeps its place across the page.
 */
export function markLongDocument(content, signature, { top, bottom }) {
  const followers = [];
  for (let el = signature; el !== content; el = el.parentElement)
    for (let next = el.nextElementSibling; next; next = next.nextElementSibling)
      followers.push([next, next.getBoundingClientRect(), el !== signature]);

  const block = signature.ownerDocument.createElement("div");
  // flow-root keeps the signature's own top margin inside the block, and the
  // gap keeps the border of a box above it out.
  block.style.cssText = "display:flow-root;margin-top:2px";
  signature.before(block);
  block.append(signature, ...followers.map(([el]) => el));
  for (const [el, was, outside] of followers) {
    if (!outside || !was.width) continue;
    el.style.width = `${was.width}px`;
    el.style.marginLeft = "0";
    el.style.marginLeft = `${was.left - el.getBoundingClientRect().left}px`;
  }
  block.setAttribute("data-print-letterhead-top", String(top));
  block.setAttribute("data-print-letterhead-bottom", String(bottom));
  block.setAttribute("data-print-final-block", "");
  block.setAttribute("data-print-long", "");
  lastItemRow(content, block)?.setAttribute("data-print-closing", "");
}

export function unmarkLongDocument(content) {
  const block = content.querySelector("[data-print-long]");
  for (const name of ["letterhead-top", "letterhead-bottom", "final-block", "long"])
    block?.removeAttribute(`data-print-${name}`);
  content.querySelector("[data-print-closing]")?.removeAttribute("data-print-closing");
}
