# Layer 5 — WASM Enablement

API endpoints, client-side service implementations, serialized auth state, render-mode topology.
This is a body-swap behind stable interfaces — DTO shapes, service method signatures, and
component props don't change. Only the method bodies behind the interfaces change.

Reference implementation: `Server/Tags/TagEndpoints.cs`, `Client/Tags/ClientTag{Read,Write}Service.cs`.

## Render-Mode Strategy

- **Render mode is global `InteractiveAuto`** (`.claude/rules/cross-cutting/product.md`). No
  long-lived mixed-mode state: islands degrade UX (inert layout chrome, full-reload navigation),
  deliver nothing users need early, and each one is a standing forgotten-attribute circuit-crash
  hazard (§"The Island Recipe").
- Pages carry no `@rendermode` of their own in the resting state — they ride the global
  `InteractiveAuto` mode (SKILL.md axiom 8: render mode is set once, on `<Routes>`/`<HeadOutlet>` in `App.razor`).

## How `InteractiveAuto` Works

- First visit: interactive via a **server circuit** while the WASM bundle downloads in the
  background. Subsequent visits (runtime cached): **WebAssembly**. After a deploy invalidates
  the cached bundle, users are back on the circuit path until re-download completes.
- The decision input is **client cache state, not code availability**. Auto never checks whether
  a service has a client registration — a component that injects an unregistered service during
  a WASM pass throws an unhandled DI exception in the browser. There is no server fallback.
  Auto is a delivery/latency optimization, not graceful degradation.
- Consequence: **both execution paths are live in production permanently** — server impls serve
  the circuit pass AND back the endpoints; client impls serve the WASM pass. The body-swap axiom
  is the production shape, not a migration convenience.
- Auto prefers to match the interactive runtime already active on the page, so one page never
  loads both runtimes — one more reason a half-converted site misbehaves rather than blends.

## API Endpoint Organization

**One endpoints class + one route group per *interface*, not per cluster.** A cluster folder with
a read/write pair (`IFooReadService`/`IFooWriteService`) gets ONE `FooEndpoints.cs` mapping both;
a cluster with several independent interfaces (e.g. Stories: `IStoryReadService`/
`IStoryWriteService`, `IStoryArcReadService`/`IStoryArcWriteService`,
`IStoryLineageReadService`/`IStoryLineageWriteService`) gets one endpoints class **per interface
pair**, all colocated in the same cluster folder. This is the one hard correctness contract of the
layer: the client impl hardcodes the route as a string literal, so endpoint and client path must
agree character-for-character — there is no compile-time check tying them together.

Path = `/api/{kebab-plural-entity}`, matching the *entity* the interface is about, not the
interface name verbatim (`IGroupReadService` → `/api/groups`; `IStoryArcRead/WriteService` →
`/api/story-arcs`).

Minimal-API endpoints in a feature-cluster extension class —
`Server/{Cluster}/{Feature}Endpoints.cs`, colocated with the server service impl it wraps
(SKILL.md "Code Organization"; never a flat `Server/Endpoints/` folder). The pattern is
`Server/Tags/TagEndpoints.cs`, mapped in `Program.cs`.

- **Endpoints are thin pass-throughs.** No business logic, no auth logic — the service is the
  single enforcement point (the shared `RequireUserId()`/`RequireModerator()` guards, ownership
  checks). The endpoint's only added job is the exception→status translation below.
- **Read endpoints:** public where the page is public; return the same DTOs the service returns.
- **Nullable-returning methods (`Task<T?>`) produce an EMPTY 200 body when null — the client
  must tolerate it.** Every client deserialization of a nullable return goes through
  `ClientHttpHelpers.GetNullableFromJsonAsync<T>` (reads),
  `ClientHttpHelpers.GetTranslatedNullableFromJsonAsync<T>` (gated edit reads, failing
  through `ThrowIfReadFailedAsync`) or
  `ClientHttpHelpers.ReadNullableFromJsonAsync<T>` (write responses), which map empty → null; their
  doc comments hold why. Server side keeps `Results.Ok`/`Results.Json` (they behave identically);
  non-nullable returns keep plain `GetFromJsonAsync`, gated ones too: an expired session's 401 is
  `ServerFaultHandler`'s.
- **Write endpoints:** return the service's return value as-is. A `string?` return crosses as a
  raw JSON string/`null` body — do NOT mint a wrapper DTO (Layer 5 never changes contracts).
- **Buffered-signal ping endpoints ("fast and dumb"):** the endpoint calls the same
  `IXService` method as everywhere else — its server body is already an in-process buffer merge
  (no `DbContext`); return `202 Accepted`. See `layer2-services.md` §"Signal Buffering".
- **Cookie auth returns 401/403, not 302 redirects** — configured in `Program.cs`
  (`ConfigureApplicationCookie` `OnRedirectToLogin`/`OnRedirectToAccessDenied`); required so
  WASM API calls fail cleanly. The one exception is no API call: an account page's form (a POST under
  `/Account/Manage`) is sent on to the sign-in page, since a bare 401 to a form is a blank page.
- **Read auth is a per-endpoint judgment call, not mechanical.** Public iff the page(s) consuming
  the read are public (mirror the existing page's `[Authorize]`/anonymous status); otherwise
  `RequireAuthorization()`. A read of the viewer's own state that a public page makes only when signed
  in is gated too (`FollowingEndpoints`): public, it tells a tab whose session has ended that the state
  is gone. **A write whose service enforces a token bucket takes no
  `RequireRateLimiting(...)`**: the service bucket already covers both transports, and an edge
  policy would limit WASM callers twice. Edge policies are for
  plain-HTTP surfaces (the `/Account` windows, `Unsubscribe`, the `ImportParse` / `ExportGenerate`
  concurrency limiters), with one standing exception: `TagWrites`, on the moderator tag API and
  Fanon's author half. Both are also reachable over the circuit, so it binds WASM callers only
  (`security.md` §"Unthrottled write surfaces", moderator/admin-gated row; §"HTTP Edge Rate
  Limiting").
- **`CancellationToken` parameters are dropped at the client boundary.** Where a read method takes
  a `CancellationToken ct = default` for internal query cancellation, endpoints may bind ASP.NET's
  own request-aborted token to the service call; the client impl simply never threads one through —
  `HttpClient` has its own cancellation path via `CancellationToken` overloads on
  `PostAsJsonAsync`/`GetFromJsonAsync` if a caller needs it later, but nothing plumbs the *service
  interface's* token across HTTP.

### Reads with non-scalar parameters: POST instead of GET

`MapGet` query binding only handles scalars, enums, and repeated-key arrays (`ITagReadService`'s
`type`/`term`/`ids`). Any read method taking a request/filter object (e.g.
`IStoryReadService.GetListingsAsync(StoryFilterDto, ...)`) is **not** GET-bindable.
Trigger: any parameter beyond scalar/enum/`int[]`/`IReadOnlyCollection<int>`.

Reads that take a request/filter object are POST, body-bound — never contorted into query-string
binding just to keep the HTTP verb "correct." The operation is still read-only. The client mirrors
with `PostAsJsonAsync`; the pattern is `StoryEndpoints`' `/query` and
`ClientStoryReadService.GetListingsAsync`.

**Which translator a read uses** is decided by what its endpoint can answer, not by GET vs POST:
- **The server impl can throw a feature validation exception** (a typed 400 whose message the user
  must read), so the endpoint is wrapped in `EndpointHelpers.ExecuteAsync`: the client reuses
  `ClientHttpHelpers.ThrowIfWriteFailedAsync` with that family's factory, so the exception type and
  its error list survive the hop.
- **The endpoint is wrapped but throws only BCL guard exceptions** (an `ArgumentException`):
  `ThrowIfReadFailedAsync`, whose 400 arm surfaces the detail as an
  `InvalidOperationException` (§"The Error-Translation Contract").
- **The endpoint is a plain pass-through that never answers a typed 400**:
  `EnsureSuccessStatusCode` — a failure there is a client bug, not a user-facing validation case
  (a server fault or an expired session has already thrown in `ServerFaultHandler`).

Sub-route naming: `/query` when the interface has exactly one such read; a short descriptive
segment (`/neighbors/story`, `/neighbors/user`) when it has more than one — mirror the
method name, don't invent new vocabulary.

**Gotcha: array/collection parameters on non-GET handlers ALWAYS need explicit `[FromQuery]`** —
`.claude/rules/layers/api-boundary.md`.

**Gotcha: an absent array key binds as an EMPTY array, never null — even declared `int[]?`** —
`.claude/rules/layers/api-boundary.md`.

### Paged results: `PagedResult<T>`

Value-tuple returns (`Task<(T[] Items, int TotalCount)>`) don't round-trip named fields over
`System.Text.Json`. The endpoint/client hop translates through the shared `PagedResult<T>` record
(`TheCanalaveLibrary.Core/Http/PagedResult.cs`) — construct it server-side from the tuple,
deconstruct client-side back to the tuple shape the interface expects. This is a paging *envelope*
at the HTTP boundary only, not a service-contract change — the interface signature itself stays a
tuple. The pattern is `GroupEndpoints`' listing, which returns `EndpointHelpers.Paged(tuple)`, and
`ClientGroupReadService.GetListingsAsync`, which returns `Http.GetPagedFromJsonAsync<T>(url)`.

### Streams and multipart

Methods that move bytes, not JSON, change no interface signature, only the HTTP transport:

- **Upload** (`IUserSettingsService.UploadProfilePictureAsync(Stream, string)`,
  `IContentImportService`'s import methods): client builds a `MultipartFormDataContent` with a
  `StreamContent` part; endpoint reads `IFormFile` via `[FromForm]`/`Request.Form.Files` and passes
  `file.OpenReadStream()`/`file.ContentType` straight through to the service — no buffering the
  whole file in memory beyond what `IFormFile` already does. `IImageStorageService` stays
  server-only infra, never client-implemented (see "Avoid").
- **Download** (`IExportService`): the endpoint streams the file directly (`Results.File`/
  `Results.Stream`) with the right content-type/content-disposition headers; the client does **not**
  round-trip the bytes through a service call at all — the component points the browser at the
  endpoint URL directly (`<a href="/api/export/...">` or `NavigationManager.NavigateTo(url, forceLoad: true)`),
  same as any authenticated same-origin download. There is no `ClientExportService` HTTP-fetch-then-
  save-to-disk dance; that's what the direct-URL download already does natively in both circuit and
  WASM.

## The Error-Translation Contract

Components catch the service contract's **typed exceptions** (`TagValidationException` →
inline form error, etc.). That contract must survive the HTTP hop, so the boundary translates
symmetrically — endpoint maps exception→status, client impl maps status→exception:

| Contract exception | Status |
|---|---|
| `{Feature}ValidationException` (the per-feature family, all sharing the `CanalaveValidationException` base), `ArgumentException`/`ArgumentOutOfRangeException`, `VouchLimitException`, `ImportException` | 400 |
| `UnauthorizedAccessException` | 403 (401 if unauthenticated — cookie handler emits it before the service runs) |
| `MessagingPermissionException`, `ContentRatingExceededException` | 403 |
| `KeyNotFoundException` | 404 |
| `WriteRateLimitExceededException` | 429 |
| `InvalidOperationException` | 401 |
| `SessionExpiredException` (the session was logged out in another tab while the call was under way; answered by `ApiExceptionHandler`) | 401 |
| `BadHttpRequestException` (the binder's or Kestrel's refusal of the request, answered by `ApiExceptionHandler`) | its own status (400, 413, 415) |
| anything else (unhandled — e.g. the one domain-invariant `NotSupportedException`) | 500 |

- **Business-rule rejections that are not auth failures belong in the 400 row, not in the 401 row**
  (self-follow/self-vouch/not-following → `FollowingValidationException`, Hidden-Gem/spotlight limits
  → `RecommendationValidationException`, unowned badge key → `BadgeValidationException`,
  unpinnable story → `UserSettingsValidationException`).
- **`InvalidOperationException` → 401 is the auth safety net**, reserved for the
  "...requires an authenticated user" guard: `.claude/rules/layers/services.md` §"The
  Error-Translation Contract". How the client rebuilds every 401 and every 429:
  `.claude/rules/layers/api-boundary.md` §"The Error-Translation Contract".

**Every API error status must be a bodied result (`Results.Problem`), never a bare
`Results.NotFound()`/`Results.StatusCode(...)`.** Scope: this rule governs **JSON API endpoints** —
the `/api/*` surfaces a client service deserializes. The `/api` status pages in `Program.cs` are the
backstop for a refusal no endpoint wrote (an unknown route, a wrong method or Content-Type, a missing
sign-in or role): they give a body-less one the envelope with its status and no detail. Binary/asset
serving is exempt: there is no JSON contract to protect, so a bare `Results.NotFound()` re-executes
into the HTML not-found page (`UseStatusCodePagesWithReExecute`), which is acceptable for a missing
asset URL. Exempt surfaces: `ImageEndpoints`' GET-only `/uploads/{**key}`; `ExportEndpoints`'
GET-only `.../export/{format}` downloads (anchor-navigation, not a client-service call), which the
`/api` status pages leave out by their rate-limit policy; the
`Diagnostics/DevDiagnosticsEndpoints` dev-only surface.

**Server side:** every handler — write **or read** — whose service can throw a typed exception
wraps in the **shared** `EndpointHelpers.ExecuteAsync(Func<Task<IResult>>)`, or, for a write whose
service returns nothing, `EndpointHelpers.NoContentAsync(Func<Task>)`, its 204 inside the same translation
(`Server/Http/EndpointHelpers.cs`; unwrapped reads that throw turn a legitimate 400/403/404 into an
unhandled 500) — one copy of the table above, not a per-class try/catch. Adding a new feature's
validation (or giving an authenticated business-rule rejection its own
`{Feature}ValidationException`) needs no change to the helper: derive from
`CanalaveValidationException` and the 400 arm already catches it; `ExceptionPresenter` likewise
matches the base, so the message is user-facing on the client with no per-type wiring. Anything
that reaches neither `ExecuteAsync` nor an explicit catch is a genuinely unhandled 500 — the
`ApiExceptionHandler`/`AddProblemDetails()` pair (`error-handling.md` §"The API error envelope")
is the backstop, not a substitute for wrapping a read that's known to throw.

**Client side:** detail-extraction is shared (`ClientHttpHelpers.ReadProblemDetailAsync` in
`Client/Http/ClientHttpHelpers.cs`), so no class hand-rolls its own copy. Exception
**construction** stays per-feature, in the validation factory each class hands the shared helper:
inline at the call, or in the write service's own `ThrowIfWriteFailedAsync(HttpResponseMessage)`
when several calls share it, or in a `protected static` wrapper on the read base when the
feature's reads translate too — the `{Feature}ValidationException` constructor shapes differ too much to share (some take
`string message`, others `List<string>`/`IReadOnlyList<string> errors`). **The factory is
`Func<IReadOnlyList<string>, Exception>`.** Where its list comes from, and why the helper reads it
tolerantly: `EndpointHelpers.ExecuteAsync`'s 400 arm and `ClientHttpHelpers.ReadValidationErrorsAsync`'s
doc comments. List-ctor families pass the list through (`errs => new
XValidationException([.. errs])`; Poll and Spotlight have both ctors, so the list one); string
families join it (`errs => new TagValidationException(string.Join(" ", errs))`, likewise
`ImportException` and the BCL types). The signature changed rather than gaining an overload, so
the compiler found every call site: an implicitly typed `msg => new X([msg])` would have bound
silently to a kept `Func<string, …>`. **The 401 and 500 rows are `ServerFaultHandler`'s, for every
request** (`error-handling.md` §"The API error envelope"). **Every other 4xx arm that matches the table's
standard mapping delegates to `ClientHttpHelpers.ThrowIfWriteFailedAsync`/`ThrowIfReadFailedAsync`
rather than re-switching** — a private override is reserved for a *documented deviation* from the
table (Messaging's 403 → `MessagingPermissionException`, Groups' content-rating 403
disambiguation), not for the standard arms. Read services whose server counterpart can throw get
the same treatment via `ThrowIfReadFailedAsync`; the 4xx of genuinely public reads (theme
resolution, tag directory, external-platform lookup) is left untranslated by design. **The
exception:** a read whose server impl can throw a feature validation exception the user must read reuses
`ThrowIfWriteFailedAsync` with that family's factory, since only it rebuilds the type and the error
list — §"Reads with non-scalar parameters" → "Which translator a read uses".

## Client Service Implementations

Mirror the server inheritance structure (CQRS-lite: write inherits read). The pattern is
`Client/Tags/ClientTag{Read,Write}Service.cs`: the read class exposes its `HttpClient` as a
protected property (C# primary-ctor params can't be shared with a subclass that also passes them to
base — avoids CS9107), and the client mirrors server short-circuits — no round trip for a
contractual no-op.

- **What makes something is sent by `ClientHttpHelpers.PostCreateAsync`/`PostCreateAsJsonAsync`**, never by a plain POST
  (`error-handling.md` §"The API error envelope").
- **Registration** (`Client/Program.cs`): `AddScoped` for each client impl, beside the existing
  same-origin `HttpClient` registration.
- **Cookie auth is free:** WASM's fetch-backed `HttpClient` sends the Identity cookie on
  same-origin requests automatically. No token plumbing, no auth headers.
- **Server-side convenience wrappers** (an interface method that only calls another with a
  fixed argument) are mirrored as client-side delegation to the same endpoint — don't mint an
  endpoint per wrapper.
- **Client impls may carry extra responsibilities** beyond the server impl: local caching /
  session-lifetime memoization, optimistic UI updates, connection-status checks. Add
  per-feature only as justified.
- **Self-referential services** (`IUserSettingsService` — spec's sanctioned read+write exception,
  `layer2-services.md` §"Self-Referential Editing Exception") get **one client class**
  implementing the whole interface directly, not a read/write inheritance split — there's no
  read-only consumer to separate from. The target user is resolved server-side from the cookie on
  every call; no `userId` parameter ever crosses the HTTP boundary.
- **Read-only interfaces** (no matching `*WriteService`, e.g. `IUserProfileReadService`,
  `IThemeReadService`, `ISiteDailyStatReadService`) get one client class with no base/subclass
  split at all — the read/write inheritance shape only applies where both sides of a CQRS-lite pair
  exist.
- **Every JSON read uses the web defaults (`JsonSerializerOptions.Web`)** —
  `.claude/rules/layers/api-boundary.md`.
- **A client method never blocks on a task, so every interface method a client implements over HTTP
  is async** — `.claude/rules/layers/api-boundary.md`.
- **An "anonymous → no-op" method behind `RequireAuthorization()` is caller-gated** — `DEFAULTS.md`
  DF-0007. The pattern is `ChapterReadingPage.OnScrollProgress`.

### Server configuration the client needs: `GET /api/client-config`

A deploy-time setting the WASM half must honor reaches the client through **one** anonymous
endpoint, `GET /api/client-config`, returning the Core `ClientConfigDto` — never a second hardcoded
copy in `Client/Program.cs` (`ClientRuntimeConfig`'s doc comment holds why). Shape:
- **Server:** `Program.cs` reads each setting **once** into a registered `ClientConfigDto` singleton;
  the server's own consumers (the `OptimisticSpriteReadService` registration) and the endpoint read
  that same instance, so the two halves cannot disagree. `Server/Http/ClientConfigEndpoints.cs` maps
  the GET with no auth (the values are public deploy facts the browser fetches anyway).
- **Client:** `Client/Program.cs` calls `ClientRuntimeConfig.LoadAsync` **once**, after
  `builder.Build()` and before `RunAsync()`, into the registered `ClientRuntimeConfig` singleton. A
  failed fetch (non-2xx, network, malformed body) logs a **Warning** and keeps the built-in defaults —
  never a silent catch (`logging.md`), never a boot failure. Services that need a value resolve it
  lazily through a factory (`ISpriteReadService` is a singleton factory reading
  `ClientRuntimeConfig.SpriteBaseUrl`), so **nothing may resolve them before `LoadAsync` runs** — WASM
  has no hosted services, so nothing does.
- **Adding a field:** add it to `ClientConfigDto` (with its default), populate it in the server's one
  read, copy it in `ClientRuntimeConfig.LoadAsync`, and consume it through a lazy factory. One endpoint,
  one round trip at WASM boot, off the first-render path (the prerender and the circuit never call it).

## Authentication in WASM

The .NET 9+ serialization pair (`AddAuthenticationStateSerialization` in the server's
`Program.cs`, `AddAuthenticationStateDeserialization` in the client's) — **not** the .NET 8
template's hand-written `PersistentAuthenticationStateProvider` (obsolete; do not port it).

- **`SerializeAllClaims = true` is required for this project.** The default serializes only
  name + role claims; our components read the custom claims baked by
  `ApplicationUserClaimsPrincipalFactory` (`canalave:theme`, `canalave:prefers_animated_sprites`
  → `ThemeContextProvider`). With it, `<AuthorizeView Roles="...">` evaluates inside the WASM
  runtime with no server round trip.
- Auth state reaches WASM components through client DI (`AddCascadingAuthenticationState`), not
  through Routes.razor's markup-level `<CascadingAuthenticationState>` — auth is therefore
  available in any interactive tree, including islands, without extra wiring.

## ThemeContext in WASM

`ThemeContextProvider` lives in **SharedUI** (`SharedUI/Sprites/`) so it can render in any
runtime. It reads the two sprite claims off the cascaded `Task<AuthenticationState>`, so with
`SerializeAllClaims` the resolved sprite URLs are byte-identical across prerender → interactive
in both modes — no flicker. Under global interactivity the Routes-level provider covers the whole tree. Cascading
values do NOT cross a static→interactive island boundary, so a page running as an island must wrap
its own content in `<ThemeContextProvider>` (or the client registers a root-level
`AddCascadingValue`).

## Avoiding the double fetch: `[PersistentState]` (.NET 10)

Interactive pages prerender, then the interactive pass re-runs `OnInitializedAsync` — refetching
and flashing "Loading…". Applies to both `InteractiveAuto` runtimes (circuit and WASM). Persist
the prerendered data instead, with the `??=` restore-or-fetch idiom; the pattern is
`TagDirectoryPage`'s `Directory`.

Under WASM this means zero HTTP calls on first paint — the island hydrates entirely from the
persisted payload. This is the declarative .NET 10 replacement for the manual
`PersistentComponentState` API — don't hand-roll the register/dispose dance. (`??=`-vs-plain
assignment gotcha: `layer3-logic.md`.)

Rules (official .NET 10 doc, learn.microsoft.com "Blazor prerendered state persistence"):

- **`public` properties only** — the framework uses reflection/source generation; a private
  property, or a field instead of a property, silently never persists. A public property with an
  explicit backing field is fine (`layer3-logic.md` §"State Persistence", the `MessagesPage` idiom). Serialization is default-settings
  `System.Text.Json` embedded in the prerendered HTML.
- **`ValueTuple` state does not survive** — STJ doesn't serialize tuple fields. Pages that held
  `(Items, TotalCount)` tuples in one field split them into two persisted properties (or persist a
  `PagedResult<T>`). This is the same tuple/STJ trap as the endpoint boundary (§"Paged results").
- **Browser exposure**: the persisted payload is readable in the page source under WASM/Auto.
  Rule of thumb: persisting exactly what the page renders adds no exposure (the same data is in
  the prerendered HTML anyway); never persist a superset the UI filters down before display.
- **Internal SPA navigations don't prerender** — under global interactivity the interactive router
  handles them, so `OnInitializedAsync` runs exactly once with no persisted state and no double
  fetch. `[PersistentState]` only matters on full document loads (first visit, F5, external link).
  Consequence: route-param dispatcher pages (`OnParametersSetAsync` reload pattern) need
  restore-or-fetch on the *initial* load only; the param-change reload path must stay a plain fetch.
  One exception to "no persisted state after the first load": .NET 10 hands the restored snapshot
  back on the first parameter set after a full load, which overwrites any value assigned since
  (`layer3-logic.md` §"State Persistence").
- **`@key` associates state to instances** when several same-type components render on one page.
- Options for special cases: `[PersistentState(AllowUpdates = true)]` lets enhanced-nav updates
  refresh read-only cached data; `RestoreBehavior.SkipInitialValue` / `SkipLastSnapshot` skip
  restore at prerender / at circuit reconnection respectively. Default (no options) is correct for
  this app's pages.
- **DI services can persist too** — `[PersistentState]` on the service's public property +
  `RegisterPersistentService<T>(RenderMode.InteractiveAuto)` at registration, scoped on the server and a
  singleton in the browser project (`layer3-logic.md` §"State Persistence").
- **Components that ALSO render on static-SSR pages cannot use `[PersistentState]`.** A
  `[PersistentState]` property registers a persistence callback whose render mode is inferred from
  the component — on a fully static render (the Identity pages, where App.razor's
  `AcceptsInteractiveRouting()` yields no render mode) there is nothing to infer and
  `ComponentStatePersistenceManager.InferRenderModes` throws at persist time, **500ing the whole
  page** — every page in the closure, not just the component. Such components use the manual API
  with the explicit-render-mode overload instead:
  `ApplicationState.RegisterOnPersisting(callback, RenderMode.InteractiveAuto)` — the one
  sanctioned exception to "don't hand-roll the register/dispose dance."

  Page components are never affected (they only render under the global interactive mode) — but
  "is this a page or is this chrome?" is exactly the judgement that failed twice, so do not make
  it by eye: **`scripts/check-render-modes.ps1` (local + CI) computes the closure and fails the
  build**; its header holds the failures. The bUnit tier cannot catch this class;
  `StaticSsrPageRenderTests` (Integration) covers the symptom at the wire.

## WASM renderer vs third-party DOM

Three rules — all involve JS libraries that mutate DOM inside Blazor-tracked regions. The first two
were tolerated by the circuit renderer and fatal only under WASM; the third kills the circuit too:

1. **Same-component route redirects on Quill-hosting pages must `forceLoad: true`** —
   `.claude/rules/layers/components.md` §"WASM renderer vs third-party DOM".
2. **Blazored.Typeahead is REMOVED — use `SharedUI/Controls/CanalaveTypeahead.razor`**, whose header
   holds why.
3. **`EditorView.Html` is initial content only — the component freezes what it renders after the
   first render.** The fix lives in `EditorView` (it captures `Html` until its first render and
   ignores it after; its comment on `_initialHtml` holds why), so no consumer has to know: change a
   mounted editor's content with `SetHtmlAsync`, start a different document by remounting it with
   `@key`.

## The Island Recipe (available technique — not a resting state)

A single page can run as a WASM island inside the app. Use this only as a debug bisect (isolate one
page's WASM behavior) or a deliberate short-lived staged rollout — never leave pages parked here.
Two directives, **both required**:

```razor
@attribute [ExcludeFromInteractiveRouting]
@rendermode RenderMode.InteractiveWebAssembly
```

- `@rendermode` (full `RenderMode.` form — SharedUI's `_Imports` has no `@using static`) makes
  the page an interactive-WASM island. Use `InteractiveWebAssembly`, not `Auto` — an island
  exists to *prove* the WASM path; Auto silently falls back to a server circuit on first visit.
- `[ExcludeFromInteractiveRouting]` does two jobs:
  1. `App.razor`'s `AcceptsInteractiveRouting()` check returns `null` for this route, so
     `<Routes>`/`<HeadOutlet>` render static SSR and the page's own `@rendermode` can take
     effect — differing interactive render modes can't nest; without this the request throws.
  2. It makes the interactive router on every other page perform a **full-document
     navigation** to this route instead of rendering it in-circuit. Without it, an in-app nav
     link to the island page **crashes the circuit** — and the failure is invisible until
     someone clicks the link. (Same mechanism the Identity pages use.)
- Island consequences: the layout renders static SSR around the island (per-page render modes
  can't make layouts interactive — `@Body` is a `RenderFragment` and can't serialize), so
  layout chrome interactivity is inert on that page; `PageTitle` applies at prerender only;
  Routes-level cascading values don't reach the island (wrap `ThemeContextProvider` per page);
  services resolve to Server impls during prerender and Client impls in the WASM runtime.

## Testing the Layer-5 surface

- **Integration tier:** `{Feature}EndpointsTests` drive the real HTTP surface via
  `Factory.CreateClient()` — routing, model binding (enum-from-query, repeated-key arrays),
  status mapping, ProblemDetails bodies, payload round trips. The fake `IActiveUserContext`
  flips mod/non-mod per test exactly as in service tests. See `TagEndpointsTests`.
- **Unit tier:** `Client{Feature}ServiceTests` construct the client impls over a canned
  `HttpMessageHandler` (no host; `HttpTestSupport.cs`'s `NewClient`, and its `CannedHandler`
  where a canned JSON response fits) and pin URL/verb shapes and the status→exception translation.
  `Tests.Unit` references the Client project for this (see testing.md "The test tiers").
- **Browser band:** WASM boot, `[PersistentState]` hydration, serialized auth, and
  cross-navigation are real-circuit behavior the automated tiers can't see; verify per
  `run-server/SKILL.md`, verifying **which runtime actually ran**: network log shows
  `_framework/*.wasm` fetches and console messages source from `dotnet.runtime.js` under WASM.
  Under Auto, "the page works" never says which path executed, and a WASM-path regression can hide
  behind a working circuit path indefinitely. To force the WASM path deterministically while
  debugging, island the page with `InteractiveWebAssembly` (§"The Island Recipe").

## Avoid

- Injecting `DbContext`, a concrete service, or `HttpClient` directly into a component.
- `@rendermode` on a page **without** `[ExcludeFromInteractiveRouting]` — compiles fine, then
  crashes the circuit on in-app navigation to the page.
- Leaving pages parked as islands — the island recipe is a debugging/rollout technique, not an
  architecture (see §"Render-Mode Strategy").
- Porting the .NET 8 template's `PersistentAuthenticationStateProvider` — superseded by
  `AddAuthenticationStateSerialization`/`Deserialization`.
- Minting wrapper DTOs for scalar returns, or new endpoints for server-side convenience
  wrappers — Layer 5 never changes the service contract.
- Bare `Results.NotFound()`/body-less error statuses in API endpoints (see §"The Error-Translation
  Contract").
- Referencing MVC's `ProblemDetails` type in the Client — deserialize the one field you need.
- Creating an HTTP-based `IDistributedCache` for the WASM client (rejected: extreme overhead).
- Instantiating rich domain models on the client for validation reuse (WASM payload bloat).
- **Client-implementing structurally server-only services**: `IImageStorageService` (infra —
  writes flow through the owning feature's write service instead, see "Streams and multipart"),
  `IHtmlSanitizationService` (sanitization must run server-side; called only from within write
  services, never a component), `IWriteRateLimitService` (server-side enforcement mechanism, called
  only from within services). No component `@inject`s any of the three; if a future component
  injects one anyway, that's the bug to fix, not a cue to add a client impl.
