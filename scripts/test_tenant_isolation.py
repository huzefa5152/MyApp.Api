"""
End-to-end tenant-isolation test.

Creates 3 fresh test companies + 3 non-admin users + assignments, then
hits every tenant-scoped endpoint as each user and verifies the access
guard responds correctly.

Test matrix:
  Test Alpha Co.   IsTenantIsolated=True   alice + carol have access
  Test Beta Co.    IsTenantIsolated=True   bob + carol have access
  Test Gamma Co.   IsTenantIsolated=False  every authenticated user

Expectations per user:
  alice  : sees Alpha, Gamma + every other open company
           is BLOCKED (403) on Beta routes
  bob    : sees Beta, Gamma + every other open company
           is BLOCKED (403) on Alpha routes
  carol  : sees Alpha, Beta, Gamma + every other open company
           is NOT blocked
  admin  : sees everything; tenant guard always bypassed (seed admin id)

Usage:
  python scripts/test_tenant_isolation.py

Exit code 0 = all assertions pass, 1 = at least one failure.
Cleans up the test rows it created on success; leaves them on failure
so you can inspect.
"""
from __future__ import annotations
import io, json, os, sys, uuid, urllib.request, urllib.error, urllib.parse
from typing import Any

# Overridable so the suite can be pointed at a second instance without
# editing it (MYAPP_ADMIN_USER / _PW below already work this way).
BASE = os.environ.get("MYAPP_BASE", "http://localhost:5134").rstrip("/")

PASS = "PASS"
FAIL = "FAIL"


# ── HTTP helper ──────────────────────────────────────────────
def request(method: str, path: str, token: str | None = None, body: Any = None) -> tuple[int, Any]:
    url = BASE + path
    data = None
    headers = {"Content-Type": "application/json"}
    if body is not None:
        data = json.dumps(body).encode("utf-8")
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=20) as r:
            raw = r.read().decode("utf-8")
            return r.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8") if e.fp else ""
        try:
            payload = json.loads(raw) if raw else None
        except Exception:
            payload = raw
        return e.code, payload


def request_bytes(method: str, path: str, token: str | None = None) -> tuple[int, bytes]:
    """Like request() but returns raw bytes — for binary downloads and the
    static-file 404 probe (which must not be JSON-decoded)."""
    headers = {}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(BASE + path, method=method, headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, (e.read() if e.fp else b"")


def upload_file(path: str, token: str | None, filename: str, content: bytes,
                content_type: str, fields: dict | None = None) -> tuple[int, Any]:
    """multipart/form-data POST of a single 'file' field plus optional form
    fields (folderId / entityType / entityId)."""
    boundary = "----pyform" + uuid.uuid4().hex
    chunks: list[bytes] = []
    for k, v in (fields or {}).items():
        chunks.append(f"--{boundary}\r\nContent-Disposition: form-data; name=\"{k}\"\r\n\r\n{v}\r\n".encode())
    chunks.append(
        (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{filename}\"\r\n"
         f"Content-Type: {content_type}\r\n\r\n").encode() + content + b"\r\n")
    chunks.append(f"--{boundary}--\r\n".encode())
    body = b"".join(chunks)
    headers = {"Content-Type": f"multipart/form-data; boundary={boundary}"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(BASE + path, data=body, method="POST", headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=30) as r:
            raw = r.read().decode("utf-8")
            return r.status, json.loads(raw) if raw else None
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8") if e.fp else ""
        try:
            payload = json.loads(raw) if raw else None
        except Exception:
            payload = raw
        return e.code, payload


def login(username: str, password: str) -> str:
    status, data = request("POST", "/api/auth/login", body={"username": username, "password": password})
    assert status == 200, f"login {username} failed: {status} {data}"
    return data["token"]


# ── Test scaffolding ─────────────────────────────────────────
results: list[tuple[str, str, str]] = []  # (suite, name, PASS/FAIL_with_reason)


def check(suite: str, name: str, ok: bool, reason: str = "") -> None:
    results.append((suite, name, PASS if ok else f"FAIL — {reason}"))


def status_check(suite: str, label: str, status: int, expected: int) -> None:
    check(suite, label, status == expected, f"expected {expected}, got {status}")


# ── Setup ────────────────────────────────────────────────────
print(f"\n=== Logging in as admin ===")
admin = login(os.environ.get("MYAPP_ADMIN_USER", "admin"), os.environ.get("MYAPP_ADMIN_PW", "admin123"))

print(f"\n=== Cleaning up any leftover test rows from a prior run ===")
status, all_companies_pre = request("GET", "/api/companies", token=admin)
for c in (all_companies_pre or []):
    if c["name"] in ("Test Alpha Co.", "Test Beta Co.", "Test Gamma Co."):
        s, _ = request("DELETE", f"/api/companies/{c['id']}", token=admin)
        print(f"  removed leftover company id={c['id']} ({s})")
status, all_users_pre = request("GET", "/api/users", token=admin)
for u in (all_users_pre or []):
    if u["username"] in ("alice", "bob", "carol"):
        s, _ = request("DELETE", f"/api/users/{u['id']}", token=admin)
        print(f"  removed leftover user id={u['id']} ({s})")

print(f"\n=== Creating 3 test companies ===")
test_companies = []
for name in ["Test Alpha Co.", "Test Beta Co.", "Test Gamma Co."]:
    payload = {
        "name": name,
        "fullAddress": f"{name} HQ",
        "phone": "+92-21-00000000",
        "ntn": "1234567",
        "cnic": "1234567890123",
        "strn": "1234567890123",
        "startingChallanNumber": 1,
        "startingInvoiceNumber": 1,
        "startingPurchaseBillNumber": 1,
        "startingGoodsReceiptNumber": 1,
        "fbrEnvironment": "sandbox",
        "fbrProvinceCode": 8,
        # Pin the legacy company config so this tenant-isolation suite is
        # unaffected by the new-company create defaults (FBR-off, inventory-on
        # V2, GL-on): it seeds unclassified sales-order/bill lines to probe
        # access control, which a V2 company would reject on classification.
        "fbrEnabled": True,
        "inventoryTrackingEnabled": False,
        "inventoryFlowVersion": 1,
        "enableGl": False,
    }
    status, data = request("POST", "/api/companies", token=admin, body=payload)
    assert status == 201 or status == 200, f"create company {name}: {status} {data}"
    test_companies.append(data)
    print(f"  + {data['id']:4d}  {data['name']}")
alpha, beta, gamma = test_companies

print(f"\n=== Marking Alpha + Beta as IsTenantIsolated=true ===")
for c in (alpha, beta):
    update_dto = {
        "name": c["name"],
        "fullAddress": c.get("fullAddress"),
        "phone": c.get("phone"),
        "ntn": c.get("ntn"),
        "cnic": c.get("cnic"),
        "strn": c.get("strn"),
        "startingChallanNumber": c["startingChallanNumber"],
        "startingInvoiceNumber": c["startingInvoiceNumber"],
        "startingPurchaseBillNumber": c["startingPurchaseBillNumber"],
        "startingGoodsReceiptNumber": c["startingGoodsReceiptNumber"],
        "fbrEnvironment": c.get("fbrEnvironment"),
        "fbrProvinceCode": c.get("fbrProvinceCode"),
        "inventoryTrackingEnabled": False,
        "isTenantIsolated": True,
    }
    status, data = request("PUT", f"/api/companies/{c['id']}", token=admin, body=update_dto)
    assert status == 200, f"isolate company {c['name']}: {status} {data}"
    print(f"  isolated  id={c['id']}  {c['name']}")

print(f"\n=== Creating 3 test users + Administrator role ===")
# Look up Administrator role id
status, roles = request("GET", "/api/roles", token=admin)
assert status == 200, f"list roles: {status}"
admin_role_id = next(r["id"] for r in roles if r["name"] == "Administrator")
print(f"  Administrator role id: {admin_role_id}")

test_users = []
for username, fullname in [("alice", "Alice Tester"), ("bob", "Bob Tester"), ("carol", "Carol Tester")]:
    # Idempotent: delete first if exists
    status, ulist = request("GET", "/api/users", token=admin)
    existing = next((u for u in (ulist or []) if u["username"] == username), None)
    if existing:
        request("DELETE", f"/api/users/{existing['id']}", token=admin)

    status, u = request("POST", "/api/users", token=admin, body={
        "username": username,
        # Password policy requires 8+ chars (tightened after this test was
        # first written). Keep this in sync with the live rule.
        "password": "test1234",
        "fullName": fullname,
        "role": "Administrator",
    })
    assert status in (200, 201), f"create user {username}: {status} {u}"
    # Assign Administrator RBAC role so RBAC isn't what blocks them — only tenant
    status, _ = request("PUT", f"/api/users/{u['id']}/roles", token=admin, body={"roleIds": [admin_role_id]})
    assert status == 200, f"assign role to {username}: {status}"
    test_users.append(u)
    print(f"  + {u['id']:4d}  {username}")
alice, bob, carol = test_users

print(f"\n=== Setting tenant-access assignments ===")
mappings = {
    alice["id"]: ([alpha["id"]],            "Alpha only"),
    bob["id"]:   ([beta["id"]],             "Beta only"),
    carol["id"]: ([alpha["id"], beta["id"]], "Alpha + Beta"),
}
for uid, (cids, label) in mappings.items():
    status, data = request("PUT", f"/api/usercompanies/user/{uid}", token=admin, body={"companyIds": cids})
    assert status == 200, f"assign user {uid}: {status} {data}"
    print(f"  user={uid:4d}  {label:18s}  added={data['added']}, removed={data['removed']}, total={data['total']}")


# ── Verification ─────────────────────────────────────────────
print("\n=== Logging in as test users + verifying tenant filter ===")
tokens = {
    "alice": login("alice", "test1234"),
    "bob":   login("bob",   "test1234"),
    "carol": login("carol", "test1234"),
    "admin": admin,
}

# What each user must see in /api/companies
isolated_ids = {alpha["id"], beta["id"]}
# Semantics: explicit UserCompanies grants OVERRIDE open companies. So a
# non-admin user with any rows in UserCompanies sees ONLY those rows, not
# also the IsTenantIsolated=false fleet. (Operators rejected the earlier
# union semantics — "if I assigned them to A only, they shouldn't see
# open B by accident.")
expected_visible = {
    "alice": {alpha["id"]},                          # alice -> Alpha only
    "bob":   {beta["id"]},                           # bob   -> Beta only
    "carol": {alpha["id"], beta["id"]},              # carol -> Alpha + Beta
}
# Admin always sees everything (seed-admin bypass)
status, all_companies = request("GET", "/api/companies", token=admin)
all_company_ids = {c["id"] for c in all_companies}
expected_visible["admin"] = all_company_ids
# Every other open company in the DB now becomes a forbidden ID for
# non-admins — they have explicit grants so opens stop falling through.
open_ids = {c["id"] for c in all_companies if not c["isTenantIsolated"]}

# Suite 1: GET /api/companies returns the right set
print("\n  Suite 1 — GET /api/companies filtering")
for username, tok in tokens.items():
    status, data = request("GET", "/api/companies", token=tok)
    visible = {c["id"] for c in data}
    suite = "GET /api/companies"
    check(suite, f"[{username}] status 200", status == 200, f"got {status}")
    check(suite, f"[{username}] visible == expected", visible == expected_visible[username],
          f"expected {sorted(expected_visible[username])}, got {sorted(visible)}")

# Suite 2: tenant-scoped endpoints — 403 on isolated companies the user can't reach
print("\n  Suite 2 — 403 on forbidden isolated companies")
forbidden_for = {
    # Each non-admin sees ONLY their assigned companies; every other
    # company (whether isolated or not) must 403. Specifically, alice
    # is blocked on Beta + every open company; bob on Alpha + every
    # open company; carol only on the open companies (she has both
    # isolated ones).
    "alice": ({beta["id"]} | open_ids) - {alpha["id"]},
    "bob":   ({alpha["id"]} | open_ids) - {beta["id"]},
    "carol": open_ids,
    "admin": set(),       # seed admin bypasses
}
endpoints_to_test = [
    ("GET",  "/api/companies/{cid}"),
    ("GET",  "/api/companies/{cid}".replace("{cid}", "{cid}")),  # same — kept for clarity
    ("GET",  "/api/clients/company/{cid}"),
    ("GET",  "/api/clients/count?companyId={cid}"),
    ("GET",  "/api/clients/common?companyId={cid}"),
    ("GET",  "/api/suppliers/company/{cid}"),
    ("GET",  "/api/suppliers/company/{cid}/summary"),
    ("GET",  "/api/suppliers/count?companyId={cid}"),
    ("GET",  "/api/suppliers/common?companyId={cid}"),
    ("GET",  "/api/invoices/company/{cid}"),
    ("GET",  "/api/invoices/company/{cid}/paged"),
    # Bulk invoice download resolves a whole month of documents in one call, so
    # an unguarded one would hand over another tenant's entire sales book. The
    # POST body carries only filters; the company is in the route, behind
    # [AuthorizeCompany] — which runs before model binding, so a bodyless probe
    # still has to be refused.
    ("POST", "/api/invoices/bulk/company/{cid}"),
    # Bill numbering for the create forms. [AuthorizeCompany]-gated, so a
    # forbidden company 403s before the sequence is read — a tenant must not
    # learn another's next bill number, nor probe which numbers it has used.
    ("GET",  "/api/invoices/company/{cid}/next-number"),
    ("GET",  "/api/invoices/company/{cid}/next-number?check=1"),
    ("GET",  "/api/invoices/count?companyId={cid}"),
    ("GET",  "/api/deliverychallans/company/{cid}"),
    ("GET",  "/api/deliverychallans/company/{cid}/paged"),
    ("GET",  "/api/deliverychallans/company/{cid}/pending"),
    ("GET",  "/api/deliverychallans/count?companyId={cid}"),
    ("GET",  "/api/purchasebills/count?companyId={cid}"),
    ("GET",  "/api/purchasebills/company/{cid}/paged"),
    ("GET",  "/api/goodsreceipts/company/{cid}/paged"),
    ("GET",  "/api/salesquotes/company/{cid}/paged"),
    ("GET",  "/api/salesorders/company/{cid}/paged"),
    ("GET",  "/api/salesorders/company/{cid}/open"),
    ("GET",  "/api/stock/company/{cid}/onhand"),
    ("GET",  "/api/stock/company/{cid}/onhand/excel"),
    ("GET",  "/api/stock/company/{cid}/movements"),
    ("GET",  "/api/stock/company/{cid}/opening"),
    ("GET",  "/api/stock/company/{cid}/cost-changes"),
    # FIFO by GD (2026-09-28). The compare discloses every item's value on
    # both costing methods; the PUT changes how another tenant's stock is
    # valued and re-posts its COGS relief.
    ("GET",  "/api/stock/company/{cid}/costing-method"),
    ("GET",  "/api/stock/company/{cid}/costing-compare"),
    ("PUT",  "/api/stock/company/{cid}/costing-method"),
    ("POST", "/api/stock/company/{cid}/fifo-restatement"),
    ("GET",  "/api/stock/company/{cid}/gd-details"),
    # Invoice amounts beside the stock cost they took out: another
    # tenant's sales and stock values.
    ("GET",  "/api/stock/company/{cid}/bill-cost-check"),
    ("GET",  "/api/stock/company/{cid}/month-watch"),
    ("GET",  "/api/invoices/company/{cid}/stock-pricing?itemTypeIds=1"),
    ("GET",  "/api/fbr/sandbox/{cid}"),
    ("GET",  "/api/fbr/scenarios/applicable/{cid}"),
    ("GET",  "/api/fbr/uom/{cid}"),
    ("GET",  "/api/printtemplates/company/{cid}"),
    ("GET",  "/api/folders/company/{cid}"),
    ("GET",  "/api/folders/company/{cid}/paged"),
    ("GET",  "/api/attachments/company/{cid}/entity/SalesQuote/1"),
    ("GET",  "/api/attachments/company/{cid}/folder/1"),
    # Payments / Receipts (AR/AP subledger — design §11.5).
    ("GET",  "/api/payments/receipts/company/{cid}/paged"),
    ("GET",  "/api/payments/payments/company/{cid}/paged"),
    ("GET",  "/api/payments/company/{cid}/by-invoice/1"),
    ("GET",  "/api/payments/company/{cid}/by-bill/1"),
    # FIFO auto-allocation. The plan endpoint is a READ that would otherwise
    # disclose another tenant's outstanding invoices — their numbers, dates and
    # balances — to anyone who could guess a client id; apply-advances WRITES
    # allocations against them.
    ("GET",  "/api/receipts/company/{cid}/allocation-plan?clientId=1&amount=1000"),
    ("POST", "/api/receipts/company/{cid}/apply-advances?clientId=1"),
    # Customer Ledger — derived money in/out trail (Task 6).
    ("GET",  "/api/customer-ledger/company/{cid}"),
    ("GET",  "/api/customer-ledger/company/{cid}/client/1"),
    ("GET",  "/api/customer-ledger/company/{cid}/client/1/opening-balance"),
    # Late GDs outside their stock-sheet match (2026-10-21): the POST restates stock.
    ("GET",  "/api/stock/company/{cid}/backdated-gds"),
    ("POST", "/api/stock/company/{cid}/backdated-gds/restate"),
    # Accounting reports. Every one reads the general ledger, so a leak here
    # exposes another tenant's whole financial position — expenses, cash
    # balances, who they pay — not just one document.
    ("GET",  "/api/accounting/reports/company/{cid}/expenses"),
    ("GET",  "/api/accounting/reports/company/{cid}/expenses/detail"),
    ("GET",  "/api/accounting/reports/company/{cid}/expenses/summary"),
    ("GET",  "/api/accounting/reports/company/{cid}/cash-book"),
    ("GET",  "/api/accounting/reports/company/{cid}/bank-book"),
    ("GET",  "/api/accounting/reports/company/{cid}/cash-bank-summary"),
    ("GET",  "/api/accounting/reports/company/{cid}/receipts-register"),
    ("GET",  "/api/accounting/reports/company/{cid}/payments-register"),
    ("GET",  "/api/accounting/reports/company/{cid}/receipts-by-account"),
    ("GET",  "/api/accounting/reports/company/{cid}/payments-by-account"),
    ("GET",  "/api/accounting/reports/company/{cid}/cheques-in-hand"),
    ("GET",  "/api/accounting/reports/company/{cid}/cheques-issued"),
    ("GET",  "/api/accounting/reports/company/{cid}/unallocated"),
    # The export path is a separate action with its own permission — it must be
    # tenant-guarded too, or the data walks out as a spreadsheet.
    ("GET",  "/api/accounting/reports/company/{cid}/export/expenses"),
    # Import consignments (Task 21) — the read side of the GD costing import.
    ("GET",  "/api/import-consignments?companyId={cid}"),
]
for username, forbidden in forbidden_for.items():
    if not forbidden:
        continue
    tok = tokens[username]
    for method, path_tpl in endpoints_to_test:
        for cid in forbidden:
            path = path_tpl.replace("{cid}", str(cid))
            status, _ = request(method, path, token=tok)
            suite = f"403/404 on forbidden isolated company"
            # GET /api/companies/{id} returns 404 (not 403) by design — see
            # audit M-5 (2026-05-13): the response status / timing must not
            # leak "this company exists in another tenant". Every other
            # tenant-scoped endpoint still returns 403 via [AuthorizeCompany].
            is_company_get = (method == "GET" and path_tpl.startswith("/api/companies/{cid}"))
            expected_ok = (status == 404) if is_company_get else (status == 403)
            expected_text = "404" if is_company_get else "403"
            check(suite, f"[{username}] {method} {path}", expected_ok,
                  f"expected {expected_text}, got {status}")

# Suite 3: tenant-scoped endpoints — 200 on allowed companies
print("\n  Suite 3 — 200 on allowed companies (lightweight)")
allowed_for = {
    "alice": {alpha["id"]},
    "bob":   {beta["id"]},
    "carol": {alpha["id"], beta["id"]},
}
for username, allowed in allowed_for.items():
    tok = tokens[username]
    for cid in allowed:
        path = f"/api/companies/{cid}"
        status, _ = request("GET", path, token=tok)
        suite = "200 on allowed company"
        check(suite, f"[{username}] GET {path}", status == 200,
              f"expected 200, got {status}")
        path = f"/api/clients/company/{cid}"
        status, _ = request("GET", path, token=tok)
        check(suite, f"[{username}] GET {path}", status == 200,
              f"expected 200, got {status}")

# Suite 4: write endpoints with body-side companyId — 403 if forbidden
print("\n  Suite 4 — 403 on body-side companyId")
# alice tries to create a supplier under Beta
fake_supplier = {
    "name": "Bogus Supplier", "companyId": beta["id"],
    "phone": "0", "ntn": "0", "strn": "0",
}
status, _ = request("POST", "/api/suppliers", token=tokens["alice"], body=fake_supplier)
check("POST body companyId guard", "alice -> POST /api/suppliers (companyId=beta)",
      status == 403, f"expected 403, got {status}")
# bob tries to upsert opening stock against Alpha
opening_payload = {
    "companyId": alpha["id"], "itemTypeId": 1, "quantity": 10,
    "asOfDate": "2026-01-01T00:00:00",
}
status, _ = request("POST", "/api/stock/opening", token=tokens["bob"], body=opening_payload)
check("POST body companyId guard", "bob -> POST /api/stock/opening (companyId=alpha)",
      status == 403, f"expected 403, got {status}")

# Suite 5: UserCompanies endpoint requires the new permission
print("\n  Suite 5 — Tenant Access page perm gating")
# alice has Administrator role → has tenantaccess.manage.* → can hit /api/usercompanies
status, _ = request("GET", "/api/usercompanies", token=tokens["alice"])
check("Tenant Access RBAC", "alice (Administrator) GET /api/usercompanies",
      status == 200, f"expected 200, got {status}")

# Suite 6: cross-tenant ClientId forge — operator with legit access to
# their own tenant cannot smuggle in a Client from another tenant on a
# challan / invoice create call. Added 2026-05-16 after discovering the
# challan + invoice create paths only checked the *tenant* guard on
# companyId, not the cross-tenant link on dto.ClientId.
print("\n  Suite 6 — cross-tenant ClientId forge guard")
# Seed a Beta-side Client as admin (alice doesn't have direct access to Beta).
beta_client_payload = {
    "companyId": beta["id"],
    "name": "Beta-Forge-Bait",
    "phone": "+92-00-0000000",
    "site": "Karachi",
    "ntn": "0000001",
    "cnic": "0000001000001",
    "strn": "0000001000001",
    "registrationType": "Registered",
}
status, beta_client = request("POST", "/api/clients", token=admin, body=beta_client_payload)
assert status in (200, 201), f"seed beta client: {status} {beta_client}"

# alice belongs to Alpha. She tries to create a challan in Alpha
# referencing the Beta client by id — must 400 (InvalidOperationException
# bubbles up as "Client does not belong to this company").
# NOTE: challan creation is route-scoped (POST /api/deliverychallans/
# company/{companyId}); the old bare-collection POST 405s, so the
# forgery vector is the clientId in the body, not companyId.
forged_challan = {
    "clientId": beta_client["id"],
    "site": "Karachi",
    "poNumber": "PO/FORGE",
    "deliveryDate": "2026-05-16",
    "items": [
        {"description": "Bogus", "quantity": 1, "unit": "Numbers, pieces, units"}
    ],
}
status, _ = request("POST", f"/api/deliverychallans/company/{alpha['id']}",
                    token=tokens["alice"], body=forged_challan)
check("Cross-tenant ClientId guard",
      "alice -> POST /api/deliverychallans/company/{alpha} (clientId=beta-owned)",
      status == 400, f"expected 400, got {status}")

# Standalone bill path already had this check; we re-verify it still
# fires from the same forgery vector for completeness.
forged_bill = {
    "companyId": alpha["id"],
    "clientId": beta_client["id"],
    "date": "2026-05-16",
    "gstRate": 18,
    "items": [
        {"description": "Bogus", "quantity": 1, "uom": "Numbers, pieces, units", "unitPrice": 100}
    ],
}
status, _ = request("POST", "/api/invoices/standalone", token=tokens["alice"], body=forged_bill)
check("Cross-tenant ClientId guard",
      "alice -> POST /api/invoices/standalone (companyId=alpha, clientId=beta-owned)",
      status == 400, f"expected 400, got {status}")

# A line may ask the server to MAKE a catalog item on save (newItemType,
# 2026-10-28). The item is made in the invoice's company only -- and that
# company is asserted first, so naming a company the caller was never given
# makes nothing anywhere.
iso_new_item = f"IsoNewItem {uuid.uuid4().hex[:8]}"
status, _ = request("POST", "/api/invoices/standalone", token=tokens["bob"], body={
    "companyId": alpha["id"], "clientId": beta_client["id"], "date": "2026-05-16", "gstRate": 18,
    "items": [{"description": "", "quantity": 1, "uom": "Numbers, pieces, units", "unitPrice": 100,
               "newItemType": {"name": iso_new_item, "hsCode": "8481.2000", "uom": "Numbers, pieces, units"}}],
})
check("Cross-tenant ClientId guard",
      "bob -> POST /api/invoices/standalone with newItemType for alpha (not his)",
      status == 403, f"expected 403, got {status}")
made_anywhere = []
for co in (alpha, beta):
    s_, rows_ = request("GET", f"/api/itemtypes?companyId={co['id']}&includeAutoGenerated=true&search={urllib.parse.quote(iso_new_item)}",
                        token=admin)
    made_anywhere += [r for r in (rows_ or []) if isinstance(r, dict) and r.get("name") == iso_new_item]
check("Cross-tenant ClientId guard", "...and no item was made in any company",
      not made_anywhere, f"found {made_anywhere}")

# Cleanup the seed Beta client
request("DELETE", f"/api/clients/{beta_client['id']}", token=admin)

# Suite 7: id-based print-template endpoints — a user cannot touch another
# tenant's template by id. [AuthorizeCompany] only guards the {companyId}
# routes; the {id} routes load the row and assert via ICompanyAccessGuard,
# which throws -> 403. Also covers the cross-tenant DivisionId link guard.
# Added 2026-06-14 with the multiple-templates-per-company/division feature.
print("\n  Suite 7 — id-based print-template tenant guard")
suite = "id-based print-template guard"
# admin seeds a Beta-scoped (company-level) Challan template
status, beta_tpl = request("POST", f"/api/printtemplates/company/{beta['id']}", token=admin, body={
    "templateType": "Challan",
    "name": "Beta DC",
    "htmlContent": "<p>{{challanNumber}}</p>",
    "isDefault": True,
})
assert status in (200, 201), f"seed beta template: {status} {beta_tpl}"
btid = beta_tpl["id"]
# alice (Alpha only) is blocked on every id-based verb against Beta's template
s, _ = request("GET", f"/api/printtemplates/{btid}", token=tokens["alice"])
status_check(suite, "alice GET /printtemplates/{betaId}", s, 403)
s, _ = request("PUT", f"/api/printtemplates/{btid}", token=tokens["alice"], body={"name": "hacked", "htmlContent": "x"})
status_check(suite, "alice PUT /printtemplates/{betaId}", s, 403)
s, _ = request("PUT", f"/api/printtemplates/{btid}/default", token=tokens["alice"])
status_check(suite, "alice PUT /printtemplates/{betaId}/default", s, 403)
s, _ = request("DELETE", f"/api/printtemplates/{btid}", token=tokens["alice"])
status_check(suite, "alice DELETE /printtemplates/{betaId}", s, 403)

# Cross-tenant DivisionId link guard: alice (Alpha) tries to create a template
# under Alpha but scoped to a Beta-owned division -> 400.
status, beta_div = request("POST", f"/api/divisions/company/{beta['id']}", token=admin, body={"name": "Beta Div"})
assert status in (200, 201), f"seed beta division: {status} {beta_div}"
s, _ = request("POST", f"/api/printtemplates/company/{alpha['id']}", token=tokens["alice"], body={
    "templateType": "Challan",
    "divisionId": beta_div["id"],
    "name": "cross-tenant",
    "htmlContent": "<p>x</p>",
})
status_check(suite, "alice POST /printtemplates (alpha + beta-owned division)", s, 400)

# Seed template is cascade-cleaned when Beta is deleted, but remove it now too.
request("DELETE", f"/api/printtemplates/{btid}", token=admin)


# Suite 8: Folders + Attachments — id-based tenant guard + upload validation +
# the security rule that stored bytes are NOT publicly served. Added with the
# unified attachment/folder feature (2026-06-16). admin (seed) performs the
# allowed writes; alice (Alpha only, Administrator RBAC) proves the tenant
# guard on Beta-owned rows.
print("\n  Suite 8 — folders + attachments tenant guard + validation")
suite8 = "folders + attachments"

status, beta_folder = request("POST", f"/api/folders/company/{beta['id']}", token=admin,
                              body={"name": "Beta Docs", "description": "iso test"})
status_check(suite8, "admin create Beta folder", status, 201)
bfid = beta_folder["id"] if isinstance(beta_folder, dict) else None

# alice (Alpha only) is blocked on Beta's folder by id (load-then-assert path)
s, _ = request("GET", f"/api/folders/{bfid}", token=tokens["alice"]); status_check(suite8, "alice GET /folders/{betaId}", s, 403)
s, _ = request("PUT", f"/api/folders/{bfid}", token=tokens["alice"], body={"name": "hacked"}); status_check(suite8, "alice PUT /folders/{betaId}", s, 403)
s, _ = request("DELETE", f"/api/folders/{bfid}", token=tokens["alice"]); status_check(suite8, "alice DELETE /folders/{betaId}", s, 403)

# alice cannot upload into Beta (companyId-route guard)
s, _ = upload_file(f"/api/attachments/company/{beta['id']}", tokens["alice"], "x.pdf", b"%PDF-1.4 x", "application/pdf", {"folderId": bfid})
status_check(suite8, "alice upload into Beta", s, 403)

# admin uploads a valid PDF into the Beta folder
s, att = upload_file(f"/api/attachments/company/{beta['id']}", admin, "spec.pdf", b"%PDF-1.4\n% minimal pdf\n", "application/pdf", {"folderId": bfid})
status_check(suite8, "admin upload valid PDF", s, 200)
aid = att["id"] if isinstance(att, dict) else None

# Validator: blocked extension + magic-byte mismatch must 400
s, _ = upload_file(f"/api/attachments/company/{beta['id']}", admin, "evil.exe", b"MZ\x90\x00", "application/octet-stream")
status_check(suite8, "reject .exe (extension)", s, 400)
s, _ = upload_file(f"/api/attachments/company/{beta['id']}", admin, "page.html", b"<html></html>", "text/html")
status_check(suite8, "reject .html (extension)", s, 400)
s, _ = upload_file(f"/api/attachments/company/{beta['id']}", admin, "fake.pdf", b"NOT-A-PDF-AT-ALL", "application/pdf")
status_check(suite8, "reject .pdf with wrong magic bytes", s, 400)

# Listing returns exactly the one valid upload
s, lst = request("GET", f"/api/attachments/company/{beta['id']}/folder/{bfid}", token=admin)
check(suite8, "admin list folder attachments == 1", s == 200 and isinstance(lst, list) and len(lst) == 1, f"status {s}, body {lst}")

if aid:
    # id-based guards: alice 403 on download + delete of Beta's attachment
    s, _ = request("GET", f"/api/attachments/{aid}/download", token=tokens["alice"]); status_check(suite8, "alice download Beta attachment", s, 403)
    s, _ = request("DELETE", f"/api/attachments/{aid}", token=tokens["alice"]); status_check(suite8, "alice delete Beta attachment", s, 403)
    # admin downloads it: 200 + real PDF bytes
    s, raw = request_bytes("GET", f"/api/attachments/{aid}/download", admin)
    check(suite8, "admin download (200 + %PDF bytes)", s == 200 and raw[:4] == b"%PDF", f"status {s}, head {raw[:8]!r}")

# Security: stored bytes must NOT be reachable via the public /data static provider
s, _ = request_bytes("GET", "/data/attachments/1/2026/06/whatever.pdf")
status_check(suite8, "/data/attachments static path blocked", s, 404)

# Cleanup (Attachment->Company is Restrict, so remove the attachment + folder
# before the company-cleanup loop below can delete Beta).
if aid:
    request("DELETE", f"/api/attachments/{aid}", token=admin)
if bfid:
    request("DELETE", f"/api/folders/{bfid}", token=admin)


# Suite 9: sales-order invoice-prefill — id-based tenant guard. Added
# 2026-07-03 with the "bill from sales order" prefill feature. The route
# loads the order, then asserts access against its stored CompanyId, so a
# user must not be able to read another tenant's order header + price
# history by guessing ids.
print("\n  Suite 9 — sales-order invoice-prefill tenant guard")
suite9 = "salesorder invoice-prefill guard"
status, so_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta SO Client", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000002", "cnic": "0000002000002",
    "strn": "0000002000002", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta so client: {status} {so_client}"
status, beta_so = request("POST", f"/api/salesorders/company/{beta['id']}", token=admin, body={
    "clientId": so_client["id"],
    "orderDate": "2026-07-03",
    "items": [{"id": 0, "description": "Prefill Bait", "quantity": 5, "unit": "Numbers, pieces, units"}],
})
assert status in (200, 201), f"seed beta sales order: {status} {beta_so}"
# alice (Alpha only, Administrator RBAC) — RBAC passes, tenant guard must 403
s, _ = request("GET", f"/api/salesorders/{beta_so['id']}/invoice-prefill", token=tokens["alice"])
status_check(suite9, "alice GET /salesorders/{betaId}/invoice-prefill", s, 403)
# admin sees the prefill with the order's line (unit price resolves to 0 —
# no quote, no billing history on a fresh company)
s, prefill = request("GET", f"/api/salesorders/{beta_so['id']}/invoice-prefill", token=admin)
check(suite9, "admin prefill 200 + 1 line",
      s == 200 and isinstance(prefill, dict) and len(prefill.get("lines") or []) == 1,
      f"status {s}, body {prefill}")
# cleanup: order first (client delete would otherwise be restricted)
request("DELETE", f"/api/salesorders/{beta_so['id']}", token=admin)
request("DELETE", f"/api/clients/{so_client['id']}", token=admin)


# Suite 9b: Copy Document — id-based tenant guard (2026-08-28). The copy
# endpoints take no companyId: they load the SOURCE document and assert access
# against its stored CompanyId, so guessing an id must not let a user read
# another tenant's copy options or clone their document into their own books.
print("\n  Suite 9b — Copy Document tenant guard")
suite9b = "document-copy tenant guard"
status, copy_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta Copy Client", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000003", "cnic": "0000003000003",
    "strn": "0000003000003", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta copy client: {status} {copy_client}"
status, beta_copy_so = request("POST", f"/api/salesorders/company/{beta['id']}", token=admin, body={
    "clientId": copy_client["id"],
    "orderDate": "2026-08-28",
    "items": [{"id": 0, "description": "Copy Bait", "quantity": 3, "unit": "Numbers, pieces, units"}],
})
assert status in (200, 201), f"seed beta copy order: {status} {beta_copy_so}"

# alice holds Administrator RBAC on Alpha only — every permission check passes,
# so a 403 here can only come from the tenant guard.
s, _ = request("GET", f"/api/documents/SalesOrder/{beta_copy_so['id']}/copy-targets", token=tokens["alice"])
status_check(suite9b, "alice GET copy-targets on beta order", s, 403)
s, _ = request("POST", "/api/documents/copy", token=tokens["alice"], body={
    "sourceType": "SalesOrder", "sourceId": beta_copy_so["id"],
    "destinationType": "SalesOrder", "copyLineItems": True,
    "copyDocumentDetails": True, "copyAttachments": False,
})
status_check(suite9b, "alice POST copy of beta order", s, 403)

# admin (both tenants) sees the options and can copy.
s, targets = request("GET", f"/api/documents/SalesOrder/{beta_copy_so['id']}/copy-targets", token=admin)
check(suite9b, "admin copy-targets 200 + destinations listed",
      s == 200 and isinstance(targets, dict) and len(targets.get("targets") or []) >= 1,
      f"status {s}, body {targets}")
s, copied = request("POST", "/api/documents/copy", token=admin, body={
    "sourceType": "SalesOrder", "sourceId": beta_copy_so["id"],
    "destinationType": "SalesOrder", "copyLineItems": True,
    "copyDocumentDetails": True, "copyAttachments": False,
})
check(suite9b, "admin copy 200 + new number allocated",
      s == 200 and isinstance(copied, dict) and copied.get("number") not in (None, beta_copy_so["salesOrderNumber"]),
      f"status {s}, body {copied}")
if isinstance(copied, dict) and copied.get("id"):
    request("DELETE", f"/api/salesorders/{copied['id']}", token=admin)
request("DELETE", f"/api/salesorders/{beta_copy_so['id']}", token=admin)
request("DELETE", f"/api/clients/{copy_client['id']}", token=admin)


# Suite 10: RBAC access-smoothing (2026-08-10). Proves (a) L1 reference-feed
# co-authorization — a narrow doc-create role reads the lookup PICKERS its
# forms need WITHOUT the module's *.view key; (b) tenant isolation is NOT
# weakened by that relaxation; (c) full read surfaces stay gated; (d) L3
# starter roles were seeded; (e) L4 one-step provisioning works; (f) the L4
# escalation guard blocks smuggled role/company grants.
print("\n  Suite 10 — reference co-authorization + starter roles + provisioning")
s10 = "reference co-authorization"

# Idempotent pre-clean (users first — a role with assigned users can't delete).
status, _ulist = request("GET", "/api/users", token=admin)
for u in (_ulist or []):
    if u["username"] in ("dave_iso", "erin_iso", "frank_iso", "frank_plain_iso", "frank_esc_iso", "frank_esc2_iso"):
        request("DELETE", f"/api/users/{u['id']}", token=admin)
status, _rlist = request("GET", "/api/roles", token=admin)
for r in (_rlist or []):
    if r["name"] in ("IsoTest Doc Creator", "IsoTest User Admin"):
        request("DELETE", f"/api/roles/{r['id']}", token=admin)

# A narrow role: can CREATE sales/purchase docs but holds NONE of the
# *.view / *.list.view keys the lookup pickers were historically gated on.
status, doc_role = request("POST", "/api/roles", token=admin, body={
    "name": "IsoTest Doc Creator",
    "description": "Narrow doc-create role for the co-authorization test",
    "permissionKeys": [
        "salesquotes.manage.create", "challans.manage.create",
        "bills.manage.create", "purchasebills.manage.create",
        "salesquotes.print.view",
    ],
})
assert status in (200, 201), f"create doc role: {status} {doc_role}"

# dave: the narrow role + tenant access to Alpha only (via one-step create).
status, dave = request("POST", "/api/users", token=admin, body={
    "username": "dave_iso", "password": "test1234", "fullName": "Dave Iso",
    "role": "IsoTest Doc Creator", "roleIds": [doc_role["id"]], "companyIds": [alpha["id"]],
})
assert status in (200, 201), f"create dave: {status} {dave}"
dave_tok = login("dave_iso", "test1234")
acid = alpha["id"]

# (a) Co-authorized picker feeds on Alpha — dave has NO *.view keys → 200.
for label, path in [
    ("clients picker",       f"/api/clients/company/{acid}"),
    ("suppliers picker",     f"/api/suppliers/company/{acid}"),
    ("divisions picker",     f"/api/divisions/company/{acid}"),
    ("non-inventory picker", f"/api/noninventoryitems/company/{acid}?activeOnly=true"),
    ("open sales orders",    f"/api/salesorders/company/{acid}/open"),
    ("accounts flat (GL)",   f"/api/accounts/company/{acid}/flat"),
    ("pending challans",     f"/api/deliverychallans/company/{acid}/pending"),
    ("print templates",      f"/api/printtemplates/company/{acid}"),
]:
    s, _ = request("GET", path, token=dave_tok)
    check(s10, f"dave 200 on {label} (co-authorized)", s == 200, f"expected 200, got {s}")

# (c) Full read surfaces still gated on the module's own *.view key → 403.
for label, path in [
    ("clients full list",  "/api/clients"),
    ("clients summary",    f"/api/clients/company/{acid}/summary"),
    ("suppliers full list", "/api/suppliers"),
    ("sales orders paged", f"/api/salesorders/company/{acid}/paged"),
    ("folders list",       f"/api/folders/company/{acid}"),
]:
    s, _ = request("GET", path, token=dave_tok)
    check(s10, f"dave 403 on {label} (view key still required)", s == 403, f"expected 403, got {s}")

# (b) Tenant isolation preserved — co-authorization does NOT let dave read
# another tenant's picker feed (Beta has no UserCompany row for dave → 403).
for label, path in [
    ("clients picker (Beta)",   f"/api/clients/company/{beta['id']}"),
    ("divisions picker (Beta)", f"/api/divisions/company/{beta['id']}"),
    ("pending challans (Beta)", f"/api/deliverychallans/company/{beta['id']}/pending"),
]:
    s, _ = request("GET", path, token=dave_tok)
    check(s10, f"dave 403 on {label} (tenant isolation intact)", s == 403, f"expected 403, got {s}")

# (d) Starter roles seeded (L3): present, non-system, non-empty.
status, all_roles = request("GET", "/api/roles", token=admin)
role_by_name = {r["name"]: r for r in (all_roles or [])}
for name in ["Sales Operator", "FBR Officer", "Bookkeeper", "Inventory Manager", "Accountant", "Read-Only Auditor"]:
    r = role_by_name.get(name)
    check("starter roles", f"'{name}' seeded", r is not None, "role missing")
    if r:
        check("starter roles", f"'{name}' non-system + has perms",
              r.get("isSystemRole") is False and len(r.get("permissionKeys") or []) > 0,
              f"isSystemRole={r.get('isSystemRole')}, perms={len(r.get('permissionKeys') or [])}")

# (e) One-step provisioning (L4): erin gets a starter role + Alpha access in ONE
# call, then works on first login (non-empty perms + non-empty company list).
so_role = role_by_name.get("Sales Operator")
if so_role:
    status, erin = request("POST", "/api/users", token=admin, body={
        "username": "erin_iso", "password": "test1234", "fullName": "Erin Iso",
        "role": "Sales Operator", "roleIds": [so_role["id"]], "companyIds": [alpha["id"]],
    })
    check("one-step provisioning", "create erin (role+company in one call)", status in (200, 201), f"got {status}: {erin}")
    if status in (200, 201):
        erin_tok = login("erin_iso", "test1234")
        s, me = request("GET", "/api/permissions/me", token=erin_tok)
        perms = (me or {}).get("permissions") or []
        check("one-step provisioning", "erin has permissions on first login", s == 200 and len(perms) > 0, f"status {s}, {len(perms)} perms")
        s, cos = request("GET", "/api/companies", token=erin_tok)
        vis = {c["id"] for c in (cos or [])}
        check("one-step provisioning", "erin sees Alpha on first login", s == 200 and acid in vis, f"status {s}, visible {sorted(vis)}")

# (f) Escalation guard (L4): a user-admin WITHOUT tenantaccess.manage.assign /
# rbac.userroles.assign cannot smuggle those grants through the create call.
status, ua_role = request("POST", "/api/roles", token=admin, body={
    "name": "IsoTest User Admin",
    "description": "users.manage.create only — no assign rights",
    "permissionKeys": ["users.manage.create", "users.manage.view"],
})
assert status in (200, 201), f"create ua role: {status} {ua_role}"
status, frank = request("POST", "/api/users", token=admin, body={
    "username": "frank_iso", "password": "test1234", "fullName": "Frank Iso",
    "role": "IsoTest User Admin", "roleIds": [ua_role["id"]], "companyIds": [alpha["id"]],
})
assert status in (200, 201), f"create frank: {status} {frank}"
frank_tok = login("frank_iso", "test1234")
# frank CAN create a plain user (has users.manage.create, no grants attached)…
status, _ = request("POST", "/api/users", token=frank_tok, body={
    "username": "frank_plain_iso", "password": "test1234", "fullName": "Plain", "role": "User",
})
check("provisioning escalation guard", "frank can create a plain user", status in (200, 201), f"got {status}")
# …but NOT one carrying companyIds (needs tenantaccess.manage.assign) → 403…
status, _ = request("POST", "/api/users", token=frank_tok, body={
    "username": "frank_esc_iso", "password": "test1234", "fullName": "Esc", "role": "User",
    "companyIds": [acid],
})
check("provisioning escalation guard", "frank blocked from granting companyIds", status == 403, f"expected 403, got {status}")
# …nor roleIds (needs rbac.userroles.assign) → 403.
status, _ = request("POST", "/api/users", token=frank_tok, body={
    "username": "frank_esc2_iso", "password": "test1234", "fullName": "Esc2", "role": "User",
    "roleIds": [so_role["id"] if so_role else doc_role["id"]],
})
check("provisioning escalation guard", "frank blocked from granting roleIds", status == 403, f"expected 403, got {status}")

# Suite 10 cleanup (users first, then the custom roles).
for uname in ("dave_iso", "erin_iso", "frank_iso", "frank_plain_iso", "frank_esc_iso", "frank_esc2_iso"):
    s__, _u = request("GET", "/api/users", token=admin)
    uu = next((u for u in (_u or []) if u["username"] == uname), None)
    if uu:
        request("DELETE", f"/api/users/{uu['id']}", token=admin)
for rname in ("IsoTest Doc Creator", "IsoTest User Admin"):
    s__, _r = request("GET", "/api/roles", token=admin)
    rr = next((r for r in (_r or []) if r["name"] == rname), None)
    if rr:
        request("DELETE", f"/api/roles/{rr['id']}", token=admin)


# Suite 11: Sales Quote per-line product images (2026-08-11). The upload is
# company-scoped (the photo is picked before the quote exists), so the route
# guard is the only thing standing between tenants — and because the client
# sends the stored path back on save, the quote write must reject any path that
# isn't inside its OWN company's folder. Without that second check a forged
# body could point a line at another tenant's photo, or at an external URL that
# phones home when the customer opens the printed quote.
print("\n  Suite 11 — quote line images: upload guard + stored-path validation")
suite11 = "quote line images"
PNG = (b"\x89PNG\r\n\x1a\n" + b"\x00" * 64)   # valid magic bytes, junk payload

# alice (Alpha only) must not upload into Beta
s, _ = upload_file(f"/api/companies/{beta['id']}/quote-images", tokens["alice"], "p.png", PNG, "image/png")
status_check(suite11, "alice upload quote image into Beta", s, 403)

# admin uploads into both companies — Alpha's URL becomes the forgery payload
s, alpha_img = upload_file(f"/api/companies/{alpha['id']}/quote-images", admin, "a.png", PNG, "image/png")
status_check(suite11, "admin upload into Alpha", s, 200)
s, beta_img = upload_file(f"/api/companies/{beta['id']}/quote-images", admin, "b.png", PNG, "image/png")
status_check(suite11, "admin upload into Beta", s, 200)
alpha_url = alpha_img.get("url") if isinstance(alpha_img, dict) else None
beta_url = beta_img.get("url") if isinstance(beta_img, dict) else None
check(suite11, "upload returns own-company path",
      bool(beta_url) and f"/company_{beta['id']}/" in beta_url, f"url {beta_url}")

# Validator still applies (renamed non-image → 400)
s, _ = upload_file(f"/api/companies/{beta['id']}/quote-images", admin, "fake.png", b"NOT-AN-IMAGE", "image/png")
status_check(suite11, "reject .png with wrong magic bytes", s, 400)

# Seed a Beta client, then try to save a Beta quote whose line points elsewhere.
status, qi_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta QuoteImage Client", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000003", "cnic": "0000003000003",
    "strn": "0000003000003", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta quote-image client: {status} {qi_client}"


def beta_quote_body(image_path):
    return {
        "clientId": qi_client["id"], "date": "2026-08-11", "gstRate": 18,
        "items": [{"id": 0, "description": "Photo line", "quantity": 1,
                   "unit": "Numbers, pieces, units", "unitPrice": 100,
                   "imagePath": image_path}],
    }


for label, forged in (
    ("other tenant's folder", alpha_url),
    ("external URL", "https://evil.example.com/track.png"),
    ("path traversal", f"/data/uploads/quoteitems/company_{beta['id']}/../../../appsettings.json"),
    ("non-image extension", f"/data/uploads/quoteitems/company_{beta['id']}/x.svg"),
):
    s, _ = request("POST", f"/api/salesquotes/company/{beta['id']}", token=admin, body=beta_quote_body(forged))
    status_check(suite11, f"reject quote line image — {label}", s, 400)

# The company's own upload path is accepted and round-trips
s, good_quote = request("POST", f"/api/salesquotes/company/{beta['id']}", token=admin, body=beta_quote_body(beta_url))
check(suite11, "accept own-company image path", s in (200, 201), f"status {s}, body {good_quote}")
if isinstance(good_quote, dict) and good_quote.get("items"):
    check(suite11, "image path round-trips on the saved line",
          good_quote["items"][0].get("imagePath") == beta_url,
          f"got {good_quote['items'][0].get('imagePath')}")
    # …and reaches the print payload with the hasLineImages flag set
    s, pr = request("GET", f"/api/salesquotes/{good_quote['id']}/print", token=admin)
    check(suite11, "print payload exposes imagePath + hasLineImages",
          s == 200 and pr.get("hasLineImages") is True
          and pr["items"][0].get("imagePath") == beta_url,
          f"status {s}, hasLineImages {pr.get('hasLineImages') if isinstance(pr, dict) else pr}")
    # alice must not read Beta's quote print data (id-based guard)
    s, _ = request("GET", f"/api/salesquotes/{good_quote['id']}/print", token=tokens["alice"])
    status_check(suite11, "alice GET /salesquotes/{betaId}/print", s, 403)
    request("DELETE", f"/api/salesquotes/{good_quote['id']}", token=admin)


# ── Suite 12: HS code master (reference data, but companyId-bearing) ──
# The HS master itself is installation-wide and carries no tenant data, so its
# reads take no companyId. The two endpoints that DO accept one — import (which
# may fall back to that company's FBR token) and the per-code UOM lookup — must
# still refuse a company the caller cannot reach, otherwise passing an arbitrary
# id would let a user drive another tenant's FBR credentials.
suite12 = "hs code master"

s, _ = request("POST", "/api/hscodes/import", token=tokens["alice"],
               body={"companyId": beta["id"], "createItemTypes": False})
status_check(suite12, "alice POST /hscodes/import (companyId=Beta)", s, 403)

s, _ = request("GET", f"/api/hscodes/6109.1000/uoms?companyId={beta['id']}", token=tokens["alice"])
status_check(suite12, "alice GET /hscodes/{code}/uoms (companyId=Beta)", s, 403)

# Alice's own company is fine — the guard is about whose token may be used,
# not about locking the tariff away from her.
s, _ = request("GET", f"/api/hscodes/6109.1000/uoms?companyId={alpha['id']}", token=tokens["alice"])
check(suite12, "alice GET uoms for her own company", s in (200, 404), f"got {s}")

# And the plain reads need no company context at all — that is the whole point
# of a shared master: a company with FBR off still searches the tariff.
s, _ = request("GET", "/api/hscodes?search=6109&take=5", token=tokens["alice"])
check(suite12, "alice searches the HS master with no companyId", s == 200, f"got {s}")


# ── Suite 13: receipt-allocate tenant guard (2026-08-30) ──────
# POST /api/receipts/{id}/allocate is id-based, like the print-template and
# copy-document guards above: it loads the payment then asserts access against
# its STORED CompanyId, never a companyId in the body. alice holds Administrator
# RBAC (so accounting.receipts.create passes) but has no UserCompany row for
# Beta, so only the tenant guard can produce the 403 here.
print("\n  Suite 13 — receipt-allocate tenant guard")
suite13a = "receipt-allocate tenant guard"
status, alloc_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta Allocate Client", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000004", "cnic": "0000004000004",
    "strn": "0000004000004", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta allocate client: {status} {alloc_client}"

status, beta_receipt = request("POST", f"/api/payments/receipts/company/{beta['id']}", token=admin, body={
    "direction": "Receipt", "date": "2026-08-30", "contactType": "Client",
    "contactId": alloc_client["id"], "method": "Cash", "amount": 500000, "allocations": [],
})
assert status in (200, 201), f"seed beta receipt: {status} {beta_receipt}"

status, its13 = request("GET", "/api/itemtypes", token=admin)
its13_rows = its13 if isinstance(its13, list) else ((its13 or {}).get("items") or (its13 or {}).get("data") or [])
alloc_item_type_id = its13_rows[0]["id"] if its13_rows else None
status, beta_invoice = request("POST", "/api/invoices/standalone", token=admin, body={
    "companyId": beta["id"], "clientId": alloc_client["id"], "date": "2026-08-30", "gstRate": 18,
    "items": [{"description": "Allocate Bait", "quantity": 1, "uom": "Numbers, pieces, units",
               "unitPrice": 100000, "itemTypeId": alloc_item_type_id}],
})
assert status in (200, 201), f"seed beta invoice: {status} {beta_invoice}"

# alice (Alpha only) tries to allocate Beta's own advance to Beta's own invoice —
# both documents are entirely within Beta; only the tenant guard stands between
# her and them.
s, _ = request("POST", f"/api/receipts/{beta_receipt['id']}/allocate", token=tokens["alice"],
               body=[{"invoiceId": beta_invoice["id"], "amount": 50000}])
status_check(suite13a, "alice POST /receipts/{betaReceiptId}/allocate", s, 403)

# admin (both tenants) can allocate it for real — sanity check the guard isn't
# just failing every request outright.
s, allocated = request("POST", f"/api/receipts/{beta_receipt['id']}/allocate", token=admin,
                        body=[{"invoiceId": beta_invoice["id"], "amount": 50000}])
check(suite13a, "admin allocate 200 + unallocatedAmount drops to 450000",
      s == 200 and isinstance(allocated, dict)
      and abs(float(allocated.get("unallocatedAmount", -1)) - 450000) < 0.01,
      f"status {s}, body {allocated}")

# POST /api/receipts/{id}/auto-allocate takes NO company and no body at all —
# it reads the party and the company off the stored receipt — so the guard on
# the stored CompanyId is the only thing standing between alice and spending
# Beta's advance against Beta's invoices.
s, _ = request("POST", f"/api/receipts/{beta_receipt['id']}/auto-allocate", token=tokens["alice"])
status_check(suite13a, "alice POST /receipts/{betaReceiptId}/auto-allocate", s, 403)

# And it works for someone who may: 450,000 is left, the invoice still owes
# 68,000 of its 118,000, so FIFO settles that and parks the rest.
s, auto = request("POST", f"/api/receipts/{beta_receipt['id']}/auto-allocate", token=admin)
check(suite13a, "admin auto-allocate 200 + the invoice is cleared",
      s == 200 and isinstance(auto, dict)
      and abs(float(auto.get("unallocatedAmount", -1)) - 382000) < 0.01,
      f"status {s}, body {auto}")

# PATCH /api/invoices/{id}/descriptions (2026-11-16) takes no company: the
# guard on the stored invoice is the only wall around Beta's line wording.
s, _ = request("PATCH", f"/api/invoices/{beta_invoice['id']}/descriptions", token=tokens["alice"],
               body={"lines": [{"invoiceItemId": beta_invoice["items"][0]["id"], "description": "not yours"}]})
status_check(suite13a, "alice PATCH /invoices/{betaInvoiceId}/descriptions", s, 403)

# Cleanup (invoice/payment before the client — Restrict FKs).
request("DELETE", f"/api/invoices/{beta_invoice['id']}", token=admin)
request("DELETE", f"/api/payments/receipts/{beta_receipt['id']}", token=admin)
request("DELETE", f"/api/clients/{alloc_client['id']}", token=admin)


# ── Suite 13: bulk client import ─────────────────────────────────────
# The uploaded sheet never carries a company id — it comes from the request —
# so the only thing between a user and another tenant's customer list is the
# guard on that id. Both steps are checked: previewing another tenant's company
# would already leak its client names back through the duplicate verdict.
suite13 = "client import"

csv_bytes = "Name,Address,Phone\r\nIsolation Probe,Addr,021-1\r\n".encode()

s, _ = upload_file(f"/api/clients/import/preview?companyId={beta['id']}", tokens["alice"],
                   "clients.csv", csv_bytes, "text/csv")
status_check(suite13, "alice POST /clients/import/preview (Beta)", s, 403)

s, _ = request("POST", "/api/clients/import/commit", token=tokens["alice"],
               body={"companyId": beta["id"],
                     "rows": [{"rowNumber": 1, "name": "Isolation Probe", "status": "New"}]})
status_check(suite13, "alice POST /clients/import/commit (Beta)", s, 403)

# Her own company is fine — the guard is on whose customer list is touched.
s, _ = upload_file(f"/api/clients/import/preview?companyId={alpha['id']}", tokens["alice"],
                   "clients.csv", csv_bytes, "text/csv")
check(suite13, "alice previews her own company", s == 200, f"got {s}")


# ── Suite 14: customer ledger tenant guard (Task 6) ──────────
# Cross-company companyId -> 403 is already covered by Suite 2 (both routes are
# in endpoints_to_test above). This suite is the OTHER half: a clientId that
# does not belong to the (accessible) company in the route must 404, not leak
# that it exists elsewhere — CustomerLedgerService.GetForClientAsync resolves
# clientId INSIDE companyId and throws, which the controller maps to 404.
print("\n  Suite 14 — customer ledger tenant guard")
suite14 = "customer ledger tenant guard"
status, ledger_beta_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta Ledger Client", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000005", "cnic": "0000005000005",
    "strn": "0000005000005", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta ledger client: {status} {ledger_beta_client}"

# alice (Alpha only) has access to Alpha but Beta's client doesn't live there —
# must 404, not 403 (403 already proven by Suite 2 for a Beta companyId).
s, _ = request("GET", f"/api/customer-ledger/company/{alpha['id']}/client/{ledger_beta_client['id']}",
               token=tokens["alice"])
status_check(suite14, "alice GET ledger for beta-owned clientId under alpha companyId", s, 404)

# Opening balance (2026-10-20) WRITES a document and a journal entry, so both
# shapes of the cross-tenant write must be refused: Beta's client named under
# Alpha (404, resolved inside Alpha) and Beta's company outright (403).
ob_body = {"amount": 1000, "date": "2026-06-30"}
s, _ = request("PUT", f"/api/customer-ledger/company/{alpha['id']}/client/{ledger_beta_client['id']}/opening-balance",
               token=tokens["alice"], body=ob_body)
status_check(suite14, "alice PUT opening balance for beta-owned clientId under alpha companyId", s, 404)
s, _ = request("PUT", f"/api/customer-ledger/company/{beta['id']}/client/{ledger_beta_client['id']}/opening-balance",
               token=tokens["alice"], body=ob_body)
status_check(suite14, "alice PUT opening balance under beta companyId", s, 403)
s, body = request("GET", f"/api/customer-ledger/company/{beta['id']}/client/{ledger_beta_client['id']}/opening-balance",
                  token=tokens["bob"])
check(suite14, "neither refused write left an opening balance on beta's client",
      s == 200 and isinstance(body, dict) and float(body.get("amount") or 0) == 0, f"status {s}, body {body}")

# Sanity: the same clientId under its OWN (Beta) company works for someone
# with Beta access, proving the guard isn't just failing every request.
s, body = request("GET", f"/api/customer-ledger/company/{beta['id']}/client/{ledger_beta_client['id']}",
                   token=tokens["bob"])
check(suite14, "bob GET ledger for beta-owned client under beta companyId",
      s == 200 and isinstance(body, dict) and body.get("clientId") == ledger_beta_client["id"],
      f"status {s}, body {body}")

# And the all-customers summary for alice's own company still works (the
# 403/404 wiring above didn't just break the happy path).
s, body = request("GET", f"/api/customer-ledger/company/{alpha['id']}", token=tokens["alice"])
check(suite14, "alice GET all-customers ledger for her own company", s == 200 and isinstance(body, list),
      f"status {s}, body {body}")

request("DELETE", f"/api/clients/{ledger_beta_client['id']}", token=admin)


# ── Suite 15: supplier ledger tenant guard (2026-08-31) ──────
# GET /api/suppliers/{id}/statement carries no companyId at all — the route is a
# bare supplier id, so the ONLY thing between a user and another tenant's
# purchase history is the AssertAccessAsync on the supplier's own CompanyId.
# (The companyId-carrying half, /api/suppliers/company/{cid}/summary, is in
# endpoints_to_test above.)
print("\n  Suite 15 — supplier ledger tenant guard")
suite15 = "supplier ledger tenant guard"
status, beta_supplier = request("POST", "/api/suppliers", token=admin, body={
    "companyId": beta["id"], "name": "Beta Ledger Supplier", "phone": "+92-00-0000000",
    "site": "Karachi", "ntn": "0000006", "cnic": "0000006000006",
    "strn": "0000006000006", "registrationType": "Registered",
})
assert status in (200, 201), f"seed beta supplier: {status} {beta_supplier}"

s, _ = request("GET", f"/api/suppliers/{beta_supplier['id']}/statement", token=tokens["alice"])
status_check(suite15, "alice GET /suppliers/{betaSupplierId}/statement", s, 403)

# Sanity: someone with Beta access reads it, so the guard isn't refusing everyone.
s, body = request("GET", f"/api/suppliers/{beta_supplier['id']}/statement", token=tokens["bob"])
check(suite15, "bob GET the same supplier statement (has Beta access)",
      s == 200 and isinstance(body, dict) and body.get("supplierId") == beta_supplier["id"],
      f"status {s}, body {body}")

request("DELETE", f"/api/suppliers/{beta_supplier['id']}", token=admin)


# ── Suite 16: spreadsheet import (opening stock + customer ledger) ────
# Same shape as the client import above: the workbook never carries a company
# id — it comes from the request — so the guard on that id is the only thing
# between a user and another tenant's stock and customer ledger.
#
# Import PROFILES are guarded differently and get their own cases: a profile
# scoped to a company is invisible outside it (404, not 403, so the status does
# not confirm it exists), and an installation-wide profile may only be written
# by the seed admin because it is visible to every tenant.
print("\n  Suite 16 — spreadsheet import")
suite16 = "spreadsheet import"

# A real .xlsx: the upload validator sniffs magic bytes, so a fake body would be
# rejected at the door and prove nothing about the tenant guard.
_wb = io.BytesIO()
try:
    import openpyxl  # noqa: E402
    _book = openpyxl.Workbook()
    _ws = _book.active
    _ws.cell(1, 1, "GD Number")
    _ws.cell(1, 2, "Items")
    _ws.cell(1, 3, "8 Digit Hs code")
    _ws.cell(1, 4, "Qty")
    _ws.cell(2, 1, "LOT-1")
    _ws.cell(2, 2, "Isolation Probe Item")
    _ws.cell(2, 3, "8481.1000")
    _ws.cell(2, 4, 5)
    _book.save(_wb)
    xlsx_bytes = _wb.getvalue()
except ImportError:
    xlsx_bytes = None

XLSX_MIME = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
stock_map = json.dumps({
    "sheetSelect": {"mode": "byIndex", "index": 0},
    "headerRow": 1, "firstDataRow": 2,
    "columns": {"lotRef": 1, "itemName": 2, "hsCodeFull": 3, "balanceQty": 4},
})
ledger_map = json.dumps({
    "indexSheet": {"mode": "byIndex", "index": 0},
    "indexFirstRow": 2, "indexColumns": {"name": 2, "opening": 3, "closing": 4},
    "clientSheets": {"mode": "allExcept", "except": []},
    "clientNameCell": "A1", "firstDataRow": 2,
    "columns": {"date": 1, "refAny": [2], "debit": 3, "credit": 4},
    "periodEnd": "2026-06-30",
})

if xlsx_bytes is None:
    check(suite16, "openpyxl available for the workbook fixtures", False,
          "pip install openpyxl")
else:
    s_, _ = upload_file(f"/api/spreadsheet-import/identify?companyId={beta['id']}&kind=OpeningStock",
                        tokens["alice"], "stock.xlsx", xlsx_bytes, XLSX_MIME)
    status_check(suite16, "alice POST /spreadsheet-import/identify (Beta)", s_, 403)

    s_, _ = upload_file(f"/api/spreadsheet-import/opening-stock/preview?companyId={beta['id']}",
                        tokens["alice"], "stock.xlsx", xlsx_bytes, XLSX_MIME,
                        fields={"mappingJson": stock_map})
    status_check(suite16, "alice POST /opening-stock/preview (Beta)", s_, 403)

    s_, _ = upload_file(f"/api/spreadsheet-import/customer-ledger/preview?companyId={beta['id']}",
                        tokens["alice"], "ledger.xlsx", xlsx_bytes, XLSX_MIME,
                        fields={"mappingJson": ledger_map})
    status_check(suite16, "alice POST /customer-ledger/preview (Beta)", s_, 403)

    # Her own company is fine — the guard is on whose data is touched, not on
    # the act of importing.
    s_, _ = upload_file(f"/api/spreadsheet-import/identify?companyId={alpha['id']}&kind=OpeningStock",
                        tokens["alice"], "stock.xlsx", xlsx_bytes, XLSX_MIME)
    check(suite16, "alice identifies a workbook for her own company", s_ == 200, f"got {s_}")

# Commit bodies carry the company id, so they are guarded on the body value.
s, _ = request("POST", "/api/spreadsheet-import/opening-stock/commit", token=tokens["alice"],
               body={"companyId": beta["id"], "asOfDate": "2026-07-01",
                     "rows": [{"itemName": "Isolation Probe Item", "hsCode": "8481.1000",
                               "quantity": 5, "value": 100}]})
status_check(suite16, "alice POST /opening-stock/commit (Beta body)", s, 403)

s, _ = request("POST", "/api/spreadsheet-import/customer-ledger/commit", token=tokens["alice"],
               body={"companyId": beta["id"], "periodEnd": "2026-06-30",
                     "clients": [{"indexRow": 3, "indexName": "Probe", "opening": 0,
                                  "totalCredit": 0, "totalDebit": 0, "computedClosing": 0}],
                     "invoices": [], "receipts": []})
status_check(suite16, "alice POST /customer-ledger/commit (Beta body)", s, 403)

s, _ = request("GET", f"/api/spreadsheet-import/runs?companyId={beta['id']}", token=tokens["alice"])
status_check(suite16, "alice GET /spreadsheet-import/runs (Beta)", s, 403)

# GD costing (2026-09-12): same shape as opening stock / customer ledger above
# -- the workbook never carries a company id, so the guard on the query-string
# companyId (preview) / body companyId (commit) is the only thing between a
# user and another tenant's opening stock. A crafted line naming a REAL
# opening balance from a company the caller cannot even reach must still be
# blocked at this same tenant gate before match/cost logic ever sees it.
gd_map = json.dumps({
    "sheetSelect": {"mode": "byIndex", "index": 0},
    "headerRow": 1, "firstDataRow": 2,
    "columns": {"gdNumber": 1, "description": 2, "hsCode": 3, "quantity": 4,
               "assessedValue": 5},
})
if xlsx_bytes is None:
    check(suite16, "openpyxl available for the GD costing workbook fixture", False,
          "pip install openpyxl")
else:
    s_, _ = upload_file(f"/api/spreadsheet-import/gd-costing/preview?companyId={beta['id']}",
                        tokens["alice"], "gd.xlsx", xlsx_bytes, XLSX_MIME,
                        fields={"mappingJson": gd_map})
    status_check(suite16, "alice POST /gd-costing/preview (Beta)", s_, 403)

s, _ = request("POST", "/api/spreadsheet-import/gd-costing/commit", token=tokens["alice"],
               body={"companyId": beta["id"],
                     "lines": [{"sourceRow": 1, "gdNumber": "GD-PROBE-1", "hsCode": "8481.1000",
                                "quantity": 5, "assessedValue": 100, "disposition": "cost-only"}]})
status_check(suite16, "alice POST /gd-costing/commit (Beta body)", s, 403)

# A layout saved against Beta must be invisible to alice — 404 rather than 403,
# so the status itself does not confirm the row exists.
status, beta_profile = request("POST", "/api/import-profiles", token=admin, body={
    "kind": "OpeningStock", "layout": "LotRows", "name": "Beta Private Layout",
    "companyId": beta["id"], "signatureHash": "e" * 64,
    "tokenSignature": "probe", "mappingJson": stock_map,
})
assert status in (200, 201), f"seed beta import profile: {status} {beta_profile}"

s, _ = request("GET", f"/api/import-profiles/{beta_profile['id']}", token=tokens["alice"])
status_check(suite16, "alice GET another tenant's private layout", s, 404)

s, _ = request("GET", f"/api/import-profiles/{beta_profile['id']}/versions", token=tokens["alice"])
status_check(suite16, "alice GET another tenant's layout history", s, 404)

s, _ = request("PUT", f"/api/import-profiles/{beta_profile['id']}", token=tokens["alice"],
               body={"name": "hijacked"})
status_check(suite16, "alice PUT another tenant's layout", s, 403)

s, body16 = request("GET", "/api/import-profiles", token=tokens["alice"])
visible16 = [x["id"] for x in (body16 or [])]
check(suite16, "another tenant's layout is absent from alice's list",
      beta_profile["id"] not in visible16, f"saw {len(visible16)} layouts")

# An installation-wide layout is visible to every tenant, so only the seed admin
# may create one — otherwise a tenant user could change how other tenants read
# their columns.
s, _ = request("POST", "/api/import-profiles", token=tokens["alice"], body={
    "kind": "OpeningStock", "layout": "LotRows", "name": "Alice Shared Layout",
    "companyId": None, "signatureHash": "f" * 64, "mappingJson": stock_map,
})
status_check(suite16, "alice POST an installation-wide layout", s, 403)

request("DELETE", f"/api/import-profiles/{beta_profile['id']}", token=admin)


# -- Suite 17: the paged item catalog ------------------------------
# GET /api/itemtypes/paged takes a companyId and each row carries THAT company's
# on-hand quantity and its division / GL overlay. The catalog rows themselves
# are global, so the guard is what keeps another tenant's stock figures out.
print("\n  Suite 17 -- item catalog (paged)")
suite17 = "item catalog paged"

s_, _ = request("GET", f"/api/itemtypes/paged?companyId={beta['id']}", token=tokens["alice"])
status_check(suite17, "alice GET /itemtypes/paged?companyId=Beta", s_, 403)

# Without a companyId the endpoint aggregates on-hand across the CALLER's own
# accessible companies, so it must answer -- and must not leak Beta's stock.
s_, paged17 = request("GET", "/api/itemtypes/paged?pageSize=5", token=tokens["alice"])
status_check(suite17, "alice GET /itemtypes/paged (no company) is allowed", s_, 200)
check(suite17, "the page is capped to what was asked for",
      isinstance(paged17, dict) and len(paged17.get("items") or []) <= 5,
      f"got {len(((paged17 or {}).get('items')) or [])} rows")

# A caller-supplied page size cannot escape the clamp.
s_, big17 = request("GET", "/api/itemtypes/paged?pageSize=999999", token=tokens["alice"])
check(suite17, "pageSize=999999 is clamped",
      s_ == 200 and (big17 or {}).get("pageSize", 0) <= 200,
      f"pageSize={(big17 or {}).get('pageSize')}")


# ── Suite 18: the item-type catalog is scoped to the caller's companies ──
#
# ItemType is a GLOBAL table with no CompanyId -- right for the HS tariff
# master, wrong for the rows an operator typed. On an installation serving
# unrelated tenants every picker was listing every other tenant's product
# names, because passing companyId only ever changed the SORT.
#
# Membership is derived (registrations + documents + stock), so these checks
# are what stop a future query forgetting a table and either leaking a name or
# stranding an item its owner can no longer see.
suite = "item-type catalog scoping"
print(f"\n=== {suite} ===")

def _itemtypes(token, company_id=None, search=None, paged=False, include_auto=False):
    qs = []
    if company_id is not None:
        qs.append(f"companyId={company_id}")
    if search:
        qs.append("search=" + urllib.parse.quote(search))
    if include_auto:
        qs.append("includeAutoGenerated=true")
    if paged:
        qs.append("pageSize=200")
    path = "/api/itemtypes" + ("/paged" if paged else "") + ("?" + "&".join(qs) if qs else "")
    st, body = request("GET", path, token=token)
    rows = (body or {}).get("items", []) if paged else (body or [])
    return st, (rows if isinstance(rows, list) else [])

# Alpha types an item. Nothing else references it yet, so it exists ONLY by
# virtue of the registration the create path writes -- which is the case that
# breaks if creation stops recording ownership.
alpha_item_name = f"ISO SCOPE ALPHA {uuid.uuid4().hex[:6]}"
st, alpha_item = request("POST", f"/api/itemtypes?companyId={alpha['id']}", token=tokens["alice"],
                         body={"name": alpha_item_name, "uom": "Numbers, pieces, units",
                               "isFavorite": True})
check(suite, "Alpha can create an item type", st in (200, 201), f"http {st}: {alpha_item}")

if st in (200, 201):
    st_a, rows_a = _itemtypes(tokens["alice"], alpha["id"], search="ISO SCOPE ALPHA")
    check(suite, "Alpha sees the item it just typed -- before any document uses it",
          st_a == 200 and any(r["id"] == alpha_item["id"] for r in rows_a),
          "a freshly created item was invisible to its own creator")

    st_b, rows_b = _itemtypes(tokens["bob"], beta["id"], search="ISO SCOPE ALPHA")
    check(suite, "Beta cannot see Alpha's item in the picker",
          st_b == 200 and not any(r["id"] == alpha_item["id"] for r in rows_b),
          f"LEAK: Beta was offered {[r['name'] for r in rows_b]}")

    st_p, rows_p = _itemtypes(tokens["bob"], beta["id"], search="ISO SCOPE ALPHA", paged=True)
    check(suite, "nor in the paged Item Catalog",
          st_p == 200 and not any(r["id"] == alpha_item["id"] for r in rows_p),
          f"LEAK via /paged: {[r['name'] for r in rows_p]}")

    # Bob can reach only Beta, so his no-companyId call must not widen to Alpha.
    st_n, rows_n = _itemtypes(tokens["bob"], None, search="ISO SCOPE ALPHA")
    check(suite, "nor by omitting companyId altogether",
          st_n == 200 and not any(r["id"] == alpha_item["id"] for r in rows_n),
          f"LEAK via the unscoped list: {[r['name'] for r in rows_n]}")

    # Carol reaches both companies, so she is entitled to it -- the filter is
    # tenant scope, not per-company blinkers, and a suite that only proved
    # things were hidden would pass just as well if everything were hidden.
    st_c, rows_c = _itemtypes(tokens["carol"], alpha["id"], search="ISO SCOPE ALPHA")
    check(suite, "a user who can reach Alpha still sees it",
          st_c == 200 and any(r["id"] == alpha_item["id"] for r in rows_c),
          "scoping hid the item from a user entitled to it")

# An un-adopted HS-import placeholder is FBR's published tariff, not tenant
# data. It has to stay visible to everyone or a company could not classify its
# first item.
st, cat = request("GET", "/api/itemtypes/paged?pageSize=200&search=.", token=admin)
placeholder = next((r for r in ((cat or {}).get("items") or [])
                    if r.get("isAutoGenerated") and not r.get("isFavorite")
                    and r.get("hsCode")), None)
if placeholder is None:
    check(suite, "tariff placeholder available to test with", True,
          "skipped -- no HS tariff loaded on this installation")
else:
    seen = []
    for who, comp in (("alice", alpha), ("bob", beta)):
        st_t, rows_t = _itemtypes(tokens[who], comp["id"], search=placeholder["hsCode"],
                                  include_auto=True)
        seen.append(st_t == 200 and any(r["id"] == placeholder["id"] for r in rows_t))
    check(suite, "an un-adopted tariff code stays visible to BOTH tenants",
          all(seen), f"alpha={seen[0]} beta={seen[1]} for {placeholder['hsCode']}")


# ── Suite 19: import consignments -- id-based view + delete guard (Task 21) ──
# GET/DELETE /api/import-consignments/{id} are bare-id routes -- the company
# is resolved from the STORED consignment and asserted, never trusted from a
# caller-supplied companyId. The companyId-bearing list route is already
# covered generically above (Suite 2's endpoints_to_test).
print("\n  Suite 19 — import consignments (id-based view + delete)")
suite19 = "import consignments id-based guard"

if xlsx_bytes is None:
    check(suite19, "openpyxl available for the consignment fixture", False, "pip install openpyxl")
else:
    # admin commits a real (if minimally-costed) GD costing consignment into
    # Beta, reusing the same workbook/mapping fixture Suite 16 already proved
    # previews correctly -- disposition doesn't matter here, only that a real
    # row with a real id exists to test the id-based routes against.
    # Its own workbook, complete under the GD line rules (2026-09-25: every
    # line needs a GD date, a unit and an assessed value above zero) -- Suite
    # 16's shared sheet carries none of the three, which never mattered to the
    # 403 probes above but would refuse a real commit here.
    _gd_wb = io.BytesIO()
    _gd_book = openpyxl.Workbook()
    _gd_ws = _gd_book.active
    for _col, _text in enumerate(["GD Number", "Items", "8 Digit Hs code", "Qty",
                                  "Assessed Value", "GD Date", "Unit"], start=1):
        _gd_ws.cell(1, _col, _text)
    for _col, _val in enumerate(["LOT-1", "Isolation Probe Item", "8481.1000", 5,
                                 1000, "01-07-2026", "Pcs"], start=1):
        _gd_ws.cell(2, _col, _val)
    _gd_book.save(_gd_wb)
    gd_map19 = json.dumps({
        "sheetSelect": {"mode": "byIndex", "index": 0},
        "headerRow": 1, "firstDataRow": 2,
        "columns": {"gdNumber": 1, "description": 2, "hsCode": 3, "quantity": 4,
                    "assessedValue": 5, "gdDate": 6, "unit": 7},
    })
    s_, prev19 = upload_file(f"/api/spreadsheet-import/gd-costing/preview?companyId={beta['id']}",
                             admin, "iso19.xlsx", _gd_wb.getvalue(), XLSX_MIME, fields={"mappingJson": gd_map19})
    assert s_ == 200, f"seed beta GD costing preview: {s_} {prev19}"
    commit19 = dict(prev19)
    commit19["companyId"] = beta["id"]
    s_, res19 = request("POST", "/api/spreadsheet-import/gd-costing/commit", token=admin, body=commit19)
    assert s_ == 200, f"seed beta GD costing commit: {s_} {res19}"

    s_, list19 = request("GET", f"/api/import-consignments?companyId={beta['id']}", token=admin)
    assert s_ == 200, f"list beta consignments: {s_} {list19}"
    beta_cid = next((x["id"] for x in (list19 or {}).get("items", []) if x.get("gdNumber") == "LOT-1"), None)
    check(suite19, "seed: the committed consignment is findable via the list endpoint",
          beta_cid is not None, f"items={(list19 or {}).get('items')}")

    if beta_cid is not None:
        s, _ = request("GET", f"/api/import-consignments/{beta_cid}", token=tokens["alice"])
        status_check(suite19, "alice GET another tenant's consignment by id", s, 403)
        s, _ = request("DELETE", f"/api/import-consignments/{beta_cid}", token=tokens["alice"])
        status_check(suite19, "alice DELETE another tenant's consignment by id", s, 403)
        # Revising a GD from a sheet: the same bare-id shape, read and write.
        s, _ = request("GET", f"/api/import-consignments/{beta_cid}/sheet", token=tokens["alice"])
        status_check(suite19, "alice GET another tenant's GD as a sheet", s, 403)
        s, _ = request("POST", f"/api/import-consignments/{beta_cid}/revise/commit", token=tokens["alice"],
                       body={"lines": [], "reason": "x"})
        status_check(suite19, "alice revise another tenant's GD", s, 403)

        # Sanity: bob (has Beta access) reads the same row fine, proving the
        # 403s above are the tenant guard, not a broken route.
        s, body19 = request("GET", f"/api/import-consignments/{beta_cid}", token=tokens["bob"])
        check(suite19, "bob (Beta access) GET the same consignment fine",
              s == 200 and isinstance(body19, dict) and body19.get("id") == beta_cid,
              f"status {s}, body {body19}")

        # Correcting ONE line (2026-09-13) is the third bare-id route on this
        # controller and resolves its company the same way. The body carries a
        # line id too, but the tenant decision is made before it is read.
        line_body19 = {"quantity": 1, "assessedValue": 1, "customsDuty": 0, "acd": 0,
                       "regulatoryDuty": 0, "others": 0, "salesTaxRate": 18,
                       "astRate": 3, "incomeTaxRate": 6, "addOnProfit": 0}
        s, _ = request("PUT", f"/api/import-consignments/{beta_cid}/lines/1",
                       token=tokens["alice"], body=line_body19)
        status_check(suite19, "alice PUT a line of another tenant's consignment", s, 403)

        # An unknown id 404s rather than 403/500 -- same "don't confirm what
        # exists" shape every other id-based route in this file follows.
        s, _ = request("GET", "/api/import-consignments/999999999", token=admin)
        status_check(suite19, "admin GET an unknown consignment id", s, 404)
        s, _ = request("PUT", "/api/import-consignments/999999999/lines/1",
                       token=admin, body=line_body19)
        status_check(suite19, "admin PUT a line of an unknown consignment id", s, 404)

        request("DELETE", f"/api/import-consignments/{beta_cid}", token=admin)

# ── Suite 20: three routes that took a companyId and never checked it ──
# All three were live on 2026-09-14 and were found by signing in as a freshly
# created user and asking for another company's data. They are pinned here
# because the shapes recur: a query-string companyId (easy to forget, since
# [AuthorizeCompany] reads the route first), an id-only download whose company
# lives on the stored row, and a "reference data" lookup that is only reference
# data on the way OUT -- resolving it can spend the named company's FBR token.
print("\n  Suite 20 - companyId-bearing routes that had no guard")
suite20 = "unguarded companyId routes"

# The dashboard. Its own comment used to say it trusted an upstream guard, and
# there was none: this returned Beta's sales, its top clients BY NAME, its
# recent invoices and its stock to anyone holding dashboard.view.
s, body20 = request("GET", f"/api/dashboard/kpis?companyId={beta['id']}&period=all-time",
                    token=tokens["alice"])
status_check(suite20, "alice GET another tenant's dashboard KPIs", s, 403)

# Sanity, so the 403 above is the tenant guard and not a broken route.
s, body20 = request("GET", f"/api/dashboard/kpis?companyId={beta['id']}&period=all-time",
                    token=tokens["bob"])
check(suite20, "bob (Beta access) reads the same dashboard fine",
      s == 200 and isinstance(body20, dict) and body20.get("companyId") == beta["id"],
      f"status {s}")

# The PO import archive. The list ignored access entirely and the download took
# a document id and no company at all -- and these are customers' own purchase
# orders. The download answers 404 rather than 403 on purpose: a distinct
# answer for "exists but not yours" enumerates other tenants' uploads.
s, arch20 = request("GET", f"/api/poimport/archives?companyId={beta['id']}&page=1&pageSize=5",
                    token=tokens["alice"])
check(suite20, "alice sees no PO archive rows for another tenant",
      s in (401, 403) or not (arch20 or {}).get("rows"),
      f"status {s}, rows {(arch20 or {}).get('rows')}")
s, _ = request("GET", "/api/poimport/archives/999999999/file", token=tokens["alice"])
status_check(suite20, "alice downloads an unknown archive file", s, 404)
s, _ = request("GET", f"/api/poimport/archives?companyId={beta['id']}&page=1&pageSize=5", token=tokens["alice"])
status_check(suite20, "alice lists another tenant's PO archive by companyId", s, 403)

# PO parsing and format fingerprinting. The company chooses whose saved formats are
# matched, and the match comes back with its company and customer, so a missing
# company used to mean "every tenant's formats".
s, _ = request("POST", f"/api/poimport/parse-text?companyId={beta['id']}", token=tokens["alice"], body={"text": "PO 1\nItem 2 Pcs"})
status_check(suite20, "alice parses PO text against another tenant's formats", s, 403)
s, b20 = request("POST", "/api/poimport/parse-text", token=tokens["alice"], body={"text": "PO 1\nItem 2 Pcs"})
check(suite20, "parsing PO text without a company is refused, not run over every tenant",
      s == 400 and "company" in json.dumps(b20).lower(), f"status {s} {b20}")
s, _ = upload_file(f"/api/poimport/parse-pdf?companyId={beta['id']}", tokens["alice"], "po.pdf", b"%PDF-1.4\n%%EOF\n", "application/pdf")
status_check(suite20, "alice parses a PO PDF against another tenant's formats", s, 403)
s, b20 = upload_file("/api/poimport/parse-pdf", tokens["alice"], "po.pdf", b"%PDF-1.4\n%%EOF\n", "application/pdf")
check(suite20, "parsing a PO PDF without a company is refused", s == 400 and "company" in json.dumps(b20).lower(), f"status {s} {b20}")
s, _ = upload_file(f"/api/poformats/fingerprint-pdf?companyId={beta['id']}", tokens["alice"], "po.pdf", b"%PDF-1.4\n%%EOF\n", "application/pdf")
status_check(suite20, "alice fingerprints a sample against another tenant's formats", s, 403)
s, b20 = upload_file("/api/poformats/fingerprint-pdf", tokens["alice"], "po.pdf", b"%PDF-1.4\n%%EOF\n", "application/pdf")
check(suite20, "fingerprinting a sample without a company is refused", s == 400 and "company" in json.dumps(b20).lower(), f"status {s} {b20}")
s, _ = request("POST", f"/api/poimport/parse-text?companyId={beta['id']}", token=tokens["bob"], body={"text": "PO 1\nItem 2 Pcs"})
check(suite20, "bob (Beta access) reaches the same parse route, so the 403 above is the tenant guard", s not in (401, 403), f"status {s}")

# The two HS hint lookups. The ANSWER is tariff reference data, but resolving it
# can fall back to that company's own FBR token (audit H-9).
for route20 in ("uoms-for-hs", "fbr-hints"):
    s, _ = request("GET", f"/api/itemtypes/{route20}?companyId={beta['id']}&hsCode=8481.8090",
                   token=tokens["alice"])
    status_check(suite20, f"alice calls {route20} against another tenant", s, 403)


# ── Suite 21: the 2026-10-03 audit -- shared catalog writes, body companyId,
# global lookups and installation-wide screens ──
# Each case was a live leak found by reading the code: a route that trusted a
# companyId in the BODY, a shared catalog row any tenant could rename (and the
# rename rewrote the other tenant's unfiled bill lines), lookups that answered
# from every tenant's data, and screens a role editor could open to everyone.
# Half of these are POSITIVE checks on purpose -- a guard that hid everything
# would pass the negative half just as well.
print("\n  Suite 21 - 2026-10-03 audit fixes")
suite21 = "2026-10-03 audit fixes"

# 1. Tax-claim summary took its company from the body and checked nothing.
claim_body = {"companyId": beta["id"], "billDate": "2026-10-01", "billGstRate": 18,
              "billRows": [{"hsCode": "8481.1000", "itemTypeName": "probe", "qty": 1, "value": 1}]}
s, _ = request("POST", "/api/tax-claim/claim-summary", token=tokens["alice"], body=claim_body)
status_check(suite21, "alice reads another tenant's tax-claim summary", s, 403)
s, _ = request("POST", "/api/tax-claim/claim-summary", token=tokens["bob"], body=claim_body)
status_check(suite21, "bob (Beta access) reads Beta's tax-claim summary", s, 200)

# 2. Item types: Beta's own item is invisible and unchangeable to Alpha.
beta_item_name = f"ISO21 BETA {uuid.uuid4().hex[:6]}"
s, beta_item = request("POST", f"/api/itemtypes?companyId={beta['id']}", token=tokens["bob"],
                       body={"name": beta_item_name, "uom": "Numbers, pieces, units", "isFavorite": True})
check(suite21, "bob creates a Beta item", s in (200, 201), f"http {s}: {beta_item}")
if s in (200, 201):
    bid21 = beta_item["id"]
    s, _ = request("GET", f"/api/itemtypes/{bid21}", token=tokens["alice"])
    status_check(suite21, "alice GET Beta's item by id", s, 404)
    edit21 = dict(beta_item); edit21["name"] = beta_item_name + " RENAMED"
    s, _ = request("PUT", f"/api/itemtypes/{bid21}?companyId={alpha['id']}", token=tokens["alice"], body=edit21)
    status_check(suite21, "alice renames Beta's item (and would pull it into Alpha)", s, 404)
    s, _ = request("DELETE", f"/api/itemtypes/{bid21}", token=tokens["alice"])
    status_check(suite21, "alice deletes Beta's item", s, 404)
    s, _ = request("POST", f"/api/stock/company/{alpha['id']}/itemtype-policy", token=tokens["alice"],
                   body={"itemTypeId": bid21, "mode": 1})
    status_check(suite21, "alice registers Beta's item into Alpha via itemtype-policy", s, 404)
    s, got21 = request("GET", f"/api/itemtypes/{bid21}", token=tokens["bob"])
    check(suite21, "bob still reads his own item by id, unrenamed",
          s == 200 and (got21 or {}).get("name") == beta_item_name, f"status {s}, name {(got21 or {}).get('name')}")

    # A SHARED item: carol (Alpha + Beta) brings Beta's item into Alpha. Alice
    # can now see it, but renaming it would change Beta's books, so she is
    # refused; carol, who reaches every company holding it, is not.
    s, _ = request("PUT", f"/api/itemtypes/{bid21}?companyId={alpha['id']}", token=tokens["carol"], body=dict(beta_item))
    check(suite21, "carol (Alpha + Beta) registers the item into Alpha", s == 200, f"http {s}")
    s, _ = request("GET", f"/api/itemtypes/{bid21}", token=tokens["alice"])
    status_check(suite21, "alice now sees the shared item", s, 200)
    s, body21 = request("PUT", f"/api/itemtypes/{bid21}", token=tokens["alice"], body=edit21)
    status_check(suite21, "alice renames an item Beta also holds", s, 400)
    s, _ = request("DELETE", f"/api/itemtypes/{bid21}", token=tokens["alice"])
    status_check(suite21, "alice deletes an item Beta also holds", s, 400)
    s, _ = request("PUT", f"/api/itemtypes/{bid21}", token=tokens["carol"], body=dict(beta_item))
    status_check(suite21, "carol, who reaches every holder, may still save it", s, 200)

    # 3. Description lookup: Beta's wording never reaches Alpha.
    s, look_a = request("GET", "/api/lookup/items?query=" + urllib.parse.quote(beta_item_name), token=tokens["alice"])
    check(suite21, "alice's description lookup does not offer Beta-only wording",
          s == 200 and not any(beta_item_name in (r.get("name") or "") for r in (look_a or [])),
          f"LEAK: {[(r or {}).get('name') for r in (look_a or [])]}")
    s, look_adm = request("GET", "/api/lookup/items?query=" + urllib.parse.quote(beta_item_name), token=admin)
    if any(beta_item_name in (r.get("name") or "") for r in (look_adm or [])):
        s, look_b = request("GET", "/api/lookup/items?query=" + urllib.parse.quote(beta_item_name), token=tokens["bob"])
        check(suite21, "bob's lookup still offers Beta's own wording",
              s == 200 and any(beta_item_name in (r.get("name") or "") for r in (look_b or [])),
              "scoping hid a description from its own company")

# 4. Audit logs: a non-seed user sees only rows for companies they can reach.
s, logs21 = request("GET", "/api/auditlogs?pageSize=200", token=tokens["alice"])
foreign = [r for r in ((logs21 or {}).get("items") or []) if r.get("companyId") not in (alpha["id"],)]
check(suite21, "alice's audit log holds only Alpha rows", s == 200 and not foreign,
      f"status {s}; foreign rows {[(r.get('id'), r.get('companyId')) for r in foreign[:5]]}")
s, logs_adm = request("GET", "/api/auditlogs?pageSize=5", token=admin)
check(suite21, "the seed admin still reads the installation log", s == 200 and (logs_adm or {}).get("totalCount", 0) > 0,
      f"status {s}")

# 5. Parser feedback (customers' PO PDFs).
s, fb21 = request("GET", "/api/import-feedback/incorrect?pageSize=200", token=tokens["alice"])
foreign_fb = [r for r in ((fb21 or {}).get("rows") or []) if r.get("companyId") != alpha["id"]]
check(suite21, "alice's parser feedback holds only Alpha rows", s == 200 and not foreign_fb,
      f"status {s}; foreign {[(r.get('id'), r.get('companyId')) for r in foreign_fb[:5]]}")

# 5b. Reconcile to my stock sheet: plan and apply are company-scoped.
recon_body = {"asOf": "2026-09-30", "rows": [{"sourceRow": 1, "itemNameOnSheet": "probe", "hsCode": "8481.1000",
              "lotRef": "GD-X", "balanceQuantity": 1, "balanceValueExcludingTax": 1, "balanceSalesTaxRate": 18}]}
for route in ("plan", "apply"):
    s, _ = request("POST", f"/api/stock/company/{beta['id']}/reconcile/{route}", token=tokens["alice"], body=recon_body)
    status_check(suite21, f"alice reconciles Beta's stock ({route})", s, 403)

# 5c. Split a merged item: reading lines and moving them are company-scoped.
s, _ = request("GET", f"/api/stock/company/{beta['id']}/split/lines?itemTypeId=1", token=tokens["alice"])
status_check(suite21, "alice lists Beta's split lines", s, 403)
s, _ = request("GET", f"/api/stock/company/{beta['id']}/split/candidates", token=tokens["alice"])
status_check(suite21, "alice lists Beta's items holding several products", s, 403)
s, _ = request("GET", f"/api/invoices/company/{beta['id']}/line-goods?itemTypeId=1&description=probe", token=tokens["alice"])
status_check(suite21, "alice checks a line's goods against Beta's items", s, 403)
s, _ = request("POST", f"/api/stock/company/{beta['id']}/split", token=tokens["alice"],
               body={"sourceItemTypeId": 1, "poolKeys": ["x"], "newItemName": "probe"})
status_check(suite21, "alice splits a Beta item", s, 403)

# 5d. Import Tax Desk (2026-10-05): every read is company-scoped.
for path in ("import-tax/company/{id}/gd-register", "import-tax/company/{id}/gd-register/excel",
             "import-tax/company/{id}/input-tax", "import-tax/company/{id}/input-tax/excel",
             "stock/company/{id}/tie-out?month=2026-09"):
    s, _ = request("GET", "/api/" + path.format(id=beta["id"]), token=tokens["alice"])
    status_check(suite21, f"alice reads Beta's {path.split('/')[2].split('?')[0]}", s, 403)
s, _ = request("POST", f"/api/accounting/gl/company/{beta['id']}/repost-arrivals", token=tokens["alice"])
status_check(suite21, "alice re-posts Beta's arrival GDs", s, 403)
s, _ = request("GET", f"/api/import-tax/company/{beta['id']}/gd-register", token=tokens["bob"])
status_check(suite21, "bob reads Beta's own GD register", s, 200)

# 5e. Letters of credit and GD charges (2026-10-05). The by-id routes resolve
# the company from the stored row, never the request.
s, _ = request("GET", f"/api/import-lcs/company/{beta['id']}", token=tokens["alice"])
status_check(suite21, "alice lists Beta's letters of credit", s, 403)
s, _ = request("POST", f"/api/import-lcs/company/{beta['id']}", token=tokens["alice"],
               body={"lcNumber": "PROBE-LC", "openedOn": "2026-09-01"})
status_check(suite21, "alice records an LC on Beta", s, 403)
s, beta_lc = request("POST", f"/api/import-lcs/company/{beta['id']}", token=admin,
                     body={"lcNumber": f"TI-LC-{uuid.uuid4().hex[:8]}", "openedOn": "2026-09-01"})
if s == 200 and isinstance(beta_lc, dict):
    s, _ = request("PUT", f"/api/import-lcs/{beta_lc['id']}", token=tokens["alice"],
                   body={"lcNumber": "HIJACK", "openedOn": "2026-09-01"})
    status_check(suite21, "alice edits Beta's LC by id", s, 403)
    s, _ = request("DELETE", f"/api/import-lcs/{beta_lc['id']}", token=tokens["alice"])
    status_check(suite21, "alice deletes Beta's LC by id", s, 403)
    s, lcs = request("GET", f"/api/import-lcs/company/{beta['id']}", token=tokens["bob"])
    check(suite21, "bob lists Beta's own LCs",
          s == 200 and any(x.get("id") == beta_lc["id"] for x in (lcs or [])), f"status {s}")
    request("DELETE", f"/api/import-lcs/{beta_lc['id']}", token=admin)
else:
    check(suite21, "a Beta LC to probe", False, f"status {s}")
for method in ("GET", "POST"):
    s, _ = request(method, "/api/import-consignments/999999999/charges", token=tokens["alice"],
                   body={"kind": "freight", "amount": 1} if method == "POST" else None)
    status_check(suite21, f"alice {method} charges on an unknown GD", s, 404)

# 6. A PO format by id answers 404 to a tenant that cannot reach its company.
s, fmts = request("GET", f"/api/poformats?companyId={beta['id']}", token=admin)
beta_fmt = next((f for f in (fmts or []) if f.get("companyId") == beta["id"]), None)
if beta_fmt is None:
    check(suite21, "a Beta PO format available to probe", True, "skipped -- none on this installation")
else:
    s, _ = request("GET", f"/api/poformats/{beta_fmt['id']}", token=tokens["alice"])
    status_check(suite21, "alice GET Beta's PO format by id", s, 404)


# ── Suite 22: recording a bill as filed manually at FBR (2026-10-17) ──
# The reset-submission valve gained a "recordManual" mode. It marks a bill
# Submitted without an IRN, so it must stay behind the tenant guard: a
# caller who cannot reach the bill's company never gets to mark it filed.
suite22 = "FBR recordManual tenant guard"
s, m_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta Manual Filing Client", "registrationType": "Unregistered"})
# Same seeding as suite 13: a bill line needs an item type (Beta tracks no stock).
s, m_bill = request("POST", "/api/invoices/standalone", token=admin, body={
    "companyId": beta["id"], "clientId": (m_client or {}).get("id"), "date": "2026-08-24", "gstRate": 18,
    "items": [{"description": "Manual filing probe", "quantity": 1, "uom": "Numbers, pieces, units", "unitPrice": 100,
               "itemTypeId": alloc_item_type_id}]})
if s in (200, 201) and isinstance(m_bill, dict):
    manual = {"mode": "recordManual", "manualFbrInvoiceNumber": "TI-M-1", "reason": "tenant isolation probe"}
    s, _ = request("POST", f"/api/fbr/{m_bill['id']}/reset-submission", token=tokens["alice"], body=manual)
    status_check(suite22, "alice records Beta's bill as filed manually", s, 403)
    s, got = request("GET", f"/api/invoices/{m_bill['id']}", token=admin)
    check(suite22, "Beta's bill untouched by the refused call",
          isinstance(got, dict) and got.get("fbrStatus") != "Submitted" and not got.get("fbrFiledManually"), str(got)[:120])
    s, _ = request("POST", f"/api/fbr/{m_bill['id']}/reset-submission", token=tokens["bob"], body=manual)
    status_check(suite22, "bob records his own company's bill as filed manually", s, 200)
    s, got = request("GET", f"/api/invoices/{m_bill['id']}", token=tokens["bob"])
    check(suite22, "it reads Submitted, filed manually, no IRN, still editable",
          isinstance(got, dict) and got.get("fbrStatus") == "Submitted" and got.get("fbrFiledManually")
          and not got.get("fbrIRN") and got.get("fbrInvoiceNumber") == "TI-M-1" and got.get("isEditable"), str(got)[:160])
    s, _ = request("POST", f"/api/fbr/{m_bill['id']}/reset-submission", token=tokens["bob"], body=manual)
    status_check(suite22, "recording it a second time is refused", s, 400)
    s, sub = request("POST", f"/api/fbr/{m_bill['id']}/submit", token=tokens["bob"], body={})
    check(suite22, "submitting it to FBR is refused before any POST",
          isinstance(sub, dict) and sub.get("success") is False and "filed manually" in (sub.get("errorMessage") or ""), str(sub)[:160])
    # Re-open it so the bill (and with it Beta) can be deleted in cleanup.
    request("POST", f"/api/fbr/{m_bill['id']}/reset-submission", token=admin,
            body={"mode": "retry", "reason": "tenant isolation cleanup"})
    request("DELETE", f"/api/invoices/{m_bill['id']}", token=admin)
else:
    check(suite22, "a Beta bill to probe", False, f"status {s} {str(m_bill)[:120]}")
if isinstance(m_client, dict) and m_client.get("id"):
    request("DELETE", f"/api/clients/{m_client['id']}", token=admin)


# ── Suite 23: the receipt form's bill list (2026-10-18) ──
# GET /invoices/company/{id}/for-receipt opens a client's bills to the receipt
# audience (no Bills-screen key needed). The company is still asserted.
suite23 = "receipt-form bill list tenant guard"
s, _ = request("GET", f"/api/invoices/company/{beta['id']}/for-receipt?clientId=1", token=tokens["alice"])
status_check(suite23, "alice lists Beta's bills for a receipt", s, 403)
s, _ = request("GET", f"/api/invoices/company/{beta['id']}/for-receipt?clientId=1", token=tokens["bob"])
status_check(suite23, "bob lists his own company's bills for a receipt", s, 200)


# ── Suite 24: endpoints opened to a form's audience (2026-10-18) ──
# Each was widened so a role that can open a form can fill it (purchase-bill,
# challan and bill pickers, bank & cash, stock items, tax-rate hints, import
# layouts). Widening the permission must not widen the company.
suite24 = "form-audience endpoints tenant guard"
for path in [
    f"/api/purchasebills/company/{beta['id']}/paged",
    f"/api/deliverychallans/company/{beta['id']}",
    f"/api/invoices/company/{beta['id']}",
    f"/api/invoices/company/{beta['id']}/imported-tax-rates?billRate=18",
    f"/api/invoices/company/{beta['id']}/imported-tax-rates/items?rate=18",
    f"/api/invoices/company/{beta['id']}/scenario-rates?scenario=SN005",
    f"/api/invoices/company/{beta['id']}/scenario-sro?scenario=SN005&rate=10",
    f"/api/stock/company/{beta['id']}/onhand",
    f"/api/stock/company/{beta['id']}/tracked-itemtypes",
    f"/api/accounts/company/{beta['id']}/bank-cash",
    f"/api/import-profiles?companyId={beta['id']}",
]:
    s, _ = request("GET", path, token=tokens["alice"])
    status_check(suite24, f"alice GET {path.split('?')[0]}", s, 403)


# ── Suite 25: dashboard breakdown (2026-10-18) ──
# The drill-down names customers and invoices. A foreign companyId is 403; a
# group key naming another company's client is answered with no rows, because
# every level-2 query is filtered by the route's company.
suite25 = "dashboard breakdown tenant guard"
s, d_client = request("POST", "/api/clients", token=admin, body={
    "companyId": beta["id"], "name": "Beta Dashboard Client", "registrationType": "Unregistered"})
s, d_bill = request("POST", "/api/invoices/standalone", token=admin, body={
    "companyId": beta["id"], "clientId": (d_client or {}).get("id"), "date": "2026-08-24", "gstRate": 18,
    "items": [{"description": "Dashboard probe", "quantity": 1, "uom": "Numbers, pieces, units", "unitPrice": 100,
               "itemTypeId": alloc_item_type_id}]})
check(suite25, "setup: a Beta bill to drill into", s in (200, 201) and isinstance(d_bill, dict), f"status {s} {str(d_bill)[:120]}")
bc = (d_client or {}).get("id")
for kind in ("sales", "receivables", "tax-payable"):
    s, _ = request("GET", f"/api/dashboard/breakdown?companyId={beta['id']}&kind={kind}&period=all-time", token=tokens["alice"])
    status_check(suite25, f"alice drills Beta's {kind}", s, 403)
for kind, key in (("receivables", f"c:{bc}"), ("sales", f"c:-{bc}")):
    s, body = request("GET", f"/api/dashboard/breakdown?companyId={alpha['id']}&kind={kind}&period=all-time&groupKey={key}",
                      token=tokens["alice"])
    check(suite25, f"alice: Beta's client as a {kind} group under Alpha has no rows",
          s == 200 and isinstance(body, dict) and body.get("rows") == [], f"status {s} {str(body)[:120]}")
s, body = request("GET", f"/api/dashboard/breakdown?companyId={beta['id']}&kind=receivables&period=all-time&groupKey=c:{bc}",
                  token=tokens["bob"])
check(suite25, "bob: the same group under Beta lists the bill",
      s == 200 and isinstance(body, dict) and any(r.get("invoiceId") == (d_bill or {}).get("id") for r in body.get("rows", [])),
      f"status {s} {str(body)[:160]}")
if isinstance(d_bill, dict) and d_bill.get("id"):
    request("DELETE", f"/api/invoices/{d_bill['id']}", token=admin)
if bc:
    request("DELETE", f"/api/clients/{bc}", token=admin)


# ── Cleanup (test fails → keep rows for inspection) ──────────
print("\n=== Results ===")
fails = [r for r in results if not r[2].startswith(PASS)]
by_suite: dict[str, list] = {}
for s, n, r in results:
    by_suite.setdefault(s, []).append((n, r))
for suite, items in by_suite.items():
    p = sum(1 for _, r in items if r.startswith(PASS))
    f = len(items) - p
    icon = "[OK]" if f == 0 else "[FAIL]"
    print(f"  {icon} {suite}: {p}/{len(items)} passed")
    if f:
        for n, r in items:
            if not r.startswith(PASS):
                print(f"      - {n}: {r}")

if fails:
    print(f"\n[FAIL]  {len(fails)} failure(s). Test rows kept for inspection.")
    sys.exit(1)

print("\n[OK]  All checks passed. Cleaning up test rows...")
for u in test_users:
    request("DELETE", f"/api/users/{u['id']}", token=admin)
for c in test_companies:
    request("DELETE", f"/api/companies/{c['id']}", token=admin)
print("Done.")
