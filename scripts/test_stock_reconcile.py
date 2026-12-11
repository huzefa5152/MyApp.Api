#!/usr/bin/env python3
"""
Reconcile to my stock sheet, end to end (2026-10-03). Rules: CLAUDE.md 5b-17.

A fresh FIFO company holds two items. Its stock sheet says:

    item     on books        sheet rows                       expectation
    VALVE    100 / 10,000    GD-R1 60 / 7,000, GD-R2 30 / 2,000   counted 90 != 100:
                                                               quantity correction PROPOSED
    PUMP     100 / 20,000    GD-R3 59.3712 / 9,000,             derived 59.3712: books' 100
                             GD-R4 40 / 12,000                  kept, gap on the derived line
    (none)   --              GD-R5 under an unknown HS code      unmatched -> must be decided

    1. The plan says what will happen and refuses Apply while a row is undecided.
    2. Leaving that row out makes the plan applicable.
    3. Apply corrects VALVE to 90 (dated at the sheet's month end) and restates
       both items to the sheet's GD lines; PUMP keeps 100 units.
    4. Re-planning the same sheet afterwards finds nothing left to change.
    6. The sample sheet the screen offers reads for reconcile even after the
       same file was imported as opening stock (the "already imported" checks
       belong to importing, not reconciling).
    5. A plan for a company that does not exist is refused (cross-company:
       test_tenant_isolation.py suite 21).

Usage:
    python scripts/test_stock_reconcile.py [--base URL] [--username U] [--password P] [--keep]
"""
import argparse
import json
import os
import sys
from datetime import datetime

try:
    import requests
except ImportError:
    print("requests is required:  pip install requests")
    sys.exit(2)

for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, ValueError):
        pass

results = []


def check(name, ok, detail=""):
    results.append(("PASS" if ok else "FAIL", name, detail))
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + (f" -- {detail}" if detail and not ok else ""))
    return ok


def near(a, b, tol=0.02):
    try:
        return abs(float(a) - float(b)) <= tol
    except (TypeError, ValueError):
        return False


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="http://localhost:5134")
    ap.add_argument("--username", default="admin")
    ap.add_argument("--password", default="admin123")
    ap.add_argument("--keep", action="store_true")
    a = ap.parse_args()
    api = a.base.rstrip("/") + "/api"
    r = requests.post(f"{api}/auth/login", json={"username": a.username, "password": a.password}, timeout=60)
    if not r.ok:
        print(f"FATAL: login failed ({r.status_code})")
        return 2
    h = {"Authorization": f"Bearer {r.json()['token']}"}
    tag = datetime.now().strftime("%m%d%H%M%S")

    r = requests.post(f"{api}/companies", headers=h, timeout=60, json={
        "name": f"_reconcile {tag}", "brandName": "RECON", "fullAddress": "1 Test Street",
        "phone": "021-0000000", "ntn": "1234567-8", "startingChallanNumber": 1, "startingInvoiceNumber": 1,
        "startingPurchaseBillNumber": 1, "startingGoodsReceiptNumber": 1,
        "startingSalesQuoteNumber": 1, "startingSalesOrderNumber": 1,
        "fbrEnabled": False, "inventoryTrackingEnabled": True, "enableGl": False})
    if not r.ok:
        print(f"FATAL: create company ({r.status_code} {r.text[:200]})")
        return 2
    cid = r.json()["id"]
    item_ids = []
    try:
        def item(name, hs):
            r = requests.post(f"{api}/itemtypes", headers=h, params={"companyId": cid}, timeout=60,
                              json={"name": name, "hsCode": hs, "uom": "Pcs", "isFavorite": True})
            r.raise_for_status()
            item_ids.append(r.json()["id"])
            return r.json()["id"]

        valve = item(f"RECON VALVE {tag}", "8481.8090")
        pump = item(f"RECON PUMP {tag}", "8413.7090")
        for iid, value in ((valve, 10000), (pump, 20000)):
            r = requests.post(f"{api}/stock/opening", headers=h, timeout=60, json={
                "companyId": cid, "itemTypeId": iid, "quantity": 100, "valueExcludingTax": value,
                "salesTaxRate": 18, "asOfDate": "2026-07-01"})
            check(f"opening set for item {iid}", r.ok, r.text[:200])

        def row(n, gd, hs, name, qty, value):
            return {"sourceRow": n, "itemNameOnSheet": name, "hsCode": hs, "lotRef": gd, "lotDate": "2026-07-15",
                    "claimMonth": "2026-07-01", "unit": "Pcs", "balanceQuantity": qty,
                    "balanceValueExcludingTax": value, "balanceSalesTaxRate": 18}

        rows = [row(4, "GD-R1", "8481.8090", f"RECON VALVE {tag}", 60, 7000),
                row(5, "GD-R2", "8481.8090", f"RECON VALVE {tag}", 30, 2000),
                row(6, "GD-R3", "8413.7090", f"RECON PUMP {tag}", 59.3712, 9000),
                row(7, "GD-R4", "8413.7090", f"RECON PUMP {tag}", 40, 12000),
                row(8, "GD-R5", "9999.9999", "MYSTERY GOODS", 5, 500)]
        req = {"asOf": "2026-09-30", "sourceFile": "recon.xlsx", "rows": rows}

        print("\n-- 0. A sheet is dated on its month end --")
        # AY, 2026-11-15: a September sheet matched dated 18 Oct put every
        # October document entered later in front of the match.
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h,
                          json={**req, "asOf": "2026-10-18"}, timeout=120)
        msg = (r.json() if r.status_code == 400 else {}).get("message", "")
        check("a sheet dated mid-month is refused, naming the month end to use",
              r.status_code == 400 and "30 Sep 2026" in msg and "stock count" in msg, f"{r.status_code} {r.text[:300]}")
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h,
                          json={**req, "asOf": "2026-10-18", "isStockCount": True}, timeout=120)
        check("a mid-month stock count is still planned", r.ok, f"{r.status_code} {r.text[:200]}")

        print("\n-- 1. The plan --")
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, json=req, timeout=120)
        p = r.json() if r.ok else {}
        items = {i["itemTypeId"]: i for i in p.get("items", [])}
        check("the plan answers", r.ok, f"http {r.status_code}: {r.text[:200]}")
        check("an unknown HS code is a question, not a guess",
              [u["sourceRow"] for u in p.get("unmatched", [])] == [8], str(p.get("unmatched")))
        check("Apply is refused while a row is undecided", p.get("canApply") is False)
        v = items.get(valve, {})
        check("VALVE: counted 90 against 100 -> a quantity correction is proposed",
              v.get("proposeSheetQuantity") is True and near(v.get("sheetQuantity"), 90, 1e-4), str(v)[:200])
        pm = items.get(pump, {})
        check("PUMP: a derived 59.3712 is not proposed; the books' 100 is kept",
              pm.get("proposeSheetQuantity") is False and near(pm.get("targetQuantity"), 100, 1e-4)
              and any(near(l["quantity"], 60, 1e-4) for l in pm.get("lines", [])), str(pm)[:300])

        print("\n-- 2. Leave the unknown row out --")
        rows[4]["chosenItemTypeId"] = -1
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, json=req, timeout=120)
        p = r.json() if r.ok else {}
        check("the plan becomes applicable", r.ok and p.get("canApply") is True,
              f"{r.status_code} unmatched={p.get('unmatched')} errors={[i.get('error') for i in p.get('items', [])]}")
        check("and the plan's value is the sheet's for the two items",
              near(p.get("plannedValueExcludingTax"), 9000 + 21000), str(p.get("plannedValueExcludingTax")))

        print("\n-- 3. Apply --")
        req["useSheetQuantityItemTypeIds"] = [valve]
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/apply", headers=h, json=req, timeout=300)
        check("Apply succeeds", r.ok and r.json().get("applied") is True, f"http {r.status_code}: {r.text[:300]}")
        # Both the apply and the restatement it runs inside its transaction are
        # audited (2026-10-21: the inner one used to be lost silently).
        al = requests.get(f"{api}/auditlogs", headers=h, timeout=60,
                          params={"search": f"company {cid}", "pageSize": 50}).json().get("items", [])
        kinds = {a.get("exceptionType") for a in al}
        check("the apply and its restatement each wrote an audit row",
              {"STOCK_RECONCILE_APPLY", "STOCK_FIFO_RESTATEMENT"} <= kinds, str(sorted(k for k in kinds if k)))
        oh = {x["itemTypeId"]: x for x in requests.get(f"{api}/stock/company/{cid}/onhand", headers=h, timeout=60).json()}
        check("VALVE corrected to 90 / 9,000", near(oh[valve]["onHand"], 90, 1e-4) and near(oh[valve]["valueExcludingTax"], 9000),
              f"{oh[valve]['onHand']} / {oh[valve]['valueExcludingTax']}")
        check("PUMP keeps 100 units, valued at the sheet's 21,000",
              near(oh[pump]["onHand"], 100, 1e-4) and near(oh[pump]["valueExcludingTax"], 21000),
              f"{oh[pump]['onHand']} / {oh[pump]['valueExcludingTax']}")
        mv = requests.get(f"{api}/stock/company/{cid}/movements", headers=h, timeout=60,
                          params={"itemTypeId": valve, "pageSize": 50}).json().get("items", [])
        check("the quantity correction is dated at the sheet's month end",
              any(m["sourceType"] == "Adjustment" and m["movementDate"][:10] == "2026-09-30" for m in mv),
              str([(m["sourceType"], m["movementDate"][:10]) for m in mv]))
        # The restatement too (2026-10-05): dated "today" it sat after the month it
        # restated, and that month's sheet, Annex-H1 and tie-out never saw it.
        check("the GD restatement is dated at the sheet's month end, not today",
              any(m["sourceType"] == "Revaluation" and m["movementDate"][:10] == "2026-09-30" for m in mv)
              and not any(m["sourceType"] == "Revaluation" and m["movementDate"][:10] != "2026-09-30" for m in mv),
              str([(m["sourceType"], m["movementDate"][:10]) for m in mv]))
        gd = requests.get(f"{api}/stock/company/{cid}/gd-details", headers=h, timeout=60).json()
        names = sorted({g["gdNumber"] for g in gd})
        check("both items now hold the sheet's GD lines", {"GD-R1", "GD-R2", "GD-R3", "GD-R4"} <= set(names), str(names))

        print("\n-- 4. Re-plan the same sheet --")
        req.pop("useSheetQuantityItemTypeIds", None)
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, json=req, timeout=120).json()
        changed = [i["itemTypeName"] for i in p.get("items", [])
                   if not near(i["targetValueExcludingTax"], i["currentValueExcludingTax"], 0.01)
                   or (i["useSheetQuantity"] and not near(i["sheetQuantity"], i["onHand"], 1e-4))]
        check("nothing is left to change", not changed, str(changed))

        print("\n-- 7. A month reconciled twice --")
        # AY, Oct 2026: October was reconciled to a draft sheet, then the
        # consultant sent a corrected one. A second reconcile of a month says
        # which sheet it replaces and waits for a yes.
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, json=req, timeout=120).json()
        earlier = [e.get("sourceFile") for e in p.get("earlierReconciles", [])]
        check("planning the month again names the sheet it was reconciled to", earlier == ["recon.xlsx"], str(earlier))
        check("...and Apply waits for a confirmation",
              p.get("canApply") is False and any("already reconciled" in m for m in p.get("messages", [])), str(p.get("messages")))
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h,
                          json={**req, "replaceEarlierReconcile": True}, timeout=120).json()
        check("confirmed, the plan applies", p.get("canApply") is True, str(p.get("messages")))
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/apply", headers=h, json=req, timeout=300)
        check("an unconfirmed second apply is refused and changes nothing", r.status_code == 400, f"{r.status_code} {r.text[:200]}")
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h,
                          json={**req, "asOf": "2026-08-31"}, timeout=120).json()
        check("another month is not held up", not p.get("earlierReconciles"), str(p.get("earlierReconciles")))

        print("\n-- 8. A value correction says why, and in which month --")
        # AY, 4 Dec 2026: an October value was corrected with no reason,
        # dated December; October stayed short.
        def adjust(**kw):
            return requests.post(f"{api}/stock/adjust", headers=h, timeout=120, json={
                "companyId": cid, "itemTypeId": pump, "mode": "delta", "delta": 0, "valueDelta": 100, **kw})
        r = adjust(movementDate="2026-09-30")
        check("a value change with no reason is refused", r.status_code == 400 and "why" in r.text, f"{r.status_code} {r.text[:200]}")
        r = adjust(movementDate="2026-10-15", notes="late correction")
        body = r.json() if r.status_code == 409 else {}
        check("one dated in a later month than the stock sheet asks first, naming the sheet's date",
              r.status_code == 409 and body.get("code") == "after_stock_sheet" and "30-09-2026" in body.get("error", ""),
              f"{r.status_code} {r.text[:300]}")
        on = {x["itemTypeId"]: x for x in requests.get(f"{api}/stock/company/{cid}/onhand", headers=h, timeout=60).json()}
        check("...and nothing was written", near(on[pump]["valueExcludingTax"], 21000), str(on[pump]["valueExcludingTax"]))
        r = adjust(movementDate="2026-10-15", notes="a new change in October", confirmAfterStockSheet=True)
        check("confirmed, it is recorded", r.ok, f"{r.status_code} {r.text[:200]}")
        r = adjust(movementDate="2026-09-30", notes="corrects the September sheet", valueDelta=-100)
        check("a correction dated on the sheet's own date needs no confirmation", r.ok, f"{r.status_code} {r.text[:200]}")
        # 2026-12-08: a quantity change says why too (33 of 71 hand
        # adjustments on the importer carried no note).
        qty_only = {"companyId": cid, "itemTypeId": pump, "mode": "delta", "delta": 1, "movementDate": "2026-10-15"}
        r = requests.post(f"{api}/stock/adjust", headers=h, timeout=120, json=qty_only)
        check("a quantity change with no reason is refused", r.status_code == 400 and "why" in r.text,
              f"{r.status_code} {r.text[:200]}")
        r = requests.post(f"{api}/stock/adjust", headers=h, timeout=120, json={**qty_only, "notes": "found in the store"})
        check("with a reason it needs no confirmation", r.ok, f"{r.status_code} {r.text[:200]}")

        # 2026-12-08: the plan lists the hand adjustments since the last
        # reconcile, so the operator sees what the sheet will overwrite.
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, timeout=300,
                          json={**req, "replaceEarlierReconcile": True}).json()
        since = p.get("adjustmentsSinceLastReconcile") or []
        reasons = [a.get("notes") for a in since]
        check("the plan lists the adjustments since the last reconcile, with their reasons",
              p.get("lastReconciledAt") and {"a new change in October", "corrects the September sheet",
                                              "found in the store"} <= set(reasons)
              and all(a.get("onThisSheet") for a in since if a.get("itemTypeId") == pump),
              str(since)[:400])

        # The month reconciled again: the question names the NEWEST sheet (AY, 7 Dec 2026
        # named the draft both sheets replaced).
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/apply", headers=h, timeout=300,
                          json={**req, "sourceFile": "recon-final.xlsx", "replaceEarlierReconcile": True})
        check("a confirmed second reconcile of the month applies", r.ok and r.json().get("applied") is True, f"{r.status_code} {r.text[:200]}")
        r = adjust(movementDate="2026-10-20", notes="late correction")
        check("...and a later correction names the newest sheet", r.status_code == 409 and "recon-final.xlsx" in r.text, f"{r.status_code} {r.text[:300]}")

        print("\n-- 9. A count corrected as at the sheet's date, not today --")
        # Pak Trade, Dec 2026: 641 units added on 3 Dec were counted into the
        # October correction, because "set" measured the change against today.
        widget = item(f"RECON WIDGET {tag}", "8481.2000")
        r = requests.post(f"{api}/stock/opening", headers=h, timeout=60, json={
            "companyId": cid, "itemTypeId": widget, "quantity": 100, "valueExcludingTax": 10000,
            "salesTaxRate": 18, "asOfDate": "2026-07-01"})
        check("widget opening set", r.ok, r.text[:200])
        r = requests.post(f"{api}/stock/adjust", headers=h, timeout=120, json={
            "companyId": cid, "itemTypeId": widget, "mode": "delta", "delta": 5, "movementDate": "2026-10-10",
            "notes": "found after the September count"})
        check("five units come in after the month end", r.ok, f"{r.status_code} {r.text[:200]}")
        wreq = {"asOf": "2026-09-30", "sourceFile": "widget.xlsx", "replaceEarlierReconcile": True,
                "useSheetQuantityItemTypeIds": [widget],
                "rows": [row(20, "GD-W1", "8481.2000", f"RECON WIDGET {tag}", 80, 8000)]}
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/apply", headers=h, json=wreq, timeout=300)
        check("the September count of 80 applies", r.ok and r.json().get("applied") is True, f"{r.status_code} {r.text[:300]}")
        on = {x["itemTypeId"]: x for x in requests.get(f"{api}/stock/company/{cid}/onhand", headers=h, timeout=60).json()}
        check("today holds the count plus what came in since (80 + 5)", near(on[widget]["onHand"], 85, 1e-4), str(on[widget]["onHand"]))
        mv = requests.get(f"{api}/stock/company/{cid}/movements", headers=h, timeout=60,
                          params={"itemTypeId": widget, "pageSize": 50}).json().get("items", [])
        check("the correction is 20 out, dated the sheet's month end",
              any(m["sourceType"] == "Adjustment" and m["movementDate"][:10] == "2026-09-30" and near(m["quantity"], 20, 1e-4) for m in mv),
              str([(m["sourceType"], m["movementDate"][:10], m["quantity"]) for m in mv]))

        print("\n-- 10. A row below zero (sold before its GD) is matched as an amount owed --")
        # AY, Oct 2026: the corrected sheet showed belt and cutlery below zero;
        # Reconcile set them aside and a draft match stayed on both items.
        belt = item(f"RECON BELT {tag}", "4010.1200")
        r = requests.post(f"{api}/stock/opening", headers=h, timeout=60, json={
            "companyId": cid, "itemTypeId": belt, "quantity": 10, "valueExcludingTax": 1000,
            "salesTaxRate": 18, "asOfDate": "2026-07-01"})
        check("belt opening set", r.ok, r.text[:200])
        client = requests.post(f"{api}/clients", headers=h, timeout=60, json={
            "name": f"Recon Client {tag}", "address": "1 Test Road, Karachi", "phone": "021-1234567",
            "companyId": cid, "registrationType": "Unregistered"}).json()["id"]
        r = requests.post(f"{api}/invoices/standalone", headers=h, timeout=120, json={
            "date": "2026-09-20T00:00:00Z", "companyId": cid, "clientId": client, "gstRate": 18,
            "items": [{"itemTypeId": belt, "description": "Belt", "quantity": 15, "uom": "Pcs", "unitPrice": 100}]})
        check("an invoice of 1,500 sells beyond the 1,000 held", r.ok, f"{r.status_code} {r.text[:200]}")
        breq = {"asOf": "2026-09-30", "sourceFile": "belt.xlsx", "replaceEarlierReconcile": True,
                "rows": [row(30, "GD-B1", "4010.1200", f"RECON BELT {tag}", -5, -700)]}
        p = requests.post(f"{api}/stock/company/{cid}/reconcile/plan", headers=h, json=breq, timeout=120).json()
        bi = next((i for i in p.get("items", []) if i["itemTypeId"] == belt), None)
        check("the row below zero is planned, not set aside",
              bi is not None and not bi.get("error") and not p.get("notApplied")
              and len(bi.get("lines", [])) == 1 and near(bi["lines"][0]["valueExcludingTax"], -700),
              json.dumps(bi)[:300] if bi else json.dumps(p.get("notApplied"))[:300])
        r = requests.post(f"{api}/stock/company/{cid}/reconcile/apply", headers=h, json=breq, timeout=300)
        check("it applies", r.ok and r.json().get("applied") is True, f"{r.status_code} {r.text[:300]}")
        on = {x["itemTypeId"]: x for x in requests.get(f"{api}/stock/company/{cid}/onhand", headers=h, timeout=60).json()}
        check("the belt owes the sheet's 700", near(on[belt]["valueExcludingTax"], -700), str(on[belt]["valueExcludingTax"]))
        r = requests.post(f"{api}/stock/adjust", headers=h, timeout=120, json={
            "companyId": cid, "itemTypeId": belt, "mode": "delta", "delta": 10, "unitCostExcludingTax": 100,
            "movementDate": "2026-10-05", "notes": "belts arrived"})
        check("ten belts at 100 come in", r.ok, f"{r.status_code} {r.text[:200]}")
        on = {x["itemTypeId"]: x for x in requests.get(f"{api}/stock/company/{cid}/onhand", headers=h, timeout=60).json()}
        check("they pay the 700 off first: 300 left", near(on[belt]["valueExcludingTax"], 300), str(on[belt]["valueExcludingTax"]))

        print("\n-- 5. A company that does not exist --")
        # Cross-company access is pinned in test_tenant_isolation.py suite 21;
        # here the seed admin passes the access guard and the request must still
        # be refused before anything is read or written.
        r = requests.post(f"{api}/stock/company/999999999/reconcile/plan", headers=h, json=req, timeout=60)
        check("a company that does not exist is refused", r.status_code in (400, 403, 404), str(r.status_code))

        print("\n-- 6. The sample sheet reads for reconcile after being imported --")
        sample = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "myapp-frontend", "public",
                              "templates", "opening-stock-template.xlsx")
        body = open(sample, "rb").read()
        r = requests.post(f"{api}/companies", headers=h, timeout=60, json={
            "name": f"_reconcile sample {tag}", "brandName": "RECS", "fullAddress": "1 Test Street",
            "phone": "021-0000000", "ntn": "1234567-8", "startingChallanNumber": 1, "startingInvoiceNumber": 1,
            "startingPurchaseBillNumber": 1, "startingGoodsReceiptNumber": 1,
            "startingSalesQuoteNumber": 1, "startingSalesOrderNumber": 1,
            "fbrEnabled": False, "inventoryTrackingEnabled": True, "enableGl": False})
        sample_co = r.json()["id"] if r.ok else None
        profiles = requests.get(f"{api}/import-profiles", headers=h, timeout=60,
                                params={"kind": "OpeningStock", "companyId": sample_co}).json() or []
        prof = next((x for x in profiles if x.get("isDefault")), profiles[0] if profiles else {})

        def preview(purpose=None):
            params = {"companyId": sample_co, "profileId": prof.get("id")}
            if purpose:
                params["purpose"] = purpose
            return requests.post(f"{api}/spreadsheet-import/opening-stock/preview", headers=h, timeout=120,
                                 params=params, files={"file": ("opening-stock-template.xlsx", body)})

        pv = preview().json()
        check("the sample sheet reads cleanly as opening stock", not pv.get("blockingErrors") and len(pv.get("rows", [])) > 0,
              str(pv.get("blockingErrors"))[:200])
        r = requests.post(f"{api}/spreadsheet-import/opening-stock/commit", headers=h, timeout=300, json={
            "companyId": sample_co, "importProfileId": pv.get("importProfileId"), "profileVersion": pv.get("profileVersion"),
            "fileSha256": pv["fileSha256"], "fileName": "opening-stock-template.xlsx",
            "fileSizeBytes": pv["fileSizeBytes"], "asOfDate": "2026-07-01",
            "postInventoryValue": False, "enableInventoryTracking": True,
            "rows": [{"itemName": x["itemName"], "hsCode": x["hsCode"], "isHsCodePartial": x["isHsCodePartial"],
                      "unit": x["unit"], "quantity": x["quantity"], "value": x["value"], "lotRefs": x["lotRefs"],
                      "itemTypeId": x["itemTypeId"], "lots": x.get("lots")} for x in pv["rows"]]})
        check("the sample imports as opening stock", r.ok, f"http {r.status_code} {r.text[:200]}")
        again = preview().json()
        check("importing the same file again is refused as already imported",
              any("already imported" in e or "already been imported" in e for e in again.get("blockingErrors", [])),
              str(again.get("blockingErrors"))[:200])
        rec = preview("reconcile").json()
        check("reading the same file for reconcile is not refused, and returns its rows",
              not rec.get("blockingErrors") and len(rec.get("rows", [])) == len(pv["rows"]),
              f"{rec.get('blockingErrors')} rows={len(rec.get('rows', []))}")
    finally:
        if not a.keep:
            requests.delete(f"{api}/companies/{cid}", headers=h, timeout=300)
            if "sample_co" in locals() and sample_co:
                requests.delete(f"{api}/companies/{sample_co}", headers=h, timeout=300)
            for iid in item_ids:
                requests.delete(f"{api}/itemtypes/{iid}", headers=h, timeout=60)

    failed = [x for x in results if x[0] == "FAIL"]
    print(f"\n=== {len(results) - len(failed)}/{len(results)} checks passed ===")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
