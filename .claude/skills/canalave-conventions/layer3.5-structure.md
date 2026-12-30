# Layer 3.5 — UI Structure (Composition + Skeleton)

The markup skeleton: which child Razor components form the tree, what HTML elements exist,
what conditions drive `@if`/`@foreach`, how data flows through `[Parameter]` to children.
Decidable once the component system is known — before visual design.

## Composition Principles

### Data Flow: DTOs Through the Tree

DTOs flow from the page to children as `[Parameter]`. The page loads once; children receive and
render. Don't decompose DTOs into primitive parameters at the composition boundary.

**Context-specific augmentation** — when a parent has data that doesn't belong in the child's DTO
(e.g., `FavoriteDate` alongside a `StoryCard`), the parent renders it as a sibling, not by
contaminating the DTO or the child.

### Parent-owns-arrangement

Pages and pass-through composites control spatial arrangement of children. Children are
agnostic about their placement — they work the same in a 3-column grid and a 1-column stack.

### Responsive Structure — One Tree, Every Viewport

The site is one component tree for every viewport (`.claude/rules/layers/style.md`; the
architecture: `render-and-layout.md` §"Responsive Layout Architecture"). Pages load data AND render
their own markup; extract a child component for **reuse or coordination state**, never as a
single-consumer pass-through tier.

Express every viewport difference at the lowest rung of the adaptivity ladder that can carry it
(full ladder + the rung-3 trigger rule: `layer4-style.md` §"Responsive Adaptivity Ladder"):
CSS reflow → CSS capability queries → *(future, trigger-gated)* `ViewportState` cascade →
separate compositions only behind that trigger, at the smallest divergent subtree.

Merged pages are **desktop-composition-first with graceful narrow degradation** (sidebars stack below
content, tab bars wrap or scroll).

### Moderator-Only Pages

Desktop-focused surfaces: same single responsive tree as everything else, but no narrow-viewport
investment beyond not-broken. Applies to: Reports (`/mod/reports`), Story Submissions
(`/mod/submissions`), User Management (`/mod/users`).

## Component Hierarchy Patterns

### Leaf (no children)

No child Razor components. Only raw HTML elements. `@if`/`@foreach` driven by parameters.
`TagChip` is the example: its `TagChipDto` carries the raw `SpriteIdentifier` key, and the leaf
resolves the sprite URL at render via injected `ISpriteReadService` + `ThemeContext` (see
`layer2-services.md` §"Sprite URLs Are Resolved At Render Time, In the Component").

### Coordination Composite (manages state across children)

`UserStoryInteractionPanel` is the example. Its `State` flows in from the batch-loading parent —
the panel does NOT inject the read service; null is treated as all-false. N+1 rule: the page/deck
loads state in one batch query and passes each card its slice. It injects only the write service
(a self-contained write). Its icons are inline SVG, not a sprite URL — see `layer4-style.md`
"Interaction Icons Are Inline SVG".

### Pass-Through Layout Composite (arranges children)

`ChapterNavigation` is the canonical example. It is **injection-free** — all data arrives as
parameters; the dispatcher loads the TOC + version list once and passes them to both the top and
bottom instances. Navigation is plain `<a href>` links (Blazor's Router intercepts internal links in
both InteractiveServer and InteractiveWasm — no full page reload, no `NavigationManager` injection
needed here). The chapter-select and version-picker disclosures use HTML `<details>`/`<summary>` (no
Blazor state, no JS) so all links are always present in the DOM for bUnit testing regardless of the
native open/close state.

**Key rules this example establishes:**
- **`<details>`/`<summary>` for CSS disclosures** — native open/close, no JS/Blazor state.
  Apply `display: flex` to `<summary>` (via `flex` Tailwind class) to suppress the default
  browser marker triangle without needing `list-none` alone.
- **`<a>` for link variants; `<span role="link" aria-disabled>` for unavailable endpoints**, and
  a distinct accessible name (`NavLabel`) on each of two `<nav>` instances on one page — both with
  their reasons in `.claude/rules/layers/components.md`.
- **`aria-current="page"` on the currently-selected entry** in both the chapter dropdown and
  the version picker. Blazor renders `aria-current="@(condition ? "page" : null)"` as either
  the attribute (present, value `"page"`) or absent (not `aria-current=""`), matching
  the W3C pattern and making bUnit assertions on the attribute straightforward.
- **Version URL contract (spec §5.30.3):** primary version → clean URL (no versionOrder
  segment); alternate → append `/{VersionOrder}` (the ChapterContent's `SortOrder`). A link to the
  editor of one version names its number, the primary's too: without one the editor opens whichever
  version is the primary by then, which only a link to the chapter as a whole may do, such as its row
  in a chapter list.

### Container Composite (provides a visual vessel)

**`Modal` (`SharedUI/Dialogs/Modal.razor`) is the shared overlay primitive** every dialog/modal in
the app builds on. The shared part is **the shell plus the accessible name**, not the button row
(`Footer` stays a caller-supplied `RenderFragment`, which is what lets EditorView's Preview/Close
flow and ConfirmDialog's Confirm/Cancel flow both sit on the same primitive without either owning
the other's buttons).

Three choices worth recording so they aren't re-litigated:

- **`Title` is `EditorRequired` and non-nullable** (why: `.claude/rules/layers/components.md`).
- **`aria-label="@Title"`, not `aria-labelledby` pointing at the heading.** Under InteractiveAuto the
  prerendered and interactive instances are different component instances, so a generated heading id
  would change across the WASM handoff. `aria-label` needs no id machinery and is prerender-stable.
  The usual objection to `aria-label` over `aria-labelledby` — drift between the visible heading and
  the announced name — can't happen here, because `Title` is the source of both.
- **`Modal` never mutates `IsOpen` itself** — `Close()` invokes `IsOpenChanged(false)` and
  `OnClose()`; the parent always owns the open/closed state. This is what lets `ReportDialog`
  (private field, no two-way binding) and `ConfirmDialog` (`@bind-IsOpen`) both sit on the
  same primitive.

`ConfirmDialog` (universal — spec §5.30.9) is built **on top of** `Modal`, with its own
`@bind-IsOpen` contract. Backdrop click cancels (safe default before a destructive action);
`@onclick:stopPropagation` on the panel keeps clicks inside the dialog from bubbling to the backdrop.
From Confirm to its answer the dialog stays over the page and takes no press, Cancel and the backdrop
included, so its host's `OnConfirm` needs no check of its own against a second press and leaves the
dialog open until then: a host that closes it sooner has its page take no press meanwhile (`PollView`).
An account page has no circuit to open one: its form's submit button is a `ConfirmSubmit`
(`Server/Identity/Shared/`), the same `Modal` in a popover that the browser opens and closes itself.
Which presses ask: `DEFAULTS.md`; `UnaskedRemovalTests` of the unit tests finds one that does not.

**A confirm that needs more than Confirm/Cancel is a `Modal` consumer, not a `ConfirmDialog`
variant.** When the destructive action needs an input (typed confirmation), a confirm button that
stays disabled until that input matches, or extra actions offered first, build a feature dialog
directly on `Modal` and leave `ConfirmDialog`'s two-button contract alone for its consumers. The
example is `StoryDeleteDialog` (`SharedUI/Stories/`; the ruling it serves:
`.claude/rules/features/stories.md` §"Author story deletion (archive permanence)") — presentational
(no `@inject`); its filled-danger delete button enables only on an exact, case-sensitive match
against the **saved** title the page passes in (never the live form value: an unsaved title edit
must not become the confirmation string). **Match what the label shows:** the title renders in
normal flow, which collapses whitespace runs, so both sides are compared with every run (NBSP
included) collapsed to one space — a raw compare locks out a title saved with a double space. An out
that cannot work is replaced by a line saying why, never rendered dead: a taken-down story's dialog
offers neither of its two outs, Unpublish instead and a download (`IsTakenDown`). Backdrop dismissal is a Cancel, as in `ConfirmDialog`, and the typed
text is cleared whenever the dialog opens.

**A dialog that saves has a place for a refusal that comes once it is closed.** Either nothing closes it
while its save is on its way, a backdrop click included (`ConfirmDialog`, `StoryDeleteDialog`, `ComposeConversationModal`;
the closing handler asks `Busy` itself, since `disabled` reaches a circuit's browser a round trip late, and
a form that first reads its editor is busy from the press, as `MessageComposer.IsSending` says), or the
answer asks whether what it was saved from is still what is open, by a count of openings and closings, since the
same one can be opened again (`ReportDialog`, `TagDirectoryPage`). If it is not, the answer leaves the one open by then alone and gives a
refusal, naming what was not saved, to a `NoticeDialog` beside it, outside whatever closes, which logs it once
the page has been left. The text that went with what was closed goes to the notice too, which gives it back to
copy (`DEFAULTS.md` DF-0032). An inline panel follows the same rule (`ModSubmissionsPage` keeps its one panel where
it is while its save is on its way), also where the refusal itself closes it, its row or its page's subject being gone
(`GroupFolderManagementPage`, `ModUsersPage`), and one that goes because a reload finds its row gone gives its text back
as well (DF-0039; `SavedTagSelectionLoadFlyoutInner`). `ClosedDialogTests` of the unit
tests finds a `Modal` that does neither, not a panel; a new panel joins `GivenBackTextTests` of the component tests.

**An editor closes once its save is accepted, never before,** so a refused save leaves what was typed for it:
`RefusedTextTests` of the unit tests finds a handler that closes or empties one on the way. `ConfirmDialog`
closes itself after either button, which that scan does not see, so one that holds an editor (`VouchButton`)
wires an `IsOpenChanged` that changes nothing, which has it drawn again as its host's own flag says; the flag
goes when the save is accepted or the dialog cancelled, and the refusal is said in the dialog while it is open.

**Escape-key dismissal is deferred, not blocking.** `Modal` carries an ARIA `role="dialog"` and an
accessible name, but deliberately **no focus trap, no `aria-modal`, and no Escape handling** — that
is WU-A11y-Keyboard's scope. Do not add `aria-modal="true"` to a
`Modal` consumer ahead of that WU: it tells assistive tech the background is inert, which isn't true
until the trap exists.

### Owner-Conditional Edit Affordances on a Display Composite

A display composite that renders a list of items owned by a user — but is also consumed read-only by
non-owners — gates per-row mutation controls behind an `IsEditable` parameter rather than duplicating
the component into owner/viewer variants. `VouchList` (`SharedUI/Following/`) is the example: the
hosting page (the profile dispatcher) sets `IsEditable`; the composite itself has no service
injection and no knowledge of "is the current user the owner" — that decision belongs to the
dispatcher. The same pattern extends to any list whose items carry mutation controls only for their
owner (bookmark notes, custom-list entries, etc.).

**`IsEditable` is distinct from auth.** Setting it to `true` does not grant the service call — `OnRemoveVouch`
bubbles the `targetUserId` up to the dispatcher, which calls `IFollowingWriteService.RemoveVouchAsync`. The
button's *visibility* is `IsEditable`; the *authorization* to remove is enforced in the service
(`IActiveUserContext.UserId` must match the voucher).

### Third-Party Wrapper Composite

`EditorView` is Quill, which `rich-text-editor.js` makes over its markup, and has no `@bind-Value`. The toolbar is raw
`ql-*`-class markup (Quill reads the classes, not Blazor bindings), each button with its name; the
text it opens with seeds the **initial** DOM only — Quill parses it once at construction
(`OnAfterRenderAsync(firstRender)`), it is not a live two-way binding. Reading the edited HTML back out is
`EditorView.GetHtmlAsync()` and setting it after construction is `EditorView.SetHtmlAsync`. No event brings
the text to the component as it changes, so the
consuming form's `@ref` calls the read at submit time — pull-on-submit, not push-on-change.

A boolean `Compact` toolbar parameter was tried and discarded: Quill binds toolbar-button
listeners once, at construction, so changing the toolbar's markup later doesn't
retroactively rewire anything — a genuinely different toolbar needs `@key`-driven destroy/recreate,
not a runtime toggle inside one `EditorView`. A compact-toolbar variant, if ever built, rides the
adaptivity ladder's rung-3 trigger — not a device fork (when: `.claude/rules/layers/style.md`).

Preview is an **overlay popup**, not an in-place swap of the editor out of the tree — swapping
reflows the surrounding page every toggle (confusing) and would destroy/recreate Quill (losing
cursor/scroll position) for no reason. Quill stays mounted continuously; the popup renders
`RichTextView` on top of a dimmed backdrop.

**EditorView is universal** across ALL text surfaces: chapters, comments, author notes,
descriptions, recommendations, profile bios, blog posts, AND private messages. `EditorView` never
sanitizes its own output — see `layer2-services.md` "User HTML Is Sanitized Once, On Save — Never On
Display" and "The allow-list is the inverse of the toolbar".

**`TagSelector` composes the in-house `CanalaveTypeahead`:** the selector's chip list renders
*above* the input; the typeahead below it is sourced by a per-keystroke `SearchMethod`.
`CanalaveTypeahead` (`SharedUI/Controls/`) replaced Blazored.Typeahead, whose
programmatic-Value-clear bug crashed the WASM renderer (archived repo, Blazored/Typeahead#221) — see
`layer5-wasm.md` §"Blazored.Typeahead is REMOVED". Its header comment states its own design
constraints.

The load-bearing contract is **pick-fires-a-callback**: there is no bound value at all. The
typeahead clears its own input after every pick and raises `OnSelected`; the *caller* owns all
persistent selection state (here, the chip list).

**Contract deviation from the spec's literal wording, deliberate:** §5.30.4 says
`EventCallback<IReadOnlyList<Tag>> OnSelectionChanged` — `Tag` is the EF entity. The DTO Firewall
(`layer2-services.md` axiom 6) forbids that crossing the service boundary into UI, so the contract
emits `IReadOnlyList<TagChipDto>`. `TagSelector` stays type-scoped (one `TagTypeEnum` per instance)
and knows nothing of `Priority`/`StoryTag`; the consuming form maps `TagChipDto` → `StoryTagDTO`
with a priority.

### Ambient Viewer Settings via Cascading Slim Bags

Some settings are ambient and viewer-scoped — they apply to every instance of a component on the
page, regardless of which feature embeds it, and threading them through every intermediate composite's
`[Parameter]` list would pollute contracts that have nothing to do with the setting (e.g. `StoryCard`,
`CommentItem` shouldn't carry reader-display params just to relay them to a nested `RichTextView`).
The pattern: a layout-level ancestor reads the viewer's full settings object once, converts it to a
**slim property bag** holding only the fields the leaf needs, and provides that bag via
`<CascadingValue Value="@displaySettings">`. The leaf consumes it as a `[CascadingParameter]`,
nullable, with sensible defaults when no provider is present (anonymous viewers, or pages that haven't
wired the provider yet).

The slim bag is **not** a DTO — it never crosses the service boundary (the read service or page
loads the full settings object, e.g. `User.ReaderSettings`, and converts in-process). Naming carries
the distinction: `*Dto` types are minted for service-boundary transfer; slim bags fed to components
get a plain descriptive name (`ReaderDisplaySettings`, not `ReaderDisplaySettingsDto`). The full
settings object itself is not split to produce the bag — it stays one cohesive unit at the storage/
service layer; only the presentation layer narrows it. Each ambient concern gets its own bag sized to
its consumers — `ReaderDisplaySettings` (font/size/line-height/width/justify) feeds `RichTextView`;
a future behavior-settings bag (auto-load-next, collapse-threads, pagination size) would feed whatever
component owns that behavior, not get bolted onto the display bag.

## StoryCard and StoryDeck

`StoryCard`'s author byline is a **plain hyperlink, NOT `UserCard`** — spec §5.30.7, StoryCard is too
compact. Cover art: the stored URL (`CoverArtRelativeUrl`) is used verbatim (same discipline as
avatars), with a fallback on `@onerror`. Its caret items are optional `EventCallback`s gated by
`.HasDelegate`; consumers wire only what exists (mirror of `UserCard`).

`StoryDeck` owns the three-state pattern internally (see "Loading States"). Named "Deck" because a
deck is a curated ordered set of cards — avoids confusion with `StoryListingDto`. How it forwards an
unwired `OnReport`: `.claude/rules/layers/components.md`.

The deck holds a card whose menu is open until the menu closes, whatever takes its story off the list, for
what is typed in its Add to list. A host that reads its stories again keeps its side of that:

- it draws the one deck whatever the read brings: null `Stories`, or a deck in each branch of the markup,
  takes the card away;
- where it takes an emptied deck away, or puts a failure or its loading in its place, it keeps the deck, with
  an empty list, while that says `HasOpenMenu`, and draws itself again at `OnMenusClosed`
  (`RelatedStoriesSection`, `SearchPage`, the three tabs of the tree search);
- what it draws around a card, as an action below it, goes in `CardRow`, and leaves out for a held card what
  is about the stories listed (`ExploreTab`);
- where the read finds what the page is about gone, as a deleted list, the page stays as it was until
  `OnMenusClosed`, and for good if a later read finds it there again before that (`CustomListPage`, `GroupPage`,
  `ProfilePage`, `StoryPage`).

## `@key` on `@foreach` Over Stateful Children

A `@foreach` over components that hold per-item private state carries `@key` on a stable domain id:
Blazor matches child instances to items positionally, and a reused instance keeps its private
fields (the rule, and the corruption that set it: `.claude/rules/layers/components.md`).

`@key` changes the matching rule from positional to by-id. Blazor reuses the instance for the *same*
id (even if it moved slots), disposes instances whose ids disappear, and creates fresh instances for
new ids. The instance↔data identity is preserved.

The key goes on the row's outermost element, spelled in the loop itself: a component keyed inside an
unkeyed wrapper, or inside a fragment that a method draws (`@RenderRow(row)`), is made anew, and loses
what it held, when its row moves up. `UnkeyedRowTests` of the unit tests finds a component with state of its own or
handed a callback, a `<details>`, an `<option>` and a button marked `data-single-click` that a loop draws without such a key. A key
two rows share fails the render, so a list that grows by "Show more" is keyed only on what it holds once,
and rows that may share their id are keyed as `StoryCharacterRow` is. Where a page keeps what it holds
about a row: `DEFAULTS.md`.

An `<option>` that a loop draws is keyed by its value, whether or not its list can change (`UnkeyedRowTests` says why). A
choice that has left the list: `DEFAULTS.md`; one whose option comes back, as Relevance does with the search text, is held
behind what takes its place meanwhile (`ResultsFilterPanel`).

Re-adopting a *changed* parameter, as `UserStoryInteractionPanel` does (the rule:
`layer3-logic.md` §"Optimistic Updates & Debounce"; why it is not an `@key` remount: `layer3-logic.md`
§"Forcing a Child to Re-Seed via `@key`"), narrows the bleed
but **does not remove the need for `@key`**: a reused slot whose new story has an *equal* state (both
null, both all-false) adopts nothing and shows the old story's local toggles, and a toggle still
pending when the slot is reused flushes onto the new `StoryId`. Positional reuse stays a corruption
path; `@key` stays required.

### When `@key` is required

Indicators that a child holds per-item state:

- An optimistic cache (`_like`, etc.) populated once in `OnParametersSet` with an
  `if (field is null)` guard — the hallmark of the corruption pattern.
- Ephemeral reveal / menu flags (`_isRevealed`, `_menuOpen`, `_showSpoilerConfirm`).
- A disposable resource scoped per row (debounce `CancellationTokenSource`).
- A per-item error slot from the child's own write (`ReadItLaterRecommendationCard`'s `_error`) —
  reused positionally, one recommendation's refusal shows under the next.

A row with a button that takes it off the list or moves it needs one too, whatever the row is made of:
`DEFAULTS.md`. So does a component handed a callback, as `BlogPostCard` and `NotificationItem` are: its button reads the
row from a parameter when the press comes, and on a circuit that can be once the list has moved, so unkeyed it reports or
opens the row that stands in its place by then. Where two rows can share their id, the component copies the id beside its
button instead (`MessageItem`).

The same holds outside a `@foreach`: a **single** slot whose item swaps underneath it (Deep Dive's
floating panel re-pointing its `StoryCard` and recommendation card at the newly opened node) is
positional reuse too — key it on the item's id.

### When `@key` is NOT required (and why)

Two safe categories do **not** require a key, unless they are handed a callback:

**Pure-display leaves** — children whose *only* state is their `[Parameter]`s. Blazor overwrites all
`[Parameter]` values correctly on every positional reuse, so no bleed is possible. Examples:
`GroupCard`, `ConversationListItem`, a `TagChip` without its Remove. Keying them changes nothing
observable; prefer to omit so a key's presence signals "this row is more than its place" at a glance.

**Self-healing children** — children that *do* hold a private derived field but recompute it from
parameters on **every** `OnParametersSet` (no `if (is null)` guard). Example: `NotificationItem`
recomputes `_composed` unconditionally, so a reused instance fixes itself immediately. No bleed; its key is for its press.

The aggravating pattern that turns a positional reuse into a bug is exactly the `if (field is null)`
cache guard — it caches on first render and then ignores all subsequent parameter updates. If you see
that guard on a per-row field, add `@key` on the parent loop.

## `data-single-click`: a Double Click Counts Once

On a button marked `data-single-click` a double click counts once, and so does a key pressed twice or held down.
`SingleClickTests` of the unit tests finds two kinds of button without it: one that a loop draws and that writes,
and one whose refusal has the page read again and drop what can no longer be had, so that a second press would store
what is left; its header says which it passes over. A handler's own `_busy` check is still needed: it answers a press
that comes later than that, the first being still on its way. The row's `@key`, how a press names its row, and on which
event it acts: `DEFAULTS.md`.

## An On/Off Button Hands On What It Said

What a press on one does, and why: `DEFAULTS.md`. The markup copies the value beside the button
(`bool isPublic = Detail.IsPublic;`), the press hands on the other one (`@onclick="() => SetVisibilityAsync(!isPublic)"`),
and the handler returns where the component already holds it, and otherwise names it to the write (`SetLikeAsync(id, like)`);
a leaf raises it with the id (`CommentItem.OnToggleLike`). A lambda that names the field or the parameter itself reads it
only when the press comes. A row that is a record can be handed on itself, since it still holds what was drawn
(`AddToCustomListMenuInner`). `OnOffButtonTests` of the unit tests finds a press that hands on nothing; its header says
what it passes over. In a component test, `AsDrawn` presses a button as it was.

## A Button Hands On What It Was Drawn For

Something else can be open by the time a press comes: another entity, since the router keeps a page for the next address of
its kind, or another row's panel (what the press does then, and why: `DEFAULTS.md`). So the button hands on what it is for,
and the handler asks whether that is still shown before it touches the page's messages, flags and rows:

- An id is copied in the markup, as an on/off button's value is (`int groupId = Group.GroupId;`, `GroupPage`).
- What is typed or picked is never copied, since the press can carry the copy of an earlier render. It stands with its own
  busy flag in an object made anew for each opening, to which the fields are bound and which the button hands on
  (`SeriesCreateEditPage`'s `Opening`, `ModReportsPage`'s `ActionPanel`). Whether that object is still the open one also
  answers what a count of openings would. Its Cancel marks it, so that a Save pressed on it after that stores nothing;
  another's opening and a move to another address mark nothing (`ModReportsPage`'s `Closed`).
- A `ConfirmDialog` that a host opens for one row after another has the row as its `@key`: a press goes with the
  component it was made on, and the next row's question is asked in its place (`MyListsPage`). Never a new form, whose
  late Save would go with what was typed in it.
- A component that a loop draws and hands a callback: above, "When `@key` is required".

`LatePressTests` of the unit tests finds a button that hands on nothing on a page with a parameter in its address, and a
`ConfirmDialog` that has no `@key` and is not listed as asking about one thing alone; its header says what it passes over,
and the component tests of that name hold the rest.

## Rich-Text Editor Shells — Separate Leaves, Not a Shared Abstraction

`EditorView` (the raw Quill.js wrapper) is universal — see "Third-Party Wrapper Composite" above. The
**shell** wrapping it (save/cancel row, busy state, context extras) is *feature-scoped*, because each
rich-text surface adds different extras: `CommentEditor` a spoiler toggle, `RecommendationEditor` a
live minimum-length meter and **no spoiler** (deliberate, §5.6).

**Why not a shared `EditorForm` abstraction?** Don't extract a shared primitive for two consumers
with *different* extras — wait until a third consumer's shape clarifies what the shared part actually
is. The save/cancel/busy row is the only true overlap; the per-feature context extras (spoiler
checkbox vs. char meter) are the whole reason the shells exist. If a third shell (blog posts,
messaging, profile bio) proves identical to one of these, extract then — not now.

**Pull-on-submit** is the correct interaction across all shells: hold an `@ref` to the nested
`EditorView` and call `await _editor.TryGetHtmlAsync()` in the submit handler, sending nothing when it answers
null, since the editor then says itself that its text could not be read; a page whose handler already shows a
failure calls `GetHtmlAsync()`, which throws it. Never bind two-way.
On a circuit the text comes a round trip after the press, when something else may be open and the editors gone, so what
it is for is settled first: a page copies its route's id before it asks, a form of several editors asks them all before
it awaits one (`ChapterPropertiesForm.GetTextsAsync`; `LateTextTests` of the unit tests finds a handler that does either
too late), and a host of several shells gives each a callback that names its own entity, and the flags beside its text,
as drawn (`CommentSection`, `MessagesPage`), and one for a text that was not read before its shell had gone
(`MessageComposer.OnUnread`), which the host gives back in its notice. After a Cancel that closes the shell before its
text has come, nothing is sent, and nothing is said of it (`CommentEditor`). A host whose reload takes a shell away
with its row asks for the text as it goes, and gives it back too (`EditorView.TakeHtmlAsync`).
The press itself can come once the shell has gone (for which shells that counts, and why: `DEFAULTS.md`): the shell passes
`EditorView.OnLatePress`, leaves it out while a press is being answered, and has its button, marked `data-saves`, beside its
`SaveHold`, by which `save-hold.js` knows that nobody heard the press.
The owning composite (never the shell leaf) sanitizes and persists.

## Chapter Versioning — Progressive Disclosure

`ChapterContent` rows are **live alternates**, not revision history — one is the reader's default
(`Chapter.PrimaryContentId`). The guiding principle: **the version concept is invisible until a
second version exists.**

**"Primary" badge driven by `IsPrimary` DTO field, never by `SortOrder == 0`.** The primary can
change; SortOrder is stable identity within a chapter's version list and should not carry semantic load.

**Rating floor invariant:** a version's effective rating must be ≥ the story rating. An M story
is mature throughout; a T story allows T or M versions, not E. NULL = inherit story rating (always
passes the floor). The **primary** version's effective rating must equal the story rating (naturally
satisfied by NULL/inherit) — guarantees any reader who can see the story can always read its primary
chapters without a content-gate block. So a story is not rated below a primary version that has a rating of its
own: the refusal names the chapter, and that version's editor offers the picker, which it otherwise hides for the
primary, to take the rating away.

## CommentSection — Multi-Context Dispatch

`CommentSection` (SharedUI/Comments/) is a coordination composite that dispatches to the correct
comment thread based on which context parameter is set. Exactly one of `ChapterId`, `BlogPostId`,
`GroupId`, or `ProfileUserId` must be set — validated via a guard in `OnInitializedAsync`
(compile-time enforcement is impractical for optional int parameters).

On a profile, the **wall** is a dispatcher decision: `ProfilePage` renders `CommentSection` unless
the owner's `AllowProfileComments` is `Nobody` (the owner always sees it, and is told that nobody else
does). There is no `AllowComments` parameter on `CommentSection`. **Reading and posting** are
service-enforced (`layer2-services.md` §"`AllowProfileComments` Gate").

## Notification Presentation Model — Static Presenter + Per-Type Templates

Notification visuals follow the static visual-metadata class precedent of `BookshelfTabVisuals` /
`UserStoryInteractionVisuals`. `NotificationCategoryVisuals` maps each category to its icon, accent
and label; its labels and sort-order mirror the seeded `NotificationCategory` table (no service
exposes category names), and its **icons reuse existing constants as the single source of truth**
wherever a concept already has one. `NotificationPresenter` composes each notification's text from a
per-`NotificationTypeEnum` template, with a fallback (`"Someone"`/`"A user"`) when `SourceUserName`
is null — the source was deleted via SET NULL. **The DTO carries data; the UI owns copy** — message
text is never stored.

**`NotificationBell`** uses the **UserCard caret pattern**: `relative` container + toggle button
+ `@if (_open)` `absolute top-full z-10` flyout panel. NOT the `fixed inset-0` modal pattern.

## Filter-Axis Component Pattern

**The unit of reuse is the individual filter axis, not the assembled panel.** The assembled
`ResultsFilterPanel` is one *assembler* of the axes; a page can assemble its own subset directly
(Explore's filter disclosure does).

**Manual tree search:** the edge-type toggles remain the *primary* scoping mechanism for both manual
tabs; the filter axes narrow **within** them, never replace them. Where they apply:

- **Deep Dive — never filtered** (`.claude/rules/features/discovery.md` §"Manual-tree-search
  candidate-pane filtering").
- **Explore — filtered on USER anchors only** (`TagFilter` + `ShipFilter` +
  `UserStoryInteractionFilter`; no FTS, no sort). On a **story** anchor no section is story-valued:
  Author and Favorited-by are `UserCardDto`, and every Recommendation-family row's story *is* the
  anchor — so story filters there would be inert at best and would blank the whole pane whenever the
  anchor itself failed the filter. The filter disclosure therefore swaps in and out with the anchor,
  exactly as the edge-toggle row already does.

Axis components: **emit on every change; never know about `StoryFilterDto`, sort, decks, or graphs.**
The assembler (panel or tab) buffers each axis's emitted slice in `@code` and fires one batched
apply (via an "Apply Filters" button). **The Apply discipline is per-control-kind, not per-page:**
axes that change query *breadth* (tags, ships, interactions) always batch behind Apply — live
re-filtering would relayout the result set on every keystroke. Explore's **edge toggles** apply
instantly and deliberately do not: they gate which *sections* render, a cheap and visibly reversible
change the viewer reads as a checkbox, not a search.

### `TagFilter` (SharedUI/Tags/)

Include/exclude grouping over one or more `TagSelector` instances. Owns the two id-sets and
**cross-dedup** (a tag present in included cannot also be excluded and vice versa).

### `ResultsFilterPanel` (SharedUI/Discovery/)

Coordination composite. **Injection-free. No ViewModel** — `@code` holds buffered axis selections.
The host supplies `AvailableSorts`: never the §5.3.3-excluded sorts; include `Relevance` only when
`TextQuery` is non-empty. The apply button reads **"Apply Filters"** (label never "Search" —
misleading when the source is already determined by the parent); on Apply the panel builds a
`StoryFilterDto` and raises `OnSearch`.

The panel does **not** know which source the parent is querying — it raises a DTO and stops there.
Page-level composition: `ResultsFilterPanel` + `StoryDeck` are kept separate and wired at the
page/dispatcher level. Do **not** bundle them into a shared composite (spec §5.27 explicitly
rejected a bundled `UserListPage`; `StoryDeck` is also used without any panel at all).

#### Seed state vs. live fetch in filter components

The rule these components follow — "the panel is injection-free" is not a blanket composite rule:

- **Live fetch-on-user-input lives where the input is.** A component that queries in response to
  typing or rendering injects what it needs: `TagSelector` (`ITagReadService` typeahead +
  `ISpriteReadService`), `TagChip` (sprite resolution), `ShipFilter` (its *inline* character
  typeahead, `SearchTagChipsAsync`).
- **Seed / initial state is resolved by the page dispatcher and passed down as parameters**
  (`SearchPage.ResolveTagChipsAsync` → `InitialIncludedTags`/`InitialExcludedTags`). The dispatcher
  already holds `ITagReadService`; the axis components must not re-fetch what they were handed.
- **Page size is a seed too, and the one the interaction guard never freezes.**
  `StoryFilterDto.PageSize` reaches `ResultsFilterPanel` through `InitialFilter`. The dispatcher
  resolves it from the viewer's `ReaderSettingsDto.DefaultPaginationSize` (signed-in viewers only:
  anonymous viewers keep the DTO's 20, and the WASM settings read requires auth) in
  `OnInitializedAsync`, before the first listing load, on both render passes, through
  `ReaderSettingsSeed.GetViewerReaderSettingsAsync`. The read is
  best-effort, like `ReaderDisplayProvider`'s: a failure (a WASM tab whose cookie expired after
  prerender answers 401 → `SessionExpiredException`) logs at Warning and keeps 20, because a
  page-size preference must never take down the page around it. The same holds for
  `SavedTagSelectionLoadFlyoutInner`'s sort read, which renders inside these pages' `TagFilter`. The
  panel copies the page size in `OnParametersSet` **before** the `_userHasInteracted` early return,
  because no panel control edits it, and echoes it on Apply; it never writes a literal. A
  device-local restore keeps the viewer's size, since the snapshot stores ids only. `SearchPage`,
  whose panel takes an Apply before that read has answered, waits for it in every load of stories
  (`SizePagesAsync`), and the flyout, which can be opened before then, in the load of its list, unless
  a sort was picked meanwhile.
- **Every interaction-mark read a page or section makes goes through `UserStoryInteractionMarks`,**
  never the read service directly. An expired session's refusal (`SessionExpiredException`) logs at
  Warning and the stories render unmarked, or `StoryPage`'s re-read after a recommendation's save
  keeps the page's copy; any other failure goes on to the caller, because it is a fault, and an unmarked
  panel would show the viewer that their marks are gone.

Consequences worth stating: `ResultsFilterPanel`, `TagFilter` and `UserStoryInteractionFilter`
inject **nothing** — the first two because they delegate every live query to leaves, the third
because it needs no data at all. `ShipFilter` injects **only** for its typeahead; it never resolves
its own seed. Do not "fix" `ShipFilter` by removing its injection (its typeahead would break), and
do not add injection to `ResultsFilterPanel` to resolve seeds (the dispatcher owns that).

### Search Page (`/discover`)

`Sort = Random` is the initial default (page is never blank on load).

**Bookshelf narrowing pattern:** when `ResultsFilterPanel` is used for *narrowing* (not
discovery), the dispatcher first computes a **candidate ID set** (e.g. all story IDs the user has
favorited via `IUserStoryInteractionReadService.GetBookshelfStoryIdsAsync`), then passes
`restrictToStoryIds` to `IStoryReadService.GetListingsAsync(filter, restrictToStoryIds)`. The panel's
tag/text/sort selections narrow within that set. The candidate set is the outer constraint; the content-
rating global filter still applies inside `GetListingsAsync` — never duplicated in the bookshelf query.
The `ResultsFilterPanel` is unaware of the candidate constraint; the dispatcher owns the two-step
composition. `ProfilePage`'s story tabs follow the same pattern.

### Unified Tree Search Page — Automatic Tab

`TreeSearchPage` (`SharedUI/Discovery/`) is the data-owning page for spec §5.26's Unified Tree
Search Page: it resolves the root entity and renders its tab strip (Automatic, Explore, Deep Dive).

**Automatic tab controls** (`TreeSearchControls`, injection-free, emits a buffered
`TreeSearchRequest` on Apply — same batched-Apply discipline as the Filter-Axis pattern above,
since live re-filtering would relayout results as the edge/degree selection changes):
- `IncludePaths` is **never a raw checkbox** — the UI auto-derives it from the edge selection
  (`true` only when selected edges ⊆ {HiddenGem, AuthorSpotlight}) so it can never send the
  service's rejected combination.
- `ResultsFilterPanel` (tags/FTS/interaction) is reused alongside the tree controls — see
  `layer2-services.md` "Tree Search — Automatic Tab Composition" for how the panel's
  `StoryFilterDto` composes with the traversal server-side via `ITreeSearchReadService.SearchAsync`.

**Results** reuse `StoryDeck` plus a degree badge per card and, on chain-of-trust results only, a
**path chip**. **Render both — story AND user hops, with real usernames**, each a clickable link.
§5.4's "graph never reveals identity" protects exactly one thing: anonymized *hidden*-favorite
contributors, whose reach is merged into the mart's indistinguishable `Favorite` edge. A
chain-of-trust path (Hidden Gem, Author Spotlight) carries no anonymized contributor — every hop is a
public, human-conferred, curated act (a self-designated gem, or an author publicly rewarding a
recommender) — so identity is safe and informative to show. The same reasoning is why Manual Tree
Search (below) renders every node with a real name.

### Manual Tree Search — Explore & Deep Dive

Manual Tree Search is **two distinct interactive paradigms**, not one graph view — both share the
`TreeSearchPage` shell's root resolution and both are entirely client-driven, stateless-pivot
(each node selection is a fresh server query; no traversal state persisted server-side).

**Privacy note (do not reintroduce anonymization here):** every edge available in manual is a
genuinely public action (manual excludes hidden favorites entirely, unlike Automatic). Every node
— story or user — renders with real, clickable identity. See the Automatic-tab path-chip note above
for why this isn't a contradiction of §5.4.

#### The shared tree canvas

Both tabs render the curated tree as a **2D top-down node-link diagram** — NOT a nested/indented
DOM-outline (`<details>`/list) structure. **Tidy-tree layout in C#**: deterministic,
Unit-tier-testable math, recomputed only on structural change. Nodes are a shared compact
**node-chip leaf**. The two pane *arrangements* are separate composites (Explore's embedded pane vs.
Deep Dive's full-viewport canvas — structurally different).

**Per-frame gestures live in a thin JS module, never on the circuit** (`manual-tree-search.js`):
CSS-transform drag-to-pan + zoom on the canvas, drag/resize for Deep Dive's floating panel.
Structural changes (pivot, add-node) go through Blazor normally — they're server queries anyway.
localStorage, through `DeviceStore`, persists **IDs + edges only** (one document per (mode,
root, viewer)); display data rehydrates on load via the existing batch reads, and entities the viewer can no
longer see prune silently.

**Edge selection is per (edge, direction) pair — every pair independently toggleable in BOTH
modes** (shared toggle-pill control). "Recommendation from a story" (who recommended it) and
"Recommendation from a user" (what they recommended) are different traversal semantics — never
one flag reinterpreted by anchor type. Author(story→author) and Pinned(user→story) are toggleable
too — never hardcoded on (Author×Pinned composes into an identity round-trip on any self-pinned
story; toggles are the escape).

#### Explore tab — coordination composite, two-pane

A **persistent, client-curated tree canvas** the user builds by hand, beside a **disposable,
stateless "candidate results" pane** for the currently-selected node's neighbors. Injection-free —
data flows from `TreeSearchPage` exactly as the Automatic tab's controls do.

- **Section model** (results pane) — one section per underlying table, NOT a ranked/deduped stack;
  every section toggle-gated (none hardcoded on). Unbounded sections are paged per section. One
  pivot = ONE service call returning all sections (`ManualTreeNeighborsDto`); direction is enforced
  by two request types (`StoryNeighborsRequest` / `UserNeighborsRequest`), not flag naming.
  - **Recommendation family** (either anchor) — one query against `recommendations`;
    Recommendation / Hidden Gem / Author Spotlight toggles only widen or narrow its `WHERE`
    clause; a row matching multiple flags shows **once**, badges stacked.
  - **Favorite** — always its own section (separate table; a target can legitimately also appear
    in the Recommendation family section — two independent signals, not a duplicate to dedup).
  - **Authored** (user anchor only) — the user's Pinned Story, if set, is badged and always sorted
    first within this list — not a separate section.
  - **Vouch** (user anchor, forward direction ONLY — never from a story anchor; incoming vouches
    are owner-private per §5.8) — its own section, a distinct mechanism (voucher → vouchee → their
    stories), not foldable into anything else.
- **Card reuse, not bespoke cards.** Story-valued results render the real `StoryCard`, in a `StoryDeck`
  per section (triage — favorite/Read-It-Later/Ignore — stays the primary action, unchanged; **no immediate-hide on
  triage**, since this pane is stateless/disposable, unlike a persisted deck). User-valued results
  render the real `UserCard`. **"Add to tree" is a composed sibling action** (per
  "Context-specific augmentation" above) — rendered alongside `StoryCard`'s triage row
  (co-important, NOT in the caret menu), and the **primary** action for `UserCard` results (which
  have no triage equivalent).
- **Filter disclosure — user anchors only.** Composes `TagFilter` + `ShipFilter` +
  `UserStoryInteractionFilter` as **individual axes** (not `ResultsFilterPanel`, which also carries
  FTS and sort — neither wanted here: sections keep their settled orderings). The tab buffers each
  axis's slice and emits one `StoryFilterDto` on Apply, which resets per-section paging and re-runs
  the pivot.

#### Deep Dive tab — coordination composite, full-viewport canvas + floating panel

Same stateless per-node pivot as Explore — **not** a recursive or auto-expanding server
traversal. Deep Dive's defining trait is momentum where Explore's is deliberateness:

- **Clicking a node is the ONLY gesture** — it selects the node (info display) AND auto-adds its
  whitelisted bounded connections in the same action. No separate "add" step, no "Explore more"
  button, no blocking modal (every walkable edge is ≤5 or 1, so bulk-add is always safe).
- **Anti-bounce guard:** auto-add skips a child whose entity equals the clicked node's *parent's*
  entity — kills the default A→B→A ring (pinned story → author → same user) independent of the
  toggles. Deeper cycles / cross-branch duplicates remain allowed (dedup stays per-node, per the
  path-reflecting design).
- **Edge whitelist** — exactly the four (edge, direction) pairs whose immediate result is ≤1 or
  ≤5.

#### Pinned Story (`User.PinnedStoryId`)

Exactly one self-chosen story per user. Fills the structural gap that let the Hidden Gem chain
self-sustain via the free `AuthoredBy` story→author connector, but which Author Spotlight lacked (no
bounded way back from a spotlighted recommender to a story). Rendered as a badge on the Authored
section's matching entry (always sorted first when present), never as its own section — same "flag on
a superset row" pattern as Hidden Gem/Spotlight badges within the Recommendation family.

## Conditional Rendering Patterns

### AuthorizeView Gates (authentication + roles only)

`<AuthorizeView>` is for **authentication and role gates** — "is anyone logged in?" or "is the viewer
a moderator?" (`<AuthorizeView Roles="Moderator,Admin">` around a mod section embedded in an
otherwise-public page). It reads Blazor's cascading `AuthenticationState` and cannot express
identity-equality against a specific entity's owner id.

### Owner-Conditional Edit Affordances (inline @if, no component)

**Ownership is identity-equality, not a role.** The pattern — established by `CommentItem`,
`UserStoryInteractionPanel`, and `VouchList` — is a **plain `@if` on a page-computed ownership bool**,
never a named component and never `AuthorizeView`.

Rules:
- The **dispatcher / routable page** resolves `CurrentUserId` from `[CascadingParameter] Task<AuthenticationState>`
  and compares it to `entity.AuthorId`. Components receive the pre-computed bool (`IsOwnComment`,
  `IsOwnStory`, `IsEditable`). **SharedUI components never inject `IActiveUserContext`** (the rule,
  its reason and its exceptions: `identity-and-authorization.md` §"The two identity sources").
- **Security lives in the write service**, not in the `@if`. The UI affordance is visibility only;
  the service gate (identity-equality against `IActiveUserContext.UserId`) is the actual control
  ([`ServerCommentWriteService.EditCommentAsync`](../../../TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs)).
- **There is no shared "edit button" or `AdminControls` component.** Spec §5.17's `<AdminControls>`
  reference is stale — that component does not exist and should not be minted. Affordances differ per
  entity (link to edit page vs in-place swap) and are one-liners.
- **Moderation is a separate code path**, never an `OR` branch on the author gate.
  `IActiveUserContext.IsModerator/IsAdmin` are query-shaping hints and explicit mod pages, not a
  pass-through into the author's ownership check.

### Loading States

The three-state pattern (loading / empty / populated) appears on every data-driven surface.
**`StoryDeck` owns its three-state internally** — the hosting page passes nullable `Stories`
(null = loading, empty list = no results, populated = grid) and the deck branches. For other
data-driven surfaces where a purpose-built deck component doesn't exist (e.g. a simple comment list,
a single-column notification feed), the three-state is expressed inline at the page:
`@if (_items is null)` → loading, `else if (_items.Count == 0)` → empty, else the `@foreach`.

## Composite Introduction Criteria

Introduce a composite only when one of these is true:
- **It has children** (a leaf by definition cannot).
- **It manages coordination state** spanning multiple children.
- **It appears multiple times** with identical structure.
- **It wraps a third-party component** needing Blazor adaptation.

If something only appears in one place and has no coordination logic, it belongs inline in its
parent — extracting it adds indirection without value.

## Profile Page Composition

Each tab has a distinct layout — comments and story decks are **never on the same view**.
`BlogPostCard`'s owner Edit link is a **sibling** of the title anchor (not nested — invalid HTML).

## Story Editor — Structured Tag Authoring

`StoryPropertiesForm` and its sub-components are **presentational** (no `@inject` for I/O services —
all I/O via parameters and callbacks) so they are bUnit-testable; `StoryEditorPage` owns the `StoryPropertiesViewModel`, populates it on edit-mode
load, and maps it back to DTOs on submit. The cover is never on the submit DTO
(`.claude/rules/features/image-storage.md` §"Blob cleanup ownership").

- **Character and Setting — picker-plus-wrapper pattern:** one `TagSelector` for the catalog pick;
  each selected chip spawns its own presentational entry sub-component (`CharacterEntry`,
  `FlatTagOverlayEntry`).
- **Pairing builder — no TagSelector.** It sources its member list from the story's **own**
  selected characters, not from the catalog. Minimum 2 members per pairing enforced at service layer
  (not in the component itself). Component-level guard: disable "Add pairing" button when fewer than
  2 characters are selected.
