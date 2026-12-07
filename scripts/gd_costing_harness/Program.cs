using MyApp.Api.Helpers;
using MyApp.Api.Helpers.ExcelImport;
using static MyApp.Api.Helpers.ImportCostingCalculator;

var failures = new List<string>();
var checks = 0;

void Check(string name, decimal actual, decimal expected, decimal tolerance = 0.005m)
{
    checks++;
    if (Math.Abs(actual - expected) > tolerance)
        failures.Add($"{name}: expected {expected}, got {actual}");
}

// Alpha Traders GD KAPW-HC-8876 row 3 — SCREW DRIVER, the reference case.
// Every figure below is read off the client's own workbook.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        AssessedValue: 62490m, CustomsDuty: 0m, Acd: 0m, RegulatoryDuty: 0m,
        Others: 0m, SalesTaxRate: 18m, AstRate: 3m, IncomeTaxRate: 6m,
        AddOnProfit: 0m));

    Check("alpha.cost", r.Cost, 62490m);
    Check("alpha.salesTax", r.SalesTax, 11248.20m);
    Check("alpha.ast", r.Ast, 1874.70m);
    Check("alpha.subtotal", r.Subtotal, 75612.90m);
    Check("alpha.incomeTax", r.IncomeTax, 4536.77m);
    Check("alpha.inputTax", r.InputTax, 13122.90m);
    Check("alpha.sellingValue", r.SellingValue, 72905.00m);
}

// A line carrying every duty — Alpha row 9, so the Cost sum is exercised.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        105665m, 14085m, 2113m, 6340m, 0m, 18m, 3m, 6m, 0m));
    Check("duties.cost", r.Cost, 128203m);
    Check("duties.sellingValue", r.SellingValue, 149570.17m);
}

// Selling value is cost x (1 + ast/st). At 18/3 that is exactly 7/6.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        600000m, 0m, 0m, 0m, 0m, 18m, 3m, 6m, 0m));
    Check("ratio.sellingValue", r.SellingValue, 700000m);
}

// Add-on profit lands on top of the derived value, never inside it.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        600000m, 0m, 0m, 0m, 0m, 18m, 3m, 6m, 50000m));
    Check("addon.sellingValue", r.SellingValue, 750000m);
}

// Others enters the subtotal (and so income tax) but never the selling value:
// selling value derives from input tax, which derives from Cost alone.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        100000m, 0m, 0m, 0m, 5000m, 18m, 3m, 6m, 0m));
    Check("others.subtotal", r.Subtotal, 126000m);
    Check("others.incomeTax", r.IncomeTax, 7560.00m);
    Check("others.sellingValue", r.SellingValue, 116666.67m);
}

// A zero sales-tax rate cannot divide. Selling value falls back to cost plus
// add-on rather than throwing or returning zero.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        100000m, 0m, 0m, 0m, 0m, 0m, 0m, 6m, 2500m));
    Check("zerorate.salesTax", r.SalesTax, 0m);
    Check("zerorate.sellingValue", r.SellingValue, 102500m);
}

// No AST means no uplift: selling value is cost plus add-on.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        100000m, 0m, 0m, 0m, 0m, 18m, 0m, 6m, 0m));
    Check("noast.sellingValue", r.SellingValue, 100000m);
}

// A 25% line — PAK carries these, and the uplift must follow the rate.
{
    var r = ImportCostingCalculator.Compute(new ImportCostingInput(
        100000m, 0m, 0m, 0m, 0m, 25m, 3m, 6m, 0m));
    Check("rate25.sellingValue", r.SellingValue, 112000m);
}

void CheckRate(string name, decimal? actual, decimal? expected)
{
    checks++;
    if (actual is null != expected is null
        || (actual is not null && Math.Abs(actual.Value - expected!.Value) > 0.0001m))
        failures.Add($"{name}: expected {expected?.ToString() ?? "null"}, got {actual?.ToString() ?? "null"}");
}

// PAK writes the rate as a fraction in a numeric cell.
CheckRate("rate.fraction", PercentRate.ToPercent(0.18m, "0.18"), 18m);
CheckRate("rate.fractionAst", PercentRate.ToPercent(0.03m, "0.03"), 3m);

// Alpha and AY write AST as the literal text "3%". CellNumber reads that as
// 0.03, i.e. already a fraction.
CheckRate("rate.percentText", PercentRate.ToPercent(null, "3%"), 3m);
CheckRate("rate.percentText18", PercentRate.ToPercent(null, "18%"), 18m);

// AY writes the income tax rate as the whole number 6, meaning 6%.
CheckRate("rate.whole", PercentRate.ToPercent(6m, "6"), 6m);
CheckRate("rate.whole25", PercentRate.ToPercent(25m, "25"), 25m);

// Zero is a real rate, not a missing one.
CheckRate("rate.zero", PercentRate.ToPercent(0m, "0"), 0m);

// A blank or non-numeric cell has no rate at all.
CheckRate("rate.blank", PercentRate.ToPercent(null, ""), null);
CheckRate("rate.text", PercentRate.ToPercent(null, "n/a"), null);

// Exactly 1 is ambiguous - 1% or 100%. Treated as the fraction, because every
// rate these sheets carry is written as a fraction or a whole number above 1,
// and 100% is a rate that exists while 1% is not one any of them use.
CheckRate("rate.one", PercentRate.ToPercent(1m, "1"), 100m);

void CheckStr(string name, string actual, string expected)
{
    checks++;
    if (actual != expected) failures.Add($"{name}: expected \"{expected}\", got \"{actual}\"");
}
void CheckBool(string name, bool actual, bool expected)
{
    checks++;
    if (actual != expected) failures.Add($"{name}: expected {expected}, got {actual}");
}

// HS codes arrive decorated. Alpha writes "8205.4000:-".
CheckStr("hs.suffix", GdCostingMapping.CleanHsCode("8205.4000:-"), "8205.4000");
CheckStr("hs.plain", GdCostingMapping.CleanHsCode("7018.1000"), "7018.1000");
CheckStr("hs.spaces", GdCostingMapping.CleanHsCode("  9405.1110 "), "9405.1110");
CheckStr("hs.trailingDot", GdCostingMapping.CleanHsCode("8481.1000."), "8481.1000");
CheckStr("hs.null", GdCostingMapping.CleanHsCode(null), "");

// A TOTALS row carries a GD number and a summed cost but no description and no
// selling value. Alpha row 30 holds 18,816,870 - the sum of the 26 lines above
// it - and importing it would double the consignment.
CheckBool("totals.alphaRow30", GdCostingMapping.LooksLikeTotalsRow("", 0m), true);
CheckBool("totals.nullBoth", GdCostingMapping.LooksLikeTotalsRow(null, null), true);

// A real line always has a description. Both halves of the test are required:
// a genuine zero-value line must still import.
CheckBool("totals.zeroValueLine", GdCostingMapping.LooksLikeTotalsRow("SCREW DRIVER", 0m), false);
CheckBool("totals.realLine", GdCostingMapping.LooksLikeTotalsRow("SCREW DRIVER", 72905m), false);

// CHANGED in fix round 1 — this assertion used to be `false`. All three real
// client workbooks label their own totals row with the literal word "Total",
// never a blank description (Alpha row 30; AY rows 33, 59; PAK rows 8, 18,
// 46, 66, 86, 105 — nine rows, checked by hand against the live files, none
// blank). The original `false` here encoded that wrong assumption straight
// from the design spec; this test was the defect, and the nine real rows are
// the evidence.
CheckBool("totals.descOnly", GdCostingMapping.LooksLikeTotalsRow("Total", 0m), true);

// But a genuine product literally named "Total" WITH its own selling value
// is still a real line and must still import — the selling-value half of the
// AND is what protects it, and is why this one stays false.
CheckBool("totals.descWithSellingValue", GdCostingMapping.LooksLikeTotalsRow("Total", 72905m), false);
// A "Total" row that sums every column, selling value included (Pak Trade's
// KAPE-HC-12274 sheet, 2026-10-03): no HS code and no quantity is no goods.
CheckBool("totals.summedRowWithSelling", GdCostingMapping.LooksLikeTotalsRow("Total", 19472227.33m, "", 0m), true);
CheckBool("totals.summedRowGrandTotal", GdCostingMapping.LooksLikeTotalsRow("GRAND TOTAL", 500m, null, 0m), true);
// A real product called "Total" with its own code and quantity still imports.
CheckBool("totals.productNamedTotal", GdCostingMapping.LooksLikeTotalsRow("Total", 72905m, "8481.2000", 10m), false);
CheckBool("totals.productNoCodeButQty", GdCostingMapping.LooksLikeTotalsRow("Total", 72905m, "", 10m), false);
CheckBool("totals.realLineNoCode", GdCostingMapping.LooksLikeTotalsRow("SCREW DRIVER", 72905m, "", 0m), false);

// GD charges (2026-10-05) spread by assessed value; the shares always add up to
// the charge, the last line taking the rounding remainder.
{
    var lines = new List<ImportChargeAllocator.Line> { new(1, 40000m, 4m), new(2, 160000m, 10m) };
    var s = ImportChargeAllocator.Allocate(lines, 10000m);
    Check("charges.byValue.1", s[1], 2000m);
    Check("charges.byValue.2", s[2], 8000m);
    var thirds = ImportChargeAllocator.Allocate(
        new List<ImportChargeAllocator.Line> { new(1, 1m, 1m), new(2, 1m, 1m), new(3, 1m, 1m) }, 100m);
    Check("charges.thirds.1", thirds[1], 33.33m, 0m);
    Check("charges.thirds.last", thirds[3], 33.34m, 0m);
    Check("charges.thirds.sum", thirds.Values.Sum(), 100m, 0m);
    var noValue = ImportChargeAllocator.Allocate(
        new List<ImportChargeAllocator.Line> { new(1, 0m, 3m), new(2, 0m, 1m) }, 400m);
    Check("charges.byQuantity.1", noValue[1], 300m, 0m);
    Check("charges.byQuantity.2", noValue[2], 100m, 0m);
    var none = ImportChargeAllocator.Allocate(lines, 0m);
    Check("charges.zero", none.Values.Sum(), 0m, 0m);
    var nothing = ImportChargeAllocator.Allocate(
        new List<ImportChargeAllocator.Line> { new(1, 0m, 0m), new(2, 0m, 0m) }, 50m);
    Check("charges.noWeights.lastTakesAll", nothing[2], 50m, 0m);
}

// -- Import tax desk (2026-10-05) ----------------------------------------
// GD number parts: read, never guessed.
var gp = GdNumberParts.Parse("KAPE-HC-12274");
CheckStr("gdparts.collectorate", gp.Collectorate ?? "", "KAPE");
CheckStr("gdparts.collectorateName", gp.CollectorateName ?? "", "Karachi Appraisement (East)");
CheckStr("gdparts.typeName", gp.TypeName ?? "", "Home consumption");
var gu = GdNumberParts.Parse("LAPR-IB-55");
CheckStr("gdparts.unknownCodeShownAsItself", gu.Collectorate ?? "", "LAPR");
CheckBool("gdparts.unknownCodeNotNamed", gu.CollectorateName == null && gu.TypeName == null, true);
CheckBool("gdparts.notAGdNumber", GdNumberParts.Parse("Opening stock").Collectorate == null, true);

// The worksheet: 90% cap, carry forward month to month, payable never negative.
{
    var m = new List<InputTaxWorksheet.MonthFigures>
    {
        new(new DateTime(2026, 7, 1), 0m, 500m, 80m, 20m, 0m),       // imports, no sales: all carried
        new(new DateTime(2026, 8, 1), 1000m, 0m, 0m, 0m, 100m),      // 600 brought forward + 100: under the 900 cap
        new(new DateTime(2026, 9, 1), 100m, 0m, 0m, 0m, 0m),         // cap 90
        new(new DateTime(2026, 10, 1), -50m, 0m, 0m, 0m, 0m),        // credit notes exceed bills
    };
    var w = InputTaxWorksheet.Build(m, Array.Empty<InputTaxWorksheet.GdTax>(), 90m, 6, new DateTime(2026, 10, 1));
    Check("itw.jul.carried", w.Months[0].CarriedForward, 600m);
    Check("itw.jul.admissible", w.Months[0].Admissible, 0m);
    Check("itw.aug.available", w.Months[1].Available, 700m);
    Check("itw.aug.admissible", w.Months[1].Admissible, 700m);
    Check("itw.aug.payable", w.Months[1].Payable, 300m);
    CheckBool("itw.aug.capNotApplied", w.Months[1].CapApplied, false);
    var m2 = new List<InputTaxWorksheet.MonthFigures>
    {
        new(new DateTime(2026, 8, 1), 1000m, 1500m, 0m, 0m, 0m),
        new(new DateTime(2026, 9, 1), 100m, 0m, 0m, 0m, 0m),
        new(new DateTime(2026, 10, 1), -50m, 0m, 0m, 0m, 0m),
    };
    var w2 = InputTaxWorksheet.Build(m2, Array.Empty<InputTaxWorksheet.GdTax>(), 90m, 6, new DateTime(2026, 10, 1));
    Check("itw.cap.admissible", w2.Months[0].Admissible, 900m);
    Check("itw.cap.payable", w2.Months[0].Payable, 100m);
    Check("itw.cap.carried", w2.Months[0].CarriedForward, 600m);
    CheckBool("itw.cap.applied", w2.Months[0].CapApplied, true);
    Check("itw.next.broughtForward", w2.Months[1].BroughtForward, 600m);
    Check("itw.next.admissible", w2.Months[1].Admissible, 90m);
    Check("itw.next.carried", w2.Months[1].CarriedForward, 510m);
    Check("itw.negativeOutput.admissible", w2.Months[2].Admissible, 0m);
    Check("itw.negativeOutput.payable", w2.Months[2].Payable, 0m);
    Check("itw.negativeOutput.carriedKept", w2.Months[2].CarriedForward, 510m);

    // The claim window: 6 periods after the GD's month.
    var gds = new[]
    {
        new InputTaxWorksheet.GdTax("G-OLD", new DateTime(2026, 2, 10), null, "old", "8481.1000", 100m, 0m, 0m),
        new InputTaxWorksheet.GdTax("G-OPEN", new DateTime(2026, 8, 3), null, "open", "8481.1000", 50m, 10m, 0m),
        new InputTaxWorksheet.GdTax("G-LATE", new DateTime(2026, 1, 5), new DateTime(2026, 9, 1), "late", null, 30m, 0m, 0m),
        new InputTaxWorksheet.GdTax("G-OK", new DateTime(2026, 9, 5), new DateTime(2026, 9, 1), "ok", null, 30m, 0m, 0m),
        new InputTaxWorksheet.GdTax("G-NOTAX", new DateTime(2025, 1, 5), null, "none", null, 0m, 0m, 0m),
    };
    var w3 = InputTaxWorksheet.Build(new List<InputTaxWorksheet.MonthFigures>(), gds, 90m, 6, new DateTime(2026, 10, 1));
    var byGd = w3.TimeLimit.ToDictionary(t => t.GdNumber);
    CheckBool("itw.limit.lapsed", byGd.TryGetValue("G-OLD", out var o1) && o1.Status == InputTaxWorksheet.TimeLimitStatus.Lapsed, true);
    CheckBool("itw.limit.lapsedClaimBy", o1?.ClaimBy == new DateTime(2026, 8, 1), true);
    CheckBool("itw.limit.open", byGd.TryGetValue("G-OPEN", out var o2) && o2.Status == InputTaxWorksheet.TimeLimitStatus.Open
        && o2.ClaimBy == new DateTime(2027, 2, 1) && o2.InputTax == 60m, true);
    CheckBool("itw.limit.claimedLate", byGd.TryGetValue("G-LATE", out var o3) && o3.Status == InputTaxWorksheet.TimeLimitStatus.ClaimedLate, true);
    CheckBool("itw.limit.claimedInTimeNotListed", byGd.ContainsKey("G-OK"), false);
    CheckBool("itw.limit.noTaxNotListed", byGd.ContainsKey("G-NOTAX"), false);
    CheckBool("itw.limit.lapsedListedFirst", w3.TimeLimit[0].Status == InputTaxWorksheet.TimeLimitStatus.Lapsed, true);
}

// A mapping with no GD number column cannot drive an import.
{
    checks++;
    try
    {
        GdCostingMapping.Parse("{\"columns\":{\"description\":3,\"quantity\":4}}");
        failures.Add("parse.noGd: expected a rejection, got none");
    }
    catch (InvalidOperationException) { /* expected */ }
}

// Valid JSON round-trips.
{
    var m = GdCostingMapping.Parse(
        "{\"headerRow\":1,\"firstDataRow\":3,\"columns\":{\"gdNumber\":1,\"gdDate\":2," +
        "\"description\":3,\"quantity\":4,\"unit\":5,\"hsCode\":6,\"assessedValue\":7," +
        "\"customsDuty\":8,\"acd\":9,\"regulatoryDuty\":10,\"salesTaxRate\":12," +
        "\"astRate\":14,\"others\":16,\"incomeTaxRate\":19,\"addOnProfit\":22,\"sellingValue\":23}}");
    Check("parse.firstDataRow", m.FirstDataRow, 3m);
    Check("parse.sellingValue", m.Columns.SellingValue ?? 0, 23m);
}

// Resolve: THE SWAP (rule 2). The mapping's defaults have Description and
// Quantity genuinely crossed relative to what the heading row says, so a
// one-at-a-time apply (move the first field, find the second one's target
// column already occupied, decline) cannot produce the right answer for
// both. Only resolve-all-first-then-apply gets both fields to move.
{
    var wb = new FakeWorkbook();
    wb.Set(0, 1, 3, "Quantity");
    wb.Set(0, 1, 4, "Description");
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        Columns = new GdCostingMapping.GdCostingColumns { Description = 3, Quantity = 4 },
        HeaderAliases = new Dictionary<string, List<string>>
        {
            ["description"] = new List<string> { "Description" },
            ["quantity"] = new List<string> { "Quantity" },
        },
    };
    var notes = new List<string>();
    var resolved = mapping.Resolve(wb, 0, notes);
    Check("resolve.swap.description", resolved.Description, 4);
    Check("resolve.swap.quantity", resolved.Quantity, 3);
    CheckBool("resolve.swap.notes", notes.Count >= 2, true);
}

// Resolve: MANY HITS (rule 3). The same heading text sits on two columns, so
// the mapped number is left alone and a note explains why.
{
    var wb = new FakeWorkbook();
    wb.Set(0, 1, 10, "Rate");
    wb.Set(0, 1, 11, "Rate");
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        Columns = new GdCostingMapping.GdCostingColumns { Unit = 5 },
        HeaderAliases = new Dictionary<string, List<string>> { ["unit"] = new List<string> { "Rate" } },
    };
    var notes = new List<string>();
    var resolved = mapping.Resolve(wb, 0, notes);
    Check("resolve.manyHits.unchanged", resolved.Unit ?? 0, 5);
    CheckBool("resolve.manyHits.notes", notes.Count >= 1, true);
}

// Resolve: COLLISION (rule 4). Two different fields' aliases both resolve to
// the one column "Misc" names, so the aliases are wrong, not the sheet --
// both are dropped and each keeps its own mapped number.
{
    var wb = new FakeWorkbook();
    wb.Set(0, 1, 20, "Misc");
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        Columns = new GdCostingMapping.GdCostingColumns { Acd = 8, Others = 9 },
        HeaderAliases = new Dictionary<string, List<string>>
        {
            ["acd"] = new List<string> { "Misc" },
            ["others"] = new List<string> { "Misc" },
        },
    };
    var notes = new List<string>();
    var resolved = mapping.Resolve(wb, 0, notes);
    Check("resolve.collision.acd", resolved.Acd ?? 0, 8);
    Check("resolve.collision.others", resolved.Others ?? 0, 9);
    CheckBool("resolve.collision.notes", notes.Count >= 1, true);
}

// Resolve: ZERO HITS. An alias matching no heading leaves the mapped number
// alone. Unlike the many-hits case, this path adds no note, so none is
// asserted here.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        Columns = new GdCostingMapping.GdCostingColumns { HsCode = 6 },
        HeaderAliases = new Dictionary<string, List<string>> { ["hsCode"] = new List<string> { "NoSuchHeading" } },
    };
    var notes = new List<string>();
    var resolved = mapping.Resolve(wb, 0, notes);
    Check("resolve.zeroHits.unchanged", resolved.HsCode, 6);
}

// ── GdCostingSheetReader.Read: CI-exercised synthetic coverage ─────────────
//
// The three real-file runs below (behind --file) are what actually caught
// the totals-row defect this fix round corrects, but they run against
// workbooks that exist on one machine's Downloads folder, not in CI. These
// nine cases pin the same behaviours with a FakeWorkbook so a future edit to
// the blank-streak handling, the firstRow clamp or the override tolerance
// fails an ordinary `dotnet run` rather than passing silently until someone
// next has the real files to hand.
//
// All nine share one column layout: gdNumber=1, description=2, hsCode=3,
// quantity=4, assessedValue=5, sellingValue=6 (plus rate columns 7/8/9 only
// where a test's own arithmetic needs them). HeaderAliases is empty in every
// mapping so Resolve returns the mapped columns unchanged — alias resolution
// itself is already covered by the resolve.* cases above.

// 1. A NORMAL LINE, reusing the Alpha row-3 reference numbers (the same ones
// "alpha.sellingValue" above already proves correct), so the expected
// selling value is a known constant rather than re-derived here.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5,
            SalesTaxRate = 7, AstRate = 8, IncomeTaxRate = 9, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "KAPW-HC-8876");
    wb.Set(0, 3, 2, "SCREW DRIVER");
    wb.Set(0, 3, 3, "8205.4000:-");
    wb.Set(0, 3, 4, "100");
    wb.Set(0, 3, 5, "62490");
    wb.Set(0, 3, 7, "0.18");
    wb.Set(0, 3, 8, "3%");
    wb.Set(0, 3, 9, "0.06");
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.normalLine.count", result.Rows.Count == 1, true);
    var row0 = result.Rows.Count > 0 ? result.Rows[0] : null;
    Check("read.normalLine.selling", row0?.Computed.SellingValue ?? -1m, 72905.00m);
    CheckStr("read.normalLine.hsCode", row0?.HsCode ?? "<missing>", "8205.4000");
    Check("read.normalLine.quantity", row0?.Quantity ?? -1m, 100m);
    CheckBool("read.normalLine.noSheetSelling", row0 != null && row0.SheetSellingValue is null, true);
    CheckBool("read.normalLine.noWarnings", result.Warnings.Count == 0, true);
}

// 2. A row labelled "Total" (GdCostingMapping's totals vocabulary) with no
// selling value is skipped, and the warning names the LABEL rather than
// falsely claiming the row had no description.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-1");
    wb.Set(0, 3, 2, "Total");
    wb.Set(0, 3, 3, "1234.5678");
    wb.Set(0, 3, 5, "50000");
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.totalsLabel.skipped", result.Rows.Count == 0, true);
    CheckBool("read.totalsLabel.warned",
        result.Warnings.Any(w => w.Contains("labelled \"Total\"")), true);
}

// 3. A genuinely blank-description row with no selling value is skipped too,
// and keeps the original wording — that half of the check is what fired.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-2");
    // Description (column 2) deliberately left unset — blank.
    wb.Set(0, 3, 3, "1234.5678");
    wb.Set(0, 3, 5, "50000");
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.blankDescription.skipped", result.Rows.Count == 0, true);
    CheckBool("read.blankDescription.warned",
        result.Warnings.Any(w => w.Contains("no description, no selling value")), true);
}

// 4. A genuine product literally named "Total" WITH its own selling value is
// still a real line and must still be imported.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-3");
    wb.Set(0, 3, 2, "Total");
    wb.Set(0, 3, 3, "1234.5678");
    wb.Set(0, 3, 4, "10");
    wb.Set(0, 3, 5, "1000");
    wb.Set(0, 3, 6, "1000"); // matches the computed value exactly — no override either
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.totalsLabelWithSelling.kept", result.Rows.Count == 1, true);
    CheckBool("read.totalsLabelWithSelling.noWarnings", result.Warnings.Count == 0, true);
}

// 5. The sheet's stated selling value wins, with a warning, when it disagrees
// with the computed one by more than a paisa.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-4");
    wb.Set(0, 3, 2, "WIDGET");
    wb.Set(0, 3, 3, "1234.5678");
    wb.Set(0, 3, 4, "10");
    wb.Set(0, 3, 5, "1000");
    wb.Set(0, 3, 6, "1000.05"); // 0.05 away from the computed 1000.00
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.overrideBeyondTolerance.kept", result.Rows.Count == 1, true);
    var row0 = result.Rows.Count > 0 ? result.Rows[0] : null;
    Check("read.overrideBeyondTolerance.sheetValue", row0?.SheetSellingValue ?? -1m, 1000.05m);
    CheckBool("read.overrideBeyondTolerance.warned",
        result.Warnings.Any(w => w.Contains("sheet states a selling value")), true);
}

// 6. A difference of half a paisa or less is a rounding artefact, not an
// override — no warning.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-5");
    wb.Set(0, 3, 2, "WIDGET");
    wb.Set(0, 3, 3, "1234.5678");
    wb.Set(0, 3, 4, "10");
    wb.Set(0, 3, 5, "1000");
    wb.Set(0, 3, 6, "1000.005"); // within the 0.01 tolerance
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.overrideWithinTolerance.kept", result.Rows.Count == 1, true);
    CheckBool("read.overrideWithinTolerance.noWarning", result.Warnings.Count == 0, true);
}

// 7. A kept row with a blank HS code is imported anyway, but named in a
// warning — "not yet classified" is a real, ordinary state elsewhere in this
// system (CLAUDE.md 5b-2), not a reason to drop the line.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-6");
    wb.Set(0, 3, 2, "WIDGET");
    // HS code (column 3) deliberately left unset — blank.
    wb.Set(0, 3, 4, "10");
    wb.Set(0, 3, 5, "1000");
    wb.Set(0, 3, 6, "1000");
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.blankHsCode.kept", result.Rows.Count == 1, true);
    var row0 = result.Rows.Count > 0 ? result.Rows[0] : null;
    CheckStr("read.blankHsCode.hsCode", row0?.HsCode ?? "<missing>", "");
    CheckBool("read.blankHsCode.warned", result.Warnings.Any(w => w.Contains("no HS code")), true);
}

// 8. FirstDataRow at or before HeaderRow is clamped to HeaderRow + 1, so a
// row sitting where the mapping's own header lives is never read as data.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 2,
        FirstDataRow = 1, // at/before HeaderRow, deliberately wrong
        BlankRowsEndData = 5,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    // Row 2 (the header row) looks exactly like a data row, so reading it
    // would silently import the heading itself as a line.
    wb.Set(0, 2, 1, "GD-HEADING");
    wb.Set(0, 2, 2, "Description");
    wb.Set(0, 2, 5, "1");
    // The genuine line sits at row 3 — HeaderRow + 1.
    wb.Set(0, 3, 1, "GD-7");
    wb.Set(0, 3, 2, "WIDGET");
    wb.Set(0, 3, 5, "1000");
    wb.SetLastRow(0, 3);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.firstRowClamp.onlyOneLine", result.Rows.Count == 1, true);
    var row0 = result.Rows.Count > 0 ? result.Rows[0] : null;
    Check("read.firstRowClamp.sourceRow", row0?.SourceRow ?? -1, 3);
}

// 9. Enough consecutive blank-GD rows end the scan before the sheet's own
// last row, even when more GD-numbered rows exist further down.
{
    var wb = new FakeWorkbook();
    var mapping = new GdCostingMapping
    {
        HeaderRow = 1,
        FirstDataRow = 3,
        BlankRowsEndData = 2,
        Columns = new GdCostingMapping.GdCostingColumns
        {
            GdNumber = 1, Description = 2, HsCode = 3, Quantity = 4, AssessedValue = 5, SellingValue = 6,
        },
        HeaderAliases = new Dictionary<string, List<string>>(),
    };
    wb.Set(0, 3, 1, "GD-8");
    wb.Set(0, 3, 2, "WIDGET");
    wb.Set(0, 3, 5, "1000");
    // Rows 4 and 5 are entirely blank — two consecutive, meeting
    // BlankRowsEndData — so the scan must stop there.
    // Row 6 looks like a genuine line but must never be reached.
    wb.Set(0, 6, 1, "GD-9");
    wb.Set(0, 6, 2, "SHOULD NOT BE READ");
    wb.Set(0, 6, 5, "2000");
    wb.SetLastRow(0, 10);

    var result = GdCostingSheetReader.Read(wb, 0, mapping);
    CheckBool("read.blankStreak.stopsEarly", result.Rows.Count == 1, true);
    var row0 = result.Rows.Count > 0 ? result.Rows[0] : null;
    Check("read.blankStreak.sourceRow", row0?.SourceRow ?? -1, 3);
}

// 11. GdLineRules — what makes a line complete (2026-09-25). One rule per
// field, each tested on both sides of its bound, so a rule that silently
// stopped firing shows up here and not as stock that came in unbillable.
{
    var today = new DateTime(2026, 9, 25);
    GdLineRules.Line Good() => new(
        GdNumber: "KAPW-HC-8876", GdDate: new DateTime(2026, 9, 1), Description: "SCREW DRIVER",
        HsCode: "8205.4000", Quantity: 10m, Unit: "Pcs", AssessedValue: 62490m, CustomsDuty: 0m,
        Acd: 0m, RegulatoryDuty: 0m, Others: 0m, AddOnProfit: 0m, SalesTaxRate: 18m, AstRate: 3m,
        IncomeTaxRate: 6m, SellingValue: null);
    string Fields(GdLineRules.Line l) =>
        string.Join(",", GdLineRules.Check(l, today).Select(p => p.Field));

    CheckStr("rules.complete.noProblems", Fields(Good()), "");
    CheckStr("rules.hsCode.paddedCleans", Fields(Good() with { HsCode = "  8205.4000 " }), "");

    CheckStr("rules.gdNumber.blank", Fields(Good() with { GdNumber = "  " }), GdLineRules.Fields.GdNumber);
    CheckStr("rules.gdDate.missing", Fields(Good() with { GdDate = null }), GdLineRules.Fields.GdDate);
    CheckStr("rules.gdDate.before2000", Fields(Good() with { GdDate = new DateTime(1999, 12, 31) }), GdLineRules.Fields.GdDate);
    CheckStr("rules.gdDate.first2000", Fields(Good() with { GdDate = new DateTime(2000, 1, 1) }), "");
    CheckStr("rules.gdDate.tomorrowAllowed", Fields(Good() with { GdDate = today.AddDays(1) }), "");
    CheckStr("rules.gdDate.dayAfterTomorrow", Fields(Good() with { GdDate = today.AddDays(2) }), GdLineRules.Fields.GdDate);
    CheckStr("rules.description.blank", Fields(Good() with { Description = "" }), GdLineRules.Fields.Description);
    CheckStr("rules.hsCode.blank", Fields(Good() with { HsCode = null }), GdLineRules.Fields.HsCode);
    CheckStr("rules.hsCode.punctuationOnly", Fields(Good() with { HsCode = " - " }), GdLineRules.Fields.HsCode);
    CheckStr("rules.quantity.zero", Fields(Good() with { Quantity = 0m }), GdLineRules.Fields.Quantity);
    CheckStr("rules.quantity.negative", Fields(Good() with { Quantity = -1m }), GdLineRules.Fields.Quantity);
    CheckStr("rules.quantity.fraction", Fields(Good() with { Quantity = 0.5m }), "");
    CheckStr("rules.unit.blank", Fields(Good() with { Unit = " " }), GdLineRules.Fields.Unit);
    CheckStr("rules.assessed.zero", Fields(Good() with { AssessedValue = 0m }), GdLineRules.Fields.AssessedValue);
    CheckStr("rules.assessed.penny", Fields(Good() with { AssessedValue = 0.01m }), "");
    CheckStr("rules.duty.negative", Fields(Good() with { RegulatoryDuty = -5m }), GdLineRules.Fields.Amounts);
    CheckStr("rules.addOn.negative", Fields(Good() with { AddOnProfit = -1m }), GdLineRules.Fields.Amounts);
    CheckStr("rules.rate.hundred", Fields(Good() with { IncomeTaxRate = 100m }), GdLineRules.Fields.Rates);
    CheckStr("rules.rate.negative", Fields(Good() with { AstRate = -1m }), GdLineRules.Fields.Rates);
    CheckStr("rules.rate.justUnderHundred", Fields(Good() with { SalesTaxRate = 99.99m }), "");
    CheckStr("rules.rate.zeroExempt", Fields(Good() with { SalesTaxRate = 0m }), "");
    CheckStr("rules.selling.negative", Fields(Good() with { SellingValue = -1m }), GdLineRules.Fields.SellingValue);
    CheckStr("rules.selling.zeroAllowed", Fields(Good() with { SellingValue = 0m }), "");

    // Several at once are ALL reported, in form order -- one message at a time
    // is how an operator fixes one thing and meets the next.
    CheckStr("rules.many.allReported",
        Fields(Good() with { GdDate = null, Unit = null, AssessedValue = 0m }),
        string.Join(",", GdLineRules.Fields.GdDate, GdLineRules.Fields.Unit, GdLineRules.Fields.AssessedValue));
    CheckStr("rules.message.unit",
        GdLineRules.Check(Good() with { Unit = null }, today).Select(p => p.Message).FirstOrDefault() ?? "",
        "Enter the unit (Pcs, Kg, ...).");
}

// ProductNameMatch (2026-12-08): the same goods worded differently stay on the
// item; a different product under the same HS code becomes a new item. Pairs
// taken from real New Arrivals lines and the items they had been added to.
foreach (var (a, b, same) in new[]
{
    ("INDUSTRIAL RUBBER CONVEYOR BELT", "ASSORTED CONVEYOR BELT", true),
    ("HAIR STRAIGHTENER PARTS", "HAIR STRAIGHTNER PARTS", true),
    ("GLASS CHATONS / GLASS BEADS", "GLASS CHATTON", true),
    ("STAINLESS STEEL VACUUM BOTTLE", "S.S Vaccum Bottle", true),
    ("KNEE PADS M/O TEXTILE MATERIAL", "KNEE PAD", true),
    ("HAIR STRAIGHTENER/DRYER PARTS", "HAIR STRAIGHTNER PARTS", true),
    ("Hand Sewing Needle", "HAND SEWING NEEDLES", true),
    ("ROTARY SELECTOR SWITCH", "VOLTAGE RECTIFIER", false),
    ("EAR MUFFS", "RECHARGEABLE SMART WARM PALACE BELT", false),
    ("BRASS BALL VALVE", "GATE VALVE", false),
    ("EYEBROW REMOVER PARTS", "HAIR STRAIGHTNER PARTS", false),
    ("TT5 KNITTING MACHINE BELT", "RUBBER V-BELT OF ASSORTED PART", false),
    ("", "ANYTHING", false),
})
    CheckBool($"names.{(same ? "same" : "other")}.{a}", ProductNameMatch.SameProduct(a, b), same);
// "M/O" is "made of", not a word; "CAP" and "CUP" are not one slip apart (too short).
CheckBool("names.madeOfIgnored", ProductNameMatch.Similarity("PLASTIC CAP M/O PP", "PLASTIC CAP") >= 0.5, true);
CheckBool("names.shortWordsExact", ProductNameMatch.SameProduct("CAP", "CUP"), false);
// The split tool's grouping: same product, any wording, one group; blank = -1.
CheckStr("names.group", string.Join(",", ProductNameMatch.Group(new[]
    { "BALL VALVE", "GATE VALVE", "SS BALL VALVE", null, "BALL VALVES M/O IRON & STEEL", "GATE VALVES" })),
    "0,1,0,-1,0,1");
CheckBool("names.vBeltIsNotAnyBelt", ProductNameMatch.SameProduct("INDUSTRIAL RUBBER V-BELT", "INDUSTRIAL RUBBER CONVEYOR BELT"), false);
CheckBool("names.vBeltSpelling", ProductNameMatch.SameProduct("RUBBER V BELT", "RUBBER V-BELTS"), true);
// Invoice entry: does the description fit the item it was put on, or another?
var belts = new Dictionary<int, List<string>>
{
    [1] = new() { "INDUSTRIAL RUBBER V-BELT", "RUBBER V-BELTS" },
    [2] = new() { "INDUSTRIAL RUBBER TRANSMISSION CONVEYOR BELT" },
    [3] = new() { "BALL VALVE" },
};
CheckStr("names.bestItem.fits", ProductNameMatch.BestItem("V-BELTS RUBBER", 1, belts).ToString(), "(True, , )");
CheckStr("names.bestItem.other", ProductNameMatch.BestItem("RUBBER CONVEYOR BELT", 1, belts).BetterItemId?.ToString() ?? "null", "2");
CheckStr("names.bestItem.unknown", ProductNameMatch.BestItem("PACKING CHARGES", 1, belts).ToString(), "(False, , )");
CheckStr("names.bestItem.blank", ProductNameMatch.BestItem(" ", 1, belts).ToString(), "(True, , )");

// Optional: run a REAL client workbook through the shipped layout.
//   dotnet run -c Release -- --file "C:\path\Alpha Trader Costing.xlsx" --expect-lines 26 --expect-cost 18816870 --expect-selling 21940496.99
// The workbooks are client data and are never committed. Without --file the
// harness runs its synthetic cases only, which is what CI does.
var fileArg = Array.IndexOf(args, "--file");
if (fileArg >= 0 && fileArg + 1 < args.Length)
{
    var path = args[fileArg + 1];
    decimal Expect(string flag)
    {
        var i = Array.IndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length ? decimal.Parse(args[i + 1]) : -1m;
    }

    using var stream = File.OpenRead(path);
    using var wb = WorkbookReaderFactory.Open(stream, Path.GetExtension(path));
    var mapping = GdCostingMapping.Parse(GdCostingLayout.MappingJson);
    var result = GdCostingSheetReader.Read(wb, 0, mapping);

    Console.WriteLine($"  {Path.GetFileName(path)}: {result.Rows.Count} lines, {result.Warnings.Count} warnings");
    foreach (var w in result.Warnings.Take(10)) Console.WriteLine("    " + w);

    var expLines = Expect("--expect-lines");
    if (expLines >= 0) Check("file.lines", result.Rows.Count, expLines);

    var expCost = Expect("--expect-cost");
    if (expCost >= 0) Check("file.cost", result.Rows.Sum(r => r.Computed.Cost), expCost, 1m);

    var expSelling = Expect("--expect-selling");
    if (expSelling >= 0)
        Check("file.selling", result.Rows.Sum(r => r.SheetSellingValue ?? r.Computed.SellingValue), expSelling, 1m);
}

Console.WriteLine($"{checks} checks, {failures.Count} failed");
foreach (var f in failures) Console.WriteLine("  FAIL " + f);
if (failures.Count > 0) return 1;
Console.WriteLine("GD COSTING HARNESS PASSED");
return 0;
