using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Models;
using MyApp.Api.Services.Interfaces;

namespace MyApp.Api.Services.Tax
{
    /// <summary>
    /// Default implementation. Talks to FbrService for live reference data,
    /// caches results aggressively (HS_UOM, SaleTypeToRate are expensive and
    /// change rarely), and delegates scenario rules to TaxScenarios.
    /// </summary>
    public class TaxMappingEngine : ITaxMappingEngine
    {
        private readonly IFbrService _fbr;
        private readonly AppDbContext _db;
        private readonly IFbrTokenProtector? _protector;
        private readonly ILogger<TaxMappingEngine>? _logger;

        // Cache keys are scoped per company because the FBR token is
        // per-company and PRAL bills the call. TTL is process lifetime —
        // a redeploy invalidates everything, which matches our weekly
        // deploy cadence.
        private static readonly ConcurrentDictionary<string, List<FbrUOMDto>> _hsUomCache = new();
        private static readonly ConcurrentDictionary<string, List<FbrSaleTypeRateDto>> _saleTypeRateCache = new();

        // FBR's HS_UOM endpoint requires an annexure id. 3 = "Sales of goods"
        // which covers >99 % of our use cases. Services / 6th-schedule items
        // would use 5/7 but we don't sell those today.
        private const int DefaultAnnexureId = 3;

        // PRAL's HS_UOM endpoint intermittently returns an empty array on the
        // first call for an otherwise-valid HS code (operators reported the
        // "no UOM found" warning for 8311.3000 clearing on the 2nd or 3rd
        // re-pick). Retry locally with a small backoff so the first
        // user-visible response is consistent. HS_UOM is an idempotent GET,
        // so retry is safe — the CLAUDE.md "no POST retries" rule only
        // covers /submit and /validate which can issue duplicate IRNs.
        private const int HsUomMaxAttempts = 3;
        private static readonly int[] HsUomBackoffMs = new[] { 0, 250, 600 };

        // FBR's SaleTypeToRate endpoint requires a transaction-type id.
        // 18 = "Goods sale" (the only one Hakimi uses). Reserved for future
        // override when other sectors come online (services, exports).
        private const int DefaultTransactionTypeId = 18;

        public TaxMappingEngine(
            IFbrService fbr,
            AppDbContext db,
            IFbrTokenProtector? protector = null,
            ILogger<TaxMappingEngine>? logger = null)
        {
            _fbr = fbr;
            _db = db;
            _protector = protector;
            _logger = logger;
        }

        // ─── HS_UOM ────────────────────────────────────────────────

        public async Task<List<FbrUOMDto>> GetValidUomsForHsCodeAsync(int companyId, string hsCode)
        {
            if (string.IsNullOrWhiteSpace(hsCode)) return new();

            var trimmed = hsCode.Trim();
            var key = $"{companyId}:{trimmed}";
            if (_hsUomCache.TryGetValue(key, out var cached)) return cached;

            // ── The local HS master first ────────────────────────────────────
            // This used to go straight to PRAL with the COMPANY's token, which
            // meant a company with FBR off (the normal case here) never got a
            // UOM back — even when the master already knew it. The Item Type
            // form reads its UOM through this method, so the field stayed empty
            // and the Update button, gated on a non-empty UOM, was permanently
            // disabled. Meanwhile /hscodes/{code}/uoms answered correctly from
            // the same master. Two lookups, one of them wrong.
            var master = await _db.HsCodes.AsNoTracking()
                .Where(h => h.Code == trimmed)
                .Select(h => new { h.Uom, h.FbrUomId })
                .FirstOrDefaultAsync();

            if (master?.FbrUomId != null && !string.IsNullOrWhiteSpace(master.Uom))
            {
                var known = new List<FbrUOMDto> { new() { UOM_ID = master.FbrUomId.Value, Description = master.Uom! } };
                _hsUomCache.TryAdd(key, known);
                return known;
            }

            // Retry-on-empty: PRAL occasionally returns an empty array on the
            // first call for a real HS code (operator-reported, see comment
            // on HsUomMaxAttempts). Second attempt almost always succeeds.
            // We only retry the empty case — a 4xx / 5xx surfaces as an
            // exception through Polly's HttpClient pipeline and never reaches
            // here, so this loop won't paper over real network failures.
            List<FbrUOMDto>? fresh = null;
            for (var attempt = 0; attempt < HsUomMaxAttempts; attempt++)
            {
                if (HsUomBackoffMs[attempt] > 0)
                    await Task.Delay(HsUomBackoffMs[attempt]);
                fresh = await _fbr.GetHSCodeUOMAsync(companyId, trimmed, DefaultAnnexureId);
                if (fresh != null && fresh.Count > 0)
                {
                    if (attempt > 0)
                        _logger?.LogWarning(
                            "PRAL HS_UOM returned empty on attempt 1 for HS {HsCode} (company {CompanyId}); recovered on attempt {Attempt}.",
                            trimmed, companyId, attempt + 1);
                    _hsUomCache.TryAdd(key, fresh);
                    return fresh;
                }
            }

            // ── Installation reference token ─────────────────────────────────
            // The company may legitimately have no token of its own; the
            // installation-wide read-only token exists precisely so reference
            // data still resolves. Never another tenant's token (audit H-9).
            var reference = await GetReferenceTokenAsync();
            if (!string.IsNullOrWhiteSpace(reference))
            {
                try
                {
                    var viaReference = await _fbr.FetchHsCodeUomWithTokenAsync(
                        reference!, trimmed, DefaultAnnexureId);
                    if (viaReference is { Count: > 0 })
                    {
                        _hsUomCache.TryAdd(key, viaReference);
                        return viaReference;
                    }
                }
                catch (Exception ex)
                {
                    // Non-fatal — the operator can still choose a unit by hand.
                    _logger?.LogWarning(ex, "Reference-token HS_UOM lookup failed for {HsCode}", trimmed);
                }
            }

            return fresh ?? new();
        }

        /// <summary>True when an installation-wide reference token exists, so a
        /// UOM lookup that came back empty really did reach FBR.</summary>
        private async Task<bool> HasReferenceTokenAsync()
            => !string.IsNullOrWhiteSpace(await GetReferenceTokenAsync());

        /// <summary>
        /// The installation-wide read-only FBR token, or null. Read here rather
        /// than through IHsCodeService because that service already depends on
        /// this engine, and taking the dependency back would close a cycle.
        /// </summary>
        private async Task<string?> GetReferenceTokenAsync()
        {
            if (_protector == null) return null;
            var row = await _db.SystemSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Key == SystemSettingKeys.FbrReferenceToken);
            if (row == null || string.IsNullOrWhiteSpace(row.Value)) return null;
            try { return _protector.Unprotect(row.Value); }
            catch { return null; }
        }

        public async Task<FbrUOMDto?> SuggestDefaultUomAsync(int companyId, string hsCode)
        {
            var uoms = await GetValidUomsForHsCodeAsync(companyId, hsCode);
            return uoms.FirstOrDefault();
        }

        // ─── SaleTypeToRate (used to validate the rate + sale-type combo) ───

        private async Task<List<FbrSaleTypeRateDto>> GetSaleTypeRatesAsync(
            int companyId, DateTime date, int? provinceCode)
        {
            var province = provinceCode ?? 0;
            var dateStr = date.ToString("yyyy-MM-dd");
            var key = $"{companyId}:{DefaultTransactionTypeId}:{province}:{dateStr}";
            if (_saleTypeRateCache.TryGetValue(key, out var cached)) return cached;

            var fresh = await _fbr.GetSaleTypeRatesAsync(
                companyId, dateStr, DefaultTransactionTypeId, province);
            if (fresh != null && fresh.Count > 0)
                _saleTypeRateCache.TryAdd(key, fresh);
            return fresh ?? new();
        }

        // ─── Resolve ───────────────────────────────────────────────

        public Task<TaxResolution> ResolveAsync(TaxResolutionInput input)
        {
            var notes = new List<string>();

            // 1) Find scenario — explicit code wins; otherwise infer from rate+buyer+sale type.
            var scenario = TaxScenarios.Find(input.ScenarioCode);
            if (scenario == null)
            {
                var isThirdSched = string.Equals(
                    input.SaleTypeOverride, "3rd Schedule Goods", StringComparison.OrdinalIgnoreCase);
                scenario = TaxScenarios.InferFromFacts(input.Rate, input.BuyerRegistrationType, isThirdSched);
                if (scenario != null)
                    notes.Add($"Inferred scenario {scenario.Code} from rate {input.Rate}% / {input.BuyerRegistrationType} / 3rd-Schedule={isThirdSched}.");
                else
                    notes.Add($"No scenario inferred; falling back to {TaxScenarios.DefaultCode}.");
            }
            scenario ??= TaxScenarios.Find(TaxScenarios.DefaultCode)!;

            // 2) Sale type — operator override wins (they may know the SRO better than us);
            //    otherwise the scenario fixes it.
            var saleType = !string.IsNullOrWhiteSpace(input.SaleTypeOverride)
                ? input.SaleTypeOverride!
                : scenario.SaleType;

            // 3) Rate — when the operator's bill rate doesn't match the scenario's
            //    canonical rate, prefer the operator's number (they're closer to the
            //    customer) but flag it so reviewers see the mismatch.
            var rate = input.Rate;
            if (rate != scenario.DefaultRate)
                notes.Add($"Bill rate {rate}% differs from scenario {scenario.Code} default ({scenario.DefaultRate}%).");

            // 4) SRO reference — required when rate ≠ 18% (FBR rule 0077). Scenario
            //    catalog supplies a known-good fallback (SN028 → Eighth Schedule
            //    Table 1 / serial 70).
            // The LINE wins over the scenario default, for the same reason the
            // sale-type override does above: the operator may know the
            // notification better than this table. Before this, a hand-entered
            // SroScheduleNo was dropped and the 0077 check below fired anyway.
            string? sroSchedule = !string.IsNullOrWhiteSpace(input.SroScheduleNo)
                ? input.SroScheduleNo!.Trim()
                : scenario.DefaultSroScheduleNo;
            string? sroItem = !string.IsNullOrWhiteSpace(input.SroItemSerialNo)
                ? input.SroItemSerialNo!.Trim()
                // The default serial is for the scenario's own rate. At another
                // one (solar panels, 10% under SN005) it names other goods and
                // FBR refuses it [0078], so the line must carry its own.
                : rate == scenario.DefaultRate ? scenario.DefaultSroItemSerialNo : null;
            if (!string.IsNullOrWhiteSpace(input.SroScheduleNo)
                && !string.Equals(input.SroScheduleNo!.Trim(), scenario.DefaultSroScheduleNo,
                                  StringComparison.OrdinalIgnoreCase))
                notes.Add($"SRO Schedule taken from the line (\"{sroSchedule}\"), not scenario {scenario.Code}'s default.");
            if (rate != 18m && string.IsNullOrEmpty(sroSchedule))
                notes.Add("Rate ≠ 18% but no SRO Schedule on the scenario — operator must set SroScheduleNo + SroItemSerialNo on the line.");

            return Task.FromResult(new TaxResolution(
                SaleType: saleType,
                Rate: rate,
                SroScheduleNo: sroSchedule,
                SroItemSerialNo: sroItem,
                ScenarioCode: scenario.Code,
                IsThirdSchedule: scenario.IsThirdSchedule,
                IsEndConsumerRetail: scenario.IsEndConsumerRetail,
                RequiresSroReference: scenario.RequiresSroReference,
                Notes: notes
            ));
        }

        // ─── Validation ────────────────────────────────────────────
        //
        // Mirrors what FBR rejects on its side, but locally — so the user
        // sees a single clear message instead of a cryptic 0052/0077/0102.

        public async Task<List<string>> ValidateCombinationAsync(
            TaxResolutionInput input, decimal lineTotal, decimal? retailPrice)
        {
            var errors = new List<string>();
            var resolved = await ResolveAsync(input);

            // (a) HS code is mandatory.
            if (string.IsNullOrWhiteSpace(input.HsCode))
                errors.Add("HS Code is required for FBR submission. [pre-flight 0019]");
            else
            {
                // (b) HS_UOM check — block locally what FBR would reject as 0099
                //     (UoM not allowed against the provided HS Code). FBR keeps a
                //     master mapping at HS_UOM(hs_code, annexure_id=3); this checks
                //     that the line's UoM is in that list before we round-trip.
                //     Skipped when FBR has no mapping for the code (newer HS codes
                //     return an empty list — let the live submission be the source
                //     of truth there) and when the line itself doesn't carry a UoM
                //     yet (handled by other validation).
                var validUoms = await GetValidUomsForHsCodeAsync(input.CompanyId, input.HsCode);
                if (validUoms.Count > 0
                    && (input.FbrUomId.HasValue || !string.IsNullOrWhiteSpace(input.Uom)))
                {
                    // Match on FbrUomId first (numeric, unambiguous) and fall
                    // back to a case-insensitive description match. FBR's
                    // descriptions vary in casing across endpoints ("KG" vs
                    // "Kg") so we normalise both sides.
                    bool ok = false;
                    if (input.FbrUomId.HasValue)
                        ok = validUoms.Any(u => u.UOM_ID == input.FbrUomId.Value);
                    // "Pcs" means "Numbers, pieces, units": the same alias rule the
                    // payload builder applies (FbrUomAliases), so a unit that
                    // passes here is the unit that reaches FBR.
                    if (!ok && !string.IsNullOrWhiteSpace(input.Uom))
                        ok = validUoms.Any(u => FbrUomAliases.SameUnit(input.Uom, u.Description));

                    if (!ok)
                    {
                        var allowed = string.Join(", ", validUoms.Select(u => u.Description));
                        var actual = !string.IsNullOrWhiteSpace(input.Uom)
                            ? $"'{input.Uom}'"
                            : $"FbrUOMId={input.FbrUomId}";
                        errors.Add(
                            $"UoM {actual} is not allowed for HS Code {input.HsCode}. " +
                            $"FBR accepts: {allowed}. " +
                            "Update the Item Type's UoM to one of these and re-save the bill. [pre-flight 0099]");
                    }
                }
            }

            // (c) SRO references, when the SCENARIO needs them (FBR 0077/0078).
            //
            // This used to fire on "rate != 18%", which is not the rule. FBR
            // REFUSES an SRO reference on an exempt sale ([0046]) and on a
            // zero-rated one ([0078]) — and both are 0%, so the old test
            // blocked, locally, two scenarios FBR accepts with the fields
            // empty. The scenario catalog is where that distinction lives.
            if (resolved.RequiresSroReference
                && string.IsNullOrWhiteSpace(resolved.SroScheduleNo))
            {
                errors.Add(
                    $"Sale type \"{resolved.SaleType}\" requires an SRO Schedule reference "
                    + $"at {resolved.Rate}%. [pre-flight 0077]");
            }

            // FBR pairs the two: a schedule with no serial is [0078].
            if (!string.IsNullOrWhiteSpace(resolved.SroScheduleNo)
                && string.IsNullOrWhiteSpace(resolved.SroItemSerialNo))
            {
                errors.Add(
                    $"SRO Schedule \"{resolved.SroScheduleNo}\" needs an SRO Item Serial No. "
                    + "[pre-flight 0078]");
            }

            // (d) 3rd Schedule items must have FixedNotifiedValueOrRetailPrice > 0
            //     (FBR 0090).
            if (resolved.IsThirdSchedule && (retailPrice ?? 0m) <= 0m)
                errors.Add("3rd Schedule items require Fixed/Notified Value or Retail Price (MRP × qty). [pre-flight 0090]");

            // (e) Line total must be > 0 (FBR 0021).
            if (lineTotal <= 0m)
                errors.Add("Line total must be greater than zero. [pre-flight 0021]");

            return errors;
        }

        // ─── HS-Code hints (UOM + rate + sale-type suggestions) ──────
        //
        // Single call the Item Type form makes when the operator types an
        // HS code. Returns enough context for the form to pre-fill UOM,
        // suggest a sale type, and show a rate options list.
        //
        // Three layers of suggestion, first non-empty wins:
        //   1) Live SaleTypeToRate (province + today) — authoritative rate
        //      list for goods sale (transactionType = 18)
        //   2) Company.FbrDefaultSaleType — operator-configured per-company
        //      preference
        //   3) Hard fallback — Goods at Standard Rate (default) at 18 %
        //
        // Catches a wider FBR validation surface BEFORE the bill is built,
        // so the operator never wonders "is 18 % right for this HS code?"
        public async Task<HsCodeHints> GetHsCodeHintsAsync(int companyId, string hsCode)
        {
            var notes = new List<string>();

            // Sequential by necessity: AppDbContext is not thread-safe
            // and every downstream call (GetValidUomsForHsCodeAsync,
            // GetSaleTypeRatesAsync) re-loads the company through the
            // same scoped _db via _companyRepo.GetByIdAsync to fetch the
            // FBR token. Running them in parallel triggers "A second
            // operation was started on this context instance" on any
            // cold-cache request. A prior attempt to parallelise here
            // (2026-05-14) caused 500s on /api/itemtypes/fbr-hints; if
            // we want the parallel-PRAL win, plumb the resolved company
            // / token through FbrService first so the inner DB reads
            // disappear, then it's safe to overlap.
            var company = await _db.Companies.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == companyId);

            var uoms = await GetValidUomsForHsCodeAsync(companyId, hsCode);
            var defaultUom = uoms.FirstOrDefault();

            // Nothing authoritative? Fall back to what this installation
            // already uses for neighbouring codes. That is the operator's own
            // data, not a guess about the tariff.
            var catalogUom = defaultUom == null
                ? await SuggestUomFromCatalogAsync(hsCode)
                : null;
            if (catalogUom != null)
                notes.Add($"No published unit for this code. Other items under heading {Heading(hsCode)} use \"{catalogUom}\", so that is suggested below.");

            var rateOptions = new List<RateOption>();
            if (company?.FbrProvinceCode != null)
            {
                try
                {
                    var rates = await GetSaleTypeRatesAsync(
                        companyId, DateTime.UtcNow.Date, company.FbrProvinceCode);
                    rateOptions = rates
                        .Select(r => new RateOption(r.RATE_ID, r.RATE_DESC, r.RATE_VALUE))
                        .ToList();
                    if (rateOptions.Count > 0)
                        notes.Add($"FBR returned {rateOptions.Count} valid rate option(s) for goods sale in this province today.");
                }
                catch
                {
                    // Only worth reporting to a company that actually submits:
                    // telling one with FBR switched off that a PRAL call failed
                    // is noise about a service it does not use.
                    if (company?.FbrEnabled == true)
                        notes.Add("Could not fetch live SaleTypeToRate (token / network) — falling back to company defaults.");
                }
            }
            else if (company?.FbrEnabled == true)
            {
                // Same reasoning: this note asks the operator to go and set an
                // FBR province. That is only an omission if they submit to FBR.
                // A company with FBR off is correctly configured as it stands,
                // and the HS path must never push them towards FBR setup
                // (CLAUDE.md 5b-2: nothing in the HS path is gated on FbrEnabled,
                // and equally nothing should nag about it).
                notes.Add("Company has no FBR province set — cannot query SaleTypeToRate. Set Province on the Company form to get authoritative rate options.");
            }

            // 2) HS-prefix heuristic — does this HS code fall into a
            //    well-known non-standard scenario (petroleum, EV, mobile,
            //    services, 3rd Schedule FMCG, etc.)? If yes, the scenario
            //    fixes both the sale type and the rate, overriding the
            //    generic SN001 default. See Services/Tax/HsPrefixHeuristics.cs
            //    for the table.
            var heuristicScenario = HsPrefixHeuristics.Match(hsCode);

            // 3) Pick the default sale-type / rate.
            //  - HS-prefix heuristic wins (most specific to the HS code).
            //  - Else company.FbrDefaultSaleType (operator-configured per
            //    company preference).
            //  - Else scenarios catalog SN001 (standard rate B2B).
            string defaultSaleType;
            decimal defaultRate;
            if (heuristicScenario != null)
            {
                defaultSaleType = heuristicScenario.SaleType;
                defaultRate = heuristicScenario.DefaultRate;
                notes.Add($"HS code maps to FBR scenario {heuristicScenario.Code} ({heuristicScenario.Description}). Default rate {defaultRate}%.");
            }
            else
            {
                defaultSaleType = !string.IsNullOrWhiteSpace(company?.FbrDefaultSaleType)
                    ? company!.FbrDefaultSaleType!
                    : TaxScenarios.Find(TaxScenarios.DefaultCode)?.SaleType
                      ?? "Goods at Standard Rate (default)";

                // 18 % is correct for SN001/SN002. If FBR returned an
                // explicit 18 % option we use that ratE_VALUE (handles
                // future budget shifts).
                defaultRate = rateOptions
                    .FirstOrDefault(r => r.RateValue == 18m)?.RateValue
                    ?? rateOptions.FirstOrDefault()?.RateValue
                    ?? 18m;
            }

            if (defaultRate != 18m && heuristicScenario == null)
                notes.Add($"FBR's standard rate today is {defaultRate}%, not 18%. Verify before saving.");

            return new HsCodeHints(
                Uoms: uoms,
                DefaultUom: defaultUom,
                RateOptions: rateOptions,
                DefaultRate: defaultRate,
                DefaultSaleType: defaultSaleType,
                Notes: notes,
                // Did we actually establish the UOM list for this code?
                //
                // This used to be "does the company hold an FBR token", which
                // was never the real question and was wrong twice over: a
                // company with no token can still get a definitive answer from
                // the local HS master or the installation reference token, and
                // a company WITH a token can still fail the call. What the flag
                // feeds is a sentence to the operator — "no restriction" versus
                // "we could not find out" — so it has to mean the second thing.
                UomLookupRan: uoms.Count > 0
                              || !string.IsNullOrEmpty(company?.FbrToken)
                              || await HasReferenceTokenAsync(),
                CatalogUomSuggestion: catalogUom
            );
        }

        /// <summary>First four digits -- the WCO heading two codes share.</summary>
        private static string Heading(string hsCode)
        {
            var digits = new string((hsCode ?? "").Where(char.IsDigit).ToArray());
            return digits.Length >= 4 ? digits[..4] : digits;
        }

        /// <summary>
        /// The unit most of this installation's OTHER item types under the same
        /// 4-digit heading already carry. Placeholders from the HS import are
        /// excluded -- they have no unit, and counting them would just return
        /// nothing. Ties break on the alphabetically first unit so the same
        /// code always suggests the same thing.
        /// </summary>
        private async Task<string?> SuggestUomFromCatalogAsync(string hsCode)
        {
            var heading = Heading(hsCode);
            if (heading.Length < 4) return null;

            var rows = await _db.ItemTypes.AsNoTracking()
                .Where(it => !it.IsDeleted
                          && it.HSCode != null
                          && it.UOM != null && it.UOM != ""
                          && it.HSCode.StartsWith(heading))
                .Select(it => it.UOM!)
                .ToListAsync();

            return rows
                .GroupBy(u => u.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First().Trim())
                .FirstOrDefault();
        }
    }
}
