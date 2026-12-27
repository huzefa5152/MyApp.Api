using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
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

        // Max Rs. the FBR (overlay) subtotal may differ from the delivery-bill
        // subtotal before the dual-book adjustment is treated as "out of date"
        // and Validate/Submit is blocked. The tax consultant's qty / unit-price
        // adjustments routinely round a few rupees away from the delivery bill;
        // that minor difference is acceptable and must not block submission.
        // Operator-tunable via Invoice:NarrowEditTotalTolerancePkr (appsettings);
        // InvoiceService reads the same key so the UI "out of date" flag agrees.
        private readonly decimal _adjustmentTolerancePkr;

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
        internal static string SanitizeNtn(string? ntn)
        {
            if (string.IsNullOrWhiteSpace(ntn)) return "";
            // Alphabetic NTNs retain their prefix; the final digit after the
            // dash is a check digit, not part of the registration number.
            var normalized = ntn.Trim().ToUpperInvariant();
            var alphabetic = System.Text.RegularExpressions.Regex.Match(
                normalized, @"^([A-Z][0-9]{6})(?:-?[0-9])?$");
            if (alphabetic.Success) return alphabetic.Groups[1].Value;
            var digits = new string(ntn.Where(char.IsDigit).ToArray());
            if (digits.Length < 7) return digits;
            var dashCount = ntn.Count(c => c == '-');
            if (dashCount >= 3 && digits.Length >= 11)
                return digits.Substring(4, 7);  // corporate "NN-NN-NNNNNNN-C"
            return digits.Substring(0, 7);
        }

        internal static string StripAllDigits(string? v)
        {
            if (string.IsNullOrWhiteSpace(v)) return "";
            return new string(v.Where(char.IsDigit).ToArray());
        }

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
            };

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
            IHttpContextAccessor http,
            Microsoft.Extensions.Configuration.IConfiguration config)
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
            _adjustmentTolerancePkr = config.GetValue<decimal?>("Invoice:NarrowEditTotalTolerancePkr") ?? 10m;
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
        private static InvoiceItem ApplyAdjustmentOverlay(InvoiceItem ii)
        {
            var a = ii.Adjustment;
            // Dual-book overlay (2026-07-15 — re-widened to carry the FBR
            // classification). The bill/delivery document keeps the operator's
            // declared item type (often a non-HS "product family" like
            // "Hardware Items") on the InvoiceItem. In Invoice-mode edit the
            // tax consultant reclassifies each group to a real HS-coded type
            // and adjusts qty / unit price; those live on the overlay so the
            // printed bill is untouched. FBR Validate / Submit must therefore
            // read the ADJUSTED item type / HS Code / Sale Type / UOM when the
            // overlay carries one, falling back to the bill row otherwise.
            return new InvoiceItem
            {
                Id = ii.Id,
                InvoiceId = ii.InvoiceId,
                DeliveryItemId = ii.DeliveryItemId,
                ItemTypeId = a?.AdjustedItemTypeId ?? ii.ItemTypeId,
                ItemTypeName = a?.AdjustedItemTypeName ?? ii.ItemTypeName,
                Description = ii.Description,
                Quantity = a?.AdjustedQuantity ?? ii.Quantity,
                UOM = TaxInvoiceGrouping.Uom(ii),
                UnitPrice = a?.AdjustedUnitPrice ?? ii.UnitPrice,
                LineTotal = a?.AdjustedLineTotal ?? ii.LineTotal,
                HSCode = a?.AdjustedHSCode ?? ii.HSCode,
                FbrUOMId = TaxInvoiceGrouping.FbrUomId(ii),
                SaleType = a?.AdjustedSaleType ?? ii.SaleType,
                RateId = ii.RateId,
                FixedNotifiedValueOrRetailPrice = ii.FixedNotifiedValueOrRetailPrice,
                SroScheduleNo = ii.SroScheduleNo,
                SroItemSerialNo = ii.SroItemSerialNo,
                ItemType = ii.ItemType,
            };
        }

        /// <summary>
        /// Reads a WSO2 gateway fault out of an FBR error body, or null when the
        /// body is not one. FBR's gateway answers with XML like
        /// <c>&lt;am:fault&gt;&lt;am:code&gt;303001&lt;/am:code&gt;
        /// &lt;am:description&gt;... [ State : SUSPENDED ]&lt;/am:description&gt;&lt;/am:fault&gt;</c>
        /// when it cannot pass the call through to the invoicing service. The
        /// distinction matters: a fault from the GATEWAY means the request never
        /// arrived, so nothing can have been recorded.
        /// </summary>
        private static string? GatewayFault(string? body)
        {
            if (string.IsNullOrWhiteSpace(body) || body.IndexOf("am:fault", StringComparison.OrdinalIgnoreCase) < 0)
                return null;
            var description = Between(body, "<am:description>", "</am:description>");
            var code = Between(body, "<am:code>", "</am:code>");
            var suspended = body.IndexOf("SUSPENDED", StringComparison.OrdinalIgnoreCase) >= 0;
            var what = suspended
                ? "their endpoint is currently suspended"
                : (string.IsNullOrWhiteSpace(description) ? "the gateway reported a runtime error" : description!.Trim());
            return string.IsNullOrWhiteSpace(code) ? $"{what}." : $"{what} (gateway code {code}).";
        }

        private static string? Between(string source, string open, string close)
        {
            var a = source.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (a < 0) return null;
            a += open.Length;
            var b = source.IndexOf(close, a, StringComparison.OrdinalIgnoreCase);
            return b < 0 ? null : source[a..b];
        }

        private static string SanitizeForFbr(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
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
        ///  2. Else if the fallback (local UOM) matches an FBR UOM description
        ///     (case-insensitive, punctuation-tolerant) → use the FBR description.
        ///  3. Else fall back to the raw local UOM.
        /// This lets users submit to FBR even if they didn't explicitly pick an
        /// FBR UOM id, as long as their local unit name matches the FBR catalog.
        /// </summary>
        private async Task<string> ResolveUomDesc(Company company, int? uomId, string? fallback)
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

            // 2. Try to fuzzy-match the local UOM string against FBR descriptions
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                var normalized = Normalize(fallback);
                var match = map.Values.FirstOrDefault(v => Normalize(v) == normalized);
                if (match != null) return match;
            }

            // 3. Fall back to the local UOM string (FBR may still accept it)
            return fallback ?? "";

            static string Normalize(string s) =>
                new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        // ── Pre-validation (before calling FBR) ─────────────────

        private async Task<FbrSubmissionResult?> PreValidate(Invoice invoice, Company company, Client buyer)
        {
            var errors = new List<string>();
            // NTN / CNIC normalisation — delegate to the class-level shared helpers
            // so pre-validate and payload build always agree on the sanitised value.
            // The local aliases keep the call sites below readable.
            static string StripDigits(string? v) => StripAllDigits(v);
            static string StripNtn(string? v) => SanitizeNtn(v);

            // ─ Seller ─
            // Seller identity comes from the dedicated FBR seller registration
            // number — the value the company files under at PRAL (a 7-digit NTN
            // or a 13-digit CNIC), NOT the display NTN/CNIC (those are for print
            // templates only). One field, so pre-validate and payload agree.
            var sellerNtn = StripDigits(company.FbrSellerRegistrationNo);
            if (string.IsNullOrWhiteSpace(sellerNtn))
                errors.Add("Seller NTN/CNIC is required. Set 'Seller NTN / CNIC for FBR' in Company settings. [FBR 0001]");
            else if (sellerNtn.Length != 7 && sellerNtn.Length != 13)
                errors.Add($"Seller NTN must be 7 digits or CNIC must be 13 digits (current: {sellerNtn.Length}). [FBR 0108]");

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

            if (regType == "Registered")
            {
                // For NTN use StripNtn (7 digits), for CNIC use StripDigits (13 digits)
                var buyerNtn = StripNtn(buyer.NTN);
                var buyerCnic = StripDigits(buyer.CNIC);
                var buyerReg = buyerNtn.Length > 0 ? buyerNtn : buyerCnic;
                if (string.IsNullOrWhiteSpace(buyerReg))
                    errors.Add("Buyer NTN or CNIC is required for registered buyers. [FBR 0009]");
                else if (buyerReg.Length != 7 && buyerReg.Length != 13)
                    errors.Add($"Buyer NTN must be 7 digits or CNIC must be 13 digits (current: {buyerReg.Length}). [FBR 0002]");
            }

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
                var reasonProblem = NoteReasonRule.Problem(invoiceTypeStr, invoice.NoteReason, invoice.NoteReasonRemarks);
                if (reasonProblem != null) errors.Add(reasonProblem);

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

            // FBR [0043]: no future-dated invoices. Evaluated against TODAY IN
            // PAKISTAN (PakistanClock) — date-only, server-time-zone independent
            // — so a bill an operator legitimately dates "today" is never wrongly
            // rejected on a non-PKT host (the MonsterASP box is not PKT). A truly
            // future date is a hard stop (FBR rejects it anyway); the message
            // covers the Tax-Sheet "transfer to next month" case so the operator
            // knows the invoice becomes submittable once that month begins.
            if (PakistanClock.IsFutureInvoiceDate(invoice.Date))
                errors.Add(
                    $"This invoice is dated {invoice.Date:dd-MMM-yyyy}, which is in the future in Pakistan. " +
                    "FBR rejects future-dated invoices [0043], so it can't be validated or submitted yet. " +
                    "If it was moved to next month from the Tax Sheet, classify and submit it once that month " +
                    "begins — or change its date to today.");

            // ─ Items ─
            // Dual-book: validate the EFFECTIVE (overlay-applied) lines — the
            // exact decomposition submitted to FBR. A bill whose base line
            // carries a non-HS "declared" item type is legitimately
            // reclassified to an HS-coded type via the Invoice-mode overlay;
            // FBR must validate that reclassified line, not the bill's non-HS
            // base (else it wrongly fails "HS Code is required" [0019]).
            var effectiveItems = (invoice.Items ?? new List<InvoiceItem>())
                .Select(ApplyAdjustmentOverlay).ToList();
            if (invoice.TaxFilingRowsJson != null) effectiveItems = TaxFilingProjection.Lines(invoice);
            if (invoice.Items == null || !invoice.Items.Any())
                errors.Add("Invoice must have at least one item.");
            else
            {
                var itemList = effectiveItems;
                for (int i = 0; i < itemList.Count; i++)
                {
                    var item = itemList[i];
                    var n = i + 1;
                    if (string.IsNullOrWhiteSpace(item.HSCode))
                        errors.Add($"Item {n}: HS Code is required. [FBR 0019]");
                    if (string.IsNullOrWhiteSpace(item.SaleType))
                        errors.Add($"Item {n}: Sale Type is required. [FBR 0013]");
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
                var byBucket = effectiveItems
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
                    // Auto-detect scenario from paymentTerms ("[SN00x]" prefix)
                    // so the engine has the same view that PostInvoiceAsync uses.
                    string? scen = null;
                    if (!string.IsNullOrEmpty(invoice.PaymentTerms))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(
                            invoice.PaymentTerms, @"\[\s*(SN\d{3})\s*\]",
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (m.Success) scen = m.Groups[1].Value.ToUpperInvariant();
                    }

                    var itemList = effectiveItems;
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
                            FbrUomId: item.FbrUOMId
                        );
                        var combo = await engine.ValidateCombinationAsync(
                            input, item.LineTotal, item.FixedNotifiedValueOrRetailPrice);
                        foreach (var err in combo)
                            errors.Add($"Item {i + 1}: {err}");
                    }
                }
            }

            if (BillTaxTreatment.IsOutsideFbr(invoice.TaxTreatment))
                return Fail("This bill is outside FBR and cannot be previewed, validated or submitted to FBR.");

            if (TaxFilingProjection.NeedsInitialAdjustment(invoice))
                errors.Add("Needs adjustment: open Invoices and complete the initial tax filing review before FBR validation or submission.");
            if (TaxFilingProjection.NeedsReReview(invoice))
                errors.Add("Needs consultant re-review: filing-relevant bill details changed. Open Invoices, review all current items and complete review before validating or submitting to FBR.");

            // ── Dual-book "adjustment out of date" gate (2026-07-15) ──
            // If the delivery bill was edited AFTER the tax consultant
            // reconciled the FBR overlay (e.g. the operator added qty to a
            // line), the overlay's decomposition no longer sums to the bill
            // total — submitting would file a total that disagrees with the
            // bill the buyer received. Block Validate AND Submit (and the
            // dry-run preview) until the consultant re-opens Invoice mode and
            // re-adjusts qty/price back to the bill total. Mirrors the
            // in-memory InvoiceDto.FbrAdjustmentStale flag the UI shows.
            if (invoice.TaxFilingRowsJson != null && TaxFilingProjection.IsStale(invoice))
                errors.Add("The bill changed after its filing rows were reviewed. Open Tax filing rows and review the current bill before validation or submission.");
            if (invoice.TaxFilingRowsJson == null && invoice.Items != null && invoice.Items.Any(ii => ii.Adjustment != null))
            {
                var billSubtotal = invoice.Items.Sum(ii => ii.LineTotal);
                var fbrSubtotal = invoice.Items.Sum(ii =>
                    ii.Adjustment != null && ii.Adjustment.AdjustedLineTotal.HasValue
                        ? ii.Adjustment.AdjustedLineTotal.Value
                        : ii.LineTotal);
                var drift = Math.Abs(billSubtotal - fbrSubtotal);
                if (drift > _adjustmentTolerancePkr)
                    errors.Add(
                        $"This bill was changed after it was adjusted for FBR. The delivery bill now totals " +
                        $"Rs. {billSubtotal:N2}, but the FBR adjustment totals Rs. {fbrSubtotal:N2} (off by Rs. {drift:N2}). " +
                        $"Open the invoice in Invoice mode, re-adjust the quantities / unit prices so they match the bill " +
                        $"total, then validate again. [Adjustment out of date]");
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
        /// operator reads here is what FBR gets. Nothing is saved, and the
        /// pre-flight is skipped, so an incomplete bill can be looked at too.
        /// </summary>
        public async Task<FbrSubmissionResult> PreviewInvoicePayloadAsync(int invoiceId, string? scenarioId = null)
            => await PostInvoiceAsync(invoiceId, isSubmit: false, scenarioId, dryRun: true);

        /// <summary>
        /// The invoice the preview works on: an untracked copy, so the catalog
        /// refresh Submit does can be applied to it without being saved. The
        /// related records are only read, so they are shared.
        /// </summary>
        private Invoice PreviewCopy(Invoice source)
        {
            var copy = (Invoice)_db.Entry(source).CurrentValues.ToObject();
            copy.Company = source.Company;
            copy.Client = source.Client;
            copy.DeliveryChallans = source.DeliveryChallans;
            copy.OriginalInvoice = source.OriginalInvoice;
            copy.Items = source.Items.Select(line =>
            {
                var item = (InvoiceItem)_db.Entry(line).CurrentValues.ToObject();
                item.ItemType = line.ItemType;
                item.DeliveryItem = line.DeliveryItem;
                item.Adjustment = line.Adjustment;
                return item;
            }).ToList();
            return copy;
        }

        // A filed bill's preview is rebuilt from today's records, not read back
        // from FBR, and the reader has to know that. Null while it is still to
        // be sent: then the payload simply is what will go.
        private static string? PreviewNote(Invoice invoice) =>
            string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Submitted, StringComparison.OrdinalIgnoreCase)
                ? "This bill is already filed. This is rebuilt from the bill as it is now; FBR Monitor keeps the request that was sent."
                : null;

        private async Task<FbrSubmissionResult> PostInvoiceAsync(int invoiceId, bool isSubmit, string? scenarioId, bool dryRun)
        {
            // ── Load entities ──
            var invoice = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (invoice == null)
                return Fail("Invoice not found.");

            if (BillTaxTreatment.IsOutsideFbr(invoice.TaxTreatment))
                return Fail("This bill is outside FBR and cannot be previewed, validated or submitted to FBR.");

            // Excluded means kept out of FBR on every path, single or bulk, screen or agent.
            if (invoice.IsFbrExcluded)
                return Fail("This bill is excluded from FBR. Include it in FBR first, then validate or submit it.");

            if (dryRun) invoice = PreviewCopy(invoice);

            if (!dryRun && TaxFilingProjection.NeedsInitialAdjustment(invoice))
                return Fail("Needs adjustment: open Invoices and complete the initial tax filing review before FBR validation or submission.");
            if (TaxFilingProjection.NeedsReReview(invoice))
                return Fail("Needs consultant re-review: open Invoices and complete review of the changed bill before FBR validation or submission.");
            if (invoice.TaxFilingRowsJson != null && TaxFilingProjection.IsStale(invoice))
                return Fail("The bill changed after its filing rows were reviewed. Review the current bill before FBR validation or submission.");

            // A voided bill is a non-document — never validate, submit, or
            // even preview it against FBR.
            if (invoice.IsCancelled)
                return Fail("This bill has been cancelled and cannot be sent to FBR.");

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
            //   • The preview applies it too, on its own copy (PreviewCopy). It
            //     used to skip it, and so could show an HS code or sale type
            //     that Submit then replaced (2026-12-27).
            //   • Demo / sandbox scenario bills (IsDemo) take a SEPARATE branch:
            //     they all reuse one shared catalog ItemType, so SaleType is
            //     reconciled from the SN scenario (authoritative) rather than the
            //     item — otherwise 3rd-Schedule / Reduced-Rate scenarios get
            //     clobbered to the item's Standard-Rate sale type and FBR rejects
            //     the saleType↔scenarioId mismatch.
            if (invoice.TaxFilingRowsJson == null
                && !string.Equals(invoice.FbrStatus, FbrSubmissionStatus.Submitted, StringComparison.OrdinalIgnoreCase))
            {
                if (invoice.IsDemo)
                {
                    // Sandbox scenario bills are scenario-FIXED snapshots. Every
                    // demo bill reuses ONE shared catalog ItemType (the favourite),
                    // whose SaleType is "Goods at Standard Rate (default)". Running
                    // the real-bill refresh below on a demo bill clobbers the
                    // per-scenario SaleType that the seeder set — so a 3rd-Schedule
                    // (SN008/SN027) or Reduced-Rate (SN028) bill got sent to FBR as
                    // Standard Rate while still tagged scenarioId=SN008/SN027/SN028,
                    // and PRAL rejected the saleType↔scenario mismatch (Sandbox tab
                    // "Validate All" failed for exactly those scenarios). For demo
                    // bills the SN scenario — not the shared item — is authoritative
                    // for SaleType, so reconcile from the scenario catalog instead.
                    // Any previously-clobbered value self-heals on the next run.
                    // HS Code / UOM stay as seeded (they don't drift for demo bills).
                    var scenario = TaxScenarios.Find(scenarioId);
                    if (scenario != null)
                    {
                        bool anyChanged = false;
                        foreach (var line in invoice.Items)
                        {
                            if (line.SaleType != scenario.SaleType)
                            {
                                line.SaleType = scenario.SaleType;
                                anyChanged = true;
                            }
                        }
                        if (anyChanged && !dryRun)
                            await _db.SaveChangesAsync();
                    }
                }
                else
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
                        foreach (var line in invoice.Items)
                        {
                            if (!line.ItemTypeId.HasValue) continue;
                            if (!liveTypes.TryGetValue(line.ItemTypeId.Value, out var t)) continue;

                            if (line.HSCode != t.HSCode) { line.HSCode = t.HSCode; anyChanged = true; }
                            // Commercial UOM remains on the bill; the tax view resolves the catalog UOM.
                            if (line.FbrUOMId != t.FbrUOMId) { line.FbrUOMId = t.FbrUOMId; anyChanged = true; }
                            if (line.SaleType != t.SaleType) { line.SaleType = t.SaleType; anyChanged = true; }
                            if (line.ItemTypeName != t.Name) { line.ItemTypeName = t.Name; anyChanged = true; }
                        }

                        if (anyChanged && !dryRun)
                            await _db.SaveChangesAsync();
                    }
                }
            }

            // ── Pre-validate ──
            // Skipped for dry-run preview so the operator can inspect the
            // would-be JSON even when fields are incomplete (preview is
            // for shape-checking; missing-field errors are caught later
            // when they actually click Validate / Submit).
            if (!dryRun)
            {
                var preResult = await PreValidate(invoice, company, buyer);
                if (preResult != null)
                {
                    // Pre-validate fails BEFORE any FBR HTTP call, so this reason
                    // (future date, missing HS/UOM, mixed sale types, …) otherwise
                    // never reaches the FBR monitor or audit trail. Log it ONCE
                    // (deduped by message) so the operator can see WHY a
                    // Validate/Submit was refused.
                    await LogPreValidateFailureOnceAsync(
                        invoice, isSubmit ? "Submit" : "Validate",
                        preResult.ErrorMessage ?? "Pre-validation failed.");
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
            // Seller identity is the dedicated FBR seller registration number
            // (the value filed at PRAL — 7-digit NTN or 13-digit CNIC), stripped
            // to digits. It is NOT the display NTN/CNIC. Same StripAllDigits the
            // pre-validate step uses, so the two can't drift.
            var sellerNtnCnic = StripAllDigits(company.FbrSellerRegistrationNo);
            // Buyer: if NTN use SanitizeNtn (7 digits), if CNIC strip all non-digits (13 digits)
            if (!string.IsNullOrEmpty(buyer.NTN))
                buyerNtnCnic = SanitizeNtn(buyer.NTN);
            else if (!string.IsNullOrEmpty(buyer.CNIC))
                buyerNtnCnic = StripAllDigits(buyer.CNIC);
            else
                buyerNtnCnic = "";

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
                ScenarioId = isSandbox ? (scenarioId ?? "SN001") : null,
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
            var effectiveItems = TaxFilingProjection.Lines(invoice);

            // FBR groups by effective classification independently of the company's
            // print preference. Individual prints retain commercial lines and units.
            // Tax treatments stay separate; unclassified rows remain singletons.
            var fbrItems = invoice.TaxFilingRowsJson != null ? effectiveItems : effectiveItems
                    .GroupBy(TaxInvoiceGrouping.Key)
                    .Select(g =>
                    {
                        var first = g.First();
                        return new InvoiceItem
                        {
                            // Keep ItemType-derived fields (all lines in a
                            // group share these because they came from the
                            // same catalog row).
                            ItemTypeId = first.ItemTypeId,
                            ItemTypeName = first.ItemTypeName,
                            UOM = first.UOM,
                            FbrUOMId = first.FbrUOMId,
                            HSCode = first.HSCode,
                            SaleType = first.SaleType,
                            SroScheduleNo = first.SroScheduleNo,
                            SroItemSerialNo = first.SroItemSerialNo,
                            // ProductDescription = the ItemTypeName so the
                            // FBR row matches the Tax Invoice print row.
                            Description = string.IsNullOrWhiteSpace(first.ItemTypeName) ? first.Description : first.ItemTypeName,
                            // Sum the value-bearing columns.
                            Quantity = g.Sum(ii => ii.Quantity),
                            LineTotal = g.Sum(ii => ii.LineTotal),
                            FixedNotifiedValueOrRetailPrice = g.Sum(ii => ii.FixedNotifiedValueOrRetailPrice ?? 0m),
                        };
                    })
                    .ToList();

            // Allocate the saved document tax across the effective print/payload rows.
            // This also preserves explicit exemptions and manual rate overrides.
            var furtherTaxAmounts = FurtherTaxCalculator.Allocate(invoice.FurtherTaxAmount,
                fbrItems.Select(item => item.LineTotal).ToArray());
            var furtherTaxIndex = 0;
            var filingSalesTaxes = invoice.TaxFilingRowsJson == null ? null : FurtherTaxCalculator.Allocate(invoice.GSTAmount,
                fbrItems.Select(item => string.Equals(item.SaleType, "3rd Schedule Goods", StringComparison.OrdinalIgnoreCase)
                    ? item.FixedNotifiedValueOrRetailPrice ?? 0m : item.LineTotal).ToArray());
            foreach (var item in fbrItems)
            {
                var (salesTax, retailPrice) = ComputeFbrSalesTax(item, invoice.GSTRate);
                if (filingSalesTaxes != null) salesTax = filingSalesTaxes[furtherTaxIndex];
                // The commercial document, accounting and FBR must charge the same tax.
                var furtherTax = furtherTaxAmounts[furtherTaxIndex++];
                var uomDesc = await ResolveUomDesc(company, item.FbrUOMId, item.UOM);
                // Normalise the sale-type string to the §9 canonical form.
                // Older seed rows + manually-entered bills sometimes carry
                // lowercase "Goods at standard rate (default)" which FBR
                // (post-2025-05) rejects with 0052 even though both casings
                // were tolerated historically. Mapping to the spec form
                // here means the FBR payload is always canonical regardless
                // of what the row stored.
                var saleType = NormalizeSaleType(item.SaleType);

                // FED-in-ST-mode carries a COMPOUND published rate that a plain
                // "N%" cannot express — e.g. Finance Act 2026's petroleum rate
                // "18% and Rs. 80 per Liter" (SaleTypeToRate ratE_ID 1043). FBR's
                // DI spec (§5.8) requires the invoice's `rate` to be the exact
                // ratE_DESC from the reference, and the per-unit FED to be folded
                // into salesTaxApplicable. Resolve it from the reference; on any
                // failure fall back to the plain percentage below (best effort,
                // scoped to FED-in-ST so no other sale type changes behaviour).
                string? publishedRate = null;
                if (saleType.IndexOf("FED in ST", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var compound = await ResolveFbrRateAsync(company, saleType, invoice.GSTRate, invoice.Date);
                    if (compound is { } cr)
                    {
                        publishedRate = cr.RateDesc;
                        salesTax += cr.PerUnitAmount * item.Quantity;
                    }
                }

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
                    // Per PRAL's published SN028 sample payload, the sandbox
                    // accepts "EIGHTH SCHEDULE Table 1" + serial "70" at a 1%
                    // rate for reduced-rate end-consumer goods.
                    sroScheduleNo = "EIGHTH SCHEDULE Table 1";
                    sroItemSerialNo = "70";
                }

                fbrRequest.Items.Add(new FbrInvoiceItemRequest
                {
                    HsCode = item.HSCode ?? "",
                    ProductDescription = company.FbrOmitProductDescription ? "" : SanitizeForFbr(item.Description),
                    // Exempt goods carry the literal rate "Exempt", not a
                    // percentage — FBR rejects "0%" for an exempt sale type
                    // with [0046]. Every other sale type uses the numeric rate.
                    Rate = saleType.IndexOf("Exempt", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "Exempt"
                        : publishedRate ?? $"{invoice.GSTRate:0.##}%",
                    UoM = uomDesc,
                    Quantity = item.Quantity,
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

            // FBR refuses an item listed twice ("DUPLICATE INVOICE EXISTS" on the
            // repeat). Checked on the payload itself, so it covers saved filing
            // rows and grouped bills alike, before anything is sent.
            var duplicate = FbrDuplicateItems.Message(fbrRequest.Items.Select((it, n) => new FbrDuplicateItems.Item(
                n + 1, it.HsCode, it.ProductDescription, it.SaleType, it.UoM, it.SroScheduleNo, it.SroItemSerialNo, it.Rate)));
            if (duplicate != null)
                return Fail($"Pre-validation failed:\n• {duplicate}");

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
                        ReviewRequired = TaxFilingProjection.NeedsInitialAdjustment(invoice) || TaxFilingProjection.NeedsReReview(invoice),
                        Json = json,
                        Url = GetSubmitUrl(company),
                        Note = PreviewNote(invoice),
                        ItemCount = fbrRequest.Items.Count,
                        OriginalLineCount = invoice.Items.Count,
                    }
                };
            }

            // Tracks whether the POST bytes actually left our process. Lets the
            // generic catch below distinguish "never sent" (safe to retry → Failed)
            // from "sent, outcome unknown" (must not auto-retry → Uncertain).
            bool posted = false;
            var sw = new System.Diagnostics.Stopwatch();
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
                    var claimed = await FbrSubmissionClaim.Eligible(_db.Invoices, invoice)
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
                            ErrorMessage = "This bill changed or a submission is already in progress. " +
                                           "Refresh and review the bill before submitting again.",
                        };
                    }
                    // Keep the tracked entity in step with the claim so the final
                    // PersistStatus writes a consistent row.
                    invoice.FbrStatus = FbrSubmissionStatus.Submitting;
                }

                sw.Start();
                var response = await httpClient.PostAsync(url, content);
                posted = true;   // bytes are on the wire; FBR may now hold this invoice
                var responseBody = await response.Content.ReadAsStringAsync();
                sw.Stop();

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

                    // FBR fronts its DI service with a WSO2 gateway, and when that
                    // gateway cannot pass the call on it answers 5xx with its own
                    // XML fault instead of anything from the DI service:
                    //   <am:fault><am:code>303001</am:code>
                    //     <am:description>... [ Name : DI_DATA--vv1_APIsandboxEndpoint ]
                    //     [ State : SUSPENDED ]</am:description></am:fault>
                    // The request never reached the invoice service, so NOTHING was
                    // recorded and it is safe to try again — the opposite of what a
                    // genuine 5xx from the service itself means. Treating the two
                    // alike told an operator six times over that their outcome was
                    // UNCONFIRMED and they must not resubmit, when FBR's sandbox was
                    // simply suspended (2026-09-23).
                    var gatewayFault = GatewayFault(responseBody);
                    if (gatewayFault != null)
                    {
                        var gwMsg = $"FBR's API gateway could not reach their invoicing service, so nothing was sent " +
                                    $"and nothing was recorded — {gatewayFault} This is on FBR's side; try again shortly.";
                        await AuditFbr("Error", action, invoice.Id, url, json, responseBody, statusCode, gwMsg, durationMs: (int)sw.ElapsedMilliseconds);
                        // Not sent = definitively not committed, so the bill stays
                        // re-submittable rather than being parked for reconciliation.
                        if (isSubmit) await PersistStatus(invoice, FbrSubmissionStatus.Failed, null, gwMsg);
                        return Fail(gwMsg);
                    }

                    string errorMsg = statusCode switch
                    {
                        401 => $"FBR authentication failed (0401) — the token is not authorized for seller NTN '{sellerNtnCnic}'. Please verify on IRIS portal that Digital Invoicing is enabled for this NTN and the token is active.{fbrDetail}",
                        403 => $"FBR access denied — your token may not have the required permissions.{fbrDetail}",
                        429 => "FBR rate limit exceeded. Please wait a moment and try again.",
                        // Validate never commits anything at FBR, so the
                        // "it may already be recorded" warning belongs to submit
                        // alone — on a validate it frightens the operator away
                        // from simply trying again.
                        >= 500 when !isSubmit =>
                            $"FBR returned a server error (HTTP {statusCode}) while checking this bill. Nothing was filed — " +
                            $"validation records nothing at FBR. Try again shortly.{fbrDetail}",
                        >= 500 => $"FBR returned a server error (HTTP {statusCode}), so this submission's outcome is UNCONFIRMED. " +
                                  "Do NOT submit again — FBR may already have recorded this invoice. An administrator must verify it " +
                                  $"at FBR and, only if it is not there, reset it for resubmission.{fbrDetail}",
                        _ => $"FBR API returned HTTP {statusCode}: {responseBody}"
                    };

                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, statusCode, errorMsg, durationMs: (int)sw.ElapsedMilliseconds);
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
                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, 200, pmsg, durationMs: (int)sw.ElapsedMilliseconds);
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
                    await AuditFbr("Error", action, invoice.Id, url, json, responseBody, 200, msg, durationMs: (int)sw.ElapsedMilliseconds);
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
                            $"Item {e.ItemSNo}: [{e.ErrorCode}] {FbrDuplicateItems.Explain(e.Error)}"))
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

                    await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, msg, durationMs: (int)sw.ElapsedMilliseconds);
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
                        ? string.Join("; ", errorItems.Select(e => $"Item {e.ItemSNo}: [{e.ErrorCode}] {FbrDuplicateItems.Explain(e.Error)}"))
                        : validation.Error ?? "FBR validation failed with unspecified item errors.";
                    // Surface the same operator-friendly NTN-context hint if
                    // any line error code matches a known STATL / scenario
                    // confusion case.
                    var firstCode = errorItems?.FirstOrDefault()?.ErrorCode ?? validation.ErrorCode;
                    msg = EnrichFbrErrorHint(firstCode, msg, invoice);

                    await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, msg, durationMs: (int)sw.ElapsedMilliseconds);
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
                    await AuditFbr("Info", action, invoice.Id, url, json, responseBody, 200, successMsg, durationMs: (int)sw.ElapsedMilliseconds);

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
                await AuditFbr("Warning", action, invoice.Id, url, json, responseBody, 200, unexpectedMsg, durationMs: (int)sw.ElapsedMilliseconds);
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
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg, durationMs: (int)sw.ElapsedMilliseconds);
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
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg, durationMs: (int)sw.ElapsedMilliseconds);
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
                // The resilience pipeline opens a circuit after repeated FBR
                // failures and then short-circuits every following call in
                // milliseconds. That is WHY one FBR outage reads as a whole batch
                // failing, and "an unexpected error" told the operator none of it.
                var brokenCircuit = ex.GetType().Name.Contains("BrokenCircuit", StringComparison.OrdinalIgnoreCase)
                    || (ex.InnerException?.GetType().Name.Contains("BrokenCircuit", StringComparison.OrdinalIgnoreCase) ?? false);
                var msg = posted
                    ? "An unexpected error occurred after contacting FBR, so this submission's outcome is " +
                      "UNCONFIRMED. Do NOT submit again — an administrator must verify it at FBR and reset it."
                    : brokenCircuit
                        ? "FBR stopped responding, so further attempts are paused for a few seconds to let their service " +
                          "recover. Nothing was sent and nothing was recorded — try again in a moment."
                        : "An unexpected error occurred before the request reached FBR. Nothing was sent. " +
                          "See the FBR monitor for details.";
                await AuditFbr("Error", action, invoice.Id, url, json, null, 0, msg, durationMs: (int)sw.ElapsedMilliseconds);
                if (isSubmit) await PersistStatus(invoice, posted ? FbrSubmissionStatus.Uncertain : FbrSubmissionStatus.Failed, null, msg);
                return Fail(msg);
            }
        }

        private async Task PersistStatus(Invoice invoice, string status, string? irn, string? errorMessage)
        {
            invoice.FbrStatus = status;
            if (irn != null) invoice.FbrIRN = irn;
            invoice.FbrErrorMessage = errorMessage;
            // Stamp the filing time ONLY on a real submission. A successful
            // VALIDATE (dry-run, no IRN) must NOT set it — FbrSubmittedAt is the
            // "is-filed" signal for the Tax Sheet worklist (ReportService), the
            // Tax-Sheet "transfer to next month", and the "submitted to FBR"
            // sales report. Stamping it on validate made a never-submitted bill
            // vanish from the worklist and over-count as submitted. Validated /
            // Failed / Uncertain outcomes leave FbrSubmittedAt as it was (null
            // for a bill that was never actually submitted).
            if (string.Equals(status, FbrSubmissionStatus.Submitted, StringComparison.OrdinalIgnoreCase))
                invoice.FbrSubmittedAt = DateTime.UtcNow;
            await _invoiceRepo.UpdateAsync(invoice);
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
            int invoiceId, string mode, string? irn, string reason, string? actorUserName)
        {
            var invoice = await _invoiceRepo.GetByIdAsync(invoiceId);
            if (invoice == null)
                return new FbrResetResult { Success = false, Message = "Invoice not found." };

            mode = (mode ?? "").Trim();
            var before = $"status={invoice.FbrStatus ?? "(none)"}, irn={invoice.FbrIRN ?? "(none)"}";

            if (string.Equals(mode, "retry", StringComparison.OrdinalIgnoreCase))
            {
                invoice.FbrStatus = null;
                invoice.FbrIRN = null;
                invoice.FbrInvoiceNumber = null;
                invoice.FbrErrorMessage = null;
                invoice.FbrSubmittedAt = null;
            }
            else if (string.Equals(mode, "recordExisting", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(irn))
                    return new FbrResetResult { Success = false, Message = "An IRN is required to record an existing FBR submission." };
                invoice.FbrStatus = FbrSubmissionStatus.Submitted;
                invoice.FbrIRN = irn.Trim();
                invoice.FbrInvoiceNumber = $"INV-{invoice.InvoiceNumber}";
                invoice.FbrErrorMessage = null;
                invoice.FbrSubmittedAt = DateTime.UtcNow;
            }
            else
            {
                return new FbrResetResult { Success = false, Message = "Unknown reset mode. Use 'retry' or 'recordExisting'." };
            }

            await _invoiceRepo.UpdateAsync(invoice);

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
        // GST follows the effective supply value, or MRP for Third Schedule goods.
        // Further tax is allocated from the saved document by the caller.
        private static (decimal salesTax, decimal retailPrice)
            ComputeFbrSalesTax(InvoiceItem item, decimal gstRate)
        {
            var rate = gstRate / 100m;
            var retail = item.FixedNotifiedValueOrRetailPrice ?? 0m;
            decimal salesTax;

            var isThirdSchedule = string.Equals(
                item.SaleType, "3rd Schedule Goods", StringComparison.OrdinalIgnoreCase);
            // (1) 3rd Schedule: tax = MRP × rate (forward). PRAL's sandbox
            // rejects the backed-out formula with error [0102] even though
            // some earlier docs described it the other way — the forward
            // calculation is what SN008 / SN027 actually pass with.
            if (isThirdSchedule && retail > 0m)
            {
                salesTax = Math.Round(retail * rate, 2, MidpointRounding.AwayFromZero);
            }
            else
            {
                salesTax = Math.Round(item.LineTotal * rate, 2, MidpointRounding.AwayFromZero);
            }

            return (salesTax, retail);
        }

        // Records a pre-validate rejection to the FBR monitor exactly ONCE per
        // (invoice, message). Pre-validate runs before any FBR HTTP call, so
        // without this the reason a Validate/Submit was refused (future date,
        // missing HS/UOM, mixed sale types, …) never lands in the FBR monitor
        // or audit trail. Deduped on the message so repeated clicks never spam
        // a new row. Uses Status "rejected" (a local validation rejection) — NOT
        // AuditFbr, whose httpStatus=0 path would mislabel it "uncertain".
        private async Task LogPreValidateFailureOnceAsync(Invoice invoice, string action, string message)
        {
            try
            {
                bool already = await _db.FbrCommunicationLogs.AsNoTracking()
                    .AnyAsync(l => l.InvoiceId == invoice.Id && l.FbrErrorMessage == message);
                if (already) return;

                var corr = MyApp.Api.Middleware.CorrelationIdMiddleware.FromContext(_http.HttpContext);
                await _fbrComm.LogAsync(new FbrCommunicationLog
                {
                    Timestamp = DateTime.UtcNow,
                    CompanyId = invoice.CompanyId,
                    InvoiceId = invoice.Id,
                    CorrelationId = corr,
                    Action = action,               // "Validate" or "Submit"
                    Endpoint = "(pre-validate)",
                    HttpMethod = "POST",
                    HttpStatusCode = null,
                    Status = "rejected",           // local validation rejected it before any FBR call
                    FbrErrorCode = null,
                    FbrErrorMessage = message,
                    RequestDurationMs = 0,
                    RetryAttempt = 0,
                    RequestBodyMasked = null,
                    ResponseBodyMasked = null,
                    UserName = _http.HttpContext?.User.Identity?.Name,
                });
                _logger.LogWarning("FBR {Action} pre-validate rejected invoice={InvoiceId}: {Message}",
                    action, invoice.Id, message);
            }
            catch (Exception ex)
            {
                // Logging must never break the user-facing validate/submit flow.
                _logger.LogWarning(ex, "Pre-validate failure log skipped for invoice {InvoiceId}", invoice.Id);
            }
        }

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

        public async Task<List<FbrHSCodeDto>> GetHSCodesAsync(int companyId, string? search = null, string? saleType = null,
            bool excludeSaved = false, string? includeHsCode = null)
        {
            var all = await GetHsCodeCatalogAsync(companyId);
            // Offline list first. A typed code it does not hold may be new at FBR since the last sync.
            var typed = search?.Trim() ?? "";
            if (HsCodeTerm.IsMatch(typed) && !all.Any(h => h.HS_CODE.StartsWith(typed, StringComparison.OrdinalIgnoreCase)))
                all = await TopUpHsCatalogFromPralAsync(companyId);

            if (excludeSaved)
            {
                var saved = (await _db.ItemTypes.AsNoTracking()
                    .Where(i => i.CompanyId == companyId && !i.IsDeleted && i.HSCode != null)
                    .Select(i => i.HSCode!.Trim()).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                saved.Remove(includeHsCode?.Trim() ?? "");
                all = all.Where(h => !saved.Contains(h.HS_CODE.Trim())).ToList();
            }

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

                // Offline copy first: no FBR call, no token needed once synced.
                var stored = await LoadStoredHsCodesAsync();
                if (stored.Count > 0)
                {
                    _hsCodeCatalog = stored;
                    return _hsCodeCatalog;
                }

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

        private const string HsCodeLookupCategory = "HsCode";

        private async Task<List<FbrHSCodeDto>> LoadStoredHsCodesAsync()
        {
            var rows = await _db.FbrLookups.AsNoTracking()
                .Where(l => l.Category == HsCodeLookupCategory && l.IsActive)
                .OrderBy(l => l.SortOrder)
                .ToListAsync();
            return rows.Select(l => new FbrHSCodeDto { HS_CODE = l.Code, Description = l.Label }).ToList();
        }

        // Replaces the stored HS list in one transaction. The list is FBR's
        // public master catalog, so the copy is installation-wide (the endpoint
        // that calls this is seed-admin-only). Duplicate codes keep the first row.
        public async Task<int> SyncHsCodeCatalogAsync(int companyId)
        {
            var fresh = await GetReferenceData<FbrHSCodeDto>(companyId, $"{RefBaseV1}/itemdesccode");
            if (fresh.Count == 0) return 0;

            var rows = fresh
                .Where(h => !string.IsNullOrWhiteSpace(h.HS_CODE))
                .GroupBy(h => h.HS_CODE.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select((g, i) => new FbrLookup
                {
                    Category = HsCodeLookupCategory,
                    Code = g.Key,
                    Label = g.First().Description?.Trim() ?? "",
                    SortOrder = i,
                    IsActive = true,
                })
                .ToList();

            await _hsCacheLock.WaitAsync();
            try
            {
                await using var tx = await _db.Database.BeginTransactionAsync();
                await _db.FbrLookups
                    .Where(l => l.Category == HsCodeLookupCategory)
                    .ExecuteDeleteAsync();
                _db.FbrLookups.AddRange(rows);
                await _db.SaveChangesAsync();
                await tx.CommitAsync();

                _hsCodeCatalog = null; // next lookup reloads from the table
                return rows.Count;
            }
            finally
            {
                _hsCacheLock.Release();
            }
        }

        private static readonly System.Text.RegularExpressions.Regex HsCodeTerm =
            new(@"^\d{4}(\.\d{0,4}(\.\d{0,2})?)?$", System.Text.RegularExpressions.RegexOptions.Compiled);
        // ponytail: in-memory 30-minute throttle per company, so a typo cannot hit PRAL on every keystroke.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _lastPralTopUp = new();

        // Asks PRAL with the asking company's OWN token (never another tenant's, audit H-9) and appends
        // the codes the stored list lacks, so the next lookup finds them offline. Skips the write when the
        // caller has unsaved changes on this context (e.g. a filing save): SaveChanges would commit them early.
        private async Task<List<FbrHSCodeDto>> TopUpHsCatalogFromPralAsync(int companyId)
        {
            var current = await GetHsCodeCatalogAsync(companyId);
            if (_db.ChangeTracker.HasChanges()
                || DateTime.UtcNow - _lastPralTopUp.GetValueOrDefault(companyId) < TimeSpan.FromMinutes(30)) return current;
            _lastPralTopUp[companyId] = DateTime.UtcNow;
            var live = await GetReferenceData<FbrHSCodeDto>(companyId, $"{RefBaseV1}/itemdesccode");
            if (live.Count == 0) return current;

            await _hsCacheLock.WaitAsync();
            try
            {
                var stored = await _db.FbrLookups.AsNoTracking().Where(l => l.Category == HsCodeLookupCategory)
                    .Select(l => new { l.Code, l.SortOrder }).ToListAsync();
                if (stored.Count == 0) return current; // never synced: the catalog already came from PRAL
                var known = stored.Select(s => s.Code.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = stored.Max(s => s.SortOrder) + 1;
                var added = live.Where(h => !string.IsNullOrWhiteSpace(h.HS_CODE) && known.Add(h.HS_CODE.Trim()))
                    .Select(h => new FbrLookup
                    {
                        Category = HsCodeLookupCategory,
                        Code = h.HS_CODE.Trim(),
                        Label = h.Description?.Trim() ?? "",
                        SortOrder = next++,
                        IsActive = true
                    }).ToList();
                if (added.Count == 0) return current;
                _db.FbrLookups.AddRange(added);
                await _db.SaveChangesAsync();
                _hsCodeCatalog = null;
                _logger.LogInformation("Added {Count} new FBR HS codes to the offline list from PRAL (company {CompanyId}).", added.Count, companyId);
            }
            finally
            {
                _hsCacheLock.Release();
            }
            return await GetHsCodeCatalogAsync(companyId);
        }

        public async Task<List<FbrUOMDto>> GetUOMsAsync(int companyId)
            => await GetReferenceData<FbrUOMDto>(companyId, $"{RefBaseV1}/uom");

        // Resolves the FBR-published rate descriptor for a sale type from the
        // SaleTypeToRate reference (DI spec §5.8: the invoice's `rate` must be the
        // exact ratE_DESC, never a locally built "N%"). Returns that descriptor
        // plus any per-unit amount embedded in a COMPOUND rate such as
        // "18% and Rs. 80 per Liter" (Finance Act 2026 FED-in-ST petroleum, which
        // must add Rs 80 × litres to salesTaxApplicable). Best effort — returns
        // null on any lookup/parse failure so the caller keeps its plain
        // percentage. The date MUST be dd-MMM-yyyy: FBR's SaleTypeToRate returns
        // HTTP 500 on an ISO date.
        private async Task<(string RateDesc, decimal PerUnitAmount)?> ResolveFbrRateAsync(
            Company company, string saleType, decimal rateValue, DateTime invoiceDate)
        {
            try
            {
                var txTypes = await GetTransactionTypesAsync(company.Id);
                var tt = txTypes.FirstOrDefault(t =>
                    string.Equals((t.TRANSACTION_DESC ?? "").Trim(), saleType.Trim(),
                        StringComparison.OrdinalIgnoreCase));
                if (tt == null) return null;

                var date = invoiceDate.ToString("dd-MMM-yyyy", System.Globalization.CultureInfo.InvariantCulture);
                var rates = await GetSaleTypeRatesAsync(
                    company.Id, date, tt.TRANSACTION_TYPE_ID, company.FbrProvinceCode ?? 0);
                if (rates.Count == 0) return null;

                var row = rates.FirstOrDefault(r => r.RATE_VALUE == rateValue) ?? rates[0];
                if (string.IsNullOrWhiteSpace(row.RATE_DESC)) return null;

                // Pull a per-unit component out of a compound descriptor, e.g.
                // "18% and Rs. 80 per Liter" -> 80. A plain "18%" yields 0.
                decimal perUnit = 0m;
                var m = System.Text.RegularExpressions.Regex.Match(
                    row.RATE_DESC, @"Rs\.?\s*([\d,]+(?:\.\d+)?)\s*(?:/|per)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                    decimal.TryParse(m.Groups[1].Value.Replace(",", ""),
                        System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out perUnit);

                return (row.RATE_DESC, perUnit);
            }
            catch
            {
                return null;
            }
        }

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

        // §5.7 — SroSchedule (v2)
        public async Task<List<FbrSRODto>> GetSROScheduleAsync(
            int companyId, int rateId, string date, int provinceId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV2}/SroSchedule?rate_id={rateId}&date={date}&origination_supplier_csv={provinceId}";
            return await GetReferenceListAsync<FbrSRODto>(httpClient, url, "SroSchedule");
        }

        // §5.10 — SROItem (v2)
        public async Task<List<FbrSROItemDto>> GetSROItemsAsync(
            int companyId, string date, int sroId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return new();

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV2}/SROItem?date={date}&sro_id={sroId}";
            return await GetReferenceListAsync<FbrSROItemDto>(httpClient, url, "SROItem");
        }

        // §5.9 — HS_UOM (v2)
        public async Task<List<FbrUOMDto>?> GetHSCodeUOMAsync(
            int companyId, string hsCode, int annexureId)
        {
            var company = await _companyRepo.GetByIdAsync(companyId);
            if (company == null || string.IsNullOrEmpty(company.FbrToken)) return null;

            var httpClient = CreateClient(company);
            var url = $"{RefBaseV2}/HS_UOM?hs_code={hsCode}&annexure_id={annexureId}";
            return await TryGetReferenceListAsync<FbrUOMDto>(httpClient, url, "HS_UOM");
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
            => await TryGetReferenceListAsync<T>(httpClient, url, endpoint) ?? new();

        // Null when FBR was not reached or did not answer properly, so a caller can tell that apart
        // from FBR answering with an empty list.
        private async Task<List<T>?> TryGetReferenceListAsync<T>(HttpClient httpClient, string url, string endpoint)
        {
            try
            {
                var response = await httpClient.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("FBR ref {Endpoint} non-success {Status}", endpoint, (int)response.StatusCode);
                    return null;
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
                    return null;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "FBR ref {Endpoint} request failed", endpoint);
                return null;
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
