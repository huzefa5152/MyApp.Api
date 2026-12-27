# MyApp ERP - Delivery Challan & Invoicing System

![.NET](https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet&logoColor=white)
![React](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![FBR](https://img.shields.io/badge/FBR-DI%20V1.12-green)
![AI](https://img.shields.io/badge/AI-Gemini%202.0%20Flash-4285F4?logo=google&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-green.svg)

A full-stack ERP system for Pakistani businesses to manage the complete **Purchase Order -> Delivery Challan -> Invoice -> FBR Submission** workflow. Built with ASP.NET Core 9 and React 19, featuring AI-powered PO parsing, FBR Digital Invoicing integration, customizable print templates, and multi-company support.

> Actively evolved across many focused sessions — see the **[Changelog](#changelog)** for the incremental, session-by-session history.

---

## Features

### Core Business

- **Multi-Company Support** - Manage multiple business entities with independent challan/invoice numbering
- **Client Management** - Clients with FBR-required fields (NTN, STRN, CNIC, Province, Registration Type)
- **Delivery Challans** - Create, track, and manage deliveries with automatic status workflow
- **Invoicing** - Bundle multiple challans into invoices with GST calculations and amount-in-words
- **Item Types & Lookups** - Autocomplete item descriptions and units, auto-create on first use

### FBR Digital Invoicing

- **Full V1.12 API Integration** - Submit invoices to FBR and receive Invoice Reference Numbers (IRN)
- **Sandbox + Production** - Test with 28 FBR scenarios before going live
- **Reference Data** - HS codes, provinces, UOM, sale types, SRO schedules from FBR API
- **FBR Readiness Validation** - Auto-detects missing fields and shows warnings per challan
- **Registration Status Check** - Verify buyer NTN/STRN against FBR database

### AI-Powered PO Import

- **PDF Upload** - Extract PO data from any PDF format using AI
- **Text Paste** - Parse pasted PO text with regex (LLM fallback)
- **Google Gemini 2.0 Flash** - Free AI parser (1500 req/day) for unstructured documents
- **Auto-fill** - Extracted items populate challan form automatically
- **Smart Lookup** - Auto-creates missing item descriptions and units

### Print & Export

- **3 Template Types** - Delivery Challan, Bill (Business Invoice), Tax Invoice
- **Visual Editor** - GrapesJS drag-and-drop template builder
- **Code Editor** - Direct HTML/CSS editing with 200+ merge fields
- **Excel Export** - Upload Excel templates, export filled documents
- **PDF Generation** - Client-side PDF via jsPDF + html2canvas
- **Document Lines** - Filter line items by period across sales and purchase documents, then copy the selected columns into Excel or download an editable workbook

### Administration

- **JWT Authentication** - 8-hour token expiry, BCrypt password hashing
- **Granular RBAC** - permission catalog (`module.page.action`) with custom roles; action buttons render only when permitted
- **Multi-Tenant Isolation** - per-company access control (`UserCompany` + division-level scoping)
- **User Management** - Create, edit, delete users and assign roles/companies
- **Audit Logging** - All errors/warnings + FBR communication logged with request details
- **Profile Settings** - Avatar upload, password change

---

## Tech Stack

| Layer | Technology |
|-------|-----------|
| **Backend** | ASP.NET Core 9, C# 13 |
| **ORM** | Entity Framework Core 9 |
| **Database** | SQL Server 2019+ |
| **Frontend** | React 19, React Router 7 |
| **UI** | Bootstrap 5 |
| **Build** | Vite 7 |
| **PDF Parsing** | UglyToad.PdfPig |
| **AI** | Google Gemini 2.0 Flash |
| **FBR API** | V1.12 (REST/JSON) |
| **Excel** | ClosedXML |
| **PDF Export** | jsPDF + html2canvas |
| **Template Editor** | GrapesJS + Handlebars |
| **CI/CD** | GitHub Actions + FTP Deploy |

---

## Architecture

```
                    React SPA (Vite + React 19)
                              |
                              v
               ASP.NET Core 9 Web API (15 controllers)
                              |
          +-------------------+-------------------+
          |                   |                   |
     Services            Repositories         External APIs
  (business logic)      (data access)              |
          |                   |              +-----+-----+
          v                   v              |           |
     Entity Framework Core 9            FBR Gateway  Gemini AI
          |
          v
      SQL Server (12 tables, 45+ migrations)
```

### Domain Model

```
Company ----< Client
   |              |
   +----< DeliveryChallan >---- Client
   |           |         \
   |           |          +--- Invoice
   |           |                  |
   |      DeliveryItem       InvoiceItem
   |           |                  |
   +----< PrintTemplate     (linked via DeliveryItemId)
   |
   +---- FBR Config (token, province, sector...)
```

---

## Delivery Challan Workflow

```
Create Challan
     |
     +--[FBR Ready + Has PO]--> Pending ----> Invoiced
     |                              |              |
     +--[FBR Ready + No PO]---> No PO             | (delete invoice)
     |                            |                v
     +--[FBR Not Ready]----> Setup Required    Pending
     |
     +-- Any editable status ----> Cancelled
```

| Status | Meaning | Can Edit | Can Invoice |
|--------|---------|----------|-------------|
| **Pending** | Ready to invoice | Yes | Yes |
| **No PO** | Missing PO details | Yes | No |
| **Setup Required** | Missing FBR fields | Yes | No |
| **Invoiced** | Linked to invoice | No | N/A |
| **Cancelled** | User cancelled | No | No |

---

## Getting Started

### Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [Node.js 20+](https://nodejs.org/)
- [SQL Server](https://www.microsoft.com/en-us/sql-server/) (local or remote)

### Setup

```bash
# Clone
git clone https://github.com/huzefa5152/MyApp.Api.git
cd MyApp.Api

# Update connection string in appsettings.json
# "DefaultConnection": "Server=YOUR_SERVER;Database=DeliveryChallanDb;..."

# Apply migrations
dotnet ef database update

# Build frontend
cd myapp-frontend && npm install && npm run build && cd ..

# Copy frontend to wwwroot
cp -r myapp-frontend/dist/* wwwroot/

# Run (serves both API and frontend)
dotnet run --urls "http://localhost:5134"
```

Open `http://localhost:5134` - login with `admin` / `admin123`.

### Configuration

Edit `appsettings.json`:

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Server=...;Database=DeliveryChallanDb;..."
  },
  "Jwt": {
    "Key": "<256-bit secret key>",
    "ExpirationHours": 8
  },
  "Gemini": {
    "ApiKey": "<Google AI API key (free tier)>",
    "Model": "gemini-2.0-flash"
  }
}
```

| Config | Required | Description |
|--------|----------|-------------|
| `ConnectionStrings.DefaultConnection` | Yes | SQL Server connection string |
| `Jwt.Key` | Yes | Secret key for JWT signing (min 32 chars) |
| `Gemini.ApiKey` | No | Enables AI PO parsing ([Get free key](https://aistudio.google.com/apikey)) |
| FBR Token | No | Set per company in UI after FBR IRIS registration |

---

## API Overview

15 controllers with 70+ endpoints. Full specification in [TECHNICAL_SPEC.md](TECHNICAL_SPEC.md).

| Area | Base Route | Key Operations |
|------|-----------|----------------|
| Auth | `/api/auth` | Login, profile, password, avatar |
| Companies | `/api/companies` | CRUD, logo upload |
| Clients | `/api/clients` | CRUD, FBR fields |
| Challans | `/api/deliverychallans` | CRUD, paged list, print, cancel |
| Invoices | `/api/invoices` | Create from challans, print bill/tax |
| PO Import | `/api/poimport` | Parse PDF/text, auto-create lookups |
| FBR | `/api/fbr` | Submit, validate, reference data |
| Templates | `/api/printtemplates` | CRUD, Excel upload/export |
| Users | `/api/users` | Admin CRUD |
| Audit Logs | `/api/auditlogs` | Paged logs, summary |
| Lookups | `/api/lookup` | Item descriptions, units |
| Item Types | `/api/itemtypes` | CRUD |
| Merge Fields | `/api/mergefields` | Template field definitions |

---

## Project Structure

```
MyApp.Api/
+-- Controllers/              # 15 API controllers
+-- Services/
|   +-- Interfaces/           # Service contracts
|   +-- Implementations/      # Business logic
|       +-- DeliveryChallanService.cs   (workflow + FBR validation)
|       +-- InvoiceService.cs           (creation + calculations)
|       +-- FbrService.cs               (FBR API V1.12 client)
|       +-- POParserService.cs          (PDF/text parsing)
|       +-- LlmPOParserService.cs       (Gemini AI integration)
+-- Repositories/             # Data access layer
+-- Models/                   # 12 entity models
+-- DTOs/                     # 25+ data transfer objects
+-- Data/AppDbContext.cs      # EF Core config + seeding
+-- Migrations/               # 45+ database migrations
+-- Middleware/                # Global exception handler
+-- Helpers/                  # NumberToWords, ExcelEngine
+-- myapp-frontend/
|   +-- src/
|       +-- pages/            # 11 page components
|       +-- Components/       # Forms, lists, editors
|       +-- api/              # Axios API clients
|       +-- utils/            # Template engine, helpers
+-- wwwroot/                  # Built frontend (production)
+-- .github/workflows/        # CI/CD pipeline
+-- TECHNICAL_SPEC.md         # Detailed technical docs
+-- USER_GUIDE.md             # End-user documentation
```

---

## Deployment

Automated via GitHub Actions. Each long-lived production branch has its own
workflow and its own MonsterASP site, so a push to one of these branches **is**
the deploy of that installation (branch policy: `docs/ENVIRONMENTS.md`):

| Branch | Workflow | Site shape |
|---|---|---|
| `master` | `deploy.yml` | ERP at `/` |
| `customize-solution-for-other` | `deploy-other.yml` | landing page at `/`, ERP under `/admin/` |
| `feat/importer-ledger-receipts` | `deploy-importer.yml` | landing page at `/`, ERP under `/admin/` |
| `TraderFbrInvoicingSystem` | `deploy-trader.yml` | landing page at `/`, ERP under `/admin/` |

- **Frontend-only changes** -> Builds React, FTP-deploys static files (no app restart, ~2 min)
- **Backend changes** -> Full build, publish, stop app, FTP deploy, restart (~5 min)
- **Incremental FTP** -> Only changed files are uploaded (checksum-based sync)

Publish output optimized from 79 MB to 37 MB via:
- Excluded design-time DLLs (`PrivateAssets=all`)
- English-only satellite assemblies
- No PDB files in Release builds

---

## Documentation

| Document | Audience | Description |
|----------|----------|-------------|
| [TECHNICAL_SPEC.md](TECHNICAL_SPEC.md) | Developers | Full API spec, database schema, workflows |
| [USER_GUIDE.md](USER_GUIDE.md) | End Users | Step-by-step usage guide with screenshots |

---

## Email Workspace

Optional company Gmail inbox: authorize an account once and link it only to assigned companies. Administrators assign the Email Workspace role alongside an edition; existing users and navigation are unchanged until assigned. Users keep or ignore enquiries, review extracted items, choose an accessible division, add prices and explicitly create a quotation. See [Gmail setup](docs/GMAIL_EMAIL_WORKSPACE.md).

## Changelog

- **2026-12-28:** Printing no longer adds a last page that holds only the signature. At some lengths only the blank space under a document ran past the page, and the browser opened one more page for it. It showed on challans, orders, purchase bills, notes and vouchers at a few item counts.
- **2026-12-27:** Documents printed through MCP are now laid out as the Print button lays them out: the signature sits at the foot of every page and the totals keep clear of it. Scripts inside a template do not run, and a print that Edge leaves hanging is retried.
- **2026-12-27:** In the ready-made Boxed Traditional Challan and Goods Receipt, the signature box prints in one piece at the foot of every page. Only its last cell used to be placed there, with the rest left under the items.
- **2026-12-27:** On printed documents the signature no longer runs into the totals, amount in words or notes when they fall near the foot of a page. Every design keeps room for the signature on every page, saved templates included, and totals move to the next page whole.
- **2026-12-27:** Printed vouchers, invoices and notes with a shaded total row no longer show an empty coloured block under it; saved templates get this without any change. In the ready-made Green & Gold quotation, the signature no longer runs into the totals when they fall near the foot of a page.
- **2026-12-27:** Eleven ready-made print designs no longer print their colour band in the middle of the page: Corporate Navy, Bold Banner, Green & Gold and Teal / Slate for Bills and Purchase Bills, Green & Gold for Quotations, and Elegant Premium for Challans and Goods Receipts. The band now sits at the foot of every page, under the signature. Templates already saved by a company are not changed.
- **2026-12-27:** In a downloaded PDF, the bottom border of a box holding a picture, such as the FBR box with its QR code, is no longer clipped when it sits just above the signature on a nearly full page.
- **2026-12-27:** Downloaded PDFs of printed documents no longer let the signature cover the last rows of a page: every page now keeps room for it, and a page that is too full continues on the next one. A row with a photo and the totals box are no longer cut across two pages, and sidebar text that runs up the page reads correctly instead of as overlapping letters.
- **2026-12-27:** Bills now have a **Further Tax (%)** box on the new and edit forms. What is entered, 0 included, is charged on the bill and sent to FBR exactly as entered; before, FBR was always sent 4% for an unregistered buyer on standard-rate goods while the bill showed nothing. The box starts at 4% for an unregistered buyer of a company that files with FBR, and empty otherwise. Further tax is part of the grand total, is owed to its own ledger account (Further Tax Payable), appears in the tax summary, customer portal, credit and debit notes and bill copies, and prints on every bill and sales tax invoice, including templates saved earlier. AI agents (MCP) can state it on a bill. Bills already filed keep their totals. Bills made before this change and not yet filed carry no further tax: edit them to add it. The FBR Sales Report's Tax column stays sales tax only. (Migration: `AddInvoiceFurtherTax`.)
- **2026-12-27:** The FBR preview now shows exactly what Submit sends: it applies the same item catalog refresh (HS code, unit, sale type), saves nothing, and names the submit address. A bill already filed says so, and one filed while 4% was added by itself shows the amount FBR was really sent.
- **2026-12-18:** Updated the ChatGPT steps in the MCP setup guide and in My Profile. ChatGPT now adds a custom MCP server from its Plugins page, without Developer mode, and needs a Business, Enterprise or Edu plan; the guide says so and lists the current steps.
- **2026-11-21:** The Supplier and Buyer boxes on the default Sales Tax Invoice now print at equal width. Companies whose saved invoice template is an older copy of the default get the fix once on start-up; a template whose box style has been edited is left as it is. A one-line invoice or bill no longer pushes the supplier's details out of their box: the room reserved for the signature now always goes in the item table.
- **2026-11-20:** Purchase Bills list and the challan cards' Purchased / Partial label are faster. The purchase bill list loads its page by id and the lines' source documents in a second, light query (production estimate for its memory: at most 1.8 MB, was up to 182 MB). The challan cards' purchase label now reads only the order, challan and bill lines that the page's purchased challans' trails hold, instead of the company's whole history, and the purchased-challan check reads only the page's challans. Sales Orders, Purchase Bills and Goods Receipts no longer load their first page twice on open, and the challan search no longer lowercases every row before matching (the database already ignores case). Lists, labels and screens are unchanged.
- **2026-11-20:** Faster lists and a reliable search. The Sales Orders, Bills / Invoices and Delivery Challans lists now page by sorting only the document ids and then loading that page, and five indexes serve the lists' order. On the shared database server the old queries asked for up to 2.9 GB of memory to sort one page, waited up to 25 seconds for it and held up every other screen; the same pages now ask for at most 16 MB. The sales order dropdown on the challan and bill screens uses the same faster list. Typing in a list's search box now waits for a short pause before searching, and only the newest search may fill the list, so a fast-typed PO number no longer ends up showing the results of its first character. The lists return exactly the same rows in the same order as before.
- **2026-11-09:** A purchase row may now buy more than its customer lines need, the rest being stock. **Combine same items** no longer merges different items that have no item type. The purchase form marks **Item Type** as required, as saving already did.
- **2026-11-08:** Recording a purchase for a customer is now one flow. **Purchase Bills → New purchase bill** offers **Pick from customer documents** or **Enter lines myself**; the three separate "Purchase Against Sale Bill / Sales Order / Delivery Challans" buttons are gone. The picker treats a sales order line, the challan lines that deliver it and the sale bill lines that bill it as one demand: buy it at any step, in full or in part, and every other step shows only what is left, so the same goods cannot be bought twice. Group the picker by **Latest step**, **Sales order**, **Delivery challan** or **Sale bill**, tick whole documents or single lines, lower a quantity for a part purchase, and **Combine same items** into one row. Each purchase line is tagged with the documents it serves, and the list shows them under **For**. Sales orders, challans and sale bills have a **Buy** action that opens the picker on that document. The server refuses buying more than is left (also when two bills are saved at once), another company's line, a cancelled document's line and the same demand twice on one bill; an order, challan or bill with bought lines cannot be cancelled, deleted, or cut below what was bought. A challan's own **Create purchase bills** buys only what is still left. The purchase bill list keeps **View** and **Edit** on each row, with the rest under **⋯**. Sale-bill purchase links made before this release are carried over; purchases made with the old sales-order flow stored no link, so those orders show as not bought.
- **2026-11-07:** The seed admin can now stop an account creating, editing or deleting companies: tick **Stop this user creating or editing companies** when adding or editing the user. Those actions disappear for that user and any user they create, and the server refuses them. Meant for demo accounts.
- **2026-11-07:** On the Invoices tab, when FBR is off, opening a bill now shows only the print choice: **Individual lines** (the default) or **Grouped by Item Type**, with a preview of the lines and totals. Grouping sums quantity and value per item type, and the invoice total stays equal to the bill total.
- **2026-11-07:** Freight and cartage charged on a commercial bill now posts to the **Freight / Cartage** expense account instead of Sales, so it offsets what you pay transporters and no longer inflates sales. Net profit and customer balances are unchanged. Bills posted earlier stay on Sales until they are posted again.
- **2026-11-07:** Every form that picks a client, customer or supplier now has a **New** button beside the picker: sales quote and order, challan (new and edit), bill edit, PO import, challan file import, purchase bill, goods receipt, purchase debit note, payment, withholding tax receipt, customer portal, PO format and email enquiries. The new record is created in the form's company and selected straight away, without losing the form. Forms that listed clients in a plain dropdown now use the searchable picker. List and report filters stay as they were. Forms with an item type picker show a **New Item Type** button like the bill, and a type created on one line can be picked on the others.
- **2026-11-02:** Faster screens, measured on production first. Warm, every list answered in 150-350 ms for every company; the slowness came from the first page load after a quiet spell (each of its eight parallel calls opened a fresh database connection, about a second each, once 19.8 s) and from a 4.6 MB app download. Now: the database pool keeps 8 connections open (`Min Pool Size`, unless the connection string sets one); screens load on demand, so the first download is about 0.7 MB instead of 4.6 MB; the Challans and Bills lists are fetched once on open instead of twice; the Bills list query is read-only and split; and the sign-in and tenant-scope checks that run before every call take 5 database round trips instead of 8, with nothing cached between requests, so a revoked session, role or company still takes effect on the next request.
- **2026-10-30:** Fixed: the Columns menu on report screens (Document Lines, Sales Report, Tax Sheet and the others with a column picker) was cut off at the bottom of the report's title card, so most columns could not be ticked. It now opens in full below the card.
- **2026-10-30:** The Bismillah Header starters print the Bismillah correctly. On the invoice, sales tax invoice, quote and sales order starters it showed as garbled characters (the Arabic had been saved with the wrong encoding), and on the others its letters were spaced apart, which breaks Arabic joining. All nine now carry the same Arabic text marked right-to-left, with an Arabic font list that covers Windows, Android and Mac. Templates a company already saved from these starters are not changed.
- **2026-10-30:** Fixed: on a phone, and on any short screen such as a phone held sideways, list screens (Item Catalog and every other list) kept their title, filters and notes fixed and scrolled the list in a narrow strip at the bottom. There the page now scrolls as a whole again, with only the slim top bar staying put. Tablets and laptops keep the fixed header with only the list scrolling.
- **2026-10-29:** The system administrator can add print designs that every company sees as starters. A shared starter appears in the Starter Gallery and the template picker beside the designs shipped with the app, tagged "Added by administrator", and applies like any other starter. It is added, changed, hidden or removed through MCP (`list_starter_templates`, `get_starter_template`, `prepare_starter_template` + `commit_action`) or the `/api/starter-templates` API, by the system administrator only (MCP writes need the new `templates.write` token scope, offered to the system administrator only on this line). A design with script, or with anything that looks like one company's data (NTN, CNIC, STRN, phone, e-mail, a logo image), is refused; merge fields the document type lacks must be accepted explicitly. Migration `AddStarterTemplates`.
- **2026-10-29:** MCP can print documents. `get_document_render_bundle` returns a document with its company's own template, print data and images, signed or unsigned, and `myapp-frontend/scripts/print-document.mjs` turns it into a PDF and prints N copies. It is on for everyone who already has MCP print data and goes away when that is removed. Ported from the Trader line.
- **2026-10-26:** Reports redesigned (screen and output only; no figure, filter or permission changed). Every accounting report and the Reports menu (Sales Report, Tax Sheet, Document Lines) now opens with one compact bar (title, company, provenance, actions), slim filters and a single band of totals, and the rows fill the rest of the window with a sticky column header and a pinned totals row; phones get cards and a normal page scroll (`Components/reports/ReportWorkspace.css`, `ReportChrome.jsx`, `RecordsViewport`, `ListFilters`). A **Columns** chooser on every report hides the columns a user does not want, remembered per report, and Print, PDF and the accounting Excel follow it. Print and PDF use the company's (or branch's) own letterhead from its default Bill template with the logo embedded, and the Sales Report, Tax Sheet and Document Lines gain Print / PDF on that letterhead (`utils/reportPrintKit.js`). Excel exports from these screens carry the letterhead (logo, name, address, NTN / STRN) in the template's header colours (`Helpers/ReportExcelLetterhead.cs`); it is opt-in (`letterhead=true`), so any other caller gets the workbook it always had.

- **2026-10-22:** A company can no longer end up with two customers, or two suppliers, of one name. Simultaneous saves of one name (a double-click) both passed the duplicate check and both inserted; the check and the save now run under a per-company lock (`Helpers/PartyNameLock.cs`), names are stored trimmed, and a name that differs only by case or outer spaces is refused on create, copy to companies and rename. FBR purchase import no longer creates one supplier per invoice when a file has several invoices from a new seller: it re-checks the company by NTN, then name, before creating. `scripts/test_party_name_guard.py` (8 checks), `scripts/test_fbr_import_supplier_reuse.py` (10 checks).

- **2026-10-21:** User Management has a Sessions & devices tab: who is signed in, from which browser and address, when they were last active, and Sign out / All devices buttons. An administrator sees only their own sessions and those of the users they created (directly or below them), never the seed admin's or another administrator's; the seed admin sees everyone. A session outside the caller's tree is a 404 for both list and sign-out. Each sign-in now records a row (`UserSessions`, migration `AddUserSessions`) and the token carries its id, so signing out one device ends only that token; logout still signs the user out everywhere, as before. Tokens issued before this release keep working until they expire. `scripts/test_admin_scope_isolation.py` gained 20 session checks.

- **2026-10-21:** Every document list shows a paperclip with the number of attachments on that record, on cards and in tables: delivery challans, bills/invoices/notes, purchase bills, goods receipts, receipts and payments, sales quotes, sales orders, withholding tax receipts, transfers and journal entries. Tapping it opens that document's files; a record with none shows nothing. Counts come in one call per page, are refused for a company the user does not hold, and never count another company's files (`scripts/test_tenant_isolation.py`).

- **2026-10-21:** The hosted MCP server no longer shows a company to someone who has lost it. A user's own MCP activity history (`/api/mcp/me/activity`) now lists only rows of companies they still reach, and commit, cancel and status calls are filed under their plan's company, so a revoked company's client names and totals drop out on the next request. Repeating an idempotency key that holds a client update plan needs `clients.manage.view` again, as preparing it did. `scripts/test_mcp_tenant_sweep.py` (22 checks) tries every MCP tool against another tenant's company and record ids, scans answers for that tenant's names, and covers plan theft, assignment revocation and division-restricted access.

- **2026-10-20:** Bills imported from Manager keep what Manager marked paid. Their AmountPaid was anchored to Manager's balance due, but recording, editing or deleting a receipt or payment recomputed it from allocations alone, so the first receipt on an imported bill wiped the rest of its settlement. The settled part with no allocation is now stored on the bill (`ImportSettlementAdjustment`, migration `AddImportSettlementAdjustment`, which backfills every `mgr-` document), every recompute adds it back, and the as-of aging counts it. The dashboards, the accounting summary and the Receivable / Payable Aging reports now show the same balance.

- **2026-10-20:** The Home and Accounting dashboards are redesigned. Home splits period activity (sales, purchases, money collected, money paid out, GST net) from open work and today's position: what customers owe and what is owed to suppliers, challans waiting to be billed, open sales orders and active quotes. It adds a 12-month sales and purchases chart, a "Needs attention" list (overdue balances, unbilled challans, challans needing FBR setup, orders still to deliver, quotes about to expire, FBR failures), the largest customer and supplier balances, and quick actions that open each page's own create form (`?new=`). Receivables and payables come from the aging, which has no division filter, so they are left out for a division-restricted user. Accounting adds a 12-month income, expenses and net profit chart, aging bars and the largest party balances, labelled as balances at today, and keeps Enable GL, GL health and Rebuild. Gross profit is not shown because this line posts no cost of goods sold. Every tile opens the report or list behind it. `/dashboard/kpis` and `/accounting/summary` gained fields; no schema change. Inventory is unchanged.

- **2026-10-19:** Bills and challans now work as on the Trader line. Manage challans on an unfiled bill (keep, remove back to Pending / No PO, or add); editing a billed challan updates its bill; the bill form picks challans under With PO / Without PO tabs. A bill can leave challan lines out: they move to a new row of the same challan number that stays billable, shown as "Pending · rest of #N", while the billed row shows "Partially billed"; rows merge back when billed together or released. A challan with supplier purchases cannot be split. Changing a bill's challans is refused once it is submitted to FBR.

- **2026-10-19:** Sales quotes take discounts before GST, per line (10% or a rupee amount, optional reason) and on the whole quote. Line discounts print under the item on every quote design, the whole-quote discount as a row above GST. A bill from the quote's order takes the net line price and shows the whole-quote discount as a reminder; copies keep the discounts.

- **2026-10-12:** Add a supplier-grouped purchase preview to challan creation and editing, with zero GST by default, editable per-supplier GST, bill date and reference, duplicate/stale-preview protection, and purchase source filters. Purchases retain the challan item types and follow the company inventory policy, including V2.

### 2026-10-10

- Fixed the bill / invoice number field overlapping the Bill Date on the Create Bill, New Bill (No Challan) and Edit Bill screens: the Auto / Custom switch now sits above the number when the column is narrow, and beside it only where there is room.
- **Open pages ride through a service restart.** While the service is briefly unavailable (a deploy or a dropped connection) an open screen shows a small "Reconnecting…" note instead of an error, keeps everything typed into it, and carries on by itself when the service answers: a save that never reached the server is sent once the service is back, a read is simply retried, and a save cut off mid-flight is never repeated — the operator is asked to check whether it was saved. FBR submissions are never retried. When a newer version of the app is published, the next page change loads it; the screen being worked on is never reloaded underneath the operator. The maintenance page itself now reads as a neutral "One moment" and refreshes by itself.
- The Document lines shortcut on the document list pages (challans, bills, invoices, notes, goods receipts, purchase bills, purchase debit notes, sales orders, sales quotes) is now one small button beside the page title instead of a full-width row above and below the list. On a phone it sits on its own short line under the title.
- **Security hardening (audit 2026-10-09).** No workflow changes; every fix is a server-side check.
  - Print templates can no longer run script: anything that could execute (script tags, event handlers, `javascript:` links) is removed when a template is saved and again when a document is printed, exported to PDF or opened from the customer portal, and print windows carry a script-blocking policy. Layouts, styles, images and merge fields print exactly as before.
  - The shared FBR lookup codes and template merge fields can only be changed by the system administrator; other administrators can still read them.
  - A password change or an administrator's reset now also ends that user's AI agent (MCP) connections. Sign-in connections from AI apps have a hard maximum age, unused app registrations are cleared after a day, and the connect screen warns when an app is not a recognised AI client. Hourly limits on what AI agents may create are counted per user and now include quotations and client changes.
  - Taking a company away from an administrator also takes it from the accounts that administrator created.
  - Changing your own password goes through My Profile (which asks for the current one); the Users page no longer offers it for your own account.
  - The system administrator account locks for 15 minutes after 10 wrong passwords, instead of never.
  - Email Workspace: attachments are fetched only for a company still linked to the mailbox; a quotation draft is shown only to people who prepare quotations; someone else's kept enquiry can only be dismissed by its keeper, the mailbox owner or a quotation preparer; a disconnected mailbox's Google access is revoked at Google; mail whose sender failed Gmail's DMARC check is never shared automatically by a sender rule.
  - Records from another company now answer exactly like missing ones, so error messages no longer reveal another company's challan numbers, purchase bills, company ids or NTNs; editing a common supplier no longer rewrites another tenant's supplier group.
  - Security headers on every response (no framing, no content sniffing); internal error details no longer reach the screen; permission copies at start-up run once, so a permission an administrator removed stays removed.
  - Dashboard figures, imported PO files, the PO import archive, PO parsing, tax-claim summaries, FBR unit lookups, goods-receipt suppliers and receipt adjustment accounts are checked against the company; shared PO formats with no company can only be changed by the system administrator.
  - Users limited to divisions cannot bill another division's challans, change divisions they do not hold, see quotation drafts prepared for other divisions, or open a customer portal (which shows every division's documents). A bill's challans must belong to the bill's customer.

### 2026-10-09

- Separate receipt/payment party buttons from the picker and improve spacing between related controls.

- Improve receipt/payment document search, client loading feedback and modal readability without changing allocation calculations.

- Show emails the way Gmail does: an email's own formatting (tables, bold, links) now displays in the Email Workspace instead of plain text only. It runs in a locked-down frame where nothing the sender wrote can run; links open in a new tab, and images from the sender stay hidden until you choose Show images, so opening an email does not tell the sender. Plain-text emails read as before.
- Preview email attachments without downloading them: each attachment is a card (a thumbnail for photos), and clicking one opens a full-screen viewer for PDFs, pictures, Excel sheets (every tab), CSV and text files, with Download, next / previous and Esc to close. Other file types, and web pages sent as attachments, offer Download only.
- Redesign the Email Workspace: inbox rows show the sender with a coloured initial, a short received date and a coloured status chip; the open enquiry has a header with sender, full date and status, its Keep / Ignore / Prepare actions stay in reach at the top, and the panes fill the screen. On a phone the list and the reader are separate views with a back bar. What each button does is unchanged.
- Add motion and feedback across the admin: sidebar links nudge on hover, active markers grow in, opening a group cascades its links, the user menu drops in; every shared dialog dims the page and rises into place; toasts slide in; buttons give press feedback and show a clear keyboard-focus ring. All of it switches off under the operating system's reduced-motion setting.
- Fix sidebar groups being cut off when they hold many links: a group now opens to its full height, and the sidebar scrolls the current page's link into view.
- Animate the dashboard's KPI figures counting up, keep them on one line, fit the donut's total inside its ring, and give the client and supplier legends room for names.
- Fold rarely used actions on Bill, Invoice, Challan and Purchase Bill cards and tables into a "⋯" menu, so a card's buttons fit on one row (Bills cards carried up to ten). Every action is still there behind the same permissions, and the menu works from the keyboard.
- Line pages up: about 20 pages added their own padding inside the app's; report and FBR Monitor titles no longer centre themselves; card totals keep "Rs." with the figure; company pickers can no longer push a phone page sideways; icon buttons on Sales Orders, Sales Quotes and several other screens render at their designed size. The breadcrumb shows the current page in bold, and the challan dialog puts its number and Sales Order picker on one row.
- Remove the starter template's purple accent and the drop shadow and hover jump it gave every button.

- Clarify seed-admin Gmail account linking: personal account choices do not indicate a connection to the selected company.

- Polish the email workspace with an integrated company header, clear message selection and compact navigation. Keep the email inbox and reader within the viewport with independent scrolling, compact controls and a mobile inbox/detail view.

- Recognize quote enquiries and improve extraction for plural headings, split item/specification columns and repeated tables without headings. Allow confirmed re-reading of saved draft items and exclude attached message bodies.

- Allow only seed admin to permanently remove a company Gmail connection and its enquiries while preserving created quotations and other company connections.

- Hide company selectors for users assigned to a single company while retaining automatic selection and multi-company switching.

- Add an accessible-company selector and refine Email Workspace with compact message rows, a reading pane, mailbox setup guidance, and responsive controls.
- Refine admin screens and create/edit dialogs with compact desktop controls, responsive mobile layouts, consistent spacing, and clearer scrolling and actions.

### 2026-10-08

- Refine the admin interface with compact controls, mobile tap targets, contained tables, viewport-fitting dialogs and keyboard focus support while preserving existing workflows and permissions.

- Harden sign-in privacy, account identity and token revocation while preserving existing credentials and company permissions. Handle duplicate usernames without server errors.

- Port the optional Email Workspace from Trader with company-scoped Gmail, human quotation review, division access checks and Customize quotation numbering. Verify module grants with `scripts/test_email_module_access.py`.
- List delivery challans and bills/invoices newest-created first, independently of custom document numbers. Record UTC creation time for new challans and retain insertion order for historical challans. Return to the first page after creating, importing or duplicating challans.

- Preserve company colors in accounting reports when printing with browser background graphics disabled.

- Allow ten failed sign-in attempts, show remaining attempts and lock expiry, exempt the seed administrator, and let only the seed administrator see blocked accounts and unlock users.


### 2026-10-05

- Add suppliers directly while creating or editing delivery challans using the shared supplier form, automatically select the new supplier, and clarify actual cost as a per-unit price.

- Restrict MCP catalog configuration to the seed administrator, with a searchable user picker, account identity and company context. Users connect AI applications through OAuth and can review or revoke their connections.

- Add seed-admin tenant management and private administrator roles. Company access requires explicit assignments; seed-created companies stay isolated until assigned.
- Add premium MCP connections with OAuth, company and role restrictions, immediate revocation, seed-only access grants, and a public setup guide linked from sign-in. MCP starts disabled for every account. Division-restricted company operations remain in the application.

- All accounting report Print and PDF exports follow the company's bill/invoice letterhead, fonts and table colors, include every filtered row, and leave 12 mm page margins with repeated column headings.
- Show freight/cartage below GST in commercial bill creation and edit totals when a charge is entered.
- Preserve application files while entering deployment maintenance, resume only after a successful upload, and queue overlapping deployments.
- Add optional freight/cartage charges to commercial bills, including creation, editing, printing, template fields, customer balances and accounting. Sales-tax and FBR totals exclude freight. Existing bills default to zero freight.


### 2026-10-03 - Auto and Custom document numbers (Customize)

- Customer Ledger has a compact balance summary and clearer transaction layout. Accounting report selections refresh automatically, searches wait for a typing pause, and custom ranges validate before refreshing. Admin navigation, cards, forms and tables use tighter responsive spacing while phone controls remain touch-friendly.
- Customer Ledger print and PDF exports follow the selected company's invoice letterhead, fonts and table colors, include all filtered transactions, and use consistent PDF margins with repeated column headings. PDF filenames carry a single `.pdf` extension.

Company and division starting numbers now support Auto or a custom number when creating quotes, orders, challans, bills, purchase bills, goods receipts, credit notes and debit notes. Auto continues its own cursor and skips occupied numbers; Custom does not advance that cursor. Editable document forms also validate number changes, with company/division isolation and existing filed-bill and duplicated-challan protections retained.

> This project evolves across many focused sessions. **Every session that ships a
> feature or bug fix appends a dated entry here (newest first)** — README is the
> running, incremental record of the product's evolution. (See the rule in
> `CLAUDE.md`.)



### 2026-09-25 — Supplier costs on challans and automatic purchase bills

- A delivery challan can record, per line, an optional supplier and the actual unit cost — on New Challan (typed or delivered from a Sales Order), Edit Challan and PO Import. These details are internal only: they never reach a print template or the customer portal.
- When every line has a supplier and a cost, saving offers to create the unpaid purchase bills, one per supplier, numbered in the challan's division sequence and posted to the ledger like a hand-made purchase bill. Nothing is created without that confirmation, and confirming again returns the same bills instead of duplicating them.
- While those purchase bills exist the challan's lines, suppliers and costs are locked and it cannot be cancelled or deleted; notes stay editable. Purchase bills raised this way are marked "From delivery challan".
- The challan view shows each line's supplier and cost; Document Lines adds the selling price and unit / total profit.
- Migration `AddChallanPrivateProcurement` adds the nullable columns and indexes.

### 2026-09-25 — Searchable challan pickers and document notes

- Private supplier and unit-cost details use compact, responsive rows across challan creation, PO import, Sales Order creation, editing, and viewing; bulk supplier actions remain available and private details stay out of customer prints.
- Delivery challan notes now sit above attachments, with a compact editor. Bulk supplier and Item Type selections stay visible while lines match and can be cleared across all lines.
- Delivery challans now have searchable per-line supplier selection and a one-step way to apply a supplier or Item Type across lines; the Sales Order picker when linking deliveries to a bill is searchable.
- Quotes, challans, bills and tax invoices, purchase bills, goods receipts, payments, and receipts accept formatted notes on create and edit, show them in document views, and expose an optional Notes merge field for print templates. Existing templates remain unchanged.
- Added nullable note storage for documents that did not previously have it.
- The built-in Challan, Bill and Tax Invoice designs print a Notes box under the totals when a document has notes, and nothing when it doesn't. Templates already saved by a company need the Notes field added in the template editor.
- The built-in Bill printed a literal `\u2014` beside "Purchase Order" when a bill had no PO; it now prints a dash. The server's copies of the built-in Bill and Tax Invoice are back in sync after withholding was hidden on customer invoices.

### 2026-09-25 — Document lines and multi-delivery linking

- Document Lines uses compact filters and a collapsible column chooser, loads this month automatically, and refreshes when filters change. Document lists have top and bottom shortcuts instead of a Lines action on every card or row.
- Added a date-filtered Document Lines view for sales quotes, orders, delivery challans, bills, tax invoices, credit/debit notes, purchase bills, purchase debit notes, and goods receipts. Each document has a direct Lines shortcut; operators can choose columns, copy rows into Excel, or download the matching lines.
- Standalone bills can link several unbilled challans in one transaction or select a Sales Order and attach its current active challans. Linking preserves bill amounts and FBR data.

### 2026-09-25 — Multi-line item descriptions everywhere

- Editing a delivery challan now uses the same multi-line description box as creating one, so Enter adds a line instead of being ignored.
- Print templates saved before the rich-text helper existed now print the description's line breaks and bold/italic/underline instead of one run-on line. The credit/debit note screen shows them too.

### 2026-09-24 — Detach a delivery challan from the wrong bill

- **Customize customer invoices hide withholding income tax.** Bill and Sales
  Tax Invoice print templates show the full Grand Total without the withholding
  and Net Payable rows. The customer portal hides the same tax breakdown, while
  internal tax calculations and payment figures remain unchanged. New sales
  invoice starters follow the same print layout.

Attaching a challan to a bill was a one-way door: pick the wrong one and the
only way back was a database fix. A bill that has an attached challan now
carries an **Unlink DC** action — the challan goes back to the pending list and
can be billed correctly, while the bill itself is untouched.

Only an *attached* challan can be detached. A bill **raised from** a challan
references that challan's delivery lines, so cutting the link would leave the
bill billing goods the challan is free to sell again; that is refused, naming
delete or void as the way to free it properly. A bill already filed with FBR is
refused too — the same reason a filed bill cannot be voided. Detaching restores
any delivered quantity a smaller billed quantity had written over it, exactly as
delete and void do.

**Removed: the Grouped by Item Type / Individual lines switch on the Bills tab.**
There it could only ever set a saved print preference — the lines below stayed
individual either way — so it read as a control that did nothing. Bills keep
whatever setting they were saved with; nothing reads it from that form any more.
The switch is unchanged on the **Invoices** tab, where it does drive the editing
table: a quantity typed against an item-type group spreads across that group's
lines and one unit price sets the whole group.

### 2026-09-23 — One row per item, and a bill that can find its delivery challan

**An item delivered several times is one line on the bill.** The same product
across three delivery challans used to be three rows to price and classify
three times. It is now a single row carrying every DC number behind it and the
total delivered quantity — and that quantity is editable, so the operator bills
what was agreed rather than what each challan happens to say. Rows merge only
when the item AND the unit price agree; a different rate is still a different
line.

Reducing the quantity spreads the change back over the deliveries by a rule the
form shows before anything is saved: **every selected challan keeps at least
one unit, and the reduction comes off the newest delivery first**, reaching an
older one only once every later one is down to its minimum. So 50 / 5 / 1
billed as 52 becomes 50 / 1 / 1 — the oldest challan is left exactly as it was
signed for — and only at 51 does it finally move, to 49 / 1 / 1. A quantity
below the number of selected challans is refused, naming the minimum, rather
than silently billing one of them as nothing.

**A challan now shows which bill it went onto**, and a bill raised without a
challan says so instead of showing an empty "DC #".

**A standalone bill can be given a delivery challan afterwards.** Either attach
one that already exists, or raise one from the bill's own lines — the two are
joined line by line, exactly as they would be had the bill been raised from the
challan. The picker offers only challans that can actually be used: this
buyer's, not already billed, not cancelled, ranked by how much of the bill each
one accounts for ("3 of 3 items match"). Searching reaches further on purpose
and says why something cannot be attached, rather than showing an empty list.

**Fixed: billing less than was delivered is now reversible.** The delivery line
follows the bill, and deleting or voiding that bill puts the delivered quantity
back. Previously the original was overwritten and lost — a delivery of 50
billed as 2 returned to the billable list as 2, and the remaining 48 units
could never be billed by anyone.

**Fixed: pricing a merged row no longer splits it.** Unit price is part of what
makes deliveries one row, so typing a price applied it to the lead delivery
only and the row broke apart on the first keystroke. Price, description and UOM
now apply to the whole row.

### 2026-09-18 — Choose the bill / invoice number, or let the sequence choose it

Both bill-create screens — **New Bill** (from a delivery challan) and **New
Bill (No Challan)** — now carry a **Bill / Invoice No.** field. It opens on
**Auto**, which is exactly what happened before: the next number in the
company's own sequence, allocated by the server when the bill is saved, so
nothing changes for anyone who does not touch it. The number is shown while
the bill is being written, with the company's prefix applied, instead of being
a surprise on the Bills list afterwards.

Switching to **Custom** lets the operator type the number. It is checked
against the existing bills in that same sequence as it is typed — an
already-used number, a zero and the FBR Sandbox's reserved 900000+ band each say
so in plain words and block Save, and a free one confirms what the document will
print. The
server checks again when the bill is saved, under the same per-company
allocation lock the automatic sequence uses, and a clash there is reported with
the number in the message. A hand-typed number is never quietly swapped for a
different one.

Both screens share one control and one server path, so they cannot disagree
about what is next or about which numbers they accept. Numbering is per
division, and the field follows the division picked on the bill: a number used
in one division stays free in another, and issuing one there leaves the
company-level sequence where it was. A custom number above the current highest
moves its own sequence on; back-filling a gap below it does not rewind. The old "Next bill #" hint was removed — it was computed in the
browser from the last number issued, so it disagreed with the real sequence
after the trailing bill was deleted.

Suite: `python scripts/test_custom_bill_number.py` (38 checks, both create
paths, company-level and per-division).

**An existing bill can be renumbered too**, from Edit Bill — the same box, the
same checks, starting on the number the bill already has, and leaving it alone
is always valid. It is refused once the bill has gone to
FBR — one FBR accepted, or one already carrying an IRN, keeps its number,
because ours has to keep matching theirs. The form says which applies rather
than just greying the box.

Suite: `python scripts/test_custom_bill_number.py` (47 checks, both create
paths and the edit path; `--db` adds the FBR-filed lock cases).

One caution the form raises while a number is being changed: the Customer
Portal addresses a document by its number, so a portal link already shared for
that bill points at the old one and stops working. The portal's own document
list still resolves, so this is said rather than refused — but the operator is
the only one who can tell the customer.

### 2026-09-16 — Match a bill exactly when adjusting an invoice, and print either item view

### 2026-09-18 — A company with one tax number can be saved again

- **Three reported symptoms, one cause.** A company with FBR on could not be
  updated, its logo would not save, and the error pointed at the wrong tab. All
  of it came from one form guard.
- **The explicit seller registration is now required only when it is genuinely
  ambiguous** — when a company holds BOTH a usable NTN and a 13-digit CNIC, so
  only IRIS knows which it files under. Holding just one leaves nothing to
  infer, and the save now goes through. The NTN and CNIC on the General tab are
  optional and for display, which is what they were always meant to be.
  `FbrSellerIdentity.Resolve` already worked this way; only the form was stricter.
- **The logo failure was not a logo failure.** It uploads after the company
  saves, because it needs the id — so a blocked save silently took the logo with
  it and read as "the logo will not save". A logo error is now reported on its
  own ("the company was saved, but the logo could not be uploaded"), and a
  blocked save says the logo did not go either.
- **The message named the wrong field.** It asked for an NTN or CNIC on the
  General tab; the field that resolves it is "Seller NTN / CNIC" on the FBR
  Integration tab. It now names that field first, and a server-side rejection
  switches to the tab that owns it rather than complaining about something two
  tabs away.

### 2026-09-17 — Importer KPIs, with drill-downs that add up

- **Dead stock is the headline.** Items bought and never sold: on this line
  that reaches **82% of one company's stock** (55.5M), 63% on another. Nothing
  on any screen said so. Now a card, with the worst offenders behind it.
- **Margin on landed cost**, next to declared gross profit. The declared basis
  reads ~0 by construction for a company that invoices at customs value, so it
  cannot answer "did we make money"; this can.
- **Stock converted** — what share of everything imported has turned back into
  sales. Deliberately a share, not months of cover: these companies have 10–16
  days of sales history, so an annualised rate would be noise dressed as insight.
- **Stock ageing** by days since last movement.
- **Accounting gains the import book** — GD count, landed cost, duty and tax at
  import with its share of landed cost, and clearing outstanding.
  `ImportConsignments` drives the whole business and appeared on no screen at
  all. Plus unrealised margin on stock held, and where the capital sits
  (stock / owed / collected).
- **Every KPI drills down, and the rows add up to the card.** That is the
  contract: `GET /api/dashboard/breakdown` computes the rows from the same walk
  the card uses rather than a second time, and the panel prints the row sum
  next to the headline so a drift would be visible instead of silent. Fifteen
  kinds; all eleven with a single card behind them verified reconciling.
- `Helpers/ItemStockPositions.cs` is the one walk everything reads — cost of
  sales, stock on hand, dead stock, margin, conversion, ageing and their
  breakdowns. Built precisely so a card and its own drill-down cannot diverge.
- **Two defects the reconciliation check caught in this work**, which is what it
  is for: the margin breakdown summed declared-less-landed per item while its
  card was sales-less-landed (fixed by attributing real revenue per item, with
  an explicit row for lines carrying no item type); and `UnrealisedMargin` was
  declared on the DTO and never assigned, so its card read 0 against real rows.
- Phone: the drill-down renders stacked cards rather than a wide table, per
  CLAUDE.md §3. Verified at 375px — no horizontal scroll, dialog fits.
- **Soft-deleted items keep their value.** The on-hand grid hides them, which is
  right for a list of things you can act on, but excluding them from the stock
  VALUE put the dashboard 56,358.17 below the Inventory account on one live
  company — a delete removes a catalog entry, not the goods. They are now
  included and labelled "(deleted item)", so the dashboard matches the ledger
  again. Caught on production, by the same invariant.

### 2026-09-17 — Dashboards rebuilt around what an importer actually has

- **Half the hero band said nothing.** An importer buys nothing on purchase
  bills — stock arrives through opening stock and GD costing — so Total
  Purchases read Rs 0 and Net (Sales − Purchases) merely restated Total Sales
  while looking like profit: on one company a card read 11.4M next to a rising
  arrow when real gross profit was −6,195. Meanwhile stock and debtors, the two
  largest numbers in the business, were not shown at all.
- New cards: **Cost of Goods Sold**, **Gross Profit** (with margin %), **Stock
  on Hand**, **Receivables** (with the overdue slice), **Payables** (everything
  owed, not just trade creditors), and **Recoverable from FBR** (input tax and
  advance income tax on imports — assets, not liabilities). Total Sales keeps
  its tax-inclusive headline and gains an **ex-tax second line**, which is the
  difference that started the whole investigation.
- **One layout, cards hidden when their concept is empty**, extending the
  hiding the dashboard already did by permission. Chosen over two layouts
  because the only companies with purchase bills were demo data. A configured
  but not-yet-trading company gets an empty state rather than a wall of zeroes.
- **Accounting dashboard** gains a Stock & tax position row (inventory, tax
  payable, import clearing, recoverable tax). Its Payables card is supplier
  aging and legitimately Rs 0 for an importer, which said nothing about what is
  actually owed.
- **Stock dashboard** gains Actual (landed) cost and Margin over cost, shown
  only when a costing import has supplied an actual cost — that is where the
  real margin lives, since the declared-basis P&L reads near zero by design.
- **Two defects in the day's own COGS work, caught by wiring these up:**
  - The monthly relief entry was dated month-END, so a running month's cost sat
    in the future and every report ending "today" showed income with no cost —
    expenses Rs 0, profit overstated by the whole cost of sales. A running month
    is now dated today; finished months keep month-end.
  - `GeneralLedgerService.RebuildAsync` deletes every entry and re-posts
    documents, but stock relief is derived from the walk rather than a document,
    so a rebuild silently wiped all of it. Now reposted at the end of a rebuild.
- **Stock value had two answers on one screen.** The Inventory section derived
  it from purchase-bill lines alone (Rs 0 for an importer) while the new card
  walked the stock. Both now use one method.
- Modal fix: the stock dashboard's opening-balance and adjustment dialog used a
  hand-rolled overlay with no `overflowY` and no `maxHeight`, so a tall form
  pushed Cancel, Save and the close X off-screen — the CorrectionWizard defect
  in CLAUDE.md §3, repeating. Now uses the shared `formStyles`, closes on Escape
  and on backdrop click. Verified at 600px height and 375px width.
- Removed `GET /api/itemtypes/saved-hscodes` and its service/repository chain —
  no caller anywhere, and it carried no `[HasPermission]`.

### 2026-09-17 — Sales now relieve inventory (cost of goods sold)

- **Nothing ever credited the Inventory control account.** It was an opening
  balance plus purchases, so every stock-tracking company reported revenue with
  no matched cost and its balance sheet overstated stock by everything it had
  ever sold — 9.7M on one importer alone. `AccountingReportService.Statements`
  has been printing a notice admitting this; it is now fixed rather than
  disclosed.
- **One journal entry per company per month** (`SourceDocType.InventoryPeriod`,
  `SourceDocId` = `year * 100 + month`): Dr Cost of goods sold, Dr/Cr Inventory
  adjustments, Cr Inventory. Monthly rather than per invoice because weighted
  average is path-dependent — editing one old bill changes the cost of every
  sale after it — and because the customs stock sheet is already monthly.
- Values come from the existing `StockValuation` walk on the **declared** basis.
  Breakage and revaluation go to their own account, so cost of goods SOLD keeps
  meaning that and a future write-off cannot land in gross margin silently.
- Backfilled at startup (`COGS_PERIOD_BACKFILL_V1`). Not optional: with the
  repost automatic on any stock change, a skipped company would sprout a full
  month's COGS the first time anyone edited an old invoice.
- **Three defects found while building it**, each caught by the new suite's
  invariant rather than by reading code:
  - `StockValuation` traces a revaluation's RAW delta, but the value it applies
    is clamped — so contributions are now derived from the running value, which
    telescopes to exactly opening − closing however the walk clamps.
  - `POST /stock/opening` never posted to the Inventory account, the same gap
    the GD costing import had. All three opening-stock paths now share one
    `AdjustInventoryOpeningAsync`.
  - Cancelling or deleting an invoice never reversed its COGS: those paths purge
    movements directly and so did not inherit the sync wrapper's repost.
- New `scripts/test_cogs_periodic.py` (21 checks). Its load-bearing assertion,
  repeated after every step, is **Inventory account == the stock walk's closing
  value** — the invariant the original defect broke.
- Gross profit will read near zero for companies that invoice at declared
  customs value. That is the honest declared-basis picture, not a fault.

### 2026-09-17 — One producer for the shipped import templates

- **`scripts/build_opening_stock_template.py` was deleted.** It still held the
  three rows lifted from a live client sheet — their GD numbers, product names
  and landed costs — that were deliberately replaced with fictional data on
  2026-09-14, and it wrote the SAME file as
  `scripts/build_sample_import_sheets.py`. Anyone running the old command
  silently re-published that customer's data to a template served publicly out
  of `wwwroot/`. `build_sample_import_sheets.py` already claimed to be "the
  only way the files are produced"; now it is.
- **The suite case that should have caught it only counted rows.** It asserted
  three rows, so the entire sheet could be swapped and it would still fail for
  the wrong reason — a stale count rather than a wrong sheet. It now asserts
  the seven sample item names, that the two same-HS bearing rows group into one
  line of 800 (the behaviour the template exists to demonstrate), and that some
  row carries a rate other than 18%. A failure now says whether the template was
  regenerated or grew real customer rows.
- `verify_no_production_identifiers.py` does not cover this: it checks
  production database and host names, not customer identifiers.

### 2026-09-17 — GD costing imports now reach "Inventory on hand"

- **A GD costing import that created opening stock never posted its value to
  the Chart of Accounts.** A stock-sheet import puts its total on the Inventory
  control account (`OpeningStockImportService.PostInventoryValueAsync`); the
  costing importer wrote the same kind of opening position and posted nothing,
  so "Inventory on hand" silently understated the books by the value of every
  balance a costing run brought in. Found while reconciling a customer's stock
  sheet against the dashboard: two companies on the importer line were short by
  2,685,861.50 and 342,337.11 respectively, while a third — whose costing run
  happened to create no balances — was correctly untouched, which is what
  pinned the cause to the create path rather than the costing path.
- `GdCostingImportService.CreateMissingStockAsync` now reports the value it
  brought onto the books, and `PostCreatedStockToInventoryAsync` adds that to
  the Inventory account's **opening balance**, offsetting to Retained earnings
  the same way the stock-sheet importer does. It is **additive** — the account
  already carries the stock sheet's own contribution, and
  `AdjustOpeningBalanceAsync` takes an absolute figure, so posting the raw
  value would have wiped it.
- Still **no journal entry**: an opening position is not a movement, so the
  boundary `CreateMissingStockAsync` already documented is unchanged. A
  cost-only run, which creates nothing, posts nothing.
- New `inventoryOpeningPosted` on the commit result, plus a message saying what
  was added and to which account.
- Covered by section 28 of `scripts/test_gd_import_costing.py` (419/419),
  which asserts the account grows by exactly the created value, that the
  earlier stock-sheet figure is added to rather than replaced, that no journal
  entry is written, and that a cost-only run leaves the account alone.
- **Existing production balances are not corrected by this** — the fix changes
  what future imports do. The two affected companies need their Inventory
  opening balance adjusted by hand.

### 2026-09-15 — Sandbox scenario now follows the buyer

- **The default sandbox scenario was hardcoded `SN001`** — "goods at standard
  rate to REGISTERED buyers" — so any ordinary sandbox bill raised for a
  walk-in customer contradicted its own buyer block and FBR answered
  `[0205] Provided scenario not valid for unregistered user`. The default now
  follows the buyer (SN001 registered / SN002 not), and a STORED `[SN00x]`
  marker that contradicts the buyer loses: those two scenarios differ in exactly
  one thing, and the buyer is a fact while the marker is a hint. Every other
  scenario is passed through untouched — they encode a sale type, not a buyer.
  Sandbox only; production sends no scenario at all.
- **Demo clients are created Unregistered with a CNIC.** A buyer is "Registered"
  only if FBR's STATL list says so, and the demo NTNs are deliberately
  impossible, so claiming Registered made every demo invoice unfileable. An
  unregistered buyer still needs an identifier — with neither NTN nor CNIC FBR
  cannot place the buyer at all.
- Two more account dropdowns now use the shared type-grouped picker: the
  consignment settlement's "Post it to" and the bank-statement import's
  per-line category account.

### 2026-09-15 — Journal Entries uses the grouped account picker

- The account dropdown on a journal line listed all 39 postable accounts as one
  flat list, with no Assets / Liabilities / Equity / Income / Expenses grouping —
  because `JournalEntriesPage` carried its own **local copy** of `AccountSelect`
  that shadowed the shared component and had been written without the grouping.
  The duplicate (and its style block) is gone; the page now imports
  `Components/AccountSelect`, the same searchable, type-grouped picker every
  other account field uses. Create and edit share the form, so both are fixed.
- No data was missing: `/accounts/company/{id}/flat` already returned all five
  types. Only `Bank & Cash` is withheld, correctly — a journal may not post to it
  and the server rejects it too.

### 2026-09-15 — Two FBR fixes found on the live installation

- **Every challan on the installation read "Setup Required".**
  `DeliveryChallanService.IsFbrReady` gated on `Company.STRN` — a field that is
  **not on the FBR seller block at all** and is optional on the company form, so
  it was empty on every company of the production installation and parked every
  challan for ever. It also demanded `Company.NTN` specifically, when the seller
  number may legitimately be a CNIC or the value re-entered on the FBR tab. Both
  replaced by the single resolver, `Helpers/FbrSellerIdentity` — "can this
  company produce a sellerNTNCNIC at all". The matching "Company STRN missing"
  warning is gone for the same reason.
- **A failed Validate left FBR Monitor empty.** A pre-flight rejection never
  reaches FBR, and it was not written to the communication log either — so the
  operator saw an error on screen and an empty trail, which reads as "the system
  did nothing". Pre-flight rejections are now logged with HTTP status 0 (what
  "we never called them" looks like) and the reason, so the Monitor explains
  every failure.

### 2026-09-15 — Hierarchical admin scope, ported from the Trader line

- **An Administrator now sees only its own tree.** `Users` and `Companies` carry
  a nullable `CreatedByUserId`; the single seed admin is the root and manages
  everyone, and every other account manages exactly its descendants — never the
  seed admin, never a sibling Administrator, never their users or companies.
  `IManagementScopeService` is the one place that decides it.
- **Tenant Access filters server-side.** The grid returns only the accounts
  beneath the caller crossed with the companies the caller itself holds, so an
  Administrator can delegate only what it has. Endpoint URLs, request bodies and
  response shapes are unchanged — the filtering is internal.
- **Grants outside the caller's reach survive a save.** A company the seed admin
  granted directly to a user is invisible to that user's Administrator and is
  left untouched when the Administrator edits the rest of the set.
- **A new seed-admin-only Administrators console** (`/administrators`) lists each
  Administrator with its users and companies. It reuses `users.manage.view`; no
  new permission keys.
- **"No Company Configured"** replaces every company-dependent screen when the
  account can reach no company, and a stale `selectedCompanyId` in localStorage
  is now cleared rather than merely ignored.
- **Custom roles are scoped by their creator's chain**, and a role id outside the
  caller's view cannot be assigned.
- **Fixed an IDOR found while porting**: `GET/PUT/DELETE
  /api/clients/common/{groupId}` and the supplier equivalents took a group id and
  no access check, so knowing an id was enough to read another tenant's master
  record, rename it across every company, or delete it across every company —
  cascading to their invoices. Now scoped by the same all-or-nothing rule the
  list endpoints already used.
- Suites: `scripts/test_admin_scope_isolation.py` (118 checks) and
  `scripts/test_admin_scope_leak_hunt.py` (44), which builds two Administrator
  trees with distinctive markers and greps raw response bodies rather than
  trusting status codes — a 200 that quietly contains the other tenant's data
  is a leak a status-code suite cannot see.

### 2026-09-14 — A demo you can actually give

- **`scripts/capture_demo_walkthrough.mjs`** drives the local app as the Demo
  Administrator and writes two documents from one pass: a **presenter runbook**
  (every screen, its route, and what to say while it is up) and a **pitch deck**
  (same screenshots, one claim per slide, prints to a PDF you can send). Both
  are gitignored and rebuilt in one command.
- **Six screens were empty the first time it ran** — goods receipts, quotes,
  orders, challans, the FBR sandbox and the customer portal — which meant Act 2
  of the demo, the quote → order → challan → bill chain, had nothing to show.
  The demo seeder now builds that chain through the product's own conversion
  endpoints, plus goods receipts, a customer portal and the FBR scenario bills.
- The capture flags any screen whose text reads "No … yet/found", because a
  screenshot of an empty table is worse than a missing one: it gets presented.
  It cannot catch everything — Trial Balance opens on "This Month" and every
  demo transaction is older, so it rendered a full page of zeros and looked fine.
- Two browser-cache traps are written into the runbook, because both look like
  faults during a demo and neither is: the company selector caches its list, and
  the permission set is captured at sign-in, so a tab held open across a demo
  rebuild claims the account cannot view the dashboard.

### 2026-09-14 — A demo environment, and three tenant leaks it found

- **`GET /api/dashboard/kpis?companyId=` had no tenant guard.** Anyone who could
  sign in and held `dashboard.view` could read any company's headline sales, its
  top clients **by name**, its recent invoices and its stock, by changing one
  number in the query string. The action's own comment said "we trust the
  upstream guard"; there was no upstream guard. Now `[AuthorizeCompany]`.
- **The PO import archive was unscoped.** `GET /api/poimport/archives` ignored
  access entirely, and `archives/{id}/file` took a document id and no company at
  all — those files are customers' own purchase orders. The list is now scoped to
  the caller's accessible companies and the download asserts on the row's own
  company (404, not 403, so it cannot be used to enumerate).
- **`/api/itemtypes/uoms-for-hs` and `/fbr-hints` are guarded too.** The answer
  is reference data, but resolving it can fall back to that company's own FBR
  token, and spending one tenant's credential for a caller who cannot reach that
  tenant is what audit H-9 was about.
- **The shipped opening-stock sample contained a live client's data** — their GD
  numbers, product names and landed costs, in a file served publicly from
  `wwwroot/`. Both sample workbooks are now generated by
  `scripts/build_sample_import_sheets.py` from fictional data, with real tariff
  HS codes so they import for real.
- **A GD costing sample now exists and is downloadable** from the Import Costing
  screen, with every column, worked example rows and a sheet explaining which
  columns are typed and which the system works out.
- **`scripts/setup_demo_environment.py`** builds three fictional companies with
  believable master data and six months of transactions, runs both sample
  imports, creates a Demo Administrator scoped to those companies only, and then
  tries to reach every other company on the installation 156 different ways.
- Deleting a company **orphans its bespoke item types**: `ItemType` is a global
  catalog and its visibility is derived from the documents that reference it, so
  the rows become invisible to every API while still holding the unique
  (name, HS code) key — un-creatable and un-findable. Written down in the demo
  skill; the reset works around it by noting the ids first.

### 2026-09-14 — Every FBR scenario now files, including the one nobody could crack

- **All 11 importer scenarios validate AND submit against the FBR sandbox** for a
  newly-onboarded importer — 11 IRNs issued, none refused. Three had never passed.
- **A rate at FBR is not always a percentage, and the invoice now says what FBR
  says.** The line's `rate` used to be a formatted `18%`; it is now FBR's own
  published `ratE_DESC`, resolved through `SaleTypeToRate` (the exempt supply had
  been handled this way for a while — this is the same rule for every sale type).
  FBR publishes `Rs.2`, `18% along with rupees 60 per kilogram` and
  `18% and Rs. 80 per Liter`, none of which a percentage can express. Falls back
  to the old behaviour whenever the reference call cannot answer, so nothing that
  already filed changes shape.
- **Compound rates are computed, not just quoted.** Where FBR publishes a
  percentage AND an amount per unit, the sales tax is the ad valorem leg plus
  amount × quantity. Filing only the percentage is refused `[0103]`. Known gap,
  written down in `Helpers/FbrLineTax`: the invoice's own GST is a single
  percentage, so the printed figure can read lower than the filed one on such a
  supply.
- **SN017 solved.** "FED goods" and "goods on which FED is collected in *sales
  tax* mode" are different categories — the second is the Federal Excise Act's
  Second Schedule, three petroleum lines. About sixty beverages, tobaccos, oils
  and cements had been tried and refused `[0052]`. It files on `2710.1942` with
  UoM **Liter** (FBR names both KG and Liter; the rate is per litre).
- **SN021 and SN022 solved** the same way — by resolving rather than guessing.
  Cement carries four fixed amounts and no percentage; potassium chlorate's
  compound rate makes FBR demand an SRO schedule, resolved to
  `EIGHTH SCHEDULE Table 1` serial `56`.
- **SN015's SRO serial corrected** from `1` to `1(A)` — `SROItem` publishes four
  and none of them is a bare digit.
- Reference lookups are now made **once per distinct sale type per bill**, not
  once per line.

### 2026-09-14 — The first real import, and the guards it taught us

- **All three client costing sheets imported on production**, and the figures
  landed exactly as the local baseline predicted: 26 / 51 / 83 lines, nothing
  skipped, nothing ambiguous, and the worked reference line reproducing to the
  paisa. The invariant that mattered most held — the 173 balances that already
  existed carried a selling value of 159,578,674.68 before and after, so the
  backfill moved no selling figure anywhere; the increase was entirely the 12
  new items the import created.
- **Fixed on production: one item was costed at nearly twice what it sells
  for.** A stock sheet legitimately groups products by HS code, and one code
  held four different rechargeable lights — torch lights at 172/unit beside
  vanity mirrors at 746/unit. The costing sheets priced only two of them, and a
  backfill spreads one unit cost across the whole item, so 2,080 torch lights
  were costed at three times their worth. Corrected to what the declarations
  actually prove plus the standard relationship for the rest; the item now
  shows a 14.3% margin instead of −85%, and both the original import and the
  correction are visible side by side in its cost history.
- **New: the preview warns when a cost would not fit the stock it lands on.**
  The system now checks each backfill line against what the item's own selling
  value implies it should have cost, and says so when the two disagree — naming
  the figures, how much of the item the declaration actually covers, and how
  many products the stock sheet merged under that code, because that last one
  tells you the answer is to split the item rather than retype a number. Run
  against the import that caused the problem it flags 3 rows out of 110. It
  never blocks: a genuine outlier must still be importable, and the check
  assumes your selling value came from the costing convention, which is true on
  an importer's books and might not be on someone else's.
- **New: a rate above 50% is called out.** A spreadsheet cell holding `1` cannot
  be told apart from a fraction, so it reads as 100%. Two lines of a real sheet
  meant 1% income tax and got 100%, overstating that declaration's income tax by
  about 1.9M. Cost and selling value were unaffected — income tax sits outside
  both — but the same rate drives the ledger posting if that consignment is ever
  imported as new arrivals.
- **Entering a GD by hand now takes the whole GD.** It used to take exactly one
  line, and a second line under the same GD number is refused outright, so it
  could only ever record the rare single-line declaration — while a real one
  carries 24 or 26. Type the GD number once, add each line, then preview them
  together. Together matters: two lines landing on the same item have to pool
  into a single unit cost, and checking them one at a time would report each as
  though it were alone — the same arithmetic that produced the mispricing above.

### 2026-09-13 — GD import costing: what the stock actually cost

- **New: import a customs GD costing workbook.** **Purchases ▸ Import Costing**
  reads a Goods Declaration costing sheet and loads the ACTUAL LANDED COST of
  stock that is already on the books. Until now the system knew only what stock
  was worth to sell; it now knows what it cost, so margin is answerable.
- **Cost is assessed customs value plus duties** (C.Duty + ACD + RD). Sales tax,
  additional sales tax and income tax at import are computed and shown but
  deliberately excluded — they are recoverable or adjustable, not cost.
- **The selling value the sheet derives is not a markup.** It is the value at
  which the output sales tax on the eventual sale exactly absorbs the input tax
  paid at import, which at the usual 18% / 3% works out as a fixed one-sixth
  uplift. A manually typed selling value on a line always wins over the
  computed one.
- **One built-in layout reads every workbook in use.** Columns are located from
  the sheet's own heading row, so three different real layouts import with no
  setup. A rate written `0.18`, `18%` or `18` is understood as the same rate. A
  "Total" row at the end of a consignment is recognised and skipped, and every
  skip, every relocated column and every manual override is reported as a
  named warning on the preview.
- **Matching is per line, and the system never guesses.** Each line is matched
  to existing stock by GD number and HS code. Where a balance holds more than
  the consignment covers, the consignment's UNIT cost is applied to the
  balance's own quantity, and the preview says so in words. A code matching more
  than one item is reported as ambiguous and left alone.
- **Preview changes nothing; commit writes only the cost.** Selling values,
  quantities, stock movements and anything filed with FBR are untouched.
  Re-running the same file sets the same figures rather than adding them up.
- **Opening balances gained Actual cost and Margin** on **Dashboards ▸ Inventory
  ▸ Opening Balances**, editable by hand. Leaving the cost box empty keeps what
  is stored; typing 0 clears it. Margin may be negative, and Margin % shows a
  dash when an item has no selling value to measure against.
- **New in-app guide** at **Guides ▸ Import Guide**, written for whoever runs
  the import: what the workbook needs, the steps with real navigation paths, a
  glossary and the common questions.
- **A line with no match can now be brought in as new stock, if you ask for
  it.** Import Costing has an unticked "Also bring unmatched lines in as new
  stock" switch. Off (the default), an unmatched line is skipped exactly as
  before. On, each such line gets a catalog item — reusing one that already
  carries the same HS code AND name, or creating a new one alongside it when
  the name differs (the same HS code legitimately covers more than one
  product) — plus an opening balance at its own quantity, cost and selling
  value. Nothing is guessed: a line the server itself finds a real match for
  is costed onto that match instead, whatever the sheet review claimed, and a
  line matching more than one balance is still left alone.
- **A New Arrivals import now posts to the general ledger.** Two control
  accounts, **Import Clearing** (liability) and **Advance Income Tax on
  Imports** (asset), are seeded onto every chart of accounts. Committing a
  costing sheet in **new arrivals** mode writes one balanced entry per GD,
  dated the GD's own declaration date: Inventory is debited for genuinely new
  stock only, Input Tax for the sales tax + additional sales tax + Others,
  Advance Income Tax on Imports for the income tax collected at import, and
  Import Clearing carries the balancing liability. A line that only re-prices
  stock already on the books gets no inventory debit — that stock was never in
  the ledger to begin with. A **backfill** import — re-costing stock cleared
  months ago — posts nothing at all, and neither does a company with GL
  posting switched off.
- **Actual cost and margin now deplete as stock sells, and show on the
  On-Hand tab too.** Until now the landed cost only lived on the Opening
  Balances screen, as a static figure. The same weighted-average walk that
  already prices stock on hand now carries actual cost alongside selling
  value: 100 units landed at 800,000, sell 40, and the 60 left show 480,000 —
  never a fixed number. **Dashboards ▸ Inventory ▸ On-Hand** gains Actual Cost
  and Margin, on the desktop table and the mobile cards, and the movements
  history shows the actual cost behind each line — all from the one walk,
  never recomputed. Margin shows a dash rather than a false 0% when there is
  no selling value yet, the same rule the Opening Balances screen already
  follows.
- **Stock Adjustment can now correct the actual cost too**, on **Dashboards ▸
  Inventory ▸ On-Hand**. "Correct it to" gains an Actual cost box beside the
  value box; "Adjust by" gains an actual-cost change and, on a quantity
  increase, an actual unit cost — mirroring the value fields beside them
  exactly. A live margin preview shows selling less actual cost as it is
  typed. Before this, a wrong opening actual cost had no way to be fixed once
  stock had moved — only the Opening Balances screen could touch it, and only
  before anything sold.
- **A monthly costing sheet no longer overwrites new stock with old.** The
  sheet is run every month, and each month can bring NEW goods — but a matched
  line always SET the cost, so a second month's GD silently dropped whatever
  quantity it brought. Import Costing now asks, next to the file, which this
  import is: **these goods are already on the books** (a one-time backfill —
  sets the cost, quantity untouched — the default, unchanged from before) or
  **these are new arrivals** (a monthly GD — adds the quantity, cost and
  selling value to what a matched balance already holds, so the stored cost
  stays a genuine weighted average). The preview states the consequence per
  line before Commit, and both duplicate guards (the same file, the same GD
  number) still apply under either choice.
- **An imported consignment can now be viewed, and undone.** **Purchases ▸
  Consignments** lists every GD costing consignment imported into a company —
  cost, selling value, mode, whether it posted to the ledger — and expands to
  its lines: HS code, quantity, the item or balance it resolved to, and the
  disposition note explaining what happened and why. Deleting one reverses
  exactly what the commit did: a **backfill** match has its cost reset to 0.00
  (it SET the cost, so there is nothing else to restore it to); a **new
  arrivals** match has the quantity, cost and value it added subtracted back
  out; an opening balance the import created is removed, unless the item has
  since been sold, adjusted, or otherwise moved, or another consignment now
  relies on the same balance — either refuses the whole delete rather than
  leaving it half undone. Any journal entry the consignment posted is
  withdrawn. Once deleted, the same GD number can be imported again — until
  then, the "already recorded" message now says where to go to remove it.
- **An architecture review of this feature found and fixed three real
  defects, and brought the runbook back in line with what actually ships.**
  New Arrivals' Inventory debit was undercounting: a matched (cost-only) line
  is exactly where a New Arrivals GD ADDS new quantity, cost and selling
  value onto an existing balance, so its landed cost belongs in Inventory the
  same as a brand-new line's does — excluding it silently understated
  Inventory while Import Clearing still carried the full liability, wrong on
  the ordinary matched-line path from month 2 onward. Fixed to read the
  consignment's own Mode rather than disposition alone.
  **`stock.actualcost.view` existed as a permission and the frontend already
  gated on it, but no controller enforced it** — the on-hand grid, the Excel
  export and the movements drill-down all handed back actual cost and margin
  regardless of whether the caller held it; now redacted server-side (nulled,
  never zeroed, so a hidden figure is never misread as "no cost imported",
  and Margin never reads as a false 100%) across all three. And nothing
  stopped a
  second Backfill from silently overwriting a balance an earlier GD had
  already costed — already corrupted 26 real opening balances across two
  companies. The preview now warns, naming the figure that would be
  replaced, before a Backfill line would overwrite an existing actual cost,
  without blocking a deliberate re-backfill after a correction.
  `GD_IMPORT_COSTING_GUIDE.md`'s own §7 is rewritten to match — it still
  claimed the import posts nothing to the GL at all, which commit
  `077f3db` had already made false.
- **You can now see which GD is still unpaid, and settle it.** A New
  Arrivals import credits Import Clearing, but until now there was no way to
  tell which consignment's share of that balance had been paid and which
  hadn't. **Purchases ▸ Consignments** gains Credited, Settled and
  Outstanding columns and a status (Not posted / Unpaid / Part paid /
  Settled) on every row, sorts what is still owed to the top by default, can
  filter to only that, and shows a company-wide total that ties to the
  Import Clearing account balance. A "Settle" action on any row that still
  owes something records an ordinary money-out payment against it — the
  same Payments engine a purchase-bill payment already uses — and a row's
  detail lists every payment that has settled against it. Over-settling is
  refused, as is settling a Backfill consignment (it never posted a
  liability to begin with) or deleting a consignment that anything has
  already been paid against.
- **Fixed: a GL rebuild silently skipped GD consignments.** Rebuilding the
  ledger (including the one every "Enable GL" runs) re-posts invoices, bills,
  debit notes, payments and transfers, but never touched a consignment — so a
  New Arrivals GD committed while GL posting was off stayed permanently
  unposted, and rebuilding a company that already had one posted actually
  destroyed its entry without recreating it (the wipe at the top of every
  rebuild already removes a consignment's entry; only the re-post was
  missing). Rebuild now re-derives every New Arrivals consignment's Import
  Clearing entry exactly as it does the other document types. A Backfill
  consignment is still never posted, by design; a part-settled consignment
  keeps what has already been settled against it untouched; and running a
  rebuild twice leaves exactly one entry per GD, not two.
- **New: a cost history behind every item.** An item's actual cost is
  *replaced*, not accumulated — a backfill import overwrites it, a new-arrivals
  import adds to it, a hand edit replaces it, deleting a consignment reverses
  it — and until now nothing anywhere recorded what a figure had been. "The
  margin looks wrong" could only be answered by re-deriving it from the
  sheets, which is exactly what the person asking no longer trusts.
  **Dashboards ▸ Inventory ▸ On-Hand** gains a **History** button on each row
  and a **Cost History** button in the header for the whole company (use that
  one when an import went wrong but you don't yet know which item). Every
  entry states the time, the person, what did it — a GD import naming its GD,
  a line correction carrying the reason typed at the time, a consignment
  delete, an opening-balance edit or removal, a stock adjustment carrying the
  operator's own note — and all three figures before and after, with the ones
  that didn't move shown quietly so the one that did stands out. Saving
  without changing anything records nothing. Seeing it needs the same **Actual
  Cost** permission that redacts the cost columns on the grid. It starts empty
  on 13 September 2026: earlier changes were never recorded and cannot be
  reconstructed.
- **One line of a recorded GD can now be corrected in place.** Before this the
  only fix was deleting the consignment and re-importing the sheet — and a GD
  you have already paid against cannot be deleted at all, so one mistyped duty
  on one row of an 83-line sheet had nowhere to go. **Purchases ▸ Consignments
  ▸** expand the GD **▸** the pencil on a line edits its costing figures; the
  server recalculates cost and selling value itself, moves the item's stored
  figures the way that line's own mode implies (a backfill line's cost is
  re-derived from the corrected unit cost applied to the whole balance; a
  new-arrivals line's difference is applied, leaving anything that happened
  since alone), and withdraws and re-posts the GD's journal entry so Import
  Clearing carries the corrected liability — exactly one entry per GD, never
  two. Which item a line belongs to is deliberately not editable here; that is
  still a delete-and-reimport. A correction that would take an item negative,
  or drop the GD's liability below what has already been settled against it,
  is refused whole with both figures named.
- **A GD can be settled short.** Its Import Clearing liability is an estimate
  until the clearing agent's final bill arrives, and the only way to close one
  that came in under was to overstate the cash paid — which then made the bank
  balance disagree with the statement. The Settle dialog now offers **Discount
  received**, **Write back the rest** or **Other account** for the remainder:
  Import Clearing clears by the full amount, the bank is credited with the
  cash only, and the difference lands in the chosen account. The GD then reads
  Settled rather than part paid, because it is, and the over-settle guard
  counts both halves so a GD cannot be settled twice — once in cash and once
  as a write-off.
- **A GD settlement can be edited again.** It used to be view/delete-only on
  the Payments screen: the general payment form keys a saved allocation back
  to a row by invoice or bill id, and a GD line has neither, so it would have
  vanished on load and been dropped on the next save. Edit now opens the same
  Settle dialog that created it, pre-filled, with the amount capped at what
  the GD has room for *with this payment's own contribution added back* — so
  re-saving an unchanged settlement is never read as paying twice.
- **Fixed: further tax could be credited to the wrong liability.** Two control
  accounts, **Further Tax Payable** and the superseded **Advance from
  Customers**, were declared as the same internal value. On a chart carrying
  the legacy advances account, further tax collected under s.3(1A) — money
  owed to FBR — could be posted to it instead: the entry balances and the
  balance sheet is wrong, the worst shape this class of bug takes. The same
  collision also made the automatic seeder read that row as proof the company
  already had a Further Tax Payable account, so such a chart was never given
  the real one. The two are now separate, with a migration restamping any
  legacy row. **A company that filed further tax while this was wrong should
  rebuild its ledger** (Accounting ▸ rebuild) to move those amounts onto the
  correct account.
- **The Chart of Accounts can now designate the newer control accounts.** The
  Control type picker stopped at Rounding, so Discount allowed, Discount
  received, Bad debts written off, Sundry balances written back, Further Tax
  Payable, Import Clearing and Advance Income Tax on Imports could only ever
  be created by the seeder — and a chart missing one silently sent its
  postings to Suspense. All seven are now selectable when creating an account.
- **The in-app Import Guide caught up with what actually ships.** Its
  accounting section still described general-ledger posting as "planned — not
  built yet" and said no accounts payable is created for an import. Both had
  been false for days, and an operator following it would have recorded the
  liability a second time by hand. It now states plainly that a new-arrivals
  import posts and a backfill does not, that **Import Clearing IS the payable
  for an import**, and adds sections on paying a GD (including settling short)
  and on the cost history.
- **Fixed: the spreadsheet-import suite was eroding the shared item catalog.**
  Item types are installation-wide with no company of their own, so deleting a
  test company leaves them behind. The suite adopted the published HS-tariff
  placeholder for each of its four codes, renamed it to a fixture name, and
  left it that way — which then made its own "every item is new on a first
  upload" check fail on the next run, and renamed three item types that real
  companies hold stock against. It now snapshots those codes before it runs
  and restores them afterwards, and the check itself was corrected: adopting
  the tariff placeholder for a code IS the designed first-upload behaviour, so
  it now pins the property that matters — four distinct items, none of them an
  item somebody already owns. A related discovery worth knowing: an item type
  whose only company has been deleted is invisible to every screen and every
  API, because visibility is derived from the companies you can reach. Such
  orphans accumulate where nobody can see them.

### 2026-09-13 — Stock export scrolls properly, and Cost of Good Sold fills itself

- **Cost of Good Sold now carries real figures instead of an empty column.**
  Where the GD costing import has priced an item, the block states the imported
  landed cost of the opening and of what is still on hand, so the Consumed
  column is what the goods that actually sold cost. Where no costing exists it
  falls back to the arithmetic the client's own sheet uses — cost = value x rate
  / (rate + 3%) — which reproduces 110 of the 117 rows of their workbook
  exactly. Every cell stays a formula or a plain number, so an accountant can
  still type over any of them. On a live company 47 of 60 items now price
  themselves from the imported costing.
- **Fixed: the stock export locked nine columns, leaving almost nothing to
  scroll.** The sheet froze everything through Unit — about 1,430 pixels, wider
  than the window on a 1366-wide laptop — so the 23 columns to the right of it
  had a sliver to scroll through and the workbook read as broken. Only the
  header rows are frozen now, so they stay put while scrolling down and the
  whole sheet scrolls across.

- **Fixed: the stock export locked nine columns, leaving almost nothing to
  scroll.** The sheet froze everything through Unit — about 1,430 pixels, wider
  than the window on a 1366-wide laptop — so the 23 columns to the right of it
  had a sliver to scroll through and the workbook read as broken. Only the
  header rows are frozen now, so they stay put while scrolling down and the
  whole sheet scrolls across.

### 2026-09-12 — The stock export is now the customs-lot stock sheet

- **Stock dashboard Excel export rebuilt to the client's own layout.** The
  workbook now IS the customs-lot stock sheet the importer clients keep by hand
  — the same shape the opening-stock import reads — instead of a separate design
  they had to re-key. One row per item across three blocks: **Opening** (Qty /
  Exl / Rate / S.Tax), **Consumed**, **Balance**, plus the **Cost of Good Sold**
  band and the identity columns (Claim Month, GDs No, GD Date, Items, Sub cat,
  4- and 8-digit HS code, Price, Unit). Verified cell-for-cell against a real
  client workbook: headings, merged band labels, row heights and all 32 column
  widths are identical.
- **The figures still cannot disagree with the screen.** Balance is the live
  weighted-average position written as a value, never `=Opening − Consumed` —
  stock valuation clamps an emptied bin to zero, so the subtraction can
  legitimately differ from the walk. Opening folds in purchases since, which is
  what keeps the sheet's own arithmetic true for a company that buys as well as
  imports. Columns the dashboard does not report (Price, S.Tax, the 4-digit
  code, the whole Cost of Good Sold block) are live formulas, so the sheet
  recomputes as an accountant edits it.
- **Cost of Good Sold is left to be filled in.** Its opening Excluding column is
  empty for the accountant to key; sales tax, VAT and the consumed and balance
  blocks follow by formula the moment they do. Those formulas use each row's own
  tax rate, so a 25% line is not quietly costed at 18%.
- **GDs No and GD Date are stated only where an item's customs lots agree on one
  declaration.** An item held across several GDs, or bought on purchase bills,
  leaves them blank rather than attributing the whole position to one
  declaration. Claim Month and Sub cat stay blank — the system records neither.
- **Provenance moved to a Summary sheet** (company, period, headline totals, the
  filters and scope applied, and what the operator has to fill in), so the data
  sheet can be the client's layout exactly while the export can still admit when
  it was filtered or truncated.
- **Fixed:** a long unit description ("Numbers, pieces, units") was cut off in
  the Unit column; Items, GDs No and Unit now wrap instead of clipping.
- **Changed:** the export no longer nests each item's movement history, so it no
  longer needs the Movements ▸ View permission — "Export stock dashboard" alone
  is the whole gate. Movement history remains on the Stock Movements page.
- Suites: `scripts/stock_export_harness` (255 offline layout checks) and
  `scripts/test_stock_export_excel.py` (39 live checks).

### 2026-09-12 — Billing the last of a fractional bin

- **"Bill all" on a standalone bill line.** Stock on a whole-unit item can be
  fractional (an import or an adjustment left 331.9597 Pcs worth 317,028.67),
  and the operator who wanted to invoice the whole of it could not: the amount
  rounded to 332, which the oversell guard refused, and 331 stranded value in
  the bin. Typing the stock's full value, or pressing **Bill all** next to the
  on-hand figure, now bills the whole bin as whole units (332 Pcs) at the
  rate that makes the line exactly the bin's value. The missing fraction is
  settled in the stock ledger as a zero-cost rounding adjustment recorded
  with the sale, so the bin ends at zero quantity and zero value; a fraction
  on a whole-unit item is still refused.
- The stock dashboard shows the on-hand figure as it is (up to 4 decimals)
  instead of rounding 331.9597 to 332.

### 2026-09-11 — Stock hard-block is opt-in only; the bill modal stops hiding save errors

- **Switching a company to Inventory V2 no longer silently turns on the hard
  stock block.** The oversell hard-block (`StockGuardHardBlock`) is now enabled
  only when the operator ticks it on the company form and saves — changing the
  inventory tracking version leaves it exactly as the operator set it. A V2
  switch had been auto-enabling it, which stranded a company whose items sat at
  zero recorded stock: every bill for such an item was refused with
  "Insufficient stock to issue this bill". Company creation already defaults the
  block off, and a company update only changes it from the form's checkbox.
- **The Create/Edit Bill modal now scrolls its error into view.** The error
  banner sits at the top of a scrollable modal body, so a failed save (e.g. the
  stock block above) rendered off-screen while the operator was scrolled down at
  the Save button — the click looked like it did nothing. The banner now scrolls
  into view on any save failure, on the challan-billed, standalone and edit forms.

### 2026-09-11 — Login to ERP button on the landing page; fourth production line documented

- **Landing page: "Login to ERP" button** in the navigation bar and in the hero,
  linking straight to the ERP login screen, so operators no longer type `/admin`
  into the address bar. The footer "Client Portal Login" link stays.
- The repository now carries a fourth production branch, `TraderFbrInvoicingSystem`
  (its own MonsterASP site and `deploy-trader.yml`). On this branch only the
  documentation changed: the branch policy in `docs/ENVIRONMENTS.md` and `CLAUDE.md`,
  the README deployment table, the local branch-to-database map and the
  production-access template now list the new line. No functional change here.

### 2026-09-10 — An FBR token the server cannot read is no longer erased

- **Losing the encryption key no longer loses the token.** The FBR bearer
  token is encrypted at rest with a key ring kept in `data/keys/`. If that
  key ring is ever replaced — a redeploy that wipes the folder, or a second
  server process started with its own keys — the stored token can no longer
  be read, and until now the very next save of the company (which every new
  bill performs to advance the invoice number) wrote the unreadable value
  back as *nothing*. The token was gone for good, silently, and the operator
  only found out when the next filing failed. The encrypted value now stays
  in the database untouched until someone deliberately replaces it.
- **What the operator sees is unchanged.** While the token cannot be read the
  company shows *no FBR token*, filings are refused with the usual "token not
  configured" message, and re-entering the token on the Company form (the
  `companies.manage.fbrtoken` permission) replaces the old value. Clearing
  the field still clears it. The difference is that restoring the original
  key ring now brings the original token back, because it was never
  destroyed.
- **Pinned by** `scripts/test_fbr_token_unreadable_survives_save.py`, which
  plants an undecryptable payload on an ephemeral company and proves an
  unrelated edit and a new bill leave it byte-for-byte intact, while an
  explicit re-entry and an explicit clear still take effect.

### 2026-09-11 — Print templates: withholding tax on every design, one picker, filters that stay

- **Every Bill, Sales Tax Invoice, Purchase Bill, Credit Note and Debit Note
  starter and built-in default now prints withholding income tax (s.153).**
  Two lines under the grand total — the tax withheld with its rate, and the
  net payable — shown only on documents where withholding applies. Not one of
  the 77 shipped designs did this before, and a buyer who withholds 4.5% got a
  document whose only total was the gross.
- **Existing templates get the same lines in one click.** The Print Templates
  screen shows what a company's templates still lack — withholding lines, a
  signature block — and adds them to every affected template at once, or one
  template at a time from its card. Nothing else in a template changes.
- **The built-in Sales Tax Invoice default is the equal-width party layout**
  (supplier and buyer boxes always 50/50 and the same height), with the
  withholding lines and a stamp slot in its signature block.
- **One template, no picker.** A document screen with a single template used to
  offer two identical choices ("Default — X" and "X ★"). The picker now appears
  only when there are two or more templates, lists each once, stars the default,
  and picking the starred one means "follow the default".
- **The Print Templates screen keeps its filters** across an edit round trip and
  a company switch, shows per-type counts in the type filter, groups the cards
  by document type, and marks the template you just edited.

### 2026-09-10 — Every company can print, from day one

- **A new company is created with a default Challan, Bill and Tax Invoice
  print template**, so its first document prints and the operator has a
  design to edit rather than an empty Print Templates page.
- **A company (or division) with no saved template prints through the
  built-in design instead of a disabled button.** All three live tenants had
  only a Tax Invoice template, so Bill / Bill PDF were greyed out on the Bills
  screen and the bulk download skipped every bill. The built-in Bill carries the
  FBR block, so a filed bill prints with its IRN and QR code.
- **"Check with FBR" on the Common Client editor too.**
- **An NTN like `A113680-1` now files correctly, as `A113680`.** FBR's NTN is
  seven characters and a leading letter is one of them; only the check digit
  is dropped. The old sanitiser kept digits only, which turned it into a
  different, unknown number and every such buyer's bill into `[0205]`. The
  CNIC field is available (optional) for every registration type.

### 2026-09-10 — An item type with no sale type can be filed

- **"Sale Type is required" no longer blocks a bill.** The HS tariff import
  creates item types with no sale type, and nothing asks for one when such an
  item is adopted and billed — so every real item on a live tenant's bills
  carried none, Validate refused every invoice, and the Bills / Invoices edit
  forms showed a blank item-type picker (the scenario filter dropped the bill's
  own item). An empty sale type now files as the company's default sale type
  (standard rate unless Company settings say otherwise), on the server and in
  all three bill forms alike.
- **"Pcs" reaches FBR as "Numbers, pieces, units".** The unit on a filing is
  resolved against the HS code's own valid units first, recognising common
  local spellings (Pcs, Kgs, Mtr, Ltr, Doz …). FBR's catalog also lists "Pcs"
  as a unit of its own, so an exact match sent it and FBR answered `[0099]`.
- **A buyer no longer needs an STRN to be FBR-ready.** The FBR buyer block
  carries NTN/CNIC, name, province, address and registration type — no STRN —
  so challans stopped parking in "Setup Required" over it. A Registered buyer
  needs an NTN or CNIC; an Unregistered buyer needs neither. The Client and
  Common Client forms mark STRN optional, and an NTN typed without its dash
  is accepted (FBR receives the 7 digits either way).
- **Client forms ask only for what FBR needs.** Name, registration type,
  province, and an NTN for a registered buyer are mandatory on an FBR company;
  STRN, an unregistered buyer's CNIC, address, phone, email and sites are
  optional (FBR accepted an unregistered buyer without a CNIC and a buyer
  without an address in the sandbox). The Common Client editor applies the same
  minimum, and only when one of its member companies files with FBR.
- **The sandbox scenario follows the buyer.** A bill that named no scenario
  always went out as SN001, so every bill for an Unregistered buyer was refused
  `[0205]`. It now defaults to SN002 for an unregistered buyer, SN001 otherwise.
- **"Check with FBR" on the client form** asks FBR whether the typed NTN/CNIC
  is Registered or Unregistered and sets the registration type from the answer
  — two live buyers recorded as Registered turned out to be Unregistered at
  FBR, which is what `[0205]` had been saying.

### 2026-09-10 — One client list, with the shared clients in it

- **The Common Clients panel above the table is gone; the table carries
  everything.** Shared clients used to be hidden from the per-company list and
  shown only as cards with no per-company figures, so a shared customer's
  invoices, A/R and WHT for the selected company were visible nowhere. Every
  client of the company is now one row: shared rows carry a **Common** badge and
  name the other companies (within the operator's access) that share them, and
  their pencil opens the propagating Common Client form, so there is still one
  edit path. Chips filter the list to All / Common / only this company. The
  header counts all clients. The Suppliers page got the identical treatment:
  panel gone, badged cards naming the sharing companies, the same chips.

### 2026-09-09 — The branch decides which local database you are on

- **Three production installations, three local databases, and no connection
  string to edit.** `master`, `customize-solution-for-other` and
  `feat/importer-ledger-receipts` are three separately hosted systems; each now
  has a restored local copy of its own production database
  (`MyApp_Master_Local`, `MyApp_Customize_Local`, `MyApp_Importer_Local`), and
  `Helpers/LocalDevDatabase.cs` picks the right one by reading the checked-out
  branch at startup. Checking out a branch is the entire switch. The map lives
  in the tracked, secret-free `local.databases.json`; a per-machine
  `local.databases.local.json` overrides it, and an explicit
  `ConnectionStrings__DefaultConnection` still wins for test runs.
- **A local run can no longer point at a production server.**
  `Helpers/DevelopmentSqlGuard.cs` refuses to start a Development process whose
  SQL host is not this machine — an allowlist, not a blocklist, so an
  unrecognised host fails closed. Production deploys are untouched (the guard
  and the branch map are both Development-only, and the map additionally needs a
  `.git` directory, so a published site sees neither).
- **The standard is written down.** `docs/ENVIRONMENTS.md` covers the branch
  policy, the branch-to-database map, how to restore a fresh production backup,
  and the read-only rules for production SQL access;
  `production.databases.example.json` is the template for those credentials when
  they arrive. `CLAUDE.md` now opens with the environment rules, including that
  the three production lines are never merged into one another.

### 2026-09-09 — Bulk invoice download, consolidated print, and portal filters

- **Every invoice in a date range can now be downloaded at once**, from the
  Invoices and Bills tabs and from a customer's own portal link. Two outputs:
  a **ZIP of one PDF per invoice**, or a **consolidated PDF** with every invoice
  in sequence, each starting on its own page and keeping its own layout,
  signature and totals. Before this, a month-end pack of 40 invoices meant
  opening and saving 40 documents by hand.
- **One implementation serves both.** The office screen and the public portal
  call the same service and the same renderer; the only thing that differs is
  how the server works out which invoices the caller is allowed to see. So a
  customer's copy of an invoice is the same document the office would print,
  and there is no second code path to keep in step.
- **A customer can only ever reach their own invoices.** The portal request
  carries a date range and nothing else — no client, company or template
  identifier exists on it to tamper with — and the scope comes from the link's
  own token. The office side asserts company access twice and refuses a template
  belonging to another company outright, since a template carries its company's
  letterhead and stamp.
- **A page break no longer cuts a line item in half.** On an invoice long enough
  to need a second page, the PDF was sliced at a fixed height: a row landed half
  at the foot of one page and half at the top of the next, readable on neither.
  Page breaks now fall in the gap between rows. This was never fixable in a
  template — the PDF is a picture of the whole document, so the templates' own
  page-break rules had no effect on it — and fixing the renderer instead means
  every template gets it, including ones operators built themselves, and
  single-invoice downloads too.
- **A batch is capped at 200 invoices**, and a run that hits the cap says how
  many matched so it can never be mistaken for a complete set. Rendering shows
  progress, can be cancelled, and reports any document it could not produce
  rather than failing the whole batch.
- **The Customer Portal management screen has filters**: company, client, status
  and search, with the client list narrowing to the chosen company. Filters live
  in the address bar, so a filtered view is a link and browser Back behaves.
- Suites: `python scripts/test_invoice_bulk.py` — **39 checks**, run through both
  callers — and `node scripts/test_pdf_page_cuts.mjs` — **10 checks**.

### 2026-09-05 — Withholding tax can be printed on a bill or tax invoice

- **WHT rate, WHT amount and the total after WHT are now merge fields** on both
  the Bill and the Sales Tax Invoice templates. The Sales Tax Invoice had never
  carried the figures at all, so a template could not show a deduction the
  invoice had already recorded.
- The rate keeps its decimals — 0.1%, 0.5% and 2.5% print as themselves. The
  whole-rupee formatter would have shown them as 0%, 1% and 3%.
- Where no withholding applies the amount is zero and the total after WHT
  equals the grand total, so a template can print the row unconditionally or
  hide it with the new conditional.

### 2026-09-02 — Unit price and quantity accept 12 decimal places

- **Unit price and quantity now take up to 12 decimals everywhere they are typed** — sales invoice, standalone bill, purchase bill, purchase debit note, sales quote, sales order, delivery challan, PO import, stock opening balance and adjustment, and non-inventory default prices. Entering a back-computed rate such as `39,400 / 12 = 3283.333333333333` no longer shows "Please enter a valid value. The two nearest valid values are 3283.33 and 3283.34", and no longer gets silently rounded to two decimals when saved.
- **Money totals stay at 2 decimals on purpose.** Line total, subtotal, GST, withholding, grand total, payments and journal lines are currency, so `12 x 3283.333333333333` still books as exactly `Rs 39,400.00`. The extra precision lives on the rate, not on the money.
- **Quantities on integer-only units are unchanged** — a unit whose "allows decimal quantity" flag is off (Pcs, SET, Pair) still accepts whole numbers only.
- Displays keep it readable: a price shows the decimals it actually has, so `250.00` still reads `250.00` while `3283.333333333333` reads in full. Print templates gain a `{{fmtPrice this.unitPrice}}` merge field for unit-price cells that should keep the typed precision; existing templates are untouched.
- What FBR receives is deliberately unchanged: PRAL is not sent a unit price at all, and the quantity is still transmitted at the 4 decimals it has always accepted.

### 2026-08-31 — Fix: billing an item whose name already exists in another case

- **Creating a bill no longer fails when a line's item name already exists in the catalog under different capitalisation.** Typing "Steel Pipe" where the catalog holds "STEEL PIPE" — or a name that was stored with a trailing space — used to make the save fail outright. The item catalog is deliberately case-insensitive (one entry per item, keeping the spelling it was first saved with), but the bill's own "is this name new?" check was case-sensitive, so it tried to add a second copy of the same item and the save was rejected.
- **The message it produced pointed at the wrong thing.** The failure surfaced as "Could not allocate a unique invoice number", after several silent retries, sending anyone investigating towards bill numbering instead of the item name. Both bill paths were affected — with and without a delivery challan. Delivery challans themselves already handled this correctly.
- Registering item names now goes through a single shared component used by the bill and challan screens, so they cannot drift apart on this again.

### 2026-08-31 — Accounting Reports: tax, control checks and management summaries

- **Tax Summary, Output Tax, Input Tax, Tax Transaction Detail, Tax by Customer and Tax by Supplier.** All of them read the Output Tax and Input Tax accounts in the ledger rather than adding up GST on invoices — so tax paid on an expense, and any adjustment an accountant journalled, are included, and the tax reports always agree with the Balance Sheet.
- **Sales tax and withholding tax are reported separately and never netted.** They are different taxes — sales tax on the goods, withholding income tax deducted at source — and a single combined figure would be neither the position you file nor the one you reclaim.
- **Journal Register** — every journal entry with its source, line count, amount and balance check, filterable to manual journals only.
- **Posting Exceptions** replaces the "unposted transactions" report this system cannot have (documents post immediately; there is no draft state). It checks the three things that actually make the accounts wrong — postings that fell into Suspense, documents with no ledger entry, and unbalanced entries — and each row says what to do. When nothing is wrong it says so explicitly.
- **Revenue Summary and Expense Summary** — the Profit & Loss figures ordered by size instead of laid out as a statement, tying exactly to it.
- **Monthly Sales, Monthly Purchases, Monthly Expenses** and a **Cash Flow Summary** that reads like a bank statement by month: each month opens where the last closed, and the closing figure matches Cash & Bank Summary. Labelled as a cash-movement summary, not a statutory statement of cash flows, since the accounts carry no operating/investing/financing classification.
- **Gross Profit, Monthly Profit and Customer Profitability** are listed as Blocked with the reason on the card: a sale does not yet relieve inventory, so there is no cost of sales to compare against.
- Every report in the module now has Excel, Print and PDF, standard filters, and drill-down where it makes sense.

### 2026-08-31 — Accounting Reports: sales and purchase registers

- **Sales Invoice Register and Purchase Bill Register** — every document with subtotal, tax, withholding, grand total, paid, outstanding and payment status, filterable by customer/supplier, tax and status, with a breakdown by status.
- **Twelve groupings** off the same documents: sales and purchases by customer/supplier, item, item type, account, date, month and tax. **by Account reads the general ledger**, so it agrees with the Profit & Loss instead of re-deriving which account a line should have hit.
- **Sales / Purchase Payment Status** — paid, part-paid, unpaid and overdue at a glance, tied exactly to the register.
- **Credit & Debit Notes** report for sales returns and adjustments. Notes are kept out of the invoice register, so its total keeps meaning "what we sold".
- **The register explains itself against the aging report.** A register nets overpaid documents; aging excludes them. Where that happens the register shows an *Overpaid* total so outstanding plus overpaid visibly equals the aging figure.
- Status and payment figures come from `PaymentStatusCalculator` and the documents' own stored totals, so a register row can never disagree with the invoice it reports on.
- Still no Discount column anywhere: the model stores no discount on a document or its lines, and an invented one would be worse than none.

### 2026-08-31 — Accounting Reports: Balance Sheet, Profit & Loss and the General Ledger

- **A real Balance Sheet.** Assets, liabilities and equity as at a date, laid out as a proper statement — indented groups, subtotals at every level, totals in bold — with the same date one year earlier beside it and the change. Until now the product only had the Chart of Accounts split into two statement sections with all-time balances; there was no statement, no period and no comparative.
- **A real Profit & Loss** for a period, against the period immediately before it of the same length. Income shows positive, a Gross Profit line appears where a Cost of Sales group actually has activity, and Net Profit ties exactly to the Trial Balance.
- **The Balance Sheet states whether it balances.** A green *Assets = Liabilities + Equity* confirmation at the top, or a red banner naming the difference. Equity carries a **Current-Year Earnings** line — the profit that would otherwise be stranded in the income and expense accounts — using the same rule the Chart of Accounts already applies, so the two can never disagree.
- **General Ledger** — every posting, chronological, across all accounts or one, with the document and party behind each line. Scope it to a single account and a running balance appears; across mixed accounts it does not, because that total would be meaningless. The report checks that debits equal credits and says so if they ever do not.
- **Account Balance Summary** — opening, movement and closing per account, filterable by group and by account type, built on the Trial Balance so the two cannot drift apart.
- **Trial Balance** now also available as a full report with the shared header, Print, PDF and Excel.
- Click any account on a statement to open its ledger. Statements print as their hierarchy rather than as a generic grid.
- If a company tracks stock, the Profit & Loss says on its face that a sale does not yet relieve inventory, so the profit shown is before cost of sales.

### 2026-08-31 — Accounting Reports: customers and suppliers

- **Customer Ledger and Supplier Ledger.** Every transaction on a party's account in date order with a running balance — invoices, credit and debit notes, receipts, payments, advances and journal entries. Set Period to **All Periods** and the ledger answers "how did this balance arise?" from the very first entry. Pick one party, or leave it empty to see everyone in one stream.
- **Customer Statement and Supplier Statement** — the same figures laid out to send out: your letterhead, the customer's name and address, the period, the transactions, **Amount Due** in its own panel, and an age breakdown of the balance at the foot. Print or PDF.
- **Customer / Supplier Balance Summary** — one line per party: opening, invoiced, received, owed, open documents and status. Click a party to open their ledger.
- **AR / AP Aging, upgraded** — now proper reports with filters, an as-of date taken from the period end, and a drill-down: click a customer to see the individual invoices making up their balance. A past as-of date now re-derives what was actually settled by then instead of using today's paid figures.
- **Outstanding Invoices / Outstanding Bills** — the unpaid documents, oldest debt first, each with an age bucket and days overdue, plus a by-party breakdown.
- **Customer Sales / Supplier Purchases** — document-and-item detail of what each party bought or supplied, with a by-item-type breakdown. Also serves Sales by Customer and Purchases by Supplier.
- **Money you owe reads positive.** A payable is a credit balance in the accounts, which would print as a minus; the supplier reports flip the balance so "we owe 50,000" shows as 50,000.
- **Imported data is handled honestly.** A company migrated from another system has ledger entries that were never attributed to individual customers, so the party reports build from the documents instead and say so in a note. The figures reconcile to the aging report either way.
- **Where two reports differ, they explain themselves.** The Balance Summary states, with the exact figure, when its total differs from the Aging total — aging counts only open documents, while the summary is the full position including credit notes and parties in credit.
- **Supplier Sales** is listed as Blocked with the reason on the card: a sales invoice is always raised to a Client, so suppliers are purchase-side only.
- One reporting index added (`JournalLines(PartyType, PartyId)`); no table or column changes.

### 2026-08-31 — Accounting Reports: an organised reporting section, and the Company Expense Report

- **Reports → Accounting Reports is now a proper section, not a three-tab screen.** Reports are grouped into ten categories — Expenses, Cash & Bank, Financial Statements, Customers, Suppliers, Sales, Purchases, Taxes, Accounting Control, Management — with a "Start here" row for the ones most people open. Reports not built yet are listed and marked **Soon** rather than hidden, so you can see the shape of the module.
- **Company Expense Report** — the answer to "where did the money go?". Every expense in a period with payee, expense account, payment account, tax and reference; totals for Total Expenses / Total Tax / Total Paid / Transactions; and two breakdowns (by Account, by Payee) with a share bar. Click any breakdown line to see the transactions behind it, then open the original payment or bill.
- **Eight more expense views** off the same figures: Expense Detail, by Account, by Payee, by Category, by Date, Monthly, by Payment Account, by Tax.
- **Cash & Bank (10 reports):** Cash & Bank Summary (opening → receipts → payments → closing → uncleared cheques per account), Cash Book, Bank Book with a running balance, Receipt and Payment Registers, Receipts/Payments by Account, Cheques in Hand, Cheques Issued (post-dated flagged, days-to-due, past-due total) and Unallocated Payments (advances nothing has absorbed yet, oldest first).
- **The dashboard is now a starting point.** Cash & Bank, Receipts, Payments, Net cash flow, Receivables, Payables, Net position, Expenses and both cheque cards open the matching report, carrying the period the card was showing so the figures match. Recent receipt/payment rows open the document.
- **Every report is filtered the same way:** Period (Today, This Week, This Month, Last Month, This Quarter, This Year, Last Year, Custom, **All Periods**), plus Branch, Expense account, Category, Payee type, Payee, Payment account, Tax, Status and Search where they make sense. Applied filters show as chips, print on the report, and live in the address bar so a view can be bookmarked or shared.
- **Excel, Print and PDF on every report.** Excel exports the whole filtered set — not just the page on screen — with the company name, period, filters and totals on the sheet.
- **Expenses are read from the general ledger, not the payments table**, so an expense that arrived via a purchase bill or a manual journal is included. The report total equals the Trial Balance's expense-account debits, and a Cash/Bank Book's closing balance equals that account's Chart of Accounts balance — the reports read the same ledger rather than recalculating it.
- **Honest about what isn't there.** Gross Profit and Customer Profitability are listed as **Blocked**, with the reason on the card: sales record revenue but nothing yet relieves inventory, so there is no cost of sales to compare against. Suppliers remain purchase-side only, so there is no "Supplier Sales" report.
- Accounting guide gains an **Accounting Reports** chapter: how to read any report, the filters, the Company Expense Report end to end, Cash & Bank, the registers, cheques, exporting, and dashboard drill-down.
- New permission `accounting.reports.export` gates Excel download; it is granted automatically to every role that already had `accounting.reports.view`, so nobody loses access. Two reporting indexes added (`Payments(CompanyId, Direction, Date)`, `PaymentAllocations(Kind, AccountId)`); no table or column changes.

### 2026-08-31 — Record any payment or receipt, without knowing accounting

- **You can now record an ordinary expense.** Until today the only way to enter "paid the electricity bill" was to invent a purchase bill or write a journal entry. Accounting → Payments → **Record Payment** now asks two plain questions — *who are you paying?* and *what is this payment for?* — and writes the accounting itself. Receipts work the same way.
- **Pay or be paid by anyone.** The payee can be a **Client**, a **Supplier**, or **Someone else** (a landlord, a courier, an employee) whose name you simply type — nothing is added to your master data. Paying a supplier for a one-off cost with no bill is now a single document instead of two.
- **Three things a payment can be for:** settle their unpaid invoices/bills (as before), **an expense or other income**, or an **advance / on account**.
- **Advances are finally real.** Money paid to a supplier before their bill, or taken from a customer before you invoice them, now sits against that party's balance and is absorbed when the document arrives. Previously such amounts disappeared into a Suspense account and never showed on the party's ledger.
- **Recoverable tax on an expense.** Enter the amount as it appears on the bill and a Tax %; the form shows the split before you save, the expense records net of tax, and the tax goes to Input Sales Tax (or Output Sales Tax on money in).
- **Spending shows up in the supplier's ledger.** An expense paid to a known supplier is now tagged to them instead of being left unattributed.
- **Every account dropdown shows which group an account belongs to**, and searching matches the group name too — so two similarly-named accounts are easy to tell apart.
- **Chart of Accounts ships more of what a business actually needs**: Electricity, Internet, Telephone, Office supplies, Travel & conveyance, Repairs & maintenance, Marketing & advertising, Professional fees, plus Owner's capital, Owner drawings, Service revenue, Other income, Prepaid expenses and Loans payable.
- **New in-app Accounting Guide** (Accounting → **Accounting Guide**) — written for business owners, not accountants: how to set a company up, when to use Receipts vs Payments, what each document does to your accounts, ten worked examples, and how to trace any figure back to the transaction behind it.
- Wrong entries are now refused with a readable reason instead of being quietly posted: no payee, no payment account, no expense account, zero or negative amounts, tax larger than the line, tax on a line that settles a document, an advance with no party, and posting an expense straight at a system-maintained account.

### 2026-08-29 — Printed documents: signature at the foot of every page, and no more filler rows

- **The signature block now prints at the bottom of every page.** Before, it only appeared on the last page of a document, part-way up — so a two-page invoice had no signature line at all on page 1, and a long one had none on pages 1 and 2. Every document type is covered: bill, tax invoice, delivery challan, sales quote, sales order, credit and debit note, purchase bill, goods receipt, and the receipt, payment, transfer, journal and withholding-tax vouchers.
- **The empty rows after the last line item are gone.** Item tables were padded out to a fixed row count (18, 20, 22 rows depending on the template), so a three-line invoice printed with seventeen blank ruled rows under it. Tables now print exactly the lines the document has, and the signature is still held at the foot of the page.
- **Line items can never run underneath the signature.** Each page reserves exactly the room the signature block needs — measured from the block itself, so it is right whether or not your company has a stamp image on it.
- **Column headings now repeat on continuation pages.** Some templates dropped the table header on page 2; a multi-page document keeps its headings throughout.
- Totals, amount in words and the FBR digital-invoice panel still print once, after the items, exactly as before — only the signature repeats. Existing template designs, fonts, colours, logos and stamps are unchanged, and the fix applies to templates you have already saved as well as to every starter design, so anything created from now on behaves the same way.
- Also applies to **Export PDF**, not just Print.

### 2026-08-29 — Customer Portal: choose the document, and a redesigned customer view

- **Pick which document customers download.** When you create a portal you now choose the **Bill** or the **Tax Invoice**, and the portal always uses that one. Only documents your company actually has a template for can be selected — the rest are shown greyed out so it's obvious what's missing. You can change the choice on an existing portal at any time from the list, and the customer's link stays the same.
- **Fixes a case where Print and PDF never appeared.** The portal previously looked only for a Bill template, so a company that had set up a Tax Invoice template got no download buttons and no explanation. It now uses whichever document you chose, with the matching data behind it.
- **The customer-facing page has been redesigned.** It leads with the one figure that matters — the amount outstanding — with supporting totals beside it, status filters that show how many invoices sit in each state, and amounts set in aligned figures so columns read like a statement. Overdue invoices are called out, the company's details stay pinned at the foot of the page while the invoice list scrolls, and the whole thing is built for phones, tablets and large screens alike.
- **Only the invoice list scrolls now.** The header, the summary figures, the status filters, the pager and the company footer all stay put; the list itself scrolls inside its own panel — with its column headings pinned — and shows no scrollbar at all when everything fits. The summary was reworked from a block of cards into a single compact strip, so a laptop screen now shows around ten invoices at once instead of one or two.
- **Choose how many invoices to show.** A rows-per-page control on the pager offers 10, 20, 50, 100 or 200, and the pager reads "1–20 of 137" so it is always clear where you are in the list.

### 2026-08-29 — Uploaded files are private by default

- **Closed a hole in the public file server.** The app served the whole `data/` folder over the web and blocked one sub-folder by name, which left several things readable by anyone who guessed the address — archived customer PO documents (numbered `archive-1`, `archive-2`, …), each company's branded Excel workbook, and the PDFs behind PO import and parser feedback.
- Only the four folders a browser genuinely has to load are public now: company logos, stamps/signatures, quote line photos, and avatars. Everything else under `data/` — today's folders and any added later — is unreachable over the web and stays available only through the app's normal, permission-checked screens.
- Nothing changes for users: logos, stamps and photos still appear on screen and on printed documents, Excel export and PO import work exactly as before, and attachments continue to download through the app.

### 2026-08-28 — Customer Portal: give a client a private link to their own invoices

- **Create a public portal for any client** from *Configuration → Customer Portal*. Pick the company and the client, and the system generates one secret link. Copy it, open it, disable it, or revoke it for good — one live link per client, and the screen tells you plainly that anyone holding the link can see that client's invoices.
- **Your customer needs no login.** The link opens a clean, branded page showing your company name and logo, their name, and their invoices — total, paid, outstanding, and a card for anything they've overpaid. They can filter by Unpaid / Partially Paid / Overdue / Paid / Overpaid, search by invoice number, filter by date, open any invoice in full, and print or download it as a PDF using **your** configured invoice template. Works on a phone.
- **They only ever see their own.** The link decides which customer's invoices load — the company and client are resolved on the server from the link itself, so no amount of editing the address bar reaches another customer's documents. Disabling a link cuts access instantly; re-enabling restores the same link; revoking kills it permanently.
- **Overpayments are finally visible.** If a customer has paid more than an invoice ended up being worth, the portal shows the credit. The internal Bills list still reports that as simply "Paid" with a zero balance.
- Print and PDF are hidden automatically for a company with no invoice template, rather than offering a button that can only fail. Excel download is not in this first version.

### 2026-08-28 — Copy any document, or turn it into the next one

- **Copy is now on every Sales Quote, Sales Order, Delivery Challan, Bill, Purchase Bill and Goods Receipt** — on the cards and, where the screen has a table view, on the row too. One dialog asks what to copy it as, what to bring across, and the date; the new document number is always allocated by the system.
- **Copy as the same kind of document, or into the next one in the flow.** Supported conversions: Quote → Order, Order → Challan, Order → Bill, Purchase Bill → Goods Receipt, and Goods Receipt → Purchase Bill. Conversions that don't make business sense aren't offered — a challan still becomes a bill through the billing flow, so nothing can be billed twice.
- **The original is never touched.** Lines, quantities, prices, tax settings, party and division come across; the identity of the source does not — new number, today's date, fresh status, no payments, no FBR submission, no supplier IRN. Anything deliberately dropped or adjusted is reported back (a rounded goods-receipt quantity, a blanked supplier invoice number, a receipt copied to a bill with no prices yet).
- **Copies remember where they came from**, and attachments can come along — each file is duplicated, so deleting one copy never removes the other's.
- **Your permissions decide what you can copy into.** A destination you can't create is shown greyed out with the reason, and the server enforces the same rule.

### 2026-08-28 — Bills can be dated in the future

- **Raise a bill ahead of its billing date.** Both create paths — *from a challan* and *standalone (without a challan)* — now accept a future **Bill Date**, so you can cut a 1-September bill in late August. Editing a bill's date to a future day works too. The date you pick is the date that is stored and printed; nothing is silently moved to today.
- **FBR submission is unchanged.** FBR rule **[0043]** still refuses a future-dated invoice, so a bill dated ahead simply can't be validated/submitted until its date arrives — you'll get the same clear *"Invoice date cannot be in the future. [FBR 0043]"* message at submit time instead of at create time. Companies with FBR off are unaffected.

### 2026-08-11 — Product photos on Sales Quote lines (and on the printed quote)

- **Attach a photo to any Sales Quote line.** Each line in the quote form has a photo slot — click it to pick a file, drag an image onto it, or paste one with `Ctrl+V`. Filled slots show a thumbnail with a small ✕ to clear it, and clicking replaces it. Phone photos are shrunk in the browser before upload (long edge 1200px), so a 4 MB snap uploads in a fraction of a second and still prints sharp. *Repeat last* copies the photo along with the rest of the line. Works the same on phone, tablet and desktop.
- **Photos print on the quote.** The printed quote (and its PDF) gains an **Image** column: every photo is drawn inside an identical fixed box, so tall, wide or huge source images all sit level and never stretch a row or crop the product. The column appears **only** when a quote actually has photos — a photo-free quote prints exactly as before. Lines without a photo simply leave the cell empty.
- **Available in every quote design.** All 15 Sales Quote starter designs and the existing default quote templates carry the column, with new merge fields (`{{this.imagePath}}`, `{{#if hasLineImages}}`) listed in the template editor's sidebar for custom layouts.
- **Photos are per-quote and tidy up after themselves.** Replacing or clearing a line's photo — or deleting the quote — removes the stored file. Uploads are validated (JPG/PNG/WebP/GIF, 5 MB cap, real image contents), scoped to the company that uploaded them, and a quote can never be saved pointing at another company's photo or an outside web address.

### 2026-08-11 — Per-invoice print grouping + Sales Order → challan → bill flow fixes

- **Choose how each document prints its lines — grouped by item type or individual.** Every bill now carries an independent print-grouping choice for its **Bill** print and its **Tax Invoice** print: *Individual* (the default) prints each line with its own quantity and real description; *Grouped* collapses lines that share an item type into one summed row labelled by the item type. The choice is saved per invoice, applies to print **and** PDF, appears whenever you edit a bill (even single-line), and the two documents are independent (grouping the Tax Invoice never changes the Bill). For **FBR-off** companies the Invoices tab is now **grouping-choice-only** — item type/quantity stay read-only there (edited on the Bills tab), so stock can't be disturbed from the invoice view.
- **Sales Order → challan → bill flow fixes.** (1) Deleting or cancelling a challan now **re-opens** a Sales Order that had auto-closed on full delivery, so *Create Challan* returns (and the order's stock reservation is restored) instead of leaving the order stuck. (2) Adding or editing a **PO on a Sales Order now propagates** to its existing challans (sets the PO and flips *No PO* → *Pending*), which also unblocks billing them. (3) Generating a bill from a Sales Order now **keeps that order selected** in the Create Bill "Sales Order" dropdown.

### 2026-08-10 — Smoother roles & access: no false "no-permission" warnings, ready-made roles, one-step user setup

- **Create screens stop nagging for "view" permissions.** Opening a create/edit form (invoice, delivery challan, sales quote, sales order, bill, purchase bill, goods receipt, payment, withholding-tax receipt) no longer throws a *"You don't have permission"* warning just to fill its dropdowns. A role that can **create** a document can now load the customers, suppliers, divisions, item/GL-account lines, open sales orders, print templates and pending challans those forms need — **without** also being granted the broad "view" permission that opens the module's sidebar tab. Least-privilege is preserved: the tab stays hidden and the module's full list / summary pages stay gated, and tenant isolation is unchanged (you still only ever see companies you're assigned to).
- **Background look-ups no longer pop warning toasts.** A dropdown that can't load shows its own quiet inline state instead of a global red warning; the permission warning still appears for actions you actually click (save / submit / delete).
- **Division-restricted operators are no longer blocked.** They can pick their division on create forms without needing the Divisions admin permission.
- **Six ready-made starter roles.** **Sales Operator, FBR Officer, Bookkeeper, Inventory Manager, Accountant, Read-Only Auditor** ship out of the box — each a coherent, warning-free permission bundle, fully editable and cloneable. Existing roles are untouched.
- **One-step new-user setup.** The Add User dialog now assigns the role **and** company access together, so a new user works on first login instead of landing on an empty company picker. Each grant still respects the creator's own permissions.
- **Direct-URL hardening.** A page you hold no permission for now redirects to the dashboard instead of loading behind an already-hidden nav link.

### 2026-08-08 — Bank & Cash accounts: edit / retire / correct opening balance; empty-list page-size fix

- **Bank & Cash Accounts — manage accounts, not just view them.** Each account now has **Edit** (name, code, group, division), **Deactivate / Reactivate**, and **Delete**. Deactivating hides an account from the receipt/payment pickers while keeping its full history and balance (reactivate any time) — the way to retire a wrongly-created or no-longer-used bank/cash account. Delete is offered only for empty accounts with no transactions; anything referenced by history (or a system control account) is protected and deactivates instead. Retired accounts stay listed with an **inactive** badge.
- **Correct a wrong opening balance.** The Edit dialog lets you fix an account's opening balance; the offsetting amount posts to **Retained earnings** so the balance sheet stays balanced, with a live preview of the offset before you save. (Deactivating a bank account is safe for the ledger — an edited/re-posted payment tied to it still books to that same account.)
- **Fix: the "Rows per page" selector no longer shows on empty lists.** Screens with no data (e.g. Payments showing "No payments yet") were still rendering a lone "Rows: 10" control — now hidden until there's something to page through. Applies to every paged list (Invoices, Bills, Payments, Journal Entries, …).

### 2026-08-09 — Sales flow: standalone bill items, No-PO billing, order lifecycle & clearer locks

- **Edit a standalone bill's line items.** A bill created directly — no delivery challan, no sales order — can now have items **added and removed** when edited, just like the create form. Bills that came from a delivery challan or a sales order still direct you to the source (challan or order) to change items, so a bill never drifts from what it was billed against. (Previously every bill blocked add/remove, which stranded standalone invoices — you couldn't add a line after saving.)
- **Bill "No PO" delivery challans when FBR is off.** For companies without FBR integration, a delivery challan that has no customer PO is now billable directly from the challan list/table and counts toward its sales order's billable challans. FBR-enabled companies still require a PO first.
- **Cancel or delete a sales order that only has cancelled challans.** A voided (cancelled) delivery challan no longer keeps its order stuck **Open** — cancelling or deleting the order now ignores cancelled challans (delete unlinks them, preserving their history). Active challans still block it.
- **Clearer locked states on quotes & orders.** When a quote is locked (converted to an order) or an order is locked (a challan from it was billed), the Edit button now shows **disabled with a tooltip explaining why**, instead of silently disappearing.
- **Consistent, responsive form field alignment.** Data-entry forms — Create/Edit Bill, Delivery Challan (create + edit), Sales Order, Sales Quote, Withholding Tax Receipt, Create-Challan-from-Order, PO Import — now lay their fields on an aligned responsive grid: fields line up in even columns and collapse cleanly to fewer columns on narrow screens instead of wrapping raggedly. Pure UI, no behavior change.

### 2026-08-08 — Company Stamps + print-template load speed & preview loaders

- **Company Stamps — reusable stamp/signature images as print-template merge fields.** Upload multiple stamps per company on the new **Stamps** tab (Configuration → Print Templates), then drop any of them into a template as `{{stamps.<name>}}` — one click in the editor's merge-field sidebar inserts a ready `<img>`. No more pasting giant base64 images into template HTML, and each template can carry different stamps. Stamps render in the live preview, Print, and PDF. Managed under new permissions `printtemplates.stamps.view` / `printtemplates.stamps.manage`; each stamp keeps a stable key so renaming it never breaks templates already using it.
- **Print Templates page + editor load much faster.** The template list now loads metadata only (names, types, scopes) instead of every template's full HTML — a company with megabytes of template markup went from multi-MB list loads to a few KB. Template bodies are fetched on demand when you open, preview, or duplicate one.
- **Loaders everywhere in the editor.** Opening or switching a template shows a spinner while its content loads (no more blank editor that fills in a second later), and the preview shows a "Rendering preview…" spinner while a heavy template (e.g. one with a large embedded image) paints.
- **Editor Excel bar decluttered.** The "No Excel template" prompt no longer shows in the editor — Excel layouts are managed on the dedicated Excel Templates tab; the bar appears in the editor only when a layout is attached.
- **Template header shows the logo _or_ the company name — not both.** Every starter and default print template now shows the company logo when one is set, and falls back to the company name only when there's no logo (previously both rendered, which looked cluttered). Division-logo-aware headers fall back correctly too.

### 2026-08-07 — Bill/invoice description fix + Grouped-by-Item-Type invoice view

- **Receipts & Payments — settle-remainder adjustments + focused from-document form (Manager.io parity).** When you record a receipt/payment against a document, each line now takes the **cash received** plus an optional **adjustment** that clears the rest of the balance — routed to any GL account you choose (one-tap **Discount** / **Write-off** presets, or **Other** to pick any account). Examples: a 30,000.50 invoice settled by 30,000 cash + 0.50 discount; a 300,000 invoice settled by 200,000 cash + 100,000 written off. The invoice shows fully **Paid**, cash recorded is only what came in, and (GL on) the gap posts `Dr <chosen account> / Cr Accounts receivable` — balanced. Over-settling past the balance is rejected. Opening the form **from a specific invoice/bill** now shows only that one document (locked); the standalone Receipts/Payments page keeps the full client picker + all open documents.
- **Withholding tax on sales invoices & purchase bills (Manager.io parity).** Each invoice/bill can now carry an income-tax withholding rate (%) or a fixed amount that reduces the **balance due** by the withheld slice — the customer/supplier settles the reduced amount, and recording a receipt/payment of that reduced balance now marks the document paid in full (over-allocation past it is rejected). Grand total, GST and the FBR payload are **unchanged** (WHT is income-tax, layered on top of sales tax). When the GL is enabled the withheld amount posts to a dedicated *Withholding tax receivable* (sales) / *Withholding tax payable* (purchase) account, splitting the AR/AP line; balance-due, aging and the customer/supplier summaries all reflect the reduced collectible. A company-level **default WHT rate** pre-fills new documents.
- **Fixed: line descriptions no longer get replaced by the Item Type name.** When a sales order line carried an Item Type, creating the bill from its delivery challan overwrote each line's description with the Item Type's name (and locked the field), so the bill and invoice showed e.g. "Hardware Items" instead of the actual product text. Item Type now sets **only** the FBR fields (HS Code / UOM / Sale Type / GL account); the description always keeps the challan/order's own product text and stays editable.
- **Sales Invoice edit — "Grouped by Item Type ⇄ Individual lines" toggle.** The Invoices-tab edit now defaults to a grouped view that collapses every line sharing an Item Type into one row with **summed quantity + value** — the same shape FBR receives. Editing a group's **Qty** spreads the new total across its lines (proportional, whole-number-aware for Pcs/SET); editing **Unit Price** sets one price for the whole group. Switch to **Individual lines** to re-classify or fine-tune a single line. The toggle only appears when grouping actually collapses lines; Save, the total-preservation guard, and the tax-claim panel are unchanged (grouping is a pure view over the same line data).
- **Invoice-mode Edit reachable on FBR-off companies.** The Invoices-tab **Edit** button was previously hidden whenever a company had FBR turned off, so those companies could only *view* invoices (and never reach the grouped/individual editor). It now shows for FBR-off companies too — letting the operator adjust item type / qty / unit price (kept as an adjustment overlay over the bill, total reconciled) and pick the grouped-vs-individual view. Still hidden once an invoice is FBR-submitted or cancelled.
- **Print templates — faster loading + clearer create/edit UX.** Every document screen's print-template picker (challans, invoices, bills, quotes, orders, notes, receipts, …) now loads the template list **once per company and shares it across screens** instead of refetching on every visit, and shows a brief "Loading templates…" state instead of flashing a bare "Default" before the rest pop in. The list endpoint no longer opens and parses every attached Excel workbook just to enumerate them (the main slowdown) — template bodies are still returned, so printing/preview are unchanged. In the Template Editor's **Saved Templates** manager, renaming is now instant and reliably saved (the old inline rename could look stuck and lose the new name), and set-default / rename / duplicate / delete show a spinner on the row being changed; the **Print Templates** page shows per-card progress and a "Creating…" overlay when building a template from a starter. Any template change refreshes the document-screen pickers automatically.

### 2026-08-06 — Purchase-bill sources + optional Sales Order item type

- **Item type is now OPTIONAL on a sales order (V2 companies).** An order captures intent, not a stock movement, and PO imports arrive unclassified — so the previous "every line must have an Item Type" hard block is lifted. Bills/purchase bills still **require** classification, and a type set on the order propagates to the bill; leave it blank and you classify at bill time. Classified lines are still committed + base-UOM-validated, so V2 stock numbers (on-hand, committed, available) are unaffected. This unblocks PO import → Sales Order on standard-inventory companies.
- **PO import review** (Sales Order / Sales Quote) gains an optional per-line **Item Type** picker, so operators can classify during import if they want.
- **Purchase bill from a sales order** now lists **every open OR closed** order (auto-closed once fully delivered), not just partially-delivered ones — purchasing is independent of delivery. Lines prefill at the **full ordered quantity**.
- **Purchase bill from delivery challan(s)** — a new "Purchase Against Delivery Challan" button lets the operator multi-select challans; their lines merge (identical items summed) into a purchase-bill prefill, same as the sales-order flow.
- **Supplier quick-create** — the purchase-bill form has a "+ New supplier" shortcut that opens the supplier form inline and auto-selects the new supplier on save.

### 2026-08-05 — PO import: recognise a unit-price column (Sales Order + Sales Quote)

- **The generic parser (`simple-headers-v1`) can now read a per-unit price/rate column.** PO Formats gains an optional **"Unit price column header"** (e.g. `Rate`, `Unit Price`); when set — or when the parser auto-detects a `Rate`/`Price`/`Cost` column (never an `Amount`/`Total`/`Value` line-total) — each parsed line carries its `unitPrice`.
- **Sales Order and Sales Quote imports now prefill the unit price** from that column (Sales Order gained the price column in the import review; Sales Quote already had one). A **Delivery Challan** import stays quantity-only and ignores price by design. Sales Order lines with no detected price keep "no agreed price" so the bill still falls back to quote / last-billed.
- Extraction is additive — description/quantity/unit reading is unchanged. New `unit_price_corpus.json` cases added; the offline corpus harness stays green.

### 2026-08-05 — Purchase Bill + Import Challan: mobile-friendly forms, dialogs & pickers

- **Purchase Bill fully usable on a phone.** The New/Edit Purchase Bill modal now scrolls correctly on short screens (footer no longer clipped) and its line items render as stacked cards below 768px — item type / non-inventory picker, description, qty, unit, price and GL account all editable — instead of a cramped wide table. The dialogs on that screen (the Sale Bill / Sales Order / Delivery Challan pickers, the supplier quick-create form, and the payment allocation table) all get phone card / stacked layouts. Desktop tables unchanged.
- **Import Challan**: the results table and field grids stack on phones — no sideways page scroll.

### 2026-08-05 — Line items: paste-list, repeat-last, responsive editor

- **Faster, mobile-friendly line entry on Sales Quote / Sales Order / Delivery Challan.** A shared line-item editor replaces the per-form tables: **Paste list** turns pasted rows (tab/comma → description, qty, unit, price) into lines, **Repeat last** clones the previous line, and each line renders as a **card on phones / a table on desktop**. Item type, non-inventory items, division scoping, the optional Sales-Order unit price, and delivered-line locks are all preserved.

### 2026-08-05 — Mobile responsiveness: shared pagination/rows-per-page + screen sweep

- **Shared pagination + rows-per-page** across the list screens (Sales Quote/Order, Challans, Invoices, Payments, Purchase Bills, Goods Receipts, Journal Entries, Transfers, FBR Monitor, Audit Logs, Item Rate History, Stock movements) — one wrapping, touch-friendly pager with a per-screen rows-per-page selector.
- **Phone card fallbacks** for previously desktop-only tables (Purchase Debit Notes, WHT receipts, Non-Inventory Items, Bank & Cash accounts, Clients list) — every column preserved, desktop tables unchanged.
- **Forms**: auto-scroll to the first validation error; purchase/receipt/debit-note line grids stack on phones instead of overflowing; multi-page print/PDF gets A4 page margins.

### 2026-08-05 — PO import: fix single-item POs whose amount ends in "Rs." (Hudson Pharma)

- **Fixed POs that produced an empty parse.** The importer's page-chrome skip rule matched any line ending in `Rs.`, so a single-item order (e.g. Hudson Pharma → ABBAS ALI & SONS: `Butter Paper  12  pack  6,500.00000  78,000.00 Rs.`) had its only item row discarded as footer chrome — the "format matched but nothing parsed" symptom. The rule now only skips a line that is *just* `Rs.`; a data/total row that merely ends in `Rs.` is kept. Both sample POs added to the parser regression corpus.

### 2026-08-05 — Sales Order: jump to challans + filter by client

- **View Challans shortcut.** A Sales Order's challan count is now a link, and its detail screen has a **View Challans** button — both open the Delivery Challan screen filtered to that order.
- **Filter Sales Orders by client.** The Sales Order list gains a searchable **Client** filter next to the division/status filters.

### 2026-08-05 — Sales Orders: attach an existing delivery challan to an order

- **Link a challan raised before the order.** A Sales Order now has an **Attach Challan** action (on the card and in the order detail view, beside Create Challan) that links an existing, unlinked, unbilled delivery challan to the order — for deliveries made before the customer PO / order existed. The operator picks the challan and maps each of its lines onto an ordered line (auto-suggested by item type / description) or adds it as a new order line; the delivered quantity then counts toward fulfilment and the challan becomes billable under the order's PO. No stock movement is recorded (the challan already booked its stock at creation). Only challans in the **same company, same division, and same customer** as the order are offered, and attaching never moves a challan across divisions.

### 2026-08-05 — Mobile responsiveness pass (reports, stock, dashboard, layout)

- **Wide report tables now readable on a phone.** The Sales Report and Tax Sheet switch to a stacked, tappable **card per row** below 768px instead of forcing a horizontal-scrolling table; the desktop tables are unchanged. The Stock Dashboard's Inventory (V2 buckets) table — previously blank on phones — now renders mobile cards too.
- **No more sideways page-scroll on small screens.** The dashboard content wrappers no longer let a wide child stretch the whole page horizontally, and long item/counterparty names on the dashboard wrap to two lines (line-clamp) instead of being clipped so similar-prefix names ("MEKO FABRICS" vs "MEKO DENIM") stay distinguishable. Common-client/supplier company lists wrap the same way.

### 2026-08-05 — Fixes: Item Type carries onto bills from a Sales Order; inline "create item type" no longer closes the parent form

- **Item Type now flows Sales Order → bill.** Creating a bill from a Sales Order (via its delivered challans, or the bill form's "From Sales Order" picker) now shows each line's **Item Type already selected** instead of forcing the operator to re-pick every line. The bill form seeds each challan line's stored type (with its HS/UOM/Sale-Type/account) for untouched rows only, and the Sales-Order bill-prefill payload now carries the item-type name so it survives even before the catalog loads.
- **Inline "Create new item type" only closes its own mini-modal.** Adding a new item type from the quick-create shortcut on any line editor (Sales Order, Quote, Challan, Bill, Purchase Bill) no longer submits and closes the parent document form — the mini-modal's submit/backdrop events are kept from bubbling to the parent, so the parent stays open with the new type selected.

### 2026-08-05 — Sales Order flow: line prices, challan shortcut, challan SO filter

- **Optional unit price on Sales Order lines.** Each order line now has an optional **Unit Price** field. When a bill is created from the order, a line that carries an agreed price prefills the bill at that price; lines left blank fall back to the previous behaviour (source-quote price, then the item's last-billed rate). Prices are optional, so quantity-only orders keep working unchanged.
- **"Create Challan" shortcut on the Sales Order list.** The order row's delivery action is now a clear **Create Challan** button (was the ambiguous "Deliver") that opens the create-from-order flow directly, matching the detail screen — shown only while the order is open and not fully delivered.
- **Filter the Delivery Challan list by Sales Order.** The Challans page has a new **Sales Order** filter (searchable, scoped to the selected company + division) so you can see just the challans raised against one order. It's a plain view filter layered on top of the existing tenant + division scoping.

### 2026-08-05 — Post-sale invoice correction (Correct action)

- **Correct a finalised bill without editing it in place.** A new **Correct** action on the Bills list opens a wizard that bills quantity under-reported on an original bill as a **new delta bill** (optionally cloning the original's delivery challan so the delta prints the same DC#/PO), or raises a **Credit / Debit Note** — the original stays untouched as filed. The delta bill is created unclassified and flows through the normal bill → classify → (FBR) pipeline, keeps the original's **division** and per-division numbering, and posts to the ledger when GL is on.
- **Eligibility follows the company's FBR setting:** when FBR integration is **on**, a bill is correctable once it is **FBR-submitted** (an unsubmitted bill is just edited directly); when FBR integration is **off**, a bill is correctable once it is **fully paid**. The Correct action only appears when the bill is eligible, and **hides after a correction already exists** so no duplicate correction can be raised (also enforced server-side). Gated by the existing `invoices.note.create` permission; every correction is audit-logged.

### 2026-08-05 — Sensible defaults for newly created companies

- **A new company now starts ready to trade, with three defaults applied automatically:** **FBR Integration OFF** (non-FBR wholesalers are onboarded first; turn it on in the FBR tab when the company files digital invoices), **Inventory Tracking ON using the V2 engine** (every item type is stock-tracked; HS code is FBR metadata only), and the **General Ledger ON** (a wholesale Chart of Accounts is seeded and invoices/bills/payments post to journals from day one). The company create form's **Inventory** tab notes the V2 default, and a new **Accounting** tab carries the "Enable General Ledger" toggle (checked by default). Each default is fully overridable on the create screen, and **existing companies are untouched** — the defaults apply only when a company is created (there is no migration or backfill, and company edits are unchanged). Covered by a new `scripts/test_company_defaults.py` regression check.

### 2026-07-18 — Print letterhead logo fix (tax invoice, credit/debit notes) + Purchase Debit Note picker

- **Company logo now prints on the Sales Tax Invoice, Credit Notes and Debit Notes** — the letterhead logo was missing from these printed/PDF documents. Root cause: their print templates render the logo via `{{companyLogoPath}}`/`{{divisionLogoPath}}`, but the tax-invoice print payload (shared by tax invoices and sales credit/debit notes) only supplied the issuer logo under `{{supplierLogoPath}}`, so the token resolved blank. The payload now provides the issuer (your company/division) under **both** naming conventions — `company*`/`division*` **and** `supplier*` — so the logo and letterhead render regardless of which convention the active template was authored with. Same fix applied to the Purchase Debit Note print payload. No template edits or data changes required.
- **Print-template picker on the Purchase Debit Notes screen** — like every other document screen (Sales Quotes, Bills, Purchase Bills…), the Purchase Debit Notes page now shows a **print-template dropdown** in the filter bar, scoped to the selected **company and division**. "All Divisions" lists the company-wide Debit Note templates; picking a division lists that division's; your choice is remembered per company/division. If the selected scope has no Debit Note template, the picker hides and Print/PDF are blocked (consistent with the other screens).



- **Fixed a severe regression the generic parser introduced on real production POs.** An audit re-parsed all **125** PO PDFs ever uploaded to production (read-only) and found the new column-position reader garbled **98** of them. The column reader assumes every header column also appears in every data row; the Meko Denim/Fabric + Innovative Aqua layouts merge the item **code into the item-name cell**, and Lotte's "Non-Inventory Items" layout leaves the **Required Delivery Date** cell blank — both shift the data columns left of the header, so descriptions collapsed to bare UOM tokens (`PC`, `PCS`, `TIN`, `RFT`) and quantities became the rate/amount (e.g. `S.S JUBLEE CLIP 2"`×10 → `PC`×215). The parser now runs the tuned adjacency scanner alongside the column reader and **prefers whichever yields more plausible items** (real product names over mis-mapped UOM tokens), so the column reader still wins on well-aligned tables (and where it reads a buried quantity better) while the adjacency scanner recovers the misaligned production layouts. Also restored two footer stop-markers (`Total <amount>` at line-end, `Sales Tax Amount`) the earlier rewrite had dropped, which were leaking totals into the last item. All **125** now parse as well as or better than before; the offline harness stays green (**197/197** diverse, **57/65** adversarial, **8/8** new production-format cases) and a new full-item production dump/classify tool backs the read-only check.

### 2026-07-18
- **PO Formats are now per-company** — the PO Formats screen has a **Company** dropdown (listing only the companies you can access), and each company owns its own PO formats: the same client can have a different PO layout in each company that trades with it. The list is scoped to the selected company; the Add/Edit form is scoped to it too.
- **Searchable client picker on the PO Format form** — the Add/Edit form's client field is now the same **searchable dropdown** used elsewhere in the app (type to filter), replacing the plain select. It lists **all of the selected company's clients**; clients that already have a format in that company are hidden so you can't create a duplicate.
- **Import PO → Sales Quote and Delivery Challan** — the "Import PO" wizard (upload the customer's PO PDF, parse it against that company's saved PO format, review, create) now works on the **Sales Quotes** and **Delivery Challans** screens too, not just Sales Orders. It parses using the selected company's client PO format, pre-fills the client + line items, and shows an editable preview before you create. The Quote import adds a **Unit Price** column (a quote is a priced document); the Challan import creates a challan **directly** (no sales order needed). If no PO format is saved for that client's layout yet, it falls back to manual entry — save a format under *Configuration → PO Formats* first for automatic parsing.
- **Generic PO parser — works for (almost) any PO layout** — item extraction was reworked to be layout-agnostic. Only **Description and Quantity are required** now; the Unit column is optional (defaults to `Pcs`), as are the PO number/date labels. A new column-position reader parses each field by its header's column, so it handles arbitrary column order, **alphanumeric item codes** (`A100`, `SKU-9931`) as a separate leading column, **no unit-of-measure column** (Item / Description / Qty / Unit Price / Total), header-word **synonyms** (Item/Particulars/Product/…, Qty/Quantity/Nos/…), thousands separators + decimals in the quantity, currency in price columns, multi-line wrapped descriptions, and repeated headers + totals/terms footers on multi-page POs. It never confuses the quantity with a price/amount column (the old scanner could). The legacy scanner remains as a safety fallback. Hardened over two adversarial test rounds — **197/197** on a generated corpus of diverse layouts and **57/65** on layouts purpose-built to break it, plus real sample POs. The handful of remaining misses are cases where the quantity is genuinely unknowable from the text (a blank quantity cell, a quantity buried in the description, a `10 x 12` multiplier, or a locale-ambiguous `10.000`) — exactly what the Review stage and the new Parser Feedback loop are there to catch. A committed regression harness (`scripts/po_parser_harness`, 262 layouts) and a production read-only check on real uploaded PDFs (`scripts/po_parser_prod_regression.py`) now gate every future parser/import change; the full runbook is `PO_IMPORT_PARSER_GUIDE.md`.
- **Parser Feedback on PO imports** — when a PO PDF parses successfully, the import Review screen now shows a **Parser Feedback** question above the Create button — *"Was this Purchase Order imported correctly?"* (Yes / No). It's optional and never blocks creating the document. The answer, the original uploaded PDF, and the parser version are retained so parser mistakes stop being invisible (previously a user could silently fix bad values and move on). New `api/import-feedback` endpoints let developers list the imports users flagged as incorrect (paged/filter/sort/date-range), download the original PDFs (single or as a ZIP), and see parser-accuracy statistics — a reusable foundation for improving every document importer. Gated by new `importfeedback.*` permissions.

### 2026-07-17
- **Purchase (supplier-side) Debit Notes** — a new document type for debit notes issued to a **supplier** (a purchase-side adjustment), distinct from the existing sales Credit/Debit Notes which are customer-side. New **Purchases → Purchase Debit Notes** screen. The Manager.io import maps Manager's supplier debit notes here (they were previously skipped, since the sales note screens are client-based and had no home for a supplier document).
- **Purchase Debit Notes — full Create / Edit / Delete with GL + inventory** — user-authored notes now work like Manager.io's Debit Note: a note is the **exact mirror of a Purchase Bill**. When the company has GL posting enabled it posts **Dr Accounts Payable / Cr Inventory-or-line-account / Cr Input Tax** (reducing what you owe the supplier); when the company tracks inventory, a line carrying an **Item Type** records a stock **OUT** (goods returned reduce on-hand). Editing re-posts and re-reconciles stock by delta; deleting reverses both. Each line can carry an Item Type (inventory) and/or a GL Account, or be value-only. Per-row **Print** + **PDF** use the Debit Note template. **Migration-created notes stay lean** — they post no GL and move no stock (their figures are already in the CoA opening balances / GL true-up), so existing imported notes are untouched.
- **Withholding-Tax grid: inline Print + PDF** — the Withholding Tax Receipts list now has per-row **Print** and **PDF** buttons (previously only inside the View dialog), gated on a valid certificate template like the other document grids.
- **Item Types adapt to FBR-off companies** — item types are no longer auto-seeded (operators curate their own catalog; the Demo environment still seeds its starter set). For a company with FBR integration **off**, the Item Catalog hides the FBR-catalog guidance banner and the **HS Code** field on the new/edit-item form, so an FBR-off business gets a clean, HS-code-free item catalog.
- **Manager.io Import — Full General Ledger (perpetual) option** — the in-app **Manager.io Import** now has a **"Full General Ledger"** checkbox. With it (plus the Trial Balance and a `perpetual/` folder in the export zip) the import builds the complete ledger — a journal entry per document, inter-account transfers, and a migration true-up — so the **Chart of Accounts matches Manager with GL posting enabled** in a single step (previously only the console tool could do this; the UI did a snapshot with GL off). Pick an **existing** company and it rebuilds **only** the CoA + journal entries (documents untouched) — the recovery path for a company whose GL was turned on after a snapshot import and no longer matches.
- **Export bundles the perpetual reference data** — `scripts/manager_export.py` now writes a `perpetual/` folder (chart of accounts, bank/BS starting balances, and the tax codes / non-inventory items used on documents, resolved to their rates + accounts) into the upload zip, so the Full-GL import is self-contained. Skip with `--no-perpetual`.
- **Guard against double-counting on "Enable GL"** — enabling GL on a company imported as a **Manager.io snapshot** (opening balances + migrated documents, no GL cutover date) is now blocked with a clear message pointing to the Full-GL import, instead of silently posting the documents on top of the opening balances and doubling the P&L. (Set a GL lock-date first if you intentionally want history frozen.)
- **Credit/Debit-Note numbering retained on import** — when every imported note is division-scoped (as Manager.io exports them), the **company-level** Credit/Debit-Note starting number is now seeded from the overall imported max (so it continues the sequence instead of restarting at 1). Also fixed the company-numbering editor: the note starting number was locked whenever the company had *any* note (even division-tagged), unlike other document types which lock only on a company-level document — now consistent, so the company-level note number is editable when only division notes exist.
- **Bill without a customer PO** — a PO is no longer required to bill a delivery challan or sales order. Challans with no PO are billable in every FBR mode (a PO is optional metadata that prefills onto the bill from the Sales Order or the selected challan when present; incomplete FBR fields still block, since that isn't about the PO).
- **Sales Order picker on the bill forms**
  - **New Bill (No Challan)** now lists all **partially- and fully-delivered** sales orders (previously only "Open" ones — a fully-delivered order auto-closes, so it was hidden), each labelled with its delivery status; picking one loads the order's items.
  - **New Bill (with challan)** lists every order that still has **at least one unbilled challan** — a **No PO** challan counts (a customer PO isn't required to bill), and fully-delivered orders stay listed until all their challans are billed. Picking one sets the buyer and auto-ticks its unbilled challans.
- **Customer solution brought up to date** — merged the full `feat/sales-quote-order` feature set into the `customize-solution-for-other` deployment (company/division item types with per-line GL posting, Inventory V2, Chart of Accounts + General Ledger, Non-Inventory items, Withholding-Tax receipts, Bank & Cash accounts + reconciliation, multi-document print templates, division-scoped printing, the Reports module, and the Manager.io import). Deployed to the customer's hosted ERP (landing at `/`, app under `/admin`).
- **Al-Qahera Trading Co. migrated onto the customer instance** — imported the business as a new company via the in-app Manager.io Import (documents + trial-balance opening balances), reconciled against Manager.

### 2026-07-15
- **Division-scoped print templates across every document** — every document screen now has a **Division** dropdown next to the Company dropdown that drives which print templates Print / Export-PDF use, consistently across all document types (challans, sales quotes/orders, bills, tax invoices, credit/debit notes, purchase bills, goods receipts, receipts, payments, transfers, journal entries, withholding-tax receipts). Picking **All Divisions** lists only company-wide templates; picking a specific division lists only that division's. If the selected division has **no** template for that document type, the template picker is hidden and **Print + Export PDF are blocked** (disabled with an explanatory tooltip) in **both** card and table/grid views — so you can never print with no valid template. Logic is centralised in the shared `usePrintTemplates` hook + `PrintTemplateSelect`, so behaviour is identical everywhere. Fixed the goods-receipts table view, which previously left Print/PDF enabled when no template existed.

### 2026-07-14
- **See the posting account while billing** — on the sales bill forms (with **and** without challan) and the purchase bill form, picking an Item Type now shows an **Account (GL)** column naming exactly which income/expense account that line's amount will post to. It auto-fills from the item type's per-company mapping and is overridable per line; a line with no explicit mapping names the company's resolved default account (e.g. `→ Inventory – sales`). Only shown when the company has a Chart of Accounts; GL-off companies are unchanged.
- **Pixel-faithful "Delivery Note" print template** — the company-wide delivery-challan template now matches the Manager-style layout (document title top-left, logo top-right, three-column party band with the recipient / delivery-date + reference / seller block, and a clean borderless items table — rule above & below the header and a closing rule, no cell grid). Delivery date prints as `dd/mm/yyyy`.
- **New `fmtQty` print helper** — formats item quantities with a thousands separator but keeps decimals only when present (`1,000`, `500`, `2.5`), so whole units read cleanly while fractional quantities are never rounded. Available to every print template.
- **Company-specific item types with GL account mapping** — the Item Catalog screen now has a **company selector**; each item type can be mapped, per company, to a **division** (optional — leave blank for company-wide) and to its own **sales (income)** and **expense/COGS** accounts. The shared FBR catalog (HS code / UOM / sale type) stays global; the per-company data lives on an overlay.
- **Per-line GL posting** — invoices and purchase bills now split their net across the accounts resolved per line (line override → item-type mapping → company default → the classic Sales/Purchases fallback), so the P&L breaks down by account like Manager instead of lumping onto one control account. Reversal notes mirror the original lines' accounts. All behind the GL-posting flag; companies with GL off are unchanged.
- **Default inventory accounts guaranteed in the CoA** — enabling GL seeds (if missing) and pins each company's default **Inventory – sales** and **Cost of goods sold / Inventory** accounts, so item-type lines always resolve to a real, correctly-placed account.
- Unified item picker on **every** document line — pick an inventory **Item Type** or a **Non-Inventory item** (GL-account line) from one grouped dropdown.
- **Item Type (or Non-Inventory) required** on bills and purchase bills; optional on quotes / orders / delivery challans / goods receipts.
- Bill-from-Sales-Order now **auto-selects** the order's unbilled challans and pins the checked ones to the top of the (long) pending list.
- **Any** invoice/bill can be deleted (not just the latest) — reverts its GL + inventory impact and frees its challans.
- Invoices tab is **view-only for FBR-off companies** (edits routed to the Bills tab); read-only **View** available on both Bills and Invoices tabs.
- Company + Division cards now list **all** document-number sequences (challan, invoice, sales quote/order, purchase bill, goods receipt, credit/debit note) with starting + last-issued.
- **Sidebar restructure**: single **Dashboards** group (Overview / Inventory / Accounting); Accounting Reports moved under **Reports**; Configuration split into **Master Data** + **Settings**; import/migration tools moved to **Administration**.
- Fixed Bank & Cash Accounts column misalignment (missing Pending Out cell).

### 2026-07 (earlier)
- **Non-Inventory Items** — per-company GL-account line items (Freight, Discount, …) that post to a mapped income/expense account and move no stock.
- **Manager.io migration** — full-fidelity ETL importing a Manager.io business (documents + perpetual GL); reconciles the chart of accounts to the trial balance to the paisa.
- **Chart of Accounts + General Ledger** — CoA tree, posting engine (one balanced journal entry per document), trial balance, AR/AP aging, live account balances; per-company flag (default off).
- **Bank & Cash / Reconciliation** — bank & cash accounts with live balances, bank-statement import, auto-match, categorize, reconcile + period lock; inter-account transfers; receipts & payments (AR/AP subledger).
- **Sales Quotes & Sales Orders** — priced quote -> confirmed order -> delivery challans -> bill, with fulfilment tracking.
- **Divisions (sub-companies)** — per-division branding and document numbering, with division-scoped access control.
- **Inventory V2** — derived read model (Committed / To-Deliver / Delivered / Incoming) with an over-commit guard; per-company flow version.
- **Withholding Tax Receipts**, **Credit/Debit Notes** (FBR reversal flow), **multi-template per company/division** with a per-screen template picker, and a **Reports** module (FBR Sales report, Tax Sheet).
- **Granular RBAC** — permission catalog (`module.page.action`) replacing the old Admin/User roles; multi-tenant + division isolation.

---

## Roadmap

- [x] Multi-company delivery challans
- [x] JWT authentication & granular RBAC (permission catalog)
- [x] Multi-tenant + division isolation
- [x] Server-side pagination & filtering
- [x] Invoice generation from challans
- [x] GST calculations with amount in words
- [x] FBR Digital Invoicing (V1.12)
- [x] AI-powered PO import (Gemini)
- [x] Customizable print templates (HTML + GrapesJS), multi-doc + per-division
- [x] Excel export
- [x] Date-filtered document line copy and Excel export
- [x] Audit logging + FBR communication log
- [x] User management
- [x] Sales Quotes & Sales Orders
- [x] Chart of Accounts + General Ledger posting engine
- [x] Bank & Cash accounts + reconciliation
- [x] Manager.io migration (full-fidelity perpetual GL)
- [x] Non-Inventory (GL-account) line items
- [x] Dashboard analytics & charts (Overview / Inventory / Accounting)
- [ ] Dark mode
- [ ] Mobile app (React Native)
- [ ] Multi-language support (Urdu)

---

## Contributing

Contributions welcome! Please open an issue first to discuss changes.

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/amazing-feature`)
3. Commit changes (`git commit -m 'Add amazing feature'`)
4. Push to branch (`git push origin feature/amazing-feature`)
5. Open a Pull Request

---

## License

This project is licensed under the MIT License. See [LICENSE](LICENSE) for details.
