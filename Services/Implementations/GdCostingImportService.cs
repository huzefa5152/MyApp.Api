using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Helpers.ExcelImport;
using MyApp.Api.Models;
using MyApp.Api.Models.Accounting;
using MyApp.Api.Services.Interfaces;

namespace MyApp.Api.Services.Implementations
{
    /// <inheritdoc cref="IGdCostingImportService"/>
    public class GdCostingImportService : IGdCostingImportService
    {
        private readonly AppDbContext _db;
        private readonly IAccountService _accounts;
        private readonly ISpreadsheetImportService _imports;
        private readonly IPostingService _posting;
        private readonly IStockCostAuditService _costAudit;
        private readonly StockRestatementService _restatements;
        private readonly ILogger<GdCostingImportService> _logger;

        /// <summary>A costing sheet with more lines than this is not a costing
        /// sheet. Keeps a malformed mapping from walking an entire workbook —
        /// mirrors <c>OpeningStockImportService.MaxSourceRows</c>.</summary>
        public const int MaxSourceRows = 5000;

        /// <summary>The note on a line the operator left out.</summary>
        private const string LeftOutNote = "Left out when importing: nothing was written for this line.";

        /// <summary>The note on an unmatched line when the request did not ask
        /// for new stock (an API caller that omits CreateMissingStock).</summary>
        private const string NotAskedNote = "No stock on the books for this line, and new stock was not asked for.";
        private const string NotConfirmedNote = "No stock on the books for this line, and it was not confirmed as new stock.";

        private readonly IAuditLogService _audit;

        public GdCostingImportService(
            AppDbContext db,
            IAccountService accounts,
            ISpreadsheetImportService imports,
            IPostingService posting,
            IStockCostAuditService costAudit,
            StockRestatementService restatements,
            IAuditLogService audit,
            ILogger<GdCostingImportService> logger)
        {
            _restatements = restatements;
            _audit = audit;
            _db = db;
            _accounts = accounts;
            _imports = imports;
            _posting = posting;
            _costAudit = costAudit;
            _logger = logger;
        }

        // ── Preview ──────────────────────────────────────────────────────────

        public async Task<GdCostingPreviewDto> PreviewAsync(
            byte[] bytes, string extension, string fileName, string fileSha256,
            string mappingJson, int companyId, int? profileId, int? profileVersion, string? mode,
            string? revisingGd = null)
        {
            var mapping = GdCostingMapping.Parse(mappingJson);

            GdCostingSheetResult sheetResult;
            using (var stream = new MemoryStream(bytes, writable: false))
            using (var wb = WorkbookReaderFactory.Open(stream, extension))
            {
                // The built-in layout ships with no sheetSelect criteria (there
                // is nothing to disambiguate — unlike the stock sheet's many
                // tabs or the ledger's index-plus-per-customer sheets, a GD
                // costing workbook is one dedicated sheet per file, exactly as
                // scripts/gd_costing_harness assumes by always reading sheet 0).
                // ResolveOne("byHeaderText" with no mustContain) always answers
                // -1 in that case, so fall back to the first sheet rather than
                // blocking on a criterion nothing was ever meant to supply. An
                // operator-saved layout that DOES set real criteria is honoured
                // as given.
                var sheet = mapping.SheetSelect.ResolveOne(wb);
                if (sheet < 0) sheet = 0;

                sheetResult = GdCostingSheetReader.Read(wb, sheet, mapping);
            }

            return await BuildPreviewAsync(
                sheetResult.Rows, sheetResult.Warnings, fileName, fileSha256, bytes.LongLength,
                companyId, profileId, profileVersion, GdCostingImportModeNames.Normalize(mode),
                revisingGd: revisingGd);
        }

        /// <inheritdoc cref="IGdCostingImportService.PreviewManualAsync"/>
        ///
        /// <remarks>
        /// A manual line has no bytes to fingerprint, so <c>FileSha256</c> is a
        /// SHA-256 of the line's own content (every field the operator typed,
        /// plus the company id) rather than of uploaded bytes — see
        /// <see cref="ManualEntryFingerprint"/>. That gives a manual commit the
        /// same guarantee the file path gets for free: submitting the
        /// identical line twice collides on <c>ImportRun</c>'s own
        /// (CompanyId, Kind, FileSha256) unique index — the same "this exact
        /// file was already imported" guard a re-uploaded workbook trips —
        /// while two lines differing in any field never collide with each
        /// other. <c>FileSizeBytes</c> is the byte length of that same
        /// canonical content, so it is not an arbitrary placeholder either.
        /// </remarks>
        public async Task<GdCostingPreviewDto> PreviewManualAsync(
            IReadOnlyList<GdCostingManualLineDto> lines, int companyId, string? mode,
            GdCostingSourceDto? source = null, string? revisingGd = null)
        {
            if (lines == null || lines.Count == 0)
                throw new InvalidOperationException("Add at least one line before previewing.");
            if (lines.Count > MaxSourceRows)
                throw new InvalidOperationException(
                    $"A hand-entered consignment cannot carry more than {MaxSourceRows} lines.");
            if (lines.Any(l => l == null))
                throw new InvalidOperationException("Enter the consignment line's details.");

            // A line that breaks a rule is NOT refused here any more: it comes
            // back with its Problems filled (BuildPreviewAsync), beside every
            // other line, so an operator fixes the whole set in one pass
            // instead of meeting one refusal at a time (2026-09-25).
            var warnings = new List<string>();
            var rows = new List<GdCostingSheetRow>(lines.Count);
            var choices = new List<LineChoice>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                rows.Add(BuildManualRow(line, line.SourceRow is > 0 ? line.SourceRow.Value : i + 1, warnings));
                choices.Add(new LineChoice(line.LeaveOut, line.ChosenOpeningStockBalanceId, line.ConfirmNewStock, line.AsNewItem));
            }

            // EVERY line goes through BuildPreviewAsync in ONE call, never one
            // call per line. Matching, per-balance pooling and the plausibility
            // check all reason over the SET: two lines hitting the same balance
            // must pool into a single unit cost, and previewing them separately
            // would report each as if it were alone — the very extrapolation
            // error the cost-plausibility warning exists to catch.
            //
            // An uploaded workbook re-checked after an edit in the review keeps
            // its OWN identity (name + SHA-256), so the import is recorded
            // against the file and that file still cannot be imported twice.
            if (source != null && !string.IsNullOrWhiteSpace(source.FileSha256))
            {
                return await BuildPreviewAsync(
                    rows, warnings,
                    fileName: Trim(source.FileName, 400),
                    fileSha256: source.FileSha256.Trim().ToLowerInvariant(),
                    fileSizeBytes: source.FileSizeBytes,
                    companyId: companyId,
                    profileId: source.ImportProfileId,
                    profileVersion: source.ProfileVersion,
                    mode: GdCostingImportModeNames.Normalize(mode),
                    choices: choices, revisingGd: revisingGd);
            }

            var (sha256, sizeBytes) = ManualEntryFingerprint(companyId, lines);
            var gdNumbers = rows
                .Select(r => r.GdNumber.Trim())
                .Where(g => g.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return await BuildPreviewAsync(
                rows, warnings,
                fileName: gdNumbers.Count switch
                {
                    0 => $"Manual entry — {rows.Count} line(s)",
                    1 => $"Manual entry — GD {gdNumbers[0]}",
                    _ => $"Manual entry — {rows.Count} lines across GD {string.Join(", ", gdNumbers)}",
                },
                fileSha256: sha256,
                fileSizeBytes: sizeBytes,
                companyId: companyId,
                profileId: null,
                profileVersion: null,
                mode: GdCostingImportModeNames.Normalize(mode),
                choices: choices, revisingGd: revisingGd);
        }

        /// <summary>
        /// What the operator decided about one line in the review: leave it out
        /// (null = the mode's default) and, for an ambiguous line, which of its
        /// candidate balances it is. Aligned with the rows by index.
        /// </summary>
        private sealed record LineChoice(bool? LeaveOut, int? ChosenBalanceId, bool? ConfirmNewStock = null, bool? AsNewItem = null);

        /// <summary>
        /// Everything a file-sourced preview does AFTER the workbook has been
        /// turned into rows: match against opening stock, cost, group into
        /// consignments, and check both duplicate guards. The one seam
        /// <see cref="PreviewAsync"/> and <see cref="PreviewManualAsync"/>
        /// share — a hand-typed line is run through this SAME method, not a
        /// reimplementation of it, so nothing about matching or costing can
        /// drift between the two entry points.
        /// </summary>
        private async Task<GdCostingPreviewDto> BuildPreviewAsync(
            List<GdCostingSheetRow> rows, List<string> warnings,
            string fileName, string fileSha256, long fileSizeBytes,
            int companyId, int? profileId, int? profileVersion, string mode,
            IReadOnlyList<LineChoice>? choices = null, string? revisingGd = null)
        {
            var preview = new GdCostingPreviewDto
            {
                FileName = fileName,
                FileSha256 = fileSha256,
                FileSizeBytes = fileSizeBytes,
                ImportProfileId = profileId,
                ProfileVersion = profileVersion,
            };

            preview.Warnings.AddRange(warnings);
            preview.SourceRowCount = rows.Count;

            if (rows.Count == 0)
            {
                preview.BlockingErrors.Add(
                    "No consignment lines were found. Check the mapping points at the right sheet and start row.");
                return preview;
            }

            if (rows.Count > MaxSourceRows)
            {
                preview.BlockingErrors.Add(
                    $"This sheet has more than {MaxSourceRows} lines, which is not a GD costing sheet. Check the mapping, or split the file.");
                return preview;
            }

            var index = await BuildMatchIndexAsync(companyId);
            var newArrivalsMode = GdCostingImportModeNames.Normalize(mode) == GdCostingImportModeNames.NewArrivals;
            var matches = rows.Select(r => Match(r.GdNumber, r.HsCode, r.Description, index, newArrivalsMode)).ToList();

            // The operator's decisions, resolved against THIS preview's own
            // matches: a chosen balance counts only when it is one of the line's
            // candidates. A line is never left out unless the caller says so --
            // the screen decides its own defaults (it leaves a Backfill line with
            // nothing to price out until the operator brings it in) and sends
            // them back, while an API caller that echoes a preview into commit
            // keeps exactly the behaviour CreateMissingStock always gave it.
            var chosen = new int?[rows.Count];
            var leaveOut = new bool[rows.Count];
            var asNew = new bool[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                var choice = choices != null && i < choices.Count ? choices[i] : null;
                chosen[i] = ValidChoice(matches[i], choice?.ChosenBalanceId);
                leaveOut[i] = choice?.LeaveOut ?? false;
                asNew[i] = matches[i].MayBeNewItem && chosen[i] == null && (choice?.AsNewItem ?? matches[i].OtherProduct);
            }

            // Customs unit -> selling unit (2026-10-05). A line matched to ONE
            // item whose company registered this GD unit as its customs unit is
            // converted before anything reasons about its quantity: qty x factor,
            // in the item's own unit. A line echoed back from the review already
            // carries the item's unit, so it is never converted twice.
            var conversions = await _db.CompanyItemTypeSettings.AsNoTracking()
                .Where(s => s.CompanyId == companyId && s.CustomsUnit != null && s.CustomsUnitFactor > 0m)
                .Select(s => new { s.ItemTypeId, s.CustomsUnit, s.CustomsUnitFactor })
                .ToDictionaryAsync(s => s.ItemTypeId, s => (Unit: s.CustomsUnit!, Factor: s.CustomsUnitFactor!.Value));
            var converted = new string?[rows.Count];
            if (conversions.Count > 0)
                for (int i = 0; i < rows.Count; i++)
                {
                    var eff = Effective(matches[i], chosen[i], asNew[i]);
                    if (eff.Count != 1 || !index.Balances.TryGetValue(eff[0], out var bal)) continue;
                    var itemUnit = bal.ItemType?.UOM;
                    var unit = (rows[i].Unit ?? "").Trim();
                    if (unit.Length == 0 || string.IsNullOrWhiteSpace(itemUnit) || FbrUomAliases.SameUnit(unit, itemUnit)) continue;
                    if (!conversions.TryGetValue(bal.ItemTypeId, out var cv) || !FbrUomAliases.SameUnit(unit, cv.Unit)) continue;
                    var qty = Math.Round(rows[i].Quantity * cv.Factor, 4, MidpointRounding.AwayFromZero);
                    converted[i] = $"Converted from {FormatQty(rows[i].Quantity)} {unit} at {FormatQty(cv.Factor)} {itemUnit} per {unit} = {FormatQty(qty)} {itemUnit}.";
                    rows[i] = rows[i] with { Quantity = qty, Unit = itemUnit };
                }

            var outcomes = MatchAll(rows, index, mode, matches, chosen, leaveOut, asNew);

            preview.Lines = rows
                .Select((row, i) => ToLineDto(row, outcomes[i]))
                .ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                var line = preview.Lines[i];
                line.LeaveOut = leaveOut[i];
                line.ChosenOpeningStockBalanceId = chosen[i];
                // Only a line that IS new stock carries the confirmation. New
                // Arrivals gives it by default (maintainer's decision,
                // 2026-10-03): the GD is the evidence the goods arrived, and a
                // code not on the books becomes a new item without a click per
                // line. Backfill still asks -- it prices stock already held, so
                // a line with nothing on the books is the suspicious case.
                var choiceI = choices != null && i < choices.Count ? choices[i] : null;
                line.ConfirmNewStock = line.Disposition == GdCostingDispositionNames.StockPosted
                    && (choiceI?.ConfirmNewStock ?? (newArrivalsMode || asNew[i]));
                line.NameMismatch = matches[i].NameMismatch;
                line.ItemAutoMatched = matches[i].MayBeNewItem;
                if (converted[i] != null) line.MatchNote = JoinNotes(converted[i]!, line.MatchNote);
                line.AsNewItem = asNew[i];
                if (matches[i].RawIds.Count > 1 || matches[i].NameMismatch)
                    line.Candidates = matches[i].RawIds
                        .Select(id => index.Balances[id])
                        .Select(b => new GdCostingCandidateDto
                        {
                            OpeningStockBalanceId = b.Id,
                            ItemTypeId = b.ItemTypeId,
                            ItemTypeName = b.ItemType?.Name ?? $"item #{b.ItemTypeId}",
                            Unit = b.ItemType?.UOM,
                            Quantity = b.Quantity,
                        })
                        .OrderBy(c => c.ItemTypeName, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                // Say HOW an ambiguous code was settled, so a wrong pick is
                // visible before commit rather than after.
                if (!leaveOut[i] && matches[i].RawIds.Count > 1)
                {
                    var hsShown = GdCostingMapping.CleanHsCode(rows[i].HsCode);
                    var n = matches[i].RawIds.Count;
                    if (chosen[i] is int c && index.Balances.TryGetValue(c, out var cb))
                        line.MatchNote = JoinNotes(
                            $"You chose {cb.ItemType?.Name ?? "this item"} among {n} items under HS code {hsShown}.", line.MatchNote);
                    else if (matches[i].NarrowedByName)
                        line.MatchNote = JoinNotes(
                            $"Matched by name: {n} items share HS code {hsShown}.", line.MatchNote);
                    else if (matches[i].AutoPicked && !asNew[i] && line.ItemTypeName != null)
                        line.MatchNote = JoinNotes(
                            $"Added to \"{line.ItemTypeName}\", the closest name among {n} items under HS code {hsShown}. Choose another item, or New item, if this is a different product.",
                            line.MatchNote);
                }
                if (!leaveOut[i] && asNew[i] && matches[i].OtherProduct && choiceI?.AsNewItem == null)
                    line.MatchNote = JoinNotes(
                        $"No item under HS code {GdCostingMapping.CleanHsCode(rows[i].HsCode)} is named like this line, so it comes in as a new item. Choose an item instead if these are the same goods.",
                        line.MatchNote);
                if (!leaveOut[i] && matches[i].NameMismatch && chosen[i] == null && !asNew[i] && line.ItemTypeName != null)
                    line.MatchNote = JoinNotes(
                        $"Added to \"{line.ItemTypeName}\", the item already on your books under HS code {GdCostingMapping.CleanHsCode(rows[i].HsCode)} (the sheet calls it \"{rows[i].Description}\"). Choose New item if this is a different product.",
                        line.MatchNote);
            }

            // FIFO companies: a GD line's claim month is never blank (maintainer's
            // decision, 2026-10-03). It orders which GD a sale draws first, and a
            // blank one silently drops the GD behind every claimed one. Default:
            // the GD date's month; the operator changes it if claimed later.
            if (await StockCostingMethod.IsGdFifoAsync(_db, companyId))
                foreach (var l in preview.Lines.Where(l => l.ClaimMonth == null && l.GdDate.HasValue))
                {
                    l.ClaimMonth = new DateTime(l.GdDate!.Value.Year, l.GdDate.Value.Month, 1);
                    l.ClaimMonthDefaulted = true;
                }

            var lookups = await LoadNewItemLookupsAsync(preview.Lines.Select(l => l.HsCode));
            var today = DateTime.UtcNow.Date;
            foreach (var line in preview.Lines)
            {
                var matched = line.Disposition == GdCostingDispositionNames.CostOnly
                              && line.OpeningStockBalanceId is int bid
                              && index.Balances.TryGetValue(bid, out var b) ? b : null;
                var isNew = line.Disposition == GdCostingDispositionNames.StockPosted;
                line.Problems = LineProblems(line, matched, isNew, lookups, today, out var newItem);
                line.MatchedItemUnit = matched?.ItemType?.UOM;
                if (newItem != null)
                {
                    line.NewItemResolution = newItem.Resolution;
                    line.NewItemName = newItem.Name;
                    line.NewItemUnit = newItem.Unit;
                }
            }
            AddSameNewItemUnitProblems(preview.Lines.Where(l =>
                !l.LeaveOut && l.Disposition == GdCostingDispositionNames.StockPosted).ToList());

            preview.Consignments = BuildConsignmentTotals(preview.Lines);
            preview.DispositionCounts = preview.Lines
                .GroupBy(l => l.Disposition)
                .ToDictionary(g => g.Key, g => g.Count());
            preview.OverwriteWarningCount = preview.Lines.Count(l => l.OverwriteWarning != null);
            preview.CostPlausibilityWarningCount = preview.Lines.Count(l => l.CostPlausibilityWarning != null);
            preview.RateWarningCount = preview.Lines.Count(l => l.RateWarning != null);
            preview.ProblemLineCount = preview.Lines.Count(l => !l.LeaveOut && l.Problems.Count > 0);

            // A GD dated on or before an item's latest stock-sheet match lands
            // BEFORE that match in the walk, so the match's lines no longer cover
            // the stock and the item's value goes wrong (Pak Trade, 2026-10-21).
            // Say so per line; the fix is one button on the commit result.
            if (newArrivalsMode)
            {
                var itemIds = preview.Lines.Where(l => !l.LeaveOut && l.ItemTypeId.HasValue && l.GdDate.HasValue)
                    .Select(l => l.ItemTypeId!.Value).Distinct().ToList();
                if (itemIds.Count > 0)
                {
                    var sheetMatches = await BackdatedGdRestatement.LatestAsync(_db, companyId, itemIds);
                    foreach (var l in preview.Lines.Where(l => !l.LeaveOut && l.ItemTypeId.HasValue && l.GdDate.HasValue))
                        if (sheetMatches.TryGetValue(l.ItemTypeId!.Value, out var sm) && l.GdDate!.Value.Date <= sm.Date)
                            l.StockSheetMatchedOn = sm.Date;
                }
                preview.StockSheetMatchCount = preview.Lines.Count(l => l.StockSheetMatchedOn != null);
            }
            preview.LeftOutCount = preview.Lines.Count(l => l.LeaveOut);

            // A GD this company already has a consignment for has no upsert
            // path in this release (CLAUDE.md-style: create, not update) — say
            // so before commit hits the unique index and surfaces as a raw 500.
            var gdNumbers = preview.Lines.Select(l => l.GdNumber).ToList();
            var existingGds = await FindExistingGdNumbersAsync(companyId, gdNumbers);
            // A revision is the one upload that is ABOUT a recorded GD.
            if (revisingGd != null) existingGds.RemoveAll(g => NormalizeGd(g) == NormalizeGd(revisingGd));
            if (existingGds.Count > 0)
                preview.BlockingErrors.Add(
                    $"GD {string.Join(", ", existingGds)} already {(existingGds.Count == 1 ? "has" : "have")} a consignment recorded for this company. Open the Consignments screen and delete the existing one first if you need to re-import it.");

            var blocking = await _imports.FindBlockingRunAsync(companyId, ImportKinds.GdCosting, fileSha256);
            if (blocking != null)
            {
                var who = blocking.ImportedByUserName;
                var when = blocking.ImportedAt.ToString("d MMM yyyy");
                preview.BlockingErrors.Add(who == null
                    ? $"This exact file was already imported on {when}. Nothing was changed."
                    : $"This exact file was already imported on {when} by {who}. Nothing was changed.");
            }

            return preview;
        }

        /// <summary>
        /// Turns a hand-typed manual line into the same
        /// <see cref="GdCostingSheetRow"/> shape <see cref="GdCostingSheetReader.Read"/>
        /// produces per sheet row — same HS-code cleaning
        /// (<see cref="GdCostingMapping.CleanHsCode"/>), same costing
        /// calculator, same "stated selling value differs" warning, reworded only
        /// to say "you" rather than "the sheet" since there is no sheet. A missing
        /// HS code is not a warning here: it is one of the line's Problems
        /// (GdLineRules), shown on the line itself. <paramref name="warnings"/> is
        /// appended to, not replaced, so the caller supplies (and keeps) the list.
        /// </summary>
        private static GdCostingSheetRow BuildManualRow(GdCostingManualLineDto line, int sourceRow, List<string> warnings)
        {
            var gd = (line.GdNumber ?? "").Trim();
            var description = (line.Description ?? "").Trim();
            var hsCode = GdCostingMapping.CleanHsCode(line.HsCode);
            var unit = string.IsNullOrWhiteSpace(line.Unit) ? null : line.Unit.Trim();

            var input = new ImportCostingCalculator.ImportCostingInput(
                AssessedValue: line.AssessedValue,
                CustomsDuty: line.CustomsDuty,
                Acd: line.Acd,
                RegulatoryDuty: line.RegulatoryDuty,
                Others: line.Others,
                SalesTaxRate: line.SalesTaxRate,
                AstRate: line.AstRate,
                IncomeTaxRate: line.IncomeTaxRate,
                AddOnProfit: line.AddOnProfit);

            // The one place this chain is computed — same calculator, same
            // formula, as the file path (ImportCostingCalculator's own doc
            // comment carries the formula).
            var computed = ImportCostingCalculator.Compute(input);

            // Mirrors GdCostingSheetReader's own override rule: a stated
            // selling value that disagrees with the computed one by more than
            // a paisa wins, and the preview says so.
            if (line.SellingValue.HasValue
                && Math.Abs(line.SellingValue.Value - computed.SellingValue) > 0.01m)
            {
                warnings.Add(
                    $"You stated a selling value of {line.SellingValue.Value:N2} " +
                    $"where the costing gives {computed.SellingValue:N2}. Your figure was kept.");
            }

            return new GdCostingSheetRow(
                sourceRow, gd, line.GdDate, description, hsCode, line.Quantity, unit, input, computed, line.SellingValue,
                line.ClaimMonth is { } cm ? new DateTime(cm.Year, cm.Month, 1) : null);
        }

        /// <summary>
        /// Deterministic stand-in for a file hash: every field of the manual
        /// line (plus the company id, belt-and-braces alongside the DB index's
        /// own CompanyId scoping), joined and SHA-256'd, so <c>ImportRun</c>'s
        /// own (CompanyId, Kind, FileSha256) unique index gives a manual
        /// commit the same "already imported" protection a re-uploaded
        /// workbook gets — an identical line submitted twice collides, a line
        /// differing in any field never does.
        /// </summary>
        private static (string Sha256, long SizeBytes) ManualEntryFingerprint(
            int companyId, IReadOnlyList<GdCostingManualLineDto> lines)
        {
            // Over the WHOLE set, in the order typed: submitting the same lines
            // twice must collide on ImportRun's (CompanyId, Kind, FileSha256)
            // index exactly as re-uploading a workbook does, while adding or
            // editing any one line makes a different consignment. Hashing only
            // the first line would let a second, different set through.
            var canonical = string.Join("~~", lines.Select(l => CanonicalManualLine(companyId, l)));
            var bytes = Encoding.UTF8.GetBytes(canonical);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return (hash, bytes.LongLength);
        }

        private static string CanonicalManualLine(int companyId, GdCostingManualLineDto line)
        {
            return string.Join("|",
                companyId.ToString(CultureInfo.InvariantCulture),
                (line.GdNumber ?? "").Trim().ToUpperInvariant(),
                line.GdDate?.ToString("O") ?? "",
                (line.Description ?? "").Trim(),
                GdCostingMapping.CleanHsCode(line.HsCode),
                line.Quantity.ToString(CultureInfo.InvariantCulture),
                (line.Unit ?? "").Trim(),
                line.AssessedValue.ToString(CultureInfo.InvariantCulture),
                line.CustomsDuty.ToString(CultureInfo.InvariantCulture),
                line.Acd.ToString(CultureInfo.InvariantCulture),
                line.RegulatoryDuty.ToString(CultureInfo.InvariantCulture),
                line.Others.ToString(CultureInfo.InvariantCulture),
                line.SalesTaxRate.ToString(CultureInfo.InvariantCulture),
                line.AstRate.ToString(CultureInfo.InvariantCulture),
                line.IncomeTaxRate.ToString(CultureInfo.InvariantCulture),
                line.AddOnProfit.ToString(CultureInfo.InvariantCulture),
                line.SellingValue?.ToString(CultureInfo.InvariantCulture) ?? "");
        }

        // ── Matching, in memory (CLAUDE.md: match per LINE, in C#, not SQL) ──

        private sealed record MatchIndex(
            Dictionary<(string Gd, string Hs), List<int>> ByLot,
            Dictionary<string, List<int>> ByHsCode,
            Dictionary<int, OpeningStockBalance> Balances,
            /// <summary>Balance id -> how many DISTINCT product names the stock
            /// sheet folded into it. Opening stock groups on the HS code
            /// (CLAUDE.md 5b-3), which is right for stock and lossy for costing:
            /// a balance holding four products of different unit value cannot be
            /// described by one unit cost. Read only to explain a warning, never
            /// to decide a match. Costs nothing extra — the lots are already
            /// loaded for ByLot.</summary>
            Dictionary<int, int> MergedProductCounts);

        /// <summary>
        /// The Backfill sanity check: is <paramref name="derivedCost"/> — this
        /// GD's unit cost stretched across the balance's whole quantity — a
        /// figure that could plausibly belong to this stock?
        ///
        /// Compares it against what the balance's own selling value implies via
        /// <see cref="ImportCostingCalculator.ExpectedCostFromSelling"/>. Two
        /// ways to fail, and both are reported with every figure named so the
        /// operator can judge rather than take the system's word:
        ///
        ///   • the projection exceeds the selling value outright — the item
        ///     would be selling below what it cost to land, which is worth
        ///     naming even when it turns out to be true;
        ///   • it sits more than <see cref="CostPlausibilityTolerance"/> away
        ///     from the expected figure.
        ///
        /// The message carries the COVERAGE and, where the stock sheet merged
        /// several products under one HS code, how many — because that is the
        /// actual cause, and it tells the operator the answer is to split the
        /// item rather than to retype a cost.
        ///
        /// Null when there is nothing trustworthy to compare against (no
        /// selling value, or a zero-rated item with no uplift to unwind).
        /// </summary>
        private static string? DescribeImplausibleCost(
            OpeningStockBalance balance, List<int> rowIdxs, List<GdCostingSheetRow> rows,
            decimal totalQty, decimal derivedCost, MatchIndex index)
        {
            if (derivedCost <= 0m || balance.ValueExcludingTax <= 0m) return null;

            // The AST rate lives on the costing side only, so it comes from the
            // lines; weighted by quantity so one dominant line sets it, which
            // reduces to that line's own rate in the ordinary one-line case.
            decimal weighted = 0m;
            foreach (var i in rowIdxs) weighted += rows[i].Quantity * rows[i].Input.AstRate;
            var astRate = totalQty != 0m ? weighted / totalQty : rows[rowIdxs[0]].Input.AstRate;

            var expected = ImportCostingCalculator.ExpectedCostFromSelling(
                balance.ValueExcludingTax, balance.SalesTaxRate, astRate);
            if (expected is not decimal expectedCost || expectedCost <= 0m) return null;

            var overSelling = derivedCost > balance.ValueExcludingTax;
            var deviation = Math.Abs(derivedCost - expectedCost) / expectedCost;
            if (!overSelling && deviation <= CostPlausibilityTolerance) return null;

            var itemName = balance.ItemType?.Name ?? "this item";
            var direction = derivedCost > expectedCost ? "higher" : "lower";
            var lead = overSelling
                ? $"This would cost \"{itemName}\" at {derivedCost:N2}, MORE than the {balance.ValueExcludingTax:N2} it is on the books to sell for."
                : $"This would cost \"{itemName}\" at {derivedCost:N2}, {deviation:P0} {direction} than the {expectedCost:N2} its selling value implies.";

            var why = new List<string>();
            if (Math.Abs(totalQty - balance.Quantity) > 0.0001m)
                why.Add($"this GD prices {FormatQty(totalQty)} of the {FormatQty(balance.Quantity)} on the books, and Backfill applies that unit cost to all of them");

            var mergedProducts = index.MergedProductCounts.TryGetValue(balance.Id, out var n) ? n : 0;
            if (mergedProducts > 1)
                why.Add($"the stock sheet merged {mergedProducts} different products under this one HS code, so one unit cost cannot describe them all — consider splitting the item");

            return why.Count > 0
                ? lead + " Why: " + string.Join("; ", why) + "."
                : lead + " Check the GD covers the same goods as the stock on the books.";
        }

        /// <summary>
        /// Loads the company's opening stock balances (with their item type)
        /// and lots ONCE — small across every real installation (174 balances,
        /// 237 lots across all three companies) — and indexes them for in-memory
        /// matching.
        ///
        /// <paramref name="tracking"/> is false for <see cref="PreviewAsync"/>
        /// (read-only) and true for <see cref="CommitAsync"/>, which mutates
        /// <c>OpeningStockBalance.ActualCostExcludingTax</c> on these exact
        /// tracked instances — and, just as importantly, re-runs <see cref="Match"/>
        /// against this SAME fresh, company-scoped index rather than trusting a
        /// client-claimed <c>OpeningStockBalanceId</c> on its own.
        /// </summary>
        private async Task<MatchIndex> BuildMatchIndexAsync(int companyId, bool tracking = false)
        {
            IQueryable<OpeningStockBalance> query = _db.OpeningStockBalances
                .Include(b => b.ItemType)
                .Include(b => b.Lots)
                .Where(b => b.CompanyId == companyId);
            if (!tracking) query = query.AsNoTracking();

            var balances = await query.ToListAsync();

            var byLot = new Dictionary<(string, string), List<int>>();
            var byHsCode = new Dictionary<string, List<int>>();
            var byId = new Dictionary<int, OpeningStockBalance>();
            var mergedProductCounts = new Dictionary<int, int>();

            foreach (var b in balances)
            {
                byId[b.Id] = b;

                foreach (var lot in b.Lots)
                {
                    var gdKey = NormalizeGd(lot.LotRef);
                    var hsKey = GdCostingMapping.CleanHsCode(lot.HsCode);
                    if (gdKey.Length == 0 || hsKey.Length == 0) continue;

                    var key = (gdKey, hsKey);
                    if (!byLot.TryGetValue(key, out var list)) byLot[key] = list = new List<int>();
                    if (!list.Contains(b.Id)) list.Add(b.Id);
                }

                var itemHs = GdCostingMapping.CleanHsCode(b.ItemType?.HSCode);
                if (itemHs.Length > 0)
                {
                    if (!byHsCode.TryGetValue(itemHs, out var list2)) byHsCode[itemHs] = list2 = new List<int>();
                    if (!list2.Contains(b.Id)) list2.Add(b.Id);
                }

                // Free: the lots are already loaded above for ByLot. Counts the
                // DISTINCT product names the stock sheet folded under this one
                // HS code -- the reason a single unit cost can be wrong for a
                // balance, and the sentence that tells an operator to split the
                // item rather than retype a figure. Zero for a balance typed by
                // hand or imported before lots were kept, which reads correctly
                // as "nothing known about how this was composed".
                var distinctNames = b.Lots
                    .Select(l => (l.ItemNameOnSheet ?? "").Trim())
                    .Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                if (distinctNames > 0) mergedProductCounts[b.Id] = distinctNames;
            }

            return new MatchIndex(byLot, byHsCode, byId, mergedProductCounts);
        }

        /// <summary>
        /// Candidate balance ids for one GD number + HS code: (a) an exact hit
        /// against the company's own lots; (b) otherwise, every balance whose
        /// item type's HS code cleans to the same code. (b) only runs when (a)
        /// found nothing — evaluated per LINE rather than per company, which
        /// gives the same answer as a per-company branch for every company seen
        /// so far (AY/PAK match entirely through (a), Alpha entirely through
        /// (b) since it has no lots at all) while also being correct for a
        /// company with a genuine mix of the two.
        ///
        /// Takes the two raw fields rather than a <see cref="GdCostingSheetRow"/>
        /// so <see cref="CommitAsync"/> can call the exact same resolution
        /// against a reviewed <see cref="GdCostingLineDto"/>'s own GdNumber/HsCode
        /// — re-deriving the match from server truth instead of trusting the
        /// line's claimed <c>OpeningStockBalanceId</c>.
        /// </summary>
        private static MatchResult Match(string? gdNumber, string? hsCode, string? description, MatchIndex index,
            bool newArrivals = false)
        {
            var raw = MatchByCode(gdNumber, hsCode, index);

            // New Arrivals: ONE item under the code, found only through the HS
            // code (no lot of this GD), and named differently from the line.
            // A name like the item's comes in on it without asking (maintainer's
            // decision, 2026-10-03); a name unlike it (ProductNameMatch) is a
            // different product and defaults to a new item (2026-12-08), because
            // adding it to the item is how one item came to hold several
            // products. Either way the screen offers the other. Backfill never
            // sets it.
            if (newArrivals && raw.Count == 1
                && !index.ByLot.ContainsKey((NormalizeGd(gdNumber), GdCostingMapping.CleanHsCode(hsCode))))
            {
                var name = NormalizeItemName(description);
                var itemName = index.Balances[raw[0]].ItemType?.Name;
                if (name.Length > 0 && NormalizeItemName(itemName) != name)
                    return new MatchResult(raw, raw, NameMismatch: true,
                        OtherProduct: !ProductNameMatch.SameProduct(description, itemName));
            }

            // Several balances under one code is the normal shape once this
            // import has created stock: new items are keyed by (HS code, name),
            // so the second product under a code makes every later GD line for
            // that code ambiguous -- and those goods never came in. When exactly
            // ONE of the candidates carries the line's own name, it is the same
            // item by the same rule CreateMissingStockAsync uses to reuse one, so
            // it is taken. Anything short of exactly one stays ambiguous.
            if (raw.Count > 1)
            {
                var name = NormalizeItemName(description);
                if (name.Length > 0)
                {
                    var named = raw
                        .Where(id => NormalizeItemName(index.Balances[id].ItemType?.Name) == name)
                        .ToList();
                    if (named.Count == 1) return new MatchResult(raw, named);
                }

                // New Arrivals only: still several, so take the closest name
                // rather than holding the line (maintainer's decision,
                // 2026-10-03). Every candidate stays on the line, so the
                // operator can pick another or New item; Backfill keeps asking,
                // because it writes a cost over a whole balance.
                if (newArrivals)
                {
                    var closest = ClosestByName(raw, description, index);
                    return new MatchResult(raw, new List<int> { closest }, AutoPicked: true,
                        OtherProduct: !ProductNameMatch.SameProduct(description, index.Balances[closest].ItemType?.Name));
                }
            }
            return new MatchResult(raw, raw);
        }

        /// <summary>A line's candidate balances: <see cref="RawIds"/> as the GD
        /// number / HS code found them, <see cref="Ids"/> after the name
        /// tie-break. <see cref="OtherProduct"/>: the server's pick is named
        /// unlike the line, so the line defaults to a new item.</summary>
        private sealed record MatchResult(List<int> RawIds, List<int> Ids, bool NameMismatch = false, bool AutoPicked = false,
            bool OtherProduct = false)
        {
            public bool NarrowedByName => RawIds.Count > 1 && Ids.Count == 1 && !AutoPicked;

            /// <summary>The server settled the item on its own (a different name
            /// under the code, or the closest of several), so the operator may
            /// still call it a new item.</summary>
            public bool MayBeNewItem => NameMismatch || AutoPicked;
        }

        /// <summary>The candidate whose item name is most like the line's
        /// description (<see cref="ProductNameMatch"/>); ties go to the larger
        /// balance, then the older row, so the same sheet always lands on the
        /// same item.</summary>
        private static int ClosestByName(List<int> ids, string? description, MatchIndex index)
        {
            double Score(int id) => ProductNameMatch.Similarity(description, index.Balances[id].ItemType?.Name);
            return ids.OrderByDescending(Score)
                .ThenByDescending(id => index.Balances[id].Quantity)
                .ThenBy(id => id)
                .First();
        }

        /// <summary>The operator's pick, when it is genuinely one of the line's
        /// candidates -- anything else (a stale id, an unrelated balance, a
        /// forged one) resolves to no choice at all.</summary>
        private static int? ValidChoice(MatchResult match, int? chosen) =>
            chosen is int id && (match.RawIds.Count > 1 || match.NameMismatch) && match.RawIds.Contains(id) ? id : null;

        /// <summary>The balances a line lands on: the operator's valid choice,
        /// nothing when they called it a new item, else the server's match.</summary>
        private static List<int> Effective(MatchResult match, int? chosen, bool asNew = false) =>
            chosen is int id ? new List<int> { id } : asNew && match.MayBeNewItem ? new List<int>() : match.Ids;

        private static List<int> MatchByCode(string? gdNumber, string? hsCode, MatchIndex index)
        {
            var hsKey = GdCostingMapping.CleanHsCode(hsCode);
            if (hsKey.Length == 0) return new List<int>();

            var gdKey = NormalizeGd(gdNumber);

            if (index.ByLot.TryGetValue((gdKey, hsKey), out var lotHit) && lotHit.Count > 0)
                return lotHit;

            if (index.ByHsCode.TryGetValue(hsKey, out var hsHit) && hsHit.Count > 0)
                return hsHit;

            return new List<int>();
        }

        private sealed record LineOutcome(
            string Disposition, int? OpeningStockBalanceId, int? ItemTypeId, string? ItemTypeName,
            decimal MatchedBalanceQuantity, decimal DerivedActualCost, string? MatchNote,
            string? OverwriteWarning = null, string? CostPlausibilityWarning = null);

        /// <summary>
        /// How far a Backfill projection may sit from what the balance's own
        /// selling value implies before it is worth an operator's eye. 20% is
        /// wide enough to absorb an add-on profit and a mixed 18%/25% book, and
        /// narrow enough to have flagged 3 of 110 on the first real production
        /// import — the two genuinely mispriced balances and one worth checking.
        /// A threshold that fires on a tenth of the sheet gets ignored, which is
        /// the only way this check can fail.
        /// </summary>
        private const decimal CostPlausibilityTolerance = 0.20m;

        /// <summary>
        /// Rates above this are not rates. A cell holding <c>1</c> cannot be
        /// told apart from a fraction, so <c>PercentRate</c> reads it as 100% —
        /// which is exactly what happened to two lines of a real sheet whose
        /// income tax should have been 1%. No GD carries a 50% rate of anything.
        /// </summary>
        private const decimal ImplausibleRateThreshold = 50m;

        /// <summary>
        /// Resolves every line's disposition. A balance matched by exactly one
        /// line's worth of candidates is grouped with every OTHER line in the
        /// sheet (any GD) that resolves to the same balance, because the unit
        /// cost the brief specifies —
        /// <c>unitCost = SUM(line.Cost) / SUM(line.Quantity)</c> — is meant to
        /// be trustworthy across the whole sheet, not one GD at a time.
        ///
        /// <paramref name="mode"/> (one of <see cref="GdCostingImportModeNames"/>)
        /// decides only how a matched (cost-only) group's
        /// <c>DerivedActualCost</c>/<c>MatchNote</c> are worded — it never
        /// changes WHICH lines match, since preview writes nothing either
        /// way. <see cref="GdCostingImportService.CommitAsync"/> mirrors this
        /// same branch when it actually writes the balance.
        /// </summary>
        private static LineOutcome[] MatchAll(
            List<GdCostingSheetRow> rows, MatchIndex index, string mode,
            IReadOnlyList<MatchResult> matchResults, int?[] chosen, bool[] leaveOut, bool[]? asNew = null)
        {
            var matches = rows.Select((_, i) => Effective(matchResults[i], chosen[i], asNew != null && asNew[i])).ToList();
            var outcomes = new LineOutcome?[rows.Count];

            // A left-out line is never pooled: it writes nothing, so letting it
            // into a balance's unit cost would describe a figure commit will not
            // produce.
            var byBalance = new Dictionary<int, List<int>>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (leaveOut[i] || matches[i].Count != 1) continue;
                var balanceId = matches[i][0];
                if (!byBalance.TryGetValue(balanceId, out var list)) byBalance[balanceId] = list = new List<int>();
                list.Add(i);
            }

            var newArrivals = mode == GdCostingImportModeNames.NewArrivals;

            foreach (var (balanceId, rowIdxs) in byBalance)
            {
                var balance = index.Balances[balanceId];
                var totalCost = rowIdxs.Sum(i => rows[i].Computed.Cost);
                var totalQty = rowIdxs.Sum(i => rows[i].Quantity);

                decimal derivedCost;
                string? note;
                string? overwriteWarning = null;
                string? plausibilityWarning = null;

                if (newArrivals)
                {
                    // New Arrivals ADDS rather than SETS, so the "unit cost
                    // applied to the whole balance" framing below no longer
                    // describes what will happen — quantity is moving too.
                    // DerivedActualCost instead previews the balance's own
                    // resulting TOTAL cost, and the note always states the
                    // add (never conditional on a quantity mismatch, unlike
                    // Backfill's note) because under this mode EVERY match
                    // changes the balance — this is the operator's one
                    // warning before commit (brief, Task 19).
                    derivedCost = Math.Round(balance.ActualCostExcludingTax + totalCost, 2, MidpointRounding.AwayFromZero);
                    note = $"Adds {FormatQty(totalQty)} to the {FormatQty(balance.Quantity)} already on the books (new total {FormatQty(balance.Quantity + totalQty)}).";
                }
                else
                {
                    // The unit cost is the trustworthy figure from the GD; the
                    // quantity is the trustworthy figure from the books (brief,
                    // Task 10 step 2). A balance quantity of zero derives zero
                    // through the multiplication below without any special case.
                    var unitCost = totalQty != 0m ? totalCost / totalQty : 0m;
                    derivedCost = Math.Round(unitCost * balance.Quantity, 2, MidpointRounding.AwayFromZero);

                    note = Math.Abs(totalQty - balance.Quantity) > 0.0001m
                        ? $"This GD covers {FormatQty(totalQty)} of the {FormatQty(balance.Quantity)} on the books; its unit cost was applied to the whole balance."
                        : null;

                    // Finding 3 (2026-09-13 architecture review): nothing
                    // previously stopped a second Backfill from silently
                    // replacing a cost an earlier GD already wrote — 26 real
                    // opening balances across two companies ended up costed by
                    // only their LAST consignment's rate applied to the whole
                    // accumulated quantity. Warn, but do not block: a
                    // deliberate re-backfill after a correction is legitimate.
                    if (balance.ActualCostExcludingTax != 0m)
                        overwriteWarning =
                            $"This balance already carries an actual cost of {balance.ActualCostExcludingTax:N2} " +
                            "from an earlier import. Backfill will REPLACE it. Choose \"New goods arrived on this GD\" " +
                            "if these are additional goods.";

                    // Does the projected figure actually FIT the stock it is
                    // about to be written onto? Backfill extrapolates one unit
                    // cost across a whole balance, which is only sound while the
                    // goods the GD priced are representative of the goods on the
                    // books. See the DTO for the production case that was not.
                    plausibilityWarning = DescribeImplausibleCost(
                        balance, rowIdxs, rows, totalQty, derivedCost, index);
                }

                var outcome = new LineOutcome(
                    GdCostingDispositionNames.CostOnly, balance.Id, balance.ItemTypeId, balance.ItemType?.Name,
                    balance.Quantity, derivedCost, note, overwriteWarning, plausibilityWarning);

                foreach (var i in rowIdxs) outcomes[i] = outcome;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                if (outcomes[i] != null) continue;

                var row = rows[i];
                var hsKey = GdCostingMapping.CleanHsCode(row.HsCode);

                // Left out: say what it WOULD have landed on, so "Include" is an
                // informed choice, but write nothing and pool nothing.
                if (leaveOut[i])
                {
                    const string leftOut = "Left out: nothing will be written for this line.";
                    if (matches[i].Count == 1 && index.Balances.TryGetValue(matches[i][0], out var lb))
                        outcomes[i] = new LineOutcome(
                            GdCostingDispositionNames.CostOnly, lb.Id, lb.ItemTypeId, lb.ItemType?.Name,
                            lb.Quantity, 0m, leftOut);
                    else
                        outcomes[i] = new LineOutcome(
                            matches[i].Count > 1 ? GdCostingDispositionNames.Ambiguous : GdCostingDispositionNames.StockPosted,
                            null, null, null, 0m, 0m, leftOut);
                    continue;
                }

                if (asNew != null && asNew[i] && chosen[i] == null)
                {
                    var hsShown = hsKey.Length > 0 ? hsKey : row.HsCode;
                    var others = matchResults[i].RawIds
                        .Select(id => index.Balances[id].ItemType?.Name ?? $"item #{id}")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(n => $"\"{n}\"");
                    outcomes[i] = new LineOutcome(GdCostingDispositionNames.StockPosted, null, null, null, 0m, 0m,
                        $"New item: \"{row.Description}\" will be created under HS code {hsShown}, separate from {string.Join(", ", others)}.");
                    continue;
                }

                if (matches[i].Count > 1)
                {
                    var names = matches[i]
                        .Select(id => index.Balances[id].ItemType?.Name ?? $"item #{id}")
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    // A guess here writes a wrong cost onto the wrong item —
                    // exactly the failure mode this feature exists to prevent
                    // (brief, Task 10 step 1) — so no OpeningStockBalanceId is
                    // set, ever, on an ambiguous line.
                    outcomes[i] = new LineOutcome(
                        GdCostingDispositionNames.Ambiguous, null, null, null, 0m, 0m,
                        $"Matches more than one opening balance under HS code {(hsKey.Length > 0 ? hsKey : row.HsCode)}: {string.Join(", ", names)}. No cost was written — resolve manually.");
                }
                else
                {
                    var note = hsKey.Length == 0
                        ? "This line has no HS code, so it cannot be matched to existing stock."
                        : $"No opening balance was found under HS code {hsKey}. This looks like new stock, not yet on the books.";

                    outcomes[i] = new LineOutcome(
                        GdCostingDispositionNames.StockPosted, null, null, null, 0m, 0m, note);
                }
            }

            return outcomes.Select(o => o!).ToArray();
        }

        private static string NormalizeGd(string? gd) => (gd ?? "").Trim().ToUpperInvariant();

        private static string FormatQty(decimal q) =>
            q == Math.Truncate(q) ? q.ToString("N0") : q.ToString("N2");

        /// <summary>
        /// Names any rate on this row that is too large to be a rate. See
        /// <see cref="ImplausibleRateThreshold"/> for why 50%, and the DTO's
        /// <c>RateWarning</c> for the real sheet that needed this.
        ///
        /// Runs on EVERY line, matched or not, and independently of mode: a
        /// misread rate is a property of the row, not of what it matched.
        /// </summary>
        private static string? DescribeImplausibleRates(GdCostingSheetRow row)
        {
            var bad = new List<string>();
            if (row.Input.SalesTaxRate >= ImplausibleRateThreshold)
                bad.Add($"sales tax {row.Input.SalesTaxRate:0.##}%");
            if (row.Input.AstRate >= ImplausibleRateThreshold)
                bad.Add($"AST {row.Input.AstRate:0.##}%");
            if (row.Input.IncomeTaxRate >= ImplausibleRateThreshold)
                bad.Add($"income tax {row.Input.IncomeTaxRate:0.##}%");
            if (bad.Count == 0) return null;

            return $"Rate looks misread: {string.Join(", ", bad)}. A cell holding \"1\" cannot be told "
                 + "apart from a fraction and reads as 100% — write 1% as 0.01 or as the text \"1%\". "
                 + "Cost and selling value are unaffected; income tax is not.";
        }

        private static GdCostingLineDto ToLineDto(GdCostingSheetRow row, LineOutcome outcome) => new()
        {
            SourceRow = row.SourceRow,
            GdNumber = row.GdNumber,
            GdDate = row.GdDate,
            ClaimMonth = row.ClaimMonth,
            Description = row.Description,
            HsCode = row.HsCode,
            Quantity = row.Quantity,
            Unit = row.Unit,

            AssessedValue = row.Input.AssessedValue,
            CustomsDuty = row.Input.CustomsDuty,
            Acd = row.Input.Acd,
            RegulatoryDuty = row.Input.RegulatoryDuty,
            Others = row.Input.Others,
            SalesTaxRate = row.Input.SalesTaxRate,
            AstRate = row.Input.AstRate,
            IncomeTaxRate = row.Input.IncomeTaxRate,
            AddOnProfit = row.Input.AddOnProfit,

            Cost = row.Computed.Cost,
            SalesTax = row.Computed.SalesTax,
            Ast = row.Computed.Ast,
            Subtotal = row.Computed.Subtotal,
            IncomeTax = row.Computed.IncomeTax,
            InputTax = row.Computed.InputTax,
            SellingValue = row.Computed.SellingValue,
            SheetSellingValue = row.SheetSellingValue,

            Disposition = outcome.Disposition,
            OpeningStockBalanceId = outcome.OpeningStockBalanceId,
            ItemTypeId = outcome.ItemTypeId,
            ItemTypeName = outcome.ItemTypeName,
            MatchedBalanceQuantity = outcome.MatchedBalanceQuantity,
            DerivedActualCost = outcome.DerivedActualCost,
            MatchNote = outcome.MatchNote,
            OverwriteWarning = outcome.OverwriteWarning,
            CostPlausibilityWarning = outcome.CostPlausibilityWarning,
            RateWarning = DescribeImplausibleRates(row),
        };

        private static List<GdCostingConsignmentTotalsDto> BuildConsignmentTotals(List<GdCostingLineDto> lines) =>
            lines.GroupBy(l => l.GdNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new GdCostingConsignmentTotalsDto
                {
                    GdNumber = g.First().GdNumber.Trim(),
                    GdDate = g.Select(l => l.GdDate).FirstOrDefault(d => d.HasValue),
                    LineCount = g.Count(),
                    TotalCostExcludingTax = Money(g.Sum(l => l.Cost)),
                    TotalSalesTax = Money(g.Sum(l => l.SalesTax)),
                    TotalAst = Money(g.Sum(l => l.Ast)),
                    TotalIncomeTax = Money(g.Sum(l => l.IncomeTax)),
                    TotalInputTax = Money(g.Sum(l => l.InputTax)),
                    TotalSellingValue = Money(g.Sum(l => l.SellingValue)),
                })
                .OrderBy(c => c.GdNumber, StringComparer.OrdinalIgnoreCase)
                .ToList();

        private async Task<List<string>> FindExistingGdNumbersAsync(int companyId, IEnumerable<string> gdNumbers)
        {
            var wanted = gdNumbers
                .Select(g => (g ?? "").Trim())
                .Where(g => g.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (wanted.Count == 0) return new List<string>();

            return await _db.ImportConsignments.AsNoTracking()
                .Where(c => c.CompanyId == companyId && wanted.Contains(c.GdNumber))
                .Select(c => c.GdNumber)
                .ToListAsync();
        }

        // ── Line rules that need the books (2026-09-25) ──────────────────────

        /// <summary>The tariff codes and catalog items a batch's new-item lines
        /// are checked against. <see cref="TariffCodes"/> is null while the HS
        /// master is empty -- the same "no master yet, no master check" rule the
        /// item-type form follows.</summary>
        private sealed record NewItemLookups(HashSet<string>? TariffCodes, List<CatalogItem> Catalog);

        private sealed record CatalogItem(int Id, string Name, string HsCode, string? Unit, bool IsAutoGenerated, bool IsFavorite);

        /// <summary>What a new-stock line will become — see
        /// <see cref="GdCostingLineDto.NewItemResolution"/>.</summary>
        private sealed record NewItemPlan(string Resolution, string Name, string? Unit);

        /// <summary>One round trip per batch: the tariff codes among the batch's
        /// own HS codes, and the catalog items that carry them.</summary>
        private async Task<NewItemLookups> LoadNewItemLookupsAsync(IEnumerable<string?> hsCodes)
        {
            var codes = hsCodes
                .Select(GdCostingMapping.CleanHsCode)
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (codes.Count == 0) return new NewItemLookups(null, new List<CatalogItem>());

            HashSet<string>? tariff = null;
            if (await _db.HsCodes.AnyAsync())
                tariff = (await _db.HsCodes.AsNoTracking()
                        .Where(h => codes.Contains(h.Code))
                        .Select(h => h.Code)
                        .ToListAsync())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var catalog = await _db.ItemTypes.AsNoTracking()
                .Where(it => !it.IsDeleted && it.HSCode != null && codes.Contains(it.HSCode))
                .Select(it => new CatalogItem(it.Id, it.Name, it.HSCode!, it.UOM, it.IsAutoGenerated, it.IsFavorite))
                .ToListAsync();

            return new NewItemLookups(tariff, catalog);
        }

        private static GdLineRules.Line ToRuleLine(GdCostingLineDto l) => new(
            l.GdNumber, l.GdDate, l.Description, l.HsCode, l.Quantity, l.Unit,
            l.AssessedValue, l.CustomsDuty, l.Acd, l.RegulatoryDuty, l.Others, l.AddOnProfit,
            l.SalesTaxRate, l.AstRate, l.IncomeTaxRate, l.SheetSellingValue);

        private static GdCostingLineProblemDto Problem(string field, string message) =>
            new() { Field = field, Message = message };

        /// <summary>
        /// Everything that stops this line's stock coming in: the
        /// <see cref="GdLineRules"/> checks, then what only the books can say.
        /// <paramref name="matched"/> is the balance the line lands on (null when
        /// it does not land on exactly one); <paramref name="isNew"/> means it
        /// will become new stock. Used by preview AND commit, so the screen and
        /// the refusal can never disagree.
        /// </summary>
        private static List<GdCostingLineProblemDto> LineProblems(
            GdCostingLineDto line, OpeningStockBalance? matched, bool isNew,
            NewItemLookups lookups, DateTime todayUtc, out NewItemPlan? newItem)
        {
            newItem = null;
            var problems = GdLineRules.Check(ToRuleLine(line), todayUtc)
                .Select(p => Problem(p.Field, p.Message))
                .ToList();
            var unit = (line.Unit ?? "").Trim();

            if (matched != null)
            {
                // Adding Kg to a balance kept in Pcs would add the wrong number
                // of units, and a Backfill unit cost would be per the wrong unit.
                // FbrUomAliases is the one spelling rule: Pcs, Nos and "Numbers,
                // pieces, units" are one unit.
                var itemUnit = matched.ItemType?.UOM;
                if (unit.Length > 0 && !string.IsNullOrWhiteSpace(itemUnit) && !FbrUomAliases.SameUnit(unit, itemUnit))
                    problems.Add(Problem(GdLineRules.Fields.Unit,
                        $"This GD says {unit}, but {matched.ItemType?.Name ?? "the item"} is kept in {itemUnit}. " +
                        $"Set how many {itemUnit} make one {unit}, or use the item's unit."));
                return problems;
            }

            if (!isNew) return problems;

            var hs = GdCostingMapping.CleanHsCode(line.HsCode);
            // A new item is only as good as its code: it is what FBR files the
            // item under and what every later GD matches it by.
            if (hs.Length > 0 && lookups.TariffCodes != null && !lookups.TariffCodes.Contains(hs))
                problems.Add(Problem(GdLineRules.Fields.HsCode,
                    $"{hs} is not in the Pakistan customs tariff. A new item needs a real HS code."));

            // The same rule CreateMissingStockAsync applies: a catalog item with
            // this HS code AND this name is reused (or, a tariff placeholder,
            // adopted), never duplicated.
            var name = NormalizeItemName(line.Description);
            var existing = hs.Length > 0 && name.Length > 0
                ? lookups.Catalog.FirstOrDefault(it =>
                    string.Equals(it.HsCode, hs, StringComparison.OrdinalIgnoreCase)
                    && NormalizeItemName(it.Name) == name)
                : null;
            if (existing == null)
            {
                newItem = new NewItemPlan(GdCostingNewItemNames.Create, Trim(line.Description, 300), unit.Length > 0 ? unit : null);
                return problems;
            }

            newItem = new NewItemPlan(
                existing.IsAutoGenerated && !existing.IsFavorite ? GdCostingNewItemNames.Adopt : GdCostingNewItemNames.Reuse,
                existing.Name,
                existing.Unit);
            if (unit.Length > 0 && !string.IsNullOrWhiteSpace(existing.Unit) && !FbrUomAliases.SameUnit(unit, existing.Unit))
                problems.Add(Problem(GdLineRules.Fields.Unit,
                    $"This GD says {unit}, but the catalog item {existing.Name} is kept in {existing.Unit}."));
            return problems;
        }

        /// <summary>
        /// Lines that create the SAME new item (one HS code and name, which is
        /// how CreateMissingStockAsync groups them) must agree on its unit: the
        /// item gets one, and the quantities are added together.
        /// </summary>
        private static IEnumerable<(GdCostingLineDto Line, GdCostingLineProblemDto Problem)> SameNewItemUnitProblems(
            IEnumerable<GdCostingLineDto> newLines)
        {
            var groups = newLines
                .Where(l => GdCostingMapping.CleanHsCode(l.HsCode).Length > 0
                         && NormalizeItemName(l.Description).Length > 0
                         && !string.IsNullOrWhiteSpace(l.Unit))
                .GroupBy(l => (GdCostingMapping.CleanHsCode(l.HsCode), NormalizeItemName(l.Description)));
            foreach (var g in groups)
            {
                var units = g.Select(l => l.Unit!.Trim()).ToList();
                if (units.All(u => FbrUomAliases.SameUnit(u, units[0]))) continue;
                var shown = string.Join(", ", units.Distinct(StringComparer.OrdinalIgnoreCase));
                var rowsText = string.Join(", ", g.Select(l => l.SourceRow));
                foreach (var l in g)
                    yield return (l, Problem(GdLineRules.Fields.Unit,
                        $"Rows {rowsText} bring in the same new item in different units ({shown}). Give them one unit."));
            }
        }

        private static void AddSameNewItemUnitProblems(IEnumerable<GdCostingLineDto> newLines)
        {
            foreach (var (line, problem) in SameNewItemUnitProblems(newLines).ToList())
                line.Problems.Add(problem);
        }

        private static string JoinNotes(string first, string? rest) =>
            string.IsNullOrWhiteSpace(rest) ? first : $"{first} {rest}";

        /// <summary>The commit refusal: which rows, and the first few reasons in
        /// the operator's own words.</summary>
        private static string RefusalMessage(List<(int Row, string Message)> problems)
        {
            var rows = problems.Select(p => p.Row).Distinct().Count();
            var shown = problems
                .OrderBy(p => p.Row)
                .Take(4)
                .Select(p => $"Row {p.Row}: {p.Message}");
            var more = problems.Count > 4 ? $" (and {problems.Count - 4} more)" : "";
            return $"{rows} line(s) still need fixing, so nothing was imported. {string.Join(" ", shown)}{more}";
        }

        // ── Commit ───────────────────────────────────────────────────────────

        public async Task<GdCostingCommitResultDto> CommitAsync(
            GdCostingCommitDto dto, int userId, int? appendToConsignmentId = null)
        {
            var result = new GdCostingCommitResultDto();
            var appendTo = appendToConsignmentId is int appendId
                ? await _db.ImportConsignments.FirstOrDefaultAsync(c => c.Id == appendId && c.CompanyId == dto.CompanyId)
                  ?? throw new InvalidOperationException("That consignment no longer exists.")
                : null;

            // Defence in depth — the filtered unique index on ImportRun is the
            // real guarantee, but failing here gives a message the operator can
            // read instead of a constraint violation.
            var blocking = await _imports.FindBlockingRunAsync(
                dto.CompanyId, ImportKinds.GdCosting, dto.FileSha256);
            if (blocking != null)
                throw new InvalidOperationException(
                    $"This exact file was already imported on {blocking.ImportedAt:d MMM yyyy}. Nothing was changed.");

            var lines = (dto.Lines ?? new List<GdCostingLineDto>())
                .Where(l => !string.IsNullOrWhiteSpace(l.GdNumber))
                .ToList();
            if (lines.Count == 0)
                throw new InvalidOperationException("There is nothing to import.");
            if (lines.Count > MaxSourceRows)
                throw new InvalidOperationException("Too many rows in one import. Split the file and try again.");

            var gdNumbers = lines.Select(l => l.GdNumber).ToList();
            if (appendTo != null && lines.Any(l => NormalizeGd(l.GdNumber) != NormalizeGd(appendTo.GdNumber)))
                throw new InvalidOperationException($"Every added line must be for GD {appendTo.GdNumber}.");
            var existingGds = appendTo != null
                ? new List<string>()
                : await FindExistingGdNumbersAsync(dto.CompanyId, gdNumbers);
            if (existingGds.Count > 0)
                throw new InvalidOperationException(
                    $"GD {string.Join(", ", existingGds)} already {(existingGds.Count == 1 ? "has" : "have")} a consignment recorded for this company. Nothing was changed. Open the Consignments screen and delete the existing one first if you need to re-import it.");

            // Task 19: never trusted beyond deciding SET vs ADD below — this
            // has no bearing on matching, verification or either duplicate
            // guard just above/below, all of which run identically in both
            // modes.
            var mode = GdCostingImportModeNames.Normalize(appendTo?.Mode ?? dto.Mode);
            // Same never-blank claim month as the preview, for an API caller that
            // did not echo one back.
            var fifoCompany = await StockCostingMethod.IsGdFifoAsync(_db, dto.CompanyId);

            // Appending runs inside the revision's own transaction.
            await using var tx = appendTo != null ? null : await _db.Database.BeginTransactionAsync();
            try
            {
                // Server truth, never the client's claim: a fresh, company-
                // scoped, TRACKED match index. A line claiming CostOnly is
                // re-matched below from its OWN GdNumber/HsCode against this —
                // the same resolution preview used — rather than merely
                // checking that the claimed OpeningStockBalanceId happens to
                // belong to this company. "Belongs to this company" is not
                // "is the match this line's own GD/HS would produce"; trusting
                // the former let a forged line write a real cost onto an
                // unrelated item under any HS code in the company. Tracked, so
                // the same instances this verifies against are the ones the
                // derived-cost step below mutates.
                var index = await BuildMatchIndexAsync(dto.CompanyId, tracking: true);

                // One ImportConsignment per GD, grouping on the same
                // case/whitespace-insensitive key the matcher used, so a sheet
                // that repeats "kapw-1" and "KAPW-1" across rows is one
                // consignment, not two colliding on the unique index.
                var consignmentsByGd = new Dictionary<string, ImportConsignment>(StringComparer.OrdinalIgnoreCase);
                foreach (var group in lines.GroupBy(l => l.GdNumber.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    if (appendTo != null)
                    {
                        consignmentsByGd[group.Key] = appendTo;
                        continue;
                    }
                    var gdDate = group.Select(l => l.GdDate).FirstOrDefault(d => d.HasValue);
                    var consignment = new ImportConsignment
                    {
                        CompanyId = dto.CompanyId,
                        GdNumber = Trim(group.First().GdNumber, 64),
                        GdDate = gdDate ?? DateTime.UtcNow.Date,
                        TotalCostExcludingTax = Money(group.Sum(l => l.Cost)),
                        TotalInputTax = Money(group.Sum(l => l.InputTax)),
                        TotalIncomeTax = Money(group.Sum(l => l.IncomeTax)),
                        TotalSellingValue = Money(group.Sum(l => l.SellingValue)),
                        // Stored so a later delete (Task 21) knows whether a
                        // matched line's cost was SET (Backfill) or ADDED
                        // (New Arrivals) without having to guess after the fact.
                        Mode = mode,
                        Notes = gdDate.HasValue
                            ? null
                            : "Declaration date was not on the sheet for this GD; the import date was used instead.",
                        CreatedAt = DateTime.UtcNow,
                    };
                    _db.ImportConsignments.Add(consignment);
                    consignmentsByGd[group.Key] = consignment;
                }

                // Consignments need their ids before the lines below can point
                // at them.
                await _db.SaveChangesAsync();

                var writtenLines = new List<ImportConsignmentLine>();
                var costedBalanceIds = new HashSet<int>();
                // Lines Task 15's opt-in flag resolved as genuinely new stock
                // — grouped and turned into ItemType + OpeningStockBalance
                // rows in the post-pass below (CreateMissingStockAsync), once
                // every line's own entity (and therefore its recomputed
                // Cost/SellingValue) has been built.
                var newStockLines = new List<(ImportConsignmentLine Entity, NewStockGroupKey Key, GdCostingLineDto Line)>();

                // Every line that will WRITE is re-checked here against the same
                // rules the preview showed (GdLineRules + the book rules), whatever
                // the request claims about them. Collected across the whole set
                // and refused together, so the message names every row at once.
                var lookups = await LoadNewItemLookupsAsync(lines.Select(l => l.HsCode));
                var today = DateTime.UtcNow.Date;
                var refused = new List<(int Row, string Message)>();
                var newStockDtos = new List<GdCostingLineDto>();

                foreach (var line in lines)
                {
                    var consignment = consignmentsByGd[line.GdNumber.Trim()];
                    var disposition = GdCostingDispositionNames.Parse(line.Disposition);
                    string? dispositionNote = null;
                    int? balanceIdToWrite = null;
                    NewStockGroupKey? newStockKey = null;

                    // Server truth, including the name tie-break and a chosen
                    // candidate -- a choice counts only if it is one of THIS
                    // company's candidates for THIS line's own GD / HS code.
                    var lineMatch = Match(line.GdNumber, line.HsCode, line.Description, index,
                        mode == GdCostingImportModeNames.NewArrivals);
                    var lineChoice = ValidChoice(lineMatch, line.ChosenOpeningStockBalanceId);
                    var resolved = Effective(lineMatch, lineChoice, line.AsNewItem && lineChoice == null);

                    if (line.LeaveOut)
                    {
                        // Recorded, so the GD's own record is complete, but it
                        // touches nothing on the books.
                        disposition = GdCostingDisposition.Skipped;
                        dispositionNote = LeftOutNote;
                    }
                    else if (disposition == GdCostingDisposition.StockPosted)
                    {
                        if (!dto.CreateMissingStock)
                        {
                            // A caller that did not ask for new stock: recorded,
                            // told, and not silently dropped.
                            disposition = GdCostingDisposition.Skipped;
                            dispositionNote = NotAskedNote;
                        }
                        else if (!line.ConfirmNewStock && resolved.Count == 0)
                        {
                            // Asking for new stock in general is not agreeing to
                            // THIS line becoming stock: each one is confirmed on
                            // its own, or it is recorded and left alone.
                            disposition = GdCostingDisposition.Skipped;
                            dispositionNote = NotConfirmedNote;
                        }
                        else
                        {
                            // Opted in (Task 15). Never trust "this is new
                            // stock" from the client either — re-run the same
                            // server-truth Match() a CostOnly claim already
                            // gets (Task 10 fix round 1). Only a line the
                            // server's OWN index finds NOTHING for may create
                            // anything; anything else is resolved exactly as
                            // a forged CostOnly claim already is, whatever
                            // the client's disposition said.
                            var freshCandidates = resolved;
                            if (freshCandidates.Count == 0)
                            {
                                // Genuinely new stock. Disposition stays
                                // StockPosted; the item type and opening
                                // balance are resolved in the post-pass below
                                // — a group sharing one (HsCode, Name) target
                                // needs every member's own recomputed figures
                                // before it can total them.
                                newStockKey = new NewStockGroupKey(
                                    GdCostingMapping.CleanHsCode(line.HsCode),
                                    NormalizeItemName(line.Description));
                            }
                            else if (freshCandidates.Count > 1)
                            {
                                disposition = GdCostingDisposition.Ambiguous;
                                var names = freshCandidates
                                    .Select(id => index.Balances.TryGetValue(id, out var b) ? (b.ItemType?.Name ?? $"item #{id}") : $"item #{id}")
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                                    .ToList();
                                dispositionNote = $"Matches more than one opening balance under HS code {line.HsCode}: {string.Join(", ", names)}. No cost was written — resolve manually.";
                            }
                            else
                            {
                                // The server's own match disagrees with the
                                // client's "unmatched" claim — this is a
                                // CostOnly line, not a new one, whatever the
                                // client said.
                                disposition = GdCostingDisposition.CostOnly;
                                balanceIdToWrite = freshCandidates[0];
                            }
                        }
                    }
                    else if (disposition == GdCostingDisposition.CostOnly)
                    {
                        // Never trust the claimed OpeningStockBalanceId on its
                        // own — re-run the SAME match this line's own
                        // GdNumber/HsCode would produce against the fresh,
                        // company-scoped index, and require the claim to be
                        // the SOLE result. Anything else is a claim that does
                        // not hold up against this company's own records —
                        // whether that is a stale preview, an edited request,
                        // a deleted balance, or a line pointed at an unrelated
                        // item under a different HS code entirely.
                        var candidates = resolved;

                        if (candidates.Count == 1 && line.OpeningStockBalanceId == candidates[0])
                        {
                            balanceIdToWrite = candidates[0];
                        }
                        else if (candidates.Count > 1)
                        {
                            disposition = GdCostingDisposition.Ambiguous;
                            var names = candidates
                                .Select(id => index.Balances.TryGetValue(id, out var b) ? (b.ItemType?.Name ?? $"item #{id}") : $"item #{id}")
                                .Distinct(StringComparer.OrdinalIgnoreCase)
                                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                                .ToList();
                            dispositionNote = $"Matches more than one opening balance under HS code {line.HsCode}: {string.Join(", ", names)}. No cost was written — resolve manually.";
                        }
                        else
                        {
                            disposition = GdCostingDisposition.Skipped;
                            dispositionNote = "The claimed opening balance does not match this line's own GD number and HS code, re-checked against this company's own records. Nothing was written for this line.";
                        }
                    }
                    else if (disposition == GdCostingDisposition.Ambiguous && resolved.Count == 1)
                    {
                        // Settled by the server itself -- the operator's valid
                        // choice among the candidates, or the name tie-break -- so
                        // it lands on that balance like any verified match.
                        disposition = GdCostingDisposition.CostOnly;
                        balanceIdToWrite = resolved[0];
                    }
                    else if (disposition == GdCostingDisposition.Ambiguous)
                    {
                        var trimmedNote = Trim(line.MatchNote, 500);
                        dispositionNote = trimmedNote.Length > 0
                            ? trimmedNote
                            : "Matches more than one opening balance. No cost was written.";
                    }
                    else
                    {
                        var trimmedNote = Trim(line.MatchNote, 500);
                        dispositionNote = trimmedNote.Length > 0 ? trimmedNote : null;
                    }

                    // Server truth for the money, too: recompute from this
                    // line's OWN raw inputs via the same calculator preview
                    // used, rather than trusting the echoed Cost/SalesTax/
                    // Ast/IncomeTax/SellingValue. A mismatch does not fail the
                    // line — the recomputed figures are used and it is noted,
                    // never silently accepted either way.
                    var computed = ImportCostingCalculator.Compute(new ImportCostingCalculator.ImportCostingInput(
                        AssessedValue: line.AssessedValue,
                        CustomsDuty: line.CustomsDuty,
                        Acd: line.Acd,
                        RegulatoryDuty: line.RegulatoryDuty,
                        Others: line.Others,
                        SalesTaxRate: line.SalesTaxRate,
                        AstRate: line.AstRate,
                        IncomeTaxRate: line.IncomeTaxRate,
                        AddOnProfit: line.AddOnProfit));

                    if (Math.Abs(computed.Cost - line.Cost) > 0.01m
                        || Math.Abs(computed.SellingValue - line.SellingValue) > 0.01m)
                    {
                        const string mismatch = "The submitted cost figures did not match this line's own raw inputs; the recomputed figures were used instead.";
                        dispositionNote = string.IsNullOrEmpty(dispositionNote) ? mismatch : $"{dispositionNote} {mismatch}";
                    }

                    // A genuine sheet-stated selling-value override is
                    // legitimate data an operator typed by hand (nine of
                    // PAK's 83 lines rely on one) — kept as-is rather than
                    // "corrected" by the recompute, which only touches the
                    // DERIVED figures.
                    var sellingValue = line.SheetSellingValue.HasValue
                        ? Money(line.SheetSellingValue.Value)
                        : Money(computed.SellingValue);

                    var entity = new ImportConsignmentLine
                    {
                        ImportConsignmentId = consignment.Id,
                        SourceRow = line.SourceRow,
                        ClaimMonth = line.ClaimMonth is { } lineClaim
                            ? new DateTime(lineClaim.Year, lineClaim.Month, 1)
                            : fifoCompany && line.GdDate is { } gdDay ? new DateTime(gdDay.Year, gdDay.Month, 1) : null,
                        DescriptionOnSheet = Trim(line.Description, 300),
                        HsCode = string.IsNullOrWhiteSpace(line.HsCode) ? null : Trim(line.HsCode, 20),
                        Quantity = line.Quantity,
                        Unit = string.IsNullOrWhiteSpace(line.Unit) ? null : Trim(line.Unit, 50),
                        // Money fields go through the same 2dp rounding as
                        // everywhere else in this codebase, rather than
                        // leaning on SQL Server to truncate a sheet cell's
                        // extra decimal places silently at insert time.
                        AssessedValue = Money(line.AssessedValue),
                        CustomsDuty = Money(line.CustomsDuty),
                        Acd = Money(line.Acd),
                        RegulatoryDuty = Money(line.RegulatoryDuty),
                        Others = Money(line.Others),
                        SalesTaxRate = line.SalesTaxRate,
                        AstRate = line.AstRate,
                        IncomeTaxRate = line.IncomeTaxRate,
                        AddOnProfit = Money(line.AddOnProfit),
                        CostExcludingTax = Money(computed.Cost),
                        SellingValueExcludingTax = sellingValue,
                        Disposition = disposition,
                        DispositionNote = Trim(dispositionNote, 500) is { Length: > 0 } dn ? dn : null,
                        // Only a VERIFIED match earns an ItemTypeId — this
                        // reads the server's own re-resolution above, never
                        // the client's claim.
                        ItemTypeId = balanceIdToWrite.HasValue ? index.Balances[balanceIdToWrite.Value].ItemTypeId : null,
                        OpeningStockBalanceId = balanceIdToWrite,
                        CreatedAt = DateTime.UtcNow,
                    };
                    _db.ImportConsignmentLines.Add(entity);
                    writtenLines.Add(entity);

                    if (disposition == GdCostingDisposition.CostOnly && balanceIdToWrite.HasValue)
                        costedBalanceIds.Add(balanceIdToWrite.Value);

                    if (newStockKey.HasValue)
                        newStockLines.Add((entity, newStockKey.Value, line));

                    // Only a line that WRITES is held to the rules: a left-out,
                    // unmatched-and-not-asked-for or ambiguous line is recorded
                    // and changes nothing, so it cannot bring stock up wrong.
                    var writes = (disposition == GdCostingDisposition.CostOnly && balanceIdToWrite.HasValue)
                                 || newStockKey.HasValue;
                    if (writes)
                    {
                        var matchedBalance = balanceIdToWrite.HasValue ? index.Balances[balanceIdToWrite.Value] : null;
                        foreach (var p in LineProblems(line, matchedBalance, newStockKey.HasValue, lookups, today, out _))
                            refused.Add((line.SourceRow, p.Message));
                        if (newStockKey.HasValue) newStockDtos.Add(line);
                    }
                }

                foreach (var (l, p) in SameNewItemUnitProblems(newStockDtos))
                    refused.Add((l.SourceRow, p.Message));
                if (refused.Count > 0)
                    throw new InvalidOperationException(RefusalMessage(refused));

                // Figures are derived here from the WRITTEN entities' own
                // (server-recomputed, verified) Cost/Quantity/SellingValue —
                // never from the client's claimed DerivedActualCost, and
                // never from the client's raw Cost either, now that each
                // line's CostExcludingTax above is itself the recomputed
                // figure. Each is an AGGREGATE over however many lines
                // matched one balance; trusting a per-line copy of a shared
                // figure invites a "last line wins" bug the moment two lines
                // disagree.
                // New Arrivals: the goods come in as their OWN movement, dated at
                // the GD (see WriteArrivalMovementsAsync), never folded into the
                // opening balance -- folded in, the FIFO walk can only call them
                // "opening, not traced to a GD", and a later stock-sheet
                // restatement replaces and rescales whatever the opening holds.
                var arrivals = new List<(ImportConsignmentLine Entity, int ItemTypeId)>();
                foreach (var balanceId in costedBalanceIds)
                {
                    var balance = index.Balances[balanceId];
                    var matching = writtenLines.Where(e =>
                        e.Disposition == GdCostingDisposition.CostOnly && e.OpeningStockBalanceId == balanceId).ToList();

                    if (mode == GdCostingImportModeNames.NewArrivals)
                    {
                        foreach (var e in matching) arrivals.Add((e, balance.ItemTypeId));
                        continue;
                    }

                    var totalCost = matching.Sum(e => e.CostExcludingTax);
                    var totalQty = matching.Sum(e => e.Quantity);

                    // Snapshot before either branch writes. Backfill OVERWRITES
                    // the cost outright, so without this there is no record
                    // anywhere of what the figure had been -- the single
                    // question this audit trail exists to answer.
                    var costedBefore = new StockFigures(
                        balance.Quantity, balance.ActualCostExcludingTax, balance.ValueExcludingTax);
                    var costedGdNumbers = string.Join(", ", matching
                        .Select(e => consignmentsByGd.Values.FirstOrDefault(c => c.Id == e.ImportConsignmentId)?.GdNumber)
                        .Where(g => !string.IsNullOrWhiteSpace(g))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(g => g, StringComparer.OrdinalIgnoreCase));

                    {
                        // Backfill (default, and byte-identical to every
                        // release before this one): this GD is pricing stock
                        // ALREADY on the books. SET the cost from this GD's
                        // own unit cost applied to the WHOLE balance
                        // quantity; Quantity and ValueExcludingTax are never
                        // touched. Same formula as preview's Backfill branch,
                        // applied to exactly the lines that verified as
                        // cost-only for this balance.
                        var unitCost = totalQty != 0m ? totalCost / totalQty : 0m;
                        balance.ActualCostExcludingTax = Math.Round(unitCost * balance.Quantity, 2, MidpointRounding.AwayFromZero);
                    }

                    await _costAudit.RecordAsync(
                        dto.CompanyId, balance.ItemTypeId, balance.Id, userId,
                        StockCostChangeSources.GdCostingImport, costedGdNumbers,
                        costedBefore,
                        new StockFigures(balance.Quantity, balance.ActualCostExcludingTax, balance.ValueExcludingTax),
                        note: mode == GdCostingImportModeNames.NewArrivals
                            ? $"New Arrivals: {matching.Count} GD line(s) added {totalQty:0.####} unit(s) at a landed cost of {totalCost:N2}."
                            : $"Backfill: {matching.Count} GD line(s) priced {totalQty:0.####} unit(s) at {totalCost:N2}; "
                              + $"that unit cost was applied to the balance's own {balance.Quantity:0.####} unit(s).",
                        importConsignmentId: matching[0].ImportConsignmentId);
                }

                // Task 15, opt-in only: lines the server independently proved
                // touch nothing on the books become new stock here — never
                // inline in the loop above, because a group sharing one
                // (HsCode, Name) target needs every member's own recomputed
                // Cost/SellingValue collected first.
                var asArrivals = mode == GdCostingImportModeNames.NewArrivals;
                var (itemTypesCreated, itemTypesAdopted, openingBalancesCreated, newStockValue) =
                    await CreateMissingStockAsync(dto.CompanyId, newStockLines, userId, asArrivals);
                if (asArrivals)
                    foreach (var (entity, _, _) in newStockLines)
                        if (entity.Disposition == GdCostingDisposition.StockPosted && entity.ItemTypeId is int nid)
                            arrivals.Add((entity, nid));
                var arrivalMovements = await WriteArrivalMovementsAsync(
                    dto.CompanyId, arrivals, consignmentsByGd.Values.ToList());

                // The value that stock brought onto the books belongs on the
                // Inventory control account, the same way a stock sheet's does.
                // Inside the transaction, so a rollback takes the account back
                // with everything else.
                var inventoryOpeningPosted =
                    await PostCreatedStockToInventoryAsync(dto.CompanyId, newStockValue, result);

                // Costing rewrites what stock is WORTH, and new opening balances
                // change the pool every later sale is costed from — so the
                // monthly stock-relief entries are recomputed from the start.
                // Null rather than a date: a costing run can touch balances of
                // any vintage, and these books are small enough that a full
                // recompute is cheaper than working out the earliest one.
                await _posting.PostInventoryPeriodsAsync(dto.CompanyId, null);

                var run = new ImportRun
                {
                    CompanyId = dto.CompanyId,
                    Kind = ImportKinds.GdCosting,
                    ImportProfileId = dto.ImportProfileId,
                    ProfileVersion = dto.ProfileVersion,
                    FileSha256 = (dto.FileSha256 ?? "").Trim().ToLowerInvariant(),
                    OriginalFileName = Trim(dto.FileName, 400),
                    FileSizeBytes = dto.FileSizeBytes,
                    CountsJson = JsonSerializer.Serialize(new Dictionary<string, int>
                    {
                        ["consignments"] = consignmentsByGd.Count,
                        ["lines"] = writtenLines.Count,
                        ["balancesCosted"] = costedBalanceIds.Count,
                        ["itemTypesCreated"] = itemTypesCreated,
                        ["itemTypesAdopted"] = itemTypesAdopted,
                        ["openingBalancesCreated"] = openingBalancesCreated,
                    }),
                    ImportedByUserId = userId,
                    ImportedAt = DateTime.UtcNow,
                };
                _db.ImportRuns.Add(run);
                await _db.SaveChangesAsync();

                // Stamped after the run exists, inside the same transaction, so
                // a line or consignment never carries a null pointing at
                // nothing (brief, Task 10 step 4).
                foreach (var line in writtenLines) line.ImportRunId = run.Id;
                // An appended-to GD keeps the run that first recorded it.
                if (appendTo == null)
                    foreach (var consignment in consignmentsByGd.Values) consignment.ImportRunId = run.Id;
                await _db.SaveChangesAsync();

                // GL posting (Task 20). New Arrivals only — a Backfill GD is
                // re-pricing stock already accounted for, so posting its tax
                // and liability now would claim tax in the wrong period and
                // invent a payable settled long ago (full reasoning on
                // IPostingService.PostImportConsignmentAsync itself). Inside
                // the SAME transaction as everything above: a posting failure
                // must roll the whole commit back — a consignment recorded
                // with no entry, or an entry with no consignment, is worse
                // than a refused import.
                var postedEntries = new List<GdCostingJournalEntryDto>();
                if (mode == GdCostingImportModeNames.NewArrivals && appendTo == null)
                {
                    foreach (var consignment in consignmentsByGd.Values)
                        await _posting.PostImportConsignmentAsync(consignment);

                    // Read back what actually posted rather than assuming every
                    // consignment did — PostImportConsignmentAsync is a no-op
                    // when GL posting is off for this company, or when every
                    // line in a given GD is Skipped/Ambiguous, so this can
                    // legitimately come back shorter than consignmentsByGd.
                    var consignmentIds = consignmentsByGd.Values.Select(c => c.Id).ToList();
                    var gdNumberByConsignmentId = consignmentsByGd.Values
                        .ToDictionary(c => c.Id, c => c.GdNumber);
                    var posted = await _db.JournalEntries.AsNoTracking()
                        .Where(e => e.CompanyId == dto.CompanyId
                                 && e.SourceDocType == SourceDocType.ImportConsignment
                                 && e.SourceDocId.HasValue
                                 && consignmentIds.Contains(e.SourceDocId.Value))
                        .Select(e => new { e.Id, e.SourceDocId, Total = e.Lines.Sum(l => l.Debit) })
                        .ToListAsync();
                    foreach (var p in posted)
                        postedEntries.Add(new GdCostingJournalEntryDto
                        {
                            JournalEntryId = p.Id,
                            GdNumber = gdNumberByConsignmentId.GetValueOrDefault(p.SourceDocId!.Value, ""),
                            Amount = p.Total,
                        });
                }

                // Audited inside the transaction, so the row exists exactly when
                // the GD does. A revision's appended lines are audited by the
                // revision itself.
                if (appendTo == null)
                    await _audit.LogAsync(new AuditLog
                    {
                        Timestamp = DateTime.UtcNow,
                        Level = "Information",
                        UserName = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(),
                        HttpMethod = "POST",
                        RequestPath = "/api/spreadsheet-import/gd-costing/commit",
                        StatusCode = 200,
                        ExceptionType = "GD_COSTING_SAVE",
                        // Each save is its own action: never folded into an earlier
                        // row by the 24h dedup (built for error floods).
                        Fingerprint = Guid.NewGuid().ToString("N"),
                        Message = $"GD costing saved for company {dto.CompanyId} ({mode}) from {run.OriginalFileName}: " +
                                  $"GD {string.Join(", ", consignmentsByGd.Values.Select(c => $"{c.GdNumber} (#{c.Id})"))}, {writtenLines.Count} line(s)",
                        CompanyId = dto.CompanyId,
                    });

                if (tx != null) await tx.CommitAsync();

                // A back-dated GD lands before its items' last stock-sheet match or
                // value correction, which then leaves its units short or valued at
                // nil (AY, 2026-10-22). Re-match this GD's own items now, with the
                // same plan the Stock page's late-GD panel runs. It is part of
                // entering the GD, so it needs no permission beyond the GD's own;
                // quantities never move. If it cannot (a closed month, stock not
                // traced to a GD), the GD stays saved and the panel is the fallback.
                var gdItems = writtenLines.Where(l => l.StockMovementId != null && l.ItemTypeId != null)
                    .Select(l => l.ItemTypeId!.Value).Distinct().ToList();
                result.ArrivalItemTypeIds = gdItems;
                // Inside a revision the re-match waits for the revision's own commit.
                if (gdItems.Count > 0 && appendTo == null)
                {
                    try
                    {
                        var userName = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync();
                        var fix = await _restatements.RestateLateGdsAsync(dto.CompanyId, userId, userName, commit: true,
                            gdItems, "/api/spreadsheet-import/gd-costing/commit");
                        if (fix.Committed)
                        {
                            result.StockSheetMatchesUpdated = fix.Items.Count;
                            result.StockSheetMatchMessage = fix.Messages.FirstOrDefault();
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Company {CompanyId}: the GD was saved but its late-GD re-match was not applied.", dto.CompanyId);
                    }
                }

                // Arrivals dated inside a stock-sheet match leave it short until
                // it is updated; count them so the screen can offer the fix.
                // Items with a late GD. Whether their value actually moved is the
                // Stock check's call (GET backdated-gds), which the result panel
                // asks -- most such items are valued right, so no message here.
                result.StockSheetMatchItems = (await BackdatedGdRestatement.FindAsync(_db, dto.CompanyId)).Count;

                result.ImportRunId = run.Id;
                result.ConsignmentsWritten = consignmentsByGd.Count;
                result.LinesWritten = writtenLines.Count;
                result.BalancesCosted = costedBalanceIds.Count;
                result.LinesSkipped = writtenLines.Count(l => l.Disposition == GdCostingDisposition.Skipped);
                result.LinesAmbiguous = writtenLines.Count(l => l.Disposition == GdCostingDisposition.Ambiguous);
                // Includes StockPosted now too — that disposition only ever
                // reaches a written line when Task 15's flag actually created
                // stock from it, so its cost was just as much "written" as a
                // CostOnly line's. Under the default (flag off) behaviour no
                // line can carry StockPosted here, so this is unchanged then.
                result.TotalCostExcludingTax = Money(
                    writtenLines.Where(l => l.Disposition == GdCostingDisposition.CostOnly
                                          || l.Disposition == GdCostingDisposition.StockPosted)
                        .Sum(l => l.CostExcludingTax));
                result.ItemTypesCreated = itemTypesCreated;
                result.ItemTypesAdopted = itemTypesAdopted;
                result.OpeningBalancesCreated = openingBalancesCreated;
                result.InventoryOpeningPosted = inventoryOpeningPosted;
                result.JournalEntries = postedEntries;
                result.TotalPosted = Money(postedEntries.Sum(e => e.Amount));

                if (arrivalMovements > 0)
                    result.Messages.Add($"{arrivalMovements} GD line(s) brought into stock as arrivals dated at their GD, each traced to its GD.");
                else if (result.BalancesCosted > 0)
                    result.Messages.Add($"{result.BalancesCosted} opening balance(s) received an actual cost.");
                var notAsked = writtenLines.Count(l =>
                    l.Disposition == GdCostingDisposition.Skipped && l.DispositionNote == NotAskedNote);
                if (notAsked > 0)
                    result.Messages.Add($"{notAsked} line(s) had no stock on the books and were not brought in: new stock was not asked for.");
                var leftOut = writtenLines.Count(l =>
                    l.Disposition == GdCostingDisposition.Skipped && l.DispositionNote == LeftOutNote);
                if (leftOut > 0)
                    result.Messages.Add($"{leftOut} line(s) were left out as asked. Their goods did not come into stock.");
                if (openingBalancesCreated > 0 || itemTypesCreated > 0 || itemTypesAdopted > 0)
                    result.Messages.Add(
                        $"{openingBalancesCreated} opening balance(s) created for unmatched lines ({itemTypesCreated} new item type(s) created, {itemTypesAdopted} adopted from the HS code master).");
                if (result.LinesAmbiguous > 0)
                    result.Messages.Add($"{result.LinesAmbiguous} line(s) matched more than one opening balance and were left unresolved.");
                if (result.JournalEntries.Count > 0)
                    result.Messages.Add(
                        $"{result.JournalEntries.Count} journal entr{(result.JournalEntries.Count == 1 ? "y" : "ies")} posted to the general ledger, totalling {result.TotalPosted:N2}.");

                _logger.LogInformation(
                    "GD costing import into company {CompanyId}: {Consignments} consignments, {Lines} lines, {Costed} balances costed, {ItemTypesCreated} item types created, {BalancesCreated} balances created",
                    dto.CompanyId, result.ConsignmentsWritten, result.LinesWritten, result.BalancesCosted,
                    itemTypesCreated, openingBalancesCreated);

                return result;
            }
            catch
            {
                // A half-imported consignment set is worse than none — roll
                // back everything rather than leave some lines written and
                // others not.
                if (tx != null) await tx.RollbackAsync();
                throw;
            }
        }

        // ── New stock (Task 15, opt-in) ─────────────────────────────────────

        /// <summary>
        /// Case- and trim-insensitive key for grouping lines that would
        /// create or reuse the SAME item type. Both fields are normalised
        /// before construction (not compared with a custom comparer at use
        /// time) so the record's own default equality — which is ordinal —
        /// is already the right comparison, mirroring the CI+ANSI-PadSpace
        /// collation the (Name, HSCode) unique index itself compares under.
        /// An ordinal check against UN-normalised values here is exactly the
        /// anti-pattern CLAUDE.md calls out elsewhere: a name the index would
        /// treat as a duplicate ("X" vs "X " vs "x") read as three different
        /// groups.
        /// </summary>
        private readonly record struct NewStockGroupKey(string HsCode, string NormalizedName);

        private static string NormalizeItemName(string? name) => (name ?? "").Trim().ToUpperInvariant();

        /// <summary>
        /// Turns lines re-verified above as touching nothing on the books
        /// into new stock: one ItemType (reused, adopted, or created — see
        /// below) and one OpeningStockBalance per distinct (HS code, name)
        /// target, grouping lines that share a target exactly as the
        /// CostOnly aggregation in <see cref="CommitAsync"/> groups lines
        /// that share a balance. Runs inside the caller's own transaction —
        /// nothing here opens or commits one.
        ///
        /// No StockMovement, no GL entry, no Company.GlLockDate: this is an
        /// OPENING position, not a live movement (brief part B) — the same
        /// boundary <see cref="IGdCostingImportService"/>'s own doc comment
        /// already draws around the CostOnly path.
        ///
        /// It DOES report the selling value it brought onto the books, so the
        /// caller can put that on the Inventory control account's opening
        /// balance — see <see cref="PostCreatedStockToInventoryAsync"/>. That
        /// is an opening balance, not a journal entry, so the boundary above
        /// still holds.
        /// </summary>
        private async Task<(int Created, int Adopted, int BalancesCreated, decimal ValueCreated)>
            CreateMissingStockAsync(
            int companyId,
            List<(ImportConsignmentLine Entity, NewStockGroupKey Key, GdCostingLineDto Line)> newStockLines,
            int userId,
            bool asArrivals = false)
        {
            if (newStockLines.Count == 0) return (0, 0, 0, 0m);

            var itemTypesCreated = 0;
            var itemTypesAdopted = 0;
            var openingBalancesCreated = 0;
            var valueCreated = 0m;

            var groups = newStockLines.GroupBy(t => t.Key).ToList();

            // Resolved per group: the ItemType to use (existing, adopted, or
            // brand new) and its members. ItemTypes are created and flushed
            // FIRST, in their own SaveChanges round, because
            // OpeningStockBalance.ItemTypeId needs a REAL id — like every FK
            // on ImportConsignmentLine itself, there is no navigation
            // property here for EF to fix up automatically (see that
            // entity's own doc comment for why ItemTypeId/OpeningStockBalanceId
            // stay plain columns).
            var resolved = new List<(ItemType ItemType, List<(ImportConsignmentLine Entity, GdCostingLineDto Line)> Members)>();

            // One DB round trip per distinct HS code in this batch, not per
            // group — several groups can legitimately share an HS code under
            // different product names (CLAUDE.md 5b-3: one tariff line can
            // carry several products).
            var candidatesByHs = new Dictionary<string, List<ItemType>>();

            foreach (var g in groups)
            {
                var key = g.Key;
                var members = g.Select(t => (t.Entity, t.Line)).ToList();

                if (key.NormalizedName.Length == 0)
                {
                    // No description on the sheet to name a new item after —
                    // never invent one. Skipped with a reason instead of a
                    // silent, nameless ItemType (the same "resolves to
                    // NOTHING rather than a guess" rule advance/further tax
                    // already follow — CLAUDE.md 5b-5/5b-10).
                    const string reason = "This line has no description, so a new item type could not be named. Nothing was created.";
                    foreach (var (entity, _) in members)
                    {
                        entity.Disposition = GdCostingDisposition.Skipped;
                        entity.ItemTypeId = null;
                        entity.OpeningStockBalanceId = null;
                        entity.DispositionNote = Trim(
                            string.IsNullOrEmpty(entity.DispositionNote) ? reason : $"{entity.DispositionNote} {reason}", 500);
                    }
                    continue;
                }

                if (!candidatesByHs.TryGetValue(key.HsCode, out var hsCandidates))
                {
                    // NULL and "" are not the same key on the (Name, HSCode)
                    // unique index (SQL Server treats NULL as equal-to-NULL
                    // for uniqueness, so two un-coded items with the same
                    // name WOULD collide) — an empty cleaned code must look
                    // up NULL-coded rows, not skip the lookup.
                    hsCandidates = key.HsCode.Length == 0
                        ? await _db.ItemTypes.Where(it => !it.IsDeleted && it.HSCode == null).ToListAsync()
                        : await _db.ItemTypes.Where(it => !it.IsDeleted && it.HSCode == key.HsCode).ToListAsync();
                    candidatesByHs[key.HsCode] = hsCandidates;
                }

                // HS code AND name must both match to reuse a row — the same
                // HS code legitimately carries several distinct products
                // (CLAUDE.md 5b-3: "3923.2900" already named "PVC CARD COVER"
                // is not "EMPTY PLASTIC DISTRIBUTION BOX" under the same
                // code, just because the code matches).
                var existing = hsCandidates.FirstOrDefault(it => NormalizeItemName(it.Name) == key.NormalizedName);

                ItemType itemType;
                if (existing != null)
                {
                    itemType = existing;
                    // Adoption signal per CLAUDE.md 5b-2 is IsFavorite, never
                    // IsAutoGenerated (which is never cleared). Never rename
                    // a global placeholder — ItemType has no CompanyId, so a
                    // rename would be visible to every tenant, not just this
                    // company.
                    if (existing.IsAutoGenerated && !existing.IsFavorite)
                    {
                        existing.IsFavorite = true;
                        itemTypesAdopted++;
                    }
                }
                else
                {
                    var name = Trim(members[0].Line.Description, 300);
                    var unit = string.IsNullOrWhiteSpace(members[0].Line.Unit) ? null : Trim(members[0].Line.Unit, 50);
                    itemType = new ItemType
                    {
                        Name = name,
                        HSCode = key.HsCode.Length > 0 ? key.HsCode : null,
                        UOM = unit,
                        IsAutoGenerated = false,
                        IsFavorite = true,
                    };
                    _db.ItemTypes.Add(itemType);
                    itemTypesCreated++;

                    // Keep the free-text lookups every other typed-name save
                    // path feeds in sync (challan create/edit/import, bill
                    // update, item-type save) — both helpers are idempotent
                    // and race-safe, and route the collation-sensitive
                    // matching through the one place CLAUDE.md's anti-
                    // patterns list already calls out for this exact trap.
                    await ItemDescriptionRegistry.EnsureNamesAsync(_db, new[] { name });
                    if (unit != null) await UnitRegistry.EnsureNamesAsync(_db, new[] { unit });
                }

                resolved.Add((itemType, members));
            }

            if (resolved.Count == 0) return (itemTypesCreated, itemTypesAdopted, 0, 0m);

            // Flush new ItemTypes (and the IsFavorite adoption flips) so
            // every group below has a real ItemTypeId to point
            // OpeningStockBalance/ImportConsignmentLine at.
            await _db.SaveChangesAsync();

            foreach (var (itemType, members) in resolved)
            {
                // Register this company against the catalog row, mirroring
                // ItemTypeService's own EnsureRegisteredAsync (private there,
                // so reproduced here rather than shared). Belt-and-braces:
                // the OpeningStockBalance created just below already puts
                // this item type in ItemTypeRepository.CompanyItemTypeIds's
                // "openings" leg, so visibility does not actually depend on
                // this row — but every other path that gives a company a new
                // item type writes one regardless (CLAUDE.md 5b-2b), and a
                // registration that outlives one opening balance (should it
                // ever be edited away) is more robust than relying solely on
                // derived membership.
                await EnsureItemTypeRegisteredAsync(companyId, itemType.Id);

                var totalQty = members.Sum(m => m.Entity.Quantity);
                var totalCost = Money(members.Sum(m => m.Entity.CostExcludingTax));
                var totalValue = Money(members.Sum(m => m.Entity.SellingValueExcludingTax));
                // Quantity-weighted so one dominant line sets the rate when a
                // target is fed by more than one line — the common case is
                // exactly one line, which this reduces to that line's own
                // rate untouched.
                var rate = totalQty != 0m
                    ? Math.Round(members.Sum(m => m.Entity.Quantity * m.Line.SalesTaxRate) / totalQty, 2, MidpointRounding.AwayFromZero)
                    : Math.Round(members[0].Line.SalesTaxRate, 2, MidpointRounding.AwayFromZero);
                var asOfDate = members
                    .Select(m => m.Line.GdDate)
                    .Where(d => d.HasValue)
                    .Select(d => d!.Value)
                    .DefaultIfEmpty(DateTime.UtcNow.Date)
                    .Min();
                var gdNumbers = members
                    .Select(m => m.Line.GdNumber.Trim())
                    .Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var originNote = Trim($"Opening stock created from GD costing import: GD {string.Join(", ", gdNumbers)}.", 500);

                var balance = await _db.OpeningStockBalances
                    .FirstOrDefaultAsync(b => b.CompanyId == companyId && b.ItemTypeId == itemType.Id);
                // Zero on the create path, which is what "this item had no
                // position" has always meant here -- so the history reads as
                // 0 -> the imported figures rather than as an unexplained jump.
                var newStockBefore = balance == null
                    ? new StockFigures(0m, 0m, 0m)
                    : new StockFigures(balance.Quantity, balance.ActualCostExcludingTax, balance.ValueExcludingTax);
                // New Arrivals: the balance is only the item's anchor on this
                // company's books, opened EMPTY; the goods themselves come in as
                // a GD-dated movement (WriteArrivalMovementsAsync). Nothing is
                // added to it and no opening value is posted -- the GD's own
                // journal entry already debits Inventory, and posting the opening
                // as well debited it twice.
                if (balance == null && asArrivals)
                {
                    balance = new OpeningStockBalance
                    {
                        CompanyId = companyId,
                        ItemTypeId = itemType.Id,
                        Quantity = 0m,
                        ValueExcludingTax = 0m,
                        ActualCostExcludingTax = 0m,
                        SalesTaxRate = rate,
                        AsOfDate = asOfDate,
                        Notes = Trim($"Item first brought in by GD costing import (New goods arrived): GD {string.Join(", ", gdNumbers)}.", 500),
                        CreatedAt = DateTime.UtcNow,
                    };
                    _db.OpeningStockBalances.Add(balance);
                    openingBalancesCreated++;
                }
                else if (asArrivals)
                {
                    // An existing balance is left exactly as it is.
                }
                else if (balance == null)
                {
                    balance = new OpeningStockBalance
                    {
                        CompanyId = companyId,
                        ItemTypeId = itemType.Id,
                        Quantity = totalQty,
                        ValueExcludingTax = totalValue,
                        ActualCostExcludingTax = totalCost,
                        SalesTaxRate = rate,
                        AsOfDate = asOfDate,
                        Notes = originNote,
                        CreatedAt = DateTime.UtcNow,
                    };
                    _db.OpeningStockBalances.Add(balance);
                    openingBalancesCreated++;
                    valueCreated += totalValue;
                }
                else
                {
                    // Defensive only — brief part B/D's "if one somehow
                    // exists". Match() already proved this company had no
                    // balance under this HS code, so this should not be
                    // reachable in practice. Additive, never overwritten: an
                    // operator's existing figures are never silently
                    // replaced by this import (the same "never remove a
                    // balance it did not touch" caution CLAUDE.md 5b-3
                    // applies to a spreadsheet re-import).
                    balance.Quantity += totalQty;
                    balance.ValueExcludingTax = Money(balance.ValueExcludingTax + totalValue);
                    balance.ActualCostExcludingTax = Money(balance.ActualCostExcludingTax + totalCost);
                    balance.Notes = Trim($"{balance.Notes} | {originNote}".Trim(' ', '|'), 500);
                    // Value arriving on an EXISTING balance is just as new to
                    // the books as a created one, so it belongs on the
                    // Inventory account too.
                    valueCreated += totalValue;
                }

                await _costAudit.RecordAsync(
                    companyId, itemType.Id, balance.Id, userId,
                    StockCostChangeSources.GdCostingImport,
                    gdNumbers.Count > 0 ? string.Join(", ", gdNumbers) : null,
                    newStockBefore,
                    new StockFigures(balance.Quantity, balance.ActualCostExcludingTax, balance.ValueExcludingTax),
                    note: $"New stock created from {members.Count} unmatched GD line(s): "
                        + $"{totalQty:0.####} unit(s), landed cost {totalCost:N2}, selling value {totalValue:N2}.",
                    importConsignmentId: members[0].Entity.ImportConsignmentId);

                await _db.SaveChangesAsync();

                var successNote = members.Count > 1
                    ? $"New item type and opening stock balance created from this line, combined with {members.Count - 1} other line(s) under the same item."
                    : "New item type and opening stock balance created from this line.";
                foreach (var (entity, _) in members)
                {
                    entity.ItemTypeId = itemType.Id;
                    entity.OpeningStockBalanceId = balance.Id;
                    entity.DispositionNote = Trim(
                        string.IsNullOrEmpty(entity.DispositionNote) ? successNote : $"{entity.DispositionNote} {successNote}", 500);
                }
            }

            return (itemTypesCreated, itemTypesAdopted, openingBalancesCreated, Money(valueCreated));
        }

        /// <summary>
        /// New Arrivals: one inward <see cref="StockMovement"/> per GD line that
        /// brought goods in, dated at the GD date, carrying the line's selling
        /// value (the stock walk's value basis, exactly what the opening used to
        /// be credited with), its landed cost and its rate. The line's
        /// StockMovementId points back at it, which is what
        /// <c>StockCosting</c> reads to open a GD pool (CLAUDE.md 5b-17) -- the
        /// GD, its date, claim month and description travel with the stock from
        /// the day it lands. Returns how many movements were written.
        /// </summary>
        private async Task<int> WriteArrivalMovementsAsync(
            int companyId,
            List<(ImportConsignmentLine Entity, int ItemTypeId)> arrivals,
            List<ImportConsignment> consignments)
        {
            if (arrivals.Count == 0) return 0;
            // The lines must have ids first: each movement's SourceId IS its
            // line, and the feed resolves the GD number through it.
            await _db.SaveChangesAsync();
            var byId = consignments.ToDictionary(c => c.Id);
            var written = new List<(ImportConsignmentLine Entity, StockMovement Movement)>();
            foreach (var (entity, itemTypeId) in arrivals)
            {
                if (entity.Quantity <= 0m) continue;
                var consignment = byId[entity.ImportConsignmentId];
                var movement = new StockMovement
                {
                    CompanyId = companyId,
                    ItemTypeId = itemTypeId,
                    Direction = StockMovementDirection.In,
                    Quantity = entity.Quantity,
                    SourceType = StockMovementSourceType.ImportConsignment,
                    SourceId = entity.Id,
                    MovementDate = consignment.GdDate.Date,
                    UnitCostExcludingTax = entity.SellingValueExcludingTax / entity.Quantity,
                    ActualUnitCostExcludingTax = entity.CostExcludingTax / entity.Quantity,
                    SalesTaxRate = entity.SalesTaxRate,
                    Notes = Trim($"GD {consignment.GdNumber} arrived (row {entity.SourceRow})", 500),
                    CreatedAt = DateTime.UtcNow,
                };
                _db.StockMovements.Add(movement);
                written.Add((entity, movement));
            }
            await _db.SaveChangesAsync();
            foreach (var (entity, movement) in written) entity.StockMovementId = movement.Id;
            await _db.SaveChangesAsync();
            return written.Count;
        }

        /// <summary>
        /// Puts the value of the opening stock this import CREATED onto the
        /// company's Inventory control account, exactly as
        /// <c>OpeningStockImportService.PostInventoryValueAsync</c> does for a
        /// stock sheet. Without this the two importers disagree: a stock sheet
        /// reaches the Chart of Accounts and a GD costing sheet does not, so
        /// "Inventory on hand" silently understates the books by the value of
        /// every balance a costing import brought in (found on the importer
        /// production line 2026-09-17 — two companies, 3,028,198.61 between
        /// them).
        ///
        /// ADDITIVE on purpose. The account already carries whatever an
        /// earlier import put there, and
        /// <see cref="IAccountService.AdjustOpeningBalanceAsync"/> takes an
        /// ABSOLUTE figure — so the delta is added to the current opening
        /// rather than replacing it. Passing the raw value here would wipe the
        /// stock sheet's own contribution.
        ///
        /// Still no journal entry: an opening position is not a movement
        /// (see <see cref="CreateMissingStockAsync"/>). The contra side goes
        /// to Retained earnings inside AdjustOpeningBalanceAsync, so the
        /// opening balance sheet stays balanced without anything being posted
        /// here.
        /// </summary>
        private async Task<decimal> PostCreatedStockToInventoryAsync(
            int companyId, decimal valueCreated, GdCostingCommitResultDto result)
        {
            if (valueCreated <= 0m) return 0m;

            var inventory = await _db.Accounts.AsNoTracking()
                .Where(a => a.CompanyId == companyId
                         && a.ControlType == ControlType.Inventory
                         && a.IsActive)
                .OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.Name })
                .FirstOrDefaultAsync();

            if (inventory == null)
            {
                result.Messages.Add(
                    "No Inventory account was found, so the value of the new opening stock was not "
                    + "posted. Seed the chart of accounts, then set it by hand.");
                return 0m;
            }

            // Shared with the stock-sheet importer and the manual opening-balance
            // endpoint. Additive, and offsets to Retained earnings.
            await _posting.AdjustInventoryOpeningAsync(companyId, valueCreated);

            result.Messages.Add(
                $"{valueCreated:N2} added to {inventory.Name} for the opening stock this import created.");
            return valueCreated;
        }

        /// <summary>
        /// Records that <paramref name="companyId"/> has this catalog row on
        /// its books. Same idempotent shape as the private
        /// <c>ItemTypeService.EnsureRegisteredAsync</c> — reproduced here
        /// rather than shared, since that method is private to its own
        /// service. Does not call SaveChanges itself; the caller's own next
        /// round trip flushes it.
        /// </summary>
        private async Task EnsureItemTypeRegisteredAsync(int companyId, int itemTypeId)
        {
            var exists = await _db.CompanyItemTypeSettings
                .AnyAsync(s => s.CompanyId == companyId && s.ItemTypeId == itemTypeId);
            if (exists) return;
            _db.CompanyItemTypeSettings.Add(new CompanyItemTypeSetting
            {
                CompanyId = companyId,
                ItemTypeId = itemTypeId,
                UpdatedAt = DateTime.UtcNow,
            });
        }

        private static decimal Money(decimal value) =>
            Math.Round(value, 2, MidpointRounding.AwayFromZero);

        private static string Trim(string? value, int max)
        {
            var v = (value ?? "").Trim();
            return v.Length <= max ? v : v[..max];
        }
    }
}
