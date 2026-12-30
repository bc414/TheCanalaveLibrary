---
paths:
  - TheCanalaveLibrary.SharedUI/**/*.razor
  - TheCanalaveLibrary.Server/**/*.razor
  - TheCanalaveLibrary.Client/**/*.razor
  - TheCanalaveLibrary.SharedUI/Loading/**
  - TheCanalaveLibrary.Core/Sprites/**
  - TheCanalaveLibrary.SharedUI/wwwroot/js/**
  - TheCanalaveLibrary.Core/Http/**
  - TheCanalaveLibrary.Client/Http/**
  - TheCanalaveLibrary.Server/Http/**
  - TheCanalaveLibrary.Server/**/Program.cs
  - TheCanalaveLibrary.Client/**/Program.cs
---

# Components

What keeps a Razor file's namespace right when its folder moves, when a host may offer Report, and the component traps that broke live: persisted state, where the shared loader goes, in-place navigation, DI behind `AuthorizeView`, attribute binding, unkeyed lists, an unwired callback forwarded as `Empty`, a pager whose width shifted, the accessible names of links, landmarks, modals and grouped controls, a sprite root spelled in a leaf, and a tested leaf no page composed.

## Enforcing the Flat Namespace on Razor Files

- **When moving or renaming a folder that contains `.razor` files**, grep the whole repo for the old dotted-path namespace string (e.g. `TheCanalaveLibrary.Server.OldFolderName`) to catch stale `@using` directives and fully-qualified `typeof(...)` references. (incident 2026-06-20: namespace drift went unnoticed after a `Components` → `Identity` folder rename)

## Report entry points

- A host passes `OnReport` only when the viewer is signed in, because `POST /api/moderation/reports` requires authorization. `CommentSection` and the `StoryDeck`s of `SearchPage`, `GroupPage` and `ProfilePage` wired Report for anonymous viewers too. On WASM the click took the page or section down (the reasons read answered 401); on the circuit it filed a report with no reporter, which `SubmitReportAsync` accepts as designed. (incident 2026-10-13: hosts offered Report to anonymous viewers, which took the page down on WASM and filed reporterless reports on the circuit)

## `StoryDeck`'s `OnReport`

- `EventCallback<int> OnReport` is forwarded to each card only when the host wires it; unwired, the deck passes `default`, never `EventCallback.Empty`. `Empty` carries a no-op delegate, so `HasDelegate` reads `true`: every card offered a Report that did nothing, and a host's signed-in-only gate could not hide it. (incident 2026-10-13: every story card offered a Report that did nothing, which no host gate could hide)

## WASM renderer vs third-party DOM

- **Quill stays the text editor, under a thin component of our own in place of Blazored.TextEditor.** An editor written in C#, and another .NET library, were weighed and not taken: the cursor, selection, undo, pasting, phone keyboards and other languages' input live in the browser, where only a script reaches them; most Blazor editors looked at wrap Quill themselves; and agents can try one of our own in Chrome alone, so its faults on other browsers and on phones would reach the writers first. (chosen 2026-12-29)
- **Same-component route redirects on Quill-hosting pages must `forceLoad: true`.** Quill (Blazored.TextEditor) inserts its toolbar as JS-created sibling DOM inside a Blazor-tracked parent. A cross-component navigation tears the region down root-first — safe. But a `NavigateTo` between two routes served by the SAME component (create→edit on Story/Chapter/BlogPost editors, chapter version switches) reuses the instance and applies a fine-grained in-place diff, which walks sibling lists Quill has altered → `TypeError: removeChild of null` → **the whole WASM renderer dies** (Blazored.TextEditor#71). `forceLoad: true` turns those redirects into full document navs; with `[PersistentState]` the reload hydrates from the prerender payload, so the cost is invisible. Grep target: any `NavigateTo` whose destination is a route of the same page hosting an `EditorView`. (incident 2026-07-13: a same-component redirect on a Quill-hosting editor page killed the WASM renderer)

## `@key` on `@foreach` Over Stateful Children

- When a `@foreach` renders child **components** (not plain HTML elements), Blazor matches live instances to items **positionally by default** — the instance at slot *i* is reused for whatever item is now at slot *i*, regardless of the item's identity. Only the `[Parameter]` values are overwritten; private fields survive. This is a **data-corruption bug** the instant a child caches a parameter into a private field and then stops re-syncing it. The canonical example is `UserStoryInteractionPanel`, as it was built. On pagination from stories [A, B, C] → [D, E, F], the panel at slot 0 stays alive, gets `StoryId`=D but keeps `_localState` from A. `FlushAsync` then writes A's interaction booleans onto D's id — server-side corruption. Any `@foreach` rendering a component that holds **per-item private state** MUST carry `@key` on a stable domain id. (incident 2026-06-27: paging a story deck reused an interaction panel, which wrote the previous story's toggles onto the new story's id)

## `ChapterNavigation`'s links and landmarks

- **`<a>` for link variants; `<span role="link" aria-disabled>` for unavailable endpoints** — not `<button disabled>`, because these are navigation, not actions. A bare `<span>`'s implicit ARIA role is `generic`, which doesn't support `aria-label` in strict ARIA conformance — `role="link"` + `aria-disabled` is the ARIA Authoring Practices pattern for a disabled link and is what makes the `aria-label` legal. (incident 2026-07-31: axe's `aria-prohibited-attr` rule flagged the `aria-label` on a disabled chapter link's bare `<span>`)
- **`NavLabel` parameter distinguishes the top/bottom instances** — two `<nav>` landmarks with the identical accessible name are indistinguishable to a screen-reader user navigating by landmark. (incident 2026-07-31: axe's `landmark-unique` rule flagged the top and bottom chapter-navigation bars for sharing one name)

## The shared `Modal` primitive

- **`Title` is `EditorRequired` and non-nullable.** The accessible name is the entire point of the primitive; making it compile-nagged is what keeps the defect (8 of 9 overlays had none) from recurring. (incident 2026-07-31: eight of the nine hand-rolled overlays had no accessible name)

## A control is named on itself

- `aria-labelledby` on an ancestor doesn't propagate to a descendant control's own accessible name (WCAG 4.1.2 needs the control itself named). (incident 2026-07-31: `ChapterPropertiesForm`'s `Version Rating` `role="group"`/`aria-labelledby` wrapper named the group, not the `<select>` inside it)

## `PaginationControls`' fixed width

- Net effect: **the control's total width never changes**, whether it backs a 3-page or 300-page listing. (incident 2026-06-21: an early review saw the pager's footprint visibly shift between pages)

## State Persistence: `[PersistentState]` (.NET 10)

- **A persisted page persists its total.** A paged listing that persists its items persists its `TotalCount` beside them (`BookshelvesPage`, `ProfilePage`, `SearchPage`). `SearchPage` recomputed it from the restored items, so a sorted first page lost its pager after the prerender handoff. (incident 2026-10-13: a sorted first page of search results lost its pager after the prerender handoff)
- **The restored snapshot comes back once more (.NET 10 framework defect).** After a full load restores a property, the framework hands the same snapshot back on the component's *next* parameter set, and it overwrites whatever the component assigned in between. (The supplier leaves its `restored value pending` flag set after the first supply: `PersistentValueProviderComponentSubscription.GetOrComputeLastValue` in ASP.NET Core, on `release/10.0` and `main`. Later parameter sets return the property's current value.) It bites when three things hold: 1. the component reassigns the property after initialization; 2. it then receives another parameter set: for a page, an in-page navigation to its own route with other route or query values; for a child, a parent render that passes parameters; 3. that path does not reassign the property again. `MessagesPage` had all three. Archiving refreshed the list, then navigated to `/messages`, and the Inbox showed the archived conversation until a reload, on the circuit and on WASM. **The idiom:** back the property with a private field. The setter takes a value only until initialization ends, and every later refresh writes the field. The getter reads the field, so what persists at the end of prerendering is still what the prerender showed. A property that `OnParametersSetAsync` reloads on every key change already overwrites the snapshot and needs nothing. (incident 2026-10-13: after archiving, the restored snapshot put the archived conversation back in the Inbox until a reload)

## The shared loader

- What many pages write by hand around a read is one small object that a component owns, `PageLoader`: each holds one read, shows only the last one asked for, and keeps one message that what it shows is out of date. After a trial on four pages it goes to the pages whose reading a bug has corrected anyway, about four at a time, each with the review any change gets, since a page moved onto it can lose what its own code did. Moving every page it suits, and stopping at the four, were put to Brian and not taken; nor were a base class, a store shared between pages and a library. A page, or a part of one, that needs more of the object than that keeps its own code. (chosen 2026-12-23)

## Route-Parameter Dispatchers Reload in `OnParametersSetAsync`

- A component with a **create route and an edit route** (`/series/new` + `/series/{SeriesId:int}/edit`) keys on the one nullable route value (`null` = create), seeded with a sentinel and recorded at the start of *every* load, either mode. Never a flag per route: nothing clears it, so the return to a route already visited is skipped. `SeriesCreateEditPage` had that pair, and edit → Write → New Series kept the edited series' name in the create form. (incident 2026-10-13: going from editing a series to New Series kept the edited series' name in the create form)
- **Transient UI state survives in-place navigation too.** Instance reuse doesn't just skip data reloads — open modals, error flags, compose buffers, and any other transient UI field carry over into the `new` page. When a handler ends by calling `NavigateTo` to a URL matching the same template (e.g. compose → navigate to the new entity), **close/reset the transient state before navigating**; nothing else will. Reference fix: MessagesPage's compose modal (`_composeOpen = false` before `Nav.NavigateTo($"/messages/{newId}")` — it survived into the new thread otherwise). (incident 2026-07-02: the compose modal stayed open in the new thread it had navigated to)

## Deferring DI Behind `AuthorizeView`

- `@inject`-declared properties resolve at **component construction time** — unconditionally, regardless of any conditional markup (including `<AuthorizeView>`) *inside that same component*. Wrapping your own component's content in `<AuthorizeView><Authorized>...</Authorized></AuthorizeView>` gates what *renders*, not whether your `@inject` properties get resolved — the component itself was already constructed (and its DI already attempted) the moment its parent placed it in the render tree, before `AuthorizeView` has even evaluated anything. This bit `SavedTagSelectionLoadFlyout`/`SaveDialog`: both are mounted unconditionally by `TagFilter`, and both originally declared `@inject ISavedTagSelectionReadService`/etc. at the file's own top level with `<AuthorizeView><Authorized>` only around their markup. Every existing bUnit test that renders `TagFilter`/`ResultsFilterPanel` (nine files, spanning `/discover`, Bookshelves, Profile, Tree Search) started failing with `Cannot provide a value for property '...'. There is no registered service of type '...'` -- even with a default-anonymous `AuthorizeView` context (which correctly rendered nothing) -- because construction, and thus injection, happened regardless. **The fix:** split into two components. A thin **wrapper** (no `@inject`) holds the `<AuthorizeView><Authorized><TheRealComponent ... /></Authorized></AuthorizeView>` shell; a separate **inner component** (`...Inner`, e.g. `SavedTagSelectionLoadFlyoutInner`) holds all the markup and the `@inject` services. The inner component is a genuine child placed *inside* the `Authorized` `RenderFragment` -- Blazor only instantiates (and thus only injects) a component when the render fragment containing it actually executes, so the inner component's DI resolution is deferred until `AuthorizeView` has actually decided `authorized.` Consumers only ever reference the wrapper. (incident 2026-07-11: every bUnit test rendering `TagFilter` failed on services its `AuthorizeView`-gated children injected, though nothing rendered for an anonymous viewer)
- **`NotificationBell` was the example of the failure mode this section warns about** -- no `@inject` at file scope, but its services were declared with `@inject` written physically inside the `<Authorized>` markup, which Razor still hoists to the class regardless of visual placement, so its `OnInitializedAsync` ran (and called the notification service) unconditionally too. This went unnoticed for months because the server impl was anonymous-safe (zero/empty return for an unauthenticated caller) -- it only became a live, user-facing unhandled-401 crash once the WASM client impl started hitting the real `RequireAuthorization()` endpoint, including for anonymous users (any anonymous WASM render, not just post-logout -- the `<AuthorizeView>` gate never prevented the fetch). Converted to the wrapper/inner split (`NotificationBell.razor` + `NotificationBellInner.razor`) once this surfaced. Any new AuthorizeView-gated, DI-consuming leaf must use the wrapper/inner split from the start. (incident 2026-07-13: `NotificationBell` called its authorized endpoint on anonymous WASM renders and crashed on the unhandled 401)

## Enum `<select>` — two valid patterns, never mix their halves

- `@bind` on an enum-typed property **does** work on a `<select>`, but it serializes the current value as the enum **name** (`.ToString()`), so it only ever matches `<option>` values that are also the enum name. Mixing them — `@bind` with numeric option values — compiles clean and renders a **blank select** whenever the bound value should be pre-selected, because nothing matches. (incident 2026-07-01: an enum select bound with `@bind` over numeric option values rendered blank)

## Bool `<select>` — never `@bind` a bool with `value="true|false"` options

- Same failure family as the enum mix above: a bound `bool` serializes as `"True"`/`"False"` (C# `ToString()`, capitalized), which never matches lowercase `<option value="true|false">` (DOM value match is case-sensitive). The select silently displays the first option regardless of the bound value, and depending on event timing the change may not round-trip either — it *looks* wired and compiles clean. Use explicit domain-word values + an `@onchange` handler instead. Reference: `PollEditorForm` (the created poll persisted `AllowMultiple = false` despite `Multiple choice` being selected). (incident 2026-07-12: a poll created with `Multiple choice` selected was saved as single-choice)

## `SpriteBaseUrl` config seam (`Sprites:BaseUrl`)

- Changing this one setting + Rclone syncing assets is the complete R2/CDN cutover — zero code change, on both render phases. That holds because no component spells the root: the `unknown.png` step was a hardcoded `/sprites/themes` in three leaves until the review fixes. (incident 2026-10-13: three sprite leaves hardcoded the `unknown.png` root, so a `Sprites:BaseUrl` cutover would have left the placeholder behind)

## String parameters take attribute text literally

- For a **string-typed** component parameter, `Param="_myField"` passes the literal text `"_myField"` — not the field's value. Only `@`-prefixed values (`Param="@_myField"`) compile as expressions. Non-string-typed parameters compile the attribute text as an expression either way — that asymmetry is why the trap survives review: identical syntax is correct on the `bool` parameter above and wrong on the `string` parameter below it. Rule: **always `@`-prefix identifier values regardless of the parameter's type.** Sweep for the bug class with `="_\w+"` (plus suspicious PascalCase values on string params) — it was hit seven times before being swept. (incident 2026-07-04: string parameters given a bare field name received the name as literal text)

## What the three tiers structurally can't see

- The tiers also can't see **reachability**: bUnit proves a component behaves correctly when rendered, not that any page actually renders it. A fully-tested component can be unreachable in the entire UI while every tier stays green (this happened — a tested interaction-panel context was mounted nowhere, leaving its feature inaccessible until a browser pass caught it). Treat composition as part of the work-unit: a leaf or composite isn't done until a page composes it, and the plan should name that consumer. (incident 2026-07-04: a fully tested interaction-panel context was mounted on no page, so its feature stayed unreachable until a browser pass)
