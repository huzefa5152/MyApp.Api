namespace MyApp.Api.Helpers;

public sealed record McpToolAccessDefinition(
    string Name, string Group, string Label, string[] Permissions,
    string Scope = "read", bool Write = false, bool SeedOnly = false, bool Configurable = true, bool RequireAll = false,
    string? GrantedWith = null);

/// <summary>Named MCP grants supplement, never replace, business permissions and token limits.</summary>
public static class McpToolAccessCatalog
{
    private static readonly string[] DocumentPrintKeys =
    {
        "challans.print.view", "bills.print.view", "invoices.print.view", "salesquotes.print.view",
        "salesorders.print.view", "purchasebills.print.view", "goodsreceipts.print.view",
        "accounting.receipts.print", "accounting.payments.print", "withholdingtax.print.view"
    };

    public static IReadOnlyList<McpToolAccessDefinition> All { get; } = Array.AsReadOnly(new McpToolAccessDefinition[]
    {
        new("list_companies", "Connection", "List accessible companies", Array.Empty<string>(), Configurable: false),
        new("get_mcp_capabilities", "Connection", "Show effective AI access", Array.Empty<string>(), Configurable: false),
        new("get_action_status", "Connection", "Check an action outcome", Array.Empty<string>(), Configurable: false),
        new("commit_action", "Connection", "Commit an approved action", Array.Empty<string>(), Write: true, Configurable: false),
        new("cancel_action", "Connection", "Cancel a prepared action", Array.Empty<string>(), Write: true, Configurable: false),

        new("search_clients", "Customers", "Find customers", new[] { "clients.manage.view" }),
        new("prepare_client", "Customers", "Prepare customer creation or changes", new[] { "clients.manage.create", "clients.manage.update" }, McpScopes.Clients, Write: true),
        new("search_suppliers", "Suppliers", "Find suppliers", new[] { "suppliers.manage.view" }),
        new("prepare_supplier", "Suppliers", "Prepare supplier creation or changes", new[] { "suppliers.manage.create", "suppliers.manage.update" }, McpScopes.Suppliers, Write: true),

        new("search_quotes", "Sales", "Find quotations", new[] { "salesquotes.list.view" }),
        new("search_email_enquiries", "Email enquiries", "Find accessible email enquiries", new[] { "email.workspace.use", "email.inbox.view" }, RequireAll: true),
        new("get_email_enquiry", "Email enquiries", "Read an email enquiry and numbered items", new[] { "email.workspace.use", "email.inbox.view" }, RequireAll: true),
        new("prepare_email_decision", "Email enquiries", "Prepare Keep, Ignore or Restore", new[] { "email.workspace.use", "email.inbox.view", "email.inbox.manage" }, McpScopes.Email, Write: true, RequireAll: true),
        new("prepare_email_quotation", "Email enquiries", "Prepare quotation with explicit item prices", new[] { "email.workspace.use", "email.inbox.view", "email.enquiries.manage", "salesquotes.manage.create" }, McpScopes.Quotes, Write: true, RequireAll: true),
        new("get_quote", "Sales", "Read a quotation", new[] { "salesquotes.list.view" }),
        new("prepare_quote", "Sales", "Prepare a quotation", new[] { "salesquotes.manage.create" }, McpScopes.Quotes, Write: true),
        new("search_sales_orders", "Sales", "Find sales orders", new[] { "salesorders.list.view" }),
        new("get_sales_order", "Sales", "Read a sales order", new[] { "salesorders.list.view" }),
        new("search_invoices", "Sales", "Find bills and invoices", new[] { "bills.list.view", "invoices.list.view" }),
        new("get_invoice", "Sales", "Read a bill or invoice", new[] { "bills.list.view", "invoices.list.view" }),
        new("prepare_bill", "Sales", "Prepare a bill", new[] { "bills.manage.create", "bills.manage.create.standalone" }, McpScopes.Bills, Write: true),
        new("prepare_bill_details", "Sales", "Prepare a standalone bill's site and PO change", new[] { "bills.manage.update" }, McpScopes.Bills, Write: true),
        new("prepare_credit_note", "Sales", "Prepare a credit note against a filed or FBR-excluded bill", new[] { "invoices.note.create" }, McpScopes.Bills, Write: true),
        new("get_bill_tax_filing", "FBR filing", "Read a bill's FBR filing rows", new[] { "invoices.list.view" }),
        new("prepare_bill_tax_filing", "FBR filing", "Prepare a bill's FBR classification", new[] { "invoices.manage.update.itemtype", "invoices.manage.update.itemtype.qty" }, McpScopes.TaxFiling, Write: true),
        new("prepare_fbr_exclusion", "FBR filing", "Prepare excluding bills from FBR, or including them again", new[] { "invoices.fbr.exclude" }, McpScopes.FbrExclusion, Write: true),
        new("validate_bill_fbr", "FBR filing", "Validate a bill with FBR (never submits)", new[] { "invoices.fbr.validate" }, McpScopes.FbrValidate),

        new("search_challans", "Deliveries", "Find delivery challans", new[] { "challans.list.view" }),
        new("get_challan", "Deliveries", "Read a delivery challan", new[] { "challans.list.view" }),
        new("prepare_challan", "Deliveries", "Prepare a delivery challan", new[] { "challans.manage.create" }, McpScopes.Challans, Write: true),
        new("prepare_challan_details", "Deliveries", "Prepare a challan's site and PO change", new[] { "challans.manage.update" }, McpScopes.Challans, Write: true),
        new("get_daily_work_queue", "Daily work", "Show delivery and collection work", new[] { "challans.list.view", "salesorders.list.view", "reports.outstanding.view" }),

        new("get_stock", "Inventory", "Read stock balances", new[] { "stock.dashboard.view" }),
        new("search_item_types", "Inventory", "Find items", new[] { "itemtypes.manage.view" }),
        // Rides on the item search grant, so every user who can find items can also find FBR's HS codes.
        new("search_fbr_hs_codes", "Inventory", "Find FBR HS codes and short names", new[] { "itemtypes.manage.view", "fbr.reference.read" },
            Configurable: false, GrantedWith: "search_item_types"),
        new("prepare_item_type", "Inventory", "Prepare catalog item creation or changes", new[] { "itemtypes.manage.create", "itemtypes.manage.update" }, McpScopes.ItemTypes, Write: true),
        new("item_rate_history", "Inventory", "Read item rate history", new[] { "itemratehistory.view" }),

        new("search_purchase_bills", "Purchases", "Find purchase bills", new[] { "purchasebills.list.view" }),
        new("get_purchase_bill", "Purchases", "Read a purchase bill", new[] { "purchasebills.list.view" }),
        new("search_goods_receipts", "Purchases", "Find goods receipts", new[] { "goodsreceipts.list.view" }),

        new("search_receipts", "Collections and payments", "Find customer receipts", new[] { "accounting.receipts.view" }),
        new("search_payments", "Collections and payments", "Find supplier payments", new[] { "accounting.payments.view" }),
        new("outstanding_ledger", "Collections and payments", "Read a customer's outstanding statement", new[] { "reports.outstanding.view" }),
        new("receivables_by_client", "Collections and payments", "Read customer receivables", new[] { "reports.outstanding.view" }),

        new("sales_summary", "Sales reports", "Read filed sales totals", new[] { "reports.sales.view" }),
        new("tax_sheet_summary", "Sales reports", "Read tax sheet totals", new[] { "reports.taxsheet.view" }),

        new("get_trial_balance", "Accounting", "Read the trial balance", new[] { "accounting.gl.view" }),
        new("get_profit_and_loss", "Accounting", "Read profit and loss", new[] { "accounting.reports.view" }),
        new("get_balance_sheet", "Accounting", "Read the balance sheet", new[] { "accounting.reports.view" }),
        new("get_cash_book", "Accounting", "Read the cash book", new[] { "accounting.reports.view" }),
        new("get_aged_payables", "Accounting", "Read aged supplier payables", new[] { "accounting.reports.view" }),
        new("get_party_ledger", "Accounting", "Read a customer or supplier ledger", new[] { "accounting.reports.view" }),

        new("list_print_templates", "Print templates", "List print designs", new[] { "printtemplates.manage.view" }, McpScopes.TemplatesRead),
        new("get_print_template", "Print templates", "Read print design content", new[] { "printtemplates.manage.view" }, McpScopes.TemplatesRead),
        new("prepare_print_template_update", "Print templates", "Prepare print design changes", new[] { "printtemplates.manage.view", "printtemplates.manage.update" }, McpScopes.TemplatesWrite, Write: true, RequireAll: true),
        new("get_print_contract", "Print templates", "Read supported print fields", new[] { "printtemplates.manage.view" }, McpScopes.TemplatesRead),
        new("list_company_stamps", "Print templates", "List company stamps", new[] { "printtemplates.stamps.view" }, McpScopes.TemplatesRead),
        // Rides on the list grant: the same stamps, with the image.
        new("get_company_stamp", "Print templates", "See a company stamp's image", new[] { "printtemplates.stamps.view" }, McpScopes.TemplatesRead,
            Configurable: false, GrantedWith: "list_company_stamps"),
        new("prepare_company_stamp", "Print templates", "Prepare adding, replacing, renaming, deleting or assigning stamps", new[] { "printtemplates.stamps.manage", "printtemplates.manage.update" }, McpScopes.TemplatesWrite, Write: true),
        new("list_starter_templates", "Print templates", "List shared starter designs", new[] { "printtemplates.manage.view", "printtemplates.starter.apply" }, McpScopes.TemplatesRead),
        new("get_starter_template", "Print templates", "Read a shared starter design", new[] { "printtemplates.manage.view", "printtemplates.starter.apply" }, McpScopes.TemplatesRead),
        new("prepare_starter_template", "Print templates", "Add or change shared starter designs (system administrator)", new[] { "printtemplates.manage.update" }, McpScopes.TemplatesWrite, Write: true, SeedOnly: true),
        new("get_document_print_data", "Print templates", "Read and print documents", DocumentPrintKeys, McpScopes.DocumentsRead),
        // Rides on the print-data grant: the same documents, rendered with the company's own template.
        new("get_document_render_bundle", "Print templates", "Render documents for printing", DocumentPrintKeys, McpScopes.DocumentsRead,
            Configurable: false, GrantedWith: "get_document_print_data"),

        new("get_onboarding_schema", "Onboarding", "Read permitted import sheets and fields", new[] { "onboarding.import.run" }),
        new("get_company_onboarding_status", "Onboarding", "Check company onboarding progress", new[] { "onboarding.import.run" }),
    });

    public static McpToolAccessDefinition? Find(string name) =>
        All.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal));
}
