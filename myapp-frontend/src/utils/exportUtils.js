import { saveAs } from "file-saver";
import { PRINT_CSP_META } from "./printSafety.js";
import {
  findSignature,
  markLongDocument,
  pageMargins,
  unmarkLongDocument,
} from "./signaturePlacement.js";

/**
 * Parse full HTML document, extract CSS from <style> tags and body content.
 */
export function parseHtml(html) {
  const styleMatch = html.match(/<style[^>]*>([\s\S]*?)<\/style>/gi);
  let css = "";
  if (styleMatch) {
    css = styleMatch.map((s) => s.replace(/<\/?style[^>]*>/gi, "")).join("\n");
  }
  const bodyMatch = html.match(/<body[^>]*>([\s\S]*?)<\/body>/i);
  const bodyHtml = bodyMatch
    ? bodyMatch[1]
    : html.replace(/<html[^>]*>|<\/html>|<head>[\s\S]*?<\/head>|<!DOCTYPE[^>]*>/gi, "");
  return { css, bodyHtml };
}

/**
 * Lift the rules inside every `@media print { … }` block up to the top level.
 *
 * The offscreen container we rasterise renders in *screen* media, so a
 * template's print-only rules — crucially `page-break-inside: avoid` on the
 * FBR box, the totals block and the signature footer — would never reach the
 * computed style. Unwrapping them lets the pagination pass below read those
 * declarations back out via getComputedStyle and honour them when it picks
 * page-cut positions. Any `@page` rule swept up with them is inert on screen.
 */
function unwrapPrintMedia(css) {
  const re = /@media[^{]*\bprint\b[^{]*\{/gi;
  let out = "";
  let last = 0;
  let m;
  while ((m = re.exec(css)) !== null) {
    out += css.slice(last, m.index);
    let depth = 1;
    let j = re.lastIndex;
    while (j < css.length && depth > 0) {
      if (css[j] === "{") depth++;
      else if (css[j] === "}") depth--;
      j++;
    }
    out += css.slice(re.lastIndex, Math.max(re.lastIndex, j - 1));
    last = j;
    re.lastIndex = j;
  }
  return out + css.slice(last);
}

/**
 * Render template CSS in its own document so it cannot resize the live app.
 */
export function createStyledContainer(css, bodyHtml) {
  const wrapper = document.createElement("iframe");
  wrapper.setAttribute("aria-hidden", "true");
  wrapper.style.cssText =
    "position:fixed;left:-9999px;top:0;width:796px;height:1123px;border:0;z-index:-1;background:#fff;";
  document.body.appendChild(wrapper);
  try {
    const renderDocument = wrapper.contentDocument;
    renderDocument.open();
    // The body arrives through innerHTML below; the CSP keeps an inline
    // handler in it (an <img onerror>) from running in this same-origin frame.
    renderDocument.write(
      `<!DOCTYPE html><html><head><meta charset="utf-8">${PRINT_CSP_META}</head><body></body></html>`,
    );
    renderDocument.close();
    let scopedCss = unwrapPrintMedia(css).replace(/(?<![.#\w-])body\b/g, ".pdf-content");
    scopedCss = scopedCss.replace(/min-height\s*:\s*100vh\s*;?/g, "");
    const style = renderDocument.createElement("style");
    style.textContent =
      "html,body{margin:0;padding:0;}\n" +
      scopedCss +
      "\n.pdf-content{box-sizing:border-box;width:796px;}";
    renderDocument.head.appendChild(style);
    const content = renderDocument.createElement("div");
    content.className = "pdf-content";
    content.innerHTML = bodyHtml;
    renderDocument.body.appendChild(content);
    return { wrapper, content };
  } catch (error) {
    wrapper.remove();
    throw error;
  }
}

const PAGE_W_MM = 210;
const PAGE_H_MM = 297;
const MULTIPAGE_MARGIN_MM = 8;

// A document that overflows one page by only a little is shrunk to fit rather
// than spilling a stub onto page 2.
//
// The tax invoice pads its item table to a fixed 20 rows, so every invoice up
// to 20 items renders at the same height — measured 289mm (Arial) to 308mm
// (Segoe UI) depending on which fonts the operator's machine actually has.
// Against a 297mm page that is a worst case of 0.964, so 0.94 keeps all of
// them on one page on every machine while leaving a genuinely long invoice
// (25+ items, past 320mm) to paginate properly.
const MIN_FIT_SCALE = 0.94;

// An element only counts as unbreakable if it would actually fit inside a
// page; past this share of the usable height it has to be sliced or nothing
// could ever be paginated.
const MAX_ATOMIC_SHARE = 0.5;

/**
 * Measure the vertical bands (in canvas pixels) that a page cut must not fall
 * inside. Rasterised output has no notion of a page break, so without this the
 * slicer guillotines whatever straddles the boundary — mid-glyph text, half a
 * QR code, the top half of the FBR box.
 *
 * Atomic = anything the template marked `page-break-inside: avoid`, plus table
 * rows, images, text leaves, and any bordered/filled box small enough to fit a
 * page. That last rule is what protects the FBR block in the templates already
 * stored per company, which mark it with an inline border and no class hook.
 */
export function collectAtomicBands(root, pxRatio, maxBandPx) {
  const rootTop = root.getBoundingClientRect().top;
  const bands = [];

  root.querySelectorAll("*").forEach((el) => {
    const rect = el.getBoundingClientRect();
    if (rect.height <= 0 || rect.height > maxBandPx) return;

    const cs = el.ownerDocument.defaultView.getComputedStyle(el);
    const tag = el.tagName;
    let atomic =
      cs.breakInside === "avoid" ||
      cs.pageBreakInside === "avoid" ||
      tag === "TR" ||
      tag === "IMG" ||
      (el.children.length === 0 && (el.textContent || "").trim() !== "");

    if (!atomic) {
      const borders = [
        cs.borderTopWidth,
        cs.borderRightWidth,
        cs.borderBottomWidth,
        cs.borderLeftWidth,
      ];
      const hasBorder = borders.some((w) => parseFloat(w) > 0);
      const bg = cs.backgroundColor;
      const hasFill = !!bg && bg !== "transparent" && !/rgba\(0,\s*0,\s*0,\s*0\)/.test(bg);
      atomic = hasBorder || hasFill;
    }
    if (!atomic) return;

    bands.push({
      start: (rect.top - rootTop) * pxRatio,
      end: (rect.bottom - rootTop) * pxRatio,
    });
  });

  return bands;
}

/**
 * Pull a proposed cut upwards until it no longer lands inside an atomic band.
 * Returns the original cut when no safe position leaves forward progress —
 * a forced cut is still better than an infinite loop.
 */
export function safeCut(bands, from, proposed) {
  let cut = proposed;
  // Nested boxes mean lifting the cut above one band can drop it inside an
  // outer one, so keep sweeping until a pass changes nothing.
  for (let pass = 0; pass <= bands.length; pass++) {
    let moved = false;
    for (const b of bands) {
      // Rows share a hairline; counting it would climb the whole table.
      if (b.start < cut - 1 && b.end > cut + 1) {
        cut = b.start;
        moved = true;
      }
    }
    if (!moved) break;
  }
  return cut > from ? cut : proposed;
}

// Copy only the column headings, never the table footer or signature. Coordinates
// refer to the original raster, so the repeated headings retain column widths,
// fonts and colours without a second layout/render of the document.
function tableHeaderBands(root, pxRatio, pageHeightPx) {
  const origin = root.getBoundingClientRect();
  return Array.from(root.querySelectorAll("table")).flatMap((table) => {
    const head = table.tHead;
    const rows = Array.from(table.tBodies).flatMap((body) => Array.from(body.rows));
    if (!head || !rows.length) return [];
    const rect = head.getBoundingClientRect();
    if (rect.height <= 0) return [];
    const height = Math.ceil(rect.height * pxRatio);
    if (
      height >= pageHeightPx ||
      rows.some((row) => row.getBoundingClientRect().height * pxRatio > pageHeightPx - height)
    ) {
      throw new Error(
        "A table heading or item row is taller than a PDF page. Shorten the row or adjust the template before exporting.",
      );
    }
    return [
      {
        start: Math.floor((rect.top - origin.top) * pxRatio),
        end: (rect.bottom - origin.top) * pxRatio,
        left: Math.max(0, Math.floor((rect.left - origin.left) * pxRatio)),
        width: Math.ceil(rect.width * pxRatio),
        height,
        rows: rows.map((row) => {
          const bounds = row.getBoundingClientRect();
          return {
            start: (bounds.top - origin.top) * pxRatio,
            end: (bounds.bottom - origin.top) * pxRatio,
          };
        }),
      },
    ];
  });
}

/** A PDF that will not fit one page gets its signature at the foot of the last. */
function markForPdf(content) {
  if (content.querySelector("[data-print-letterhead-top]")) return;
  const signature = findSignature(content);
  // Some templates fix the page at one sheet; what runs past it was left out.
  content.style.height = "auto";
  const { width, height } = content.getBoundingClientRect();
  if (!signature || (height * PAGE_W_MM) / width <= PAGE_H_MM / MIN_FIT_SCALE) return;
  markLongDocument(content, signature, {
    top: MULTIPAGE_MARGIN_MM,
    bottom: MULTIPAGE_MARGIN_MM,
  });
}

/** Should the signature's place not work out, the document still exports. */
function planLongPdf(pdf, canvas, content) {
  try {
    return paginateOntoPdf(pdf, canvas, content);
  } catch (error) {
    if (!content.querySelector("[data-print-long]")) throw error;
    unmarkLongDocument(content);
    while (pdf.getNumberOfPages() > 1) pdf.deletePage(pdf.getNumberOfPages());
    pdf.deletePage(1);
    pdf.addPage();
    return paginateOntoPdf(pdf, canvas, content);
  }
}

/**
 * Export rendered template HTML to PDF.
 *
 * Returns the pagination decision it made — `{ mode, pages, scale, heightPx,
 * cuts }` — and, if `opts.onLayout` is supplied, calls it with the same object
 * plus the still-mounted `content` element just before teardown. Both exist so
 * `scripts/test_pdf_pagination.py` can assert against a real export run
 * instead of re-implementing the decision; normal callers ignore the return.
 */
export async function exportToPdf(html, filename, opts = {}) {
  const [{ default: html2canvas }, { default: jsPDF }] = await Promise.all([
    import("html2canvas"),
    import("jspdf"),
  ]);
  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);

  await new Promise((r) => setTimeout(r, 400));

  try {
    if (content.querySelector("[data-print-letterhead-top]")) {
      await content.ownerDocument.fonts.ready;
      await Promise.all(
        Array.from(content.querySelectorAll("img")).map((image) => image.decode().catch(() => {})),
      );
    }
    markForPdf(content);
    const canvas = await html2canvas(content, {
      scale: 2,
      useCORS: true,
      letterRendering: true,
      windowWidth: 796,
    });
    const pdf = new jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
    const layout = planLongPdf(pdf, canvas, content);

    if (typeof opts.onLayout === "function") opts.onLayout({ ...layout, content });
    pdf.save(`${filename}.pdf`);
    return layout;
  } finally {
    document.body.removeChild(wrapper);
  }
}

/**
 * Draw a rasterised document onto a jsPDF instance, choosing the page layout.
 *
 * Shared by every rasterising export path so none of them can regress to
 * slicing the bitmap at blind fixed offsets — which is what cut the FBR box,
 * and half its verification QR, across a page boundary in production.
 *
 * Returns the decision it made: `{ mode, pages, scale, cuts, ... }`.
 */
function paginateOntoPdf(pdf, canvas, content, onPage) {
  const stationery = content.querySelector("[data-print-letterhead-top]");
  const margins = stationery
    ? {
        top: Number(stationery.getAttribute("data-print-letterhead-top")),
        bottom: Number(stationery.getAttribute("data-print-letterhead-bottom")),
      }
    : null;
  if (
    margins &&
    (!Number.isFinite(margins.top) ||
      !Number.isFinite(margins.bottom) ||
      margins.top < 0 ||
      margins.bottom < 0 ||
      margins.top + margins.bottom > 247 ||
      !stationery.hasAttribute("data-print-letterhead-bottom"))
  )
    throw new Error("Letterhead margins must leave at least 50 mm for document content.");
  const imgH = (canvas.height * PAGE_W_MM) / canvas.width; // natural height in mm
  const oneFitScale = PAGE_H_MM / imgH;
  const layout = {
    mode: "",
    pages: 1,
    scale: 1,
    cuts: [],
    heightPx: canvas.height,
    heightMm: imgH,
    oneFitScale,
    // Width is fixed and unrounded. offsetHeight rounds fractional CSS pixels,
    // which otherwise accumulates a cut-position error on very long documents.
    pxRatio: canvas.width / content.getBoundingClientRect().width,
  };

  {
    if (!margins && oneFitScale >= 1) {
      // Fits as-is. Drawn edge-to-edge at natural size — the template supplies
      // its own page padding, so no extra margin here.
      pdf.addImage(canvas.toDataURL("image/jpeg", 0.98), "JPEG", 0, 0, PAGE_W_MM, imgH);
      layout.mode = "natural";
    } else if (!margins && oneFitScale >= MIN_FIT_SCALE) {
      // Slight overflow (font-substitution on a machine without Calibri is the
      // usual cause): shrink uniformly onto one page instead of spilling a
      // fragment — and a fragment of the FBR box at that — onto page 2.
      const drawW = PAGE_W_MM * oneFitScale;
      pdf.addImage(
        canvas.toDataURL("image/jpeg", 0.98),
        "JPEG",
        (PAGE_W_MM - drawW) / 2,
        0,
        drawW,
        PAGE_H_MM,
      );
      layout.mode = "shrink";
      layout.scale = oneFitScale;
    } else {
      // Genuinely multi-page (30-40 line items). Every page keeps a top and
      // bottom white margin so consecutive pages don't butt together, and each
      // cut is pulled up to the nearest position that doesn't run through a
      // row, an image, a line of text or the FBR box.
      const topMargin = margins?.top ?? MULTIPAGE_MARGIN_MM;
      const bottomMargin = margins?.bottom ?? MULTIPAGE_MARGIN_MM;
      const usableMm = PAGE_H_MM - topMargin - bottomMargin;
      if (margins) layout.margins = margins;
      const maxSlicePx = (canvas.width * usableMm) / PAGE_W_MM;
      const pxRatio = layout.pxRatio;
      const headers = tableHeaderBands(content, pxRatio, maxSlicePx);
      const bands = collectAtomicBands(content, pxRatio, maxSlicePx * MAX_ATOMIC_SHARE);
      // Long wrapped rows can exceed half a page and still fit intact. Keep
      // these whole too, rather than letting the generic container cap split them.
      content.querySelectorAll("tr,img").forEach((element) => {
        const rect = element.getBoundingClientRect();
        if (rect.height * pxRatio <= maxSlicePx) {
          const top = content.getBoundingClientRect().top;
          bands.push({ start: (rect.top - top) * pxRatio, end: (rect.bottom - top) * pxRatio });
        }
      });
      layout.pageSlices = [];
      const finalBlock = margins && content.querySelector("[data-print-final-block]");
      const finalRect = finalBlock?.getBoundingClientRect();
      const rootRect = content.getBoundingClientRect();
      const finalBand =
        finalRect && finalRect.height > 0
          ? {
              start: (finalRect.top - rootRect.top) * pxRatio,
              end: (finalRect.bottom - rootRect.top) * pxRatio,
            }
          : null;
      if (finalBand) {
        if (finalBand.end - finalBand.start > maxSlicePx)
          throw new Error("The signature block is taller than the available letterhead area.");
        bands.push(finalBand);
        // The signature never goes to a page without the last item and the totals.
        const closing = content.querySelector("[data-print-closing]");
        if (closing) {
          const start = (closing.getBoundingClientRect().top - rootRect.top) * pxRatio;
          if (finalBand.end - start < maxSlicePx * 0.6) bands.push({ start, end: finalBand.end });
        }
      }

      // On a letterhead the document's own bottom padding is not content: when
      // only that is left over, it must not open one more, empty page. Footer
      // artwork may hang into the padding, and still counts. On a long document
      // the closing block holds all that follows the signature, so whatever is
      // below it is the blank space of the boxes around it.
      const long = finalBand && stationery.hasAttribute("data-print-long");
      const padding = margins
        ? parseFloat(content.ownerDocument.defaultView.getComputedStyle(content).paddingBottom)
        : 0;
      const bottom = Math.min(
        canvas.height,
        Math.max(
          long ? 0 : canvas.height - (padding || 0) * pxRatio,
          ...bands.map((band) => band.end),
        ),
      );

      let y = 0;
      let pageNum = 0;
      while (y < canvas.height) {
        if (pageNum > 0) pdf.addPage();
        const header = headers.find(
          (head) => head.end <= y + 1 && head.rows.some((row) => row.end > y + 1),
        );
        const headerHeight = header?.height || 0;
        const proposed = Math.min(y + maxSlicePx - headerHeight, bottom);
        const end = proposed >= bottom ? bottom : safeCut(bands, y, proposed);
        if (end <= y || bands.some((band) => band.start < end - 1 && band.end > end + 1)) {
          throw new Error(
            "PDF content cannot fit intact on a page. Shorten the content or adjust the template before exporting.",
          );
        }
        const sliceH = end - y;

        const page = document.createElement("canvas");
        page.width = canvas.width;
        const isLast = end >= bottom;
        page.height = Math.ceil(margins && isLast ? maxSlicePx : sliceH + headerHeight);
        const ctx = page.getContext("2d");
        ctx.fillStyle = "#fff";
        ctx.fillRect(0, 0, page.width, page.height);
        if (header) {
          ctx.drawImage(
            canvas,
            header.left,
            header.start,
            header.width,
            header.height,
            header.left,
            0,
            header.width,
            header.height,
          );
        }
        ctx.drawImage(canvas, 0, y, canvas.width, sliceH, 0, headerHeight, canvas.width, sliceH);

        if (isLast && finalBand && finalBand.start >= y && finalBand.end <= end + 1) {
          const height = finalBand.end - finalBand.start;
          const oldTop = headerHeight + finalBand.start - y;
          const newTop = maxSlicePx - height;
          if (newTop < oldTop - 1)
            throw new Error("The signature block needs more room on the final page.");
          ctx.fillStyle = "#fff";
          ctx.fillRect(0, oldTop, page.width, page.height - oldTop);
          ctx.drawImage(
            canvas,
            0,
            finalBand.start,
            canvas.width,
            height,
            0,
            newTop,
            canvas.width,
            height,
          );
        }
        pdf.addImage(
          page.toDataURL("image/jpeg", 0.98),
          "JPEG",
          0,
          topMargin,
          PAGE_W_MM,
          (page.height * PAGE_W_MM) / canvas.width,
        );
        onPage?.(page, topMargin);
        y = end;
        pageNum++;
        layout.cuts.push(end);
        layout.pageSlices.push({
          start: y - sliceH,
          end,
          repeatedHeader: header
            ? {
                start: header.start,
                left: header.left,
                width: header.width,
                height: header.height,
              }
            : null,
        });
        if (isLast) break;
      }
      const letterhead = margins && !stationery.hasAttribute("data-print-long");
      layout.mode = letterhead ? "letterhead" : "multipage";
      layout.pages = pageNum;
    }
  }

  return layout;
}

// Wrapper class every merged page gets. The template's own `body` rules are
// rescoped onto it (same rewrite createStyledContainer performs), so each page
// keeps the template's padding / font / colours.
const MERGED_PAGE_CLASS = "print-page";

/**
 * Concatenate several rendered template documents into ONE printable A4
 * document, each original document becoming a page that breaks after itself.
 *
 * Used by the Sales report's bulk export. Unlike exportToPdf this never
 * rasterizes — the browser's own print engine lays the pages out — so the
 * output is vector text and the cost is independent of the invoice count.
 * That's what makes a 500-invoice month viable; html2canvas at ~1-2s per
 * invoice is not.
 *
 * All documents come from the same template, so the <style> block is emitted
 * once (deduped) rather than repeated per page.
 */
export function buildMergedPrintDocument(htmlDocs, title = "Tax Invoices") {
  const cssBlocks = new Set();
  const pages = [];

  for (const doc of htmlDocs) {
    const { css, bodyHtml } = parseHtml(doc);
    const scoped = css
      .replace(/(?<![.#\w-])body\b/g, `.${MERGED_PAGE_CLASS}`)
      // A template sized to fill the viewport would collapse or overflow once
      // it's one of many stacked pages — the page box below sets the real size.
      .replace(/min-height\s*:\s*100vh\s*;?/g, "")
      .replace(/height\s*:\s*100%\s*;?/g, "");
    if (scoped.trim()) cssBlocks.add(scoped);
    pages.push(`<div class="${MERGED_PAGE_CLASS}">${bodyHtml}</div>`);
  }

  // Page-box rules come AFTER the template CSS so the A4 sizing and the break
  // behaviour win, while the template's padding and typography survive.
  return `<!DOCTYPE html><html><head><meta charset="utf-8"><title>${title}</title>
<style>
  @page { size: A4; margin: 0; }
  html, body { margin: 0; padding: 0; background: #fff; }
  * { -webkit-print-color-adjust: exact !important; print-color-adjust: exact !important; }
</style>
<style>${[...cssBlocks].join("\n")}</style>
<style>
  .${MERGED_PAGE_CLASS} {
    box-sizing: border-box;
    width: 210mm;
    /* min-height, NOT height, and deliberately no overflow:hidden — an invoice
       with enough line items must flow onto a second printed page. Clipping it
       to one page would silently drop line items from the customer's document. */
    min-height: 297mm;
    page-break-after: always;
    break-after: page;
  }
  .${MERGED_PAGE_CLASS}:last-child { page-break-after: auto; break-after: auto; }
  @media print {
    /* Keep a page cut from running through a table row, an image, or the FBR
       box — a sliced QR does not scan. The default template carries its own
       .fbr-block rule, but company templates stored in the DB do not, so it's
       restated here to cover every template. */
    .${MERGED_PAGE_CLASS} tr,
    .${MERGED_PAGE_CLASS} img,
    .${MERGED_PAGE_CLASS} .no-break,
    .${MERGED_PAGE_CLASS} .fbr-block { page-break-inside: avoid; break-inside: avoid; }
    .${MERGED_PAGE_CLASS} thead { display: table-header-group; }
  }
</style></head><body>${pages.join("")}</body></html>`;
}

/**
 * Print a complete HTML document through a hidden iframe.
 *
 * Resolves once the print dialog has been handed off. Images are awaited first
 * — printing before a logo or the FBR QR has decoded silently drops it from the
 * output. The iframe is torn down on a delay because removing it while the
 * dialog is still opening aborts the job in some browsers.
 */
export async function printHtmlDocument(html) {
  html = await prepareLetterheadPrint(html);
  return new Promise((resolve) => {
    const iframe = document.createElement("iframe");
    // Off-screen rather than hidden: `visibility:hidden` / `display:none`
    // stops some browsers rendering the frame at all, which prints a blank page.
    iframe.style.cssText = "position:fixed;left:-10000px;top:0;width:210mm;height:297mm;border:0;";
    iframe.setAttribute("aria-hidden", "true");

    let done = false;
    const cleanup = () => {
      if (done) return;
      done = true;
      try {
        document.body.removeChild(iframe);
      } catch {
        /* already gone */
      }
      resolve();
    };

    iframe.onload = async () => {
      const win = iframe.contentWindow;
      if (!win) {
        cleanup();
        return;
      }
      try {
        await Promise.all(
          Array.from(win.document.images).map((img) =>
            img.complete
              ? Promise.resolve(img.decode?.()).catch(() => {})
              : new Promise((r) => {
                  img.onload = r;
                  img.onerror = r;
                }),
          ),
        );
      } catch {
        /* a broken image must not block the print */
      }

      // Let layout settle after the images resolve.
      await new Promise((r) => setTimeout(r, 200));
      try {
        win.focus();
        win.print();
      } catch {
        /* dialog blocked — fall through to cleanup */
      }
      setTimeout(cleanup, 1500);
    };

    document.body.appendChild(iframe);
    iframe.srcdoc = html;
  });
}

/**
 * Render one template document to a PDF Blob instead of saving it.
 *
 * Same pipeline as exportToPdf — shared so the ZIP export and the single-file
 * download can never drift visually — but returns the bytes so a caller can
 * pack many into an archive.
 */
export async function renderPdfBlob(html) {
  const [{ default: html2canvas }, { default: jsPDF }] = await Promise.all([
    import("html2canvas"),
    import("jspdf"),
  ]);
  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);

  await new Promise((r) => setTimeout(r, 400));

  try {
    if (content.querySelector("[data-print-letterhead-top]")) {
      await content.ownerDocument.fonts.ready;
      await Promise.all(
        Array.from(content.querySelectorAll("img")).map((image) => image.decode().catch(() => {})),
      );
    }
    markForPdf(content);
    const canvas = await html2canvas(content, {
      scale: 2,
      useCORS: true,
      letterRendering: true,
      windowWidth: 796,
    });
    const pdf = new jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
    planLongPdf(pdf, canvas, content);
    return pdf.output("blob");
  } finally {
    document.body.removeChild(wrapper);
  }
}

/**
 * Export rendered template HTML to Excel with the template as an embedded image.
 * This produces an exact visual match with the print/PDF output.
 */
export async function exportToExcel(html, filename, sheetName) {
  const [ExcelJS, { default: html2canvas }] = await Promise.all([
    import("exceljs"),
    import("html2canvas"),
  ]);

  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);

  await new Promise((r) => setTimeout(r, 400));

  try {
    if (content.querySelector("[data-print-letterhead-top]")) {
      await content.ownerDocument.fonts.ready;
      await Promise.all(
        Array.from(content.querySelectorAll("img")).map((image) => image.decode().catch(() => {})),
      );
    }
    const canvas = await html2canvas(content, {
      scale: 2,
      useCORS: true,
      letterRendering: true,
      windowWidth: 796,
    });

    const wb = new ExcelJS.Workbook();
    const ws = wb.addWorksheet(sheetName || "Sheet1", {
      pageSetup: {
        paperSize: 9,
        orientation: "portrait",
        fitToPage: true,
        fitToWidth: 1,
        fitToHeight: 0,
        horizontalCentered: true,
        margins: {
          left: 0.25,
          right: 0.25,
          top: 0.25,
          bottom: 0.25,
          header: 0,
          footer: 0,
        },
      },
    });

    const colCount = 10;
    const colWidth = 10.5;
    for (let c = 1; c <= colCount; c++) {
      ws.getColumn(c).width = colWidth;
    }

    // Calculate A4 page height in canvas pixels
    // A4 aspect ratio: 297/210 = 1.4143
    const pageCanvasH = Math.floor(canvas.width * (297 / 210));
    const totalPages = Math.ceil(canvas.height / pageCanvasH);
    const rowHeight = 15;
    const totalWidthPx = colCount * colWidth * 7.5;
    let currentRow = 0;

    for (let p = 0; p < totalPages; p++) {
      const srcY = p * pageCanvasH;
      const sliceH = Math.min(pageCanvasH, canvas.height - srcY);

      // Slice the canvas for this page
      const pageCanvas = document.createElement("canvas");
      pageCanvas.width = canvas.width;
      pageCanvas.height = sliceH;
      const ctx = pageCanvas.getContext("2d");
      ctx.fillStyle = "#fff";
      ctx.fillRect(0, 0, pageCanvas.width, pageCanvas.height);
      ctx.drawImage(canvas, 0, srcY, canvas.width, sliceH, 0, 0, canvas.width, sliceH);

      const sliceBase64 = pageCanvas.toDataURL("image/png").split(",")[1];
      const imgId = wb.addImage({ base64: sliceBase64, extension: "png" });

      // Calculate row span for this slice (may be shorter on last page)
      const sliceRatio = sliceH / canvas.width;
      const sliceRowSpan = Math.ceil((totalWidthPx * sliceRatio) / rowHeight);

      // Set row heights
      for (let r = currentRow + 1; r <= currentRow + sliceRowSpan; r++) {
        ws.getRow(r).height = rowHeight;
      }

      ws.addImage(imgId, {
        tl: { col: 0, row: currentRow },
        br: { col: colCount, row: currentRow + sliceRowSpan },
      });

      currentRow += sliceRowSpan;

      // Add horizontal page break between pages (not after last)
      if (p < totalPages - 1) {
        ws.getRow(currentRow).addPageBreak();
      }
    }

    // Set print area covering all pages
    ws.pageSetup.printArea = `A1:${String.fromCharCode(64 + colCount)}${currentRow}`;

    const buf = await wb.xlsx.writeBuffer();
    saveAs(
      new Blob([buf], {
        type: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
      }),
      `${filename}.xlsx`,
    );
  } finally {
    document.body.removeChild(wrapper);
  }
}

/**
 * The markup of one printed letterhead page, holding only what belongs on it.
 *
 * The page plan is measured on screen, and the printer lays the same document out
 * again with slightly different line heights: Windows rounds them to the display
 * scale. Cutting the printed pages at the measured pixels therefore drifted a
 * little per row, and at 125% the cut ran through a line item (2026-12-27). So a
 * page break inside an item table is made of ROWS here: rows of other pages are
 * left out (the columns are held at the widths the whole table settled on), the
 * table heading prints itself, and the closing block is anchored to the foot.
 *
 * Null when a break is not between two rows of a table with a heading; the
 * caller then falls back to the measured windows.
 */
function letterheadPageHtml(content, slice, next, pageHeight) {
  const root = content.getBoundingClientRect();
  const topOf = (el) => el.getBoundingClientRect().top - root.top;
  const tableOf = (header) =>
    Array.from(content.querySelectorAll("table")).find(
      (table) => table.tHead && Math.floor(topOf(table.tHead)) === header.start,
    );
  const before = slice.repeatedHeader && tableOf(slice.repeatedHeader);
  const after = next?.repeatedHeader && tableOf(next.repeatedHeader);
  if ((slice.start > 0 && !before) || (next && !after)) return null;

  // Marks go on the measured document and are read back on the copy.
  const marked = [];
  const mark = (el, value) => {
    el.setAttribute("data-lh", `${el.getAttribute("data-lh") || ""} ${value}`);
    marked.push(el);
  };
  const markOutside = (table, side) => {
    for (let el = table; el !== content; el = el.parentElement) {
      mark(el, side === "previousElementSibling" ? "top" : "bottom");
      for (let sib = el[side]; sib; sib = sib[side]) mark(sib, "gone");
    }
  };
  const rowsOf = (table) => Array.from(table.tBodies).flatMap((body) => Array.from(body.rows));
  const middle = (row) => topOf(row) + row.getBoundingClientRect().height / 2;
  if (before) {
    markOutside(before, "previousElementSibling");
    rowsOf(before).forEach((row) => middle(row) < slice.start && mark(row, "gone"));
  }
  if (after) {
    markOutside(after, "nextElementSibling");
    rowsOf(after).forEach((row) => middle(row) > slice.end && mark(row, "gone"));
    // The total closes the table, so it belongs to the page where the table ends.
    if (after.tFoot) mark(after.tFoot, "gone");
  }
  const final = next ? null : content.querySelector("[data-print-final-block]");
  const finalRect = final?.getBoundingClientRect();
  if (finalRect?.height > 0) {
    mark(final, "final");
    for (let el = final.parentElement; el !== content; el = el.parentElement)
      ["static", "bottom"].forEach((value) => mark(el, value));
  }

  // Without its other rows a table would choose new column widths.
  const widths = [];
  for (const table of new Set([before, after])) {
    // The fullest plain row: under a two-level heading a shorter row of
    // sub-headings comes first and does not cover every column.
    const cells = [...(table?.rows || [])]
      .filter((row) => Array.from(row.cells).every((cell) => cell.colSpan === 1))
      .reduce(
        (best, row) => (best && best.cells.length >= row.cells.length ? best : row),
        null,
      )?.cells;
    if (!cells) continue;
    mark(table, `columns${widths.length}`);
    widths.push(Array.from(cells, (cell) => cell.getBoundingClientRect().width));
  }

  const copy = content.cloneNode(true);
  marked.forEach((el) => el.removeAttribute("data-lh"));
  copy.querySelectorAll("[data-lh]").forEach((el) => {
    const marks = el.getAttribute("data-lh").trim().split(" ");
    el.removeAttribute("data-lh");
    const set = (name, value) => el.style.setProperty(name, value, "important");
    if (marks.includes("gone")) set("display", "none");
    if (marks.includes("static")) set("position", "static");
    if (marks.includes("top")) ["margin-top", "padding-top"].forEach((name) => set(name, "0"));
    // Padding hanging past the page would make the browser push the last row off it.
    if (marks.includes("bottom"))
      ["margin-bottom", "padding-bottom"].forEach((name) => set(name, "0"));
    const columns = widths[marks.find((m) => m.startsWith("columns"))?.slice(7)];
    if (columns) {
      el.querySelectorAll(":scope > colgroup").forEach((group) => group.remove());
      const group = el.ownerDocument.createElement("colgroup");
      columns.forEach((width) => {
        group.appendChild(el.ownerDocument.createElement("col")).style.width = `${width}px`;
      });
      el.prepend(group);
      set("table-layout", "fixed");
      set("width", `${columns.reduce((sum, width) => sum + width, 0)}px`);
    }
    if (marks.includes("final")) {
      set("position", "absolute");
      set("box-sizing", "border-box");
      set("margin", "0");
      set("top", "auto");
      set("bottom", "0");
      set("left", `${finalRect.left - root.left}px`);
      set("width", `${finalRect.width}px`);
    }
  });
  const top = before ? "padding-top:0!important;" : "";
  return `<div class="pdf-content" style="top:0;left:0;height:${pageHeight}px!important;${top}">${copy.innerHTML}</div>`;
}

const CSS_PX_PER_MM = 96 / 25.4;

const withPrintRule = (html, rule) => {
  const style = `<style>@media print{${rule}}</style>`;
  return /<\/head>/i.test(html) ? html.replace(/<\/head>/i, `${style}</head>`) : style + html;
};

/**
 * A printed document that runs past one page is laid out by the page planner,
 * so its signature sits at the foot of the last page beside the totals. One
 * that fits is returned untouched.
 */
async function markForPrint(html) {
  const { css, bodyHtml } = parseHtml(html);
  const margins = pageMargins(css);
  if (!margins || !/class\s*=\s*["'][^"']*\bsig/i.test(bodyHtml)) return html;
  const { wrapper, content } = createStyledContainer(css, bodyHtml);
  try {
    const signature = findSignature(content);
    if (!signature) return html;
    const doc = content.ownerDocument;
    await doc.fonts.ready;
    await Promise.all(
      Array.from(content.querySelectorAll("img")).map((image) => image.decode().catch(() => {})),
    );
    // Lay it out at the width the template's own page margins leave.
    const view = doc.defaultView;
    const height = margins.first * CSS_PX_PER_MM;
    content.style.width = `${(PAGE_W_MM - margins.left - margins.right) * CSS_PX_PER_MM}px`;
    // A template that pads itself out to a page is as long as what it holds.
    for (const el of [content, ...content.querySelectorAll("*")])
      if (parseFloat(view.getComputedStyle(el).minHeight) > height / 2) el.style.minHeight = "0";
    content.style.height = "auto";
    const blank = parseFloat(view.getComputedStyle(content).paddingBottom);
    const total = content.getBoundingClientRect().height;
    if (total < height - 0.5) return html;
    // Only the blank margin under the document is too long for the page. The
    // browser would push the last line onto a second page to make room for it.
    const spare = height - (total - blank);
    if (spare > 0.5) {
      const padding = Math.max(0, Math.floor(spare) - 1);
      return withPrintRule(html, `body{padding-bottom:${padding}px!important}`);
    }
    content.style.width = "";
    const { paddingLeft, paddingRight } = view.getComputedStyle(content);
    const wide = (padding, margin) => `${parseFloat(padding) + margin * CSS_PX_PER_MM}px!important`;
    const paper = `body{height:auto!important;min-height:0!important;padding-left:${wide(paddingLeft, margins.left)};padding-right:${wide(paddingRight, margins.right)}}`;
    markLongDocument(content, signature, {
      top: margins.top,
      bottom: Math.max(margins.bottom, MULTIPAGE_MARGIN_MM),
    });
    return `<html><head><style>${css}\n${paper}</style></head><body>${content.innerHTML}</body></html>`;
  } finally {
    wrapper.remove();
  }
}

export async function prepareLetterheadPrint(html, singleDocument = false) {
  if (!/data-print-letterhead-top\s*=/i.test(html)) {
    // Several documents printed as one: each already starts on its own page.
    if (html.includes(`class="${MERGED_PAGE_CLASS}"`)) return html;
    const marked = await markForPrint(html).catch(() => html);
    if (!marked.includes("data-print-long")) return marked;
    // Anything the planner cannot place prints as the browser breaks it.
    return prepareLetterheadPrint(marked, true).catch(() => html);
  }
  if (!singleDocument) {
    const parsed = new DOMParser().parseFromString(html, "text/html");
    const documents = Array.from(parsed.body.children).filter((node) =>
      node.classList.contains(MERGED_PAGE_CLASS),
    );
    if (documents.length) {
      const styles = Array.from(parsed.querySelectorAll("style"))
        .map((node) => node.outerHTML)
        .join("");
      const prepared = [];
      for (const document of documents) {
        const source = `<html><head>${styles}<style>.${MERGED_PAGE_CLASS}{min-height:0;break-after:auto;page-break-after:auto}</style></head><body>${document.outerHTML}</body></html>`;
        prepared.push(await prepareLetterheadPrint(source, true));
      }
      return buildMergedPrintDocument(prepared);
    }
  }
  const { default: JsPDF } = await import("jspdf");
  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);
  try {
    await content.ownerDocument.fonts.ready;
    await Promise.all(
      Array.from(content.querySelectorAll("img")).map((image) => image.decode().catch(() => {})),
    );
    // The page plan is the PDF export's own (paginateOntoPdf): the same cuts,
    // repeated table heading and signature pinned to the foot of the last page.
    // It only needs the geometry, so it runs against a blank canvas at one
    // canvas pixel per CSS pixel instead of a painted picture of the document.
    const rect = content.getBoundingClientRect();
    const canvas = document.createElement("canvas");
    canvas.width = Math.round(rect.width);
    canvas.height = Math.ceil(rect.height);
    const layout = paginateOntoPdf(new JsPDF({ unit: "mm", format: "a4" }), canvas, content);

    // Each printed page is the REAL document reduced to that page's rows, so
    // text, lines and logos print sharp instead of as a picture. A break outside
    // an item table shows it through windows cut to the plan instead.
    const stationery = content.querySelector("[data-print-letterhead-top]");
    const pxPerMm = canvas.width / PAGE_W_MM;
    const topPx = Number(stationery.getAttribute("data-print-letterhead-top")) * pxPerMm;
    const bottomPx = Number(stationery.getAttribute("data-print-letterhead-bottom")) * pxPerMm;
    const pageHeightPx = canvas.width * (PAGE_H_MM / PAGE_W_MM);
    const usablePx = pageHeightPx - topPx - bottomPx;
    const finalEl = content.querySelector("[data-print-final-block]");
    const finalRect = finalEl?.getBoundingClientRect();
    const finalBand =
      finalRect && finalRect.height > 0
        ? { start: finalRect.top - rect.top, end: finalRect.bottom - rect.top }
        : null;
    const view = (top, height, srcTop, left = 0, width = canvas.width) =>
      `<div class="lh-window" style="top:${top}px;left:${left}px;width:${width}px;height:${height}px">` +
      `<div class="pdf-content" style="top:${-srcTop}px;left:${-left}px">${bodyHtml}</div></div>`;
    const pages = layout.pageSlices.map((slice, index) => {
      const page = letterheadPageHtml(content, slice, layout.pageSlices[index + 1], usablePx);
      if (page)
        return `<section><div class="lh-page"><div class="lh-window" style="top:${topPx}px;left:0;width:${canvas.width}px;height:${usablePx}px">${page}</div></div></section>`;
      const isLast = index === layout.pageSlices.length - 1;
      const header = slice.repeatedHeader;
      const headerHeight = header?.height || 0;
      const windows = [];
      if (header) windows.push(view(topPx, header.height, header.start, header.left, header.width));
      const pinFinal =
        isLast && finalBand && finalBand.start >= slice.start && finalBand.end <= slice.end + 1;
      const bodyEnd = pinFinal ? finalBand.start : slice.end;
      windows.push(view(topPx + headerHeight, bodyEnd - slice.start, slice.start));
      if (pinFinal) {
        const height = finalBand.end - finalBand.start;
        windows.push(view(topPx + usablePx - height, height, finalBand.start));
      }
      return `<section><div class="lh-page">${windows.join("")}</div></section>`;
    });
    const scopedCss = unwrapPrintMedia(css)
      .replace(/@page\s*\{[^}]*\}/gi, "")
      .replace(/@media\s+screen\b/gi, "@media all")
      .replace(/(?<![.#\w-])body\b/g, ".pdf-content")
      .replace(/min-height\s*:\s*100vh\s*;?/g, "");
    const scale = ((PAGE_W_MM / 25.4) * 96) / canvas.width;
    return `<!doctype html><html><head><meta charset="utf-8">${PRINT_CSP_META}<style>${scopedCss}</style><style>@page{size:A4;margin:0}html,body{margin:0;padding:0;background:#fff}*{-webkit-print-color-adjust:exact;print-color-adjust:exact}section{position:relative;width:210mm;height:297mm;overflow:hidden;break-after:page;page-break-after:always}section:last-child{break-after:auto;page-break-after:auto}.lh-page{position:absolute;left:0;top:0;width:${canvas.width}px;height:${pageHeightPx}px;transform:scale(${scale});transform-origin:0 0}.lh-window{position:absolute;overflow:hidden}.lh-window thead,.lh-window tfoot{display:table-row-group!important}.lh-window>.pdf-content{position:absolute;box-sizing:border-box;width:${canvas.width}px;margin:0}</style></head><body>${pages.join("")}</body></html>`;
  } finally {
    wrapper.remove();
  }
}
