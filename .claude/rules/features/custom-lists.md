---
paths:
  - TheCanalaveLibrary.Core/CustomLists/**
  - TheCanalaveLibrary.Server/CustomLists/**
  - TheCanalaveLibrary.Client/CustomLists/**
  - TheCanalaveLibrary.SharedUI/CustomLists/**
  - TheCanalaveLibrary.SharedUI/Stories/**
  - TheCanalaveLibrary.Core/Bookshelves/**
  - TheCanalaveLibrary.SharedUI/Bookshelves/**
  - TheCanalaveLibrary.SharedUI/Layout/**
  - TheCanalaveLibrary.Core/Profiles/**
  - TheCanalaveLibrary.SharedUI/Profiles/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
---

# Custom lists

What custom lists are for, and what they deliberately do not do.

## Settled design

- **Positioning: named shareable shelves.** The differentiator is naming + multiplicity + shareable curation. Privacy is NOT the pitch — Private Favorites already own the zero-effect private save (verified 2026-07-13: hidden favorites touch no public count, no profile, no discovery mart by default). New lists default private, but that's a sensible default, not the rationale. (chosen 2026-07-13)
- **Filter-template integration DROPPED.** Public lists are never usable as shared blacklist/whitelist search filters. The blacklist direction is shared author-suppression tooling (against the discovery-first ethos); the whitelist direction is redundant with view + clone. This dissolves §8.7's `how filter rules compose (AND/OR)` question — that complexity existed only to serve filters. (chosen 2026-07-13)
- Clone = independent snapshot copy (the concrete meaning of the old `copy-on-write on share` note): copy starts `IsPublic=false` (sharing is not transitive — same rule as `CopyPublicSelectionAsync`), name disambiguated `(copy)`/`(copy N)`, no back-link to source, self-cloning allowed. (chosen 2026-07-13)
- **Add flow:** an `Add to list` expander in `StoryCard`'s caret menu (deliberately NOT prime real estate beside the interaction buttons) + a `StoryTitlePicker` story search inside the list's own page for owners. (chosen 2026-07-13)
- **Surfacing:** separate `My Lists` section (`/my-lists`), NOT dynamic Bookshelves tabs — the closed `BookshelfTab` enum is not extended. Entry points: UserMenu item + a Bookshelves cross-link. Public lists also surface on the profile (`ProfileTab.Lists`, mirrors `ProfileTab.TagSelections`). (chosen 2026-07-13)
- **Ordering:** user-selectable sort at view time (`CustomListSortEnum`: DateAdded desc/asc, Title A–Z/Z–A; default newest-added). No manual `SortOrder` column, no content-rating sort. (chosen 2026-07-13)
- **Caps:** max **100 lists per user** (abuse guard, `CustomListValidations.MaxListsPerUser`); entries per list uncapped (reads paginate). (chosen 2026-07-13)
- **No per-list email alerts** (the design log's `ListAlerts` was already obsolete; tracking-email intent is a system-list concern). **No collaboration** (Groups own shared curation). **No notifications on add** — filing a story into a personal list is silent, deliberately unlike `GroupStory` adds (part of the feature's appeal vs. solo groups). (chosen 2026-07-13)
- **`ListName` max length 256** (keeps the existing schema; the design log's 100 is superseded). (chosen 2026-07-13)
