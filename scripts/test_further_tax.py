"""
Further tax is what the operator enters on the bill, 0 included, everywhere.

Until 2026-12 this line had no further tax on the bill at all, and the FBR filing
added 4% by itself for every unregistered buyer. The bill, its print and its ledger
said nothing and FBR was told 4%. Now the bill carries the rate, the grand total
includes it, the ledger owes it to its own account, and FBR is sent exactly that.

Runs against a LOCAL backend on throwaway companies. The preview builds the payload
without sending it, and every bill that is validated is refused by the pre-flight,
so nothing ever reaches PRAL. --db (local) adds filed bills, credit notes and the
ledger lines.

  python scripts/test_further_tax.py --base http://localhost:5134 [--db MyApp_Customize_Local] [--keep]
"""
import argparse, json, secrets, subprocess, sys, urllib.error, urllib.request
from datetime import datetime, timedelta

results = []
STANDARD = "Goods at Standard Rate (default)"


def http(base, method, path, token=None, body=None):
    req = urllib.request.Request(base.rstrip("/") + path, method=method,
        data=json.dumps(body).encode() if body is not None else None,
        headers={"Content-Type": "application/json", **({"Authorization": f"Bearer {token}"} if token else {})})
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            raw = r.read().decode()
            return r.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        try:
            return e.code, json.loads(raw)
        except Exception:
            return e.code, raw


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + ("" if ok else f" -- {str(detail)[:400]}"))


def near(a, b):
    return a is not None and abs(float(a) - b) < 0.005


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--base", default="http://localhost:5134")
    ap.add_argument("--user", default="admin")
    ap.add_argument("--password", default="admin123")
    ap.add_argument("--db", help="LOCAL database name, for filed bills and ledger lines")
    ap.add_argument("--server", default=r".\MSSQLSERVER02")
    ap.add_argument("--keep", action="store_true", help="leave the throwaway companies for a look at the screens")
    a = ap.parse_args()
    b = a.base
    s, login = http(b, "POST", "/api/auth/login", body={"username": a.user, "password": a.password})
    if s != 200:
        sys.exit(f"login failed: {s} {login}")
    t = login["token"]
    tag = datetime.now().strftime("%Y%m%d%H%M%S")
    today = datetime.now().strftime("%Y-%m-%dT00:00:00Z")

    def call(method, path, body=None):
        return http(b, method, path, t, body)

    def must(method, path, body=None):
        s, d = call(method, path, body)
        assert s in (200, 201, 204), f"{method} {path}: {s} {d}"
        return d

    def sql(q):
        out = subprocess.run(["sqlcmd", "-S", a.server, "-d", a.db, "-E", "-C", "-I", "-b", "-h", "-1", "-W", "-s", "|", "-Q",
                              "SET NOCOUNT ON; " + q], capture_output=True, text=True)
        assert out.returncode == 0, out.stdout + out.stderr
        return [[c.strip() for c in l.split("|")] for l in out.stdout.splitlines() if l.strip()]

    def company(name, fbr):
        return must("POST", "/api/companies", {
            "name": f"_test_{name} {tag}", "fullAddress": "Test HQ", "ntn": "9999999", "strn": "9999999999999", "fbrEnabled": fbr,
            "fbrEnvironment": "sandbox", "fbrProvinceCode": 8, "fbrBusinessActivity": "Wholesaler",
            "fbrSector": "Wholesale / Retails", "fbrToken": "test-token-not-used-for-real-pral-calls" if fbr else None,
            "startingInvoiceNumber": 1, "startingChallanNumber": 1, "inventoryTrackingEnabled": False})["id"]

    cid = company("further_tax", True)
    items, companies = [], [cid]
    try:
        must("POST", f"/api/accounting/gl/company/{cid}/enable")

        def client(name, reg, ntn=None, company_id=cid):
            return must("POST", "/api/clients", {"name": f"{name} {tag}", "address": "1 Test Road, Karachi",
                "companyId": company_id, "ntn": ntn, "fbrProvinceCode": 8, "registrationType": reg})

        unreg = client("Unregistered Buyer", "Unregistered")
        reg = client("Registered Buyer", "Registered", "1234567")
        def item_type(name):
            it = must("POST", f"/api/itemtypes?companyId={cid}", {"name": f"{name} {tag}", "hsCode": "8481.8090",
                "uom": "Numbers, pieces, units", "fbrUOMId": 69, "saleType": STANDARD, "isFavorite": True})
            items.append(it["id"])
            return it

        item = item_type("Further Tax Valve")
        # 10 x 1000 = 10,000 net: GST 1,800, 4% is 400, 3% is 300.
        line = {"itemTypeId": item["id"], "description": "Valve", "quantity": 10, "unitPrice": 1000,
                "uom": "Numbers, pieces, units", "hsCode": "8481.8090", "fbrUOMId": 69, "saleType": STANDARD}

        def body_of(buyer, rate, scenario="SN002", **more):
            body = {"date": today, "companyId": cid, "clientId": buyer["id"], "gstRate": 18, "scenarioId": scenario,
                    "documentType": 4, "paymentMode": "Credit", "items": [line], **more}
            if rate != "absent":
                body["furtherTaxRate"] = rate
            return body

        def bill(buyer, rate, scenario="SN002", **more):
            return must("POST", "/api/invoices/standalone", body_of(buyer, rate, scenario, **more))

        def get(i):
            return must("GET", f"/api/invoices/{i}")

        def preview(i):
            pv = (must("GET", f"/api/fbr/{i}/preview-payload") or {}).get("preview") or {}
            return pv, json.loads(pv.get("json") or "{}").get("items", [])

        def expect(name, i, further):
            d, (_, rows) = get(i), preview(i)
            sent = sum(float(r["furtherTax"]) for r in rows)
            check(name, bool(rows) and near(sent, further), f"FBR would get {sent}, expected {further}")
            check(f"  the bill charges {further} and its total includes it",
                  near(d["furtherTaxAmount"], further) and near(d["grandTotal"], 11800 + further),
                  f"{d.get('furtherTaxAmount')} {d.get('grandTotal')}")
            check("  sales tax is untouched", near(sum(float(r["salesTaxApplicable"]) for r in rows), 1800) and near(d["gstAmount"], 1800))

        print("\n[1. On create]")
        expect("rate 0 files 0, not a forced 4%", bill(unreg, 0)["id"], 0)
        expect("no rate sent files 0", bill(unreg, "absent")["id"], 0)
        expect("rate null files 0", bill(unreg, None)["id"], 0)
        b4 = bill(unreg, 4)
        expect("rate 4 files 4% (400)", b4["id"], 400)
        expect("rate 3 files 3% (300)", bill(unreg, 3)["id"], 300)
        expect("a registered buyer with no rate files 0", bill(reg, "absent", "SN001")["id"], 0)
        expect("a registered buyer with a rate files it", bill(reg, 4, "SN001")["id"], 400)
        for bad in (-1, 101):
            s, r = call("POST", "/api/invoices/standalone", body_of(unreg, bad))
            check(f"rate {bad} is refused", s == 400, f"{s} {r}")

        print("\n[2. On edit]")
        d = get(b4["id"])
        edit = {"gstRate": 18, "paymentTerms": d.get("paymentTerms"), "items": [{
            k: l.get(k) for k in ("id", "description", "quantity", "unitPrice", "uom", "itemTypeId", "hsCode", "fbrUOMId", "saleType")}
            for l in d["items"]]}
        must("PUT", f"/api/invoices/{b4['id']}", {**edit, "furtherTaxRate": 0})
        expect("4 -> 0 files 0", b4["id"], 0)
        must("PUT", f"/api/invoices/{b4['id']}", {**edit, "furtherTaxRate": 4})
        expect("0 -> 4 files 4%", b4["id"], 400)
        must("PUT", f"/api/invoices/{b4['id']}", edit)
        expect("an edit that does not mention it keeps it", b4["id"], 400)

        print("\n[3. Rounding, withholding, freight]")
        d = bill(unreg, 4, items=[{**line, "itemTypeId": item_type(f"Further Tax Part {n}")["id"], "quantity": 1, "unitPrice": 33.33} for n in (1, 2, 3)])
        _, rows = preview(d["id"])
        check("three lines of 33.33: the filing adds up to the bill's 4.00",
              near(d["furtherTaxAmount"], 4) and len(rows) == 3 and round(sum(float(r["furtherTax"]) for r in rows), 2) == 4.00,
              [r["furtherTax"] for r in rows])
        d = bill(unreg, 4, withholdingTaxRate=5, freightCharges=100)
        check("withholding is worked out on the total with further tax (5% of 12,200)", near(d["withholdingTaxAmount"], 610), d["withholdingTaxAmount"])
        check("freight stays outside: due = 12,200 + 100 - 610", near(d["balanceDue"], 11690), d["balanceDue"])

        print("\n[4. A bill made from a challan]")
        ch = must("POST", f"/api/deliverychallans/company/{cid}", {"companyId": cid, "clientId": unreg["id"], "deliveryDate": today,
            "poNumber": "PO-1", "items": [{"description": "Valve", "quantity": 10, "unit": "Pcs", "itemTypeId": item["id"]}]})
        d = must("POST", "/api/invoices", {"date": today, "companyId": cid, "clientId": unreg["id"], "gstRate": 18, "furtherTaxRate": 4,
            "documentType": 4, "paymentMode": "Credit", "paymentTerms": "[SN002]", "challanIds": [ch["id"]],
            "items": [{"deliveryItemId": ch["items"][0]["id"], "unitPrice": 1000, "itemTypeId": item["id"], "description": "Valve"}]})
        expect("it carries the rate too", d["id"], 400)

        print("\n[5. Print and copy]")
        for path in ("print/bill", "print/tax-invoice"):
            p = must("GET", f"/api/invoices/{b4['id']}/{path}")
            check(f"{path}: rate, amount and total", near(p["furtherTaxRate"], 4) and near(p["furtherTaxAmount"], 400) and near(p["grandTotal"], 12200),
                  {k: p.get(k) for k in ("furtherTaxRate", "furtherTaxAmount", "grandTotal")})

        print("\n[6. The preview is what Submit would send, and saves nothing]")
        no_ntn = client("No NTN Buyer", "Registered")  # refused by the pre-flight, so nothing is ever sent
        d = bill(no_ntn, 0, "SN001", items=[{**line, "saleType": "Goods at Reduced Rate"}])
        before = get(d["id"])["items"][0]["saleType"]
        pv, rows = preview(d["id"])
        check("the line says reduced rate, the preview shows the catalog's sale type",
              before == "Goods at Reduced Rate" and rows[0]["saleType"] == STANDARD, f"{before} / {rows[0]['saleType']}")
        check("looking changes nothing on the bill", get(d["id"])["items"][0]["saleType"] == before)
        check("it names the submit address and carries no note", "postinvoicedata" in (pv.get("url") or "") and not pv.get("note"), pv.get("url"))
        s, v = call("POST", f"/api/fbr/{d['id']}/validate")
        check("the pre-flight refused it, so nothing went to FBR", not v.get("success") and "Pre-validation" in (v.get("errorMessage") or ""), v)
        check("Validate put on the line what the preview had shown", get(d["id"])["items"][0]["saleType"] == rows[0]["saleType"])

        print("\n[7. A company that does not file with FBR]")
        off = company("further_off", False)
        companies.append(off)
        plain = client("Plain Buyer", "Unregistered", company_id=off)
        d = must("POST", "/api/invoices/standalone", {"date": today, "companyId": off, "clientId": plain["id"], "gstRate": 18,
            "documentType": 4, "items": [line]})
        check("nothing is added by itself", near(d["grandTotal"], 11800) and near(d["furtherTaxAmount"], 0), d["grandTotal"])

        if not a.db:
            print("  (skipped filed bills, credit notes and the ledger: pass --db)")
        else:
            print("\n[8. The ledger owes it, and does not call it sales]")
            def ledger(doc):
                rows = sql(f"SELECT a.ControlType, SUM(l.Debit), SUM(l.Credit) FROM JournalLines l JOIN JournalEntries e ON e.Id=l.JournalEntryId "
                           f"JOIN Accounts a ON a.Id=l.AccountId WHERE e.CompanyId={int(cid)} AND e.SourceDocId={int(doc)} GROUP BY a.ControlType")
                return {int(c): (float(d), float(cr)) for c, d, cr in rows}
            g = ledger(b4["id"])
            check("customer 12,200 = sales 10,000 + sales tax 1,800 + further tax 400",
                  g.get(1) == (12200, 0) and g.get(7) == (0, 1800) and g.get(19) == (0, 400) and g.get(0) == (0, 10000), g)
            s, rp = call("GET", f"/api/accounting/reports/company/{cid}/tax-summary?period=allPeriods")
            check("the tax summary shows it apart from sales tax", s == 200 and "furtherTax" in (rp.get("totals") or {}), f"{s} {str(rp)[:300]}")

            def file(doc, when):
                n = sql(f"UPDATE Invoices SET FbrStatus='Submitted', FbrIRN='TEST{doc}', FbrSubmittedAt='{when}' WHERE Id={int(doc)} AND CompanyId={int(cid)}; SELECT @@ROWCOUNT")
                assert n == [["1"]], n
            future = (datetime.utcnow() + timedelta(days=30)).strftime("%Y-%m-%dT%H:%M:%S")

            print("\n[9. Bills already filed]")
            old = bill(unreg, 0)
            file(old["id"], "2026-10-01T10:00:00")
            pv, rows = preview(old["id"])
            check("filed under the old rule: the preview shows the 4% FBR was really sent", near(sum(r["furtherTax"] for r in rows), 400), rows)
            check("  and the note gives both figures", "400.00" in (pv.get("note") or "") and "0.00" in pv["note"], pv.get("note"))
            check("  the bill's own total does not change", near(get(old["id"])["grandTotal"], 11800))
            newer = bill(unreg, 0)
            file(newer["id"], future)
            pv, rows = preview(newer["id"])
            check("filed after it: the preview shows the bill's 0", near(sum(r["furtherTax"] for r in rows), 0), rows)
            check("  and the note only says it is filed", "already filed" in (pv.get("note") or "") and "4%" not in pv["note"], pv.get("note"))

            print("\n[10. Credit notes take their share back]")
            src = bill(unreg, 4)
            file(src["id"], future)
            n = must("POST", "/api/invoices/notes", {"originalInvoiceId": src["id"], "documentType": 10, "reason": "Return of goods",
                "lines": [{"invoiceItemId": src["items"][0]["id"], "quantity": 5}]})
            check("half returned: 5,000 + 900 + 200", near(n["furtherTaxAmount"], 200) and near(n["grandTotal"], 6100), f"{n['furtherTaxAmount']} {n['grandTotal']}")
            check("  the ledger takes the 200 back", ledger(n["id"]).get(19) == (200, 0), ledger(n["id"]))
            whole = bill(unreg, 4)
            file(whole["id"], future)
            n = must("POST", "/api/invoices/notes", {"originalInvoiceId": whole["id"], "documentType": 10, "reason": "Return of goods"})
            check("a full note mirrors the bill", near(n["furtherTaxAmount"], 400) and near(n["grandTotal"], 12200), f"{n['furtherTaxAmount']} {n['grandTotal']}")
            unbalanced = sql(f"SELECT COUNT(*) FROM (SELECT l.JournalEntryId FROM JournalLines l JOIN JournalEntries e ON e.Id=l.JournalEntryId "
                             f"WHERE e.CompanyId={int(cid)} GROUP BY l.JournalEntryId HAVING ABS(SUM(l.Debit)-SUM(l.Credit))>0.005) x")
            check("every ledger entry balances", unbalanced == [["0"]], unbalanced)

            print("\n[11. An AI agent's bill plan follows the same rule]")
            password = "Further-" + secrets.token_hex(6)
            user = must("POST", "/api/users", {"username": f"further_{tag}", "password": password, "fullName": "Further tax test", "role": "User"})
            try:
                role = next(r["id"] for r in must("GET", "/api/roles") if r.get("isSystemRole") and r["name"] in ("Complete Edition", "Sales Edition"))
                must("PUT", f"/api/users/{user['id']}/roles", {"roleIds": [role]})
                must("PUT", f"/api/usercompanies/user/{user['id']}", {"companyIds": [cid, off]})
                cat = must("GET", f"/api/mcp/catalog/{user['id']}")
                grant = {"accessGranted": True, "accessEnabled": True, "writesGranted": True, "writesEnabled": True}
                must("PUT", f"/api/mcp/catalog/{user['id']}", {**grant, "revision": cat["revision"], "grantedTools": [], "selectedTools": []})
                cat = must("GET", f"/api/mcp/catalog/{user['id']}")
                tools = [x["name"] for x in cat["tools"] if x["configurable"] and x["eligible"]]
                must("PUT", f"/api/mcp/catalog/{user['id']}", {**grant, "revision": cat["revision"], "grantedTools": tools, "selectedTools": tools})
                s, own = http(b, "POST", "/api/auth/login", body={"username": f"further_{tag}", "password": password})
                assert s == 200, f"agent login: {s} {own}"
                s, st = http(b, "GET", "/api/mcp/me/status", own["token"])
                s, minted = http(b, "POST", "/api/mcp/me/tokens", own["token"], {"name": f"further-{tag}", "companyIds": [cid, off],
                    "scopes": st["scopesAvailable"], "expiresInDays": 1, "allowWrites": True})
                assert s == 200, f"mint: {s} {minted}"

                def agent(tool, args):
                    s, r = http(b, "POST", "/mcp", minted["secret"], {"jsonrpc": "2.0", "id": 1, "method": "tools/call",
                        "params": {"name": tool, "arguments": args}})
                    text = r["result"]["content"][0]["text"] if s == 200 and "result" in r else str(r)
                    try:
                        return json.loads(text)
                    except ValueError:
                        return {"error": text}

                def figures(plan):
                    p = plan.get("details") or {}
                    return p.get("furtherTaxRate"), p.get("furtherTaxAmount"), p.get("grandTotal")

                want = {"items": [{"description": "Valve", "quantity": "10", "unitPrice": "1000", "itemTypeId": item["id"]}]}
                for label, comp, buyer, extra, expected in (
                        ("unregistered, rate not given: 4%", cid, unreg, {}, (4, 400, 12200)),
                        ("unregistered, 0 given: 0 stands", cid, unreg, {"furtherTaxRate": "0"}, (0, 0, 11800)),
                        ("registered: none", cid, reg, {}, (0, 0, 11800)),
                        ("a company that does not file: none", off, plain, {}, (0, 0, 11800))):
                    plan = agent("prepare_bill", {"companyId": comp, "clientId": buyer["id"], **want, **extra})
                    got = figures(plan)
                    check(label, all(g is not None and near(g, e) for g, e in zip(got, expected)), f"{got} {str(plan)[:300]}")
                    if extra:
                        done = agent("commit_action", {"planId": plan.get("planId")})
                        saved = sql(f"SELECT TOP 1 FurtherTaxAmount, GrandTotal FROM Invoices WHERE CompanyId={int(cid)} ORDER BY Id DESC")
                        check("  and the bill saved from it charges 0", "error" not in done and near(saved[0][0], 0) and near(saved[0][1], 11800), f"{str(done)[:300]} {saved}")
            finally:
                http(b, "DELETE", f"/api/users/{user['id']}", t)
    finally:
        if a.keep:
            print(f"kept companies {companies}")
        else:
            for c in companies:
                s, r = http(b, "DELETE", f"/api/companies/{c}", t)
                if s not in (200, 204):
                    print(f"  (could not delete company {c}: {s} {str(r)[:200]})")
            for i in items:
                http(b, "DELETE", f"/api/itemtypes/{i}", t)
    print(f"\n=== {sum(results)}/{len(results)} further tax checks passed ===")
    sys.exit(0 if all(results) else 1)


if __name__ == "__main__":
    main()
