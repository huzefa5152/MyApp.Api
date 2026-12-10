using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.Models;

namespace MyApp.Api.Helpers
{
    /// <summary>
    /// Fixes a hand stock adjustment at the value it moved when it was SAVED
    /// (StockMovement.LockedValueExcludingTax, 2026-12-10). Operators type a
    /// month's invoices in the next month, so the pools under an adjustment keep
    /// changing after it is saved; without the lock each back-dated invoice
    /// re-costed it while the value correction saved beside it stayed put.
    /// </summary>
    public static class AdjustmentValueLock
    {
        /// <summary>One item's costing walk over the movements
        /// <paramref name="include"/> keeps, plus <paramref name="extra"/>.</summary>
        public static async Task<StockValuation.Position> WalkItemAsync(
            AppDbContext db, int companyId, int itemTypeId,
            Func<StockMovement, bool>? include, StockMovement? extra, List<StockValuation.Step>? trace)
        {
            var open = await db.OpeningStockBalances.AsNoTracking()
                .Where(o => o.CompanyId == companyId && o.ItemTypeId == itemTypeId)
                .GroupBy(o => o.ItemTypeId)
                .Select(g => new
                {
                    Qty = g.Sum(o => o.Quantity),
                    Value = g.Sum(o => o.ValueExcludingTax),
                    ActualCost = g.Sum(o => o.ActualCostExcludingTax),
                    Rate = g.Max(o => o.SalesTaxRate),
                }).FirstOrDefaultAsync();
            var moves = await db.StockMovements.AsNoTracking()
                .Where(m => m.CompanyId == companyId && m.ItemTypeId == itemTypeId).ToListAsync();
            if (include != null) moves = moves.Where(include).ToList();
            if (extra != null) moves.Add(extra);
            var costing = await StockCosting.LoadAsync(db, companyId, new[] { itemTypeId });
            return costing.Compute(itemTypeId, open?.Qty ?? 0m, open?.Value ?? 0m, open?.ActualCost ?? 0m,
                open?.Rate ?? 0m, moves, trace);
        }

        /// <summary>
        /// Locks <paramref name="move"/> at what the walk gives it over the
        /// movements that existed when it was saved (lower ids) -- for a
        /// just-saved movement, that is everything. Does not save.
        /// </summary>
        public static async Task LockAsSavedAsync(AppDbContext db, StockMovement move)
        {
            var trace = new List<StockValuation.Step>();
            await WalkItemAsync(db, move.CompanyId, move.ItemTypeId, m => m.Id <= move.Id, null, trace);
            var step = trace.LastOrDefault(s => s.MovementId == move.Id);
            if (step.MovementId != move.Id) return;
            move.LockedValueExcludingTax = Math.Round(step.Amount, 2, MidpointRounding.AwayFromZero);
            move.LockedActualValueExcludingTax =
                Math.Round(step.ActualUnitCost * move.Quantity, 2, MidpointRounding.AwayFromZero);
        }
    }
}
