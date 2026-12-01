---
paths:
  - TheCanalaveLibrary.Core/Spotlight/**
  - TheCanalaveLibrary.Server/Spotlight/**
  - TheCanalaveLibrary.Client/Spotlight/**
  - TheCanalaveLibrary.SharedUI/Spotlight/**
  - TheCanalaveLibrary.SharedUI/Home/**
---

# Community Spotlight

Which sources govern the spotlight, and why its selection and booking are shaped as they are.

## Shared Context

- **Source-of-truth ruling:** the Gemini discussions (`GeminiDiscussions/MyActivity September to November 2025_filtered.md`, §VIII) supply the *requirements spirit* only — their implementation (weekly pledge drive, `OperatingCosts`/`Pledges`/`SpotlightCredits` credit economy, slot pricing) is suspect and superseded. Spec §5.26's one-paragraph `direct donation model` stands, now given concrete mechanics. Implementation is first-principles. (chosen 2026-07-11)

## Settled requirements

- **No algorithmic homepage.** Selection is always a human act (mod grant → user pick). This is a site-mission constraint, not an implementation shortcut. (chosen 2026-07-11)
- **Display = additive composition of existing things.** Not a polymorphic target — a composition. (chosen 2026-07-11)
- **Booking model — discrete calendar blocks.** Time divides into fixed-duration blocks on a fixed grid; redemption = picking an available future block (schedulable start is required — awardees can't be expected to be online when a window opens, and the homepage shouldn't have empty positions). (chosen 2026-07-11)
