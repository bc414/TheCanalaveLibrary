---
paths:
  - TheCanalaveLibrary.Core/Series/**
  - TheCanalaveLibrary.Server/Series/**
  - TheCanalaveLibrary.Client/Series/**
  - TheCanalaveLibrary.SharedUI/Series/**
  - TheCanalaveLibrary.SharedUI/Stories/**
---

# Series

Where a series is managed and browsed, and why its counts can disagree with what a viewer sees.

## Series & Ordering

- **Management:** a **dedicated series page** (`/series/{id}/edit`) — no field added to the story editor/`StoryPropertiesForm`. (chosen 2026-07-11)
- No global `/series` directory (post-MVP, not scoped here). (chosen 2026-07-11)
- **Viewer-visible counting:** `StorySeriesMembershipDto`'s Position/Count/PrevStoryId/NextStoryId are computed only over series members that survive the viewer's `ContentRating`/`IsTakenDown` read filters (an explicit join through `Story` in `ServerSeriesReadService.GetMembershipsForStoryAsync`, not a bare `SeriesEntry.StoryId` projection) — so `Part 2 of 3` always matches what the viewer can actually reach and prev/next never link to a story hidden from them. `SeriesListingDto.StoryCount` and `SeriesDetailDto.OrderedStoryIds`, by contrast, are the raw (unfiltered) entry set — mirroring `GroupDetailDto.StoryIds`/`Group.MemberCount`'s existing precedent of `count is a cheap raw number, the hydrated list (`IStoryReadService.GetListingsByIdsAsync`) is the authority and silently drops what the viewer can't see.` This mismatch (a card might say `3 stories` but the deck shows 2) is the same accepted tradeoff Groups already ships with. (chosen 2026-07-11)
