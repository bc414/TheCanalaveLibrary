---
paths:
  - TheCanalaveLibrary.Core/Discovery/**
  - TheCanalaveLibrary.Server/Discovery/**
  - TheCanalaveLibrary.Client/Discovery/**
  - TheCanalaveLibrary.SharedUI/Discovery/**
  - TheCanalaveLibrary.SharedUI/Profiles/**
  - TheCanalaveLibrary.Core/Tags/**
  - TheCanalaveLibrary.Server/Tags/**
  - TheCanalaveLibrary.SharedUI/Tags/**
  - TheCanalaveLibrary.SharedUI/DeviceStorage/**
  - TheCanalaveLibrary.SharedUI/wwwroot/js/*device-store.js
---

# Discovery

Where search-result narrowing lives, where `/discover` and tree-search filter state is kept, and what they deliberately do not do.

## Note on search-result narrowing

- **Surface: a `/settings` section, not `ResultsFilterPanel`.** The panel is deliberately injection-free with dispatcher-resolved seed state (`layer3.5-structure.md` §`Seed state vs. live fetch in filter components`); an inline `save as default` affordance would only ever reach whichever search mode the user happens to be on. `NotificationSettingsPage` is exact precedent for a sparse per-row override matrix (instant-save toggles, no Save button) and is the shape this builds from. (chosen 2026-07-31)
- **`UserCustomFilter` is CUT, not trimmed.** The surviving group/folder half (bidirectional — `only show me my groups'` as well as `never show me this group's`) is unbuilt, unrequested, and undesigned, and `GroupFolder` having full CRUD elsewhere doesn't supply that design. Six columns, trivially re-addable if group-scoped discovery is ever wanted. (chosen 2026-07-31)

## `/discover` URL state round-tripping

- **`/discover` never carries filter state in its URL.** The row's original framing (`follow `TreeSearchPage`'s pattern`) was itself wrong and is superseded: `TreeSearchPage` carries *control* state (`?degrees=2&sort=…` — small legible scalars), which is not precedent for serialising arbitrary id lists. No surface in this codebase has ever done that; every addressable surface uses clean paths (`/story/{id}/{slug}`, `/user/{id}/tag-selections`). (chosen 2026-07-28)
- **Sharing is the artifact's job.** (chosen 2026-07-28)
- **Return integrity is device-local, not a URL and not server state.** `[PersistentState]` is **not** usable for this — `error-handling.md` rejects it as prerender-handoff-only, and B11's own sketch was wrong to propose it. (chosen 2026-07-28)
- **Ships get seeding parity only.** Ships stay non-shareable and non-persisted; F15's tag-axis-only scope is untouched. Making ships shareable would need new L1 child tables, because `SavedTagSelectionEntry` is a flat `(SelectionId, TagId, IsExcluded)` row unique on `(SelectionId, TagId)` while a ship is a *group* — flattening it degrades to co-presence, which WU-TagFanon ruled **is not a ship**, and the unique constraint forbids one character appearing in two ships. (chosen 2026-07-28)

## Manual-tree-search candidate-pane filtering

- **Deep Dive — permanently unfiltered.** Now a standing design rule, not a deferral: filtering would silently drop links out of chains whose ≤5/≤1 boundedness is the whitelist's entire promise. (chosen 2026-07-31)
- **Filter persistence — deliberately not built.** Session-only, so the persisted-tree contract (IDs + edges only) stays untouched; a durable version rides WU40's already-deferred `saved trees` decision. (chosen 2026-07-31)

## Horizontal line crossed / discovery mart family

- Full decision set (rCTE affirmed vs. a precomputed story→story matrix after auditing the original GeminiDiscussions deliberations; narrow `(user_id, story_id, edge_type)` mart superseding the wide-boolean design; six-edge taxonomy, every edge worth 1, no weights — two sort orders instead of spec §5.4's `scoring weights`; vouch = projection onto the vouchee's published stories in both tree searches, superseding spec §5.8's `strengthen edge weights`; author-spotlight first-class; hidden-favorite edge-owner consent → plain Favorite edge, `boosted` flag removed; path materialization service-required on chain-of-trust edge sets only; rating + exclusions at the presentation join): `layer8-data-marts.md`. (chosen 2026-07-07)

## A tag leads to its stories

- **A tag shown on a story, on its card or in the tag directory opens Discover on the stories that carry it:** a reader who
  likes one story of a kind looks for the next by the word in front of them (typed 2026-12-24: "1 and 4 make sense.").
