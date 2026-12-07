#!/usr/bin/env python3
"""
An OLD invoice takes its AMOUNT out of stock (MCP prepare_invoice_stock_by_amount).

Invoices entered before the sale-by-value watermark (CLAUDE.md 5b-24) took out
the quantity typed on them. The tool makes such an invoice take out its amount,
as every newer invoice does, without changing the invoice or its FBR filing.

A fresh suite cannot create an invoice older than the watermark, so this one
creates invoices and then, in the LOCAL database only, moves the watermark up to
them and puts back the typed quantity on their stock movement. The watermark is
restored in a finally block.

    1. A GD brings 100 Pcs worth 100,000; an old invoice of 30,000 typed as 60
       Pcs took 60,000 out. Prepare saves nothing; commit leaves 70,000 and 70
       Pcs, the invoice line carries 30 as its stock quantity, and it is audited.
    2. Prepared again it is refused: it already takes out what it buys.
    3. An old invoice beyond stock (15,000 against 10,000) takes its amount out
       once a later GD arrives: the item ends at 25,000 in - 15,000 = 10,000.
    4. Refused: an invoice past the watermark, another company's invoice, and a
       user without stock.policy.manage.

LOCAL only; needs sqlcmd.
Usage: python scripts/test_invoice_stock_by_amount.py --base http://localhost:5136 --db MyApp_Importer_Local
"""
import argparse
import json
import subprocess
import sys
from datetime import datetime

import requests

import mcp_importer_fixture as fx

for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

ap = argparse.ArgumentParser()
ap.add_argument("--base", default="http://localhost:5136")
ap.add_argument("--sql-server", default=r".\MSSQLSERVER02")
ap.add_argument("--db", default="MyApp_Importer_Local")
ap.add_argument("--username", default="admin")
ap.add_argument("--password", default="admin123")
ap.add_argument("--keep", action="store_true")
ARGS = ap.parse_args()
if "localhost" not in ARGS.base and "127.0.0.1" not in ARGS.base:
    sys.exit("LOCAL only.")
fx.set_base(ARGS.base)
API = ARGS.base.rstrip("/") + "/api"
WM = "Stock.SaleByValueAfterInvoiceId"
results = []


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + ("" if ok else f" -- {str(detail)[:400]}"))
    return ok


def near(a, b, tol=0.05):
    return abs(float(a or 0) - float(b or 0)) <= tol


def sql(q):
    out = subprocess.run(["sqlcmd", "-S", ARGS.sql_server, "-d", ARGS.db, "-E", "-C", "-I", "-b", "-h", "-1", "-W",
                          "-Q", "SET NOCOUNT ON; " + q], capture_output=True, text=True)
    assert out.returncode == 0, out.stdout + out.stderr
    return [l.strip() for l in out.stdout.splitlines() if l.strip()]


def main():
    r = requests.post(f"{API}/auth/login", json={"username": ARGS.username, "password": ARGS.password}, timeout=60)
    if not r.ok:
        print(f"FATAL: login failed ({r.status_code})")
        return 2
    h = {"Authorization": f"Bearer {r.json()['token']}"}

    def call(method, path, **kw):
        kw.setdefault("timeout", 180)
        return requests.request(method, f"{API}{path}", headers=h, **kw)

    tag = datetime.now().strftime("%m%d%H%M%S")
    r = call("POST", "/companies", json={
        "name": f"_stock_by_amount {tag}", "brandName": "SBA", "fullAddress": "1 Test Street",
        "phone": "021-0000000", "ntn": "1234567-8", "startingChallanNumber": 1, "startingInvoiceNumber": 1,
        "startingPurchaseBillNumber": 1, "startingGoodsReceiptNumber": 1, "startingSalesQuoteNumber": 1,
        "startingSalesOrderNumber": 1, "fbrEnabled": False, "inventoryTrackingEnabled": True,
        "stockGuardHardBlock": True, "enableGl": False})
    if not r.ok:
        print(f"FATAL: create company ({r.status_code} {r.text[:200]})")
        return 2
    cid = r.json()["id"]
    print(f"\nCompany id={cid}  base={ARGS.base}")
    call("POST", f"/stock/company/{cid}/flow-version", json={"version": 2})
    client = call("POST", "/clients", json={"name": f"SBA Client {tag}", "address": "1 Test Road, Karachi",
                                             "phone": "021-1234567", "companyId": cid,
                                             "registrationType": "Unregistered"}).json()["id"]

    def gd(number, gd_date, qty, selling, name, code):
        line = {"gdNumber": number, "gdDate": gd_date, "description": name, "hsCode": code, "quantity": qty,
                "unit": "Pcs", "assessedValue": selling * 0.8, "customsDuty": 0, "acd": 0, "regulatoryDuty": 0,
                "others": 0, "salesTaxRate": 18, "astRate": 3, "incomeTaxRate": 6, "addOnProfit": 0,
                "sellingValue": selling}
        p = call("POST", "/spreadsheet-import/gd-costing/preview-manual",
                 params={"companyId": cid, "mode": "new-arrivals"}, json={"lines": [line]})
        if not p.ok:
            return p
        prev = p.json()
        return call("POST", "/spreadsheet-import/gd-costing/commit", json={
            "companyId": cid, "fileSha256": prev.get("fileSha256"), "fileName": prev.get("fileName"),
            "fileSizeBytes": prev.get("fileSizeBytes"), "lines": prev.get("lines", []),
            "createMissingStock": True, "mode": "new-arrivals"})

    def item(prefix):
        rows = call("GET", f"/stock/company/{cid}/onhand").json()
        return next((x for x in rows if x["itemTypeName"].upper().startswith(prefix)), None)

    def invoice(on, prefix, qty, price):
        it = item(prefix)
        r = call("POST", "/invoices/standalone", json={
            "date": f"{on}T00:00:00Z", "companyId": cid, "clientId": client, "gstRate": 18,
            "items": [{"itemTypeId": it["itemTypeId"], "description": prefix, "quantity": qty, "uom": "Pcs",
                       "unitPrice": price}]})
        assert r.ok, r.text[:300]
        return r.json()["id"]

    def make_old(inv_id, qty):
        """Move the watermark up to this invoice and put the typed quantity back on its movement."""
        sql(f"UPDATE SystemSettings SET Value = '{inv_id}' WHERE [Key] = '{WM}'")
        sql(f"UPDATE StockMovements SET Quantity = {qty} WHERE CompanyId = {cid} AND SourceType = 2 AND SourceId = {inv_id}")

    def moved(inv_id):
        return float(sql(f"SELECT Quantity FROM StockMovements WHERE CompanyId = {cid} AND SourceType = 2 AND SourceId = {inv_id}")[0])

    original = sql(f"SELECT Value FROM SystemSettings WHERE [Key] = '{WM}'")
    if not original:
        print("FATAL: no sale-by-value watermark in this database")
        return 2
    original = original[0]
    admin = fx.login(ARGS.username, ARGS.password)
    try:
        fx.remove_users(admin, "sba_")
        sysr = fx.system_roles(admin)
        role = fx.role_with(admin, "sba_stock_policy", ["stock.policy.manage", "stock.dashboard.view"])
        _, jw = fx.make_user(admin, "sba_agent", [cid], [fx.staff_role(admin), role, sysr["MCP Access"], sysr["MCP Write"]])
        tok = fx.token_for(jw, [cid])

        def prepare(inv_id):
            refused, text = fx.call(tok, "prepare_invoice_stock_by_amount", {"companyId": cid, "invoiceId": inv_id})
            return (None, text) if refused else (json.loads(text), text)

        def commit(plan):
            return fx.call(tok, "commit_action", {"planId": plan["planId"]})

        print("\n-- 1. An old invoice that took its typed quantity --")
        check("GD: 100 Pcs worth 100,000", gd("SBA-GD-1", "2026-10-01", 100, 100000, f"SBA VALVE {tag}", "8481.1000").ok)
        inv1 = invoice("2026-10-10", "SBA VALVE", 60, 500)
        make_old(inv1, 60)
        it = item("SBA VALVE")
        check("as an old invoice it took 60 Pcs = 60,000", it and near(it["valueExcludingTax"], 40000) and near(it["onHand"], 40, 1e-4),
              it and (it["onHand"], it["valueExcludingTax"]))
        plan, text = prepare(inv1)
        p = plan and plan.get("details")
        line = p and (p.get("items") or [{}])[0]
        check("prepare: 60 -> 30 Pcs, item 40,000 -> 70,000",
              line and near(line.get("stockOutNow"), 60, 1e-4) and near(line.get("stockOutAfter"), 30, 1e-4)
              and near(line.get("itemValueAfter"), 70000), text[:400])
        check("prepare saves nothing", near(moved(inv1), 60, 1e-4), moved(inv1))
        refused, text = commit(plan) if plan else (True, "no plan")
        it = item("SBA VALVE")
        check("commit: the invoice now takes out its 30,000 (70 Pcs worth 70,000 left)",
              not refused and it and near(it["valueExcludingTax"], 70000) and near(it["onHand"], 70, 1e-4),
              (text[:300], it and (it["onHand"], it["valueExcludingTax"])))
        sq = sql(f"SELECT CONVERT(varchar(40), StockQuantity) FROM InvoiceItems WHERE InvoiceId = {inv1}")
        check("the invoice line carries 30 as its stock quantity", sq and near(sq[0], 30, 1e-4), sq)
        inv = call("GET", f"/invoices/{inv1}").json()
        check("the invoice itself is unchanged (60 Pcs, 30,000)",
              near(inv["items"][0]["quantity"], 60, 1e-6) and near(inv.get("subtotal"), 30000), inv.get("items"))
        aud = sql(f"SELECT COUNT(*) FROM AuditLogs WHERE ExceptionType = 'INVOICE_STOCK_BY_AMOUNT' AND CompanyId = {cid}")
        check("it is audited", aud and int(aud[0]) == 1, aud)

        print("\n-- 2. Prepared again --")
        plan, text = prepare(inv1)
        check("refused: it already takes out what its amount buys", plan is None and "already" in text, text[:300])

        print("\n-- 3. An old invoice beyond stock, settled by a later GD --")
        check("GD: 10 Pcs worth 10,000", gd("SBA-GD-2", "2026-10-01", 10, 10000, f"SBA PUMP {tag}", "8413.7090").ok)
        inv2 = invoice("2026-10-05", "SBA PUMP", 5, 3000)
        make_old(inv2, 5)
        check("GD: 10 more Pcs worth 20,000, dated after the invoice",
              gd("SBA-GD-3", "2026-10-12", 10, 20000, f"SBA PUMP {tag}", "8413.7090").ok)
        plan, text = prepare(inv2)
        refused, ctext = commit(plan) if plan else (True, text)
        it = item("SBA PUMP")
        check("the item ends at 30,000 in - 15,000 invoiced = 15,000",
              not refused and it and near(it["valueExcludingTax"], 15000, 1.0), (ctext[:300], it and it["valueExcludingTax"]))

        print("\n-- 4. Refusals --")
        sql(f"UPDATE SystemSettings SET Value = '{original}' WHERE [Key] = '{WM}'")
        inv3 = invoice("2026-11-20", "SBA VALVE", 1, 1000)
        plan, text = prepare(inv3)
        check("an invoice past the watermark: already takes its amount out", plan is None and "already" in text, text[:300])
        other = sql(f"SELECT TOP 1 Id FROM Invoices WHERE CompanyId <> {cid} ORDER BY Id")
        if other:
            plan, text = prepare(int(other[0]))
            check("another company's invoice is refused", plan is None, text[:300])
        _, jw2 = fx.make_user(admin, "sba_staff", [cid], [fx.staff_role(admin), sysr["MCP Access"], sysr["MCP Write"]])
        tok2 = fx.token_for(jw2, [cid])
        refused, text = fx.call(tok2, "prepare_invoice_stock_by_amount", {"companyId": cid, "invoiceId": inv1})
        check("without stock.policy.manage it is refused", refused, text[:300])
    finally:
        sql(f"UPDATE SystemSettings SET Value = '{original}' WHERE [Key] = '{WM}'")
        fx.remove_users(admin, "sba_")
        if not ARGS.keep:
            call("DELETE", f"/companies/{cid}")

    failed = results.count(False)
    print(f"\n{len(results) - failed}/{len(results)} invoice stock-by-amount checks passed")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
