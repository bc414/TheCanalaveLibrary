---
paths:
  - TheCanalaveLibrary.Core/Spotlight/**
  - TheCanalaveLibrary.Server/Spotlight/**
  - TheCanalaveLibrary.Client/Spotlight/**
  - TheCanalaveLibrary.SharedUI/Spotlight/**
  - TheCanalaveLibrary.SharedUI/Home/**
---

# Community Spotlight

Which sources govern the spotlight, why its selection and booking are shaped as they are, why a deleted story gives an unstarted slot back, and what the home page around it holds and leaves out.

## Shared Context

- **Source-of-truth ruling:** the Gemini discussions (`GeminiDiscussions/MyActivity September to November 2025_filtered.md`, §VIII) supply the *requirements spirit* only — their implementation (weekly pledge drive, `OperatingCosts`/`Pledges`/`SpotlightCredits` credit economy, slot pricing) is suspect and superseded. Spec §5.26's one-paragraph `direct donation model` stands, now given concrete mechanics. Implementation is first-principles. (chosen 2026-07-11)

## Settled requirements

- **No algorithmic homepage.** Selection is always a human act (mod grant → user pick). This is a site-mission constraint, not an implementation shortcut. (chosen 2026-07-11)
- **Display = additive composition of existing things.** Not a polymorphic target — a composition. (chosen 2026-07-11)
- **Booking model — discrete calendar blocks.** Time divides into fixed-duration blocks on a fixed grid; redemption = picking an available future block (schedulable start is required — awardees can't be expected to be online when a window opens, and the homepage shouldn't have empty positions). (chosen 2026-07-11)

## A deleted story returns an unstarted booking's slot

- *Sub-ruling — the spotlight slot is returned, not consumed.* **If the booked block has not started, the slot returns to redeemable; if it has already aired, it is consumed.** This is the one item in the cascade that is a third-party *entitlement* rather than a record, and entitlements are exactly what the `records don't outlive their subject` argument does not cover. (chosen 2026-08-07)

## Homepage design

- The home page is the community page: a focused surface, not a broad discovery one. Composition: a `Welcome` mission blurb (expanded when Spotlight is empty, collapsed once a spotlight is live) → Community Spotlight → the active SitePoll inline when one is open → a community-discourse link cluster (Polls, Fanon, Spotlight explained, Site News) surfacing what the persistent nav/UserMenu deliberately omit. Deliberately excluded: any story discovery (Recently Updated and a random draw were both considered and rejected — spec §5.3.3's `no sort by last updated` reasoning and the `focused purpose, not broad` framing) and any personalized/signed-in strip (Continue Reading/follows/ bookshelves are already one click away via NotificationBell/UserMenu). (chosen 2026-07-28)
