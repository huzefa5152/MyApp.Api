# MyApp.Api — Claude Code session standards

You are working on **MyApp.Api**, an FBR Digital Invoicing ERP for Pakistani
wholesalers. Three production lines run live on MonsterASP (see
Environments below); the codebase is being evolved into a multi-tenant SaaS.

**This file is the single source of truth that every Claude session must
follow.** It is auto-loaded into every conversation — read it once and
treat the rules as non-negotiable unless the user explicitly overrides
them in their message.

**Architecture and engineering standards: read `docs/ENGINEERING_STANDARDS.md` before any change.** It maps this line's architecture (authorization, tenancy and the seed admin, the UI design system, backend layers, configuration and workflows) and names the existing mechanism to reuse. Where it and this file disagree, correct the standards file in the same commit as the change.

---

## INVARIANT — tenant and assigned-company isolation is never violated

**Non-negotiable, permanent, and above every other rule in this file.** It
binds the `TraderFbrInvoicingSystem` branch and every branch derived from it,
and every Claude session, bug fix, refactor, migration, integration and new
feature on them. No user instruction to "just make it work" overrides it; if a
request conflicts with it, say so, explain the conflict, and propose a
compliant implementation. **Never implement an access bypass.**

**The rule.** An authenticated user may access only the companies assigned to
them (`UserCompanies`) and the data belonging to those companies, and only
within the permissions their roles grant. Company assignment is not a
permission grant, and a permission is not a company grant: both must hold.

**What it requires, everywhere:**

- **Server-side authorization on every read and every write**: APIs, MCP tools
  and resources, background jobs, reports, exports, search, dashboards,
  pickers, attachments, print/bulk downloads and the Email Workspace. Hiding a
  link, a button or a row in the UI is never the control.
- **Identity and scope come from trusted authentication and server-side
  assignments only.** A company id, tenant id, user id, header (including
  `X-Company-Id`), query parameter, request body field or MCP argument is a
  REQUEST, never proof of access: assert it (`ICompanyAccessGuard.AssertAccessAsync`)
  or intersect it with `GetAccessibleCompanyIdsAsync`.
- **Validate company access AND record ownership.** A record reached by id —
  guessed, nested under another resource, inside a bulk request, or through a
  direct URL — is loaded and its STORED `CompanyId` asserted, and every linked
  record must belong to the same company. A body's `CompanyId` can be forged.
- **Isolation covers everything that carries tenant data**: email accounts,
  messages, attachments and credentials; caches; files on disk; notifications;
  queued and asynchronous work. Each stays bound to its owning tenant, company
  and user permissions, and a job runs with the scope of whoever caused it —
  never with the installation's.
- **Fail closed.** When scope is missing, invalid, ambiguous or unauthorized,
  deny. Never fall back to "all companies", the first company, or unfiltered
  data. The one non-ambiguous case: a caller assigned exactly ONE company may
  have it implied (the private-catalog contract); with two or more, a request
  that names none is refused.
- **Isolation survives time**: session changes, company switching, assignment
  revocation (a revoked company is unreachable on the next request), caching
  and asynchronous processing. Re-check at the point of use, not only when the
  work was queued.
- **Never bypass authorization** to fix a bug, simplify an implementation,
  improve performance or make a test pass. A test that only passes without the
  guard is reporting the bug.

**Exceptions exist only where verified in code and written down here.**
Never infer unrestricted access from a role NAME. As verified on 2026-10-10:

| Who | What the code actually grants | Where |
|---|---|---|
| **Seed admin** — the single user whose id equals `AppSettings:SeedAdminUserId` (default `1`); an id comparison, not a role | Every company, and every permission key. The two MCP keys (`mcp.access.use` / `mcp.write.use`) are not short-circuited: they follow the account's MCP access policy, which can switch them off. Only this account may pick **All companies** on an MCP token. Unscoped audit log (passes `null`). Installation-wide tables (`[SeedAdminOnly]`), including the shared starter templates (HTTP `[SeedAdminOnly]` + `StarterTemplateService`; MCP `prepare_starter_template` is seed-admin-only at prepare and at commit). | `CompanyAccessGuard.HasAccessAsync` / `GetAccessibleCompanyIdsAsync`, `PermissionService.HasPermissionAsync` / `GetUserPermissionsAsync`, `docs/MCP_AGENT_ACCESS.md` |
| **Administrator / Tenant Administrator roles** | **No isolation exception at all.** They reach only their assigned companies and can grant only keys they hold (`RolesController.GrantableKeysAsync`). | see "Tenant administrators" below |
| **Customer portal** (anonymous) | Not an authenticated user: scope is the resolved portal token, and every query filters on both its CompanyId and ClientId. Never synthesise a user id to reuse a guard. | `PublicCustomerPortalController`, `[ResolvePortal]` |

Adding, widening or relying on an exception means changing this table in the
same commit, with the code reference, and the maintainer's agreement first.

**Before changing code**, name the authorization boundaries the change
touches (which companies, which records, which callers, which paths — HTTP,
MCP, jobs, exports). **Before calling work complete**, verify both permitted
access AND attempted cross-company / cross-tenant access — reads and writes,
on every affected API and MCP path — and add or update a meaningful regression
case (`scripts/test_tenant_isolation.py`, `scripts/test_tenant_leak_sweep.py`,
`scripts/test_admin_scope_isolation.py`, `scripts/test_mcp_isolation.py`, and
`python scripts/verify_tenant_scope.py` for new company-scoped actions).

**Writing this rule down is not an audit.** It does not mean the application
has been reviewed or is free of leaks; treat every existing path as unverified
until a test proves it.

## Environments — READ `docs/ENVIRONMENTS.md` BEFORE TOUCHING ANYTHING

There are **three live production installations** on MonsterASP, not one
product with three stages. Each has its own live database, its own deploy
workflow and its own long-lived branch. `master` was the first installation
and is **retired**: it gets no work, no ports and no pushes.

| Branch | Role | Local database |
|---|---|---|
| `master` | **Retired** — history only; never commit, port to or push it (a push would still fire `deploy.yml`) | `MyApp_Master_Local` |
| `customize-solution-for-other` | Production #2 (`deploy-other.yml`) | `MyApp_Customize_Local` |
| `feat/importer-ledger-receipts` | Production #3 (`deploy-importer.yml`) | `MyApp_Importer_Local` |
| `TraderFbrInvoicingSystem` | Production #4 (`deploy-trader.yml`) | `MyApp_Trader_Local` |

**One worktree per line, and work only there** (maintainer, 2026-12-27). The
three folders sit side by side, each always on its own branch:

| Work about | Folder | Branch |
|---|---|---|
| Importer | `MyApp.Api` | `feat/importer-ledger-receipts` |
| Trader | `MyApp.Api-trader` | `TraderFbrInvoicingSystem` |
| Customize | `MyApp.Api-customize` | `customize-solution-for-other` |

- Decide which line the request is about, go to that folder, and read the
  `CLAUDE.md` there: the three differ. If the line is not clear, ask.
- Commit on the line's own branch. **Never create a worktree or a branch, and
  never switch a folder to another branch, without asking first.** That includes
  isolated-worktree sessions and agents.
- Another session may be working in the same folder. Look at `git status` first,
  leave changes that are not yours alone, and commit explicit paths only.

**These are the only valid branches.** Never delete a branch with unique commits.

**Never merge one production line into another.** They have deliberately
diverged (site shape, dozens of migrations). A change asked for on one branch
stays there unless the maintainer asks for a port. Security fixes usually
should reach all three live lines — but each port is a deliberate, reviewed
act. Nothing is ported to `master`.

**The branch picks the database by itself.** `Helpers/LocalDevDatabase.cs`
reads `.git/HEAD` at startup and looks the branch up in `local.databases.json`.
Checking out a branch is the whole switch — never edit a connection string to
change environment. Startup prints the database it chose; check that line.

**Local runs never touch a production server.** `Helpers/DevelopmentSqlGuard.cs`
refuses to start a Development process pointed at anything but this machine.
Production databases are **READ-ONLY**, queried from a SQL client for
investigation only — never `INSERT` / `UPDATE` / `DELETE` / `MERGE` /
`TRUNCATE` / `ALTER` / `DROP` / `CREATE` / migrations without a written
override from the maintainer.

---

## Stack & layout

- Backend: **.NET 9**, **EF Core 9**, **SQL Server**, Serilog
- Frontend: **React 19** + **Vite**, served as static files from `wwwroot/`
- Tenant isolation: `Company.IsTenantIsolated` + `UserCompany` join table
- RBAC: `Helpers/PermissionCatalog.cs` is the catalog of every permission key
- FBR integration: `Services/Implementations/FbrService.cs` (PRAL HTTP client)

Key directories:
```
Controllers/                 HTTP layer
Services/Implementations/    Business logic
Repositories/Implementations/EF Core data access
Models/                      EF entities
DTOs/                        Wire shapes
Helpers/                     Cross-cutting helpers (Permission, Pagination, ImageUpload, …)
Middleware/                  GlobalException, CorrelationId
Migrations/                  EF migrations
myapp-frontend/src/          React app
scripts/                     Python verification / test scripts
data/keys/                   ASP.NET DataProtection key ring (gitignored, must persist in prod)
```

---

## Running locally

```bash
# Backend (Development env loads appsettings.Development.json → Jwt:Key)
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls "http://localhost:5134"

# Frontend dev server (hot reload, separate port)
cd myapp-frontend && npm run dev

# Frontend production-style (serve from backend at :5134)
cd myapp-frontend && npm run build
# then copy myapp-frontend/dist/* → wwwroot/  (powershell snippet in this repo's history)
```

**Operator rules (do NOT violate without explicit say-so):**
- Never auto-restart the backend
- Never auto-commit
- Never auto-push (any branch)
- Frontend rebuild (`npm run build` + copy dist→wwwroot) IS fine to run automatically after frontend source edits

---

## Coding standards (every PR must follow)

### 1. Tenant isolation — MANDATORY

Every endpoint that accepts a `companyId` (route, query, form, body) **must** assert access:

```csharp
await _access.AssertAccessAsync(CurrentUserId, companyId);   // throws → 403
```

For "list across companies" endpoints, scope to the caller's accessible set:

```csharp
var allowed = await _access.GetAccessibleCompanyIdsAsync(CurrentUserId);
var rows = await _service.GetAllAsync();
return Ok(rows.Where(r => allowed.Contains(r.CompanyId)));
```

**Never trust `dto.CompanyId` directly.** For updates, load the existing entity
and assert against its stored `CompanyId` — body fields can be forged.

### 2. Permissions — MANDATORY

Every controller action **must** have `[HasPermission("module.page.action")]`
(read endpoints included — least-privilege). New permission keys go in
`Helpers/PermissionCatalog.cs`. The seeder upserts the catalog on startup;
admins **cannot** invent keys through the UI.

Frontend:

```jsx
import { usePermissions, Can } from "../contexts/PermissionsContext";
const { has } = usePermissions();
{has("invoices.list.view") && <Link to="/invoices">Open</Link>}
// or declaratively:
<Can permission="users.manage.create"><button>New user</button></Can>
```

Action buttons that the user can't activate **must not render**. Don't show a
button that 403s on click.

### 3. Responsive UI — MANDATORY on every screen

**Every new feature screen, form, modal, table and list MUST be designed for
all three breakpoints and give the best UX for the flow on each — this is a
hard standard, not a nice-to-have.** Full patterns + recipes live in
`RESPONSIVE_UI_GUIDE.md` (read it before building any UI). The essentials:

- Test at **375px** (phone), **768px** (tablet), **1280px** (desktop). **No horizontal page scroll on a phone**, ever.
- Grids: `gridTemplateColumns: "repeat(auto-fit, minmax(min(220px, 100%), 1fr))"` — collapses to one column on phones with no media queries. NEVER hardcode `"1fr 1fr 1fr"` on a form grid.
- **Line-item entry** → use the shared **`Components/LineItemsEditor.jsx`** (responsive table/cards + desktop keyboard quick-add) for any new quote/order/challan-style grid. For FBR/complex tables that can't adopt it, render a responsive branch `{isNarrow ? <stacked cards> : <existing table>}` (breakpoint 760px, `resize` listener) — reuse the existing cells/handlers, change no logic, keep the desktop `<table>` intact. Wide tables (`overflowX:auto` + `minWidth`) are a phone anti-pattern — give them a card view.
- **Modals** → use the shared `formStyles` from `theme.js` (backdrop `position:fixed; inset:0; display:flex; overflowY:auto; padding`; modal `maxHeight:96vh`; body `overflowY:auto; flex:1`). This never clips. **Never** use `display:grid; placeItems:center` with no `overflowY` on an overlay — a card taller than the viewport gets its top clipped unreachable (CorrectionWizard bug, 2026-07-27).
- **Icon buttons**: `display:grid; placeItems:center; padding:0; boxShadow:none` — the `padding:0`/`boxShadow:none` override the global `button` rule in index.css that otherwise off-centres the glyph and adds a shadow. Tap targets ≥ 44×44 px.
- Long names: `display: "-webkit-box"; WebkitLineClamp: 2; WebkitBoxOrient: "vertical"` — DO NOT use `whiteSpace: "nowrap"` + `textOverflow: "ellipsis"` on user-supplied strings (it collapsed "MEKO FABRICS" and "MEKO DENIM" into identical-looking rows, see dashboard incident 2026-05-13).
- Picker dropdowns: full-width on phone (`flex: 1`), capped on desktop (`maxWidth: 260`).
- **Verify** every UI change at 375/768/1280 (browser or `resize_window`) before calling it done — compile ≠ verified.

### 3a. Formatting and clean code — MANDATORY on every change (2026-11-03)

Every agent, every production line, every fix and every feature. The rules live
in config files in the repository, so nobody formats by taste.

- **Frontend and Node scripts (JS, JSX, TS, CSS, JSON): Prettier.** The config
  is `.prettierrc.json` at the repository root: print width 100, double quotes,
  semicolons, and `embeddedLanguageFormatting: "off"` so template strings that
  build print HTML are never rewritten. `.prettierignore` keeps out generated
  files, `public/` and every `.html` file, because printed and served HTML keeps
  its whitespace. From `myapp-frontend`: `npm run format` writes and
  `npm run format:check` checks.
- **C#: `dotnet format whitespace`, driven by `.editorconfig`.** `Migrations/`
  stays as EF generated it:
  `dotnet format whitespace --folder --exclude Migrations bin obj node_modules myapp-frontend wwwroot`
  (add `--include <files>` to format only what you changed).
- **Format the files you changed before every commit.** On a line that has had
  its one-time reformat (`TraderFbrInvoicingSystem`, 2026-11-03),
  `npm run format:check` must pass in full. On a line that has not, format only
  the files you change, and do it in **its own commit first** ("Format X with
  Prettier"), then make the change. A reformat mixed into a fix hides the fix
  from review.
- **A formatting-only commit must not change behaviour, and that is checked,
  not assumed.** The API must compile to a byte-identical DLL
  (`dotnet build -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=none -p:Deterministic=true`,
  before and after, each from a clean checkout). Each frontend file must minify
  to the same output with esbuild. Checks that read source as text
  (`scripts/test_route_permissions.mjs`, `scripts/verify_tenant_scope.py`) must
  report the same counts before and after.
- **Do not change `.prettierrc.json` or `.editorconfig`** without the
  maintainer's agreement. One changed option rewrites every file on every line.
- **Clean code on every change.** Leave no unused imports, variables or
  functions behind. Look for an existing helper or component before writing a
  new one. Name things for what they do, and match the surrounding file's style
  and comment density. Delete dead code instead of commenting it out.
- **Removing code is a change like any other.** Prove nothing references it
  (the build passes and an ESLint `no-undef` run is clean), keep a `useState` or
  other hook call in place when only its value is unused (hook order is
  behaviour), and keep removals out of formatting commits.

### 4. Data integrity

- Document numbers (`InvoiceNumber`, `PurchaseBillNumber`, `GoodsReceiptNumber`) are **UNIQUE** per `CompanyId`. Create paths must wrap in retry-on-conflict via `MyApp.Api.Helpers.NumberAllocationRetry`.
- `DeliveryChallan.ChallanNumber` is **non-unique by design** — the Duplicate Challan flow emits same-number rows intentionally. Do not add a unique index.
- Multi-step writes use `BeginTransactionAsync` with explicit commit/rollback.
- Cross-tenant link guard: when writing a record that references a `Client`/`Supplier`/`Invoice`, verify `child.CompanyId == parent.CompanyId`.
- Demo invoices (`IsDemo = true`) are **excluded** from every dashboard KPI and from the real numbering sequence.

### 5. Dashboard / aggregation grouping

- Sales-by-client / purchases-by-supplier: group by `Client.ClientGroupId ?? -ClientId` (and `Supplier.SupplierGroupId ?? -SupplierId`). Same legal entity across tenants merges; legacy rows without a group fall back to ClientId. See `Services/Implementations/DashboardService.cs:ComputeSalesAsync`.

### 5a. Onboarding import — one schema, the forms' own create paths (2026-09-27)

Configuration → Import Data (`/import-data`, `Controllers/OnboardingImportController.cs`)
brings a company's customers, items, suppliers and opening stock in from one
workbook: sample → upload → preview → commit → fix list.

- **`Helpers/Onboarding/OnboardingSchema.cs` is the ONE definition** of the
  sheets and columns. The sample builder, the reader, the row rules and the
  preview messages all read it. A new column is a schema entry, never a second
  list somewhere else. Ask only for what FBR or a print template uses —
  `Client.Email` is deliberately absent.
- **Columns are found by HEADING, not position**, and the help row under the
  headings is recognised by its text wherever it sits. Identifier columns are
  written as Excel text and read back as digits, because a 13-digit CNIC typed
  as a number reads as `4.2301E+12`, and `8481.8090` stored as a number loses
  its trailing zero.
- **Creation goes through `ClientService` / `SupplierService` /
  `ItemTypeService.CreateAsync`**, so duplicate checks, HS validation, UOM
  enrichment, unit registration and grouping cannot drift from the forms. Items
  are created with `IsFavorite = true`, the form's own default.
- **Existing = skipped, never changed.** Re-uploading a file creates nothing;
  `scripts/test_onboarding_import.py` suite 4 pins it. Opening stock that
  already has a balance is skipped too — not overwritten.
- **Preview writes nothing; commit re-reads the file.** Never let the browser
  send back rows to commit.
- **Two gates.** `onboarding.import.run` opens the feature; each sheet also
  needs the permission that creates its records (`OnboardingSheet.PermissionKey`).
  A sheet NAMED in `sheets=` that the caller cannot create is a 403; with none
  named the caller gets only the sheets they can create.
- The upload routes share the `"import"` rate limit (10/min/user), which runs
  BEFORE authorization — so a loop over many companies tests the limiter, not
  the tenant guard. The tenant suite checks each upload route once.
- Suites: `cd scripts/onboarding_harness && dotnet run -c Release` (99 checks,
  offline — rules, reader, sample and fix-list round trips),
  `python scripts/test_onboarding_import.py` (70 checks, live),
  `node scripts/test_onboarding_import.mjs` (23 checks, the screen's decisions).

### 6. Pagination

Every paged endpoint clamps via `MyApp.Api.Helpers.PaginationHelper`:

```csharp
var clampedPage = PaginationHelper.ClampPage(page);
var size = PaginationHelper.Clamp(pageSize, _defaultPageSize);
// or for audit-log-style endpoints:
var size = PaginationHelper.Clamp(pageSize, _defaultPageSize, PaginationHelper.AuditMax);
```

Max defaults: 100 normal, 200 audit. Caller-supplied `pageSize=999999` is silently capped.

### 7. Error handling

- Never return `ex.Message` to the client — log via `_logger.LogError(ex, "...")`, return a generic operator-friendly message.
- Audit-log writes go through `AuditLogService.LogAsync` which fingerprints + dedups inside a SERIALIZABLE transaction.
- Sensitive fields in request bodies: extend `Helpers/SensitiveDataRedactor.cs` (it already covers password, token, NTN, CNIC, STRN, address, phone, email).

### 8. Uploads

- Logo, avatar, image uploads: use `Helpers/ImageUploadValidator.Validate(file, maxBytes)` — extension allowlist + size cap + magic-bytes sniff.
- Excel/CSV exports: route every operator string through `CsvSafe` (server) or `csvSafe` (client) so `=WEBSERVICE`/`=HYPERLINK` injections are neutralised.

### 9. Privileged operations

- FBR token write: gated by `companies.manage.fbrtoken` (NOT `companies.manage.update`).
- `IsTenantIsolated` flip: gated by `tenantaccess.manage.update`.
- Role string assignment of "Admin": **seed admin only** (`_seedAdminUserId`).
- Server-side `/auth/logout` revokes THIS device's session row, so that session's JWTs reject on the next request. It does not rotate `SecurityStamp`; a password change, an admin reset and the seed admin's "sign out everywhere" do, and each of those also revokes the user's MCP agent tokens (`Helpers/McpTokenRevocation`). Tokens minted since 2026-10-09 carry the stamp and are refused on mismatch (`McpAgentAuthHandler`).
- Print templates are operator HTML printed in a same-origin window: `Helpers/TemplateHtmlSafety` strips script on save and `utils/printSafety.js` adds a script-blocking CSP on render. Do not add a print path that bypasses `mergeTemplate`.
- Installation-wide tables (FBR lookup codes, merge fields, shared starter templates) are written by the seed admin only (`[SeedAdminOnly]`): a permission key alone reaches tenant Administrators. Shared starters (`StarterTemplates`, no CompanyId) are read by anyone holding `printtemplates.manage.view` or `printtemplates.starter.apply`, so `StarterTemplateRules` refuses active content and anything shaped like one tenant's data (NTN/CNIC/STRN, phone, e-mail, a logo-sized inline image).

### 10. FBR integration specifics

- POST to FBR (`/submit`, `/validate`) is **never retried** by the Polly resilience handler — see `Program.cs: Retry.ShouldHandle` skipping `HttpMethod.Post`. Retrying a POST after a timeout can issue a duplicate IRN.
- **The preview is the submission** (2026-12-27). `PostInvoiceAsync(dryRun)` runs the same catalog / scenario refresh as Validate and Submit, on an untracked copy of the bill (`PreviewCopy`) that is never saved. It used to skip the refresh and could show a sale type Submit then replaced. A new step that changes the payload must not sit behind `!dryRun`. A filed bill's preview carries a `Note`: it is rebuilt from today's records, and FBR Monitor keeps the request really sent.
- **Further tax filed is the bill's own `FurtherTaxAmount`**, 0 included. 0% for an unregistered buyer is the operator's choice, never an anomaly to flag or correct (maintainer, 2026-12-27).
- Reference-data endpoints (`/provinces`, `/hscodes`, …): gated by `fbr.reference.read`. Never bleed one tenant's token to fetch catalogs for another tenant.

### 11. SQL Server gotchas

- **A single batch that both ALTERs a table and references the new column will fail at parse time** even when execution is guarded by `IF NOT EXISTS`. Split into separate `ExecuteSqlRaw` calls. Wrap column-dependent statements in `EXEC('...')` so they're parsed only at execution time. See `Program.cs:SecurityStamp backfill` for the pattern.
- Idempotent backfills mark completion in an AuditLog row (`ExceptionType = '<NAME>_BACKFILL_V1'`). RBAC bootstrap also gates on `UserRoles.Any()` so a truncated AuditLogs table can't re-grant Administrator.

### 12. EF Core

- Never run two `AppDbContext` operations concurrently — it's not thread-safe.
- Reads: `.AsNoTracking()`.
- Migrations auto-apply at startup when `Database:AutoMigrate` is true (default). Production may flip false.
- DataProtection encrypts `Company.FbrToken` via EF value converter; legacy plaintext payloads pass through reads and re-encrypt on next save.

---

## Test discipline — required before any push

**Maintain regression on every change; run it on a trigger (2026-11-20).** The
`trader-regression` skill (`.claude/skills/trader-regression/SKILL.md`) is the
working rule for every agent on this branch:

- **Every bug fix and every feature adds or updates its regression case**, in
  the suite that owns the area, and updates that suite's row in the table below.
  That part is never optional.
- **The suites are RUN only when the maintainer asks, or when the change is
  breaking / high-risk** (money arithmetic, FBR, stock, ledger, tenant
  isolation and permissions, numbering, migrations, shared request pipeline or
  shared components) and you judge it needs it. A small, isolated change is
  maintained but not run, and the summary says so.
- **The hard pre-push gate below is separate and still stands**: it is run
  before any push that reaches a production branch, whatever the change.

> ### 🔴 HARD PRE-PUSH GATE — inventory flow (non-negotiable)
> **Claude runs every push and deploy for this repo — the operator does not.**
> So this gate lives here, not in CI. **Before ANY `git push` that reaches a
> production branch** — `customize-solution-for-other`, `feat/importer-ledger-receipts` or
> `TraderFbrInvoicingSystem` (a direct push, or a merge/PR that lands on
> one) — you MUST:
> 1. have a backend running against a schema-current DB, and
> 2. run `python scripts/test_stock_itemtype_reflow.py` and see **`all checks
>    passed`** (currently **250/250**).
>
> If it is **red**, or you **cannot run it**, **DO NOT PUSH.** Every push to a
> production branch deploys a live customer's site, so a broken inventory in/out
> flow must never reach one — ever. Run it even when the change looks
> unrelated to stock (stock reflow is reachable from invoice, bill, challan, and
> the FBR dual-book overlay paths). No exceptions, no "it's a tiny change."
> `master` is retired and is never pushed, so it has no gate.

| Check | Command | Must show |
|---|---|---|
| Backend build | `dotnet build MyApp.Api.csproj` | `0 Error(s)` |
| Seed admin company lock: keys removed, API refuses, created accounts inherit, seed-admin only | `python scripts/test_company_lock.py --base <url>` | `27/27 company lock checks passed` |
| Audit verifier (static) | `python scripts/verify_audit_2026_05_13_security.py` | `67/67 checks passed` |
| Audit verifier (live, optional but recommended) | `python scripts/verify_audit_2026_05_13_security.py --live` | `73/73 checks passed` |
| Basic flows | `python scripts/test_basic_flows.py` | `all PASS` |
| Tenant isolation | `python scripts/test_tenant_isolation.py` | `all PASS` |
| Line arithmetic — qty / unit price / line total derive each other (offline) | `node scripts/test_line_amount.mjs` | `35 passed, 0 failed` |
| Grouped quantity spread — no bill line left at zero, fractions only where the unit allows (offline) | `node scripts/test_group_quantity_split.mjs` | `27 passed, 0 failed` |
| Filing unit — the unit the consultant picks (KG or Packs on HS 3004.9099) is the unit View FBR files; a catalog name + id that disagree file the named unit (bill 3985) | `python scripts/test_filing_unit_choice.py --base <url> --db <MyApp_Trader_Test_ db>` | `20/20 filing unit checks passed` |
| Invoice exact line total — the consultant's adjustment re-sums to the bill | `python scripts/test_invoice_exact_line_total.py` | `73/73 checks` |
| Every screen is behind a permission (offline) | `node scripts/test_route_permissions.mjs` | `147 passed, 0 failed` |
| Product editions + the no-escalation rule, proven end to end | `python scripts/test_edition_roles.py` | `80/80 checks` |
| Hosted MCP (`POST /mcp`) company / tenant / permission isolation, MCP Access opt-in | `python scripts/test_mcp_isolation.py --base <url>` | `90/90 checks passed` (needs 3 companies with invoices locally; see `docs/MCP_AGENT_ACCESS.md`) |
| MCP agent tokens + the append-only activity log (needs `sqlcmd` for expiry) | `python scripts/test_mcp_agent_tokens.py --base <url>` | `56/56 checks passed` |
| MCP self-service tab (a user manages only their own tokens and activity) | `python scripts/test_mcp_self_service.py --base <url>` | `33/33 checks passed` |
| MCP sign-in connect: OAuth + PKCE + client registration, refresh rotation, replay (needs `sqlcmd`) | `python scripts/test_mcp_oauth.py --base <url>` | `71/71 checks passed` |
| MCP write tools: prepare / approve / commit for clients and quotations, gates re-checked at commit, idempotency (needs `sqlcmd`) | `python scripts/test_mcp_writes.py --base <url>` | `91/91 checks passed` |
| MCP primary admin across all tenants, with tenant users still confined (needs `sqlcmd`-free; creates one throwaway company) | `python scripts/test_mcp_seed_admin.py --base <url>` | `52/52 checks passed` |
| MCP report tools: figures equal the screens' own reports, bounded output, per-tool permission, no payment details | `python scripts/test_mcp_reports.py --base <url>` | `79/79 checks passed` |
| MCP print data and render bundle: screen print data, template choice, signed/unsigned, own images only, cross-company refusal, rides on the print-data grant (needs `sqlcmd`; render cases need a challan in both companies) | `python scripts/test_mcp_print_reads.py --base <url> --company-a <id> --company-b <id>` | `all checks passed` (77 with companies 3/4 locally) |
| MCP challans and bills: find, prepare, commit, site and PO on a bill or challan (`prepare_bill_details`, `prepare_challan_details`, `addSite`), credit notes on a filed or FBR-excluded bill (`prepare_credit_note`), bill a challan in full, rounding, hourly ceiling, further tax only when stated, never submitted to FBR (needs `sqlcmd`; locally marks its own challan Pending) | `python scripts/test_mcp_documents.py --base <url>` | `149/149 checks passed` |
| MCP suppliers, catalog items, a bill's FBR classification and FBR validation: prepare / commit, cross-company ids, duplicate-item guard, consultant quantity right at commit | `python scripts/test_mcp_masters_taxfiling.py --base <url> --sql-db <local db>` | `68/68 masters and tax filing checks passed` |
| MCP FBR exclusion: one bill and bulk by date range, FBR validate/submit refused on an excluded bill, submitted bills skipped at prepare and commit, cross-company ids, include again (needs `sqlcmd`) | `python scripts/test_mcp_fbr_exclusion.py --base <url> --sql-db <local db>` | `all FBR exclusion checks passed` |
| MCP tenant sweep: every listed tool vs a company and records the caller was never given, leak scan of every read, plan theft, revocation (incl. activity history) | `python scripts/test_mcp_tenant_sweep.py --base <url> --sql-db <local db>` | `all checks passed` |
| Every company-scoped action asserts the companyId it was handed (offline) | `python scripts/verify_tenant_scope.py` | `every company-scoped action is guarded` |
| Bill print merges the same item across challans of one PO (print data only; lines stay per challan) | `python scripts/test_bill_print_merge.py --base <url>` | `8/8 bill print merge checks passed` |
| HS code on both prints + FBR-ready without a quantity adjustment | `python scripts/test_hscode_on_prints.py` | `21/21 checks` |
| A company saves with a name only, FBR details added later | `python scripts/test_company_create_minimal.py` | `8/8 checks` |
| Customer sites: a standalone bill keeps its own site, PO number and PO date (create, edit, clear, both prints; a challan bill takes the challan's); a new site typed on a bill, challan, sales order or challan-from-order joins the customer's sites, only for a user who may edit customers | `python scripts/test_standalone_bill_site.py --base <url>` | `27/27 standalone bill site checks passed` |
| A PO entered after billing: Edit Bill and the billed challan both save it on the bill and its challans, every print shows it, amounts and stock untouched, a PO typed while billing is replaced, challans with different POs are changed one by one | `python scripts/test_po_after_billing.py --base <url>` | `18/18 PO after billing checks passed` |
| Cross-tenant leak sweep — both editions against a company they were never given | `python scripts/test_tenant_leak_sweep.py` | `126/126 checks` |
| Every permission module lands in a navbar section (offline) | `python scripts/verify_permission_sections.py` | `All permission modules are mapped` |
| Quote discounts: per line and whole quote before GST, refusals, print fields, net price on the bill prefill, whole-quote reminder, cross-company refusal | `python scripts/test_quote_discount.py --base <url>` | `33/33 quote discount checks passed` |
| Quote discount arithmetic + copying a discounted line (offline) | `node scripts/test_quote_discount.mjs` | `25 passed, 0 failed` |
| Partial bills: leave challan lines out on create and in Manage challans, merge-back, release paths, billed-challan sync, supplier purchases, FBR lock, tenant | `python scripts/test_partial_billing.py --base <url> --database <local *_Test db>` | `38/38 partial billing checks passed` |
| PO format from a scanned PDF / photo: OCR fingerprint, save, match on import, company guard | `python scripts/test_po_format_from_scan.py --base <url>` | `10/10 PO format from scan checks passed` |
| Onboarding import — sample, preview, commit, re-upload adds nothing, fix list, permissions | `python scripts/test_onboarding_import.py`; `cd scripts/onboarding_harness && dotnet run -c Release`; `node scripts/test_onboarding_import.mjs` | `70/70 checks passed`; `99 checks, 0 failed`; `23/23 checks passed` |
| Accounting — chart of accounts | `python scripts/test_accounting_chart.py` | `103/103 checks` |
| Accounting — general ledger core | `python scripts/test_accounting_gl.py` | `93/93 checks` |
| Accounting — further tax + withholding on documents | `python scripts/test_document_taxes.py` (add `--db "<conn>"` for the credit-note suite) | `67/67 checks` (62 without `--db`) |
| Accounting — posting from documents | `python scripts/test_accounting_posting.py` (add `--db "<conn>"` for the note + demo-bill suites) | `82/82 checks` (72 without `--db`) |
| Accounting — reports | `python scripts/test_accounting_reports.py` | `55/55 checks` |
| Customer portal — the only anonymous surface (IDOR suite) | `python scripts/test_customer_portal.py` | `73/73 checks` |
| Accounting — one-shot GL back-post | `python scripts/test_gl_backfill.py --db "<conn>"` | `46/46 checks` |
| Deleting an item type that still holds stock is refused | `python scripts/test_item_type_delete_guard.py` | `5/5 checks passed` |
| Bill / invoice numbering — Auto vs a hand-typed number, both create paths + renumbering on edit | `python scripts/test_custom_bill_number.py` (add `--db "<conn>"` for the FBR-filed lock suite) | `47/47 checks passed` (5 skipped without `--db`) |
| Admin scope isolation (seed / Administrator trees, Tenant Access, IDOR) | `python scripts/test_admin_scope_isolation.py` | `all checks passed` (currently `115/115`) |
| FBR cancellation + reversal releases challans, note reason rules, reopening a withdrawn bill to file it again, a note on a bill excluded from FBR (stays excluded, freezes the bill) | `python scripts/test_fbr_cancellation.py --db "<conn>"` | `56/56 checks passed` (51/51 with no classified item type) |
| Valued stock entries (isolated local SQL only) | `py -3.14 scripts/test_stock_entry_workflow.py --base http://localhost:5191 --database <isolated-local-test-db>` | `41 stock-entry workflow checks passed` |
| Commercial costs + local purchases: one pool for challan / bill / form / dialog, races, edits, sale-side floor, IDOR | `python scripts/test_trader_commercial_costs.py --base <url> --db "<conn>"` | `124/124 commercial cost checks passed` |
| Costs book supplier purchases automatically: create/edit/move/clear, lock once paid or credited, entered bills win, closed period, cancel/delete, tenant | `python scripts/test_cost_purchase_sync.py --base <url> --db "<conn>"` | `49/49 cost purchase sync checks passed` |
| FBR is sent the bill's own further tax: 0, blank, 3 and 4 on create, both ways on edit, registered and unregistered buyers, several lines to the paisa; the preview equals what Validate and Submit build, saves nothing, and says when a bill is already filed | `python scripts/test_fbr_further_tax_follows_bill.py --base <url>` (add `--db <local db>` for the comparison with Validate) | `43/43 FBR further tax checks passed` |
| Further tax default, the unregistered-buyer statement and the submit confirmation wording (offline) | `node scripts/test_further_tax_defaults.mjs` | `53 checks passed` |
| One customer / supplier per name per company: simultaneous saves, case and outer spaces, rename | `python scripts/test_party_name_guard.py --base <url>` | `8/8 party name guard checks passed` |
| FBR purchase import creates one supplier per seller, even with many invoices from a new seller in one file | `python scripts/test_fbr_import_supplier_reuse.py --base <url>` | `10/10 FBR import supplier reuse checks passed` |
| Stock item-type reflow **(hard pre-push gate — see box above)** | `python scripts/test_stock_itemtype_reflow.py` | `all checks passed` (currently `250/250`) |
| PDF export pagination | `python scripts/test_pdf_pagination.py` | `all checks passed` (230 cases) |
| Tax filing rows: the consultant's filing plan, prints, FBR payload, locks, and credit notes against a filed row (a return a paisa off the filed rate at 4dp is accepted) | `python scripts/test_tax_filing_rows.py --base <url> --db <local db>` | `97 passed, 0 failed` |
| Which bills take a note, and when the FBR exclusion toggle is hidden (offline) | `cd myapp-frontend && node scripts/test-takes-note.mjs` | `9/9 checks passed` |
| Print templates: `(or ...)` checks every condition, not just the first two (offline) | `cd myapp-frontend && node scripts/test-template-or-helper.mjs` | `5/5 checks passed` |
| PO parser corpus (offline) | `cd scripts/po_parser_harness && dotnet run -c Release` | `ALL REGRESSION CORPORA PASSED` |
| PO parser vs prod PDFs (read-only) | `python scripts/po_parser_prod_regression.py` (see guide) | `REGRESSIONS 0` |
| Company stamps: replace keeps the merge field and templates, every stamp action over MCP, refusals, image never echoed or logged, cross-company ids at prepare and commit | `python scripts/test_stamp_operations.py --base <url>` | `69/69 stamp operation checks passed` |
| Shared starter templates: seed-admin-only writes over HTTP and MCP, every rule refuses and saves nothing, hide/show/delete, apply like a code starter, audit with no company | `python scripts/test_shared_starters.py --base <url>` | `57/57 shared starter checks passed` |
| A challan change keeps the consultant's item and HS code, resets quantities to the bill, never blocks the tax invoice print, and keeps the grouped / individual / original-lines layout | `python scripts/test_challan_resets_filing.py --base <url>` | `55/55 challan reset checks passed` |
| No production identifiers in tracked files | `python scripts/verify_no_production_identifiers.py` | `no production identifiers in tracked files` |

**PO parser / import changes — MANDATORY.** Any change to
`Services/Implementations/RuleBasedPOParser.cs` or the import flow
(`Controllers/POImportController.cs`, `myapp-frontend/src/Components/POImportForm.jsx`)
must keep BOTH the offline corpus harness AND the production read-only check
green, and add corpus cases for the new behaviour. Full runbook (parser
internals, feedback system, cross-branch cherry-pick, prod-check setup) is in
`PO_IMPORT_PARSER_GUIDE.md`.

**A new print-template field is not done until the editor offers it — MANDATORY.**
Adding a property to a `Print*Dto` puts the value in the payload; it does NOT put
it in front of the operator. The template editor's sidebar reads a **separate**
catalog in `myapp-frontend/src/utils/templateEngine.js`, keyed by document type
(`Challan`, `Bill`, `TaxInvoice`, `Receipt`, …). Miss it and the field exists,
renders correctly, and nobody can find it.

That is not hypothetical: `PrintTaxItemDto.HSCode` shipped and worked for months
while no document type listed it, so the only way to use it was to already know
the token. Every DTO field addition therefore lands in **three** places:

1. the `Print*Dto` property and its service projection;
2. `utils/templateEngine.js` — an entry under **every** document type that
   serves it, with a label an operator can read ("Item HS Code (in loop)");
3. `utils/templateSampleData.js` — so the editor's Preview shows the field
   instead of a blank, which is how the operator lays it out before saving.

Then update `.claude/skills/myapp-*-print-templates/references/merge-fields.md`
for that branch. Those inventories are snapshots, not proof — but a stale one
sends the next agent looking for a field that is already there.

**Print/PDF export changes.** Any change to `myapp-frontend/src/utils/exportUtils.js`,
`printDocument.js`, or a tax-invoice template must keep
`python scripts/test_pdf_pagination.py` green. It drives the real `exportToPdf()`
in headless Chromium (`pip install playwright && python -m playwright install chromium`;
no backend or DB needed) across item counts × substituted font stacks × device
pixel ratios, and asserts the two invariants: every production-shape invoice
exports as one page on any font, and a page cut never runs through the FBR
block — a sliced QR does not scan. Add `--prod-template "<conn str>"` to also
run the live per-company template, and `--engines chromium,firefox` for
cross-engine coverage.

If you add a new endpoint that takes `companyId`, add a tenant-isolation
case to `scripts/test_tenant_isolation.py`. If you add or change an endpoint that
reads or writes users, roles-on-users or tenant-access grants, add the
seed / Admin A / Admin B case to `scripts/test_admin_scope_isolation.py`
(see the **Management scope** section in `IManagementScopeService`). If you touch invoice/bill
math, add the case to `scripts/test_basic_flows.py`. If you touch stock
movement reflow (purchase/invoice/challan edits, StockService), add the
case to `scripts/test_stock_itemtype_reflow.py`.

The basic-flow script covers (see `scripts/test_basic_flows.py` for detail):
- Challan creation
- Bill creation **from** a challan
- Bill creation **without** a challan (standalone)
- Invoice update (description / qty / unit-price → totals reflow)
- Item Rate History (quantity-suggestion source on bill form)
- Tax calculation correctness (standard 18% GST, exempt 0%, 3rd Schedule retail price)

The stock-reflow script (`scripts/test_stock_itemtype_reflow.py`) proves
inventory stays settled when item types change — it spins up an ephemeral
tracking-enabled company and asserts on-hand after each edit:
- Purchase bill: create IN, change item type (reverse old + add new), change qty, switch to an un-classified (no-HS) item (no IN), delete (reverse).
- Classify-after-create **phantom guard**: a bill created against a no-HS item records no IN; classifying the item then editing must NOT fabricate a negative reversal.
- Invoice OUT via **narrow** item-type edit (`PATCH /itemtypes`), **full** edit (`PUT /{id}`), and the **challan-driven** add/remove/qty path — each reverses the old item's OUT and re-records on the new, restores on clear/remove, and reverses on delete.
- **Oversell guard (suite 14, 2026-09-11)** — an invoice edit or consultant adjustment that takes an HS item below zero saves with `stockWarnings` on the response while `Company.StockGuardHardBlock` is off, and is refused (400, rolled back) when it is on; a full edit under a live overlay stays governed by the filed qty. The form shows the same projection inline and asks "You are out of this inventory. Save anyway?".
- **FBR dual-book overlay matrix (suites 8–13)** — the tax-consultant adjustment path (`PATCH /invoices/{id}/itemtypes-and-qty` `writeMode:"adjustment"`, which writes `InvoiceItemAdjustment.AdjustedItemTypeId`/`AdjustedQuantity` and leaves the physical line untouched). Stock keys off the **effective** type/qty (`Adjusted?? physical`, mirroring `FbrService`): a non-HS base reclassified to HS gets its OUT on the HS type; an HS→HS→HS reclassification chain reverts the old type and OUTs the new each hop; a bill (PUT) edit under an overlay reflows physical qty only while no filed qty is set, then the filed qty wins; repeated qty re-adjustment tracks the latest; multi-line overlays stay independent; challan qty changes reflow onto the overlay type; every case reverses on revert-to-base and on delete.

---

## Git workflow

### Commit identity — MANDATORY, every branch, every session

**This project is PERSONAL work, not Kinetic work.** Every commit on every branch
must be authored as the personal GitHub account `huzefa5152`, and every push must
go from that account.

```
user.name  = Huzefa Hussain
user.email = 45231321+huzefa5152@users.noreply.github.com
```

The noreply address is what makes GitHub attribute the commit to `huzefa5152`.
It is set **repo-local** (`git config --local`), which covers every branch
automatically. Verify before your first commit of a session:

```bash
git config user.email        # must be the 45231321+huzefa5152 address
gh auth status               # active account must be huzefa5152
```

**Never fix this by changing the global config.** The machine's global identity is
the Kinetic one (`huzefa.hussain@kineticsoftware.com`) and must stay that way for
kx.payments / kinetic-software work. If a commit lands with the wrong author, fix
it with `git commit --amend --reset-author` before pushing.

**Cherry-picks preserve the ORIGINAL author.** Picking a commit that was made
under the Kinetic identity carries that identity across, even with the repo-local
config set. Follow with `git commit --amend --reset-author` when you want the
branch's authorship uniform — or leave it deliberately and say so, since the
original author is honest provenance for a transplanted commit.

### Everything else

- Work on the production line's own branch, in its own worktree (see Environments); no new branch or worktree without asking
- Imperative commit subjects ("Fix dashboard duplicates", not "Fixed" / "This fixes")
- Commit-per-phase for large changes
- **Never** include `Co-Authored-By: Claude …` or any AI-attribution footer — global rule from user memory
- Ask before commit AND push every time (each needs fresh confirmation)
- With several agents or sessions live in one tree, stage explicit paths —
  `git commit -F <msgfile> -- <paths>`. A bare `git add -A` has already swept one
  agent's work into another's commit and silently clobbered a third's edit.
- `wwwroot/` is **gitignored** and has no tracked files on any branch; CI rebuilds
  it on every deploy. Do not commit it, and do not `git add -f` it.

---

## Production deploy notes

- Live hosts: **MonsterASP**, one site per production line (`docs/ENVIRONMENTS.md`)
- `appsettings.Production.json` provides `Jwt:Key` + `ConnectionStrings` — never committed (gitignored)
- DataProtection keys persist to `data/keys/` — if MonsterASP wipes that on redeploy, previously-encrypted `Company.FbrToken` values become unreadable (Unprotect returns null → operator re-enters token). Verify persistence after first deploy.
- `ForwardedHeaders:KnownProxies` should be populated with MonsterASP's proxy IPs once known (audit C-12) so the rate-limit partition key uses the real client IP.
- Every line has real tenants. Do not modify any tenant's existing data without explicit say-so.

---

## Reversing a sale: challans, stock and what stops being a sale (2026-09-04)

A filed sale stops being a sale in exactly two ways, and BOTH must hand the
goods back. Getting this wrong stranded three of Hakimi's challans (4387, 4391,
4393) behind reversed bills 3912 and 3913 — the goods could not be re-billed
because the challans stayed `Invoiced` against a bill reversed to nothing.

- **A challan is billable again only when BOTH are true:** `Status IN
  ('Pending','Imported')` (`DeliveryChallanRepository.GetPendingChallansByCompanyAsync`)
  AND `InvoiceId IS NULL` (the bill form's own filter). Setting one without the
  other leaves it invisible. `InvoiceService.ReleaseChallans` is the ONE place
  that does it — and the transition is not simply "Pending": an imported challan
  goes back to `Imported` and a PO-less one to `No PO`.
- **A FULL credit note releases the challans; a PARTIAL one does not.** Part of
  the bill still stands. A DEBIT note never releases anything — it increases the
  bill rather than reversing it.
- **`Invoice.FbrCancelledAt` is NOT `IsCancelled`.** FBR lets a filed invoice be
  withdrawn on their portal within 72 hours; this records that the operator did
  so. The bill keeps its number and its IRN and stays visible with a marker,
  because it really was filed and then withdrawn. Voiding a filed bill is
  refused precisely because it would desync us from FBR; this is the honest
  alternative. No note document is created.
- **Stock comes back ONCE.** `StockAlreadyReturnedByNoteAsync` is the guard: a
  live credit note with `NoteAffectsStock = true` has already booked the inward
  half, so the FBR-cancel path must NOT also purge the bill's movements — doing
  both leaves the note's inward half unmatched and on-hand climbs by the
  quantity sold.
- **The Sales Report drops a withdrawn bill AND one reversed in full.** That
  report lists sale invoices only (`NoteKind == 0`) and never shows the
  offsetting note, so leaving them in reports revenue that was given back
  entirely. A partly reversed bill stays. The Tax Sheet and the pending-FBR list
  need no such filter: both select `FbrSubmittedAt == null`, so a filed-then-
  withdrawn bill cannot appear in either.
- **A note needs a reason, and "Others" needs remarks** (2026-11-25).
  `Helpers/NoteReasonRule` is the one rule, used when the note is made
  (`CreateNoteAsync`) and in the FBR pre-validate. FBR refuses both [0027] and
  [0028] (seen in the sandbox); `/api/invoices/notes` used to save a note with
  no reason that could then never be filed.
- **FBR's DI API does not accept `invoiceType: "Credit Note"`** (2026-11-25,
  sandbox, and every production validate tried Jul–Sep 2026): it answers
  `[0003] Provided invoice type is not valid`, whatever else the note carries.
  `doctypecode` lists only 4 Sale Invoice and 9 Debit Note, and spec v1.12's
  `invoiceType` table lists only those two; error 0071 says credit notes are
  "allowed only for specific users". A credit note is still the right DOCUMENT
  (stock, ledger, print); it just cannot be filed until FBR enables it. The
  sandbox cannot test a Debit Note past its 0026/0027/0028 header checks either:
  everything after them, including a bogus reference, is `[0510] Execption
  occured`. So 0029/0034/0035/0036/0057/0064/0067/0068 are unproven at FBR and
  rest on our own guards.
- **A withdrawal made only to correct the filing can be undone** (2026-11-27).
  `POST /invoices/{id}/fbr-reopen` (`InvoiceService.ReopenFbrCancelledAsync`,
  gated like the cancellation by `bills.manage.void`) puts the bill back to
  "not filed" under the SAME number: it takes its challans back, its stock goes
  out again and it is posted again, so the consultant can adjust and submit it.
  The withdrawn IRN leaves the row and stays in the audit log. Refused when a
  challan has been billed again or a note stands against the bill.
- Suite: `scripts/test_fbr_cancellation.py` (44 checks; 40 when the test company
  has no classified item type, which skips the 4 stock checks). It needs `--db`
  to fake the filing, because none of these paths is reachable on an unfiled bill.

## The accounting module and the two editions (2026-09-19)

The Trader line carries a full double-entry accounting module — chart of
accounts, general ledger, journal entries, accounting reports and a public
customer portal — on top of the sales product. It is **sold two ways**, so the
boundary between them is a thing the code has to keep, not a sales promise.

### The editions

`Helpers/EditionCatalog.cs` is the definition, and `Data/RbacSeeder.cs` keeps
two **system roles** in step with it on every start:

- **Sales Edition** — the whole sales, purchase, inventory and FBR product,
  including receipts and payments. No general ledger.
- **Complete Edition** — the above plus the accounting module.

Three things about that split are deliberate and easy to undo by accident:

- **It is by key PREFIX, not by the catalog's `Module` column.**
  `accounting.receipts.*`, `accounting.payments.*` and
  `accounting.paymentstatus.*` share the `accounting.` namespace but predate the
  module and need no ledger. Splitting on `Module == "Accounting"` strands them
  in Complete and a Sales tenant cannot take a payment.
- **Neither edition carries `rbac.*`, `users.*`, `tenantaccess.*` or
  `auditlogs.*`.** This is load bearing, not tidiness: `RolesController` accepts
  any catalog key when a role is edited, so a tenant holding
  `rbac.roles.update` could add the accounting keys to their own role and walk
  through the boundary. Administration of the software stays with whoever
  operates it. If tenant self-administration is ever wanted, add the
  "may only grant what you hold" rule to `RolesController` and
  `UserRolesController` FIRST.
- **They are system roles**, so `RolesController` refuses update and delete on
  them and an edition cannot drift. A variation is a CLONE, not an edit.

### Tenant administrators, and the rule that bounds them

A third system role, **Tenant Administrator**, carries the administration keys
and no product features: create staff accounts, build roles for them, grant them
companies. It is assigned ALONGSIDE an edition — "Sales Edition + Tenant
Administrator" is the Sales admin — so a new edition costs no new admin role.

One key is deliberately absent from it: `tenantaccess.manage.update`, because
that toggles `Company.IsTenantIsolated`, which decides who can see a company at
all — a platform decision, not a tenant one.

`auditlogs.view` IS in it, but only since the audit log was **scoped by company**
(2026-09-21). It was one unscoped table: that single key read every tenant's
activity, and it was safe only because no tenant role carried it. `AuditLog`
already had a nullable `CompanyId`, so scoping needed no migration —
`AuditLogsController` now passes the caller's accessible companies down to the
repository, and the seed admin passes null for "everything".

**A scoped caller does not see the CompanyId-less rows**, and that is the point
rather than an oversight: login failures, startup and anything raised outside a
company context are platform events. It means a tenant's log is honestly partial
— locally 33 of 327 rows carry a company — rather than misleadingly complete. If
the log is ever un-scoped again, take `auditlogs.view` back out of the role.

**What actually bounds an administrator is `RolesController.GrantableKeysAsync`:
nobody may put a key into a role, or assign a role carrying one, unless they hold
it themselves.** Without it the editions were decoration once tenant admins
existed — every SYSTEM role is visible to everyone (that is what lets an admin
hand out the edition they are on), so an administrator on Sales Edition could
see Complete Edition in the picker and assign it, to their staff or to
themselves. **Visible is not grantable**, and that distinction is the boundary.
It needs no new permission key, and it cannot be walked around through the
management tree, because an ancestor's keys are not the caller's.

The role editor filters itself to the caller's own keys for the same reason a
button the operator cannot use is not rendered: offering a checkbox that always
fails on save is a trap, and for a tenant administrator it would advertise the
module they did not buy. The server enforces it regardless — the filter is
courtesy, not the control.

A permission added to `PermissionCatalog` lands in the right edition on its own.
Adding one that must NOT reach a Sales tenant means adding its prefix to
`AccountingModulePrefixes`. `scripts/test_edition_roles.py` derives the expected
sets from the live catalog and proves the boundary end to end — a Sales user
getting 403 on every accounting screen while still reaching invoices, challans,
receipts and payments.

### Every screen is behind a permission

`config/routePermissions.js` maps every route to the key that opens it and
`Components/RequirePermission.jsx` enforces it before the page mounts. Hiding a
sidebar link was never access control — the URL still worked, and a page that
mounts without its permissions just fills with 403s, which reads as a broken
product rather than a closed door. **The guard fails closed**: a path with no
entry is refused. The server is still the authority; this makes the refusal
legible and names the key the operator needs.

Add a screen → add its route entry. `node scripts/test_route_permissions.mjs`
fails if the router and the map disagree, or if a mapped key is not in
`PermissionCatalog`.

### Accounting rules that cost something to learn

- **Further tax is INSIDE `GrandTotal`.** The sale is
  `GrandTotal − GSTAmount − FurtherTaxAmount`. Miss the subtraction and the tax
  posts to Sales as revenue — the books still balance and the income statement
  is quietly wrong, which is the worst shape a bug can take here. It posts to
  its own liability account, `FurtherTaxPayable`.
- **Withholding is deducted by the buyer, not added.** It never moves
  `GrandTotal`; it changes what is collectible. Both taxes default to None and
  are charged only on an explicit, complete selection, and the resolved rate is
  stored on the document so it keeps the rate it was issued at.
- **The GL is always on.** It is enabled at company creation, is absent from
  every DTO so no request can write it, and there is no toggle in API, service
  or UI.
- **`GeneralLedgerService.WriteEntryAsync` is the ONE place an entry is
  written**, which is what gives the balanced-entry invariant a single home.
  `PostingService` composes legs; it does not write.
- **A rebuild must respect the period lock.** `RebuildAsync` once cleared
  system entries with `ExecuteDeleteAsync` — raw SQL, invisible to the lock
  check — and then re-posted through the writer, which does see it. On a company
  with a lock date that DELETED the closed period and refused to write it back.
  It now leaves closed-period entries alone, skips the documents behind them,
  and runs the whole rebuild in one transaction.
- **The customer portal is the only anonymous surface in the repo.** No tenant
  guard works there (every guard takes a userId and the seed admin is granted
  everything) — **never synthesise a user id**; scope comes from the resolved
  token and every query filters on BOTH CompanyId and ClientId. No public method
  takes a company, client or invoice id from the caller: the route carries the
  document NUMBER, resolved inside the portal's scope. **One generic 404 for
  every token failure** — unknown, malformed, disabled, revoked — because
  `GlobalExceptionMiddleware` echoes 4xx messages verbatim and distinct wording
  is an enumeration oracle. The token is a bearer secret: redacted, masked from
  Serilog, masked in audit rows, never logged.
- **Per-item-type GL accounts are deliberately not built.** Which account a sale
  posts to comes from `Company.DefaultSalesAccountId` /
  `DefaultPurchaseAccountId`. If per-item-type mapping is wanted, build a
  trader-native `(CompanyId, ItemTypeId, SaleAccountId, PurchaseAccountId)`
  table and teach `PostingService.ResolveSalesAsync` / `ResolvePurchasesAsync`
  about it — nothing else has to change. Do NOT port the importer's
  `CompanyItemTypeSetting`: it carries that line's inventory redesign and a
  division scope, and the stock-reflow gate depends on this line's behaviour.

---

### A sale relieves inventory (2026-09-23)

A purchase debits **Inventory on hand** in a stock-tracking company — stock is
an asset, not yet an expense. Until 2026-09-23 nothing ever credited it back, so
the control account only went UP: the balance sheet overstated stock by
everything ever sold, Cost of goods sold had never received a single entry, and
every stock-tracking company reported revenue with no matched cost. Found on
production, where five companies held debit-only Inventory balances and COGS was
empty on all of them.

`PostingService.AddInventoryReliefAsync` now adds the cost side to the sale's
own entry: **Dr Cost of goods sold / Cr Inventory on hand**, reversed for a
credit note. Four things about it are load bearing.

- **Quantity comes from the STOCK LEDGER, not from the invoice lines.**
  `StockService.SyncInvoiceStockMovementsAsync` has already decided what left the
  building — the FBR-adjusted quantity and the FBR-adjusted item type when the
  dual-book overlay reclassified a line, classified (HS) items only, demo bills
  never. Re-deriving any of that in the posting engine would be a second opinion
  that drifts from the first. Every caller syncs stock BEFORE it posts, and a
  rebuild runs over movements already on file.
- **Cost is the weighted average of PURCHASES up to the document's date** — the
  same basis `DashboardService.ComputeInventoryAsync` reports as stock value, so
  the dashboard and the ledger cannot disagree. It is NOT the sale price, and
  NOT the overlay's adjusted unit price: that is what the goods were sold FOR,
  and relieving stock at it credits the asset with more than was ever paid.
- **Tenant scope is on the BILL, not the item.** `AverageCostsAsync` filters
  `pi.PurchaseBill.CompanyId`, never the item type alone. Pinned by suite 15,
  which also asserts the catalog refusal itself ("An item type does not belong to
  this document's company") so the guard is proven, not assumed.
- **A challan edit re-posts the bill.** `DeliveryChallanService` changes what left
  the building without touching the invoice, so it now calls
  `PostInvoiceAsync` after the stock re-sync. Without it the revenue legs stay
  right while the cost side silently keeps the old quantity.

Companies that have sold more than they ever purchased end up with a NEGATIVE
Inventory on hand, and that is deliberate: it is an honest signal that stock left
without a purchase behind it, not something to cap away.

There is no startup backfill. Existing books were corrected once by a reviewed
SQL back-post; from that point the posting engine keeps them right on its own.

---

### Supplier and cost ARE the local purchase (2026-10-18, 2026-10-19)

Trader has no "create purchases" step. Saving a challan, a standalone bill or
the costing dialog books every line that has BOTH a supplier and an actual cost
as an automatic purchase bill (`Source = "auto-cost"`): one per (source
document, supplier), dated like the document, GST 0. `LocalPurchaseSyncService`
is the only writer; every path that changes a line's cost, supplier or quantity
calls it inside its own transaction (challan create/edit/cost edit/billed edit/
line delete/cancel/delete, sales-order challans and PO import via the challan
service, standalone bill create/edit/void/delete, the costing dialog, MCP).

- **Open vs fixed.** An automatic bill follows the costs only while it has no
  payment, allocation or supplier credit (`LocalPurchaseSyncService.OpenAuto`).
  Paid/credited automatic bills and supplier bills entered on the Purchase Bill
  form are FIXED: never changed by a sync. The open bill covers only what fixed
  bills leave, and a line may not shrink below them, be removed, or have its
  challan cancelled/deleted while they exist.
- **An entered supplier bill wins.** Manual links are checked against fixed
  purchases only (`LocalPurchaseAllocations.ValidateAsync`, `fixedOnly`); the
  open automatic bill then shrinks around it, and grows back if it is deleted.
- **The key is the CHALLAN line whenever one exists.** A link sent against a
  challan-backed bill line is normalised to that challan line, so the bill and
  challan views draw on one quantity.
- **Header paperwork is the user's, lines are the costs'.** Editing an automatic
  bill changes reference, IRN, GST, withholding, notes and terms only; its
  lines, date and supplier come from the source. It cannot be deleted directly.
- **Closed periods.** Posting goes through the ledger writer, so a sync that
  touches a locked period is refused. Challan create checks the period BEFORE
  the repository commits (it commits internally); a later sync failure comes
  back as `PurchaseWarning` on the saved challan, never as an error that invites
  a second save and a duplicate challan.
- **Actual cost = booked purchases + estimate for anything not booked.**
- `20261019100000_MarkCostDrivenPurchasesAutomatic` turned purchases made by the
  old preview into automatic ones (single-source bills only). Costed lines
  saved before this release book on their document's next save; there is no
  backfill.
- Suites: `scripts/test_cost_purchase_sync.py` (49) and
  `scripts/test_trader_commercial_costs.py` (124), both with `--db`.

### Pickers are not screens (2026-09-21)

A dropdown on a form is not the screen that manages the thing it lists.
`clients.manage.view` opens the **Clients page**; requiring it to fill the buyer
dropdown meant a role built to raise bills — and entitled to that form — got a
403 where the buyer name belongs. The rule: gate a picker on the audience that
**uses the document**, with `[HasAnyPermission]`, not on the management screen's
own key. `AccountsController.GetFlat` set the precedent; `ClientsController`,
`SuppliersController` and `ItemTypesController` follow it.

The tenant guard, not the permission, is what bounds a picker. Widening the
permission does NOT widen the company: every one of these still asserts the
companyId. `scripts/test_tenant_leak_sweep.py` suite 5 holds both halves — a
bills-only role fills every picker for its own company and is refused all of
them for another.

### Tenant leaks found on 2026-09-21, and the shape they share

All four trusted something the caller said. None of them looked wrong in review.

- **`GET /api/itemtypes?companyId=`** returned that company's **on-hand stock**
  per item, with no `[HasPermission]` at all — any authenticated user of any
  tenant. The branch beside it derived the caller's accessible set correctly,
  which is exactly why it survived: the file looked like it did the right thing.
- **`GET /api/poformats`** with no companyId listed **every tenant's** formats,
  and the row carries `CompanyName` and `ClientName`. The cheapest possible
  request handed over other tenants' company and customer names.
- **`GET /api/poformats/{id}`** resolved any id for anyone — the id-in-the-path
  shape of the same bug, which no amount of companyId guarding on the list
  endpoint helps with.
- **`ItemTypes` create/update** took a companyId that chooses **whose FBR token**
  calls PRAL, unchecked — one tenant's bearer spending another's quota.

**The three catalogs are company-private (superseded 2026-10-10).** This
paragraph used to record `ItemType`, `ItemDescription` and `Unit` as
install-wide and "known and accepted" — one tenant's item descriptions and units
in another tenant's autocomplete. That contradicts the isolation invariant at the
top of this file, and it is no longer true:
`20260921121717_PrivateCompanyCatalogs` gave all three a `CompanyId`, copied
each legacy row into the companies whose documents prove they used it, and
hides the original `CompanyId = NULL` rows from every HTTP catalog query,
platform administrators included (`docs/PRIVATE_CATALOG_MIGRATION.md`,
`scripts/test_private_catalogs.py`). A catalog request selects ONE company
(`companyId` or `X-Company-Id`), and that id is asserted like any other. Never
reintroduce an install-wide catalog or a NULL-company row that a tenant can see.

Two scripts now stand watch, and they are complementary:
`verify_tenant_scope.py` reads every controller action that names a companyId
and fails unless it asserts it — **deriving a set from the caller on another
branch does not count**, because that is a different question. And
`test_tenant_leak_sweep.py` puts real users of both editions in front of a
company they were never given and tries every read. It proves each probe path
answers 200 for the seed admin FIRST: a probe that 404s because the URL is wrong
would otherwise "pass" while testing nothing, which is worse than no test — and
three of its paths were wrong on the first run.

---

### `IsTenantIsolated` decides nothing (2026-09-21)

`CompanyAccessGuard` is **fail-closed**: a non-seed user reaches exactly the
companies listed in `UserCompanies`, and nothing else. `IsTenantIsolated` is
never consulted in that decision. It mattered under the older "open mode falls
through" semantics, where an un-isolated company was reachable by any
authenticated user and the join table only bound the isolated ones.

Three places still described the old behaviour, and the worst of them was the
operator-facing copy on the Tenant Access screen itself — "only takes effect on
companies marked Tenant Isolated; open companies stay visible to anyone with the
right RBAC permission". A reader checking production against that sentence
concludes there is a leak. All three are corrected, and the switch is **retired
from the UI**: a control that implies a protection it does not provide is worse
than no control.

What remains, deliberately: the column, the `tenantaccess.manage.update`
permission key, and the API field — the flag is the historical record the
one-time `RBAC_USERCOMPANIES_BACKFILL_V1` keyed on (existing users were granted
the *open* companies so they would not go dark on the upgrade).

**`UpdateCompanyDto.IsTenantIsolated` is `bool?` and null means "leave it
alone".** That is load bearing now that no form sends it: bound as a plain
`bool`, an absent field reads as `false` and every company save by anyone
holding `tenantaccess.manage.update` would silently clear the flag. Pinned by
`test_tenant_leak_sweep.py`.

---

### The HS code on printed documents (2026-09-21)

The Bills tab has **no item-type picker**. A bill row therefore usually carries
no HS code at all — the classification is only ever made on the Invoices tab, by
the tax consultant, against the grouped item type. So "the adjusted code" is not
a preference here; it is the only code that exists.

- **Sales Tax Invoice** — already grouped by the effective item type
  (`Adjustment?.AdjustedItemTypeName ?? ItemTypeName`) with `HSCode` taken the
  same way. Grouping only happens when EVERY row has a non-empty effective item
  type name; otherwise it falls back to per-line rows. A part-classified invoice
  therefore prints differently from a fully classified one.
- **Bill** — `PrintBillItemDto.HSCode` is the **only** field on that DTO fed by
  the overlay. Quantity, rate and line total stay the commercial bill's, because
  the Bill is the document the buyer signs for goods received.
  `test_hscode_on_prints.py` suite 3 fails if that ever changes.

Both render as `{{this.hsCode}}` inside `{{#each items}}`. Guard it —
`{{#if this.hsCode}}` — because it is empty until someone classifies the line.

**Classifying is enough to file.** FBR readiness is judged on the effective line
and asks only for HS code, sale type, UOM and a positive unit price — **quantity
is never consulted**. A consultant who picks the item type and decides no
adjustment is needed has given a complete answer, and the ORIGINAL quantity is
what gets filed. Do not add "an adjustment must exist" to the readiness rule.

---

### Creating a company asks for a name (2026-09-22)

The FBR tab is onboarding detail, not identity. A company saves with a name and
nothing else, and `FbrSellerRegistrationNo` is filled in later — demanding it up
front blocked someone who simply wanted the company on file. **Nothing can be
filed while it is blank**: `DeliveryChallanService.IsFbrReady` returns false, so
challans sit in "Setup Required" and no invoice reaches PRAL. The pressure to
complete it comes from the workflow, not the form. The FORMAT is still enforced
the moment a value is entered, because a wrong one fails at FBR rather than here.

**A nullable flag has to be nullable on BOTH DTOs.** Retiring the
tenant-isolation switch left the form sending `isTenantIsolated: null` on every
save. `UpdateCompanyDto` was made nullable for it; `CreateCompanyDto` was not —
so an explicit null could not deserialize into its `bool`, which failed the
whole DTO with "The JSON value could not be converted to System.Boolean" and
broke New Company outright. It reached production. When a form stops sending a
field, check every DTO that field binds to, and prefer OMITTING the key to
sending an explicit null: a screen that does not show a setting should say
nothing about it. Pinned by `test_company_create_minimal.py`.

---

## A placeholder is seen by every tenant (2026-09-23)

**Never put a real company, client, supplier, person, bank or tax identifier
into a placeholder, hint, sample or default anywhere in the UI.** Placeholder
text is shipped in the bundle, so it is not scoped to anything: whatever it
names is shown to every operator of every tenant, on a screen that has nothing
to do with that name.

Found live on the PO Format dialog, where the Format name field read
`e.g. Lotte Kolson PO` — one tenant's customer, displayed to a different
company while it created its own format. The Company form did the same with
`e.g. HAKIMI TRADERS`, so tenant #1's name greeted every other tenant.

- **Describe the shape, or invent one.** `e.g. Standard PO layout`,
  `Your trading name, as it should print`. If an example must look like an
  identifier, make it visibly fake — `1234567890123DI000001`, not a number
  copied from a real document.
- **This covers more than `placeholder=`**: helper text under a field, a
  `title=` tooltip, an empty-state line, a seeded default, and the print-template
  editor's preview fixtures (`utils/templateSampleData.js` — keep it on
  "SAMPLE COMPANY" / "Sample Client Pvt Ltd").
- **A real bank name is a leak too.** `e.g. Meezan A/C 1234` tells every tenant
  where somebody banks; `e.g. Bank current account, Cash` says the same thing
  and tells nobody anything.
- **The repo is PUBLIC, so this is also a disclosure rule, not only a tenancy
  one.** A customer's name in a placeholder is committed, pushed and searchable.

When adding a field, read the placeholder back and ask who it names. If the
answer is anyone real, it does not ship.

---

## Never name production in a tracked file

**This repository is PUBLIC.** The production databases sit on a public host
whose subdomain IS the database name, and the SQL username is the database name
too — so a database name written into a comment, a guide or a docstring hands
out two thirds of a working credential. The MonsterASP FTP hosts are the same
shape.

**Never commit** a production database name, SQL host, FTP host, login,
password, API key or FBR token — not in prose, not in a code comment, not in a
migration comment, not in a docstring, not in a commit message. Write a
placeholder:

```
<master-prod-db>   <customize-prod-db>   <importer-prod-db>
<prod-sql-host>    <prod-ftp-host>
```

Real values live in the gitignored `production.databases.json` and in GitHub
Actions secrets. `RESTORE FILELISTONLY` reads the real logical names straight
out of a backup, so a runbook never needs to state them.

`python scripts/verify_no_production_identifiers.py` enforces this — run it
whenever you touch docs, comments or scripts. Deliberate exceptions live in an
explicit list inside that script, each with a reason saying what would have to
happen for it to go away.

**Scrubbing after the fact is not a fix.** It cleans the current tip; the names
stay in the pushed history and are recoverable from it. That is why the rule is
"never write it down", not "clean it up later" — on 2026-09-09 a scrub across
16 files was needed precisely because that had not been the rule.

---

## One commit does one thing, and the subject says what (2026-09-22)

`8e1d8d5` has the subject "Refuse to delete an item type that still holds
stock". It also deleted **3,576 lines of print templates** — the 15 bill and 15
sales-tax-invoice starter designs and both shipped defaults — replacing them
with colour variants of one generated layout. Nobody reviewed that, because the
subject never mentioned it. It shipped, and sat in production for four days
until an operator reported that all the starter templates were gone and every
document now printed as the same unfamiliar layout.

- **One commit, one change.** Stage explicit paths — `git commit -F <msgfile> --
  <paths>`. Never `git add -A`. That was already the rule for a tree with
  several agents in it; it is the rule with one agent too, for exactly this
  reason.
- **Read `git diff --stat` before every commit and account for every file.** A
  file you cannot justify in the subject line does not belong in the commit.
- **Deleting is a change in its own right.** A refactor that removes
  user-visible variety — designs, templates, presets, sample data, starter
  content — is never a side effect of something else. It gets its own commit,
  its own subject, and the maintainer's agreement BEFORE it is written.
- **A generated variant is not a replacement for a hand-made one.** Fifteen
  designs that differ only by an accent colour are one design with fifteen
  names, and the operator reads that as fourteen designs missing.

## A test rewritten to fit the change proves nothing (2026-09-22)

The same commit rewrote `myapp-frontend/scripts/test-print-stamps.mjs` to assert
that every bill and tax layout has exactly eight bare `<th>` and prints a
per-line GST column — which is to say, that every layout IS the new single
template. The suite passed. The wipe looked verified, because the wipe had been
written down as the expectation.

- **When a change makes a test fail, the first question is whether the test is
  right** — and that answer goes to the maintainer, not silently into the test
  file.
- **Re-baselining a test in the same commit as the behaviour it guards destroys
  the only evidence anyone had.** If both genuinely must move, say so in the
  commit body and name what the assertion used to protect.
- **Assert the contract, not one implementation's shape.** "An item table
  exists, the document subtotal / GST / grand total render, no `NaN`" survives
  fifteen different designs. "Exactly eight `<th>`" blesses the one layout it
  was written against and blocks every other.

---

## UI themes — every screen is built from the kit (2026-10-03)

The admin UI has selectable themes (Classic = default/original, Workspace =
compact), chosen per user per browser from the account menu or Profile →
Appearance. **Read `docs/UI_THEMES.md` before changing how any screen looks**, and
use the `create-ui-theme` skill to add a theme.

- Screens are built from `myapp-frontend/src/ui/Kit.jsx` (PageHeader, CompanyPicker,
  Button, Toolbar/SearchBox, Field, Card, TableWrap + `k-table`, Tabs, StatCard,
  Facts, EmptyState/Loading/Alert). Usage rules: `myapp-frontend/src/ui/KIT_GUIDE.md`.
- A theme changes TOKENS only (`--k-*` in `ui/kit.css`; `--ui-*`/`--sc-*` read with
  the original value as fallback). Never fork a component per theme; never drop a
  field, column or action to fit a layout.
- Every client/supplier picker is `SearchableClientSelect`, every GL-account picker
  `AccountSelect`, other long lists `SearchableSelect` — all on `Components/ComboBox.jsx`.
- Classic must keep looking like the product users know. **Every UI change is checked
  in EVERY theme (Classic, Workspace, Aurora, Midnight) at 375 / 768 / 1280 before it
  is called done** (maintainer's rule, 2026-11-18): no error, no sideways scroll, no
  clipped or wrapping button labels, and every colour taken from a theme token so it
  follows the theme. A fixed hex on a pill or box reads fine in Classic and becomes a
  bright patch on Midnight's dark cards (the costing pill, 2026-11-18).

## Performance: what is cached, compressed and kept warm (2026-11-20)

Full audit, per-screen baseline and the risks weighed: `docs/PERFORMANCE_AUDIT_2026_11_20.md`.
The time on production is network round trips and payload size, not server work
(every endpoint is 10–60 ms on a same-machine database), so the rules are about
transport:

- **API reads are compressed, and only reads.** `Middleware/ApiCompressionMiddleware`
  runs for `GET` under `/api`, never `/api/auth` or `/api/mcp`: a response that
  carries a token is not compressed (BREACH). Do not widen that branch to POSTs
  or to the sign-in routes. It holds JSON and sends it in ONE write; non-JSON
  (PDF, Excel, attachments, streams) passes straight through.
- **Do not swap it for the framework's `UseResponseCompression`.** That was
  shipped first and measured on production: it sends a compressed response in
  more than one small write, and every single-call screen got ~170 ms slower
  (a 0.14 s call became 0.32 s). `ApiCompressionMiddlewareTests` pins the
  behaviour; measure on production, not localhost, before changing it.
- **Only fingerprinted files are long-lived.** `/admin/assets/*` is
  `immutable`; `index.html` and `runtime-env.js` are `no-cache`, which is what
  makes a deploy show up on the next load. A new static file whose name does
  not change per build must NOT get a long `max-age`.
- **No business data is cached on the server.** A dashboard figure that lags a
  posted bill is a wrong figure, and a cached session or company check delays a
  revocation, which the isolation invariant forbids.
- **`KeepWarmService` pings the site's own address** so the host does not unload
  it (first screen after idle measured 4–10 s per call). It only accepts the
  hosting platform's domain or `KeepWarm:Host`; `KeepWarmOriginTests` pins that.

---

## Anti-patterns I keep finding (don't repeat them)

- ❌ Naming a production database / SQL host / FTP host in any tracked file (prose, code comment, migration comment, docstring). The repo is PUBLIC and the database name is also the SQL username — use a placeholder; `scripts/verify_no_production_identifiers.py` fails on it.
- ❌ Trusting `dto.CompanyId` from request body without `_access.AssertAccessAsync`
- ❌ Treating a company id, tenant id, user id, header or MCP argument as proof of access, or falling back to "all companies" when scope is missing (see the INVARIANT at the top)
- ❌ Inferring unrestricted access from a role NAME ("Administrator") — only the seed admin's configured id carries an exception, and only the ones listed in the INVARIANT table
- ❌ Grouping dashboard aggregates by `ClientId+Name` (causes duplicate rows on Common Clients)
- ❌ Returning `ex.Message` to the client (leaks internals — log + return a generic message)
- ❌ A single SQL batch that adds a column AND references it (fails at parse time)
- ❌ Action buttons rendered without permission check (operator sees a button that 403s)
- ❌ `whiteSpace: "nowrap"` + `textOverflow: "ellipsis"` on user-supplied names (collapses similar-prefix names visually)
- ❌ Retrying POSTs to FBR (can issue duplicate IRN)
- ❌ Logging passwords / JWTs / FBR tokens (use `SensitiveDataRedactor`)
- ❌ Cross-tenant entity links (`Invoice.ClientId` pointing at a `Client` whose `CompanyId` doesn't match)
- ❌ Letting unrelated files ride along in a commit — read `git diff --stat` and account for every one
- ❌ Re-baselining a test in the same commit as the behaviour it guards (the regression becomes the expectation)
- ❌ Replacing distinct hand-made designs / templates with generated variants of a single layout
- ❌ A real company / client / bank / tax number in a placeholder, hint or sample — it ships in the bundle and every tenant sees it

---

## Quick reference: where to look

| Need | File |
|---|---|
| Add a permission key | `Helpers/PermissionCatalog.cs` |
| Add a tenant guard | use `ICompanyAccessGuard` (registered in `Program.cs`) |
| Clamp page size | `Helpers/PaginationHelper.cs` |
| Redact a new sensitive field | `Helpers/SensitiveDataRedactor.cs` |
| Add CSV-safe export | `Helpers/ExcelTemplateEngine.cs:CsvSafe` |
| Validate an image upload | `Helpers/ImageUploadValidator.cs` |
| Retry on number collision | `Helpers/NumberAllocationRetry.cs` |
| Encrypt at rest | `Helpers/FbrTokenProtector.cs` + EF value converter in `AppDbContext` |
| UI themes, kit, adding a theme | `docs/UI_THEMES.md`, `myapp-frontend/src/ui/KIT_GUIDE.md`, `.claude/skills/create-ui-theme` |
| Audit doc + phased fix plan | `AUDIT_2026_05_13_SECURITY.md` |
| Verify all the above | `scripts/verify_audit_2026_05_13_security.py` |
