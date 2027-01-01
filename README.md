# MyApp ERP - Delivery Challan & Invoicing System

![.NET](https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet&logoColor=white)
![React](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![FBR](https://img.shields.io/badge/FBR-DI%20V1.12-green)
![AI](https://img.shields.io/badge/AI-Gemini%202.0%20Flash-4285F4?logo=google&logoColor=white)
![License](https://img.shields.io/badge/License-MIT-green.svg)

A full-stack ERP system for Pakistani businesses to manage the complete **Purchase Order -> Delivery Challan -> Invoice -> FBR Submission** workflow. Built with ASP.NET Core 9 and React 19, featuring AI-powered PO parsing, FBR Digital Invoicing integration, customizable print templates, and multi-company support.

---

## Features

### Core Business

- **Multi-Company Support** - Manage multiple business entities with independent challan/invoice numbering
- **Client Management** - Clients with FBR-required fields (NTN, STRN, CNIC, Province, Registration Type)
- **Delivery Challans** - Create, track, and manage deliveries with automatic status workflow
- **Invoicing** - Bundle multiple challans into invoices with GST calculations and amount-in-words
- **Item Types & Lookups** - Autocomplete item descriptions and units, auto-create on first use
- **Import Data (onboarding)** - One Excel workbook brings a new company's customers, items, suppliers and opening stock in: download a sample that marks every column required or optional, upload, review each row, import

### Complete Edition Accounting

- Bank and cash accounts, internal transfers, statement reconciliation and CSV bank statements.
- Purchase debit notes, journal voucher printing, settlement adjustments and inclusive tax.
- Detailed accounting reports with company-scoped permissions, export and printing.
- Trader remains division-free; Manager.io import and legacy migration are excluded.

### Optional Email Workspace

- Assign Email Workspace separately to existing users and administrators.
- Connect each user's Gmail only to assigned companies; private mail stays private unless explicitly shared.
- Keep or ignore enquiries, review extracted items and enter prices before creating a quotation.
- Google OAuth setup and live-mail acceptance are required before rollout; see [setup instructions](docs/GMAIL_EMAIL_WORKSPACE.md).

### FBR Digital Invoicing

- **Full V1.12 API Integration** - Submit invoices to FBR and receive Invoice Reference Numbers (IRN)
- **Sandbox + Production** - Test with 28 FBR scenarios before going live
- **Reference Data** - HS codes, provinces, UOM, sale types, SRO schedules from FBR API
- **FBR Readiness Validation** - Auto-detects missing fields and shows warnings per challan
- **Tax filing rows** - Consultants combine selected bill groups or classify each separately, entering exact filing amounts while the original bill and stock remain unchanged.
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

### Administration

- **JWT Authentication** - 8-hour token expiry, BCrypt password hashing
- **Role-Based Access** - Admin and User roles
- **User Management** - Create, edit, delete users (Admin only)
- **Audit Logging** - All errors/warnings logged with request details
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

## Changelog

- **2027-01-01:** A customer PO that arrives after the goods are billed can now be entered. Edit Bill has PO Number and PO Date for a bill made from delivery challans too, and a billed challan's edit (now "Edit delivery, PO & bill") has them as well. Either way the PO is saved on the bill and its challans, so every print shows it; amounts, stock and accounts do not change. When a bill's challans have different POs, each is changed on its own challan. Bills already sent to FBR stay locked, as before.
- **2026-12-28:** Printing no longer adds an empty last page. When only the blank space under a document was too long for the page, the browser opened a second page for it. It showed on Purchase Bills and bills with a signature stamp, even with three items, and on a few challans, orders, goods receipts and sales tax invoices at certain lengths.
- **2026-12-28:** On a printed or downloaded document longer than one page, the signature now sits at the foot of the last page, together with the last item and the totals. It could land alone on a second page. One-page documents and letterhead documents print as before. A PDF of a long bill whose template fixes the page height no longer leaves out what runs past the first page, and templates with their own "body" style keep their side margins in a PDF.
- **2026-12-27:** Fixed letterhead bills, sales tax invoices and delivery challans that ran over one page: on a computer whose display scale is not 100%, the page break could cut a line item in half, with the repeated table heading printed over its other half. Each printed page now holds only its own complete rows. A letterhead document whose last page would hold nothing but empty space no longer prints that page.
- **2026-12-27:** The FBR preview now shows exactly what Submit sends. It applies the same item catalog refresh (HS code, FBR unit, sale type) that Validate and Submit do; before, a bill whose item had changed since could preview its old sale type or HS code. Looking at the preview still saves nothing. It names the submit address, and a bill that is already filed says so.
- **2026-12-17:** Updated the ChatGPT steps in the MCP setup guide and in My Profile. ChatGPT now adds a custom MCP server from its Plugins page, without Developer mode, and needs a Business, Enterprise or Edu plan; the guide says so and lists the current steps.
- **2026-12-04:** A credit or debit note raised against a bill excluded from FBR no longer shows "Include in FBR" (the server always refused it), and neither does a bill while a note stands against it. Its card now says to file it on the FBR portal by hand, and so does the message shown when the note is created.
- **2026-12-04:** A bill excluded from FBR can now take a credit or debit note, because it may have been uploaded to FBR by hand. Reverse appears on such bills, the credit-note screen lists them, and the MCP `prepare_credit_note` tool accepts them. The note is excluded from FBR too: it is never sent and moves no stock, since the excluded bill never took any out. While a note stands, the bill cannot be edited, voided, deleted or put back into FBR.
- **2026-12-04:** AI agents (MCP) can now raise a credit note against a bill filed with FBR: `prepare_credit_note` takes the bill, the reason, and optionally the lines and quantities returned (none reverses the whole bill), shows the plan, and creates the note on approval through the same path as the credit-note screen. One credit note per bill, never sent to FBR, at most 10 an hour.
- **2026-12-04:** Fixed: a partial credit note was refused when the return did not land exactly on the consultant's filed rate. Four lines filed as one row of 19 KG for 7,980 (420 per KG) could not take back a 720.00 line, because 1.7143 KG at 420 is 720.01. A difference of one paisa from that rounding is now accepted, and the note keeps the returned value.
- **2026-12-04:** Fixed wide report tables being cut off on the right with no way to scroll to them (Tax Sheet, Outstanding Ledger). When a table does not fit even with its text wrapped, its card now widens and the list scrolls sideways to the last column; the header row still stays in place while scrolling down. Tables that fit, and the phone layout, are unchanged.
- **2026-12-03:** Fixed print templates that test more than two conditions at once. `(or ...)` only looked at its first two conditions, so a template that shows HS codes for two customers (each named by NTN and by name) printed them for the first customer only. It now checks every condition; templates with two conditions print exactly as before.
- **2026-12-03:** Fixed page headers on wide screens when the description is long (the Tax Sheet report): the buttons were squeezed into a single column that ran off the right edge and left a tall gap above the title. The title now shares the row, and the buttons wrap in two rows beside it. Headers that already fit look the same.
- **2026-11-27:** AI agents (MCP) can now handle sites like the screens do. `prepare_bill` takes a site on a standalone bill; a site an agent types on a challan or bill joins the customer's sites (for users who may edit customers); `prepare_client` takes `addSite` to add one site without resending the whole list; and two new tools, `prepare_bill_details` and `prepare_challan_details`, change the site, PO number and PO date of an existing standalone bill or unbilled challan, with the usual approve-then-commit step.
- **2026-11-27:** Choosing a customer's site now works the same on every screen that takes one: New and Edit Challan, Challan from a Sales Order, Sales Order, PO Import, and New and Edit Bill. Each shows the customer's sites with "+ Add a new site…", or a text box when the customer has none, and a new site typed on any of them is added to the customer's sites when the document is saved (for users who may edit customers). Goods receipt's Receiving Site is your own location and is unchanged.
- **2026-11-27:** A bill with no delivery challan can now carry a site, and its PO number and PO date can be changed after it is saved. New Bill (No Challan) and Edit Bill have a Site / Department dropdown filled from the customer's sites (free text when the customer has none), and Edit Bill has PO Number and PO Date. The site shows on the bill card and prints on the Bill and the Sales Tax Invoice the same way a challan's site does. A site that is not in the customer's list can be typed ("+ Add a new site"), and it is saved to the customer's sites with the bill so it is offered next time; that part needs permission to edit customers, and without it the bill still keeps the site. A bill made from challans still takes its site and PO from the challans.
- **2026-11-27:** A bill cancelled on the FBR portal inside their 72 hours only to be corrected can now be filed again under the same number. Bills marked FBR CANCELLED carry a "Reopen for filing" action (same permission as recording the cancellation): the bill goes back to Not filed, takes its delivery challan(s) back, its stock goes out again and it is posted again, so the consultant can adjust it against the real bill on the Invoices tab and submit it. The withdrawn IRN is kept in the audit log. It is refused when a challan has been billed again in the meantime or a credit or debit note stands against the bill.
- **2026-11-25:** Fixed: on a desktop or tablet the Inventory screen's list could not be scrolled, so items below the first screenful were out of reach, and the Adjust button on each row was clipped at the table's right edge. The list scrolls inside the page again on every tab, with the heading, totals, tabs and toolbar kept in view, and the Adjust column is wide enough for its button. Phones still scroll the whole page. Checked at 1920, 1366, 1280, 768 and 375 wide in Classic, Workspace, Aurora and Midnight.
- **2026-11-25:** Fixed: a credit or debit note could be saved with no reason, or with the reason "Others" and no remarks, through the API, and then never be filed, because FBR refuses both. The note is now refused when it is made and again before it is sent to FBR, with the same message. Checked in the FBR sandbox: FBR's Digital Invoicing API still answers "Provided invoice type is not valid" to any credit note (its document types are Sale Invoice and Debit Note only), so a credit note remains a document in the software that cannot be filed until FBR enables it for the business.
- **2026-11-18:** Fixed: a consultant could not save tax filing rows that came to a few paisa off the bill subtotal (a Rs. 0.08 rounding gap on a combined row blocked Hakimi's invoice). The filing rows now save within the same Rs. 10 rounding allowance the other adjustment paths use (`Invoice:NarrowEditTotalTolerancePkr`), the dialog says the gap is within the allowance, and a gap beyond it is still refused. The bill's own subtotal and sales tax never change.
- **2026-11-18:** Line-item forms no longer scroll sideways on a desktop. Quote, sales order, challan and bill forms (and Edit Bill on both tabs) show their item table when it fits the form and switch to cards when it does not, measured on the form itself rather than the window, so a long list's scrollbar or a laptop-width dialog no longer pushes the table past the edge. Edit Bill's quantity, unit, item type and sale type columns are slightly narrower so it keeps its table at 1024px. Nothing a form can do changed. Checked at 1366, 1024, 768 and 375 in every theme.
- **2026-11-18:** Letterhead invoices, bills and challans now print as sharp text. Printing used to turn the whole document into a picture first (so the letterhead, repeated table heading and signature landed in the right place on every page), which made small table text look soft. The page plan is unchanged; each page is now printed from the document itself. The remaining fixed-colour tags (challan "Setup Required", tag borders, the FBR setup warning, the Cancel button, the attachment badge and the Workspace challan card buttons) now follow the selected theme, so none shows as a light patch on Midnight.
- **2026-11-18:** Bill, invoice, delivery challan, purchase bill and goods receipt cards share one tidy layout: the number stays on one line with its status tags beside it, the party name leads, date and item count share one quiet line, references (PO, order, indent, site, status) sit on the next, and the buttons stay on one row without their labels breaking or spilling. Every card in a row is the same height with its buttons lined up, whether or not it is billed or a duplicate. On purchase bills and goods receipts, PDF and Delete moved into the "..." menu like the other cards, and the Purchase Bills header keeps its title on one line. The Workspace layout's delivery challan cards keep their buttons on one row too (PDF and Excel in the "..." menu). The costing tag now follows the selected theme, so it no longer shows as a white box on Midnight. Checked in every theme: Classic, Workspace, Aurora and Midnight.
- **2026-11-17:** Bill and invoice cards are shorter and easier to scan: date, item count and challan on one line, PO / indent / site as small labelled references on the next, the costing status as a slim pill, and the total with its payment badge in one strip. Ten cards now fit a 1080p screen. Every field, badge and action is unchanged.
- **2026-11-17:** Sales and Purchase list screens are more compact. Search, client, dates, a **Filters** button (FBR status, documents, costing, challan status and sales order, with a count of those set), the print template and an icon Cards / Table switch now sit on one line; the company picker moved into the title row; cards fill as many columns as the width allows; purchase bill and delivery challan cards keep every action on one row. On a phone the filters show inline in the fold-out panel at full touch size. The Inventory tab now scrolls as a whole page on a phone instead of in a short fixed box, and its tabs scroll sideways. Sales Quotes and Sales Orders show their proper breadcrumb. Nothing a screen can do was removed.
- **2026-11-13:** Fixed: some Ready for FBR bills showed a small sideways scrollbar, because a large amount spilled out of a narrow money column. Money and code columns now have fixed widths sized for the largest amounts, and the report switches to its card view whenever the space it actually has is too narrow for the table (measured on the report itself, so the sidebar is allowed for).
- **2026-11-13:** Ready for FBR has its own permissions, Reports > Ready for FBR > View / Export (`reports.readyforfbr.view` / `.export`), in place of Invoice Sales Detail's. Every role that could already open it was given them once at startup (`PERM_COPY_READY_FOR_FBR_V1`); removing them later is kept. Its bill cards are padded and every bill's columns line up.
- **2026-11-13:** **Ready for FBR** is now a report of its own (Reports > Ready for FBR). Each bill the consultant has classified and not yet sent shows its original lines beside the rows that will be filed: HS code, filed item, filing quantity, FBR unit (which may differ from the bill's unit), sale type, value and sales tax, with the bill lines each filed row combines. Bills excluded from FBR, submitted, cancelled or outside FBR are left out. Its Excel lists every bill to be filed, one row per filing row with the same details and the original bill lines it covers, plus bill totals. Below 1024px each filed row is a card.
- **2026-11-13:** Reports gains **Ready for FBR**: Invoice Sales Detail filtered to bills the tax consultant has classified and that are not yet sent to FBR, the work left to validate and submit. It is a new FBR status option on Invoice Sales Detail too ("Ready for FBR (classified)") and leaves out bills excluded from FBR, submitted, cancelled or outside FBR. Invoice Sales Detail's HS code column (screen and Excel) now shows the code each line is classified under when the bill line carries none. Suite `scripts/test_invoice_sales_detail_ready.py`.
- **2026-11-12:** Fixed: on the Invoices tab, Preview All showed only the bills on the current page, and Validate All, Submit to FBR and the bulk "mark delivered" stopped at the newest 200 matching bills, so older ready bills were never sent. All four now take every bill matching the filters, page by page. The FBR bar counts ready bills across every page, so it no longer disappears when they are on a later page. Preview All also has a client picker to see one customer's bills.
- **2026-11-10:** Changing a delivery challan no longer blocks the Sales Tax Invoice print on a bill the tax consultant already classified. The item and HS code the consultant chose are kept; adjusted quantities and amounts are reset to the bill's current lines, in the overlay and in the saved filing rows, and new challan lines follow the invoice's own layout (one row per item type when it groups, one per line when it does not). The bill is marked for consultant review and the filing editor says why; FBR validate and submit still wait for that review. A direct bill edit keeps the saved rows for comparison, and the tax invoice prints the current bill lines until the consultant saves again. Found on a company that prints original bill lines: its HS code was saved, the challan quantity then changed, and the tax invoice refused to print.
- **2026-11-09:** One type scale and one corner-radius scale across every screen and theme (34 font sizes down to 7, 10-13 radii down to 5-6). Charts and the sign-in page now follow the selected theme, the sign-in fields no longer make iPhones zoom, and the last low-contrast labels (sidebar footer, avatars, report totals) were fixed.
- **2026-11-09:** Every theme passed a design and accessibility review. Small grey text, warning and danger text and the brand teal now meet WCAG AA contrast; inputs and dropdowns in Workspace, Aurora and Midnight no longer shrink to text height; the sidebar shows the product logo instead of an emoji; Aurora is calmer with solid buttons; Midnight's buttons, avatars and status chips are readable on dark.
- **2026-11-09:** Two new themes: **Aurora** (violet and magenta, rounder and softer) and **Midnight** (dark). Pick them from the account menu or Profile > Appearance; Classic and Workspace look the same as before.
- **2026-11-07:** Selectable themes now reach the rest of the admin screens and their dialogs. Bank & Cash Accounts, Transfers, Purchase Debit Notes, Supplier Payables, Email Workspace, the Accounting Guide, the Report Catalog, Invoice Sales Detail, the bill and invoice forms and the tax filing dialog all follow Classic or Workspace. Status colours (paid, warning, info) are now theme tokens with unchanged values, the bill and invoice forms use the shared buttons, and dashboard tints that had stopped showing are back. Nothing about what these screens do has changed.
- **2026-11-07:** The seed admin can now stop an account creating, editing or deleting companies: tick **Stop this user creating or editing companies** when adding or editing the user. Those actions disappear for that user and any user they create, and the server refuses them. Meant for demo accounts.
- **2026-11-07:** Freight / cartage charged on a sales bill now posts to the Freight / Cartage expense account instead of Sales, so what customers pay back nets off what the company pays its transporters, and Sales shows the goods alone. A chart without that account (or one named for freight or cartage) keeps the old Sales posting. Existing bills move on their next edit or a ledger rebuild. Also fixed: the Chart of Accounts screen hid "Seed wholesale preset" once posting had created a lone Suspense account, so a company whose chart was never seeded posted every entry to Suspense with no way to seed it from the screen. The preset now shows whenever the chart has no income or expense side, and seeding reminds the operator to rebuild the ledger.
- **2026-11-04:** Print templates no longer download a stamp image again for every preview and print. The page fetches each stamp once per login and holds it in memory (`utils/stampImages.js`). The server still sends stamps `no-store` and checks the company on each request, so a signature never reaches the browser's disk cache, and the stamp list is still re-read, and re-authorized, on each company load. The stamp list also runs one usage query instead of one per stamp.
- **2026-11-04:** A stamp's image can be replaced on the Stamps tab (the new Replace image button on each stamp). The stamp keeps its id, its merge field `{{stamps.<slug>}}` and every template's assignment, so a new signature reaches every template with none edited. A file of the same type keeps the same URL. A new file type (PNG to JPG) moves the URL, so a print page another user already has open shows a broken stamp until it reloads. MCP gains every stamp action on the screen: `list_company_stamps`, `get_company_stamp` and `prepare_company_stamp` (add, replace, rename, set default, delete, assign to a template), through the usual reviewed plan and `commit_action`. Images over MCP are capped at 256 KB; larger ones go through the Stamps tab. The screen and MCP share `ICompanyStampService`.
- **2026-11-03:** Adjust Invoice starts every bill line of one item type as ONE filing row, whatever unit the bill used. Roshan bill 1139 opened as two rows of Fastener Item because one line was in Set and eight in Pcs. When the lines' units differ, the row starts with no unit and no quantity, because adding Sets to pieces is not a quantity FBR can use: the consultant picks the FBR unit and enters the filing quantity. A role that may only classify cannot change the quantity, so it cannot file such a bill alone. Converting an old adjustment to filing rows still keeps each unit on its own row, so bills already adjusted are unchanged.
- **2026-11-02:** Faster first page after a quiet spell. Each of a page's parallel calls opened a fresh database connection (about a second each against the production server); the pool now keeps 8 open (`Min Pool Size`, unless the connection string sets one). The sign-in and tenant-scope checks that run before every call take 5 database round trips instead of 8, with nothing cached between requests, so a revoked session, role or company still applies on the next call. The Challans and Bills lists are fetched once on open instead of twice.
- **2026-11-02:** Fixed: a filing unit could reach FBR as a different unit than the one shown. Hakimi bill 3985 showed "Packs" but filed KG, because its catalog item stored the name "Packs" with KG's FBR unit id, and FBR receives the unit the id names. Saving an item with a typed unit and no id took FBR's default unit id instead of the typed unit's own; it now looks the typed name up in FBR's units for the HS code (`Helpers/FbrUnitMatch.cs`). Saving Adjust Invoice resolves a name and id that disagree to the unit the consultant saw, refuses a pair FBR does not list, and always applies a unit picked from the dropdown. The dropdown also opens on the unit named, not the stored id. Existing mismatched items (Medicine, 3004.9099, on three Trader companies) still need their FBR unit id corrected.
- **2026-11-01:** An HS code FBR has no unit for (214 of the 7,527 on the stored list, mostly 98xx services) no longer asks FBR on every pick. Each pick used to ask PRAL three times (1-2 s) because an empty answer was never stored. FBR's empty answer is now stored as a mark (`FbrLookups` Category `HsUom`, Code `<hs>|none`, Label = the day it was checked), and the code is asked again only once the mark is a week old; if FBR then has units they are stored and the mark goes. Only a real empty answer marks a code: a failed request (no token, HTTP error) now comes back as "not reached" rather than an empty list, so an outage cannot hide a code's units for a week. `tests/MyApp.Api.Tests/StoredFbrRatesTests.cs`.
- **2026-11-01:** Fixed: FBR's sale-type rates were never fetched for the HS hints behind Adjust Invoice, the item form and the bill forms. The request sent the date as `2026-11-01`; FBR's SaleTypeToRate only accepts `01-Nov-2026` and answered with an error, which the FBR client retried three times (2-14 s) before giving up with no rates, so nothing was cached or stored and every lookup paid it again. It now sends `dd-MMM-yyyy`, like the invoice path already did.
- **2026-11-01:** The FBR unit seed can cover FBR's whole HS list, not only codes already in use: `POST /api/fbr/hscodes/uom/seed?catalogCompanyId=<id>&offset=0&batch=25` (seed admin) looks every stored HS code up with that company's own token, so a code nobody has picked before opens without waiting on FBR. Fixed its paging: each call drops codes already stored, so `nextOffset` now counts only the codes FBR gave no units for; stepping it by the batch size skipped codes that were never looked up.
- **2026-11-01:** Picking an HS code in Adjust Invoice no longer waits on FBR's sale-type rates after the live host restarts the app (it does so after a few idle minutes, which emptied the in-memory copy and cost 2-5 s per lookup, on every row at once). Today's rates are stored per province in the lookup table (`FbrLookups`, Category `SaleTypeRate`), so FBR is asked once a day per province. `tests/MyApp.Api.Tests/StoredFbrRatesTests.cs`.
- **2026-11-01:** MCP follows the Adjust Invoice rules. A new read tool, `search_fbr_hs_codes`, finds FBR HS codes (offline list first) with each code's one-line short name and the company's items already on it; it comes with the `search_item_types` grant, so every user who can search items has it without any change to their access or tokens. `prepare_item_type` names a new item after its HS code's short name when no name is given. `get_bill_tax_filing` returns `companyRules` (prints original lines, omits the FBR description), and `prepare_bill_tax_filing` refuses a combined row or a repeated HS code for an original-lines company at prepare, with the reason. `scripts/test_mcp_masters_taxfiling.py` runs these on its own throwaway company.
- **2026-11-01:** A company that prints its original bill lines (Pakistan Hardware, A.M Traders) gives each bill line its own HS code. Adjust Invoice shows "HS code … is already in use on bill line N" on a repeat and holds Save; the save, MCP and the Tax Sheet import refuse it too, and no longer combine lines for such a company (a row combined before stays until separated). Each line is filed with FBR under its own bill description, so FBR's rows match the printed tax invoice; the item name stays in the catalog. The selection bar is gone for these companies, since one code cannot cover several lines. Before this, giving two lines one HS code produced two rows FBR would reject as a duplicate item, with no way to combine them.
- **2026-11-01:** Tax Sheet works line by line for companies that print their original bill lines (Pakistan Hardware): the screen lists every original line of an invoice that still needs HS work, with the bill description. Companies that group by item type see the same screen as before. The Excel export now ends with four yellow entry columns together (Real Hscode, FBR Unit, Filing Qty, Real Item Description) and hidden Invoice Id / Line Id columns. **Import adjusted sheet** (Tax Sheet screen and the Invoices tab; needs `reports.taxsheet.import` plus invoice classification permission) reads the filled sheet, shows a preview, and on Apply saves each invoice through the same Adjust Invoice rules: lines with the same HS code on one invoice become one filing row, a quantity change needs the consultant quantity permission, an invoice with a problem is left unchanged and listed while the others are saved. FBR units are now stored once for the whole installation in the lookup table (`FbrLookups`, Category `HsUom`, Code `<hs>|<uomId>`): memory, then the stored copy, then PRAL, and every good PRAL answer is stored, so each HS code is slow once. The import resolves a new HS code's unit from the FBR Unit column (any capitals), else FBR's single unit, else the first stored unit; it never uses the bill's own unit, which only prints. Seed admin: `POST /api/fbr/hscodes/uom/seed?offset=0&batch=100` fills the stored units from every HS code already used by any company, one row per code, using the token of a company that uses it; repeat with the returned `nextOffset`. `scripts/test_tax_sheet_import.py`.
- **2026-10-31:** HS code lookups read the stored FBR list first and ask PRAL, with the asking company's own token, only for a typed code the list does not hold; codes PRAL returns are added to the list, at most once every 30 minutes per company, and never while a save is in progress. Every HS result now carries a one-line short name (`Helpers/HsShortName.cs`, e.g. "Padlocks and locks", "Electric accumulators – parts") beside FBR's full text. A new item's name starts from it in Adjust Invoice, the item type form and the item description picker, and stays editable. In Adjust Invoice that name is saved to the company catalog and is what FBR receives as the product description (blank when the company omits descriptions); FBR's full text stays on the item. `tests/MyApp.Api.Tests/HsCatalogTests.cs`.
- **2026-10-31:** Adjust Invoice keeps its selection actions in reach. Ticking rows opens a bar pinned to the bottom of the Tax filing rows editor, so a consultant can tick lines anywhere in a long bill and set one HS code without scrolling back up. On desktop it is one line (count, HS search, Apply, Combine, Clear); unit and sale type appear only once a code is picked, and the HS list opens upward from it. Companies that print their original bill lines (Pakistan Hardware, A.M Traders) no longer get Combine: every line is filed and printed as its own row, and a row merged earlier can still be separated. Companies that group by item type (Hakimi, Roshan, Sms Enterprise) get the same bar, with Combine beside the shared HS code.
- **2026-10-31:** Adjust Invoice is simpler for a company that prints its original bill lines on tax invoices (Pakistan Hardware). The Tax filing rows editor starts with one row per original bill line, showing what was billed, so the consultant only adds the HS code and, if FBR needs it, a different quantity; the amount stays as billed. On a one-line invoice there is no selection or Combine control. With several lines, one HS code can be chosen once and applied to every ticked line, or lines can be combined into one FBR row; the lines stay separate on the bill and the invoice either way. The commercial bill and the original-lines tax invoice show the HS code from each line's saved filing row, with the real quantity, rate and description. FBR still receives the filed quantity, unit and code, and the editor holds its Save button ("Loading FBR unit…") until FBR's unit for a typed HS code has arrived, so the unit is never saved blank. Companies that group by item type (Hakimi, Roshan, Sms Enterprise) see no change: the editor, the bill and the tax invoice work as before. Pakistan Hardware's bill and tax invoice templates print the code under the item for Al Karam Towel Limited only.
- **2026-10-30:** Fixed: the Columns menu on report screens (Document Lines, Sales Report, Tax Sheet and the others with a column picker) was cut off at the bottom of the report's title card, so most columns could not be ticked. It now opens in full below the card.
- **2026-10-30:** Supplier purchases are linked both ways. The Costs & suppliers dialog of a challan or bill lists the purchases bought for it (automatic or fixed, quantity and amount) and opens each one, and a purchase bill shows "Bought for Challan #… / Bill #…" with links back. "Enter supplier's invoice" now appears only while some quantity is not yet on a fixed purchase, and reads "Replace with supplier's invoice" when an automatic purchase covers the lines. The Suppliers screen shows each supplier's payable and the total, with a Pay shortcut to that supplier's unpaid purchases, and a supplier Statement now has a "Back to Suppliers" button.
- **2026-10-30:** The Bismillah Header starters print the Bismillah correctly. On the invoice, sales tax invoice, quote and sales order starters it showed as garbled characters (the Arabic had been saved with the wrong encoding), and on the others its letters were spaced apart, which breaks Arabic joining. All nine now carry the same Arabic text marked right-to-left, with an Arabic font list that covers Windows, Android and Mac. Templates a company already saved from these starters are not changed.
- **2026-10-30:** Fixed: on a phone, and on any short screen such as a phone held sideways, list screens (Item Catalog and every other list) kept their title, filters and notes fixed and scrolled the list in a narrow strip at the bottom. There the page now scrolls as a whole again, with only the slim top bar staying put. Tablets and laptops keep the fixed header with only the list scrolling.
- **2026-10-29:** An unregistered buyer no longer holds a bill in "Setup" or its challan in "Setup Required". The readiness check asked every buyer for an NTN, and an unregistered one for a CNIC as well, though FBR files an unregistered buyer with neither. It now uses the same rule as FBR filing: a registered buyer needs an NTN or CNIC, an unregistered or CNIC-type buyer needs only its registration type and province. Such bills can be validated and submitted as soon as the seller's own setup is complete. `scripts/test_basic_flows.py` suite 3b covers five buyer shapes on both bills and challans.
- **2026-10-29:** The system administrator can add print designs that every company sees as starters. A shared starter appears in the Starter Gallery and the template picker beside the designs shipped with the app, tagged "Added by administrator", and applies like any other starter. It is added, changed, hidden or removed through MCP (`list_starter_templates`, `get_starter_template`, `prepare_starter_template` + `commit_action`) or the `/api/starter-templates` API, by the system administrator only. A design with script, or with anything that looks like one company's data (NTN, CNIC, STRN, phone, e-mail, a logo image), is refused; merge fields the document type lacks must be accepted explicitly. Migration `AddStarterTemplates`.
- **2026-10-29:** Fund Transfer and Journal Voucher templates can be made and saved. Their 4 starter designs each were in the code but never registered, the server's template-type allowlist (`Helpers/PrintTemplateTypes.cs`) refused both types, and the editor listed neither, so these screens could only print the built-in layout. Both now appear in Print Templates, the starter gallery and the editor with their own merge fields and preview sample. The editor also adds any code-catalog merge field the database lacks for every type, which fills the near-empty Receipt and Payment sidebars too.
- **2026-10-29:** MCP can print documents. The new `get_document_render_bundle` tool returns a document with its company's own template, print data and images, signed or unsigned, and `myapp-frontend/scripts/print-document.mjs` turns it into a PDF and prints N copies. It is on for everyone who already has MCP print data and goes away when that is removed. The print suite's permission fixture was also brought in line with the rule that only the primary admin may put MCP keys into a role.
- **2026-10-27:** An invoice excluded from FBR now reads that way. Its status says **Excluded from FBR** ahead of every pre-filing step (it used to show "Needs adjustment" when it had never been classified), the card carries a short note, and on the Invoices tab the only action left in view is **Include in FBR**: Adjust invoice and View FBR are hidden until it is included again. View and print stay in the ⋯ menu. Same in the table view.

- **2026-10-27:** Connecting an AI agent with every permission ticked no longer fails with "An unexpected error occurred". Fourteen scopes join to 206 characters, past the 200-character `Scopes` column on MCP tokens and sign-in codes, so the save was refused once `fbrexclusion.write` was added. Both columns are now 500 (`20261027101725_WidenMcpScopes`). `scripts/test_mcp_oauth.py` approves with every offered scope and checks the token carries them all.

- **2026-10-27:** Quote, Sales Order, Bill (No Challan) and Bill from challans gain an **I'll enter [Unit price] [Line total]** switch above the lines. The figure the operator types is an input and the other is worked out and shown read-only (grey, calculator mark, skipped by Tab), so 500 grams sold for 450 is typed as 0.5 and 450. The choice is remembered per screen. On a quote "Line total" means the amount before discount; the discounted figure shows under it. Flipping the switch keeps every line's figures. Quote and order unit prices are widened to 12 decimals, as bill prices already were, so a rate worked out from a typed total (1000 over 3) saves back to that total instead of 999.99 (`20261026194822_WidenQuoteOrderUnitPriceTo12Decimals`). `scripts/test_line_amount.mjs` now 35 checks.

- **2026-10-27:** "Exclude from FBR" is now a hard stop, and AI agents can apply it. An excluded bill is refused by FBR validate and submit on every path (single, Validate All / Submit All, the FBR sandbox and MCP); before, only the bulk buttons skipped it. The per-bill Validate / Submit buttons are hidden on an excluded bill. New MCP tool `prepare_fbr_exclusion` (scope `fbrexclusion.write`, permission `invoices.fbr.exclude`) excludes or includes chosen bills, or every bill in a date range ("every bill up to today"), through the Bills screen's own toggle, so stock and ledger follow exactly as on screen. Bills already submitted, being submitted or with an unconfirmed FBR outcome are never touched, and are re-checked at commit. `scripts/test_mcp_fbr_exclusion.py`.

- **2026-10-26:** The Item Catalog is split into **Bill categories** (no HS code; used on commercial bills and challans) and **FBR classifications** (complete HS code; used when preparing FBR invoices), each with its own tab, add button, search and wording. A bill category saves without an HS code, FBR unit or sale type; an FBR classification requires a complete HS code, and its unit is now a chosen default rather than locked to FBR's suggestion. The Item form closes on Escape and keeps Tab inside the dialog. Import Data explains the split: on the Items sheet a blank HS Code imports a bill category, a supplied one an FBR classification. Choosing a different FBR unit per filing row stays with the existing filing-row picker.

- **2026-10-25:** Reports redesigned (screen and output only; no figure, filter or permission changed). Every accounting report and the Reports menu (Sales Report, Tax Sheet, Outstanding Ledger, Document Lines, Invoice Sales Detail) now opens with one compact bar (title, company, provenance, actions), slim filters and a single band of totals, and the rows fill the rest of the window with a sticky column header and a pinned totals row; phones get cards and a normal page scroll (`Components/reports/ReportWorkspace.css`, `ReportChrome.jsx`). A **Columns** chooser on every report hides the columns a user does not want, remembered per report, and Print, PDF and the accounting Excel follow it. Print and PDF use the company's own letterhead from its default Bill template, now with the logo embedded, and the Sales Report, Tax Sheet, Outstanding Ledger, Document Lines and Invoice Sales Detail gain Print / PDF on that letterhead (`utils/reportPrintKit.js`). Excel exports from these screens carry the letterhead (logo, name, address, NTN / STRN) in the template's header colours (`Helpers/ReportExcelLetterhead.cs`); it is opt-in (`letterhead=true`), so any other caller gets the workbook it always had. The Invoice Sales Detail workbook is unchanged.

- **2026-10-25:** Clients and Suppliers (Configuration) redesigned. One grid lists every party, and a shared one carries a **Common** tag with its companies and edits through the Common form, replacing the separate Common panel. Cards show the registration badge, NTN / STRN / CNIC, contact details and an "FBR details missing" flag. The toolbar searches name, NTN, CNIC, phone, email and address and filters by Common or registration type. The client, supplier and both Common forms share one header and section layout (`Components/party/`); their fields and validation are unchanged. For FTN the client NTN field now reads "NTN / FTN".

- **2026-10-24:** A customer's NTN is required only when its registration type is Registered. For FTN, Unregistered and CNIC the client form (including the inline Add Client on challans, bills, quotes and orders) now shows the NTN field as optional, and Import Data accepts those customers without one. An NTN given there is stored in the existing `NTN` field and prints through the existing `{{clientNTN}}` / `{{buyerNTN}}` merge fields. Suppliers are unchanged. Onboarding harness now 99 checks.

- **2026-10-22:** A company can no longer end up with two customers, or two suppliers, of one name. Simultaneous saves of one name (a double-click) both passed the duplicate check and both inserted; the check and the save now run under a per-company lock (`Helpers/PartyNameLock.cs`), names are stored trimmed, and a name that differs only by case or outer spaces is refused on create, copy to companies and rename. `scripts/test_party_name_guard.py` (8 checks).

- **2026-10-22:** FBR purchase import no longer creates the same supplier twice. The preview matched sellers against the suppliers that existed before the commit, so a file with several invoices from one new seller created one supplier per invoice (production had duplicate suppliers from this). The committer now re-checks the company by NTN, then name, before creating, and reuses what it finds. `scripts/test_fbr_import_supplier_reuse.py` (10 checks).

- **2026-10-21:** The attachment clip with its count now also shows on Withholding Tax Receipts (cards and table) and Transfers, and tapping it opens that document's files. The clip on every list is now a full 44px tap target without making rows taller. Pinned by `myapp-frontend/src/Components/AttachmentBadge.test.jsx`.

- **2026-10-21:** MCP tenant isolation is swept end to end. `scripts/test_mcp_tenant_sweep.py` reads the full tool list and tries every tool against a company the caller was never assigned, every id argument with another company's record, scans every read for the other company's names, and checks plan theft and revocation. Two gaps closed: a user's own MCP activity history no longer shows a company once it is unassigned, and a repeated idempotency key re-requires the read right before showing a stored update plan. The isolation, documents and reports suites run again: since MCP access became premium, the primary admin, not a tenant administrator, adds the MCP roles in their setup.

- **2026-10-21:** The hosted MCP connector can prepare suppliers, catalog items and a bill's FBR classification, and validate a bill with FBR. `prepare_supplier`, `prepare_item_type` and `prepare_bill_tax_filing` (with `get_bill_tax_filing` to read the rows and version) use the same prepare / approve / commit cycle as the other writes and commit through the screens' own services. Each sits behind a new token scope (`suppliers.write`, `itemtypes.write`, `taxfiling.write`) and the screen permission. `validate_bill_fbr` needs an agent token with the separate `fbr.validate` scope, never submits, and is capped at 30 per user per hour. Pinned by `scripts/test_mcp_masters_taxfiling.py` (56 checks), including cross-company ids, the duplicate-item guard and the consultant quantity right at commit.

- **2026-10-21:** The built-in Sales Quote default fills one A4 page, so its Authorized Signatory line sits at the foot of the page in both Print and Export PDF instead of right under the totals. A quote longer than a page keeps the signature once, after the totals on the last page. The page height is set twice: under `@media print` for the browser's 12mm margins, and under `@media screen` for the export, which lifts print rules into its 796px canvas.

- **2026-10-21:** Sales quotes print an Image column only when a line has a photo. The quote print data carries `hasLineImages` (as on Customize); all 15 quote starters and the default wrap the column in `{{#if hasLineImages}}`, and drop their blank filler rows when photos are shown, since photo rows are tall. A photo-free quote prints exactly as before. Pinned by `myapp-frontend/src/utils/quoteImageColumn.test.js`.

- **2026-10-21:** Roles & Permissions follows the sidebar more closely. The first section is now "Dashboards" with Overview and Inventory (the stock dashboard, where every stock action is taken), so stock permissions are no longer filed under Purchases; the units / item-description / merge-field lists are labelled "Units & Lookups" to match the Units screen. Grouping only — no permission key changed, so no role gains or loses a grant.

- **2026-10-20:** Tax filing rows that FBR cannot tell apart are caught before FBR sees them. Two rows with the same HS code, description, unit, sale type and SRO (differing only in quantity and amount) are refused when the consultant saves them, with the rows to merge named; the same check runs on the final payload before preview, validation or submission. FBR's own "DUPLICATE INVOICE EXISTS" item error now says it means a repeated item, not a repeated bill number (Hakimi INV-3973). Rule in `Helpers/FbrDuplicateItems.cs`, pinned by `FbrDuplicateItemsTests` and the filing-rows SQL test.

- **2026-10-20:** Fixes the Bills / Invoices list failing to show a commercial (No tax or SRB) bill: its "Outside FBR" status pill used an icon that was never imported.

- **2026-10-19:** The Home and Accounting dashboards are redesigned. Home splits period activity (sales, purchases with the local-purchase share shown inside them, money collected, money paid out, GST net) from today's position (what customers owe, what is owed to suppliers, challans waiting to be billed). It adds a 12-month sales and purchases chart, a "Needs attention" list (overdue balances, unbilled challans, challans needing FBR setup, bills with no actual cost, FBR failures), the largest customer and supplier balances, and quick actions that open each page's own create form (`?new=`). Accounting adds gross profit, a 12-month revenue, cost of sales and gross profit chart (the Monthly Profit report), aging bars, the largest customer balances and Supplier Payables' own balances. Every tile opens the report or list behind it, filtered to the period or party. All figures come from the existing reports and aging (`GET /dashboard/kpis` and `/accounting/summary` gained fields; no schema change). Inventory is unchanged.

- **2026-10-19:** Partial bills. A bill made from challans can leave individual challan lines out: untick a line on Create Bill, or on Bills → Edit → Manage challans. The line moves to a new row of the same challan number that stays billable (both rows show PARTIALLY BILLED). Billing it later onto the same bill, removing the challan, or deleting/voiding/reversing the bill joins the rows back into one challan. Line ids never change, so costs and supplier purchases follow the line; a line on a paid or entered supplier bill cannot be left out. Changing a bill's challans stays limited to bills not yet submitted to FBR. Copying a discounted quote line keeps its discount in a quote and takes the net price anywhere else.

- **2026-10-19:** Sales quotes take discounts before GST, either on a line (10% or a rupee amount, with an optional reason such as an old item taken in exchange) or on the whole quote. The line's discount prints under its description on every quote design, and the whole-quote discount prints as its own row above GST. A bill made from the quote's sales order takes each line's discounted price; the whole-quote discount shows on the bill form as a reminder instead of changing prices. The quote form shows lines as cards below 1,000px, and the quote view shows them as cards on phones.

- **2026-10-19:** A PO format can be created from a scanned PDF or a photo. When a sample PDF has no text layer, the Add PO Format dialog reads it with the same browser OCR that PO import uses, and the server lays out the words by the same rule (`PoLayoutText.FromOcrPages`, new `POST /poformats/fingerprint-ocr`). A format saved from a scan therefore matches that scan on import.

- **2026-10-19:** A bill made from several challans of the same PO prints the same item once, with the quantities and amounts added, on the bill print, PDF, Excel and customer portal. Lines merge only when PO, description, unit, rate, item type and HS code match; the bill still keeps one line per challan line underneath.

- **2026-10-19:** Supplier and actual cost on a challan or bill line now book the supplier purchase on save: one purchase per supplier, kept in step with later edits until it is paid or credited, on new, billed and FBR-filed challans, standalone bills, sales-order challans and PO imports alike. The "Save & preview supplier purchases" step, the costing dialog's purchase review and the separate challan "Costs & suppliers" button are gone. A supplier bill entered on the Purchase Bill form takes precedence over the booked purchase; closed accounting periods refuse the change. Existing preview-made purchases become automatic.

- **2026-10-18:** Local (non-inventory) purchases share one quantity pool per sale line. The Purchase Bill form links to a challan or a sale bill (search, add selected or all remaining, partial quantities). A challan-backed bill line books against its challan line. The costing dialog takes a partial quantity per line, and both paths refuse more than is left, including two saves at the same moment. Actual cost is now recorded purchases plus the estimate for what is still to buy, so a saved estimate no longer re-prices bought quantity. An unpaid, uncredited linked purchase can be edited and is re-checked. A sale line cannot drop below what suppliers were paid for. "Local purchase" shortcuts are on challan and bill rows, inside the costing dialog and on Purchase Bills. Fixes a challan with one linked bill showing its other lines as fully purchased.

- **2026-10-17:** Add reviewed MCP edits for existing print templates, with explicit write scopes, company and permission checks, sanitized previews and stale-edit protection.

- **2026-10-17:** Restart empty document series at the configured starting number, including when the first saved document uses Custom numbering. Preserve the Auto cursor for nonempty series.

- **2026-10-12:** Distinguish initial invoice adjustment from consultant re-review. Only filing changes invalidate prior consultant work; freight, notes and supplier costs preserve it. Retain legacy filing history when adjusted source lines are removed.

- **2026-10-12:** Add a supplier-grouped purchase preview to challan creation and editing, with zero GST by default, editable per-supplier GST, bill date and reference, duplicate/stale-preview protection, and purchase source filters. Trader creates descriptive supplier payables without stock movements; Customize retains challan item types and its inventory rules.

### 2026-10-12

- Improve Trader receipts and payments: create bank/cash accounts from the form, group saved allocations before unpaid documents, preserve cheque status, handle bounced cheques consistently, and enable built-in vouchers.

- **Independent tax filing rows.** Every Trader company can combine selected bill groups under one HS classification, keep groups separate, or separate a group into its original lines. Consultants enter filing quantity and exact amount excluding tax, with a live reconciliation to the bill subtotal. Original bill lines, stock and accounting remain unchanged. Saved filing rows drive tax invoice printing, FBR payloads and tax reports; changed bills require fresh review, concurrent edits are refused, and submission locks stay enforced.

### 2026-10-10

- **Gross Profit, Monthly Profit and Customer Profitability reports.** The three Management reports under Accounting → Reports are now built. Gross Profit shows revenue less cost of sales account by account, with the gross margin, against the period before it, and agrees exactly with the Profit & Loss. Monthly Profit gives revenue, cost of sales, gross profit, gross margin, other expenses and net profit for each month of the period — each month equals the Profit & Loss for that month, and the totals equal it for the whole period. Customer Profitability lists each customer's revenue (net of credit notes), cost of goods sold, gross profit, margin and invoice count, most profitable first, from the invoices and credit notes posted against them; anything on the Profit & Loss that no customer's invoice carries (a manual journal, a discount, a bill withdrawn at FBR, purchases charged straight to cost) is shown on its own "Not attributed to a customer" row so the totals still match. Click an account for its ledger or a customer for their Customer Ledger; all three export to Excel, print, save as PDF and lay out for a phone. Cost of goods sold is recorded only for stock-tracked items, and each report says so. The Profit & Loss's own note about cost of sales is corrected to match: it no longer says a sale does not move the cost of its goods out of stock.
- The Gross Profit, Monthly Profit and Customer Profitability cards under Accounting → Reports no longer claim that cost of goods sold is not recorded. Each sale has posted the cost of the stock it takes out since 2026-09-23; the cards now say only the reports themselves are still to be built, and point to the Profit & Loss for those figures.
- **Dashboards in one place, a fuller accounting dashboard, an Accounting Guide and statement shortcuts.** The sidebar's new Dashboards group holds Overview, Inventory (the Stock Dashboard, moved out of Purchases) and Accounting (the old Accounting → Overview, whose address still works). The accounting dashboard now shows each bank and cash account behind the Cash & Bank total, receivables and payables broken into age buckets, receipts and payments for the period, uncleared cheques in and out (with those due within 7 days), the latest receipts and payments, income / expenses / net profit and the tax positions, and the ledger's health at its foot with a Rebuild ledger action for administrators. Each card opens the report behind it on the same period. Viewing it takes the new "Accounting → Dashboard → View" permission, given automatically to every role that could open the old overview. Accounting now ends with an in-app Accounting Guide, and every client and supplier card has a Statement button that opens that party's statement (for roles that can read the accounting reports). Opening an individual report from Accounting → Reports no longer stops at a "no access" page.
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
  - Tax-claim summaries, a challan's sales-order links, a goods receipt's supplier and a receipt's adjustment account are checked against the company.

### 2026-10-09

- Merge current Trader into the selectable-theme branch, preserving Classic and Workspace alongside current billing, OAuth, security and accessible admin workflows.
- Expand Trader Complete Edition accounting with transfers, bank reconciliation and statements, purchase debit notes, voucher printing and detailed reports. Add inclusive tax and settlement adjustments while preserving company access boundaries.
- Verify restored local database upgrades and update accounting test fixtures for private tenant roles and expanded edition permissions.


### 2026-10-09

- Separate receipt/payment party buttons from the picker and improve spacing between related controls.

- Improve receipt/payment document search and modal readability; fix the Trader party picker without changing allocation calculations.

- Show emails the way Gmail does: an email's own formatting (tables, bold, links) now displays in the Email Workspace instead of plain text only. It runs in a locked-down frame where nothing the sender wrote can run; links open in a new tab, and images from the sender stay hidden until you choose Show images, so opening an email does not tell the sender. Plain-text emails read as before.
- Preview email attachments without downloading them: each attachment is a card (a thumbnail for photos), and clicking one opens a full-screen viewer for PDFs, pictures, Excel sheets (every tab), CSV and text files, with Download, next / previous and Esc to close. Other file types, and web pages sent as attachments, offer Download only.
- Item rows' Copy button is now the same small teal copy icon beside the Remove button on every form (quotations, sales orders, bills, the standalone bill, purchase bills, goods receipts). It used to be a word that wrapped onto two lines in narrow tables, in a different style on each form.
- Redesign the Email Workspace: inbox rows show the sender with a coloured initial, a short received date and a coloured status chip; the open enquiry has a header with sender, full date and status, its Keep / Ignore / Prepare actions stay in reach at the top, and the panes fill the screen. On a phone the list and the reader are separate views with a back bar. What each button does is unchanged.
- Add motion and feedback across the admin: sidebar links nudge on hover, active markers grow in, opening a group cascades its links, the user menu drops in; every shared dialog dims the page and rises into place; toasts slide in; buttons give press feedback and show a clear keyboard-focus ring. All of it switches off under the operating system's reduced-motion setting.
- Animate the dashboard's KPI figures counting up to their value, keep them on one line, fit the donut's total inside its ring, and give the Sales by Client legend room for client names.
- Fold rarely used actions on Bill, Invoice and Challan cards and tables into a "⋯" menu, so a card's buttons fit on one row. Every action is still there behind the same permissions, and the menu works from the keyboard.
- Line pages up: about 20 pages added their own padding inside the app's, page titles (reports, FBR Monitor, the dashboard) no longer centre themselves, card totals no longer split "Rs." from the figure, and company pickers can no longer push a phone page sideways. The breadcrumb shows the current page in bold.
- Remove the starter template's purple accent and the drop shadow and hover jump it gave every button.
- Tighten the document dialogs: on Delivery Challan, Edit Challan, Purchase Bill, Sales Quote, Sales Order and Bill (No Challan), the number, the source picker and "Copy from a document" share one row, and "New Client" sits beside the client picker instead of on a line of its own.
- Rework "Copy from a document": type and search on one line, a clear message when there is nothing to copy (or nothing matches the search) instead of an empty list and pager, paging only when there is more than one page, and the chosen document's lines as a tidy list with an "Add selected items" button that shows the count.
- Space the Customer picker from the upload tabs in Import Customer PO and Import Enquiry / Demand.
- Fix sidebar groups being cut off when they hold many links (FBR Monitor was cut in half under Configuration): a group now opens to its full height, and the sidebar scrolls the current page's link into view.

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

- Add company-scoped MCP email enquiry tools: review mail, approve Keep/Ignore, supply explicit item prices and approve one quotation through existing OAuth and per-user tool grants.

- Add reviewed attachment item extraction and local browser OCR to Email Workspace, with explicit append/replace, company catalogue suggestions, customer quotation prices and permission-gated purchase costs. Keep quotation creation under user approval.

- Add the optional Email Workspace module with company-scoped Gmail connections, enquiry review and quotation conversion; keep existing navigation unchanged for users without access.
- Expose `{{site}}` on commercial Bill and Sales Tax Invoice prints and in the template editor. Combine distinct linked-challan sites; preserve the existing Bill `{{concernDepartment}}` field.

- Group consultant editing by effective item type and initialize tax units from its catalog UOM. FBR uses the adjusted classification independently of print settings. Companies printing individual tax invoice lines retain commercial descriptions, quantities, prices and units; grouped tax prints use the consultant view. Commercial bills and challans keep their original units.

- Keep sales orders, challans and bills linked through edits. Order screens manage editable challans; confirmed order rate/detail changes can update existing editable documents. Delivery and billing status closes or reopens orders automatically, while explicit manual closure remains visible. Bills with unlinked challans can create a delivered, billed order for record keeping, including filed bills without changing their filed values. Submitted, submitting and uncertain bills remain locked.

- Require explicit consultant review after challan changes or edits to a previously adjusted bill. Preserve existing adjustments for review, show the next action, allow saving progress, and block FBR validation/submission until the latest complete bill is reviewed and totals reconcile.

- Add **Manage challans** to bill editing before FBR submission: search the customer's available challans, enter rates for added items, and remove or replace linked challans without deleting their source documents. Preserve retained lines and filing adjustments, recalculate taxes and balances, and reflow stock and journal entries atomically. Reject stale selections, unavailable or foreign challans, empty bills, locked periods, active notes, reductions below allocated receipts, and edits while FBR submission is in progress or uncertain.
- List delivery challans and bills/invoices newest-created first, independently of custom document numbers. Record UTC creation time for new challans and retain insertion order for historical challans. Return to the first page after creating, importing or duplicating challans.

- Allow ten failed sign-in attempts, show remaining attempts and lock expiry, exempt the seed administrator, and let only the seed administrator see blocked accounts and unlock users.


### 2026-10-05

- Add suppliers directly while creating or editing delivery challans using the shared supplier form, automatically select the new supplier, and clarify actual cost as a per-unit price.

- Restrict MCP catalog configuration to the seed administrator, with a searchable user picker, account identity and company context. Users connect AI applications through OAuth and can review or revoke their connections.

- Reserve premium MCP grants for the primary admin, retain user self-service narrowing and company/role checks, and add a public OAuth setup guide linked from login.

- Record receipts and payments for clients, suppliers or named other contacts, with document settlements, advances/refunds and split income/expense accounts. Validate company ownership and post advances to party balances without treating direct income/expenses as receivables or payables.

- Copy editable document details or selected line items into new sales/purchase documents, and duplicate unlocked lines in place. Keep fresh numbers and dates without copying payment, FBR or order/delivery links.

- Add company-specific Print and PDF exports to all seven accounting reports, using the bill/invoice letterhead, fonts and table colors with 12 mm margins and repeated column headings.
- Show freight/cartage below GST in commercial bill creation and edit totals when a charge is entered.
- Add optional freight/cartage charges to commercial bills, including creation, editing, printing, template fields, customer balances and accounting. Sales-tax and FBR totals exclude freight. Existing bills default to zero freight.


### 2026-10-04 — Flexible billing from challans

- Bill client challans with or without a PO, group deliveries by PO number/date, and save optional bill-time PO details back to every selected challan atomically. Normal billing also accepts incomplete FBR setup; FBR actions stay hidden until the bill is ready.

- Verify required MCP read tools without restricting the catalog to an obsolete exact list; cover no-PO bill preparation.

### 2026-10-03 — Invoice read reliability

- Isolate PDF template styles from the live screen so downloading a challan from cards or tables cannot squeeze the application layout.

- Keep application files in place during Trader deployments, show maintenance until the upload completes, and queue overlapping deployments.

- Allow a custom challan number to be reused for different clients in the same company; check availability against the selected client on create and edit. Automatic numbering stays company-wide.

- Port the invoice-read fix from Importer: load invoice lines and delivery challans in separate queries to reduce database memory pressure on lists, details and prints. Preserve the Trader FBR and handover filters, and make page ordering stable when document numbers tie.

### 2026-09-27 — Import Data knows a business by its NTN

- **A customer or supplier whose NTN is already on file is skipped**, even under
  a different spelling of its name ("ACME" and "ACME Pvt Ltd"), and the preview
  names the record that already holds the NTN. Two rows in one file sharing an
  NTN are refused as the same business. NTNs are compared as their 7 digits, so
  `1234567-8` matches `1234567`; a row without an NTN is matched by name only,
  as before. The sample's Start Here sheet says so.

### 2026-09-27 — Import Data: onboard a company from one Excel file

**Configuration → Import Data** brings a new company's master data in from a
single workbook, or one kind of record at a time.

- **The sample says what goes where.** Download a workbook with a sheet per
  choice: Customers, Items, Suppliers, Opening Stock. Red headings are
  required, orange are required in some cases (NTN for a Registered customer,
  CNIC for a CNIC customer), grey are optional; row 2 under every heading says
  what to type, with an example. Province, registration type, sale type and unit
  are dropdowns. Only what FBR submission or a printed document uses is asked
  for.
- **Nothing is saved until you have seen the result.** The upload is checked
  first: per sheet, what will import, what imports with a warning (no HS code,
  no address), what already exists and is skipped, and what needs fixing, each
  with its row number and the reason naming the column.
- **Existing records are never changed**, so the same file can be uploaded
  twice safely. Rows that need fixing never stop the good ones; **Download rows
  to fix** returns them in the same layout, ready to correct and upload again.
- Items are created through the Item Type form's own checks (HS code validated,
  unit suggested from the HS code when left empty); opening stock can name an
  item from the same file.
- **Import from Excel** on Customers, Suppliers and Item Types opens the screen
  on that sheet alone.
- New permission `onboarding.import.run` (Administrator has it); each sheet also
  needs its normal create permission.

### 2026-09-27 — Import a PO from a picture, and more PO layouts read

- **Import a PO from a photo, a screenshot or a scanned PDF.** Sales Order,
  Sales Quote and Delivery Challan → Import PO now take PNG, JPG and WEBP as
  well as PDF, and a PDF with no text layer is read as a picture
  automatically. The text is read in the browser (tesseract.js, served by this
  site — no outside service), laid out by the same rule a PDF gets, and matched
  against the SAME saved PO formats, so no new format is needed for pictures.
  A tilted photo is straightened first. The review screen says the lines were
  read from an image and asks the operator to check every description and
  quantity before saving.
- **A quantity that carries its unit in the same cell** (`300.00 PIECE`) is
  read, a vertical watermark is no longer glued onto descriptions, and a
  decorated total line (`Total>>>>>>`) ends the table.
- **A PO format still matches when the PO's own data differs**: a timestamp's
  AM/PM and colons inside an item description no longer count against it.
- **More PO table layouts read correctly**: a quantity shifted by an extra or a
  missing cell, footer lines like `GST (18%)` and `SUB TOTAL`, empty grid rows,
  and prices written `Rs15` are no longer mistaken for items or units.

### 2026-09-25 — Multi-line descriptions, document notes, supplier costs on challans, Document Lines

**Item descriptions are multi-line on every line editor**, including Edit
Challan, which used to offer a single-line box. Enter adds a line break
(Ctrl+Enter still moves to the next line item); `<b>`, `<i>` and `<u>` work.
Descriptions keep their line breaks on screen, in the older print layouts, and
in saved templates that still print a plain `{{this.description}}`.

**Documents carry optional formatted notes.** Challans, bills, sales tax
invoices, purchase bills, goods receipts, receipts and payments get a Notes box
with bold / italic / underline and a preview. The default challan, bill and tax
invoice print them; every template can add them with `{{{richText notes}}}`.

**A challan can record where each line came from and what it really cost.** The
Private supplier and cost panel on New Challan (typed, or delivered from a Sales
Order), Edit Challan and PO Import takes an optional supplier and actual unit
cost per line. It is internal only and never prints. When every line has both,
saving offers to create the unpaid purchase bills, one per supplier; nothing is
created without that confirmation, and a repeated confirmation returns the same
bills rather than duplicating them. The bills post to the ledger like a
hand-made purchase bill. While those bills exist the challan's lines are
locked. Purchase bills raised this way are marked "From delivery challan".

**Document Lines** (Reports) lists the line items of quotes, orders, challans,
bills, tax invoices, credit / debit notes, purchase bills or goods receipts for
a week, a month or a custom range, and copies them for Excel or downloads an
`.xlsx`. Challan lines can show the supplier, actual cost and profit columns.
Each list screen links to it at the top and bottom.

**Fixed:** the default bill printed a literal `\u2014` instead of a dash when a
bill had no PO number.

Migrations `AddDocumentNotes` and `AddChallanPrivateProcurement` add nullable
columns and indexes only.

### 2026-09-22 — A company saves with a name, and New Company works again

**Fixed a break we shipped.** Retiring the tenant-isolation switch left the
company form sending `isTenantIsolated: null` on every save. The update path was
made to accept that; the create path was not, so the value could not be read
into its boolean and the whole request failed — New Company was broken in
production with "The JSON value could not be converted to System.Boolean". Both
paths now accept the field's absence, and the form no longer claims a value for
a setting it does not show.

**Creating a company now asks for a name and nothing else.** The FBR seller
registration number was required to save, which blocked anyone who just wanted
the company on file and meant to do the FBR onboarding afterwards. It is
optional now — and still format-checked the moment something is typed, because a
wrong number fails at FBR rather than here. Nothing can be filed while it is
blank: delivery challans stay in **Setup Required** and no invoice reaches PRAL,
so the reminder comes from the workflow instead of a form that refuses to save.

### 2026-09-21 — The HS code reaches the bill, not just the tax invoice

The Bills tab has no item-type picker, so a bill line usually carries no HS code
at all — the classification is made on the Invoices tab by the tax consultant,
against the grouped item type. The Sales Tax Invoice already showed that code.
The Bill now shows it too, and it is the **only** thing the Bill takes from the
consultant's overlay: quantity, rate and line total remain the commercial bill's,
because that is the document the buyer signs for goods received. Both render as
`{{this.hsCode}}` inside the items loop.

Also confirmed and pinned: **selecting the item type is enough to file.** FBR
readiness is judged on the effective line and asks for HS code, sale type, UOM
and a positive unit price — quantity is never consulted. A consultant who picks
an HS-coded item type and decides nothing needs adjusting has given a complete
answer, and the original quantity is what gets filed. That already worked; it now
has a test so it keeps working, and so a customer can have the HS code on their
bill without anyone having touched the quantities.

### 2026-09-21 — The audit log is scoped to the tenant, and administrators only see roles they can grant

**The audit log was one unscoped table.** A single permission, `auditlogs.view`,
read every tenant's activity — contained only because no tenant role carried it.
`AuditLog` already had a company column, so scoping took no migration: a caller
now sees rows for the companies they can reach, and the primary admin sees
everything including the company-less platform rows (login failures, startup).
A tenant's log is therefore honestly partial rather than misleadingly complete,
and **Tenant Administrator** can now hold the key at all — which is why it was
held back before.

**A role you cannot grant is no longer offered.** Every built-in role was visible
to everyone, which is what lets a tenant administrator hand out the edition they
are on — and also showed them the ones they are not. An administrator on Sales
Edition saw Administrator and Complete Edition in Manage Roles, ticked one, and
got a refusal on save. Visibility now means grantability: in your tree, and
everything it grants is something you hold. It also means a staff account put on
a higher edition by someone above keeps it when a lower administrator edits the
part of the set they can see.

### 2026-09-21 — The tenant-isolation switch decided nothing, and said otherwise

`CompanyAccessGuard` has been fail-closed for some time: a user reaches exactly
the companies granted to them in Tenant Access and no others. `IsTenantIsolated`
plays no part in that. Three places still described the older behaviour, and the
worst was the Tenant Access screen's own help text — "only takes effect on
companies marked Tenant Isolated; open companies stay visible to anyone with the
right RBAC permission". Read that while auditing production and you conclude
there is a leak. There is not.

The switch is **retired from the company form** and the Isolated/Open badges are
gone from Tenant Access, which now says the true thing: tick a company to grant
it, no ticks means no access, only the primary admin bypasses. The column, the
permission key and the API field remain — the flag is the historical record the
one-time access backfill keyed on. The update field is now nullable so a form
that no longer sends it means "leave it alone" rather than "set it false".

### 2026-09-21 — Four tenant leaks closed, and dropdowns stop asking for screens

**Four places trusted a company id the caller supplied.** The worst was the item
catalog: `GET /api/itemtypes?companyId=` decorated each row with that company's
**on-hand stock**, carried no permission requirement at all, and never checked
that the caller could reach the company — so any signed-in user of any tenant
could read another tenant's inventory. The PO-format list returned **every**
tenant's formats when no company was named, and the row carries the company and
client names. Fetching a PO format by id worked for anyone. And creating or
editing an item type took a company id that decides **whose FBR token** calls
PRAL, unchecked.

All four are closed, and two scripts now stand watch.
`verify_tenant_scope.py` reads every controller action that names a company id
and fails unless it asserts it — deriving a set from the caller on some other
branch does not count, which is precisely the shape that hid the item-catalog
bug. `test_tenant_leak_sweep.py` puts real users of **both editions** in front of
a company they were never granted and tries every company-scoped read, plus the
id-in-the-path variety. It proves each probe answers for the seed admin first,
so a mistyped URL cannot pass as a refusal — three of its paths were wrong on
the first run and were silently "passing" until that check existed.

**A dropdown is not the screen that manages what it lists.** Filling the buyer
picker required `clients.manage.view`, the key that opens the Clients *page* — so
a role built to raise bills, fully entitled to the bill form, hit a permission
error where the buyer name belongs. Buyers, suppliers and item types now answer
to whoever works with a document that names them, the way the GL account picker
already did. The company check is untouched: a narrow role fills every picker for
its own company and is refused every one of them for another.

**Tenant administrators, bounded by their edition.** A third built-in role,
**Tenant Administrator**, carries the administration keys and no product
features — create staff, build roles, grant companies — and is assigned
alongside an edition. What keeps it honest is a new rule: nobody may put a
permission into a role, or assign a role carrying one, unless they hold it
themselves. Every built-in role is visible to everyone, so without that an
administrator on the Sales edition could see Complete Edition in the picker and
assign it — to their staff, or to themselves. Visible is not grantable. The role
editor also now shows an administrator only the permissions they could actually
hand out, so a Sales administrator sees 142 of the 157 and no accounting at all.

**The role editor groups the way the product is sold.** Receipts and Payments
were filed under one "Accounting" block together with the ledger, straddling the
line between the Sales and Complete editions — the one decision an operator most
needs to see. They are now their own group. Customer Portals moved to
Configuration, where the sidebar has always kept it; the Reports group no longer
calls itself "Sales Report" while holding the Tax Sheet and the Outstanding
Ledger; and "Bill" is "Bills".

### 2026-09-19 — Accounting, the customer portal, and two editions to sell them in

**Double-entry accounting.** A chart of accounts per company (seeded from a
wholesale preset), a general ledger, manual journal entries with period close,
posting from every document that moves money, and the reports that read out of
it: balance sheet, profit and loss, party ledgers, aged receivables and
payables, cash book, expenses and a tax control sheet.

The ledger is **always on** — enabled at company creation, absent from every
DTO, with no toggle in the API or the UI, so there is no state in which a
document posts for one company and not another. `WriteEntryAsync` is the single
place an entry is written, which is what lets debits-equal-credits be an
invariant rather than a convention. Companies that predate the module are
brought up to date by a one-shot back-post marked in an audit row, so a rerun
is a no-op.

Two taxes came with it, both defaulting to **None** and charged only on an
explicit selection, with the resolved rate stored on the document so it keeps
the rate it was issued at. **Further tax** sits INSIDE the grand total, so the
sale has to be derived as `GrandTotal − GST − FurtherTax` and the tax posts to
its own liability account; get that wrong and it lands in Sales as revenue,
where the books still balance and the income statement is quietly wrong.
**Withholding** is deducted by the buyer — it never moves the grand total, it
changes what is collectible.

**Customer portal.** A customer gets a link that shows their own invoices and
nothing else. It is the only anonymous surface in the product and is treated
that way: scope comes from the token rather than from anything the caller
sends, every query filters on both company and client, the route carries a
document number resolved inside that scope, and every token failure — unknown,
malformed, disabled, revoked — returns one identical 404, because distinct
wording is an enumeration oracle.

**Two editions.** The build is sold as **Sales Edition** — the whole sales,
purchase, inventory and FBR product including receipts and payments — and
**Complete Edition**, which adds the accounting module. Both are seeded as
built-in system roles, so putting a tenant on an edition is assigning one role,
and neither can be edited or deleted into something else. Software
administration (users, roles, tenant access, audit logs) is in neither: role
editing accepts any permission key, so a tenant who could edit roles could add
the accounting keys to their own and walk straight through the boundary.

**Every screen is now behind a permission.** The sidebar already hid links an
operator could not use, but the URL still worked — typing the address of a
screen you had no rights to mounted the page and filled it with failed
requests, which reads as a broken product rather than a closed door. Each route
now names the permission that opens it, in one place, and the guard refuses
before the page mounts and names the key to ask for. It fails closed: a screen
added without that decision is refused, not allowed.

Suites: `test_accounting_chart.py` (103), `test_accounting_gl.py` (93),
`test_document_taxes.py` (67), `test_accounting_posting.py` (82),
`test_accounting_reports.py` (55), `test_customer_portal.py` (73),
`test_gl_backfill.py` (46), `test_edition_roles.py` (65) and
`node scripts/test_route_permissions.mjs` (142, offline).

### 2026-09-19 — Adjusting an invoice is now: pick the item type, type the quantity

The Invoices-tab edit opens with **Exact Line Total** already selected on every
grouped row, pre-filled with that group's total **from the bill itself**. The
unit price is derived and read-only, so the consultant's whole job is the two
things only they know: the item type that carries the right HS code (UOM and
sale type follow it), and the quantity actually supplied. The value never
moves, which is what the ±2 PKR total-preservation guard — and FBR — expect, so
Save stays available without any arithmetic on their side.

Re-classifying a group re-seeds the same bill total under the new item type, so
the total does not have to be re-entered after every re-pick. *Qty & Unit
Price* is still one click away when the price is what needs to change, and a
group switched back to it stays that way. Opening a bill and changing nothing
rewrites nothing: the lines are re-decomposed only when a quantity or a total
is actually edited.

### 2026-09-19 — A grouped quantity no longer leaves bill lines at zero

The Invoices-tab edit shows every line sharing an Item Type as **one row with
a summed quantity** — the shape FBR receives — and retyping that sum spreads it
back across the underlying lines, proportionally to their bill quantities. For
whole-unit items each share was floored and only the remainder handed out, so a
37-line bill of 137 units retyped to **61** left every 1-unit line at
0.45 → **0**, and Save refused with "Quantity must be greater than 0" about
lines the grouped view never shows.

The spread now finishes with a repair pass: a line left at zero takes one unit
from the largest line, so **no line ends at zero while there are at least as
many units as lines**. Retyping the same total still reproduces the original
lines exactly. A total the group cannot hold (fewer units than lines) is called
out under the quantity — **"needs at least 4 — one per line"** — and Save names
the item and the smallest total that works instead of the blind per-line error.
Both grouped methods, *Qty & Unit Price* and *Exact Line Total*, share the one
split.

Suite: `node scripts/test_group_quantity_split.mjs` (21 checks, offline — no
backend or database). Ported from the master line, where the bill that exposed
it lives.

### 2026-09-18 — Type the amount a line must come to, and the rate follows

**Both bill-creation screens take a Line Total.** Enter quantity and unit price
and the total computes, as before; or enter quantity and the **amount the line
must come to** and the unit price is derived from it. On the from-a-challan
screen the quantity is the challan's and cannot move, so there it is the total
that drives the rate. Whichever box was just typed is never rewritten under the
operator, and the bill subtotal adds up the amounts actually stated.

The rate is derived at the twelve decimals `InvoiceItem.UnitPrice` stores, which
is what makes the arithmetic honest: the server recomputes
`LineTotal = Quantity × UnitPrice`, so a two-decimal rate silently bills a
different figure than the one typed. 220,000 over 196 units at 1122.45 comes to
**220,000.20**; at 1122.448979591837 it comes to 220,000.00. That 20-paisa gap
was visible on a real Sales Tax Invoice, with the line and the total disagreeing
on the printed page.

**The Exact Line Total control is reachable on a single-line bill.** It lives on
the grouped row of the invoice edit, and grouping only rendered when a bill had
more than one line — so the one control that sets an exact total was missing from
exactly the bills that most often need it, including the one above. The grouped
row now renders whenever the Invoices tab does; the grouped/individual toggle
still appears only when switching would actually change what is listed.

Suite: `node scripts/test_line_amount.mjs` (23 checks, offline — no backend or
database), which pins the round trip rather than the formatting: every
total-over-quantity split it tries must reproduce the typed total exactly once
stored at two decimals.

### 2026-09-18 — An item type holding stock can no longer be deleted

Deleting an item type was blocked only by *pending documents*, on the reasoning
that "StockMovements carry the qty data we need regardless". That is true of the
ledger and false of the dashboard: the on-hand grid joins the catalog and skips
deleted rows, so deleting an item that still held goods made real stock vanish
from the screen while its movements kept listing underneath it.

It happened on a live company. An item type holding **134 units** was deleted,
and three things broke at once that looked like three separate bugs: On-Hand
showed nothing while Movements showed 330 in and 196 out; the bill whose FBR
overlay pointed at that item lost its classification in the edit form, because
the picker's list excludes deleted rows; and the out-of-stock warning then
landed on a different, empty item type. One deletion, three symptoms.

The delete now refuses while any company still holds stock of that item,
naming the quantity and where it is, and the same guard covers a line
reclassified **onto** the item by the dual-book overlay — previously invisible
to the check. An item type with no stock deletes exactly as before.

Suites: `python scripts/test_item_type_delete_guard.py` (5 checks, half of them
deliberately proving an empty item type is still deletable) and
`test_stock_itemtype_reflow.py` suite 7, which now pins both rules — the delete
is refused while stocked, and once the stock is zeroed the item still drops off
the grid, which is the behaviour that suite originally existed to protect.

### 2026-09-18 — A standalone bill's PO prints, and the sandbox demo buyer is one FBR accepts

**The PO on a bill raised without a challan now reaches the page.** A bill made
through **New Bill (No Challan)** keeps its own PO number — there is no challan
to carry one — but both print paths were assembling the PO from the linked
challans alone. So the field the operator filled in was stored, shown on the
bill card, and then printed as nothing. Bill and Tax Invoice prints now use the
same precedence the card already used: the bill's own PO when it has one, else
rolled up from its challans. The PO date had the same gap. No template change is
needed — `{{poNumber}}` and `{{#if poNumber}}` already exist as merge fields, so
wrapping the row shows it only when a PO is present.

**FBR Sandbox scenarios stopped failing two out of six.** The sandbox seeder
gave its demo Registered buyer the sample number FBR documents, which PRAL's
STATL lookup classifies as *unregistered* — so SN001 and SN008, the only two
scenarios that need a registered buyer, were rejected `[0205]` / `[0053]` on
every freshly seeded company while the four unregistered-buyer scenarios passed.
Two things were wrong: the seeder trusted the operator's own *Registration type*
when copying an NTN from a real client, and its self-heal only ran on companies
that already had real clients — never on a new sandbox company. It now asks PRAL
which client is genuinely registered and falls back to a number PRAL confirms,
so a fresh seed validates all six. A PRAL outage answers "don't know" rather
than "unregistered", so it can never churn a working number.

### 2026-09-18 — Print templates: create, switch and manage without the round trips

**Configuration → Print Templates** and the **Template Editor** now work the
way the day-to-day use of them wants to.

- **New Template is one dialog.** Pick the document type, give it a name (a
  unique one is suggested), and say what it starts from — the built-in
  default, a copy of one of your own templates of that type, or a starter
  design chosen from the gallery. **Create & open** writes the template and
  opens the editor on it. The old flow opened an empty editor with Save greyed
  out until you had typed a name.
- **The editor's Document Type dropdown is live.** Picking another type opens
  that type's default template on the spot (or the built-in default as an
  unsaved draft if the type has none yet), instead of walking back to the list,
  re-filtering and re-opening. Unsaved edits ask before they are discarded. A
  saved template's own type does not change — merge fields differ per document
  type — so reusing a design elsewhere is **Copy to…**.
- **Templates (n)** in the editor opens a manager for the current document
  type: open another, set the default, rename in place, duplicate, copy to
  another document type, delete, or start a new one — without leaving the
  editor. Deleting the open template falls back to the type's default.
- **Filters and the active tab survive leaving the page.** The document type,
  search, "Default only", and the Starter tab's search and sort are kept per
  company for the session, restored when you come back from the editor, and
  the card you were just editing is highlighted and scrolled into view.
- The list is **grouped by document type** with counts, an *Only this type*
  shortcut and a *New* link per group; the type filter shows how many
  templates each type has; only the card being acted on shows a spinner rather
  than every card locking; stamp upload is a proper dialog with a preview; and
  previews show a spinner until the page has rendered instead of a blank sheet.
- Duplicate and Copy now carry the source template's signature assignment
  across, as they were always meant to.

### 2026-09-18 — Choose the bill / invoice number, or let the sequence choose it

Both bill-create screens — **New Bill** (from a delivery challan) and **New
Bill (No Challan)** — now carry a **Bill / Invoice No.** field. It opens on
**Auto**, which is exactly what happened before: the next number in the
company's own sequence, allocated by the server when the bill is saved, so
nothing changes for anyone who does not touch it. The number is shown while
the bill is being written, with the company's prefix applied, instead of being
a surprise on the Bills list afterwards.

Switching to **Custom** lets the operator type the number. It is checked
against the company's existing bills as it is typed — an already-used number,
a zero and the FBR Sandbox's reserved 900000+ band each say so in plain words
and block Save, and a free one confirms what the document will print. The
server checks again when the bill is saved, under the same per-company
allocation lock the automatic sequence uses, and a clash there is reported with
the number in the message. A hand-typed number is never quietly swapped for a
different one.

Both screens share one control and one server path, so they cannot disagree
about what is next or about which numbers they accept. A custom number above
the current highest moves the sequence on; back-filling a gap below it does
not rewind. The old "Next bill #" hint was removed — it was computed in the
browser from the last number issued, so it disagreed with the real sequence
after the trailing bill was deleted.

**An existing bill can be renumbered too**, from Edit Bill — the same box, the
same checks, starting on the number the bill already has, and leaving it alone
is always valid. It is refused once anything has gone to FBR under that number:
a bill FBR accepted, one whose submission is still in flight, and one whose
outcome is unknown all keep their number, because ours has to keep matching
theirs. The form says which of those applies rather than just greying the box.

Suite: `python scripts/test_custom_bill_number.py` (47 checks, both create
paths and the edit path; `--db` adds the FBR-filed lock cases).

### 2026-09-16 — Match a bill exactly when adjusting an invoice, and print either item view

**Exact Line Total.** The Invoices tab lets a restricted role re-classify lines
and adjust quantity and price, under a guard that the bill's total must not
move — but landing on that total exactly was not actually possible. The grouped
row shows one unit price for several lines, and a rate rounded for display then
applied to every line drifts the total: 6,301 units at a displayed 219.5 makes
1,383,069.50 against a bill of 1,383,048.00, out by 21.50. Underneath, the unit
price column stored only 2 decimals, so even a correctly derived rate could not
be kept.

Each grouped row now offers a choice of adjustment method. **Qty & Unit Price**
works as before, with whole-number quantities and a rate carrying up to 12
decimals. **Exact Line Total** turns it around: state what the line must come
to and the quantity it covers, and the rate is derived from the two — by the
server, not the browser — with the unit price shown read-only at full precision
while that target is authoritative, and an explicit control to return to manual
entry. A target spread across several underlying lines is allocated
in whole paisa so the lines re-sum to it exactly, rather than each rounding
independently and leaving a few paisa unaccounted for. A figure that genuinely
cannot be reproduced from a whole quantity is refused, naming the closest
achievable amount, instead of quietly booking something else.

The totals panel now names the two figures it compares (Original Bill Total and
Adjusted Invoice Total, both before sales tax), says what the bill comes to with
sales tax added, and distinguishes an exact match from merely being inside the
rounding tolerance. The unit price column stores 12 decimal places
(`WidenInvoiceUnitPriceTo12Decimals`); sales tax and every printed money figure
stay at 2, and nothing sent to FBR changes — the filing carries line values, not
rates.

**Both item views on the Sales Tax Invoice.** That document rendered one item
table: the filed decomposition, grouped by the HS-coded item type at the
adjusted quantity and price. Templates can now render the bill's own view
instead, through `{{#each billItems}}` — grouped by the commercial item type,
which usually has no HS code, at the quantity and value the customer was
actually billed. Once a filing has been adjusted neither table can be derived
from the other, so both are published and the template picks one. Existing
templates bind only the filed view and are unchanged.

### 2026-09-15 — FBR sandbox scenario seeder: all six wholesaler scenarios validate

Seeding a new wholesaler company's FBR scenarios produced four bills FBR refused,
so a fresh company could only ever reach 2/6. The recipes carried values that read
correctly but are not what FBR accepts: a UoM taken from how the product is really
sold ("Litre") rather than from the HS code's own valid list ([0099]), an HS code
refused against the standard-rate sale type ([0052]), and a reduced-rate line with
no SRO/Schedule item serial ([0078]) and no retail price ([0090]). Each is now
corrected against a filing FBR actually accepted, and the seeder passes an
SRO/Schedule reference and its item serial together — FBR rejects either alone.
A newly created company with its own sandbox token and registration number now
validates 6/6 (verified on two companies, one filing under a 7-character NTN and
one under a 13-digit CNIC).

The Trader onboarding skill's setup notes were corrected to match the code: FBR
readiness needs the dedicated seller registration number, not an STRN (that
requirement was removed because it stranded genuinely fileable challans), and the
display NTN is not the FBR identity.

### 2026-09-15 — FBR logo renders on the tax invoice (embedded, not a served path)

The FBR Digital Invoicing logo was missing from submitted tax invoices — only the QR showed. The QR is an inlined base64 data URI, but the logo used a root-absolute served path (`/images/fbr-logo.png`), which 404s on a site rooted under `/admin/` (the Trader line) and also raced the first print. The logo is now embedded as a base64 `data:` URI (`Helpers/FbrLogoAsset.cs`), exactly as the QR already is, so it renders on any base path, under CSP, offline, and on the first print. One `PrintTaxInvoiceDto.FbrLogoUrl` default fixes Tax Invoice + Credit/Debit note prints.

### 2026-09-15 — Print templates: default-per-type on new company, cleaner picker, smoother editor

New companies now auto-seed one default print template per document type (`POST /api/printtemplates/company/{id}/seed-defaults`, idempotent, HTML supplied by the SPA), so every document screen prints immediately instead of hitting "No print template configured". The document-screen template picker no longer shows a lone default twice — a single template renders as a plain label, multiple templates list the default once plus the alternatives (override per screen). The template editor now lets you change the document type while creating a NEW template (it was locked), loading that type's default design and updating the suggested name; Save auto-names a blank template from its type instead of erroring. A hardcoded real-client (LOTTE Kolson) conditional was removed from the default tax-invoice template so previews and seeded templates stay fictional, and the missing Payment starters are wired into the gallery.

### 2026-09-15 — FBR purchase import: both sheet layouts + fictional sample download

The FBR purchase importer now surfaces both FBR export layouts — **Annexure-A** (claimed only) and the **Sales Ledger** (all purchases, claimed + unclaimed). The parser already matched both by column name (alias table); the import page adds a *Sheet format* selector and a **Download sample** button that returns a fully-fictional `.xlsx` for the chosen layout (`GET /api/fbr-purchase-import/sample?format=annexa|ledger`). The sample is invented data — no real seller/client — so it is safe for demos and re-uploads cleanly through preview. No schema change; reuses `fbrimport.purchase.preview`.

### 2026-09-14 — Dedicated "Seller NTN / CNIC for FBR" field; company form split into tabs

The identity filed to FBR (`SellerNTNCNIC`) is now its own required `Company.FbrSellerRegistrationNo` — a 7-digit NTN or 13-digit CNIC entered exactly as filed — instead of being derived from the display CNIC/NTN. The display NTN/CNIC/STRN are now print/display-only and optional. `FbrService` (pre-validate, payload, self-invoice check) and `DeliveryChallanService.IsFbrReady` all key off the new field. Migration `AddFbrSellerRegistrationNo` backfills existing rows `COALESCE(CNIC, NTN)`.

The company create/edit modal is reorganised into four tabs — **General / FBR Integration / Numbering / Advanced** — with per-tab validation that jumps to the first tab carrying an error and dots each offending tab. Fixed a latent bug where uploading a company logo round-tripped a sparse DTO and wiped the CNIC/FBR fields (logo now updates in isolation). Seed/test scripts that create companies updated to send the new required field.

### 2026-09-11 — FBR: exempt goods file as "Exempt"; Processing/FED clear the SRO pre-flight

- **Exempt sale lines are now transmitted to FBR with the rate `Exempt`, not
  `0%`.** FBR rejects `0%` for an exempt sale type (`[0046]`), so exempt goods
  could not be filed before this fix.
- **The local "rate ≠ 18% requires an SRO schedule" pre-flight no longer fires
  for Processing/Conversion or Goods (FED in ST Mode) sale types**, which FBR
  itself accepts with no SRO (per its SN016/SN017 sample payloads). Those
  scenarios were being blocked before the invoice ever reached FBR.
- **A compound FBR rate is now transmitted exactly as FBR publishes it.** For
  Goods (FED in ST Mode), the invoice's `rate` is taken from FBR's `SaleTypeToRate`
  reference (DI spec §5.8) instead of a locally built `"N%"` — e.g. Finance Act
  2026's petroleum rate `"18% and Rs. 80 per Liter"` for HS `2710.1942` — and the
  per-unit FED (Rs 80 × litres) is folded into `salesTaxApplicable`. Scoped to
  FED-in-ST so no other sale type changes behaviour, with a graceful fallback to
  the plain percentage if the reference is unavailable. This was the last piece
  needed to file scenario SN017.
- Verified end-to-end against the FBR sandbox (SN006 exempt, SN016 processing and
  SN017 FED-in-ST all submitted successfully — completing the full 12-scenario
  sandbox set); regression test `scripts/test_fbr_ratemap_preflight.py`.
  Ported from `master`.

### 2026-09-11 — Oversell guard on invoice edit (soft warning / hard block)

- **Where stock actually leaves.** Only HS-coded item types move stock, and on a
  bill only the consultant's invoice-mode classification decides which HS type a
  line leaves stock under. Bill mode (non-HS item types) never deducts. That was
  already so; the gap was that neither invoice edit nor the consultant adjustment
  checked on-hand, so stock went negative silently.
- **Soft warning (default).** On the invoice edit form, as soon as a line's item
  type or quantity would take that item below zero, the line shows "Out of stock
  for X: on-hand a, this bill takes b, leaves a−b" and a banner lists every such
  item. Save asks "You are out of this inventory … Save anyway?"; Go back keeps the
  form. Projection = on-hand + what this invoice already takes − what the edited
  lines will take, computed from the item-type list's per-company `availableQty`.
- **Server side.** `UpdateAsync` and `UpdateItemTypesAsync` run the same check
  after the stock sync, inside the transaction. Soft: the response carries
  `stockWarnings` (additive on `InvoiceDto`). Hard: with
  `Company.StockGuardHardBlock` on, the save is refused with 400 and rolled back,
  mirroring bill creation.
- **`StockGuardHardBlock` is now an operator setting.** Exposed on the company
  DTOs and as "Refuse saves that take stock below zero" under the inventory toggle
  on the company form. It existed since the inventory module but could only be set
  by SQL.
- **Test.** `scripts/test_stock_itemtype_reflow.py` gains suite 14 (oversell
  guard: soft save with warnings, in-stock save clean, hard-block refusal on the
  adjustment path and on revert-to-base, full-edit under a live overlay still
  governed by the filed qty). Gate is now 161/161. The harness confirms
  near-duplicate item types with `isFavorite` so it runs on small catalogs.

### 2026-09-11 — Hierarchical admin scope (seed admin → Administrators → users)

- **Ownership columns.** `Users.CreatedByUserId` and `Companies.CreatedByUserId`
  (both nullable, migration `AddManagementOwnership`). Every account created
  through `POST /api/users` and every company created through
  `POST /api/companies` now records its creator. NULL means root-level (the
  seed admin itself, or a row that pre-dates the column) and is managed by the
  seed admin only.
- **One scope service.** `IManagementScopeService` answers who may administer
  whom: the single seed admin manages everyone; an Administrator manages
  exactly the accounts beneath it in the CreatedBy chain and may delegate only
  the companies it holds itself. Applied server-side in Users, UserRoles,
  UserCompanies (Tenant Access) and Companies — no endpoint URL, verb, request
  or response shape changed. Out-of-scope ids answer 404 so nothing leaks.
- **Tenant Access is scoped.** An Administrator's grid lists only its own users
  × its own companies; `PUT /api/usercompanies/user/{id}` rejects company ids
  outside that set (403) and never touches grants it cannot see (a company the
  seed admin granted directly survives the Administrator's edits).
- **Company create grants up the chain.** The creator and every ancestor short
  of the seed admin receive a UserCompanies row, so an Administrator sees what
  its users create.
- **Deleting a user re-parents** its users and companies to the deleted user's
  own parent, inside one transaction.
- **Seed-admin console.** New `Administration → Administrators` screen (seed
  admin only, backed by `GET /api/administrators`): each top-level account with
  its users, companies and company access; create an Administrator, edit any
  account's access, delete. Writes reuse the existing endpoints.
- **No Company Configured.** One shared screen replaces the per-page empty
  states whenever the signed-in account can reach no company; company-free
  screens (Companies, Users, Roles, Tenant Access, Administrators, Profile,
  Audit Logs) stay reachable. The allowed-company list is re-fetched when the
  tab regains focus and whenever the server refuses a company, so a stale
  `selectedCompanyId` in localStorage cannot outlive a revoked grant.
- **Roles follow the same chain.** A custom role is visible to its creator, to
  everyone the creator manages and to the creator's ancestors; system roles and
  legacy rows stay shared. Only the creator's chain (or the seed admin) edits or
  deletes it, and a role id outside the caller's view is "invalid" on assign.
  Role user-counts count only visible users. An Administrator can therefore
  build restricted roles and hand them to its own users without ever seeing a
  sibling Administrator's roles.
- **Client / supplier forms: STRN optional.** FBR's buyer block carries
  NTN/CNIC, name, province and registration type, never STRN, so demanding one
  kept real buyers out of FBR. CNIC is optional for every registration type.
  The client form gains "Check with FBR" (Get_Reg_Type via the existing
  `POST /api/fbr/regtype/{companyId}`) to set the registration type from FBR's
  own answer. Ported from the importer line; the accounting fields there were
  deliberately not ported.
- **Common clients / suppliers.** Confirmed server-side: "common" is counted
  only over companies the caller can reach, so a user holding one company sees
  no Common panel even when another Administrator's company shares the NTN;
  detail, update and delete touch reachable members only. Covered by the new
  test (a shared NTN across two trees stays invisible to both).
- **Test.** `scripts/test_admin_scope_isolation.py` (115 checks): seed / Admin A
  / Admin B matrix, IDOR probes on every affected endpoint, revocation bites
  immediately, delete re-parents. `test_tenant_isolation.py` now honours
  `MYAPP_BASE` so both suites can target a second local backend.

### 2026-09-11 — Fourth production line: `TraderFbrInvoicingSystem`

- **New production branch `TraderFbrInvoicingSystem`**, cut from `master`, with
  its own deploy workflow (`.github/workflows/deploy-trader.yml`) and its own
  MonsterASP site. Same site shape as the customize and importer lines: the
  marketing landing page at `/`, the ERP under `/admin/`, and `/admin` opening
  the login screen. No application code changed — the shape is build-time
  configuration (`VITE_BASE_PATH=/admin/`) plus the static `landing/index.html`.
- **Landing page: "Login to ERP" button** in the navigation bar and in the hero,
  linking straight to the ERP login screen, so operators no longer type `/admin`
  into the address bar. The footer "Client Portal Login" link stays.
- Branch policy docs (`docs/ENVIRONMENTS.md`, `CLAUDE.md`), the local branch map
  and the production-access template now list four production installations.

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

### 2026-09-04 — Reversing a sale gives the goods back

- **A credit note that reverses a bill in full now releases its delivery challans.** Until now the challans stayed marked Invoiced against the reversed bill, so the goods could never be billed again on a fresh number — they simply disappeared from the pending list. Three challans were stranded that way behind bills 3912 and 3913. A **partial** credit note still leaves them billed: part of that bill stands.
- **You can record that an invoice was cancelled on the FBR portal.** FBR allows a filed invoice to be withdrawn there within 72 hours. The bill → **Correct** dialog has a new option for it, showing the IRN, when it was filed and how much of the 72 hours is left. Recording it releases the challans and returns the stock, and needs **no credit note** — useful when the customer never received the invoice.
- **It is a marker, not a void.** The bill keeps its number and its IRN and stays in the list with a red **FBR CANCELLED** badge. It is not hidden, because it was genuinely filed and then withdrawn, and that history matters.
- **Stock comes back exactly once.** If a credit note with "affects stock" already returned the goods, recording the FBR cancellation afterwards will not return them a second time.
- **Filter the invoice list by "Cancelled at FBR."** It sits with the other FBR statuses. A withdrawn bill also drops out of "Submitted to FBR" — the IRN was cancelled, so it is no longer a live filing.
- **The Sales Report no longer counts a reversed sale.** An FBR-cancelled bill, and one that a credit note has reversed in full, both drop out. That report lists sale invoices only and never shows the offsetting note, so leaving them in reported revenue that had been given back in its entirety. A partly reversed bill still appears.

### 2026-08-09 — Customer Document Handover status

- **New "Documents" status on the Invoices + Credit/Debit-Note views** answering one question per FBR-submitted invoice: *have the printed customer copies (Bill + Tax Invoice) been physically handed to the customer?* Shown as a **Pending 🟡 / Delivered 🟢 / — (n/a)** badge, kept deliberately separate from the FBR-submission and payment statuses (print history is **not** a proxy for handover).
- **Actions (all permission-gated):** per-row **Mark Delivered** (optional remark) and **Revert to Pending**, plus a **bulk "Mark delivered"** that flips every Pending row matching the current filters, and a server-side **All / Pending / Delivered** filter. New permissions `invoices.docs.deliver` and `invoices.docs.revert` (the badge itself is visible to anyone who can view the list).
- **Data:** three additive, nullable columns on `Invoice` (`HandoverAt`, `HandoverByUserId` → `Users` SetNull, `HandoverRemark`); the status is **derived at read time**, never stored. A one-time idempotent backfill (`HANDOVER_BACKFILL_V1`) marks pre-existing submitted invoices Delivered (migrated, no operator) so the Pending worklist starts empty. Every write is audited.
- **Safety:** touches no FBR-submission, tax/calculation, payment, printing, numbering, or stock path. Tenant-guarded + a new `scripts/test_doc_handover.py` flow test; stock-reflow stayed 140/140.

### 2026-08-05 — PO import: fix single-item POs whose amount ends in "Rs." (Hudson Pharma)

- **Fixed POs that produced an empty parse.** The importer's page-chrome skip rule matched any line ending in `Rs.`, so a single-item order (e.g. Hudson Pharma → ABBAS ALI & SONS: `Butter Paper  12  pack  6,500.00000  78,000.00 Rs.`) had its only item row discarded as footer chrome — the "format matched but nothing parsed" symptom. The rule now only skips a line that is *just* `Rs.`; a data/total row that merely ends in `Rs.` is kept. Both sample POs added to the parser regression corpus.

### 2026-07-30 — Attachment badge refreshes without a full page reload

- **List badges now update the moment a document form closes.** Uploading a file
  inside a create/edit form (or removing one) attaches it via the shared
  `AttachmentManager`, but the list's paperclip-count hook only re-fetched when
  the set of visible ids changed — so editing an existing record and adding a
  file left the badge stale until a full page refresh. Every listing that shows
  the badge (Sales Quote, Sales Order, Delivery Challan, Invoice/Bill, Purchase
  Bill, Goods Receipt, Payment/Receipt) now calls `refreshAttachCounts()` on the
  form's post-save/close path (the same hook the quick-attach modal already
  used), covering both the card and table views. No backend change.

### 2026-07-29 — Form UX: scroll-to-error + delivered-qty guard

- **Auto-scroll to the error on submit.** Create/edit forms live in a scrollable
  modal with the submit button at the bottom and the error banner at the top, so
  a validation error could fire off-screen. A shared `useScrollToError` hook now
  scrolls the banner into view the moment an error appears — wired into every
  such form (Sales Quote/Order, Challan, Bill/Invoice, Purchase Bill, Goods
  Receipt, Payment, PO import/format, Item Type, Company, Common Client/Supplier,
  Folder, attach/deliver modals).
- **Sales Order edit can't drop a line below its delivered qty on the client.**
  Each delivered line's quantity input is floored at the already-delivered
  quantity (`min`), so the spinner stops there and the browser blocks a
  below-delivered submit before it reaches the server. The backend guard remains
  the backstop.
- Challans page: **"Link to Order"** now shows only on **No-PO** challans (a
  Pending challan already carries its own PO), and the **Sales Order** filter's
  dropdown respects the client filter (a selected client narrows the SO list).
- **Create/Edit Sales Order modal widened** (`lg`→`xl`, matching the Quote/Challan
  forms) so the item-line **Description** column isn't cramped after adding the
  Unit Price/Amount columns; the Description column also has a min-width floor.
  Still collapses to stacked cards on mobile.

### 2026-07-29 — Sales Order ↔ Challan ↔ Bill linkage

Three connected improvements to the Sales Order flow:

- **Generate Bill from the Sales Order screen.** A **Bill** action on the SO
  card + detail (shown whenever the order has ≥1 delivered, unbilled challan)
  opens the bill form with the order's billable challans pre-ticked. Un-tick to
  bill a subset, so one order can be billed across several bills (e.g. 4
  challans → Bill A = 2, Bill B = 2). The detail modal now shows a billed-vs-left
  summary and the bill number on each billed challan.
- **Attach an existing No-PO challan to a Sales Order.** For the phone-order
  workflow — deliveries raised with no PO before the formal PO arrives — a new
  **Attach delivered challan** action (on the SO detail) and **Link to Sales
  Order** action (on an unlinked challan row) open a mapping modal: each challan
  line is auto-matched (by item type, then description) to an order line, with
  manual override and a live preview. Only No-PO challans are attachable, and the
  picker is searchable by item description with expandable per-challan line
  detail. Attaching rolls matched quantities into fulfilment and **adds any
  delivered item not on the order as a new order line** (ordered = delivered), so
  the order shows everything delivered with no duplicates. It adopts the order's
  PO (flipping a `No PO` challan to `Pending`/billable). No stock movement — the
  challan's stock was already booked at creation.
- **Challan ↔ Sales Order navigation.** The SO card/detail links straight to
  its challans (`/challans?salesOrderId=`), and the Challans page gains a
  searchable **Sales Order** filter plus an **SO #** badge/column on linked
  challans.
- **Optional unit price on Sales Order lines.** A Sales Order line can now carry
  an optional unit price (`SalesOrderItem.UnitPrice`, nullable). When billing
  from an order — the SO **Bill** button or the bill form's Sales Order picker —
  a line's own price pre-fills the bill (price source `SalesOrder`, ahead of the
  source quote and last-billed rate); lines left unpriced still require a price
  at bill time. (PO import doesn't set prices yet — scheduled separately.)

### 2026-07-28 — Outstanding Ledger: company + period filters, all-clients default

The Outstanding Ledger now carries the same filter set as the Sales Report and
Tax Sheet — a **Company** dropdown, an **all-clients-by-default** searchable
**Client** picker, and a **period** control (Month/Year + "Full year" + Custom
range, filtering on the invoice date). Opens on the current year, all clients.
This is the standard for every Reports-module report going forward: Company +
Client + period, plus any report-specific filters (here: All/Unpaid/Paid).

### 2026-07-28 — Multi-page print / PDF paginate with margins

Multi-page documents (e.g. a Sales Quote with 50+ line items) no longer butt
page-to-page. The PDF export (`utils/exportUtils.js:exportToPdf`) now leaves an
8mm top+bottom margin on every sliced A4 page — page 1 ends with a bottom margin
and the next page starts with a top margin (previously the tall canvas was
sliced edge-to-edge, so the break looked "combined" and rows were cut flush).
The print popup (`utils/printDocument.js:writeAndPrint`) injects a default
`@page{size:A4;margin:12mm}` + `page-break-inside:avoid` (rows) + a repeating
`thead` for any template that doesn't define its own `@page` (Hakimi/Roshan's
Sales Quote templates had none).

### 2026-07-28 — Outstanding Ledger report + searchable client picker

- **New Outstanding Ledger report** (Reports module, per-client): each sale bill
  with its amount / paid / balance / payment status and the receipts that
  settled it (cheque #, online ref, date, amount). Filter **All / Unpaid /
  Paid**. Excel export styled to match the operator's manual sheet (company-name
  banner, bold header, grand total) plus a matching PDF. The **P.O number is
  derived from the linked delivery challan(s)** (a bill can have several
  challans, each carrying a PO); D.C # lists the challan numbers. Permissions
  `reports.outstanding.view` / `reports.outstanding.export`; responsive
  table/cards at 375/768/1280.
- **Searchable client picker** (`Components/SearchableClientSelect.jsx`) — the
  new standard for client dropdowns (type to search by name / NTN / phone,
  portaled so it escapes overflow/modals). Adopted on the Sales Report, Tax
  Sheet and Outstanding Ledger filters.

### 2026-07-28 — Tax Sheet accuracy + attachment-module permission gating

- **Tax Sheet** now lists only invoices that still need the tax consultant's
  classification. An invoice drops off once it is submitted to FBR
  (`FbrSubmittedAt` set), marked skip / exclude-from-FBR (`IsFbrExcluded`), or
  fully classified and current — where "classified"
  honours the dual-book overlay (`InvoiceItemAdjustment.AdjustedHSCode`), not
  just the physical line / item-type HS. If the delivery bill is edited after
  the overlay was reconciled (overlay total drifts beyond the FBR tolerance),
  the invoice re-appears for re-adjustment. Same predicate applied to the
  tax-sheet "transfer to next month" action. (Previously a bill filed to FBR
  via the overlay still showed as "pending HS" — e.g. invoice 3855.)
- **Attachments**: a role with bill/invoice access but no `attachments.list.view`
  (e.g. a tax consultant) no longer gets a 403 "permission" warning when opening
  an invoice/bill form. `AttachmentManager` skips the attachment/folder list
  fetches and renders nothing when the view permission is absent (the folder
  picker is also gated on `folders.list.view`).

### 2026-07-28 — Mobile responsiveness sweep: pagination, layout overflow, forms & modals

Frontend audit of every screen for phone / tablet / desktop, verified at 393 px
(Infinix Note 30 Pro) against the local prod replica.

- **Fixed horizontal page scroll on phones (root cause).** The layout content
  column (`.dl-content-wrapper` / `.dl-main`) was a flex child with the default
  `min-width:auto`, so a wide table (Sales Report, Tax Sheet, credit/debit-note
  builder) stretched the whole content column — and the page — sideways instead
  of scrolling inside its own wrapper. Added `min-width:0` to both; wide tables
  now scroll within their container (contained side-scroll) and the page never
  scrolls horizontally.
- **Shared `<Pagination>` component** (`Components/Pagination.jsx` + `.css`)
  replaces ~11 copy-pasted inline pagination bars (Invoices, Bills, Purchase
  Bills, Goods Receipts, Payments, Sales Quotes/Orders, Item Rate History, Audit
  Logs, FBR Monitor, Stock movements). On a phone it wraps to a full-width nav
  row (Prev · page · Next) plus a rows-per-page line, ≥44 px tap targets, and
  drops the long "(n total)" suffix to save space.
- **Purchase Bill & Goods Receipt forms** — hardcoded header field grids
  (`2fr 1fr 1fr`, `1fr 1fr 1fr`, `1fr 1fr`) replaced with `auto-fit` so they
  collapse to one column on a phone instead of cramping.
- **Modals** — Stock opening-balance/adjustment `SmallModal` and the Tax Sheet
  transfer dialog now use `overflowY:auto` on the overlay + `maxHeight` on the
  card, so a tall modal can't clip its top on a short viewport.
- **Reports readable on phones with no side-scroll.** Sales Report and Tax Sheet
  render as stacked cards below 768px (Sales Report keeps tap-to-expand line
  items); the wide table stays for tablet/desktop. New shared
  `hooks/useIsNarrow.js` consolidates the duplicated `innerWidth` breakpoint
  logic.
- **Card/Table toggle now on every viewport.** `useListViewMode` no longer hides
  the toggle below 1280px, so Invoices, Challans, Purchase Bills and Goods
  Receipts can switch to the dense table on a phone (it scrolls inside its own
  container); card stays the default.
- Removed a duplicate `padding` key in the Stock `TabBtn` style.

### 2026-07-27 — Company form: Sales Quote & Sales Order starting numbers

The Company create/edit form now exposes "Starting Sales Quote #" and "Starting
Sales Order #" inputs, mirroring the existing challan / invoice / note /
purchase-bill / goods-receipt seeds. `Company.StartingSalesQuoteNumber` /
`StartingSalesOrderNumber` already existed and drove the numbering services, but
were never wired into `CreateCompanyDto` / `UpdateCompanyDto` / `CompanyDto` or
the form — so the seed could previously only be set via a direct DB update.
Honoured only while the company has no quotes / orders yet (server-side guard).

### 2026-07-27 — Excel export: wrapped item descriptions no longer clip

Item rows in Excel template exports now auto-grow to fit multi-line wrapped
text (long product descriptions). ClosedXML copies the template row's fixed
height onto every expanded item row, and Excel won't auto-fit rows carrying an
explicit height — so a 2-line description showed only its first line. The
engine now estimates each wrapped cell's line count from the (possibly merged)
column width and bumps the row height to fit. Only grows rows, never shrinks.

### 2026-07-27 — Per-quotation Contact Person (sourced from the client)

Clients now hold a semicolon-separated **Contact Persons** list (same pattern as
Sites). The Sales Quote form shows a **Contact Person dropdown** populated from
the selected client's list — with a free-text fallback when the client has none
— so operators pick a contact instead of retyping it. The chosen value is stored
on the quote and rendered on the print via the new `{{contactPerson}}` merge
field (added to the Sales Quote template field sidebar). Contact person is
per-quote, so the same client can use different contacts on different quotations.

### 2026-07-27 — Paste-list now captures Unit (description, qty, unit, unit price)

- The shared line-items editor's **Paste list** (Sales Quote, Sales Order, Delivery Challan) now reads a **Unit** column. Pasted rows follow a fixed column order — **description, quantity, unit, unit price** — tab- or comma-separated, each trailing column optional; the unit-price column is honoured only on priced documents (Quote/Bill), never a Sales Order / Challan. The parser peels the longest valid trailing tail matching `qty [unit] [price]` (qty/price numeric, unit the non-numeric token), so a number embedded in the description (a size like `12mm` or `1/2"`) stays in the description. Previously only qty + unit price were parsed and the unit was dropped. `POImportForm`'s PO-text paste already captured the unit, so every paste path now follows description → qty → unit → price.

### 2026-07-27 — Per-screen "rows per page" selector

Added a Rows-per-page dropdown (10/20/50/100/200) to every paginated screen
(Invoices/Bills/Notes, Sales Quotes, Sales Orders, Purchase Bills, Goods
Receipts, Delivery Challans, Payments, Attachment Folders, Item Rate History,
Audit Logs, FBR Monitor). The choice is remembered per screen in localStorage
and reused on reload; screens left untouched fall back to the appsettings
`Pagination:DefaultPageSize` (10), read back from the response so the dropdown
shows the real default. Raised `PaginationHelper.DefaultMax` 100→200 so the 200
option works on ordinary endpoints too — still bounded, so the audit C-11 DoS
guard is intact. New shared `usePageSize` hook + `PageSizeSelect` component;
FBR Monitor's fixed 25/page becomes the appsettings-driven default.

### 2026-07-27 — FBR monitor Bill column shows the real bill/invoice number, not the DB id

- The FBR Communication Monitor's **Bill** column (and the detail line) rendered the invoice's raw database id (`#240`) instead of the bill/invoice **sequence number** the operator recognises (`#3819` — driven by the company's Starting/Current `InvoiceNumber`). `FbrCommunicationLog` stores only `InvoiceId`, so the real number was never surfaced. **Fix:** added `InvoiceNumber` to `FbrCommunicationLogDto`, resolved from `InvoiceId` in one batch query per page (and for the single-row detail fetch) in `FbrCommunicationLogService` — left null when the invoice was since deleted — and bound the monitor's Bill column + detail line to it. Verified on the prod-replica: rows now read `#3819 / #3816 / #3823` (the sequence) instead of `#240 / #237 / #455` (the ids).

### 2026-07-27 — Fix mis-parsed production PO PDFs (Meko/Aqua "packaging-unit" rows + leaked numeric runs)

- **Failed/mis-parsed customer POs** flagged from production (Meko Denim/Fabrics format). Two failure modes on rows shaped `[code] [description] [UNIT] [Qty] [Rate] …` where the code+description are single-spaced (one cell) but the header lists Code / Item Name as separate columns — so the generic column reader misaligns and the adjacency fallback takes over. (1) A **packaging unit** the adjacency scanner didn't recognise (`PKT`, `TIN`) meant it anchored on the wrong token: `CABLE TIE 6" PKT 50` parsed as description `"CABLE"`, qty `6` (the size), unit `Tie`, instead of `CABLE TIE 6"` / qty `50` / `Pkt`; `SAMAD BOND 3.75LTR TIN 1` parsed as `"SAMAD"` / `3` / `Bond`. (2) A **leaked numeric run** — the qty/rate/amount columns spilling into the front of a wrapped description (`"1 4200.00 4,200 18.00 TO 24VDC 30A MOD# P30"`) — beat the correct extraction because it wasn't detected as a mis-map. **Fix (`RuleBasedPOParser`):** add `PKT/PKTS/TIN/TINS/RFT` to `RecognisedUnits` so the adjacency extractor treats them as real unit anchors (they were already in the mis-map `UnitOnlyWords` set); and add a leading-`\d[\d,]* \d[\d,]*\.\d{2}` rule to `DescriptionLooksMismapped` so a leaked "qty rate" run at the start of a description demotes that candidate and the correct extraction wins. Verified against the actual production PDFs (`PO-270165`, `PO-270147`) — now `CABLE TIE 6"/4"/24"/12"` qty `50/50/12/50` Pkt, and `SMART BATTERY CHARGER 220VAC TO 24VDC 30A MOD# P30` qty `1` (continuation line correctly appended). New corpus cases added (`prod-270165`, `prod-270147`, `prod-270027`) and the stale `prod-123` SAMAD-BOND expectation corrected; offline corpus **ALL REGRESSION CORPORA PASSED** (production_formats 11/11), prod read-only check shows **0** extraction regressions. (Also: the offline reparse tool now emits the extracted PdfPig text to make building a corpus case from a prod PDF a one-step reproduce.)

### 2026-07-27 — Fix stock OUT never recorded for FBR-reclassified (dual-book overlay) invoice lines

- **Prod incident (Hakimi, HS 8467.2100).** The tax consultant reclassifies a bill line from a non-HS "product family" (e.g. "Electric Hammer") to an HS-coded item type through the dual-book adjustment overlay (`InvoiceItemAdjustment.AdjustedItemTypeId`), which leaves the physical `InvoiceItem` untouched. `StockService.SyncInvoiceStockMovementsAsync` keyed stock OUT off the **physical** `InvoiceItem.ItemTypeId` and read the overlay for **quantity only** — never `AdjustedItemTypeId`. So the non-HS base line was untracked (no OUT) and the FBR-classified HS type never decremented: purchases booked 3000 IN on item 130 while the "sales" filed on paper produced **0 OUT**, and the stock dashboard showed no movement for 8467.2100. **Fix:** the sync now computes an effective type `AdjustedItemTypeId ?? ItemTypeId` (mirroring `FbrService.ApplyAdjustmentOverlay`) and uses it for the tracked-set gate, the desired-net map, **and** the `StockMovement.ItemTypeId` it writes — so OUT lands on the type actually filed to FBR. Because the overlay-write path (`InvoiceService` `PATCH /invoices/{id}/itemtypes-and-qty` in `writeMode:"adjustment"`) already calls the sync inside its transaction, stock now reflows the moment the consultant adjusts, reverts, re-applies, or changes the adjusted qty — and reverses on delete. **No new startup backfill** was added (the change only alters on-save behavior); the historical rows were corrected by a one-time SQL script run separately against prod. Verified with a comprehensive overlay matrix in `test_stock_itemtype_reflow.py` (suites 8–13): non-HS→HS overlay reclassification; HS→HS→HS reclassification **chain** (each hop reverts the old type's OUT and records a new OUT on the new HS type); bill (PUT) edits **under** an active overlay (physical qty reflows while the overlay carries no filed qty, and the filed qty becomes authoritative once set); repeated quantity **re-adjustment** with the bill total held constant; multi-line invoices with mixed overlays (per-line independence); and challan-driven bills reflowing onto the overlay type — plus revert-to-base and delete reversal in every case. **140/140** reflow checks, build 0 err, basic flows **37/37**, security audit **67/67**.

### 2026-07-27 — Compact status pills on invoice/bill cards + payment-status now access-controlled server-side

The invoice/bill list cards were tall — payment status and FBR status each rendered as a stacked block. They now collapse to compact pills: the **FBR lifecycle** (Ready / Pending / Setup·N / Submitted / Failed / Re-adjust / Excluded / Cancelled) and any **note relationship** (Credit/Debit note, Reversed, Adjusted) show as small pills in the card header; **payment status** (Unpaid / Part-paid / Paid) sits in the Grand Total row. Full detail — missing FBR fields, IRN, error text, balance, overdue days — moves to hover tooltips. Cards are markedly shorter with every status still readable by colour. (`pages/InvoicePage.jsx`.)

Security fix found while verifying the payment pill: the payment fields (`AmountPaid` / `BalanceDue` / `PaymentStatus` / `DaysOverdue`) were only hidden in the UI — the invoices/bills list + get-by-id APIs returned them to anyone with list-view, so a user without `accounting.paymentstatus.view` could still read them via the API. They are now **nulled server-side** for callers lacking payment visibility (`accounting.paymentstatus.view`, or the relevant `receipts.*` / `payments.*` settle permission so the Receipts/Payments screen keeps its balances) — on invoices, bills, and purchase bills, list and get-by-id. DTO fields made nullable; controllers scrub before returning. New durable test `scripts/test_payment_status_permission.py` (5/5) proves the fields are populated for admin and null for a restricted user; tenant-isolation suite still green.

### 2026-07-27 — Shared line-item editor: fast desktop entry + mobile cards across every sales form

Completed the Sales-Quote mobile work into one reusable component. `Components/LineItemsEditor.jsx` is now the single line-item grid behind **Sales Quote, Sales Order, and both Challan forms** (create + edit): a dense table on desktop, tap-friendly stacked cards below 760px, no horizontal scroll on phones. Each form opts into just the columns it needs — item-type picker + bulk-apply for Quote/Order, unit price + last-billed-rate auto-fill for Quote, quantity-only for Challan — and keeps its own totals, validation, save shape, and couplings (quote/SO prefill, delivered-qty lock, duplicate-mode, item-type passthrough) unchanged.

**Faster desktop entry** (the per-cell table was slow for long lists): **Enter** in any row commits and advances — on the last row it appends a fresh line and focuses the description, otherwise it jumps to the next row — so it's type · Enter · type · Enter down the list. Plus **Repeat last** (clones the previous line's item type / unit / price) and **Paste list** (one item per line; a trailing tab/comma number becomes qty, a second becomes unit price). `LookupAutocomplete` gained optional `inputRef` / `autoFocus` / `onEnterKey` props (backward-compatible) to drive this.

The three FBR bill forms — `InvoiceForm`, `StandaloneInvoiceForm`, `EditBillForm` — also render their line items as responsive stacked cards below 760px, mirroring their existing columns (HS code, sale type, MRP/SRO, per-cell locks) with **no change** to their FBR / challan-projection / adjustment logic (EditBill cards the individual-lines view; the grouped lens stays a table).

### 2026-07-25 — Mobile-friendly line-item entry (Sales Quote)

The Sales Quote form's line items were a horizontal table — cramped and side-scrolling on a phone. Below 760px they now render as **tap-friendly stacked cards** (description full-width; Qty / Unit / Unit Price in a row; amount + remove) with no horizontal scroll; desktop keeps the dense table, switching automatically on resize. Reuses the existing item-type picker, description autocomplete, last-rate auto-fill, validation, and save shape unchanged. First of the sales forms — Order / Challan / Bill to follow, plus a faster desktop quick-add. (`Components/SalesQuoteForm.jsx`.)

### 2026-07-25 — Paste-a-list PO import (no PO Format required)

The **Paste Text** import path no longer dead-ends when a client has no saved PO Format. When the format match misses (`422 no-format`), the pasted content is now parsed generically into review line items instead of forcing manual entry: each line becomes a row (leading `N.`/bullet stripped, embedded sizes like `1/2"` / `Length 3"` preserved), a trailing number is read as the quantity only when clearly delimited (dash/colon or 2+ spaces) else it defaults to `1`, and PO number/date are lifted from the header lines. Lets an operator paste a plain item list (e.g. a customer's emailed PO) straight into a Sales Quote / Order / Challan and just fill quantities & prices in the review step. Frontend-only fallback in `Components/POImportForm.jsx` (`parsePlainList` / `extractPoMeta`); the PDF format-matching path and the backend `RuleBasedPOParser` are unchanged — PO parser regression corpus still green. Verified live: a 21-line PO pasted into a Sales Quote produced 21 clean line items with PO#/date auto-filled.

### 2026-07-25 — Post-FBR-submission invoice correction ("Correct" wizard)

A filed invoice can't be edited or cancelled at FBR, so corrections are now a guided flow. A **Correct** action on any FBR-submitted bill opens a wizard that issues the correct linked document from what the operator enters:
- **More goods delivered (under-billed quantity)** → a new **unclassified** supplementary bill for the delta, carrying the original's delivery challan & PO (cloned, same number), handed to the tax consultant to classify (HS) and submit — replaces the manual SQL workaround for this case.
- **Overcharged / goods returned** → a **Credit Note** (partial or full) at the original rate.
- **Undercharged rate (same quantity)** → a **Debit Note** carrying the per-unit price delta.

Backend: `Invoice.SupplementsInvoiceId` audit link + migration; `CreateSupplementaryInvoiceAsync` and `POST /invoices/{id}/supplement` (creates the delta bill + cloned challan in one SaveChanges; unclassified line, no dual-book overlay). Credit/Debit branches reuse the existing note engine (`POST /invoices/notes`). Gated by `invoices.note.create`. Verified end-to-end — 16/16 integration plus live UI for all three branches (supplement, credit, debit).

### 2026-07-23 — Sales Quote / Sales Order Excel export + Sales Quote print template

- **Excel export for Sales Quote & Sales Order** (parity with Challan/Bill/Tax-Invoice). New `ExcelTemplateEngine.QuoteToDict`/`OrderToDict` + `POST /printtemplates/company/{id}/SalesQuote|SalesOrder/export-excel` endpoints; a "Download Excel" button appears on the Sales Quote / Sales Order lists once an Excel template is uploaded for that company+type (gated by `hasExcelTemplate`). Fills the uploaded `.xlsx` template — item rows loop via `{{#each items}}`, and the template's Sub-total / GST / Net cells stay live Excel formulas (the `{{#each}}` row-expansion auto-grows a `SUM` that spans the item rows + a blank spacer row, so totals stay correct for any item count).
- **Sales Quote print template** (Handlebars) matching the Hakimi/Roshan quotation format — seller block, "Quote To", Prepared-by, S.No/Description/Qty/Unit Price/Total columns, SUB TOTAL / GST (18%) / NET TOTAL, footer. Seller identity/prepared-by/email hardcoded per company; date, client and line items are merge fields. Seeded as the default `SalesQuote` template on both tenants.

### 2026-07-23 — Attachment indicators on document lists + source categorization in folders

- **Attachment count badge on every document list.** Sales Quotes, Sales Orders, Delivery Challans (card + table), Bills/Invoices/Notes (card + table), Purchase Bills (card + table), Goods Receipts (card + table) and Payments now show a paperclip + count badge on each card/row. The badge is hidden when a document has no files; clicking it opens a lightweight modal to view/download (and, with permission, add) that document's attachments without entering full edit. Counts come from the existing batch `entity-counts` endpoint (one call per page); new reusable `useEntityAttachmentCounts` hook + `AttachmentBadge` / `AttachmentQuickModal` components.
- **Source categorization in the folder view.** Inside a folder (and the Uncategorized bucket) each file now shows where it came from — `📁 Direct upload` or the source document with its real number (`📄 Delivery Challan #262`, `Credit Note #3`, `Receipt #48`, …) — and, when a folder mixes sources, a filter-chip row (All · Direct · Sales Quote · …) filters the list server-side. Backend resolves the document number + label per source type (`AttachmentDto.EntityNumber`/`SourceLabel`, new `AttachmentSourceResolver`) and exposes a `source` filter + `source-summary` endpoints; the frontend hardens against a stale/absent backend (a 404 that the SPA fallback serves as `index.html` no longer leaks into the UI).

### 2026-07-23 — Sales/UI refinements: searchable client pickers, SQ/SO item-type UX, site dropdowns, attachment scroll fix

- **Searchable client pickers.** The document forms that select a client (Sales Quote, Sales Order, Delivery Challan create + edit, Standalone Bill) now use the same type-ahead `SearchableSelect` the Receipts/Payments screen uses, instead of a long plain `<select>` — much faster on companies with many clients.
- **Sales Quote / Sales Order item types.** Their item-type picker now lists only **non-HS** item types (matching Bill mode; HS-coded types are the FBR-classification set used on the Invoices tab). Both forms also gained the Bill-mode bulk UX: a **"+ New Item Type"** shortcut (opens the catalog form inline, permission-gated) and, when a document has more than one line, an **"Apply same Item Type to all / only-empty rows"** picker with **Clear all**.
- **Site dropdown from the client's configured sites.** The Sales Order create/edit form and the **Deliver Sales Order** modal now offer the client's saved sites as a dropdown (like Delivery Challan), with a free-text fallback when the client has none — fixing the earlier free-text-only / empty-in-edit behaviour.
- **Fixed attachment section clipped on Purchase Bill.** The Purchase Bill create/edit/view modal placed the attachments section outside its scrollable body (its body sat inside a disabled `<fieldset>`), so the section and the footer were cut off with no scroll. The scrollable body now wraps the fieldset with the attachments inside it (an audit confirmed every other document form was already correct).

### 2026-07-23 — Unified attachments + document folders (Navigation Menu), Division-free

- **Folder document library.** A new **Configuration → Navigation Menu** screen manages per-company **folders**; each folder holds uploaded documents with **preview + download**. A permanent "Uncategorized" bucket collects files filed in no folder. Backed by `Folder` + a single unified `Attachment` entity (bytes on disk under `data/attachments/{folder}/…`, never in the DB; SHA-256 + disk-reconcile so a manually-deleted file prunes its row).
- **Any business file type.** Upload images, PDF, Word, Excel, PowerPoint, text/CSV, ZIP — validated by an extension allowlist **+ magic-byte sniff** (renamed executables/scripts/HTML/SVG rejected), 25 MB cap.
- **Attachments on every document.** A reusable `AttachmentManager` is wired into all document screens — Sales Quote, Sales Order, Delivery Challan (create + edit), Bill/Invoice (+ standalone + edit), Credit/Debit Notes, Purchase Bill, Goods Receipt, Receipt, Payment. In create/edit it uploads/stages + attaches; on read-only detail views it shows files **preview/download only**. Files staged before a new record exists are flushed against the new id after save.
- **Security.** `/data/attachments/*` is **not** publicly served — a middleware 404s any direct hit; downloads go only through the authenticated, company-access-checked `GET /api/attachments/{id}/download`. Every upload cross-checks that the linked document belongs to the caller's company. 7 permissions (`folders.*` / `attachments.*`). GL/Division-free (the source build's Division tagging was stripped).

### 2026-07-23 — Accounting: Receipts & Payments (AR/AP subledger) + payment-status on invoices/bills

- **Receipts (money in) and Payments (money out).** A single `Payment` entity models both directions, each with its own gap-free per-company numbering (RCP-#### / PMT-####) and one or more allocation lines that settle sales invoices (receipts) or purchase bills (payments). Cross-tenant guards on every referenced document, an over-allocation guard (a document can't be paid beyond its balance), and a cheque/PDC lifecycle (Pending → Deposited → Cleared / Bounced). This is the AR/AP payment subledger — **no General Ledger / Chart of Accounts** in this build; the bank/cash destination is a free-text name. Endpoints under `/api/payments/{receipts|payments}` gated by the eight `accounting.receipts.*` / `accounting.payments.*` keys; a print voucher endpoint (`/print`) with amount-in-words renders through the **Receipt** print-template type.
- **Balance-due on invoices & bills.** `Invoice` and `PurchaseBill` now carry `AmountPaid` (reflowed from non-cancelled allocations) + an optional `DueDate`; their DTOs and paged lists surface `AmountPaid` / `BalanceDue` / `PaymentStatus` (Unpaid / Partially Paid / Paid / Overdue, derived at read time in Pakistan calendar time) / `DaysOverdue`. New `PUT /invoices/{id}/due-date` and `PUT /purchasebills/{id}/due-date` endpoints.
- **Payment-status badge — permission-gated.** A new **`accounting.paymentstatus.view`** permission gates a payment-status badge (with balance due) shown on the **Bills and Invoices** screens (both modes) and the **Purchase Bills** screen (card + table views). A user without the key sees no badge; those screens are otherwise unchanged.
- **Receipts / Payments screens.** New `/receipts` and `/payments` pages (one component, two modes) under a new **Accounting** sidebar group: responsive card list, record/edit/delete with a live allocation table against a contact's open documents, a per-document payment-history summary, and the generic print-template selector + Print/PDF. `DivisionSelect`, the Chart-of-Accounts bank picker, and attachment upload from the source build are intentionally omitted (this build has none of those).
- **Separate Receipt & Payment print-template types.** The print-template catalog grows to **11 types**: a distinct **Payment Voucher** type (4 starters, money-out styling) joins the **Receipt Voucher** type so each voucher is correctly titled from its own templates (the Receipts screen uses the Receipt type, the Payments screen the Payment type). Both bind the same print payload; the `direction` field marks which.
- **Fixed print-template picker flicker.** The shared `usePrintTemplates` hook reported "show the picker" before the template list had loaded, so on any screen whose company has no template of that type (e.g. Receipts / Payments) the dropdown flashed in, then vanished with a toolbar reflow once the fetch returned empty. It now appears only once ≥1 template is confirmed loaded — no flash, on every document screen.

### 2026-07-21 — Print Template system: multi-template, 10 document types, generic on-screen selector

- **Multi-template per document type.** A company can now keep several named print templates per document type with one flagged the **default** (was: exactly one template per type). New `PrintTemplate.Name`/`IsDefault`, a filtered-unique "one default per (company, type)" index, and id-based CRUD on `PrintTemplatesController` (create / update / set-default / delete / apply-starter / id-based Excel), all audit-logged. New permissions `printtemplates.manage.delete` + `printtemplates.starter.apply`.
- **10 supported document types.** Added **Sales Quote, Sales Order, Purchase Invoice (Purchase Bill), Goods Receipt, Debit Note, Credit Note, Receipt** to the existing Delivery Challan / Bill / Sales Tax Invoice. ~15 professionally-designed starter templates ship per new type (~139 total). Merge-field catalogs for the new types are seeded at startup for the editor's field picker.
- **Print data for the new types.** New `GET /purchasebills/{id}/print` and `GET /goodsreceipts/{id}/print` endpoints; the Sales Tax Invoice print payload now also carries Credit/Debit-note fields (note kind, original-invoice reference, reason) and a per-unit price so notes and Manager-style unit-price columns render.
- **Print Templates management screen** (`/templates`): tabbed Print / Starter / Excel management with create-from-starter, duplicate, set-default, delete, apply-starter, live preview, and per-template Excel upload — for all 10 types. Excel import/export layouts live on their own tab and are **one per document type** (a type can have many HTML print formats but a single Excel layout); a document screen only shows its "Export Excel" button when that type's Excel layout is set. The editor is focused on authoring one template: a **Saved Templates** dropdown switches between a type's formats or starts a new one, a **Design Gallery** applies a professionally-designed layout (with live A4 previews), and a **Set as default** button promotes the open template — while rename/duplicate/copy/delete stay on the list page.
- **Copy — same or across document types.** One Copy action per template: pick the **same type to duplicate** it, or a **different type** to reuse the layout as a new template of that type (opens in the editor to adapt the type-specific merge fields).
- **A configured template is required to print.** When a document type has no print template configured, that screen's template dropdown, **Print** and **Export-PDF** are disabled with a tooltip pointing to Print Templates — rather than silently printing a generic built-in. (Print-only roles that can't manage templates keep the built-in fallback so they aren't locked out.)
- **Generic on-screen template selector.** A reusable picker now appears on every document screen (Challan, Bill, Sales Tax Invoice, Credit Note, Debit Note, Sales Quote, Sales Order, Purchase Bill, Goods Receipt): it lists that type's active templates, defaults to the flagged default, is switchable, **remembers the last choice per company+type**, and drives both Print and PDF (falling back to the built-in default when none is set). Purchase Bill and Goods Receipt gained a Print/PDF flow they previously lacked. (The Receipt document + its selector arrive with the Accounting/Receipt module.)

### 2026-07-21 — Sales flow enhancements: PO import to SQ/SO, order→challan→bill wiring, PO threading

- **Import PO → Sales Quote / Sales Order.** The PO importer is now multi-target (Challan / Sales Order / Sales Quote); "Import PO" buttons on both sales pages create a quote or order from a customer PO using the client's saved PO format (imports description, qty, unit, PO number, PO date). Gated by `poformats.import.create`.
- **Delivery Challan form → "From Sales Order" picker.** An optional searchable dropdown of open (partial + undelivered) orders; selecting one autofills the client/PO/site and the order's remaining lines, and creates the challan through the order's fulfilment flow so each line links back to its ordered line and the order auto-closes when fully delivered.
- **PO threading.** The Sales Order's PO number/date is authoritative: it's inherited by every challan raised from the order and **propagates to all its linked (unbilled) challans** when the order's PO is set or changed (flipping a "No PO", FBR-ready challan to billable). A challan-linked bill derives its PO from the challans as before.
- **Bill creation from a Sales Order (both paths).** The standalone (no-challan) bill gets an optional "From Sales Order" section that prefills the order's lines with server-resolved prices (source quote → last-billed) + client + GST; the challan-linked bill gets a "Bill from Sales Order" picker that pre-ticks the order's billable challans in the existing multi-challan flow.
- **PO at bill time on standalone bills.** A standalone bill has no challan to carry a PO, so **`Invoice` now stores `PoNumber`/`PoDate`** (additive migration) — settable at bill time and shown on the bill; challan-linked bills keep deriving the PO from their challans.
- **Lifecycle.** A Sales Quote auto-expires past its validity (derived "Expired") and can no longer be converted or picked; the order-form quote picker now offers only open (non-expired, non-accepted) quotes; a Sales Order auto-closes once fully delivered on every challan path.

### 2026-07-21 — Sales Quote + Sales Order (ported from the customer build, Division-free)

- **New Sales module: Sales Quotes and Sales Orders**, ported from the `customize-solution-for-other` branch and adapted to run natively on `master` — with the **Division concept deliberately left out** (master isolates tenants via `Company.IsTenantIsolated` + `UserCompany`, not divisions). A **Sales Quote** is the priced pre-sale quotation (unit price required per line); it converts into a **Sales Order** (quantity-only), which drives one or more delivery challans and, in turn, billing. Numbering is per-company (`Starting/CurrentSalesQuoteNumber`, `Starting/CurrentSalesOrderNumber` on `Company`), unique-indexed with a concurrent-create retry. Neither document is an FBR document and neither posts to the GL.
- **Quote → Order → Challan → Bill chain.** Converting a quote copies its client + lines into an order and locks the quote as *Accepted*. "Deliver" raises a delivery challan against the order (links each challan line back to its ordered line via new nullable `DeliveryChallan.SalesOrderId` / `DeliveryItem.SalesOrderItemId`), so delivered-vs-ordered quantities roll up on read (Not/Partially/Fully/Over Delivered) and the order auto-closes when fully delivered. The bill-prefill endpoint resolves each line's unit price from the **source quote first**, then the item's last billed rate — so a quote's price is remembered for later billing.
- **Item descriptions feed the shared catalog.** Quote and order lines upsert their descriptions into the generic `ItemDescription` table (new `Helpers/ItemDescriptionRegistry`), so they become reusable suggestions across every document.
- Every endpoint is permission-gated (`salesquotes.*` / `salesorders.*`, 10 new catalog keys) and tenant-guarded via `ICompanyAccessGuard` (`AssertAccessAsync` + `[AuthorizeCompany]`); linked quotes/clients are cross-tenant-checked. Sales Quotes + Sales Orders screens added under the Sales sidebar section (create / edit / view with challan drill-down / convert / deliver / print / PDF / status / delete). Printing uses built-in company-level templates; the multi-template picker and PO-import-to-order are deferred.

### 2026-07-24 — Fix "Could not allocate a unique invoice number" — item-description dedup vs SQL collation

- **Second, independent bill-create failure** (surfaced once the SQL-2025 FK fix let creates get further). The item-description auto-save (best-effort autocomplete catalog) deduped with a **C# `!existing.Contains(desc)`** while the `IX_ItemDescriptions_Name` unique index uses a **case- AND trailing-space-insensitive** SQL collation. When a stored row differed from the typed description only by trailing space or case (prod had `"Jointing Sheet 4'x4'x1mm Without Wire Klinger "` with a trailing space), the SQL existence query matched it but the exact C# compare did **not**, so the code tried to `INSERT` the "new" value → **SQL 2601** → the invoice-number **retry loop** (which retries on *any* unique violation) re-collided and exhausted 3 attempts → the misleading `"Could not allocate a unique invoice number after 3 attempts."` The whole bill failed over a best-effort catalog write. **Fix:** dedup the same way the index compares — `Trim()` + `Distinct(OrdinalIgnoreCase)` and match `existing` as a trimmed `OrdinalIgnoreCase` `HashSet` — in both `CreateAsync` and `CreateStandaloneAsync`, so an existing trailing-space/case variant is recognized and never re-inserted. Verified on the prod-replica by seeding a trailing-space `ItemDescription` and confirming a create with the trimmed description now succeeds (was 2601) with no duplicate row. Diagnosed against the live prod DB (SQL Server 2025) with the operator's read-only credentials.

### 2026-07-24 — Fix bill create on SQL Server 2025: insert invoice + link challans in ONE SaveChanges (real root cause)

- **The actual fix.** On prod (SQL Server 2025 + `MultipleActiveResultSets=True`), a **second** `SaveChanges` inside a user transaction does not reliably see rows a **first** `SaveChanges` inserted in that same transaction. Bill create did exactly that — save the invoice, then in a separate save set `DeliveryChallans.InvoiceId = created.Id` — so the challan UPDATE couldn't see the just-inserted invoice and failed `FK_DeliveryChallans_Invoices_InvoiceId` (SQL 547; prod #828–#830). This is **not** the earlier hypotheses: `OUTPUT` and `SCOPE_IDENTITY` both work fine on prod (verified on a temp table), and the DB compat-level change (170→160) did not help — the fault is EF's per-`SaveChanges` unit-of-work behavior on this engine, not identity read-back. The local prod-replica is SQL 2022 without MARS, which is why it never reproduced. **Fix:** `InvoiceService.CreateAsync` now `Add`s the invoice and links each challan via its **navigation** (`dc.Invoice = invoice`), then calls `SaveChanges` **once** — EF orders `INSERT invoice → UPDATE challan FK` within that single save with no cross-save dependency (challan status set on the tracked entity → surgical column update, no full-graph cascade). The `UseSqlOutputClause(false)` and applock/graph fixes from the same day remain (correct + harmless). Verified: 20-way concurrent burst all 201 with every challan linked+invoiced, build 0 err, audit 67/67, basic 37/37, stock 76/76.

### 2026-07-24 — Fix bill create broken by SQL Server 2025 (compat 170): stop EF using the OUTPUT clause

- **The real, blocking prod cause.** Production `<master-prod-db>` was on **SQL Server 2025** at **compatibility level 170**. EF Core 9 reads a newly-inserted row's identity via the T-SQL `OUTPUT` clause (`INSERT … OUTPUT INSERTED.[Id]`), and at compat 170 that read-back returns **0 rows** — so `created.Id` came back **0**. The bill-create flow then set `DeliveryChallans.InvoiceId = 0`, which violated `FK_DeliveryChallans_Invoices_InvoiceId` (SQL 547); the same broken INSERT earlier surfaced as the `DbUpdateConcurrencyException` "expected to affect 1 row, affected 0". Bills last created successfully **2026-07-16**, consistent with the DB being moved to SQL 2025 around then; the item type the operator created was coincidental. The local prod-replica runs SQL 2022 (compat 160), which is exactly why it never reproduced. **Fixes applied:** (1) prod DB compatibility level lowered 170 → 160 (reversible, immediate unblock); (2) durable code fix — every entity is configured `ToTable(t => t.UseSqlOutputClause(false))` in `AppDbContext.OnModelCreating`, so EF uses the classic `INSERT` + `SELECT … WHERE @@ROWCOUNT = 1 AND [Id] = SCOPE_IDENTITY()` path that returns generated keys correctly on **any** server compatibility level (survives a DB reset back to 170 or a new tenant DB provisioned at 170). No entity uses a concurrency token, so dropping the OUTPUT read-back is safe. Verified: EF now emits `SCOPE_IDENTITY()` (0 `OUTPUT INSERTED`), build 0 err, audit 67/67, basic 37/37, stock 76/76, tenant-iso green.

### 2026-07-24 — Fix deterministic 500 on bill create (challan transition) + capture inner exceptions

- **A bill create that got past number allocation could still 500 at the challan-transition step** (`DeliveryChallanRepository.UpdateAsync`, prod #828 — a `DbUpdateException` whose generic outer message hid the real SQL cause). Root cause: the transition called `_challanRepo.UpdateAsync(dc)` → `DbSet.Update(dc)`, which marks the **entire loaded challan graph** (Client, Company, Invoice, DeliveryItems, ItemTypes, DuplicatedFrom) Modified and fires a **full-column UPDATE for every one of them**. For challans whose shared Client/Company rows don't round-trip a full-column rewrite cleanly on prod, one of those cascade UPDATEs failed — even though the challan itself was perfectly valid (a clean synthetic clone reproduced the *success* path locally, confirming the fault was the cascade, not the challan). Fix: the transition is now **surgical** — the challan is already tracked, so only its own `Status` / `InvoiceId` / `PoDate` columns are marked modified and saved; no graph cascade. **Also**: `GlobalExceptionMiddleware` now records the **full inner-exception chain** (message + `ToString()`) in the audit log, so a `DbUpdateException`'s real SQL error/constraint is diagnosable straight from the log without a repro. This surfaced only after the number-race fix (below) let creates reach the transition step.

### 2026-07-24 — Fix intermittent 500 on concurrent bill create (invoice-number race)

- **Creating a bill occasionally failed with a 500 (`DbUpdateConcurrencyException` / "affected 0 rows").** Root cause was a concurrency race, not the item type the operator had just added. When two bill-creates for the same company arrived at nearly the same instant (operator double-click, or a client auto-retry), both read `MAX(InvoiceNumber)+1` and raced on the unique index — surfacing intermittently as SQL 2601 (duplicate key), 1205 (deadlock), 544 (explicit IDENTITY_INSERT from a reused entity graph) or an EF "affected 0 rows" concurrency error. The retry loop only caught 2601/2627, so the other variants fell through to a 500. Confirmed on the prod audit log (6 occurrences across both tenants over ~6 weeks, all at the first `SaveChanges`) and reproduced locally against the prod-replica DB (60 simultaneous creates → 54 failed; 2 simultaneous → one failed every time). Fix: **all three invoice-number allocation paths** (`CreateAsync`, `CreateStandaloneAsync`, `CreateNote`) now take a transaction-scoped `sp_getapplock` keyed per company (`invoice-alloc-{companyId}`), so same-company creates run the `MAX+1`→INSERT critical section one-at-a-time (auto-released on commit/rollback; different companies never block each other), and each attempt builds **navigation-free** line clones with a full `ChangeTracker.Clear()` on retry so a rolled-back graph can never be re-inserted or phantom-updated. No schema change, no migration. Post-fix the same repro is **60/60 + 20/20 green** with unique sequential numbers. (`PurchaseBill` / `GoodsReceipt` share the same latent `NumberAllocationRetry` race but were out of scope here — flagged as a follow-up.)

### 2026-07-20 — FBR adjustment drift tolerance raised to 10 PKR (config-driven)

- **"Bill changed — re-adjust bill" no longer blocks FBR submission over a few rupees of rounding.** When the tax consultant adjusts quantities / unit prices on the dual-book FBR overlay, rounding across many lines routinely leaves the overlay total a rupee or two off the delivery-bill total. The stale-adjustment guard treated that as "the bill changed after it was adjusted" and blocked Validate/Submit. The acceptable tolerance is now **10 PKR** (was a hardcoded 2 PKR) and is a single operator-tunable setting — **`Invoice:NarrowEditTotalTolerancePkr`** in `appsettings.json`. All three consumers read that one key so they can never disagree: the `FbrAdjustmentStale` UI flag and the narrow-edit / adjustment total-preservation guard (`InvoiceService`), and the Validate/Submit gate (`FbrService`, which now takes `IConfiguration`). This directly clears cases like Hakimi invoice #3842 (bill Rs 287,000 vs FBR Rs 286,998). A read-only sweep of every adjusted invoice in the prod replica shows the largest real drift is **0.80 PKR**, so 10 PKR sits well above genuine rounding noise yet far below any material bill change. Also excluded `tools/**` from the main API compile (mirrors the existing `scripts/**` exclusion) so a locally-built ETL tool's generated `obj/` no longer breaks the API build with duplicate assembly attributes.

### 2026-07-18 — PO parser: stop the column reader from wrecking tuned production formats

- **Fixed a severe regression the generic parser introduced on real production POs.** An audit re-parsed all **125** PO PDFs ever uploaded to production (read-only) and found the new column-position reader garbled **98** of them. The column reader assumes every header column also appears in every data row; the Meko Denim/Fabric + Innovative Aqua layouts merge the item **code into the item-name cell**, and Lotte's "Non-Inventory Items" layout leaves the **Required Delivery Date** cell blank — both shift the data columns left of the header, so descriptions collapsed to bare UOM tokens (`PC`, `PCS`, `TIN`, `RFT`) and quantities became the rate/amount (e.g. `S.S JUBLEE CLIP 2"`×10 → `PC`×215). The parser now runs the tuned adjacency scanner alongside the column reader and **prefers whichever yields more plausible items** (real product names over mis-mapped UOM tokens), so the column reader still wins on well-aligned tables (and where it reads a buried quantity better) while the adjacency scanner recovers the misaligned production layouts. Also restored two footer stop-markers (`Total <amount>` at line-end, `Sales Tax Amount`) the earlier rewrite had dropped, which were leaking totals into the last item. All **125** now parse as well as or better than before; the offline harness stays green (**197/197** diverse, **57/65** adversarial, **8/8** new production-format cases) and a new full-item production dump/classify tool backs the read-only check.

### 2026-07-18 — Generic PO parser + Parser Feedback

- **Generic PO parser — works for (almost) any PO layout** — item extraction was reworked to be layout-agnostic. Only **Description and Quantity are required** now; the Unit column is optional (defaults to `Pcs`), as are the PO number/date labels. A column-position reader parses each field by its header's column, so it handles arbitrary column order, **alphanumeric item codes** (`A100`, `SKU-9931`), **no unit-of-measure column**, header-word **synonyms**, thousands separators + decimals, currency in price columns, multi-line descriptions, and multi-page footers — and never confuses the quantity with a price/amount column. The legacy scanner remains as a fallback. Hardened over two adversarial rounds (**197/197** diverse + **57/65** adversarial layouts); a committed regression harness (`scripts/po_parser_harness`) and a production read-only check on real uploaded PDFs (`scripts/po_parser_prod_regression.py`) gate future changes. Runbook: `PO_IMPORT_PARSER_GUIDE.md`.
- **Parser Feedback on PO imports** — when a PO parses, the import Review screen shows a **Parser Feedback** question above Create — *"Was this Purchase Order imported correctly?"* (Yes / No). Optional and non-blocking; the answer, the original PDF, and the parser version are retained. New `api/import-feedback` endpoints list flagged imports, download the original PDFs (single or ZIP), and report accuracy — a foundation for improving every document importer. Gated by `importfeedback.*` permissions.

### 2026-07-17 — Report client filters, Tax Sheet transfer, invoice-list scroll fix

- **Client filter** (specific client name, e.g. "Lotte Kolson") on both the **Tax Sheet** and the **Sales** report, each carrying through to its **Excel export**. On the Sales report it sits alongside the existing buyer-type filter (they combine).
- **Transfer remaining → next month** on the Tax Sheet: when the consultant classified only some of a period's invoices, the still-unclassified ones can be moved to a chosen date (defaults to the 1st of next month) in one action, instead of re-dating each bill by hand. The server recomputes exactly what the sheet shows (period + client filter), moves those invoices' dates, and skips any already submitted to FBR. Gated by a new `reports.taxsheet.transfer` permission; audit-logged.
- **Fixed:** the Bills/Invoices list jumped to the top after Validate / Submit / Edit-Save (and other row actions) — it now keeps its scroll position (the list stays mounted during the refresh instead of being replaced by a spinner).

### 2026-07-15 — Bill-mode vs Invoice-mode Item Types (HS-aware) + dual-book reclassification

- **Fixed:** an Item Type picked on the challan-based bill-create form was silently dropped — `CreateInvoiceItemDto` carried no `ItemTypeId` and `InvoiceService.CreateAsync` read the type from the source challan line instead of the operator's pick. The pick now wins (falling back to the challan's type when none is sent), so it persists to the bill line, the Invoice-tab view/edit, and the grouped Sales Tax Invoice print.
- **Item Type pickers are now HS-code-aware and role-scoped:** Bill mode (Bills tab + both create forms) offers only **non-HS** "product family" types (the operator declares what shipped); Invoice mode (Invoices tab) offers only **HS-coded** types (the tax consultant assigns the FBR classification).
- **Dual-book reclassification:** on the Invoices tab the consultant reclassifies each grouped row to an HS-coded type and adjusts qty/unit price. Those changes land on the `InvoiceItemAdjustment` overlay only (no schema change) — the Bill/delivery document keeps the operator's declared non-HS type and real qty, while the Sales Tax Invoice and FBR Validate/Submit read the reclassified HS type. A bill of 10 lines (5 + 5) shows as 2 editable grouped rows.
- **FBR-ready badge + workflow filter are dual-book-aware:** a bill reclassified to HS types in Invoice mode now shows the green "ready" badge and appears under the "ready" list filter (previously it read the non-HS base line and stayed stuck in "not adjusted").
- **UX fixes:** the "Apply same Item Type to all" bulk picker now retains its selection on the create forms; and the Invoice-mode grouped picker shows the line's current (non-HS declared) type instead of an empty "Pick item…", while still offering HS-coded types to reclassify to.
- **"Adjustment out of date" guard:** if the delivery bill is edited *after* the tax consultant reconciled the FBR adjustment (qty / unit price / line changed), the invoice's FBR total no longer matches the bill total. The invoice drops out of "ready", shows a **"Bill changed — re-adjust"** badge + a clear Invoice-mode banner, and FBR **Validate/Submit are blocked server-side** until the consultant re-adjusts — robust across repeated bill edits (a per-line snapshot backfills onto existing adjustments). When re-opening a stale invoice, the rows show the consultant's **last adjusted** quantities & unit prices, each with a **"bill: …"** note showing what the bill now says; the total-preservation panel shows the gap between the last adjustment and the current bill so they can reconcile to the bill total, then Save.

---

## Roadmap

- [x] Multi-company delivery challans
- [x] JWT authentication & role-based access
- [x] Server-side pagination & filtering
- [x] Invoice generation from challans
- [x] GST calculations with amount in words
- [x] FBR Digital Invoicing (V1.12)
- [x] AI-powered PO import (Gemini)
- [x] Customizable print templates (HTML + GrapesJS)
- [x] Excel export
- [x] Audit logging
- [x] User management
- [ ] Dashboard analytics & charts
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
