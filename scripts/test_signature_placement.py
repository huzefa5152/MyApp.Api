"""A document longer than one page keeps its signature with the totals.

Prints and downloads starter designs at many lengths through the app's own code
(prepareLetterheadPrint, renderPdfBlob) and measures the pages: on a long
document the signature is at the foot of the last page and never alone there, no
item row is lost or printed twice, a one-page document prints as before, and blank
space under a document never prints as an empty page.

Run:  python scripts/test_signature_placement.py    (needs playwright, pymupdf)
"""
import base64
import re
import sys

import pymupdf
from playwright.sync_api import sync_playwright
from test_pdf_pagination import HARNESS_PATH, ViteServer, free_port

DESIGNS = ["bill-modern-minimal", "bill-green-gold", "taxinvoice-classic-serif", "challan-bold-banner", "quote-green-gold"]
# Only the blank space under these ran past the page, which printed an empty one.
BLANK = [("purchasebill-classic-serif", 3), ("purchasebill-bismillah-header", 15), ("bill-classic-serif", 8), ("order-bold-banner", 22)]
STAMP = "data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='120' height='64'/>"
SETUP = r"""async () => {
  const { STARTER_TEMPLATES } = await import('/src/utils/starterTemplates.js');
  const { SAMPLE_DATA } = await import('/src/utils/templateSampleData.js');
  const { mergeTemplate } = await import('/src/utils/templateEngine.js');
  const { withPrintCss } = await import('/src/utils/printDocument.js');
  const { findSignature } = await import('/src/utils/signaturePlacement.js');
  const { prepareLetterheadPrint, renderPdfBlob } = await import('/src/utils/exportUtils.js');
  window.merged = (id, n, stamp) => {
    const t = STARTER_TEMPLATES.find((x) => x.id === id);
    const d = SAMPLE_DATA[t.type];
    const items = Array.from({ length: n }, (_, i) => ({
      ...d.items[i % d.items.length], imagePath: null, sNo: i + 1, description: `ROW${String(i + 1).padStart(3, '0')}`,
    }));
    const doc = new DOMParser().parseFromString(mergeTemplate(t.html, { ...d, items, hasLineImages: false, ...(stamp ? { stamp } : {}) }), 'text/html');
    const walker = doc.createTreeWalker(findSignature(doc.body), NodeFilter.SHOW_TEXT);
    while (walker.nextNode()) walker.currentNode.data = walker.currentNode.data.replace(/\S+/g, '~$&');
    return '<!DOCTYPE html>' + doc.documentElement.outerHTML;
  };
  window.printed = async ([id, n, stamp]) => {
    const html = merged(id, n, stamp);
    const ready = await prepareLetterheadPrint(html);
    return [ready === html, withPrintCss(ready), withPrintCss(html)];
  };
  window.downloaded = async ([id, n]) => {
    const bytes = new Uint8Array(await (await renderPdfBlob(merged(id, n))).arrayBuffer());
    let text = '';
    for (let i = 0; i < bytes.length; i += 32768) text += String.fromCharCode(...bytes.subarray(i, i + 32768));
    return btoa(text);
  };
}"""


def words(pdf):
    return [page.get_text("words") for page in pymupdf.open(stream=pdf)]


def alone(pages):
    """The last page holds a signature and nothing else."""
    return len(pages) > 1 and all(w[4].startswith("~") for w in pages[-1])


def problems(pages, rows):
    found = []
    height = 842
    signature = [w for w in pages[-1] if w[4].startswith("~")]
    if not signature:
        found.append("no signature on the last page")
    elif alone(pages):
        found.append("the signature is alone on the last page")
    elif len(pages) > 1 and max(w[3] for w in signature) < height * 0.85:
        found.append("the signature is not at the foot of the last page")
    printed = sorted(m for page in pages for w in page for m in re.findall(r"ROW\d{3}", w[4]))
    if printed != [f"ROW{i + 1:03d}" for i in range(rows)]:
        found.append("a row is lost or printed twice")
    return found


def main():
    bad, before, checks = [], 0, 0
    port = free_port()
    with ViteServer(port), sync_playwright() as pw:
        browser = pw.chromium.launch()
        app, paper = browser.new_page(), browser.new_page()
        app.goto(f"http://127.0.0.1:{port}{HARNESS_PATH}")
        app.evaluate(SETUP)

        def pages(html):
            paper.set_content(re.sub(r'<base[^>]*>|<meta http-equiv="Content-Security[^>]*>', "", html))
            return words(paper.pdf(prefer_css_page_size=True, print_background=True))

        for design in DESIGNS:
            for rows in range(2, 44, 3):
                untouched, new, old = app.evaluate("(a) => printed(a)", [design, rows])
                was = pages(old)
                before += alone(was)
                checks += 1
                if untouched:
                    continue
                now = pages(new)
                if len(was) == 1 and now != was:
                    bad.append(f"{design}, {rows} rows: a one-page document was changed")
                bad += [f"{design}, {rows} rows: {p}" for p in problems(now, rows)]
            for rows in (3, 40):
                pdf = pymupdf.open(stream=base64.b64decode(app.evaluate("(a) => downloaded(a)", [design, rows])))
                checks += 1
                if (len(pdf) > 1) != (rows == 40):
                    bad.append(f"{design}, {rows} rows: the download has {len(pdf)} pages")
        empty = 0
        for design, rows in BLANK:
            _, new, old = app.evaluate("(a) => printed(a)", [design, rows, "" if design.startswith("order") else STAMP])
            now = pages(new)
            empty += len(pages(old)) > 1
            checks += 1
            if len(now) != 1:
                bad.append(f"{design}, {rows} rows: prints {len(now)} pages, not 1")
            bad += [f"{design}, {rows} rows: {p}" for p in problems(now, rows)]
        if empty != len(BLANK):
            bad.append("the check no longer sees the empty page")
        browser.close()
    print(f"left to the browser, the signature is alone on the last page {before} times")
    if not before:
        bad.append("the check no longer sees the fault")
    for problem in bad:
        print("  FAIL", problem)
    print(f"{checks} prints and downloads, {len(bad)} problems" if bad else f"{checks}/{checks} signature placement checks passed")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
