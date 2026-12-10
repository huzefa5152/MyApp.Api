"""A hand stock adjustment keeps the value it moved when it was saved (2026-12-10).

Operators type a month's invoices in the next month. Before this, an invoice
dated before an adjustment but typed after it changed which GDs the adjustment
drew from, while the value correction saved beside it stayed put, so the stock
fell below "GDs in - invoiced" (Pak Trade 8424.3000, 1,107,164.90).

Here: three GDs worth 35,000. Two days back, 5 units are adjusted in at 800
and then set back to 30 worth 35,000 (a reversal: 5 out of GD A plus a value
correction). Then a bill dated ten days back, for 12,000, is typed. The stock
must be 35,000 - 12,000 = 23,000; re-costing the reversal from GD C would give
18,000.

Usage:
    python scripts/test_adjustment_value_lock.py [--base URL] [--keep]
"""

import argparse
import io
import json
import os
import sys
from datetime import date, datetime, timedelta

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from test_stock_fifo import (MAPPING, bill, call, check, near, onhand, pk_today,  # noqa: E402
                             report, requests, workbook)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="http://localhost:5134")
    ap.add_argument("--username", default="admin")
    ap.add_argument("--password", default="admin123")
    ap.add_argument("--keep", action="store_true")
    args = ap.parse_args()
    api = args.base.rstrip("/") + "/api"

    r = requests.post(f"{api}/auth/login", timeout=60,
                      json={"username": args.username, "password": args.password})
    if not r.ok:
        print(f"FATAL: login failed ({r.status_code})")
        return 2
    h = {"Authorization": f"Bearer {r.json()['token']}"}

    tag = datetime.now().strftime("%m%d%H%M%S")
    r = call("POST", f"{api}/companies", h, json={
        "name": f"_adj_lock {tag}", "brandName": "LOCK",
        "fullAddress": "1 Test Street", "phone": "021-0000000", "ntn": "1234567-8",
        "startingChallanNumber": 1, "startingInvoiceNumber": 1,
        "startingPurchaseBillNumber": 1, "startingGoodsReceiptNumber": 1,
        "startingSalesQuoteNumber": 1, "startingSalesOrderNumber": 1,
        "fbrEnabled": False, "inventoryTrackingEnabled": True, "enableGl": False,
    })
    if not r.ok:
        print(f"FATAL: create company failed ({r.status_code} {r.text[:200]})")
        return 2
    cid = r.json()["id"]
    print(f"\nCompany id={cid}  base={args.base}")
    call("POST", f"{api}/stock/company/{cid}/flow-version", h, json={"version": 2})
    client_id = call("POST", f"{api}/clients", h, json={
        "name": f"Lock Client {tag}", "address": "1 Test Road, Karachi",
        "phone": "021-1234567", "companyId": cid, "registrationType": "Unregistered"}).json()["id"]

    try:
        print("\n-- Opening: three GDs worth 35,000 --")
        name = f"LOCK BALL VALVE {tag}"
        r = requests.post(f"{api}/spreadsheet-import/opening-stock/preview", headers=h,
                          params={"companyId": cid}, data={"mappingJson": json.dumps(MAPPING)},
                          files={"file": ("lock.xlsx", io.BytesIO(workbook(name)),
                                          "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")},
                          timeout=300)
        prev = r.json() if r.ok else {}
        if not check("the sheet previews", r.ok and prev.get("canCommit"), r.text[:300]):
            return report()
        r = call("POST", f"{api}/spreadsheet-import/opening-stock/commit", h, json={
            "companyId": cid, "fileSha256": prev["fileSha256"], "fileName": "lock.xlsx",
            "fileSizeBytes": prev["fileSizeBytes"], "asOfDate": date(2026, 7, 1).isoformat(),
            "postInventoryValue": True, "enableInventoryTracking": True,
            "rows": [{k: x.get(k) for k in ("itemName", "hsCode", "isHsCodePartial", "unit", "quantity",
                                              "value", "salesTaxRate", "lotRefs", "itemTypeId", "lots")}
                     for x in prev["rows"]]})
        if not check("the opening commits", r.ok, r.text[:300]):
            return report()
        item = next(x for x in call("GET", f"{api}/stock/company/{cid}/onhand", h).json()
                    if x["itemTypeName"].upper().startswith("LOCK BALL VALVE"))
        iid = item["itemTypeId"]

        print("\n-- An adjustment in, then its reversal, two days back --")
        adj_day = (pk_today() - timedelta(days=2)).isoformat()
        r = call("POST", f"{api}/stock/adjust", h, json={
            "companyId": cid, "itemTypeId": iid, "mode": "delta", "delta": 5,
            "unitCostExcludingTax": 800, "movementDate": adj_day, "notes": "found 5 in the store"})
        check("5 in at 800 is accepted", r.ok, r.text[:200])
        r = call("POST", f"{api}/stock/adjust", h, json={
            "companyId": cid, "itemTypeId": iid, "mode": "set", "targetQuantity": 30,
            "targetValueExcludingTax": 35000, "movementDate": adj_day, "notes": "reverses the 5 found"})
        check("the reversal back to 30 worth 35,000 is accepted", r.ok, r.text[:200])
        o = onhand(api, h, cid, iid)
        check("the pair nets to nothing: 30 worth 35,000",
              near(o["onHand"], 30, 1e-4) and near(o["valueExcludingTax"], 35000),
              f"{o['onHand']} / {o['valueExcludingTax']}")

        print("\n-- A bill dated ten days back is typed now --")
        r = bill(api, h, cid, client_id, item, 6, 2000, on=pk_today() - timedelta(days=10))
        if not check("the bill for 12,000 is created", r.ok, r.text[:300]):
            return report()
        o = onhand(api, h, cid, iid)
        check("stock = 35,000 - 12,000: the adjustments kept their saved value",
              near(o["valueExcludingTax"], 23000), f"{o['valueExcludingTax']} (18,000 = re-costed)")
        check("quantity: 30 less the 11 units 12,000 buys (A 10 + C 1)", near(o["onHand"], 19, 1e-3),
              str(o["onHand"]))

        print("\n-- An adjustment that has nothing to read still saves --")
        r = call("POST", f"{api}/stock/adjust", h, json={
            "companyId": cid, "itemTypeId": iid, "mode": "set", "targetValueExcludingTax": 23500,
            "movementDate": pk_today().isoformat(), "notes": "value only", "confirmAfterStockSheet": True})
        check("a value-only correction is accepted and lands", r.ok
              and near(onhand(api, h, cid, iid)["valueExcludingTax"], 23500), r.text[:200])
    finally:
        if not args.keep:
            d = call("DELETE", f"{api}/companies/{cid}", h)
            print(f"\nTeardown: delete company returned {d.status_code}")
    return report()


if __name__ == "__main__":
    sys.exit(main())
