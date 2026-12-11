using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;

namespace MyApp.Api.Helpers
{
    /// <summary>
    /// The goods each of a company's items holds, by name, for
    /// <see cref="ProductNameMatch.BestItem"/>: the item's own name plus the
    /// product names on its lots and GD lines. A restated item (a reconcile or
    /// a split) holds its LATEST restatement's lines plus what arrived after;
    /// its older lots and GD lines may name goods since moved to another item.
    /// One definition for the invoice forms' line check and the month watch.
    /// </summary>
    public static class ItemGoods
    {
        public sealed record Item(int Id, string Name, string? HsCode);

        public static async Task<(Dictionary<int, List<string>> ByItem, Dictionary<int, Item> Items)> LoadAsync(
            AppDbContext db, int companyId, IEnumerable<int>? alsoItemIds = null)
        {
            var lots = await db.OpeningStockLots.AsNoTracking()
                .Where(l => l.OpeningStockBalance.CompanyId == companyId && l.ItemNameOnSheet != null)
                .Select(l => new { l.OpeningStockBalance.ItemTypeId, Name = l.ItemNameOnSheet! })
                .ToListAsync();
            var gdLines = await db.ImportConsignmentLines.AsNoTracking()
                .Where(l => l.ImportConsignment.CompanyId == companyId && l.ItemTypeId != null)
                .Select(l => new { ItemTypeId = l.ItemTypeId!.Value, Name = l.DescriptionOnSheet, l.StockMovementId })
                .ToListAsync();
            var latest = await db.StockRestatementLines.AsNoTracking()
                .Where(l => l.CompanyId == companyId)
                .GroupBy(l => l.ItemTypeId)
                .Select(g => new { ItemTypeId = g.Key, MovementId = g.Max(x => x.StockMovementId) })
                .ToDictionaryAsync(x => x.ItemTypeId, x => x.MovementId);
            var restated = await db.StockRestatementLines.AsNoTracking()
                .Where(l => l.CompanyId == companyId && l.Description != null
                    && l.StockMovementId == db.StockRestatementLines
                        .Where(x => x.CompanyId == companyId && x.ItemTypeId == l.ItemTypeId).Max(x => x.StockMovementId))
                .Select(l => new { l.ItemTypeId, Name = l.Description! })
                .ToListAsync();
            var pairs = lots.Where(l => !latest.ContainsKey(l.ItemTypeId)).Select(l => (l.ItemTypeId, l.Name))
                .Concat(gdLines.Where(l => !latest.TryGetValue(l.ItemTypeId, out var m) || l.StockMovementId > m)
                    .Select(l => (l.ItemTypeId, l.Name)))
                .Concat(restated.Select(l => (l.ItemTypeId, l.Name)))
                .ToList();
            var ids = pairs.Select(p => p.ItemTypeId).Concat(alsoItemIds ?? Enumerable.Empty<int>()).Distinct().ToList();
            var catalog = await db.ItemTypes.AsNoTracking().Where(i => ids.Contains(i.Id))
                .Select(i => new { i.Id, i.Name, i.HSCode }).ToListAsync();
            var own = await CompanyItemNames.ForCompanyAsync(db, companyId, ids);
            var items = catalog.ToDictionary(i => i.Id, i => new Item(i.Id, CompanyItemNames.Pick(own, i.Id, i.Name), i.HSCode));
            var byItem = pairs.Concat(items.Values.Select(i => (i.Id, i.Name)))
                .Where(p => !string.IsNullOrWhiteSpace(p.Item2))
                .GroupBy(p => p.Item1)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Item2.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            return (byItem, items);
        }
    }
}
