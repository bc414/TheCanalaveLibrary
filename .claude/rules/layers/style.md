---
paths:
  - TheCanalaveLibrary.SharedUI/**
  - TheCanalaveLibrary.Server/Styles/**
  - TheCanalaveLibrary.Server/Components/**
  - TheCanalaveLibrary.Server/Identity/Pages/**
  - TheCanalaveLibrary.Server/Identity/Shared/**
  - TheCanalaveLibrary.Server/ContentGate/**
  - scripts/**
---

# Style

The design system's element roles, the game metaphor each stands for, the ratified choices about which element wears which role, the locked tokens and the contrast policy, how a token is written in a class, why the content vessel, asset images and interaction states each follow one recipe, why the site is one responsive layout, and how accessibility is swept.

## The seven roles (ratified constitution)

- | 1 | Canvas | Route terrain | Page background only; painted by the `body` rule; nothing else uses it | (chosen 2026-07-10)
- | 2 | Wayfinding | Location plaque, signposts | Page titles/tab bars/section headers/empty states — plaque treatment or vessel edge; never bare paragraphs on canvas | (chosen 2026-07-10)
- | 3 | Container | The path | Site-content vessels (cards, rows, panels): `surface` beige, border at rest (hybrid elevation) | (chosen 2026-07-10)
- | 4 | Content Surface | Dialog/text box | ALL RichTextView/EditorView content: shared `ContentSurface` wrapper (Reading / Inline / Input variants), near-white ground; reader-owned typography inside | (chosen 2026-07-10)
- | 5 | Control | Menu buttons, cursor | Buttons/inputs/toggles/interaction squares; focus ring = primary outline; primary distinct from canvas green | (chosen 2026-07-10)
- | 6 | Indicator | HP/EXP bars, type chips, stat boxes | Semantic tokens (HP trio), type-color tag palette, stat tiles; color never sole channel | (chosen 2026-07-10)
- | 7 | Overlay | X-menu over the world | Top bar, flyouts, modals, toasts: `surface-raised`, shadow allowed, one panel recipe, one z-scale, uniform dismissal | (chosen 2026-07-10)
- Assignment tests: RichTextView/EditorView-rendered prose = role 4; user-*written identifiers* (titles, usernames, taglines) = roles 2/3 text, never role 4. Site-computed facts (counts, statuses, dates-as-status) = role 6. (chosen 2026-07-10)

## Ratifications received (post-review)

- **Private messages (ratified):** `MessageItem` uses Content Surface for the body — **no colored chat bubbles** (the current own-message-primary / other-message-raised bubbles were an unratified implementation default and are to be removed). Authorship is signaled by layout: own messages right-aligned with the active user's avatar + name, the other party left-aligned with theirs. Both sides sit on the same Content Surface material. (chosen 2026-07-10)
- **Identity pages** — restyle NOW under the role system; the Bootstrap carve-out is revoked (layer4-style.md updated). (chosen 2026-07-10)
- **Capped user text** (story short description, group description, taglines, titles) — Container text, not Content Surface and not a new role; the length cap co-opts the text into site function. (chosen 2026-07-10)
- **Feature accents → @theme tokens** — Visuals classes keep enum→name mapping, carry var() references; raw hex becomes a defect post-sweep. (chosen 2026-07-10)
- **Content Surface material → framed dialog box** (near-white + border + restrained frame accent; frame slot = future Theme/ReaderSettings hook). (chosen 2026-07-10)
- **Control families renamed** — `--color-action`/`-hover`/`-ink` (everyday green; light fills + dark ink; `-ink` = links/active-text/focus ring — links stay green) and `--color-mission`/ `-hover` (surf blue: creation, tree search, random search, interaction-history filtering, rec/gem/vouch/spotlight ACTIONS). `primary`/`accent` names retire. (chosen 2026-07-10)
- **Identity vs action rule** — feature accents color Indicators (badges/icons/ribbons/tabs); mission blue colors those features' Controls. (chosen 2026-07-10)

## Prerequisite: Design Tokens (LOCKED at the Phase A gate)

- The role-based manifest in `TheCanalaveLibrary.Server/Styles/app.css` `@theme {}` is the locked token set (gate review on `/dev/design-gallery`, values tuned live with Brian). (chosen 2026-07-10)
- **Contrast policy (Brian-ratified 2026-07-10): WCAG AA 4.5:1 for ALL text, no large-text carve-outs.** This is why mission stays 0.56 — every lighter blue (0.58–0.62) measures 3.7–4.4:1 against both white and dark ink. Measured, not asserted; the palette artifact computes ratios live. (chosen 2026-07-10)
- **Chip recipe ratified at gate: SOLID type-color ground with standard black/white text** (dark ink on Setting's light Ground tan; white on the rest) — the tint recipe is for status badges/alerts only. (chosen 2026-07-10)

## Consuming tokens in classes: `-(--token)`, never `-[--token]` (Tailwind v4)

- Reference a token in a utility with the **parenthesized** CSS-variable shorthand: `bg-(--color-surface)`, `text-(--color-text-muted)`, `border-(--color-border)`, `hover:bg-(--color-primary)/20`. The square-bracket form `bg-[--color-surface]` is **Tailwind v3 syntax that v4 no longer supports** — v4 treats the bracket content as a literal arbitrary value and compiles it to invalid CSS (`background-color: --color-surface`), which the browser silently drops. The class *looks* right in markup, builds without error, and renders as nothing: transparent flyouts/dialogs, invisible badges. (incident 2026-07-01: a browser pass caught a transparent NotificationBell flyout, and 987 bracket-form usages were converted)
- **The bare-name trap (second silent-failure mode):** a bare utility like `bg-surface` works only because the class suffix exactly equals the token's key after the namespace prefix (`--color-surface` → `surface`). For `--color-text-muted` the generated bare utility is `text-text-muted` — the intuitive-looking `text-muted` matches no token, so Tailwind emits **nothing** (same looks-right-renders-as-nothing failure as the bracket form). Rule: single-word tokens (`bg-surface`, `bg-accent`, `text-text`) may use the bare form; any multi-word token is written in the paren form (`text-(--color-text-muted)`, `bg-(--color-surface-raised)`) — never a guessed short name. (incident 2026-07-10: 49 guessed bare-name usages rendered nothing and were swept to the paren form)

## `RichTextView`'s vessel

- `RichTextView` originally delegated the vessel to `whichever context composes the leaf` on the assumption that different contexts legitimately want different looks (`a chapter-reading page wants bare content`). That assumption was invisible while the page ground was white and was refuted when the canvas got a real color — ten owners had made ten different vessel choices. Per `Element Roles` above, the bare leaf and reader-owned typography survive, but every composition site now presents it inside the shared `ContentSurface` material; owners select a variant and placement only. (incident 2026-07-10: once the canvas got a real color, ten owners of `RichTextView` had made ten different vessel choices)

## Out-of-Band Asset Images Always Carry an onerror Fallback

- Sprites, badge icons, avatars, and cover art are all provisioned **outside the app** (Rclone/R2 folders, user uploads, ops-added files) — the app builds their URLs optimistically and can never assume the asset exists. Every `<img>` in that family must therefore handle a miss in markup; a broken-image glyph is never an acceptable render. New image-bearing components pick one of the sanctioned shapes (`layer4-style.md`) at build time — the miss case is part of the component's contract, not an ops problem. (incident 2026-07-02: badge icons shipped without a miss handler and rendered broken-image glyphs)

## Interaction States (one recipe per role)

- Components look the Interaction States recipes (`layer4-style.md`) up; they never invent states. (incident 2026-07-10: unchecked drift had left 4 hover recipes, 8 panel chromes and 3 z-values for sibling dropdowns)

## Tailwind version + build tooling

- Color palette: green, rooted in Pokémon Gen 4/5 (Torterra, GBA/DS-era grass textures) — explicitly not blue. (chosen 2026-06-20)

## Desktop/Mobile axis → single responsive site

- One component tree, one DOM, every viewport; CSS-first adaptivity (two tiers, 768px, no tablet tier); device detection and the `{X}Desktop`/`{X}Mobile` fork paradigm removed (WU-ResponsiveMerge); page-level coordination composites folded into their pages; mobile variants deleted as unvalidated placeholders — deliberate narrow UX is a future mobile-phase activity gated on desktop evaluation finishing first. Native-app direction is **PWA post-L5**, not MAUI. (chosen 2026-07-18)
- The original design (UA-sniffing `ServerDeviceDetectionService` + sync-JS `WasmDeviceDetectionService` + `DeviceLayout` fork + nine `{X}Desktop`/`{X}Mobile` page pairs) was a *flicker-fix ratchet*: JS detection fails during static SSR → deferring to `OnAfterRenderAsync` flickers → UA sniffing cures the flicker → whole-page forks generalize the mechanism. Each step fixed the previous step's symptom; the premise — C# choosing between component trees before knowing the viewport — was the actual bug. CSS media queries have no prerender problem (the browser applies them at paint), so the whole problem class dissolves with the paradigm. The removed design was Google's legacy `dynamic serving` pattern in component form. (incident 2026-07-18: the device-detection design turned out to be a ratchet of flicker fixes ending in whole-page forks, and was removed)

## Accessibility scope/depth

- Sweep **by defect class, not by page**: the addendum's original four-page framing (search, story page, chapter reading, signup/login) would have missed most of the actual defect concentration — the 43 orphan `<label>` elements sit in authoring forms (`StoryPropertiesForm`, `ChapterPropertiesForm`, `PollEditorForm`, `GroupCreateEditPage`) none of which are in that list, and `ConfirmDialog`/`ReportDialog` appear on no single page. (chosen 2026-07-31)
- **Keyboard and screen-reader use is put right in the parts every page shares first, the dialogs, menus and lists, and the site is tried by the keyboard only after,** in the use pass on the fixed site: tried before, it would report the same shared gaps on every page. Trying it at once, and leaving it until someone asks, which would shut those people out at launch, were put to him and not taken (chosen 2026-12-24).
