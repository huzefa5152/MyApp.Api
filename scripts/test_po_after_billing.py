"""
The customer's PO often arrives after the goods are delivered and billed.

A bill made from delivery challans reads its PO from them, so a PO entered late,
on Edit Bill or on the billed challan, must reach the bill, its challans and every
print, and change nothing else:

  1. Edit Bill: a no-PO challan is billed, the PO is added afterwards
  2. the billed challan: the same from Edit delivery, PO & bill
  3. a PO typed while billing is kept on the bill too; changing it on the challan
     must not leave the old one on the bill
  4. a bill of several challans: Edit Bill sets them all; once they differ the
     bill lists each and refuses one PO for all; leaving the PO out still saves

Local database only. A throwaway company, removed at the end.

Usage:
  python scripts/test_po_after_billing.py --base http://localhost:5135
"""
import argparse
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import test_custom_bill_number as b  # noqa: E402  (its helpers; its suites do not run)

RESULTS = []


def check(name, ok, detail=""):
    RESULTS.append(ok)
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + ("" if ok else f" -- {detail}"))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--base", default="http://localhost:5135")
    base = ap.parse_args().base
    token, company, client, _ = b.setup(base, "admin", "admin123", "POB-")

    def call(method, path, body=None):
        return b.http(method, path, base, token=token, body=body)

    def made(method, path, body):
        st, out = call(method, path, body)
        assert st in (200, 201), (path, st, out)
        return out

    def challan(name, po=""):
        return made("POST", f"/api/deliverychallans/company/{company['id']}", {
            "companyId": company["id"], "clientId": client["id"], "deliveryDate": b.TODAY, "poNumber": po,
            "items": [{"description": f"{name} A", "quantity": 2, "unit": "Pcs"},
                      {"description": f"{name} B", "quantity": 3, "unit": "Pcs"}]})

    def bill(*challans, **extra):
        return made("POST", "/api/invoices", {
            "date": b.TODAY, "companyId": company["id"], "clientId": client["id"], "gstRate": 18,
            "challanIds": [c["id"] for c in challans],
            "items": [{"deliveryItemId": i["id"], "unitPrice": 50} for c in challans for i in c["items"]], **extra})

    def get_bill(x):
        return call("GET", f"/api/invoices/{x['id']}")[1]

    def get_challan(x):
        return call("GET", f"/api/deliverychallans/{x['id']}")[1]

    def edit_bill(x, **extra):
        now = get_bill(x)
        return call("PUT", f"/api/invoices/{x['id']}", {"gstRate": now["gstRate"], "items": [
            {k: i.get(k) for k in ("id", "description", "quantity", "unitPrice", "itemTypeId", "uom", "hsCode", "saleType")}
            for i in now["items"]], **extra})

    def edit_challan(x, change=None, **extra):
        _, s = call("GET", f"/api/deliverychallans/{x['id']}/bill-edit")
        rates = {i["deliveryItemId"]: i["unitPrice"] for i in s["bill"]["items"]}
        items = [dict(i, billUnitPrice=rates[i["id"]]) for i in s["challan"]["items"]]
        if change:
            change(items)
        return call("PUT", f"/api/deliverychallans/{x['id']}/bill-edit", {
            "version": s["challan"]["version"], "billVersion": s["billVersion"], "items": items, **extra})

    def prints(x, *challans):
        """The PO on the bill, sales tax invoice (number only) and each challan print."""
        out = [call("GET", f"/api/invoices/{x['id']}/print/{k}")[1] for k in ("bill", "tax-invoice")]
        out += [call("GET", f"/api/deliverychallans/{c['id']}/print")[1] for c in challans]
        return [p.get("poNumber") if k == 1 else (p.get("poNumber"), str(p.get("poDate") or "")[:10]) for k, p in enumerate(out)]

    def all_show(po, date):
        return [(po, date), po, (po, date)]

    def money(x):
        now = get_bill(x)
        return ([now[k] for k in ("subtotal", "gstAmount", "grandTotal", "invoiceNumber", "date", "fbrReviewRequired")],
                [(i["id"], i["deliveryItemId"], i["description"], i["quantity"], i["unitPrice"], i["lineTotal"]) for i in now["items"]])

    def stock_moves():
        return call("GET", f"/api/stock/company/{company['id']}/movements?pageSize=100")[1]

    try:
        print("=== 1. Added on Edit Bill ===")
        dc = challan("Late")
        inv = bill(dc)
        check("a no-PO challan is billed without a PO", not get_bill(inv)["poNumber"], get_bill(inv)["poNumber"])
        was, moves = money(inv), stock_moves()
        st, out = edit_bill(inv, poNumber=" 4700128550 ", poDate="2026-12-23")
        check("Edit Bill saves the PO", st == 200, f"{st} {out}")
        now, c = get_bill(inv), get_challan(dc)
        check("the bill shows it", (now["poNumber"], str(now["poDate"])[:10]) == ("4700128550", "2026-12-23"), (now["poNumber"], now["poDate"]))
        check("the challan has it and stays billed", (c["poNumber"], str(c["poDate"])[:10], c["status"]) == ("4700128550", "2026-12-23", "Invoiced"), c)
        p = prints(inv, dc)
        check("bill, sales tax invoice and challan print it", p == all_show("4700128550", "2026-12-23"), p)
        check("amounts, lines and stock are untouched", money(inv) == was and stock_moves() == moves, (was, money(inv)))
        st, _ = edit_bill(inv)
        check("an edit that leaves the PO out keeps it", st == 200 and get_challan(dc)["poNumber"] == "4700128550", st)
        st, _ = edit_bill(inv, poNumber="", poDate="2026-12-23")
        c = get_challan(dc)
        check("blank clears number and date on both", st == 200 and not get_bill(inv)["poNumber"] and not c["poNumber"] and not c["poDate"], c)

        print("=== 2. Added on the billed challan ===")
        dc = challan("Challan side")
        inv = bill(dc)
        was = money(inv)
        st, out = edit_challan(dc, poNumber="PO-LATE", poDate="2026-12-24")
        p = prints(inv, dc)
        check("the PO alone can be saved and reaches every print", st == 200 and p == all_show("PO-LATE", "2026-12-24"), f"{st} {out} {p}")
        check("amounts and lines are untouched", money(inv) == was, (was, money(inv)))
        st, _ = edit_challan(dc)
        check("a delivery edit that leaves the PO out keeps it", st == 200 and get_challan(dc)["poNumber"] == "PO-LATE", st)

        print("=== 3. A PO typed while billing ===")
        dc = challan("Urgent", "URGENTS")
        inv = bill(dc, poNumber="URGENTS", poDate=b.TODAY)
        st, out = edit_challan(dc, lambda items: items[0].update(quantity=4), poNumber="PO-REAL", poDate="2026-12-25")
        p = prints(inv, dc)
        check("the new PO replaces it on the bill too, with an item change in the same save",
              st == 200 and p == all_show("PO-REAL", "2026-12-25") and get_bill(inv)["subtotal"] == 350, f"{st} {out} {p}")
        st, out = edit_bill(inv, poNumber="PO-REAL-2")
        p = prints(inv, dc)
        check("and from Edit Bill, where no date clears the date", st == 200 and p == all_show("PO-REAL-2", ""), f"{st} {out} {p}")

        print("=== 4. Several challans on one bill ===")
        one, two = challan("One"), challan("Two")
        inv = bill(one, two)
        check("challans that all lack a PO do not count as different", get_bill(inv)["poVariesByChallan"] is False, get_bill(inv))
        st, out = edit_bill(inv, poNumber="PO-BOTH", poDate="2026-12-23")
        check("Edit Bill sets every challan", st == 200 and [get_challan(x)["poNumber"] for x in (one, two)] == ["PO-BOTH"] * 2, f"{st} {out}")
        st, _ = edit_challan(two, poNumber="PO-TWO")
        now = get_bill(inv)
        check("one challan can then differ, and the bill lists both", st == 200 and now["poVariesByChallan"] is True
              and sorted(now["poNumber"].split("; ")) == ["PO-BOTH", "PO-TWO"] and get_challan(one)["poNumber"] == "PO-BOTH", now["poNumber"])
        st, out = edit_bill(inv, poNumber="PO-ONE-FOR-ALL")
        check("one PO for all is then refused and nothing changes", st == 400 and "challan" in b.err_text(out).lower()
              and [get_challan(x)["poNumber"] for x in (one, two)] == ["PO-BOTH", "PO-TWO"], f"{st} {out}")
        st, out = edit_bill(inv)
        check("the bill still saves when the PO is left out", st == 200, f"{st} {out}")
    finally:
        call("DELETE", f"/api/companies/{company['id']}")
    print(f"{sum(RESULTS)}/{len(RESULTS)} PO after billing checks passed")
    return 0 if all(RESULTS) else 1


if __name__ == "__main__":
    sys.exit(main())
