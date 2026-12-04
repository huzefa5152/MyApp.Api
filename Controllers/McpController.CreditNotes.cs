using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;

namespace MyApp.Api.Controllers;

/// <summary>
/// A credit note against a filed bill: goods returned, a supply cancelled, a value
/// reduced. Commit goes through <c>InvoiceService.CreateNoteAsync</c>, the screen's own
/// path (<c>POST /api/invoices/notes</c>), so numbering, the one-note-per-bill rule,
/// the filed-row representation, stock and posting are never re-derived here. The
/// note is created UNSUBMITTED; nothing is sent to FBR.
/// </summary>
public partial class McpController
{
    private const int CreditNotesPerHour = 10;

    private static readonly string[] CreditNoteReasons =
    {
        "Return of goods", "Cancellation of supply", "Change in value of supply",
        "Change in amount of tax", "Change in nature of supply", "Others",
    };

    private static void AddCreditNoteTools(List<ExpandedTool> tools)
    {
        tools.Add(new("prepare_credit_note",
            "Prepare a credit note against a bill already filed with FBR, or one excluded from FBR (goods returned, a cancelled supply, a lower value). " +
            "Give lines (the bill's line ids from get_invoice and the quantity returned) for a partial note, or none to reverse the whole bill. " +
            "Refunds are at the bill's own rate. One credit note per bill. Nothing is saved: returns a plan to show the user. Call commit_action only after they approve. " +
            "The note is created unsubmitted; it is never sent to FBR.",
            ExpandedSchema(new
            {
                companyId = new { type = "integer", minimum = 1 },
                invoiceId = new { type = "integer", minimum = 1, description = "The bill's id (not its number): a bill filed with FBR or excluded from it." },
                reason = new { type = "string", @enum = CreditNoteReasons },
                remarks = new { type = "string", maxLength = 250, description = "Required when reason is Others." },
                returnsStock = new { type = "boolean", description = "Whether the goods come back into stock. Default: yes for Return of goods and Cancellation of supply, no otherwise." },
                date = new { type = "string", format = "date", description = "Note date; default today, never before the bill's date." },
                lines = new
                {
                    type = "array",
                    maxItems = 200,
                    items = new
                    {
                        type = "object",
                        additionalProperties = false,
                        required = new[] { "invoiceItemId", "quantity" },
                        properties = new
                        {
                            invoiceItemId = new { type = "integer", minimum = 1 },
                            quantity = new { type = "number", exclusiveMinimum = 0 },
                        },
                    },
                },
                idempotencyKey = IdemKeyProp,
            }, "companyId", "invoiceId", "reason"),
            new[] { "invoices.note.create" }, McpScopes.Bills, Writes: true));
    }

    private async Task<object> PrepareCreditNoteAsync(JsonElement args)
    {
        var agent = await RequireWriterAsync(McpScopes.Bills);
        var companyId = await CompanyArg(args);
        await Need("invoices.note.create");
        var key = IdemKey(args);
        if (await PriorForKeyAsync(agent, key, companyId, McpScopes.Bills) is { } prior) return prior;

        var invoiceId = IntArg(args, "invoiceId") ?? throw new ToolError("invoiceId is required.");
        var bill = invoiceId > 0 ? await _invoices.GetByIdAsync(invoiceId) : null;
        // Another company's bill answers exactly like a missing one.
        if (bill == null || bill.CompanyId != companyId) throw new ToolError("Resource unavailable or access denied.");
        if (bill.DocumentType is 9 or 10) throw new ToolError("A note cannot itself be reversed. Give the original bill.");
        if (bill.IsCancelled) throw new ToolError("This bill is cancelled.");
        if (!MyApp.Api.Models.Invoice.NoteAllowed(bill.FbrStatus, bill.FbrIRN, bill.IsFbrExcluded))
            throw new ToolError("Only a bill filed with FBR or excluded from FBR takes a credit note. Any other bill is edited or voided instead.");
        if (await _context.Invoices.AnyAsync(i => i.OriginalInvoiceId == bill.Id && i.DocumentType == 10 && !i.IsCancelled))
            throw new ToolError($"Bill #{bill.InvoiceNumber} already has a credit note. FBR allows one per bill.");

        var reason = OptText(args, "reason", 60) ?? "";
        var canonical = CreditNoteReasons.FirstOrDefault(r => string.Equals(r, reason, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolError("reason must be one of: " + string.Join(", ", CreditNoteReasons) + ".");
        var remarks = OptText(args, "remarks", 250);
        if (NoteReasonRule.Problem("Credit Note", canonical, remarks) is { } problem) throw new ToolError(problem);
        bool? returnsStock = Has(args, "returnsStock")
            ? args.GetProperty("returnsStock").ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new ToolError("returnsStock must be true or false."),
            }
            : null;
        var date = OptDate(args, "date");

        var byId = bill.Items.ToDictionary(i => i.Id);
        var lines = new List<(int Id, decimal Qty)>();
        if (Has(args, "lines"))
        {
            foreach (var l in args.GetProperty("lines").EnumerateArray())
            {
                var lineId = l.TryGetProperty("invoiceItemId", out var idEl) && idEl.TryGetInt32(out var v) ? v : 0;
                if (!byId.TryGetValue(lineId, out var src)) throw new ToolError($"Line {lineId} is not on bill #{bill.InvoiceNumber}.");
                if (lines.Any(x => x.Id == lineId)) throw new ToolError($"Line {lineId} is given twice.");
                var qty = Dec(l.GetProperty("quantity"), "quantity", 0, src.Quantity, 4, minInclusive: false);
                lines.Add((lineId, qty));
            }
        }

        var shown = lines.Count == 0
            ? bill.Items.Select(i => new { invoiceItemId = i.Id, i.Description, quantity = i.Quantity, i.UOM, i.UnitPrice, value = i.LineTotal })
            : lines.Select(l => new { invoiceItemId = l.Id, byId[l.Id].Description, quantity = l.Qty, byId[l.Id].UOM, byId[l.Id].UnitPrice, value = Math.Round(l.Qty * byId[l.Id].UnitPrice, 2) });
        var value = shown.Sum(s => s.value);
        var stockNote = returnsStock ?? (canonical is "Return of goods" or "Cancellation of supply");
        var payload = new
        {
            invoiceId = bill.Id,
            bill.InvoiceNumber,
            bill.ClientName,
            reason = canonical,
            remarks,
            returnsStock,
            date = date?.ToString("yyyy-MM-dd"),
            lines = lines.Select(l => new { invoiceItemId = l.Id, quantity = l.Qty }).ToList(),
            preview = new { fullReversal = lines.Count == 0, items = shown.ToList(), valueExclTax = value, gstRate = bill.GSTRate, goodsBackInStock = stockNote },
            note = "Refunded at the bill's own rate; the exact tax is worked out by the credit-note screen's rules when committed. Not sent to FBR.",
        };
        var summary = $"Credit note against bill #{bill.InvoiceNumber} (\"{bill.ClientName}\") in company {companyId}: "
            + (lines.Count == 0 ? "the whole bill" : $"{lines.Count} line(s)")
            + $", about {value.ToString("0.00", CultureInfo.InvariantCulture)} before tax, reason \"{canonical}\""
            + (stockNote ? ", goods back in stock" : ", stock unchanged");
        return await StorePlanAsync(agent, "note.credit", companyId, payload, summary, key);
    }

    private async Task<(string Ref, string Summary)> CommitCreditNoteAsync(int companyId, JsonElement p)
    {
        var id = p.GetProperty("invoiceId").GetInt32();
        var bill = await _invoices.GetByIdAsync(id);
        if (bill == null || bill.CompanyId != companyId) throw new KeyNotFoundException("The bill no longer exists.");
        string? S(string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var dto = new CreateNoteDto
        {
            OriginalInvoiceId = id,
            DocumentType = 10,
            Reason = S("reason"),
            Remarks = S("remarks"),
            AffectsStock = p.TryGetProperty("returnsStock", out var rs) && rs.ValueKind is JsonValueKind.True or JsonValueKind.False ? rs.GetBoolean() : null,
            Date = S("date") is { } d ? DateTime.ParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null,
            Lines = p.GetProperty("lines").EnumerateArray()
                .Select(l => new NoteLineDto { InvoiceItemId = l.GetProperty("invoiceItemId").GetInt32(), Quantity = l.GetProperty("quantity").GetDecimal() })
                .ToList(),
        };
        var note = await _invoices.CreateNoteAsync(dto, User.Identity?.Name) ?? throw new KeyNotFoundException("The bill no longer exists.");
        return ($"Invoice:{note.Id}",
            $"Created credit note #{note.InvoiceNumber} (id {note.Id}) against bill #{bill.InvoiceNumber}: {note.Subtotal:0.00} + {note.GSTAmount:0.00} tax = {note.GrandTotal:0.00} PKR. Not submitted to FBR");
    }
}
