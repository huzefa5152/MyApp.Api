using Microsoft.EntityFrameworkCore;
using MyApp.Api.Models;

namespace MyApp.Api.Data
{
    /// <summary>
    /// Idempotent runtime seeder for the further-tax merge fields on the Bill and
    /// Tax Invoice print templates. Further tax is already INSIDE the grand total,
    /// so a template shows it as a component, never as something added after it.
    /// The rate uses {{fmtQty}}, not {{fmt}}, which would round a fractional rate.
    /// Seeded at runtime because the HasData ids collide with operator-made rows.
    /// </summary>
    public static class FurtherTaxMergeFieldSeeder
    {
        public static async Task SeedAsync(AppDbContext db)
        {
            var defs = new[] { "Bill", "TaxInvoice" }.SelectMany(type => new[]
            {
                new MergeField { TemplateType = type, FieldExpression = "{{fmtQty furtherTaxRate}}",
                    Label = "Further Tax % (keeps decimals)", Category = "Totals", SortOrder = 45 },
                new MergeField { TemplateType = type, FieldExpression = "{{fmtDec furtherTaxAmount}}",
                    Label = "Further Tax amount (already inside the grand total)", Category = "Totals", SortOrder = 46 },
                new MergeField { TemplateType = type, FieldExpression = "{{fmt furtherTaxAmount}}",
                    Label = "Further Tax amount (whole rupees)", Category = "Totals", SortOrder = 47 },
                new MergeField { TemplateType = type, FieldExpression = "{{#if furtherTaxAmount}}",
                    Label = "If: Has Further Tax", Category = "Conditionals", SortOrder = 62 },
            }).ToList();

            var wanted = defs.Select(d => d.FieldExpression).Distinct().ToList();
            var have = (await db.MergeFields.Where(m => wanted.Contains(m.FieldExpression))
                    .Select(m => new { m.TemplateType, m.FieldExpression }).ToListAsync())
                .Select(e => $"{e.TemplateType}|{e.FieldExpression}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var missing = defs.Where(d => !have.Contains($"{d.TemplateType}|{d.FieldExpression}")).ToList();
            if (missing.Count == 0) return;
            db.MergeFields.AddRange(missing);
            await db.SaveChangesAsync();
        }
    }
}
