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

The database comes from the branch (see Environments above) — nothing to edit.
Startup logs `Effective database connection: <server> / <database>`; if that is
not what `docs/ENVIRONMENTS.md` maps to the current branch, stop and find out
why before doing anything else.

```bash
# Backend (Development env loads appsettings.Development.json → Jwt:Key;
# the connection string comes from local.databases.json via the branch)
ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls "http://localhost:5134"

# Aim one run at a scratch database instead (skips the branch map entirely)
ConnectionStrings__DefaultConnection="Server=.\MSSQLSERVER02;Database=Scratch;Trusted_Connection=True;TrustServerCertificate=True;" \
  ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --urls "http://localhost:5135"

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

The tree those keys appear in, and how to add one, is §2b. Read it before
adding or moving any permission.

### 2b. The permission structure — every feature, every bug fix (2026-10-20)

Admins who set up roles are not technical. They find a permission by where
the screen sits in the SIDEBAR, and they read its label as an instruction.
So the role editor is one fixed tree:

```
SECTION        (permissionSections.js)   = a sidebar group, sidebar order
  MODULE       (catalog, 2nd string)     = the screen / menu item, as named in the menu
    PAGE       (catalog, 3rd string)     = a part of that screen or a task
      ACTION   (catalog, 4th string)     = what the user may DO, in their words
```

Sections, in this order and no others:
**Dashboards, Stock, Sales, Purchases, Accounting, Reports, Master Data,
Settings, Administration.** (Stock is the home of the Inventory screen and its
tools; everything else matches the sidebar group of the same name.)

**Adding a permission (new feature, new screen, a bug fix that needs a new gate):**

1. **Key** — `area.page.action`, lower-case, never renamed once shipped (roles
   hold grants by key; a rename silently revokes it for every role). Add it to
   `Helpers/PermissionCatalog.cs` NEXT TO its module's other keys, in the order
   the user meets them: see, add, edit, delete, print, then special actions.
   The editor shows them in catalog order, not alphabetically.
2. **Module** — the screen's name exactly as the sidebar shows it ("Delivery
   Challans", "Clients", "Import Costing"). A permission belongs to the screen
   where its BUTTON is, not to the service that implements it: the customer
   opening balance is enforced in `CustomerLedgerController` but its button is
   on the Clients screen, so it is `Clients > Opening balance`. Reuse an
   existing module whenever the screen exists; a new module only for a new
   menu item.
3. **Page** — a part of the screen or a task ("FBR filing", "Opening stock",
   "Letters of Credit"). Never "Manage", "List", "Page" or "View".
4. **Action** — plain words for what the user does: **See / See list, Add,
   Edit, Delete, Print / PDF, Download Excel, Import, Assign**, or a short
   phrase for anything special ("Submit to FBR", "Sell more than is in stock",
   "Copy to another company"). Never View / Create / Update / Manage / Read /
   Allow, and never CamelCase.
5. **Description** — one sentence saying what it lets the user do, shown as
   the checkbox tooltip.
6. **A new module** — add `{ key: "<Module>" }` to its section in
   `myapp-frontend/src/config/permissionSections.js`, in sidebar order.
7. **Gate both ends** (§2): `[HasPermission("key")]` on the action and
   `has("key")` / `<Can>` on the button. One feature = one tick: if the button
   opens a dialog that reads data, the read endpoint takes the SAME key, or
   the admin has to discover a second permission elsewhere in the tree.
8. **Run `python scripts/verify_permission_sections.py`.** It fails on: an
   unlisted or stale module, a section out of order, a duplicate or
   badly-shaped key, a CamelCase or developer-word label, two keys with the
   same Module > Page > Action, and any key the code checks
   (`HasPermission`, `has()`, `<Can>`, nav `permission:`) that is not in the
   catalog.

**Regrouping or relabelling is safe** — module, page and action are display
text; `RbacSeeder` updates them by key on startup and grants are untouched.
Changing a KEY is not safe; do it only with a migration that moves the grants,
and only when the maintainer asks. Prove a regroup changed nothing by
comparing every role's key list before and after.

### 3. Mobile-first UI

- Grids: `gridTemplateColumns: "repeat(auto-fit, minmax(min(220px, 100%), 1fr))"` — collapses to one column on phones with no media queries
- Test at **375px** (phone), **768px** (tablet), **1280px** (desktop)
- Long names: `display: "-webkit-box"; WebkitLineClamp: 2; WebkitBoxOrient: "vertical"` — DO NOT use `whiteSpace: "nowrap"` + `textOverflow: "ellipsis"` on user-supplied strings (it collapsed "MEKO FABRICS" and "MEKO DENIM" into identical-looking rows, see dashboard incident 2026-05-13)
- Tap targets ≥ 44×44 px
- Picker dropdowns: full-width on phone (`flex: 1`), capped on desktop (`maxWidth: 260`)
- Icon buttons: **always verify the icon actually renders** before shipping (DOM-measure the `svg` width > 0, or reload) — a green build is not visual proof; screenshots are broken on this machine. For NEW fixed-size icon-only buttons prefer the house pattern `display: "grid", placeItems: "center"` with a fixed `width`/`height` (copy `iconBtn` from `WithholdingTaxReceiptsPage.jsx`) and pass an explicit `size` — it's the convention and a cheap hedge against the rare flex/SVG sizing quirk. (An audit of 115 icon buttons found 0 real collapse bugs, so `inline-flex` is NOT broken — don't go refactoring existing inline-flex icon buttons.)
- Reuse existing filter/select styling — pass `style={dropdownStyles.base}` to shared components like `DivisionSelect` (a bare `<DivisionSelect>` renders an unstyled native `<select>`).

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

### 5b. Copy Document

`Services/Implementations/DocumentCopyService.cs` is the ONLY place a document
is copied or converted. It maps a source onto the destination's existing
create-DTO and then calls that document's own `CreateAsync` — numbering,
validation, stock and GL posting must never be re-implemented there. Where a
conversion already exists (quote→order, order→challan, order→bill) the copy
delegates to it rather than re-deriving the mapping.

The supported source→destination matrix, the UI labels, and the permission key
per type live in `Helpers/DocumentCopyTypes.cs`. Adding a pair means adding a
mapper + a matrix entry + a case in `scripts/test_document_copy.py` — never a
branch in a controller. Copy lineage is written to the nullable
`CopiedFromType` / `CopiedFromId` columns (plain columns, not FKs, since the
source may be a different entity).

### 5b-2. HS code master — reference data, NOT tenant data (2026-08-30)

`Models/HsCode.cs` is the installation-wide tariff master, filled by
`Services/Implementations/HsCodeService.cs` from FBR's `/pdi/v1/itemdesccode`.
It exists so item-type classification does not depend on FBR at all:

```
HsCode (master) → ItemType → company documents → FBR submission (optional)
```

Rules:

- **Nothing in the HS path may be gated on `Company.FbrEnabled`.** That flag
  decides whether invoices are SUBMITTED, nothing else. The HS Code field on the
  Item Type form renders for every company; only Sale Type stays FBR-gated.
- **The import is an upsert keyed on `HsCode.Code`** and never deletes. Pressing
  the button twice must add zero rows — `scripts/test_hscode_master.py` pins
  that. It creates a placeholder `ItemType` per new code
  (`IsAutoGenerated = true`, `IsFavorite = false`).
- **`ItemType` is a GLOBAL catalog**, so those ~7.8k placeholders are excluded
  from `GET /api/itemtypes` unless `includeAutoGenerated=true` (server-capped at
  200). **Never remove that filter** — every document picker renders the whole
  result it is given, and the un-adopted placeholders would bury the real items.
  `IsFavorite` is the adoption signal (`!IsAutoGenerated || IsFavorite`), NOT
  `IsAutoGenerated` alone: that flag records who made the row and is never
  cleared, so filtering on it hid a renamed placeholder forever.
- **The Item Catalog screen is the exception, via `GET /api/itemtypes/paged`**
  (2026-09-02). It pages server-side and searches server-side, so it shows
  EVERYTHING in one list — typed by hand, HS-import placeholder,
  spreadsheet-imported — with no "show placeholders" switch. Ordering there is
  SQL-side (`IsFavorite desc, Name, Id`); the pickers' on-hand-first sort cannot
  apply, because on-hand is computed after the page is fetched. `ItemTypeDto.
  IsAutoGenerated` is exposed read-only so the list can badge a row's origin.
- **The published tariff has no unit column**, so on a tariff-loaded
  installation an HS code cannot auto-fill a UOM. `TaxMappingEngine` therefore
  falls back to `CatalogUomSuggestion`: the unit this installation's other item
  types under the same 4-digit heading already use. It fills an EMPTY field
  only, carries no `UOM_ID`, and the form says where it came from. Do not
  re-introduce copy that promises an auto-fill unconditionally. The filter is
  `!it.IsAutoGenerated || it.IsFavorite`, NOT `!it.IsAutoGenerated`:
  `IsAutoGenerated` is never cleared (it records that the HS import made the
  row), so filtering on it alone hid an ADOPTED placeholder forever — renaming
  one, giving it a unit and ticking "show in dropdowns" still never reached a
  picker, which left an imported catalogue unusable. `IsFavorite` is the
  adoption signal.
- **Pickers search the server.** `SearchableItemTypeSelect` filters the parent's
  curated list client-side AND, once two characters are typed, queries
  `/api/itemtypes?includeAutoGenerated=true&search=…`. Without that a code the
  server never sent can never be found, however hard the operator types.
- **There is exactly ONE place a UOM is resolved:**
  `TaxMappingEngine.GetValidUomsForHsCodeAsync` — local HS master, then the
  company token, then the installation reference token. `/itemtypes/fbr-hints`
  used to bypass the master and try only the company's token, so a company with
  FBR off got no unit even when the master held it; because the Item Type form
  gates Update on a non-empty unit, that also made the form unsaveable. Do not
  reintroduce a second UOM path.
- **Credentials come from the installation, not a tenant.** The reference token
  lives in `SystemSettings` (`Fbr.ReferenceToken`), encrypted with the same
  `IFbrTokenProtector` as `Company.FbrToken`, and is used ONLY for read-only
  catalogs. Never borrow another tenant's token for it (audit H-9).
- **There is a token-free path, and it is the default one to reach for.** Every
  PRAL `pdi/*` endpoint answers `401 Missing Credentials` without OAuth, so an
  installation that has never been issued a token could not classify anything.
  FBR publishes the Pakistan Customs Tariff as an open PDF; that is parsed
  offline by `scripts/build_hscode_dataset.py` into
  `Data/HsCodes/pakistan-customs-tariff.csv`, embedded in the assembly, and
  loaded by `ImportFromTariffAsync` — same upsert contract as the FBR import.
  It brings NO UOMs: the tariff has no unit column. Regenerate it once a year
  when FBR publishes a new tariff.
- **The HS picker searches the local tariff FIRST, then FBR** (2026-09-08).
  `HsCodeService.SearchWithFbrFallbackAsync`: a code the operator has typed in
  FULL that the master does not hold triggers one throttled fetch of FBR's
  `itemdesccode` catalog, folded into the master, so the code they pick is one
  FBR accepts. Two codes off a client's stock sheet (`9405.9010`, `8513.6019`)
  turned out to be in neither — genuinely dead codes, and the picker now proves
  that rather than leaving the operator guessing. PRAL has no per-code search,
  so the only fetch available is the whole catalog: that is why it fires on a
  complete code only, is throttled to once per 10 minutes installation-wide,
  and is self-healing (one miss fixes the master for every later caller,
  including the opening-stock import).
- **That refresh is ADD-ONLY, and must stay that way.** `UpsertAsync` also
  refreshes the description of a code it already knows — correct when an
  operator presses "Import HS Codes" and asks for FBR's version, wrong as a
  silent side effect of typing. FBR's `itemdesccode` carries the CHAPTER
  heading ("FURNITURE; BEDDING, MATRESSES…") where the embedded Pakistan tariff
  carries the leaf ("Of chandelier"), so letting it through rewrote 7,590
  precise descriptions into useless ones the first time this ran. Pass only
  codes the master does not have.
- **Rank code matches above description matches in the picker.** Description
  matching is a substring, so searching `45` used to answer `2903.4700` first —
  "245fa" inside a chemical's name — and the ranking has to happen BEFORE
  `take`, or the codes the operator is typing are the ones thrown away.
- **Pakistan splits some WCO subheadings into national lines**, so `8536.5000`
  and `7318.1500` genuinely do not exist while `8536.5010` and `7318.1510` do.
  A fixture that invents a code is rejected by master-first validation and the
  failure looks like an importer bug — it is not.
- **HS validation is master-first**: once the master holds rows, a code missing
  from it is rejected. The old PRAL/format fallback only applies while the
  master is empty. Test fixtures therefore have to use REAL tariff codes.
- `Company.FbrEnabled` now defaults **false** on the model (new companies start
  with FBR off). `UpdateCompanyDto` still defaults true on purpose — an update
  that omits the field must not switch a live tenant's FBR off.

### 5b-2b. The catalog is global in STORAGE, scoped in VISIBILITY (2026-09-09)

`ItemType` still has no `CompanyId` and must not grow one — the HS tariff master
lives in that table and is installation-wide reference data. But an installation
serves unrelated tenants, and every picker was listing every tenant's product
names, because passing `companyId` only ever changed the SORT.

- **Membership is DERIVED, not owned.** `ItemTypeRepository.CompanyItemTypeIds`
  unions the company's `CompanyItemTypeSettings` registrations with every table
  that references an item: openings, stock movements, invoice lines and their
  filed-book adjustments, purchase lines, debit notes, goods receipts, challan
  lines, order lines, quote lines. Adding a new document type that carries an
  `ItemTypeId` means adding a leg here, or its items vanish from their owner's
  picker.
- **It is an `IQueryable`, composed into the caller's query as one
  `IN (SELECT …)`.** Materialising thousands of ids and passing them back as
  parameters would not survive the paged screen, which filters, counts and
  orders in SQL.
- **NULL and EMPTY mean different things.** Null is an internal caller (a
  seeder, an importer, the parameterless overload) asking for the installation.
  An empty list is a USER who can reach no company: they get the tariff and
  nothing else, never everything. Getting this backwards turns the guard into a
  no-op for exactly the caller it exists for.
- **The scope is the caller's ACCESSIBLE SET, not one company.** `GET
  /api/itemtypes` without a `companyId` already aggregated on-hand across
  `GetAccessibleCompanyIdsAsync`; the visibility filter reuses that set, so
  omitting the parameter can no longer widen the answer past the caller's
  tenancy.
- **An un-adopted HS placeholder (`IsAutoGenerated && !IsFavorite`) stays
  visible to everyone.** It is FBR's published tariff, owned by no tenant, and
  hiding it would stop a company classifying its first item. Adoption
  (`IsFavorite`) makes a placeholder that company's own row and scopes it — the
  same adoption signal §5b-2 already turns on.
- **Creating an item REGISTERS it.** `EnsureRegisteredAsync` writes a
  `CompanyItemTypeSetting` with `Mode = Default` whenever a create or update
  carries a companyId, independent of `WriteCompanyOverlay`. Membership is
  otherwise derived from documents and a new item has none, so without this the
  company that typed an item could not see it in the picker it was typed into.
  `Mode = Default` is ignored by `GetStockTrackedItemTypeIdsAsync`, so this
  records ownership and changes no tracking behaviour.
- Suite: `scripts/test_tenant_isolation.py` suite 18 — and it is deliberately
  half positive checks (the creator sees it; a user who can reach both companies
  sees it; the tariff reaches both), because a suite that only proved things
  were hidden would pass just as well if everything were hidden.
- **By-id reads and writes use the same membership** (2026-10-03,
  `Helpers/ItemTypeMembership` -- the ONE definition, which the repository's
  picker filter now calls). `GET/PUT/DELETE /api/itemtypes/{id}` answer 404 for
  an item the caller's companies do not hold, and `PUT`/`DELETE` refuse (400) an
  item a company OUTSIDE the caller's access also holds: the row is shared, so a
  rename or reclassification rewrote that other tenant's unfiled bill lines.
  Propagation to lines is limited to the caller's companies as a second wall. A
  company that wants its own wording sets `DisplayName`. The seed admin reaches
  every company, so is never "outside". Writes that would REGISTER an item
  (opening upsert, adjust, itemtype-policy) require it to be visible first. GD
  costing lines are a membership leg too.
- **Global lookups answer from the caller's data only**: `/api/lookup/items*`
  returns descriptions the caller's companies used on a document line or that
  name an item they hold; the HS search names only a visible item. Audit logs and
  parser feedback (customers' PO PDFs) are scoped to the caller's companies for
  everyone but the seed admin -- any role editor can grant those permissions.
  Suite: `scripts/test_tenant_isolation.py` suite 21.

### 5b-3. Spreadsheet import — layouts are data, not code (2026-09-01)

`Services/Implementations/OpeningStockImportService.cs` and
`CustomerLedgerImportService*.cs` read a workbook through an `ImportProfile`:
a saved, versioned JSON mapping matched by a structural fingerprint, exactly as
`POFormat` does for PO PDFs. A new workbook shape is a new PROFILE, never a new
branch in the parser.

- **Preview takes the file; commit takes the reviewed rows.** Commit never
  re-reads the upload, so what the operator approved is what lands.
- **Opening stock groups on the HS CODE, not the item name** (2026-09-02).
  An `ItemType` is identified by its code, so every sheet row under one code
  resolves to the SAME item type at commit — and `UpsertOpeningBalanceAsync`
  SETS rather than adds (it must, or re-importing a corrected sheet would
  double the figures). Grouping by name therefore produced one preview row per
  name and the last one written silently overwrote its siblings' balance. On
  the client's sheet that lost 11 items and 2,312,996.50 of stock value: 8
  codes carried more than one product name (4 under 8543.7090, 3 under each of
  8513.1090 / 8413.2000 / 8481.1000). Rows with NO code still group on the
  name. The merged row names what it folded in, so a four-into-one merge is
  visible rather than silent. Pinned by `scripts/test_spreadsheet_import.py`.
- **A re-import does NOT remove balances it did not touch.** Changing the
  grouping therefore strands the old rows: 41 per-name balances become 38
  per-code ones, and the 3 orphaned `8481.1000` rows keep their values
  alongside the merged one. Clear a company's opening balances before
  re-importing after any grouping change.
- **Two duplicate defences, because they catch different things.** Identical
  bytes are stopped by the filtered unique index on
  `ImportRun (CompanyId, Kind, FileSha256) WHERE IsSuperseded = 0` — in the
  database, so two concurrent commits cannot both win. A re-exported copy has
  different bytes and identical content, so preview also compares what is
  already there and refuses a run where nothing is new. A file that has
  genuinely GAINED rows must still import.
- **Amounts are rounded to stored precision (2dp) while building the preview.**
  Otherwise the reconciliation compares a figure at a precision the system
  cannot keep, and paisa-level differences appear only after the import. The
  ledger's per-customer tolerance therefore scales with document count
  (`ToleranceFor`) — one paisa per document, since each stored document can
  differ from the sheet by up to half a paisa.
- **The ledger will not import a customer that does not reconcile** against the
  workbook's own index sheet. A reporting import fails as a plausible wrong
  number rather than a crash, so this check is the feature, not a nicety.
- **Receipts import as a single `OnAccount` allocation.** These workbooks never
  record which invoice a payment settled; linking them would invent an
  unauditable fact.
- Commit sets `Company.GlLockDate`. Without it `GeneralLedgerService.EnableAsync`
  refuses to enable the GL on the company afterwards (migrated invoices +
  non-zero openings + no lock date).
- Operator runbook: `SPREADSHEET_IMPORT_GUIDE.md`.

### 5b-3b. THE opening stock sheet is one layout, found by heading (2026-09-08)

There is exactly ONE built-in opening-stock layout, published as
`myapp-frontend/public/templates/opening-stock-template.xlsx` and described in
`SPREADSHEET_IMPORT_GUIDE.md`. Do not add a second layout for a client whose
column order differs.

- **`LotRowsMapping.HeaderAliases` corrects the column numbers against the
  sheet's own heading row.** Numbers stay the contract; aliases only relocate.
  Two real accountants agreed on everything from the Price column rightwards and
  swapped the four identity columns (`Items, Sub cat, 4 Digit Hs Code, 8 Digit Hs
  Code` vs `4 Digit Hs Code, 8 Digit Hs Code, Description, Sub Category`), and
  titled one column `GDs No` against `GD Number`. Fixed numbers made the second
  file import the heading `9506` as a product name.
- **Aliases are resolved for ALL fields first and applied together.** Applying
  them one at a time cannot express a SWAP — whichever moved first found the
  other's column occupied and declined, leaving the layout half corrected. A
  heading matching zero or more than one column leaves the mapped number alone,
  which is what makes it safe to alias `balanceQty` (`Bal Qty` is unique on one
  sheet, and plain `Qty` appears three times on the other).
- **Columns 10-21 stay pinned by POSITION.** `Qty`, `Rate` and `S.Tax` each
  appear once per Opening / Consumed / Balance block, so no heading can say which
  block is meant; the row-2 band labels are for humans. Only the BALANCE block
  drives the import.
- **Every relocation is a preview warning.** A silently relocated column is how a
  wrong column becomes a confident wrong import.
- **The heading row is never data**, whatever `firstDataRow` says. `ReadLots`
  starts at `max(firstDataRow, headerRow + 1)` and warns. The scaffold's old
  `firstDataRow: 2` against a `headerRow: 3` imported the heading "Description"
  as a product: one phantom item and a second blocking error.
- **AN UNMAPPED TAX RATE IS A BLOCKING ERROR, not a warning.** If the layout
  has no `balanceTaxRate` and the sheet HAS a rate column, `ReadLots` refuses
  the import and names the column. Sales tax is derived from value x rate
  (§5b-4), so an unmapped rate silently values an entire opening stock at 0%
  — it happened to a live client: 72,737,094.04 of stock, no tax, and a preview
  that looked perfect because every other figure WAS right. There is nothing
  downstream that can catch it. A sheet with no rate column at all still
  imports, so tax-free stock is unaffected.
- **Closing figures mapped before the "Balance" band are warned about.** The
  three blocks repeat Qty / Exl / Rate / S.Tax, so a closing quantity at column
  10 reads the OPENING position and matches the balance only while nothing has
  been consumed. `headerAliases` repairs this by itself ("Bal Qty" relocates
  10 back to 18); an operator-saved layout without aliases gets the warning.
- **Both checks scan the sheet's TOP ROWS, not `headerRow`.**
  `FindRateColumns` / `FindBandStart` deliberately ignore the mapped heading
  row: the layout that omits a tax rate is usually the same one whose
  `headerRow` is wrong, and a guard that trusts it finds nothing exactly when it
  is needed. Learned the hard way — the first cut scanned `headerRow` and did
  not fire on the very layout it was written for.
- **A heading row is recognised by its TEXT, not by `headerRow`.**
  `LotRowsMapping.LooksLikeHeadingText` holds the layout's heading vocabulary and
  `ReadLots` skips any row whose item name matches it AND that has no closing
  quantity. Arithmetic on `headerRow`/`firstDataRow` cannot catch the real case:
  a layout saved with `headerRow: 1` against a sheet whose headings are on row 3,
  reading from row 3, has nothing wrong with those numbers — and the heading row
  then imports as a product called "Description" with HS code "8", whose "No
  closing quantity" error BLOCKS the whole file. The quantity half of the test is
  what keeps a genuine product called "Item" importable. Every skip is a named
  preview warning.
- **`StockSignature` / `StockTokens` are the TEMPLATE's own fingerprint**, so the
  file we hand a client is an exact match. Regenerate both from the template (via
  the identify step) whenever its headings change; the suite's "the shipped
  template recognises itself" case is what catches drift. Keep `StockTokens`
  TIGHT — similarity is Jaccard, so padding it with wording variants LOWERS every
  score (pooling both clients' vocabularies scored them 0.76/0.67; the template's
  own 25 tokens score them 0.92/0.68). Wording belongs in `headerAliases`.
- **`DefaultImportLayouts.SeedAsync` upgrades a built-in whose CURRENT version was
  written by `"system"`**, not `CurrentVersion == 1` — the version test froze the
  moment the seeder itself shipped a v2. Its `changed` test covers every field the
  seeder owns (mapping, name, signature, tokens, notes); testing the mapping alone
  silently skipped a release that changed only the signature.
- **A near-match is offered PRE-SELECTED in the UI.** Selecting nothing fell back
  to `scaffold()`, a five-column stub with no tax, price or lot columns — so an
  operator who corrected the boxes they could see still imported at 0% tax. The
  scaffold is now the house template, and the preview reports what it read.
- **Percent TEXT is a number.** `Helpers/ExcelImport/CellNumber.cs` is the single
  text-to-number parser for both workbook readers, and a trailing `%` means a
  percentage. Two rows of 120 held the literal string `18%`; they parsed as
  nothing and, because a merged item's rate is weighted by value, dragged HS
  8450.9000 from 18% to 14.74% and understated the tax by 115,270.18. Nothing
  looked broken.
- Suite: `scripts/test_spreadsheet_import.py` section 15.

### 5b-3c. A merged stock line keeps its rows (2026-09-08)

Grouping on the HS code is still correct (see 5b-3) and still lossy for
everything else on the row. `Models/OpeningStockLot.cs` keeps one row per source
sheet row against the balance it fed: its own product name, GD number, GD date,
landed unit price, unit, and its own opening / consumed / balance triple.

- **Nothing derives stock from this table.** `StockValuation`, the opening
  balance and the dashboard are untouched — it is the audit trail that says which
  declarations at which costs add up to the position. Do not start reading
  quantities or values from it.
- **Lots are SET, not added**, exactly as the balance is: a re-import deletes the
  balance's existing lots before writing the new ones, or the two would describe
  different sheets.
- **The FK cascades from `OpeningStockBalance` and NOT from `Company`** — the
  balance already restricts on Company, and a second path gives SQL Server two
  cascade routes to one table. `CompanyService.DeleteAsync` needs no change: its
  `ExecuteDeleteAsync` on the balances cascades in the database.
- **`ImportRunId` is stamped after the run is inserted**, inside the same
  transaction, so a lot never carries a null pointing at nothing.
- **`OpeningStockCommitRowDto.Lots` is OPTIONAL.** Commit takes the reviewed rows
  rather than the file, so the frontend passes them straight back; a caller that
  omits them still imports the balance and simply keeps no detail.
- On the two client sheets this preserves 112 product names each, against 78 and
  57 stock lines.

### 5b-4. Stock carries a VALUE, not just a quantity (2026-09-02)

`Helpers/StockValuation.cs` is the only place stock is valued. WEIGHTED AVERAGE,
walked in date order (then by id, so same-day rows apply in the order written).

- **An inward movement may state its own cost** (`StockMovement.UnitCostExcludingTax`,
  `SalesTaxRate`, both nullable). A purchase passes the line's unit price and the
  bill's GST rate; an adjustment up may state a cost; **null means "value me at
  the running average"**, which is why every sale, challan and cost-less
  adjustment path stays untouched.
- **An outward movement is NEVER valued at its sale price.** Selling at a margin
  would drain more value than the goods cost and drive stock value negative
  while quantity was still positive. `RecordMovementAsync` drops a cost passed
  on an `Out` movement rather than trusting the caller.
- **An emptied bin is worth exactly zero.** The last unit out takes whatever is
  left, so rounding cannot leave a stray paisa behind a zero quantity.
- **Sales tax and the inclusive total are DERIVED** (`value × rate / 100`, and
  their sum) everywhere — opening balance, on-hand row, preview. The client's
  own sheet satisfies that identity on every row, so a second stored copy would
  only have somewhere to drift.
- The five figures on the stock dashboard (Qty, Excluding, S.Tax %, Sales Tax,
  Including) and the per-movement money in the movements feed all come from
  `StockValuation` — the feed's figures via its `Step` trace, since a movement's
  cost only exists as part of the walk. Never recompute either elsewhere.
- **A wrong VALUE is fixable without moving goods** (2026-09-02).
  `StockMovementSourceType.Revaluation` is a movement with `Quantity = 0`
  carrying a signed `StockMovement.ValueAdjustmentExcludingTax`. Before it,
  value could only change when quantity changed, so an operator who had counted
  right and valued wrong had nowhere to go.
- **`POST /api/stock/adjust` has two modes**, and `set` is the default the UI
  uses. `set` takes the TRUTH (`targetQuantity`, `targetValueExcludingTax`) and
  the server derives the change from the current position; `delta` takes the
  change itself (`delta`, `valueDelta`). Someone fixing a mistake knows the
  right answer, not the size of their error — the arithmetic is the system's job.
- **In `set` mode the value delta must net off what the quantity movement will
  itself do.** A quantity movement is valued by the walk (outward at the
  average, a cost-less inward at the average), so measuring the money against
  the CURRENT value took it down twice when a correction lowered both figures.
  Predict the post-movement value first, then let the revaluation close the gap.
- **The revaluation's traced amount is POSITIVE and its Direction carries the
  sign**, as with every other movement. Signing it in both places made a
  write-down read as a write-up in the feed and in the reconciliation.
- **The below-zero floor is measured AFTER the quantity movement** (2026-11-16).
  Units added at the running cost bring money in, and the change that takes it
  back off is larger than the value held before them; measured against the
  current figure, a count raised at an unchanged value was refused (and took a
  whole stock-sheet reconcile with it). `valueAfterMovement` /
  `actualAfterMovement` in `AdjustStock`; "delta" mode still measures against the
  position as it stands. Suite: `test_stock_valuation_flow.py` section 5c.
- Two invariants a correction may not break: neither quantity nor value may go
  negative, and **zero quantity may not be left holding money** — the same rule
  the outward path keeps, refused with a message rather than silently dropped.
- Suite: `scripts/test_stock_valuation_flow.py` (78 checks).

### 5b-5. Advance tax, and pricing a bill line from stock (2026-09-02)

**Advance income tax (s.236G / s.236H)** is the MIRROR of the withholding tax
already on `Invoice`, and must keep that shape:

- It sits ON TOP of sales tax and OUTSIDE the FBR sales-tax invoice.
  `Subtotal`, `GSTAmount`, `GrandTotal` and the PRAL payload never move —
  only what is collectible does:
  `Collectible = GrandTotal − WithholdingTaxAmount + AdvanceTaxAmount`.
- Rates live in ONE table, `Helpers/AdvanceTaxRates.cs`: 236G 0.1% / 236H 0.5%
  for an ACTIVE filer, 2% / 2.5% for a non-active one. Charged on the amount
  INCLUDING sales tax (118,000 at 0.1% collects 118).
- The RESOLVED RATE is stored beside the section, so a bill keeps the rate it
  was issued at when the published rates change.
- A half-chosen selection (section with no filer status, or an unknown section)
  resolves to NOTHING rather than charging the buyer on a guess.
- Credit / debit notes are deliberately excluded — advance tax is charged on a
  sale, not on a note adjusting one.
- Print: `advanceTaxAmount`, `advanceTaxSection`, `advanceTaxLabel`
  ("Advanced Income Tax 236-G") and `totalWithAdvanceTax` are on both
  `PrintBillDto` and `PrintTaxInvoiceDto`; the merge fields are seeded at
  RUNTIME by `Data/AdvanceTaxMergeFieldSeeder.cs`, not via `HasData`, because
  the Bill/TaxInvoice merge fields carry hard-coded ids that collide with
  operator-created rows.

**A bill line priced from stock** — the STANDALONE bill only (a bill from a
challan keeps unit-price entry, because the challan already fixed the
quantity):

- The operator enters the line AMOUNT; quantity and rate are derived and shown
  read-only until the amount is cleared.
- `UnitPrice = stock value excluding tax / stock quantity` comes from
  `IStockService.GetValuationsAsync`, which is the ONE weighted-average walk in
  `Helpers/StockValuation`. Never add a second valuation for this.
- Two stored precisions decide the arithmetic, and both matter:
  `InvoiceItem.UnitPrice` is `decimal(18,2)`, so the rate must BE a 2dp figure;
  and a unit without `AllowsDecimalQuantity` can only hold a WHOLE quantity
  (5.5 Pcs is not a thing). So the amount SNAPS to what quantity × rate
  actually makes, and the field shows the snapped figure — that is what keeps
  the bill summing exactly to the amounts on screen.
- Nothing on hand, or stock with no value, reports `canPrice: false` with a
  reason instead of returning a zero the form would divide by.
- **The whole of a bin is a case of its own (2026-09-12).** An amount equal to
  `availableValueExcludingTax` (to the paisa), or the **Bill all** shortcut,
  derives WHOLE units rounded UP from a fractional on-hand (331.9597 -> 332)
  at the rate that makes the line exactly the bin's value.
  `InvoiceService.RoundUpCloseOutBinsAsync` then records the missing fraction
  as a zero-cost `Adjustment` IN inside the create transaction, right before
  the oversell guard, so the sale is an ordinary sale and the bin ends at zero
  quantity and zero value. The fraction is a data artefact, so it is settled in
  the stock ledger, never by letting an integer unit carry a fraction on the
  invoice. Conditions: tracked item, less than one unit short, line total is
  the bin's value to the paisa. Pinned by
  `scripts/test_bill_pricing_advance_tax.py` section E.
- The endpoint is `GET /api/invoices/company/{id}/stock-pricing`, gated by
  `bills.manage.create` — the same reasoning as `last-rates`: if you cannot
  make a bill, you do not need its pricing.
- Suite: `scripts/test_bill_pricing_advance_tax.py` (102 checks).

### 5b-6. Delivering a bill: challans raised AFTER the invoice (2026-09-02)

The reverse of the long-standing challan-then-bill flow, and it must not be
confused with it.

- **`DeliveryItem.InvoiceItemId`** is the per-line link, mirroring
  `SalesOrderItemId` exactly. Delivered = `SUM(Quantity)` over challan lines
  pointing at a billed line, ignoring cancelled challans; remaining = billed −
  delivered. That one sum is what makes all four shapes work: every line on one
  challan, one line in instalments, a single line alone, or a mix.
- **A challan writes NO stock movements.** Outward stock belongs to the invoice
  and V2's buckets are derived from live documents, so raising a challan
  against an already-billed invoice cannot double-count inventory. Do not
  "fix" this by emitting movements here.
- **`DeliveryChallan.InvoiceId` is set on the created challan**, which links it
  to the bill AND keeps it out of the "pending challans to bill" picker — it is
  already billed. The generic challan create path deliberately does not write
  that field (it belongs to the billed-once flow), so
  `CreateChallanFromInvoiceAsync` sets it after creating.
- **An empty `Lines` list means "everything still outstanding"** — the one-click
  case. Otherwise only the lines given, at the quantities given. Over-delivery
  is refused server-side with the figures in the message, whatever the form
  sends.
- **`InvoiceDto.ChallanRemainingQuantity`** is a QUANTITY, not a flag, and is
  filled by a batched query on the paged list (`AttachChallanRemainingAsync`).
  The card and the table both hide the action when it reaches zero; a partly
  delivered bill keeps it for the rest. A migrated bill reports zero — it has
  no line items to deliver.
- The new FK is `Restrict`, so `CompanyService.DeleteAsync` unlinks
  `DeliveryItems.InvoiceItemId` before deleting invoice items. Without that,
  deleting a company that ever delivered a bill fails with a 500 — the same
  trap `CompanyItemTypeSettings` had.
- Suite: `scripts/test_challan_from_bill.py` (27 checks).

### 5b-7. Editing a bill, and what each tab may change (2026-09-03)

`EditBillForm.jsx` serves the Invoices screen's edit and the read-only view
(one screen since 2026-10-28, §5b-22: it always runs in bill mode, and the FBR
adjustment overlay is never written from the importer). Rules it must keep:

- **A bill list is ordered by when the row was WRITTEN**
  (`CreatedAt desc, Id desc` in `InvoiceRepository`), not by invoice number.
  Imported history sits in the reserved 900001+ band, so ordering on the number
  put every migrated document ahead of the bill raised a minute ago — on a real
  import that is hundreds of rows, i.e. the operator's own bill on the last page.
- **A challan raised FROM a bill does not make that bill challan-driven** — on
  the SERVER as well as in the form. `UpdateAsync` tested
  `invoice.DeliveryChallans.Any()` and froze a plain standalone bill's items the
  moment a delivery was recorded; it now tests the lines. What has already gone
  out is protected instead: a delivered line may not be removed, and a kept line
  may not drop below its delivered quantity (which is also what keeps the
  `Restrict` FK on `DeliveryItems.InvoiceItemId` from turning an edit into a
  500). Billing exactly what was delivered is allowed.
- **The same direction test, in the form.**
  The direction is read from the LINES: a bill BUILT from a challan has
  `InvoiceItem.DeliveryItemId` set, while the reverse flow sets
  `DeliveryItem.InvoiceItemId` and only adds a challan number. Judging by
  `challanNumbers` alone locked a plain standalone bill's buyer and its
  add/remove-items the moment a delivery was recorded, and told the operator to
  go and edit the challan instead.
- *(Historical, before the one-screen merge.)* **The Invoices tab was not read-only when FBR was off.** It used to shadow
  `readOnly` (`groupingOnly`), which left a "View Bill" screen with no Save at
  all — a misclassified line could only be fixed from the Bills tab. It now
  behaves as it does with FBR on: item type, quantity, unit price and the line
  amount are editable, and the total-preservation guard holds the bill's own
  total, so a stock movement can be re-pointed but never invented.
- **An entered line AMOUNT is the source of truth, and the UOM does not touch
  it** (2026-09-03). The quantity is rounded to a WHOLE number and the rate
  carries the remainder at `UnitPrice`'s 12 decimals, so `Quantity x UnitPrice`
  rounds to the typed figure at `LineTotal`'s 2dp — 100 over 3 units is
  33.333333333333 each and books as exactly 100.00. `isDecimalUnit` is
  deliberately NOT consulted here: a decimal-capable unit used to keep 2.5, and
  the amount was then re-snapped to quantity x rate, so the operator's own
  number could move. It still governs a quantity the operator TYPES
  (`QuantityInput`), which is where that rule belongs. The server always
  recomputes `LineTotal = Quantity x UnitPrice`, so the 12-decimal rate is what
  makes the round trip exact.
- **Picking an item type fills the description by `utils/lineDescription.js`**
  (2026-10-28): when the line has none, OR it still reads exactly the previous
  pick's own text (catalog text, not the operator's); typed text is never
  replaced; clearing the item keeps the words. All three invoice forms use it. The create form's save used to ship `itemTypeName || description`
  for the Invoices tab, which replaced a typed description — or one prefilled
  from a sales order — with the catalog name on the way to the server.
- **The line AMOUNT is an input on both tabs, and means different things:**
  on the Bills tab for a plain standalone bill the quantity follows at the
  stock's weighted-average cost (same contract as the create form — whole units
  unless the UOM allows decimals, amount snapped to quantity x rate); anywhere
  else the QUANTITY is fixed and the rate absorbs the change, which is what
  redistributing a bill across lines means.

**Advance tax on an EDIT distinguishes absent from None.** `UpdateInvoiceDto.
AdvanceTaxSection` `null` = the caller did not mention it, so the bill keeps
what it had (an API client editing only items must not silently drop a charge);
`""` = the form's "None", which clears it. Before this, `UpdateAsync` never read
the field at all and recomputed from the stored choice, so the section could
never be set or cleared once the bill existed.

**`getStockPricing(companyId, ids)` takes a COMMA-SEPARATED STRING.** Handing it
an array makes axios send `itemTypeIds[]=84`, which binds to nothing on
`[FromQuery] string?` and returns an empty list with a 200 — the line amount
then silently stops pricing from stock with no error anywhere. The helper now
joins an array itself.

### 5b-8. Payment status is NOT shown anywhere (2026-09-03)

Receipts in these books are taken **on account**, not allocated to an invoice.
So an individual document's `AmountPaid` is usually zero and
`PaymentStatusCalculator.Status` never reaches `Paid` — the status described the
state of the ALLOCATION, not the state of the customer, and read as a debt that
had in fact been settled.

Removed, and not to be re-added without the operator asking:

- the status pill on invoice / bill / note cards and tables (a **Receipts** or
  **Payments** drill-down took its place — what HAS been applied is a fact),
  and the same on purchase bills
- the note picker's status chip and its "Paid only" filter
- the Payment History dialog's Status cell
- the **Sales / Purchase Payment Status** reports — route, export case, service
  method and interface member, not merely unlisted
- **aging**: `GetAgingReportAsync` is now *Customer / Supplier Outstanding
  Balances*. The buckets and the Past Due total measured each document against
  what had been allocated to it, so a settled customer's whole balance sat in
  "90+". The Outstanding report lost its Days-overdue / Age / Status columns and
  its overdue ordering for the same reason.
- the accounting dashboard's aging bucket bars (the total stays — it is a real
  balance — now with an open-document count)
- the customer portal's Status column, detail pill and status filter chips.
  Telling a customer they owe money they have already sent is the most damaging
  place to get this wrong.

**What deliberately REMAINS:** `PaymentStatus`, `BalanceDue` and `DaysOverdue`
on the DTOs, and `PaymentStatusCalculator` itself. `BalanceDue` is load-bearing
for recording a receipt and for the over-allocation guard — removing it breaks
receipts. Nothing renders the status.

A side effect worth knowing: the aging report used to show Past Due
(346,340,796) exceeding Total Receivable (233,005,315), which is impossible.
The buckets were the broken part; the report's total now ties to the Chart of
Accounts A/R balance.

**Eligibility never depends on payment.** A Credit/Debit Note
(`CreateNoteAsync`) and a correction (`CreateSupplementAsync`) are gated at
COMPANY level — FBR-submitted when FBR is on, any valid document when it is off.
Do not reintroduce a "fully paid" test in either.

**The Correct BUTTON is stricter than the server (2026-09-09).** A correction is
a FILING correction — it exists to bill quantity under-reported on a document
FBR already holds — so the button renders only when the company has FBR on AND
that document is `Submitted`, on the Invoices screen, card and table alike (one gate, `utils/invoiceActions.js`). It used
to read `fbrEnabled ? isSubmitted : true`, which offered it on every bill of
every FBR-off company, where there is no filing to correct and an ordinary edit
is the right tool. `CreateSupplementAsync` still accepts the FBR-off case on
purpose (above) — nothing in the API changed, only what is offered.

### 5b-9. Exporting the stock dashboard — the customs-lot stock sheet (2026-09-12)

`GET /api/stock/company/{id}/onhand/excel` → `Helpers/StockExcelBuilder.cs`.

The workbook IS the stock sheet the importer clients keep by hand — the same
layout the opening-stock import reads (§5b-3b), so what the system exports and
what an accountant hands back are one shape rather than two. Three blocks across
one row per item: `A..I` identity, `J..M` **Opening**, `N..Q` **Consumed**,
`R..U` **Balance**, then `X..AF` **Cost of Good Sold** in the same three blocks
× Exl / S.Tax / Vat. Verified cell-for-cell against a client workbook: labels,
merges, row heights and all 32 column widths are identical.

- **A figure the DASHBOARD reports is a VALUE; a figure it does not is the
  client's own FORMULA.** So Balance Qty is `OnHand` and Balance Exl is
  `ValueExcludingTax` — never `=J-N` / `=K-O`, however natural those look on the
  face of the sheet. `StockValuation` clamps value to zero on an emptied bin and
  on a revaluation, so the subtraction can legitimately differ from the walk, and
  a workbook that disagrees with the screen it was taken from is the one failure
  this export must not have. Price, the 4-digit code, Opening/Consumed S.Tax and
  the whole Cost of Good Sold block have no figure on the screen, so they stay
  formulas and recompute as the sheet is edited.
- **The OPENING block is EVERYTHING RECEIVED** — opening balance plus purchases
  since (`TotalIn` / `ValueIn`). The client's sheet has no "received" block: its
  arithmetic is Balance = Opening − Consumed, and folding purchases into Opening
  is what keeps that true on a company that buys as well as imports. On an
  importer whose stock all arrives on GDs, `TotalIn` is zero and the column is
  the opening balance exactly.
- **Cost of Good Sold is MEASURED where it can be, DERIVED where it cannot**
  (2026-09-13). Two shapes, and the measured one wins:
  - **Costed** (`OpeningActualCostExcludingTax > 0`, i.e. the GD costing import
    has priced the item): X is the opening landed cost and AD the on-hand landed
    cost, both stored figures walked by the same `StockValuation` pass, so AD
    DEPLETES as stock sells. Consumed is then `=X-AD` — what the goods that
    actually left cost. This is only sound because nothing else writes into that
    pool: the costing import writes an opening, a hand stock adjustment writes a
    movement, and a purchase bill writes neither. Add a third writer and the
    subtraction silently stops meaning cost-of-goods-sold.
  - **Uncosted**: the client's own arithmetic,
    `cost = selling x rate / (rate + 3%)` — which is exactly what their `=Q/21%`
    does to the consumed block. Verified against their workbook: **110 of 117
    rows to better than 1e-9**; the other 7 are hand overrides (one has X = K,
    no uplift at all). It was NOT obvious — the ratios read as 7/6 and 25/28
    until you see they are `rate/(rate+3)` — and this column shipped empty for a
    day because that was missed.
  - The identity `AD = X - AA` holds in BOTH shapes; only which cell carries the
    formula moves, and every cell stays typed-over-able.
  - **The zero-rate guard is load-bearing.** `selling = cost x (rate+3%)/rate`
    has no meaning at 0% — there is no uplift to unwind — and unguarded it
    reports an exempt item's cost of goods as NIL rather than as its value. The
    client's sheet carries only 18% and 25%, so nothing in it would have caught
    that.
  - Tax and Vat are always DERIVED from the cost beside them at the ROW's own
    rate (§5b-4: never stored twice), so a 25% line is never costed at 18%.
    Vat is a flat 3%, as on the source sheet.
  - This is the one place `OpeningStockBalance.ActualCostExcludingTax` leaves the
    system. Its model comment calls it internal — that still holds for pricing,
    filing and posting; reporting it in a stock sheet is what "so margin is
    answerable" was for.
- **`Claim Month` and `Sub cat` are left blank on purpose.** Nothing in this
  system records either. Do not fill them with a plausible-looking substitute —
  the Summary sheet says they are the operator's.
- **`GDs No` / `GD Date` are stated only where every `OpeningStockLot` under the
  item names the SAME declaration** (`StockController.LotRefsByItemAsync`). The
  export is one row per item, so an item held across several GDs has no single
  answer and naming the first would attribute the whole position to a declaration
  covering part of it. An item bought on purchase bills has no lots and prints
  blank — the same honest answer.
- **The movement drill-down is GONE**, and with it the old
  `stock.movements.view` split: the sheet is one row per item with nowhere to
  nest movements, so `stock.dashboard.export` alone is the whole gate. Movement
  history lives on the Stock Movements page. Do not re-add a flat movements
  sheet — it loses which item's figures each movement explains.
- **Provenance lives on the SUMMARY sheet.** The data sheet has to BE the
  client's layout, which starts at its band labels with no banner; but an export
  that cannot say it was filtered, division-scoped or truncated is not auditable.
  Sheet 2 carries that, plus the four headline figures and what the operator has
  to fill in.
- **Two deliberate departures from the client's file, both because it is wrong
  to copy them:** the date format is `dd-mm-yyyy` (theirs is `mm-dd-yy`), and the
  rate format is `0.##%` (theirs is `0%`, which paints 12.5% as 13% — the
  silent-wrong-tax-rate failure §5b-3b was written about).
- **ClosedXML 0.104.2 treats `IXLColumn.Width` as the CONTENT width** and adds
  the default font's padding on save, so setting the client's stored 11.5703125
  writes 12.280625 and every column comes out ~0.71 characters wide.
  `StockExcelBuilder.WidthPadding` subtracts it. The harness asserts against the
  SAVED XML rather than the ClosedXML property for exactly this reason.
- **Freeze the header ROWS only — never the identity columns (2026-09-13).**
  Freezing through Unit (column I) locked 197 characters, about 1,430 pixels: on
  a 1366-wide laptop the frozen pane is WIDER than the window, so Excel leaves a
  sliver to scroll 23 columns through and the sheet reads as broken. Items alone
  is 65 characters, so no column freeze that includes it can ever be affordable,
  and the client's own workbook freezes nothing at all. Rows cost no horizontal
  space, so the header stays put while scrolling down. Pinned by the harness
  (`SplitColumn == 0`).
- **Items, GDs No and Unit WRAP.** Their widths are the client's and may not
  move, and these are the fields no width can size away — a `UOM` here is FBR's
  DESCRIPTION ("Numbers, pieces, units", 22 characters in a 10-wide column), not
  the "Pcs" the client's own sheet holds. Caught by the live suite on real data
  after the offline fixtures missed it.
- **Two suites, because they answer different questions.** The LAYOUT is pinned
  offline against synthetic rows by `scripts/stock_export_harness`
  (`dotnet run -c Release`, 256 checks — it links the real builder rather than a
  copy, so no database and no running server). That the workbook cannot DISAGREE
  with the screen is pinned live by `scripts/test_stock_export_excel.py`
  (40 checks): it compares the sheet row-for-row against `GET .../onhand`, ties
  the summed rows to the API's own totals, checks the SUM ranges, and exercises
  the permission gate with throwaway roles it deletes afterwards. A new column
  belongs in the harness; a new figure belongs in both.
- **The live suite compares with a 1e-12 relative tolerance, and that is not
  slack.** Excel stores every number as an IEEE-754 double at ~15 significant
  digits; a stock quantity out of the weighted-average walk is a `decimal` that
  can carry more (`1266.702219595555`), so the sheet holds `1266.70221959556` and
  no writer could do better. It is a storage limit, not a disagreement — the
  column renders at 0dp and both paint "1,267".


### 5b-10. Further tax s.3(1A) — the THIRD tax, and the only one inside the total (2026-09-07)

Three taxes now sit on a sale and they behave differently. Getting them mixed
up is the easiest way to corrupt this ledger, so:

| | Withholding s.153 | Advance income tax 236G/H | **Further tax s.3(1A)** |
|---|---|---|---|
| Direction | DEDUCTED by the buyer | ADDED, outside the invoice | **ADDED, inside the invoice** |
| In `GrandTotal`? | no | no | **yes** |
| On the FBR payload? | no | no | **yes — it is sales tax** |
| Charged on | net | net + sales tax | **net** |

- **`GrandTotal = Subtotal + GSTAmount + FurtherTaxAmount`**, and the
  collectible line stays `GrandTotal − WithholdingTaxAmount + AdvanceTaxAmount`.
  Further tax is part of the supply's tax, not a collection on top of it, which
  is why it is the only one of the three that moves the grand total.
- **`Helpers/FurtherTaxCalculator.cs` is the only place it is computed.** A null
  or non-positive rate, or a non-positive subtotal, resolves to zero — a
  half-filled form must not charge the buyer on a guess, the same rule advance
  tax keeps.
- **The RESOLVED RATE is stored on the invoice**, so a bill keeps the rate it
  was issued at. The create forms default it FROM THE BUYER (2026-09-24): **4%**
  for an unregistered buyer, the statutory rate, and **none** for a registered
  one, reset on each buyer change like Payment Mode; the operator may edit it.
  It used to open on 4% for every bill, and bills to registered buyers went out
  carrying it -- FBR's sandbox accepts that, so nothing downstream objected.
- **`PostingService` derives the sale by SUBTRACTION**, so further tax must be
  subtracted there too:
  `net = GrandTotal − GSTAmount − FurtherTaxAmount`. Miss it and the tax is
  credited to **Sales** as revenue — the books balance and the income statement
  is wrong, which is the worst shape a bug can take here. It posts to its own
  liability account, `ControlType.FurtherTaxPayable`, seeded onto existing
  charts by `Data/FurtherTaxAccountSeeder.cs`.
- **FBR is sent the DOCUMENT's rate and nothing else (2026-11-19).**
  `Helpers/FbrLineTax.cs` used to honour the stored rate only when it was above
  zero and fall back to the statutory 4% otherwise, so a bill saved at 0% for an
  unregistered buyer printed 0 and filed 4%. Fourteen bills went out that way.
  A blank or zero rate now files ZERO (`followDocumentFurtherTax`). Never
  reintroduce a derived rate on the filing path: the default belongs where the
  bill is made, never where it is filed.
  - The DEFAULT is one rule, `FurtherTaxCalculator.DefaultRate` (4 unless the
    buyer is Registered), mirrored by the two create forms. The MCP bill tool
    applies it when no rate is given; a stated rate, zero included, stands.
  - `FurtherTaxCalculator.SettleToBill` puts item-rounding paisa onto the
    largest filed item so the filing sums to the bill's `FurtherTaxAmount`.
  - The old fallback survives ONLY to restate filings made before the fix
    (`FbrLineTax.FiledUnderStatutoryRule`, used by the accounting Sales Detail),
    because FBR's record of those did not change when the code did.
  - 0% for an unregistered buyer is the operator's own choice, never an anomaly
    to flag or correct (maintainer, 2026-12-27).
  - **The preview is the submission** (2026-12-27): `PostInvoiceAsync(dryRun)`
    runs the same catalog / scenario refresh as Validate and Submit, on COPIES of
    the lines (`CopyLine`) that are never saved. It used to skip the refresh and
    show a sale type Submit then replaced. A filed bill carries a `Note`, and one
    filed before 2026-11-19 shows the 4% really sent (`FiledUnderStatutoryRule`).
    A new step that changes the payload must not sit behind `!dryRun`.
  - The totals panel shows `Further Tax (0%)` for an unregistered buyer charged
    none, and the submit confirmations say what further tax is being filed.
  - Suites: `python scripts/test_fbr_further_tax_follows_bill.py --base <url>`
    (50 checks with `--db`, 46 without: create, edit both ways, multi-line
    rounding, the report, preview = submission, filed bills),
    `cd scripts/fbr_line_tax_harness && dotnet run -c Release` (27, offline),
    `node scripts/test_bill_entry.mjs` (28), and the further-tax block of
    `scripts/test_mcp_writes.py`.
- Merge fields are seeded at RUNTIME (`Data/FurtherTaxMergeFieldSeeder.cs`) for
  the reason `AdvanceTaxMergeFieldSeeder` records — the Bill/TaxInvoice fields
  carry hard-coded `HasData` ids that collide with operator-created rows.
- Suite: `scripts/test_bill_pricing_advance_tax.py` section C (the arithmetic,
  both print DTOs, and the three edit cases) and section D, which spins up a
  GL-enabled company purely to prove the tax is **not** booked as revenue.

### 5b-11. FIFO auto-allocation of receipts (2026-09-08)

A receipt can now be spread across a customer's outstanding invoices oldest
first, instead of being ticked by hand. Almost none of this is new machinery —
`Payment` / `PaymentAllocation` / `AllocateAsync` already did the work — so the
rule to keep is that **auto-allocation only ever CHOOSES; it never settles.**

- **`Helpers/ReceiptAllocationPlanner.cs` is the only place the split is
  computed**, and it is PURE: no database, no service, no GL. It proposes lines;
  `PaymentService.AllocateAsync` applies them and owns every guard (cross-tenant,
  cross-party, over-pay, period close) and the posting. So auto-allocation can
  never settle something a hand-typed allocation could not. Do not add a second
  splitter, and do not let the planner write.
- **Headroom is `Collectible − AmountPaid`, never `GrandTotal − AmountPaid`.**
  A withheld slice was settled by the customer at invoice time, so it was never
  receivable — that is exactly the cap `AssertNoInvoiceOverpayAsync` enforces,
  and the planner matches it rather than restating it. Get this wrong and the
  button proposes lines the service then rejects.
- **Order is Date then Id** — the same tie-break `StockValuation` uses, so two
  invoices raised on one day are consumed in the order they were written.
- **An invoice this receipt has already part-paid is still fair game.** Its
  headroom already counts this receipt's own earlier line, so a top-up cannot
  overpay. Excluding them (the first cut did) left a receipt that had manually
  paid 50,000 of an invoice refusing to spend the rest of itself on the other
  68,000, while reporting "no outstanding invoices" — with the customer plainly
  still owing money.
- **A CREDIT NOTE (`NoteKind` 2) is excluded; a DEBIT NOTE (1) is not.** A credit
  note reduces the receivable, so taking cash against one is backwards; a debit
  note is an undercharge the customer genuinely owes. Cancelled and demo
  invoices are excluded, the same pair every report excludes.
- **The sweep applies each receipt in its OWN transaction**, oldest receipt
  first, and a receipt that cannot be applied (closed period, nothing left
  outstanding) is reported in `AdvanceSweepResultDto.Receipts` with its reason
  rather than aborting the rest. A sweep that stops halfway with no explanation
  is worse than one that says what it could not do.
- **Three routes, all under the existing receipt permissions** — no new keys:
  `GET /api/receipts/company/{id}/allocation-plan` (preview, `.view`),
  `POST /api/receipts/{id}/auto-allocate` and
  `POST /api/receipts/company/{id}/apply-advances` (both `.create`).
- **The form asks the SERVER for the split.** `PaymentForm`'s "Spread oldest
  first" calls the preview endpoint and fills its boxes with the answer; every
  box stays editable and saving goes through the ordinary create path. Never
  reimplement the ordering in JavaScript. The button is create-only: on an edit
  the server measures each balance with this receipt's own lines still counted
  as settled, so it would propose less than the form allows.
- **This does NOT reopen §5b-8.** Allocation being automatic does not make
  per-document payment status safe to show again — receipts are still taken on
  account by default, and a customer who has not been swept still reads as
  unpaid. The status pills, aging buckets and Payment Status reports stay
  removed unless the operator asks for them back.
- Suite: `scripts/test_customer_receipts_ledger.py` suite 17 (ordering, the
  collectible cap, the note/cancelled exclusions, the top-up case, both sweep
  outcomes) and `scripts/test_tenant_isolation.py` suite 13, which covers the
  id-based route that takes no company at all.

### 5b-12. Inventory Overlay Behaviour — two books, one total (2026-09-08)

`Company.InventoryOverlayEnabled` splits a sale into two books that share a
subtotal. **OFF is the default and every existing company keeps it**, so none of
this applies to them; the migration lands `defaultValue: false` and nothing
reads the flag unless it is on.

| | the BILL | the INVOICE |
|---|---|---|
| What it is | what the customer ordered and signed | the same money decomposed for FBR |
| Item types | **no HS code** | **HS code required** |
| Quantity / price | typed by hand | adjusted for the filing |
| Stored on | `InvoiceItem` | `InvoiceItemAdjustment` |

- **The one rule everything serves: adjusting the invoice never changes the
  bill.** A customer who signed for 10 at 1,000 still sees 10 at 1,000 on the
  bill, its edit form and its print, after the consultant has refiled it as
  5 at 2,000.
- **The overlay widens under the flag.** It was narrowed to numbers only on
  2026-05-12 because item type / UOM / HS code are bill data — and that stays
  true for a normal company, whose overlays are still cleared exactly as
  before. An overlay company needs the classification to DIFFER between books,
  so `AdjustedItemTypeId` / `AdjustedHSCode` / `AdjustedSaleType` / `AdjustedUOM`
  live again, gated on the flag in `UpdateItemTypesAsync`.
- **`asAdjustment` is forced true for an overlay company.** It cannot wait for
  `dto.WriteMode` (the operator did not choose to keep two books line by line —
  the company did) and must not require `fbrOn`: a company can separate the
  commercial book from the tax book before it ever files anything.
- **`myapp-frontend/src/utils/itemTypeBooks.js` is the one place the pickers
  are split**, because three screens ask (standalone bill, challan bill, and the
  edit form serving both tabs) and a picker disagreeing with its neighbour would
  build a line the other book cannot hold.
- **The scenario's sale-type filter is skipped on an overlay BILL.** It exists to
  stop a mixed-sale-type FILING; a commercial no-HS item carries no sale type, so
  applying both filters left the picker empty. It still applies on the Invoices
  tab — that IS the filing.
- **A bill line stops pricing itself from stock** under the flag. Not fetching is
  the whole switch: with no pricing, `canPrice` is never true, `deriveFromTotal`
  returns null and the form falls back to the qty x price path it already had.
- **STALENESS IS THE TWO TOTALS DISAGREEING** — no version column, no hash, so
  nothing can drift out of step with it. But the filed total must be **derived**:
  an overlay only stores `AdjustedLineTotal` when it differs from the bill line,
  and a redistribution is exactly the case where it does not (5 x 2,000 and
  10 x 1,000 are both 10,000), so reading the column made every filing look
  current however far the bill had moved. Use
  `InvoiceService.EffectiveFiledLineTotal`, which both the DTO flag and the
  `FbrService` gate call. When stale: `FbrReady` is forced false and validate,
  submit AND the dry run are refused — hiding a button is not enough when the
  endpoint is reachable without one.
- Staleness is **overlay-only**. A normal company's overlay has always been
  allowed to drift, and forcing `FbrReady` false there would change behaviour
  for every existing customer.
- Suite: `scripts/test_inventory_overlay.py` (71 checks). Its suite 2 walks a
  NORMAL company through the same steps and is the one that catches a
  regression in the behaviour existing customers rely on.

### 5b-13. Billing at the rate the goods came IN at (2026-09-24)

An importer pays sales tax at the port, and customs states the rate on the GD:
18% for ordinary goods, 25% for goods listed in SRO 297(I)/2023, which stay 25%
on every later supply. The bill forms open on SN001 (18%), so goods imported at
25% were billed — and filed — at 18% with nothing on screen to say otherwise.
`Helpers/ImportedTaxRate.cs` is the ONE rule and its wording; the three bill
forms, the create / edit guard and the bill list all read it, so what warns is
what refuses.

- **Evidence is the COMPANY'S OWN record of THE ITEM**: its opening balances, the
  GD lines of its own consignments, and inward stock movements from
  `PurchaseBill` / `GoodsReceipt`. Never another item sharing the HS code — a
  juicer and chopper parts both sit under 8509.9000, and matching on the code is
  how they got tangled — and never another company's GD, which is a different
  business's goods and would hand one tenant another's declarations.
- **A sale-side movement is never intake.** A credit note returning goods is an
  inward movement; counting it would let an item wrongly sold at 18% and then
  credited turn its own record "mixed" and disarm the check that should have
  stopped the sale. Adjustments are corrections, not intake; the GD costing
  import posts through opening balances. An `Ambiguous` GD line matched more than
  one balance, so its item link is not evidence either.
- **A GD line filed under a different HS code than its item is set aside**, and
  its presence makes the verdict advisory (`HsConflict`): the line describes
  other goods, or the item is misclassified.
- **Unambiguous evidence refuses; everything else advises.** One rate and
  consistent codes: both create paths and both edit paths (full `PUT` and the
  narrow Invoices-tab `PATCH`) refuse a different rate unless
  `TaxRateOverrideReason` is given. The reason is stored on the bill (500 chars)
  and audited as `TAX_RATE_OVERRIDE_V1`. An item whose records carry two rates
  only advises. Do not make mixed items block: until stock is tied to the GD lot
  it came from, only the operator knows which lot is going out, and a block would
  stop a business billing over a typing error in an opening sheet.
- **It refuses only on the FULL rates — 18% vs 25% (`ImportedTaxRate.FullRates`).**
  That is the one question the import rate settles: standard rate or SRO 297 is
  decided by the goods, and customs has already decided it on the GD. Exempt and
  zero-rated (0%), reduced rates and the fixed-rate schedules are regimes chosen
  for the TRANSACTION — goods imported at 18% are zero-rated when exported — so
  they only advise. The first cut refused any mismatch and blocked every 0% bill
  in `test_bill_pricing_advance_tax.py`; that was the rule over-reaching, not the
  suite being wrong. An old 17% opening is likewise not a reason to refuse 18%.
- **On edit, a `null` reason keeps the stored one and `""` clears it.** The guard
  clears a stored reason once no conflict remains, so a stored reason always
  describes an override still in force.
- **Under SN024 the item picker must be widened.** The scenario filter keeps only
  items whose sale type IS the scenario's; the 25% goods carry none, so SN024 —
  the scenario they need — offered nothing to bill. `imported-tax-rates/items`
  lets the company's own unambiguously-25% goods back in, and an item already on
  the bill is never hidden from its own row's picker.
- **A NEW bill's scenario follows its goods until the operator picks one**
  (`hooks/useScenarioFollowsGoods`, both create forms, never Edit). It acts only
  on the notice's one-click suggestion -- i.e. an ENFORCED finding with exactly
  one scenario at that rate -- so mixed records, HS conflicts and goods at two
  rates never move it. A card click marks the choice as the operator's, and from
  then on nothing changes it. Opening on SN001 and waiting for someone to notice
  a red card is how 25% goods were billed at 18%.
- **A save that will be refused must LOOK refused.** Each bill form disables its
  save button while an enforced finding has no reason, and the footer checklist
  (`bill/BillChecklist`, wording `utils/billEntry.rateBlockText`) says why beside
  the button, as a link to the red card. An enabled button with the refusal
  scrolled away at the top of a long form read as "it let me save". The server
  guard stays the control; this is only what the operator sees.
- **One scenario and one rate per bill here**, so 18% and 25% goods need separate
  bills; the notice says so rather than offering a switch that moves the conflict.
- **The SRO serial is not resolved.** The GD records the rate, not the serial,
  and FBR publishes no HS-to-serial map, so SN024 files with the catalog's
  default serial and the form says to confirm it.
- Endpoints: `GET /api/invoices/company/{id}/imported-tax-rates?itemTypeIds=&billRate=`
  and `GET .../imported-tax-rates/items?rate=` — both `[AuthorizeCompany]`, open to
  the bill create/update keys and the Invoices-tab item-type keys.
- **Which scenarios a company is offered is FBR's matrix, not ours.**
  `TaxScenarios.Matrix` is §10 of the spec, keyed on the company's business
  activity × sector (a union across the multi-select). Importer × All Other
  Sectors has no SN008 (3rd Schedule); it arrives with FMCG or Wholesale /
  Retails. FBR's own portal lists the scenarios it has ASSIGNED a taxpayer, which
  can be narrower than the matrix — adding a sector here does not assign it there.
- **A company that keeps NO stock** (`InventoryTrackingEnabled` off, 2026-12-13,
  maintainer's decision: the existing switch, not a new one) has no GD or
  opening records, so `StockService.GetImportedTaxRatesAsync` reads the item's
  SALE TYPE instead (`ImportedTaxRate.RateOfSaleType`: SRO 297(I)/2023 = 25%,
  standard or blank = 18%, any other regime = no rate) and the same guard holds
  one full rate per bill. `stock-pricing` answers an empty list for it, so no
  line is priced from stock. Under SN001 / SN024 its pickers offer both kinds
  (`utils/saleType.fitsNoStockFullRateBill`) and the scenario follows the item
  picked. Suite 8 of the rate suite.
- Suite: `scripts/test_imported_tax_rate.py` (92 checks; the GD-line cases need
  `--db`).

### 5b-14. Every bill screen is built from the same steps (2026-09-24)

New invoice (from a challan / without challan), Edit and View share one
layout, so an operator who has learnt one has learnt them all:

- **`Components/bill/`** holds the pieces -- `BillStep` (the numbered card:
  status `done` / `todo` / `warn` / `optional` / `view`, a one-line `help`, a
  `notice` that shows even when folded, an anchor `id`), `BillChecklist` (the
  footer's clickable "what's left before you can save"), `BillTotals` (totals
  with a note on every row). Colours and the step tones come from `theme.js`
  (`colors`, `stepTone`, `formShell` / `formBodyFill`); `billTheme.js` was
  retired on 2026-10-28 -- add a colour to `theme.colors`, never a hex literal.
- **`utils/billEntry.js` decides, the components only draw.** It is pure and
  dependency-free: the anchors, the checklist items, the rate-block wording
  and the create screens' totals rows. `node scripts/test_bill_entry.mjs` pins
  it, including that the totals rows reproduce the amounts the forms printed
  before -- the layout may change, a figure may not.
- **Layout only.** Each form keeps its own state, handlers and save payload; a
  change to one of these pieces must never reach what is saved or filed.
- **Same order everywhere:** scenario, buyer, (challans), bill details, items,
  taxes & total, attachments. Steps that wait for the buyer still show, folded,
  so the numbering never jumps. Edit keeps its tax inputs in Buyer & Bill
  Details and its own balance due (grand total - withholding + advance tax).
- **The form must join the modal's flex column** (`formShell` /
  `formBodyFill` in `theme.js`). A `<form>` is not a flex container, so the body used to be
  capped at a guessed 70-75vh and a footer that wrapped on a phone pushed the
  save button out of the modal.
- **Scroll the modal body directly** (`jumpToAnchor`). A smooth
  `scrollIntoView` inside it was ignored, so a checklist link lit up a card
  nobody could see.

### 5b-15. A GD line is complete before its stock comes in (2026-09-25)

`Helpers/GdLineRules.cs` is the ONE definition of a complete GD costing line,
for an uploaded row and a typed line alike (maintainer's decision): **GD number,
GD date, item name, HS code, quantity > 0, unit, assessed value > 0**; no negative
duty, other charge or add-on profit; every rate 0 to under 100.
`utils/gdCostingEntry.lineProblems` mirrors it word for word for instant
feedback -- change both, or the screen promises what the server refuses.

- **Problems are per line, never a refusal of the set.** The preview fills
  `GdCostingLineDto.Problems`; `PreviewManualAsync` no longer throws on the first
  bad typed line. Commit re-runs the rules on every line that WRITES (a verified
  match, or new stock) and refuses, naming the rows. A left-out, not-asked-for or
  still-ambiguous line writes nothing, so it is not held to them.
- **The book rules live in the service** (`LineProblems`): the unit must be the
  matched item's (`FbrUomAliases.SameUnit`, the one spelling rule); a new item's
  HS code must be in `HsCodes` (skipped while the master is empty); lines that
  create one new item must agree on its unit; a reused catalog item's unit must
  match.
- **The server never leaves a line out on its own.** `LeaveOut` is true only
  because the caller said so. The screen applies its own default (Backfill leaves
  a line with nothing to price out) and sends it back. The first cut defaulted it
  server-side, and an API caller echoing a preview into commit with
  `createMissingStock: true` silently stopped creating stock -- four suite
  sections at once.
- **An ambiguous code settles two ways, both re-verified at commit:** exactly one
  candidate carries the line's own name (the same (HS code, name) identity
  `CreateMissingStockAsync` reuses items by), or the operator's
  `ChosenOpeningStockBalanceId`, honoured only when it IS a candidate. Anything
  else stays ambiguous and writes nothing. Without this, the second product under
  a code made every later GD line for that code ambiguous, and those goods never
  came in.
- **Fix in the review keeps the file.** The screen re-checks every change (Fix,
  Leave out, Choose, mode) through `preview-manual` with `Source` = the upload's
  name and SHA-256, so the run is recorded against the file and "this exact file
  was already imported" still fires. `SourceRow` survives the round trip.
- **`CanCommit` does not absorb line problems:** whether a new-stock line's
  problems stop a commit depends on the commit's own `CreateMissingStock`, which a
  preview cannot know. `ProblemLineCount` is informational; the screen's checklist
  and the commit refusal are the controls.
- **The screen** (`pages/GdCostingImportPage.jsx`) is built on
  `Components/bill/BillStep` + `BillChecklist` and offers New arrivals ONLY
  (2026-10-03, maintainer's decision: Backfill was used once, to onboard the
  importers). The API still takes `mode=backfill` and still defaults to it
  without `mode`; onboarding landed cost and repairing past imports go through
  the `gd-costing-backfill` skill, which drives that API with a local rehearsal
  first and never writes production SQL. Do not put the Backfill choice back on
  the screen: a monthly GD imported as Backfill silently loses its new units.
  Its footer is `position: fixed` over the measured `main`, NOT sticky:
  `.dl-main` sets `overflow-x`, which makes it a scroll container that never
  scrolls, so a sticky footer sat at the foot of a 5,000px page with the save
  button out of sight.
- Suites: the offline harness (`GdLineRules` cases),
  `scripts/test_gd_import_costing.py` section 29, `node scripts/test_gd_costing_entry.mjs`.
- **"New goods arrived" brings stock in as a MOVEMENT, never onto the opening
  balance** (2026-10-03). Each line that writes becomes an inward
  `StockMovement` (`SourceType.ImportConsignment`, `SourceId` = the line, dated
  at the GD date, carrying selling value, landed cost and rate) and the line's
  `StockMovementId` points at it -- that is what makes FIFO open a GD pool. Folded
  into the opening, an arrival read as "opening -- not traced to a GD" (Pak Trade
  KAPE-HC-9509) and a later restatement replaced and rescaled it. A NEW item opens
  an empty anchor balance and posts NO opening Inventory: the GD's own journal
  already debits Inventory, and posting both debited it twice. Delete removes the
  movements (refused if the goods have since left); a line correction updates its
  movement. Lines committed before this change have no movement and keep the old
  balance arithmetic. Backfill is unchanged. Unit cost is stored at 4dp, so a
  line's value can sit qty x 0.00005 off the sheet. Suite: section 14a.
- **New Arrivals never asks per line** (2026-10-03, maintainer's decision; it
  REPLACES the same-day rule that held a differently-named line until the
  operator chose -- a real 27-line GD needed 38 decisions, each a full re-check,
  before Save). An HS code already on the books lands on that item: the one item
  under it (`NameMismatch`, note "Added to ... Choose New item if ..."), the one
  named like the line, or else the CLOSEST name among several
  (`ClosestByName`: shared words, ties to the larger balance, then the older
  row). `ItemAutoMatched` marks a server-chosen item, and the line keeps its
  candidates plus "New item" (`AsNewItem`, which implies `ConfirmNewStock`) as
  the escape hatch -- `Effective` honours `AsNewItem` only on such a line. A
  code NOT on the books is new stock with `ConfirmNewStock` defaulted true (the
  GD is the evidence the goods arrived); the screen sends `null`, never `false`,
  for an untouched line so the default applies. **Backfill is unchanged**: it
  writes a cost over a whole balance, so several candidates stay `Ambiguous`
  and new stock still needs its tick. The review offers one-click bulk buttons
  (`utils/gdCostingEntry.bulkActions`) for whatever is left. Suite sections 29g,
  29h and 32.
- **...unless the name says it is OTHER goods** (2026-12-08, maintainer's
  decision). Landing every line on the item under its code is how importers
  ended up with a lotion pump item holding breast pumps, sold at whichever
  product's GD came first. `Helpers/ProductNameMatch` is the ONE rule for "same
  product?" (word overlap >= 0.3 after filler words, plurals and one-letter
  slips, AND two shared words or one name inside the other; set against every
  real New Arrivals line). A line whose name is not the same product as the item
  it would land on (`MatchResult.OtherProduct`) defaults to `AsNewItem` with a
  note saying why; choosing the item still lands it there. Like names land as
  before. The split tool groups an item's GD lines by the same rule
  (`StockSplitLineDto.ProductGroup`) and `GET .../split/candidates` lists the
  items holding several products, so the old merges can be taken apart. Suite
  sections 32i-k, `test_stock_split.py`, harness `names.*`.
  A lone letter joins the word after it ("V-BELT" -> VBELT, never after a dot as
  in "S.S"), or a V-belt reads as any belt. Re-check any change to the rule
  against the real New Arrivals name pairs before shipping it.
- **Invoice entry uses the same rule** (2026-12-08). `stock-pricing` returns the
  item's `Products` when it holds more than one, and `GET
  /invoices/company/{id}/line-goods` (`bills.manage.create`, read-only) says
  whether a line's description fits its item or reads like another of the
  company's items (`ProductNameMatch.BestItem`; AY invoice 75 billed V-belts on
  a conveyor-belt item). An item's goods are its name plus, for a restated item,
  its LATEST restatement's lines and GD lines after it (older lots and GD lines
  may name goods a split moved away), else its lots and GD lines.
  `Components/bill/LineGoodsNote` draws both on the standalone and edit forms.
  It warns, never blocks.
- **A totals row is not a GD line, even when it sums the selling value**
  (2026-10-03). `GdCostingMapping.LooksLikeTotalsRow(description, selling, hs,
  qty)`: a totals label with no HS code AND no quantity is skipped with a named
  warning. Pak Trade's KAPE-HC-12274 sheet sums every column on its "Total" row,
  so the old no-selling-value test kept it as a 28th line that blocked the
  import. A product actually named "Total" has a code and a quantity and still
  imports. Harness `totals.*`.
- **A FIFO company's GD line is never stored without a claim month**
  (2026-10-03, maintainer's decision). Preview fills a blank one with the GD
  date's month and flags it `ClaimMonthDefaulted`; commit applies the same
  default for a caller that did not echo one. A blank claim month used to drop
  the GD behind every claimed GD in FIFO order. Suite section 31.

### 5b-16. Invoice Sales Detail: the Excel is the operator's sheet, the screen is ours (2026-09-25)

Reports ▸ Invoice Sales Detail lists every bill line in a period, filed with FBR
or not. Its Excel is the operator's own sales-detail workbook; the maintainer
ruled that the redesign changes the SCREEN only.

- **One query for the screen and the Excel** (`InvoiceSalesDetailQueryDto`,
  resolved by `Helpers/InvoiceSalesDetailFilter`): period, search, FBR status and
  customer are applied on the SERVER, so the workbook always holds the bills on
  screen. Never filter this report in the browser.
- **The workbook's format is pinned.** `GetInvoiceSalesDetailExcelAsync`'s
  builder is not to be edited for a screen change: sheet "Sales Detail", the 27
  headers, number formats, the "Total listed bills" row, freeze and autofilter.
  `scripts/test_invoice_sales_detail.py` pins the headers and the freeze, and the
  redesign was proved by re-exporting 11 company-months and comparing the
  workbook parts byte for byte (only ClosedXML's random package ids differ between
  any two saves).
- **The period is `ReportPeriod`'s presets on Pakistan time**, the Accounting
  Reports set, except All Periods: the report returns every line in one response,
  so it is refused (an unknown preset parses to All Periods and is refused with
  it). With no `period`, an old `year` + `month` pair still opens its month.
- **Search is BILL-level**: a bill is listed when any of its lines shows the text
  in a field the grid displays, so a search never splits a bill.
- **The customer picker is fed from the report**, not the client feed:
  `buyers` is every buyer with a bill in the period (id, name, NTN — what the rows
  already show), passed to `ReportFilterBar` as `clientOptions`. The client feed
  returns full customer records; the Client Ledger report avoided it for the same
  reason.
- **The screen's decisions live in `utils/invoiceSalesDetail.js`** (pure; pinned
  by `node scripts/test_invoice_sales_detail.mjs`): URL filters, the API query,
  grouping lines into bills, paging BY BILL, the tiles, the print envelope, the
  file name.
- **The grid scrolls inside its own box** (`Components/reports/
  InvoiceSalesDetailGrid`): sticky header rows, frozen Bill columns and a pinned
  totals row only work against a bounded scroll container, never against the page
  (`.dl-main`, see §5b-15). Each frozen cell paints one pixel past its left edge
  in `--isd-bg`, or side-by-side sticky cells leave a hairline seam at a
  fractional scroll offset.
- **Print / PDF print the current page's bills** with the whole selection's
  totals, as Accounting Reports print theirs; the header's provenance line says
  which bills when there is more than one page.
- **Shared pieces, optional props.** `ReportHeader`, `TotalsStrip` and
  `buildReportHtml` are exported from `ReportShell`; `ReportFilterBar` takes
  `periodOptions`, `clientOptions`, `statusOptions`, `statusLabel` and
  `searchPlaceholder`. Every default is the Accounting Reports behaviour, and an
  Accounting report rendered identically before and after (DOM compared).

### 5b-17. FIFO by GD — a sale uses claimed GDs first (2026-09-28)

A company can value stock FIFO BY GD instead of the weighted average (§5b-4).
Each GD line an item came in on is a POOL, and a sale drains the pools in this
order: **GDs claimed for the sale's month first** (claim month on or before the
sale's month), **oldest GD date first**; then unclaimed GDs, oldest first; then
opening stock no GD line explains; then any other inward stock. The sale is
costed at what the pools it drained cost, and the stock ledger, movement feed,
GD panel and Excel export all say which GDs it took.

- **Per company; every NEW company starts on FIFO** (maintainer's decision,
  2026-09-28). `SystemSettings` key `Stock.CostingMethod.{companyId}` =
  `GdFifo`; no row means `WeightedAverage`. `CompanyService.CreateAsync` and the
  Manager import write the row at creation (`StockCostingMethod.ForNewCompany`),
  so nobody switches anything. Companies created before that have no row and
  stay on the average until switched. A setting row rather than a Company
  column on purpose: nothing about a `Company` query can break because of it.
- **The switch is ONE-WAY and has no screen.** The Stock Dashboard shows the
  method as a pill only (the Costing method button was removed). `PUT
  /api/stock/company/{id}/costing-method` (`stock.policy.manage`, audited as
  `STOCK_COSTING_METHOD_CHANGE`) still moves a weighted-average company TO
  FIFO, and refuses FIFO -> weighted average once the company holds any
  opening or movement: its GD attribution, restatements and posted cost of
  goods are built on FIFO. Only a company that has never held stock may still
  choose the average -- that is how the weighted-average suites set up their
  companies. `GET .../costing-compare` stays as a read-only check.
- **Switching re-posts the monthly COGS relief** (`PostInventoryPeriodsAsync`),
  so the ledger keeps agreeing with the stock screen. It respects the GL lock
  date. On a production company that rewrites posted journal entries, so it is
  the maintainer's call, company by company.
- **It never blocks a bill.** FIFO is a READ: the pools are derived on every
  read from rows that already exist (`OpeningStockLot`, `ImportConsignmentLines`,
  `StockMovement`), nothing is stored per pool, and no save path consults it.
  Selling past every pool is applied in full; the uncovered quantity is a
  shortfall costed at the last pool used, and the next inward movement settles
  it first. `StockGuardHardBlock` does not refuse a sale under FIFO by GD
  (5b-24, 2026-11-21); it still governs the weighted average.
- **The settled cost is cost of goods sold, and the relief must post it.**
  When a purchase settles an earlier oversale, the difference between what
  those units really cost and the sale's estimate is booked on the PURCHASE
  movement (`StockValuation.Step.SettledValue` / `SettledActualValue`). The
  relief skips purchases (their own posting already debits Inventory), so
  `InventoryPeriodConsumption` and `ItemStockPositions` add the settled cost
  explicitly. Missing this left three demo companies' Inventory accounts
  adrift from the stock walk by exactly their settlements (29,600 on one item).
  A new caller that classifies movements by source type must do the same.
- **The invoice-month claim rule** (maintainer's decision): a claim month entered
  later never re-costs an earlier sale. Opening lots are available from the
  start whatever their GD date -- the GD date ORDERS pools, never withholds them.
- **Quantity is counted exactly as the weighted average counts it** (opening +
  in − out), not as the sum of the pools. Lots that claim MORE than the opening
  holds are scaled to it, the last lot taking the remainder. Found on real data:
  summing scaled pools drifted on-hand in the 4th decimal and read a sold-out
  item as −0.0000022, and close-out / oversell read that quantity.
- **The pools open at exactly the opening balance's money**; a lot set that does
  not add up to it is corrected in proportion. Switching method must not move a
  figure before anything is sold.
- **Data gaps have rules, not errors:** a GD date from the lot, else the GD
  import's date, else the claim month, else after every dated pool by sheet row;
  landed cost from the GD costing line (per balance + GD, spread by value), else
  the balance's remaining landed cost spread by value; a 0% lot rate under a
  taxed item takes the item's rate; a revaluation is spread over the pools
  holding stock by value; a sale return goes back into the pools that bill took
  from, most recent first.
- **One walk, one loader.** `Helpers/GdFifoValuation.cs` is the pure walk;
  `Helpers/StockCosting.cs` loads its inputs and is what every valuation caller
  goes through (`StockService.GetValuationsAsync`, the stock controller, the
  dashboard, `ItemStockPositions`, `InventoryPeriodConsumption`, the GL check).
  `StockCosting.None` is the weighted average with no database work. A new
  caller of `StockValuation.Compute` for a company's stock must go through it.
- **Bill pricing walks the tiers.** `stock-pricing` returns `tiers` (the pools
  the next sale drains) for a FIFO company; `utils/fifoPricing.js` turns an
  amount into the quantity it buys across them. No tiers = weighted average,
  and the forms' arithmetic is untouched. The tiers are ordered for the
  INVOICE's date (`?date=`, sent by both forms and MCP `prepare_bill`), so a GD
  claimed after that month is not drained first; without a date it is today
  (2026-11-21: a 28 Oct invoice was quoted 50.6 units from a GD claimed in
  November, and 47.6 left). The GD panel counts what a GD handed to sales made
  before it arrived (its `ShortfallKey` takes) as consumed.
- **A stock sheet is applied by RESTATEMENT, never by adjustments** (2026-09-28).
  Reconciling a FIFO company to a client's stock sheet with ordinary stock
  adjustments lands the TOTAL but not the GDs: stock put back by an adjustment
  is "other stock" with no GD, so later sales of it cannot be traced (it cost
  one company 562k on a single item). `POST /api/stock/company/{id}/fifo-restatement`
  (`stock.policy.manage`, preview unless `commit`, audited `STOCK_FIFO_RESTATEMENT`)
  takes the sheet's GD lines per item and writes one value-only `Revaluation`
  movement per item with its lines in `StockRestatementLines`. From that
  movement the walk REPLACES the item's pools with those lines (replaced pools
  are `RestatedAwayQuantity`, not consumed) and books the value difference as an
  adjustment; the same movement's `ValueAdjustmentExcludingTax` lands the
  weighted average on the sheet's total too, so switching method keeps it.
  Quantity never moves: an item whose sheet quantity is not its on-hand is
  refused -- fix the quantity with an adjustment first. Landed cost is the
  item's current landed value spread over its lines by value (the sheet's cost
  columns are formulas). The GD panel and export show only the latest
  restatement's lines for a restated item. Bills dated BEFORE a restatement
  are walked before it: date them honestly, and restate on the day the sheet
  describes. The restatement IS dated on that day (`FifoRestatementRequestDto.AsOf`,
  2026-10-05; Reconcile passes its sheet date) and its quantity check reads the
  position AS AT that day, as does the Reconcile plan. It used to be dated
  "today": Alpha's September sheet applied on 5 Oct sat after September, so
  September's own monthly sheet, Annex-H1 and tie-out never saw it. A GD whose
  GD date is before an earlier restatement is still replaced by it -- restate
  again after importing a back-dated GD.
- **A document dated BEFORE a restatement but entered AFTER it is never
  absorbed pro rata** (2026-10-08). The walk orders by date, so such a bill
  runs before the restatement, and the sheet's lines then hold more than is on
  hand. The difference leaves the lines in FIFO order (claimed, oldest GD
  first) and reads as CONSUMED there. Scaling the lines down instead took
  Alpha's bill 101 (2,937 KG of 7018.1000, dated 4 Sep, typed 8 Oct) out at the
  sheet's average 496.74 against the first GD's 473.36 -- 68,479 too much --
  and seven back-dated bills across two companies the same way. The mirror
  case (stock dated before, entered after: a late GD arrival) is KEPT in its
  own newest pools at its own cost beside the sheet's lines, not smeared over
  them; only a surplus no pool can hold still scales the lines up. Do not
  reintroduce pro-rata scaling. Harness cases 23 and 24.
- **A GD dated on or before an item's latest restatement, entered after it,
  leaves that restatement short** (Pak Trade, 2026-10-21: three items 31,917
  off, quantities right). `Helpers/BackdatedGdRestatement` is the one
  definition: `FindAsync` lists such arrivals, `BuildLines` = the match's own
  lines + the late GD lines, with any surplus over the on-hand on the match
  date taken off the SHEET lines in the walk's FIFO order (a back-dated sale
  entered later has used them). `GET /api/stock/company/{id}/backdated-gds`
  lists only items whose value that would CHANGE (two preview passes through
  `RestateFifo`, which never write) by more than Rs 1 + qty x 0.0001 -- an
  arrival holds its unit cost at 4dp, and the paisa that leaves are not a wrong
  value (8 sound Pak items differed by 0.01-0.04); `POST .../backdated-gds/restate`
  (`stock.policy.manage`, preview unless `commit`) restates them on the
  match's own date in one transaction. The GD preview flags each line
  (`StockSheetMatchedOn`) and the commit result counts the items
  (`StockSheetMatchItems`); `Components/stock/LateGdMatchPanel` is the one
  screen piece (GD import result + Stock page). Suite: `test_stock_fifo.py` 12c.
- **A value correction is an anchor too** (AY, 2026-10-22). A value-only
  Revaluation (no sheet lines) entered before a GD but dated on or after it
  applies to the GD's units once the GD is entered: a write-down of stock
  whose sale was entered later with an earlier date valued the late GD's
  5,400 units at nil. `LatestAsync` takes the latest of sheet match OR value
  correction; for a correction the "sheet" is the walk's pools on its date
  without the late GDs (`HeldLinesAsync`), so the same plan, preview, panel and
  audit fix it. An item holding stock not traced to a GD is listed with the
  reason and blocks the commit -- restate it from a sheet. MCP:
  `find_late_gd_value_fixes` / `prepare_late_gd_value_fix`, which take no lines
  from the agent. Suite: `test_stock_fifo.py` 12d.
- **A GD save re-matches its own late items itself** (2026-10-22). Every
  importer GD is entered 10-26 days after its GD date, so "late" is the normal
  case; leaving the fix to a panel nobody clicked was how the books drifted
  from the client's sheet. `GdCostingImportService.CommitAsync` runs
  `StockRestatementService.RestateLateGdsAsync` for the GD's items after its
  transaction commits (screen and MCP alike; result
  `StockSheetMatchesUpdated`). It needs no permission beyond the GD's own:
  the lines are the plan's, quantities never move, and it is audited under the
  GD save's path. If it cannot apply (closed month, untraced stock) the GD
  stays saved and the Stock panel is the fallback. `StockRestatementService`
  is the ONE home of `RestateAsync` and the late-GD plan; `StockController`
  keeps thin wrappers.
- **The Adjustment dialog asks "Were these goods sold?"** when a change takes
  quantity out or leaves held stock worth nothing
  (`utils/stockAdjustWarning.js`, `scripts/test_stock_adjust_warning.mjs`).
  Sales adjusted out before their bill existed caused the AY write-down.
- **A hand adjustment keeps the value it moved when SAVED** (2026-12-10).
  Operators type a month's invoices in the next month, so the pools under an
  adjustment keep changing after it is saved. It used to be re-costed on every
  read while the value correction saved beside it stayed put: Pak Trade
  8424.3000, a 3 Dec adjustment and its reversal netted to zero until a 10 Nov
  invoice typed on 10 Dec made the reversal draw a dearer GD (1,107,164.90 off).
  `StockMovement.LockedValueExcludingTax` / `LockedActualValueExcludingTax` are
  stamped by `Helpers/AdjustmentValueLock` right after `AdjustStock` saves (every
  path: screen, MCP, Reconcile, split). Both walks honour them: an inward
  adjustment brings exactly that value; an outward one takes its own quantity
  in FIFO order and the difference goes back onto what is still held. Null =
  walked at cost as before; adjustments saved before this are NOT backfilled
  (maintainer's decision), except the Pak pair (`PAK_ADJUSTMENT_VALUE_LOCK_V1`,
  Program.cs). Suites: harness case 27, `scripts/test_adjustment_value_lock.py`.
- **A bill's stock movement carries the BILL's date**, never the day it was
  typed. 18 movements saved before the re-dating guard did not;
  `FIFO_RESTATE_BACKDATED_BACKFILL_V1` (Program.cs) re-dated them once and
  re-posted the relief.
- **The Inventory tab's ledger is in MONEY** (2026-09-28). Each GD line in
  and each document out shows Excluding / Sales Tax / Including / Actual Cost /
  Margin and a running value balance; quantity columns sit in the ledger's
  column picker, hidden by default. The figures are READ, never recomputed:
  `StockGdDetailDto.ActualCostExcludingTax` is the pool's consumed + held
  actual (FIFO only; `InActualValue` alone reads zero when the GD costing was
  imported after the goods came in) and `StockMovementRowDto.ActualValue` is the walk's unit actual x
  quantity -- both redacted without `stock.actualcost.view`, like every other
  actual-cost field. Tax is derived at the row's rate (the GD line's, else the
  item's).
- **The Excel ↳ rows carry their own Consumed / Balance** under FIFO, plus rows
  for opening not traced to a GD, other stock in, and a sale not yet covered.
  The item row and the totals are unchanged.
- **The MONTHLY sheet is two walks cut at two dates** (2026-10-03).
  `GET .../onhand/excel/monthly?month=yyyy-MM` (FIFO only; 400 otherwise) runs
  the walk over movements before the 1st and before the next 1st, and
  `Helpers/StockMonthlySheet` (pure) turns the pools into one row per GD line:
  Opening = the pool at the 1st (a pool born in the month opens at what it
  brought in), Consumed = what the month's SALES took less sale returns (the
  same figure as Annex-H1's Supplies), Other (columns AH:AI, out positive) =
  Opening - Consumed - Balance, Balance = the pool at month end -- so a month's
  Balance IS the next month's Opening and every row adds up. Until 2026-11-20
  Consumed was every OUTWARD take: a stock adjustment reversed the same day
  read as consumption (Alpha, Oct 2026: 2.13M) while its reversal read as new
  stock, and a restatement month added up on almost no row. A RECEIPT (GD
  arrival, purchase bill, goods receipt) that pays off sales made before it
  (`ShortfallKey` takes on its own movement) opens its line at the FULL
  arrival and hands the settled part over in Other, against the "sold beyond
  stock" line, so the two cancel on Annex-H1 and Purchased/Imported is the
  whole GD (2026-11-21; it had shown the GD net of the settlement -- AY Oct
  2026 understated by 720,412.32). An inward ADJUSTMENT that settles a
  shortfall is not a purchase and stays in Other.
  Consumed is FIFO COST, never the invoice's sale value (maintainer's decision:
  clients write the sale value; the sheet must agree with the stock screen and
  the COGS relief). A GD line dated after the month that the month never drew
  on is left out and counted on the Summary. It buckets by `MovementDate`, which
  is why the invoice sync must re-date a movement when only the bill's date
  changes (`SyncInvoiceStockMovementsCoreAsync`'s no-op guard; reflow suite 6.9).
- **Annex-H1 is the monthly sheet rolled up, never a second calculation**
  (2026-10-03). `GET .../annex-h1/excel?month=` runs the same
  `BuildMonthlyDataAsync` as the monthly sheet and `Helpers/AnnexH1` groups its
  lines per HS code (normalised to NNNN.NNNN) x unit x rate. Values are the
  stock value excluding tax (maintainer's decision: H1 "at cost" = the figure
  the screen and ledger show). Opening = held on the 1st (the line's Opening
  minus what arrived during the month), Purchased/Imported = `Received*`,
  Supplies = `Sold*` (invoice takes net of returns; 0% rows are exempt),
  Closing = the walk's month-end. Adjustments, revaluations and restatements
  have no H1 column, so they land in a derived "Other" the consultant reviews --
  never silently inside Supplies. FIFO suite step 8b.
- **Reconcile to my stock sheet is the supported way to match a client's sheet**
  (2026-10-03; never hand adjustments, which drain the wrong GDs). The screen
  reads the sheet with the opening-stock layout reader, and
  `Helpers/StockSheetReconciler` (pure) plans per item: rows matched by GD + HS,
  then the one item under the HS code, then by name; anything else is a
  question (or -1 = leave the row out). A quantity correction is PROPOSED only
  for a counted (whole / one-decimal) sheet quantity that differs -- clients
  often derive quantity as value / price, and then the books' quantity stands
  and the gap sits on the derived line. Zero-stock rows with only derived crumbs
  are reported, never forced in. Apply re-plans from the rows (never trusts the
  client's plan) and runs the corrections (dated the sheet's month end) and the
  FIFO restatement in ONE transaction -- `AdjustStock` / `RestateFifo` join an
  outer transaction when one exists. The sheet is read by the opening-stock
  preview with `purpose=reconcile`, which skips that import's two "already
  imported" checks (file hash and unchanged quantities) -- a month-end sheet
  matching the books, or the very sheet loaded as opening stock, is exactly what
  reconciling is for; every READING check still applies. The screen offers the
  shipped `opening-stock-template.xlsx` as its sample. Suite:
  `scripts/test_stock_reconcile.py` (37 checks); cross-company in tenant suite 21.
- **Three guards against reconciling to the wrong sheet** (2026-12-07, AY Traders:
  October was reconciled on 14 Nov to a DRAFT sheet that valued one GD at a
  fraction of what the books recorded, so the GD was written down; the
  consultant then corrected their sheet, and one item was "fixed" by a December
  revaluation with no reason, leaving October short):
  1. **A row valued unlike its recorded GD** -- `StockSheetReconciler.CheckGdValues`
     compares each row's value PER UNIT (unchanged by sales) with the
     `ImportConsignmentLine` the books recorded (selling value / quantity; by name
     where a GD has several lines under one HS code, else the range of them).
     More than 5% and more than 1,000 off holds Apply until the operator ticks
     that the consultant confirmed the sheet (`AcceptGdValueDifferences`).
  2. **A month reconciled again** -- the plan lists the sheets that month end was
     already reconciled to (`EarlierReconciles`) and holds Apply until
     `ReplaceEarlierReconcile`. Same-date restatements apply in entry order, so the
     later sheet wins for every item it lists; an item only the earlier sheet
     listed keeps its values.
  3. **A value correction says why, and in which month** -- `POST /stock/adjust`
     refuses ANY adjustment with no Notes (quantity too since 2026-12-08: 33 of
     the importer's 71 hand adjustments carried none), and answers 409
     `after_stock_sheet` for a value change dated in a LATER month than the
     item's last stock-sheet match unless `ConfirmAfterStockSheet` (the screen
     asks; reconcile and split pass it).
  MCP `prepare_stock_reconcile` takes both confirmations and lists both checks in
  its refusal; `prepare_stock_adjustment` requires `notes` and takes
  `confirmAfterStockSheet`. The plan also lists the hand adjustments entered
  since the company's last reconcile (`AdjustmentsSinceLastReconcile`:
  Adjustment movements and Revaluations that are not restatements), so the
  operator sees what the sheet is about to overwrite. Informational, never
  blocking.
- **A sheet row below zero is matched as an amount OWED** (2026-12-11, AY
  Oct 2026: the corrected sheet showed belt and cutlery below zero -- sold
  before their GD -- and the planner set them aside, so the 7 Dec re-match left
  both on the 14 Nov draft's lines). `StockSheetReconciler.Plan` turns an item
  whose sheet value is below zero and quantity not above zero into ONE line at
  the books' quantity and the sheet's value; an item the books still hold
  stock of is an error instead. `StockRestatementService` accepts such a line
  only as the item's only line. In the walk the match clears the pools and
  owes that value (the same `owed` list a sale by value past every pool uses),
  so the next inward pays it off first; the arrival hands over the owed units
  and no sale's quantity is re-derived from it. Anything dated before such a
  match and entered after it is walked right after it (`WalkOrder`), so a late
  GD reduces what the sheet says is owed; the late-GD re-match skips these
  items. Harness case 28, `test_stock_reconcile.py` section 10.
- **Month watch lists the causes as they happen** (2026-12-11). `GET /api/stock/company/{id}/month-watch?month=yyyy-MM`
  (`stock.dashboard.view`, read-only; MCP `check_month_watch`; `Components/stock/MonthWatchPanel`):
  entries dated on or before the latest sheet match but typed after it, hand
  adjustments in the month, invoice lines whose goods read like another item
  (`Helpers/ItemGoods` + `ProductNameMatch.BestItem`, the ONE item-goods
  definition the invoice line check also uses), cost gaps from the bill-cost
  check, and items below zero. It never compares a sheet; that stays Reconcile.
  Suite: `scripts/test_month_watch.py`.
- **A difference against a consultant's sheet is traced, then fixed at the
  invoice, then reconciled** -- the `reconcile-stock-sheet` skill, with the
  read-only tools in `scripts/stock_sheet_check` (sheet reader, stock reader,
  comparer, and the copy the Reconcile screen can read). Never reconcile to a
  sheet with a blank description, a negative row or an un-reduced quantity: it
  writes stock off or adds sold stock back.
- Suites: `cd scripts/stock_fifo_harness && dotnet run -c Release` (offline, links
  the real walk), `python scripts/test_stock_fifo.py`, `node scripts/test_fifo_pricing.mjs`,
  and the READ-ONLY production check `cd scripts/stock_fifo_prod_check && dotnet run -c Release`
  (build the app first; it runs the shipped loader over real data, SELECT only).

### 5b-18. The Import Tax Desk -- GD register, input-tax worksheet, tie-out (2026-10-05)

Purchases -> Import Tax Desk (`pages/ImportTaxDeskPage.jsx`, permission
`importcosting.taxdesk.view`). Three READ-ONLY views, company-wide (a
division-restricted user is refused, never shown a partial return).

- **The worksheet is by CLAIM month, from the documents, not the ledger.** The
  ledger posts a GD's input tax on its GD date; the return claims it in its claim
  month. `Helpers/InputTaxWorksheet` (pure) walks the carry-forward from the
  company's first month of activity: output tax = bills' GST + further tax (credit
  notes subtract; void, demo and FBR-cancelled excluded); input = the GDs CLAIMED
  in the month (sales tax + 3% value-added tax + GST/FED, via
  `ImportCostingCalculator`) + purchase bills less purchase debit notes;
  admissible = min(available, cap% x output), never below zero. The cap and the
  claim window are `TaxCompliance:Section8BCapPercent` / `AgingMonths` -- the SAME
  settings the per-bill claim panel reads. It is a worksheet: the Tax Summary
  report stays the ledger's account.
- **A GD line's claim month** is its own, else the GD's `GdClaimPeriods` row.
  Claim-by = GD month + window; listed as lapsed / open / claimed late.
- **Collectorate and GD type are READ from the GD number** (`GdNumberParts`,
  `KAPE-HC-12274`), never stored, and only codes whose meaning is certain are
  named. A GD known only from the opening stock sheet is listed with no duty or
  tax figures -- blank, never estimated.
- **The tie-out** (`GET /api/stock/company/{id}/tie-out?month=`, FIFO only)
  compares the FIFO walk to month end, the H1 roll-up of the monthly sheet, the
  Inventory account (`IGeneralLedgerService.GetAccountBalancesAsync` -- account
  opening balance + lines; a bare sum of journal lines misses the opening and was
  off by the whole opening stock), and the GD dues (credited less payments dated
  by then) against Import Clearing.
- **Arrivals post at DECLARED value** (2026-10-05, maintainer's decision). A
  New Arrivals GD debits Inventory at its lines' declared (selling) value -- the
  basis the stock walk and the monthly COGS relief carry -- credits Import
  Clearing with what is OWED (landed cost + import taxes; the settlement cap is
  unchanged) and puts declared - landed in `ControlType.InventoryValuationReserve`
  (equity, seeded by `ImportCostingAccountSeeder` / the CoA preset), the same
  treatment opening stock gets through opening equity. Landed cost stays the
  margin figure. Booked at landed cost, every arrival left declared - landed
  between stock and ledger (Pak Trade KAPE-HC-9509: 586,532.17). GDs posted before
  the change are re-posted, idempotently, by `POST /api/accounting/gl/company/{id}/
  repost-arrivals` (`accounting.gl.manage`, audited
  `ARRIVALS_DECLARED_BASIS_REPOST`). The tie-out's `ArrivalsBasisGap` measures what
  each GD entry ACTUALLY debited, so it reads zero once re-posted.
- Suites: `scripts/test_import_tax_desk.py` (27 checks), harness `gdparts.*` /
  `itw.*`, tenant suite 21 (5d).
- **An arrival debits Inventory with what its MOVEMENT carries** (2026-10-05):
  `qty x unit cost` at the movement's 4dp unit cost, not the line's selling
  value. They differ by up to qty x 0.00005, and the stock walk reads the
  movement, so posting the selling value left a few paisa between stock and
  ledger on a large-quantity line (Alpha: 2.02 in Sep). The tie-out's declared
  figure reads the movements for the same reason.

### 5b-19. GD charges, customs units and letters of credit (2026-10-05)

- **A GD charge belongs to the whole GD** (`ImportConsignmentCharge`: freight,
  clearing agent, wharfage, demurrage, port, other). New Arrivals only: a
  Backfill GD re-priced stock already on the books and posts nothing, so a charge
  has nowhere honest to land. `Helpers/ImportChargeAllocator` is the ONE spread:
  by assessed value (by quantity when no line has one), the last line taking the
  rounding remainder, so the shares always sum to the charges. Stored per line as
  `ImportConsignmentLine.ChargesAllocated`.
- **A charge raises LANDED cost, never declared value.** Each arrival movement's
  `ActualUnitCostExcludingTax = (CostExcludingTax + ChargesAllocated) / qty`;
  the selling value, the FIFO pool's value and every FBR figure are untouched.
  In the GD's journal entry the charge is owed (Import Clearing up by exactly the
  charge) and narrows the valuation reserve (declared - landed - charges);
  Inventory does not move. Add and delete re-spread and re-post in ONE
  transaction, and a delete that would leave the GD settled for more than it is
  credited is refused. A line correction keeps its share
  (`(newCost + ChargesAllocated) / qty`).
- **A customs unit is a per-company conversion, never a catalog change.**
  `CompanyItemTypeSetting.CustomsUnit` / `CustomsUnitFactor` say how many of the
  item's own unit make one customs unit (1 Dozen = 12 Pcs). Preview converts a
  line matched to that ONE item whose unit equals the registered customs unit:
  quantity x factor (4dp), unit becomes the item's, and the match note says so.
  A converted line echoed back already carries the item's unit, so it can never
  convert twice. `PUT /api/spreadsheet-import/gd-costing/company/{id}/customs-unit`
  (`importcosting.sheet.run`) sets it; factor <= 0 clears it; the item's own unit
  is refused. The review offers "1 {unit} = [x] {itemUnit}" on the unit problem.
- **Letters of credit are record-keeping only** (`ImportLetterOfCredit`, unique
  `(CompanyId, LcNumber)`, Restrict on Company, deleted by
  `CompanyService.DeleteAsync` after the consignments). Nothing posts. A GD links
  through the plain column `ImportConsignment.ImportLcId` (no FK, so no second
  cascade path) plus `BlNumber`; the link refuses another company's LC, and
  deleting an LC unlinks its GDs. Totals under an LC are summed from its GDs.
  `importcosting.lc.view` / `.manage`; page Purchases -> Letters of Credit.
- Suites: `scripts/test_import_charges_units_lcs.py` (24 checks), harness
  `charges.*`, tenant suite 21 (5e).

### 5b-20. The dashboards: every figure drills to what makes it (2026-10-18)

Overview (`pages/DashboardPage.jsx`) and Accounting (`pages/AccountingDashboardPage.jsx`) share
`Components/dashboard/`. A figure either opens a breakdown that ADDS UP to it, or is not clickable.

- **One sale filter**: `Helpers/DashboardSalesFilter` -- `!IsDemo && !IsCancelled && FbrCancelledAt == null`, notes included SIGNED (credit -, debit +; DocumentType 9/10 ARE the notes, never excluded). KPIs and drills both use it.
- **Receivables = `GetAgedReceivablesAsync(...).Total`**, the report's figure. Division-restricted users get null plus `ReceivablesScopeRestricted` (company-wide, not scopable); never add division scoping to GL aging. 236G/H billed is shown beside it, not inside it. **No overdue / past-due figure or flag** on the tile or its drill: receipts are on account (§5b-8), so the non-current slice reads settled customers as past due.
- **Margin is revenue less LANDED cost** of what left stock. Declared COGS is not margin; do not put the two on one card.
- **One stock walk per load.** `ItemStockPositions.Compute` is cached per range for the request (`DashboardService.WalkAsync`); the hero, the monthly series (its optional `landedByMonth` accumulator), the health list and the inventory section's stock value all read that one walk. Never add a per-month or per-section re-walk.
- **Payable to FBR** is the Import Tax Desk worksheet (`InputTaxWorksheet.Build`, never recomputed here) plus 236G/H and withholding. Gate `dashboard.kpi.sales.view`, company-wide only, WHOLE claim months covering the period (the panel labels them; week/custom shows its month). All-time reads the last 36 months.
- **236G/H is not in the GL.** The panel reads it from invoices; posting it is a separate task.
- **Drills must tie**: each level's rows sum to its parent figure (0.05), level 2 is capped at 500 rows and sets `Truncated`. A tile whose breakdown cannot tie (GL Inventory vs the stock walk, Invoices count, Received, Stock 90+ days) has NO drill.
- **No aging buckets anywhere** (§5b-8): the accounting page charts Top 10 customer balances (receivables drill level 1) instead.
- **Permissions**: every breakdown needs `dashboard.view`; the kinds `sales`, `receivables`, `margin-landed`, `tax-payable` and `adv-tax-236` also need `dashboard.kpi.sales.view` (server-enforced). Payables, stock and recoverable tiles are not sales figures: they show with the hero (sales OR purchases KPI). The UI renders a drill, chart click or health note non-clickable without them (§2) -- keep both ends.
- **An invoice row says which screen owns it** (`values.docType`: `bill` / `creditNote` / `debitNote`). Note numbers are unique per kind, so a note opens `/credit-notes` or `/debit-notes` (`invoices.list.view`), never `/bills` (`openBillPath` in `utils/dashboardDrill.js`).
- **Drill URL state**: the panel (`KpiDrilldown` via `useDrillState`) owns `?drill=&group=`; the page owns `dperiod/dfrom/dto` and seeds the panel from `drillFromSearch`, so Back from "Open bill" reopens it. A drill restored for another window has no card figure and shows none.
- **Periods are Pakistan time** (`PakistanClock.Today`), never `DateTime.Now`; stored period ids are validated against the known list.
- **Theme tokens `--dash-*`** only (no hard-coded colours); cards stay light in OS dark mode like the rest of the app. Names line-clamp, never nowrap+ellipsis.
- Suites: `scripts/test_dashboard_kpis.py` (live; `--db` for the DB-backed cases) and `node scripts/test_dashboard_ui.mjs` (offline).

### 5b-21. A customer's opening balance is ONE document, posted to equity (2026-10-20)

`PUT /api/customer-ledger/company/{id}/client/{clientId}/opening-balance`
(`customerledger.opening.manage`, audited `CLIENT_OPENING_BALANCE`) ->
`ClientOpeningBalanceService`. Signed amount: + owes us (a migrated invoice),
- paid ahead (a migrated credit note), 0 removes.

- **One document per client, keyed on `ExternalRef =
  ledger-open:{company}:client-{id}`** (`Helpers/ClientOpeningBalance`). A second
  save REPLACES it; never add a second opening.
- **The `ledger-open:` prefix means "brought forward, not sold"** for the ledger
  import's opening rows too: `PostingService.PostInvoiceAsync` credits Retained
  earnings (else Suspense) instead of Sales, `DashboardSalesFilter` and Invoice
  Sales Detail leave it out. It is a journal entry, not an edit of the A/R
  account's opening figure, so a GL rebuild recreates it.
- **Never use the customer-ledger import for this on a live company**: its commit
  sets `GlLockDate` and REPLACES the A/R account's opening figure.
- Receipts may be allocated to it; once they are, it cannot drop below them, be
  removed, or flip to paid-ahead. The period lock applies to both dates.
- Permission: `Clients > Opening balance` (key unchanged). The GET that the
  dialog reads takes the same key, so one tick is enough (§2b rule 7).
- **Where it must show, and where it must not** (2026-10-20). `ClientOpeningBalance`
  holds the two shared pieces; reuse them, never restate them:
  - `NotOpening()` on every query that counts SALES or lists bills / invoices /
    credit notes as documents: bill lists and counts, Clients-page counts and
    Documents tab, sales register, Invoice Sales Detail (both copies),
    dashboard FBR KPI, the start-numbering lock, the GL switch-on guard.
  - `PaidAheadByClientAsync` is THE rule for a paid-ahead opening in a
    receivable built from sale invoices (which drop credit notes): Clients A/R,
    aged receivables (and so the dashboard tile), customer portal.
  - It is a BALANCE everywhere a balance is read: the ledger's Opening figure,
    the dashboard receivables drill's own "Opening balance" column / row, the
    portal header, labelled "Opening balance" in the party reports.
  - Receipts settle it FIRST, whatever its date (`OutstandingInvoice.IsOpening`
    in the planner; `for-receipt` lists it first, flagged `isOpening`).
  - Bill actions refuse it (`InvoiceService.AssertNotOpeningBalance`: edit,
    item-type edit, delete, void, FBR exclusion); print returns 404.
  - A new screen that reads invoices per customer must pick one of the two.
    Suite: `test_customer_ledger.py` suite 10.
- Suites: `scripts/test_customer_ledger.py` suite 9, tenant suite 14.

### 5b-22. One Invoices screen (2026-10-28)

The importer's Bills and Invoices tabs are ONE screen, `/invoices`
(`InvoicePage` mode `invoices`); `/bills` redirects there with its query
string. Importers never adjust quantity or item type for FBR, so:

- **Edit is the full edit** (`bills.manage.update`, PUT). The narrow
  `invoices.manage.update.itemtype[.qty]` keys stay in the catalog (shared with
  the other lines) and open nothing here; nothing on the importer writes
  `InvoiceItemAdjustment` (`writeMode` is always `"bill"`).
- **Permissions are unchanged, only regrouped**: either list key opens the
  screen; `bills.*` reads "Invoices > Making invoices" in the role editor;
  either print key prints. The server is still the authority on every action.
- **One printed document, the Invoice** = the `TaxInvoice` template (what every
  live customer's layout uses). The `Bill` type is HIDDEN, not deleted
  (`PrintTemplateTypes.Retired`, `templateSampleData.isOfferedTemplateType`):
  not in the template list, editor, starter gallery, portal choice or MCP print
  tools; existing Bill rows and a portal already set to Bill keep working.
- **Card and table offer the same actions**: `utils/invoiceActions.js`
  (`buildInvoiceActions`, `fbrChip`, `statusReason`) decides, and
  `Components/InvoiceActionBar.jsx` draws both. Icon + label + tooltip on every
  action, danger last, state decides what shows and `statusReason` says why
  (e.g. no Edit on a filed invoice). No payment chip -- §5b-8 still holds.
- **A line never saves a blank description**: `AppDbContext.FillBlankLineDescriptions`
  fills it on SaveChanges (company DisplayName, else the line's item name,
  else the catalog name; non-inventory: its default text). FBR still gets "".
- **FBR HS codes on the line, item made on save**: with `itemtypes.manage.create`
  the picker (`offerFbrCodes`) lists tariff codes the company has no item for.
  The line carries a pending `newItemType`; the controller (and MCP
  `prepare_bill`) re-checks the right, opens ONE transaction, and
  `Helpers/NewItemTypes` makes the item through `ItemTypeService.CreateAsync`
  (or registers the shared placeholder when its name is unchanged -- never
  touching its global `IsFavorite`, or reuses a visible match); the invoice
  service joins it (`BeginOrJoinTransactionAsync`). A failed invoice leaves no
  item. The company is always the asserted one, never the body's.
- **The stock guard is never loosened**: `utils/lineStock.js` shows "No stock"
  before save; on a hard-block company Save stays disabled (the importer's
  guard does not honour `stock.overcommit.allow` on invoices), and "Add item
  and record stock" opens the item form prefilled -- an opening quantity there
  must carry a value, or the sale would carry no cost.
- **Filed by hand on FBR's portal** (2026-10-28): the card's "Filed on FBR portal"
  action (`invoices.fbr.reset`, unsent invoices, FBR on) and MCP
  `prepare_fbr_reset` mode `recordManual` both call the reset valve, which marks
  the bill filed with no IRN and the portal's number. An invoice takes its goods
  out when it is SAVED, so by default recording changes no stock; the dialog
  lists each HS code on the invoice and the operator may untick one to keep its
  goods in stock (`keepInStockHsCodes` → `InvoiceItem.KeepInStock`, which
  `StockService` skips; edits keep it, mode `retry` clears it and takes the
  goods out again; codes not on the invoice are refused). Such a bill stays
  editable (`IsInvoiceEditable`), so the screen shows Edit; it gets no credit
  note or correction, because a note is filed against an IRN it does not have.
  It may also be DELETED (2026-12-03): `DeleteAsync` refuses `Submitted` only
  when not `FbrFiledManually`, and the screen offers Delete on the same test.
  Deleting reverses its stock and ledger; withdrawing the portal filing is the
  operator's.
- **Filed by hand, chosen on the New invoice forms** (2026-10-29): both create
  forms (from challans, without) show "Already filed on FBR's portal?" to
  holders of `invoices.fbr.reset` when FBR is on. `manualFbrFiling` on the create
  DTO makes the controller check that key (403 otherwise) and run the same reset
  valve INSIDE the create transaction, so a refused filing rolls the invoice
  back rather than leaving it unfiled. Kept HS codes are flagged before the hard
  stock block (`MarkKeptInStock`), because goods that never leave stock cannot
  run short; a code not on the invoice is refused.
- Suites: `python scripts/test_importer_invoice_screen.py --base <url>` (87),
  `node scripts/test_invoice_screen.mjs` (53); the reflow gate's suite 8 pins
  the kept-in-stock choice.

### 5b-23. A line priced from an amount takes out what the amount buys (2026-11-15)

`InvoiceItem.StockQuantity` (nullable) is what a line takes out of stock when
that is not its billed `Quantity`. `Helpers/StockOutQuantity.cs` is the ONE rule
(pure; linked by the offline FIFO harness).

- **Why.** Entering an AMOUNT bills a whole quantity (5b-7), and the amount
  rarely buys whole units. A small amount billed against one costly unit took
  the whole unit's value out of stock, while the consultant's stock sheet takes
  off the invoice amount. With the stock quantity, value out = the amount billed.
- **Only the stock movement changes.** The invoice, its print, the FBR payload
  and every total keep the whole `Quantity`. `StockService` posts
  `StockOutQuantity.Of(...)`; the dual-book overlay quantity still wins over it.
- **It is the rounding of the billed quantity, nothing more.** `Resolve` refuses
  (400) a value a whole unit or more from `Quantity`; equal or non-positive
  stores null. Never widen that bound: a free second quantity is an unchecked
  second book.
  (A company selling by value -- 5b-24 -- is different: there the quantity is
  the FIFO walk's, never a caller's. So is an old invoice put right by MCP
  `prepare_invoice_stock_by_amount`, see 5b-24.)
- **Set only by pricing from an amount**: the two invoice forms
  (`utils/fifoPricing.js` `amountStock` / `rowStockQuantity`) and MCP
  `prepare_bill` lines that give `amount` (`StockOutQuantity.PriceFromAmount`,
  the server copy of the forms' rule; change both). A quantity and rate typed by
  hand send none, so the whole quantity leaves: that is how a whole unit sold
  cheaply is billed, and the form's notice says so.
- **Edits.** `AfterEdit`: a value sent replaces it (0 clears); none sent keeps it
  only while item, quantity and unit price are unchanged. The narrow item-type
  PATCH clears it on any such change. A challan-built bill never has one.
- **Notes.** A stock-returning note line carries its SHARE (`Share`), so a
  return brings back what left.
- **The oversell guard and the forms' shortfall test measure the stock
  quantity.** The close-out rounding skips a line that has one.
- **Existing rows are not backfilled.** Null means the billed quantity, exactly
  as before.
- **Diagnosis.** `GET /api/stock/company/{id}/bill-cost-check?from=&to=&minGap=`
  (`stock.dashboard.view`, FIFO only, read-only; MCP `check_bill_stock_cost`):
  each invoice line's amount beside the FIFO cost it took out, largest gap
  first, totals over every line. Start here when stock value disagrees with a
  sheet that deducts invoice amounts.
- Suites: reflow gate suite 9, harness case 25, `test_fifo_pricing.mjs`,
  `test_mcp_parity.py` (bill by amount, `check_bill_stock_cost`), tenant route list.

### 5b-24. Invoices take their AMOUNT out of stock, from a company's date (2026-11-17)

The consultant's GD stock sheet deducts each invoice's amount and derives
quantity from value. Operators type invoices and GDs 7-26 days late and in any
order, and type quantities by hand (127 of 133 importer lines Sep-Oct), so a
quantity-driven FIFO walk drained different GDs at different costs and the
sheet and the software drifted every month.

- **Every FIFO-by-GD company, old and new, for invoices ENTERED after it
  shipped** (maintainer's decision 2026-11-17: no setting, and no matched figure
  may move). The boundary is a watermark, not a date: `SystemSettings`
  `Stock.SaleByValueAfterInvoiceId` = the highest invoice id at the first start
  of this code (Program.cs writes it once). Invoices at or below it keep the
  quantity rule whatever their date -- a date would have re-valued R & R's and
  Vertex's November invoices already entered. **Never rewrite the watermark**:
  moving it re-values every invoice in between. A note follows the invoice it
  adjusts (`OriginalInvoiceId`). A weighted-average company has no FIFO walk
  and is unaffected.
- **The rule**: an invoice movement past the watermark takes out its lines'
  `LineTotal` (excluding tax), drained from the pools in the usual FIFO order;
  the quantity that leaves is what that value buys. A note puts back its value.
  So per item: **value = GDs in - invoiced**, whatever order things were typed
  in. The quantity typed on the invoice, its print and the FBR filing are free.
- **The walk does it** (`GdFifoValuation`, `Book.SaleValues` keyed by movement,
  filled by `StockCosting.BuildAsync` from `InvoiceItems`, split over an
  invoice's movements of one item by quantity). A sale past every pool OWES its
  value; the next inward hands over exactly that value, oldest owed first, and
  the sale's quantity becomes what it bought (`Result.SaleQuantities`). A
  worthless pool is never sold from. A restatement clears what is owed.
- **A sale draws on stock ENTERED BEFORE it first** (pool `MovementId` below
  the sale's id; opening lots always qualify). A GD typed in later never
  changes what an earlier sale took, so it lands whole beside it -- as the
  consultant adds a late GD -- and a late GD cannot ripple through the
  quantities of every sale dated after it. Only what that stock cannot cover
  comes from stock entered since.
- **A sale dated BEFORE a stock-sheet match but entered AFTER it is walked
  right after the match** (`GdFifoValuation.WalkOrder`): the sheet already
  describes the stock on its date without it, so its amount comes off the
  sheet's lines. Harness cases 26 i-k.
- **The stored quantity follows the walk.** `StockCosting.RederiveSaleQuantitiesAsync`
  writes each sale's bought quantity onto its movement (4dp) so every SQL
  on-hand sum agrees with the walk. It runs at the top of
  `PostingService.PostInventoryPeriodsAsync`, which every stock change already
  calls -- so a late GD re-prices the earlier sales' quantities by itself. The
  walk ignores the stored quantity of a sale by value, so this is idempotent.
- **A sale beyond stock is never refused under FIFO by GD** (2026-11-21,
  maintainer's decision; until then the hard block refused an amount above the
  stock value). Importers sell goods whose GD has not landed: the item goes
  negative (the amount is owed), and the next inward movement pays the oldest
  owed sale off first, by value -- `GdFifoValuation`'s owed list.
  `StockCostingMethod.BlocksSaleBeyondStock` is the ONE rule (tracking AND
  `StockGuardHardBlock` AND not FIFO by GD); `AssertBillStockAvailabilityAsync`
  and `CompanyDto.StockBlocksSale` both read it, and the invoice forms read the
  DTO flag, never the switch, so they warn and save. Weighted-average companies
  and sales-order reservations still block. The opening stock import no longer
  switches the block on. The close-out round-up is skipped (a sale by value
  never takes a whole bin).
- **5b-23's one-unit bound does not apply here**: the stored quantity is the
  walk's, not a caller's. Lines before the date keep 5b-23 exactly.
- **An invoice from before the watermark can be put on the amount rule, one at
  a time** (2026-12-08, maintainer's decision: no new setting, the watermark
  never moves). MCP `prepare_invoice_stock_by_amount` (`stock.policy.manage`,
  every division) -> `Helpers/InvoiceStockByAmount`: the ERP works out the
  quantity that lands the item's value where the walk would put it if this
  invoice sold by value (bisection on the quantity walk, so a shortfall settled
  by a later GD comes out right too), then stores it on the movement and on the
  line's `StockQuantity` (split by quantity), re-posts the relief from the
  invoice date, and audits `INVOICE_STOCK_BY_AMOUNT`. The invoice, its print and
  its FBR filing never change. Refused: an invoice already past the watermark, a
  note, voided or FBR-cancelled, an opening balance, a note against it, a locked
  period, an overlay company, an item in two movements. Only for invoices whose
  cost is far from their amount and the consultant deducted the amount: on AY's
  October most old invoices already agreed with the sheet and were left alone.
  Suite: `scripts/test_invoice_stock_by_amount.py --base <url> --db <local db>`
  (moves the LOCAL watermark and restores it).
- Remaining differences against the sheet are real ones: an invoice on the wrong
  item, a sheet typo, or the consultant drawing a different GD row (per-HS
  totals still agree).
- Suites: harness case 26 (`scripts/stock_fifo_harness`),
  `python scripts/test_stock_sale_by_value.py --base <url>` (GD first, any
  typed quantity, the late GD, value refusal, edit, delete, a back-dated
  invoice, cost check, MCP `prepare_bill`). Because every new invoice on a
  FIFO company sells by value, the suites that pin QUANTITY behaviour run
  their test company on the weighted average (the stock gate,
  `test_stock_itemtype_reflow.py`, whose 5b-23 cost checks therefore left it),
  price each bill at its exact FIFO cost (`test_stock_fifo.py` 5-11b), or sell
  by stock adjustment (`test_stock_fifo.py` 12d-12f, on their own item where
  needed). The late-GD re-match those sections pin exists for the quantity
  invoices entered before the watermark.

### 5b-25. Revise a recorded GD from one sheet (2026-11-27)

A GD that customs re-assessed used to be corrected one line at a time, and a
line it gained or lost could not be handled at all once its goods had sold
(delete-and-reimport is refused then). Consignments now has **Revise from
sheet** on every New Arrivals GD, and MCP has `prepare_gd_revision`.

- **The sheet is the whole GD as it should now read.** The dialog downloads the
  recorded GD in the built-in costing layout (`GET /import-consignments/{id}/sheet`):
  that file IS the template. A selling value the costing gives is left blank in
  it, so it follows an edited row; only a typed-over one is stated.
- **`GdRevisionService` builds one plan, on preview and again on apply.** A sheet
  row is paired with a recorded line by the same description under the same HS
  code, else by the same item; a paired row is unchanged or changed, an unpaired
  row is new, a recorded line left over is removed. Apply rebuilds the plan from
  the submitted lines against the GD as it then stands, so a stale review
  cannot land.
- **It reuses the three existing writers, in one transaction.** New lines go
  through `GdCostingImportService.CommitAsync(appendToConsignmentId)`, changed
  lines through `ImportConsignmentService.UpdateLineAsync(partOfRevision: true)`,
  removed lines lose their arrival movement. The GD's entry is withdrawn and
  re-posted ONCE, and the monthly stock relief recomputed once, at the end.
  Never add a second place that writes a GD line.
- **A revision follows the sale rule on stock below zero** (2026-11-30,
  maintainer's decision; until then it was always refused). Per item, what the
  revised GD brings is set against what has already left. Where a sale beyond
  stock is not refused (`StockCostingMethod.BlocksSaleBeyondStock` is false:
  every FIFO-by-GD company), a quantity cut below what was sold, or a sold line
  removed, applies and the item shows below zero; the plan carries a warning
  naming the item and the figure. Where it is refused (weighted average with
  the hard block) it blocks the WHOLE revision as before. The single-line
  correction still refuses. Filed invoices are never touched.
- **Scope, on purpose:** New Arrivals GDs only (a Backfill GD priced stock that
  was already held; its lines are corrected singly), and a GD with charges is
  refused until they are removed (they are spread by assessed value). Rows for
  another GD are ignored with a warning.
- Routes take the company from the STORED consignment; preview and apply need
  `importcosting.sheet.run`, the sheet `importcosting.consignments.view`.
- Suites: `scripts/test_gd_revision.py` (48), `test_mcp_writes.py` (4 cases),
  `test_tenant_isolation.py` suite 19 (2 probes).

### 5c. Customer Portal — the only anonymous surface

`Controllers/PublicCustomerPortalController.cs` is one of just two
`[AllowAnonymous]` controllers in the repo (the other serves product images).
Authorization here is opt-in per controller — there is NO global fallback
policy — so the attribute is carried explicitly and the reasoning lives in a
header comment. Read it before touching anything in that file.

Rules that must not be relaxed:

- **No tenant guard works on this path.** Every `ICompanyAccessGuard` /
  `IDivisionAccessGuard` method takes a `userId`, and the seed admin id (1) is
  granted everything unconditionally. Never synthesise a user id to reuse them.
  Scope comes from `[ResolvePortal]` → `ResolvedPortal`, and every query filters
  on BOTH its CompanyId and ClientId.
- **No public method takes a company, client or invoice id from the caller.**
  The route carries the document NUMBER, resolved inside the portal's scope.
- **One generic 404 for every token failure** (unknown / malformed / disabled /
  revoked). `GlobalExceptionMiddleware` echoes 4xx messages verbatim, so
  distinct wording is an enumeration oracle.
- **The token is a bearer secret.** It is in `SensitiveDataRedactor`, masked out
  of Serilog by `Helpers/PortalTokenLogMasker`, and masked in audit rows. Never
  log it, and never echo the management list response into a log.
- The portal serves ONE document type, stored on the row (`CustomerPortal.DocumentType`:
  `Bill` | `TaxInvoice` | NULL = auto, legacy rows only). Since 2026-10-28 the
  screen offers only `TaxInvoice` (labelled "Invoice"); a row already on `Bill`
  is shown read-only and keeps printing (§5b-22). Bill and Tax Invoice are
  different templates fed by different print DTOs, so template and data are chosen
  together in `ResolveDocumentAsync` — never swap one for the other. An explicit
  choice is absolute: if that template is missing, printing is OFF.
  Beware `IPrintTemplateRepository.GetForExportAsync` — despite the name it filters
  `ExcelTemplatePath != null`, so it is the EXCEL resolver and returns null for
  HTML-only templates.
- Any new public endpoint needs a case in `scripts/test_customer_portal.py`
  suite 4 (IDOR) — that suite is the only automated proof the hand-rolled scope
  holds.

### 5c-3. Bulk invoice download — ONE service, two authorization scopes (2026-09-09)

`Services/Implementations/InvoiceBulkService.cs` resolves a batch of invoices to
render, and it is the ONLY place that does. Both surfaces call it: the internal
Invoices screen (`Controllers/InvoiceBulkController.cs`) and the public Customer
Portal (`POST .../invoices/bulk`). **The only difference between them is the
`InvoiceBulkScope`** — everything else (selection, template resolution, naming,
date validation, the cap) is shared, so the two cannot drift.

- **Rendering is in the BROWSER, and that is not a shortcut.** There is no
  server-side PDF writer in this solution and the templates are arbitrary
  HTML+CSS, so a .NET PDF library cannot render them without rewriting all ~233
  of them. The split is: server decides WHAT (authorization, selection,
  templates, names), `myapp-frontend/src/utils/bulkInvoiceDocuments.js` decides
  HOW (merge, render, ZIP, consolidated). Both surfaces then share one renderer,
  which is why a bulk PDF of one invoice equals its one-off PDF.
- **`InvoiceBulkScope` has no public constructor** — only `ForUser` and
  `ForPortal`. Same reasoning as `ResolvePortalAttribute` being a filter: the
  check must be impossible to forget on the endpoint someone adds later. A
  request's `clientId` / `divisionId` are FILTERS intersected with the scope and
  can only narrow it.
- **The portal's request type is deliberately smaller.** `PortalBulkRequestDto`
  carries a date window and nothing else, so a customer POSTing `clientId` or
  `templateId` is not rejected — the value has nowhere to land. Absent beats
  validated.
- **ONE request per batch, never one per invoice.** The portal is behind the
  120-per-minute `"portal"` limiter, so a per-invoice loop would trip it at ~120
  documents and look like abuse. The template HTML is therefore sent ONCE per
  distinct template (8–15 KB each) rather than once per invoice.
- **A pinned template must belong to the scope's company**, and a portal may
  never pin one. A template row carries its company's letterhead, logo and
  stamp, so rendering company A's invoice through company B's template produces
  a document with the wrong business's identity on it — refused, not warned.
- **Consolidated print is ONE PDF of real pages, not concatenated HTML.**
  `printLayout.js` pins the signature with `position: fixed; bottom: 0` and a
  document has exactly one such element, so a merged HTML document would print
  invoice 1's signature on every page of invoices 2..N; template CSS is also
  unscoped and would collide. Each invoice is rendered alone and appended with
  `pdf.addPage()`, so the page breaks are physical.
- **Cap is 200 (`InvoiceBulkService.MaxBatchSize`), and `Truncated` must be
  surfaced.** The constraint is browser memory, not SQL. A truncated run that
  reads as a complete one is the worst outcome this feature has.
- Suites: `python scripts/test_invoice_bulk.py` (39 checks — runs the same
  scenarios through BOTH callers and asserts they hand the browser byte-identical
  template html and print data) and `node scripts/test_pdf_page_cuts.mjs`.

### 5c-4. A PDF page break must not cut a line item (2026-09-09)

`myapp-frontend/src/utils/pdfPageCuts.js` decides where each PDF page ends, and
it is a separate dependency-free module so it can be tested under plain node.

**A template cannot fix this.** html2canvas paints the whole document as ONE
continuous bitmap with no concept of a page, so `page-break-inside: avoid` is
inert on the PDF path — it only works on the browser print path, where
`printDocument.js` injects it. The slicer used to advance by a fixed pixel
height, which on a 40-line invoice cut a row through the middle: its top half at
the foot of page 1, its bottom half at the head of page 2, unreadable on both.
Reported against a real 2-page bulk PDF.

`choosePageCuts` now ends each page at the largest block boundary that fits —
the bottom edges of `tr` / `img` / `.no-break`, the same set the print path
protects. A block taller than a page is still cut, because the alternative is an
endless document, and a `minFillRatio` floor stops a page ending just after it
began. All 32 built-in templates emit a `<tr>` per line item, so the fix reaches
every one of them, every operator-created template, and single-invoice exports.

### 5c-1b. Default print templates — one source, two copies (2026-09-10)

`myapp-frontend/src/utils/defaultTemplates.js` is the ONLY place the built-in
Challan / Bill / Tax Invoice designs are written. `scripts/sync_default_print_
templates.mjs` copies them to `Data/DefaultPrintTemplates/*.html`, embedded in
the API for `Helpers/DefaultPrintTemplates.cs`, which (a) seeds the three rows
onto every NEW company in `CompanyService.CreateAsync` and (b) stands in for a
missing row in the bulk download. `usePrintTemplates` does the same on screen:
a scope with no saved template of one of those types prints through the
built-in (division -> company-wide -> built-in), never a disabled button. The
CUSTOMER PORTAL is excluded from the fallback on purpose (5c: the operator's
document choice is absolute; a missing template turns portal printing OFF).
Suites that need a company WITHOUT a template must delete the seeded row first
(`drop_templates` / `drop_seeded_bill_template`). Run
`node scripts/sync_default_print_templates.mjs` after editing a default and
keep `--check` green; the two copies must never be edited by hand.

**Withholding tax lines (2026-09-11).** `utils/withholdingBlock.js` is the ONE
place the s.153 block is written: two rows after the grand-total row, cloning
that row's own tags, wrapped in `{{#if withholdingTaxAmount}}` so a document
with no withholding prints exactly as before. Every Bill / TaxInvoice /
PurchaseBill / CreditNote / DebitNote starter and default carries it, and
`node scripts/test_print_templates_wht.mjs` proves each one renders the lines
with withholding, stays silent without, has a stamp slot, and that the injector
can still place the block into the bare design (that is what the "Add
withholding tax lines" actions on the Print Templates screen rely on for the
rows already saved on a live installation). `PrintTemplateDto.HasWithholdingBlock`
is computed server-side so the list can badge a row without shipping bodies.
The rate is a DECIMAL percentage: format it with `fmtQty`, never `fmt`.

**The template picker lists each template ONCE** (`PrintTemplateSelect`,
`usePrintTemplates.canChoose`): it renders only when the scope has two or more
templates, the default carries a star, and choosing the starred one stores ""
("follow the default"). The old separate "Default — X" row plus "X ★" made a
lone template read as two choices.

### 5c-2. Print-template artwork is a FILE, never inline base64 (2026-09-07)

A bespoke print template must reference its logos, letterheads and banners by
URL. Do not paste a `data:image/...;base64,...` URI into a template.

Why: on the Alpha Traders templates the inline artwork was **87% of the Bill
template (65KB) and 90% of the Challan (43KB)**. Those bytes are stored in the
row, re-sent on every render, every editor load and every preview, and they
bloat the print HTML (80KB -> 11KB once hosted).

Where the files go:

```
myapp-frontend/public/print-assets/company-<id>/<name>-<WxH>.png
```

Vite copies `public/` into `dist/`, CI copies `dist/` into `wwwroot/`, so the
asset deploys with the app. It is version-controlled, identical in every
environment, and needs no new public-file mount (it is NOT under `data/`, so
`§5d`'s allowlist does not apply). Uploads under `data/` would also survive —
the FTP action runs `dangerous-clean-slate: false` — but they are not in git and
a fresh environment would render without them.

**Reference it RELATIVELY**, with no leading slash:

```html
<img src="print-assets/company-4/bill-header-915x168.png">
```

`mergeTemplate` injects `<base href="{origin}{BASE_URL}">`, so a relative path
resolves wherever the app is mounted — this installation serves the ERP under
`/admin/`. A ROOT-relative path (`/print-assets/...`) ignores the base path and
404s here; that is exactly why `PrintBillDto.FbrLogoUrl`'s
`/images/fbr-logo.png` does not resolve on a based deployment.

**Both export paths wait for images.** `printDocument.writeAndPrint` has since
the Jorbai Sales Quote bug (2026-06-27); `exportToPdf` and `exportToExcel` gained
it on 2026-09-07 (`waitForImages`, awaiting `decode()` with a 5s cap). Without
that, html2canvas rasterises a still-loading image as nothing and the PDF loses
a logo while its text renders fine. If you add another export path, wait there
too or hosted artwork will be intermittently blank.

Prove a swap changed nothing: merge the template before and after and compare
the flow height (`.tail` bottom) — it must be identical to the pixel. On the
Bill it was 1049px both ways.

### 5d. Public file allowlist

`data/` holds user uploads. Program.cs mounts ONLY the folders a browser must
fetch with a plain `<img src>` — `uploads/logos`, `uploads/stamps`,
`uploads/quoteitems`, `images` — each on its own provider. Everything else under
`data/` is private by default.

Do NOT re-introduce a blanket `/data` mount with per-folder denies: that is what
leaked the PO audit archive, the Excel templates and the import PDFs. If a new
feature writes somewhere under `data/` and a browser needs it, add the folder to
that array and to `scripts/verify_public_file_allowlist.py`; if it does not,
serve it through an authenticated endpoint like attachments do.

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
- Audit-log writes go through `AuditLogService.LogAsync` which fingerprints + dedups inside a SERIALIZABLE transaction -- or, when the caller already holds one, JOINS it (2026-10-21): opening a second one threw and the catch swallowed it, so every audit row written inside a transaction (restatements under Reconcile and the late-GD fix) was silently lost. A business action that must keep its own row sets `Fingerprint = Guid.NewGuid().ToString("N")`: the 24h dedup (digits stripped) was built for error floods and folds two same-day actions into one.
- Sensitive fields in request bodies: extend `Helpers/SensitiveDataRedactor.cs` (it already covers password, token, NTN, CNIC, STRN, address, phone, email).

### 8. Uploads

- Logo, avatar, image uploads: use `Helpers/ImageUploadValidator.Validate(file, maxBytes)` — extension allowlist + size cap + magic-bytes sniff.
- Excel/CSV exports: route every operator string through `CsvSafe` (server) or `csvSafe` (client) so `=WEBSERVICE`/`=HYPERLINK` injections are neutralised.

### 9. Privileged operations

- FBR token write: gated by `companies.manage.fbrtoken` (NOT `companies.manage.update`).
- `IsTenantIsolated` flip: gated by `tenantaccess.manage.update`.
- Role string assignment of "Admin": **seed admin only** (`_seedAdminUserId`).
- Server-side `/auth/logout` rotates `SecurityStamp` → previous JWTs reject on next request.
- Shared starter templates (`StarterTemplates`, `/api/starter-templates`, MCP `prepare_starter_template`) are written by the **seed admin only** (`[SeedAdminOnly]` plus a check in `StarterTemplateService`): every company sees them, so a tenant Administrator holding every key is still refused. Reading takes `printtemplates.manage.view` or `printtemplates.starter.apply`.

### 10. FBR integration specifics

- POST to FBR (`/submit`, `/validate`) is **never retried** by the Polly resilience handler — see `Program.cs: Retry.ShouldHandle` skipping `HttpMethod.Post`. Retrying a POST after a timeout can issue a duplicate IRN.
- Reference-data endpoints (`/provinces`, `/hscodes`, …): gated by `fbr.reference.read`. Never bleed one tenant's token to fetch catalogs for another tenant.
- **A submit is CLAIMED before it is sent** (ported from master 2026-09-08).
  `FbrService` runs a conditional `ExecuteUpdateAsync` — `SET FbrStatus='Submitting'
  WHERE FbrIRN IS NULL AND FbrStatus IN (null,'Failed','Validated')` — immediately
  before the POST. Zero rows affected means someone else holds the claim, and
  **no POST is sent**. The old load-time `FbrIRN` read was a TOCTOU that issued
  **two IRNs for invoice 3816** in production; PRAL does NOT honour our
  `X-Idempotency-Key`, so the duplicate was real. The WHERE clause mirrors
  `Helpers/FbrSubmissionStatus.IsSubmittable` and is written as inline constants
  because EF cannot translate a method call to SQL — change one, change the other.
- **A lost outcome is `Uncertain`, never `Failed`.** If the bytes went out and the
  answer did not come back (timeout, or a crash after send), FBR may hold the
  invoice. `Uncertain` is deliberately NOT claimable, so nothing can auto-retry
  into a duplicate. `Failed` stays re-submittable and is only used when we know
  nothing was sent. The recovery valve is
  `POST /api/fbr/{id}/reset-submission` (permission `invoices.fbr.reset`, modes
  `retry` / `recordExisting`, audited) — an administrator verifies at FBR first.
- **`Helpers/FbrStatus`'s two in-flight states must never read as "not submitted".**
  `myapp-frontend/src/utils/fbrStatus.js` (`isFbrInFlight`) is the ONE definition,
  shared by the table and the cards, because a bill showing "Pending FBR
  submission" on its card while the table calls it "Submitting…" invites exactly
  the re-submit the claim exists to prevent. Submitted / Submitting / Uncertain
  are rendered ABOVE the `fbrEnabled` gate on purpose: they are facts about a
  filing that already left the building, and switching FBR off must not hide one.
- **Cancellation at the FBR portal is RECORDED here, not performed here**
  (`Invoice.FbrCancelledAt/Reason/By`, `POST /api/invoices/{id}/fbr-cancelled`).
  FBR allows a filing to be withdrawn on their portal within 72 hours; that
  happens THERE. Deliberately NOT `IsCancelled`: a void hides the bill, while
  this keeps it visible with its number and IRN and merely stops it counting as
  a sale. Recording it releases the delivery challans back to the billable pool
  and returns the stock — **once**: a full credit note that already returned the
  goods must not return them again. Pinned by `scripts/test_fbr_cancellation.py`.
- **Sandbox vs production is per company**, `Company.FbrEnvironment`; anything
  but `"production"` routes to PRAL's `*_sb` endpoints, so null fails safe to
  sandbox. Do not assert this from config — `scripts/test_fbr_sandbox_e2e.py`
  proves it from the FBR communication log, i.e. the URL actually called.
- **FBR's reference APIs want `dd-MMM-yyyy`.** An ISO date is not rejected: it
  comes back as an EMPTY list, which reads like "this company has no rates"
  rather than "you asked wrongly". Bitten once; worth knowing before debugging
  an empty dropdown.
- **`productDescription` is sent BLANK** (maintainer's decision, 2026-10-06).
  The operator does not want product wording filed with FBR. PRAL's spec lists
  the field as required, but the sandbox validates `""` (and an omitted field)
  as Valid on every scenario suite H files, and its error table has no code for
  it. Only the PAYLOAD is blank: the bill, its edit screen and both prints keep
  the line description, and View FBR shows the payload as sent. Do not
  "restore" the description in `FbrService` without the maintainer asking.
- **Never guess a rate for a sale type.** FBR answers `[0046] Provided Rate is
  not correct` for a mismatch, and some transaction types list 21 rates (reduced
  rate runs 0.5% to Rs.700/MT). Resolve it: transaction type -> `saletyperates`
  -> the rate whose value matches. Picking the first put a Cement bill at 2%,
  which then demanded an SRO schedule it had no business needing.

- **An EMPTY sale type is not an error; it is the company default** (2026-09-10).
  `Helpers/FbrSaleTypeDefaults.cs` resolves it (company `FbrDefaultSaleType`,
  else FBR's `Goods at Standard Rate (default)`), and `utils/saleType.js`
  mirrors it for the three bill forms' scenario filter. The HS tariff import
  creates item types with no sale type and nothing asks for one on adoption, so
  a live tenant's every item carried NULL: pre-flight refused every invoice
  and the edit forms' picker dropped the bill's own item. Do not reintroduce a
  "Sale Type is required" check or a `saleType === target` filter.
- **Resolve a line's UoM against the HS CODE's valid list, not the company-wide
  one** (`FbrService.ResolveUomDesc`, HS first). FBR's catalog lists "Pcs",
  "NO" and "Kilogram" as units in their own right, so an exact match against
  the whole list sent "Pcs" for 8481.1000 and FBR answered `[0099]`; only
  "Numbers, pieces, units" is valid there. `Helpers/FbrUomAliases.SameUnit` is
  the ONE spelling rule (families: pcs/nos/units, kg/kgs, mtr/m, …) and both
  the pre-flight and the payload builder use it, so what passes is what is sent.
- **An NTN is SEVEN CHARACTERS, and a letter counts** (2026-09-10). IRIS issues
  `A113680-1`; FBR's invoice API takes `A113680` (letter kept, check digit
  dropped) and answers Valid. `A113680-1` is `[0002]`, `A1136801` is `[0002]`,
  and the digits-only `1136801` is a DIFFERENT number FBR calls Unregistered,
  so every bill for such a buyer was `[0205]` while the sanitiser stripped
  letters. `Helpers/FbrBuyerIdentity.Resolve` is the ONE rule for a buyer's
  number (pre-flight, payload, challan readiness, and the client form's
  "Check with FBR"); a CNIC is an alternative, never a requirement.
- **A buyer's STRN is not an FBR field.** The buyer block is NTN/CNIC, name,
  province, address, registration type. `DeliveryChallanService.IsFbrReady`
  gates a Registered buyer on NTN-or-CNIC and an Unregistered one on nothing;
  it used to demand an STRN and an NTN from every client.
- **The FBR block belongs on the Bill template too, and its data now reaches
  it.** A Bill and a Tax Invoice are the SAME `Invoice` row printed through two
  templates, so a filed bill can carry an IRN — but `PrintBillDto` had no FBR
  fields at all, so the block was dead there while the tax invoice showed it.
  `PrintBillDto` now mirrors `PrintTaxInvoiceDto` field for field (same names,
  same meanings) so one block works in either type, and
  `Data/BillFbrMergeFieldSeeder` offers the fields in the Bill editor. The
  CreditNote/DebitNote DEFAULTS need nothing: `purchaseNoteDocTemplates.classic()`
  returns the `*-classic-serif` STARTER's html, and those starters already carry
  the block. `defaultBillTemplate` is a standalone literal, which is why Bill
  alone needed editing in two places.
- **`{{{fbrQrPngDataUrl}}}` needs TRIPLE braces** — it is a `data:image/png;base64,…`
  URI and Handlebars HTML-escapes a double-brace value, which renders a broken
  image. The merge-field labels say so, because the editor inserts the label's
  expression verbatim.
- **The template editor's preview needs a FILED sample document.** The block is
  wrapped in `{{#if fbrIRN}}`, and `templateSampleData` supplied no IRN for any
  type (Bill/TaxInvoice had no FBR keys; the notes had `fbrIRN: ""`), so
  inserting the block previewed as nothing and looked broken. Keep those sample
  values populated.
### 10b. Filing a scenario other than the standard rate (2026-09-08)

Getting a non-standard scenario accepted turns on four values, and only two of
them can be resolved from FBR.

- **A sale type is FBR's string, verbatim.** `transactiontypes` is the authority
  and it is not tidy: `'Goods at standard rate (default)'` is lower case,
  `' 3rd Schedule Goods '` is padded, and `'Processing/Conversion of Goods'` has
  no space after the slash. Our catalog carried the spaced form, so SN016 could
  never be filed — `[0204] Sale type not match with provided scenario`.
  `FbrService.SaleTypeCanonicalMap` is where a stored variant gets corrected;
  add both spellings when you find one.
- **The RATE comes from `saletyperates`, never from the catalog's headline.**
  Reduced rate lists 21 rates (0.5% to Rs.700/MT); SRO 297(I)/2023 lists exactly
  one, and it is 25%, not the 18% the catalog claimed. Reference data, so this
  part is deterministic — resolve it (§10 already says never guess a rate).
- **An SRO reference is required by the SCENARIO, not by "rate ≠ 18%".** FBR
  REFUSES a schedule on an exempt supply (`[0046]`) and on a zero-rated one
  (`[0078]`), and both are 0%. `TaxMappingEngine` used the rate test and so
  blocked, locally, filings FBR would take. It now reads
  `TaxResolution.RequiresSroReference`.
- **`sroschedule` answers an EMPTY list for every rate of every one of these
  transaction types.** So the schedule string cannot be resolved and has to come
  from the scenario or from the operator. Which is why
  `TaxResolutionInput.SroScheduleNo` / `SroItemSerialNo` exist: the LINE wins
  over the catalog default. Before that the operator's own entry was invisible to
  the very check that demanded it.
- **The pre-flight must be told the scenario.** `PreValidate` takes `scenarioId`;
  the `[SN0xx]` marker in `PaymentTerms` is only a fallback for bills written
  before it was threaded through.
- **A zero-rated line needs a genuinely zero-rated commodity.** `8481.8090`
  (valves) is refused `[0052]`; `1001.1900` (wheat) is accepted. Same for the
  HS/UoM pair — FBR names the units it will take, and the pre-flight surfaces
  that before the call.
- **`SroSchedule` lives on `pdi/v1/`. Everything around it is `pdi/v2/`.**
  Spec §5.7. Called on v2 it returns **200 and an empty array**, not a 404 — so
  it reads as "this rate has no schedules" and the mistake survived for months.
  That single wrong path is why the SRO reference could not be resolved and why
  four scenarios depended on hard-coded guesses. `SaleTypeToRate`, `SROItem` and
  `HS_UOM` are all v2; check the spec before adding another.
- **`SROItem` takes an ISO date; the others take `dd-MMM-yyyy`.** Spec §5.10
  (`date=2025-03-25`) against §5.7 (`date=04-Feb-2024`). `GetSROItemsAsync`
  converts, so callers pass the one format.
- **RESOLVE the SRO reference, never spell it.** `SaleTypeToRate` → rateId,
  `SroSchedule` → `srO_DESC` (that IS the string to file), `SROItem` → the valid
  serials. FBR's own values look nothing like their legal names: `6th Schd Table
  I` for the Sixth Schedule, `297(I)/2023-Table-I` with no "SRO" prefix, and
  parenthesised serials like `1(i)`. A spelling FBR does not know comes back as
  `[0077] Valid SRO/Schedule No. is mandatory` — identical to sending none, which
  is what makes this so easy to misread. Right schedule, wrong serial is
  `[0078]`.
- **Once ANY schedule is in play FBR treats the line as 3rd-Schedule** and
  requires a `FixedNotifiedValueOrRetailPrice` (`[0090]`). It is an operator
  input, so the catalog does not default it — but a scenario with an SRO cannot
  file without one.
- **An exempt line's rate is the WORD "Exempt", not "0%".** `saletyperates`
  returns `ratE_DESC` "Exempt" for transaction type 81, and FBR rejects `0%` with
  `[0046]` "Provided Rate is not correct" — a vocabulary error wearing a rate
  error's clothes. `FbrService.IsExemptSaleType` is where that is decided.
- **A zero-rated line needs a zero-rated COMMODITY.** 8481.8090 is refused
  `[0052]` however correct everything else is; 1001.1900 is accepted.
- **THE SANDBOX DOES NOT ALWAYS REPEAT ITSELF.** SN005, SN006, SN007 and SN024
  were each accepted once and then refused on a byte-identical payload; a plain
  standard-rate submit once came back `[0090] Fixed/Notified Value or Retail
  Price is mandatory` on a line that is not 3rd-Schedule. Request bodies were
  compared and the only variable was time. So do NOT ship a catalog value on the
  strength of one green run — record it in
  `scripts/test_fbr_sandbox_e2e.py:REGISTERED_SHAPES` with
  `filesInSuite=False` and promote it when the sandbox repeats. A suite that
  goes red on PRAL's mood teaches nobody anything.
- **3rd Schedule lines are taxed on MRP x Qty on the BILL too (2026-09-24).**
  `Helpers/SalesTaxBase` is the one rule for every path that works out
  `GSTAmount` -- both creates, the full and the narrow edit, a partial note, the
  challan re-sync and the tax-invoice print rows -- and `utils/billEntry.
  salesTaxBase` is the screens' copy. A line is 3rd Schedule when its sale type
  says so or the bill's scenario is (SN008 / SN027); it is then taxed on its
  `FixedNotifiedValueOrRetailPrice`, else on its value, so a bill without such
  lines is taxed exactly as before. It is the same test `FbrLineTax` applies, so
  the bill and the filing agree. **A retail price an edit does not send is
  KEPT**, scaled to the new quantity (`SalesTaxBase.Rescale`): Edit Bill has no
  MRP box, and reading the absent value as "clear" stripped every 3rd Schedule
  line on its first save. Zero clears it. A partial note's lines carry their
  share of it. Pinned by `test_basic_flows.py` 6e and 6f.
  Both create forms take the MRP; whether a scenario needs one comes from the
  scenario record's `isThirdSchedule` (`TaxScenarios`), never from a list of
  codes in a component. Which scenarios a company is OFFERED stays
  `TaxScenarios.GetApplicable` over its Business Activity x Sector: Importer +
  All Other Sectors has no SN008; FMCG or Wholesale / Retails brings it.
- **The bill's scenario decides every line's sale type at filing time
  (2026-09-24).** Validate / Submit refresh each line's HS code, UoM and sale
  type from the catalog; for the SALE TYPE that refresh yields to the scenario
  the bill carries (the caller's, or its `[SNxxx]` marker) -- never to the
  buyer-based default an unmarked bill gets. Letting the catalog win filed an
  SN008 line for an item catalogued at standard rate as a standard-rate line,
  and FBR refused it `[0204] Sale type not match with provided scenario`;
  SN024 / SN005 / SN006 lines broke the same way for any item carrying its own
  sale type. The bill form already locks every line to the scenario, so this
  makes the filing agree with the screen.
- **A reduced-rate scenario's rate is chosen, not locked** (2026-12-14). SN005
  / SN028 ("Goods at Reduced Rate") publish many rates -- imported solar panels
  are 10% (Finance Act 2025), not the headline 5%. Under such a scenario both
  create forms swap the locked GST box for `Components/bill/ScenarioRateField`,
  fed by `GET /api/invoices/company/{id}/scenario-rates?scenario=&date=`
  (bill create/update keys): the PERCENTAGE rates `SaleTypeToRate` lists for the
  scenario's sale type on the invoice date, read through
  `FbrService.LoadSaleTypeRatesAsync` -- the same lookup the filing's
  `ResolveRateDescAsync` uses, so what is offered is what files. When FBR
  cannot be asked the box is typed instead. Every other scenario stays locked.
  Suite 9 of `scripts/test_imported_tax_rate.py`.
- **A default SRO serial is for the scenario's OWN rate** (2026-12-16). Serial
  19 under SN005 is a 5% entry; solar panels filed with it at 10% were refused
  `[0078]`. `utils/sroReference.js` is the one rule: the default only at
  `defaultRate`, else FBR's serial when its list for the rate leaves no choice,
  else blank for the operator. `TaxMappingEngine` applies the same test, so a
  blank serial at another rate fails pre-flight. FBR's list comes from `GET
  /api/invoices/company/{id}/scenario-sro?scenario=&rate=&date=` (rate ->
  `SroSchedule` -> `SROItem`). Edit invoice shows and corrects the reference
  (`Components/bill/SroReferenceFields`): null keeps, blank clears. An invoice
  made from a challan has no SRO boxes on its create form; set them in Edit.
  `node scripts/test_sro_reference.mjs` (12) and suite 9 of the rate suite.
- Suite: `scripts/test_fbr_sandbox_e2e.py` suite H (`--cnic` for a 13-digit
  seller registration; `--file-codes` to choose what is actually filed).

---

### 10c. The FBR-only screens, and who may see them (2026-09-08)

`FBR Sandbox` and `FBR Monitor` are gated in TWO places and both matter.

- **The sidebar gate is "does this installation file with FBR at all"** —
  `anyCompanyHasFbr(companies)` in `myapp-frontend/src/config/navVisibility.js`,
  ANDed into the nav links and into `settingsKeys` via `applyFbrCompanyGate` so
  the section's "[N]" badge matches the links rendered. Deliberately ANY company,
  not the selected one: a tab that appears and disappears as the operator
  switches company reads as a bug, and support calls follow.
- **The page gate is per company**, and it must resolve `fbrEnabled` from the
  live `companies` list by id (`companyHasFbr`), never from a company object the
  caller is holding. Callers hold objects of several vintages — the context's
  `selectedCompany`, a row a page cached, one a picker returned — and a stale one
  made the screen say "FBR integration is off for Overlay Traders" while listing
  Overlay Traders as a company that files.
- **`FbrSandboxPage` has its OWN company picker**, separate from the global
  selection by design, so its gate follows that picker and `FbrOnlyNotice` takes
  the `companyId` explicitly. Its start-up effect must return after each branch:
  two bare `if`s reading the same stale `companyId` both fired on the first pass,
  so "fall back to companies[0]" overwrote "use the globally selected company"
  and the page opened on the wrong company every time.
- A non-FBR company gets `Components/FbrOnlyNotice.jsx`, which names the company,
  says where to switch it on, and offers a one-click switch to each company that
  does file. Never an empty grid — that reads as a fault.

---

### 11. SQL Server gotchas

- **A single batch that both ALTERs a table and references the new column will fail at parse time** even when execution is guarded by `IF NOT EXISTS`. Split into separate `ExecuteSqlRaw` calls. Wrap column-dependent statements in `EXEC('...')` so they're parsed only at execution time. See `Program.cs:SecurityStamp backfill` for the pattern.
- Idempotent backfills mark completion in an AuditLog row (`ExceptionType = '<NAME>_BACKFILL_V1'`). RBAC bootstrap also gates on `UserRoles.Any()` so a truncated AuditLogs table can't re-grant Administrator.

### 12. EF Core

- Never run two `AppDbContext` operations concurrently — it's not thread-safe.
- Reads: `.AsNoTracking()`.
- Migrations auto-apply at startup when `Database:AutoMigrate` is true (default). Production may flip false.
- DataProtection encrypts `Company.FbrToken` via EF value converter; legacy plaintext payloads pass through reads and re-encrypt on next save.
- **A null `Company.FbrToken` is never written over an existing value.** `Unprotect` fails closed to null when the key ring cannot read an `enc:v1:` payload, so `AppDbContext.PreserveUnreadableFbrTokens` (runs inside every `SaveChanges`) drops the property from a Modified Company's UPDATE whenever its CLR value is null — `DbSet.Update()` marks every column modified and would otherwise erase the ciphertext on the first bill. Null means "unreadable or absent", never "clear"; the API clears with `""`. Suite: `scripts/test_fbr_token_unreadable_survives_save.py --db "<conn>"` (22 checks).

---

## Test discipline — required before any push

> ### 🔴 HARD PRE-PUSH GATE — inventory flow (non-negotiable)
> **Claude runs every push and deploy for this repo — the operator does not.**
> So this gate lives here, not in CI. **Before ANY `git push` that reaches a
> production branch** — `customize-solution-for-other`, `feat/importer-ledger-receipts` or
> `TraderFbrInvoicingSystem` (a direct push, or a merge/PR that lands on
> one) — you MUST:
> 1. have a backend running against a schema-current DB, and
> 2. run `python scripts/test_stock_itemtype_reflow.py` and see **`all checks
>    passed`**.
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
| Basic flows | `python scripts/test_basic_flows.py` | `all PASS` (92 checks) |
| Tenant isolation | `python scripts/test_tenant_isolation.py` | `all PASS` |
| One customer / supplier per name per company: simultaneous saves, case and outer spaces, rename | `python scripts/test_party_name_guard.py --base <url>` | `8/8 party name guard checks passed` |
| FBR purchase import creates one supplier per seller, even with many invoices from a new seller in one file | `python scripts/test_fbr_import_supplier_reuse.py --base <url>` | `10/10 FBR import supplier reuse checks passed` |
| Bill / invoice numbering — Auto vs a hand-typed number, both create paths, per division + renumbering on edit | `python scripts/test_custom_bill_number.py` (add `--db "<conn>"` for the FBR-filed lock suite) | `53/53 checks passed` (5 skipped without `--db`) |
| Admin scope isolation (seed / Administrator trees, Tenant Access, IDOR) | `python scripts/test_admin_scope_isolation.py` | `all checks passed` (currently `115/115`) |
| FBR cancellation + reversal releases challans | `python scripts/test_fbr_cancellation.py --db "<conn>"` | `26/26 checks passed` |
| FBR sandbox E2E (Importer + Exporter, scenario matrix) | `python scripts/test_fbr_sandbox_e2e.py --fbr-token <sandbox>` | see the suite banner; skips every live suite without a token |
| FBR permissions (validate / submit / reset are separate) | `python scripts/test_fbr_rbac.py --fbr-token <sandbox>` | `18/18 checks passed` |
| Billing at the rate the goods came in at (evidence, refuse vs advise, override, picker, isolation) | `python scripts/test_imported_tax_rate.py` (add `--db "<conn>"` for the GD-line cases) | `92/92 checks passed` (with `--db`) |
| Bill screens' shared checklist + totals rows (offline) | `node scripts/test_bill_entry.mjs` | `24/24 checks passed` |
| One Invoices screen: descriptions, new items on save, stock guard, MCP prepare_bill, retired Bill print type | `python scripts/test_importer_invoice_screen.py --base <url>` | `112/112 importer invoice screen checks passed` (incl. the customer PO on filed and unfiled invoices) |
| Invoice screen decisions (offline): description fill, stock before save, card/table actions, FBR chip | `node scripts/test_invoice_screen.mjs` | `69/69 checks passed` |
| GD costing import: line rules on both paths, leave-out, choose item, file identity | `python scripts/test_gd_import_costing.py`; `node scripts/test_gd_costing_entry.mjs`; `cd scripts/gd_costing_harness && dotnet run -c Release` | `476 passed, 0 failed`; `54/54 checks passed`; `145 checks, 0 failed` |
| Revise a recorded GD from one sheet: round trip, changed / new / removed together, a quantity cut below what was sold goes below zero with a warning (refused where sales beyond stock are refused), Backfill refused, other company refused | `python scripts/test_gd_revision.py --base <url>` | `48 passed, 0 failed` |
| Invoice Sales Detail: periods, filters, Excel = screen, Excel format pinned, access | `python scripts/test_invoice_sales_detail.py` (add `--db "<conn>"` for the FBR-submitted cases); `node scripts/test_invoice_sales_detail.mjs` | `64/64 checks passed` (with `--db`; 61 + 3 skipped without); `45/45 checks passed` |
| FIFO by GD (claimed first, never blocks, WA unchanged) | `cd scripts/stock_fifo_harness && dotnet run -c Release`; `python scripts/test_stock_fifo.py`; `node scripts/test_fifo_pricing.mjs` | `276 checks, 0 failed`; `95/95 checks passed`; `26/26 checks passed` |
| Import Tax Desk (register, input-tax worksheet, tie-out) | `python scripts/test_import_tax_desk.py` | `27/27 checks passed` |
| Dashboards (shared sale filter, receivables, landed margin, tax position, drills tie, permissions) | `python scripts/test_dashboard_kpis.py` (add `--db "<conn>"` for the DB-backed cases); `node scripts/test_dashboard_ui.mjs` | `197/197 checks passed` (with `--db`); `20 passed, 0 failed` |
| Invoices take their amount out of stock (5b-24): GD first, any quantity, late GD, edit, delete, back-dated, MCP, selling before the GD lands (no refusal; the next GD pays the oldest pre-sale first; weighted average still refuses) | `python scripts/test_stock_sale_by_value.py --base <url>` | `all sale-by-value checks passed` |
| An old invoice takes its amount out (MCP `prepare_invoice_stock_by_amount`): plan saves nothing, commit leaves invoice and filing alone, a later GD settles a shortfall, refusals, permission | `python scripts/test_invoice_stock_by_amount.py --base <url> --db <local db>` | `15/15 invoice stock-by-amount checks passed` |
| One importer month typed the way the importers type it (next month, any order): invoice before GD, late GD, reversal pair, customs revision, month-end match incl. an item owed, a second match, next month | `python scripts/test_importer_month_flow.py --base <url>` | `33/33 month flow checks passed` |
| GD charges, customs units, letters of credit | `python scripts/test_import_charges_units_lcs.py` | `24/24 checks passed` |
| Inventory Overlay (two books, one total; normal mode unchanged) | `python scripts/test_inventory_overlay.py` (add `--db <branch db>` for the submitted-lock case) | `71/71 checks passed` (1 skipped without `--db`) |
| Hosted MCP: door, premium grant, company / division isolation, catalog, activity | `python scripts/test_mcp_isolation.py --base <url> --db <local db>` | `45/45 isolation checks passed` |
| MCP render bundle: chunks + sha256, data equals the screen, template choice, signed / unsigned, own stamp inlined, cross-company and Bill refused, rides on the print-data grant | `python scripts/test_mcp_render_bundle.py --base <url>` | `17/17 render bundle checks passed` |
| Hosted MCP writes: prepare saves nothing, commit once, gates re-checked at commit, every write tool, cross-company links refused | `python scripts/test_mcp_writes.py --base <url> --db <local db>` | `108/108 MCP write checks passed` (95 when the company has a bank or cash account; includes `prepare_invoice_po`) |
| Hosted MCP reads equal the screens, every tool swept against another company, tokens, self service, OAuth | `python scripts/test_mcp_reads.py`; `test_mcp_tenant_sweep.py`; `test_mcp_agent_tokens.py`; `test_mcp_self_service.py`; `test_mcp_oauth.py` (see `docs/MCP_AGENT_ACCESS.md`) | `24/24`; `14/14`; `55/55`; `33/33`; `69/69` |
| PO parser corpus (offline) | `cd scripts/po_parser_harness && dotnet run -c Release` | `ALL REGRESSION CORPORA PASSED` |
| PO parser vs prod PDFs (read-only) | `python scripts/po_parser_prod_regression.py` (see guide) | `REGRESSIONS 0` |
| SRB / non-FBR bills: seed-admin switch, never sent to FBR, stock still moves, imported-rate guard skipped, out of tax sheet / Tax Desk / Payable to FBR | `python scripts/test_importer_non_fbr_bills.py --base <url>` | `30/30 non-FBR bill checks passed` |
| Shared starter templates: seed-admin-only writes over HTTP and MCP, every rule refuses and saves nothing, hide/show/delete, apply like a code starter, audit with no company | `python scripts/test_shared_starters.py --base <url>` | `62/62 shared starter checks passed` |
| No production identifiers in tracked files | `python scripts/verify_no_production_identifiers.py` | `no production identifiers in tracked files` |

**PO parser / import changes — MANDATORY.** Any change to
`Services/Implementations/RuleBasedPOParser.cs` or the import flow
(`Controllers/POImportController.cs`, `myapp-frontend/src/Components/POImportForm.jsx`)
must keep BOTH the offline corpus harness AND the production read-only check
green, and add corpus cases for the new behaviour. Full runbook (parser
internals, feedback system, cross-branch cherry-pick, prod-check setup) is in
`PO_IMPORT_PARSER_GUIDE.md`.

**Accounting reports — MANDATORY.** Any change to
`Services/Implementations/AccountingReportService*.cs`,
`Controllers/AccountingReportsController.cs`, `Helpers/ReportPeriod.cs` or
`Helpers/ReportExcelBuilder.cs` must keep `scripts/test_accounting_reports.py`
green and add a case for the new behaviour. That suite is deliberately built out
of CROSS-CHECKS against the existing engine (expense total vs trial balance,
cash-book closing vs the CoA balance, register totals vs the dashboard summary),
because a reporting bug shows up as a plausible wrong number, not a crash. A
report must never grow its own accounting calculation — read `JournalLines` and
reuse `GeneralLedgerService`'s primitives. Report scope for a division-restricted
user comes from `ReportFilterDto.AllowedDivisionIds`, which is `[BindNever]` and
set only by the controller; never widen it, and never let a report skip
`ScopeToDivisions`.

If you add a new endpoint that takes `companyId`, add a tenant-isolation
case to `scripts/test_tenant_isolation.py`. If you add or change an endpoint that
reads or writes users, roles-on-users or tenant-access grants, add the
seed / Admin A / Admin B case to `scripts/test_admin_scope_isolation.py`
(the model is documented on `IManagementScopeService`). If you touch invoice/bill
math, add the case to `scripts/test_basic_flows.py`. If you touch stock
movement reflow (purchase/invoice/challan edits, StockService), add the
case to `scripts/test_stock_itemtype_reflow.py` (V1 semantics — keep it
byte-identical, it pins the legacy HS-gated polarity). If you touch the
**Inventory V2** engine (InventoryReadService buckets, SalesOrder reservation
guard, invoice lineage/oversell guard, the V2 flow-version toggle, StockLock),
add the case to `scripts/test_stock_v2_lifecycle.py` — the V2 benchmark that
pins the reserve→deliver→bill lifecycle, over-commit hard-block (409), and the
race-free concurrent guard. See `INVENTORY_FLOW_AUDIT_2026_07_05.md` for the
full design + decisions.

If you touch **customer receipts, advances or the customer ledger**, add the
case to the matching script: allocation/advance maths and the GL postings
behind them go in `scripts/test_customer_receipts_ledger.py`; ledger entries,
opening/closing and the statement's own arithmetic go in
`scripts/test_customer_ledger.py`; the "one business kept under two client
records reads as one customer" behaviour goes in
`scripts/test_customer_ledger_groups.py`; and the company-wide report, its
Excel export and its picker feed go in `scripts/test_client_ledger_report.py`
(suite 6 is where every route on that controller gets its cross-company 403).

**Inventory V2 (2026-07):** tracking has a per-company version —
`Company.InventoryFlowVersion` (1 = legacy: only HS-coded items tracked;
2 = standard: ALL item types are inventory, HS code is FBR metadata only).
Default 1, so existing tenants are untouched. Flip via
`POST /api/stock/company/{id}/flow-version` (permission `stock.policy.manage`,
reversible + audited; it does not touch `StockGuardHardBlock`). The
logical buckets (Committed / To-Deliver / Delivered / Incoming) are a DERIVED
read model — never persisted, computed from live documents by
`InventoryReadService`, so nothing can drift. Per-item opt-outs live in
`CompanyItemTypeSettings` (never on the global `ItemType`).

The basic-flow script covers (see `scripts/test_basic_flows.py` for detail):
- Challan creation
- Bill creation **from** a challan
- Bill creation **without** a challan (standalone)
- Invoice update (description / qty / unit-price → totals reflow)
- Item Rate History (quantity-suggestion source on bill form)
- Tax calculation correctness (standard 18% GST, exempt 0%, 3rd Schedule retail price)
- Item-description casing collision (a typed item name that already exists in
  the global catalog under another case, or with a trailing space, must still bill)

The stock-reflow script (`scripts/test_stock_itemtype_reflow.py`) proves
inventory stays settled when item types change — it spins up an ephemeral
tracking-enabled company and asserts on-hand after each edit:
- Purchase bill: create IN, change item type (reverse old + add new), change qty, switch to an un-classified (no-HS) item (no IN), delete (reverse).
- Classify-after-create **phantom guard**: a bill created against a no-HS item records no IN; classifying the item then editing must NOT fabricate a negative reversal.
- Invoice OUT via **narrow** item-type edit (`PATCH /itemtypes`), **full** edit (`PUT /{id}`), and the **challan-driven** add/remove/qty path — each reverses the old item's OUT and re-records on the new, restores on clear/remove, and reverses on delete.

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

## Transient feature/research docs — delete once done (every session)

Planning / research / spec / audit `.md` files created to build a feature are
**transient**. Once that feature is **implemented AND verified**, delete its
`.md` in the same session (the durable record is the README `## Changelog` +
git history + `TECHNICAL_SPEC.md`). Applies to future `FEATURE_*`, `*_DESIGN`,
`*_AUDIT`, gap-analysis, and research notes you author.

- **Keep** while the feature is **not done / not verified** (e.g.
  `FEATURE_TAX_OPTIMIZATION_GATE.md` — approved, not started).
- **Never delete** the permanent docs: `README.md`, `CLAUDE.md`,
  `TECHNICAL_SPEC.md`, `USER_GUIDE.md`, `AGENTS.md`, the `*_GUIDE.md` runbooks,
  and any doc still cited from **source code, scripts, or `CLAUDE.md`** — strip
  the citation first (or fold the doc's essence into `TECHNICAL_SPEC.md`) before
  removing it, so nothing points at a missing file.
- **Never delete another session's in-progress docs** (e.g. a `FEATURE_*` marked
  DESIGN ONLY that a parallel session owns).

## README changelog — MANDATORY (every session)

`README.md` is the running, incremental record of this product's evolution.
**Every session that ships a feature or bug fix MUST append a dated entry to the
`## Changelog` section of `README.md` (newest first) before committing** —
one concise entry per session summarising what changed (features, fixes,
migrations). This is a hard rule, on par with the test-discipline checks.

- Group same-day work under a single dated heading (`### YYYY-MM-DD`); add
  bullets, don't rewrite history.
- When a **new module/page/entity** ships, also keep the README **Features**,
  **Roadmap**, and (if structural) **Project Structure** sections in sync.
- Keep entries user-facing and honest — no internal-only notes (DB names,
  session ids, throwaway company ids). Those belong in the audit/feature docs.
- The changelog edit is part of the same commit as the feature/fix (or its own
  commit in the same session), never deferred to "later".

---

## Production deploy notes

- Live hosts: **MonsterASP**, one site per production line (`docs/ENVIRONMENTS.md`)
- `appsettings.Production.json` provides `Jwt:Key` + `ConnectionStrings` — never committed (gitignored)
- DataProtection keys persist to `data/keys/` — if MonsterASP wipes that on redeploy, previously-encrypted `Company.FbrToken` values become unreadable (Unprotect returns null → operator re-enters token). The ciphertext itself is preserved — `AppDbContext.PreserveUnreadableFbrTokens` keeps a Company save from writing that null back (2026-09-10) — so restoring the original key ring restores the token. Verify persistence after first deploy.
- `ForwardedHeaders:KnownProxies` should be populated with MonsterASP's proxy IPs once known (audit C-12) so the rate-limit partition key uses the real client IP.
- Every line has real tenants. Do not modify any tenant's existing data without explicit say-so.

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

## Performance: what is cached, compressed, split and kept warm (2026-11-20)

Full audit, baseline, what is left and the risks weighed:
`docs/PERFORMANCE_AUDIT_2026_11_20.md`. On production the time is round trips,
payload and the start-up chain, not server work (5–150 ms per endpoint locally).

- **API reads are compressed, and only reads.** `Middleware/ApiCompressionMiddleware`
  runs for `GET` under `/api`, never `/api/auth` or `/api/mcp` (BREACH). It holds
  JSON and sends it in ONE write; non-JSON passes straight through. Do not swap it
  for the framework's `UseResponseCompression`: measured on the Trader line, that
  made every small call ~170 ms slower.
- **Only fingerprinted files are long-lived.** `IsFingerprintedAsset` covers BOTH
  `/assets` and `/admin/assets`; the old rule checked `/assets` only and this site
  serves under `/admin`, so the bundle had no cache header at all. The shell and
  `runtime-env.js` are `no-cache`.
- **Every signed-in screen is a `lazyScreen`** (`App.jsx`). The first load used to
  be one 4.9 MB bundle. A new screen is added the same way, never as an eager
  import, and `DashboardLayout`'s `<Suspense>` around the outlet must stay.
  `preloadScreenFor` walks a route's element, so a screen wrapped in
  `RequirePermission` is still found.
- **No business data is cached.** A figure that lags a posted bill is wrong, and a
  cached session or company check delays a revocation.
- **`KeepWarmService` pings the site's own address** (first page after idle
  measured 37.5 s). It only accepts the hosting platform's domain or `KeepWarm:Host`.
- Checks: `cd scripts/perf_harness && dotnet run -c Release` (35, offline) and
  `node scripts/test_boot_prefetch.mjs` (6, offline).

---

## Anti-patterns I keep finding (don't repeat them)

- ❌ Naming a production database / SQL host / FTP host in any tracked file (prose, code comment, migration comment, docstring). The repo is PUBLIC and the database name is also the SQL username — use a placeholder; `scripts/verify_no_production_identifiers.py` fails on it.
- ❌ Trusting `dto.CompanyId` from request body without `_access.AssertAccessAsync`
- ❌ Grouping dashboard aggregates by `ClientId+Name` (causes duplicate rows on Common Clients)
- ❌ Returning `ex.Message` to the client (leaks internals — log + return a generic message)
- ❌ A single SQL batch that adds a column AND references it (fails at parse time)
- ❌ Action buttons rendered without permission check (operator sees a button that 403s)
- ❌ `whiteSpace: "nowrap"` + `textOverflow: "ellipsis"` on user-supplied names (collapses similar-prefix names visually)
- ❌ Shipping a UI change without confirming it renders (green build ≠ visual proof — DOM-measure `svg`/element or reload the page; e.g. the "invisible icons" report)
- ❌ Retrying POSTs to FBR (can issue duplicate IRN)
- ❌ Logging passwords / JWTs / FBR tokens (use `SensitiveDataRedactor`)
- ❌ Cross-tenant entity links (`Invoice.ClientId` pointing at a `Client` whose `CompanyId` doesn't match)
- ❌ Treating a null `Company.FbrToken` as "clear the token" — null is what an unreadable ciphertext decrypts to, and writing it back destroys the token (2026-09-10). Clear with `""`; `AppDbContext.PreserveUnreadableFbrTokens` drops null from every Company UPDATE.
- ❌ De-duplicating against a UNIQUE index with a case-sensitive C# check.
- ❌ Letting unrelated files ride along in a commit — read `git diff --stat` and account for every one
- ❌ Re-baselining a test in the same commit as the behaviour it guards (the regression becomes the expectation)
- ❌ Replacing distinct hand-made designs / templates with generated variants of a single layout
  SQL Server's default collation is **CI + ANSI PadSpace**, so `"X"`, `"x"` and
  `"X "` are ONE key. A SQL probe that matches, followed by an ordinal
  `existing.Contains(name)` that doesn't, inserts a row the index then rejects.
  Route item names and unit names through `ItemDescriptionRegistry` /
  `UnitRegistry`. Worse inside a create that carries a
  `when (NumberAllocationRetry.IsUniqueViolation(ex))` handler: that predicate
  matches 2601/2627 from *any* index, so the duplicate is misdiagnosed as a
  document-number collision and the operator is told numbering failed.

---

## Quick reference: where to look

| Need | File |
|---|---|
| Add a permission key | `Helpers/PermissionCatalog.cs` + `permissionSections.js` -- follow §2b, then `scripts/verify_permission_sections.py` |
| Add a tenant guard | use `ICompanyAccessGuard` (registered in `Program.cs`) |
| Clamp page size | `Helpers/PaginationHelper.cs` |
| Redact a new sensitive field | `Helpers/SensitiveDataRedactor.cs` |
| Add CSV-safe export | `Helpers/ExcelTemplateEngine.cs:CsvSafe` |
| Validate an image upload | `Helpers/ImageUploadValidator.cs` |
| Retry on number collision | `Helpers/NumberAllocationRetry.cs` |
| Register a typed item name / unit | `Helpers/ItemDescriptionRegistry.cs`, `Helpers/UnitRegistry.cs` |
| Encrypt at rest | `Helpers/FbrTokenProtector.cs` + EF value converter in `AppDbContext` |
| Audit doc + phased fix plan | `AUDIT_2026_05_13_SECURITY.md` |
| Verify all the above | `scripts/verify_audit_2026_05_13_security.py` |
