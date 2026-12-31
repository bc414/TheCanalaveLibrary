# Layer 3 — UI Logic (Contract + Behavior)

The `@code` block of Razor components: what the component needs from outside (Contract) and
what it does in response to events and lifecycle (Behavior).

## Contract: Parameters, Services, Events

Every component's public API consists of three kinds of declarations:

```razor
@code {
    // What it receives from its parent
    [Parameter] public StoryListingDto Story { get; set; } = default!;
    [Parameter] public bool IsCompact { get; set; }

    // What it raises back to its parent
    [Parameter] public EventCallback<int> OnFavoriteToggled { get; set; }

    // What it fetches independently (pages and cross-cutting components only)
    @inject IStoryReadService StoryService
}
```

**Leaf components:** Parameters and EventCallbacks only. No service injection.

**Composite components:** Parameters flowing through, plus coordination state. Service injection
only for genuinely independent concerns (typeahead queries, self-contained writes).

**Page components:** Service injection, route `[Parameter]`s, data loading, AND their own markup —
pages are smart and render directly (see `.claude/rules/layers/style.md`); extract a child component
for reuse or coordination state, never as a single-consumer pass-through. Where older sections
say "dispatcher," read "route-parameterized page" — the term survives in section titles only to
keep cross-references stable.

### Service Injection Principle

Inject a service when the component has a genuinely independent concern that cannot or should
not be coordinated from above. The constraint that IS rigid: **pure display components that show
pre-loaded data must never inject read services** (prevents N+1 in lists).

Legitimate non-page injection:
- Cross-cutting layout elements (notification bell — no parent dispatcher owns this data)
- User-input-driven queries (tag typeahead — bubbling keystrokes to parent is absurd)
- Self-contained writes (follow button: it makes the write and shows its refusal itself, and raises what
  it saved to the host, which holds the state it hands down, `DEFAULTS.md` DF-0060)
- **Coordinated paginated regions** (`CommentSection` pattern — the composite injects
  `ICommentWriteService : ICommentReadService` to own its own paginated load + all writes
  in one independent region; this is not an N+1 violation because the component is a single
  per-page self-contained region, not an item in a list).

## State Persistence: `[PersistentState]` (.NET 10)

.NET 10 replaces the manual `PersistentComponentState` dance with a **declarative attribute**:

```razor
@code {
    [PersistentState]
    public StoryListingDto[]? Stories { get; set; }

    protected override async Task OnInitializedAsync()
    {
        Stories ??= await StoryService.GetListingsAsync();
    }
}
```

**Rules:**
- Property must be **`public`** (framework uses reflection for trimming/source-gen).
- The `??=` guard is the key pattern — set only when not already restored from prerender state.
- **Security:** persisted state is exposed to the browser under `InteractiveAuto`. **Never persist
  sensitive/private data** this way.
- For multiple instances of the same component, pair with `@key`.
- **A persisted page persists its total** (see `.claude/rules/layers/components.md`).
- **The restored snapshot comes back once more (.NET 10 framework defect)**: `RestoringComponentBase`
  holds it off for every component (`.claude/rules/layers/components.md`), so a page assigns a persisted
  property like any other.

### Persisting Service State Across the Handoff

For state held in a DI service (not a component), annotate the service property and register it, scoped on
the server and a singleton in the browser project, whose persistence manager is one:

```csharp
public class CounterTracker
{
    [PersistentState]
    public int CurrentCount { get; set; }
}

// Server/Program.cs
builder.Services.AddScoped<CounterTracker>();
builder.Services.AddRazorComponents()
    .RegisterPersistentService<CounterTracker>(RenderMode.InteractiveAuto);

// Client/Program.cs
builder.Services.AddSingleton<CounterTracker>();
```

## The Component @code IS the ViewModel

For display components, the component's `@code` block serves the ViewModel role: computed display
properties, ephemeral UI state, and display enrichment on top of DTO data.

None of this crosses the service boundary. No separate class needed.

## When a Separate ViewModel Class IS Needed

1. **EditForm binding.** `EditForm` requires a bound model. `DataAnnotations` need a class.
2. **Shared form shape.** Two pages share the same editable fields.
3. **Complex testable logic.** Computed properties worth unit testing without rendering.
4. **Service-owned persisted state.** `RegisterPersistentService<T>` requires a class for DI.

### What does NOT need a ViewModel class

WYSIWYG editor surfaces (Quill doesn't use `InputText`), toggle interactions (booleans in `@code`),
selection state (`List<Tag>` in `@code`), navigation controls, settings toggles, `ResultsFilterPanel`
coordination state. For all of these the component's `@code` is the model.

## Forms (When ViewModels Apply)

```razor
<EditForm Model="viewModel" OnValidSubmit="HandleSubmit">
    <DataAnnotationsValidator />
    <InputText @bind-Value="viewModel.Title" />
    <ValidationMessage For="() => viewModel.Title" />
    <button type="submit">Save</button>
</EditForm>

@code {
    private StoryEditViewModel _viewModel = new();
    private bool _isSubmitting;

    // Read-path data for dropdowns — NOT in the ViewModel
    private Rating[] _ratingOptions = Enum.GetValues<Rating>();
}
```

Dropdown/selection options are separate `@code` fields, not in the ViewModel.

### Nested Validation with `[ValidatableType]` (.NET 10)

.NET 10 supports nested object validation without custom validators. Mark the **root** model type
with `[ValidatableType]` and `DataAnnotationsValidator` validates it recursively. Three
prerequisites the feature silently no-ops without:

1. **`builder.Services.AddValidation()` must be registered** — the attribute alone does nothing.
2. **The model must live in a `.cs` class file, not a `.razor` file** — both the validation source
   generator and the Razor compiler are source generators, and one's output can't feed the other.
3. **`[ValidatableType]` goes on the root type only.** Nested complex types are discovered by the
   generator's graph walk automatically — annotating the nested *property* is off-pattern.

```csharp
[ValidatableType]                       // root type only — in a .cs file
public class StoryEditViewModel
{
    [Required, StringLength(200)]
    public string Title { get; set; } = "";

    public StoryMetadataViewModel Metadata { get; set; } = new();  // walked automatically
}
```

The same release also adds `[SkipValidation]`, `IValidatableObject` support, and collection
validation. Useful for ViewModels containing grouped settings or multi-section forms. Simplifies
the three-tiered validation strategy at Tier 1.

### When to Drop to the Manual PersistentComponentState Service

The imperative `PersistentComponentState` service (`RegisterOnPersisting` / `PersistAsJson` /
`TryTakeFromJson`) is the escape hatch for complex serialization, runtime-computed keys, or
conditional persistence. .NET 10 adds `RegisterOnRestoring` for imperative control over how
state is restored (complementing `RegisterOnPersisting` for persistence). Use `[PersistentState]`
by default; drop to the service only when the attribute's behavior doesn't fit.

## Optimistic Updates & Debounce

For high-frequency interactions (Favorite/Follow/Ignore buttons):

1. **Optimistic local update** on click: take on what the button said it would do (`layer3.5-structure.md`
   §"An On/Off Button Hands On What It Said"), re-render immediately.
2. **2-second per-component debounce** (`UserStoryInteractionConstants.UserStoryInteractionDebounceMs`
   — lives in **Core**, not Server's `SiteConstants`, because `SharedUI` cannot reference Server).
3. When the timer fires, one API call for that one story, carrying the unsaved toggles alone: a bit the
   user did not click is sent as null and the server leaves it as stored, since the panel's copy of it
   may be old (`DEFAULTS.md` DF-0030). One flush at a time, since one button's older flush landing after
   its newer one would undo it.
4. **A refused flush rolls back and says why.** The
   panel keeps the last server-accepted state apart from the toggles still unsaved. Every accepted
   flush, one a newer toggle has overtaken included, moves the toggles it sent, and only those, into
   that state; a refusal (the story was hidden after the page loaded
   — raises stay guarded, see `.claude/rules/layers/services.md` — a throttle, an expired session)
   restores it and shows
   `ExceptionPresenter`'s message inline in an `ErrorAlert`. A toggle clicked while the refused flush
   was on its way keeps its own state. The message goes once a later save of what it is about is
   accepted, another control's included (`DEFAULTS.md` DF-0037), not only at the next click; a button
   that sends each press by itself takes no second press for the same thing while the first is on its
   way, which `SecondPressTests` of the unit tests checks. The same rule binds every self-contained-write composite
   (`FollowButton`, `VouchButton`): catch at the handler, never let the exception escape — an escaped
   one trips the page-level `CanalaveErrorBoundary` and replaces the whole page
   (`error-handling.md` §"Layered error boundaries").

5. **Adopt a changed parent value under what is unsaved; report what you saved.** Another component can
   write the same bits the panel owns — a recommendation card's Read It Later sets `IsReadItLater`
   (see `.claude/rules/features/recommendations.md`). The host then re-reads and passes the panel a
   new `State`, which its buttons must show. So in `OnParametersSet` the panel adopts `State` when it is
   **changed** from the last value it was given: an unchanged
   value (a plain parent re-render) is ignored, so already-flushed local toggles are never reverted,
   and a pending toggle stays on top of the adopted value, because the user's latest action here is
   in flight. In the other
   direction, after every flush the server accepted, the one it makes on disposal included, the panel raises
   `OnStateSaved` with its server-accepted state. What the host and its siblings do with the state in
   both directions is `DEFAULTS.md` DF-0006.

The debounce timer lives in the coordination composite (`UserStoryInteractionPanel`), not in
individual leaf buttons.

**Distinct from typeahead debounce.** `TagSelector`'s `DebounceMilliseconds` on
`CanalaveTypeahead` governs input responsiveness for
search-as-you-type — that timer lives inside the typeahead component itself.
`UserStoryInteractionDebounceMs` governs batching optimistic writes in a coordination
composite. Same word, two unrelated concerns, two different homes — don't conflate them or try to
unify the constants.

## Forcing a Child to Re-Seed via `@key`

Some children seed their working state **only once**, in `OnInitialized` — `TagSelector` copies its
`SelectedTags` parameter on init and never re-reads the parameter
again, by design (it owns the list afterward as the typeahead adds/removes). That's correct for the
steady-state case (a parent re-rendering with the same initial value shouldn't clobber in-progress
edits), but it means a parent that needs to **replace** the child's seed wholesale — after init, from a
new external source — can't just mutate the parameter and expect the child to notice.

`TagFilter.ApplySavedSelectionAsync` (loading a `SavedTagSelection`) is exactly this case: it
needs every `TagSelector` in the loop to visually
refresh to the new seed. The fix is **not** a bespoke "re-seed" method on `TagSelector` — it's Blazor's
standard idiom: give each looped `<TagSelector>`'s wrapper a `@key` that's unique per sibling (so
Blazor doesn't confuse them) **and** changes wholesale on the triggering action (so Blazor tears down
and recreates every instance, re-running `OnInitialized` with the fresh parameter). `TagFilter` composes
the key from `{tagType}-{generation}` — the type keeps siblings distinct; a `_selectionGeneration` int
bumped once per apply forces all of them to remount together. Reach for this pattern whenever a child
component is deliberately init-only-seeded (typeahead/editor-style "the child owns it after that") but
a parent later needs to hard-replace its contents from an external source. The key never changes with
the child's own changes, as one made of what it has selected does: each pick would make the child anew
under the keyboard's focus, which goes with it.

**When adoption beats a remount.** `UserStoryInteractionPanel` re-adopts a changed `State` in
`OnParametersSet` instead (§"Optimistic Updates & Debounce" item 5), and that is deliberate, not a
departure from this idiom. A remount disposes the instance, and this child's disposal *flushes* a
pending debounced toggle — a remount forced by the host's re-read would send that toggle early and leave
its refusal nowhere to show, since a disposal's flush only logs one. Adoption
takes the parent's value and leaves a pending toggle on top of it. Use the
`@key` remount for a child whose seed the parent must replace wholesale; use adoption for
a child with an in-flight write a remount would fire or drop. The two are independent of positional
reuse: a looped or re-pointed instance still needs `@key` on its item id
(`layer3.5-structure.md` §"`@key` on `@foreach` Over Stateful Children").

## Deferring DI Behind `AuthorizeView`

The wrapper/inner split for an `AuthorizeView`-gated component that injects services, why `@inject`
cannot be gated from inside the component, and that every new AuthorizeView-gated, DI-consuming leaf
uses the split from the start:
`.claude/rules/layers/components.md`.

**Consequence for testing:** a bUnit test exercising an *unrelated* surface that happens to compose a
wrapper like this needs only `this.AddAuthorization()` (defaulting to anonymous/not-authorized) -- it
never needs to register the inner component's services, because the inner component is never
constructed. Only a test that explicitly authorizes the viewer (to test the gated feature itself) needs
those service fakes registered too.

## Spoiler Comment State

`IsSpoiler` on `ChapterComment` — completion-gated reveal, ephemeral: it re-hides on every page
load. The story's author and the comment's own are asked nothing. `CommentItem` is the reference.

## Component Injection Rules

- **Inject interfaces, never `DbContext` or concrete services.**
- **Components are render-mode agnostic.** A component in SharedUI must work under both server and WASM.
- Use `RendererInfo.IsInteractive` only when genuinely needed:

```razor
@if (!RendererInfo.IsInteractive)
{
    <p>Loading...</p>
}
else
{
    @ChildContent
}
```

## Page Dispatcher: Entity Not Found (.NET 10)

Use `NavigationManager.NotFound()` in page dispatchers when the requested entity doesn't exist:

```csharp
@inject NavigationManager Nav

protected override async Task OnInitializedAsync()
{
    var story = await StoryService.GetDetailAsync(StoryId);
    if (story is null)
    {
        Nav.NotFound();
        return;
    }
    Story = story;
}
```

Replaces manual navigation to error pages. The framework routes to the designated Not Found page.

## Route-Parameter Dispatchers Reload in `OnParametersSetAsync`

When a page component's route template contains a parameter (e.g. `{StoryId:int}`, `{Tab}`), in-place
navigation between two URLs that match the *same template* — such as clicking chapter prev/next, or
switching a profile/bookshelf tab — **reuses the existing component instance**. The Blazor Router
intercepts the link and calls `SetParametersAsync` on the existing object; `OnInitialized{Async}` does
**not** re-fire.

Any data load that is keyed on a route `[Parameter]` therefore **must run in `OnParametersSetAsync`**
(guarded, see below), not only in `OnInitializedAsync`. Placing the load exclusively in
`OnInitializedAsync` compiles cleanly and works on the first visit, but silently shows stale content on
every subsequent in-place navigation.

### The required pattern (MessagesPage is the reference)

```csharp
private bool _initialized;
private int? _loadedConversationId = int.MinValue; // sentinel; no real id equals this

protected override async Task OnInitializedAsync()
{
    // ── One-time / identity work ─────────────────────────────────────────────
    // Auth resolution, user-id extraction, things that must NOT repeat.
    _currentUserId = (await AuthState).User.GetUserId();

    // ── First param-dependent load ───────────────────────────────────────────
    _initialized = true;             // before the load: a move during it starts its own
    await LoadDataAsync().UnlessOvertaken(() => _loads, Logger); // same method OnParametersSetAsync uses
}

protected override async Task OnParametersSetAsync()
{
    if (!_initialized) return;                    // the one-time work is still running
    if (RouteParam == _loadedRouteParam) return;  // skip unrelated re-renders (parent re-renders etc.)

    // Reset stale transient state, then reload; the load's plain assignment replaces _data.
    await LoadDataAsync().UnlessOvertaken(() => _loads, Logger);
}

private int _loads;

private async Task LoadDataAsync()
{
    int load = ++_loads;
    _loadedRouteParam = RouteParam;   // record the key at the start of the load
    _isLoading = true;
    DataDto? data = await Service.GetAsync(RouteParam);
    if (load != _loads) return;       // a later load owns the page now
    _data = data;
    _isLoading = false;
}
```

**Rules:**
- `_loadedXxx` cache field seeded with a sentinel value (`int.MinValue`, `""`, etc.) so the first real
  load is never accidentally short-circuited by an uninitialized default.
- `_initialized` holds a move back only while the one-time work runs: `OnParametersSetAsync` runs again
  once `OnInitializedAsync` has ended, and takes the move up then.
- **An answer is stored only by the load that still owns the page.** A move, a page turn, a sort or a
  filter can come while a load is waiting, and requests do not answer in order. So every load counts
  itself, keeps what it reads in locals, and asks whether it is still the last before it stores any of it,
  answers `NotFound()` or navigates. The list and the viewer's marks on it are stored together. A load
  that a click starts takes its turn the same way (`BookshelvesPage.HandlePageChanged`); one that adds to
  the list shown joins the turn it was clicked in (`SearchPage`'s `Give me more`). `OvertakenLoadTests`
  moves every page with a route parameter on in the middle of each of its loads, so a new page is covered
  without being listed; a load a click starts, and a write, gets its case in `LateAnswerTests`.
- **A default never lands on a choice made while it was being read**: `SearchPage` and `TreeSearchPage` seed
  the viewer's defaults only until a filter has been applied.
- **A late failure is dropped too**: `UnlessOvertaken` (`CatchSiteLogging`) logs one that comes after a
  later load has begun, which would otherwise put the error boundary over what the page shows by then. It
  reads the count as the load begins, so a load counts itself before its first await, and hands its number
  to the loads it calls, which count nothing of their own.
- **A write's answer asks whether what was written to is still shown**: the button hands on the id, or the open
  editor's own object, never the handler the one shown as the press comes (`layer3.5-structure.md` "A Button Hands On
  What It Was Drawn For"), and the handler copies what is typed there before the first await; after it change the page,
  leave it, or close the editor only when that is still the one shown. A refusal that comes once its dialog or panel is closed is
  told in a `NoticeDialog`, which gives back what was typed there (`layer3.5-structure.md` "Container Composite"); once the
  page shows something else and has no place for it, log it (`LogUnshown`, which logs
  a typed refusal too, since no one is shown it) in a first `catch (Exception ex) when (…)` clause. The busy
  flag is reset by the move and cleared by a write only for its own entity.
- **A write that ends in a navigation asks too whether its page is still there**: a handler outlives its page, and would
  take the reader off the page they have opened since. `Dispose` marks the page as left in what the handler asks
  already: it counts `_loads` once more (`GroupCreateEditPage`); where the handler asks only for the entity's id, or the
  page is made anew for another (`[NewAtEachAddress]`, below), a `_left` of its own (`CustomListPage`,
  `BlogPostEditorPage`). It goes on by `Nav.GoOnTo`, not `NavigateTo`, unless it loads the whole document: the header's bell
  tells the site's moves from the reader's by it, and a notification pressed since the save still opens. Of two
  notifications only the last one pressed opens (`NotificationPressed`). `LateNavigationTests` of the unit tests finds a
  navigation that asks nothing or is not a `GoOnTo`; each page gets its case in the one of the RazorComponents tier.
- **An accepted save closes or clears its box only as it was sent**: compare what the box holds with what was sent
  (`MyListsPage`'s new name), and where Cancel or another row's button stays open to a click meanwhile, count the
  box's openings too, for the refusal as well (`ModUsersPage`'s auto-approve form). What was typed or picked since
  is the next save's. A box that would offer again what is already saved takes no input until the answer
  (`ImportReviewPanel`), and neither does a rich text that the answer closes or clears, whose text the browser alone
  knows, nor an editor whose accepted save leaves its page; a form of several fields does the same or is compared. Such
  fields stand in a `SaveHold` (`SharedUI/Controls/`), whose `Held` is true from the press's first line until the
  answer, or until the page has gone, with `data-saves` on the button that saves unless it submits a form.
  `SaveHoldTests` of the unit tests finds a form, or a text of several lines, that stands in no `SaveHold`; nothing
  finds a button without its `data-saves`.
- **A re-read never takes a save off the page**: a component that shows its accepted saves without a read counts
  them, and a read during which one was accepted reads again (`NotificationBellInner.ReadAsync`).
- Extract the load body into a named method (`LoadDataAsync`, `LoadChapterAsync`, `LoadTabPayloadAsync`,
  etc.) so it is callable from both lifecycle points without duplication.
- When a single page has **two independently-keyed parameters** (e.g. `UserId` and `Tab`), only reload the
  portion that actually changed, and record what has arrived apart from what was asked for: a tab move
  during `ProfilePage`'s banner load would otherwise leave the page without its banner.
- A long form with a page of its own, as a story's, a chapter's or a post's, is not reloaded in place: its page
  carries `[NewAtEachAddress]`, by which the router makes it anew at each of its addresses, as for another page, and
  needs neither a reload in `OnParametersSetAsync` nor a field to compare the route with. It never loads the document for
  a move, which would take the header with it, and with that a notification pressed in the bell.
- `SearchPage` reloads the document for a move (`Nav.Refresh(forceReload: true)`), and renders Loading… until it
  unloads: its fields are too many to reset one by one.
- A link to the address the page already has sets no parameter, so nothing above runs. A form keeps what is typed
  in it that way, but a message in place of a create form the Write menu links to would stay for good: a refused
  create is told in its form, and a page that must take the form away listens to `LocationChanged`
  (`StoryEditorPage.HandleLocationChanged`).
- A child that takes its entity once, when it mounts, is `@key`ed on it; one that also loads for itself sits in
  an error boundary that is keyed instead (`TreeSearchPage`'s manual tabs; `error-handling.md`, the Section row).
- A component with a **create route and an edit route** (`/series/new` + `/series/{SeriesId:int}/edit`), served in place:
  see `.claude/rules/layers/components.md`.

**One-time work that MUST stay in `OnInitializedAsync` only (never repeated on param change):**
- Auth state → `_currentUserId` extraction (auth doesn't change mid-session).
- Default-tab redirects, bad-slug `Nav.NotFound()` on parse failure (the redirect itself fires the new
  nav; a repeat would double-redirect).
- Any resource that is invariant to route-param changes.

**`[PersistentState]` interaction:** if a page uses `[PersistentState]` with a `??=` first-load guard
for anti-flicker (e.g. `Story ??= await Service.GetAsync(StoryId);`), the `??=` is correct in
`OnInitializedAsync` (where prerender state may already populate the field), but a **plain assignment**
(`Story = await Service.GetAsync(StoryId);`) is required in `OnParametersSetAsync` for a new key —
otherwise the non-null persisted field short-circuits the reload. Give the loader a `restore` flag
(`StoryPage.LoadStoryAsync`, `ProfilePage.ReadBannerAsync`) rather than nulling the field first.

**Never null a model the markup dereferences before the reload replaces it.** When the router
navigates in place, the page renders once earlier in the same batch (the auth cascade re-supplies
it), which queues its `<PageTitle>`; the title's fragment runs in `HeadOutlet`'s section outlet
after `OnParametersSetAsync` has yielded and reads the page's state as it is then, so
`<PageTitle>@Detail.ListName</PageTitle>` throws into the page's error boundary on both render modes
while the page itself shows its loading branch. Keep the old model until the plain assignment
replaces it; the loading flag already hides it. `InPlaceNavigationHost` in the RazorComponents tier
reproduces that order.

**Transient UI state survives in-place navigation too** (see `.claude/rules/layers/components.md`).

## Parameters: DTOs and Primitives

**Pass the DTO** when a component renders multiple fields from it:
```razor
[Parameter] public StoryListingDto Story { get; set; } = default!;
```

**Pass primitives** when a component only needs one value:
```razor
[Parameter] public bool IsActive { get; set; }
[Parameter] public EventCallback<bool> OnToggle { get; set; }
```

Don't decompose a DTO into individual primitive parameters — that defeats the stable contract.

## Razor Attribute Quoting

**Inner double-quotes inside `@onchange="..."` terminate the attribute early and cause CS1525.**

If you write `@onchange="e => Cast((e.Value ?? "0"))"` the inner `"0"` closes the attribute — the
Razor parser sees the attribute end there and treats `))"` as stray characters, producing a cryptic
CS1525 parse error.

**Fix: use a block lambda and `int.TryParse` instead of a default-fallback literal:**

```razor
@onchange="e => { if (int.TryParse(e.Value?.ToString(), out int rv)) _myEnum = (MyEnum)rv; }"
```

This avoids any string literal inside the attribute value. The `int.TryParse` block lambda is the
canonical form for all enum `<select>` onchange handlers in this codebase (e.g. `AuthorSettingsForm`).

### Enum `<select>` — two valid patterns, never mix their halves

Why mixing them fails: `.claude/rules/layers/components.md`. The two coherent patterns:

1. **`@onchange` block lambda + numeric option values** (`value="@((int)v)"` + the `int.TryParse`
   lambda above) — the canonical settings-form pattern.
2. **`@bind` on the enum property + name option values** (`value="@type"` inside an
   `Enum.GetValues<T>()` loop) — `TagEditorForm` is the reference.

### Bool `<select>` — never `@bind` a bool with `value="true|false"` options

Why, and what to write instead: `.claude/rules/layers/components.md`. Reference: `PollEditorForm`.

### A field that writes on every input event uses `@bind:event="oninput"`

Never `value="@_field"` with an `@oninput` that writes `_field`, on a text field or a range
slider: on the circuit each render sends the server's older value back into the field while the
user is still typing or dragging, and fast input loses characters or steps. `@bind` marks the
attribute as one the event updates, so the renderer takes the browser's value instead. Side effects
go in `@bind:after` (`ResultsFilterPanel`, `CanalaveTypeahead`, `TreeSearchControls`).

### String parameters take attribute text literally

The trap, the rule and the sweep for it: `.claude/rules/layers/components.md`.

## Component Tier × Logic Summary

| Tier | Service Injection | Parameters | State | Lifecycle |
|---|---|---|---|---|
| Leaf | Never | DTOs for multi-field display, primitives for single values, EventCallbacks | Computed display properties from DTOs, trivial internal fields | None |
| Composite | Rarely (independent concerns only) | DTOs flowing through, configuration primitives | Coordination state (debounce, mode, dropdown open) | Rarely |
| Page | Always (primary data loading) | Route `[Parameter]`s only | Loaded DTOs with `[PersistentState]`, ViewModels for EditForm | `OnInitializedAsync` (one-time/identity) + `OnParametersSetAsync` (param-keyed loads, guarded — see "Route-Parameter Dispatchers Reload in `OnParametersSetAsync`"); loading/error states |
