using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MyApp.Api.Data;
using MyApp.Api.DTOs;
using MyApp.Api.Helpers;
using MyApp.Api.Models;
using MyApp.Api.Repositories.Interfaces;
using MyApp.Api.Services.Interfaces;
using MyApp.Api.Services.Tax;

namespace MyApp.Api.Services.Implementations
{
    public class FbrService : IFbrService
    {
        private readonly IInvoiceRepository _invoiceRepo;
        private readonly ICompanyRepository _companyRepo;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IAuditLogService _auditLog;
        private readonly AppDbContext _db;
        private readonly IStockService _stock;
        private readonly IServiceProvider _services;   // resolves ITaxMappingEngine lazily to avoid circular DI
        private readonly ISensitiveDataRedactor _redactor;
        private readonly ILogger<FbrService> _logger;
        private readonly IFbrCommunicationLogService _fbrComm;
        private readonly IHttpContextAccessor _http;

        // ── V1.12 API URLs ──────────────────────────────────────
        // Submit/Validate: sandbox adds "_sb" suffix; routing also based on token
        private const string DiBaseUrl = "https://gw.fbr.gov.pk/di_data/v1/di";
        // Reference APIs v1 (provinces, doctypes, HS codes, UOM, transaction types, SRO item codes)
        private const string RefBaseV1 = "https://gw.fbr.gov.pk/pdi/v1";
        // Reference APIs v2 (SaleTypeToRate, SroSchedule, SROItem, HS_UOM)
        private const string RefBaseV2 = "https://gw.fbr.gov.pk/pdi/v2";
        // STATL / Registration check
        private const string DistBase = "https://gw.fbr.gov.pk/dist/v1";

        // Province code → name cache (populated from reference API on first use)
        private static readonly ConcurrentDictionary<int, Dictionary<int, string>> _provinceCache = new();

        // UOM ID → FBR description (from reference API 5.6)
        private static readonly ConcurrentDictionary<int, Dictionary<int, string>> _uomCache = new();

        // Global HS-code catalog cache. The catalog is identical across
        // companies (FBR's master list), so the first successful fetch from
        // ANY company seeds it for everyone. Lets companies that haven't
        // configured a token yet still browse the catalog on the Item Type
        // form — without this they'd get an empty autocomplete.
        private static List<FbrHSCodeDto>? _hsCodeCatalog;
        private static readonly SemaphoreSlim _hsCacheLock = new(1, 1);

        // Encoder note:
        // FBR's JSON parser rejects payloads that contain \uXXXX unicode escapes.
        // .NET's default encoder aggressively escapes anything non-ASCII to \uXXXX
        // — including the " (0x22) character inside strings, which gets serialised
        // as "\u0022" instead of "\"". FBR then responds:
        //     {"Code":"03","error":"Requested JSON in Malformed"}
        // UnsafeRelaxedJsonEscaping restricts escaping to characters that would
        // actually break JSON syntax ("\", control chars), letting printable
        // ASCII + quotes go through as the plain \" form FBR's parser accepts.
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // FBR's DI responses are not strict JSON — e.g. debit/credit note
            // validation returns a trailing comma before the closing brace
            // ("sourceInvoiceNo":"",}) and may add fields we don't model. Read
            // tolerantly so a valid FBR result (incl. real error codes) is
            // surfaced instead of a generic "unrecognised response". These
            // options only affect deserialisation; serialised requests are
            // unaffected.
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
        };

        // Document type int → FBR string. Fallback if FbrLookups has no row
        // for the given doc type. Kept in code because the 3 values are
        // fixed by FBR spec §5.2 and changing them would break submission.
        private static readonly Dictionary<int, string> DocTypeMap = new()
        {
            { 4, "Sale Invoice" },
            { 9, "Debit Note" },
            { 10, "Credit Note" }
        };

        // Look up a document-type label from FbrLookups if the operator has
        // customised it there; otherwise fall back to the built-in map.
        private async Task<string> ResolveDocTypeAsync(int? docTypeId)
        {
            var code = docTypeId ?? 4;
            var label = await _db.FbrLookups
                .AsNoTracking()
                .Where(l => l.Category == "DocumentType" && l.IsActive && l.Code == code.ToString())
                .Select(l => l.Label)
                .FirstOrDefaultAsync();
            return !string.IsNullOrEmpty(label) ? label : DocTypeMap.GetValueOrDefault(code, "Sale Invoice");
        }

        // ── NTN / CNIC normalisation (shared by pre-validate and payload build) ──
        //
        // FBR accepts 7-digit NTN or 13-digit CNIC. IRIS stores NTNs in three
        // formats that our DB keeps verbatim:
        //
        //   "NNNNNNN-C"          individual / small-business (e.g. "4228937-8")
        //                        → take 7 digits, drop check digit
        //
        //   "NN-NN-NNNNNNN-C"    corporate (zone-circle-NTN-check, e.g.
        //                        "13-02-0676470-3" for SOORTY)
        //                        → skip first 4 digits, take next 7
        //                        (naïve "split at first dash" would return "13"
        //                        → FBR 0002 "must be 7 digits")
        //
        //   "NNNNNNN" / "NNNNNNNN"  unsuffixed (old paper format, or 8-digit
        //                           with trailing check digit)
        //                        → take first 7
        // Both moved to Helpers/FbrBuyerIdentity (2026-09-10) so the challan
        // readiness gate and the client form's FBR lookup share one rule with
        // pre-flight and the payload. Kept as delegates for the callers here.
        internal static string SanitizeNtn(string? ntn) => FbrBuyerIdentity.SanitizeNtn(ntn);

        internal static string StripAllDigits(string? v) => FbrBuyerIdentity.Digits(v);

        // ── SaleType canonicalisation (FBR V1.12 §9) ─────────────────
        //
        // FBR's HS_Code × Sale_Type validator rejects payloads where the
        // sale-type string doesn't EXACTLY match one of the §9 labels.
        // Older bills + early-version seeds wrote variants:
        //   • "Goods at standard rate (default)"  (lowercase 's')
        //   • "goods at standard rate (default)"  (all lowercase)
        // FBR V1.12 §9 specifies "Goods at Standard Rate (default)"
        // (capital 'S'). Mapping common variants to canonical form here
        // means existing bills with stale strings still submit cleanly
        // without rewriting their stored DB values.
        private static readonly Dictionary<string, string> SaleTypeCanonicalMap =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Goods at Standard Rate (default)"] = "Goods at Standard Rate (default)",
                ["Goods at standard rate (default)"] = "Goods at Standard Rate (default)",
                ["goods at standard rate (default)"] = "Goods at Standard Rate (default)",
                ["3rd Schedule Goods"] = "3rd Schedule Goods",
                ["Goods at Reduced Rate"] = "Goods at Reduced Rate",
                ["Goods at zero-rate"] = "Goods at zero-rate",
                ["Exempt Goods"] = "Exempt Goods",
                ["Exempt goods"] = "Exempt Goods",
                // FBR's transaction-type list has no space after the slash, and
                // rejects the spaced form with [0204]. Both spellings are mapped
                // so a bill already stored with the old string still files.
                ["Processing/Conversion of Goods"] = "Processing/Conversion of Goods",
                ["Processing/ Conversion of Goods"] = "Processing/Conversion of Goods",
                ["Processing / Conversion of Goods"] = "Processing/Conversion of Goods",
            };

        /// <summary>Exempt goods, however the row spelled it.</summary>
        /// <summary>
        /// The rate string FBR expects for this sale type — ITS OWN wording,
        /// not a formatted percentage.
        ///
        /// The exempt case has been handled this way for a while ("Exempt", not
        /// "0%", or FBR answers [0046]); this is the same rule for every other
        /// sale type, because plenty of them are not percentages at all:
        ///
        ///   Cement / Concrete Block   "Rs.2", "Rs.3", "Rs.5", "Rs.10"
        ///   Potassium Chlorate        "18% along with rupees 60 per kilogram"
        ///   Goods (FED in ST Mode)    "18% and Rs. 80 per Liter"
        ///
        /// Sending "18%" for any of those draws [0046] "Provided Rate is not
        /// correct", which reads as an arithmetic problem and is a vocabulary
        /// one. Resolved through <c>SaleTypeToRate</c> (CLAUDE.md §10: never
        /// guess a rate — reduced rate alone publishes 21 of them).
        ///
        /// Falls back to the old <c>{GSTRate}%</c> whenever the reference call
        /// cannot answer or publishes several rates none of which matches this
        /// invoice, so no currently-working submission changes shape: the
        /// standard-rate case resolves to "18%" either way.
        /// </summary>
        private async Task<string> ResolveRateDescAsync(Company company, Invoice invoice, string saleType)
        {
            var fallback = $"{invoice.GSTRate:0.##}%";
            if (IsExemptSaleType(saleType)) return "Exempt";

            var rates = await LoadSaleTypeRatesAsync(company, saleType, invoice.Date);
            if (rates == null || rates.Count == 0) return fallback;

            // One published rate: it is the answer, whatever its shape.
            if (rates.Count == 1) return rates[0].RATE_DESC;

            // Several: the one whose value is the rate this invoice carries.
            // Several fixed amounts and nothing matches -- the operator has to
            // choose a slab. Keep today's behaviour and let FBR say so.
            return rates.FirstOrDefault(r => r.RATE_VALUE == invoice.GSTRate)?.RATE_DESC ?? fallback;
        }

        /// <summary>
        /// The rates FBR publishes for a sale type on a date, in the company's
        /// province: the sale type is matched to FBR's transaction type, then
        /// <c>SaleTypeToRate</c> lists its rates. Null when FBR cannot be asked
        /// or does not know the sale type -- a reference lookup must never be
        /// what stops a filing or a form. Used by the filing (above) and by the
        /// invoice forms' rate choice under a reduced-rate scenario.
        /// </summary>
        private async Task<List<FbrSaleTypeRateDto>?> LoadSaleTypeRatesAsync(Company company, string? saleType, DateTime date)
        {
            if (string.IsNullOrWhiteSpace(saleType) || company.FbrProvinceCode == null) return null;
            try
            {
                var types = await GetTransactionTypesAsync(company.Id);
                var match = types.FirstOrDefault(t =>
                    string.Equals(SquashSpaces(t.TRANSACTION_DESC), SquashSpaces(saleType),
                                  StringComparison.OrdinalIgnoreCase));
                if (match == null) return null;

                // dd-MMM-yyyy, NOT ISO. An ISO date is not rejected -- it comes
                // back as an EMPTY list, which reads as "this sale type has no
                // rates" (CLAUDE.md §10).
                return await GetSaleTypeRatesAsync(
                    company.Id, date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture),
                    match.TRANSACTION_TYPE_ID, company.FbrProvinceCode.Value);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The SRO schedules FBR publishes for a sale type AT A RATE, each with
        /// its item serials: rate -> SroSchedule -> SROItem (CLAUDE.md §10b:
        /// resolve the reference, never spell it). A serial belongs to the goods
        /// and the rate they are taxed at, so the one that files a 5% sale is
        /// refused [0078] on a 10% one. Empty when FBR cannot be asked.
        /// </summary>
        public async Task<List<ScenarioSroDto>> GetSroOptionsAsync(
            int companyId, string saleType, decimal rate, DateTime date)
        {
            var result = new List<ScenarioSroDto>();
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company?.FbrProvinceCode == null) return result;

            var rates = await LoadSaleTypeRatesAsync(company, saleType, date) ?? new();
            var matches = rates.Count == 1
                ? rates
                : rates.Where(r => r.RATE_VALUE == rate && (r.RATE_DESC ?? "").Trim().EndsWith('%')).ToList();

            var fbrDate = date.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture);
            foreach (var match in matches)
                foreach (var sro in await GetSROScheduleAsync(companyId, match.RATE_ID, fbrDate, company.FbrProvinceCode.Value))
                {
                    var items = await GetSROItemsAsync(companyId, fbrDate, sro.SRO_ID);
                    result.Add(new ScenarioSroDto
                    {
                        ScheduleNo = (sro.SRO_DESC ?? "").Trim(),
                        Serials = items.Select(i => (i.SRO_ITEM_DESC ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList(),
                    });
                }
            return result.Where(s => s.ScheduleNo.Length > 0).ToList();
        }

        public async Task<List<FbrSaleTypeRateDto>> GetRatesForSaleTypeAsync(int companyId, string saleType, DateTime date)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            return company == null ? new() : await LoadSaleTypeRatesAsync(company, saleType, date) ?? new();
        }

        /// <summary>FBR's own transaction descriptions are not tidy — padded
        /// (" 3rd Schedule Goods "), inconsistently spaced. Compare on a
        /// squashed form. Distinct from <c>NormalizeSaleType</c>, which maps OUR
        /// stored spelling onto FBR's; this only tidies whitespace, on both
        /// sides of a comparison against what FBR itself returned.</summary>
        private static string SquashSpaces(string? v)
            => string.Join(" ", (v ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();

        /// <summary>
        /// The sandbox scenario to file under.
        ///
        /// SN001 and SN002 are the SAME sale type -- goods at standard rate --
        /// and differ in exactly one thing: whether the buyer is registered. So
        /// a stored SN001/SN002 that contradicts the buyer on the very same
        /// payload is not a choice worth honouring; the buyer is a fact and the
        /// marker is a hint. Correcting it here stops FBR answering [0205]
        /// "Provided scenario not valid for unregistered user" on a bill whose
        /// own buyer block says Unregistered (found on production 2026-09-15:
        /// demo bills carried a "[SN001]" tag in PaymentTerms written before
        /// their client was corrected to Unregistered).
        ///
        /// Every OTHER scenario is passed through untouched -- they encode a
        /// sale type, not a buyer, and second-guessing them would be wrong.
        /// </summary>
        private static string ResolveStandardRateScenario(string? scenarioId, string buyerRegType)
        {
            var registered = buyerRegType == "Registered";
            if (string.IsNullOrWhiteSpace(scenarioId)) return registered ? "SN001" : "SN002";
            if (scenarioId == "SN001" && !registered) return "SN002";
            if (scenarioId == "SN002" && registered) return "SN001";
            return scenarioId;
        }

        internal static bool IsExemptSaleType(string? saleType) =>
            !string.IsNullOrWhiteSpace(saleType)
            && saleType.Trim().StartsWith("Exempt", StringComparison.OrdinalIgnoreCase);

        internal static string NormalizeSaleType(string? saleType)
        {
            if (string.IsNullOrWhiteSpace(saleType))
                return "Goods at Standard Rate (default)";
            return SaleTypeCanonicalMap.TryGetValue(saleType.Trim(), out var canonical)
                ? canonical
                : saleType.Trim();
        }

        public FbrService(
            IInvoiceRepository invoiceRepo,
            ICompanyRepository companyRepo,
            IHttpClientFactory httpClientFactory,
            IAuditLogService auditLogService,
            AppDbContext db,
            IStockService stock,
            IServiceProvider services,
            ISensitiveDataRedactor redactor,
            ILogger<FbrService> logger,
            IFbrCommunicationLogService fbrComm,
            IHttpContextAccessor http)
        {
            _invoiceRepo = invoiceRepo;
            _companyRepo = companyRepo;
            _httpClientFactory = httpClientFactory;
            _auditLog = auditLogService;
            _db = db;
            _stock = stock;
            _services = services;
            _redactor = redactor;
            _logger = logger;
            _fbrComm = fbrComm;
            _http = http;
        }

        // ── Text sanitization for FBR payloads ──────────────────
        //
        // FBR's JSON parser rejects two classes of input:
        //  (1) control characters (newlines, tabs, CR) even when properly
        //      escaped as \n / \t / \r
        //  (2) \uXXXX unicode escape sequences — which .NET emits for any
        //      non-ASCII char AND for " by default.
        //
        // Both return: {"Code":"03","error":"Requested JSON in Malformed"}.
        //
        // Mitigation is layered:
        //  • JsonOptions uses UnsafeRelaxedJsonEscaping so " stays as \"
        //  • SanitizeForFbr here replaces non-ASCII punctuation with the
        //    closest ASCII equivalent (em-dash → "-", curly quotes → plain
        //    quotes, etc.) so descriptions pasted from Word/Excel don't
        //    cause malformed-JSON rejections
        //  • Anything above U+007F that we can't map is dropped
        /// <summary>
        /// Apply the dual-book overlay (<see cref="InvoiceItemAdjustment"/>)
        /// to an InvoiceItem for FBR-side computations. Returns a fresh
        /// InvoiceItem instance — NEVER mutates the source. Adjusted fields
        /// from the overlay take precedence; NULL overlay fields fall back
        /// to the underlying bill row.
        ///
        /// Used by Validate / Submit so FBR sees the operator's tax-claim-
        /// optimized decomposition. The printed bill keeps its real
        /// qty/price/item-type from the underlying InvoiceItem and is
        /// unaffected.
        ///
        /// 2026-05-11: added.
        /// </summary>
        private static InvoiceItem ApplyAdjustmentOverlay(InvoiceItem ii, bool overlayCompany = false)
        {
            if (ii.Adjustment == null) return ii;
            var a = ii.Adjustment;
            // 2026-05-12: narrowed scope. The overlay ONLY ever carries
            // numerical fields (qty / unit_price / line_total). Item
            // Type / UOM / HS Code / Sale Type / Description are
            // legitimate bill data and live on InvoiceItem directly so
            // the printed bill and the Tax Invoice can render them.
            // We still read those fields off ii, never off the overlay,
            // even if a row from before the 2026-05-12 fix has stale
            // values in the deprecated columns.
            return new InvoiceItem
            {
                Id = ii.Id,
                InvoiceId = ii.InvoiceId,
                DeliveryItemId = ii.DeliveryItemId,
                // A NORMAL company reads the classification off the bill line:
                // the overlay is numeric-only there (2026-05-12) and those
                // columns are null anyway. An OVERLAY company files its second
                // book, whose whole point is a different, HS-coded item -- take
                // it when the overlay carries one, fall back otherwise.
                ItemTypeId = overlayCompany ? (a.AdjustedItemTypeId ?? ii.ItemTypeId) : ii.ItemTypeId,
                ItemTypeName = overlayCompany ? (a.AdjustedItemTypeName ?? ii.ItemTypeName) : ii.ItemTypeName,
                Description = ii.Description,
                Quantity = a.AdjustedQuantity ?? ii.Quantity,
                UOM = overlayCompany ? (a.AdjustedUOM ?? ii.UOM) : ii.UOM,
                UnitPrice = a.AdjustedUnitPrice ?? ii.UnitPrice,
                LineTotal = a.AdjustedLineTotal ?? ii.LineTotal,
                HSCode = overlayCompany ? (a.AdjustedHSCode ?? ii.HSCode) : ii.HSCode,
                FbrUOMId = overlayCompany ? (a.AdjustedFbrUOMId ?? ii.FbrUOMId) : ii.FbrUOMId,
                SaleType = overlayCompany ? (a.AdjustedSaleType ?? ii.SaleType) : ii.SaleType,
                RateId = ii.RateId,
                FixedNotifiedValueOrRetailPrice = ii.FixedNotifiedValueOrRetailPrice,
                SroScheduleNo = ii.SroScheduleNo,
                SroItemSerialNo = ii.SroItemSerialNo,
                ItemType = ii.ItemType,
            };
        }

        private static string SanitizeForFbr(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            // Strip the limited rich-text tags (<b>/<i>/<u>, any case) the UI lets
            // operators embed in item descriptions — FBR must receive plain text.
            // Newlines are already collapsed to spaces in the loop below.
            value = System.Text.RegularExpressions.Regex.Replace(
                value, "</?[biu]>", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var cleaned = new System.Text.StringBuilder(value.Length);
            foreach (var c in value)
            {
                // (1) whitespace/control handling
                if (c == '\n' || c == '\r' || c == '\t') { cleaned.Append(' '); continue; }
                if (char.IsControl(c)) continue;

                // (2) map common non-ASCII punctuation to ASCII equivalents
                switch (c)
                {
                    case '\u2013':                    // en-dash –
                    case '\u2014':                    // em-dash —
                    case '\u2212':                    // minus sign −
                        cleaned.Append('-'); continue;
                    case '\u2018':                    // left single quote '
                    case '\u2019':                    // right single quote '
                    case '\u02BC':                    // modifier letter apostrophe
                        cleaned.Append('\''); continue;
                    case '\u201C':                    // left double quote "
                    case '\u201D':                    // right double quote "
                    case '\u00AB':                    // «
                    case '\u00BB':                    // »
                        // FBR's JSON parser rejects strings containing the plain
                        // ASCII " character (escaped as \" in JSON, which is valid
                        // per RFC 8259 but their parser returns "Requested JSON in
                        // Malformed"). Replace with single-quote which is commonly
                        // used in industrial catalogs for inch/minute/etc.
                        cleaned.Append('\''); continue;
                    case '\u00A0':                    // non-breaking space
                    case '\u2009':                    // thin space
                    case '\u200B':                    // zero-width space
                        cleaned.Append(' '); continue;
                    case '\u2026':                    // ellipsis …
                        cleaned.Append("..."); continue;
                    case '\u00D7':                    // multiplication ×
                        cleaned.Append('x'); continue;
                    case '\u00BD': cleaned.Append("1/2"); continue;  // ½
                    case '\u00BC': cleaned.Append("1/4"); continue;  // ¼
                    case '\u00BE': cleaned.Append("3/4"); continue;  // ¾
                }

                // (3) ASCII " → ' (same reason as curly quotes above — FBR's
                // parser mis-handles "..." strings containing escaped quotes)
                if (c == '"') { cleaned.Append('\''); continue; }

                // (4) backslash causes similar issues; normalise Windows paths
                // and escape-like sequences to forward slash / space
                if (c == '\\') { cleaned.Append('/'); continue; }

                // (5) drop anything else outside printable ASCII so the
                // serializer never emits a \uXXXX escape for it
                if (c > 0x7E) continue;

                cleaned.Append(c);
            }
            // Collapse multiple spaces to one, then trim
            return System.Text.RegularExpressions.Regex
                .Replace(cleaned.ToString(), @"\s+", " ")
                .Trim();
        }

        // ── URL helpers ─────────────────────────────────────────

        private static string GetSubmitUrl(Company company)
            => company.FbrEnvironment == "production"
                ? $"{DiBaseUrl}/postinvoicedata"
                : $"{DiBaseUrl}/postinvoicedata_sb";

        private static string GetValidateUrl(Company company)
            => company.FbrEnvironment == "production"
                ? $"{DiBaseUrl}/validateinvoicedata"
                : $"{DiBaseUrl}/validateinvoicedata_sb";

        // Same client, but authorised with a token that is not tied to a
        // Company row (the installation-wide reference token).
        private HttpClient CreateClient(string token)
        {
            var client = _httpClientFactory.CreateClient("FBR");
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        private HttpClient CreateClient(Company company)
        {
            var client = _httpClientFactory.CreateClient("FBR");
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", company.FbrToken);
            return client;
        }

        // ── Province code → name resolution ─────────────────────
        //
        // FBR expects the province NAME (e.g. "Sindh") in the submit payload, but
        // our DB stores the numeric CODE on Company / Client. The mapping is small
        // (8 rows) and stable, so we resolve it in priority order:
        //
        //   1. Live FBR /pdi/v1/provinces result (if we've already successfully
        //      fetched it for this company — freshest + authoritative)
        //   2. FbrLookups table where Category='Province' (operator-maintained,
        //      survives token bootstrap, can be edited without a code change)
        //   3. Opportunistic live fetch (populates the in-memory cache for future
        //      calls; silently falls through if token is bad / network down)
        //
        // Anything still unresolved after step 3 returns "" — caller treats that
        // as a genuinely invalid province code.
        private async Task<string> ResolveProvinceNameAsync(Company company, int? provinceCode)
        {
            if (provinceCode == null) return "";

            // 1) In-memory cache (populated by a prior live fetch in this process)
            if (_provinceCache.TryGetValue(company.Id, out var cachedMap)
                && cachedMap.TryGetValue(provinceCode.Value, out var cachedName))
                return cachedName;

            // 2) FbrLookups table — authoritative operator-maintained source.
            //    This is what the Company/Client dropdowns are populated from, so
            //    picking "Sindh" (code 8) on the form always round-trips cleanly.
            var lookupLabel = await _db.FbrLookups
                .AsNoTracking()
                .Where(l => l.Category == "Province" && l.IsActive && l.Code == provinceCode.Value.ToString())
                .Select(l => l.Label)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrEmpty(lookupLabel)) return lookupLabel;

            // 3) Live FBR lookup — gives us the canonical FBR-accepted string
            //    (e.g. "SINDH" uppercase). If the token works, we populate the
            //    cache so subsequent calls skip straight to step 1.
            if (!_provinceCache.ContainsKey(company.Id))
            {
                try
                {
                    var provinces = await GetProvincesAsync(company.Id);
                    if (provinces != null && provinces.Count > 0)
                    {
                        var fresh = provinces.ToDictionary(p => p.StateProvinceCode, p => p.StateProvinceDesc);
                        _provinceCache.TryAdd(company.Id, fresh);
                        if (fresh.TryGetValue(provinceCode.Value, out var freshName))
                            return freshName;
                    }
                }
                catch { /* token bad / network down — resolved via step 2 already */ }
            }

            return "";
        }

        /// <summary>
        /// Resolves a UOM for the FBR payload.
        ///  1. If FbrUOMId is set and maps to an FBR UOM description → use that.
        ///  2. Else if the local UOM means one of the HS code's VALID units
        ///     (FbrUomAliases: case/punctuation-tolerant, or same family) → that.
        ///  3. Else the same match against the company-wide FBR UOM list.
        ///  4. Else fall back to the raw local UOM.
        /// This lets users submit to FBR even if they didn't explicitly pick an
        /// FBR UOM id, as long as their local unit name matches the FBR catalog.
        /// </summary>
        private async Task<string> ResolveUomDesc(Company company, int? uomId, string? fallback, string? hsCode = null)
        {
            if (!_uomCache.TryGetValue(company.Id, out var map))
            {
                try
                {
                    var uoms = await GetUOMsAsync(company.Id);
                    map = uoms.ToDictionary(u => u.UOM_ID, u => u.Description);
                    _uomCache.TryAdd(company.Id, map);
                }
                catch { map = new Dictionary<int, string>(); }
            }

            // 1. Explicit FBR UOM id wins
            if (uomId.HasValue && map.TryGetValue(uomId.Value, out var desc))
                return desc;

            if (!string.IsNullOrWhiteSpace(fallback))
            {
                // 2. The HS code's OWN valid units come first (2026-09-10). FBR's
                //    company-wide list also contains "Pcs", "NO" and "Kilogram" as
                //    units in their own right, so matching there sent "Pcs" for
                //    HS 8481.1000 -- which accepts only "Numbers, pieces, units"
                //    -- and FBR answered [0099]. This is the list the pre-flight
                //    in TaxMappingEngine checks, through the same FbrUomAliases
                //    rule, so a unit that passes there is the unit filed.
                if (!string.IsNullOrWhiteSpace(hsCode)
                    && _services.GetService(typeof(ITaxMappingEngine)) is ITaxMappingEngine engine)
                {
                    try
                    {
                        var forHs = await engine.GetValidUomsForHsCodeAsync(company.Id, hsCode);
                        var hsMatch = forHs.FirstOrDefault(u => FbrUomAliases.SameUnit(fallback, u.Description));
                        if (hsMatch != null && !string.IsNullOrWhiteSpace(hsMatch.Description))
                            return hsMatch.Description;
                    }
                    catch { /* fall through to the company-wide list */ }
                }

                // 3. Then the company-wide list: same text ignoring case and
                //    punctuation, or a spelling from the same family.
                var match = map.Values.FirstOrDefault(v => FbrUomAliases.SameUnit(fallback, v));
                if (match != null) return match;
            }

            // 4. Fall back to the local UOM string (FBR may still accept it)
            return fallback ?? "";
        }

        // ── Pre-validation (before calling FBR) ─────────────────

        private async Task<FbrSubmissionResult?> PreValidate(
            Invoice invoice, Company company, Client buyer, string? scenarioId = null)
        {
            var errors = new List<string>();
            // NTN / CNIC normalisation — delegate to the class-level shared helpers
            // so pre-validate and payload build always agree on the sanitised value.
            // The local aliases keep the call sites below readable.
            static string StripDigits(string? v) => StripAllDigits(v);
            static string StripNtn(string? v) => SanitizeNtn(v);

            // ─ Seller ─
            // ONE rule for sellerNTNCNIC, shared with the payload builder below:
            // Helpers/FbrSellerIdentity. FBR takes a 13-digit CNIC or a
            // 7-character NTN and does not care which -- proven on the sandbox
            // 2026-09-14 with an NTN-only seller (see that helper). Writing the
            // rule out here as well is how the two drifted before, and how a
            // letter-prefixed NTN lost its letter on this path.
            var (sellerNtn, sellerIdError) = FbrSellerIdentity.Resolve(company);
            if (sellerIdError != null)
                errors.Add(sellerIdError + " [FBR 0001]");

            if (company.FbrProvinceCode == null)
                errors.Add("Seller Province is required. Configure FBR Province in Company settings. [FBR 0073]");

            if (string.IsNullOrWhiteSpace(company.FullAddress))
                errors.Add("Seller Address is required. Configure it in Company settings.");

            // ─ Buyer ─
            if (string.IsNullOrWhiteSpace(buyer.Name))
                errors.Add("Buyer Name is required. [FBR 0010]");

            var regType = MapBuyerRegType(buyer.RegistrationType);
            if (string.IsNullOrWhiteSpace(regType))
                errors.Add("Buyer Registration Type is required. [FBR 0012]");

            // One rule for the buyer's number (FbrBuyerIdentity): 7 characters of
            // NTN with the check digit dropped -- "A113680-1" files as "A113680",
            // letter kept -- or the 13-digit CNIC. The payload resolves the same way.
            var (_, buyerIdentityError) = FbrBuyerIdentity.Resolve(buyer.NTN, buyer.CNIC, regType == "Registered");
            if (buyerIdentityError != null)
                errors.Add(buyerIdentityError);

            if (buyer.FbrProvinceCode == null)
                errors.Add("Buyer Province is required. Configure FBR Province on the Client. [FBR 0074]");

            // ─ Self-invoicing check (FBR 0058) ─
            var buyerRegNo = StripNtn(buyer.NTN).Length > 0 ? StripNtn(buyer.NTN) : StripDigits(buyer.CNIC);
            if (!string.IsNullOrEmpty(sellerNtn) && !string.IsNullOrEmpty(buyerRegNo) && sellerNtn == buyerRegNo)
                errors.Add("Self-invoicing not allowed — buyer and seller registration numbers cannot be the same. [FBR 0058]");

            // ─ Invoice header ─
            // Use FbrLookups (with DocTypeMap fallback) — operator-editable, so a
            // future FBR rename doesn't need a code deploy.
            var invoiceTypeStr = await ResolveDocTypeAsync(invoice.DocumentType);
            if (invoiceTypeStr == "Debit Note" || invoiceTypeStr == "Credit Note")
            {
                // A note references the ORIGINAL invoice's IRN (OriginalInvoiceRefIRN),
                // not its own FbrIRN. This is what goes to FBR as invoiceRefNo.
                // The IRN was issued by FBR on the original submission, so it's
                // valid by construction — we only require it to be present.
                // Length varies with the seller's registration (7/9-digit NTN
                // vs 13-digit CNIC → ~22–28 chars), so we do NOT hard-check the
                // length; FBR validates the exact format (0057) at submit.
                var refIrn = invoice.OriginalInvoiceRefIRN?.Trim();
                if (string.IsNullOrWhiteSpace(refIrn))
                    errors.Add($"Invoice Reference Number is required for {invoiceTypeStr}s. The original invoice must be submitted to FBR first. [FBR 0026]");

                // FBR 0034: a note is only accepted within 180 days of the
                // original invoice date, and 0035: not dated before it.
                if (invoice.OriginalInvoice != null)
                {
                    var origDate = invoice.OriginalInvoice.Date.Date;
                    if (invoice.Date.Date < origDate)
                        errors.Add($"{invoiceTypeStr} date cannot be before the original invoice date ({origDate:yyyy-MM-dd}). [FBR 0035]");
                    else if (invoice.Date.Date > origDate.AddDays(180))
                        errors.Add($"{invoiceTypeStr} can only be issued within 180 days of the original invoice date ({origDate:yyyy-MM-dd}). [FBR 0034]");
                }
            }

            // Already-submitted guard
            if (invoice.FbrStatus == FbrSubmissionStatus.Submitted && !string.IsNullOrEmpty(invoice.FbrIRN))
                errors.Add($"Invoice already submitted to FBR. IRN: {invoice.FbrIRN}");

            // Future check in Pakistan time (PKT, date-only). Since 2026-08-28
            // the create/update paths ALLOW future-dated bills (operators cut a
            // bill ahead of its billing date), so this is the only place the FBR
            // [0043] rule is enforced: such a bill lives locally and simply can't
            // be submitted until its date arrives. Date-only in PKT (UTC+5) so a
            // server that crossed into a new UTC day can't flag today's bill.
            if (PakistanClock.IsFutureInvoiceDate(invoice.Date))
                errors.Add("Invoice date cannot be in the future. [FBR 0043]");

            // ─ Items ─
            // ── The filing book is out of date ──────────────────────────
            // Under Inventory Overlay Behaviour the bill and the filing are two
            // books that must agree on the total. If the bill was edited after
            // the filing book was built, sending it would file a figure that
            // disagrees with the document the buyer holds. Block validate AND
            // submit AND the dry run -- hiding a button is not enough, because
            // this endpoint is reachable without one.
            if (company.InventoryOverlayEnabled
                && invoice.Items != null && invoice.Items.Any(ii => ii.Adjustment != null))
            {
                var billSubtotal = invoice.Items.Sum(ii => ii.LineTotal);
                // Same derivation the DTO uses -- see EffectiveFiledLineTotal.
                var filedSubtotal = invoice.Items.Sum(InvoiceService.EffectiveFiledLineTotal);
                var drift = Math.Abs(billSubtotal - filedSubtotal);
                if (drift > InvoiceService.AdjustmentDriftTolerancePkr)
                    errors.Add(
                        $"This bill was changed after it was adjusted for FBR. The bill now totals " +
                        $"Rs. {billSubtotal:N2}, but the FBR adjustment totals Rs. {filedSubtotal:N2} " +
                        $"(off by Rs. {drift:N2}). Open the Invoices tab, re-adjust the quantities / " +
                        $"unit prices so they match the bill total, then validate again. " +
                        $"[Adjustment out of date]");
            }

            if (invoice.Items == null || !invoice.Items.Any())
                errors.Add("Invoice must have at least one item.");
            else
            {
                // Validate what will actually be FILED. Under Inventory Overlay
                // Behaviour that is the overlaid book -- the bill line carries a
                // commercial item with no HS code on purpose, so checking it here
                // would reject every overlay bill for a missing classification it
                // is never supposed to have. Off the overlay this is a no-op:
                // those columns are null and the numbers fall through.
                var itemList = invoice.Items
                    .Select(ii => ApplyAdjustmentOverlay(ii, company.InventoryOverlayEnabled))
                    .ToList();
                for (int i = 0; i < itemList.Count; i++)
                {
                    var item = itemList[i];
                    var n = i + 1;
                    if (string.IsNullOrWhiteSpace(item.HSCode))
                        errors.Add($"Item {n}: HS Code is required. [FBR 0019]");
                    // An untyped line files as the company default sale type
                    // (standard rate unless the company says otherwise) -- see
                    // FbrSaleTypeDefaults. itemList holds copies, so this also
                    // feeds the tax-engine pass below without touching the row.
                    if (string.IsNullOrWhiteSpace(item.SaleType))
                        item.SaleType = FbrSaleTypeDefaults.ForCompany(company);
                    // UOM: we accept either FbrUOMId (preferred) OR a non-empty UOM string
                    // that will be matched against the FBR UOM list at submit time.
                    if (item.FbrUOMId == null && string.IsNullOrWhiteSpace(item.UOM))
                        errors.Add($"Item {n}: UOM is required.");
                    if (item.Quantity <= 0)
                        errors.Add($"Item {n}: Quantity must be greater than zero. [FBR 0098]");
                    if (item.LineTotal <= 0)
                        errors.Add($"Item {n}: Value of Sales must be greater than zero. [FBR 0021]");
                }
            }

            // ─ Mixed sale-type guard ─
            // FBR requires exactly ONE sale-type bucket per invoice (because
            // the request has a single scenarioId per bill). Mixing
            // "3rd Schedule Goods" with "Goods at Standard Rate (default)"
            // in the same bill returns 0052 / 0204 from PRAL with no useful
            // line-level detail. Catch it locally and tell the operator
            // exactly which lines to split out.
            if (errors.Count == 0 && invoice.Items != null)
            {
                var byBucket = invoice.Items
                    .Where(i => !string.IsNullOrWhiteSpace(i.SaleType))
                    .GroupBy(i => NormalizeSaleType(i.SaleType))
                    .ToList();
                if (byBucket.Count > 1)
                {
                    var summary = string.Join("; ",
                        byBucket.Select(g => $"\"{g.Key}\" on {g.Count()} line(s)"));
                    errors.Add(
                        "Mixed sale types in one invoice: FBR allows only one sale type per bill. "
                        + $"This bill has: {summary}. "
                        + "Split into separate bills (one per sale type) before submitting.");
                }
            }

            // ─ Tax-engine combination check ─
            // Mirrors what FBR rejects on its side, but locally — single
            // clear message instead of a 0052/0077/0102 from PRAL.
            if (errors.Count == 0 && invoice.Items != null)
            {
                var engine = _services.GetService(typeof(ITaxMappingEngine)) as ITaxMappingEngine;
                if (engine != null)
                {
                    // The scenario the caller is actually filing under wins.
                    // This used to scrape "[SN00x]" out of PaymentTerms and
                    // nothing else, so a bill submitted with ?scenarioId=SN024
                    // whose payment terms carried no marker was pre-flighted
                    // against the WRONG scenario -- and since the scenario is
                    // where the SRO defaults live, the operator was told
                    // "Rate 25% requires SRO Schedule reference" on a bill that
                    // had one. The marker stays as a fallback: bills created
                    // before scenarioId was threaded through still carry it.
                    string? scen = string.IsNullOrWhiteSpace(scenarioId)
                        ? null
                        : scenarioId.Trim().ToUpperInvariant();
                    if (scen == null && !string.IsNullOrEmpty(invoice.PaymentTerms))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(
                            invoice.PaymentTerms, @"\[\s*(SN\d{3})\s*\]",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (m.Success) scen = m.Groups[1].Value.ToUpperInvariant();
                    }

                    var itemList = invoice.Items
                        .Select(ii => ApplyAdjustmentOverlay(ii, company.InventoryOverlayEnabled))
                        .ToList();
                    for (int i = 0; i < itemList.Count; i++)
                    {
                        var item = itemList[i];
                        var input = new TaxResolutionInput(
                            CompanyId: company.Id,
                            HsCode: item.HSCode,
                            ScenarioCode: scen,
                            Rate: invoice.GSTRate,
                            BuyerRegistrationType: MapBuyerRegType(buyer.RegistrationType),
                            InvoiceDate: invoice.Date,
                            ProvinceCode: company.FbrProvinceCode,
                            TransactionTypeId: null,
                            SaleTypeOverride: item.SaleType,
                            Uom: item.UOM,
                            FbrUomId: item.FbrUOMId,
                            // What the operator actually put on the line. Without
                            // these the engine could only see the scenario's
                            // default, so a hand-entered SRO reference was
                            // invisible to the very check that demands one.
                            SroScheduleNo: item.SroScheduleNo,
                            SroItemSerialNo: item.SroItemSerialNo
                        );
                        var combo = await engine.ValidateCombinationAsync(
                            input, item.LineTotal, item.FixedNotifiedValueOrRetailPrice);
                        foreach (var err in combo)
                            errors.Add($"Item {i + 1}: {err}");
                    }
                }
            }

            if (errors.Count > 0)
            {
                return new FbrSubmissionResult
                {
                    Success = false,
                    ErrorMessage = "Pre-validation failed:\n" + string.Join("\n", errors.Select(e => $"• {e}"))
                };
            }

            return null;
        }

        /// Map our RegistrationType values to FBR's expected "Registered"/"Unregistered"
        /// <summary>The standard-rate scenario a buyer of this registration type
        /// files under when nobody chose one: SN002 unregistered, SN001 registered.</summary>
        internal static string DefaultScenarioFor(Client buyer)
            => MapBuyerRegType(buyer.RegistrationType) == "Unregistered" ? "SN002" : "SN001";

        private static string MapBuyerRegType(string? regType) => (regType ?? "Registered") switch
        {
            "Registered" => "Registered",
            "Unregistered" => "Unregistered",
            "FTN" => "Registered",          // FTN holders are registered
            "CNIC" => "Unregistered",       // CNIC-only means unregistered for GST
            _ => "Registered"
        };

        // ═══════════════════════════════════════════════════════════
        //  Submit & Validate
        // ═══════════════════════════════════════════════════════════

        public async Task<FbrSubmissionResult> SubmitInvoiceAsync(int invoiceId, string? scenarioId = null)
            => await PostInvoiceAsync(invoiceId, isSubmit: true, scenarioId, dryRun: false);

        public async Task<FbrSubmissionResult> ValidateInvoiceAsync(int invoiceId, string? scenarioId = null)
            => await PostInvoiceAsync(invoiceId, isSubmit: false, scenarioId, dryRun: false);

        /// <summary>
        /// Build the exact JSON Submit would POST to FBR, without sending it:
        /// the same catalog refresh, grouping and tax arithmetic, so what the
        /// operator reads here is what FBR gets. Nothing is saved — the refresh
        /// is applied to copies of the lines — and the pre-flight is skipped,
        /// so an incomplete bill can still be looked at.
        /// </summary>
        public async Task<FbrSubmissionResult> PreviewInvoicePayloadAsync(int invoiceId, string? scenarioId = null)
            => await PostInvoiceAsync(invoiceId, isSubmit: false, scenarioId, dryRun: true);

        /// <summary>
        /// An untracked copy of a line, overlay included, for the preview to
        /// refresh from the catalog without any risk of it being saved.
        /// </summary>
        private InvoiceItem CopyLine(InvoiceItem line)
        {
            var copy = (InvoiceItem)_db.Entry(line).CurrentValues.ToObject();
            copy.Adjustment = line.Adjustment;
            return copy;
        }

        /// <summary>
        /// What the reader must know when the previewed bill is already filed:
        /// it is rebuilt from today's records, not read back from FBR. Null for
        /// a bill still to be sent, where the payload simply is what will go.
        /// </summary>
        private static string? PreviewNote(Invoice invoice, bool isFiled, decimal furtherTaxFiled)
        {
            if (!isFiled) return null;
            if (invoice.FbrFiledManually)
                return "This invoice was filed by hand on FBR's portal. Nothing was sent from here; this is what would have been sent.";
            var note = "This invoice is already filed. This is rebuilt from the invoice as it is now; FBR Monitor keeps the request that was sent.";
            if (furtherTaxFiled != invoice.FurtherTaxAmount)
                note += $" FBR was sent further tax of {furtherTaxFiled:N2}, while the invoice carries {invoice.FurtherTaxAmount:N2}: "
                    + "until 19 November 2026 an unregistered buyer was filed at 4% whatever the invoice said.";
            return note;
        }

        private async Task<FbrSubmissionResult> PostInvoiceAsync(int invoiceId, bool isSubmit, string? scenarioId, bool dryRun)
        {
            // ── Load entities ──
            var invoice = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (invoice == null)
                return Fail("Invoice not found.");

            // A voided bill is a non-document — never validate, submit, or
            // even preview it against FBR.
            if (invoice.IsCancelled)
                return Fail("This bill has been cancelled and cannot be sent to FBR.");

            // An SRB / no-tax bill is a sale outside FBR: never previewed,
            // validated or submitted, whatever path the request came by.
            if (BillTaxTreatment.IsOutsideFbr(invoice.TaxTreatment))
                return Fail("This bill is outside FBR and cannot be previewed, validated or submitted to FBR.");

            // Audit C-4 (2026-05-08) + double-submit incident (2026-08-05):
            // a network drop AFTER FBR received the submit but BEFORE we got the
            // response, OR two concurrent clicks, would let a second Submit POST
            // reach FBR and produce a duplicate IRN (invoice 3816 — FBR does NOT
            // honour our X-Idempotency-Key). These checks are early, friendly
            // bail-outs so we don't build a payload for a bill that can't be
            // submitted; the REAL safety mechanism is the atomic claim right
            // before the POST (see PostAsync below). Validate is idempotent on
            // FBR's side and is never blocked; only commit-bearing Submit is.
            if (isSubmit && !dryRun)
            {
                if (!string.IsNullOrWhiteSpace(invoice.FbrIRN))
                {
                    _logger.LogWarning(
                        "Refused duplicate FBR submit for invoice {InvoiceId} — IRN {Irn} already issued",
                        invoiceId, invoice.FbrIRN);
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        AlreadyInProgress = true,
                        ErrorMessage = $"This invoice was already submitted to FBR. IRN: {invoice.FbrIRN}. " +
                                       "If you believe the original submission did not reach FBR, an administrator can reset it.",
                    };
                }
                // Filed by hand on the FBR portal: Submitted with no IRN, so the
                // IRN check above lets it through. The claim below refuses it
                // too; this just says why.
                if (invoice.FbrFiledManually)
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        AlreadyInProgress = true,
                        ErrorMessage = $"This bill was filed manually on the FBR portal as {invoice.FbrInvoiceNumber}. " +
                                       "It must not be sent again.",
                    };
                if (string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Submitting, StringComparison.OrdinalIgnoreCase))
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        AlreadyInProgress = true,
                        ErrorMessage = "A submission for this invoice is already in progress. " +
                                       "Please wait a moment and refresh — do not submit again.",
                    };
                if (string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Uncertain, StringComparison.OrdinalIgnoreCase))
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        AlreadyInProgress = true,
                        ErrorMessage = "A previous submission for this invoice timed out and its FBR outcome is " +
                                       "unconfirmed. An administrator must verify it at FBR and reset it before it " +
                                       "can be submitted again.",
                    };
            }

            var company = await _companyRepo.GetByIdAsync(invoice.CompanyId);
            if (company == null)
                return Fail("Company not found.");

            // Auto-detect the scenario from paymentTerms when the caller didn't
            // explicitly pass one. Test bills seeded with a "[SN00x] …" prefix
            // on their paymentTerms/documentType field get routed to the
            // right scenario automatically, so the UI's Validate All / Submit
            // All buttons work without the operator remembering each bill's
            // scenario number.
            if (string.IsNullOrWhiteSpace(scenarioId)
                && !string.IsNullOrEmpty(invoice.PaymentTerms))
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    invoice.PaymentTerms, @"\[\s*(SN\d{3})\s*\]",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success) scenarioId = m.Groups[1].Value.ToUpperInvariant();
            }

            if (string.IsNullOrEmpty(company.FbrToken))
                return Fail("FBR token is not configured for this company. Go to Company settings → FBR Token.");

            var buyer = invoice.Client;
            if (buyer == null)
                return Fail("Invoice client data is missing.");

            // The bill's OWN scenario -- the caller's, or its [SNxxx] marker --
            // captured before the buyer-based default below fills the gap for
            // older bills that never carried one. Only this one may decide a
            // line's sale type in the catalog refresh further down.
            var billScenario = TaxScenarios.Find(scenarioId);

            // Sandbox needs a scenario on every payload, and when neither the
            // caller nor the bill's [SNxxx] marker named one this used to fall
            // back to SN001 unconditionally -- so every bill for an Unregistered
            // buyer was refused "[0205] Provided scenario not valid for
            // unregistered user" (three live bills, 2026-09-10). The default
            // now follows the buyer: SN002 for an unregistered one, SN001
            // otherwise. Production sends no scenario, so this is sandbox-only.
            if (string.IsNullOrWhiteSpace(scenarioId))
                scenarioId = DefaultScenarioFor(buyer);

            bool isSandbox = company.FbrEnvironment != "production";

            // ── Refresh FBR-classification fields from the live ItemType ──
            // Operators expect the bill to track the catalog at submit time:
            // if they fix an Item Type's UoM / HS Code / Sale Type after a
            // bill was created, the next Validate or Submit must use the
            // corrected catalog values — not the stale snapshot taken when
            // the bill was first saved. (FBR error 0099 happens precisely
            // because the snapshot drifted from the catalog.)
            //
            // Boundaries:
            //   • Only runs for non-Submitted bills. Submitted bills carry
            //     their own audit-locked snapshot — re-validating one is
            //     a no-op for FBR but we don't rewrite history.
            //   • Only refreshes lines that carry an ItemTypeId. Lines
            //     created without picking from the catalog (free-text) keep
            //     their operator-typed values; the pre-flight HS_UOM check
            //     still blocks any mismatch there.
            //   • Touches only the four FBR-classification fields
            //     (HSCode / UOM / FbrUOMId / SaleType) plus the display
            //     ItemTypeName. Quantity / unit price / SRO references
            //     stay as the operator entered them.
            //   • The preview applies it too, on copies that are never saved.
            //     It used to skip it, and so could show a sale type, unit or
            //     HS code that Submit then replaced (2026-12-27).
            var isFiled = string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Submitted, StringComparison.OrdinalIgnoreCase);
            var lines = dryRun ? invoice.Items.Select(CopyLine).ToList() : invoice.Items.ToList();
            if (!isFiled)
            {
                var typeIds = invoice.Items
                    .Where(ii => ii.ItemTypeId.HasValue)
                    .Select(ii => ii.ItemTypeId!.Value)
                    .Distinct()
                    .ToList();
                if (typeIds.Count > 0)
                {
                    var liveTypes = await _db.ItemTypes
                        .Where(t => typeIds.Contains(t.Id))
                        .ToDictionaryAsync(t => t.Id);

                    bool anyChanged = false;
                    foreach (var line in lines)
                    {
                        if (!line.ItemTypeId.HasValue) continue;
                        if (!liveTypes.TryGetValue(line.ItemTypeId.Value, out var t)) continue;

                        if (line.HSCode != t.HSCode) { line.HSCode = t.HSCode; anyChanged = true; }
                        if ((line.UOM ?? "") != (t.UOM ?? "")) { line.UOM = t.UOM ?? ""; anyChanged = true; }
                        if (line.FbrUOMId != t.FbrUOMId) { line.FbrUOMId = t.FbrUOMId; anyChanged = true; }
                        // An item type with NO sale type used to copy its null onto the
                        // line here, and pre-flight then refused the bill for the very
                        // field this sync had just erased. The catalog wins when it has
                        // a value; otherwise the line keeps its own, or takes the
                        // company default (FbrSaleTypeDefaults, 2026-09-10).
                        //
                        // Except when the bill names its scenario (2026-09-24). A
                        // scenario fixes ONE sale type for every line -- the bill form
                        // locks each line to it, and FBR refuses a line whose sale type
                        // is another scenario's ([0204]). Letting the catalog win here
                        // turned an SN008 line for an item catalogued at standard rate
                        // back into a standard-rate line at validate time, so a 3rd
                        // Schedule bill could never file; SN024 / SN005 / SN006 lines
                        // went the same way for any item with a sale type of its own.
                        var syncedSaleType = !string.IsNullOrWhiteSpace(billScenario?.SaleType)
                            ? billScenario!.SaleType
                            : !string.IsNullOrWhiteSpace(t.SaleType)
                                ? t.SaleType
                                : FbrSaleTypeDefaults.Resolve(line.SaleType, company);
                        if (line.SaleType != syncedSaleType) { line.SaleType = syncedSaleType; anyChanged = true; }
                        if (line.ItemTypeName != t.Name) { line.ItemTypeName = t.Name; anyChanged = true; }
                    }

                    if (anyChanged && !dryRun)
                        await _db.SaveChangesAsync();
                }
            }

            // ── Pre-validate ──
            // Skipped for dry-run preview so the operator can inspect the
            // would-be JSON even when fields are incomplete (preview is
            // for shape-checking; missing-field errors are caught later
            // when they actually click Validate / Submit).
            if (!dryRun)
            {
                var preResult = await PreValidate(invoice, company, buyer, scenarioId);
                if (preResult != null)
                {
                    // A pre-flight rejection never reaches FBR, and until now it
                    // was not written to the communication log either -- so a
                    // failed Validate showed the operator an error on screen and
                    // left FBR Monitor completely empty, which reads as "the
                    // system did nothing" (reported 2026-09-15).
                    //
                    // Logged with httpStatus 0 and no response body, which is
                    // exactly what "we never called them" looks like; the
                    // endpoint is the one the call WOULD have used.
                    var preErrors = preResult.ErrorMessage;
                    if (string.IsNullOrWhiteSpace(preErrors) && preResult.ItemErrors?.Count > 0)
                        preErrors = string.Join(" | ", preResult.ItemErrors
                            .Select(e => e.Error ?? e.StatusCode ?? "")
                            .Where(x => x.Length > 0));
                    // "Warning", not "Error": ResolveFbrStatus maps an Error with
                    // httpStatus 0 to "uncertain", which means "the bytes may have
                    // reached FBR and the answer was lost" and is deliberately NOT
                    // re-submittable (CLAUDE.md 10). Nothing was sent here, so the
                    // honest status is "rejected" -- fix the data and try again.
                    await AuditFbr("Warning", isSubmit ? "Submit" : "Validate", invoice.Id,
                        isSubmit ? GetSubmitUrl(company) : GetValidateUrl(company),
                        null, null, 0,
                        string.IsNullOrWhiteSpace(preErrors)
                            ? "Pre-flight validation failed before the request was sent."
                            : "Not sent to FBR - " + preErrors);
                    return preResult;
                }
            }

            // Stock availability is NOT a gate on FBR submission. Sales /
            // tax compliance comes first — most operators care about
            // filing on time, not inventory accuracy. If a sale exceeds
            // on-hand, Stock OUT still emits after the successful submit
            // (so on-hand goes negative), and the dashboard surfaces that
            // in red. Operator catches up by recording the matching
            // PurchaseBill or an opening-balance adjustment later.

            // ── Resolve province names ──
            var sellerProvince = await ResolveProvinceNameAsync(company, company.FbrProvinceCode);
            var buyerProvince = await ResolveProvinceNameAsync(company, buyer.FbrProvinceCode);

            // With the static-fallback in ResolveProvinceNameAsync, these errors
            // only fire for province codes outside the FBR-published 1..8 range —
            // a genuine data issue on the Company/Client record.
            if (string.IsNullOrEmpty(sellerProvince))
                return Fail($"Seller province code {company.FbrProvinceCode} is not a valid FBR province. Valid codes: 1..8 (see FBR /pdi/v1/provinces). Fix on Company → FBR Settings.");
            if (string.IsNullOrEmpty(buyerProvince))
                return Fail($"Buyer province code {buyer.FbrProvinceCode} is not a valid FBR province. Valid codes: 1..8. Fix on the Client record.");

            // ── Determine buyer NTN/CNIC ──
            var buyerRegType = MapBuyerRegType(buyer.RegistrationType);
            var buyerNtnCnic = !string.IsNullOrEmpty(buyer.NTN) ? buyer.NTN
                             : !string.IsNullOrEmpty(buyer.CNIC) ? buyer.CNIC
                             : "";
            // For unregistered buyers, buyerNTNCNIC is optional per V1.12
            if (buyerRegType == "Unregistered" && string.IsNullOrEmpty(buyerNtnCnic))
                buyerNtnCnic = "";

            // ── Sanitize NTN/CNIC ──
            // Uses the shared class-level helpers (FbrService.SanitizeNtn /
            // StripAllDigits) so pre-validate and payload build can't drift.
            // Seller: Helpers/FbrSellerIdentity, the same call the pre-flight
            // makes, so what passes validation is exactly what is sent. CNIC
            // wins when present (every currently configured company files that
            // way); an NTN-only seller files under its NTN, which FBR accepts.
            var sellerNtnCnic = FbrSellerIdentity.Resolve(company).Value;
            // Buyer: the same FbrBuyerIdentity rule pre-flight applied -- the
            // 7-character NTN (letter kept, check digit dropped) or the 13-digit CNIC.
            buyerNtnCnic = FbrBuyerIdentity.Resolve(buyer.NTN, buyer.CNIC, buyerRegType == "Registered").Value;

            // ── Build V1.12 request ──
            var fbrRequest = new FbrInvoiceRequest
            {
                InvoiceType = await ResolveDocTypeAsync(invoice.DocumentType),
                InvoiceDate = invoice.Date.ToString("yyyy-MM-dd"),
                SellerNTNCNIC = sellerNtnCnic,
                SellerBusinessName = SanitizeForFbr(company.Name),
                SellerProvince = sellerProvince,
                SellerAddress = SanitizeForFbr(company.FullAddress),
                BuyerNTNCNIC = buyerNtnCnic,
                BuyerBusinessName = SanitizeForFbr(buyer.Name),
                BuyerProvince = buyerProvince,
                BuyerAddress = SanitizeForFbr(buyer.Address),
                BuyerRegistrationType = buyerRegType,
                // Notes (Debit=9 / Credit=10) reference the ORIGINAL invoice's
                // IRN, stored on OriginalInvoiceRefIRN — NOT this note's own
                // FbrIRN (which is null until the note itself is submitted).
                InvoiceRefNo = (invoice.DocumentType == 9 || invoice.DocumentType == 10) ? (invoice.OriginalInvoiceRefIRN?.Trim() ?? "") : "",
                // Reason (FBR 0027) + remarks (0028) — notes only; null omits them.
                Reason = (invoice.DocumentType == 9 || invoice.DocumentType == 10)
                    ? (string.IsNullOrWhiteSpace(invoice.NoteReason) ? null : invoice.NoteReason.Trim())
                    : null,
                ReasonRemarks = (invoice.DocumentType == 9 || invoice.DocumentType == 10)
                    ? (string.IsNullOrWhiteSpace(invoice.NoteReasonRemarks) ? null : invoice.NoteReasonRemarks.Trim())
                    : null,
                // Sandbox requires a scenarioId (FBR 0201) — including for
                // debit/credit notes (confirmed: omitting it → 0201). Notes
                // carry the same scenario as their originating sale.
                // The default must follow the BUYER. SN001 is "goods at standard
                // rate to REGISTERED buyers" and SN002 is the unregistered
                // equivalent, so defaulting every bill to SN001 guaranteed
                // [0205] "Provided scenario not valid for unregistered user" on
                // any ordinary sandbox bill raised for a walk-in customer -- the
                // scenario contradicted the buyer the same payload carried
                // (found on production 2026-09-15). Sandbox only; production
                // sends no scenario at all.
                ScenarioId = isSandbox ? ResolveStandardRateScenario(scenarioId, buyerRegType) : null,
                Items = new List<FbrInvoiceItemRequest>()
            };

            // ── Dual-book overlay (2026-05-11) ───────────────────────────────
            // Before grouping for FBR, apply any InvoiceItemAdjustment
            // overlay so the digital invoice carries the operator's
            // tax-claim-optimized decomposition (qty + unit_price + item-
            // type) rather than the printed-bill values. Each row is
            // projected into an "effective" copy — NULL overlay fields
            // fall back to the underlying InvoiceItem. The printed bill
            // is NEVER touched; only this in-memory view is.
            var effectiveItems = lines
                .Select(ii => ApplyAdjustmentOverlay(ii, company.InventoryOverlayEnabled)).ToList();

            // ── Item-Type grouping (mirrors the Tax Invoice print) ───────────
            //
            // The Tax Invoice we hand to clients groups bill lines by ItemType
            // (sum of quantities + sum of line totals, one row per type),
            // because that's how the buyer sees their purchase: 5 batteries,
            // 2 rolls of adhesive tape — not 5 separate battery line items.
            //
            // Mirror that grouping in the FBR payload so the digital invoice
            // matches what FBR would expect to see on the printed tax
            // invoice. Same rule as PrintTaxInvoiceDto: only group when EVERY
            // line has an ItemTypeName; if any line is unclassified, fall
            // back to per-line emission (same fallback the print uses).
            //
            // The grouping is safe because each line's HSCode / UOM / SaleType
            // / SROs are derived from the catalog ItemType, so all lines in
            // a group share those fields. Sum-of-LineTotals × rate gives the
            // same FBR-tax answer as summing per-line tax (linear in value).
            // 3rd Schedule items also work correctly: summed retail price
            // × rate is the same as sum of per-line retail × rate.
            var fbrItems = effectiveItems.All(ii => !string.IsNullOrWhiteSpace(ii.ItemTypeName))
                ? effectiveItems
                    .GroupBy(ii => ii.ItemTypeName)
                    .Select(g =>
                    {
                        var first = g.First();
                        return new InvoiceItem
                        {
                            // Keep ItemType-derived fields (all lines in a
                            // group share these because they came from the
                            // same catalog row).
                            ItemTypeId = first.ItemTypeId,
                            ItemTypeName = g.Key,
                            UOM = first.UOM,
                            FbrUOMId = first.FbrUOMId,
                            HSCode = first.HSCode,
                            SaleType = first.SaleType,
                            SroScheduleNo = first.SroScheduleNo,
                            SroItemSerialNo = first.SroItemSerialNo,
                            // The group's name. Not filed: ProductDescription
                            // is sent blank (see the payload below).
                            Description = g.Key,
                            // Sum the value-bearing columns.
                            Quantity = g.Sum(ii => ii.Quantity),
                            LineTotal = g.Sum(ii => ii.LineTotal),
                            FixedNotifiedValueOrRetailPrice = g.Sum(ii => ii.FixedNotifiedValueOrRetailPrice ?? 0m),
                        };
                    })
                    .ToList()
                : effectiveItems.ToList();

            // Merge items FBR cannot tell apart (2026-11-12). ProductDescription
            // is filed blank, so two item types sharing an HS code, unit, sale
            // type and SRO reach PRAL as the same item with different
            // quantities -- refused "DUPLICATE INVOICE EXISTS" on the second
            // (importer bill 115: two OSRAM track lights, HS 9405.1190). Summing
            // them files the same goods and value as one item. This is the
            // filed payload only (validate, submit and the preview): the bill,
            // its lines with their own HS codes, and its prints are untouched.
            fbrItems = fbrItems
                .GroupBy(ii => (
                    Hs: (ii.HSCode ?? "").Trim(),
                    Uom: (ii.UOM ?? "").Trim().ToLowerInvariant(),
                    ii.FbrUOMId,
                    Sale: (ii.SaleType ?? "").Trim().ToLowerInvariant(),
                    Sro: (ii.SroScheduleNo ?? "").Trim(),
                    Serial: (ii.SroItemSerialNo ?? "").Trim()))
                .Select(g => g.Count() == 1 ? g.First() : new InvoiceItem
                {
                    ItemTypeId = g.First().ItemTypeId,
                    ItemTypeName = g.First().ItemTypeName,
                    UOM = g.First().UOM,
                    FbrUOMId = g.First().FbrUOMId,
                    HSCode = g.First().HSCode,
                    SaleType = g.First().SaleType,
                    SroScheduleNo = g.First().SroScheduleNo,
                    SroItemSerialNo = g.First().SroItemSerialNo,
                    Description = g.First().Description,
                    Quantity = g.Sum(ii => ii.Quantity),
                    LineTotal = g.Sum(ii => ii.LineTotal),
                    FixedNotifiedValueOrRetailPrice = g.Sum(ii => ii.FixedNotifiedValueOrRetailPrice ?? 0m),
                })
                .ToList();

            // Resolve UOM descriptions + compute FBR-compliant tax numbers per
            // (grouped) item. Helpers/FbrLineTax encodes the three rules that
            // differ from plain "line × rate":
            //   1) 3rd Schedule Goods: tax is BACKED OUT of tax-inclusive MRP
            //      salesTax = retailPrice × rate / (1 + rate)
            //   2) Unregistered-buyer standard-rate: add 4% further tax
            //   3) End-consumer retail (SN026/027/028): NO further tax even if unregistered
            // One reference lookup per DISTINCT sale type, not per line. The
            // rates are the same for every line that shares a sale type, and a
            // ten-line bill would otherwise make twenty HTTP calls to PRAL
            // before it made the one that matters.
            var rateDescBySaleType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // A bill filed before the 2026-11-19 fix reached FBR with the
            // statutory 4% whatever its own rate said. Its preview states what
            // was filed; everything sent now follows the bill.
            var filedUnderOldRule = dryRun && isFiled && !invoice.FbrFiledManually
                && FbrLineTax.FiledUnderStatutoryRule(invoice.FbrSubmittedAt);

            foreach (var item in fbrItems)
            {
                var uomDesc = await ResolveUomDesc(company, item.FbrUOMId, item.UOM, item.HSCode);
                // Normalise the sale-type string to the §9 canonical form.
                // Older seed rows + manually-entered bills sometimes carry
                // lowercase "Goods at standard rate (default)" which FBR
                // (post-2025-05) rejects with 0052 even though both casings
                // were tolerated historically. Mapping to the spec form
                // here means the FBR payload is always canonical regardless
                // of what the row stored.
                var saleType = NormalizeSaleType(FbrSaleTypeDefaults.Resolve(item.SaleType, company));

                // FBR's own wording for this line's rate, resolved BEFORE the
                // tax is worked out: a compound rate ("18% and Rs. 80 per
                // Liter") changes the AMOUNT as well as the string, and filing
                // the percentage leg alone is refused [0103].
                if (!rateDescBySaleType.TryGetValue(saleType, out var rateDesc))
                {
                    rateDesc = await ResolveRateDescAsync(company, invoice, saleType);
                    rateDescBySaleType[saleType] = rateDesc;
                }

                var (salesTax, furtherTax, retailPrice) =
                    MyApp.Api.Helpers.FbrLineTax.Compute(item, invoice.GSTRate, buyerRegType, fbrRequest.ScenarioId,
                        invoice.FurtherTaxRate, rateDesc, followDocumentFurtherTax: !filedUnderOldRule);

                // FBR rule [0077]: "Valid SRO/Schedule No. is mandatory where rate
                // is not 18%." Prefer the operator-set value on the item; fall
                // back to the canonical EIGHTH SCHEDULE Table 1 + serial 82 for
                // reduced-rate scenarios so users aren't forced to configure
                // it when they're just running the sandbox tests.
                string sroScheduleNo = item.SroScheduleNo ?? "";
                string sroItemSerialNo = item.SroItemSerialNo ?? "";
                var isReducedRate = saleType.IndexOf("Reduced", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isReducedRate && invoice.GSTRate != 18m
                    && string.IsNullOrWhiteSpace(sroScheduleNo))
                {
                    // FBR's own srO_DESC for rateId 109, with a serial that is
                    // actually in that schedule's SROItem list. Serial 70 (from
                    // PRAL's published SN028 sample) is not, and draws [0078].
                    sroScheduleNo = "EIGHTH SCHEDULE Table 1";
                    sroItemSerialNo = "19";
                }

                fbrRequest.Items.Add(new FbrInvoiceItemRequest
                {
                    HsCode = item.HSCode ?? "",
                    // Deliberately EMPTY (maintainer's decision, 2026-10-06):
                    // the operator does not want product wording filed with
                    // FBR. PRAL's spec lists the field as required, but the
                    // sandbox validates "" (and an omitted field) as Valid, so
                    // the key is kept and sent blank. The bill's own lines and
                    // prints keep their descriptions -- only the filing is blank.
                    ProductDescription = "",
                    // FBR wants its OWN rate description here, and for an
                    // exempt supply that word is "Exempt", not "0%" -- which is
                    // what saletyperates returns for transaction type 81
                    // (ratE_ID 133, ratE_DESC "Exempt", value 0). Sending "0%"
                    // draws [0046] "Provided Rate is not correct", which reads
                    // as a rate problem and is really a vocabulary one.
                    Rate = rateDesc,
                    UoM = uomDesc,
                    // Quantity is stored at 12dp since 2026-09-02, but PRAL has only ever
                    // received <=4dp (the old decimal(18,4) column), so keep transmitting
                    // that precision rather than changing a government API's payload as a
                    // side effect of a UI change. The tax base is ValueSalesExcludingST
                    // (money, 2dp) — FBR is not sent a unit price at all — so this only
                    // affects the descriptive quantity, never a computed tax figure.
                    Quantity = Math.Round(item.Quantity, 4, MidpointRounding.AwayFromZero),
                    TotalValues = 0,
                    ValueSalesExcludingST = item.LineTotal,
                    FixedNotifiedValueOrRetailPrice = retailPrice,
                    SalesTaxApplicable = salesTax,
                    SalesTaxWithheldAtSource = 0,
                    // Reduced-rate: FBR rejects numeric 0 with [0091], so
                    // serialise as empty string. All other scenarios use 0.
                    ExtraTax = isReducedRate ? (object)"" : (object)0m,
                    FurtherTax = furtherTax,
                    SroScheduleNo = sroScheduleNo,
                    FedPayable = 0,
                    Discount = 0,
                    SaleType = saleType,
                    SroItemSerialNo = sroItemSerialNo
                });
            }

            // The bill and the filing state ONE further tax figure. Items are
            // rounded one by one, so settle the paisa onto the largest of them.
            var settledFurtherTax = FurtherTaxCalculator.SettleToBill(
                invoice.FurtherTaxAmount, fbrRequest.Items.Select(i => i.FurtherTax).ToList());
            for (var i = 0; i < settledFurtherTax.Length; i++)
                fbrRequest.Items[i].FurtherTax = settledFurtherTax[i];

            // ── Call FBR API ──
            var action = isSubmit ? "Submit" : "Validate";
            var url = isSubmit ? GetSubmitUrl(company) : GetValidateUrl(company);
            var json = JsonSerializer.Serialize(fbrRequest, JsonOptions);

            // Dry-run preview — return the built JSON without POSTing
            // anything and without writing to the FBR audit log. Lets
            // operators inspect the grouping/values pre-flight.
            if (dryRun)
            {
                return new FbrSubmissionResult
                {
                    Success = true,
                    Preview = new FbrPayloadPreview
                    {
                        Json = json,
                        Url = GetSubmitUrl(company),
                        Note = PreviewNote(invoice, isFiled, fbrRequest.Items.Sum(i => i.FurtherTax)),
                        ItemCount = fbrRequest.Items.Count,
                        OriginalLineCount = invoice.Items.Count,
                    }
                };
            }

            // Tracks whether the POST bytes actually left our process. Lets the
            // generic catch below distinguish "never sent" (safe to retry → Failed)
            // from "sent, outcome unknown" (must not auto-retry → Uncertain).
            bool posted = false;
            try
            {
                var httpClient = CreateClient(company);
                var content = new StringContent(json, Encoding.UTF8, "application/json");

                // Idempotency key — stable hash of (companyId, invoiceId, version).
                // Sent on every submit so if FBR ever adds server-side dedup
                // (or a proxy / WAF inspects it) the same key prevents a double-
                // submit. Validate calls also carry one for log correlation.
                var idempotencyKey = ComputeIdempotencyKey(invoice.CompanyId, invoice.Id, invoice.CreatedAt);
                content.Headers.Add("X-Idempotency-Key", idempotencyKey);

                // ── Atomic submit claim (double-submit incident 2026-08-05) ──
                // The load-time IRN check above is a check-then-act race: two
                // concurrent submits both read FbrIRN=null, both fall through here,
                // both POST — and FBR issues two IRNs because it ignores our
                // idempotency key (invoice 3816). Close the race with a single
                // conditional UPDATE. The row lock serialises concurrent claims;
                // exactly one flips a submittable status to "Submitting" (1 row).
                // Every other caller gets 0 rows and is turned away BEFORE any POST
                // leaves our system. Cross-process safe; reuses the FbrStatus
                // string (no new column, no migration). A bill in "Submitting",
                // "Submitted" or "Uncertain" is deliberately NOT claimable.
                if (isSubmit)
                {
                    // WHERE mirrors FbrSubmissionStatus.IsSubmittable — kept as
                    // inline constant comparisons because EF cannot translate a
                    // method call to SQL. If you change one, change the other.
                    var claimed = await _db.Invoices
                        .Where(i => i.Id == invoice.Id
                                 && i.FbrIRN == null
                                 && (i.FbrStatus == null
                                     || i.FbrStatus == FbrSubmissionStatus.Failed
                                     || i.FbrStatus == FbrSubmissionStatus.Validated))
                        .ExecuteUpdateAsync(s => s.SetProperty(i => i.FbrStatus, FbrSubmissionStatus.Submitting));

                    if (claimed == 0)
                    {
                        _logger.LogWarning(
                            "FBR submit claim lost for invoice {InvoiceId} — a concurrent submit is in progress, " +
                            "or the bill is already Submitted/Uncertain. No POST sent.", invoice.Id);
                        return new FbrSubmissionResult
                        {
                            Success = false,
                            AlreadyInProgress = true,
                            ErrorMessage = "A submission for this invoice is already in progress. " +
                                           "Please wait a moment and refresh — do not submit again.",
                        };
                    }
                    // Keep the tracked entity in step with the claim so the final
                    // PersistStatus writes a consistent row.
                    invoice.FbrStatus = FbrSubmissionStatus.Submitting;
                }

                var response = await httpClient.PostAsync(url, content);
                posted = true;   // bytes are on the wire; FBR may now hold this invoice
                var responseBody = await response.Content.ReadAsStringAsync();

                // ── HTTP-level errors ──
                if (!response.IsSuccessStatusCode)
                {
                    var statusCode = (int)response.StatusCode;

                    // Try to extract FBR's own error message from the response body
                    string fbrDetail = "";
                    try
                    {
                        var errResp = JsonSerializer.Deserialize<FbrApiResponse>(responseBody, JsonOptions);
                        if (errResp?.ValidationResponse?.Error != null)
                            fbrDetail = $" FBR says: \"{errResp.ValidationResponse.Error}\"";
                    }
                    catch (JsonException jx)
                    {
                        // FBR returned a non-success status with a body that
                        // isn't the documented FbrApiResponse shape — still
                        // worth logging so we can spot upstream API drift.
                        _logger.LogWarning(jx, "FBR error-body parse failed (status {Status}, first 300 chars): {Body}",
                            statusCode, responseBody.Length > 300 ? responseBody[..300] : responseBody);
                    }

                    // Retry-safety classification (single policy, see
                    // FbrSubmissionStatus.OutcomeFor): a 4xx is a definitive FBR
                    // rejection — nothing was committed, so the bill returns to a
                    // re-submittable "Failed". A 5xx is a server error that MAY have
                    // committed the invoice before failing, so the bill is parked
                    // "Uncertain" and must be reconciled at FBR, never blindly retried.
                    var httpOutcome = FbrSubmissionStatus.OutcomeFor(statusCode, requestSent: true);

                    string errorMsg = statusCode switch
                    {
                        401 => $"FBR authentication failed (0401) — the token is not authorized for seller NTN '{sellerNtnCnic}'. Please verify on IRIS portal that Digital Invoicing is enabled for this NTN and the token is active.{fbrDetail}",
                        403 => $"FBR access denied — your token may not have the required permissions.{fbrDetail}",
                        429 => "FBR rate limit exceeded. Please wait a moment and try again.",
                        >= 500 => $"FBR returned a server error (HTTP {statusCode}), so this submission's outcome is UNCONFIRMED. " +
                                  "Do NOT submit again — FBR may already have recorded this invoice. An administrator must verify it " +
                                  $"at FBR and, only if it is not there, reset it for resubmission.{fbrDetail}",
                        _ => $"FBR API returned HTTP {statusCode}: {responseBody}"
                    };

                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, statusCode, errorMsg);
                    if (isSubmit) await PersistStatus(invoice, httpOutcome, null, errorMsg);
                    return Fail(errorMsg);
                }

                // ── Parse response ──
                FbrApiResponse? fbrResponse;
                try
                {
                    fbrResponse = JsonSerializer.Deserialize<FbrApiResponse>(responseBody, JsonOptions);
                }
                catch (JsonException jx)
                {
                    // FBR returned 2xx but the body doesn't match the
                    // documented contract. Operator-facing message is
                    // generic; full body is in the audit log.
                    _logger.LogError(jx, "FBR success response not parseable as FbrApiResponse (first 500 chars): {Body}",
                        responseBody.Length > 500 ? responseBody[..500] : responseBody);
                    // 2xx but the body isn't the documented contract. FBR
                    // answered 200 — it may well have created the invoice — so the
                    // outcome is UNCONFIRMED, not failed. Uncertain blocks an
                    // auto-retry that could duplicate; an admin verifies + resets.
                    var pmsg = "FBR returned a 200 response we could not interpret, so this submission's outcome " +
                               "is UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it.";
                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, 200, pmsg);
                    if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Uncertain, null, pmsg);
                    return Fail(pmsg);
                }

                var validation = fbrResponse?.ValidationResponse;

                if (validation == null)
                {
                    // 2xx with no validationResponse — same reasoning as above:
                    // FBR responded OK, outcome unconfirmed → Uncertain, not Failed.
                    var msg = "FBR returned a 200 response with no validation result, so this submission's " +
                              "outcome is UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it.";
                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, 200, msg);
                    if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Uncertain, null, msg);
                    return Fail(msg);
                }

                // ── Pattern 1: Header-level error (statusCode "01") ──
                // FBR returns statusCode "01" in two flavours:
                //   (a) header-only error with invoiceStatuses = null
                //       (e.g. token / NTN / scenario auth failures)
                //   (b) header-tagged Invalid + invoiceStatuses populated
                //       with per-item errors (UOM mismatches, duplicates etc.)
                // The original code returned with an empty message in case (b)
                // because validation.Error is empty and ErrorCode is null —
                // the real diagnostics live in invoiceStatuses. Always check
                // there first, falling back to the header strings.
                if (validation.StatusCode == "01")
                {
                    var headerMsg = !string.IsNullOrEmpty(validation.ErrorCode)
                        ? $"[{validation.ErrorCode}] {validation.Error}"
                        : validation.Error ?? "";

                    var itemErrors = validation.InvoiceStatuses?
                        .Where(s => s.StatusCode == "01")
                        .ToList();
                    var itemMsg = itemErrors?.Count > 0
                        ? string.Join("; ", itemErrors.Select(e =>
                            $"Item {e.ItemSNo}: [{e.ErrorCode}] {e.Error}"))
                        : "";

                    var msg = !string.IsNullOrWhiteSpace(itemMsg) ? itemMsg
                            : !string.IsNullOrWhiteSpace(headerMsg) ? headerMsg
                            : "FBR validation failed with unspecified errors.";
                    // Operator hints for the most-confusing PRAL error codes —
                    // particularly 0205 ("scenario not valid for unregistered
                    // user"), which trips up every demo / first-time user who
                    // hasn't yet realised PRAL silently runs STATL on every
                    // buyer NTN. Adds context without altering FBR's verbatim
                    // text (which stays at the head for support traceability).
                    msg = EnrichFbrErrorHint(validation.ErrorCode, msg, invoice);

                    await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, msg);
                    if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Failed, null, msg);
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        FbrStatus = FbrSubmissionStatus.Failed,
                        ErrorMessage = msg,
                        ItemErrors = itemErrors,
                    };
                }

                // ── Pattern 2: Item-level errors (statusCode "00", status "Invalid"/"invalid") ──
                if (validation.Status?.Equals("Invalid", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var errorItems = validation.InvoiceStatuses?
                        .Where(s => s.StatusCode == "01")
                        .ToList();
                    var msg = errorItems?.Count > 0
                        ? string.Join("; ", errorItems.Select(e => $"Item {e.ItemSNo}: [{e.ErrorCode}] {e.Error}"))
                        : validation.Error ?? "FBR validation failed with unspecified item errors.";
                    // Surface the same operator-friendly NTN-context hint if
                    // any line error code matches a known STATL / scenario
                    // confusion case.
                    var firstCode = errorItems?.FirstOrDefault()?.ErrorCode ?? validation.ErrorCode;
                    msg = EnrichFbrErrorHint(firstCode, msg, invoice);

                    await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, msg);
                    if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Failed, null, msg);
                    return new FbrSubmissionResult
                    {
                        Success = false,
                        FbrStatus = FbrSubmissionStatus.Failed,
                        ErrorMessage = msg,
                        ItemErrors = errorItems
                    };
                }

                // ── Pattern 3: Success (statusCode "00", status "Valid") ──
                if (validation.Status?.Equals("Valid", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var irn = fbrResponse?.InvoiceNumber; // top-level IRN (only in POST response)

                    if (isSubmit)
                    {
                        await PersistStatus(invoice, FbrSubmissionStatus.Submitted, irn, null);

                        // 2026-05-12: stock-out is no longer emitted here.
                        // The deduction now happens at invoice save time
                        // (InvoiceService.SyncInvoiceStockMovementsAsync)
                        // so the next bill picking the same Item Type sees
                        // reduced on-hand without having to wait for an
                        // FBR submission. The submit path is purely about
                        // PRAL hand-off now.
                    }
                    else
                    {
                        // Validate success — persist FbrStatus = "Validated"
                        // so the green-check survives a refresh and the
                        // dashboard's Validated counter actually moves.
                        // 2026-05-08: pre-fix this only set the result DTO,
                        // so the DB stayed null and refresh wiped the UI.
                        //
                        // Guard: never downgrade a Submitted bill (which
                        // already has a stronger state + IRN) back to
                        // Validated. Re-validation of a Submitted bill
                        // is allowed by FBR but doesn't change anything
                        // useful on our side.
                        if (!string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Submitted, StringComparison.OrdinalIgnoreCase))
                        {
                            await PersistStatus(invoice, FbrSubmissionStatus.Validated, null, null);
                        }
                    }

                    var successMsg = isSubmit
                        ? $"Invoice {invoice.InvoiceNumber} submitted to FBR successfully. IRN: {irn}"
                        : $"Invoice {invoice.InvoiceNumber} validated by FBR successfully.";
                    await AuditFbr("Info", action, invoice.Id, url, json, responseBody, 200, successMsg);

                    return new FbrSubmissionResult
                    {
                        Success = true,
                        IRN = irn,
                        FbrStatus = isSubmit ? FbrSubmissionStatus.Submitted : FbrSubmissionStatus.Validated
                    };
                }

                // ── Unexpected status ──
                // 2xx with a status we don't recognise (neither Valid nor a known
                // rejection shape). FBR responded OK → outcome unconfirmed →
                // Uncertain so we never auto-resubmit into a possible duplicate.
                var unexpectedMsg = $"FBR returned an unrecognised status ({validation.StatusCode} / {validation.Status}); " +
                                    "this submission's outcome is UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it.";
                await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, unexpectedMsg);
                if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Uncertain, null, unexpectedMsg);
                return Fail(unexpectedMsg);
            }
            catch (HttpRequestException ex)
            {
                // A connect-time failure (DNS / refused / TLS) means nothing was
                // sent → safe to retry (Failed). But this same exception can be
                // thrown while READING the response, after the request was sent —
                // in which case FBR may already hold the invoice → Uncertain.
                _logger.LogError(ex, "FBR {Action} transport error for invoice {InvoiceId} (posted={Posted})", action, invoice.Id, posted);
                var msg = posted
                    ? "The connection to FBR dropped after the request was sent, so this submission's outcome " +
                      "is UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it."
                    : "Cannot connect to FBR. Check your internet connection and ensure your server IP is " +
                      "whitelisted on the FBR IRIS portal, then try again.";
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg);
                if (isSubmit) await PersistStatus(invoice, posted ? FbrSubmissionStatus.Uncertain : FbrSubmissionStatus.Failed, null, msg);
                return Fail(msg);
            }
            catch (TaskCanceledException)
            {
                // Timeout AFTER the request was flushed: FBR may or may not have
                // created the invoice. Marking this "Failed" (re-submittable) is
                // exactly what duplicated invoice 3816. It is "Uncertain" — NOT
                // claimable — so an admin must verify at FBR and reset it. If we
                // never even sent the bytes (connect timeout), it is safe to retry.
                var uncertain = posted;
                var msg = uncertain
                    ? "FBR did not respond in time, so this submission's outcome is UNCONFIRMED. " +
                      "Do NOT submit again — FBR may already have this invoice. An administrator must verify " +
                      "it at FBR and, only if it is not there, reset it for resubmission."
                    : "Could not reach FBR before the request timed out (nothing was sent). Please try again.";
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg);
                if (isSubmit) await PersistStatus(invoice, uncertain ? FbrSubmissionStatus.Uncertain : FbrSubmissionStatus.Failed, null, msg);
                return Fail(msg);
            }
            catch (Exception ex)
            {
                // Audit H10: log the real exception server-side; never return raw
                // ex.Message (SQL/EF/stack text) to the client on this token-
                // sensitive path.
                _logger.LogError(ex, "FBR {Action} failed unexpectedly for invoice {InvoiceId}", action, invoice.Id);
                // If the POST already went out, the outcome is unknown → Uncertain
                // (block auto-retry). If it threw before sending, it's safe to retry.
                var msg = posted
                    ? "An unexpected error occurred after contacting FBR, so this submission's outcome is " +
                      "UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it."
                    : "An unexpected error occurred before the request reached FBR. See the FBR monitor / server logs for details.";
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg);
                if (isSubmit) await PersistStatus(invoice, posted ? FbrSubmissionStatus.Uncertain : FbrSubmissionStatus.Failed, null, msg);
                return Fail(msg);
            }
        }

        private async Task PersistStatus(Invoice invoice, string status, string? irn, string? errorMessage)
        {
            invoice.FbrStatus = status;
            if (irn != null) invoice.FbrIRN = irn;
            invoice.FbrErrorMessage = errorMessage;
            invoice.FbrSubmittedAt = DateTime.UtcNow;
            await _invoiceRepo.UpdateAsync(invoice);
        }

        /// <summary>
        /// The document's FBR reference number: the company's
        /// <c>InvoiceNumberPrefix</c> followed by the document number, with
        /// "CN-"/"DN-" for a credit/debit note. Mirrors what InvoiceService
        /// assigns at creation — the two must agree, because this is the number
        /// on the customer's copy.
        /// </summary>
        private async Task<string> BuildFbrInvoiceNumberAsync(Invoice invoice)
        {
            var company = await _companyRepo.GetByIdAsync(invoice.CompanyId);
            var prefix = company?.InvoiceNumberPrefix ?? "";
            var kind = invoice.DocumentType switch
            {
                10 => "CN-",
                9 => "DN-",
                _ => "",
            };
            return string.IsNullOrEmpty(prefix) && kind.Length == 0
                ? invoice.InvoiceNumber.ToString()
                : $"{prefix}{kind}{invoice.InvoiceNumber}";
        }

        /// <summary>
        /// Admin recovery valve for a bill locked in a non-resubmittable FBR state
        /// (Submitting after a crash, or Uncertain after a timed-out submit). This
        /// is the ONLY sanctioned way to re-open such a bill, and it never POSTs to
        /// FBR. Two modes:
        ///   • "retry"          — clear the FBR fields so it can be submitted again.
        ///                        Safe ONLY once the operator has confirmed at FBR
        ///                        that no invoice exists for this bill.
        ///   • "recordExisting" — record an IRN the operator found at FBR, marking
        ///                        the bill Submitted without sending anything.
        /// Every call is audited with the before/after state and the operator's reason.
        /// </summary>
        public async Task<FbrResetResult> ResetSubmissionAsync(
            int invoiceId, string mode, string? irn, string reason, string? actorUserName,
            string? manualFbrInvoiceNumber = null, IReadOnlyCollection<string>? keepInStockHsCodes = null)
        {
            var invoice = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (invoice == null)
                return new FbrResetResult { Success = false, Message = "Invoice not found." };
            if (BillTaxTreatment.IsOutsideFbr(invoice.TaxTreatment))
                return new FbrResetResult { Success = false, Message = "This bill is outside FBR, so it has no FBR filing to record or reset." };

            // HS codes whose goods stay in stock — only meaningful when recording
            // a filing made by hand. Every other mode puts the invoice back on
            // the normal footing, where every classified line leaves stock.
            var keepCodes = new HashSet<string>(
                (keepInStockHsCodes ?? Array.Empty<string>()).Select(c => (c ?? "").Trim()).Where(c => c.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            if (keepCodes.Count > 0 && !string.Equals((mode ?? "").Trim(), "recordManual", StringComparison.OrdinalIgnoreCase))
                return new FbrResetResult { Success = false, Message = "Only a filing recorded as made by hand can keep goods in stock." };
            var lineCodes = invoice.Items
                .Select(ii => (ii.HSCode ?? ii.ItemType?.HSCode ?? "").Trim())
                .Where(c => c.Length > 0)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = keepCodes.Where(c => !lineCodes.Contains(c)).ToList();
            if (unknown.Count > 0)
                return new FbrResetResult { Success = false, Message = $"HS code {string.Join(", ", unknown)} is not on this invoice." };

            mode = (mode ?? "").Trim();
            var before = $"status={invoice.FbrStatus ?? "(none)"}, irn={invoice.FbrIRN ?? "(none)"}";

            if (string.Equals(mode, "retry", StringComparison.OrdinalIgnoreCase))
            {
                invoice.FbrStatus = null;
                invoice.FbrIRN = null;
                invoice.FbrErrorMessage = null;
                invoice.FbrSubmittedAt = null;
                invoice.FbrFiledManually = false;
                // FbrInvoiceNumber is deliberately NOT cleared. It is assigned
                // when the document is created (Company.InvoiceNumberPrefix +
                // the number), not when it is filed, so clearing it here threw
                // away the bill's own reference for good — nothing reassigns
                // it, and it is the number printed on the customer's copy.
                // Backfilled when an older row has none.
                invoice.FbrInvoiceNumber ??= await BuildFbrInvoiceNumberAsync(invoice);
            }
            else if (string.Equals(mode, "recordExisting", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(irn))
                    return new FbrResetResult { Success = false, Message = "An IRN is required to record an existing FBR submission." };
                invoice.FbrStatus = FbrSubmissionStatus.Submitted;
                invoice.FbrIRN = irn.Trim();
                // The company's OWN prefix, not a hard-coded "INV-". A company
                // filing as "PTC-" had its recorded invoices come back as
                // INV-52 — a reference nobody could match against the copy the
                // customer holds. `??=` because a document that already carries
                // a reference carries the one that was PRINTED on it; recording
                // a filing FBR already holds must not restate that number.
                invoice.FbrInvoiceNumber ??= await BuildFbrInvoiceNumberAsync(invoice);
                invoice.FbrErrorMessage = null;
                invoice.FbrSubmittedAt = DateTime.UtcNow;
                invoice.FbrFiledManually = false;
            }
            else if (string.Equals(mode, "recordManual", StringComparison.OrdinalIgnoreCase))
            {
                // Filed by hand on the FBR portal, so there is no IRN to record.
                // Only from a state where nothing of ours is at FBR: a bill that is
                // Submitting or Uncertain may already be filed under OUR number.
                if (!FbrSubmissionStatus.IsSubmittable(invoice.FbrStatus))
                    return new FbrResetResult { Success = false, Message = "Only a bill that has not been sent to FBR can be recorded as filed manually." };
                if (string.IsNullOrWhiteSpace(manualFbrInvoiceNumber))
                    return new FbrResetResult { Success = false, Message = "The invoice number used on the FBR portal is required." };
                var manualNo = manualFbrInvoiceNumber.Trim();
                if (manualNo.Length > 100) manualNo = manualNo[..100];
                invoice.FbrStatus = FbrSubmissionStatus.Submitted;
                invoice.FbrIRN = null;
                invoice.FbrInvoiceNumber = manualNo;
                invoice.FbrErrorMessage = null;
                invoice.FbrSubmittedAt = DateTime.UtcNow;
                invoice.FbrFiledManually = true;
            }
            else
            {
                return new FbrResetResult { Success = false, Message = "Unknown reset mode. Use 'retry', 'recordExisting' or 'recordManual'." };
            }

            // Which lines keep their goods. Changing it moves stock, so the FBR
            // state, the flags and the stock movements commit together.
            var stockChanged = false;
            foreach (var ii in invoice.Items)
            {
                var keep = keepCodes.Contains((ii.HSCode ?? ii.ItemType?.HSCode ?? "").Trim());
                if (ii.KeepInStock != keep) { ii.KeepInStock = keep; stockChanged = true; }
            }
            var kept = invoice.Items.Where(ii => ii.KeepInStock)
                .Select(ii => (ii.HSCode ?? ii.ItemType?.HSCode ?? "").Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            await using (var tx = await _db.Database.BeginOrJoinTransactionAsync())
            {
                await _invoiceRepo.UpdateAsync(invoice);
                if (stockChanged) await _stock.SyncInvoiceStockMovementsAsync(invoice);
                await tx.CommitAsync();
            }

            try
            {
                var trimmedReason = reason?.Length > 500 ? reason[..500] : reason;
                await _auditLog.LogAsync(new AuditLog
                {
                    Level = "Warning",
                    UserName = actorUserName,
                    HttpMethod = "POST",
                    RequestPath = $"/fbr/{invoiceId}/reset-submission",
                    StatusCode = 200,
                    ExceptionType = "Fbr.ResetSubmission",
                    Message = $"Bill #{invoice.InvoiceNumber}: FBR state reset (mode={mode}). "
                            + $"Before: {before}. After: status={invoice.FbrStatus ?? "(none)"}, irn={invoice.FbrIRN ?? "(none)"}. "
                            + (kept.Count > 0 ? $"Kept in stock: HS {string.Join(", ", kept)}. " : "")
                            + (stockChanged ? "Stock re-synced. " : "")
                            + $"Reason: {trimmedReason}",
                });
            }
            catch { /* audit must never break the reset */ }

            _logger.LogWarning(
                "FBR submission state reset for invoice {InvoiceId} by {User} (mode={Mode}). {Before} -> status={After}",
                invoiceId, actorUserName ?? "(unknown)", mode, before, invoice.FbrStatus ?? "(none)");

            return new FbrResetResult
            {
                Success = true,
                FbrStatus = invoice.FbrStatus,
                FbrIRN = invoice.FbrIRN,
                Message = string.Equals(mode, "retry", StringComparison.OrdinalIgnoreCase)
                    ? "FBR state cleared. The bill can be submitted again."
                    : invoice.FbrFiledManually
                        ? "Recorded as filed manually at FBR. The bill will not be sent again."
                          + (kept.Count > 0 ? $" HS {string.Join(", ", kept)} stays in stock." : "")
                        : "IRN recorded. The bill is now marked Submitted.",
            };
        }

        /// <summary>
        /// Append an operator-friendly hint to a verbatim FBR error message
        /// when the error code is one of the well-known confusion cases. The
        /// raw FBR text stays at the head of the string so support / audit
        /// trails still see exactly what PRAL said; the hint just adds the
        /// "what does this actually mean and what should I do" follow-up the
        /// raw text never carries.
        ///
        /// Most common offender on demo / first-real-bill: 0205 ("Provided
        /// scenario not valid for unregistered user"). PRAL silently runs
        /// STATL on every buyer NTN; an NTN that isn't in PRAL's active
        /// taxpayer list is treated as Unregistered, so SN001 (registered
        /// scenario) is rejected even when the client row in the local DB
        /// says RegistrationType=Registered. The hint tells the operator
        /// exactly what to check.
        /// </summary>
        private static string EnrichFbrErrorHint(string? errorCode, string verbatim, Invoice invoice)
        {
            if (string.IsNullOrWhiteSpace(errorCode) || string.IsNullOrWhiteSpace(verbatim))
                return verbatim;

            // The buyer NTN/CNIC we sent — operator needs to see exactly
            // which identifier PRAL is judging.
            var buyerId = !string.IsNullOrWhiteSpace(invoice.Client?.NTN)
                ? $"NTN '{invoice.Client.NTN}'"
                : !string.IsNullOrWhiteSpace(invoice.Client?.CNIC)
                    ? $"CNIC '{invoice.Client.CNIC}'"
                    : "buyer identifier";

            string? hint = errorCode switch
            {
                "0205" =>
                    $"What this means: PRAL's STATL lookup returns Unregistered for the buyer's {buyerId}, but the bill is using a scenario meant for a Registered buyer (e.g. SN001). " +
                    "Two ways to fix: (a) verify the buyer's NTN is correct and that they're active on IRIS Active Taxpayer List — common cause is a fake / typo'd NTN or a real NTN that's been de-listed; OR " +
                    "(b) switch the bill's scenario to one for Unregistered buyers (SN002, SN026, SN027, or SN028) on Bill Edit → FBR Scenario.",

                "0053" =>
                    $"What this means: PRAL's STATL lookup returns Registered for the buyer's {buyerId}, but the bill is using a scenario meant for an Unregistered buyer (e.g. SN002 / SN026-028). " +
                    "Two ways to fix: (a) confirm the buyer really IS unregistered — if their NTN is on IRIS Active list they're Registered for FBR purposes; OR " +
                    "(b) switch the bill's scenario to a Registered-buyer scenario (SN001 etc.) on Bill Edit → FBR Scenario.",

                "0401" =>
                    "What this means: PRAL accepted the request but the FBR token isn't authorised for this seller NTN. " +
                    "Verify on IRIS portal that Digital Invoicing is enabled for the seller NTN AND that the token currently on Company Settings is the active one (tokens can be rotated server-side without notice).",

                "0007" =>
                    $"What this means: PRAL rejected one of the HS Codes on this bill — it's either not in PRAL's master HS catalogue, or the partial 4-digit form was sent where a full 8-digit PCT is required. " +
                    "Open the bill → fix the offending line's HS Code by picking from the FBR autocomplete (not typed freehand).",

                _ => null,
            };

            return hint == null ? verbatim : $"{verbatim}\n\n— {hint}";
        }

        private static FbrSubmissionResult Fail(string message)
            => new() { Success = false, ErrorMessage = message };

        // ═══════════════════════════════════════════════════════════
        //  FBR tax computation — the math FBR validates against
        // ═══════════════════════════════════════════════════════════
        //
        // Per-line sales tax / further tax / retail price now live in
        // Helpers/FbrLineTax so the Sales Detail report states the same figures
        // this payload carries. Same code, moved verbatim.

        private async Task AuditFbr(string level, string action, int invoiceId,
            string url, string? requestBody, string? responseBody, int httpStatus, string message,
            int? companyId = null, int durationMs = 0, string? fbrErrorCode = null)
        {
            // Truncate + redact bodies once. NTN/CNIC are masked to last-4,
            // credentials (token / jwt) are fully redacted. See
            // Helpers/SensitiveDataRedactor for the full field list.
            // Audit C-2 (2026-05-08): pre-fix the raw payload was persisted verbatim.
            var reqTruncated = requestBody?.Length > 4000 ? requestBody[..4000] : requestBody;
            var respTruncated = responseBody?.Length > 4000 ? responseBody[..4000] : responseBody;
            var reqScrubbed = _redactor.Scrub(reqTruncated);
            var respScrubbed = _redactor.Scrub(respTruncated);

            // Translate the legacy level/HTTP status into the new
            // FbrCommunicationLog status taxonomy. The two systems
            // run side-by-side for a transition period; FbrCommunicationLog
            // is the queryable trail, AuditLogs no longer gets the
            // request/response bodies but DOES get a low-volume marker
            // row so legacy "search audit logs for FBR" still finds something.
            var fbrStatus = ResolveFbrStatus(level, action, httpStatus);

            // 1. Write to the dedicated FBR table — primary trail.
            try
            {
                var corr = MyApp.Api.Middleware.CorrelationIdMiddleware.FromContext(_http.HttpContext);
                var resolvedCompanyId = companyId
                    ?? (invoiceId > 0
                        ? await _db.Invoices.AsNoTracking()
                            .Where(i => i.Id == invoiceId)
                            .Select(i => (int?)i.CompanyId)
                            .FirstOrDefaultAsync() ?? 0
                        : 0);

                await _fbrComm.LogAsync(new FbrCommunicationLog
                {
                    Timestamp = DateTime.UtcNow,
                    CompanyId = resolvedCompanyId,
                    InvoiceId = invoiceId > 0 ? invoiceId : null,
                    CorrelationId = corr,
                    Action = action,
                    Endpoint = url,
                    HttpMethod = "POST",
                    HttpStatusCode = httpStatus > 0 ? httpStatus : null,
                    Status = fbrStatus,
                    FbrErrorCode = fbrErrorCode,
                    FbrErrorMessage = level != "Info" ? message : null,
                    RequestDurationMs = durationMs,
                    RetryAttempt = 0,
                    RequestBodyMasked = reqScrubbed,
                    ResponseBodyMasked = respScrubbed,
                    UserName = _http.HttpContext?.User.Identity?.Name,
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FbrCommunicationLog write failed for invoice {InvoiceId} action {Action}", invoiceId, action);
            }

            // 2. Mirror to file sink for ops-side diagnostics — short marker,
            // no body. The CorrelationId on every line stitches across the
            // request boundary.
            if (level == "Error")
                _logger.LogError("FBR {Action} invoice={InvoiceId} http={Status}: {Message}", action, invoiceId, httpStatus, message);
            else if (level == "Warning")
                _logger.LogWarning("FBR {Action} invoice={InvoiceId} http={Status}: {Message}", action, invoiceId, httpStatus, message);
            else
                _logger.LogInformation("FBR {Action} invoice={InvoiceId} http={Status}: {Message}", action, invoiceId, httpStatus, message);
        }

        // Map legacy AuditFbr (level, action, httpStatus) → FbrCommunicationLog.Status.
        // The new taxonomy:
        //   submitted    — Submit returned 2xx + IRN issued
        //   acknowledged — Validate returned 2xx (no IRN)
        //   rejected     — FBR validation failed (2xx body but Status=Invalid)
        //   failed       — non-2xx, network error, malformed response
        //   uncertain    — TaskCanceled (timeout) — request may or may not have landed
        private static string ResolveFbrStatus(string level, string action, int httpStatus)
        {
            if (level == "Info") return action.Equals("Submit", StringComparison.OrdinalIgnoreCase) ? "submitted" : "acknowledged";
            if (level == "Warning") return "rejected";
            if (httpStatus == 0) return "uncertain"; // network / timeout
            return "failed";
        }

        // ═══════════════════════════════════════════════════════════
        //  Reference Data APIs (V1.12 §5)
        // ═══════════════════════════════════════════════════════════

        public async Task<List<FbrProvinceDto>> GetProvincesAsync(int companyId)
            => await GetReferenceData<FbrProvinceDto>(companyId, $"{RefBaseV1}/provinces");

        public async Task<List<FbrDocTypeDto>> GetDocTypesAsync(int companyId)
            => await GetReferenceData<FbrDocTypeDto>(companyId, $"{RefBaseV1}/doctypecode");

        /// <summary>
        /// FBR HS-code format: 4 digits, dot, 4 digits, with optional
        /// <c>.NN</c> tail (e.g. <c>8481.8090</c> or <c>0710.30.10</c>).
        /// Used as the format gate during a fresh-tenant fallback when the
        /// catalog hasn't been loaded yet.
        /// </summary>
        private static readonly System.Text.RegularExpressions.Regex HsCodeFormat =
            new(@"^\d{4}\.\d{4}(\.\d{2})?$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        public async Task<bool> IsKnownHsCodeAsync(int companyId, string hsCode)
        {
            if (string.IsNullOrWhiteSpace(hsCode)) return false;
            var normalised = hsCode.Trim();

            // Catalog source of truth — strict, case-insensitive.
            var catalog = await GetHsCodeCatalogAsync(companyId);
            if (catalog.Count > 0)
            {
                return catalog.Any(h => string.Equals(
                    h.HS_CODE?.Trim(), normalised, StringComparison.OrdinalIgnoreCase));
            }

            // Fresh-tenant fallback — no catalog loaded (no token anywhere
            // yet). Accept format-valid codes with a warning so the
            // onboarding flow isn't blocked. Once any company gets a
            // token and the catalog caches, strict validation kicks in.
            _logger.LogWarning(
                "HS code '{HsCode}' for company {CompanyId} accepted by format-only fallback — "
                + "FBR catalog not loaded. Configure a company FBR token to enable strict validation.",
                normalised, companyId);
            return HsCodeFormat.IsMatch(normalised);
        }

        public async Task<List<FbrHSCodeDto>> GetHSCodesAsync(int companyId, string? search = null, string? saleType = null)
        {
            var all = await GetHsCodeCatalogAsync(companyId);

            // Apply sale-type filter BEFORE the text search so the cap
            // (50 / 100) operates on the already-narrowed list.
            // HsPrefixHeuristics.Match(code) returns the scenario the HS
            // code "naturally" maps to; codes that don't match any rule
            // fall through to SN001's sale type ("Goods at Standard Rate
            // (default)"), which is the right answer for ~80% of FBR's
            // 14k+ catalog.
            if (!string.IsNullOrWhiteSpace(saleType))
            {
                var defaultSaleType = TaxScenarios.Find(TaxScenarios.DefaultCode)?.SaleType
                                      ?? "Goods at Standard Rate (default)";
                var wantedSaleType = saleType.Trim();
                all = all.Where(h =>
                {
                    var heuristic = HsPrefixHeuristics.Match(h.HS_CODE);
                    var effective = heuristic?.SaleType ?? defaultSaleType;
                    return string.Equals(effective, wantedSaleType, StringComparison.OrdinalIgnoreCase);
                }).ToList();
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.ToLower();
                all = all.Where(h =>
                    h.HS_CODE.ToLower().Contains(term) ||
                    h.Description.ToLower().Contains(term)
                ).Take(50).ToList();
            }
            else
            {
                // Empty / no search → return the first 100 so the autocomplete
                // can show a "browse" view when the operator just clicks into
                // the field without typing anything yet.
                all = all.Take(100).ToList();
            }
            return all;
        }

        // The HS code catalog is the same regardless of which company asks for
        // it (FBR's master list). Hold a single in-process copy keyed by no one;
        // first successful fetch from any company seeds it. Companies without
        // a token then get the cached copy too — so the Item Type form's
        // autocomplete keeps working even mid-onboarding when the token isn't
        // pasted in yet.
        private async Task<List<FbrHSCodeDto>> GetHsCodeCatalogAsync(int requestingCompanyId)
        {
            if (_hsCodeCatalog != null) return _hsCodeCatalog;

            await _hsCacheLock.WaitAsync();
            try
            {
                if (_hsCodeCatalog != null) return _hsCodeCatalog;

                // Try the requesting company first (they may have a token).
                var fresh = await GetReferenceData<FbrHSCodeDto>(
                    requestingCompanyId, $"{RefBaseV1}/itemdesccode");
                if (fresh != null && fresh.Count > 0)
                {
                    _hsCodeCatalog = fresh;
                    return _hsCodeCatalog;
                }

                // Audit H-9 (2026-05-13): pre-fix, we used to "borrow" any
                // other company's token to fetch the catalog. PRAL's
                // audit trail then mis-attributed the call to the donor
                // tenant and operators on the donor side saw mystery FBR
                // calls in their monitor. Refuse the call instead — the
                // operator must configure a real token for THIS company.
                _logger.LogWarning(
                    "FBR catalog fetch refused: company {CompanyId} has no FBR token configured (audit H-9, cross-tenant token bleed).",
                    requestingCompanyId);
                return new List<FbrHSCodeDto>();
            }
            finally
            {
                _hsCacheLock.Release();
            }
        }

        public async Task<List<FbrUOMDto>> GetUOMsAsync(int companyId)
            => await GetReferenceData<FbrUOMDto>(companyId, $"{RefBaseV1}/uom");

        // ── Token-explicit reference fetches (HS master import, 2026-08-30) ──
        // The catalog endpoints are read-only and return the same national
        // tariff for every caller, so authorising them with the installation's
        // own reference token — instead of a tenant's — is both correct and what
        // audit H-9 asked for: no tenant's token is ever used on another
        // tenant's behalf. Sandbox and production share this gateway.
        public async Task<List<FbrHSCodeDto>> FetchHsCodeCatalogWithTokenAsync(string token)
            => await GetReferenceListAsync<FbrHSCodeDto>(
                CreateClient(token), $"{RefBaseV1}/itemdesccode", "itemdesccode");

        public async Task<List<FbrUOMDto>> FetchUomCatalogWithTokenAsync(string token)
            => await GetReferenceListAsync<FbrUOMDto>(
                CreateClient(token), $"{RefBaseV1}/uom", "uom");

        public async Task<List<FbrUOMDto>> FetchHsCodeUomWithTokenAsync(
            string token, string hsCode, int annexureId)
            => await GetReferenceListAsync<FbrUOMDto>(
                CreateClient(token),
                $"{RefBaseV2}/HS_UOM?hs_code={Uri.EscapeDataString(hsCode)}&annexure_id={annexureId}",
                "HS_UOM");

        public async Task<List<FbrTransactionTypeDto>> GetTransactionTypesAsync(int companyId)
            => await GetReferenceData<FbrTransactionTypeDto>(companyId, $"{RefBaseV1}/transtypecode");

        public async Task<List<FbrSROItemDto>> GetSROItemCodesAsync(int companyId)
            => await GetReferenceData<FbrSROItemDto>(companyId, $"{RefBaseV1}/sroitemcode");

        // §5.8 — SaleTypeToRate (v2)
        public async Task<List<FbrSaleTypeRateDto>> GetSaleTypeRatesAsync(
            int companyId, string date, int transTypeId, int provinceId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV2}/SaleTypeToRate?date={date}&transTypeId={transTypeId}&originationSupplier={provinceId}";
            return await GetReferenceListAsync<FbrSaleTypeRateDto>(httpClient, url, "SaleTypeToRate");
        }

        // §5.7 — SroSchedule. Lives on v1, NOT v2.
        //
        // PRAL's spec §5.7 gives the URL as pdi/v1/SroSchedule while its
        // neighbours (SaleTypeToRate, HS_UOM, SROItem) are all v2. Called on v2
        // it answers 200 with an EMPTY ARRAY rather than 404, so it looks
        // exactly like "this rate has no schedules" — and that is what made the
        // SRO schedule string unresolvable, which in turn made every
        // reduced-rate / exempt / zero-rated / SRO-297 filing depend on a
        // hard-coded guess.
        public async Task<List<FbrSRODto>> GetSROScheduleAsync(
            int companyId, int rateId, string date, int provinceId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV1}/SroSchedule?rate_id={rateId}&date={date}&origination_supplier_csv={provinceId}";
            return await GetReferenceListAsync<FbrSRODto>(httpClient, url, "SroSchedule");
        }

        // §5.10 — SROItem (v2)
        public async Task<List<FbrSROItemDto>> GetSROItemsAsync(
            int companyId, string date, int sroId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            // SROItem is the one reference endpoint documented with an ISO date
            // (spec §5.10: date=2025-03-25); its neighbours take dd-MMM-yyyy.
            // Callers pass the dd-MMM-yyyy form everything else needs, so
            // convert rather than making every caller remember the exception.
            var isoDate = DateTime.TryParse(date, System.Globalization.CultureInfo.InvariantCulture,
                                            System.Globalization.DateTimeStyles.None, out var parsed)
                ? parsed.ToString("yyyy-MM-dd")
                : date;
            var url = $"{RefBaseV2}/SROItem?date={isoDate}&sro_id={sroId}";
            return await GetReferenceListAsync<FbrSROItemDto>(httpClient, url, "SROItem");
        }

        // §5.9 — HS_UOM (v2)
        public async Task<List<FbrUOMDto>> GetHSCodeUOMAsync(
            int companyId, string hsCode, int annexureId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV2}/HS_UOM?hs_code={hsCode}&annexure_id={annexureId}";
            return await GetReferenceListAsync<FbrUOMDto>(httpClient, url, "HS_UOM");
        }

        // ═══════════════════════════════════════════════════════════
        //  STATL / Registration APIs (V1.12 §5.11, §5.12)
        // ═══════════════════════════════════════════════════════════

        // §5.11 — Check registration status
        public async Task<FbrRegStatusDto?> CheckRegistrationStatusAsync(
            int companyId, string regNo, string date)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return null;

            var httpClient = CreateClient(company);
            var requestBody = JsonSerializer.Serialize(new { regno = regNo, date }, JsonOptions);
            var content = new StringContent(requestBody, Encoding.UTF8, "application/json");
            var url = $"{DistBase}/statl";

            try
            {
                var response = await httpClient.PostAsync(url, content);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("FBR ref STATL non-success {Status} for company {CompanyId}", (int)response.StatusCode, companyId);
                    return null;
                }
                var json = await response.Content.ReadAsStringAsync();
                try
                {
                    return JsonSerializer.Deserialize<FbrRegStatusDto>(json, JsonOptions);
                }
                catch (JsonException jx)
                {
                    _logger.LogError(jx, "FBR ref STATL returned malformed JSON (first 300 chars): {Body}",
                        json.Length > 300 ? json[..300] : json);
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FBR ref STATL request failed for company {CompanyId}", companyId);
                return null;
            }
        }

        // §5.12 — Get registration type
        public async Task<FbrRegTypeDto?> GetRegistrationTypeAsync(
            int companyId, string regNo)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return null;

            var httpClient = CreateClient(company);
            // Ask about the number the INVOICE carries (FbrBuyerIdentity): a
            // 13-digit CNIC as its digits, an NTN as its 7 characters with the
            // check digit dropped and any letter KEPT -- "A113680-1" -> "A113680",
            // which FBR knows as Registered, where the digits-only "1136801" is
            // an unknown number it calls Unregistered (2026-09-10).
            var typed = (regNo ?? "").Trim();
            var isCnic = FbrBuyerIdentity.Digits(typed).Length == 13;
            var (filed, _) = FbrBuyerIdentity.Resolve(isCnic ? null : typed, isCnic ? typed : null, registered: true);
            regNo = filed.Length > 0 ? filed : typed;
            if (regNo.Length == 0) return null;
            // Use default options (no CamelCase) for this specific request since the field is "Registration_No"
            var requestBody = JsonSerializer.Serialize(new { Registration_No = regNo });
            var content = new StringContent(requestBody, Encoding.UTF8, "application/json");
            var url = $"{DistBase}/Get_Reg_Type";

            try
            {
                var response = await httpClient.PostAsync(url, content);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("FBR ref Get_Reg_Type non-success {Status} for company {CompanyId}", (int)response.StatusCode, companyId);
                    return null;
                }
                var json = await response.Content.ReadAsStringAsync();
                try
                {
                    return JsonSerializer.Deserialize<FbrRegTypeDto>(json, JsonOptions);
                }
                catch (JsonException jx)
                {
                    _logger.LogError(jx, "FBR ref Get_Reg_Type returned malformed JSON (first 300 chars): {Body}",
                        json.Length > 300 ? json[..300] : json);
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FBR ref Get_Reg_Type request failed for company {CompanyId}", companyId);
                return null;
            }
        }

        // ── Shared GET helpers ───────────────────────────────────

        // Used by the V1 catalog endpoints (provinces, doctypecode, itemdesccode,
        // uom, transtypecode, sroitemcode). Audit H-6 (2026-05-08): pre-fix, all
        // failures returned an empty list silently — operators saw blank dropdowns
        // with no diagnostic trail. Now logs at Warning so a brownout in the
        // FBR catalog is visible in the file sink.
        private async Task<List<T>> GetReferenceData<T>(int companyId, string url)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            return await GetReferenceListAsync<T>(httpClient, url, ExtractEndpointName(url));
        }

        // Used by the V2 endpoints (already have an HttpClient + URL). Same
        // logging behaviour. JsonException is caught separately so the operator
        // sees "FBR returned malformed JSON" rather than a generic 500.
        private async Task<List<T>> GetReferenceListAsync<T>(HttpClient httpClient, string url, string endpoint)
        {
            try
            {
                var response = await httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("FBR ref {Endpoint} non-success {Status}", endpoint, (int)response.StatusCode);
                    return new();
                }
                var json = await response.Content.ReadAsStringAsync();
                try
                {
                    return JsonSerializer.Deserialize<List<T>>(json, JsonOptions) ?? new();
                }
                catch (JsonException jx)
                {
                    _logger.LogError(jx, "FBR ref {Endpoint} returned malformed JSON (first 300 chars): {Body}",
                        endpoint, json.Length > 300 ? json[..300] : json);
                    return new();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FBR ref {Endpoint} request failed", endpoint);
                return new();
            }
        }

        // Stable per-invoice idempotency key. Same companyId+invoiceId+createdAt
        // always yields the same key, so a retried submit (whether by the operator
        // or by the resilience handler) carries the same X-Idempotency-Key.
        // SHA-256 over the tuple, hex-encoded, truncated to 32 chars (128 bits
        // entropy is plenty for a small per-tenant key space). See audit C-4.
        private static string ComputeIdempotencyKey(int companyId, int invoiceId, DateTime createdAt)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            var raw = $"{companyId}|{invoiceId}|{createdAt:O}";
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
            var hex = Convert.ToHexString(bytes).ToLowerInvariant();
            return hex[..32];
        }

        // Pulls the last URL segment for the log line ("uom" / "doctypecode" /
        // "itemdesccode" etc) so a Serilog grep on Endpoint=uom shows the trail
        // for that specific FBR catalog without needing to parse the full URL.
        private static string ExtractEndpointName(string url)
        {
            var qIdx = url.IndexOf('?');
            var path = qIdx >= 0 ? url[..qIdx] : url;
            var slashIdx = path.LastIndexOf('/');
            return slashIdx >= 0 && slashIdx < path.Length - 1 ? path[(slashIdx + 1)..] : path;
        }
    }
}
