# Render Mode, Routing & Layout

Blazor render-mode setup, route-parameter conventions, layout architecture, and the ThemeContext
cascading bridge that lets SharedUI resolve sprite theme.

## Render Mode: Global InteractiveAuto

Set the render mode **once**, on `<Routes>` and `<HeadOutlet>` in `App.razor` — not on `<RouteView>` in
`Routes.razor`, and not per-component (why global: `.claude/rules/cross-cutting/product.md`).
`Routes.razor`: no `@rendermode` here; use `AuthorizeRouteView` (not `RouteView`) so
`[Authorize]` attributes are honoured (`RouteView` silently ignores them — see
`identity-and-authorization.md` §"Authorization Has Two Enforcement Surfaces").

Identity pages (`Identity/Pages/_Imports.razor`) carry `@attribute [ExcludeFromInteractiveRouting]` —
they need a real per-request `HttpContext` for `SignInManager`/cookie auth, which an interactive
circuit doesn't have. `App.razor` must read that via `HttpContext.AcceptsInteractiveRouting()`, not
hardcode the render mode (`App.razor`'s `PageRenderMode`).

`InteractiveAuto` requires both impls behind every reachable interface (client cache state decides
the runtime; missing client DI = browser crash, no fallback). Strategy, Auto semantics and the island
recipe: `layer5-wasm.md`.

**Two valid syntaxes for render mode directives:**

```razor
@* Full form — always works *@
@rendermode RenderMode.InteractiveServer

@* Shorthand — requires @using static Microsoft.AspNetCore.Components.Web.RenderMode
   in _Imports.razor (Blazor templates include this by default) *@
@rendermode InteractiveServer
```

Both are correct. Use whichever is clearer in context; be consistent within the project.

**Assembly discovery:** Both the Router (`Routes.razor`) and `app.MapRazorComponents` must know
about external assemblies via `AdditionalAssemblies`. Marker components
(`SharedUIAssemblyIdentifier.razor`, `WasmClientAssemblyIdentifier.razor`) provide stable type references.

**ReconnectModal:** Must be conditionally rendered only when an interactive render mode is active,
checked via `HttpContext` endpoint metadata in `App.razor`. The framework **requires** `id="components-reconnect-modal"`
to stay on the `<dialog>` (it drives the element internally).

## Social Meta Tags (Open Graph) — Prerender Requirement

Social crawlers (Discord, Twitter/X, Facebook, iMessage, Slack) never execute JavaScript — they
read only the raw HTML of the first response. `<SocialMetaTags>` (`Seo/` cluster) emits Open
Graph/Twitter/description tags via `<HeadContent>`, which routes to the root `<HeadOutlet>` in
`App.razor` regardless of render mode, **as long as the emitting page's data loads during the
server prerender pass** (the same pass `<PageTitle>` already relies on).

InteractiveAuto prerenders on the server by default (first visit renders server-side while the WASM
runtime downloads in the background) — a crawler's single unauthenticated GET always lands on that
prerendered HTML. **The only thing that breaks crawler visibility is explicitly setting
`prerender: false`** on a shareable page — don't do that.

**Absolute-URL rule:** `og:url`/`og:image` must be absolute. Resolve them via `IPublicUrlProvider`
(`Seo/`, Core) — **never** `NavigationManager.BaseUri` server-side (why, and why images have their
own base: `.claude/rules/features/seo.md`).

**Deliberately NOT added: static OG fallback tags in `App.razor`'s `<head>` for non-content pages.**
`<HeadOutlet>`/`<HeadContent>` do not override or deduplicate against static `<head>` markup by tag
name — they only ever *append* additional elements into the same `<head>`. Static
`og:site_name`/`og:type` markup in `App.razor` would therefore render **alongside**, not instead of,
`<SocialMetaTags>`'s own tags on every page that uses it — two `<meta property="og:site_name">`
elements, undefined which one a crawler picks. The correct fix if a non-content page (home,
`/discover`) ever wants OG tags is to give it its own `<SocialMetaTags>` instance (as every other
page does), not a global static default.

## String-Segment Route Parameters ({Tab}, {*Slug})

**`{Tab}` route convention:** a string segment as a tab/mode selector. The pattern is
`BookshelvesPage` (`/bookshelves/{Tab?}`) with `BookshelfTabSlug.Parse`: `null` for an invalid slug →
`Nav.NotFound()`. Navigation between tabs is plain `<a href="/bookshelves/{slug}">` links; the router
intercepts and re-renders without a full reload (reloading on a route-value change:
`.claude/rules/layers/components.md`).

## NavigationManager.NotFound() (.NET 10)

New in .NET 10: call `NavigationManager.NotFound()` from any component to return a 404. The
framework redirects to the designated Not Found page. Use in page dispatchers when the requested
entity doesn't exist (story not found, invalid slug, user not found).

Replaces manual navigation to error pages or returning empty state with a loading spinner.

## JS Interop Improvements (.NET 10)

.NET 10 can read and write a JS property (`GetValueAsync`, `SetValueAsync`) and construct a JS object
(`InvokeConstructorAsync`) straight from `IJSRuntime`. The site uses none of them: a call to the browser is
to a function of a script in `SharedUI/wwwroot/js/`, and goes through `BrowserCalls`, since a circuit can lose
one, unless it may be let go when lost (`error-handling.md` §"A call the browser never answers"). Nor does a
call take a `CancellationToken`, which would replace the circuit's own time limit.

## Responsive Layout Architecture

**Single responsive site** (`.claude/rules/layers/style.md`, with why the device-detection design was
removed). Layout adapts via CSS only (full ladder: `layer4-style.md` §"Responsive Adaptivity
Ladder"). There is **no device detection**: no `IDeviceDetectionService`, no UA sniffing, no
`matchMedia` service, no `{X}Desktop`/`{X}Mobile` component forks, no dispatcher branching.
Login/logout are triggers on the persistent layout, not separate navigation targets.

**Native apps:** spec §5.9's claim that JS interop doesn't work in MAUI Blazor Hybrid is factually
wrong — Hybrid renders in a platform WebView with a real DOM (sync `IJSInProcessRuntime` is the only
WASM-exclusive part). The PWA direction (`.claude/rules/layers/style.md`) rides the L5/WASM flip:
manifest/installability first, offline shell later; store-gated MAUI only if a concrete store/push
requirement ever materializes.

**The ONLY sanctioned path back to C#-level viewport logic (rung-3 trigger):** if the future
mobile phase proves a DOM-existence fork necessary — canonical example: a bottom nav bar, since
CSS-hiding two navs would double chrome service calls (`NotificationBell` etc.) — build a
**reactive `ViewportState` cascade**: one root provider subscribing to `matchMedia` change events
via async JS interop, cascading an immutable record to consumers; UA sniff at most as a prerender
seed corrected on first interactive callback. Never UA-sniff for behavior, never fork whole
pages. Until that trigger fires, CSS carries everything.

**Notification bell** (`SharedUI/Notifications/NotificationBell.razor`) — legitimate cross-cutting
injection of its read service (N+1 exception: `layer3-logic.md` §"Service Injection Principle").
Rules for this component:
- Wrapped in `<AuthorizeView><Authorized>` — renders only when logged in.
- **Does NOT inject `IActiveUserContext`** (`identity-and-authorization.md` §"The two identity
  sources"). The underlying read service self-scopes via `IActiveUserContext` internally.
- **UserCard caret pattern** flyout, NOT the `fixed inset-0` modal pattern (notifications are a
  glanceable peripheral feed, not a blocking action).
- No live push (the app has zero app-defined Hubs, permanently — see `cross-cutting.md`
  §"Private Messaging Architecture"); count refreshes on render/navigation and after Mark all read,
  and follows what the notifications page marks read (`SaveBroadcast` below).

**Messages nav link** (`SharedUI/Messaging/MessagesNavLink.razor`) — the second legitimate
cross-cutting layout injection, parallel to the bell: injects `IMessagingReadService` for the unread
badge, wrapped in `<AuthorizeView>`, refreshes on every navigation via a `LocationChanged`
subscription, and once the messages page has marked a conversation read, which it does after that
navigation.

**What one part of the screen saves and another, which reads for itself, shows**
(`SharedUI/Layout/SaveBroadcast.cs`; its line in `DEFAULTS.md` says when it is used rather than a
callback, and when a save is told): the control calls `Saves?.Announce(this, …)` with a record that says
what is stored now; whoever shows the same thing subscribes in its initialization, unsubscribes on
disposal, and leaves what it announced itself alone. `MainLayout` cascades it once interactive, so it is
null while prerendering and in a component test that does not cascade one; a pair of such components is
tested in `SaveBroadcastTests`.

**What is typed or pressed before the page is interactive** (`SharedUI/Layout/HeldControls.razor`): the
first interactive render replaces the prerendered elements, and with them whatever was typed or picked in
them, so `MainLayout` disables every field and button of a page that will be interactive until it is, and
says that the page is still loading. Links work throughout, and a page that never becomes interactive is not
held. A component therefore disables nothing of its own for this. The cascaded `HeldControls.Release()` frees
every control of the page, the header's included, so only content shown in place of the whole page, whose forms
post to an endpoint by themselves, calls it as it initializes, as the mature-content gate does. Such a form
beside other controls, as a Log out is, never does.

**Layout-chrome concurrency (applies to both, and to any future chrome component):** these
components render on *every* authenticated page and initialize/refresh **concurrently with each
other and with the page dispatcher's own loads**. Services reachable from layout chrome must
therefore follow the read-context factory rule (`.claude/rules/layers/services.md`, Read-context
concurrency; `layer2-services.md` §"Read-Context Concurrency: Factory Per Method").

## ThemeContext Cascading Provider

Sprite-rendering components in SharedUI need the viewer's theme slug and animation preference but
must **not** inject `IActiveUserContext`. The bridge is a lightweight cascading value fed by the root
`ThemeContextProvider` component (`SharedUI/Sprites/`).

**Why claims, not IActiveUserContext:** claims are present in **both** the prerender pass
(static SSR) and the interactive pass. Because both passes read from the same claim source,
the resolved sprite URL is byte-identical across the SSR→interactive handoff → **no flicker**.
This carries into WASM: the server serializes all claims into the persisted auth state
(`AddAuthenticationStateSerialization(o => o.SerializeAllClaims = true)`), so the same two
claims are readable client-side. Routes' cascade can't cross into a WASM island, so a page run
as an island would wrap its own content in `<ThemeContextProvider>` (`layer5-wasm.md`
§"ThemeContext in WASM").

**Consumer pattern:** `TagChip.razor` is the pattern — `[CascadingParameter] ThemeContext` plus
`@inject ISpriteReadService`; resolve at render — no per-request cache, no service round-trip.

**SharedUI may inject `ISpriteReadService`** — it is NOT `IActiveUserContext`. The
`IActiveUserContext`-never-in-SharedUI rule is unaffected (`identity-and-authorization.md`).

**Claims are stamped at sign-in and stale until the next one — by design.** Every claims-baked
preference (theme slug, `prefers_animated_sprites`, `show_mature_content`) is a point-in-time copy
made by `ApplicationUserClaimsPrincipalFactory` when the auth cookie is issued. A settings save
updates the database, not the cookie: an interactive circuit **cannot** reissue the cookie
(`RefreshSignInAsync` needs an HTTP response to write to). Only full-document endpoints call it.
`show_mature_content` is the exception that refreshes at once (`identity-and-authorization.md`,
"Responsive `ShowMatureContent`"). Consequence: theme slug and `prefers_animated_sprites` changes
take effect at the next sign-in. Do not chase the gap as a bug, and do not attempt a circuit-side
refresh hack; if a future requirement demands immediacy, the shape of the fix is an SSR round-trip
that reissues the cookie.

**`SpriteBaseUrl` config seam** (`appsettings` key `Sprites:BaseUrl`; the cutover it carries and why
no component spells the root: `.claude/rules/layers/components.md`; the client's half:
`layer5-wasm.md` §"Server configuration the client needs"; `layer2-services.md` §"Sprite URLs Are
Resolved At Render Time, In the Component"). Uploads have the analogous seam, `ImageStorage:PublicBaseUrl`;
sprites and uploads converge on one CDN but do **not** share a storage service (sprites have no
runtime write path — assets are provisioned out-of-band).
