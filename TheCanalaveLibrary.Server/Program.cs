using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TheCanalaveLibrary.Server;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = RequestBodyLimits.Default);
// No distributed cache is wired. The Aspire AppHost provisions a "cache" container that nothing
// consumes at N=1; the in-process signal buffers would swap their bodies to Valkey only at N>=2 (see
// horizontal-scaling.md §3). Layer 7 ("Redis integration") was dissolved 2026-07-06. When something
// first needs it, add builder.AddRedisDistributedCache("cache") here, with the
// Aspire.StackExchange.Redis.DistributedCaching package.

builder.Services.AddRazorComponents()
    // DetailedErrors is Development-only by contract (logging.md §"Unhandled exceptions"):
    // prod clients get generic circuit errors; the server log carries the detail.
    .AddInteractiveServerComponents(options => options.DetailedErrors = builder.Environment.IsDevelopment())
    // The client sends a page's prerendered persisted state back as the circuit starts, and a page of
    // listings passes SignalR's 32 KB default; the circuit takes what one HTTP body may carry.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = RequestBodyLimits.Default)
    .AddInteractiveWebAssemblyComponents()
    // SerializeAllClaims: the default set is name + role claims only. WASM components also need
    // the custom claims baked in by ApplicationUserClaimsPrincipalFactory (Theme,
    // PrefersAnimatedSprites → ThemeContextProvider sprite resolution client-side).
    .AddAuthenticationStateSerialization(options => options.SerializeAllClaims = true);

builder.Services.AddHttpContextAccessor();

// ProblemDetails envelope for the JSON API surface (WU-ErrorHandling2, 2026-07-30):
// error-handling.md §"The API error envelope". ApiExceptionHandler is the backstop for
// exceptions no endpoint's own EndpointHelpers.ExecuteAsync caught; outside /api/* it answers only
// a bad request, with its bare status, so every other exception still reaches the HTML error page
// UseExceptionHandler falls back to below: the developer's in Development, "/Error" elsewhere.
builder.Services.AddProblemDetails(ApiExceptionHandler.ConfigureProblemDetails);
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
// The binder's refusal (a missing or unbindable parameter, an unreadable body) throws in every
// environment, not only Development's default, so ApiExceptionHandler gives an /api refusal an
// envelope naming what the binder refused, which its body-less 400 does not say.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
// A polymorphic interface sent with no type discriminator (a story tag without its "$type") is a body
// the binder cannot read, but System.Text.Json refuses it with a NotSupportedException the binder lets
// through as a 500; a JsonException it answers 400 like any other unreadable body.
// A body's null where its DTO declares non-nullable, for a member (a story save's "externalLinks": null)
// or an element of a list a DTO holds ("externalLinks": [null]), is refused the same way, rather than
// reaching a service that dereferences it. So is a body that leaves out a non-nullable reference
// parameter of a positional record (a saved tag selection without its "nickname"), which
// System.Text.Json would fill with null. Responses stay unchecked.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.RespectNullableAnnotations = true;
    options.SerializerOptions.RespectRequiredConstructorParameters = true;
    options.SerializerOptions.TypeInfoResolver =
        options.SerializerOptions.TypeInfoResolver!.WithAddedModifier(typeInfo =>
        {
            if (typeInfo.PolymorphismOptions is not null && typeInfo.Type.IsAbstract)
                typeInfo.CreateObject = () => throw new System.Text.Json.JsonException(
                    $"A {typeInfo.Type.Name} needs its type discriminator.");
            foreach (JsonPropertyInfo property in typeInfo.Properties)
            {
                if (!property.PropertyType.IsValueType)
                    property.IsGetNullable = true;
                // An absent nullable or value-typed parameter is filled with a value its DTO allows.
                if (property.AssociatedParameter is { } parameter
                    && (parameter.IsNullable || property.PropertyType.IsValueType))
                    property.IsRequired = false;
            }
            // RespectNullableAnnotations checks members only, never a list's elements.
            NullabilityInfoContext nullability = new();
            JsonPropertyInfo[] lists = typeInfo.Properties.Where(property =>
                property.AttributeProvider is PropertyInfo member && member.PropertyType != typeof(string)
                && typeof(IEnumerable).IsAssignableFrom(member.PropertyType)
                && nullability.Create(member) is { } list
                && (list.ElementType ?? (list.GenericTypeArguments is [var element] ? element : null))
                    is { ReadState: NullabilityState.NotNull, Type.IsValueType: false }).ToArray();
            if (lists.Length > 0)
                typeInfo.OnDeserialized = value =>
                {
                    foreach (JsonPropertyInfo list in lists)
                        if (list.Get!(value) is IEnumerable items && items.Cast<object?>().Contains(null))
                            throw new System.Text.Json.JsonException($"{list.Name} holds a null.");
                };
        });
});

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddScoped<UserDeletionService>();
builder.Services.AddScoped<ExternalLoginRegistrationService>();

// Scoped "who is the current viewer" companion to User — settled WU12. Must be registered before the
// DbContexts below resolve it as a constructor dependency for the content-rating query filter.
builder.Services.AddScoped<IActiveUserContext, ServerActiveUserContext>();
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, EndedSessionCircuitHandler>();

// Telemetry correlation at the circuit dispatch boundary (WU-Observability): logger scope
// (CircuitId/UserId) + canalave.user.id trace tag around every inbound circuit activity.
// See canalave-conventions/logging.md §"Context Scopes".
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, TelemetryCircuitHandler>();

// Error-handling UX seams (WU-ErrorHandling — error-handling.md §"Feedback channels"):
// the transient toast channel (ToastHost in MainLayout is the single subscriber) and the
// device-local localStorage store (DeviceStore). Both scoped per circuit; both also registered
// in the Client host so the components survive the L5 WASM flip unchanged.
builder.Services.AddScoped<IToastService, ToastService>();
builder.Services.AddScoped<DeviceStore>();
// Manual Tree Search gestures (WU40; same pattern as DeviceStore).
builder.Services.AddScoped<ManualTreeStore>();

// --- Database Contexts ---
// Plain AddDbContext, never the Aspire Npgsql package's AddNpgsqlDbContext — settled WU12
// (layer2-services.md "DbContext Registration"). AddNpgsqlDbContext always registers via EF Core's DbContextPool with no
// opt-out, and pooled contexts are built from the root provider — incompatible with ApplicationDbContext
// taking the Scoped IActiveUserContext above as a constructor dependency for the content-rating filter.
string canalaveConnectionString = builder.Configuration.GetConnectionString("canalavedb")!;

builder.Services.AddDbContext<ApplicationDbContext>(options => options
    .UseNpgsql(canalaveConnectionString, npgsql => npgsql.EnableRetryOnFailure())
    .UseSnakeCaseNamingConvention());

// Register the dedicated read-only DbContext for high-performance queries — via a SCOPED factory,
// not AddDbContext. Blazor Server interleaves sibling components' async init on one circuit scope,
// so a circuit-scoped read context instance is hit concurrently the moment two components (layout
// chrome + page dispatcher, or one page's Task.WhenAll loads) query at once → EF throws
// "A second operation was started on this context instance." Read services therefore create a
// short-lived context per method from IDbContextFactory<ReadOnlyApplicationDbContext>.
// ServiceLifetime.Scoped (not the default Singleton) is required so factory-created contexts can
// resolve the Scoped IActiveUserContext ctor dependency for the named query filters — the same
// scoped-deps constraint that ruled out pooling above. AddDbContextFactory also registers the
// context type itself as a scoped service, so request-scoped, non-circuit consumers may still
// inject it directly.
// See layer2-services.md "Read-context concurrency: factory per method".
builder.Services.AddDbContextFactory<ReadOnlyApplicationDbContext>(options => options
    .UseNpgsql(canalaveConnectionString, npgsql => npgsql.EnableRetryOnFailure())
    .UseSnakeCaseNamingConvention()
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking), // Good practice for a read-only context
    ServiceLifetime.Scoped);

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// Data Protection keyring → Postgres (WU-DataProtection): auth cookies + antiforgery tokens
// survive process replacement (the droplet-redeploy logout footgun). SetApplicationName is
// mandatory — without it key isolation derives from the content-root path. Deliberately no
// ProtectKeysWith* (keys unencrypted in our own DB — accepted small-deployment trade-off).
// See security.md "Data Protection Keyring".
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<ApplicationDbContext>()
    .SetApplicationName("TheCanalaveLibrary");

builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
    .AddIdentityCookies();

// Named moderator policy (identity-and-authorization.md §"Role-Based (Moderator) Gating") — the
// edge role gate the mod endpoint groups apply on top of the services' own RequireModerator()
// checks (defense in depth). No FallbackPolicy: the operative posture is default-allow
// with explicit gates (see identity-and-authorization.md §"Authorization Posture: Default-Allow").
builder.Services.AddAuthorization(options =>
    options.AddPolicy(AuthorizationPolicies.RequireModerator, p => p.RequireRole("Moderator", "Admin")));

// Configure ApplicationCookie to handle 401/403 responses for Blazor
builder.Services.ConfigureApplicationCookie(options =>
{
    // Explicit cookie hardening (WU-Security): these match today's framework defaults but are
    // set deliberately so the posture is self-documenting and survives default drift.
    // SameSite stays Lax — no cross-site POST flows exist.
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;

    // A session that a new password has ended goes on until its next stamp check, up to 30 minutes later. In that time
    // it could take the account over on the account pages, so there every request is checked, and the refused one asks
    // to sign in again.
    options.Events.OnValidatePrincipal = async context =>
    {
        HttpContext http = context.HttpContext;
        // Logged out, but the browser dropped the answer that takes the cookie away, or this is a copy of it.
        if (http.RequestServices.GetRequiredService<IMemoryCache>().HasEnded(context.Principal))
        {
            context.RejectPrincipal();
            return;
        }

        bool byItself = IdentityRevalidatingAuthenticationStateProvider.IsSentByAnOpenPageItself(http.Request);
        // Whoever asks compares the stamp. Refused here, a question that was sent just before a new password was set could
        // take away the cookie that this gave the browser. With `used` it renews the session, so there the stamp is checked.
        if (byItself && http.Request.Path == IdentityRevalidatingAuthenticationStateProvider.SessionStampPath) return;

        await SecurityStampValidator.ValidatePrincipalAsync(context);
        // The stamp check renews the session it finds good, see OnCheckSlidingExpiration.
        if (byItself) context.ShouldRenew = false;

        // The page that asks to sign in is a second run of the refused request, under another path.
        PathString path = http.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath ?? http.Request.Path;
        // The passkey options too, or the member's device would keep a passkey that the page then refuses.
        if ((path.StartsWithSegments("/Account/Manage") || path.StartsWithSegments("/Account/PasskeyCreationOptions"))
            && await http.RequestServices.GetRequiredService<SignInManager<User>>()
                .ValidateSecurityStampAsync(context.Principal) is null)
        {
            context.RejectPrincipal();
        }
    };
    // An open page has its browser ask for the session's stamp by itself every half hour, connects again by itself and is
    // drawn anew then: renewed by any of that, the session of a page that nobody uses would never run out.
    options.Events.OnCheckSlidingExpiration = context =>
    {
        if (IdentityRevalidatingAuthenticationStateProvider.IsSentByAnOpenPageItself(context.Request)) context.ShouldRenew = false;
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToLogin = async context =>
    {
        HttpContext http = context.HttpContext;
        HttpRequest request = context.Request;
        if (!HttpMethods.IsPost(request.Method) || !request.Path.StartsWithSegments("/Account/Manage"))
        {
            context.Response.StatusCode = 401;
            return;
        }

        // An account page's form. The status page answers a GET alone, so a bare 401 would be a blank page.
        SignInManager<User> signIn = http.RequestServices.GetRequiredService<SignInManager<User>>();
        string? deleting = request.Query[DeletePersonalData.AccountQuery];
        if (deleting is not null && await signIn.UserManager.FindByIdAsync(deleting) is null)
        {
            // The account's deletion, pressed again after it was done. The browser may have dropped the first answer,
            // and the sign-out with it; a form sent from another site brings no cookie, and signs nobody out.
            if (request.Cookies.ContainsKey(context.Options.Cookie.Name!)) await signIn.SignOutAsync();
            context.Response.Redirect("/Account/AccountDeleted");
            return;
        }

        IdentityRedirectManager.PassOn("Error: That was not done. Please sign in again to manage your account.", http);
        bool isPage = http.GetEndpoint()?.Metadata.GetMetadata<IHttpMethodMetadata>()?
            .HttpMethods.Contains(HttpMethods.Get) is true;
        context.Response.Redirect(SignInLink.Href(isPage ? request.Path.Value! : "/Account/Manage"));
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        context.Response.StatusCode = 403;
        return Task.CompletedTask;
    };
});

// The sign-in pages and sign-out redirect by themselves. A cookie handler's own redirect puts the query's
// ReturnUrl in the Location header as it came, and Kestrel throws on one outside ASCII. Every cookie, since
// sign-out also clears the external sign-in's.
builder.Services.ConfigureAll<CookieAuthenticationOptions>(options =>
    options.Events.OnRedirectToReturnUrl = _ => Task.CompletedTask);

builder.Services.AddIdentityCore<User>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.Stores.SchemaVersion = ApplicationDbContext.IdentitySchemaVersion;

        // Matches the UNIQUE index on normalized_email (IdentityConfigurations) — without this,
        // a duplicate-email registration bypassed UserManager validation and surfaced as a raw
        // DbUpdateException 500 instead of a friendly validation error (fixed 2026-07-18).
        options.User.RequireUniqueEmail = true;

        // UserNameFormatAttribute's characters. Identity's default also takes '@' and '.', so the
        // scaffold's pages could make a member's address the username every public page shows.
        options.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-";

        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredLength = 8;

        // Per-ACCOUNT brute-force defense (WU-Security) — complements the per-IP rate limit on
        // the /Account/* form posts below; the two defend different axes. Login.razor passes
        // lockoutOnFailure: true.
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
    })
    .AddRoles<ApplicationRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddUserStore<CanalaveUserStore>()
    .AddDefaultTokenProviders()
    // Registers CanalaveSignInManager as the SignInManager<User> so CanSignInAsync enforces
    // AccountStatus (Suspended/Banned) at the one choke point every sign-in path
    // (password/passkey/2FA/external) shares — WU38a, security.md "Account-Status Enforcement".
    .AddSignInManager<CanalaveSignInManager>();
// The stamp check makes a session's claims anew.
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.OnRefreshingPrincipal = context =>
{
    context.NewPrincipal!.Identities.First().AddClaim(EndedSessions.IdOf(context.CurrentPrincipal));
    return Task.CompletedTask;
});
builder.Services.AddMemoryCache(); // CanalaveSignInManager.RefreshSignInAsync, SentAgainMiddleware, EndedSessions
builder.Services.AddSingleton<SavedClaims>();
builder.Services.AddSingleton<SignInsMade>();

// Override the default IUserClaimsPrincipalFactory<User> (registered above via AddRoles, TryAddScoped)
// with one that also bakes ShowMatureContent/Theme/PrefersAnimatedSprites into the auth cookie's claims
// at sign-in — settled WU12, see ApplicationUserClaimsPrincipalFactory. Must come AFTER the Identity
// chain above: the last registration for a given service type wins on single-instance resolution.
builder.Services.AddScoped<IUserClaimsPrincipalFactory<User>, ApplicationUserClaimsPrincipalFactory>();

// Email provider switch (WU-Email): "NoOp" (default — RegisterConfirmation.razor's on-page
// confirmation link, gated on `EmailSender is IdentityNoOpEmailSender`) or "Smtp" (real send via
// MailKit against whatever Email:Smtp points at — Mailpit under the Aspire AppHost's env
// injection, the chosen provider's SMTP endpoint in production). Same shape as the
// ImageStorage:Provider switch below.
//
// Two registrations per branch since WU-NotifEmail (2026-07-31): IMailTransport is the general
// outbound-mail seam (Server/Email/) that notification and private-message email use, and IEmailSender<User> is
// Identity's three-method contract adapted onto it. One switch governs both — choosing a
// transactional provider stays a config + DNS change, never a code change.
//
// The Smtp branch also registers the shared outbound email pipeline's drain half: OutboundEmailWorker,
// OutboundEmailFlusher, and one IOutboundEmailComposer per kind (notifications; private messages,
// owner ruling — layer2-services.md §"Outbound email pipeline"; renamed from their notification
// names and moved to Server/Email/ at WU-PrivateMessageEmail, 2026-10-13). Deliberately NOT registered
// on the NoOp branch — an unconfigured host should do no drain work rather than drain into a sink.
// The buffer itself is always registered, because ServerNotificationWriteService and
// ServerMessagingWriteService depend on it unconditionally; on a NoOp host it reports
// IsEnabled = false and discards at enqueue.
string emailProvider = builder.Configuration["Email:Provider"] ?? "NoOp";
bool smtpEmailEnabled = emailProvider.Equals("Smtp", StringComparison.OrdinalIgnoreCase);
builder.Services.AddSingleton(new OutboundEmailBuffer(smtpEmailEnabled));
if (smtpEmailEnabled)
{
    builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection(EmailOptions.SectionName));
    builder.Services.AddSingleton<IMailTransport, SmtpMailTransport>();
    builder.Services.AddSingleton<IEmailSender<User>, SmtpEmailSender>();
    builder.Services.AddScoped<OutboundEmailFlusher>();
    builder.Services.AddScoped<IOutboundEmailComposer, NotificationEmailComposer>();
    builder.Services.AddScoped<IOutboundEmailComposer, PrivateMessageEmailComposer>();
    builder.Services.AddHostedService<OutboundEmailWorker>();
}
else
{
    builder.Services.AddSingleton<IMailTransport, NoOpMailTransport>();
    builder.Services.AddSingleton<IEmailSender<User>, IdentityNoOpEmailSender>();
}
// Unsubscribe-link signing (WU-NotifEmail). Data Protection is already in the container via
// Identity; this only names a purpose over it, so there is no schema, migration, or new package.
// Registered unconditionally: an unsubscribe link mailed before a config change must keep working
// after one, and the endpoints are mapped unconditionally too. One token service per owning feature
// (security.md §"One-click unsubscribe tokens"): notifications, and private messages (owner ruling,
// WU-PrivateMessageEmail).
builder.Services.AddSingleton<UnsubscribeTokenService>();
builder.Services.AddSingleton<MessagingUnsubscribeTokenService>();

// HTTP edge rate limiting (WU-Security) — covers the plain-HTTP surfaces, plus "TagWrites", whose
// services are also reachable over the circuit (so it binds WASM callers only). The policy set: the per-IP window on the /Account/* auth form posts (credential-stuffing damping),
// the one beside it on the requests for passkey options,
// "TagWrites" on /api/tags writes, "Unsubscribe" on the anonymous one-click links, and the
// "ImportParse" / "ExportGenerate" concurrency limiters on work that never commits. User writes
// (comments, uploads, …) are throttled at the service layer instead — they travel over the
// SignalR circuit, which this middleware never sees — and a service-throttled write takes no edge
// policy. Per-IP partitioning only becomes meaningful in production once Phase 7's
// ForwardedHeaders work lands (behind Cloudflare every request shares a handful of proxy IPs).
// See security.md "HTTP Edge Rate Limiting".
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }
        // The body is load-bearing: UseStatusCodePagesWithReExecute re-executes a BODY-LESS error
        // on a GET into the HTML /status-code/{code} page.
        await context.HttpContext.Response.WriteAsync(
            "Too many requests - please slow down and try again shortly.", cancellationToken);
    };

    // Global limiter: tight per-IP window on auth form posts, a wider one of their own on the requests for
    // passkey options; everything else unlimited.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        PathString path = httpContext.Request.Path;
        if (HttpMethods.IsPost(httpContext.Request.Method) && path.StartsWithSegments("/Account"))
        {
            // PasskeySubmit's script sends these, one as the login page opens and one at each prompt, so counted
            // with the forms they would use up the sign-in tries. Each form sent costs up to two, its prompt's and
            // the reopened page's: thirty cover the ten forms and ten openings beside them. Never unlimited,
            // since the request options show whether a typed email has an account with a passkey.
            bool passkeyOptions = path == "/Account/PasskeyRequestOptions" || path == "/Account/PasskeyCreationOptions";
            return RateLimitPartition.GetFixedWindowLimiter(
                $"{(passkeyOptions ? "passkey" : "auth")}:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = passkeyOptions ? 30 : 10,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0, // reject immediately — never delay a brute-forcer politely
                });
        }
        return RateLimitPartition.GetNoLimiter("unlimited");
    });

    options.AddPolicy("TagWrites", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"tagwrites:{httpContext.User.Identity?.Name ?? httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    // "Unsubscribe" (WU-NotifEmail): /unsubscribe/{token} and /unsubscribe/messages/{token}
    // (WU-PrivateMessageEmail) are anonymous, antiforgery-exempt, and do a database write — the only
    // endpoint groups with all three properties at once. One partition per IP across both. The token
    // space is not enumerable (Data-Protection-signed), so this is not the primary defence; it
    // exists so an unauthenticated write path is never unbounded. Partitioned by IP because there
    // is no user identity to partition by, and generous enough that a mail client retrying a
    // one-click POST is never rejected.
    options.AddPolicy("Unsubscribe", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"unsub:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));

    // One body for both concurrency limiters below: ExportGenerate's numbers mirror ImportParse's
    // (owner ruling).
    Action<ConcurrencyLimiterOptions> neverCommitsCap = o =>
    {
        o.PermitLimit = 4;
        o.QueueLimit = 8;
        o.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    };

    // "ImportParse" concurrency limiter (2026-07-18): the three import parse routes
    // run expensive attacker-influenced work (Mammoth DOCX conversion, EPUB decompression +
    // AngleSharp DOM walks, up to 20 MB/file) with no commit-side token bucket — parse-then-discard
    // never reaches IWriteRateLimitService. Selection is by COST, not write-vs-read (current MS
    // rate-limiting guidance; security.md "Write Throttling"). A small server-wide concurrency cap
    // bounds CPU/memory amplification while leaving normal single-user imports untouched.
    options.AddConcurrencyLimiter("ImportParse", neverCommitsCap);

    // "ExportGenerate" concurrency limiter (owner ruling, WU-ThrottleCoverage 2026-10-13): the two
    // export downloads generate a document per request (QuestPDF runs synchronously on the request
    // thread; EPUB/DOCX/HTML writers walk the whole story) and never commit, so the token bucket never
    // sees them — the same cost class as ImportParse.
    // Server-wide and unpartitioned, so it also bounds anonymous exporters (export stays
    // unauthenticated: "export = what you can read").
    options.AddConcurrencyLimiter(ExportEndpoints.RateLimitPolicy, neverCommitsCap);
});

builder.Services.AddScoped<DataSeeder>();

builder.Services.AddScoped<IStoryReadService, ServerStoryReadService>();
builder.Services.AddGatedScoped<IStoryWriteService, ServerStoryWriteService>();
// External-link verification (WU39) — colocated in the Stories cluster.
builder.Services.AddScoped<IExternalVerificationReadService, ServerExternalVerificationReadService>();
builder.Services.AddGatedScoped<IExternalVerificationWriteService, ServerExternalVerificationWriteService>();
// Story export (WU38c) — composes the read services; "export = what you can read".
// QuestPDF's Community license is set in PdfWriter's static ctor (covers app + test paths).
builder.Services.AddScoped<IExportService, ServerExportService>();
// Chapter import (WU38d) — stateless pipeline over the singleton sanitizer.
builder.Services.AddSingleton<IContentImportService, ServerContentImportService>();
// View-count signal buffer (L2, layer2-services.md "Signal Buffering") — the scoped
// recorder merges pings into the singleton buffer; the hosted worker batch-flushes into
// daily_story_stats. TestAppFactory removes the worker (tests flush via ViewCountFlusher).
builder.Services.AddScoped<IViewCountWriteService, ServerViewCountWriteService>();
builder.Services.AddSingleton<ViewCountBuffer>();
builder.Services.AddSingleton<ViewCountFlusher>();
builder.Services.AddHostedService<SignalFlushWorker<ViewCountFlusher>>();
builder.Services.AddScoped<IDiscoveryDefaultsReadService, ServerDiscoveryDefaultsReadService>();
// Self-referential write half (WU-DiscoveryOverrideUI): the /settings override editor. Separate
// service/interface from the anonymous-callable read above — see the interface's doc comment.
builder.Services.AddGatedScoped<IDiscoveryFilterSettingsService, ServerDiscoveryFilterSettingsService>();
// Discovery marts (WU-Marts, layer8-data-marts.md): the scoped rebuilder does the raw-SQL
// staging-swap rebuilds; the hosted worker drives them daily (+ bootstrap when empty).
// TestAppFactory removes the worker (tests rebuild deterministically via the rebuilder).
builder.Services.AddScoped<DiscoveryMartRebuilder>();
builder.Services.AddHostedService<DiscoveryMartWorker>();
// SiteDailyStat worker (layer8-data-marts.md): unlike the marts above, this upserts
// one append-only ground-truth row per completed UTC day (no staging-table swap). TestAppFactory
// removes the hosted worker (tests upsert deterministically via SiteDailyStatAggregator).
builder.Services.AddScoped<SiteDailyStatAggregator>();
builder.Services.AddHostedService<SiteDailyStatWorker>();
builder.Services.AddScoped<ISiteDailyStatReadService, ServerSiteDailyStatReadService>();
// UserStat recalculation worker (layer2-services.md "Recalculation worker"):
// the two scoped recalculators do the raw-SQL drift-correction passes (content counters first,
// then user_stats — owner ruling); the hosted worker drives them daily. TestAppFactory removes
// the worker (tests recalculate deterministically via the recalculators).
builder.Services.AddScoped<ContentCounterRecalculator>();
builder.Services.AddScoped<UserStatRecalculator>();
builder.Services.AddHostedService<UserStatRecalculationWorker>();
builder.Services.AddScoped<ICoOccurrenceReadService, ServerCoOccurrenceReadService>();
builder.Services.AddScoped<ITreeSearchReadService, ServerTreeSearchReadService>();
// Manual Tree Search (WU40): stateless degree-1 pivots over live tables.
builder.Services.AddScoped<IManualTreeSearchReadService, ServerManualTreeSearchReadService>();
// The deploy-time settings the WASM client must honor, read ONCE here (layer5-wasm.md §"Server
// configuration the client needs"; WU-ParityAndRemaining). The server's own consumers below and
// GET /api/client-config (ClientConfigEndpoints) both read this one instance, so the circuit and the
// WASM client cannot disagree — the sprite seam's "one config value is the complete cutover" holds on
// both render phases.
ClientConfigDto clientConfig = new(
    SpriteBaseUrl: builder.Configuration["Sprites:BaseUrl"] ?? ClientConfigDto.DefaultSpriteBaseUrl);
builder.Services.AddSingleton(clientConfig);
// Singleton: OptimisticSpriteReadService is stateless — pure string builder, no host/disk deps.
// SpriteBaseUrl defaults to /sprites/themes (dev wwwroot); override in production for R2/CDN.
builder.Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService(clientConfig.SpriteBaseUrl));
builder.Services.AddScoped<ITagReadService, ServerTagReadService>();
builder.Services.AddGatedScoped<ITagWriteService, ServerTagWriteService>();
// Tag hierarchy roll-up map (WU-ApplyFiltersPurity) — the
// codebase's first cache. Singleton concrete + forwarded interface (same shape as
// IFanonReadService/Write below): the services that write tags and IntegrationTestBase need Invalidate(),
// which is not on the read contract. See layer2-services.md §"Reference-Data Caching".
builder.Services.AddSingleton<ServerTagHierarchyCache>();
builder.Services.AddSingleton<ITagHierarchyReadService>(sp => sp.GetRequiredService<ServerTagHierarchyCache>());
// WU-TagFanon: forwarding-delegate shape (the safer default) — one instance per scope.
builder.Services.AddGatedScoped<IFanonWriteService, ServerFanonWriteService>();
builder.Services.AddScoped<IFanonReadService>(sp => sp.GetRequiredService<IFanonWriteService>());
// WU43 — one concrete class serves both interfaces, but ISavedTagSelectionWriteService is the one
// write interface that does NOT inherit its read interface, so BOTH forward to the concrete
// registration (ServerTagHierarchyCache's shape) rather than read forwarding to write. Either way
// it is one instance per scope (unified 2026-09-20 — Moderation below is the ordinary
// inherited case).
builder.Services.AddGatedScoped<ISavedTagSelectionWriteService, ServerSavedTagSelectionWriteService>();
builder.Services.AddScoped(sp => sp.GetRequiredService<WriteGate>()
    .Wrap<ISavedTagSelectionReadService>(sp.GetRequiredService<ServerSavedTagSelectionWriteService>()));
// WU-CustomLists — same forwarding shape as SavedTagSelections above.
builder.Services.AddGatedScoped<ICustomListWriteService, ServerCustomListWriteService>();
builder.Services.AddScoped<ICustomListReadService>(sp => sp.GetRequiredService<ICustomListWriteService>());
// Server-only write-time probe — checks File.Exists at mod-write time (never at render time).
// Post-MVP: replace with R2SpriteAssetProbe behind this same interface.
builder.Services.AddSingleton<ISpriteAssetProbe, LocalSpriteAssetProbe>();
// Public URL resolution for Open Graph/Twitter meta tags (Seo/, WU-Seo) — singleton, stateless,
// same pattern as OptimisticSpriteReadService above. Site:PublicBaseUrl is the canonical origin
// (never NavigationManager.BaseUri server-side — owner ruling: this app sits behind
// Cloudflare in front of DigitalOcean droplets, and a request-derived base risks leaking an
// internal proxy/droplet host into a crawler-visible og:image). ImageStorage:PublicBaseUrl
// defaults to the site base — today every image is same-origin through the app regardless of
// storage provider (see ImageEndpoints.cs); this setting is the wired-but-unset seam for a future
// direct-R2/CDN image-serving migration. Set both in production.
var sitePublicBaseUrl = builder.Configuration["Site:PublicBaseUrl"] ?? "https://localhost:7248";
var imagePublicBaseUrl = builder.Configuration["ImageStorage:PublicBaseUrl"];
builder.Services.AddSingleton<IPublicUrlProvider>(
    new PublicUrlProvider(sitePublicBaseUrl, imagePublicBaseUrl));
// Per-user write throttle (WU-Security) — the transport-agnostic enforcement point L2 write
// services and ImageUploadProcessor call. Singleton: one token-bucket table for the process,
// same lifetime reasoning as ServerHtmlSanitizationService. See security.md "Write Throttling".
builder.Services.AddSingleton<IWriteRateLimitService, ServerWriteRateLimitService>();
// Shared upload hardening step (sniff + re-encode) both storage impls consume — scoped because
// it reads the scoped IActiveUserContext for the per-user upload throttle.
builder.Services.AddScoped<ImageUploadProcessor>();
// Image storage provider switch (WU-S3Garage): "Local" (default — wwwroot/uploads, static
// files) or "S3" (Garage in dev via the Aspire AppHost's env injection, Cloudflare R2 in prod)
// behind the same frozen IImageStorageService. Read eagerly like the connection string above —
// fine in production/Aspire where env vars exist at boot; the integration-test host always gets
// Local (see TestAppFactory's config-eagerness note). S3 mode also maps the /uploads serving
// route below. Wire-format constraints that keep Garage and R2 interchangeable live in
// S3ImageStorageService.CreateClient.
string imageStorageProvider = builder.Configuration["ImageStorage:Provider"] ?? "Local";
bool useS3ImageStorage = imageStorageProvider.Equals("S3", StringComparison.OrdinalIgnoreCase);
if (useS3ImageStorage)
{
    builder.Services.Configure<S3ImageStorageOptions>(
        builder.Configuration.GetSection(S3ImageStorageOptions.SectionName));
    // One client for the process — AmazonS3Client is thread-safe and holds the connection pool.
    builder.Services.AddSingleton<Amazon.S3.IAmazonS3>(sp => S3ImageStorageService.CreateClient(
        sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<S3ImageStorageOptions>>().Value));
    builder.Services.AddScoped<IImageStorageService, S3ImageStorageService>();
}
else
{
    builder.Services.AddScoped<IImageStorageService, LocalImageStorageService>();
}
// Daily orphan-blob sweep (owner ruling): the backstop for fault residue, never the mechanism of
// erasure — terminal deletion paths delete their blobs inline. First cycle per process is a dry run;
// ImageStorage:OrphanSweep:Enabled is the kill switch. TestAppFactory removes the worker (tests drive
// ImageOrphanSweeper directly).
builder.Services.AddScoped<ImageOrphanSweeper>();
builder.Services.AddHostedService<ImageOrphanSweepWorker>();
// Configuration happens once at construction and Sanitize() is thread-safe thereafter, so this is a
// singleton rather than scoped (see ServerHtmlSanitizationService).
builder.Services.AddSingleton<IHtmlSanitizationService, ServerHtmlSanitizationService>();
// Chapters (WU17/WU26) — L2 read/write services + reading-progress tracker.
builder.Services.AddScoped<IChapterReadService, ServerChapterReadService>();
builder.Services.AddGatedScoped<IChapterWriteService, ServerChapterWriteService>();
builder.Services.AddScoped<IReadingProgressWriteService, ServerReadingProgressWriteService>();
// Manual read-marks (WU45) — durable-direct seam, deliberately separate from the buffered
// progress pipeline above (durable user intent never buffers; discards pending pings on mark).
builder.Services.AddGatedScoped<IChapterReadMarkWriteService, ServerChapterReadMarkWriteService>();
// Reading-progress signal buffer (L2, layer2-services.md "Signal Buffering") — the
// scoped writer above merges pings into this singleton buffer; the hosted worker batch-flushes.
// TestAppFactory removes the worker so integration tests flush deterministically via the flusher.
builder.Services.AddSingleton<ReadingProgressBuffer>();
builder.Services.AddSingleton<ReadingProgressFlusher>();
builder.Services.AddHostedService<SignalFlushWorker<ReadingProgressFlusher>>();
// User-activity signal buffer (WU-SiteDailyStat, L2, layer2-services.md "Signal
// Buffering") — authenticated-only pings feed User.LastActiveUtc, sourcing the SiteDailyStat worker's
// active_users + the profile "last seen" display. TestAppFactory removes the worker (tests flush
// deterministically via UserActivityFlusher).
builder.Services.AddScoped<IUserActivityWriteService, ServerUserActivityWriteService>();
builder.Services.AddSingleton<UserActivityBuffer>();
builder.Services.AddSingleton<UserActivityFlusher>();
builder.Services.AddHostedService<SignalFlushWorker<UserActivityFlusher>>();
// WU-AccountEnforcement: live per-navigation account-status read (AccountStatusBanner) —
// display-only, deliberately not claim-based. See identity-and-authorization.md §"Account Status
// Is Display-Only, Read Live".
builder.Services.AddScoped<IAccountStatusReadService, ServerAccountStatusReadService>();
// Comments (WU19) — L2 read/write services.
builder.Services.AddScoped<ICommentReadService, ServerCommentReadService>();
builder.Services.AddGatedScoped<ICommentWriteService, ServerCommentWriteService>();
// Recommendations (WU29) — L2 read/write services.
builder.Services.AddScoped<IRecommendationReadService, ServerRecommendationReadService>();
builder.Services.AddGatedScoped<IRecommendationWriteService, ServerRecommendationWriteService>();
// Following/Vouches (WU21) — L2 read/write services.
builder.Services.AddScoped<IFollowingReadService, ServerFollowingReadService>();
builder.Services.AddGatedScoped<IFollowingWriteService, ServerFollowingWriteService>();
// UserStoryInteractions (WU15) — L2 read/write services.
builder.Services.AddScoped<IUserStoryInteractionReadService, ServerUserStoryInteractionReadService>();
builder.Services.AddGatedScoped<IUserStoryInteractionWriteService, ServerUserStoryInteractionWriteService>();
// Blog Posts (WU31/WU32) — L2 read/write services. Profile blog posts shipped
// WU31; GroupBlogPost create/view added WU32.
// Read binds to the read impl (2026-07-18 — previously bound to the derived write class,
// handing read-only consumers the full write impl and minting two write instances per scope).
builder.Services.AddScoped<IBlogPostReadService, ServerBlogPostReadService>();
builder.Services.AddGatedScoped<IBlogPostWriteService, ServerBlogPostWriteService>();
// Polls (WU-Polls) — L2 read/write services + the edit-notification sweep
// (30-min quiet-period batch; owner ruling, settled 2026-07-12).
// TestAppFactory removes the timer worker (tests drive PollEditNotificationSweeper directly).
builder.Services.AddScoped<IPollReadService, ServerPollReadService>();
builder.Services.AddGatedScoped<IPollWriteService, ServerPollWriteService>();
builder.Services.AddScoped<PollEditNotificationSweeper>();
builder.Services.AddHostedService<PollEditNotificationWorker>();
// Groups (WU32) — L2 read/write services.
builder.Services.AddScoped<IGroupReadService, ServerGroupReadService>();
builder.Services.AddGatedScoped<IGroupWriteService, ServerGroupWriteService>();
// Series (WU41) — L2 read/write services.
builder.Services.AddGatedScoped<ISeriesWriteService, ServerSeriesWriteService>();
builder.Services.AddScoped<ISeriesReadService>(sp => sp.GetRequiredService<ISeriesWriteService>());
// Story Lineage (WU42) — L2 read/write services (formerly "Story Relationships").
builder.Services.AddGatedScoped<IStoryLineageWriteService, ServerStoryLineageWriteService>();
builder.Services.AddScoped<IStoryLineageReadService>(sp => sp.GetRequiredService<IStoryLineageWriteService>());
// Story Acknowledgments (WU-StatBadgeProducers) — L2 read/write services.
builder.Services.AddGatedScoped<IStoryAcknowledgmentWriteService, ServerStoryAcknowledgmentWriteService>();
builder.Services.AddScoped<IStoryAcknowledgmentReadService>(sp => sp.GetRequiredService<IStoryAcknowledgmentWriteService>());
// Story Arcs (WU45) — L2 read/write services.
builder.Services.AddGatedScoped<IStoryArcWriteService, ServerStoryArcWriteService>();
builder.Services.AddScoped<IStoryArcReadService>(sp => sp.GetRequiredService<IStoryArcWriteService>());
// Site settings (WU-Spotlight) — cross-cutting mod-editable runtime knobs (layer2-services.md
// "Site Settings"). First consumer: the spotlight tuning values.
builder.Services.AddScoped<ISiteSettingsReadService, ServerSiteSettingsReadService>();
builder.Services.AddGatedScoped<ISiteSettingsWriteService, ServerSiteSettingsWriteService>();
// Community Spotlight (WU-Spotlight) — L2 read/write + the grant seam
// (mods grant now; the deferred donation pipeline becomes a second allocator caller).
// TestAppFactory removes the go-live worker (tests drive SpotlightGoLiveSweeper directly).
builder.Services.AddScoped<ISpotlightReadService, ServerSpotlightReadService>();
builder.Services.AddGatedScoped<ISpotlightWriteService, ServerSpotlightWriteService>();
builder.Services.AddGatedScoped<ISpotlightSlotAllocator, ServerSpotlightSlotAllocator>();
builder.Services.AddScoped<SpotlightGoLiveSweeper>();
// Server-only: the author story delete returns an unstarted booking's slot (owner ruling,
// WU-AuthorStoryDelete). Not on ISpotlightWriteService, which is WASM-registered.
builder.Services.AddScoped<SpotlightPlacementRelease>();
builder.Services.AddHostedService<SpotlightGoLiveWorker>();
// Notifications (WU22) — L2 read/write services. Which events notify, through
// which semantic methods, and which write services fire them: layer2-services.md §"Notification
// Generation". One class serves the reader-facing pair and the server-only producer, so it is
// registered once and all three forward to it.
builder.Services.AddGatedScoped<INotificationWriteService, ServerNotificationWriteService>();
builder.Services.AddScoped<INotificationReadService>(sp => sp.GetRequiredService<INotificationWriteService>());
// Ungated: no component calls the producer, and its callers are gated writes or background sweeps.
builder.Services.AddScoped<INotificationProducer>(sp => sp.GetRequiredService<ServerNotificationWriteService>());
// Notification cleanup — daily prune of read notifications older than 60 days.
// TestAppFactory removes the worker (tests drive NotificationCleanupSweeper directly).
builder.Services.AddScoped<NotificationCleanupSweeper>();
builder.Services.AddHostedService<NotificationCleanupWorker>();
// Kept create answers (CreateOnceMiddleware) — hourly prune of those a day old.
builder.Services.AddHostedService<CreateAnswerCleanupWorker>();
// Messaging (WU35) — L2 read/write services. Stateless permanently: SignalR push is
// ruled out, not deferred (cross-cutting.md §"Stateless, permanently").
// No Notification rows for PMs — messaging has its own LastReadTimestamp watermark bookkeeping.
// See cross-cutting.md "Private Messaging Architecture" and layer2-services.md "AllowPrivateMessages Gate".
builder.Services.AddScoped<IMessagingReadService, ServerMessagingReadService>();
builder.Services.AddGatedScoped<IMessagingWriteService, ServerMessagingWriteService>();
// Moderation (WU34). The /mod/* pages are InteractiveAuto like every page (server
// prerender, then the Client* twins over HTTP on WASM). One concrete class serves three interfaces —
// the mod read/write pair and the member-facing IReportSubmissionService split out by owner ruling —
// so the class is registered once and all three forward to it (layer2-services.md §"Registering an
// inherited pair", the SavedTagSelection shape).
builder.Services.AddGatedScoped<IModerationWriteService, ServerModerationWriteService>();
builder.Services.AddScoped<IModerationReadService>(sp => sp.GetRequiredService<IModerationWriteService>());
builder.Services.AddScoped(sp => sp.GetRequiredService<WriteGate>()
    .Wrap<IReportSubmissionService>(sp.GetRequiredService<ServerModerationWriteService>()));
// Profiles + Theme Selection (WU30) — L2 services.
// IUserSettingsService: self-edit exception (spec §3.5) — no userId param; resolves from IActiveUserContext.
// IUserProfileReadService: public display (includePrivate bool, not a source switch).
// IThemeReadService: Sprites cluster (Sprite & Theme System owns Theme entity).
builder.Services.AddGatedScoped<IUserSettingsService, ServerUserSettingsService>();
// ContentGate cluster (WU-AccessGate) — reveal management for /settings.
builder.Services.AddGatedScoped<IContentRevealService, ServerContentRevealService>();
// The signed-in reveal's recorder (the owner ruling's Reveal throttle). Server-only by design: the
// reveal is a full-document form POST, never a circuit or WASM call — do not register it in the Client.
builder.Services.AddScoped<ContentRevealRecorder>();
builder.Services.AddScoped<IUserProfileReadService, ServerUserProfileReadService>();
builder.Services.AddScoped<IThemeReadService, ServerThemeReadService>();
// Badges (WU36) — L2 services. Synchronous inline award-checks; curation UI.
// Write service inherits read (CQRS-lite). Forwarding delegate ensures one instance per scope
// when either interface is injected.
builder.Services.AddGatedScoped<IBadgeWriteService, ServerBadgeWriteService>();
builder.Services.AddScoped<IBadgeReadService>(sp => sp.GetRequiredService<IBadgeWriteService>());

WebApplication app = builder.Build();

if (app.Environment.IsDevelopment())
{
    using (var scope = app.Services.CreateScope())
    {
        var seeder = scope.ServiceProvider.GetRequiredService<DataSeeder>();
        try
        {
            await seeder.SeedDevelopmentDataAsync();
        }
        catch (Exception ex)
        {
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
            logger.LogError(ex, "An error occurred during development data seeding.");
        }
    }
}
/*
// Run production admin seeder (safe to run in all environments)
try
{
    await ProductionSeeder.SeedProductionAdminAsync(app.Services);
}
catch (Exception ex)
{
    var logger = app.Services.GetRequiredService<ILogger<Program>>();
    logger.LogCritical(ex, "Failed to seed production admin account.");
}

// --- END: Seeding Logic ---
*/

if (app.Environment.IsDevelopment())
{
    // The DI-registered IExceptionHandler set runs first: ApiExceptionHandler answers /api/* failures
    // with the JSON envelope (needed for local dev/testing against the API surface) and a bad request
    // anywhere with its bare status. Any other exception is thrown again under a developer exception
    // page added here. With no fallback, ExceptionHandlerMiddleware answers a page's request with the
    // ProblemDetails JSON. A fallback that only throws would reach the page WebApplication already
    // adds, but the middleware logs a failed fallback as well, so one fault writes several Error lines.
    IApplicationBuilder declined = ((IApplicationBuilder)app).New();
    declined.UseDeveloperExceptionPage();
    declined.Run(context => Task.FromException(context.Features.Get<IExceptionHandlerFeature>()!.Error));
    app.UseExceptionHandler(new ExceptionHandlerOptions
    {
        ExceptionHandler = declined.Build(),
        SuppressDiagnosticsCallback = _ => true, // that page logs the exception itself
    });
    app.UseWebAssemblyDebugging();
    app.UseMigrationsEndPoint();
    app.MapDevDiagnosticsEndpoints();
}
else
{
    // Same DI-registered IExceptionHandler set runs first here too (ExceptionHandlerMiddleware
    // always consults it regardless of which overload configured the instance) — ApiExceptionHandler
    // answers /api/* failures with the JSON envelope and a bad request anywhere with its bare
    // status; every other exception falls back to the HTML "/Error" page (Error.razor).
    // error-handling.md §"The API error envelope".
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.MapDefaultEndpoints();

// Status-code re-execute by CODE (WU-AccessGate Phase 1): 404 → styled not-found; 401/403 →
// the SignInRequired experience (Server/ContentGate/StatusCodePage.razor). Formerly a fixed
// "/not-found" target — and formerly ineffective for auth: see the explicit auth placement below.
app.UseStatusCodePagesWithReExecute("/status-code/{0}", createScopeForStatusCodePages: true);

// GET/HEAD ONLY: re-execution preserves the original HTTP method, and a POST re-executed into a
// Razor-component endpoint trips component antiforgery validation — turning e.g. a 403 policy
// rejection into a 400 (caught by ModerationEndpointsTests). Opt non-document requests out via
// the feature flag rather than branching the pipeline with UseWhen — a UseWhen branch breaks the
// re-execute's endpoint re-routing (re-executed paths dead-ended in 404).
app.Use((ctx, next) =>
{
    if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
        && ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } statusPages)
    {
        statusPages.Enabled = false;
    }
    return next(ctx);
});

// An /api refusal nothing wrote a body for (no such route, a method or Content-Type it does not take,
// a sign-in or role the request lacks) gets the JSON envelope on every method; the re-execute above
// skips a response that has a body. The export downloads are left to it: a browser follows their
// links, so their 404 is the HTML page.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api")
        && context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
            != ExportEndpoints.RateLimitPolicy,
    api => api.UseStatusCodePages(context =>
        Results.Problem(statusCode: context.HttpContext.Response.StatusCode).ExecuteAsync(context.HttpContext)));

app.UseHttpsRedirection();

// Security headers + per-request CSP nonce on every response (WU-Security). CSP is enforced
// outside Development, Report-Only in Development — see security.md "Response Headers & CSP".
app.UseMiddleware<SecurityHeadersMiddleware>();

// Verified-crawler detection (Pattern B serving, WU-AccessGate). Inert until
// Seo:TrustVerifiedBots is enabled — gated on the Cloudflare
// trust boundary (see the middleware's doc comment).
app.UseMiddleware<VerifiedBotMiddleware>();

// Canonical-slug 301: /story/{id}/{stale-slug} → the canonical slug, before any
// rendering. Full-document GET/HEAD only; see SeoEndpoints.UseCanonicalStorySlugRedirect.
app.UseCanonicalStorySlugRedirect();

// This must come before MapRazorComponents
app.UseStaticFiles();

// After routing, so the endpoint's declared body ceiling is known; before anything reads a body.
app.UseBodyLimitRefusal();

// Before UseAuthentication: see its summary.
app.UseMiddleware<SentAgainMiddleware>();

// EXPLICIT placement (WU-AccessGate Phase 1): when these aren't called explicitly,
// WebApplication auto-inserts UseAuthentication/UseAuthorization immediately after routing —
// BEFORE every user-registered middleware, including UseStatusCodePagesWithReExecute above. The
// cookie handler's body-less 401/403 (OnRedirectToLogin/OnRedirectToAccessDenied overrides) then
// reached the browser as a blank page (~30 [Authorize] routes; observed live
// 2026-07-01). Registering them HERE puts the status-code re-execute around authorization, so
// those responses render the styled sign-in-required page instead. Order constraints honored:
// after routing (auto, front of pipeline), before UseAntiforgery (consumes auth state) and
// before endpoint mapping.
app.UseAuthentication();
app.UseRenewedSignIns();
app.UseAuthorization();

// After UseStaticFiles (assets exempt), before UseAntiforgery.
app.UseRateLimiter();
app.UseMiddleware<CreateOnceMiddleware>(); // where: see its summary
app.UseAntiforgery();
app.MapStaticAssets();

app.MapRazorComponents<App>()
    // Keeps the WebSocket-compression frame-ancestors setting consistent with the
    // SecurityHeadersMiddleware's frame-ancestors 'none' / X-Frame-Options DENY (security.md).
    .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = "'none'")
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(
        typeof(TheCanalaveLibrary.Client.WasmClientAssemblyIdentifier).Assembly,
        typeof(TheCanalaveLibrary.SharedUI.SharedUIAssemblyIdentifier).Assembly
    );

app.MapAdditionalIdentityEndpoints();

// Mature-content consent endpoints (WU-AccessGate).
app.MapContentGateEndpoints();
// GET /api/client-config — anonymous; the WASM host reads it once at boot (ClientConfigEndpoints).
app.MapClientConfigEndpoints();

// One-click unsubscribe for notification email (WU-NotifEmail). Mapped unconditionally, unlike the
// worker: a link mailed while Email:Provider was "Smtp" must keep working on a host that has since
// been reconfigured, and the routes only ever turn a setting off.
app.MapNotificationEmailEndpoints();

// One-click unsubscribe for private-message email (owner ruling, WU-PrivateMessageEmail):
// /unsubscribe/messages/{token}. Unconditional for the same reason; the two-segment route never
// collides with the notification group's one-segment /unsubscribe/{token}.
app.MapMessagingEmailEndpoints();

// Site-level crawlability: robots.txt + sitemap.xml.
app.MapSeoEndpoints();

app.MapStoryEndpoints();
app.MapExternalVerificationEndpoints();
app.MapTagEndpoints();
app.MapFanonEndpoints();
app.MapExportEndpoints();
app.MapStoryArcEndpoints();
app.MapStoryLineageEndpoints();
app.MapStoryAcknowledgmentEndpoints();
app.MapViewCountEndpoints();
app.MapSeriesEndpoints();
app.MapChapterEndpoints();
app.MapChapterReadMarkEndpoints();
app.MapReadingProgressEndpoints();
app.MapCommentEndpoints();
app.MapUserStoryInteractionEndpoints();
app.MapSavedTagSelectionEndpoints();
app.MapCustomListEndpoints();
app.MapFollowingEndpoints();
app.MapUserProfileEndpoints();
app.MapUserSettingsEndpoints();
app.MapThemeEndpoints();
app.MapRecommendationEndpoints();
app.MapBlogPostEndpoints();
app.MapPollEndpoints();
app.MapNotificationEndpoints();
app.MapManualTreeSearchEndpoints();
app.MapTreeSearchEndpoints();
app.MapDiscoveryDefaultsEndpoints();
app.MapCoOccurrenceEndpoints();
app.MapGroupEndpoints();
app.MapModerationEndpoints();
app.MapSiteDailyStatEndpoints();
app.MapMessagingEndpoints();
app.MapSpotlightEndpoints();
app.MapSpotlightSlotAllocatorEndpoints();
app.MapSiteSettingsEndpoints();
app.MapBadgeEndpoints();
app.MapContentImportEndpoints();
app.MapUserActivityEndpoints();
app.MapAccountStatusEndpoints();

// S3 mode only: stored /uploads/… URLs resolve from the bucket instead of wwwroot. Local mode
// must NOT map this — without a configured IAmazonS3 the handler can't resolve, and static
// files already serve those paths.
if (useS3ImageStorage)
{
    app.MapImageServingEndpoints();
}

app.Run();

// Top-level statements generate an internal `Program` class by default — making it `public partial`
// is the standard ASP.NET Core pattern that lets `WebApplicationFactory<Program>` (a different
// assembly, TheCanalaveLibrary.Tests.Integration) reference this type. See testing.md.
public partial class Program;