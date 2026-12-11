"""One importer month, end to end, typed the way the importers really type it.

Production shows every importer types a month's invoices and GDs in the
FOLLOWING month (26-49 days late on average), in no fixed order, then matches
the month to the consultant's stock sheet, sometimes more than once. This suite
replays that on a throwaway FIFO-by-GD company and checks after every step that
each item's value is what the consultant's sheet would say: GDs in, less the
invoice amounts, plus or minus adjustments, whatever order things were typed in.

  1. a September GD; October invoices; one sold before its GD (owed)
  2. a stock adjustment and its reversal, then an invoice dated before them
  3. the October GD typed late pays off what is owed
  4. customs re-assesses that GD (Revise from sheet)
  5. month end: the consultant's sheet matches the books to the paisa, an item
     sold before its GD matched as owed
  6. a late October invoice typed after the match; the corrected sheet replaces
     the first match
  7. November: the owed item's GD arrives and pays it off

Usage:
    python scripts/test_importer_month_flow.py --base <url> [--keep]
"""

import argparse
import io
import os
import sys
import uuid

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_gd_import_costing as g  # noqa: E402
from test_gd_revision import COL, download, preview, commit, rows_of, sheet_bytes  # noqa: E402

import requests  # noqa: E402

results = []


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + (f" -- {detail}" if detail and not ok else ""))
    return ok


def near(a, b, tol=0.05):
    return a is not None and abs(float(a) - float(b)) <= tol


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
        "name": f"_month_flow {tag}", "brandName": "FLOW", "fullAddress": "1 Test Street", "phone": "021-0000000",
        "ntn": "1234567-8", "startingChallanNumber": 1, "startingInvoiceNumber": 1, "startingPurchaseBillNumber": 1,
        "startingGoodsReceiptNumber": 1, "startingSalesQuoteNumber": 1, "startingSalesOrderNumber": 1,
        "fbrEnabled": False, "inventoryTrackingEnabled": True, "stockGuardHardBlock": True, "enableGl": True})
    if not r.ok:
        print(f"FATAL: create company ({r.status_code} {r.text[:200]})")
        return 2
    cid = r.json()["id"]
    print(f"\nCompany id={cid}  base={base}")
    call("POST", f"/stock/company/{cid}/flow-version", json={"version": 2})
    client = call("POST", "/clients", json={"name": f"Flow Client {tag}", "address": "1 Test Road, Karachi",
                                            "phone": "021-1234567", "companyId": cid,
                                            "registrationType": "Unregistered"}).json()["id"]
    VALVE, BELT, PUMP = f"FLOW VALVE {tag}", f"FLOW BELT {tag}", f"FLOW PUMP {tag}"
    HS = {VALVE: "8481.1000", BELT: "4010.1200", PUMP: "8413.7090"}

    def gd(number, gd_date, claim, lines):
        """New arrivals, typed: lines = [(item, qty, selling value)]."""
        body = [{"gdNumber": number, "gdDate": gd_date, "description": n, "hsCode": HS[n], "quantity": q, "unit": "Pcs",
                 "assessedValue": round(v * 0.8, 2), "customsDuty": 0, "acd": 0, "regulatoryDuty": 0, "others": 0,
                 "salesTaxRate": 18, "astRate": 3, "incomeTaxRate": 6, "addOnProfit": 0, "sellingValue": v,
                 "claimMonth": f"{claim}-01"} for n, q, v in lines]
        p = call("POST", "/spreadsheet-import/gd-costing/preview-manual",
                 params={"companyId": cid, "mode": "new-arrivals"}, json={"lines": body})
        if not p.ok:
            return p
        prev = p.json()
        return call("POST", "/spreadsheet-import/gd-costing/commit", json={
            "companyId": cid, "fileSha256": prev.get("fileSha256"), "fileName": prev.get("fileName"),
            "fileSizeBytes": prev.get("fileSizeBytes"), "lines": prev.get("lines", []),
            "createMissingStock": True, "mode": "new-arrivals"})

    def stock():
        return {x["itemTypeName"]: x for x in call("GET", f"/stock/company/{cid}/onhand").json()}

    ids = {}

    def item_id(name):
        if name not in ids:
            ids[name] = stock()[name]["itemTypeId"]
        return ids[name]

    def invoice(on, name, amount, qty=1):
        return call("POST", "/invoices/standalone", json={
            "date": f"{on}T00:00:00Z", "companyId": cid, "clientId": client, "gstRate": 18,
            "items": [{"itemTypeId": item_id(name), "description": name, "quantity": qty, "uom": "Pcs",
                       "unitPrice": round(amount / qty, 2)}]})

    def value(label, expect):
        s = stock()
        got = {n: (s.get(n) or {}).get("valueExcludingTax") for n in expect}
        check(label, all(near(got[n], v) for n, v in expect.items()), f"got {got} expected {expect}")

    def row(n, gd_no, name, qty, val, gd_date="2026-09-15", claim="2026-09-01"):
        return {"sourceRow": n, "itemNameOnSheet": name, "hsCode": HS[name], "lotRef": gd_no, "lotDate": gd_date,
                "claimMonth": claim, "unit": "Pcs", "balanceQuantity": qty, "balanceValueExcludingTax": val,
                "balanceSalesTaxRate": 18}

    try:
        print("\n-- 1. September GD, October invoices (one sold before its GD) --")
        r = call("POST", "/itemtypes", params={"companyId": cid}, timeout=60,
                 json={"name": PUMP, "hsCode": HS[PUMP], "uom": "Pcs", "isFavorite": True})
        check("the pump is in the catalog with no stock", r.ok, r.text[:200])
        ids[PUMP] = r.json()["id"] if r.ok else None
        r = gd("FLOW-SEP", "2026-09-15", "2026-09", [(VALVE, 100, 100000), (BELT, 50, 25000)])
        check("September's GD is entered", r.ok, r.text[:300])
        value("valve 100,000, belt 25,000", {VALVE: 100000, BELT: 25000})
        check("an invoice for 30,000 of valves (5 Oct)", invoice("2026-10-05", VALVE, 30000, 30).ok)
        check("an invoice for 40,000 of belts (8 Oct), more than the 25,000 held", invoice("2026-10-08", BELT, 40000, 80).ok)
        check("an invoice for 9,000 of pumps (20 Oct), none held yet", invoice("2026-10-20", PUMP, 9000, 6).ok)
        value("valve 70,000; belt owes 15,000; pump owes 9,000", {VALVE: 70000, BELT: -15000, PUMP: -9000})

        print("\n-- 2. An adjustment and its reversal, then an invoice dated before them --")
        vid = item_id(VALVE)
        r = call("POST", "/stock/adjust", json={"companyId": cid, "itemTypeId": vid, "mode": "delta", "delta": 5,
                                                "unitCostExcludingTax": 800, "movementDate": "2026-10-10",
                                                "notes": "five found in the store"})
        check("five valves at 800 added (10 Oct)", r.ok, r.text[:200])
        r = call("POST", "/stock/adjust", json={"companyId": cid, "itemTypeId": vid, "mode": "set",
                                                "targetQuantity": stock()[VALVE]["onHand"] - 5,
                                                "targetValueExcludingTax": 70000, "movementDate": "2026-10-10",
                                                "notes": "reverses the five: they were already counted"})
        check("and reversed back to 70,000", r.ok, r.text[:200])
        value("the pair nets to nothing", {VALVE: 70000})
        check("an invoice dated 3 Oct for 20,000 of valves is typed now", invoice("2026-10-03", VALVE, 20000, 20).ok)
        value("valve 50,000: the reversal keeps the value it had (the Pak Trade case)", {VALVE: 50000})

        print("\n-- 3. October's GD typed late pays off what is owed --")
        r = gd("FLOW-OCT", "2026-10-12", "2026-10", [(BELT, 40, 32000), (VALVE, 20, 30000)])
        check("October's GD is entered after the invoices", r.ok, r.text[:300])
        value("belt 32,000 - 15,000 owed = 17,000; valve 80,000", {BELT: 17000, VALVE: 80000})

        print("\n-- 4. Customs re-assesses October's GD --")
        cons = g.find_consignment_id(api, h, cid, "FLOW-OCT")
        r, wb = download(api, h, cons)
        ok = check("the GD downloads as a sheet", r.ok and wb is not None, f"http {r.status_code}")
        if ok:
            ws = wb.worksheets[0]
            ws.cell(rows_of(ws)[BELT], COL["selling"], 28000)
            r = preview(api, h, cons, sheet_bytes(wb))
            p = r.json() if r.ok else {}
            check("the revised sheet previews with one changed line", r.ok and p.get("changed") == 1, r.text[:300])
            r = commit(api, h, cons, p)
            check("the revision applies", r.ok, r.text[:300])
        value("belt 28,000 - 15,000 = 13,000", {BELT: 13000, VALVE: 80000})

        print("\n-- 5. Month end: the consultant's October sheet --")
        s = stock()
        sheet = [row(4, "FLOW-SEP", VALVE, 50, 50000),
                 row(5, "FLOW-OCT", VALVE, 20, 30000, "2026-10-12", "2026-10-01"),
                 row(6, "FLOW-SEP", BELT, 0, 0),
                 row(7, "FLOW-OCT", BELT, round(s[BELT]["onHand"], 4), 13000, "2026-10-12", "2026-10-01"),
                 row(8, "FLOW-NOV", PUMP, round(s[PUMP]["onHand"], 4), -9000, "2026-10-20", "2026-10-01")]
        req = {"asOf": "2026-10-31", "sourceFile": "oct.xlsx", "rows": sheet}
        p = call("POST", f"/stock/company/{cid}/reconcile/plan", json=req).json()
        items = {i["itemTypeName"]: i for i in p.get("items", [])}
        check("every item is planned, none set aside", set(items) == {VALVE, BELT, PUMP} and not p.get("notApplied")
              and all(not i.get("error") for i in items.values()), f"{list(items)} {p.get('notApplied')} {p.get('messages')}")
        check("the sheet equals the books before anything is applied",
              near(p.get("currentValueExcludingTax"), p.get("sheetValueExcludingTax"))
              and near(p.get("plannedValueExcludingTax"), p.get("sheetValueExcludingTax")),
              f"books {p.get('currentValueExcludingTax')} sheet {p.get('sheetValueExcludingTax')} planned {p.get('plannedValueExcludingTax')}")
        check("the pump is matched as an amount owed", near((items.get(PUMP) or {}).get("targetValueExcludingTax"), -9000),
              f"{items.get(PUMP)}")
        r = call("POST", f"/stock/company/{cid}/reconcile/apply", json=req)
        check("October is matched", r.ok and r.json().get("applied"), r.text[:300])
        value("and nothing moved", {VALVE: 80000, BELT: 13000, PUMP: -9000})

        print("\n-- 6. A late October invoice, then the corrected sheet --")
        check("an invoice dated 28 Oct for 10,000 of valves is typed after the match",
              invoice("2026-10-28", VALVE, 10000, 10).ok)
        value("valve 70,000: it comes off the matched lines", {VALVE: 70000})
        sheet[0] = row(4, "FLOW-SEP", VALVE, 40, 40000)
        req2 = {**req, "sourceFile": "oct-corrected.xlsx", "rows": sheet}
        p = call("POST", f"/stock/company/{cid}/reconcile/plan", json=req2).json()
        check("the plan says October was matched before", bool(p.get("earlierReconciles")), f"{p.get('messages')}")
        check("and the corrected sheet equals the books", near(p.get("currentValueExcludingTax"), p.get("sheetValueExcludingTax")),
              f"books {p.get('currentValueExcludingTax')} sheet {p.get('sheetValueExcludingTax')}")
        r = call("POST", f"/stock/company/{cid}/reconcile/apply", json={**req2, "replaceEarlierReconcile": True})
        check("the corrected sheet replaces the first match", r.ok and r.json().get("applied"), r.text[:300])
        value("valve 70,000, belt 13,000, pump -9,000", {VALVE: 70000, BELT: 13000, PUMP: -9000})

        print("\n-- 7. November: the pump's GD arrives --")
        r = gd("FLOW-NOV", "2026-11-05", "2026-11", [(PUMP, 10, 12000)])
        check("November's GD is entered", r.ok, r.text[:300])
        value("pump 12,000 - 9,000 owed = 3,000", {PUMP: 3000})
        check("an invoice dated 10 Nov for 2,000 of pumps", invoice("2026-11-10", PUMP, 2000, 2).ok)
        value("pump 1,000; October's items untouched", {PUMP: 1000, VALVE: 70000, BELT: 13000})
    finally:
        if not a.keep:
            d = call("DELETE", f"/companies/{cid}")
            print(f"\nTeardown: delete company returned {d.status_code}")

    passed = sum(results)
    print(f"\n=== {passed}/{len(results)} month flow checks passed ===")
    return 0 if passed == len(results) else 1


if __name__ == "__main__":
    sys.exit(main())
