# Layer 4 — UI Style (Visual + Layout)

Tailwind utility classes, sprite resolution, responsive variants, images, conditional class
expressions.

> **Tailwind version note:** the project uses **Tailwind v4, CSS-first configuration** — tokens live
> in an `@theme {}` block inside `TheCanalaveLibrary.Server/Styles/app.css` (the input stylesheet),
> not in a `tailwind.config.js`. Spec §2.1 and the original Axiom 9 phrasing describe the older v3
> `tailwind.config.js` model.

> **Bootstrap debris warning:** the original ASP.NET template and the Identity scaffold left
> Bootstrap/template classnames throughout the tree — `top-row`, `page`, `sidebar`, `bottom-nav`,
> `nav-pills`, `btn-lg`, `btn-danger`, `form-floating`, `alert alert-warning`, `text-danger`,
> `row`/`col-lg-*`, etc. Bootstrap's stylesheet was removed, so **most of these classes render
> nothing** — they look like real, working markup but apply zero style. **Never copy a classname
> from a neighboring element or an existing file without verifying it's an actual Tailwind utility
> or a token defined in `app.css`'s `@theme` block.** This applies even to "just wire up the
> markup, no styling needed" work — that phrase means *no new visual design decisions*, not *license
> to paste whatever classname is already on the nearest `<div>`*. Use real Tailwind layout utilities
> (`flex`, `gap-`, `px-`/`py-`, …) for the skeleton instead. The Identity pages have no exception
> (`.claude/rules/layers/style.md`).

## Prerequisite: Design Tokens

The tokens are the `@theme {}` block in `TheCanalaveLibrary.Server/Styles/app.css`, grouped by
element role in its comments. That they are locked, and the contrast policy for all text:
`.claude/rules/layers/style.md`.

- **Radii:** `rounded-xl` cards, `rounded-md` inputs, `rounded-full` chips/avatars.

`/dev/design-gallery` (Development-only) is the living composition reference for every recipe.

## Element Roles (design constitution)

Every visual element has exactly one **element role**; the element role determines its ground,
border, ink, and states. The seven element roles and the choices ratified about them are in
`.claude/rules/layers/style.md`.

> **Terminology note:** this file's "role" and HTML's `role="dialog"`/`role="group"`/etc. ARIA
> attribute are unrelated vocabularies that happen to share a word. This file says **"element
> role"** for the design-constitution concept and **"ARIA role"** for the HTML attribute — never
> bare "role" where either could be meant.

- **The mechanical test: rendered via RichTextView/EditorView → Content Surface; anything else →
  Container/Wayfinding text**, snippets/excerpts of UGC shown in listings included. No third role
  is needed for capped fields.
- **Content Surface** is encoded once, in the `ContentSurface` wrapper with a closed variant set;
  owners choose variant and placement, never invent a treatment. The frame treatment is the
  future Theme/ReaderSettings hook (the games' own "Window Frame" option).
- **Comment decomposition:** a comment is a Container header (author link, avatar, timestamp,
  action row — site-created metadata) + a Content Surface body. Same decomposition applies to
  recommendations and vouches.
- **Feature accent colors are tokens.** Rationale: identical usage patterns keep working
  (utilities, the `--accent` inline var, svg fills) while the colors join theme overrides (future
  dark mode = plain CSS re-valuing of the same variables under a `[data-theme]` selector — `@theme`
  itself never changes), contrast tooling, and the token-existence check.
- **Tag-type chips must hold their identity on the beige Container ground:** the
  distinguishable-hues rationale survives; the specific pastels don't — they wash out on the beige
  Container ground.
- **Control color families:** `action`/`action-hover` are light FILLS carrying dark `--color-text`
  ink (inviting, not dark green); `action-ink` is the TEXT-shaped form — links (links stay green,
  not hyperlink blue), active/selected text states, the focus ring, outline-button text. Membership
  test for any new button: "is this the mission, or is this plumbing?" Everything not mission is
  `action`.

**Design intent:** spec §2.1's (`canalave_library_unified_spec.md`), anchored specifically in Gen
4/5 (the generation with the most prolific fanfiction and the strongest in-game storytelling; the
palette: `.claude/rules/layers/style.md`). Themes (the `Theme` entity / sprite system) support
different visual flavors without database changes — distinct from this Tailwind color palette,
which is the one fixed site look.

### Consuming tokens in classes: `-(--token)`, never `-[--token]` (Tailwind v4)

The paren form, the bare-name trap and the failures behind both: `.claude/rules/layers/style.md`.
The compiled `wwwroot/app.css` is the place to confirm a token class actually emits `var(--…)`.
bUnit tests must also assert the paren form when a class assertion is unavoidable (see
`ConversationListItemTests`; note parens are invalid in a CSS *selector*, so bUnit lookups use an
attribute-substring selector — `[class*='text-(--color-text-muted)']` — see `UserCardTests`).
Rebuild CSS with `npm run css:build` in `TheCanalaveLibrary.Server/` after class changes.

## Outer Margin Rule (Non-Negotiable)

Components own their internal padding but **never** their outer margin. Parent containers control
spacing between siblings via `gap`.

**Forbidden on component root elements:** `mt-`, `mb-`, `mx-`, `my-`, `m-`.
**Allowed on component root elements:** `p-`, `px-`, `py-` (internal padding).
**Parents use:** `gap-`, `space-y-`, `space-x-` for child spacing.

**Rationale:** A component with `mb-6` inside a grid with `gap-6` produces doubled bottom spacing.

## Where Style Lives by Component Tier

| Tier | Style Weight | What It Contains |
|---|---|---|
| **Leaf** | Full | All visual identity. Colors, typography, borders, shadows, hover/focus states, transitions, sprite rendering, conditional class expressions for active/inactive/disabled states. |
| **Composite** | Light | Layout arrangement (`flex`, `grid`, `gap`, column spans). Container visual framing if the composite is a vessel (card surface, section border). Responsive breakpoints that change child arrangement. |
| **Page** | Near zero | Possibly a minimum height or page-level loading skeleton. No visual identity. |

## Parameter-Based Variants, Not Class Overrides

Tailwind class conflicts from parent overriding child are unpredictable (stylesheet order, not
markup order). Components expose typed parameters for variation:

```razor
@code {
    [Parameter] public bool Compact { get; set; }
    [Parameter] public string? AdditionalClass { get; set; }
}

<div class="@(Compact ? "p-2 gap-2 text-sm" : "p-4 gap-4") rounded-xl bg-surface @AdditionalClass">
```

`AdditionalClass` is for additive-only use: extra margin from parent, width constraint, `hidden`
toggle. Never for overriding internal styles.

## Conditional Classes

For complex conditional classes, extract to a computed property (`UserStoryInteractionButton`'s
`ButtonClasses` is the pattern).

## Sprite Resolution

Sprite-bearing DTOs (e.g. `TagChipDto`) carry the **raw `SpriteIdentifier` key** — not a resolved
URL. The rendering leaf `@inject`s `ISpriteReadService` and resolves at render time, using the theme
slug and animation preference cascaded from `ThemeContext` (`TagChip` is the pattern). See
`layer2-services.md` §"Sprite URLs Are Resolved At Render Time, In the Component" for the full
rule — including the no-cross-user-cache consequence and the ThemeContext plumbing.

## Avatars Are Stored URLs, Not Sprite Keys

A user's profile picture is **not** theme-pack art resolved via `GetSpriteUrl`. `User.ProfilePictureRelativeUrl`
is a user-uploaded blob path stored directly on the entity — the producing read service copies it into
the display DTO verbatim (e.g. `UserCardDto.AvatarUrl`). `ISpriteReadService.GetSpriteUrl` plays no
role for a user's own avatar; it would only apply if a feature ever needed a **themed default
placeholder** for users with no upload, and that's the producing service's call to make, not the
leaf's. The leaf (`UserCard`) just renders whatever `AvatarUrl` it's given, falling back to a static
`wwwroot` placeholder asset when null.

Still governed by the "never inline SVG" rule (avatars are image assets) and the `rounded-full` radius
convention.

## Out-of-Band Asset Images Always Carry an onerror Fallback

Every out-of-band `<img>` (sprites, badge icons, avatars, cover art) handles a miss in markup; the
rule and its reason are in `.claude/rules/layers/style.md`. Three sanctioned shapes, picked by what
the element means:

1. **Fallback chain** when a lesser variant is still meaningful — sprites: `data-static`,
   `data-unknown` and the `data-sprite-fallback` marker (no inline `onerror`: `security.md`'s
   delegated listener dispatches to `spriteFallback`), which walks animated `.webp` → static `.png` →
   `unknown.png` and then stops. Every step's URL comes from `ISpriteReadService` (`GetSpriteUrl`,
   `GetUnknownSpriteUrl`), never a hardcoded root, so the chain follows `Sprites:BaseUrl`
   (`layer2-services.md` §"Sprite URLs Are Resolved At Render Time"). `spriteFallback` picks the next
   step by comparing **resolved** URLs; why is in `sprite-fallback.js`'s header.
2. **Hide** when adjacent text already carries the meaning — badge icons: the `data-hide-on-error`
   marker, handled by `img-fallback.js`'s delegated listener.
3. **Placeholder swap** when the slot must stay visually occupied — avatars (`data-fallback-src` →
   the default-avatar asset, same listener), cover art (`@onerror` swaps in a styled placeholder
   block — `StoryPage`). `@onerror` does nothing on prerendered HTML, where an empty `alt` paints
   nothing on a miss; a cover with a non-empty `alt` also carries `data-hide-on-error`
   (`StoryPropertiesForm`).

## Interaction Icons Are Inline SVG

Interaction icons (Favorite, Followed, Ignore, ReadItLater, HiddenFavorite, …) are **inline SVG
shapes**, not theme-swappable sprite URLs. This is a deliberate, permanent carve-out from the
"never inline SVG" rule — that rule still governs everything else (tags, covers, avatars,
profile pictures: those stay `wwwroot` image assets, with avatars using stored URLs and sprites
resolved at render via `ISpriteReadService` — see the sections above). The reason for the
split: interaction icons are small, single-color glyphs the site itself owns and styles per-state
(gray/hover/active), not theme-swappable art assets a Theme pack provides — they don't belong in
`wwwroot/sprites/`.

**Leaf stays dumb (panel supplies, leaf renders):** `UserStoryInteractionButton` is the pattern — it
has no knowledge of `InteractionTypeEnum` and injects no service. The `InteractionTypeEnum →
(IconPath, AccentColor, Label)` mapping is **locked** and transcribed verbatim into
`UserStoryInteractionVisuals`.

All paths use the default SVG `nonzero` fill rule (no `fill-rule` attribute change needed). Compound
paths use winding direction deliberately: CW subpaths fill positively; a CCW subpath inside a CW outer
path cancels winding to 0 (transparent = cutout).

**Three-state square button:** accent comes in as an inline CSS custom property —
`style="--accent:@AccentColor"` — so Tailwind's JIT compiler never has to see a dynamic class name;
classes consume it via arbitrary-value syntax (`UserStoryInteractionButton` is the pattern). `Label`
(`[Parameter]`) drives `aria-label` + `title` — required because an icon-only control has no
visible text.

## Layout Tailwind (Composites and Parents)

The parent owns the grid. The canonical story-listing grid is `StoryDeck`'s: `grid grid-cols-1
md:grid-cols-2 lg:grid-cols-3 gap-6` (responsive 1→2→3 columns, `gap-6` between cards — `StoryCard`
carries its own padding, so `gap-6` is the only spacer).

### Long Words

A run of letters with no place to break, such as a web address in a title or a note, breaks inside its
own column. `app.css` does it for text in a block and for an item of a `flex-wrap` row. It cannot for a
box that stays as wide as its longest word, and there the markup does:

- **An item of a flex row that does not wrap** carries `min-w-0`, and so does each such item around it.
  Text that stands straight in the row takes `wrap-anywhere` on the row.
- **A grid's track** is `minmax(0,1fr)`, as `grid-cols-2` makes it, never `1fr` or the implicit track of
  a bare `grid`; or its item carries `min-w-0`.
- **An item a column does not stretch** (`items-center`, `items-start`, `self-start`) takes `max-w-full`.
- **A leaf used in any row** takes `wrap-anywhere` on its text, so that no host has to hold it
  (`TagChip`, `RichTextView`). One that cuts its text with `truncate` is as wide as the whole text until
  its root takes `min-w-0 max-w-full` (`UserCard`).
- **A table's cell** takes `wrap-anywhere` with a least width (`min-w-32`).

`wrap-anywhere` goes on the text a person wrote and never on `body` or a row of labels: it lets a
crowded row squeeze a button's or a badge's word to a few letters. `LongWordTests` of the unit tests
finds a row held open within one file, and none of the others.

### Responsive Adaptivity Ladder

The site is one component tree for every viewport, in two size tiers, narrow vs `md:` (768px)
(`.claude/rules/layers/style.md`). Express every viewport difference at the lowest rung that can
carry it:

1. **CSS reflow** — Tailwind mobile-first: base styles are the narrow layout, `md:` widens
   (arrangement, stacking, columns, sizing). Covers nearly everything. Container queries are
   sanctioned for components living in variable-width slots.
2. **CSS capability queries** — interaction affordances. Tailwind v4's `hover:` variant is already
   capability-gated (`@media (hover: hover)`); `pointer-coarse:` may enlarge touch targets. Rules:
   hover is an enhancement, NEVER the only path to an action; no `title`-only essential info.
3. **Reactive `ViewportState` cascade** — DOES NOT EXIST YET; trigger-gated. Build only if the
   future mobile phase proves a DOM-existence fork necessary (e.g., a bottom nav bar — CSS-hiding
   two navs would double chrome service calls). Shape when triggered: one root provider
   subscribing to `matchMedia` change events via async JS interop, cascading an immutable record;
   UA sniff at most as a prerender seed corrected on first interactive callback. Never UA-sniff
   for behavior.
4. **Separate compositions** — only behind rung 3's trigger, at the smallest divergent subtree.
   Whole-page `{X}Desktop`/`{X}Mobile` forks are retired permanently (`render-and-layout.md`
   §"Responsive Layout Architecture" carries the history and rationale).

**Narrow layouts are provisional:** merged pages are desktop-composition-first with graceful narrow
degradation, and deliberate narrow UX is a future mobile-phase activity
(`.claude/rules/layers/style.md`) — don't polish narrow opportunistically, and don't treat current
narrow rendering as settled design.

## Quill.js Stylesheet Interaction

Quill.js ships its own CSS (`quill.snow.css`, in `SharedUI/wwwroot/lib/`, as npm has it).
This stylesheet does not participate in Tailwind's system. Tailwind's Preflight resets may
interact unexpectedly with Quill's element selectors. Test the editor early in a page context
with full CSS applied. It has no custom properties and is linked after `app.css`, so a rule there
that goes over one of Quill's own starts at `.ql-container.ql-snow .ql-editor`, which outranks it.

## Reader Settings as CSS (font-scope boundary)

**Tailwind's `--font-display`/`--font-body` tokens stop at `RichTextView`/`EditorView`.** Those
two components render *all* user-generated content — chapter text, comments, recommendation blurbs,
profile bios, private messages — and own their own font via the user's `ReaderSettings` override, not
the site token. Do not apply `font-*` Tailwind utilities to content rendered inside them; site chrome
(nav, labels, buttons, headings, page structure) uses the Tailwind font tokens as normal.

**What rich text looks like is `.rich-text` in `app.css`, and the lists' utilities in `RichTextView`,** whose numbers and
marks the rule for the text editor's lists in `app.css` follows. `prose` does
nothing here (the typography plugin is not installed), and nothing between a `ContentSurface` and its `RichTextView`
sets a colour: the ink, and the links' `--link-ink`, are the surface's, by the reader's background.

**A page made for reading takes its column's width from `ReaderDisplaySettings.ReadingColumn`** (`ChapterReadingPage`,
`BlogPostPage`), since `RichTextView`'s `max-width` cannot make a narrower column wider.

## Pattern Accumulation

- **Tag-type rows in a typeahead dropdown** (`TagSelector`) are intentionally lighter than a chip —
  a solid accent dot (`w-2 h-2 rounded-full`) + optional `w-4 h-4` sprite + name, so the scannable
  list format stays visually distinct from "this is already selected".
- **`PaginationControls`:** the current page is a flat fill (no ring/outline variant — flat fill
  was correct, an earlier "doesn't look active" review note traced to the demo not being wired to
  update on click, not a styling gap). Why its width never changes:
  `.claude/rules/layers/components.md`.
- **`ConfirmDialog`:** the confirm button is `bg-danger` when `IsDestructive` (destructive actions:
  account deletion, leaving a group, unpublishing a story).
- **Disclosure dropdowns** (`<details>` + `<summary>`): the `flex` class on `<summary>` suppresses
  the default browser triangle marker (sets `display: flex`, overriding the UA
  `display: list-item`).
- **Notification icons:** notification category/type icons are **inline SVG**, the same permanent
  carve-out as interaction icons. `NotificationCategoryVisuals.cs` is the single source of truth,
  mirroring `BookshelfTabVisuals`. Reuse existing icon paths from `UserStoryInteractionVisuals` and
  `RecommendationIcons` where the concept overlaps (YourFollows → Follow path, Warnings → Ignore
  path, etc.); new glyphs introduced only for categories with no existing equivalent. Per-type
  overrides in `NotificationPresenter` follow the same reuse discipline.

## Interaction States (one recipe per role)

Components look these up; why they never invent a state is in `.claude/rules/layers/style.md`.

| State | Recipe | Notes |
|---|---|---|
| **Neutral hover** (menu rows, list rows, neutral buttons, disclosure summaries) | `hover:bg-(--color-surface-hover)` | THE one neutral hover. The old `surface`, `surface-raised`, and primary-tint hover recipes are retired. |
| **Selected** (current TOC entry, selected conversation, active version pill) | `bg-(--color-action-ink)/10 text-(--color-action-ink)` (+ `border-(--color-action-ink)` where bordered) | Selected ≠ hover: selection is action-ink tinted, hover is a beige step. |
| **Action button hover** | `hover:bg-(--color-action-hover)` | Light-fill family keeps dark ink in all states. |
| **Mission button hover** | `hover:bg-(--color-mission-hover)` | White ink in all states. |
| **Destructive button hover** | `hover:bg-(--color-danger-strong)` | Filled danger only; Ban-tier actions. |
| **Semantic tint buttons** (mod approve/warn/suspend) | `bg-(--color-X)/15 text-(--color-X) ring-1 ring-(--color-X)/30 hover:bg-(--color-X)/25` | Filled semantic buttons are reserved for destructive; everything else uses the tint recipe (matches Indicator badges). |
| **Focus (keyboard)** | Global rule in `app.css`: `:where(a, button, [role="button"], input, select, textarea, summary):focus-visible { outline: 2px solid var(--color-action-ink); outline-offset: 2px; }` | Site-wide D/P cursor ring at zero specificity; per-component `focus:ring-*` recipes may layer on top. Never remove the global rule. |
| **Disabled** | `disabled:opacity-50 cursor-not-allowed` (or `opacity-50` on non-button roots) | One opacity everywhere; the 30/40 variants are retired. |
| **Links** | `text-(--color-action-ink) hover:underline` | Green links (`.claude/rules/layers/style.md`). |

**Accessibility criteria.** The global focus-visible rule and the WCAG AA 4.5:1 contrast policy
(`.claude/rules/layers/style.md`) are necessary but not sufficient; the criteria beyond them:
- **Verified and gated:** form inputs have an associated `<label>` (`for=`/`id=` or wrapping) or an
  `aria-label`; images carry `alt`; modals carry an ARIA role and an accessible name. Enforced by
  `scripts/check-a11y.ps1` (CI).
- **Still forward-looking, not yet verified — WU-A11y-Keyboard's scope:** interactive elements are
  keyboard-navigable (reachable and operable via Tab/Enter/Space, not just clickable) and the
  global focus-visible ring is not suppressed.

Neither clause is a full WCAG AA verification per component — that stays out of scope by design.

**`aria-invalid` is a deliberate non-goal**, not an oversight — WCAG AA's 3.3.1 is satisfied by
the error text being programmatically associated (`aria-describedby`), and axe-core has no rule
for `aria-invalid`. It is also the only labelling concern that would need a live cascading
`EditContext`, i.e. the sole remaining case for a `FormField` wrapper component.

Blazor drops an attribute whose value is `false` and writes `true` as an empty value.
So `aria-pressed="@_isFollowing"` renders with no `aria-pressed` at all when off, and as
`aria-pressed=""` when on (observed live on `FollowButton`). The off state then reads as "not a
toggle", and an empty value is invalid ARIA. The same applies to `aria-expanded`.

Labelling takes three mechanical shapes: `for=`/`id=` pairs (kebab-case, matching the house pattern
already in `stsd-nickname`/`Input.Email`; a loop-rendered component gets a `Guid`-based
per-instance id, since a static id would collide across simultaneously-rendered instances);
`role="group"`/`aria-labelledby` for composites with no single native control (a `<span id>`
demotes the old `<label>`, never a `<label for>` pointing at a non-labelable element like a `<p>`;
the control inside is still named on itself, `.claude/rules/layers/components.md`); and a
`CanalaveTypeahead.AriaLabel` parameter (nullable, renders no attribute when unset) — the
picker-owns-its-name case.

**Avatar `alt=` convention standardized on `alt=""`** — every avatar site has adjacent visible
username text, so a matching `alt` double-announces to screen readers.

**Overlay recipe (one chrome, one z-ladder, one dismissal):**
- Dropdown/flyout panels: `absolute … z-(--z-dropdown) rounded-xl border border-(--color-border) bg-(--color-surface-raised) py-1 shadow-medium`.
- **Modals: `SharedUI/Dialogs/Modal.razor`** (see `layer3.5-structure.md` "Container Composite").
  Backdrop `fixed inset-0 z-(--z-modal) bg-(--color-backdrop)`; panel `rounded-xl border
  border-(--color-border) bg-(--color-surface-raised) p-6 shadow-prominent`; ARIA `role="dialog"` +
  `aria-label`. **This recipe lives in `Modal.razor` — `z-(--z-modal)` appearing anywhere else is a
  defect** (`scripts/check-a11y.ps1` gate B). No focus trap, no `aria-modal`, no Escape yet —
  deferred to WU-A11y-Keyboard.
- Drawers (mobile filter panels): `z-(--z-drawer)`, `shadow-prominent`, backdrop token.
- Sticky top bar `z-(--z-sticky) shadow-subtle`; ToastHost `z-(--z-toast)`; `#blazor-error-ui` `z-(--z-error)`. Raw `z-10/20/30/50`, raw `shadow-sm/md/lg/xl`, and `bg-black/50` are defects.
- **Dismissal** (`js/dismiss.js`, loaded in App.razor) — **three shapes:**
  1. Blazor-stateful flyouts render a transparent `[data-flyout-catcher]` div (`fixed inset-0
     z-(--z-dropdown)`, `@onclick` = the component's Close) inside their `@if(open)` block, before
     the panel — outside-click closes via Blazor state, Escape "clicks" the topmost catcher, and
     exclusive-open falls out naturally.
  2. Native `<details>` dropdowns carry `data-dropdown` and are closed by the same script on
     outside-click/Escape.
  3. **`Modal.razor`** — outside-click closes via its own backdrop `@onclick` today. It does **not**
     use `[data-flyout-catcher]`, deliberately: a catcher is defined as a *transparent sibling
     rendered before the panel*, and a modal backdrop is neither transparent nor a sibling — it
     *contains* the panel. Three dialogs take no outside-click: one that stays open while its
     save is on its way (`layer3.5-structure.md` "Container Composite"), a `NoticeDialog` that
     gives a text back, which comes up under whatever the user is pressing and holds the only copy,
     so that its Close alone takes it away, and an account page's `ConfirmSubmit`, which has no
     circuit to hear it and closes by Cancel or Escape. Escape-key precedence for modals (and the focus-trap machinery) is
     WU-A11y-Keyboard's scope, not decided here.
  New flyouts MUST use one of these three shapes. `dismiss.js` selects by document order, not
  z-order, and has zero automated coverage, so any change to it must be purely additive and manually
  re-checked against the five working flyouts.

**Errors surface through the standing components:** a refused or failed action → an inline
`ErrorAlert` beside the controls that caused it, with `ShowSignIn` from `ex is
SessionExpiredException` (`GroupPage`'s join/leave, story and folder-tree alerts are the model —
error-handling.md §"The API error envelope"); form/summary validation → `InlineAlert` or
`ErrorAlert`; a toast (`IToastService.Show`) only for a non-blocking system event with no inline
home ("Draft restored."), never for a refusal. Never hand-roll a toast or an error div. Raw
`ex.Message` in UI remains a defect per `error-handling.md`.
