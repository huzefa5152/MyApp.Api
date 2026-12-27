import { paginateInvoice } from "./paginateInvoice";
import { saveAs } from "file-saver";
import { choosePageCuts, singlePageFooterGap } from "./pdfPageCuts";

/**
 * Parse full HTML document, extract CSS from <style> tags and body content.
 */
function parseHtml(html) {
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
 * Create a styled container in the main document for PDF rendering.
 */
function createStyledContainer(css, bodyHtml) {
  const wrapper = document.createElement("div");
  wrapper.style.cssText =
    "position:fixed;left:-9999px;top:0;width:796px;z-index:-1;background:#fff;";

  let scopedCss = css.replace(/\bbody\b/g, ".pdf-content");
  scopedCss = scopedCss.replace(/min-height\s*:\s*100vh\s*;?/g, "");
  scopedCss += "\n.pdf-content{box-sizing:border-box;width:796px;}";

  const style = document.createElement("style");
  style.textContent = scopedCss;
  wrapper.appendChild(style);

  const content = document.createElement("div");
  content.className = "pdf-content";
  content.innerHTML = bodyHtml;
  wrapper.appendChild(content);

  document.body.appendChild(wrapper);
  flattenVerticalText(content);
  return { wrapper, content };
}

/**
 * Swap vertical text for a picture of itself. html2canvas has no writing-mode
 * support: it paints each letter upright and on top of the next. Only a plain,
 * single-line run is swapped, which is all the templates use; a CSS rotation on
 * the element still applies, because html2canvas does handle transforms.
 */
function flattenVerticalText(content) {
  const scale = 4;
  for (const el of content.querySelectorAll("*")) {
    const cs = getComputedStyle(el);
    if (!cs.writingMode.startsWith("vertical") || el.children.length) continue;
    const raw = el.textContent.replace(/\s+/g, " ").trim();
    const width = el.clientWidth;
    const height = el.clientHeight;
    if (!raw || !width || !height) continue;
    const upper = cs.textTransform === "uppercase";
    const text = upper ? raw.toUpperCase() : raw;

    const canvas = document.createElement("canvas");
    canvas.width = width * scale;
    canvas.height = height * scale;
    canvas.style.cssText = `display:block;width:${width}px;height:${height}px;`;
    const ctx = canvas.getContext("2d");
    ctx.scale(scale, scale);
    ctx.translate(width / 2, 0);
    ctx.rotate(Math.PI / 2);
    ctx.font = `${cs.fontStyle} ${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`;
    ctx.fillStyle = cs.color;
    ctx.textBaseline = "middle";
    const spacing = parseFloat(cs.letterSpacing) || 0;
    let x = parseFloat(cs.paddingTop) || 0;
    for (const ch of text) {
      ctx.fillText(ch, x, 0);
      x += ctx.measureText(ch).width + spacing;
    }
    el.style.width = `${width}px`;
    el.style.height = `${height}px`;
    el.style.padding = "0";
    el.replaceChildren(canvas);
  }
}

/**
 * Lift the page-bottom signature out of the captured flow.
 *
 * utils/printLayout.js pins the signature with `position: fixed`, which the
 * browser repeats on every printed page. html2canvas has no pages — it paints
 * one tall bitmap — so a fixed element would be captured once, at whatever the
 * real viewport happened to be. Instead the signature is moved into a sibling
 * container (carrying the same `.pdf-content` class, so the scoped template CSS
 * still applies), rasterised on its own, and stamped onto the bottom of every
 * PDF page below. The hidden spacer printLayout put in the item table's <tfoot>
 * is dropped: a bitmap repeats no <tfoot>, so it only ever reserved room once,
 * and the slicer now keeps the signature's height free on every page instead.
 */
function detachPrintFooter(wrapper, content) {
  const footer = content.querySelector(".mpl-fixed");
  if (!footer) return null;
  const holder = document.createElement("div");
  holder.className = "pdf-content";
  // flow-root keeps the signature's own top margin inside the captured box.
  holder.style.cssText = "box-sizing:border-box;width:796px;display:flow-root !important;";
  footer.style.position = "static";
  // The holder already carries the template's body padding; keep the wrapper's
  // inherited copy from doubling it.
  footer.style.paddingLeft = "0";
  footer.style.paddingRight = "0";
  holder.appendChild(footer);
  wrapper.appendChild(holder);
  content.querySelectorAll(".mpl-spacer").forEach((el) => el.remove());
  return holder;
}

/**
 * Export rendered template HTML to PDF.
 */
/**
 * Resolve once every <img> in `root` has finished loading, or the timeout
 * elapses -- whichever comes first.
 *
 * html2canvas paints whatever the DOM shows AT THE MOMENT IT RUNS. An image
 * still in flight has no intrinsic size, so it rasterises as nothing: the PDF
 * loses a logo or a letterhead while the text around it is fine. A fixed sleep
 * is not a fix, it is a bet on the network.
 *
 * The print path has waited properly since the Jorbai Sales Quote bug
 * (2026-06-27, printDocument.writeAndPrint) -- a banner measured 0px when
 * printed immediately and 133px once loaded. This gives the PDF and Excel
 * paths the same guarantee, and it is what lets a print template reference its
 * artwork by URL instead of carrying it inline as base64.
 *
 * A broken or stalled image must never hang an export, so the timeout always
 * wins in the end and a decode failure resolves rather than rejects.
 */
async function waitForImages(root, timeoutMs = 5000) {
  const imgs = Array.from(root.querySelectorAll("img"));
  const pending = imgs.filter((img) => !img.complete || img.naturalWidth === 0);
  if (pending.length === 0) return;

  const settled = pending.map(
    (img) =>
      new Promise((resolve) => {
        // decode() reports when the bytes are ready to PAINT, which is what
        // html2canvas needs; load alone can fire a beat earlier.
        if (typeof img.decode === "function") {
          img.decode().then(resolve, resolve);
          return;
        }
        img.addEventListener("load", resolve, { once: true });
        img.addEventListener("error", resolve, { once: true });
      }),
  );

  await Promise.race([
    Promise.all(settled),
    new Promise((resolve) => setTimeout(resolve, timeoutMs)),
  ]);
}

// Blocks that move to the next page whole rather than being cut.
const KEEP_WHOLE = ".no-break, .totals-wrap, .totals";

/**
 * Where the rasterised page may be cut WITHOUT slicing a line item in half.
 *
 * html2canvas paints the whole document as one continuous bitmap — it has no
 * concept of a page — so a template's `page-break-inside: avoid` does nothing
 * on this path. The old loop advanced by a fixed number of pixels, which put
 * the page boundary wherever it happened to fall: on a 40-line invoice a row
 * was sliced through the middle, its top half at the foot of page 1 and its
 * bottom half at the head of page 2. Neither half is readable, so the line
 * item is effectively missing from the document. Reported against a real
 * 2-page bulk PDF, 2026-09-09.
 *
 * This returns the BOTTOM EDGE of every block that must not be broken, in
 * canvas pixels, so the slicer can cut in the gap between rows instead. The
 * selector matches what printDocument.js protects on the browser print path
 * (`tr`, `img`, `.no-break`), so the PDF and the print now break in the same
 * places.
 *
 * A block is never itself forced to fit: if a row is taller than a page it
 * still has to be cut, and the caller falls back to the hard limit.
 */
function atomicCutPoints(content, scale) {
  const top = content.getBoundingClientRect().top;
  const points = new Set();
  for (const el of content.querySelectorAll(`tr, img, ${KEEP_WHOLE}`)) {
    if (el.parentElement?.closest(KEEP_WHOLE)) continue;
    // A photo's bottom edge is part-way down its row, so it is not a safe cut.
    if (el.tagName === "IMG" && el.closest("tr")) continue;
    const r = el.getBoundingClientRect();
    if (r.height <= 0) continue;
    points.add(Math.round((r.bottom - top) * scale));
  }
  return [...points].sort((a, b) => a - b);
}

/**
 * How far down the document's own content reaches, in canvas pixels. Templates
 * pad themselves out to a full page, so the bitmap's height says nothing about
 * whether the signature has room. `flow` is the running content; `all` adds
 * absolutely positioned text such as a sidebar caption, which sits beside the
 * items and so never pushes the signature onto another page.
 */
function contentExtent(content, scale) {
  const top = content.getBoundingClientRect().top;
  const isPositioned = (el) => {
    for (let n = el; n && n !== content; n = n.parentElement) {
      if (/^(absolute|fixed)$/.test(getComputedStyle(n).position)) return true;
    }
    return false;
  };
  let flow = 0;
  let all = 0;
  const reach = (el, bottom) => {
    all = Math.max(all, bottom);
    if (bottom > flow && !isPositioned(el)) flow = bottom;
  };
  // Take in the padding and border of the box drawn around an element, but not
  // a wrapper that merely stretches down the page.
  const boxBottom = (el, start) => {
    let bottom = start;
    for (let n = el; n && n !== content; n = n.parentElement) {
      const edge = n.getBoundingClientRect().bottom;
      if (edge - bottom > 24) break;
      bottom = Math.max(bottom, edge);
    }
    return bottom - top;
  };
  const range = document.createRange();
  const walker = document.createTreeWalker(content, NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) {
    if (!walker.currentNode.data.trim()) continue;
    range.selectNodeContents(walker.currentNode);
    const r = range.getBoundingClientRect();
    const parent = walker.currentNode.parentElement;
    if (r.height > 0) reach(parent, boxBottom(parent, r.bottom));
  }
  for (const el of content.querySelectorAll("tr, img, canvas, svg, hr")) {
    const r = el.getBoundingClientRect();
    if (r.height > 0) reach(el, boxBottom(el, r.bottom));
  }
  return { flow: Math.ceil(flow * scale), all: Math.ceil(all * scale) };
}

/**
 * Render HTML to a PDF.
 *
 * `opts` defaults to what every caller got before it existed -- A4 portrait,
 * drawn edge to edge -- because the ~113 document templates that declare a
 * @page margin have always had it ignored here, and quietly honouring it would
 * re-margin every bill and challan at once. Callers that want the page set up
 * properly pass it:
 *
 *   orientation   "portrait" | "landscape"
 *   sideMarginMm  white space down the left and right edges. A wide grid needs
 *                 it: with none the table runs into the paper's edge and the
 *                 outermost columns read as cut off (Sales Detail, 2026-09-04).
 */
export async function renderIntoPdf(pdf, html, opts = {}) {
  const orientation = opts.orientation === "landscape" ? "landscape" : "portrait";
  const sideMarginMm = Number(opts.sideMarginMm) || 0;
  const { default: html2canvas } = await import("html2canvas");
  // Appending to a document that already has content: the caller owns page
  // one, so every document after the first opens its own page. This is what
  // makes a consolidated PDF a sequence of documents rather than a collage --
  // invoice 2 starts on a fresh sheet because it starts on a fresh PDF page,
  // not because of a CSS page-break the renderer might ignore.
  if (opts.newPage) pdf.addPage();
  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);
  const footerHolder = detachPrintFooter(wrapper, content);

  // How wide the page is rendered before being scaled onto the paper. 796px is
  // an A4 portrait's printable width; a landscape sheet is half as wide again,
  // and a grid with two dozen columns needs every pixel of it -- laid out at
  // portrait width the far columns simply fall off the canvas.
  const renderWidth = orientation === "landscape" ? 1123 : 796;
  if (orientation === "landscape") {
    wrapper.style.width = renderWidth + "px";
    content.style.width = renderWidth + "px";
  }

  // Fonts and layout settle in a tick; images take as long as they take.
  await new Promise((r) => setTimeout(r, 400));
  await waitForImages(wrapper);

  try {
    const composed = await paginateInvoice(content);
    if (composed.length) {
      for (let i = 0; i < composed.length; i++) {
        if (i) pdf.addPage();
        const canvas = await html2canvas(composed[i], {
          scale: 2,
          useCORS: true,
          backgroundColor: "#fff",
        });
        pdf.addImage(canvas.toDataURL("image/jpeg", 0.98), "JPEG", 12, 12, 186, 273);
      }
      return composed.length;
    }
    const canvas = await html2canvas(content, {
      scale: 2,
      useCORS: true,
      letterRendering: true,
      windowWidth: renderWidth,
    });
    const footerCanvas = footerHolder
      ? await html2canvas(footerHolder, {
          scale: 2,
          useCORS: true,
          letterRendering: true,
          windowWidth: renderWidth,
        })
      : null;
    const imgData = canvas.toDataURL("image/jpeg", 0.98);
    const pageW = orientation === "landscape" ? 297 : 210;
    const pageH = orientation === "landscape" ? 210 : 297;
    const marginMm = 8;
    // Where the artwork sits once the side margins are taken off.
    const drawX = sideMarginMm;
    const drawW = pageW - sideMarginMm * 2;
    const imgH = (canvas.height * drawW) / canvas.width;

    // Same signature on the bottom of every page as the print path produces.
    const footerData =
      footerCanvas && footerCanvas.height ? footerCanvas.toDataURL("image/png") : null;
    const footerMmH = footerData ? (footerCanvas.height * drawW) / footerCanvas.width : 0;
    const stampFooter = (gap = marginMm) => {
      if (!footerData) return;
      pdf.addImage(footerData, "PNG", drawX, pageH - gap - footerMmH, drawW, footerMmH);
    };
    const canvasScale = canvas.height / (content.scrollHeight || 1);
    const extent = footerData ? contentExtent(content, canvasScale) : null;
    const footerGap = extent
      ? singlePageFooterGap(pageH, (extent.flow * drawW) / canvas.width, footerMmH, marginMm)
      : marginMm;

    let pagesAdded = 0;
    if (imgH <= pageH * 1.02 && footerGap !== null) {
      pdf.addImage(
        imgData,
        "JPEG",
        drawX,
        sideMarginMm ? marginMm : 0,
        drawW,
        Math.min(imgH, pageH),
      );
      stampFooter(footerGap);
      pagesAdded = 1;
    } else {
      // Multi-page: leave a top + bottom white margin on EVERY page so
      // consecutive pages don't butt together — page 1 ends with a bottom
      // margin and page 2 starts with a top margin (previously the tall image
      // was sliced edge-to-edge at exact A4 heights, so the break looked
      // "combined" and rows were cut flush). Content is sliced into
      // (pageH − 2·margin) tall bands, each drawn `marginMm` down from the top.
      // The signature is stamped inside the bottom margin of every page, so its
      // height comes off the band too. Without that it covered the last rows.
      const contentMm = pageH - marginMm * 2 - footerMmH;
      const pageCanvasH = (canvas.width * contentMm) / drawW; // slice height in canvas px

      // Cut in the gaps between rows rather than at fixed offsets. The scale is
      // MEASURED off the canvas rather than assumed to be opts.scale: html2canvas
      // rounds, and a half-pixel error compounds down a long document.
      const cuts = atomicCutPoints(content, canvasScale);
      // A template padded out to a full page must not spill blank pages.
      const contentEnd = extent ? Math.min(extent.all, canvas.height) : canvas.height;
      const pageEnds = choosePageCuts(cuts, pageCanvasH, contentEnd);
      // The last page keeps whatever background or frame still fits on it.
      const lastStart = pageEnds.length > 1 ? pageEnds[pageEnds.length - 2] : 0;
      pageEnds[pageEnds.length - 1] = Math.max(
        contentEnd,
        Math.min(canvas.height, Math.floor(lastStart + pageCanvasH)),
      );

      let y = 0;
      let pageNum = 0;
      for (const end of pageEnds) {
        if (pageNum > 0) pdf.addPage();
        const sliceH = end - y;
        const page = document.createElement("canvas");
        page.width = canvas.width;
        page.height = sliceH;
        page.getContext("2d").drawImage(canvas, 0, -y);
        const sliceData = page.toDataURL("image/jpeg", 0.98);
        const sliceMmH = (sliceH * drawW) / canvas.width;
        pdf.addImage(sliceData, "JPEG", drawX, marginMm, drawW, sliceMmH);
        stampFooter();
        y = end;
        pageNum++;
      }
      pagesAdded = pageNum;
    }
    return pagesAdded;
  } finally {
    document.body.removeChild(wrapper);
  }
}

/**
 * Render HTML to a PDF and save it. The original one-document entry point,
 * behaviour unchanged -- it now just owns the jsPDF instance and the save,
 * while renderIntoPdf above does the drawing. Every bulk operation reuses that
 * same primitive, so a bulk PDF of one invoice is identical to this one.
 */
export async function exportToPdf(html, filename, opts = {}) {
  const orientation = opts.orientation === "landscape" ? "landscape" : "portrait";
  const { default: jsPDF } = await import("jspdf");
  const pdf = new jsPDF({ unit: "mm", format: "a4", orientation });
  await renderIntoPdf(pdf, html, opts);
  pdf.save(`${filename}.pdf`);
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
  // One sheet, one image, no pages — so the signature simply flows at the end
  // and the reserved strip printLayout put in the <tfoot> comes back out.
  const pinned = content.querySelector(".mpl-fixed");
  if (pinned) pinned.style.position = "static";
  content.querySelectorAll(".mpl-spacer").forEach((el) => el.remove());

  await new Promise((r) => setTimeout(r, 400));
  await waitForImages(wrapper);

  try {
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
    const pageRowSpan = Math.ceil((totalWidthPx * (297 / 210)) / rowHeight);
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
