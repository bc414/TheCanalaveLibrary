---
paths:
  - TheCanalaveLibrary.Core/BlogPosts/**
  - TheCanalaveLibrary.Server/BlogPosts/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.SharedUI/BlogPosts/**
---

# Blog posts and polls

What an embedded poll is, why its settings freeze and what it deliberately lacks, why it outlives its owner, and what a group post may speak about.

## Poll requirements

- **Config locks after first vote.** `AllowMultiple`/`ResultsVisibility`/`AnonymityMode` freeze once any vote exists (prevents retroactive anonymity exposure and multi→single vote invalidation). Name/description/options stay editable while open. (chosen 2026-07-12)
- `DateClosed` nullable — null = indefinite, open until manual close (manual close = stamp `DateClosed` = now; no extra flag). SitePoll `IsArchived` is display-only (moves it to the `/polls` archive list) — orthogonal to closed. (chosen 2026-07-12)
- **Options:** min 2 (write-service enforced), no upper cap. (chosen 2026-07-12)
- Tallies are optimistic-local only (own vote reflected instantly; others' on reload — no SignalR). (chosen 2026-07-12)
- **Permissions:** SitePolls created/managed by moderators+admins, inline on `/polls` (no separate admin area). (chosen 2026-07-12)

## Group blog posts are not story-linkable

- Group posts are for topics about what the group is about; only *profile* posts speak about a specific story. Restores the original TPT design (the shipped `StoryId` was a deviation). (chosen 2026-07-25)

## Poll-owner delete behavior

- An embedded poll is part of the post it lives in, so it inherits the post's classification: content, which survives anonymized. Poll-death-with-owner is declined as an exception — it would destroy *other* users' votes as collateral, which no reading of `the author left` justifies. (chosen 2026-08-06)
