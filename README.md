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

## Changelog

- **2026-12-28:** Printing no longer adds a last page that holds only the signature. At some lengths only the blank space under a document ran past the page, and the browser opened one more page for it. It showed on challans, orders, purchase bills, notes and vouchers at a few item counts.
- **2026-12-27:** Documents printed through MCP are now laid out as the Print button lays them out: the signature sits at the foot of every page and the totals keep clear of it. Scripts inside a template do not run, and a print that Edge leaves hanging is retried. The print script starts again on this line, where a missing file extension had stopped it.
- **2026-12-27:** In the ready-made Boxed Traditional Challan and Goods Receipt, the signature box prints in one piece at the foot of every page. Only its last cell used to be placed there, with the rest left under the items.
- **2026-12-27:** On printed documents the signature no longer runs into the totals, amount in words or notes when they fall near the foot of a page. Every design keeps room for the signature on every page, saved templates included, and totals move to the next page whole.
- **2026-12-27:** Printed vouchers, invoices and notes with a shaded total row no longer show an empty coloured block under it; saved templates get this without any change. In the ready-made Green & Gold quotation, the signature no longer runs into the totals when they fall near the foot of a page.
- **2026-12-27:** Eleven ready-made print designs no longer print their colour band in the middle of the page: Corporate Navy, Bold Banner, Green & Gold and Teal / Slate for Bills and Purchase Bills, Green & Gold for Quotations, and Elegant Premium for Challans and Goods Receipts. The band now sits at the foot of every page, under the signature. Templates already saved by a company are not changed.
- **2026-12-27:** Downloaded PDFs of invoices, bills and challans no longer let the signature cover the last rows of a page: every page now keeps room for it, and a page that is too full continues on the next one. The totals box and a row with a photo are no longer cut across two pages, and sidebar text that runs up the page reads correctly.
- **2026-12-27:** The FBR preview now shows exactly what Submit sends. It could show a line's own sale type, unit or HS code where Submit files the item catalog's, or the invoice scenario's sale type; it now applies the same refresh, without changing the invoice. Opening it on an invoice already filed says so, and an invoice filed before 19 Nov 2026 shows the 4% further tax FBR was really sent when the invoice itself says 0. Further tax is unchanged: FBR gets the rate on the invoice, 0% included.
- **2026-12-18:** Updated the ChatGPT steps in the MCP setup guide and in My Profile. ChatGPT now adds a custom MCP server from its Plugins page, without Developer mode, and needs a Business, Enterprise or Edu plan; the guide says so and lists the current steps.
- **2026-12-16:** Fixed: an invoice for solar panels at 10% was refused by FBR because SN005 filled in the SRO serial number meant for 5% goods. At any other rate the serial is now taken from FBR's own list for that rate, or left for you to enter. Edit invoice now shows the SRO schedule and serial of each line, so a wrong one can be corrected without making the invoice again.
- **2026-12-14:** Invoices under a reduced-rate scenario (SN005 / SN028) can now carry the rate the goods are taxed at, such as 10% for imported solar panels, instead of always 5%. The rate is chosen from FBR's own list for the invoice date and filed as FBR publishes it; if FBR cannot be reached, the rate can be typed.
- **2026-12-13:** A company that does not keep stock (Enable inventory tracking switched off) now bills on its item types alone. Invoices take nothing out of stock, nothing is priced from stock, and each item's sales tax rate comes from its sale type: 25% for goods listed in SRO 297(I)/2023, 18% for the standard rate. The invoice follows the item picked (SN024 for a 25% item), and an 18% item and a 25% item cannot share one invoice.
- **2026-12-11:** Import Costing now names the lines behind each banner at the top of "Check the lines". A new red banner lists the lines that must be fixed (or left out) before the GD can come in, and the warnings for a rate above 50%, a cost that would be replaced and a cost that does not fit the stock each give their row numbers. Every row number is a link that jumps to that line, where "Fix this line" corrects it on screen. Before, the banners only counted the lines.
- **2026-12-11:** New on the Stock page: Month watch. For any month it lists, as they happen, the things that make the books differ from the consultant's stock sheet: entries typed after the month was matched to a sheet but dated inside it, hand stock adjustments, invoice lines whose description reads like another item's goods, invoice lines whose stock cost is far from their amount, and items below zero. A clean month shows nothing. Read-only; also available to agents as `check_month_watch`.
- **2026-12-11:** AY Traders' gate / ball valve item (8481.1000) now matches the consultant's October sheet line by line, not only in value. It had been matched to the September sheet with the match dated 18 Oct, which put back gate valves an October invoice had already taken, so the item showed 3,163.75 gate valves where the sheet has 1,652 brass ball valves. A one-time repair corrects the count (no value moves, booked as a correction of earlier counts), matches the item to the sheet's GD line as at 31 Oct, and re-posts October's stock relief. It applies only if the item still reads as before.
- **2026-12-11:** Reconcile to stock sheet now matches an item the sheet shows below zero (goods sold before their GD came in). Before, such rows were quietly set aside, so re-matching a month to a corrected sheet left those items on the earlier sheet's figures. The item is now matched to the sheet's value as an amount owed, the next GD for it pays that off first, and its quantity stays the books' own. A sheet row below zero for an item the books still hold stock of is shown as an error to resolve.
- **2026-12-11:** AY Traders' October 2026 stock now matches the consultant's corrected sheet. October had been matched on 14 Nov to a draft sheet, and two items the corrected sheet shows below zero (conveyor belt and baby cutlery) could not be re-matched on screen, so they kept the draft's figures. A one-time repair on start-up sets both to the corrected sheet, adds the sheet's two small leftovers (plastic bottle, warm palace) on 31 Oct, and re-posts October's stock relief. Each change is made only if the rows still read as before. The remaining difference is 2.49, from rounding on the sheet.
- **2026-12-10:** Fixed: a stock adjustment could change value after it was saved. Invoices for a month are usually typed in the next month, and an invoice dated before an adjustment but typed after it changed which GDs the adjustment drew from. The value correction saved with it did not change, so the stock dropped below "GDs in less invoices". A stock adjustment now keeps the value it moved on the day it was saved, whatever is typed later; its quantity is unchanged. Adjustments saved before this keep working as they did. One reversed pair of adjustments on Pak Trade's 8424.3000 item, where an invoice typed this way had taken the stock 1,107,164.90 too low, is repaired once on start-up and its stock relief is re-posted.
- **2026-12-09:** Deleting every GD that came from a costing file now frees that file to be imported again. Before, the same file was refused as "already imported" even though nothing from it was left on the books. While any GD from the file is still there, the file stays blocked, so a re-import cannot duplicate it. The delete says when the file has been freed, and the audit log records it.
- **2026-12-09:** Saving and deleting a GD costing now writes an audit log entry: who did it, for which company, which GD numbers, the costing mode, the file name and the number of lines, and on a delete what was reversed (arrivals removed, balances reversed or deleted, journal entry withdrawn). Before this a GD could be saved and deleted with no trace in the audit log. The entry is written in the same transaction as the save or delete, from the screen and from AI agents alike.
- **2026-12-08:** Every stock adjustment now needs a reason, quantity changes as well as value changes. The adjustment dialog marks the field as required, and AI agents must give one too. Reconcile to stock sheet now lists the hand adjustments made since the company's last reconcile, with their reasons and whether the item is on the sheet, so you see what the sheet is about to overwrite.
- **2026-12-08:** On a new or edited invoice, a line whose item holds several different products says which, and a line whose description reads like another item's goods (for example V-belts on a conveyor-belt item) says which item and HS code it looks like. These notes are warnings only and never stop a save. The product-name rule also now tells a V-belt from any other belt.
- **2026-12-08:** A new GD line whose product name has nothing in common with the item already under its HS code now comes in as a new item instead of being added to that item. The line says why, and choosing the existing item still puts the goods there. Names that describe the same goods (plurals, spelling slips, "made of" wording) still land on the existing item. Stock > Split an item now lists the items that already hold several different products and shows each item's products as buttons: one click ticks that product's GD lines and fills in its name for the new item.
- **2026-12-08:** AI agents (MCP) can put an old invoice on the "invoice takes its amount out of stock" rule. Invoices entered before 17 Nov 2026 took out the quantity typed on them, so a small amount billed against costly units drained far more stock value than it billed. `prepare_invoice_stock_by_amount` takes the invoice, works out from the stock walk the quantity its amount buys, and shows the item's value before and after; on approval it stores that quantity, re-posts the cost of goods and records it in the audit log. The invoice, its print and its FBR filing do not change, and the item may go below zero until its GD arrives. Needs the stock policy permission and access to every division.
- **2026-12-07:** Fixed: Reconcile to stock sheet corrected a quantity against today's stock instead of the stock on the sheet's date. Stock that came in or went out after the sheet's month end was folded into the month-end correction, so the month was off by that amount. The correction is now the sheet's count less what the books held on the sheet's date, and later movements stay where they are. Found on Pak Trade's October sheet, where units added in December landed in October.
- **2026-12-07:** Reconciling to a consultant's stock sheet can no longer quietly write a GD down to a draft sheet's figures. The plan now lists every row whose value per unit differs from the GD the books recorded (more than 5% and more than Rs 1,000) and holds Reconcile until someone ticks that the consultant confirmed the sheet. A month that was already reconciled says to which sheet and asks before a second sheet replaces it. A stock value correction now needs a reason, and one dated in a later month than the item's last stock-sheet match asks first, because a correction to that sheet belongs on its date. AI agents get the same checks through `prepare_stock_reconcile` and `prepare_stock_adjustment`. Found on AY Traders' October stock, which was reconciled to a draft sheet and then corrected in December.
- **2026-12-07:** AI agents (MCP) can set an invoice's customer PO the same way: `prepare_invoice_po` takes the invoice, the PO number and an optional date, shows the plan, and on approval saves it through the screen's own Add PO / Edit PO path. It works on invoices filed with FBR or not (FBR is not sent the PO), a blank number takes the PO off, and voided invoices, notes, invoices made from challans and other companies' invoices are refused. Needs `bills.manage.update` and the bills write scope.
- **2026-12-07:** An invoice with no delivery challan can take the customer's PO number and date at any time, filed with FBR or not: **Add PO** / **Edit PO** on the invoice opens a small form, and a blank number takes the PO off. FBR is not sent the PO, so a filed invoice stays exactly as filed. The Invoice print now also offers the PO date (`{{fmtDate poDate}}`), so a template can show "PO # ... dated ..." and hide the line when there is no PO. A challan invoice still takes its PO from the challan.
- **2026-12-03:** The Stock screen's Cost history is now a list of cards instead of a wide table. Each change shows what changed, the item and HS code, who and when, and quantity, actual cost and selling value with the old figure and the signed difference. The note is shown in full. Nothing is cut off and there is no sideways scrolling, on a phone or a desktop.
- **2026-12-03:** An invoice recorded as filed by hand on FBR's portal can now be deleted, like an unfiled one. Delete appears in its More menu, its goods go back into stock and its ledger entry is removed. Withdrawing the filing on FBR's portal is still done there. Invoices filed through the software keep the credit-note route.
- **2026-11-30:** Revising a GD from a sheet no longer refuses a quantity that is less than what has already been sold, or a sold line that the revised GD drops. In a company valued FIFO by GD the revision applies and the item shows a negative balance, as it does when goods are invoiced before their GD arrives; the plan lists each such item and the balance it will show. A company on the weighted average that refuses sales beyond stock still refuses such a revision.
- **2026-11-27:** A recorded GD can now be revised from one sheet instead of one line at a time. On Purchases > Consignments, a GD whose goods arrived has a Revise action: download the GD as a sheet (it is already in the upload format), change figures, add rows for new lines and delete rows the GD no longer has, then upload it. The plan shows every line that changes, is added or is removed, with quantity, landed cost and selling value before and after, and nothing is written until you press Revise. It applies all together or not at all, re-posts the GD's journal entry once, and never changes a filed invoice. It is refused when the revised GD would bring less of an item than has already been sold, and names the item and the figures. Agents get the same through MCP (`prepare_gd_revision`).
- **2026-11-21:** Fixed two importer display issues. On an invoice priced by amount, the quantity leaving stock is now worked out on the GDs claimed by the invoice's own date. A back-dated invoice used to be quoted as if a GD claimed in a later month were already available; only the preview was affected, not the stock. The GD panel also now shows, as consumed, what a GD paid toward sales invoiced before it arrived (it showed 0).
- **2026-11-21:** Fixed: Annex-H1 understated "Purchased / Imported" when a GD paid off sales invoiced before it arrived. It reported the GD net of what went to those sales, and put the difference in Other. A GD is now reported at its full value, and the hand-over to the earlier sales cancels out within Other. On the monthly stock sheet, that GD's line opens at its full value too. Closing stock, supplies and the ledger don't change; only the split between purchased and other does, in the month such a GD arrived.
- **2026-11-21:** Importers can invoice goods before their GD arrives. In a company valued FIFO by GD, an invoice for more than the stock holds is no longer refused: the invoice form warns, the invoice saves, and the item shows a negative balance. When the GD is entered, it pays off those earlier sales first, oldest first, and only what is left becomes stock. "Block selling beyond stock" still applies to weighted-average companies and to sales orders, and importing an opening stock sheet no longer switches it on.
- **2026-11-20:** The monthly stock sheet's **Consumed** now shows what that month's sales took (net of sale returns), the same figure as Annex-H1's supplies. Stock adjustments, revaluations and stock-sheet restatements go in a new **Other (adjustments)** block after Cost of Good Sold, with stock going out shown as positive, as on Annex-H1, so Opening − Consumed − Other = Balance on every row and the Summary lists Other. Before this, an adjustment reversed the same day was counted as consumed, and a month with a restatement didn't add up row by row. Opening, Balance, Annex-H1 and the Stock screen are unchanged.
- **2026-11-17:** Import Costing no longer shows "New goods arrived on this GD" as a radio button with nothing else to choose: it is now a plain note in the step, styled like the rest of the screen. New arrivals has been the screen's only mode since one-off pricing left it in October; nothing about what a GD saves changes.
- **2026-11-17:** Invoices entered from now on take their **amount** out of stock instead of their quantity, in every company valued FIFO by GD, old and new; there is no setting. Every invoice already entered keeps its figures, whatever its date. An item's stock value is always what its GDs brought in less what was invoiced, whatever order the GDs and invoices are typed in, which is how a consultant's GD stock sheet works. The quantity that leaves is what the amount buys at the GDs' cost, so the quantity typed on an invoice no longer moves stock. A GD entered after the sales it covers works out their quantities again. The stock-shortage check compares the invoice amount with the stock value.
- **2026-11-16:** New for whoever supports importers: `scripts/stock_sheet_check`, read-only tools that read a consultant's stock sheet, read the software's stock, compare the two per HS code and invoice, and make the copy of a sheet the Reconcile screen can read; and the `reconcile-stock-sheet` skill that walks through finding and fixing a difference.
- **2026-11-16:** Fixed: correcting a stock count upwards while the value stays the same was refused with "That would take the stock value (or actual cost) below zero". It stopped a stock-sheet reconcile that included such a quantity correction, and the same correction on the Stock screen. The check now measures the value after the added units are in.
- **2026-11-16:** An invoice already filed with FBR, whose Edit is closed, now offers **Edit descriptions** on its card and in the table. It opens a small window where only the line descriptions can change; items, quantities, prices, totals, stock and the FBR filing stay as they are, because FBR is sent no description. A description left blank shows the item's name. Same permission as Edit, the invoice's own company and division only, and audited. Route `PATCH /api/invoices/{id}/descriptions`.
- **2026-11-15:** An invoice line priced from an amount now takes out of stock what the amount buys, not the whole units the invoice shows. Billing a small amount against one costly unit used to remove the whole unit's value from stock, which left the stock value far below a stock sheet that deducts invoice amounts. The invoice, its print and the FBR filing are unchanged (whole units); only the stock movement carries the fraction, and a credit note returns the same share. The invoice forms say so on a line where the difference is a tenth of the quantity or more; a quantity and rate typed by hand still take the whole quantity. Existing invoices are not changed. New: Stock `bill-cost-check` (and MCP `check_bill_stock_cost`) lists, for a period, the invoice lines whose amount differs from the stock value they took out, largest first, and MCP `prepare_bill` accepts a line `amount` priced from stock as the screen does. Migration `AddInvoiceItemStockQuantity` (one nullable column).
- **2026-11-15:** A stock sheet is dated on the last day of the month it describes. Reconcile to stock sheet (screen, API and MCP `prepare_stock_reconcile`) refuses another date and names the month end to use; a physical count taken mid-month is sent as a stock count (`isStockCount`). The screen already sent the month end, so nothing changes there. A September sheet matched dated 18 Oct had put every October sale and GD entered later in front of the match, and each became a late document (AY). Suite `scripts/test_stock_reconcile.py` step 0.
- **2026-11-15:** Fixed: when a GD was entered after a stock-sheet match but dated before it, one item that could not be updated stopped the update for every item on the GD, and the save only wrote a log line, so their values stayed off the consultant's sheet (AY, GD KAPW-HC-65465: the gate valves had sold more than the sheet held, so the washing machine parts and conveyor belts on the same GD were never revalued). Each item is now updated on its own: the GD is added whole, as the consultant's sheet adds it, and sales entered late come off the sheet's lines first. An item that cannot be updated (its sales used more than the sheet held) is left as it was and is no longer flagged on the Stock screen, in MCP or after a GD save: the warning said its value was off when it was not, and offered nothing to do; the month-end reconcile settles it. Quantities never change. Live case 12e in `scripts/test_stock_fifo.py`; harness case 21 in `scripts/stock_fifo_harness`.
- **2026-11-12:** Fixed: two invoice lines with different items but the same HS code, unit, sale type and SRO were refused by FBR as "DUPLICATE INVOICE EXISTS", because product descriptions are filed blank and FBR saw two identical items. The FBR request, and the FBR Submission Preview, now file such lines as one item with their quantities and values added. The invoice, its lines with their own HS codes, and its prints stay as entered. Suite `scripts/test_fbr_identical_lines_merge.py`.
- **2026-11-12:** Fixed: under any FBR scenario other than SN001 and SN002 (SN006 exempt, SN005, SN007, SN024 and the rest) the item picker on New invoice and Edit invoice was empty, because catalog items with no sale type, or the standard-rate default, were treated as standard-rate only. They now show under every scenario; filing gives each line the scenario's sale type. An item saved with another special sale type is still kept out. The edit form's hint now says the scenario sets every line's sale type. Check `scripts/test_scenario_sale_type_filter.mjs`.
- **2026-11-07:** The seed admin can now stop an account creating, editing or deleting companies: tick **Stop this user creating or editing companies** when adding or editing the user. Those actions disappear for that user and any user they create, and the server refuses them. Meant for demo accounts.
- **2026-10-30:** The Bismillah Header starters print the Bismillah correctly. On the invoice, sales tax invoice, quote and sales order starters it showed as garbled characters (the Arabic had been saved with the wrong encoding), and on the others its letters were spaced apart, which breaks Arabic joining. All nine now carry the same Arabic text marked right-to-left, with an Arabic font list that covers Windows, Android and Mac. Templates a company already saved from these starters are not changed.
- **2026-10-30:** Fixed: on a phone, and on any short screen such as a phone held sideways, the fixed top bar and the pinned page header left the list a narrow strip at the bottom. There the page now scrolls as a whole again, with only the slim top bar staying put, and the browser's own bars can fold away. Tablets and laptops keep the fixed header with only the content scrolling.
- **2026-10-30:** A company can be allowed to bill outside FBR, as on the Trader line. The system administrator ticks **Allow SRB / non-FBR bills** on the company (off by default, and only they can change it). The New invoice forms, with or without challans, and Edit then offer a **Tax treatment**: FBR sales tax (unchanged), SRB sales tax at any rate from 0 to 100 (a 25% bill outside FBR included), or No tax. Such an invoice is a normal sale: its goods leave stock, it posts to the ledger, it counts in balances, sales reports and dashboards. It is never validated, submitted or recorded as filed with FBR, carries no further tax, and is not held to the rate the goods were imported at. It stays out of the tax sheet, the Import Tax Desk output tax and the Payable to FBR panel. The card and table say "SRB · Outside FBR"; prints get `{{taxLabel}}`. Migration `CompanyNonFbrBilling`. Suite `scripts/test_importer_non_fbr_bills.py`.
- **2026-10-29:** The stock hint under an invoice line is one short line: what is in stock, how many GDs it came on, and Sell all. The GDs open on demand as a small table below the line, in the order the sale uses them: claimed, in stock, cost each, what this line takes and its value, which adds up to the line amount. Line Total reads "at cost, oldest claimed GD first" instead of one GD's unit cost, which disagreed with the line's blended rate. Edit invoice shows the same caption, with the GD list on hover.
- **2026-10-29:** Fixed: picking a new FBR HS code on an invoice line broke the screen where the HS code master holds units. FBR's unit hint is an object; the line now takes its name as the unit and its FBR unit id, and still falls back to the catalog suggestion when FBR has none.
- **2026-10-29:** The system administrator can add print designs that every company sees as starters. A shared starter appears in the Starter Gallery and the template picker beside the designs shipped with the app, tagged "Added by administrator", and applies like any other starter. It is added, changed, hidden or removed through MCP (`list_starter_templates`, `get_starter_template`, `prepare_starter_template` + `commit_action`) or the `/api/starter-templates` API, by the system administrator only. A design with script, or with anything that looks like one company's data (NTN, CNIC, STRN, phone, e-mail, a logo image), is refused; merge fields the document type lacks must be accepted explicitly. Migration `AddStarterTemplates`.
- **2026-10-29:** Importer list screens are more compact on tablet and desktop. The company picker now sits in the title row beside the title instead of alone on a row of its own (about 20 screens), so most headers lose another 40 to 90px at 1366x768: Invoices, notes, quotes, orders, goods receipts and challans 192-241px to 138px, receipts, payments, transfers and journals 177px to 127px, Customer Ledger and Chart of Accounts to about 70px. A filter row in a pinned header is tighter, so the Cards / Table switch on Delivery Challans stays on the row. The Sales Report, Tax Sheet and Client Ledger keep their explanation (smaller, at most two lines) and a tighter filter card. The Customer Portal's link warning now scrolls with the list instead of being pinned. Import Costing, Stock Reconcile, Data Migration and My Profile use the same title size as every other screen. Phones are unchanged.
- **2026-10-29:** List screens have a compact header on tablet and desktop. Every pinned page header now uses one size: a 1.25rem title, a smaller subtitle, a 38px icon tile and 36px action buttons, with tighter gaps, so the header takes 20 to 55px less of the screen. Clients and Suppliers show their search box and All / Common / Only filter on one row. Phones are unchanged.
- **2026-10-29:** MCP can print documents. `get_document_render_bundle` returns a document with its company's own template, print data and images, signed or unsigned, and `myapp-frontend/scripts/print-document.mjs` turns it into a PDF and prints N copies. It is on for everyone who already has MCP print data and goes away when that is removed. Ported from the Trader line.
- **2026-10-29:** Both New invoice forms (from delivery challans and without challan) now ask "Already filed on FBR's portal?". Ticking it takes the portal's invoice number and the per-HS-code stock choice, and the invoice is saved and recorded as filed in one step, so there is no separate action afterwards. Goods kept in stock are not checked against the stock block. The option shows only to users with the FBR reset permission, and the server checks that permission too.
- **2026-10-28:** Recording an invoice as filed by hand on FBR's portal now asks, per HS code on the invoice, whether its goods leave stock. Every code is ticked ("Take out of stock") by default, as before; unticking one puts that code's goods back in stock. The choice survives edits, undoing the filing takes the goods out again, and MCP `prepare_fbr_reset` takes the same choice as `keepInStockHsCodes`. Additive migration `AddInvoiceItemKeepInStock`.
- **2026-10-28:** An invoice filed by hand on FBR's portal can now be recorded from the Invoices screen ("Filed on FBR portal" under More, for users with the FBR reset permission) and through MCP `prepare_fbr_reset` mode `recordManual`: it is marked filed with the portal's invoice number and no IRN, is never sent to FBR again, and stays editable (Edit now shows on such invoices). Recording it does not change stock: the goods already left stock when the invoice was saved. The invoice card shows Edit, Print, PDF and the next FBR step inline, with the rest under More, and the More menu no longer doubles its labels.

- **2026-10-28:** Bills and Invoices are one **Invoices** screen. One "New invoice" button (from a delivery challan, or without challan), the full edit, void, delete, print and FBR validate/submit all live there; `/bills` redirects to `/invoices`. Sales print one document, the **Invoice** (the TaxInvoice template every live customer already uses); the Bill template type is hidden from the template list, editor, starter gallery and portal choice, while existing Bill templates and portals keep working. The importer never writes the FBR quantity/item-type adjustment. Each line's picker lists the company's catalog and, for users who may add items, FBR HS codes with no item yet: the item is made when the invoice is saved, in the same transaction, after the server re-checks `itemtypes.manage.create`. The stock guard is unchanged and now shows "No stock" before save; on companies that block overselling, "Add item and record stock" opens the item form prefilled (an opening quantity must carry a value). A line is never saved with a blank description (FBR still receives it blank), and one fill rule picks a description from the item in all three forms. Card and table share one labelled, ordered set of actions with tooltips, one FBR status chip and a reason line; a saved banner offers Print / Validate; empty and error states say what to do; phone line items show as cards. Colours come from `theme.js` (`billTheme.js` retired). MCP `prepare_bill` accepts a `newItemType` line (same rules); the print tools no longer offer the retired Bill document. No permission key changed and no migration. `scripts/test_importer_invoice_screen.py` (44 checks), `scripts/test_invoice_screen.mjs` (42 checks), a new case in `scripts/test_tenant_isolation.py`.

- **2026-10-28:** Correcting an earlier stock figure no longer shows as an expense. The monthly stock relief posted every adjustment and revaluation to the Inventory adjustments expense, so onboarding work (FIFO restatements to the client's stock sheet, setting stock to the sheet, reversing temporary adjustments for manually filed FBR sales) swung monthly profit by hundreds of thousands with no business event behind it. A movement now carries `IsValuationCorrection`; corrections post to a new **Stock value corrections** equity account, and losses (breakage, shrinkage, count differences) still post to the expense. FIFO restatements and item splits are always corrections; the Adjust dialog, Reconcile to stock sheet and the MCP tools `prepare_stock_adjustment` / `prepare_stock_reconcile` ask which it is (default: loss). Migration `MarkStockValueCorrections` flags every existing adjustment and revaluation as a correction, and a one-time startup task (`STOCK_VALUE_CORRECTIONS_REPOST_V1`) reposts the monthly relief. Inventory on hand and cost of goods sold do not change. `scripts/test_cogs_periodic.py` suites 7–9.

- **2026-10-28:** A customer's NTN is required only when its registration type is Registered (and the company files with FBR). For FTN, Unregistered and CNIC the client form and the common client form now show the NTN field as optional instead of hiding it or demanding it. An NTN given there is stored in the existing `NTN` field and prints through the existing NTN merge fields. Suppliers are unchanged. Ported from the Trader line.

- **2026-10-22:** A company can no longer end up with two customers, or two suppliers, of one name. Simultaneous saves of one name (a double-click) both passed the duplicate check and both inserted; the check and the save now run under a per-company lock (`Helpers/PartyNameLock.cs`), names are stored trimmed, and a name that differs only by case or outer spaces is refused on create, copy to companies and rename. FBR purchase import no longer creates one supplier per invoice when a file has several invoices from a new seller: it re-checks the company by NTN, then name, before creating. Customer ledger import no longer creates two clients when a workbook lists one customer twice, or names a customer the company already has: the commit matches by the same normalised name as the preview. `scripts/test_party_name_guard.py` (8 checks), `scripts/test_fbr_import_supplier_reuse.py` (10 checks), and a new case in `scripts/test_spreadsheet_import.py`.

> This project evolves across many focused sessions. **Every session that ships a
> feature or bug fix appends a dated entry here (newest first)** — README is the
> running, incremental record of the product's evolution. (See the rule in
> `CLAUDE.md`.)

### 2026-10-22 — AI agents can run the importer end to end

- **An agent can now do what you do on the screens, for your companies only.** Edit any document (quotations, orders, challans, bills, purchase bills, goods receipts, receipts, payments, journals), allocate money received to bills, record withholding tax certificates, adjust stock and read its values, movements and month-end tie-out, delete and cancel documents, raise credit and debit notes, file bills with FBR, move money between your accounts, reconcile the bank and your stock sheet, raise supplier debit notes, run every accounting report, attach files and edit print designs.
- **Every change is still a plan you approve first**, and deleting, FBR filing, banking, files and print designs are each a separate permission you grant on the token. Every tool checks that each record it touches belongs to a company you hold.
- Staff accounts, roles and company access are not offered to agents yet.
- Pinned in `scripts/test_mcp_parity.py` (189 checks) alongside the existing MCP suites.

### 2026-10-22 — A back-dated GD keeps the stock sheet in line by itself

- **Saving a GD now fixes its own late items.** A GD dated before an item's last stock-sheet match or value correction is added to it while the GD is saved, so stock rises at the GD's value straight away and the books stay equal to the stock sheet. The import result says so; the Stock page's late-GD panel is only needed when the fix cannot run (a closed month, or stock with no GD behind it).
- **The stock Adjustment asks "Were these goods sold?"** before taking quantity out or writing held stock down to nothing, and points to entering the sale bill instead.
- Pinned in `scripts/test_stock_fifo.py` suites 12c and 12d and `scripts/test_stock_adjust_warning.mjs`.

### 2026-10-22 — A late GD no longer hides behind a value correction

- **A write-down entered before a GD can no longer swallow that GD's value.** When stock was written down and a GD dated earlier was entered afterwards, the write-down landed on the GD's units: on production one item showed its new GD's units worth nil, and the Inventory account ran short of the stock sheet by the GD's value. The late-GD check that already covered stock-sheet matches now covers value corrections too: the GD import warns, and the Stock page's late-GD panel puts the value right in one step.
- **Agents can find and fix these.** Two MCP tools, `find_late_gd_value_fixes` and `prepare_late_gd_value_fix`, run the Stock page's own check and fix. The agent passes only the company; the ERP works out every line, and the fix still needs approval before it commits.
- Pinned in `scripts/test_stock_fifo.py` suite 12d.

### 2026-10-21 — PO import and PO formats need a company you hold

- **PO parsing and format samples now require a company, and check it.** Parsing a PO (PDF or pasted text) and uploading a sample on the PO Format screen matched against the saved formats of the company given, or of every company when none was given. The match comes back with its company and customer, so another tenant's names could be read. Both now refuse to run without a company and refuse one the user does not hold.
- **The PO archive lists and downloads only your companies' uploads.** Naming another company is refused, and an upload with no company is shown to nobody. Production had no such uploads.
- Pinned in `scripts/test_tenant_isolation.py` ("unguarded companyId routes").

### 2026-10-21 — AI agents (MCP) for the importer

- **Connect Claude, Codex or ChatGPT to the ERP.** The site now serves a hosted MCP endpoint at `/mcp`: an agent signs in as one user (a token from Profile, or "sign in to connect" with company and scope choice) and can do exactly what that user can, in the companies they hold, and nothing else.
- **What an agent can read:** customers, suppliers, items (with your company's own names), quotes, sales orders, challans, bills, purchase bills, goods receipts, receipts and payments, GDs with their lines and charges, letters of credit, the GD register and input-tax worksheet, stock quantities and opening balances, the Sales report and Tax Sheet, customer and supplier balances, trial balance, profit and loss, balance sheet, cash book, payables ageing, party ledgers, print templates and print data. Payment status and bank details are never shown.
- **What an agent can prepare** (each saved only after a person approves the plan, and checked again at that moment): customers, suppliers, items, quotations, sales orders, challans (also from an order), bills, FBR validation (never submission), purchase bills, goods receipts, customer receipts, supplier payments, hand-entered GD costings, GD charges and line corrections, claim months, letters of credit, opening balances and journal entries. Deleting, voiding, FBR submission, notes and company or user changes stay manual.
- **A premium switch held by the primary admin.** Nobody has MCP until the primary admin grants it (Profile, Manage MCP Access), the Administrator role does not carry it, and other administrators cannot grant it. Each user's agents have an hourly ceiling per kind of change, and every call is in an activity log.
- The opening-balance, claim-month and letter-of-credit screens now share their code with the agent tools, unchanged in behaviour. Migration `AddMcpAgentAccess` adds six tables. Reference: `docs/MCP_AGENT_ACCESS.md`.

### 2026-10-21 — A late GD no longer leaves the stock value wrong

- **Updates no longer interrupt work.** A deploy used to remove the site's files before uploading them again, so anyone using the ERP during an update saw a missing page. Now only a short "One moment" pause is shown while the new version goes on; an open screen shows a small "Reconnecting…" note, keeps what was typed, and carries on by itself, and the new version is picked up on the next page change instead of reloading the screen being worked on (the same deploy the Trader and Customize installations already use).
- **Every stock-sheet match is now in the audit log.** A match applied through *Reconcile to my stock sheet* or *Add these GDs to the stock-sheet match* was saved without its audit entry; both the action and each restatement it makes are now recorded, with who ran them, and two on the same day are no longer folded into one entry.
- **Spotted when it happens.** A GD dated before the last stock-sheet match ("Reconcile to my stock sheet") is marked line by line in the GD import review, and the import result says how many items it affects. Until now such a GD left those items' value off with nothing on screen to say so (quantities were always right).
- **Put right in one step.** The Stock page (and the GD import result) lists only the items whose value would actually change, with the GDs involved. *Check what it will change* shows the value before and after without saving; *Add these GDs to the stock-sheet match* applies it on the match's own date. Quantities never move. Needs the "Stock rules: Change" permission.

### 2026-10-20 — Roles & Permissions tree regrouped; opening balance in the Opening column

- **The permission editor now follows the sidebar.** Sections are Dashboards, Stock, Sales, Purchases, Accounting, Reports, Master Data, Settings and Administration; each module is named as its menu item, and every action is in plain words ("See list", "Add", "Edit", "Submit to FBR", "Sell more than is in stock"). Actions appear in the order you meet them, not alphabetically. No permission was added, removed or renamed: every role keeps exactly what it had.
- **Customer opening balance** moved to Master Data → Clients → Opening balance, and that one tick is now enough to use it.
- **Customer Ledger** shows an opening balance in the **Opening** column (and as the drill-down's Opening figure) whatever date it was entered on, instead of under Invoiced. The opening-balance form now suggests the day before the company's first bill.
- **Opening balances, everywhere a balance is read.** The Clients A/R column, aged receivables, the dashboard receivables figure and drill (its own "Opening balance" column) and the customer portal's outstanding total now include them — including a customer who had paid ahead. They are no longer counted as sales or as invoices anywhere (sales register, Invoice Sales Detail, FBR pending count, invoice counts), no longer appear on the Bills / Invoices / Credit Notes lists, and cannot be edited, deleted, voided, printed or sent to FBR as a bill. Receipts settle an opening balance first, whatever date it carries. An opening balance no longer locks the company's starting numbers or stops the general ledger being turned on.

### 2026-10-20 — Customer opening balances

- **Enter a customer's opening balance by hand.** Customers list → the wallet button on a customer: whether they owe us or had paid ahead, the amount and the date. Saving again replaces the earlier figure; Remove clears it. New permission `customerledger.opening.manage`.
- **It shows everywhere a balance does** — the customer ledger (as an "Opening balance" row), the statement, the A/R column and receipts, which can be applied against it. Once receipts are applied it cannot be lowered below them or removed.
- **It is not a sale.** It posts to Accounts receivable against Retained earnings, never Sales, is never sent to FBR, and is left out of the dashboard sales figures (as the ledger import's opening rows already were in Invoice Sales Detail).

### 2026-10-18 — Dashboards redesigned: every figure opens what makes it

- **Overview dashboard.** Net sales, landed cost of sales and margin, receivables, receipts, payables, stock and recoverable tax now sit in grouped tiles. Click any figure to see the rows behind it; the rows always add up to the tile, with a second level (customer to its invoices, tax line to its documents). Margin is sales less the landed cost of what left stock, not the declared cost of goods.
- **Payable to FBR.** A tax panel shows output tax, further tax, 236G/H billed and withholding against input tax claimed (with the 8B cap), by claim month, taken from the Import Tax Desk worksheet. It needs the sales dashboard permission and is company-wide only.
- **Receivables** are the aged receivables report's total, net of receipts on account. A division-restricted user is told the figure is company-wide rather than shown a partial one. There are no ageing buckets and no past-due figure, for the reason the Payment Status reports were removed.
- **Data-health notes** at the top of the Overview flag bills that need attention (for example items with no landed cost); each opens its rows.
- **Accounting dashboard** is rebuilt on the same pieces: cash and liquidity, working capital, stock and tax position, the import book (when the ledger is on), where the capital sits, profitability, a Top 10 customer balances chart and monthly charts. With the ledger off, ledger figures say so instead of showing zeros.
- Drills and clickable charts only appear for users who may open them; the period and any open drill survive Back from "Open bill". A credit or debit note in a drill opens on its own Credit Notes / Debit Notes screen.
- The Overview loads faster: stock is walked once per load instead of about fifteen times.
- **Stock page** restyled to match: a compact header with the company, an "as of" time and the inventory / costing chips; Adjustment and Opening balance up front, with the stock sheet, monthly sheet and Annex-H1 under **Export** and Reconcile, Split, Cost history and Switch to V2 under **Tools**. The totals are a KPI strip, and one card holds the tabs, search, columns, a totals row and the pager. An expanded item shows its **GD lots** and **Movement history** as two tabs. Every column, export, dialog and permission is unchanged; the landed cost and margin totals now also need the actual-cost permission, and the dialogs' Save cannot be pressed twice.

### 2026-10-09 — Tighter admin layout, Consignments fits without scrolling

- **Fix**: the Consignments list no longer scrolls sideways on a laptop. Date and line count sit under the GD number, Settled sits under Credited, and the status badge sits under Outstanding, so the table fits at 1280px with real GD amounts. The company picker and the outstanding total now share one toolbar.
- **Navigation**: the breadcrumb at the top of each page now uses the same section names as the sidebar (Master Data, Settings, Administration…), covers every page, and shows the current page in bold. Sidebar group headers no longer look like raised tiles, the brand row lines up with the top bar, and profile and logout share one row at the foot of the sidebar. On phones the top bar shows only the page name and the avatar.
- **Pop-ups**: every form and dialog built on the shared modal style has a slimmer header, body and footer, and tighter field spacing, so more of a form fits on screen.
- **Import Tax Desk**: the worksheet keeps its Month column frozen while it scrolls sideways, and figure headings wrap so each column is only as wide as its numbers.
- **New Purchase Bill**: the header fields flow in one grid (date, GST, withholding, supplier bill, IRN, payment on one row on a laptop) with no gap where the division picker sits for a company without divisions.
- **Bills / Invoices**: the filter bar keeps the Cards/Table switch on the same row on a 1280px screen.
- **Phones**: the Import Challans template warning, the Divisions company picker and the Data Migration file picker no longer push the page wider than the screen.
- **Polish**: page titles no longer centre themselves, buttons no longer jump on hover or show a purple ring, and the pagination bar takes less room.
- **Sales — card and table actions**: Bill, Invoice and Challan cards show their everyday actions (View, Print, Edit; Validate and Submit on an unfiled invoice; Generate Bill on a pending challan) and fold the rest into a "⋯" menu, so a card's buttons fit on one row instead of four. The Bills, Invoices and Challans tables do the same, which stops the Bills table scrolling sideways on a laptop. Every action is still there, behind the same permissions; the menu works from the keyboard.
- **Sales — page fixes**: Item Rate History lines up with the other pages and keeps each amount on one line; the New Credit / Debit Note page has a normal-sized title with search and division on one row; the Challans filter pickers share the row width; the Withholding Tax company picker fits a phone screen.
- **Phones**: the closed sidebar no longer leaves a blue shadow down the left edge of every page.
- **Every section — buttons**: buttons no longer carry the starter template's drop shadow and hover jump, so link-style buttons (a customer name, a count to drill into) read as links instead of floating pills, and links and focus rings use the app's blue instead of the starter's purple. Fixed-size icon buttons on Clients, Chart of Accounts, Bank & Cash Accounts, Purchase Debit Notes and Consignments render at their designed size instead of being stretched to about 50px wide.
- **Every section — alignment**: about 30 pages (Accounting, Reports, Import Costing, Stock, Audit Logs, Tenant Access and more) added their own padding on top of the app's, so their titles sat indented from the rest; every page now starts at the same edge.
- **Purchases**: Purchase Bill and Goods Receipt cards and tables use the same everyday-actions-plus-"⋯" layout as Sales.
- **Dashboards**: KPI figures stay on one line on a laptop instead of splitting "Rs." from the number; the Stock Dashboard shows its inventory and costing badges under the title and its actions on one toolbar.
- **Master Data / Settings / Administration**: the Clients table fits a laptop screen with its actions in view; company cards show their document numbering in a compact two-column block; a user's role sits under their name instead of running off the card on a phone.
- **Phones**: company and other pickers are full-width on a phone and can no longer push the page sideways (Sales Report, Tax Sheet, Client Ledger, Non-Inventory Items, Navigation Menu).

### 2026-10-08 — Back-dated bills after a stock-sheet reconcile are costed FIFO

- **Fix**: a bill dated before a "Reconcile to stock sheet" date but entered afterwards used to take its quantity off every GD line of the sheet in proportion, which costed it at the sheet's average instead of the claimed, oldest GD. On one item that took 68,479 more out of stock than the bill was worth. The quantity now leaves the GD lines in FIFO order, so what leaves stock matches the price the bill form showed. Every affected bill corrects itself, with no re-entry needed.
- **Fix**: stock dated before a reconcile but entered afterwards (for example a late GD arrival) now keeps its own GD and cost beside the sheet's lines instead of being spread over them.
- **Fix**: a few bills' stock movements carried the date the bill was typed rather than the bill's own date, which put those sales in the wrong month. They are re-dated once on deploy and the monthly cost-of-goods entries are re-posted.

### 2026-10-06 — FBR filings no longer carry the product description

- **Validate and Submit send each line's product description to FBR blank**, and **View FBR** shows it blank, because that is the payload being sent. The bill screen, the Bill print and the Tax Invoice print/PDF keep every line's description exactly as typed. Verified on the FBR sandbox, which accepts a blank description on every scenario we file.

### 2026-10-06 — GD charges, customs units, letters of credit

- **GD charges**: freight, the clearing agent's bill, wharfage, demurrage and port charges can be added to a GD on the Consignments screen. They are spread over the GD's lines by assessed value into landed cost (the margin figure), what the GD owes rises by the charge, and the stock's declared value does not move. Removing a charge puts every figure back.
- **Customs units**: when a GD states goods in a different unit from the one the item is kept in (Dozen against Pcs, Kg against Pcs), the review asks once how many of the item's unit make one customs unit. The answer is saved for that company and item, and later GDs in that unit convert by themselves.
- **Purchases → Letters of Credit**: record each LC (bank, supplier, currency, amount, rate, dates) and link GDs to it with their bill of lading number; each LC shows its GDs' assessed value, landed cost and what is still owed. Record-keeping only, nothing posts to the ledger.
- **Fix**: a GD line with a very large quantity could leave a few paisa between the stock screen and the Inventory account. Arrivals now post exactly what the stock movement carries.

### 2026-10-05 — Import Tax Desk, dated restatements

- **GDs brought in as new goods now post Inventory at declared value**, the value the stock screen and the monthly cost of sales use, so the ledger's Inventory agrees with the stock screen. What is owed on the GD (Import Clearing: landed cost plus import taxes) is unchanged; the difference sits in a new equity account, Inventory valuation reserve. GDs posted before the change were re-posted on the same basis.

- **Purchases → Import Tax Desk** for importers, read-only, three views:
  - **Input tax**: the month's sales-tax worksheet by claim month — output tax, import sales tax, the 3% value-added tax and GST/FED on the GDs claimed that month, purchase input tax, the Section 8B 90% cap, what carries forward, what is payable — plus every GD whose input tax lapsed or must be claimed soon. Excel download.
  - **GD register**: every GD line with its assessed value, duties, sales tax, value-added tax, income tax, landed cost and claim status; collectorate and GD type read from the GD number; a "not claimed yet" filter. Excel download.
  - **Month-end tie-out**: stock screen = Inventory account = Annex-H1, and what the GDs still owe = Import Clearing, with the reason when they differ.
- **Reconcile to my stock sheet now dates its GD restatement on the sheet's date** (e.g. 30 Sep for a September sheet) and compares quantities as they stood that day. It used to be dated the day it was applied, so the month's own monthly sheet, Annex-H1 and tie-out did not reflect it.

### 2026-10-03 — Annex-H1 stock statement

- **Claim month is never left blank on GD lines (FIFO companies).** A GD line with no claim month now takes the GD date's month, shown on the review screen so it can be changed if the input was claimed later.
- **Reconcile to my stock sheet.** Stock Dashboard → **Reconcile to sheet**: upload the month's stock sheet and the system shows, item by item, what would make the books hold it — the sheet's GD lines and values, and a quantity correction only where the sheet's counted quantity differs (quantities the sheet worked out from value ÷ price are kept from the books). Rows it cannot place are asked about. One **Reconcile** button applies everything together, or nothing.
- **Import Costing brings a new GD in without line-by-line decisions.** In "New goods arrived", a line whose HS code is already on the books is added to that item (the closest name when several items share the code), and a code not on the books becomes a new item with its stock, without a tick per line. Each line says which item it went to and can still be switched to another item or a **New item**. Backfill still asks, as before.
- **A GD sheet's "Total" row is skipped even when it sums the selling value**, instead of appearing as an extra line that blocked the import. **Bulk buttons** in the review leave out every line that needs fixing, or bring in every new item, in one click.
- **Import Costing offers only "New goods arrived".** The one-off Backfill (pricing stock already on the books when a company is set up) is no longer on the screen; support runs it when onboarding an importer. Consignments imported that way earlier still show as Backfill.
- **Reconcile to my stock sheet: "What sheet should I upload?"** The screen now explains the sheet it needs, offers the sample stock sheet to download, and tells a new importer to load opening stock first. A sheet that was already imported as opening stock can now be reconciled instead of being refused as "already imported".
- **Import Costing Guide: when to settle a GD.** Section 9 now says when and how to record paying a GD (customs paid directly, clearing agent, supplier by LC/TT, instalments, one payment for several GDs), what never to record twice, and what an unsettled GD does and does not affect.
- **Annex-H1 export (FIFO-by-GD companies).** Next to the Monthly sheet on the Stock Dashboard, **Annex-H1** downloads the month's stock statement as the sales tax return asks for it (SRO 55(I)/2025): one row per HS code, unit and sales tax rate, with opening, purchased/imported, domestic taxable supplies, exempt supplies and closing, in quantity and value at cost. It is built from the same figures as the monthly sheet and the stock screen, so the three always agree. Stock adjustments and revaluations, which H1 has no column for, are listed separately under "Other" for review.

### 2026-10-03 — Tenant-isolation fixes, GD arrivals traced to their GD

- **Security: closed cross-company data paths found in a full audit.** The tax-claim summary now checks the caller can reach the company named in the request. An item used by another company can no longer be renamed, reclassified or deleted by a company that cannot see that other company (renaming it used to rewrite the other company's unfiled bill lines); items, descriptions and HS-code item names are only shown from the caller's own companies; audit logs and PO-parser feedback are limited to the caller's companies; a PO format can only be opened by its own company; claim-month edits need full-company access; HS validation no longer borrows another company's FBR token.
- **Fix: goods entered as "New goods arrived" are now traced to their GD.** Each GD line comes into stock as its own movement dated at the GD date, so FIFO, the GD panel, the movements feed and the monthly sheet name the GD instead of showing "opening — not traced to a GD". A new item created this way no longer posts its value to Inventory twice. Deleting or correcting the GD undoes or adjusts that stock.
- **Navigation:** the Import Costing Guide now sits under Purchases with the import screens it explains.

### 2026-10-03 — Monthly GD stock sheet, re-dated bills move their stock

- **Monthly stock sheet (FIFO-by-GD companies).** The Stock Dashboard has a month picker and a **Monthly sheet** button that downloads the stock sheet the way importer clients keep it month by month: one row per GD line (GD x product) with its own HS code, claim month and value; Opening on the 1st of the month, that month's Consumed at FIFO cost, and Balance at month end, so each month's Balance is the next month's Opening. Same columns and Cost of Good Sold block as the existing export, plus a **By HS** sheet (balance by 4-digit heading and product) and a Summary.
- **Fix: changing only a bill's date now moves its stock movement too.** An edit that changed no quantity left the stock leaving in the month the bill was first typed, which put sales in the wrong month on stock sheets and in the monthly cost-of-goods entries. Existing movements are corrected the next time such a bill is saved.

### 2026-10-03 — Invoice read reliability

- Load invoice lines and delivery challans in separate queries to reduce database memory pressure when viewing, printing, downloading or preparing bills for FBR. Invoice lists use the same approach, with existing filters and ordering preserved.

### 2026-09-28 — FIFO by GD stock costing, stock-sheet import fixes, per-company item names, stock sheet reconciliation

- **FIFO by GD stock costing (per company, off by default).** A company can now value stock FIFO by GD instead of the weighted average: a sale uses the GDs claimed by its month first, oldest GD date first, then the unclaimed GDs, and is costed at what those GDs cost. The Stock Dashboard's new **Costing method** button shows both methods side by side (read-only) before anything is switched, and switching re-posts the monthly cost-of-goods entries on the new basis. Bill creation is never blocked by it; a sale past every GD is still saved and marked "not covered by a GD".
- **The Inventory tab reads in money.** Each item row now shows Value In (opening / GD stock plus purchases), Value Out, and the Excluding, Sales Tax, Including, Actual Cost and Margin of what is in hand. The stock ledger under a row lists every GD line coming in and every invoice going out by Excluding, Sales Tax, Including, Actual Cost, Margin and a running value balance, with totals in and out and the margin on sales. Quantities are still one click away in each column picker (hidden by default in the ledger).
- **See which GD each sale used.** Under FIFO the Inventory tab's stock ledger and the movement history show, for every invoice, the GDs it took ("GD 1865 · 10 · 10,000"); the GD panel gains Sold and Left per GD line; the Excel export's per-GD ↳ rows get their own Consumed and Balance, plus rows for opening stock not traced to a GD and for a sale not yet covered.
- **The ledger stays tied under FIFO when a sale runs ahead of a purchase.** If goods are sold before their purchase bill arrives, the true cost of those units is now posted to cost of goods sold in the month the goods arrive. Before, it was left out of the monthly entry and the Inventory account drifted from the stock value. Existing FIFO companies' monthly entries are re-posted once on deploy.
- **Every new company values stock FIFO by GD, and FIFO is one-way.** A company created from now on starts on FIFO by GD without anyone switching it. A company that holds stock on FIFO can no longer be moved back to the weighted average, and the Stock Dashboard's Costing method button has been removed (the costing pill stays). Companies created earlier keep the method they have.
- **Restate stock to a client's stock sheet under FIFO.** A new stock-sheet restatement sets each listed item to exactly the sheet's GD lines (GD number, date, claim month, quantity and value per line) from today, without moving any quantity. The item's value and every GD's balance then equal the sheet, and later sales use the sheet's GDs in FIFO order. It previews first, refuses an item whose sheet quantity isn't what's on hand, re-posts the month's cost-of-goods entry and is audited. Migration `AddStockRestatementLines` adds the table.
- **Pricing a bill line from stock follows the GDs.** On a FIFO company an entered amount buys units from the first GD at its cost, then the next GD, and the line shows which GDs it will use.
- **Each company can name a shared item its own way.** Item types are one catalog shared by every company, so an item could only ever carry one name. The Item Types screen now has an optional *Name for this company*: that company's pickers, new documents, Stock Dashboard, GD panel, cost history and stock export show it, while other companies keep the catalog name. Saving an item from a company's screen never renames the shared row, and the item search finds the company's own name. Migration `AddCompanyItemDisplayName` adds the nullable column.
- **The stock-sheet import no longer renames another company's item.** Item types are shared by every company on an installation. When a sheet line's HS code matched a placeholder item that another company already holds stock on or uses, the import reused it and renamed it to the sheet's spelling, changing that company's item on its dashboard, invoices and prints. Such a line now becomes a new item for the importing company, and the preview says so; a placeholder no other company uses is still taken over as before.
- **A partial stock-sheet import no longer resets the Inventory account.** The opening-stock import used to SET the Inventory account's opening to the imported sheet's total, so a one-line top-up replaced every other item's value in the ledger. It now adds only what the import changed (new balances, or the difference on balances it restates), the same way the GD costing import and the manual opening-balance screen already did.

**Data corrections on the importer installation (27–28 Sep).** Opening stock, GD lines and claim months were reconciled against three clients' own stock sheets. Every change went through the app's stock adjustment or import where one exists, and each one is recorded in the item's cost history and the audit log.

- **Stock the GD costing import had added from GD lines missing from a client's stock sheet** was reviewed item by item. Where no document had ever used it, it was removed, and the Inventory and Retained earnings openings were reduced by the same amount. Where it had already been sold on FBR-submitted invoices, it was kept.
- **One company's stock was set to its September stock sheet.** Each item's on-hand quantity and Excluding value now matches the sheet, with landed cost per unit kept. Items not on the sheet were set to zero, and the one sheet item the software lacked was added through the stock-sheet import.
- **A duplicate opening balance on a deleted item type was removed.** It was hidden from every screen and would have counted the same stock twice. The Inventory and Retained earnings openings, which a one-row import had overwritten, were restored to the true opening stock total. The import bug itself is fixed above.
- **GD source lines rebuilt.** For a company imported before sheet lines were kept, every opening balance now has its GD lines, each adding up exactly to its balance. GD lines no longer on that company's latest sheet were removed, so each item shows the sheet's GD numbers.
- **Claim months backfilled per line** from the three sheets. A GD whose lines disagree keeps each line's own month and no GD-wide month.
- **GD costing lines for other products** that shared an HS code with an item were unlinked from it. Each such item's landed cost was recomputed from its correct lines only; stock values and the ledger are unchanged.
- **Item names from each client's sheet** were set as that company's own names (see *Each company can name a shared item its own way* above), leaving the other companies' names untouched.

### 2026-09-27 — Stock dashboard GD numbers, claim months from the sheet, filters that stay

- **GD costing import confirms new stock line by line.** A GD line whose item is not on the books no longer becomes opening stock unless it is ticked "create as new stock" (or left out); the import cannot be brought in while one is undecided, and a final prompt names the items and the value going onto opening stock and Inventory. The server refuses unconfirmed lines too.
- **Claim month on GD costing.** The costing sheet's Claim Month column is read, the hand-entry form has a Claim month box, and each GD line keeps its own month — shown in the review, on the Consignments screen and on the Stock Dashboard.
- **GD No on the Stock Dashboard.** The On-Hand, Inventory and Opening Balances grids show every customs declaration behind an item, in a column before the item name, and the search box now matches GD numbers as well as item names and HS codes.
- **Choose your columns.** Every Stock Dashboard tab has a Columns menu; the choice is remembered on that device. The On-Hand column starts hidden (the Quantity total above the grid still counts it).
- **Excel export names every GD.** An item held across several GDs used to leave GDs No, GD Date and Claim Month blank; they now list every GD in date order, with a dash for a GD not claimed yet. A GD search reaches the export too. Under each such item the sheet now adds one ↳ row per GD with that GD's claim month, GD date, sheet line name and the opening quantity / value it brought in; the totals skip those rows, and Consumed / Balance stay per item because sales are not allocated to a GD.
- **Claim Month is read from the stock sheet, per line.** The opening-stock import reads the "Claim Month" / "Claimed Month" column ("Jun 2024", "June 2026", "Sept 2025", a date cell…) and keeps each line's own month, because one GD's items are often claimed in different returns; a blank line is "Not claimed yet". The Stock Dashboard's GD panel edits each line's month on its own, and the export names every month of a mixed GD. Migration `AddLineClaimMonth` adds a nullable claim month to opening-stock lines and GD-import lines.
- **Tighter On-Hand grid.** GD numbers show as compact chips (up to two, otherwise the first plus a "+N" chip that lists them all on hover) instead of a tall stacked list; Adjust and Cost History are icon buttons; the opening / in / out figures under On-Hand sit in a small aligned grid; the total tiles pack two to a row on a phone. The expanded GD panel is now a compact table (GD, GD date, source line, quantity, value, tax, claim month) with a units / value / "not claimed" summary on top and the explanation folded behind "What these figures mean"; on a phone each line becomes a labelled block. Layout only — no figure or behaviour changed.
- **Inventory tab: HS code and a stock ledger per item.** The GD No column is replaced by an HS Code column (with the unit). Clicking an item opens its stock ledger, oldest first with a running balance: each GD lot as stock IN (GD number, GD date, sheet line), each invoice as stock OUT, and any other purchase / receipt / adjustment movement, with In / Out / Balance totals that close at the item's In Stock figure. Opening stock no GD explains shows as its own line.
- **Searches and filters stay put.** On every list and report screen, a search or filter now survives going to another screen and coming back, until you clear it or close the browser tab. Switching company still clears company-specific filters, and signing out clears them all.

### 2026-09-25 — Invoice Sales Detail looks and filters like the other reports

**Reports ▸ Invoice Sales Detail** has been rebuilt on the pieces the Accounting
reports use: the same filter bar, header card and total tiles, in a tighter
layout.

- **Periods beyond one month.** This Month, Last Month, Today, This Week, This
  Quarter, This Year, Last Year or a custom range, worked out on Pakistan time
  like the Accounting reports. An old month-and-year link still opens its month.
- **Three filters.** Search (bill number, party, NTN, HS code, item or FBR
  number; a bill that matches is shown whole), FBR status (submitted / not
  submitted) and customer. Applied filters show as chips and live in the page
  address, so a view can be bookmarked or shared.
- **A grid built for the report.** One row per bill line, as in the Excel,
  grouped by bill: the bill's date, number, buyer, NTN, address and FBR status
  print once, and each bill has its own band. The header rows and the totals row
  stay in view while the grid scrolls, and the date, bill and challan columns
  stay put when it scrolls sideways. FBR status shows as a coloured label; a
  cancelled bill is greyed out and labelled, and still counts in the totals as
  before. Pages hold whole bills. On a phone each bill is a card with its lines.
- **Excel, Print and PDF** in the report header. **The Excel sheet is exactly as
  before** (same columns, formats and totals row); it lists the bills the period
  and filters select. A whole month keeps its old file name; any other range is
  named by its dates.
- On the Accounting reports, *Clear filters* now keeps a custom range's dates,
  and a report saved as PDF is no longer named "….pdf.pdf".
- A document downloaded as PDF from the **Customer Portal** is no longer named
  "….pdf.pdf" either.

### 2026-09-25 — Import Costing checks every GD line before its stock comes in

**Purchases ▸ Import Costing** has been rebuilt on the same numbered steps as the
bill screens: *Company & what arrived*, *The GD*, *Check the lines*, *Bring it
in*. A bar at the bottom lists what is still to do, each item jumping to its line,
beside the one button that saves.

- **Every line must be complete.** Uploaded or typed, a GD line now needs its GD
  number and date, the item name, the HS code, a quantity, a unit and an assessed
  value above zero. Before, the date, code, unit and cost could all be left out,
  so stock could come in unbillable, in the wrong month or with no cost. A line's
  unit must also be the one its item is kept in (Pcs, Nos and "Numbers, pieces,
  units" count as one), and a new item needs a real code from the customs tariff.
- **Problems are shown line by line, and fixed where they are.** A typed box says
  in red what it still needs. After Check, each line says what will happen to
  stock ("Adds 10 Pcs to … 100 → 110", "New item: …", "Left out"), and **Fix
  this line** opens the same editor, even for an uploaded sheet, which stays
  recorded against its file.
- **New goods come in by default.** The screen opens on *New goods arrived on this
  GD*; the one-off Backfill sits behind its own button. A line that matches
  nothing becomes a new item unless you **Leave out** that line; before, such lines
  were skipped unless a box was ticked.
- **Several items under one HS code no longer stop the goods.** The item with the
  line's own name is used; otherwise you pick the item from a list. The server
  checks the pick again when saving.
- The sample GD costing sheet's instructions and the in-app Import Guide say the
  same.

### 2026-09-24 — Bills follow the sales tax rate the goods were imported at

Goods imported at 25% — the SRO 297(I)/2023 goods, which stay 25% on every later
supply — were being billed and filed at 18%, because every bill opens on the
standard-rate scenario and nothing on screen said otherwise.

A bill now checks each item against the rate this company's own records say it
came in at: its GD lines, its opening stock and its purchases. When the bill
charges a different rate, the line says so ("Imported at 25% · GD … of …"), and
a notice above the save button offers a one-click switch to the matching
scenario (SN024 for 25%). Saving at the other rate is still possible, but only
with a written reason, which stays on the bill and in the audit log. The same
check guards every edit, and the bill list marks the bills that disagree —
**Rate conflict**, **Rate overridden** or **Check rate** — so ones raised before
this change are found before they are filed.

The check looks only at the company's own records of that exact item. Another
item that shares its HS code is not evidence, and neither is another company's
GD. It only blocks the choice it can settle — 18% standard rate or 25% SRO 297.
Exempt, zero-rated and reduced-rate sales are chosen for the transaction, so they
get a "check the rate" note instead, as do records that contradict themselves: an
item that came in at both 18% and 25%, or a GD line filed under a different HS
code.

**Fixed: SN024 could not be billed.** Under SN024 the item picker hid every item
without the SRO 297 sale type, which was all of the goods that needed it.

**Fixed: 3rd Schedule (SN008) bills were refused by FBR.** Validating or
submitting a bill re-read each line's sale type from the item catalogue, so an
item catalogued at standard rate, billed under SN008, went to FBR as a
standard-rate line and was refused ("sale type not match with provided
scenario"). SN024, SN005 and SN006 bills could fail the same way. The bill's own
scenario now decides the sale type of every line, as the bill form already
shows it.

**The bill forms now say what they need before they save.** The save button on
New Bill, New Bill (No Challan) and Edit Bill stays off while the goods came in
at another rate and no reason is written, and the line beside it says what to
do; before, the button looked live and the refusal appeared at the top of the
form, out of sight. "Some required fields are missing" now names the line and
the field. Choosing an SRO scenario from the scenario cards fills its schedule
and serial the way the one-click switch did, with FBR's own spelling as the
example. Changing a line's item re-prices it at that item's stock cost and
replaces the name the previous pick filled in; the 3rd Schedule hint now says
what FBR is sent (18% of MRP x Qty).

**A new bill's scenario follows its goods until you choose one.** Picking goods
this company imported at 25% moves a new bill from SN001 to SN024 by itself --
GST, sale type and SRO reference with it -- and a note says why; removing them
puts it back. Once you pick a scenario yourself it stays yours, and a
disagreement is the usual notice. Mixed or doubtful records never move it.

**Every bill screen now works the same way.** New Bill, New Bill (No Challan),
Edit Bill and View Bill are built from the same numbered steps -- FBR scenario,
buyer, (challans), bill details, items, taxes & total, attachments -- each one
turning green when it is complete and saying in one line what to do there. The
tax inputs sit beside the totals they change, and every total says where its
figure comes from ("GST (25%) -- rate set by scenario SN024"). The footer lists
what is left before the bill can be saved, each item a link to the step or line
it is about, or says "Ready to save". View Bill shows the same steps read-only.
The save button now stays on screen at phone width. Nothing that is saved or
filed changes.

**3rd Schedule goods are now charged sales tax on their retail price.** A 3rd
Schedule line (SN008 / SN027) is taxed at 18% of MRP x Qty, not of the value it
is sold at, on the bill itself -- before, the bill charged 18% of the sale value
while FBR was sent 18% of the retail price (180 on the bill, 270 at FBR, for the
same ten units). The totals show the retail value the tax is charged on. Editing
a 3rd Schedule bill no longer strips its retail price (Edit Bill has no MRP box,
and the value it never sent was saved as empty); a changed quantity moves MRP x
Qty with it, and a partial credit or debit note carries its share of it.

**New Bill (from challan) now takes the 3rd Schedule retail price too.** Under a
3rd Schedule scenario each line gets an MRP / unit box and its MRP x Qty, the
bill will not save until every line has one, and the tax is charged on it --
the same field and the same rule as New Bill (No Challan). Which scenarios a
company is offered is unchanged: SN008 appears only when its FBR sector
includes FMCG or Wholesale / Retails.

**Quantity and rate boxes on a bill line now show the whole figure.** A quantity
of 187,691 read as "18769" with the last digit under the spinner.

**Further tax now follows the buyer.** Further tax (s.3(1A)) applies to a supply
to an unregistered buyer, but both create forms opened on 4% for every bill, so
bills to registered buyers were going out with it. The field now starts at 4%
for an unregistered buyer and empty for a registered one; it is still editable.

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
already-used number, a zero and the reserved 900000+ band (imported history and
FBR Sandbox test bills) each say so in plain words and block Save, and a free
one confirms what the document will print. The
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
is always valid. It is refused once anything has gone to FBR under that number:
a bill FBR accepted, one whose submission is still in flight, and one whose
outcome is unknown all keep their number, because ours has to keep matching
theirs. The form says which of those applies rather than just greying the box.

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

### 2026-09-15 — FBR sandbox seeding works on a brand-new company

Seeding the FBR scenarios for a newly created company produced a set FBR
refused, and the two causes were independent.

The demo **registered buyer** took its NTN from a real registered customer of
that company. A new company has no customers, so it fell back to FBR's sample
number — which is well-formed but unknown to PRAL's STATL, so FBR classified the
buyer as unregistered and refused every registered scenario ([0053], and [0205]
on the first). The buyer's number now falls back to a new installation-level
setting, `Fbr.SandboxRegisteredBuyerNtn`, and when even that is absent the seed
result says so plainly instead of quietly producing bills that cannot pass. The
setting is installation-wide rather than per company on purpose: taking one
tenant's customer number into another tenant's client list would cross a
boundary that must not be crossed. A company seeded before this repairs itself
on the next seed, because the check now tests the stored value rather than one
literal placeholder.

The second cause only appeared once the first was fixed. Two scenarios state the
unit their rate is quoted in — Liter for the petroleum line, KG for the chemical
one — but that stated unit was discarded whenever the valid-unit lookup came
back empty, and the generic "Numbers, pieces, units" that replaced it is refused
for both commodities. A single transient failure while seeding was enough to
produce a bill needing hand repair. The stated unit now survives an empty
lookup.

Verified end to end against the sandbox: a new importer company's eleven
applicable scenarios all validate, and all eleven submit and receive IRNs.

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
  stock block.** `StockGuardHardBlock` is now enabled only when the operator
  ticks it on the company form and saves; changing the inventory tracking
  version leaves it exactly as set. The V2 switch had been auto-enabling it,
  which refused every bill for an item sitting at zero recorded stock with
  "Insufficient stock to issue this bill".
- **The Create/Edit/Standalone Bill modals now scroll their error into view.**
  The banner sits at the top of a scrollable modal body, so a failed save
  rendered off-screen while the operator was scrolled down at the Save button.
  It now scrolls into view on any save failure.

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

- **The starter gallery and the editor preview show further tax and advance
  tax too.** The sample document now carries all three taxes with figures that
  tie up, so a design's every block is visible before it is picked.
- **Every Purchase Bill, Credit Note and Debit Note starter now prints
  withholding income tax (s.153), joining the Bill and Sales Tax Invoice
  designs that already did.** Two lines under the grand total — the tax
  withheld with its rate, and the net payable — shown only on documents where
  withholding applies.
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

### 2026-09-09 — The three optional taxes print, and a bill shows its own reference number

- **Further tax, withholding tax and advance income tax now appear on every
  built-in bill and invoice template** — all 15 Bill starters, all 15 Sales Tax
  Invoice starters and both defaults, 32 in total. Each line is conditional, so
  a document that carries none of the three prints exactly as it did before. The
  order follows what the taxes actually do: further tax s.3(1A) is part of the
  supply's tax and sits INSIDE the total, so it is listed before the grand total;
  withholding s.153 is deducted and advance tax 236G/H is added, both outside the
  invoice, so they follow it and a **Net Payable** line closes the block. Before
  this, a bill charging further tax printed a grand total the itemised column did
  not add up to, and the two income-tax figures appeared nowhere at all — an
  operator had to hand-edit a template to show what the customer owed.
- **A bill now shows its own reference number.** The invoice-number prefix under
  Configuration → Companies → Numbering has been settable for months but
  appeared on no screen and in no template, so a company filing as "PTC-"
  printed a bare "52" and the reference a customer quoted back matched nothing.
  It now shows on the bill card and in the bills table (beneath the internal
  number, which every report and lookup still keys on), names the downloaded PDF
  and Excel file, prints in the number position on the built-in templates, and is
  available as a merge field on any template an operator has customised. Nothing
  changes for a company with no prefix set: there the reference IS the number, so
  the extra line is suppressed rather than repeating it.
- **The sales tax invoice prints in whole rupees.** Every figure on it — each
  line's value, sales tax and inclusive total, the totals row, further tax,
  withholding, advance tax, the net payable and the amount in words — now uses
  the rounded fields, which are built by summing the ROUNDED LINES rather than
  rounding the total. That is the difference between a column that adds up on
  the page and one that is off by a rupee or two, which is what a buyer's
  accountant rings about. The paisa-exact fields remain available for a tenant
  that wants them. Applied to the built-in templates and to the three templates
  already saved in production, whose previous contents were backed up first.
- **The Correct action only appears where a correction makes sense.** It offers
  to bill quantity under-reported on a document FBR already holds, so it now
  requires both FBR switched on for the company and that document actually
  submitted — on the Bills tab and the Invoices tab, cards and table. It used to
  show on every bill of every company with FBR off, where there is no filing to
  correct and an ordinary edit is the right tool.
- **Resetting a submission no longer throws the reference away.** The FBR retry
  path cleared it, and nothing ever reassigned it — so a bill that had been reset
  once lost its customer-facing number for good. The same path had also been
  writing a hard-coded "INV-" prefix when recording an existing filing, ignoring
  whatever the company actually files under.

### 2026-09-09 — The Bills tab says why there is no "New Bill (No Challan)" button

- **A company set to require a Sales Order now explains itself.** The button
  simply was not rendered, with nothing in its place — so on a company with the
  setting on it read as a missing feature rather than a deliberate rule, while
  the same user saw the button on every other company.
- The note names the company, points at **New Bill** and its Sales Order
  challans as the way to raise the bill, and — only for someone who can edit
  companies — says where the setting lives. Nothing changes for a company that
  does not have the setting on: the button is exactly where it was.

### 2026-09-09 — Item dropdowns now show your own items, not the whole installation

- **Every item picker is scoped to the companies you can reach.** Until now the
  item catalog was one installation-wide list: the Stock Dashboard's Opening
  Balance and Adjustment modals, and every document picker, offered every item
  type on the server — including ones belonging to unrelated companies. Passing
  the company only ever changed the ORDER of that list, never its contents. On
  one company here it meant a dropdown of 1,934 items where 38 were relevant.
- **What counts as "yours" is worked out from your own records** — anything you
  have an opening balance, stock movement, invoice, bill, purchase, debit note,
  goods receipt, delivery challan, sales order or quote against. Nothing to set
  up, nothing to migrate, and it corrects itself: the moment an item goes on one
  of your documents it is in your list.
- **A newly typed item is yours immediately**, before it reaches any document.
- **HS tariff codes are still shared by everyone**, because they are FBR's
  published tariff rather than anyone's data — so classifying an item, importing
  a stock sheet or searching for a code all work exactly as before, including on
  a company that has just been created and owns nothing yet.
- **The Item Catalog screen follows the same rule**, so its page counts and its
  search now describe your own catalog.
- **The Opening Balance picker now says why it is empty.** It lists items that have no opening yet, so on a company whose catalog is fully opened there is correctly nothing to choose — but it claimed the catalog was empty and sent you to the Item Types page, which fixed nothing. It now says every item already has one, and points at Edit and at the create shortcut in the dropdown itself.
- Suite: `python scripts/test_tenant_isolation.py` — new suite 18.

### 2026-09-08 — The stock modals only offer items that can hold stock, and V2 is permanent

- **The item pickers on Opening Balance and Adjust now ask the server which
  items are stock-tracked**, instead of guessing in the page. The guess had
  already drifted from the screen's own wording: the hint under the picker
  promised that items with no HS code were hidden, while both pickers in fact
  listed every one of them. What is tracked depends on the company's inventory
  version and on any per-item override, so it was never something the browser
  could work out on its own.
- **Opening Balance offers only items that have no opening yet**; Adjust offers
  everything tracked, opened or not. Setting an opening twice is a correction,
  not an addition, and it belongs on the item's own row.
- **An opening balance can now be edited.** Correcting a mistyped opening is not
  a stock movement — nothing physically moved, the figure was recorded wrong —
  so it must not go through Adjust, which would put an event in the ledger that
  never happened. The Edit button reopens the same figures with the item locked.
- **A company on V2 inventory can no longer be moved back to V1.** Under V2 a
  company builds up stock positions on item types V1 does not track at all;
  going back would not remove them, it would hide them, which reads to an
  operator as stock disappearing. The button is gone from the dashboard and the
  server refuses the change with the reason, since the endpoint is reachable
  without the button. New companies still start on V2, and V1 to V2 is still
  allowed.
- Suite: `python scripts/test_stock_v2_lifecycle.py` — **43 checks**.

### 2026-09-08 — The app has a proper icon in the browser tab

- **Every tab now shows the product mark** instead of the browser's blank page
  icon. The tab was blank because the site answered `/favicon.ico` with a 404 —
  the file a browser asks for by name when it cannot use the icon a page
  declares — and because the SVG stated no intrinsic size, which some browsers
  decline to render. Both are fixed, and the icon is declared in the sizes
  browsers actually reach for: `.ico` for the tab, SVG where it is supported,
  a 180px PNG for an iPhone home screen and 192/512 for Android.
- The mark is drawn for 16px first: three shapes with hard contrast — a solid
  tile, a document, and a green verified badge — because a favicon is read at
  the size of a full stop and fine detail turns into a smudge.

### 2026-09-08 — Inventory Overlay: a bill and a tax invoice that differ on purpose

- **New setting, off by default: "Enable Inventory Overlay Behaviour"** (Company →
  Inventory). Every existing company is unaffected and keeps working exactly as
  it does today — nothing about their bills, invoices, printing or FBR changes.
- **With it on, a sale keeps two books that share one total.** The **bill** is
  what the customer ordered and signed: you pick a plain commercial item (one
  with no HS code), type the quantity and the unit price, and the line total
  works itself out. The **invoice** is the same money written the way FBR needs
  it: HS-coded items, with the quantity and unit price adjusted for the filing.
- **Adjusting the invoice never touches the bill.** Bill 10 × 1,000; file it as
  5 × 2,000 if that is the right decomposition — the customer's bill still reads
  10 × 1,000 in the list, the edit screen, the print and the PDF. Only the total
  has to match.
- **If you change the bill afterwards, the invoice says so.** Edit the bill from
  10 to 12 and the invoice is flagged **"Re-adjust for FBR"** on its card and in
  the table, with a banner naming both totals. It cannot be validated or
  submitted until the figures line up again — not merely a hidden button; the
  server refuses it.
- Works the same whether the bill was raised on its own or from a delivery
  challan, and switching the setting off later leaves every existing document
  exactly as it was.

### 2026-09-08 — An import can no longer swallow the sales tax in silence

- **A stock import with no tax-rate column is now refused, not accepted.** A
  client's opening stock went in with 72,737,094.04 of value and **no sales tax
  at all** against it. Nothing was wrong with their spreadsheet — it carried the
  rate in its Rate column, 118 rows of it. The layout that had been saved for
  that company simply never mapped the column, and because sales tax is DERIVED
  from value x rate there was nothing downstream to notice: every other figure
  was right, the totals tied to the sheet, and the missing column was not on
  screen to be missed. The preview now blocks the import and names the column
  the rate is sitting in.
- **A sheet that genuinely has no rate column still imports**, so honest
  tax-free stock is unaffected — the check only fires when the sheet has a rate
  to map and the layout ignores it.
- **Closing figures taken from the Opening block are now called out.** The same
  saved layout pointed the closing quantity and value at columns 10 and 11 — the
  Opening block — rather than 18 and 19. Those agree only while nothing has been
  consumed, which is exactly why it survived review. A layout carrying heading
  aliases repairs this by itself; one without them now warns.
- Both checks look for the sheet's own headings across its top rows rather than
  trusting the layout's "heading row" setting, because a layout that gets this
  wrong is usually one whose heading row is wrong too — the guard has to work
  precisely when the mapping does not.
- Suite: `python scripts/test_spreadsheet_import.py` — **135 checks**.

### 2026-09-08 — The FBR screens are back, and the sandbox page opens on the right company

- **FBR Sandbox and FBR Monitor are in the sidebar again**, shown whenever ANY
  company has FBR integration on. Deliberately "any" rather than "the selected
  one": tabs that appear and vanish as you switch company read as a bug. An
  installation that does not file with FBR still sees neither.
- **Reaching one with a non-FBR company selected now explains itself.** The
  screen says which company is not enabled, where to turn it on, and lists the
  companies that DO file with a button to switch to each — instead of an empty
  table that looks broken.
- **The FBR Sandbox page was opening on the wrong company.** Its start-up had two
  separate checks reading the same stale value, so the "fall back to the first
  company" line fired alongside the "use the selected company" line and won. The
  page therefore always opened on whichever company happened to be first in the
  list, whatever you had selected — and on an installation whose first company
  does not file with FBR, that looked like the screen being broken. Found while
  verifying the notice above.
- Both gates now resolve the company from the live list by id rather than from
  whichever company object the caller was holding, so the gate and the message
  it prints cannot disagree.
- The full journey is verified end to end against the live PRAL sandbox in one
  run: **challan raised → number allocated → bill built from it → lines linked
  back → challan leaves the pending-to-bill pool → FBR validate → submit → IRN
  stored → bill locked → corrected by credit note**, plus the standalone-bill
  path and seven scenarios on both business activities. 282 checks.

### 2026-09-08 — Seven of eight FBR scenarios file, after one wrong URL

- **One reference endpoint was on the wrong path, and it cost four scenarios.**
  PRAL's spec puts `SroSchedule` on `pdi/v1/` while its neighbours
  (`SaleTypeToRate`, `SROItem`, `HS_UOM`) are on `pdi/v2/`. We called it on v2,
  where it answers **200 with an empty array** rather than 404 — indistinguishable
  from "this rate has no SRO schedules". So the SRO schedule reference could
  never be resolved, and every reduced-rate, exempt, zero-rated and SRO-297
  filing fell back to a hard-coded string that FBR did not recognise.
- **With the path corrected, FBR tells us the values.** `SroSchedule` returns the
  schedule descriptions and `SROItem` the serials that belong to each. They are
  nothing like what was guessable: the exempt schedule is `6th Schd Table I`
  (FBR abbreviates it), SRO 297 is `297(I)/2023-Table-I` with no "SRO" prefix,
  and the Fifth Schedule's serials are parenthesised — `1(i)`, `1(ii)`,
  `1(i)(a)`. All four scenarios were accepted first time with FBR's own values.
- **`SROItem` also takes a different date format** from every other reference
  endpoint — ISO `2025-03-25` where the others want `04-Feb-2024`. Converted in
  one place so callers cannot get it wrong.
- **Seven of the eight scenarios now file real IRNs**, on both Importer and
  Exporter, with zero refusals: SN001, SN002, SN005, SN006, SN007, SN016, SN024.
- **SN017 (FED charged in ST mode) still does not**, and the reason is now
  precise rather than mysterious: `SroSchedule` returns nothing for its rate, so
  `[0052] HS Code does not match with provided sale type` is purely an HS-code
  whitelist and FBR publishes no sale-type-to-HS-code mapping. Around sixty codes
  have been refused. It will also need `fedPayable` populated — its rate is
  "18% and Rs. 80 per Liter" and we send 0 — which is a second thing to fix once
  PRAL says which commodity the scenario means.
- Verified against PRAL's published Technical Documentation for DI API v1.12,
  which also confirmed the scenario table and the applicable-scenarios matrix
  match ours exactly.

### 2026-09-08 — Four FBR scenarios that never filed, now do

- **Exempt sales were filed with the wrong word for their rate.** FBR wants its
  own rate description, and for an exempt supply that is `Exempt`, not `0%`.
  Sending `0%` drew `[0046] Provided Rate is not correct`, which reads as a rate
  problem and is a vocabulary one.
- **The SRO schedule references were all spelled wrong**, and FBR's answer to a
  spelling it does not know is `[0077] Valid SRO/Schedule No. is mandatory` — as
  though none had been sent at all. The spellings it accepts, established by
  asking its own validator: `EIGHTH SCHEDULE TABLE-1` with serial 82 (reduced
  rate), `SIXTH SCHEDULE TABLE-I` — a roman numeral, not a digit — with serial
  63 (exempt), `FIFTH SCHEDULE` with no suffix and serial 14 (zero-rated), and
  `SRO 297(I)/2023 TABLE-1` with serial 82. Every previous default had never
  been accepted.
- **A zero-rated sale needs a genuinely zero-rated commodity.** Valves
  (8481.8090) are refused `[0052]` whatever else is right; wheat (1001.1900) is
  accepted.
- **Where any SRO schedule applies, FBR also wants a Fixed/Notified Value or
  Retail Price on the line** (`[0090]`). That is the operator's figure to supply,
  so nothing defaults it — but it is now documented rather than discovered.
- Four of the eight scenarios an Importer registration is enrolled for now file
  real IRNs on demand, on both Importer and Exporter activities — up from two.
  Three more (reduced rate, exempt, SRO 297) were accepted by FBR when their
  shape was found and are refused on later identical payloads, so they ship as
  the catalog defaults but the suite does not assert them. **SN017 (FED charged
  in ST mode) still does not file**: FBR lists one rate for it, `18% and Rs. 80
  per Liter`, and refuses `[0052]` for around sixty HS codes — beverages,
  concentrates, flavourings, tobacco, edible oils, the whole of lubricants, LPG
  and waxes, vehicles, cement. It publishes no sale-type-to-HS-code mapping, so
  that one needs an answer from PRAL.
- The sandbox suite now files each scenario and checks the IRN FBR issued against
  the one stored. Its pass condition is that the submit path works end to end and
  that a refusal never leaves a bill looking filed — not that PRAL accepts a
  particular scenario today, because it does not do so repeatably.

### 2026-09-08 — A column-heading row can no longer block a stock import

- **A stock sheet failed to import because its own heading row was read as a
  product.** It arrived as an item called "Description" with HS code "8" and no
  quantity, and its "No closing quantity — nothing to open with" error blocked
  the entire file — 120 good rows held up by one. This happens when a saved
  layout leaves "heading row" at 1 while the sheet's headings are on row 3 and
  the layout starts reading there: nothing about those two numbers is wrong, so
  the earlier off-by-one guard passed the row straight through.
- **A heading row is now recognised by its own text**, wherever it sits, and
  skipped — and the preview names the row it skipped rather than dropping it
  silently. It is only treated as a heading when the row also has no closing
  quantity, so a real product that happens to be called "Item" is never
  discarded.
- The client's corrected sheet now imports clean: 120 rows, 78 items, 72,736,594.04
  excluding tax and 13,662,430.93 sales tax — matching the workbook's own totals
  row — through the shipped layout with no mapping step.

### 2026-09-08 — FBR: a scenario that could never be filed, and a check that blocked two more

- **"Processing / Conversion of Goods" could not be filed at all.** Our sale type
  carried a space FBR's own transaction-type list does not have
  (`Processing/ Conversion` vs `Processing/Conversion`), and FBR answers
  `[0204] Sale type not match with provided scenario No. SN016`. Corrected, and
  all three spellings now map to the canonical one so a bill already saved with
  the old string still files. Verified against the PRAL sandbox: SN016 now
  returns real IRNs.
- **An SRO reference is no longer demanded just because the rate isn't 18%.**
  The pre-flight check refused any line at another rate without an SRO
  schedule — but FBR *rejects* an SRO on an exempt or a zero-rated supply, and
  both of those are 0%, so the check was blocking locally what FBR accepts. It
  now follows the scenario, and a schedule supplied without an item serial is
  caught up front as `[0078]` rather than by PRAL.
- **An SRO reference typed on the line was invisible to the check that demanded
  one.** The tax engine could only see the scenario's default, so an operator who
  filled in the SRO Schedule and Item Serial was still told
  "Rate 25% requires SRO Schedule reference". The line now wins over the
  default, the same way the sale-type override already did.
- **The pre-flight uses the scenario you are filing under.** It used to find the
  scenario only by looking for an `[SN0xx]` marker in the payment terms, so a
  bill submitted with an explicit scenario whose payment terms had no marker was
  checked against the wrong one — and the scenario is where the SRO defaults
  live.
- **SRO 297(I)/2023 is charged at 25%, not 18%** — that is the only rate FBR
  lists for the sale type.
- The sandbox suite gained a stage that FILES each scenario and checks the IRN
  FBR issued against the one stored, a `--cnic` option for a token issued to a
  13-digit seller registration (the NTN path truncates to 7 digits and files as
  the wrong seller), and a record of the exact line shape FBR accepts per
  scenario. Of the eight scenarios an Importer / All Other Sectors registration
  is enrolled for, three file today (SN001, SN002, SN016). The rest need answers
  from PRAL: the valid SRO schedule and serial for reduced rate and for
  SRO 297(I)/2023, the rate string for an exempt supply, and which HS codes are
  accepted for `Goods (FED in ST Mode)` — 19 were refused `[0052]`, and FBR
  publishes no sale-type-to-HS-code mapping.

### 2026-09-08 — The FBR digital-invoice block prints on bills too

- **A filed bill now prints its FBR block**: the IRN, the submission date, the
  verification QR and the FBR logo, in a bordered panel. Sales Tax Invoices,
  Credit Notes and Debit Notes have shown this for months; the Bill / Invoice
  template never could, even though a bill and a tax invoice are the same
  document printed two ways, so the same filed sale printed with an IRN on one
  template and no trace of it on the other.
- It is in the **default Bill template and all fifteen Bill starter designs**,
  and it appears only on a bill that actually holds an IRN — an unfiled bill
  prints exactly as before.
- **The FBR fields are now offered in the Bill template editor** (IRN, status,
  submission date, QR, logo, and the conditional wrapper), so a bespoke bill
  design can place them wherever it likes.
- **Fixed: the FBR block never appeared in the template editor's preview.** The
  preview's sample document had no IRN, so the block was hidden — anyone who
  inserted it saw nothing and had every reason to think it was broken. The
  preview now shows a filed sample document for bills, tax invoices and both
  note types.
- The QR travels inside the document as an image, so a printed or emailed PDF
  needs no internet connection to show it, and the invoice number is never sent
  to an outside image service.

- **The HS code picker now asks FBR when your tariff does not have the code.**
  Type a full code; if the built-in Pakistan tariff does not know it, the app
  looks it up in FBR'''s own list and adds it, so what you pick is a code FBR
  will accept. It only happens for a code you have finished typing, and once
  per lookup — after that the code is simply there, for item types and for the
  stock import alike.
- **Fixed: searching the HS picker by a short number returned nonsense first.**
  Typing `45` led with a chemical, because its description happened to contain
  "245fa". Codes that start with what you typed now come first.
### 2026-09-08 — One standard opening stock sheet, and the tax it was losing

- **Opening stock imports were quietly running at 0% sales tax.** The layout
  supported a tax-rate column and the mapping form had no box for it, so any
  workbook mapped by hand imported with no rate at all — the Rate column showed
  a dash and Sales tax showed 0.00 on an otherwise correct preview. The form now
  has boxes for the closing rate and amount, the landed price, the GD date, and
  the Opening and Consumed blocks. On the two client sheets this recovered
  13,662,430.93 and 12,737,692.46 of sales tax.
- **A rate typed as text is read again.** Two rows of one sheet held the literal
  string `18%` where the rest held `0.18`. Those parsed as nothing, and because a
  merged item's rate is weighted by value they pulled a whole HS code from 18% to
  14.74% — understating the tax by 115,270.18 with no error anywhere. Percent
  text is now read as a percentage.
- **The heading row can no longer be imported as a product.** Leaving "first data
  row" at 2 against a heading row of 3 added a phantom item called "Description"
  and a second blocking error. The heading row is now skipped whatever the mapping
  says, and the preview says it corrected it.
- **One built-in layout now reads both real column orders.** The item name, both
  HS codes, the GD number, the GD date, the price and the unit are found by their
  HEADING, so a sheet running *Items, Sub cat, 4 Digit Hs Code, 8 Digit Hs Code*
  imports exactly as well as one running the codes first — and `GDs No` is
  accepted for `GD Number`. Every relocation is reported ("4 Digit Hs Code was
  read from column 6 instead of column 4"), because a silent one is how a wrong
  column becomes a confident wrong import. The second client's file previously
  failed outright with "the sheet this layout expects was not found".
- **A close-but-not-exact layout is now offered pre-selected** instead of falling
  back to a five-column stub. That fallback was the actual cause of the 0% tax
  imports: the operator corrected the four boxes they could see and never knew
  the tax columns had been dropped.
- **A standard sheet you can send to a new client.** Download it from the top of
  the Spreadsheet Import screen. It is recognised automatically — no mapping —
  and carries a "how to fill this in" sheet: which three columns decide the stock,
  and the five rules that stop an import failing (a current 8-digit HS code on
  every row, rates as numbers, one row per GD, closing not opening figures, no
  blank rows inside the data).
- **Nothing on the sheet is thrown away any more.** Products sharing one HS code
  still become one stock line with their quantities added — that has to stay,
  because an item type is identified by its code — but every source row is now
  kept beside it with its own product name, GD number, GD date, landed unit price
  and its own opening / consumed / balance figures. On the two client files that
  preserved 112 product names each, where the merge shows 78 and 57 stock lines.
  A re-import replaces those rows rather than adding to them.
- Suite: `python scripts/test_spreadsheet_import.py` — **126 checks** (was 101).

### 2026-09-08 — FBR: one submission per bill, and a way to record a withdrawal

- **A bill can no longer be filed twice.** Pressing Submit twice, a double
  click, or two people acting at once now results in exactly one filing: the
  bill is claimed before anything is sent, and everyone else is turned away
  with "a submission is in progress". Previously two simultaneous submits could
  both reach FBR and come back with two different IRNs for one sale.
- **A submission whose outcome never came back is no longer treated as a
  failure.** If FBR does not answer in time, the bill is marked **unconfirmed**
  rather than failed, and cannot be re-sent by anyone — because FBR may already
  have it. An administrator checks at FBR and then either records the IRN it
  issued or clears the bill for another attempt. Both new states show on the
  bill's card and in the table, so nobody has to guess.
- **Fixed: a bill mid-submission read as "Pending FBR submission" on its card**,
  which invited exactly the second submission the above prevents. The card and
  the table now share one definition of what "in flight" means and cannot
  disagree.
- **You can record that a filing was cancelled on the FBR portal.** FBR lets a
  submitted invoice be withdrawn there within 72 hours; the Correct dialog now
  has an option to write that down here. The bill is not voided — it keeps its
  number and its IRN and stays visible — but it stops counting as a sale, its
  delivery challans go back on the list of things to bill, and the stock comes
  back (once: a credit note that already returned the goods is not double
  counted). It drops out of the Sales Report.

### 2026-09-08 — Receipts spread themselves across the oldest invoices

- **"Spread oldest first" on the receipt form.** Type what the customer paid and
  press it: the boxes fill from their oldest unpaid invoice onward, each one
  filled to its balance before the next is touched, and whatever no invoice
  claims is left as the customer's advance. Every box stays editable — it is a
  starting point, not a decision, and saving works exactly as it always has.
- **Apply an advance you are already holding.** A saved receipt with money left
  on it can be spread across the customer's outstanding invoices in one action,
  and there is a sweep that does it for every advance a customer holds at once —
  oldest receipt first, so the money held longest is used up first. It reports
  what it applied receipt by receipt, and names any it had to skip with the
  reason, rather than stopping quietly halfway.
- **What it will not do.** It never proposes more than an invoice can take: an
  invoice with tax withheld at source offers only the part that was ever
  collectible. Credit notes are left alone (they reduce what is owed, so
  receiving money against one is backwards), as are cancelled invoices. An
  invoice this same receipt already part-paid can still be topped up.
- Nothing about how receipts are recorded, posted or reversed changed — the
  spread only chooses which invoices to name, and the existing allocation path
  applies it with all its usual checks.

### 2026-09-04 — The stock dashboard exports to Excel, drill-down included

- **New "Export Excel" button on the Stock dashboard.** One row per item with
  Opening, Total In, Total Out, On Hand, Unit Cost, Excluding, Tax Rate, Sales
  Tax, Including and the last movement date, a totals row that ties to the rows
  above it, and the headline figures on a banner at the top. It exports the
  whole filtered list, not the page on screen, and the current search rides
  along and is named on the sheet.
- **Every item's movement history is nested underneath it and starts closed.**
  Open one with the `+` in Excel's left margin: each movement shows its date,
  document, direction, quantity in or out, the cost it was valued at, and the
  quantity and value left afterwards — so a drill-down reads like a bank
  statement. Movements on the same document fold into one line, as they do on
  screen.
- The figures come from the same weighted-average valuation the dashboard
  shows, so the sheet cannot disagree with the screen. Nothing is clipped: the
  columns are sized from what is actually in them, and long item names and notes
  wrap.
- Needs the new **Inventory ▸ Dashboard ▸ Export** permission; movement detail
  additionally needs **Inventory ▸ Movements ▸ View**, and the workbook says so
  when it is left out. Existing roles need the new permission granted (the
  Inventory Manager starter role already includes it).

### 2026-09-07 — Fix: the FBR logo was missing from printed tax invoices

- **The FBR logo did not appear on a submitted tax invoice.** Its address was
  written from the root of the domain, but the image ships with the app, which
  on this installation is served from a sub-folder — so the printed document
  asked for a file that was not there and drew nothing. The QR code and the
  reference number beside it were unaffected, which is why it read as a styling
  quirk rather than a missing image.
- It now resolves wherever the app is mounted.

### 2026-09-07 — Print templates load their artwork instead of carrying it

- **Logos and letterheads on a print template are now files served with the
  app, not image data pasted into the template.** On the bespoke Alpha Traders
  layouts that artwork was 87% of the bill template and 90% of the challan, and
  those bytes were re-sent every time a document was rendered, previewed or
  opened in the editor. The bill template is now 8.9 KB instead of 65 KB, and
  the HTML behind a printed bill 11 KB instead of 80 KB.
- **The printed bill and its PDF are unchanged** — same layout to the pixel.
- **PDF and Excel exports now wait for images before capturing.** They
  previously paused for a fixed moment and took whatever had arrived, so a
  slow image could come out blank while the text around it printed fine. The
  print dialog has waited properly for some time; the other two now match.
- Templates reference artwork by a relative path, so it resolves correctly
  whether the app is served from the root of a domain or a sub-folder.

### 2026-09-07 — Further tax on a bill

- **Further tax (s.3(1A)) can now be charged on a bill.** A percentage field
  appears when creating a bill with or without a delivery challan, and when
  editing one; it defaults to 4% and can be changed or cleared. The amount is
  charged on the value **excluding** sales tax — the same base sales tax uses —
  and is **added to the grand total**, because unlike withholding and advance
  income tax it is part of the supply's own tax.
- It shows on the bill and invoice views as well as the forms, and on the
  printed bill and sales tax invoice through new merge fields.
- **It posts to its own "Further Tax Payable" account**, not into Output Sales
  Tax. That keeps the Output Tax account reconciling to sales tax on sales,
  which is the check the tax reports depend on. Companies that already had a
  chart of accounts get the new account added automatically.
- Where a company submits to FBR, the rate on the document is the rate filed,
  so the printed invoice and the filing always agree.
- Bills raised before today carry no further tax and are unchanged.

### 2026-09-07 — Fix: the Bills and Invoices table view would not open

- **Switching Bills or Invoices to table view showed "Something Went Wrong" and
  the page did not load.** The Receipts link that replaced the payment-status
  column on 2026-09-03 referred to a colour it never imported, which throws the
  moment the table renders. The Purchase Bills table had the same fault.
- It reached production because the build is happy either way — the identifier
  only fails at render — and the table layout is offered only on screens
  1280px and wider, so a narrower browser silently falls back to cards and
  never runs the broken code.
- A static check now scans every component for a theme value used without
  being imported, so this class of fault cannot be shipped again.

### 2026-09-07 — Fix: the tax invoice's tax rows and its final total

- **The "Further Tax" row on the Sales Tax Invoice never had a figure to show.**
  Further tax is part of the FBR submission payload, not something this system
  records on a document, so the row printed with an empty amount. It has been
  replaced by the withholding-tax row it was standing in for — rate and amount,
  deducted from what the buyer pays.
- **The withholding row and the final total were only shown when advance tax
  applied.** An invoice with withholding and no advance tax printed no
  deduction and no final total at all.
- **The final total was the wrong number whenever both taxes applied.** It read
  "SUB TOTAL" and showed the grand total plus advance tax, ignoring the
  withholding. There is now a **Net Payable** line: grand total, less
  withholding, plus advance tax — built from the same rounded figures printed
  above it, so the rows on the page add up to the line at the bottom.
- Each tax row appears only on an invoice that carries that tax, and the net
  line only when one of them actually moved the figure. Rates keep their
  decimals, so 0.5% prints as 0.5%.

### 2026-09-05 — Fix: deleting a purchase bill left money on the stock

- **Deleting a purchase bill gave back the quantity but not the value.** The
  delete recorded a compensating outward movement instead of removing the
  bill's own movements. Goods coming in are valued at what was paid for them,
  goods going out at the average cost of what is on hand — so a bill bought
  above the running average put in more value than its reversal took out, and
  the item was left holding money with nothing behind it. On a bill of 300
  units at 31.4159 that was 2,426.58 stranded on an item whose quantity had
  returned to where it started. Creating and deleting bills made stock value
  climb on its own.
- The bill's movements are now removed outright, which returns the value
  exactly — and is what deleting a sales invoice has always done. Cancelling a
  purchase bill is unaffected: the document survives a cancellation, so a
  compensating entry is right there.

### 2026-09-05 — Stock values beside the quantities, and WHT on print templates

- **The Stock Report now shows the value of Opening, Total In and Total Out**,
  not just their quantities. Each figure sits next to the quantity it belongs
  to, in the grid, on the cards and in the Excel export. Nothing is recomputed:
  the opening's value is the one entered against the opening balance, and the
  in/out values come from the same weighted-average walk that already produces
  the on-hand value — so Opening + In − Out ties exactly to the value on hand.
- Quantities, on-hand, unit cost and the existing filters are untouched.
- **Withholding tax can now be printed.** WHT rate, WHT amount and the total
  after WHT are available as merge fields on both the Bill and the Sales Tax
  Invoice templates. The Sales Tax Invoice had never carried the figures at
  all, so a template could not show a deduction the invoice had recorded.
- The rate keeps its decimals: 0.1%, 0.5% and 2.5% print as themselves. The
  whole-rupee formatter would have shown them as 0%, 1% and 3%.

### 2026-09-04 — HS codes on every view, and a tax invoice in whole rupees

- **The HS code is shown on both the Bills and the Invoices tab**, and whether
  or not the company files with FBR. It used to appear only on the Invoices tab
  of an FBR-enabled company, so a tenant with FBR off could classify a line and
  then never see the classification. An HS code describes the goods; FBR only
  decides whether the invoice is submitted.
- **A bill card now lists the HS codes it covers**, each with its quantity and
  value, highest first — the question you ask of a list rather than of one
  document at a time. A line with no code says so instead of being left out.
- **The Sales Tax Invoice can print in whole rupees.** Value Excl. Tax, Sales
  Tax and Value Incl. Tax are available as rounded fields, and the total row
  adds up the rounded lines rather than rounding the total separately, so the
  column on the page sums to the figure beneath it. The amount in words follows
  the same figure. Templates that want the exact paisa are unchanged.

### 2026-09-04 — The Invoices tab classifies a bill; it no longer re-prices one

- **Fixed: saving on the Invoices tab failed outright when a company had FBR
  turned off** — "This company's FBR integration is off". The tab had been made
  editable without the server following, so the form offered fields and a Save
  that could only ever fail. It saves now, and the edit lands on the bill
  itself: the tax-claim overlay exists so an FBR claim can differ from the bill,
  which means nothing on a company that files nothing.
- **Item type, unit and quantity are what that tab edits.** Unit price and the
  line amount are read-only there and belong to the Bills tab. The bill's own
  total is held to what it was, within a rounding tolerance, so a line can be
  re-pointed, re-united or split across item types without changing a rupee of
  what the buyer was billed.
- **The unit is editable per line**, defaulting from the item type as before.
  The same goods are sometimes billed by weight and sometimes by piece, and the
  catalog carries only one of those.

### 2026-09-04 — Report PDFs print on the right sheet, with a margin

- **A report PDF now uses the page its own layout asks for.** Every report was
  exported as A4 portrait regardless, so the wide grids — Sales Detail with its
  two dozen columns — were squeezed onto the narrow sheet and the far columns
  fell off. Grid reports now export landscape; statements stay portrait.
- **The table no longer runs into the edge of the paper.** The artwork was drawn
  the full width of the sheet with nothing either side, which is what made the
  outer columns look cut off. There is now a clear margin down both edges.
- Document PDFs — bills, challans, receipts — are untouched.

### 2026-09-04 — A bill line says when it would take stock negative

- **A bill line that asks for more than is on hand now says so, with both
  figures.** Entering a line amount is where this bites: on a weighted-average
  cost of 5.50, an amount of 1,162,456.17 quietly asks for 211,356 of an item
  holding 2,100, and nothing said a word until the stock dashboard showed
  −209,256. The line now reads "3,450.41 Kg on hand, this line needs 8,519 Kg
  (5,068.59 short)" and gives the largest amount that fits.
- Whether that **stops** the save follows the company's own stock policy, so the
  form agrees with the server either way: with the hard block on it refuses and
  names the item; with it off the bill still saves and the warning stands.
- On an edit, the quantity the line has already taken is added back before the
  comparison — otherwise a bill that had over-issued could never be corrected.
- Shown on both the Bills and Invoices tabs, and when creating a bill without a
  challan.

### 2026-09-04 — Editing a line amount rounds the quantity, on a decimal line too

- **Fixed: typing a line amount on a bill or invoice that already carried a
  fractional quantity left the quantity fractional.** A line holding 2099.9998
  Kg kept all four decimals and only the rate moved, so the quantity on the
  document was never the round figure the amount implied. The quantity now
  rounds to a whole number and the rate absorbs the remainder, exactly as it
  already did when the amount was priced from stock — 2100 x 553.550557142857
  books as the 1,162,456.17 that was typed.

### 2026-09-02 — Bill / Sales Tax Invoice footer prints in the right order

- **Fixed: on the printed bill and sales tax invoice the office address line
  sat directly under the undertaking box, with the "For : ALPHA TRADERS"
  signature alone at the foot of the page.** The bottom now reads undertaking,
  then signature, then the address rule at the page edge, as on the original
  stationery. Applied to the live templates.
- The print layout treats a `print-signature` block as one unit when pinning
  the footer to every page, as the template guide always described. Before, a
  template that put the letterhead under the signature inside that block had
  only the signature pinned.
- Totals and the undertaking now move to the next page together when they
  would not fit above the footer, instead of printing under it. A long bill
  fits about fourteen lines on the first page.

### 2026-09-03 — Sales Detail report

- **A new Sales Detail report** under Reports → Sales, laid out like the sales-detail workbook operators keep by hand: serial number, date, month, delivery challan and invoice references, party name, address and NTN, HS code, description, unit, quantity, rate, amount excluding tax, tax rate, sales tax, amount including tax, 236-G advance tax, further tax and the total. One row per invoice line, with the company selector and the same period filter (including a custom date range) the other reports use, and Excel / Print / PDF.
- Sales tax and further tax are the same figures the FBR submission carries — both now come from one shared calculation, so a report and a filing cannot disagree.
- **Opening balances are not counted as sales.** A customer's brought-forward balance from the ledger import is a starting position, not something that was sold; including it overstated this company's sales by 78.4 million.
- Documents brought in by the ledger import show the amount, party, date and reference they carry. That import records a total per document, not the items behind it, so the item columns are empty for imported history and complete for anything raised in the system.

### 2026-09-03 — The amount you type on a bill line is the amount you get

- **Enter a line amount and the quantity is rounded to a whole number, with the rate carrying the remainder** — so the line comes to exactly the figure you entered. Type 100 against stock costing 40 and you get 3 units at 33.333333333333, not 2.5 units; 500 against 119.05 gives 4 at 125; 1,000 against 270 gives 4 at 250.
- **The unit of measure no longer decides this.** A unit that allows fractional quantities used to keep one (1.7038 Kg), and the amount was then re-derived from it, so the figure you typed could move. Typing a quantity directly is still governed by the unit — that rule belongs there, not here.
- **Picking an item type no longer overwrites a description you wrote.** It fills the description only when the line has none. On the Invoices tab the save used to replace a typed description — or one carried in from a sales order — with the catalog name.

### 2026-09-03 — Payment status is gone, and notes work on any bill

- **A credit or debit note, and a bill correction, can now be raised against any valid bill — paid or not.** Both used to demand a fully paid invoice. Since receipts here are taken on account rather than against a particular invoice, no invoice ever reached "paid", so a return or an undercharge could not be recorded at all; the only way out was voiding a real document.
- **Payment status has been removed from the system.** It described whether cash had been *allocated to a document*, not whether the customer had paid, so it marked settled customers as unpaid and overdue. Gone from: invoice, bill and note cards and tables (replaced by a Receipts link that shows what was actually applied), purchase bills, the note picker, the payment history dialog, the Sales and Purchase Payment Status reports, the accounting dashboard's aging bars, and the customer portal.
- **Accounts Receivable / Payable Aging is now Customer / Supplier Outstanding Balances.** The age buckets and the Past Due total measured each document against what had been allocated to it, so a customer who had paid still showed their whole balance as more than 90 days overdue. What each party owes as at a date is unaffected by how cash was allocated, so that is what the report states.
- This also fixed a figure that could not be true: the old report showed Past Due of 346,340,796 against Total Receivable of 233,005,315. The total now agrees with the Accounts receivable balance in the Chart of Accounts.
- Your customers no longer see a Paid/Unpaid verdict on their portal — they see each document, its total, and what has been applied to it.

### 2026-09-03 — Big figures stay inside their boxes

- **A nine-figure total no longer spills out of its tile.** On the receivables report a negative balance like `(226,670,962.34)` ran straight through the edge of its box. Money has no upper bound but a tile has a fixed width, so a figure now sets its own type size from its length and wraps rather than overflowing. Applied to every screen with the same shape: the report headline tiles, aging and card amounts, the reconcile summary, bank and cash balances, the receipt and payment dialogs, client statements and the client import tally.
- Checked by measuring every rendered figure against its own box — nothing overflows at desktop or phone width, and the items table no longer forces a sideways scrollbar for 32 unused pixels.

### 2026-09-03 — Bills you can actually edit, and lists that show your own work first

- **Your newest bill is the first row again.** The bill and invoice lists (cards and table) now order by when a document was created, not by its number. Imported history is numbered from a reserved high band, so a single ledger import used to push the bill you raised minutes ago onto the last page.
- **The Invoices tab can be edited when FBR is off.** It had become a view-only screen with no Save, so a wrongly classified line could only be fixed from the Bills tab. Item type, quantity, unit price and the line amount are editable there again, with the bill's own total held to what it was.
- **Advance income tax can be set, changed and removed after a bill is issued.** The dropdown was on the create screens only; on edit the charge could not be added to a bill that went out without it, nor taken off one that should not have carried it.
- **A bill stays editable after you deliver it.** Raising a delivery challan from a bill used to make the bill behave as though the challan came first: the buyer locked, items could not be added or removed, and the screen told you to go and edit the challan. It now says which challans were raised from the bill and leaves the bill editable — except for what has actually gone out, which cannot be removed or billed short of the delivered quantity (cancel the challan first to bill less).
- **Enter the line amount when editing, not just when creating.** On a bill without a challan the quantity follows from what the stock is worth, exactly as on the create screen; elsewhere the quantity stays and the rate follows.
- **A no-stock item no longer dead-ends the bill screen.** Picking an item with nothing on hand used to leave the amount box accepting numbers that produced nothing, with quantity and rate locked empty — the line could not be completed at all. The row now says "No stock — type the quantity and rate", turns the amount box into a running total, and leaves both fields typeable.
- **An imported ledger document now says what it is.** Documents brought in by the customer-ledger import carry a total from your old books and no line items — the workbook records a reference and an amount, never which products were sold. Opening one showed an empty table and Rs. 0 totals, which read as lost data, and it offered Edit and Copy buttons that the server refuses. Those rows now carry an IMPORTED badge, show their real total, name the reference they came from, and drop the two actions that could never work.
- **Smaller things on the same screens:** the item picker shows what is on hand and the unit cost as soon as you pick an item; the cursor lands on the field you need next; the items table no longer scrolls sideways for 32 unused pixels; a buyer with no NTN reads as a plain name instead of "Name (—)"; the footer note no longer claims item type is optional when the form refuses to save without one; and the Tax Claim Snapshot panel is hidden.

### 2026-09-02 — Deliver a bill: raise challans from an invoice

- **A bill can now raise its own delivery challans.** Until now a challan came first and the bill followed; for a bill raised without one, there was no way to record what actually went out. The bill list and the bill cards gain a **Challan** action that opens the lines with what is still to deliver.
- **Deliver it however it goes out.** Everything on one challan, a single line on its own, part of a line now and the rest later, or a mix of full and partial lines on one challan — all from the same screen. Each line shows what was billed, what has already gone, and what is left, and you cannot send more than remains.
- **The action disappears when the bill is fully delivered**, on both the card and the table. A partly delivered bill keeps it, for the remainder. Cancelling a challan puts its quantity back, and the action returns.
- Challans raised this way are linked to their bill, so they do not come round again in the "pending challans to bill" list.
- Stock is untouched by this: the outward movement already belongs to the bill, so recording the delivery cannot double-count inventory.

### 2026-09-02 — Bill by amount, and advance income tax on the invoice

- **On a bill with no challan you can now enter the amount and let the system work out the quantity.** Pick the item, type what you are billing, and the quantity and rate fill in from what that stock is actually worth — `rate = stock value excluding tax ÷ stock quantity`. No more working out the units by hand. Quantity and rate stay read-only while the amount is driving the line; clear the amount to type them yourself.
- The quantity respects the unit: kilogrammes take decimals, pieces do not. Where a whole-number unit cannot hold the amount exactly, the amount snaps to what the quantity and rate actually multiply to and the field shows the snapped figure — so the bill always adds up to the amounts on screen.
- If an item has nothing on hand, or its stock carries no value, the line says so rather than pricing itself at zero.
- **Advance income tax (236G / 236H) can be added to a bill**, on both the challan and no-challan paths. One dropdown picks the section and whether the buyer is on the Active Taxpayer List: 236G at 0.1% or 236H at 0.5% for an active filer, 2% and 2.5% otherwise. It is charged on the amount **including** sales tax and added to the total — 100,000 plus 18,000 sales tax is 118,000, and 236G collects 118. Leave it as None and nothing is charged.
- The sales-tax invoice itself is untouched: excluding, sales tax and the invoice total are exactly what they were, and nothing extra is sent to FBR. Advance tax only changes what the customer pays, the same way withholding tax already does.
- **The printed invoice carries it.** The advance-tax figure, its section and the new total are available to the Bill and Tax Invoice templates, so the "Advanced Income Tax 236-G" row on your own format prints its value and follows the section you picked.
- The rate is recorded on the bill, not just the section, so an old bill keeps the rate it was issued at if the published rates change.

### 2026-09-02 — Stock import: items sharing one HS code are added together

- **Fixed: an imported stock sheet could silently lose items.** Where several products share one tariff code — four machines under 8543.7090, three lights under 8513.1090 — only the last one's quantity and value survived; the rest were overwritten. On the client's own sheet that dropped 11 items and 2,312,996.50 of stock value, which is why the dashboard did not agree with the spreadsheet.
- Rows under one HS code are now **added together**, quantity and value, with the sales-tax rate weighted by value. The review screen names the products it folded into each line, so a four-into-one merge is visible before anything is written. Rows with no HS code still stand on their own name.
- After this change the client's sheet reconciles exactly: 53 rows become 38 items, quantity 34,600.03, excluding 19,612,012.50, sales tax 3,580,362.97, including 23,192,375.47.
- **If you already imported a stock sheet, clear that company's opening balances before importing again** — an import only rewrites the items it matches, so the old per-product rows would otherwise be counted alongside the new combined ones.

### 2026-09-02 — Stock dashboard fits the screen again

- **The on-hand table no longer scrolls sideways.** Adding the five value columns had pushed it to fourteen columns, wider than any laptop. The figures are now grouped rather than dropped: an item's HS code, unit and last movement sit under its name, and the opening / in / out flow sits under the on-hand figure it explains. Every number that was there is still there.
- **Pagination and a rows-per-page control**, the same as the other grids, remembered per screen. The totals above the table still cover everything the search matched, not just the page you are looking at.
- Checked at phone, tablet and desktop widths; the movement drill-down still opens in place.

### 2026-09-02 — Fixing a stock mistake: quantity, value, or both

- **A wrong value can now be corrected on its own.** Until now stock value only
  moved when quantity moved, so an item counted correctly but valued wrongly —
  an imported figure, a mistyped opening — could not be put right at all.
- **The adjustment dialog asks what the figures *should be*, not what to change
  them by.** It shows what is on record, prefills the current quantity, value
  and rate, and spells out the change it is about to make and the result,
  including the sales tax and inclusive total. "Adjust by" is still there for
  goods that genuinely arrived or were lost, and it can now carry a value change
  of its own — a write-down that leaves the quantity alone.
- Corrections are recorded as ordinary movements, so the stock ledger shows what
  was changed and when. A value correction appears as a *revaluation* with no
  quantity against it.
- Two things a correction will refuse: taking either figure below zero, and
  leaving an on-hand of zero still holding money.
- **Fixed: a company that had ever mapped a GL account to an item type could not
  be deleted.** The per-company item-type overlay held a reference to the
  company's own chart of accounts, which blocked the delete with a database
  error.

### 2026-09-02 — Opening value on the item form

- **The New / Edit Item Type form now takes the opening value and its sales-tax rate**, beside the opening quantity it already accepted. Sales tax and the inclusive total are shown as you type and are always worked out from those two figures — they are never entered or stored separately. Editing an item reads back whatever its opening balance already holds.
- The spreadsheet import fills the same two figures for every item it brings in, so an item created by hand and an item created by an import now carry their value the same way.

### 2026-09-02 — Stock is worth something: value alongside quantity

- **Opening stock now carries its value.** The stock spreadsheet import reads the Balance block's value, rate and sales-tax columns, not just the quantity, and the preview shows all five figures so they can be read against the sheet before anything is written. A rate written as `0.18` is stored as 18%, and the sheet's own tax column is recomputed and compared as a check that the columns were mapped to the right place.
- **The stock dashboard shows the five figures you asked for** — quantity, excluding tax, sales-tax rate, sales tax and including tax — per item and as totals across whatever the search has left on screen. Opening balances show them too, and both can be entered by hand.
- **Purchases, sales and adjustments now move the value as well as the quantity.** A purchase adds stock at what was actually paid for it and re-averages the item. A sale takes value off at the average cost, never at the sale price — selling at a margin must not drain more value than the goods cost. An adjustment up can state what the goods are worth, or be left blank to use the current average; an adjustment down always uses the average. Selling the last unit leaves the value at exactly zero rather than a stray paisa.
- **Every movement shows its own money.** The movements list and the per-item history now carry unit cost, the value in or out, and a running quantity-and-value balance — so a stock ledger reads like a bank statement.
- **A purchase at a different sales-tax rate re-prices the item**, and the tax and inclusive figures follow it.
- Verified end to end against the client's stock sheet: `scripts/test_stock_valuation_flow.py` (55 checks) imports the sheet, confirms the dashboard reproduces its quantity and all three money columns, then runs a purchase, a sale and three adjustments and asserts both quantity and value after each.

### 2026-09-02 — Item Catalog: one list, and proper paging

- **Every item type is in one list now.** Items typed in by hand, the placeholder rows the HS code import creates, and items brought in by a spreadsheet import all appear together — the "Show HS-code placeholders" switch is gone. Splitting the catalog in two is what made an imported item look missing.
- **The list pages on the server**, with the same rows-per-page choice as the other grids (10 / 20 / 50 / 100 / 200, remembered per screen), so a catalog of several thousand items loads a page at a time instead of all at once. Searching happens on the server too, across the whole catalog rather than the page in front of you.
- **A row created by the HS import is badged** until someone adopts it, so a name like "HS Code 6109.1000" is recognisable for what it is.
- **The item form no longer promises a unit it cannot supply.** The published customs tariff has no unit column, so codes loaded from it have no unit to offer. Where nothing is published, the form now suggests the unit your other items under the same heading already use, and says so — and where there is nothing to suggest, it says that plainly instead of leaving an empty required field unexplained.

### 2026-09-02 — Item Catalog: the unit now fills in, and imported codes are reachable

- **Picking an HS code fills the unit again.** The Item Type form asked for units down a path that only ever tried the company's own FBR token — so a company with FBR off got nothing back, even when the system already knew the unit and the HS code screen was happy to show it. It now reads the local HS master first, then falls back to the installation's reference token.
- **This is also why the form could not be saved.** Update is disabled while the unit is blank, so a unit that never arrived meant a permanently greyed button. With the unit filling in, the button works — and when something genuinely does block saving, the reason is now printed next to the button instead of hidden in a tooltip.
- **Imported HS codes can be found in every item picker.** Pickers were handed the short curated list, so thousands of imported codes were unreachable on invoices, challans, bills, stock adjustments and everywhere else. Typing two characters now searches the full catalog. The curated list is still what you see before you type, so the dropdown does not fill with thousands of rows.
- **New "Fill missing units" action** on Import HS Codes. The published tariff carries no units at all, so codes loaded from it start blank; this asks FBR for them a batch at a time. Defaults to only the codes your items actually use — a few dozen rather than thousands.
- **Adopting an imported code now works.** Renaming a placeholder, giving it a unit and ticking "show in dropdowns" left it hidden anyway — the flag marking it as import-created is never cleared, and the list filtered on that flag alone. So an imported catalogue could never be brought into use at all. The filter now hides only placeholders nobody has adopted yet.

### 2026-09-01 — Item Catalog: stop nagging companies that do not use FBR

- **The Item Type form no longer reports FBR problems to a company with FBR switched off.** It was headed "FBR suggestions", offered a sale type, and complained that the FBR UOM list could not be loaded and that no FBR province was set — pushing the operator to configure an integration they had deliberately turned off.
- It now reads "Suggestions for this HS code", drops the sale type (the one genuinely FBR-only field), and says the unit simply is not restricted. **The recommended rate stays** — it pre-fills GST on bills whether or not you submit to FBR.
- A company that *does* use FBR still gets the missing-province warning, because for them it is a real omission.
- **The Item Catalog screen now shows how many HS codes are loaded**, and says so plainly when there are none — with a pointer to the token-free tariff option. Previously that option was only visible after opening the import dialog, so the people who most needed it had no way to discover it.

### 2026-09-01 — HS codes without an FBR token

- **The HS code master can now be filled with no FBR token at all.** FBR's catalog service refuses every request without OAuth credentials, so a business that has not been issued a token could not classify its items — which defeated the point of keeping classification independent of FBR.
- FBR publishes the **Pakistan Customs Tariff** as an open download, and that is now parsed and shipped with the product: **7,594 PCT codes with descriptions**, loaded by a new *Load from published tariff* button beside the existing FBR import. Takes about three seconds, needs no network, and running it twice adds nothing.
- The FBR import stays the better source when a token exists, because it also brings units. **The published tariff has no unit column**, so codes loaded this way carry no unit — you set it on the Item Type as before, and it fills in automatically if a token is added later.
- Verified against the client's own stock sheet: all 38 of its HS codes are present.
- Worth knowing: Pakistan splits some international subheadings into its own national lines, so `8536.5000` is genuinely absent while `8536.5010` exists. Codes are validated against the master, so an invented one is rejected.

### 2026-09-01 — Guide: entering the same data by hand

- **The in-app Accounting Guide now covers doing it manually**, not just importing — three new sections under *Starting from Excel*: typing one customer's ledger in, typing one item's stock in, and which correction to use when.
- Written against the real screens: which row of the spreadsheet becomes which document, why the closing balance is never typed in, why a negative opening balance is a receipt rather than a negative invoice, and why the same invoice number on several rows is one invoice.
- The corrections section separates the three things people call an adjustment — a stock adjustment for what physically happened, a re-entered opening balance for a wrong starting figure, and a journal entry for moving an account balance — and warns against using a journal entry to fix a customer's balance, which leaves their own ledger showing the old figure.
- Same material added to `SPREADSHEET_IMPORT_GUIDE.md`.

### 2026-09-01 — Fix: the browser kept showing the previous version after a deploy

- **A deploy is now picked up on the next page load.** `index.html` was served with no cache instruction, so browsers were free to reuse a stored copy without checking. Because each deploy replaces the fingerprinted bundle it points at, that stored copy asked for a file that no longer existed — the app then failed to start and the site looked unchanged, or blank.
- `index.html` is now sent as no-cache and must be revalidated; the fingerprinted assets under `/assets` are cached for a year, which is safe because their names change whenever their contents do.
- Anyone still holding the old page needs one hard refresh (Ctrl+Shift+R). After that it corrects itself.

### 2026-09-01 — Spreadsheet import: built-in layouts

- **Two layouts now ship with the product** — a standard stock sheet and a standard customer ledger — so a first import starts from a described layout instead of a blank mapping form. They are installation-wide, cannot be deleted, and a layout you save for your own company is used ahead of them.
- **A layout is recognised by its headings, not its contents.** Next period's workbook is matched automatically even though every product, customer, amount and date in it has changed — which is the point: a monthly re-upload should never be re-mapped by hand. Previously the file's own product names went into the fingerprint, so the same template scored too low against itself to even be offered.
- **A layout no longer carries dates.** The period a ledger covers is asked for on each import, so one layout stays correct year after year.
- When a workbook genuinely is not recognised, the built-in is offered as a starting point and clearly labelled as one, rather than presented as a confident match.

### 2026-09-01 — Spreadsheet import: the screens

- **Accounting → Spreadsheet Import** is now a page, not just an API. Pick the company and what you are importing, upload the workbook, say which column is which, review, import.
- **The layout is described once.** When a workbook shape is not recognised, the page shows the top-left corner of each sheet with the column numbers along the top and asks which column holds what. Save it under a name and the next file in that shape is recognised automatically.
- **The review step shows the numbers before anything is written** — for stock, what happens to every item and whether it is matched or created; for the ledger, every customer's calculated closing balance beside the one the workbook states, with any difference called out.
- An **Import history** tab lists what has been loaded into the company and who loaded it, and is where a completed import is set aside if it has to be run again.

### 2026-09-01 — Spreadsheet import: customer outstanding ledger

- **A customer outstanding ledger workbook can now be imported** — an index sheet naming every customer plus one sheet each. Customers, their invoices and their receipts all land in one go, and the Customer Ledger screen then shows the same running balance the workbook does.
- **Every customer is reconciled against the index sheet before anything is written.** Preview shows, per customer, the closing balance worked out from the rows against the one the index states, and the import is refused if they disagree by more than rounding. A reporting import fails as a plausible wrong number rather than a crash, so this check is the point of the whole preview.
- **Amounts are shown at the precision they will be stored** (two decimal places), so the balance previewed is the balance the system ends up holding — no surprise paisa appearing after the import.
- Handles what these workbooks actually contain: a reference that wanders between two columns, one invoice written across several rows, a row with no date (it inherits the date above it), a customer whose opening balance is negative because they paid ahead (recorded as money received, not a negative invoice), and customer names that differ slightly between the index and their own sheet (surfaced for confirmation, never silently guessed).
- **Receipts are recorded on account.** The workbook never says which invoice a payment settled, so the importer does not invent that link — the balance is right either way, and an on-account receipt can be applied to an invoice later.
- The general ledger is frozen at the imported period's end and the receivable total is loaded onto Accounts receivable, which is what keeps the GL enable path open afterwards.
- Imported invoices carry no tax split, because the workbook records totals only — the tax reports therefore show no output tax for the imported period, and the import screen says so before you commit.
- An import run no longer blocks deleting its company.

### 2026-08-31 — Spreadsheet import: opening stock

- **An opening stock sheet can now be imported.** Upload the workbook, review what it would do row by row, then import — item types, opening quantities and the stock's total value all land in one go.
- **Existing items are reused, never duplicated.** An item already in the catalog has its opening quantity updated; a placeholder created by the HS code import is reused and renamed; an item that was never classified has its HS code filled in. Only a genuinely new item creates a catalog row, and where the same name already exists under a different HS code the importer asks rather than guessing.
- **One item held across several customs lots becomes one item** with the quantities added together, and the lot references are kept on the opening balance so the figure can be traced back to the sheet.
- **The stock's total value posts as the Inventory opening balance**, with the contra to Retained earnings, so the opening balance sheet balances without a manual journal.
- Importing also switches the company to tracking every item type as inventory, which turns on the block against selling more than is on hand — the import screen says so before you commit.
- Re-importing is safe: the same file is refused, and so is a re-saved copy whose rows are all already present. A sheet that has genuinely gained rows still imports, adding only the new ones.
- New suite `scripts/test_spreadsheet_import.py` (54 checks) covers layouts, file validation, the match ladder, commit and re-import protection.

### 2026-08-31 — Spreadsheet import: recognised layouts, file checks and re-import protection

- **New Spreadsheet Import module** (Accounting → Spreadsheet Import) for onboarding a business from its own Excel books — an opening stock sheet and a customer outstanding ledger — instead of typing them in.
- **A layout is described once and remembered.** The first upload of an unfamiliar workbook asks which column is which; that mapping is saved, fingerprinted and matched automatically next time, so a monthly re-upload needs no re-mapping. Layouts can be private to a company or shared installation-wide, and every mapping change is versioned and can be rolled back.
- **Uploads are checked before anything is read** — extension, magic bytes, that the container matches the extension, and that the workbook actually opens and holds data. A renamed PDF, a `.xls` renamed `.xlsx`, and a password-protected or empty file each get their own plain-English message instead of an internal error.
- **The same data cannot be imported twice.** A file already imported into that company is refused outright, naming when and by whom. A re-saved or re-exported copy — different bytes, identical content — is refused too. A workbook that has genuinely grown still imports, adding only its new rows. Deliberately re-importing over a completed run needs its own permission and a recorded reason.
- New guide: `SPREADSHEET_IMPORT_GUIDE.md` — the step-by-step onboarding runbook covering what to create, on which screen, and how to prove the imported numbers agree with the source.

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

### 2026-08-31 — The screens for paying a payee

- **The Receipt and Payment forms now ask the two questions in plain language.** Who paid you / who are you paying — a client, a supplier, or someone not on your books, named free-text — and what the money is for: settle their unpaid invoices or bills, an expense or other income, or an advance on account. Until now the Accounting Guide described controls that had no screen behind them.
- **Recording an expense is a real form.** Pick the account, type the amount as it appears on the bill and (optionally) the tax rate; the line shows how much tax is recoverable and how much lands on the account before you save.
- **The Suppliers screen shows Accounts payable and a status on each supplier**, and the figure opens that supplier's ledger — bills, payments, advances and refunds with a running amount owed.
- **A customer in credit is labelled as such.** Their statement says "Held for this customer (in credit)" and shows a positive figure instead of a bare minus sign under "Accounts Receivable".
- **Recording a receipt straight from an invoice pre-fills the amount received** with that invoice's balance, so the shortcut no longer opens in a state it refuses to save.
- **Account pickers show and search the group an account belongs to**, so two similarly named accounts are told apart at a glance.
- Buttons and list rows on the Receipts, Payments, Client Ledger and Accounting Guide screens are now full-size tap targets on a phone.

### 2026-08-31 — An advance reads the same on every screen

- **The customer portal shows an advance again.** An advance recorded as its own "advance / on account" line was being netted away to nothing on the portal, so a customer who had paid ahead saw no credit and a balance overstated by the whole amount they had paid. Advances entered the other way — a receipt saved without picking an invoice — were always shown correctly; both now read the same.
- **A cash sale recorded against a customer no longer lands on their ledger.** Money received against a customer's name but booked straight to an income account is not payment of anything they owe, and the Customers screen never counted it as such. The customer ledger did, so the same customer could show two different balances on two screens and appear to hold an advance they had never paid. The ledger, its summary row, the customer statement and the A/R column now agree.

### 2026-08-31 — Record any payment or receipt against a payee

- **Recording an ordinary expense no longer needs a purchase bill.** A payment line can now point straight at an income or expense account — electricity, rent, freight, professional fees — so paying a bill you were never invoiced for is a two-field job instead of an invented document or a hand-written journal entry.
- **You can pay, or be paid by, someone who is not on your books.** Choose "Other" as the payee and type their name — a landlord, a courier, an employee reimbursement — and it is recorded and printed on the voucher without adding them to your Customers or Suppliers.
- **An expense line can carry recoverable sales tax.** Enter the gross amount and the rate; the account takes the net and Input Tax takes the rest (Output Tax on money coming in), the same tax-inclusive way invoice and bill totals already work.
- **An advance now shows on the party's own account.** Money received before there is an invoice, or paid before there is a bill, sits against that customer's or supplier's balance instead of somewhere separate — so it nets against what they owe, appears on their ledger, in the A/R and A/P columns and on the aged reports, and can be applied to an invoice raised later. The same rule covers refunds in both directions.
- **A supplier paid for a one-off expense now shows up in their ledger.** Every journal line carries the party named on the document, not only the ones settling an invoice or bill, so that spend is visible against the supplier who received it.
- **Suppliers gain the payables view customers already had** — Accounts payable and a status on each supplier, and a supplier ledger reached from that figure showing bills, payments, advances and refunds with a running amount owed.
- **A payment can only settle documents belonging to the party named on it**, so a receipt can no longer clear another customer's invoice by accident and tag it to the wrong ledger. Records that already carry an older mismatch stay editable.
- **The chart of accounts ships with the everyday categories** — electricity, internet, telephone, office supplies, travel, repairs, marketing, professional fees — plus prepaid expenses, loans payable, owner's capital and drawings, service revenue and other income. Every account picker now shows which group an account belongs to, and searches it.

### 2026-08-31 — Editing a receipt keeps what it was applied to

- **Editing a receipt no longer risks dropping its allocations.** The form now sends the amount you actually typed, and while it is still loading which invoices a receipt was applied to, Save is held shut and reads "Loading…" — so a quick save can't write the receipt back with its allocations, or its advance, missing.
- **If those allocations fail to load, Save stays shut** and says so, rather than letting you overwrite the receipt from a form that never finished filling itself in.
- **Switching the customer mid-entry clears the previous customer's ticked invoices.** Before, they stayed behind out of sight and were still counted into the Allocated and Advance figures, which could show an advance with nothing on screen to explain it.
- **Changing company clears the payment methods** carried over from the company you were just looking at.
- **The customer portal's advance figure only counts documents that customer can see**, so it can no longer hint at invoices hidden from their portal.

### 2026-08-31 — Client Ledger report

- **Client Ledger** is a new report under Reports: every customer's statement for one period, on one screen. Each customer gets their own section — opening balance, the full trail with a running balance, and the balance carried out — laid out exactly like the ledger workbook you already keep.
- **Same period controls as the other reports** — a month, a whole year, or a custom date range. Everything dated before the start of the period is rolled up into that customer's opening balance, so narrowing the window moves the split without changing what anyone owes.
- **Filter to one customer** when you only need their statement, or leave it on "All customers" for the whole company. Customers with no activity and no carried-in balance are left out rather than padding the page.
- **Export to Excel** gives you a Summary sheet followed by one sheet per customer, in the workbook's own layout (company name, "Ledger", customer, the totals band, then the numbered transaction rows).
- Figures follow the same familiar ledger layout as the Customer Ledger screen — invoices and debit notes in the Credit column, receipts, credit notes and write-offs in the Debit column, a positive balance meaning the customer owes you — because both read the same underlying ledger.

### 2026-08-31 — Customer Ledger screen

- **Customer Ledger** is a new tab under Accounting, beside Receipts and Payments. It lists every customer once with their Opening, Invoiced, Received, Outstanding, Advance and Closing figures, biggest debtor first.
- **Click a customer to open their ledger in place.** Their full trail — date, reference, type, debit, credit and running balance — drops open underneath the row; clicking again closes it. You never leave the list, and you can have several customers open side by side to compare them.
- **Filters say what they narrow.** Period changes every figure on the page; Customers (owes / in advance, and a name search) narrows which customers are listed; Entries (transaction type, payment method) narrows what you see inside a customer you have opened. They are grouped and labelled that way on screen, so a payment method can't be mistaken for "customers who paid by cheque".
- **A customer kept under two records reads as one customer throughout.** Where the same business appears twice on your books, the row and the ledger you open beneath it both cover both records, so the two can never show different closing balances.
- Figures follow the same familiar ledger layout as the statement: invoices and debit notes in the Credit column, receipts, credit notes and write-offs in the Debit column, with a positive balance meaning the customer owes you and a negative one meaning they are in credit.
- Each customer's entries are fetched only when you open that customer, so the list stays quick however many customers you have.

### 2026-08-30 — Customer receipts without an invoice, and customer advances

- **Record a receipt without picking an invoice.** Money received from a customer can now be entered on its own — date, customer, amount, method, reference and notes — with no invoice selected. Previously every receipt had to be applied to at least one invoice at the moment the cash arrived, which is not how payments actually turn up.
- **Money paid in excess becomes a customer advance.** When a customer pays more than they owe, the extra is no longer rejected: it stays on their account as an advance. A single receipt can be part-applied to invoices and part-advance.
- **Apply an advance to invoices later.** An existing advance can be settled against one or more of that customer's invoices whenever you choose, without re-entering the receipt.
- **Customer ledger.** Each customer now has a full chronological trail — invoices, receipts, credit and debit notes, write-offs, opening balance and a running balance — instead of a list of invoices only. Amounts follow the familiar ledger layout: invoices in the Credit column, money received in the Debit column.
- **Fixes a statement that could disagree with the balance owed.** Where a receipt settled an invoice partly in cash and partly by writing off the remainder, the old statement counted only the cash, so its closing figure drifted from the customer's real balance. Credit and debit notes were missing from it altogether, and it silently stopped after 200 rows.
- **Where unapplied money sits.** Money received but not applied to an invoice is held against the customer's own account, so it nets against what they owe while still showing as a credit on their ledger, in the A/R column and on the aged reports. (This first used a separate "Advance from Customers" account; that was replaced on 2026-08-31 — see that entry. A chart that already carries the account keeps it, unused.)
- **New companies start with access restricted to assigned users.** The option is on by default when creating a company, and the wording beside it now describes what it actually does.

### 2026-08-30 — Refreshing a page keeps you on that page

- **F5 no longer throws you back to the Dashboard.** Reloading Invoices, Clients, Reports — any screen — now reloads that screen. Opening a sidebar link in a new tab (ctrl-click or middle-click) lands on the right page too, instead of the Dashboard.
- The cause: on a fresh page load the app decided what you were allowed to see a moment before it knew who you were, concluded you had no permissions, and redirected. It now waits for the sign-in check to finish before making that decision.

### 2026-08-30 — Import your customer list from a spreadsheet

- **Import Clients** on the Clients screen adds hundreds of customers in one go. Download the sample CSV, paste your list under its headings, upload it, and the screen shows what it will do — row by row — before anything is saved.
- **Nothing is written until you confirm.** Each row is marked *will be added*, *already exists* or *cannot import*, with the reason next to it (blank name, the same customer twice in the file, a customer already on your books).
- **Re-importing is safe.** Customers you already have are skipped, never overwritten, so uploading next month's updated list only adds the new names.
- The sample file opens straight in Excel (UTF-8 with a byte-order mark, Windows line endings), so customer names with Urdu or accented characters survive the round trip.
- Accepts CSV and Excel (.xlsx), copes with commas inside quoted addresses, semicolon-separated exports and files saved by Excel with a byte-order mark, and reads the usual column names (Customer / Party / Client all map to Name).
- Bad rows never sink the whole file: the good ones import and the rest are listed with their reasons.

### 2026-08-30 — HS codes are your own master data, and new companies start with FBR off

- **New companies now start with FBR integration switched OFF.** Nobody has to paste FBR credentials just to set up their catalog or raise documents; you turn FBR on when you are ready to file digital invoices. Existing companies are untouched — Hakimi and Roshan keep the setting they already have.
- **HS / PCT codes now live in this system.** A new HS code master holds the tariff — code, description and the applicable UOM — once for the whole installation instead of being fetched from FBR every time someone opens the Item Type form. Searching it, classifying items against it and picking a UOM all work with FBR integration off.
- **Import HS Codes.** A new button on the Item Catalog screen pulls the tariff straight from FBR (7,803 codes today) with a progress state and a summary: total received, new codes added, already existing, descriptions updated, and skipped. Running it again is safe by design — codes you already have keep their row, only genuinely new ones are added — so you can re-run it whenever FBR updates the tariff. Errors are reported without throwing the whole import away.
- **Reading the tariff needs one token, set once.** The import authorises itself with an installation-wide FBR reference token you paste in the import dialog. It is used only to read HS codes and UOMs, it is stored encrypted, it is never shown back to you in full, and it does **not** switch FBR invoice submission on for anybody.
- **Item Types can be created from HS codes automatically.** The import can create an item for each new code, named "HS Code 6109.1000" until you rename it — renaming keeps the code attached. Those placeholder items are hidden from the bill and challan pickers and from the Item Catalog list by default (there are thousands); a "Show HS-code placeholders" switch on the Item Catalog finds them when you want to curate one.
- **The HS Code field now appears for every company**, not just FBR-enabled ones, and searches by code or description with the UOM shown alongside. Sale Type stays where it was — it is genuinely FBR submission metadata.
- **Stricter, clearer validation.** Once the tariff has been imported, a code that isn't in it is refused at save time with an explanation, instead of being accepted and later rejected by FBR with error 0007.

### 2026-08-29 — Printed documents: signature at the foot of every page, and no more filler rows

- **The signature block now prints at the bottom of every page.** Before, it only appeared on the last page of a document, part-way up — so a two-page invoice had no signature line at all on page 1, and a long one had none on pages 1 and 2. Every document type is covered: bill, tax invoice, delivery challan, sales quote, sales order, credit and debit note, purchase bill, goods receipt, and the receipt, payment, transfer, journal and withholding-tax vouchers.
- **The empty rows after the last line item are gone.** Item tables were padded out to a fixed row count (18, 20, 22 rows depending on the template), so a three-line invoice printed with seventeen blank ruled rows under it. Tables now print exactly the lines the document has, and the signature is still held at the foot of the page.
- **Line items can never run underneath the signature.** Each page reserves exactly the room the signature block needs — measured from the block itself, so it is right whether or not your company has a stamp image on it.
- **Column headings now repeat on continuation pages.** Some templates dropped the table header on page 2; a multi-page document keeps its headings throughout.
- Totals, amount in words and the FBR digital-invoice panel still print once, after the items, exactly as before — only the signature repeats. Existing template designs, fonts, colours, logos and stamps are unchanged, and the fix applies to templates you have already saved as well as to every starter design, so anything created from now on behaves the same way.
- Also applies to **Export PDF**, not just Print.

### 2026-08-29 — Trimmed the sidebar to the tabs this deployment uses

- **Eight sidebar tabs are hidden**: Sales Quotes, Sales Orders and Import Challans (Sales); FBR Settings, FBR Sandbox and FBR Monitor (Settings); Data Migration and Manager.io Import (Administration). The section counts next to each heading follow suit.
- **Nothing was removed.** The pages, their data and their permissions are all still there — the features keep working, are still reachable by address, and are still assignable in Roles & Permissions. Only the menu entries are hidden.
- Which tabs show is now one list in `myapp-frontend/src/config/navVisibility.js`. To bring a tab back, flip its `visible` to `true` — no other change needed.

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
