using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.Models;

namespace MyApp.Api.Helpers
{
    /// <summary>
    /// An invoice entered BEFORE the sale-by-value watermark (CLAUDE.md 5b-24) took
    /// out the quantity typed on it. This works out, per item, the quantity that
    /// takes out the invoice's AMOUNT instead: the item's value under the walk with
    /// this invoice selling by value, then the stored quantity that lands the
    /// quantity walk on that same value. The invoice, its print and its FBR filing
    /// never change; only the stock movement and the line's StockQuantity do.
    /// Deliberately not bound to one unit of the billed quantity (5b-23): that is
    /// the whole point for these invoices, and only for these.
    /// </summary>
    public static class InvoiceStockByAmount
    {
        public sealed record LinePlan(int InvoiceItemId, decimal Quantity, decimal? StockQuantityNow, decimal StockQuantityAfter);

        public sealed record ItemPlan(
            int ItemTypeId, string ItemTypeName, string? HsCode, int MovementId, decimal Amount,
            decimal StockOutNow, decimal StockOutAfter, decimal ValueNow, decimal ValueAfter, IReadOnlyList<LinePlan> Lines);

        public sealed record Plan(int CompanyId, int InvoiceId, int InvoiceNumber, DateTime InvoiceDate, IReadOnlyList<ItemPlan> Items);

        public sealed class Refused(string message) : Exception(message);

        public static async Task<Plan> PlanAsync(AppDbContext db, int companyId, int invoiceId)
        {
            var inv = await db.Invoices.AsNoTracking().Where(i => i.Id == invoiceId && i.CompanyId == companyId)
                .Select(i => new { i.Id, i.InvoiceNumber, i.Date, i.DocumentType, i.IsCancelled, i.FbrCancelledAt, i.ExternalRef, i.IsDemo })
                .FirstOrDefaultAsync() ?? throw new Refused("No such invoice in this company.");
            if (inv.DocumentType is 9 or 10) throw new Refused("A credit or debit note follows the invoice it adjusts.");
            if (inv.IsCancelled || inv.FbrCancelledAt != null) throw new Refused("This invoice is voided or cancelled at FBR, so it takes nothing out of stock.");
            if (ClientOpeningBalance.IsOpening(inv.ExternalRef)) throw new Refused("An opening balance is not a sale.");
            if (!await StockCostingMethod.IsGdFifoAsync(db, companyId)) throw new Refused("Only a company valued FIFO by GD sells by amount.");
            var co = await db.Companies.AsNoTracking().Where(c => c.Id == companyId)
                .Select(c => new { c.InventoryOverlayEnabled, c.GlLockDate }).FirstAsync();
            if (co.InventoryOverlayEnabled) throw new Refused("A company keeping two books takes its stock from the filed book; this does not apply.");
            if (co.GlLockDate is { } lockDate && inv.Date.Date <= lockDate.Date)
                throw new Refused($"The books are locked up to {lockDate:dd-MM-yyyy}; this invoice is dated {inv.Date:dd-MM-yyyy}.");
            var after = await StockCosting.SaleByValueAfterAsync(db);
            if (after == null || inv.Id > after) throw new Refused("This invoice already takes its amount out of stock.");
            if (await db.Invoices.AnyAsync(n => n.OriginalInvoiceId == inv.Id && !n.IsCancelled))
                throw new Refused("A credit or debit note was raised against this invoice; its returned stock follows the quantity it took. Fix it by hand.");

            var lines = await db.InvoiceItems.AsNoTracking()
                .Where(l => l.InvoiceId == inv.Id && l.ItemTypeId != null && !l.KeepInStock)
                .Select(l => new { l.Id, ItemTypeId = l.ItemTypeId!.Value, l.Quantity, l.StockQuantity, l.LineTotal }).ToListAsync();
            var invMoves = await db.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && m.SourceType == StockMovementSourceType.Invoice && m.SourceId == inv.Id)
                .Select(m => new { m.Id, m.ItemTypeId }).ToListAsync();
            var ids = lines.Select(l => l.ItemTypeId).Distinct().Where(id => invMoves.Any(m => m.ItemTypeId == id)).ToList();
            if (ids.Count == 0) throw new Refused("This invoice took nothing out of stock.");
            if (ids.Any(id => invMoves.Count(m => m.ItemTypeId == id) > 1))
                throw new Refused("An item on this invoice left stock in more than one movement; fix it by hand.");

            var openings = await db.OpeningStockBalances.AsNoTracking()
                .Where(o => o.CompanyId == companyId && ids.Contains(o.ItemTypeId)).GroupBy(o => o.ItemTypeId)
                .Select(g => new
                {
                    ItemTypeId = g.Key,
                    Qty = g.Sum(o => o.Quantity),
                    Value = g.Sum(o => o.ValueExcludingTax),
                    Actual = g.Sum(o => o.ActualCostExcludingTax),
                    Rate = g.Max(o => o.SalesTaxRate)
                })
                .ToDictionaryAsync(x => x.ItemTypeId);
            var moves = await db.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && ids.Contains(m.ItemTypeId)).ToListAsync();
            var names = await db.ItemTypes.AsNoTracking().Where(i => ids.Contains(i.Id))
                .Select(i => new { i.Id, i.Name, i.HSCode }).ToDictionaryAsync(i => i.Id);

            var byQuantity = await StockCosting.LoadAsync(db, companyId, ids);
            var byValue = await StockCosting.LoadAsync(db, companyId, ids);
            var items = new List<ItemPlan>();
            foreach (var id in ids)
            {
                var amount = lines.Where(l => l.ItemTypeId == id).Sum(l => l.LineTotal);
                if (amount <= 0m) continue;
                var move = moves.First(m => m.SourceType == StockMovementSourceType.Invoice && m.SourceId == inv.Id && m.ItemTypeId == id);
                var o = openings.GetValueOrDefault(id);
                var ms = moves.Where(m => m.ItemTypeId == id).ToList();
                decimal Value(StockCosting c) => c.Detailed(id, o?.Qty ?? 0m, o?.Value ?? 0m, o?.Actual ?? 0m, o?.Rate ?? 0m, ms)
                    .Position.ValueExcludingTax;

                var now = move.Quantity;
                var valueNow = Value(byQuantity);
                byValue.SellByValue(id, move.Id, amount);
                var want = Value(byValue);

                // The quantity walk's value falls as the quantity out rises, so bisect.
                decimal At(decimal q) { move.Quantity = q; var v = Value(byQuantity); move.Quantity = now; return v; }
                decimal lo = 0m, hi = Math.Max(now, 1m);
                for (var i = 0; i < 40 && At(hi) > want; i++) hi *= 2m;
                for (var i = 0; i < 100 && hi - lo > 0.00005m; i++)
                {
                    var mid = (lo + hi) / 2m;
                    if (At(mid) > want) lo = mid; else hi = mid;
                }
                var q = Math.Round(hi, 4, MidpointRounding.AwayFromZero);
                var reached = At(q);
                if (q <= 0m || Math.Abs(reached - want) > 1m)
                    throw new Refused($"\"{names.GetValueOrDefault(id)?.Name}\": no quantity takes out exactly this invoice's amount ({want:N2} wanted, {reached:N2} reached). Fix it by hand.");
                if (q == now) continue;

                var its = lines.Where(l => l.ItemTypeId == id).OrderBy(l => l.Id).ToList();
                var billed = its.Sum(l => l.Quantity);
                var left = q;
                var linePlans = new List<LinePlan>();
                for (var i = 0; i < its.Count; i++)
                {
                    var share = i == its.Count - 1 ? left : billed > 0m ? Math.Round(q * its[i].Quantity / billed, 12) : 0m;
                    left -= share;
                    linePlans.Add(new LinePlan(its[i].Id, its[i].Quantity, its[i].StockQuantity, share));
                }
                items.Add(new ItemPlan(id, names.GetValueOrDefault(id)?.Name ?? "", names.GetValueOrDefault(id)?.HSCode,
                    move.Id, amount, now, q, Math.Round(valueNow, 2), Math.Round(reached, 2), linePlans));
            }
            if (items.Count == 0) throw new Refused("This invoice already takes out what its amount buys.");
            return new Plan(companyId, inv.Id, inv.InvoiceNumber, inv.Date, items);
        }

        /// <summary>Re-plans (never trusts an earlier preview), stores the quantities,
        /// re-posts the stock relief from the invoice's date, and audits.</summary>
        public static async Task<Plan> ApplyAsync(AppDbContext db, Services.Interfaces.IPostingService posting,
            Services.Interfaces.IAuditLogService audit, int companyId, int invoiceId, string? userName)
        {
            var plan = await PlanAsync(db, companyId, invoiceId);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                foreach (var item in plan.Items)
                {
                    var move = await db.StockMovements.FirstAsync(m => m.Id == item.MovementId && m.CompanyId == companyId);
                    move.Quantity = item.StockOutAfter;
                    var billed = item.Lines.Sum(l => l.Quantity);
                    move.Notes = $"Bill #{plan.InvoiceNumber} saved ({item.StockOutAfter:0.####} of {billed:0.####} billed: what the amount buys)";
                    foreach (var l in item.Lines)
                        (await db.InvoiceItems.FirstAsync(x => x.Id == l.InvoiceItemId)).StockQuantity = l.StockQuantityAfter;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            await posting.PostInventoryPeriodsAsync(companyId, plan.InvoiceDate);
            await audit.LogAsync(new AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Information",
                UserName = userName,
                HttpMethod = "POST",
                RequestPath = $"mcp:prepare_invoice_stock_by_amount/{invoiceId}",
                StatusCode = 200,
                ExceptionType = "INVOICE_STOCK_BY_AMOUNT",
                Fingerprint = Guid.NewGuid().ToString("N"),
                Message = $"Invoice #{plan.InvoiceNumber} (company {companyId}) now takes out its amount: " +
                          string.Join("; ", plan.Items.Select(i => $"{i.ItemTypeName} {i.StockOutNow:0.####} -> {i.StockOutAfter:0.####}")),
                CompanyId = companyId,
            });
            return plan;
        }
    }
}
