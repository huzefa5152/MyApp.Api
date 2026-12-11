using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.IdentityModel.Tokens;
using MyApp.Api.Data;
using MyApp.Api.Helpers;
using MyApp.Api.Models.Accounting;
using MyApp.Api.Repositories.Implementations;
using MyApp.Api.Repositories.Interfaces;
using MyApp.Api.Middleware;
using MyApp.Api.Services.Implementations;
using MyApp.Api.Services.Interfaces;
using MyApp.Api.Services.Tax;
using Polly;
using Serilog;
using Serilog.Events;

// ── Serilog bootstrap (must precede WebApplication.CreateBuilder) ──
// Captures startup-failure logs that would otherwise be lost. Real config
// is read from appsettings (logger replaced via builder.Host.UseSerilog
// below); this bootstrap logger only catches "the server crashed before
// it could even read config" — rare but devastating without it.
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .WriteTo.File(
        path: Path.Combine(AppContext.BaseDirectory, "logs", "bootstrap-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 7)
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Serilog as the host logger — config from appsettings.{Environment}.json
    // "Serilog" section. Falls back to sensible defaults if config is missing.
    // Async sinks aren't strictly necessary at this scale; sticking with
    // synchronous file sink to keep diagnostics linear (a 50 ms write is
    // fine in exchange for guaranteed line ordering on crash).
    builder.Host.UseSerilog((ctx, services, lc) => lc
        .ReadFrom.Configuration(ctx.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "MyApp.Api")
        .Enrich.WithProperty("Environment", ctx.HostingEnvironment.EnvironmentName)
        // Customer Portal tokens ride in the URL path; strip them before any sink.
        .Enrich.With(new MyApp.Api.Helpers.PortalTokenLogMasker())
        // Defaults if config doesn't override — durable rolling file in
        // logs/ next to the binary, 30-day retention, 50 MB cap per file.
        .WriteTo.Console(restrictedToMinimumLevel: LogEventLevel.Information)
        .WriteTo.File(
            path: Path.Combine(AppContext.BaseDirectory, "logs", "api-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 30,
            fileSizeLimitBytes: 50 * 1024 * 1024,
            rollOnFileSizeLimit: true,
            shared: true,
            // Excluded the noisy framework loggers from the file sink — the
            // Console sink keeps them at Warning so dev can still spot issues.
            restrictedToMinimumLevel: LogEventLevel.Information));

    // ── Branch-aware LOCAL database selection (Development only) ──
    // Three production installations live on three long-lived branches, each with
    // its own database and its own restored local copy. Checking out a branch is
    // meant to be the whole switch — see Helpers/LocalDevDatabase.cs and
    // docs/ENVIRONMENTS.md. Inert outside Development and outside a git checkout,
    // so a published deploy never sees it.
    if (builder.Environment.IsDevelopment())
    {
        // An explicit override always wins and is honoured by NOT installing the
        // branch source at all — that is how the python test scripts aim a run at
        // a scratch database. Checked up front rather than by ordering providers:
        // WebApplicationBuilder's source list already holds several environment
        // providers (DOTNET_-prefixed host config among them) BEFORE the
        // appsettings files, so "insert before the first environment provider"
        // silently lands ahead of appsettings.Development.json and loses to it.
        var explicitOverride =
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"))
            || args.Any(a => a.Contains("ConnectionStrings:DefaultConnection", StringComparison.OrdinalIgnoreCase));

        var localDb = LocalDevDatabase.Resolve(builder.Environment.ContentRootPath);
        if (explicitOverride)
        {
            Log.Information(
                "Branch-aware local database skipped — ConnectionStrings:DefaultConnection was set explicitly.");
        }
        else if (localDb.ConnectionString is not null)
        {
            // Appended LAST so it beats every appsettings*.json. A stale connection
            // string left in the gitignored appsettings.Development.json surviving
            // a branch switch is exactly the accident this exists to stop.
            builder.Configuration.Sources.Add(
                new Microsoft.Extensions.Configuration.Memory.MemoryConfigurationSource
                {
                    InitialData = new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:DefaultConnection"] = localDb.ConnectionString
                    }
                });

            Log.Information(
                "Local database selected from branch {Branch}: {Server} / {Database}",
                localDb.Branch, localDb.Server, localDb.Database);
        }
        else
        {
            Log.Warning(
                "Branch-aware local database NOT applied ({Reason}). Falling back to the connection " +
                "string in appsettings — confirm it is the right one for this branch. See docs/ENVIRONMENTS.md.",
                localDb.Reason);
        }

        // Fail closed if what we ended up with is not a local server at all.
        var effectiveConnection = builder.Configuration.GetConnectionString("DefaultConnection");
        DevelopmentSqlGuard.AssertLocal(
            effectiveConnection,
            Environment.MachineName,
            builder.Configuration.GetValue<bool>(DevelopmentSqlGuard.AllowRemoteKey));

        // Says what the app is ACTUALLY about to open, after every configuration
        // provider has had its say — the line to check before trusting a local run.
        try
        {
            var effective = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(effectiveConnection);
            Log.Information("Effective database connection: {Server} / {Database}",
                effective.DataSource, effective.InitialCatalog);
        }
        catch (ArgumentException)
        {
            // Unparseable — EF will report it far better than we could here.
        }
    }

    // Add services to the container
    builder.Services.AddControllers(); // 👈 Needed for controllers
    builder.Services.AddDbContext<AppDbContext>(options =>
        options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
               .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning)));

    // Register Swagger generator
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();

    // JWT Authentication — key MUST come from a non-committed source:
    //   • env var Jwt__Key  (recommended for prod)
    //   • appsettings.{Development,Production,Local}.json  (gitignored)
    // We refuse to start with an empty / default key so a misconfigured
    // deploy fails loudly rather than running on a forgeable signing key.
    var jwtKey = builder.Configuration["Jwt:Key"];
    if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32)
    {
        throw new InvalidOperationException(
            "Jwt:Key is missing or too short (minimum 32 chars). Set it via " +
            "the Jwt__Key environment variable or appsettings.{Environment}.json. " +
            "Never commit a real signing key to git.");
    }

    builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            // Audit H-10 (2026-05-13): default ClockSkew is 5 minutes,
            // which silently extends every token's lifetime. Tight to 30s
            // so a revoked / expired token can't keep authenticating.
            ClockSkew = TimeSpan.FromSeconds(30),
        };

        // Audit C-6 (2026-05-13): server-side token revocation. On every
        // validated token, compare the "stamp" claim to the user's current
        // Users.SecurityStamp column. Mismatch = token was minted before
        // the most recent logout / password change → reject. Cached for
        // 60s per user so the per-request overhead is one in-memory hit.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // "Bearer tmcp_..." is an MCP agent credential, not a JWT. Step aside:
                // the McpAgent scheme (used only by /mcp) owns it, so on every other
                // route an agent token simply fails to authenticate.
                if (McpAgentAuthHandler.IsAgentHeader(context.Request.Headers.Authorization.ToString()))
                    context.NoResult();
                return Task.CompletedTask;
            },
            // An unauthenticated call to /mcp is answered the way the MCP authorization spec
            // asks, so an AI client learns where to start the sign-in flow from the 401 itself.
            OnChallenge = context =>
            {
                if (!context.Request.Path.StartsWithSegments("/mcp")) return Task.CompletedTask;
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                var error = context.AuthenticateFailure != null || McpAgentAuthHandler.IsAgentHeader(context.Request.Headers.Authorization.ToString())
                    ? ", error=\"invalid_token\"" : "";
                context.Response.Headers.WWWAuthenticate =
                    $"Bearer realm=\"importer-mcp\", resource_metadata=\"{McpPublicUrl.ProtectedResourceMetadata(context.HttpContext)}\"{error}";
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var principal = context.Principal;
                if (principal == null)
                {
                    context.Fail("Token has no principal");
                    return;
                }

                var sub = principal.FindFirstValue(JwtRegisteredClaimNames.Sub)
                         ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
                var stamp = principal.FindFirstValue("stamp");
                if (string.IsNullOrEmpty(sub) || string.IsNullOrEmpty(stamp))
                {
                    // Tokens minted before C-6 (no stamp claim) are
                    // tolerated for one rotation cycle — they still
                    // authenticate but cannot be revoked. Treat absent
                    // stamp as "stamp-less legacy token".
                    return;
                }

                if (!int.TryParse(sub, out var userId))
                {
                    context.Fail("Invalid subject claim");
                    return;
                }

                var cache = context.HttpContext.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
                var cacheKey = $"user-stamp:{userId}";
                if (!cache.TryGetValue<string>(cacheKey, out var currentStamp))
                {
                    var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                    currentStamp = await db.Users
                        .Where(u => u.Id == userId)
                        .Select(u => u.SecurityStamp)
                        .FirstOrDefaultAsync();
                    if (currentStamp != null)
                    {
                        cache.Set(cacheKey, currentStamp, TimeSpan.FromSeconds(60));
                    }
                }

                if (currentStamp != null && !string.Equals(currentStamp, stamp, StringComparison.Ordinal))
                {
                    context.Fail("Token has been revoked");
                }
            }
        };
    })
    // Per-agent MCP credentials. Referenced only by [Authorize(AuthenticationSchemes = ...)] on /mcp.
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, McpAgentAuthHandler>(McpAgentAuthHandler.Scheme, null);

    // Rate limiter — applied selectively to /api/auth/login + the
    // expensive endpoints flagged by audit H-6 (2026-05-13). Other
    // endpoints stay unrestricted to avoid breaking bulk operations the
    // operator runs (Validate All, Submit All, etc.).
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        // Helper: partition by user id when authenticated, else by IP.
        // The login policy uses IP only (no user yet). Other policies
        // partition by user id so a shared NAT doesn't starve everyone.
        static string UserOrIp(HttpContext ctx) =>
            ctx.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? ctx.User?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
            ?? ctx.Connection.RemoteIpAddress?.ToString()
            ?? "unknown";

        options.AddPolicy("login", httpContext =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
            {
                // 10 attempts per IP per minute — generous enough for a typo
                // recovery, tight enough to stop credential stuffing.
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            });
        });

        // Audit H-6: FBR submit / validate. Each call is one outbound PRAL
        // round-trip — 30/min/user is generous for a busy operator running
        // Validate All and tight enough to stop a buggy script burning
        // through the company's daily quota.
        options.AddPolicy("fbrSubmit", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(UserOrIp(httpContext), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

        // Audit H-6: file imports (FBR purchase xls, PO PDF parser,
        // challan Excel). Each call can do 25 MB I/O + CPU. 10/min/user
        // is generous for a one-off upload pass, tight enough to stop a
        // confused or malicious script.
        options.AddPolicy("import", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(UserOrIp(httpContext), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

        // Audit H-6: password change. BCrypt verify + hash = ~200 ms CPU
        // each. 5/hour/user is plenty for legitimate change flows.
        options.AddPolicy("passwordChange", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(UserOrIp(httpContext), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0,
            }));

        // Public Customer Portal. Partitioned on the PORTAL TOKEN, not the caller's
        // IP: behind the MonsterASP proxy the remote IP is not reliably the visitor's
        // (ForwardedHeaders:KnownProxies is still unset — audit C-12), so an
        // IP-partitioned window would throttle every customer as one bucket. The
        // token is a stable, per-customer key that degrades gracefully.
        //
        // This is about COST, not secrecy — a 256-bit token is not guessable, but an
        // unthrottled anonymous endpoint that runs a paged query per hit is cheap
        // CPU amplification. Generous enough that a customer clicking through their
        // invoices never notices.
        // Hosted MCP endpoint. The limiter runs before authentication, so the user
        // id is not known yet: partition on a hash of the bearer credential (never
        // the raw token), falling back to the remote address for anonymous calls.
        options.AddPolicy("mcp", httpContext =>
        {
            var auth = httpContext.Request.Headers.Authorization.ToString();
            var key = string.IsNullOrEmpty(auth)
                ? "ip:" + (httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown")
                : "tok:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(auth)));
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
        });

        // OAuth sign-in connect: open dynamic registration plus the authorize and token
        // endpoints. Anonymous by nature, so partitioned by remote address.
        options.AddPolicy("oauth", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                "oauth:" + (httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));

        options.AddPolicy("portal", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(PortalPartitionKey(httpContext), _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    });

    // Token from /api/public/customer-portal/{token}/..., read straight off the path
    // so the partitioner does not depend on routing having run first. Falls back to
    // the IP when the shape is unexpected.
    static string PortalPartitionKey(HttpContext ctx)
    {
        var segments = ctx.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is { Length: >= 4 }
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments[1].Equals("public", StringComparison.OrdinalIgnoreCase))
        {
            return "portal:" + segments[3];
        }
        return "portal-ip:" + (ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    // Register Repositories
    builder.Services.AddScoped<ICompanyRepository, CompanyRepository>();
    builder.Services.AddScoped<IDeliveryChallanRepository, DeliveryChallanRepository>();
    builder.Services.AddScoped<ISalesQuoteRepository, SalesQuoteRepository>();
    builder.Services.AddScoped<ISalesOrderRepository, SalesOrderRepository>();
    builder.Services.AddScoped<IWithholdingTaxReceiptRepository, WithholdingTaxReceiptRepository>();
    builder.Services.AddScoped<IFolderRepository, FolderRepository>();
    builder.Services.AddScoped<IAttachmentRepository, AttachmentRepository>();
    builder.Services.AddScoped<IDivisionRepository, DivisionRepository>();
    builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
    builder.Services.AddScoped<IAccountRepository, AccountRepository>();
    builder.Services.AddScoped<IClientRepository, ClientRepository>();
    builder.Services.AddScoped<ISupplierRepository, SupplierRepository>();
    builder.Services.AddScoped<IInvoiceRepository, InvoiceRepository>();
    builder.Services.AddScoped<IItemTypeRepository, ItemTypeRepository>();
    builder.Services.AddScoped<IPrintTemplateRepository, PrintTemplateRepository>();
    builder.Services.AddScoped<IStarterTemplateService, StarterTemplateService>();
    builder.Services.AddScoped<ICompanyStampRepository, CompanyStampRepository>();
    builder.Services.AddScoped<IMergeFieldRepository, MergeFieldRepository>();
    builder.Services.AddScoped<IAuditLogRepository, AuditLogRepository>();

    // Register Services
    builder.Services.AddScoped<ICompanyService, CompanyService>();
    builder.Services.AddScoped<IDeliveryChallanService, DeliveryChallanService>();
    // Sales Quote (priced) + Sales Order (quantity-only). SalesQuoteService
    // depends on ISalesOrderService (quote→order conversion); SalesOrderService
    // depends on IDeliveryChallanService (create-challan-from-order). No cycle.
    builder.Services.AddScoped<ISalesQuoteService, SalesQuoteService>();
    builder.Services.AddScoped<ISalesOrderService, SalesOrderService>();
    builder.Services.AddScoped<IWithholdingTaxReceiptService, WithholdingTaxReceiptService>();
    // Unified attachments + document folders. AttachmentStorage is stateless
    // (just the disk root) so it's a singleton; the services are scoped.
    builder.Services.AddScoped<IFolderService, FolderService>();
    builder.Services.AddScoped<IAttachmentService, AttachmentService>();
    builder.Services.AddSingleton<MyApp.Api.Helpers.AttachmentStorage>();
    builder.Services.AddScoped<IDivisionService, DivisionService>();
    builder.Services.AddScoped<IPaymentService, PaymentService>();
    // The one implementation of a customer's derived money trail (ClientService's
    // statement delegates to it).
    builder.Services.AddScoped<ICustomerLedgerService, CustomerLedgerService>();
    builder.Services.AddScoped<IClientOpeningBalanceService, ClientOpeningBalanceService>();
    builder.Services.AddScoped<IAccountService, AccountService>();
    builder.Services.AddScoped<ICoaPresetSeeder, CoaPresetSeeder>();
    // General Ledger (Phase B): the posting engine, GL admin/reports/summary,
    // manual journal entries and inter-account transfers. All scoped — the
    // posting service shares the request's DbContext so it joins the caller's
    // transaction.
    builder.Services.AddScoped<IPostingService, PostingService>();
    builder.Services.AddScoped<IGeneralLedgerService, GeneralLedgerService>();
    // Accounting reports read the ledger the two services above write — never their own
    // accounting logic. See Services/Implementations/AccountingReportService*.cs.
    builder.Services.AddScoped<IAccountingReportService, AccountingReportService>();
    builder.Services.AddScoped<IJournalEntryService, JournalEntryService>();
    builder.Services.AddScoped<IAccountTransferService, AccountTransferService>();
    builder.Services.AddScoped<IBankReconciliationService, BankReconciliationService>();
    builder.Services.AddScoped<IBankStatementService, BankStatementService>();
    builder.Services.AddScoped<ILegacyImportService, LegacyImportService>();
    builder.Services.AddScoped<IManagerImportService, ManagerImportService>();
    builder.Services.AddScoped<IClientService, ClientService>();
    // "Common Clients" grouping — the same legal entity (matched by NTN, then
    // fallback to normalised name) shared across multiple companies. Sits
    // alongside the per-company ClientService; existing per-company flows
    // keep working unchanged.
    builder.Services.AddScoped<IClientGroupService, ClientGroupService>();
    builder.Services.AddScoped<ISupplierService, SupplierService>();
    // "Common Suppliers" grouping — same shape as IClientGroupService for
    // the purchase side. Lets the same legal entity (matched by NTN, then
    // fallback to normalised name) act as a single supplier across multiple
    // tenants. Existing per-company SupplierService flows keep working
    // unchanged; this is purely additive.
    builder.Services.AddScoped<ISupplierGroupService, SupplierGroupService>();
    builder.Services.AddScoped<IPurchaseBillService, PurchaseBillService>();
    builder.Services.AddScoped<IPurchaseDebitNoteService, PurchaseDebitNoteService>();
    builder.Services.AddScoped<IGoodsReceiptService, GoodsReceiptService>();
    builder.Services.AddScoped<IInvoiceService, InvoiceService>();
    // Copy Document — maps a source document onto a destination's create DTO and
    // then defers to that document's own service, so numbering, validation, stock
    // and GL posting stay in one place. Registered after the six services it calls.
    builder.Services.AddScoped<IDocumentCopyService, DocumentCopyService>();
    // Customer Portal: internal management + the public token-scoped read surface.
    builder.Services.AddScoped<ICustomerPortalService, CustomerPortalService>();
    // Bulk invoice download / consolidated print. ONE service behind BOTH the
    // internal Invoices screen and the public Customer Portal — only the
    // authorization scope differs (see IInvoiceBulkService).
    builder.Services.AddScoped<IInvoiceBulkService, InvoiceBulkService>();
    builder.Services.AddScoped<IItemTypeService, ItemTypeService>();
    builder.Services.AddScoped<IHsCodeService, HsCodeService>();
    builder.Services.AddScoped<IClientImportService, ClientImportService>();
    // Spreadsheet import: saved workbook layouts, and the upload/identify/history side.
    builder.Services.AddScoped<IImportProfileService, ImportProfileService>();
    builder.Services.AddScoped<ISpreadsheetImportService, SpreadsheetImportService>();
    builder.Services.AddScoped<IOpeningStockImportService, OpeningStockImportService>();
    builder.Services.AddScoped<ICustomerLedgerImportService, CustomerLedgerImportService>();
    builder.Services.AddScoped<IGdCostingImportService, GdCostingImportService>();
    builder.Services.AddScoped<IImportConsignmentService, ImportConsignmentService>();
    builder.Services.AddScoped<IGdRevisionService, GdRevisionService>();
    builder.Services.AddScoped<IStockCostAuditService, StockCostAuditService>();
    builder.Services.AddScoped<INonInventoryItemService, NonInventoryItemService>();
    builder.Services.AddScoped<IAuditLogService, AuditLogService>();
    builder.Services.AddScoped<IFbrService, FbrService>();
    builder.Services.AddScoped<IFbrLookupService, FbrLookupService>();
    // Inventory accounting: stock movements + on-hand + availability check.
    // All write operations are no-ops when Company.InventoryTrackingEnabled
    // is false, so existing tenants keep working unchanged.
    builder.Services.AddScoped<IStockService, StockService>();
    // Opening balances and GD claim months: one implementation for the stock screen and MCP.
    builder.Services.AddScoped<StockRecordService>();
    builder.Services.AddScoped<StockRestatementService>();
    builder.Services.AddScoped<ImportLcService>();
    // Derived inventory read model (V2): computes Committed/ToDeliver/Delivered/
    // Incoming buckets from live document state (nothing persisted, so nothing
    // drifts). Read-only; used by the inventory summary + availability guard.
    builder.Services.AddScoped<IInventoryReadService, InventoryReadService>();
    // Reporting module (read-only, company-scoped reports for the Reports navbar).
    builder.Services.AddScoped<IReportService, ReportService>();
    // Tax mapping engine: single source of truth for HS_UOM, SaleTypeToRate
    // and scenario rules. Used by ItemType save (auto-pick UOM) and FBR
    // pre-validate (combination check before submitting).
    builder.Services.AddScoped<ITaxMappingEngine, TaxMappingEngine>();
    // FBR Sandbox: backs the per-company FBR test-scenarios tab. Demo bills
    // live in their own 900000+ number range and never collide with real
    // company bill numbering (see Invoice.IsDemo / DeliveryChallan.IsDemo).
    builder.Services.AddScoped<IFbrSandboxService, FbrSandboxService>();
    builder.Services.AddSingleton<IPOParserService, POParserService>();
    builder.Services.AddSingleton<IPOFormatFingerprintService, POFormatFingerprintService>();
    builder.Services.AddScoped<IPOFormatRegistry, POFormatRegistry>();
    builder.Services.AddSingleton<IRuleBasedPOParser, RuleBasedPOParser>();
    builder.Services.AddScoped<IRegressionService, RegressionService>();
    // Parser-feedback module (records whether a PO import parsed correctly +
    // retains the original PDF for triage). Self-contained; see Helpers/
    // ParserFeedbackServiceCollectionExtensions.
    builder.Services.AddParserFeedback();

    // ── FBR Purchase Import (Annexure-A xls upload, Phase 1: preview) ──
    // Parser + filter are stateless / Scoped because they don't hold any
    // per-request data; the orchestrator depends on AppDbContext via the
    // matcher so it must be Scoped too. No singleton — keeps DB lifetime
    // management trivial.
    builder.Services.AddScoped<IFbrPurchaseLedgerParser, FbrPurchaseLedgerParser>();
    builder.Services.AddScoped<IFbrPurchaseImportFilter, FbrPurchaseImportFilter>();
    builder.Services.AddScoped<IFbrPurchaseImportMatcher, FbrPurchaseImportMatcher>();
    builder.Services.AddScoped<IFbrPurchaseImportCommitter, FbrPurchaseImportCommitter>();
    builder.Services.AddScoped<IFbrPurchaseImportService, FbrPurchaseImportService>();

    // Dashboard KPI aggregator. Scoped because it depends on AppDbContext
    // and IPermissionService — both Scoped — and the queries use the
    // per-request user identity for permission checks.
    builder.Services.AddScoped<IDashboardService, DashboardService>();
    builder.Services.AddScoped<IImportTaxWorksheetService, ImportTaxWorksheetService>();

    // Tax-claim helper — drives the in-form HS-stock panel on the
    // Invoices-tab edit screen. Scoped (depends on AppDbContext).
    builder.Services.AddScoped<ITaxClaimService, TaxClaimService>();

    // Historical challan import (reverse Excel template → preview → commit).
    // Reverse mapper is a Singleton because it holds an in-memory cache keyed on
    // the template file path + lastWriteTime — rebuilds automatically when the
    // operator re-uploads a template, and shared safely across requests.
    builder.Services.AddSingleton<IExcelTemplateReverseMapper, ExcelTemplateReverseMapper>();
    builder.Services.AddScoped<IChallanExcelImporter, ChallanExcelImporter>();
    // Sensitive-data redactor — shared by GlobalExceptionMiddleware and
    // FbrService for consistent NTN/CNIC masking + credential redaction.
    // Singleton because the regexes are stateless and compiled once.
    builder.Services.AddSingleton<ISensitiveDataRedactor, SensitiveDataRedactor>();

    // FBR communication log — dedicated trail for audit H-3.
    builder.Services.AddScoped<IFbrCommunicationLogService, FbrCommunicationLogService>();

    // Audit H-8 (2026-05-13): daily purge job. Soft-clears bodies on rows
    // past Fbr:LogSoftPurgeDays (default 180), hard-deletes past
    // Fbr:LogRetentionDays (default 365).
    builder.Services.AddHostedService<MyApp.Api.Services.HostedServices.FbrCommunicationLogPurgeService>();
    // Performance audit 2026-11-20: keeps the host from unloading an idle site
    // (the first page after an idle spell measured 37 s on this line).
    builder.Services.AddHostedService<MyApp.Api.Services.HostedServices.KeepWarmService>();

    // HttpContextAccessor — needed by FbrService etc. so they can pull the
    // current request's CorrelationId without taking HttpContext directly.
    builder.Services.AddHttpContextAccessor();

    // FBR HttpClient — see audit H-1 (no retry), H-2 (no timeout).
    //   • 30 s timeout per attempt (vs 100 s framework default that was
    //     blocking Kestrel threads under FBR brownouts)
    //   • Standard resilience handler: retry transient failures, circuit-
    //     break after sustained failures, plus per-attempt timeout. The
    //     default policy in Microsoft.Extensions.Http.Resilience handles
    //     5xx and HttpRequestException with exponential backoff.
    builder.Services.AddHttpClient("FBR", client =>
    {
        client.Timeout = TimeSpan.FromSeconds(30);
        client.DefaultRequestHeaders.Add("User-Agent", "MyApp.Api/1.0");
    })
    .AddStandardResilienceHandler(options =>
    {
        // Total time across retries — must exceed per-attempt timeout × max
        // attempts or the resilience pipeline trips its own guard.
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(120);
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(30);
        options.Retry.MaxRetryAttempts = 3;
        options.Retry.Delay = TimeSpan.FromSeconds(2);
        options.Retry.BackoffType = DelayBackoffType.Exponential;
        // Audit C-13 (2026-05-13): NEVER retry POST. PRAL's submit endpoint
        // is not strictly idempotent — a retried POST after a connection
        // timeout but a successful FBR-side commit issues a second IRN that
        // PersistStatus would then overwrite the first with. Keep retries on
        // GET / catalog lookups; submit/validate stay one-shot. Operator can
        // manually retry through the UI if needed (after checking the
        // monitor for a successful first IRN).
        options.Retry.ShouldHandle = args =>
        {
            if (args.Outcome.Result?.RequestMessage?.Method == HttpMethod.Post)
                return ValueTask.FromResult(false);
            // Default predicate (transient errors): 5xx / HttpRequestException
            // / timeouts on non-POST methods.
            if (args.Outcome.Exception is HttpRequestException) return ValueTask.FromResult(true);
            if (args.Outcome.Exception is TaskCanceledException) return ValueTask.FromResult(true);
            var status = (int?)args.Outcome.Result?.StatusCode ?? 0;
            return ValueTask.FromResult(status >= 500 && status < 600);
        };
        // Open circuit after 5 failures across a 30 s window; half-open
        // after 15 s. Tuned to FBR sandbox behaviour (occasional 30-60 s
        // outages during their nightly maintenance).
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(60);
        options.CircuitBreaker.MinimumThroughput = 5;
        options.CircuitBreaker.FailureRatio = 0.5;
        options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
    });

    // Audit C-1 (2026-05-13): ASP.NET Data Protection — keys persisted to
    // disk so the encrypted Company.FbrToken column survives restarts. On
    // MonsterASP the key ring lives under data/keys (must NOT be in
    // wwwroot — that would serve them). The application name is fixed so
    // staging keys don't accidentally decrypt prod payloads.
    var dataProtectionKeyDir = Path.Combine(AppContext.BaseDirectory, "data", "keys");
    Directory.CreateDirectory(dataProtectionKeyDir);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyDir))
        .SetApplicationName("MyApp.Api");
    builder.Services.AddSingleton<MyApp.Api.Helpers.IFbrTokenProtector, MyApp.Api.Helpers.FbrTokenProtector>();

    // RBAC: permission service needs an in-process cache for the per-user
    // permission-set TTL.
    builder.Services.AddMemoryCache();
    builder.Services.AddScoped<IPermissionService, PermissionService>();
    // Hosted MCP: per-user tool catalog (request-scoped, so a change applies on the next call).
    builder.Services.AddScoped<McpUserAccessService>();

    // Tenant-scope guard — answers "may this user touch this company?"
    // in addition to RBAC's "may this user perform this action?". Fail-closed:
    // a non-seed-admin passes only for companies with an explicit UserCompany
    // row (Company.IsTenantIsolated no longer affects the decision).
    builder.Services.AddScoped<ICompanyAccessGuard, CompanyAccessGuard>();
    // Hierarchical admin scope (ported from Trader d1049b0): who may administer
    // which users and delegate which companies. See IManagementScopeService.
    builder.Services.AddScoped<IManagementScopeService, ManagementScopeService>();

    // Division-scope guard — the layer below the company guard: within a
    // company, users flagged RestrictToDivisions on their UserCompany row
    // only reach the divisions granted in UserDivisions. Default (flag off)
    // is unrestricted, so existing users see no behaviour change.
    builder.Services.AddScoped<IDivisionAccessGuard, DivisionAccessGuard>();

    // CORS — origins read from configuration (Cors:AllowedOrigins, comma-
    // separated). Empty / missing collapses to "no cross-origin allowed",
    // which is correct when the SPA is served from the same host as the
    // API (the standard MonsterASP / Render setup here). Never falls back
    // to AllowAnyOrigin; that combined with a stolen JWT was the gap.
    var corsOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowFrontend", p =>
        {
            if (corsOrigins.Length > 0)
            {
                p.WithOrigins(corsOrigins)
                 .AllowAnyHeader()
                 .AllowAnyMethod();
            }
            else
            {
                // No origins configured → effectively "same-origin only".
                // No-op policy; the SPA from wwwroot still works because
                // it never crosses an origin.
            }
        });
    });

    // Use PORT env variable for Docker/Render deployment; IIS/MonsterASP manages its own port
    var port = Environment.GetEnvironmentVariable("PORT");
    if (port != null)
    {
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(int.Parse(port));
        });
    }


    var app = builder.Build();

    // Auto-apply pending EF Core migrations on startup
    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Fix: remove bad migration records that ran as no-ops (Users table was never created).
        // Gated on __EFMigrationsHistory existing — fresh databases don't have it yet
        // and the DELETE would crash before the first Migrate() call could create it.
        db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID(N'[__EFMigrationsHistory]', N'U') IS NOT NULL
           AND NOT EXISTS (SELECT * FROM sys.tables WHERE name = 'Users')
        BEGIN
            DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] IN (
                '20260403164225_AddUsersTable',
                '20260403181242_AddUserAvatarPath',
                '20260403184710_AddClientCompanyId'
            );
        END
    ");

        // Audit M-11 (2026-05-13): auto-migrate is convenient in dev / on
        // every new feature deploy but it's also a foot-gun in prod — a
        // half-shipped migration set will start applying on first boot
        // without an operator looking. Gate behind config so production
        // can flip it off once the schema is stable.
        var autoMigrate = builder.Configuration.GetValue<bool>("Database:AutoMigrate", true);
        if (autoMigrate)
        {
            db.Database.Migrate();
        }
        else
        {
            Log.Information("Database:AutoMigrate is false — skipping db.Database.Migrate(). Run `dotnet ef database update` manually.");
        }

        // Parser-feedback table — created idempotently in raw SQL (not a migration)
        // so the feature stays in isolated files and cherry-picks across branches.
        // Runs regardless of AutoMigrate so prod (AutoMigrate off) still gets it.
        MyApp.Api.Data.ParserFeedbackSchema.EnsureCreated(db);

        // ── Unique indexes on (CompanyId, *Number) for Invoice / PurchaseBill /
        // GoodsReceipt — audit C-8 (2026-05-13). Pre-fix, two concurrent
        // creates could both land MAX(*Number)+1 and silently duplicate.
        // Idempotent: drops the prior NON-UNIQUE composite indexes if present
        // and recreates them UNIQUE. DeliveryChallan stays non-unique by
        // design (Duplicate Challan feature emits same-number rows).
        //
        // If duplicate rows already exist the CREATE UNIQUE INDEX would fail
        // — we log a clear AuditLog row and leave the legacy non-unique
        // index in place. Operators have to dedupe first; the system stays
        // working in the meantime.
        // 2026-07-02: the Invoice uniqueness is now scoped per document kind —
        // the SplitCreditDebitNoteSeries migration owns
        // UNIQUE (CompanyId, NoteKind, InvoiceNumber), which lets Credit Note #1,
        // Debit Note #1 and sale bill #1 coexist while still catching concurrent
        // MAX+1 collisions within each sequence (the C-8 guarantee). The legacy
        // unscoped index this backfill used to (re)create must therefore be
        // RETIRED — recreating it would make note #1 collide with bill #1.
        db.Database.ExecuteSqlRaw(@"
        -- Invoice numbering is scoped per (CompanyId, DivisionId, NoteKind,
        -- InvoiceNumber) — the migration chain owns that index. This guard
        -- only retires superseded runtime-created indexes on drifted DBs.
        BEGIN TRY
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Invoices_CompanyId_InvoiceNumber' AND object_id = OBJECT_ID('Invoices'))
            BEGIN
                DROP INDEX [IX_Invoices_CompanyId_InvoiceNumber] ON [Invoices];
            END
            -- MERGED 2026-07-03: invoice numbering is now scoped per
            -- (CompanyId, DivisionId, NoteKind, InvoiceNumber) — owned by the
            -- SyncNoteAndDivisionNumbering migration. The narrower 3-col
            -- division index (previously created here at runtime) would make
            -- Credit/Debit Note #1 collide with sale bill #1, so it is
            -- retired the same way as the legacy 2-col one above.
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Invoices_CompanyId_DivisionId_InvoiceNumber' AND object_id = OBJECT_ID('Invoices'))
            BEGIN
                DROP INDEX [IX_Invoices_CompanyId_DivisionId_InvoiceNumber] ON [Invoices];
            END
        END TRY
        BEGIN CATCH
            INSERT INTO AuditLogs (Timestamp, Level, UserName, HttpMethod, RequestPath, StatusCode, ExceptionType, Message)
            VALUES (SYSUTCDATETIME(), 'Warning', 'system', 'SEED', '/migrations/unique-invoice-number', 500,
                    'INVOICE_LEGACY_INDEX_DROP_BLOCKED',
                    CONCAT('Could not drop legacy invoice-number index: ', ERROR_MESSAGE()));
        END CATCH;

        BEGIN TRY
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PurchaseBills_CompanyId_PurchaseBillNumber' AND object_id = OBJECT_ID('PurchaseBills'))
                DROP INDEX [IX_PurchaseBills_CompanyId_PurchaseBillNumber] ON [PurchaseBills];
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_PurchaseBills_CompanyId_DivisionId_PurchaseBillNumber' AND object_id = OBJECT_ID('PurchaseBills'))
                CREATE UNIQUE INDEX [IX_PurchaseBills_CompanyId_DivisionId_PurchaseBillNumber] ON [PurchaseBills] ([CompanyId], [DivisionId], [PurchaseBillNumber]);
        END TRY
        BEGIN CATCH
            INSERT INTO AuditLogs (Timestamp, Level, UserName, HttpMethod, RequestPath, StatusCode, ExceptionType, Message)
            VALUES (SYSUTCDATETIME(), 'Warning', 'system', 'SEED', '/migrations/unique-purchasebill-number', 500,
                    'PURCHASEBILL_UNIQUE_INDEX_BLOCKED',
                    CONCAT('Could not enforce UNIQUE (CompanyId, DivisionId, PurchaseBillNumber): ', ERROR_MESSAGE()));
        END CATCH;

        BEGIN TRY
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_GoodsReceipts_CompanyId_GoodsReceiptNumber' AND object_id = OBJECT_ID('GoodsReceipts'))
                DROP INDEX [IX_GoodsReceipts_CompanyId_GoodsReceiptNumber] ON [GoodsReceipts];
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_GoodsReceipts_CompanyId_DivisionId_GoodsReceiptNumber' AND object_id = OBJECT_ID('GoodsReceipts'))
                CREATE UNIQUE INDEX [IX_GoodsReceipts_CompanyId_DivisionId_GoodsReceiptNumber] ON [GoodsReceipts] ([CompanyId], [DivisionId], [GoodsReceiptNumber]);
        END TRY
        BEGIN CATCH
            INSERT INTO AuditLogs (Timestamp, Level, UserName, HttpMethod, RequestPath, StatusCode, ExceptionType, Message)
            VALUES (SYSUTCDATETIME(), 'Warning', 'system', 'SEED', '/migrations/unique-goodsreceipt-number', 500,
                    'GOODSRECEIPT_UNIQUE_INDEX_BLOCKED',
                    CONCAT('Could not enforce UNIQUE (CompanyId, DivisionId, GoodsReceiptNumber): ', ERROR_MESSAGE()));
        END CATCH;
    ");

        // ── SecurityStamp column for token revocation ──────────────────────
        // Audit C-6 (2026-05-13). Adds the Users.SecurityStamp column out-of-
        // band (no formal EF migration) so we don't need to regenerate the
        // snapshot/designer files. The column is idempotently created and
        // every existing user is seeded with a fresh stamp so prior bcrypt
        // hashes still authenticate. Subsequent logouts / password changes
        // rotate the value; the token validator compares the JWT's "stamp"
        // claim to this column on every request — mismatch = 401.
        //
        // Each statement runs in its own ExecuteSqlRaw call because SQL
        // Server compiles the whole batch upfront — a single batch that
        // both ADDs the column and UPDATEs it would fail to parse on the
        // first start ("Invalid column name 'SecurityStamp'") even though
        // execution order is guarded by IF NOT EXISTS. EXEC() wraps the
        // post-add work in a child batch that's only parsed after the
        // outer statement runs.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM sys.columns
                       WHERE object_id = OBJECT_ID('Users') AND name = 'SecurityStamp')
        BEGIN
            ALTER TABLE [Users] ADD [SecurityStamp] nvarchar(64) NULL;
        END
    ");
        db.Database.ExecuteSqlRaw(@"
        IF EXISTS (SELECT 1 FROM sys.columns
                   WHERE object_id = OBJECT_ID('Users') AND name = 'SecurityStamp')
        BEGIN
            EXEC('UPDATE [Users] SET [SecurityStamp] = REPLACE(CONVERT(varchar(36), NEWID()), ''-'', '''') WHERE [SecurityStamp] IS NULL');
        END
    ");
        db.Database.ExecuteSqlRaw(@"
        IF EXISTS (SELECT 1 FROM sys.columns
                   WHERE object_id = OBJECT_ID('Users') AND name = 'SecurityStamp' AND is_nullable = 1)
        BEGIN
            ALTER TABLE [Users] ALTER COLUMN [SecurityStamp] nvarchar(64) NOT NULL;
        END
    ");

        // One-time tagging: any pre-existing bills whose paymentTerms start
        // with "[SNxxx]" came from the legacy FBR Sandbox seed flow (or the
        // python script). They predate the IsDemo column, so the migration
        // left them with IsDemo=false — meaning they polluted the regular
        // Bills page. Flip them to IsDemo=true once.
        //
        // CRITICAL: this MUST be guarded by an audit-log marker, not by
        // `WHERE IsDemo = 0`. The new StandaloneInvoiceForm flow legitimately
        // tags every bill with "[SNxxx]" so FbrService can route the right
        // scenarioId on Validate / Submit — those are REAL bills, not demos.
        // Without this guard, every non-demo bill with a scenario tag gets
        // hidden from the Bills page on the next backend restart.
        //
        // Marker pattern matches what RbacSeeder / ItemTypeSeeder /
        // CommonClientsBackfill etc. already use elsewhere in this file.
        var sandboxTagBackfillRan = await db.AuditLogs
            .AnyAsync(a => a.ExceptionType == "SANDBOX_SNTAG_BACKFILL_V1");
        if (!sandboxTagBackfillRan)
        {
            db.Database.ExecuteSqlRaw(@"
            UPDATE Invoices
               SET IsDemo = 1
             WHERE IsDemo = 0
               AND PaymentTerms LIKE '[[]SN0%]%';
            UPDATE dc
               SET dc.IsDemo = 1
              FROM DeliveryChallans dc
             WHERE dc.IsDemo = 0
               AND EXISTS (SELECT 1 FROM Invoices i
                            WHERE i.Id = dc.InvoiceId AND i.IsDemo = 1);
        ");
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/sandbox-sntag-backfill",
                StatusCode = 200,
                ExceptionType = "SANDBOX_SNTAG_BACKFILL_V1",
                Message = "One-time backfill: flagged legacy [SNxxx]-tagged bills as IsDemo=true."
            });
            await db.SaveChangesAsync();
        }

        // ── Monthly stock relief (cost of goods sold) ──────────────────────────
        // Until 2026-09-17 nothing ever credited the Inventory control account: it
        // was an opening balance plus purchases, so every stock-tracking company
        // reported revenue with no matched cost and overstated stock by everything
        // it had ever sold. PostInventoryPeriodsAsync now writes one relief entry
        // per company per month, and this brings existing books up to date.
        //
        // Backfilling is NOT optional. The repost is automatic on any stock change,
        // so a company skipped here would sprout a full month's COGS entry out of
        // nowhere the first time somebody edited an old invoice.
        //
        // Idempotent in two independent ways: the marker below, and the posting
        // itself (one entry per company+period, replaced on repost), so a marker
        // lost with a truncated AuditLogs table re-runs harmlessly.
        var cogsBackfillRan = await db.AuditLogs
            .AnyAsync(a => a.ExceptionType == "COGS_PERIOD_BACKFILL_V1");
        if (!cogsBackfillRan)
        {
            var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
            var cogsCompanies = await db.Companies
                .Where(c => c.GlPostingEnabled && c.InventoryTrackingEnabled)
                .Select(c => new { c.Id, c.Name })
                .ToListAsync();

            var backfilled = 0;
            foreach (var c in cogsCompanies)
            {
                try
                {
                    await posting.PostInventoryPeriodsAsync(c.Id, null);
                    backfilled++;
                }
                catch (Exception ex)
                {
                    // One company's books must not stop the application starting,
                    // nor stop the others being brought up to date. The marker is
                    // still written, and that company is corrected the next time
                    // its stock moves.
                    app.Logger.LogError(ex,
                        "COGS period backfill failed for company {CompanyId} ({Name}) — continuing.",
                        c.Id, c.Name);
                }
            }

            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/cogs-period-backfill",
                StatusCode = 200,
                ExceptionType = "COGS_PERIOD_BACKFILL_V1",
                Message = $"One-time backfill: monthly stock relief posted for {backfilled} of {cogsCompanies.Count} stock-tracking companies."
            });
            await db.SaveChangesAsync();
        }

        // Invoices take their amount out of stock (CLAUDE.md 5b-24, 2026-11-17):
        // only invoices ENTERED from now on, so every figure already matched to a
        // stock sheet stays as it is. Write the boundary once: the highest
        // invoice id there is. Never rewrite it -- moving it re-values invoices.
        if (!await db.SystemSettings.AnyAsync(s => s.Key == MyApp.Api.Helpers.StockCosting.SaleByValueAfterKey))
        {
            var lastInvoiceId = await db.Invoices.MaxAsync(i => (int?)i.Id) ?? 0;
            db.SystemSettings.Add(new MyApp.Api.Models.SystemSetting
            {
                Key = MyApp.Api.Helpers.StockCosting.SaleByValueAfterKey,
                Value = lastInvoiceId.ToString(),
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // FIFO by GD (2026-09-28): the relief now counts the cost a purchase
        // settles on an earlier oversale (StockValuation.Step.SettledValue). The
        // relief of FIFO companies posted before that left the Inventory account
        // adrift from the stock walk by exactly those settlements, so re-post it
        // once. Same idempotence as the backfill above: the marker, and a repost
        // that replaces each company+month entry rather than adding one.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "FIFO_SETTLED_RELIEF_BACKFILL_V1"))
        {
            var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
            var fifoKeys = await db.SystemSettings
                .Where(s => s.Key.StartsWith("Stock.CostingMethod.") && s.Value == MyApp.Api.Helpers.StockCostingMethod.GdFifo)
                .Select(s => s.Key).ToListAsync();
            var fifoIds = fifoKeys
                .Select(k => int.TryParse(k.Substring("Stock.CostingMethod.".Length), out var id) ? id : 0)
                .Where(id => id > 0).ToList();
            var fifoCompanies = await db.Companies
                .Where(c => fifoIds.Contains(c.Id) && c.GlPostingEnabled && c.InventoryTrackingEnabled)
                .Select(c => new { c.Id, c.Name }).ToListAsync();
            var reposted = 0;
            foreach (var c in fifoCompanies)
            {
                try
                {
                    await posting.PostInventoryPeriodsAsync(c.Id, null);
                    reposted++;
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex,
                        "FIFO settled-cost relief re-post failed for company {CompanyId} ({Name}) — continuing.",
                        c.Id, c.Name);
                }
            }
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/fifo-settled-relief-backfill",
                StatusCode = 200,
                ExceptionType = "FIFO_SETTLED_RELIEF_BACKFILL_V1",
                Message = $"One-time re-post: monthly stock relief re-posted for {reposted} of {fifoCompanies.Count} FIFO companies."
            });
            await db.SaveChangesAsync();
        }

        // FIFO restatement drains back-dated sales FIFO (2026-10-08). Two repairs:
        //  1. A bill's stock movement must carry the BILL's date. Bills saved before
        //     the sync re-dated unchanged movements kept the day they were typed
        //     (Alpha bill 51: dated 1 Aug, stock out 5 Sep), so they left stock in
        //     the wrong month and in the wrong FIFO order. Re-date them once.
        //  2. A restatement no longer scales its lines pro rata when a sale dated
        //     before it was entered after it -- the units leave the lines FIFO
        //     (GdFifoValuation). Every FIFO company's relief is re-posted so the
        //     ledger follows the corrected walk. Same idempotence as above.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "FIFO_RESTATE_BACKDATED_BACKFILL_V1"))
        {
            var drifted = await (from m in db.StockMovements
                                 join i in db.Invoices on m.SourceId equals i.Id
                                 where m.SourceType == MyApp.Api.Models.StockMovementSourceType.Invoice
                                       && m.CompanyId == i.CompanyId && m.MovementDate != i.Date
                                 select new { Movement = m, i.Date }).ToListAsync();
            foreach (var d in drifted) d.Movement.MovementDate = d.Date;
            if (drifted.Count > 0) await db.SaveChangesAsync();

            var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
            var fifoIds = (await db.SystemSettings
                    .Where(s => s.Key.StartsWith("Stock.CostingMethod.") && s.Value == MyApp.Api.Helpers.StockCostingMethod.GdFifo)
                    .Select(s => s.Key).ToListAsync())
                .Select(k => int.TryParse(k.Substring("Stock.CostingMethod.".Length), out var id) ? id : 0)
                .Where(id => id > 0).ToList();
            var redatedIds = drifted.Select(d => d.Movement.CompanyId).Distinct().ToList();
            var repostCompanies = await db.Companies
                .Where(c => (fifoIds.Contains(c.Id) || redatedIds.Contains(c.Id)) && c.GlPostingEnabled && c.InventoryTrackingEnabled)
                .Select(c => new { c.Id, c.Name }).ToListAsync();
            var reposted = 0;
            foreach (var c in repostCompanies)
            {
                try
                {
                    await posting.PostInventoryPeriodsAsync(c.Id, null);
                    reposted++;
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex,
                        "Back-dated restatement relief re-post failed for company {CompanyId} ({Name}) — continuing.",
                        c.Id, c.Name);
                }
            }
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/fifo-restate-backdated-backfill",
                StatusCode = 200,
                ExceptionType = "FIFO_RESTATE_BACKDATED_BACKFILL_V1",
                Message = $"One-time repair: {drifted.Count} bill stock movements re-dated to their bill; "
                        + $"monthly stock relief re-posted for {reposted} of {repostCompanies.Count} companies."
            });
            await db.SaveChangesAsync();
        }

        // 2026-10-28: corrections to an earlier stock figure post to the "Stock
        // value corrections" equity account instead of the Inventory adjustments
        // expense (StockMovement.IsValuationCorrection; migration
        // MarkStockValueCorrections flagged every existing adjustment/revaluation).
        // Re-post the relief of every company that has one so existing months move.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "STOCK_VALUE_CORRECTIONS_REPOST_V1"))
        {
            var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
            var companyIds = await db.StockMovements
                .Where(m => m.IsValuationCorrection)
                .Select(m => m.CompanyId).Distinct().ToListAsync();
            var repostCompanies = await db.Companies
                .Where(c => companyIds.Contains(c.Id) && c.GlPostingEnabled && c.InventoryTrackingEnabled)
                .Select(c => new { c.Id, c.Name }).ToListAsync();
            var reposted = 0;
            foreach (var c in repostCompanies)
            {
                try
                {
                    await posting.PostInventoryPeriodsAsync(c.Id, null);
                    reposted++;
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex,
                        "Stock value correction relief re-post failed for company {CompanyId} ({Name}) — continuing.",
                        c.Id, c.Name);
                }
            }
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/stock-value-corrections-repost",
                StatusCode = 200,
                ExceptionType = "STOCK_VALUE_CORRECTIONS_REPOST_V1",
                Message = $"One-time repost: monthly stock relief re-posted for {reposted} of {repostCompanies.Count} companies "
                        + "so corrections to earlier stock figures move from Inventory adjustments to Stock value corrections."
            });
            await db.SaveChangesAsync();
        }

        // 2026-12-10: Pak Trade 8424.3000. A 3 Dec adjustment in and its 7 Dec
        // reversal (with a value correction) netted to nothing until a 10 Nov
        // invoice was typed on 10 Dec; the walk then re-costed the reversal from
        // a dearer GD and the stock fell 1,107,164.90 below "GDs - invoiced".
        // Adjustments saved from now on are locked when saved; these two were
        // saved before, so they are locked here at the value they moved when
        // saved, and the stock relief is re-posted from that day.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "PAK_ADJUSTMENT_VALUE_LOCK_V1"))
        {
            var pair = await db.StockMovements
                .Where(m => m.CompanyId == 6 && m.ItemTypeId == 5613 && (m.Id == 1511 || m.Id == 1591)
                    && m.SourceType == MyApp.Api.Models.StockMovementSourceType.Adjustment
                    && m.LockedValueExcludingTax == null)
                .OrderBy(m => m.Id).ToListAsync();
            var note = "nothing to lock";
            if (pair.Count == 2)
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                foreach (var m in pair)
                {
                    await MyApp.Api.Helpers.AdjustmentValueLock.LockAsSavedAsync(db, m);
                    await db.SaveChangesAsync();   // the next one's walk reads this lock
                }
                var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
                await posting.PostInventoryPeriodsAsync(6, new DateTime(2026, 12, 3));
                await tx.CommitAsync();
                note = string.Join("; ", pair.Select(m => $"movement {m.Id} locked at {m.LockedValueExcludingTax:N2}"));
            }
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/pak-adjustment-value-lock",
                StatusCode = 200,
                ExceptionType = "PAK_ADJUSTMENT_VALUE_LOCK_V1",
                Message = $"One-time repair: {note}; stock relief re-posted from 2026-12-03.",
            });
            await db.SaveChangesAsync();
        }

        // 2026-12-11: AY Traders, October 2026 matched to the consultant's
        // corrected sheet (maintainer's decision). October was matched on 14 Nov
        // to a draft sheet; the 7 Dec re-match could not reach two items the
        // sheet shows below zero, so they kept the draft's lines. Cutlery
        // (4016.1090) loses the draft's 100 Kg ear-cleaning-stick line (invoice
        // 89 is cutlery); the conveyor belt (4010.1200) match takes the sheet's
        // figures, GD KAPW-HC-65465 at its revised 189 Kg / 110,441.33; and the
        // sheet's two leftovers (plastic bottle, warm palace) come in on 31 Oct.
        // Every write is guarded on the rows still reading as they did.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "AY_OCT_SHEET_MATCH_V1"))
        {
            const int ay = 5;
            var lines = await db.StockRestatementLines
                .Where(l => l.CompanyId == ay && (l.Id == 566 || l.Id == 567 || l.Id == 642)).ToListAsync();
            var belt12274 = lines.SingleOrDefault(l => l.Id == 566 && l.StockMovementId == 1168 && l.ItemTypeId == 2814
                && l.GdNumber == "KAPE-HC-12274" && l.ValueExcludingTax == 846416.50m);
            var belt65465 = lines.SingleOrDefault(l => l.Id == 567 && l.StockMovementId == 1168 && l.ItemTypeId == 2814
                && l.GdNumber == "KAPW-HC-65465" && l.ValueExcludingTax == 147901.83m);
            var earStick = lines.SingleOrDefault(l => l.Id == 642 && l.StockMovementId == 1222 && l.ItemTypeId == 7854
                && l.GdNumber == "KAPW-HC-65465" && l.ValueExcludingTax == 36314.83m);
            var bottle = await db.ItemTypes.AnyAsync(i => i.Id == 2722);
            var palace = await db.ItemTypes.AnyAsync(i => i.Id == 4261);
            var note = "rows no longer as expected; nothing changed";
            if (belt12274 != null && belt65465 != null && earStick != null && bottle && palace)
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                // What the belt holds when its 31 Oct match is reached: the lines
                // must add up to it, or the walk rescales them.
                var trace = new List<MyApp.Api.Helpers.StockValuation.Step>();
                await MyApp.Api.Helpers.AdjustmentValueLock.WalkItemAsync(db, ay, 2814, null, null, trace);
                var at = trace.FindIndex(s => s.MovementId == 1168);
                var held = at > 0 ? trace[at - 1].RunningQuantity : 0m;
                if (held > 189m)
                {
                    belt12274.ActualValueExcludingTax =
                        Math.Round(belt12274.ActualValueExcludingTax * 246415.50m / belt12274.ValueExcludingTax, 2);
                    belt12274.Quantity = held - 189m;
                    belt12274.ValueExcludingTax = 246415.50m;
                    belt65465.ActualValueExcludingTax =
                        Math.Round(belt65465.ActualValueExcludingTax * 110441.33m / belt65465.ValueExcludingTax, 2);
                    belt65465.Quantity = 189m;
                    belt65465.ValueExcludingTax = 110441.33m;
                    db.StockRestatementLines.Remove(earStick);
                    foreach (var (item, qty, value) in new[] { (2722, 0.745317m, 1690.33m), (4261, 0.552753m, 370.17m) })
                        db.StockMovements.Add(new MyApp.Api.Models.StockMovement
                        {
                            CompanyId = ay,
                            ItemTypeId = item,
                            Direction = MyApp.Api.Models.StockMovementDirection.In,
                            Quantity = qty,
                            SourceType = MyApp.Api.Models.StockMovementSourceType.Adjustment,
                            MovementDate = new DateTime(2026, 10, 31),
                            UnitCostExcludingTax = Math.Round(value / qty, 4),
                            LockedValueExcludingTax = value,
                            IsValuationCorrection = true,
                            Notes = "Leftover on the consultant's October 2026 stock sheet, matched on 11 Dec 2026",
                            CreatedAt = DateTime.UtcNow,
                        });
                    await db.SaveChangesAsync();
                    var posting = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IPostingService>();
                    await posting.PostInventoryPeriodsAsync(ay, new DateTime(2026, 10, 1));
                    await tx.CommitAsync();
                    note = $"belt match set to the sheet (held {held:0.####}); ear-stick line removed from cutlery; "
                         + "two leftovers added on 31 Oct; stock relief re-posted from 2026-10-01";
                }
                else note = $"belt held {held:0.####} at its match; nothing changed";
            }
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/ay-oct-sheet-match",
                StatusCode = 200,
                ExceptionType = "AY_OCT_SHEET_MATCH_V1",
                Message = "One-time repair: " + note + ".",
            });
            await db.SaveChangesAsync();
        }

        // 2026-12-11: AY Traders item 7816 (8481.1000) matched to the October
        // sheet (maintainer's decision). It was matched to the September sheet
        // with the match dated 18 Oct, which put back the gate valves invoice 78
        // (10 Oct) had taken; the value came out right, but the item held 3,163.75
        // gate valves where the sheet has 1,652 brass ball valves on GD
        // KAPW-HC-65465. A count correction moving no value, then a match to that
        // GD line as at 31 Oct -- what Reconcile does with the sheet's quantity
        // ticked. Guarded on the item never having been matched since.
        if (!await db.AuditLogs.AnyAsync(a => a.ExceptionType == "AY_BALL_VALVE_OCT_MATCH_V1"))
        {
            const int ay = 5, valve = 7816;
            var asOf = new DateTime(2026, 10, 31);
            var note = "item no longer as expected; nothing changed";
            var matchedSince = await db.StockRestatementLines
                .AnyAsync(l => l.CompanyId == ay && l.ItemTypeId == valve && l.StockMovementId != 906);
            var trace = new List<MyApp.Api.Helpers.StockValuation.Step>();
            var at = await MyApp.Api.Helpers.AdjustmentValueLock.WalkItemAsync(db, ay, valve,
                m => m.MovementDate <= asOf, null, trace);
            if (!matchedSince && at.Quantity > 3163m && at.Quantity < 3164.5m
                && Math.Abs(at.ValueExcludingTax - 1857811.89m) < 1m)
            {
                await using var tx = await db.Database.BeginTransactionAsync();
                db.StockMovements.Add(new MyApp.Api.Models.StockMovement
                {
                    CompanyId = ay,
                    ItemTypeId = valve,
                    Direction = MyApp.Api.Models.StockMovementDirection.Out,
                    Quantity = at.Quantity - 1652m,
                    SourceType = MyApp.Api.Models.StockMovementSourceType.Adjustment,
                    MovementDate = asOf,
                    LockedValueExcludingTax = 0m,
                    LockedActualValueExcludingTax = 0m,
                    IsValuationCorrection = true,
                    Notes = "Count corrected to the consultant's October 2026 sheet (1,652 brass ball valves); no value moves",
                    CreatedAt = DateTime.UtcNow,
                });
                await db.SaveChangesAsync();
                var restatements = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Implementations.StockRestatementService>();
                MyApp.Api.DTOs.FifoRestatementResultDto res;
                try
                {
                res = await restatements.RestateAsync(ay, 1, "system", new MyApp.Api.DTOs.FifoRestatementRequestDto
                {
                    AsOf = asOf,
                    Commit = true,
                    SourceFile = "Ay Traders Oct Stock Sheet.xlsx",
                    Lines = new()
                    {
                        new MyApp.Api.DTOs.FifoRestatementLineDto
                        {
                            ItemTypeId = valve, GdNumber = "KAPW-HC-65465", GdDate = new DateTime(2026, 10, 12),
                            ClaimMonth = new DateTime(2026, 10, 1), SourceRow = 103, Description = "BRASS BALL VALVE",
                            Quantity = 1652m, ValueExcludingTax = 1857812.17m, SalesTaxRate = 18m,
                        },
                    },
                });
                }
                catch (Exception ex)
                {
                    app.Logger.LogError(ex, "AY ball valve October match failed; rolled back.");
                    res = new MyApp.Api.DTOs.FifoRestatementResultDto();
                }
                if (res.Committed)
                {
                    await tx.CommitAsync();
                    note = $"count corrected from {at.Quantity:0.####} to 1,652 with no value moved; matched to GD KAPW-HC-65465 "
                         + "(1,652 Pcs, 1,857,812.17) as at 31 Oct; stock relief re-posted";
                }
                else
                {
                    await tx.RollbackAsync();
                    note = "the match was refused: " + string.Join("; ", res.Items.Where(i => i.Error != null).Select(i => i.Error))
                         + "; nothing changed";
                }
            }
            db.ChangeTracker.Clear();
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/ay-ball-valve-oct-match",
                StatusCode = 200,
                ExceptionType = "AY_BALL_VALVE_OCT_MATCH_V1",
                Message = "One-time repair: " + note + ".",
            });
            await db.SaveChangesAsync();
        }

        // Item types are NOT auto-seeded — operators curate their own catalog
        // (an FBR-off business has no use for the FBR-mapped starter categories).
        // The Demo environment still seeds them below so its demo data has stock.

        // Sales Quote / Sales Order template merge fields — idempotent runtime
        // seed (keyed by TemplateType+FieldExpression). Not HasData: hard-coded
        // seed ids collide with operator-added merge fields on drifted databases.
        await MyApp.Api.Data.SalesMergeFieldSeeder.SeedAsync(db);
        // Advance-income-tax fields for the Bill / Tax Invoice templates. Runtime
        // seeded for the same reason as the sales ones -- see the seeder's remarks.
        await MyApp.Api.Data.AdvanceTaxMergeFieldSeeder.SeedAsync(db);
        await MyApp.Api.Data.RoundedTaxMergeFieldSeeder.SeedAsync(db);
        await MyApp.Api.Data.WithholdingTaxMergeFieldSeeder.SeedAsync(db);
        await MyApp.Api.Data.FurtherTaxAccountSeeder.SeedAsync(db);
        await MyApp.Api.Data.FurtherTaxMergeFieldSeeder.SeedAsync(db);
        await MyApp.Api.Data.BillTaxMergeFieldSeeder.SeedAsync(db);
        // Import Clearing + Advance Income Tax on Imports control accounts (GD
        // costing GL posting) — same backfill contract as the further-tax account
        // above.
        await MyApp.Api.Data.ImportCostingAccountSeeder.SeedAsync(db);

        // Credit/Debit Note + Purchase Bill + Goods Receipt template merge
        // fields — same idempotent runtime-seed contract.
        await MyApp.Api.Data.NoteAndPurchaseMergeFieldSeeder.SeedAsync(db);
        await MyApp.Api.Data.BillFbrMergeFieldSeeder.SeedAsync(db);
        // The document's own reference number (company prefix + number) on
        // Bill and Tax Invoice — same idempotent runtime-seed contract.
        await MyApp.Api.Data.InvoiceReferenceMergeFieldSeeder.SeedAsync(db);

        // Division (sub-company) merge fields across all template types — same
        // idempotent runtime-seed contract.
        await MyApp.Api.Data.DivisionMergeFieldSeeder.SeedAsync(db);

        // Spreadsheet import: the layouts that ship with the product, one per kind,
        // so an operator's first import starts from a described layout instead of a
        // blank mapping form. Create-only — a built-in an operator has corrected is
        // never overwritten on restart.
        try
        {
            var layouts = await MyApp.Api.Helpers.DefaultImportLayouts.SeedAsync(db);
            if (layouts.Total > 0)
                app.Logger.LogInformation(
                    "Built-in spreadsheet import layouts: {Created} created, {Upgraded} upgraded.",
                    layouts.Created, layouts.Upgraded);
        }
        catch (Exception ex)
        {
            // A missing built-in layout costs the operator a mapping step; it must
            // never stop the application from starting.
            app.Logger.LogError(ex, "Could not seed the built-in spreadsheet import layouts.");
        }

        // Demo-environment data seeder. Runs ONLY when ASPNETCORE_ENVIRONMENT
        // is "Demo" (set by scripts/run-demo.ps1 which also points the
        // connection string at the DeliveryChallanDemo database). Lays down
        // a realistic ~6-month dataset — one demo company, a handful of
        // clients and suppliers, dozens of challans and bills — so customer
        // walkthroughs / training sessions can navigate every screen with
        // believable numbers. Idempotent: writes an audit-log marker on
        // success so subsequent boots are no-ops. Dev / Production never
        // call this path; their DBs stay untouched.
        if (string.Equals(app.Environment.EnvironmentName, "Demo", StringComparison.OrdinalIgnoreCase))
        {
            // Demo needs the FBR-mapped starter item types for its stock/challan data.
            await MyApp.Api.Data.ItemTypeSeeder.SeedAsync(db);
            await MyApp.Api.Data.DemoDataSeeder.SeedAsync(db);
        }

        // ── Units backfill ──────────────────────────────────────────────────
        // The Units table is the canonical store for the AllowsDecimalQuantity
        // flag. Every UOM string that the operator might ever pick — both from
        // FBR's master list AND from data already in the system — needs a row
        // here so the admin grid can configure it.
        //
        // Sources for the union, all deduped against the Units table:
        //   • FBR master UOM list      — hardcoded mirror of /api/fbr/uom (44
        //                                 entries from gw.fbr.gov.pk/pdi/v1/uom).
        //                                 Doesn't require a token; works offline.
        //   • ItemType.UOM             — operator's catalog choice (FBR HS_UOM)
        //   • InvoiceItem.UOM          — what was billed
        //   • DeliveryItem.Unit        — what was delivered
        //
        // Idempotent: only inserts names not already present (case-insensitive
        // match, matching SQL Server's CI collation on the unique index). After
        // the insert pass, re-apply the decimal-default seed so newly-added
        // rows (e.g. "Liter" coming in for the first time from FBR's list)
        // get the flag set correctly.
        db.Database.ExecuteSqlRaw(@"
        ;WITH FbrMaster (Name) AS (
            -- Mirror of the FBR /uom reference list (V1.12 §5.5).
            -- Deduped by description (FBR returns multiple UOM_IDs per name).
            SELECT N'MT'                       UNION ALL
            SELECT N'Bill of lading'           UNION ALL
            SELECT N'SET'                      UNION ALL
            SELECT N'KWH'                      UNION ALL
            SELECT N'40KG'                     UNION ALL
            SELECT N'Liter'                    UNION ALL
            SELECT N'SqY'                      UNION ALL
            SELECT N'Bag'                      UNION ALL
            SELECT N'KG'                       UNION ALL
            SELECT N'MMBTU'                    UNION ALL
            SELECT N'Meter'                    UNION ALL
            SELECT N'Pcs'                      UNION ALL
            SELECT N'Carat'                    UNION ALL
            SELECT N'Cubic Metre'              UNION ALL
            SELECT N'Dozen'                    UNION ALL
            SELECT N'Gram'                     UNION ALL
            SELECT N'Gallon'                   UNION ALL
            SELECT N'Kilogram'                 UNION ALL
            SELECT N'Pound'                    UNION ALL
            SELECT N'Timber Logs'              UNION ALL
            SELECT N'Numbers, pieces, units'   UNION ALL
            SELECT N'Packs'                    UNION ALL
            SELECT N'Pair'                     UNION ALL
            SELECT N'Square Foot'              UNION ALL
            SELECT N'Square Metre'             UNION ALL
            SELECT N'Thousand Unit'            UNION ALL
            SELECT N'Mega Watt'                UNION ALL
            SELECT N'Foot'                     UNION ALL
            SELECT N'Barrels'                  UNION ALL
            SELECT N'NO'                       UNION ALL
            SELECT N'Others'                   UNION ALL
            SELECT N'1000 kWh'
        ),
        AllUoms AS (
            SELECT Name FROM FbrMaster
            UNION
            SELECT DISTINCT LTRIM(RTRIM(UOM))
              FROM ItemTypes
             WHERE UOM IS NOT NULL AND LTRIM(RTRIM(UOM)) <> ''
            UNION
            SELECT DISTINCT LTRIM(RTRIM(UOM))
              FROM InvoiceItems
             WHERE UOM IS NOT NULL AND LTRIM(RTRIM(UOM)) <> ''
            UNION
            SELECT DISTINCT LTRIM(RTRIM(Unit))
              FROM DeliveryItems
             WHERE Unit IS NOT NULL AND LTRIM(RTRIM(Unit)) <> ''
        )
        INSERT INTO Units (Name, AllowsDecimalQuantity)
        SELECT a.Name, 0
          FROM AllUoms a
         WHERE NOT EXISTS (
                 SELECT 1 FROM Units u
                  WHERE LOWER(u.Name) = LOWER(a.Name));

        -- Re-apply the decimal-default seed across the full Units table.
        -- Idempotent: same UPDATE the migration ran, just runs again so
        -- newly-added names are picked up too.
        UPDATE Units SET AllowsDecimalQuantity = 1
         WHERE LOWER(Name) IN (
            'kg', 'kilogram', 'gram', 'pound',
            'liter', 'litre', 'gallon',
            'mt', 'carat',
            'square foot', 'sqft', 'square metre', 'sqm', 'sqy',
            'cubic metre', 'cubicmetre',
            'meter', 'metre', 'mtr', 'foot',
            'mmbtu', 'kwh', '1000 kwh', 'mega watt',
            'barrels'
         );
    ");

        // PO format baseline seeding has been REMOVED. Fresh databases now
        // start with zero PO formats — operators onboard each client layout
        // through Configuration → PO Formats. Existing databases (Hakimi,
        // Roshan, etc.) that ALREADY have the baseline formats keep them
        // untouched: the seeder was idempotent (insert-if-missing only),
        // not destructive, so removing the call doesn't delete anything.
        //
        // The seeder code at Data/POFormatSeeder.cs is preserved as
        // reference for the rule-set JSON shape. Re-enable by un-commenting
        // the two lines below if you ever want the baselines back.
        //   var fp = scope.ServiceProvider.GetRequiredService<IPOFormatFingerprintService>();
        //   await POFormatSeeder.SeedAsync(db, fp);

        // ── One-time perm migration: challans.manage.duplicate carved out of create ──
        // Pre-2026-05-08 the Duplicate button + endpoint were gated by
        // challans.manage.create. We've split it into a dedicated permission so a
        // role can be allowed to duplicate without also being granted
        // create-from-scratch. To preserve existing capability, every role that
        // already has challans.manage.create gets the new perm auto-granted on
        // first run. NOT EXISTS guards keep this idempotent. RbacSeeder will
        // insert the new permission row before this runs (because we INSERT it
        // here defensively in case ordering changes).
        db.Database.ExecuteSqlRaw(@"
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'challans.manage.duplicate', 'Challans', 'Manage', 'Duplicate',
               'Duplicate a delivery challan (clone with the same number for a different PO)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'challans.manage.duplicate');

        DECLARE @createId INT = (SELECT Id FROM Permissions WHERE [Key] = 'challans.manage.create');
        DECLARE @dupId    INT = (SELECT Id FROM Permissions WHERE [Key] = 'challans.manage.duplicate');
        IF @createId IS NOT NULL AND @dupId IS NOT NULL
        BEGIN
            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @dupId FROM RolePermissions rp
            WHERE rp.PermissionId = @createId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.RoleId = rp.RoleId AND x.PermissionId = @dupId);
        END
    ");

        // ── One-time perm migration: split invoices.fbr.post → validate + submit ──
        // The legacy single perm has been removed from the catalog and replaced
        // with two narrower ones. RbacSeeder below will purge the old permission
        // row (and cascade-delete its RolePermission rows) — so before that
        // happens, copy each role's old grant into BOTH new perms. After this
        // ran once, subsequent restarts are no-ops because the legacy perm no
        // longer exists.
        db.Database.ExecuteSqlRaw(@"
        DECLARE @oldId INT = (SELECT TOP 1 Id FROM Permissions WHERE [Key] = 'invoices.fbr.post');
        IF @oldId IS NOT NULL
        BEGIN
            -- Make sure the new perms exist (RbacSeeder will populate descriptions
            -- properly in a moment; we just need rows so the FK works).
            INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
            SELECT 'invoices.fbr.validate', 'Invoices', 'FBR', 'Validate',
                   'Dry-run validate an invoice with FBR (no commit, no IRN issued)'
            WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.fbr.validate');

            INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
            SELECT 'invoices.fbr.submit', 'Invoices', 'FBR', 'Submit',
                   'Submit an invoice to FBR digital invoicing (commits, returns IRN)'
            WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.fbr.submit');

            DECLARE @validateId INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.fbr.validate');
            DECLARE @submitId   INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.fbr.submit');

            -- Translate every existing grant of the old perm into both new ones.
            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @validateId FROM RolePermissions rp
            WHERE rp.PermissionId = @oldId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.RoleId = rp.RoleId AND x.PermissionId = @validateId);

            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @submitId FROM RolePermissions rp
            WHERE rp.PermissionId = @oldId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.RoleId = rp.RoleId AND x.PermissionId = @submitId);
        END
    ");

        // ── One-time perm migration: invoices.manage.update.itemtype.qty ──
        // Strict superset of invoices.manage.update.itemtype — same narrow
        // flow but allows Quantity edits too. Auto-grant to every role that
        // already holds the broader invoices.manage.update so existing
        // full-edit users keep working without manual configuration. The
        // narrow .itemtype role is intentionally NOT auto-upgraded — that
        // role exists specifically to BLOCK qty edits. Idempotent: NOT
        // EXISTS guards make every restart after the first a no-op.
        db.Database.ExecuteSqlRaw(@"
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'invoices.manage.update.itemtype.qty', 'Invoices', 'Manage', 'Update Item Type + Qty',
               'Edit Item Type and Quantity columns on a bill (no other fields)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.manage.update.itemtype.qty');

        DECLARE @fullEditId INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.manage.update');
        DECLARE @itQtyId    INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.manage.update.itemtype.qty');
        IF @fullEditId IS NOT NULL AND @itQtyId IS NOT NULL
        BEGIN
            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @itQtyId FROM RolePermissions rp
            WHERE rp.PermissionId = @fullEditId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.RoleId = rp.RoleId AND x.PermissionId = @itQtyId);
        END
    ");

        // ── One-time perm migration: accounting.reports.export ──
        // The accounting reports gained Excel export, gated by its own permission so a
        // role can read reports without being able to take the data off the system.
        //
        // Adding a NEW key would leave every existing role unable to export — a silent
        // capability regression for operators who could already export the Sales report.
        // So the grant is copied onto every role that already holds
        // accounting.reports.view. Idempotent: the NOT EXISTS guard makes every restart
        // after the first a no-op.
        db.Database.ExecuteSqlRaw(@"
        -- Ensure the row exists so the FK below resolves; RbacSeeder finalises
        -- the Description from PermissionCatalog on startup.
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'accounting.reports.export', 'Accounting', 'Reports', 'Export',
               'Download an accounting report as Excel'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'accounting.reports.export');

        DECLARE @rptViewId   INT = (SELECT Id FROM Permissions WHERE [Key] = 'accounting.reports.view');
        DECLARE @rptExportId INT = (SELECT Id FROM Permissions WHERE [Key] = 'accounting.reports.export');
        IF @rptViewId IS NOT NULL AND @rptExportId IS NOT NULL
        BEGIN
            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @rptExportId FROM RolePermissions rp
            WHERE rp.PermissionId = @rptViewId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x
                              WHERE x.RoleId = rp.RoleId AND x.PermissionId = @rptExportId);
        END
    ");

        // ── One-time perm migration: invoices.fbr.exclude carved out of update ──
        // The Exclude/Include FBR toggle used to be gated by invoices.manage.update
        // (the broad bill-edit permission). It now has its own dedicated permission
        // so a role can hold the toggle without holding full edit rights.
        //
        // To preserve existing behaviour for roles that already had the broad
        // edit perm, copy that grant into the new perm on first run. Idempotent —
        // the NOT EXISTS guard makes subsequent restarts no-ops.
        db.Database.ExecuteSqlRaw(@"
        -- Make sure the new perm row exists (RbacSeeder finalises the
        -- Description below; we just need a row so the FK works).
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'invoices.fbr.exclude', 'Invoices', 'FBR', 'Exclude/Include',
               'Mark a bill as excluded from FBR bulk Validate/Submit, or re-include it'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.fbr.exclude');

        DECLARE @updateId  INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.manage.update');
        DECLARE @excludeId INT = (SELECT Id FROM Permissions WHERE [Key] = 'invoices.fbr.exclude');
        IF @updateId IS NOT NULL AND @excludeId IS NOT NULL
        BEGIN
            INSERT INTO RolePermissions (RoleId, PermissionId)
            SELECT rp.RoleId, @excludeId FROM RolePermissions rp
            WHERE rp.PermissionId = @updateId
              AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.RoleId = rp.RoleId AND x.PermissionId = @excludeId);
        END
    ");

        // ── One-time perm migration: split invoices.* into bills.* + invoices.* ──
        // Sales is now two screens (Bills + Invoices) with their own permission
        // namespaces. The bookkeeping side moved to bills.*; invoices.* keeps
        // only the FBR-classification & print perms. We:
        //   1. Insert the new bills.* perm rows if they don't exist yet (the
        //      RbacSeeder does this anyway; doing it here so step 2 has IDs).
        //   2. Copy each role's grant of an old invoices.manage.* perm onto its
        //      bills.* equivalent so existing roles keep working.
        //   3. Copy invoices.list.view → bills.list.view (the list endpoint now
        //      requires bills.list.view; invoices.list.view keeps gating only
        //      the Invoices tab visibility).
        //   4. Copy invoices.print.view → bills.print.view (operator who could
        //      print bills before keeps that ability; the surviving
        //      invoices.print.view is narrowed to Tax-Invoice prints only).
        // After this migration runs once, RbacSeeder.UpsertPermissionsAsync
        // removes the now-stale invoices.manage.* keys (no longer in catalog),
        // cascading the old role grants away. Idempotent: NOT EXISTS guards
        // make subsequent restarts no-ops.
        db.Database.ExecuteSqlRaw(@"
        -- Step 1: ensure new bills.* perm rows exist (RbacSeeder upserts
        -- them too, but we need them present BEFORE step 2 can copy grants).
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.list.view', 'Bills', 'List', 'View',
               'View the bills list (powers both Bills and Invoices tabs)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.list.view');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.create', 'Bills', 'Manage', 'Create',
               'Create a new bill (challan-linked)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.create');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.create.standalone', 'Bills', 'Manage', 'Create (No Challan)',
               'Create a bill directly without linking a delivery challan'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.create.standalone');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.update', 'Bills', 'Manage', 'Update',
               'Edit a bill (all fields)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.update');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.update.itemtype', 'Bills', 'Manage', 'Update Item Type',
               'Edit ONLY the Item Type column on a bill (no other fields)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.update.itemtype');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.update.itemtype.qty', 'Bills', 'Manage', 'Update Item Type + Qty',
               'Edit Item Type and Quantity columns on a bill (no other fields)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.update.itemtype.qty');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.manage.delete', 'Bills', 'Manage', 'Delete', 'Delete a bill'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.manage.delete');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'bills.print.view', 'Bills', 'Print', 'View',
               'Print or download a Bill (Bill print, Bill PDF, Bill XLS)'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'bills.print.view');

        -- Step 2: copy invoices.manage.* grants to bills.manage.*
        DECLARE @oldKey NVARCHAR(200), @newKey NVARCHAR(200);
        DECLARE pairs CURSOR LOCAL FOR
            SELECT 'invoices.manage.create',                  'bills.manage.create' UNION ALL
            SELECT 'invoices.manage.create.standalone',       'bills.manage.create.standalone' UNION ALL
            SELECT 'invoices.manage.update',                  'bills.manage.update' UNION ALL
            SELECT 'invoices.manage.update.itemtype',         'bills.manage.update.itemtype' UNION ALL
            SELECT 'invoices.manage.update.itemtype.qty',     'bills.manage.update.itemtype.qty' UNION ALL
            SELECT 'invoices.manage.delete',                  'bills.manage.delete' UNION ALL
            SELECT 'invoices.list.view',                      'bills.list.view' UNION ALL
            SELECT 'invoices.print.view',                     'bills.print.view';
        OPEN pairs;
        FETCH NEXT FROM pairs INTO @oldKey, @newKey;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            DECLARE @oId INT = (SELECT Id FROM Permissions WHERE [Key] = @oldKey);
            DECLARE @nId INT = (SELECT Id FROM Permissions WHERE [Key] = @newKey);
            IF @oId IS NOT NULL AND @nId IS NOT NULL
            BEGIN
                INSERT INTO RolePermissions (RoleId, PermissionId)
                SELECT rp.RoleId, @nId FROM RolePermissions rp
                WHERE rp.PermissionId = @oId
                  AND NOT EXISTS (SELECT 1 FROM RolePermissions x
                                   WHERE x.RoleId = rp.RoleId AND x.PermissionId = @nId);
            END
            FETCH NEXT FROM pairs INTO @oldKey, @newKey;
        END
        CLOSE pairs;
        DEALLOCATE pairs;
    ");

        // ── One-time backfill: heal bills orphaned by the legacy UpdateChallanAsync bug ──
        // Before the diff/sync refactor of UpdateChallanAsync, the whole-challan
        // PUT replaced dc.Items via RemoveRange, which cascaded SET NULL on
        // InvoiceItem.DeliveryItemId without ever syncing the bill — so any
        // challan edit that touched items left the bill stuck with orphaned
        // InvoiceItems (dlvId IS NULL) and no row for newly-added DeliveryItems.
        //
        // This block does two passes:
        //   1. Re-link orphan InvoiceItems (dlvId IS NULL) to a matching unlinked
        //      DeliveryItem on one of the bill's challans, matched by exact
        //      Description (case-insensitive) AND Quantity.
        //   2. Insert a fresh InvoiceItem (UnitPrice=0) for any DeliveryItem on a
        //      linked challan that still has no matching InvoiceItem — the
        //      operator opens Bill Edit afterwards to set the price.
        //
        // Skips FBR-submitted bills (the IRN is locked at FBR — we don't touch
        // them). Idempotent: NOT EXISTS guards make re-runs no-ops, audit-log
        // marker records what was healed on first run.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM AuditLogs WHERE ExceptionType = 'BILL_CHALLAN_SYNC_BACKFILL_V1')
        BEGIN
            DECLARE @relinked INT = 0, @added INT = 0;

            -- Pass 1: re-link orphan InvoiceItems to unlinked DeliveryItems
            -- on the same bill's challans, matching Description + Quantity.
            DECLARE @iiId INT, @invId INT, @desc NVARCHAR(MAX), @qty DECIMAL(18,4);
            DECLARE orphan_cur CURSOR LOCAL FOR
                SELECT ii.Id, ii.InvoiceId, ii.Description, ii.Quantity
                FROM InvoiceItems ii
                INNER JOIN Invoices i ON i.Id = ii.InvoiceId
                WHERE ii.DeliveryItemId IS NULL
                  AND (i.FbrStatus IS NULL OR i.FbrStatus <> 'Submitted')
                  AND EXISTS (SELECT 1 FROM DeliveryChallans dc WHERE dc.InvoiceId = ii.InvoiceId);

            OPEN orphan_cur;
            FETCH NEXT FROM orphan_cur INTO @iiId, @invId, @desc, @qty;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                DECLARE @diId INT = (
                    SELECT TOP 1 di.Id
                    FROM DeliveryItems di
                    INNER JOIN DeliveryChallans dc ON dc.Id = di.DeliveryChallanId
                    WHERE dc.InvoiceId = @invId
                      AND di.Quantity = @qty
                      AND LOWER(di.Description) = LOWER(@desc)
                      AND NOT EXISTS (SELECT 1 FROM InvoiceItems x WHERE x.DeliveryItemId = di.Id)
                    ORDER BY di.Id
                );
                IF @diId IS NOT NULL
                BEGIN
                    UPDATE InvoiceItems SET DeliveryItemId = @diId WHERE Id = @iiId;
                    SET @relinked = @relinked + 1;
                END
                FETCH NEXT FROM orphan_cur INTO @iiId, @invId, @desc, @qty;
            END
            CLOSE orphan_cur;
            DEALLOCATE orphan_cur;

            -- Pass 2: insert missing InvoiceItems (UnitPrice=0) for any
            -- DeliveryItem on a linked, non-submitted bill that has no
            -- matching InvoiceItem. Matches the SyncInvoiceItemsForChallanEditAsync
            -- new-item shape — operator sets the price via Bill Edit.
            INSERT INTO InvoiceItems (InvoiceId, DeliveryItemId, ItemTypeId, ItemTypeName, Description, Quantity, UOM, UnitPrice, LineTotal)
            SELECT
                dc.InvoiceId,
                di.Id,
                di.ItemTypeId,
                ISNULL(it.Name, N''),
                di.Description,
                di.Quantity,
                di.Unit,
                0,
                0
            FROM DeliveryItems di
            INNER JOIN DeliveryChallans dc ON dc.Id = di.DeliveryChallanId
            INNER JOIN Invoices i ON i.Id = dc.InvoiceId
            LEFT JOIN ItemTypes it ON it.Id = di.ItemTypeId
            WHERE dc.InvoiceId IS NOT NULL
              AND (i.FbrStatus IS NULL OR i.FbrStatus <> 'Submitted')
              AND NOT EXISTS (SELECT 1 FROM InvoiceItems ii2 WHERE ii2.DeliveryItemId = di.Id);
            SET @added = @@ROWCOUNT;

            INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp])
            VALUES ('Info', 'BILL_CHALLAN_SYNC_BACKFILL_V1',
                    CONCAT('Bill/challan sync backfill: re-linked ', @relinked,
                           ' orphan invoice item(s); added ', @added,
                           ' missing invoice item(s) at UnitPrice=0. Operators must edit affected bills to set prices.'),
                    'STARTUP', '/migrations/bill-challan-sync-backfill', 200, SYSUTCDATETIME());
        END
    ");

        // ── One-time perm migration: move itemtype perms back to Invoices ──
        // The narrow itemtype perms (`bills.manage.update.itemtype` and
        // `bills.manage.update.itemtype.qty`) live under Invoices, not Bills —
        // item-type classification is the Invoices tab's responsibility, so
        // FBR-officer roles need them without holding any other bills.* perm.
        // Copies any existing `bills.*` itemtype grants onto the new
        // `invoices.*` keys; the seeder then auto-removes the stale `bills.*`
        // ones (no longer in catalog), cascading away the old grants. Idempotent
        // via the NOT EXISTS guard.
        db.Database.ExecuteSqlRaw(@"
        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'invoices.manage.update.itemtype', 'Invoices', 'Manage', 'Update Item Type',
               'Edit ONLY the Item Type column on a bill from the Invoices tab'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.manage.update.itemtype');

        INSERT INTO Permissions ([Key], Module, Page, [Action], Description)
        SELECT 'invoices.manage.update.itemtype.qty', 'Invoices', 'Manage', 'Update Item Type + Qty',
               'Edit Item Type and Quantity columns on a bill from the Invoices tab'
        WHERE NOT EXISTS (SELECT 1 FROM Permissions WHERE [Key] = 'invoices.manage.update.itemtype.qty');

        DECLARE @oldKey NVARCHAR(200), @newKey NVARCHAR(200);
        DECLARE pairs2 CURSOR LOCAL FOR
            SELECT 'bills.manage.update.itemtype',     'invoices.manage.update.itemtype' UNION ALL
            SELECT 'bills.manage.update.itemtype.qty', 'invoices.manage.update.itemtype.qty';
        OPEN pairs2;
        FETCH NEXT FROM pairs2 INTO @oldKey, @newKey;
        WHILE @@FETCH_STATUS = 0
        BEGIN
            DECLARE @oId INT = (SELECT Id FROM Permissions WHERE [Key] = @oldKey);
            DECLARE @nId INT = (SELECT Id FROM Permissions WHERE [Key] = @newKey);
            IF @oId IS NOT NULL AND @nId IS NOT NULL
            BEGIN
                INSERT INTO RolePermissions (RoleId, PermissionId)
                SELECT rp.RoleId, @nId FROM RolePermissions rp
                WHERE rp.PermissionId = @oId
                  AND NOT EXISTS (SELECT 1 FROM RolePermissions x
                                   WHERE x.RoleId = rp.RoleId AND x.PermissionId = @nId);
            END
            FETCH NEXT FROM pairs2 INTO @oldKey, @newKey;
        END
        CLOSE pairs2;
        DEALLOCATE pairs2;
    ");

        // ── One-time backfill: Common Clients grouping ──
        // Walks every existing Client and assigns it to a ClientGroup based on
        // the same canonical key the runtime EnsureGroupForClientAsync uses
        // (NTN-digits ≥ 7 ⇒ "NTN:..."; otherwise "NAME:lower-trimmed-name").
        // Re-runs are no-ops via the audit-log marker. Existing per-company
        // client rows, controllers and UI are untouched — ClientGroupId is
        // a nullable additive column.
        //
        // Also backfills POFormats.ClientGroupId from POFormats.ClientId so
        // existing format → client links carry over to group → format links
        // automatically. New formats can opt into ClientGroupId at save time.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM AuditLogs WHERE ExceptionType = 'COMMON_CLIENTS_BACKFILL_V1')
        BEGIN
            -- Step 1: build a per-Client view of the canonical key. T-SQL
            -- mirrors ClientGroupService.ComputeGroupKey():
            --   • DigitsOnlyNtn = NTN with every non-digit stripped
            --   • If LEN(DigitsOnlyNtn) >= 7  → ""NTN:"" + digits
            --   • Else                        → ""NAME:"" + lower(trim(name))
            -- Names are lowered via LOWER() and edge-trimmed via LTRIM/RTRIM.
            -- Whitespace collapsing (multiple internal spaces → one) is
            -- omitted in T-SQL because SQL Server has no native regex; the
            -- runtime EnsureGroup path will harmonise on next save if a
            -- collision is ever observed.
            ;WITH Digits(Id, DigitsNtn) AS (
                SELECT c.Id,
                       REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
                         ISNULL(c.NTN, ''),
                         ' ',  ''), '-', ''), '/', ''), '.', ''), '(', ''), ')', ''),
                         ',', ''), ':', ''), '\', ''), '''', ''), '""', ''), '+', ''), CHAR(9), '')
                  FROM Clients c
            ),
            Keyed AS (
                SELECT c.Id, c.CompanyId, c.Name, c.NTN, c.CreatedAt,
                       d.DigitsNtn,
                       LOWER(LTRIM(RTRIM(c.Name))) AS NormName,
                       CASE
                         WHEN LEN(d.DigitsNtn) >= 7 THEN N'NTN:'  + d.DigitsNtn
                         ELSE                            N'NAME:' + LOWER(LTRIM(RTRIM(c.Name)))
                       END AS GroupKey
                  FROM Clients c
                  JOIN Digits  d ON d.Id = c.Id
            )
            -- Step 2: insert one ClientGroup row per distinct key. Single-
            -- company keys are also created — the moment a 2nd company
            -- adds the same client, EnsureGroup links them automatically.
            -- Both DisplayName and NormalizedName resolve via TOP-1
            -- earliest-saved member so the row is deterministic; without
            -- that pick we'd hit the IX_ClientGroups_GroupKey unique
            -- index whenever two clients share an NTN but spell the
            -- name slightly differently.
            INSERT INTO ClientGroups (GroupKey, DisplayName, NormalizedNtn, NormalizedName, CreatedAt, UpdatedAt)
            SELECT k.GroupKey,
                   (SELECT TOP 1 k2.Name
                      FROM Keyed k2
                     WHERE k2.GroupKey = k.GroupKey
                     ORDER BY k2.CreatedAt, k2.Id),
                   CASE WHEN LEFT(k.GroupKey, 4) = N'NTN:' THEN SUBSTRING(k.GroupKey, 5, LEN(k.GroupKey)) ELSE NULL END,
                   (SELECT TOP 1 k2.NormName
                      FROM Keyed k2
                     WHERE k2.GroupKey = k.GroupKey
                     ORDER BY k2.CreatedAt, k2.Id),
                   SYSUTCDATETIME(), SYSUTCDATETIME()
              FROM (SELECT DISTINCT GroupKey FROM Keyed) k
             WHERE NOT EXISTS (SELECT 1 FROM ClientGroups g WHERE g.GroupKey = k.GroupKey);

            -- Step 3: stamp Clients.ClientGroupId. Only rows still NULL —
            -- in case the runtime EnsureGroup path raced ahead during
            -- this same boot.
            ;WITH Digits2(Id, DigitsNtn) AS (
                SELECT c.Id,
                       REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
                         ISNULL(c.NTN, ''),
                         ' ',  ''), '-', ''), '/', ''), '.', ''), '(', ''), ')', ''),
                         ',', ''), ':', ''), '\', ''), '''', ''), '""', ''), '+', ''), CHAR(9), '')
                  FROM Clients c
            ),
            Keyed2 AS (
                SELECT c.Id,
                       CASE
                         WHEN LEN(d.DigitsNtn) >= 7 THEN N'NTN:'  + d.DigitsNtn
                         ELSE                            N'NAME:' + LOWER(LTRIM(RTRIM(c.Name)))
                       END AS GroupKey
                  FROM Clients c
                  JOIN Digits2 d ON d.Id = c.Id
                 WHERE c.ClientGroupId IS NULL
            )
            UPDATE c
               SET c.ClientGroupId = g.Id
              FROM Clients c
              JOIN Keyed2  k ON k.Id = c.Id
              JOIN ClientGroups g ON g.GroupKey = k.GroupKey
             WHERE c.ClientGroupId IS NULL;

            -- Step 4: backfill POFormats.ClientGroupId from POFormats.ClientId.
            -- A format previously bound to one Client now also points to
            -- that client's group — so the group-aware match path picks it
            -- up automatically. Legacy ClientId is left intact.
            UPDATE pof
               SET pof.ClientGroupId = c.ClientGroupId
              FROM POFormats pof
              JOIN Clients   c ON c.Id = pof.ClientId
             WHERE pof.ClientGroupId IS NULL
               AND c.ClientGroupId IS NOT NULL;

            -- Step 5: write a one-time summary into AuditLogs. Doubles as
            -- the marker that prevents re-runs. Body lists every multi-
            -- company group so the operator can audit at first boot.
            DECLARE @groupCount INT, @clientLinked INT, @poLinked INT;
            SELECT @groupCount   = COUNT(*) FROM ClientGroups;
            SELECT @clientLinked = COUNT(*) FROM Clients   WHERE ClientGroupId IS NOT NULL;
            SELECT @poLinked     = COUNT(*) FROM POFormats WHERE ClientGroupId IS NOT NULL;

            DECLARE @multiNames NVARCHAR(MAX) = (
                SELECT STRING_AGG(g.DisplayName, N'; ')
                  FROM ClientGroups g
                 WHERE (SELECT COUNT(DISTINCT c.CompanyId)
                          FROM Clients c
                         WHERE c.ClientGroupId = g.Id) >= 2
            );

            INSERT INTO AuditLogs (Level, ExceptionType, Message, StackTrace, HttpMethod, RequestPath, StatusCode, [Timestamp])
            VALUES (
                'Info',
                'COMMON_CLIENTS_BACKFILL_V1',
                CONCAT(
                    'Common Clients backfill: created/linked ', @groupCount,
                    ' groups, attached ', @clientLinked, ' clients, ',
                    @poLinked, ' PO formats inherited group linkage.'),
                CASE WHEN @multiNames IS NULL THEN N'No multi-company clients detected yet.'
                     ELSE N'Multi-company groups: ' + @multiNames END,
                'STARTUP', '/seed/clientgroups/backfill', 200, SYSUTCDATETIME());
        END
    ");

        // ── One-time data fix: align seeded ItemType UoMs to FBR HS_UOM ──
        // The v2 seeder labelled six HS codes with UoMs that FBR's published
        // HS_UOM master rejects (error 0099 at validateinvoicedata). Notably
        // "Adhesive Tape" / 3919.1090 → was "Numbers, pieces, units", FBR
        // requires "KG". This block:
        //   1) updates the affected ItemType rows to the correct UoM /
        //      FbrUOMId, but ONLY when the row still carries the old wrong
        //      values — so an operator who already corrected one by hand is
        //      left alone.
        //   2) cascades the correction to InvoiceItem (non-Submitted bills
        //      only) and DeliveryItem (non-Cancelled, not-yet-submitted)
        //      rows that point to those ItemTypes via FK — same boundary
        //      ItemTypeService.PropagateToLinesAsync uses.
        //
        // Gated by an audit-log marker so it runs at most once per database.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM AuditLogs WHERE ExceptionType = 'FBR_HS_UOM_BACKFILL_V1')
        BEGIN
            -- Pairs: (HSCode, OldUOM, NewUOM, NewFbrUOMId). We only rewrite
            -- a row when both the OLD UOM and the HSCode still match the
            -- bad seeder value — operator hand-fixes are preserved.
            DECLARE @fixes TABLE (HSCode NVARCHAR(50), OldUOM NVARCHAR(100), NewUOM NVARCHAR(100), NewFbrUOMId INT);
            INSERT INTO @fixes VALUES
                ('7307.9900', N'Numbers, pieces, units', N'KG',                       13),
                ('7318.1590', N'Numbers, pieces, units', N'KG',                       13),
                ('4009.3130', N'Meter',                  N'Numbers, pieces, units',   69),
                ('7304.9000', N'Meter',                  N'KG',                       13),
                ('3919.1090', N'Numbers, pieces, units', N'KG',                       13),
                ('3506.9110', N'Numbers, pieces, units', N'KG',                       13);

            -- 1) ItemTypes — only rows still on the wrong UoM.
            UPDATE it
               SET it.UOM = f.NewUOM,
                   it.FbrUOMId = f.NewFbrUOMId
              FROM ItemTypes it
              JOIN @fixes    f ON f.HSCode = it.HSCode
             WHERE it.UOM = f.OldUOM;

            -- 2) Cascade to InvoiceItem rows on non-Submitted bills.
            UPDATE ii
               SET ii.UOM = f.NewUOM,
                   ii.FbrUOMId = f.NewFbrUOMId
              FROM InvoiceItems ii
              JOIN Invoices  i ON i.Id = ii.InvoiceId
              JOIN ItemTypes it ON it.Id = ii.ItemTypeId
              JOIN @fixes    f  ON f.HSCode = it.HSCode
             WHERE ISNULL(i.FbrStatus, '') <> 'Submitted'
               AND ii.UOM = f.OldUOM;

            -- 3) Cascade to DeliveryItem rows on live challans (not
            --    cancelled, not on a submitted bill).
            UPDATE di
               SET di.Unit = f.NewUOM
              FROM DeliveryItems di
              JOIN DeliveryChallans dc ON dc.Id = di.DeliveryChallanId
              LEFT JOIN Invoices    i  ON i.Id = dc.InvoiceId
              JOIN ItemTypes        it ON it.Id = di.ItemTypeId
              JOIN @fixes           f  ON f.HSCode = it.HSCode
             WHERE ISNULL(dc.Status, '') <> 'Cancelled'
               AND (i.Id IS NULL OR ISNULL(i.FbrStatus, '') <> 'Submitted')
               AND di.Unit = f.OldUOM;

            -- Marker — its presence prevents re-runs.
            INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp])
            VALUES ('Info', 'FBR_HS_UOM_BACKFILL_V1',
                    'Aligned 6 seeded ItemType HS_UOM mismatches to FBR HS_UOM master and cascaded to live bill/challan lines.',
                    'STARTUP', '/seed/itemtypes/hsuom-backfill', 200, SYSUTCDATETIME());
        END
    ");

        // ── One-time backfill: Common Suppliers grouping ──
        // Mirrors the Common Clients backfill above. Walks every existing
        // Supplier and assigns it to a SupplierGroup based on the same
        // canonical key the runtime EnsureGroupForSupplierAsync uses
        // (NTN-digits ≥ 7 ⇒ "NTN:..."; otherwise "NAME:lower-trimmed").
        // Idempotent via the audit-log marker. Existing per-company supplier
        // rows, controllers and UI are untouched — SupplierGroupId is a
        // nullable additive column.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM AuditLogs WHERE ExceptionType = 'COMMON_SUPPLIERS_BACKFILL_V1')
        BEGIN
            ;WITH Digits(Id, DigitsNtn) AS (
                SELECT s.Id,
                       REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
                         ISNULL(s.NTN, ''),
                         ' ',  ''), '-', ''), '/', ''), '.', ''), '(', ''), ')', ''),
                         ',', ''), ':', ''), '\', ''), '''', ''), '""', ''), '+', ''), CHAR(9), '')
                  FROM Suppliers s
            ),
            Keyed AS (
                SELECT s.Id, s.CompanyId, s.Name, s.NTN, s.CreatedAt,
                       d.DigitsNtn,
                       LOWER(LTRIM(RTRIM(s.Name))) AS NormName,
                       CASE
                         WHEN LEN(d.DigitsNtn) >= 7 THEN N'NTN:'  + d.DigitsNtn
                         ELSE                            N'NAME:' + LOWER(LTRIM(RTRIM(s.Name)))
                       END AS GroupKey
                  FROM Suppliers s
                  JOIN Digits  d ON d.Id = s.Id
            )
            INSERT INTO SupplierGroups (GroupKey, DisplayName, NormalizedNtn, NormalizedName, CreatedAt, UpdatedAt)
            SELECT k.GroupKey,
                   (SELECT TOP 1 k2.Name
                      FROM Keyed k2
                     WHERE k2.GroupKey = k.GroupKey
                     ORDER BY k2.CreatedAt, k2.Id),
                   CASE WHEN LEFT(k.GroupKey, 4) = N'NTN:' THEN SUBSTRING(k.GroupKey, 5, LEN(k.GroupKey)) ELSE NULL END,
                   (SELECT TOP 1 k2.NormName
                      FROM Keyed k2
                     WHERE k2.GroupKey = k.GroupKey
                     ORDER BY k2.CreatedAt, k2.Id),
                   SYSUTCDATETIME(), SYSUTCDATETIME()
              FROM (SELECT DISTINCT GroupKey FROM Keyed) k
             WHERE NOT EXISTS (SELECT 1 FROM SupplierGroups g WHERE g.GroupKey = k.GroupKey);

            ;WITH Digits2(Id, DigitsNtn) AS (
                SELECT s.Id,
                       REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
                         ISNULL(s.NTN, ''),
                         ' ',  ''), '-', ''), '/', ''), '.', ''), '(', ''), ')', ''),
                         ',', ''), ':', ''), '\', ''), '''', ''), '""', ''), '+', ''), CHAR(9), '')
                  FROM Suppliers s
            ),
            Keyed2 AS (
                SELECT s.Id,
                       CASE
                         WHEN LEN(d.DigitsNtn) >= 7 THEN N'NTN:'  + d.DigitsNtn
                         ELSE                            N'NAME:' + LOWER(LTRIM(RTRIM(s.Name)))
                       END AS GroupKey
                  FROM Suppliers s
                  JOIN Digits2 d ON d.Id = s.Id
                 WHERE s.SupplierGroupId IS NULL
            )
            UPDATE s
               SET s.SupplierGroupId = g.Id
              FROM Suppliers s
              JOIN Keyed2  k ON k.Id = s.Id
              JOIN SupplierGroups g ON g.GroupKey = k.GroupKey
             WHERE s.SupplierGroupId IS NULL;

            DECLARE @groupCount2 INT, @supplierLinked INT;
            SELECT @groupCount2  = COUNT(*) FROM SupplierGroups;
            SELECT @supplierLinked = COUNT(*) FROM Suppliers WHERE SupplierGroupId IS NOT NULL;

            DECLARE @multiSupplierNames NVARCHAR(MAX) = (
                SELECT STRING_AGG(g.DisplayName, N'; ')
                  FROM SupplierGroups g
                 WHERE (SELECT COUNT(DISTINCT s.CompanyId)
                          FROM Suppliers s
                         WHERE s.SupplierGroupId = g.Id) >= 2
            );

            INSERT INTO AuditLogs (Level, ExceptionType, Message, StackTrace, HttpMethod, RequestPath, StatusCode, [Timestamp])
            VALUES (
                'Info',
                'COMMON_SUPPLIERS_BACKFILL_V1',
                CONCAT(
                    'Common Suppliers backfill: created/linked ', @groupCount2,
                    ' groups, attached ', @supplierLinked, ' suppliers.'),
                CASE WHEN @multiSupplierNames IS NULL THEN N'No multi-company suppliers detected yet.'
                     ELSE N'Multi-company groups: ' + @multiSupplierNames END,
                'STARTUP', '/seed/suppliergroups/backfill', 200, SYSUTCDATETIME());
        END
    ");

        // ── One-time backfill: narrow InvoiceItemAdjustment scope ──
        // 2026-05-12: the dual-book overlay's scope was narrowed to ONLY
        // carry numerical fields (Quantity / UnitPrice / LineTotal). Item
        // Type, UOM, HS Code, Sale Type, and Description are legitimate
        // bill data that belong on InvoiceItem so the printed bill and the
        // Tax Invoice render them correctly.
        //
        // For any overlay row that still carries the deprecated text
        // fields from the brief 2026-05-11 → 2026-05-12 window: copy them
        // onto the underlying InvoiceItem (operator's intent was to
        // change those fields on the bill), then null them on the overlay.
        // Idempotent — guarded by an audit marker.
        var adjScopeBackfillRan = await db.AuditLogs
            .AnyAsync(a => a.ExceptionType == "INVOICEITEMADJ_SCOPE_NARROW_V1");
        if (!adjScopeBackfillRan)
        {
            db.Database.ExecuteSqlRaw(@"
            -- Copy stale text fields from overlay → InvoiceItem when they diverge.
            UPDATE ii
               SET ii.ItemTypeId   = COALESCE(a.AdjustedItemTypeId,   ii.ItemTypeId),
                   ii.ItemTypeName = COALESCE(a.AdjustedItemTypeName, ii.ItemTypeName),
                   ii.UOM          = COALESCE(a.AdjustedUOM,          ii.UOM),
                   ii.FbrUOMId     = COALESCE(a.AdjustedFbrUOMId,     ii.FbrUOMId),
                   ii.HSCode       = COALESCE(a.AdjustedHSCode,       ii.HSCode),
                   ii.SaleType     = COALESCE(a.AdjustedSaleType,     ii.SaleType),
                   ii.Description  = COALESCE(a.AdjustedDescription,  ii.Description)
              FROM InvoiceItems ii
              JOIN InvoiceItemAdjustments a ON a.InvoiceItemId = ii.Id
             WHERE a.AdjustedItemTypeId   IS NOT NULL
                OR a.AdjustedItemTypeName IS NOT NULL
                OR a.AdjustedUOM          IS NOT NULL
                OR a.AdjustedFbrUOMId     IS NOT NULL
                OR a.AdjustedHSCode       IS NOT NULL
                OR a.AdjustedSaleType     IS NOT NULL
                OR a.AdjustedDescription  IS NOT NULL;

            -- Null the deprecated text columns on every overlay row.
            UPDATE InvoiceItemAdjustments
               SET AdjustedItemTypeId   = NULL,
                   AdjustedItemTypeName = NULL,
                   AdjustedUOM          = NULL,
                   AdjustedFbrUOMId     = NULL,
                   AdjustedHSCode       = NULL,
                   AdjustedSaleType     = NULL,
                   AdjustedDescription  = NULL,
                   UpdatedAt            = SYSUTCDATETIME();

            -- Drop any overlay row that has nothing left after the narrowing
            -- (operator only ever changed item-type fields, no qty/price
            -- adjustment is now stored — the bill row already reflects what
            -- they wanted).
            DELETE FROM InvoiceItemAdjustments
             WHERE AdjustedQuantity  IS NULL
               AND AdjustedUnitPrice IS NULL
               AND AdjustedLineTotal IS NULL;
        ");
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/invoiceitemadj-scope-narrow",
                StatusCode = 200,
                ExceptionType = "INVOICEITEMADJ_SCOPE_NARROW_V1",
                Message = "One-time backfill: copied overlay text fields (item type / UOM / HS code / sale type / description) onto InvoiceItem and nulled them on the overlay; dropped overlay rows that had no remaining numerical divergence.",
            });
            await db.SaveChangesAsync();
        }

        // ── One-time backfill: re-sync stock movements for adjusted bills ──
        // 2026-05-12: the stock-out trigger moved from "emit on FBR submit"
        // to "emit on invoice save" AND the quantity source flipped to use
        // the InvoiceItemAdjustment overlay (FBR-facing qty) when present.
        //
        // Bills that already have overlays saved BEFORE this code shipped
        // either (a) have stock movements with the wrong qty (= bill row's
        // real qty rather than overlay) or (b) have none yet. Re-sync each
        // of them so the dashboard / availability check reflect the
        // adjusted qty consistently with what gets reported to FBR.
        //
        // Non-overlay bills are untouched — their stock movements (if any)
        // came from the legacy FBR-submit path and InvoiceItem.Quantity is
        // already authoritative for those.
        //
        // Idempotent: guarded by an audit marker + the per-bill sync
        // itself deletes-and-rewrites cleanly.
        var stockOverlaySyncRan = await db.AuditLogs
            .AnyAsync(a => a.ExceptionType == "STOCKMOVEMENT_OVERLAY_SYNC_V1");
        if (!stockOverlaySyncRan)
        {
            var adjustedInvoiceIds = await db.InvoiceItemAdjustments
                .Where(a => a.AdjustedQuantity != null)
                .Select(a => a.InvoiceId)
                .Distinct()
                .ToListAsync();
            var failedBillIds = new List<int>();
            if (adjustedInvoiceIds.Count > 0)
            {
                var stockSvc = scope.ServiceProvider.GetRequiredService<MyApp.Api.Services.Interfaces.IStockService>();
                var invoiceRepoSvc = scope.ServiceProvider.GetRequiredService<MyApp.Api.Repositories.Interfaces.IInvoiceRepository>();
                foreach (var invId in adjustedInvoiceIds)
                {
                    var inv = await invoiceRepoSvc.GetByIdAsync(invId);
                    if (inv == null) continue;
                    try
                    {
                        await stockSvc.SyncInvoiceStockMovementsAsync(inv);
                    }
                    catch (Exception ex)
                    {
                        // Don't let one bad row halt the whole backfill —
                        // the marker only gets written if we make it through.
                        failedBillIds.Add(invId);
                        db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
                        {
                            Timestamp = DateTime.UtcNow,
                            Level = "Warning",
                            UserName = "system",
                            HttpMethod = "SEED",
                            RequestPath = "/migrations/stockmovement-overlay-sync",
                            StatusCode = 500,
                            ExceptionType = "STOCKMOVEMENT_OVERLAY_SYNC_V1_WARN",
                            Message = $"Re-sync failed for invoice {invId}: {ex.Message}",
                        });
                    }
                }
            }
            // 2026-05-12 (#10): marker bumps to Warning when any bill failed,
            // so the "show warnings/errors" filter in the AuditLogs page
            // surfaces this run instead of burying it under the per-bill
            // WARN rows. Message lists the failed ids inline for quick
            // triage without needing a second query.
            var anyFailed = failedBillIds.Count > 0;
            db.AuditLogs.Add(new MyApp.Api.Models.AuditLog
            {
                Timestamp = DateTime.UtcNow,
                Level = anyFailed ? "Warning" : "Info",
                UserName = "system",
                HttpMethod = "SEED",
                RequestPath = "/migrations/stockmovement-overlay-sync",
                StatusCode = anyFailed ? 207 : 200, // 207 Multi-Status
                ExceptionType = "STOCKMOVEMENT_OVERLAY_SYNC_V1",
                Message = anyFailed
                    ? $"One-time backfill: re-synced StockMovements for {adjustedInvoiceIds.Count - failedBillIds.Count} of {adjustedInvoiceIds.Count} bill(s). FAILED bill ids: [{string.Join(", ", failedBillIds)}]. See per-bill WARN entries with type STOCKMOVEMENT_OVERLAY_SYNC_V1_WARN for details."
                    : $"One-time backfill: re-synced StockMovements for {adjustedInvoiceIds.Count} bill(s) carrying tax-claim adjustment overlays. Quantity source = AdjustedQuantity (FBR-facing) when present, InvoiceItem.Quantity otherwise.",
            });
            await db.SaveChangesAsync();
        }

        // RBAC: sync PermissionCatalog into the Permissions table and ensure the
        // built-in "Administrator" system role exists and is wired to the seed
        // admin user. Idempotent — runs every start.
        var seedAdminUserId = builder.Configuration.GetValue<int>("AppSettings:SeedAdminUserId", 1);
        await MyApp.Api.Data.RbacSeeder.SeedAsync(db, seedAdminUserId);

        // ── One-time backfill: UserCompanies for existing non-admin users ──
        //
        // We just flipped to fail-closed semantics in CompanyAccessGuard:
        // a non-admin user with zero UserCompanies rows now sees NOTHING.
        // Without this backfill, every existing non-admin user would go dark
        // on the next boot — anyone created before the Tenant Access UI
        // shipped has zero rows.
        //
        // The fix: for every non-admin user with no rows yet, grant access
        // to every IsTenantIsolated=false company at backfill time. That
        // preserves their legacy access exactly. Isolated companies stay
        // restricted (the operator clearly wanted that). After this runs,
        // the rule is uniform: explicit rows = access; no rows = no access.
        //
        // Idempotent via the audit-log marker — runs once per database.
        db.Database.ExecuteSqlRaw(@"
        IF NOT EXISTS (SELECT 1 FROM AuditLogs WHERE ExceptionType = 'RBAC_USERCOMPANIES_BACKFILL_V1')
        BEGIN
            DECLARE @seedAdminId INT = " + seedAdminUserId + @";

            INSERT INTO UserCompanies (UserId, CompanyId, AssignedAt, AssignedByUserId)
            SELECT u.Id, c.Id, SYSUTCDATETIME(), @seedAdminId
              FROM Users u
              CROSS JOIN Companies c
             WHERE u.Id <> @seedAdminId
               AND c.IsTenantIsolated = 0
               AND NOT EXISTS (SELECT 1 FROM UserCompanies x WHERE x.UserId = u.Id);

            DECLARE @userCount INT = (SELECT COUNT(DISTINCT UserId) FROM UserCompanies);
            DECLARE @rowCount  INT = (SELECT COUNT(*) FROM UserCompanies);

            INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp])
            VALUES ('Info', 'RBAC_USERCOMPANIES_BACKFILL_V1',
                    CONCAT('Tenant access backfill: ', @userCount,
                           ' user(s) granted access to ', @rowCount,
                           ' (user, company) pairs. Fail-closed semantics now active.'),
                    'STARTUP', '/seed/usercompanies/backfill', 200, SYSUTCDATETIME());
        END
    ");

        // ── Idempotent backfill: orphaned companies → all Administrator users ──
        //
        // 2026-05-14: CompanyService.CreateAsync did not historically create a
        // UserCompanies row for the creator. Combined with the fail-closed
        // CompanyAccessGuard, that meant any non-seed-admin who created a
        // company was instantly locked out of it: print-template uploads,
        // imports, FBR setup, every companyId-scoped endpoint returned 403.
        //
        // The controller now auto-grants the creator on each new POST
        // /api/companies (see CompaniesController.CreateCompany). This backfill
        // handles companies that were already created before that fix:
        // any company with ZERO UserCompanies rows gets grants for every
        // user currently in the Administrator role.
        //
        // Re-runs every boot (intentionally — newly-orphaned companies after
        // a UserCompanies cleanup will be re-granted on next start). The NOT
        // EXISTS guards make each individual INSERT idempotent.
        db.Database.ExecuteSqlRaw(@"
        DECLARE @adminRoleId INT = (SELECT TOP 1 Id FROM Roles WHERE [Name] = 'Administrator');
        IF @adminRoleId IS NOT NULL
        BEGIN
            INSERT INTO UserCompanies (UserId, CompanyId, AssignedAt, AssignedByUserId)
            SELECT ur.UserId, c.Id, SYSUTCDATETIME(), " + seedAdminUserId + @"
              FROM Companies c
              CROSS JOIN UserRoles ur
             WHERE ur.RoleId = @adminRoleId
               AND NOT EXISTS (SELECT 1 FROM UserCompanies u WHERE u.CompanyId = c.Id)
               AND NOT EXISTS (
                   SELECT 1 FROM UserCompanies x
                    WHERE x.UserId = ur.UserId AND x.CompanyId = c.Id);
        END
    ");

        // ── One-time perm grant: tenantaccess.manage.* → Administrator role ──
        // The new keys are inserted by RbacSeeder (it walks PermissionCatalog),
        // but RolePermissions is empty for them by default. Grant them to the
        // built-in Administrator role on first run so the seed admin doesn't
        // have to click into the role editor before the new screen works.
        // Idempotent via the NOT EXISTS guard.
        db.Database.ExecuteSqlRaw(@"
        DECLARE @adminRoleId INT = (SELECT TOP 1 Id FROM Roles WHERE [Name] = 'Administrator');
        IF @adminRoleId IS NOT NULL
        BEGIN
            DECLARE @viewId   INT = (SELECT Id FROM Permissions WHERE [Key] = 'tenantaccess.manage.view');
            DECLARE @assignId INT = (SELECT Id FROM Permissions WHERE [Key] = 'tenantaccess.manage.assign');
            IF @viewId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminRoleId AND PermissionId = @viewId)
                INSERT INTO RolePermissions (RoleId, PermissionId) VALUES (@adminRoleId, @viewId);
            IF @assignId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminRoleId AND PermissionId = @assignId)
                INSERT INTO RolePermissions (RoleId, PermissionId) VALUES (@adminRoleId, @assignId);
        END
    ");

        // ── 2026-05-14: auto-grant the new printtemplates.manage.sheetpin
        //    permission to the Administrator role so the new Data-sheet
        //    dropdown on the Print Templates page works for admins out of
        //    the box. Idempotent via NOT EXISTS.
        db.Database.ExecuteSqlRaw(@"
        DECLARE @adminRoleId INT = (SELECT TOP 1 Id FROM Roles WHERE [Name] = 'Administrator');
        IF @adminRoleId IS NOT NULL
        BEGIN
            DECLARE @sheetPinId INT = (SELECT Id FROM Permissions WHERE [Key] = 'printtemplates.manage.sheetpin');
            IF @sheetPinId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminRoleId AND PermissionId = @sheetPinId)
                INSERT INTO RolePermissions (RoleId, PermissionId) VALUES (@adminRoleId, @sheetPinId);
        END
    ");

        // ── 2026-05-14: auto-grant the new clients.manage.copy and
        //    suppliers.manage.copy permissions to the Administrator role
        //    (the per-row "Copy to other companies" button on Clients /
        //    Suppliers and the "Add to companies" action on the Common-
        //    Client / Common-Supplier edit dialogs both require this perm).
        //    Idempotent via NOT EXISTS.
        db.Database.ExecuteSqlRaw(@"
        DECLARE @adminRoleId INT = (SELECT TOP 1 Id FROM Roles WHERE [Name] = 'Administrator');
        IF @adminRoleId IS NOT NULL
        BEGIN
            DECLARE @clientCopyId   INT = (SELECT Id FROM Permissions WHERE [Key] = 'clients.manage.copy');
            DECLARE @supplierCopyId INT = (SELECT Id FROM Permissions WHERE [Key] = 'suppliers.manage.copy');
            IF @clientCopyId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminRoleId AND PermissionId = @clientCopyId)
                INSERT INTO RolePermissions (RoleId, PermissionId) VALUES (@adminRoleId, @clientCopyId);
            IF @supplierCopyId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE RoleId = @adminRoleId AND PermissionId = @supplierCopyId)
                INSERT INTO RolePermissions (RoleId, PermissionId) VALUES (@adminRoleId, @supplierCopyId);
        END
    ");

        // ── 2026-06-17: flatten attachment on-disk layout ─────────────────────
        // Earlier builds stored files under {companyId}/{yyyy}/{MM}/. The layout is
        // now flat by folder name (or "Uncategorized") to mirror what the operator
        // sees. Re-home any rows still on the old layout, update their StoragePath,
        // then prune the emptied legacy directories. Idempotent: gated by an
        // AuditLog marker, and each row moves only when its path doesn't already
        // match the target. No-op in prod (no attachments exist yet).
        if (!db.AuditLogs.Any(a => a.ExceptionType == "ATTACHMENT_STORAGE_FLATTEN_V1"))
        {
            try
            {
                var storage = scope.ServiceProvider.GetRequiredService<MyApp.Api.Helpers.AttachmentStorage>();
                var moved = 0;
                foreach (var att in db.Attachments.Include(a => a.Folder).ToList())
                {
                    var targetDir = MyApp.Api.Helpers.AttachmentStorage.DirName(att.Folder?.Name);
                    var targetPath = $"{targetDir}/{att.StoredFileName}";
                    if (string.Equals(att.StoragePath, targetPath, StringComparison.OrdinalIgnoreCase)) continue;

                    var oldAbs = Path.Combine(storage.Root, att.StoragePath.Replace('/', Path.DirectorySeparatorChar));
                    var newAbs = Path.Combine(storage.Root, targetDir, att.StoredFileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(newAbs)!);
                    if (System.IO.File.Exists(oldAbs) && !System.IO.File.Exists(newAbs))
                        System.IO.File.Move(oldAbs, newAbs);
                    att.StoragePath = targetPath;
                    moved++;
                }
                if (moved > 0) db.SaveChanges();

                // Prune now-empty legacy directories (deepest first) under the root.
                if (Directory.Exists(storage.Root))
                {
                    foreach (var dir in Directory.GetDirectories(storage.Root, "*", System.IO.SearchOption.AllDirectories)
                                                 .OrderByDescending(d => d.Length))
                    {
                        try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
                        catch { /* ignore — best-effort cleanup */ }
                    }
                }

                db.Database.ExecuteSqlRaw(
                    "INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp]) " +
                    "VALUES ('Info', 'ATTACHMENT_STORAGE_FLATTEN_V1', {0}, 'STARTUP', '/seed/attachments/flatten', 200, SYSUTCDATETIME())",
                    $"Attachment storage flattened: {moved} file(s) re-homed to the folder-name layout.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Attachment storage flatten backfill failed (non-fatal).");
            }
        }

        // Division RBAC: Attachments now denormalize their linked document's
        // DivisionId (stamped at upload for new rows). Backfill existing rows from
        // the entity each one points at — company-matched join so a corrupt link
        // can never pull a foreign division. Folder-only rows stay NULL. Idempotent
        // via the AuditLog marker.
        if (!db.AuditLogs.Any(a => a.ExceptionType == "ATTACHMENT_DIVISION_BACKFILL_V1"))
        {
            try
            {
                var tables = new (string EntityType, string Table)[]
                {
                ("SalesQuote", "SalesQuotes"),
                ("SalesOrder", "SalesOrders"),
                ("DeliveryChallan", "DeliveryChallans"),
                ("Invoice", "Invoices"),
                ("PurchaseBill", "PurchaseBills"),
                ("GoodsReceipt", "GoodsReceipts"),
                };
                var stamped = 0;
                foreach (var (entityType, table) in tables)
                {
                    stamped += db.Database.ExecuteSqlRaw(
                        $"UPDATE a SET a.DivisionId = d.DivisionId FROM Attachments a " +
                        $"JOIN {table} d ON d.Id = a.EntityId AND d.CompanyId = a.CompanyId " +
                        $"WHERE a.EntityType = {{0}} AND a.DivisionId IS NULL AND d.DivisionId IS NOT NULL",
                        entityType);
                }

                db.Database.ExecuteSqlRaw(
                    "INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp]) " +
                    "VALUES ('Info', 'ATTACHMENT_DIVISION_BACKFILL_V1', {0}, 'STARTUP', '/seed/attachments/division', 200, SYSUTCDATETIME())",
                    $"Attachment DivisionId backfilled from linked documents: {stamped} row(s) stamped.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Attachment division backfill failed (non-fatal).");
            }
        }

        // Division RBAC (Phase 4): StockMovements now denormalize the source
        // document's DivisionId (stamped at record time for new rows). Backfill
        // existing rows from their source Invoice / PurchaseBill / GoodsReceipt —
        // company-matched join, same defensive stance as the attachment backfill.
        // Opening balances and adjustments stay NULL (company-level, policy D1).
        // SourceType ints per StockMovementSourceType: PurchaseBill=1, Invoice=2,
        // GoodsReceipt=4.
        if (!db.AuditLogs.Any(a => a.ExceptionType == "STOCKMOVEMENT_DIVISION_BACKFILL_V1"))
        {
            try
            {
                var sources = new (int SourceType, string Table)[]
                {
                (1, "PurchaseBills"),
                (2, "Invoices"),
                (4, "GoodsReceipts"),
                };
                var stamped = 0;
                foreach (var (sourceType, table) in sources)
                {
                    stamped += db.Database.ExecuteSqlRaw(
                        $"UPDATE m SET m.DivisionId = d.DivisionId FROM StockMovements m " +
                        $"JOIN {table} d ON d.Id = m.SourceId AND d.CompanyId = m.CompanyId " +
                        $"WHERE m.SourceType = {{0}} AND m.DivisionId IS NULL AND d.DivisionId IS NOT NULL",
                        sourceType);
                }

                db.Database.ExecuteSqlRaw(
                    "INSERT INTO AuditLogs (Level, ExceptionType, Message, HttpMethod, RequestPath, StatusCode, [Timestamp]) " +
                    "VALUES ('Info', 'STOCKMOVEMENT_DIVISION_BACKFILL_V1', {0}, 'STARTUP', '/seed/stock/division', 200, SYSUTCDATETIME())",
                    $"StockMovement DivisionId backfilled from source documents: {stamped} row(s) stamped.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "StockMovement division backfill failed (non-fatal).");
            }
        }

        // REMOVED (2026-08-31): the one-time back-fill that added an "Advance from
        // Customers" control account to every existing chart. An advance now posts
        // to the party's own control account (A/R for a client, A/P for a supplier),
        // so that account would be created and never posted to. Charts where the
        // back-fill already ran keep the (inert) row — an account is the operator's
        // to remove, and deleting one from startup code could take a real historical
        // balance with it. See ControlType.CustomerAdvances.
    }

    // Configure the HTTP request pipeline.
    // Audit C-9 (2026-05-13): Swagger/OpenAPI used to render in every
    // environment, leaking the full route map, [HasPermission] keys, and
    // DTO shapes. Gate behind dev OR an explicit opt-in config flag so
    // staging can still expose it when needed.
    var swaggerEnabled = app.Environment.IsDevelopment()
        || app.Configuration.GetValue<bool>("Swagger:Enabled", false);
    if (swaggerEnabled)
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    // Honour X-Forwarded-Proto / X-Forwarded-For from the reverse proxy
    // (Render, MonsterASP, etc.). Audit C-12 (2026-05-13): pre-fix
    // KnownProxies / KnownNetworks were at framework defaults (empty) so
    // behind a TLS-terminating proxy the rate-limit partition key was the
    // proxy's IP instead of the real client — every login attempt shared
    // one bucket = effectively no throttle. Now optionally populated via
    // config so the operator can restrict which proxies can rewrite these
    // headers.
    var fwdOptions = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        // Allow more hops than the default 1 — MonsterASP, Cloudflare etc.
        // can stack proxies before the request reaches us.
        ForwardLimit = app.Configuration.GetValue<int?>("ForwardedHeaders:ForwardLimit") ?? 2,
    };
    var knownProxies = app.Configuration.GetSection("ForwardedHeaders:KnownProxies")
        .Get<string[]>() ?? Array.Empty<string>();
    var knownNetworks = app.Configuration.GetSection("ForwardedHeaders:KnownNetworks")
        .Get<string[]>() ?? Array.Empty<string>();
    if (knownProxies.Length > 0 || knownNetworks.Length > 0)
    {
        fwdOptions.KnownProxies.Clear();
        fwdOptions.KnownNetworks.Clear();
        foreach (var p in knownProxies)
        {
            if (System.Net.IPAddress.TryParse(p, out var ip))
                fwdOptions.KnownProxies.Add(ip);
        }
        foreach (var n in knownNetworks)
        {
            var parts = n.Split('/');
            if (parts.Length == 2
                && System.Net.IPAddress.TryParse(parts[0], out var prefix)
                && int.TryParse(parts[1], out var prefixLen))
            {
                fwdOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(prefix, prefixLen));
            }
        }
    }
    app.UseForwardedHeaders(fwdOptions);

    // HSTS in non-dev — tells browsers to never speak plaintext to this
    // host once they've seen one HTTPS response. Dev keeps using
    // HttpsRedirection only.
    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    // after app = builder.Build()
    app.UseCors("AllowFrontend");

    // Enable request body buffering so the exception middleware can read it
    app.Use(async (ctx, next) => { ctx.Request.EnableBuffering(); await next(); });

    // Correlation ID — must run BEFORE Serilog request logging and the
    // global exception middleware so all subsequent log lines for this
    // request carry the same CorrelationId property. See audit H-4.
    app.UseMiddleware<CorrelationIdMiddleware>();

    // Serilog request logging — one structured log line per request with
    // method, path, status, duration. Cheap and dramatically improves
    // diagnostics. Excluded from health-check / static asset noise via
    // the GetLevel callback below (returns Verbose for those, which is
    // below default minimum so they're filtered out without touching the
    // pipeline cost). Audit-log database writes are still handled by
    // GlobalExceptionMiddleware below — Serilog logs are the operational
    // trail; AuditLog is the business / security trail.
    app.UseSerilogRequestLogging(opts =>
    {
        opts.GetLevel = (ctx, elapsed, ex) =>
        {
            if (ex != null) return LogEventLevel.Error;
            if (ctx.Response.StatusCode >= 500) return LogEventLevel.Error;
            if (ctx.Response.StatusCode >= 400) return LogEventLevel.Warning;
            // Static assets / SPA shell — silence at default min level.
            var path = ctx.Request.Path.Value ?? "";
            if (path.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) return LogEventLevel.Verbose;
            return LogEventLevel.Information;
        };
        opts.EnrichDiagnosticContext = (diag, ctx) =>
        {
            diag.Set("UserName", ctx.User.Identity?.Name ?? "anonymous");
            diag.Set("ClientIp", ctx.Connection.RemoteIpAddress?.ToString() ?? "");
        };
    });

    // Global exception handling — logs to AuditLogs table
    // Performance audit 2026-11-20. API responses went out uncompressed: the
    // host compresses static files but not what the app writes, so the full
    // invoice list went out as 232 KB of plain text.
    //
    // Compress what the API reads back, and only that. GET only, and never the
    // sign-in or agent-token routes: a response that carries a secret is not
    // compressed, which keeps compression-ratio attacks (BREACH) off the table.
    // Static files are left to the host, which already compresses them.
    // ApiCompressionMiddleware, not the framework's UseResponseCompression:
    // measured on the Trader line, that one made every small call ~170 ms slower.
    app.UseWhen(
        ctx => HttpMethods.IsGet(ctx.Request.Method)
            && ctx.Request.Path.StartsWithSegments("/api")
            && !ctx.Request.Path.StartsWithSegments("/api/auth")
            && !ctx.Request.Path.StartsWithSegments("/api/mcp"),
        branch => branch.UseMiddleware<ApiCompressionMiddleware>());

    // The keep-warm ping needs the site's own address; learn it from a request.
    var keepWarmHost = app.Configuration["KeepWarm:Host"];
    app.Use(async (ctx, next) =>
    {
        MyApp.Api.Services.HostedServices.KeepWarmOrigin.Observe(ctx.Request, keepWarmHost);
        await next();
    });

    app.UseMiddleware<GlobalExceptionMiddleware>();

    // Only redirect to HTTPS in production if not behind a reverse proxy (Render handles SSL)
    if (app.Environment.IsDevelopment())
    {
        app.UseHttpsRedirection();
    }

    app.UseRateLimiter();

    app.UseAuthentication();
    app.UseAuthorization();

    // Serve React frontend static files from wwwroot.
    //
    // index.html MUST NOT be cached. Vite fingerprints every bundle
    // (assets/index-<hash>.js) and a deploy replaces the whole assets folder, so a
    // browser holding yesterday's index.html asks for a bundle that no longer
    // exists, gets a 404 and renders nothing at all — the app does not boot, and
    // the operator simply sees no new features. Without an explicit header the
    // response carried only an ETag, which lets a browser reuse it heuristically
    // without ever revalidating.
    //
    // The fingerprinted assets are the opposite case: their names change whenever
    // their contents do, so they can be cached hard and for a long time.
    //
    // Performance audit 2026-11-20: the assets rule matched "/assets" only, but
    // this site serves the app under /admin, so the bundle went out with NO
    // Cache-Control and every load re-asked for it. runtime-env.js keeps its
    // name across deploys, so it is re-checked every time like the shell.
    static bool IsHtmlShell(string? path) =>
        path != null && (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            || path.Equals("runtime-env.js", StringComparison.OrdinalIgnoreCase));
    static bool IsFingerprintedAsset(PathString path) =>
        path.StartsWithSegments("/assets") || path.StartsWithSegments("/admin/assets");

    var noCacheHtml = new StaticFileOptions
    {
        OnPrepareResponse = ctx =>
        {
            var headers = ctx.Context.Response.GetTypedHeaders();
            if (IsHtmlShell(ctx.File.Name))
            {
                headers.CacheControl = new Microsoft.Net.Http.Headers.CacheControlHeaderValue
                {
                    NoCache = true,
                    MustRevalidate = true,
                };
            }
            else if (IsFingerprintedAsset(ctx.Context.Request.Path))
            {
                var cache = new Microsoft.Net.Http.Headers.CacheControlHeaderValue
                {
                    Public = true,
                    MaxAge = TimeSpan.FromDays(365),
                };
                // A fingerprinted file never changes under its name, so the
                // browser need not even revalidate it.
                cache.Extensions.Add(new Microsoft.Net.Http.Headers.NameValueHeaderValue("immutable"));
                headers.CacheControl = cache;
            }
        },
    };

    app.UseDefaultFiles();
    app.UseStaticFiles(noCacheHtml);

    // Serve user-uploaded files (logos, avatars) from persistent data/ folder
    var dataPath = Path.Combine(app.Environment.ContentRootPath, "data");
    Directory.CreateDirectory(dataPath);
    // Attachment bytes live under data/attachments (created up-front so the very
    // first upload doesn't race the directory into existence).
    Directory.CreateDirectory(Path.Combine(dataPath, "attachments"));

    // SECURITY: attachments are tenant-isolated business documents and must NOT be
    // reachable over HTTP at all; downloads go through the authenticated
    // /api/attachments/{id}/download endpoint, which asserts company access.
    // The allowlist below already leaves them unmounted — this stays as a second
    // lock, and as the place the intent is written down.
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/data/attachments", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        await next();
    });

    // PUBLIC FILE ALLOWLIST (2026-08-29).
    //
    // This used to mount the whole data/ tree at /data and 404 one child. That is
    // the wrong way round: every folder anyone later added under data/ was public
    // until somebody remembered to block it, and several already were —
    // data/po-audit/archive-{1..N}.pdf (customer PO documents behind a sequential
    // counter), data/uploads/excel-templates/company_{id}_{Type}.xlsx (the tenant's
    // branded workbook), plus the GUID-named PDFs under po_imports and
    // parser_feedback.
    //
    // Now only the folders that a BROWSER genuinely has to fetch are mounted, each
    // on its own provider. Everything else under data/ is private by default,
    // including anything a future feature drops there.
    //
    // Why these four have to be public: all are rendered with a plain <img src> —
    // company logos and stamps inside print templates, quote line photos on the
    // printed quote, avatars in the shell. An <img> cannot carry an Authorization
    // header, so an authenticated endpoint would simply not load. (Stamps include
    // signature images; the stronger fix is to inline them as data: URIs in the
    // print payload and drop the folder from this list — that is a change to the
    // print pipeline, not to this allowlist.)
    foreach (var publicFolder in new[] { "uploads/logos", "uploads/stamps", "uploads/quoteitems", "images" })
    {
        var abs = Path.Combine(dataPath, publicFolder.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(abs);
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(abs),
            RequestPath = "/data/" + publicFolder,
        });
    }

    app.MapControllers(); // 👈 maps your controllers (like CompaniesController)

    // The ERP SPA lives under /admin (Vite base "/admin/", router basename
    // "/admin"). Deep links like /admin/bills/42 fall back to the app shell.
    // The :nonfile constraint is LOAD-BEARING: without it this endpoint also
    // matches /admin/assets/*.js, and StaticFileMiddleware skips any request
    // that already matched an endpoint — serving HTML for every asset.
    app.MapFallbackToFile("admin/{*path:nonfile}", "admin/index.html", noCacheHtml);

    // Public Customer Portal deep links: /portal/<token> must serve the React app
    // shell, not the marketing landing page. Which file that is depends on the
    // deployment layout — the customer build ships the ERP under wwwroot/admin/
    // with the landing page at the root, while a plain build has the app at the
    // root — so pick whichever shell actually exists. The :nonfile constraint is
    // load-bearing here for the same reason as the /admin fallback above.
    var portalShellRoot = app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot");
    var portalShell = File.Exists(Path.Combine(portalShellRoot, "admin", "index.html"))
        ? "admin/index.html"
        : "index.html";
    app.MapFallbackToFile("portal/{*path:nonfile}", portalShell);

    // Everything else — including "/" — serves the public landing page.
    // Same no-cache rule on the SPA fallback: this is the path a deep link takes,
    // and it serves the very shell that must never be stale.
    app.MapFallbackToFile("index.html", noCacheHtml);

    Log.Information("MyApp.Api starting up — environment={Env}", app.Environment.EnvironmentName);
    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException
                           && ex.GetType().FullName != "Microsoft.EntityFrameworkCore.Design.OperationException")
{
    // HostAbortedException is the OS shutdown signal — not a crash.
    // EF Core's design-time tooling throws OperationException when
    // running migrations; suppressing those keeps `dotnet ef` quiet.
    Log.Fatal(ex, "Host terminated unexpectedly during startup or run");
}
finally
{
    Log.CloseAndFlush();
}
