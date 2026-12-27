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
// Blocks that move to the next page whole rather than being cut.
const KEEP_WHOLE = ".no-break, .totals-wrap, .totals";

/**
 * Where the rasterised page may be cut WITHOUT slicing a line item in half.
 *
 * html2canvas paints the whole document as one continuous bitmap — it has no
 * concept of a page — so a template's `page-break-inside: avoid` does nothing
 * on this path. The slicer used to advance by a fixed number of pixels, which
 * put the page boundary wherever it happened to fall: on a 40-line invoice a
 * row was sliced through the middle, its top half at the foot of page 1 and its
 * bottom half at the head of page 2. Neither half is readable, so the line item
 * is effectively missing from the document.
 *
 * This returns the BOTTOM EDGE of every block that must not be broken, in
 * canvas pixels, so the slicer can cut in the gap between rows instead. The
 * selector matches what printDocument.js protects on the browser print path
 * (`tr`, `img`, `.no-break`), so the PDF and the print break in the same places.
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
 * Draw one document into an existing jsPDF, starting a new page when the
 * caller already owns page one.
 *
 * Split out of exportToPdf so a bulk operation can append many documents to one
 * PDF without a second renderer: a consolidated invoice pack is then a sequence
 * of real pages, each drawn exactly as that document prints on its own.
 */
export async function renderIntoPdf(pdf, html, opts = {}) {
  const { default: html2canvas } = await import("html2canvas");
  // Every document after the first opens its own page. That is what keeps
  // invoice 2 off the end of invoice 1 -- a physical page break, not a CSS one
  // the rasteriser would ignore.
  if (opts.newPage) pdf.addPage();
  const { css, bodyHtml } = parseHtml(html);
  const { wrapper, content } = createStyledContainer(css, bodyHtml);
  const footerHolder = detachPrintFooter(wrapper, content);
  const repeatTable = opts.repeatTableHeader ? content.querySelector(opts.repeatTableHeader) : null;
  let repeatHeader = null;
  if (repeatTable?.querySelector("thead")) {
    repeatHeader = repeatTable.cloneNode(false);
    repeatHeader.appendChild(repeatTable.querySelector("thead").cloneNode(true));
    repeatHeader.style.width = `${repeatTable.getBoundingClientRect().width}px`;
    const originalCells = repeatTable.querySelectorAll("thead th");
    repeatHeader.querySelectorAll("th").forEach((th, i) => {
      th.style.width = `${originalCells[i].getBoundingClientRect().width}px`;
    });
    repeatTable.parentElement.appendChild(repeatHeader);
  }

  await new Promise((r) => setTimeout(r, 400));

  try {
    const headerCanvas = repeatHeader
      ? await html2canvas(repeatHeader, { scale: 2, useCORS: true, windowWidth: 796 })
      : null;
    repeatHeader?.remove();
    await document.fonts.ready;
    await Promise.all(
      Array.from(content.querySelectorAll("img")).map((img) => img.decode().catch(() => {})),
    );
    const canvas = await html2canvas(content, {
      scale: 2,
      useCORS: true,
      letterRendering: true,
      windowWidth: 796,
    });
    const footerCanvas = footerHolder
      ? await html2canvas(footerHolder, {
          scale: 2,
          useCORS: true,
          letterRendering: true,
          windowWidth: 796,
        })
      : null;
    const imgData = canvas.toDataURL("image/jpeg", 0.98);
    const pageW = pdf.internal.pageSize.getWidth();
    const pageH = pdf.internal.pageSize.getHeight();
    const inset = opts.marginMm ?? 0;
    const drawW = pageW - inset * 2;
    const imgH = (canvas.height * drawW) / canvas.width;
    const marginMm = opts.marginMm ?? 8;

    // Same signature on the bottom of every page as the print path produces.
    const footerData =
      footerCanvas && footerCanvas.height ? footerCanvas.toDataURL("image/png") : null;
    const footerMmH = footerData ? (footerCanvas.height * drawW) / footerCanvas.width : 0;
    const stampFooter = (gap = marginMm) => {
      if (!footerData) return;
      pdf.addImage(footerData, "PNG", inset, pageH - gap - footerMmH, drawW, footerMmH);
    };
    const canvasScale = canvas.height / (content.scrollHeight || 1);
    const extent = footerData ? contentExtent(content, canvasScale) : null;
    const footerGap = extent
      ? singlePageFooterGap(pageH, (extent.flow * drawW) / canvas.width, footerMmH, marginMm)
      : marginMm;

    let pagesAdded = 0;
    const singlePageHeight = inset ? pageH - inset * 2 : pageH * 1.02;
    if (imgH <= singlePageHeight && footerGap !== null) {
      pdf.addImage(imgData, "JPEG", inset, inset, drawW, Math.min(imgH, pageH));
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
      // MEASURED off the canvas rather than assumed: html2canvas rounds, and a
      // half-pixel error compounds down a long document.
      const cuts = atomicCutPoints(content, canvasScale);
      const headerMmH = headerCanvas ? (headerCanvas.height * drawW) / headerCanvas.width : 0;
      const pageEnds = [];
      let start = 0;
      // A template padded out to a full page must not spill blank pages.
      const contentEnd = extent ? Math.min(extent.all, canvas.height) : canvas.height;
      while (start < contentEnd) {
        const reserved = pageEnds.length ? (headerMmH * canvas.width) / drawW : 0;
        const band = pageCanvasH - reserved;
        const shiftedCuts = cuts.filter((c) => c > start).map((c) => c - start);
        let end = start + choosePageCuts(shiftedCuts, band, contentEnd - start)[0];
        // The last page keeps whatever background or frame still fits on it.
        if (end >= contentEnd)
          end = Math.max(end, Math.min(canvas.height, Math.floor(start + band)));
        pageEnds.push(end);
        start = end;
      }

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
        const headerHeight = pageNum > 0 ? headerMmH : 0;
        if (headerHeight)
          pdf.addImage(
            headerCanvas.toDataURL("image/png"),
            "PNG",
            inset,
            marginMm,
            drawW,
            headerHeight,
          );
        pdf.addImage(sliceData, "JPEG", inset, marginMm + headerHeight, drawW, sliceMmH);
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
  const { default: jsPDF } = await import("jspdf");
  const pdf = new jsPDF({ unit: "mm", format: "a4", orientation: opts.orientation || "portrait" });
  await renderIntoPdf(pdf, html, opts);
  pdf.save(`${String(filename || "report").replace(/(?:\.pdf)+$/i, "")}.pdf`);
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
