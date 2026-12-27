"""A document printed through MCP is laid out as the Print button lays it out.

Serves render bundles from a fake MCP server on this machine, runs
myapp-frontend/scripts/print-document.mjs --pdf-only against it and measures the
PDF: the signature is at the foot of every page and nothing reaches it, no row
is lost, and a script inside the template does not run.

Run:  python scripts/test_mcp_print_document.py     (needs Edge and pymupdf)
"""
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

import pymupdf

FRONT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "myapp-frontend")
TEMPLATE = """<!DOCTYPE html><html><head><meta charset="utf-8"><style>
@media print { @page { size: A4; margin: 10mm; } }
table { width: 100%; border-collapse: collapse; } td, th { border: 1px solid #333; padding: 5px; }
.totals { margin-top: 10px; line-height: 30px; } .sigs { margin-top: 40px; }
</style></head><body>
<table><thead><tr><th>Item</th></tr></thead><tbody>
{{#each items}}<tr><td>{{this.description}}</td></tr>{{/each}}</tbody></table>
<div class="totals">SUBTOTAL<br>GST<br>GRANDTOTAL</div>
<div class="footer-sect"><div class="sigs">SIGNHERE</div></div>
<script>document.body.append("SCRIPTRAN")</script><img src="data:," onerror="document.body.append('SCRIPTRAN')">
</body></html>"""


class Mcp(BaseHTTPRequestHandler):
    def do_POST(self):
        args = json.loads(self.rfile.read(int(self.headers["Content-Length"])))["params"]["arguments"]
        rows = [{"description": f"ROW{i:03d}"} for i in range(args["documentId"])]
        text = json.dumps({"html": TEMPLATE, "data": {"items": rows}, "stamp": None, "stamps": {}, "signed": False,
                           "companyId": 1, "documentType": "Bill", "documentId": args["documentId"],
                           "template": {"id": 1, "name": "Test"}})
        chunk = {"content": text, "nextOffset": None, "sha256": hashlib.sha256(text.encode()).hexdigest()}
        body = json.dumps({"result": {"content": [{"text": json.dumps(chunk)}]}}).encode()
        self.send_response(200)
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


def problems(pdf, rows):
    found, words = [], []
    for number, page in enumerate(pdf, 1):
        here = page.get_text("words")
        words += [w[4] for w in here]
        signature = [w for w in here if w[4] == "SIGNHERE"]
        if len(signature) != 1 or signature[0][3] < page.rect.height * 0.9:
            found.append(f"page {number}: the signature is not at the foot")
        elif any(w[3] > signature[0][1] for w in here if w[4] != "SIGNHERE"):
            found.append(f"page {number}: content reaches the signature")
    if sorted(w for w in words if w.startswith("ROW")) != [f"ROW{i:03d}" for i in range(rows)]:
        found.append("rows lost or printed twice")
    if any("SCRIPTRAN" in w for w in words):
        found.append("a script in the template ran")
    return found


def main():
    server = HTTPServer(("127.0.0.1", 0), Mcp)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    env = {**os.environ, "MYAPP_MCP_TOKEN_TEST": "test"}
    counts, bad = [1, 20, 25, 27, 29, 31, 34, 60], []
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as out:
        for rows in counts:
            run = subprocess.run(["node", "scripts/print-document.mjs", "--site", "test", "--base",
                                  f"http://127.0.0.1:{server.server_port}", "--company", "1", "--type", "Bill",
                                  "--id", str(rows), "--pdf-only", "--out", out],
                                 cwd=FRONT, env=env, capture_output=True, text=True, encoding="utf-8")
            if run.returncode:
                bad.append(f"{rows} rows: {(run.stderr or run.stdout).strip()[-300:]}")
                continue
            with pymupdf.open(os.path.join(out, f"test-1-Bill-{rows}-unsigned.pdf")) as pdf:
                bad += [f"{rows} rows, {p}" for p in problems(pdf, rows)]
    for b in bad:
        print("  FAIL", b)
    print(f"{len(counts)} documents, {len(bad)} problems" if bad else f"{len(counts)}/{len(counts)} MCP print checks passed")
    sys.exit(1 if bad else 0)


main()
