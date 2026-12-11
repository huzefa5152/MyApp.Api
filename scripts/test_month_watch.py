"""Month watch: what in a month will make the books differ from the stock sheet.

GET /api/stock/company/{id}/month-watch?month=yyyy-MM lists, as they happen,
the causes of every real mismatch found on the importer (AY, Oct 2026). This
suite builds one month on a throwaway FIFO-by-GD company and checks that each
cause appears under its own heading, and that a clean month reports nothing:

  0. a company with a GD and an ordinary invoice: nothing to report
  1. the month matched to a sheet that equals the books: still nothing
  2. an invoice dated in the matched month, typed after the match
  3. an invoice line whose description names another item's goods
  4. a hand adjustment in the month
  5. an item sold before its GD came in (below zero)
  6. another month, a malformed month

Cross-company access is pinned in test_tenant_isolation.py; the MCP tool
check_month_watch in test_mcp_parity.py.

Usage:
    python scripts/test_month_watch.py --base <url> [--keep]
"""

import argparse
import os
import sys
import uuid

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_gd_import_costing as g  # noqa: E402

import requests  # noqa: E402

results = []


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + (f" -- {detail}" if detail and not ok else ""))
    return ok


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="http://localhost:5134")
    ap.add_argument("--username", default="admin")
    ap.add_argument("--password", default="admin123")
    ap.add_argument("--keep", action="store_true")
    a = ap.parse_args()
    base = a.base.rstrip("/")
    api = f"{base}/api"
    h = {"Authorization": f"Bearer {g.login(base, a.username, a.password)}"}

    def call(method, path, **kw):
        kw.setdefault("timeout", 300)
        return requests.request(method, f"{api}{path}", headers=h, **kw)

    tag = uuid.uuid4().hex[:6].upper()
    r = call("POST", "/companies", json={
        "name": f"_month_watch {tag}", "brandName": "WATCH", "fullAddress": "1 Test Street", "phone": "021-0000000",
        "ntn": "1234567-8", "startingChallanNumber": 1, "startingInvoiceNumber": 1, "startingPurchaseBillNumber": 1,
        "startingGoodsReceiptNumber": 1, "startingSalesQuoteNumber": 1, "startingSalesOrderNumber": 1,
        "fbrEnabled": False, "inventoryTrackingEnabled": True, "enableGl": False})
    if not r.ok:
        print(f"FATAL: create company ({r.status_code} {r.text[:200]})")
        return 2
    cid = r.json()["id"]
    print(f"\nCompany id={cid}  base={base}")
    call("POST", f"/stock/company/{cid}/flow-version", json={"version": 2})
    client = call("POST", "/clients", json={"name": f"Watch Client {tag}", "address": "1 Test Road, Karachi",
                                            "phone": "021-1234567", "companyId": cid,
                                            "registrationType": "Unregistered"}).json()["id"]
    VALVE, BELT, PUMP = f"BRASS GATE VALVE {tag}", f"RUBBER CONVEYOR BELT {tag}", f"WATER PUMP {tag}"
    HS = {VALVE: "8481.1000", BELT: "4010.1200", PUMP: "8413.7090"}
    ids = {}

    def stock():
        return {x["itemTypeName"]: x for x in call("GET", f"/stock/company/{cid}/onhand").json()}

    def item_id(name):
        if name not in ids:
            ids[name] = stock()[name]["itemTypeId"]
        return ids[name]

    def invoice(on, name, amount, description=None):
        return call("POST", "/invoices/standalone", json={
            "date": f"{on}T00:00:00Z", "companyId": cid, "clientId": client, "gstRate": 18,
            "items": [{"itemTypeId": item_id(name), "description": description or name, "quantity": 1, "uom": "Pcs",
                       "unitPrice": amount}]})

    def watch(month):
        return call("GET", f"/stock/company/{cid}/month-watch", params={"month": month})

    try:
        print("\n-- 0. A GD and an ordinary invoice: nothing to report --")
        body = [{"gdNumber": f"WATCH-SEP-{tag}", "gdDate": "2026-09-15", "description": n, "hsCode": HS[n],
                 "quantity": q, "unit": "Pcs", "assessedValue": round(v * 0.8, 2), "customsDuty": 0, "acd": 0,
                 "regulatoryDuty": 0, "others": 0, "salesTaxRate": 18, "astRate": 3, "incomeTaxRate": 6,
                 "addOnProfit": 0, "sellingValue": v, "claimMonth": "2026-09-01"}
                for n, q, v in ((VALVE, 10, 10000), (BELT, 10, 5000))]
        p = call("POST", "/spreadsheet-import/gd-costing/preview-manual", params={"companyId": cid, "mode": "new-arrivals"},
                 json={"lines": body}).json()
        r = call("POST", "/spreadsheet-import/gd-costing/commit", json={
            "companyId": cid, "fileSha256": p.get("fileSha256"), "fileName": p.get("fileName"),
            "fileSizeBytes": p.get("fileSizeBytes"), "lines": p.get("lines", []),
            "createMissingStock": True, "mode": "new-arrivals"})
        check("the September GD is entered", r.ok, r.text[:300])
        check("an ordinary October invoice", invoice("2026-10-05", VALVE, 4000).ok)
        w = watch("2026-10").json()
        check("nothing to report for October", w.get("issueCount") == 0 and w.get("lastMatch") is None, str(w)[:400])

        print("\n-- 1. October matched to a sheet that equals the books --")
        s = stock()
        rows = [{"sourceRow": 4, "itemNameOnSheet": VALVE, "hsCode": HS[VALVE], "lotRef": f"WATCH-SEP-{tag}",
                 "lotDate": "2026-09-15", "claimMonth": "2026-09-01", "unit": "Pcs",
                 "balanceQuantity": s[VALVE]["onHand"], "balanceValueExcludingTax": 6000, "balanceSalesTaxRate": 18},
                {"sourceRow": 5, "itemNameOnSheet": BELT, "hsCode": HS[BELT], "lotRef": f"WATCH-SEP-{tag}",
                 "lotDate": "2026-09-15", "claimMonth": "2026-09-01", "unit": "Pcs",
                 "balanceQuantity": 10, "balanceValueExcludingTax": 5000, "balanceSalesTaxRate": 18}]
        r = call("POST", f"/stock/company/{cid}/reconcile/apply",
                 json={"asOf": "2026-10-31", "sourceFile": "watch-oct.xlsx", "rows": rows})
        check("October is matched", r.ok and r.json().get("applied"), r.text[:300])
        w = watch("2026-10").json()
        check("the match is named, nothing else to report",
              (w.get("lastMatch") or {}).get("sourceFile") == "watch-oct.xlsx" and w.get("issueCount") == 0, str(w)[:400])

        print("\n-- 2. An October invoice typed after the match --")
        r = invoice("2026-10-20", VALVE, 1000)
        check("a 20 Oct invoice is typed now", r.ok, r.text[:200])
        number = r.json().get("invoiceNumber") if r.ok else None
        w = watch("2026-10").json()
        late = w.get("enteredAfterMatch", [])
        check("it is listed as typed after the match, with its invoice number",
              any(e["kind"] == "Invoice" and e.get("reference") == f"Invoice {number}" and e["itemTypeName"] == VALVE for e in late),
              str(late)[:400])

        print("\n-- 3. A line whose description names another item's goods --")
        check("a 21 Oct invoice puts conveyor belt on the valve item",
              invoice("2026-10-21", VALVE, 500, description=f"RUBBER CONVEYOR BELT {tag}").ok)
        w = watch("2026-10").json()
        wrong = w.get("wrongItemLines", [])
        check("the line is listed with the item it reads like",
              any(l["itemTypeName"] == VALVE and l["betterItemTypeName"] == BELT for l in wrong), str(wrong)[:400])
        check("an ordinary line is not listed", not any(l["description"] == VALVE for l in wrong), str(wrong)[:400])

        print("\n-- 4. A hand adjustment in the month --")
        r = call("POST", "/stock/adjust", json={"companyId": cid, "itemTypeId": item_id(BELT), "mode": "delta", "delta": -1,
                                                "movementDate": "2026-10-25", "notes": "one belt damaged"})
        check("one belt written off (25 Oct)", r.ok, r.text[:200])
        w = watch("2026-10").json()
        check("it is listed as a hand adjustment, with its reason",
              any(e["itemTypeName"] == BELT and e["notes"] == "one belt damaged" and e["quantity"] == -1
                  for e in w.get("handAdjustments", [])), str(w.get("handAdjustments"))[:400])

        print("\n-- 5. An item sold before its GD came in --")
        r = call("POST", "/itemtypes", params={"companyId": cid}, timeout=60,
                 json={"name": PUMP, "hsCode": HS[PUMP], "uom": "Pcs", "isFavorite": True})
        ids[PUMP] = r.json()["id"] if r.ok else None
        check("a 26 Oct invoice of 2,000 for a pump with no stock", invoice("2026-10-26", PUMP, 2000).ok)
        w = watch("2026-10").json()
        check("the pump is listed below zero by the amount",
              any(i["itemTypeName"] == PUMP and abs(i["valueExcludingTax"] + 2000) < 0.05 for i in w.get("belowZero", [])),
              str(w.get("belowZero"))[:400])
        expected = sum(len(w.get(k, [])) for k in ("enteredAfterMatch", "handAdjustments", "wrongItemLines",
                                                    "costGapLines", "belowZero"))
        check("the count is the sum of the lists", w.get("issueCount") == expected and expected >= 5,
              f"{w.get('issueCount')} vs {expected}")

        print("\n-- 6. Another month, and a malformed month --")
        w = watch("2026-11").json()
        check("November has no hand adjustments or invoice lines of its own",
              not w.get("handAdjustments") and not w.get("wrongItemLines"), str(w)[:300])
        check("a malformed month is refused", watch("October").status_code == 400)
    finally:
        if not a.keep:
            d = call("DELETE", f"/companies/{cid}")
            print(f"\nTeardown: delete company returned {d.status_code}")

    passed = sum(results)
    print(f"\n=== {passed}/{len(results)} month watch checks passed ===")
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
