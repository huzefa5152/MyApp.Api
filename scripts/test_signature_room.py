"""Printed documents keep their content clear of the signature on every page.

Prints starter designs at many lengths through the app's own merge and print
code and measures the PDF: no row, total or note may reach the signature. It
also prints without keepSignatureRoom() and expects that to fail somewhere, so
a check that has stopped seeing the fault cannot pass. Blank space at the end of
a document must not print as a page holding only the signature.

Run:  python scripts/test_signature_room.py      (needs playwright and pymupdf)
"""
import json
import os
import subprocess
import sys
import tempfile

import pymupdf
from playwright.sync_api import sync_playwright

FRONT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "myapp-frontend")
DESIGNS = ["bill-green-gold", "quote-green-gold", "taxinvoice-classic-serif", "purchasebill-teal-slate"]
# Rows and stamp at which only blank space ran past the page.
BLANK = [("order-bold-banner", 22, False), ("order-left-sidebar", 15, True), ("order-modern-minimal", 19, True)]
ENTRY = """
import { mergeTemplate } from "./src/utils/templateEngine.js";
import { withPrintCss } from "./src/utils/printDocument.js";
import { keepSignatureRoom } from "./src/utils/printLayout.js";
import { SAMPLE_DATA } from "./src/utils/templateSampleData.js";
import { STARTER_TEMPLATES } from "./src/utils/starterTemplates.js";
window.ids = STARTER_TEMPLATES.map((t) => t.id);
const stamp = "data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='120' height='64'/>";
window.make = ([id, n, keep, stamped]) => {
  const t = STARTER_TEMPLATES.find((x) => x.id === id);
  const d = SAMPLE_DATA[t.type];
  const items = Array.from({ length: n }, (_, i) => ({ ...d.items[i % d.items.length], imagePath: null, sNo: i + 1 }));
  const f = document.body.appendChild(document.createElement("iframe"));
  f.style.width = "1000px";
  const doc = f.contentDocument;
  doc.write(withPrintCss(mergeTemplate(t.html, { ...d, items, hasLineImages: false, ...(stamped ? { stamp } : {}) })));
  doc.close();
  if (keep) keepSignatureRoom(doc);
  const walker = doc.createTreeWalker(doc.querySelector(".mpl-fixed"), NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) walker.currentNode.data = walker.currentNode.data.replace(/\\S+/g, "~$&");
  doc.querySelectorAll("base, meta[http-equiv]").forEach((el) => el.remove());
  const html = "<!DOCTYPE html>" + doc.documentElement.outerHTML;
  f.remove();
  return html;
};
"""


def touches(pdf):
    """True when text outside the signature reaches the signature line on any page."""
    for page in pymupdf.open(stream=pdf):
        words = page.get_text("words")
        signature = [w[1] for w in words if w[4].startswith("~")]
        if not signature or any(w[3] > min(signature) - 9 for w in words if not w[4].startswith("~")):
            return True
    return False


def main():
    with tempfile.TemporaryDirectory() as tmp:
        bundle = os.path.join(tmp, "bundle.js")
        subprocess.run(["node", "node_modules/esbuild/bin/esbuild", "--bundle", "--format=iife", f"--outfile={bundle}",
                        "--define:import.meta.env={}", "--log-level=error"], cwd=FRONT, input=ENTRY.encode(), check=True)
        with sync_playwright() as pw:
            browser = pw.chromium.launch()
            app, page = browser.new_page(), browser.new_page()
            app.set_content("<!DOCTYPE html><body></body>")
            app.add_script_tag(path=bundle)
            missing = set(DESIGNS) - set(app.evaluate("ids"))
            bad, seen = {True: [], False: []}, 0
            for design in DESIGNS:
                if design in missing:
                    continue
                for n in range(2, 34):
                    for keep in (True, False):
                        page.set_content(app.evaluate("(a) => make(a)", [design, n, keep]))
                        seen += keep
                        if touches(page.pdf(prefer_css_page_size=True, print_background=True)):
                            bad[keep].append(f"{design} at {n} rows")
            for design, n, stamped in BLANK:
                page.set_content(app.evaluate("(a) => make(a)", [design, n, True, stamped]))
                pages = pymupdf.open(stream=page.pdf(prefer_css_page_size=True, print_background=True))
                seen += 1
                if len(pages) != 1:
                    bad[True].append(f"{design} at {n} rows prints {len(pages)} pages, not 1")
            browser.close()
    print(f"without the room: {len(bad[False])} of {seen} prints touch the signature")
    problems = [f"unknown design {m}" for m in missing] + bad[True] + ([] if bad[False] else ["the check no longer sees the fault"])
    for p in problems:
        print("  FAIL", p)
    print(f"{seen - len(bad[True])}/{seen} signature room checks passed")
    sys.exit(1 if problems else 0)


main()
