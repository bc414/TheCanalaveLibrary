---
paths:
  - TheCanalaveLibrary.Core/Recommendations/**
  - TheCanalaveLibrary.Server/Recommendations/**
  - TheCanalaveLibrary.SharedUI/Chapters/**
  - TheCanalaveLibrary.SharedUI/Recommendations/**
  - TheCanalaveLibrary.Server/UserStoryInteractions/**
  - TheCanalaveLibrary.Core/UserStoryInteractions/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.Server/Moderation/**
---

# Recommendations

Why a recommendation is live on submit, what recommendation attribution means and why its shape is coupled, why its helpful prompt has two controls and never returns, why its direct-link carrier is consumed once, and what happens at the Hidden Gem limit.

## Settled design — the recommendation lifecycle

- The spec says recs are `auto-approved after author approval OR moderator review.` Two corrections, both settled with the owner (2026-07-24/25): (1) `moderator review` was a spec mis-rewording — the source deliberation (`GeminiDiscussions/MyActivity September to November 2025_filtered.md` ~17260) specified an *author*-approval workflow with time-based auto-approval; there is **no moderator approval gate** (mods act only reactively via the WU34 report→takedown path). (2) The pre-publication gate itself (and its 7-day auto-approve timer) was **rejected outright** on first-principles review: recommendations are a *discovery* feature, not feedback; a gate delays discovery, dead-weights inactive authors, and merges two distinct author intents (fix an earnest flaw vs. remove a troll) into one harsh mechanism. (chosen 2026-07-25)
- **Deliberate asymmetry with comments:** comment removal is hard-delete with no uniqueness constraint (a removed commenter can re-post); a Rejected rec's slot stays occupied. Intentional. (chosen 2026-07-25)

## Hidden Gem at-limit behavior

- reject + remove-first at the 5-item limit; no atomic swap, no auto-evict. (chosen 2026-06-20)

## Where recommendation provenance lives

- **The coupling is correct. Keep the composite FK to the USI PK and keep both cascades. The fault is a missing producer, not a schema fault — build the Read-It-Later button that was specified in 2025 and never built.** The audit's three-way fork is void; do **not** decouple the partition to users+stories. (chosen 2026-08-04)
- Decoupling would delete the feature's defining semantic (below) while appearing to fix a bug. (chosen 2026-08-04)
- *What the attribution means — the sentence every rule below follows from.* Deliberation entry #1358 (2025-10-27, file line 32194) defines it by two cases: RIL clicked **on the recommendation card** → store the source; RIL clicked on the story page → store nothing. The attribution is **metadata on the `IsReadItLater` bit**: it records *how that bit came to be set*. It is not a general `where did this reader come from` event log. (chosen 2026-08-04)
- *Cascade on the recommendation FK is correct, and is not the EF accident it looks like.* The intended rule was always *deleting a recommendation clears the attribution and leaves the interaction alone.* In the two-table shape, `set the attribution to NULL` and `delete the sources row` are the same operation, so CASCADE is the faithful translation. **RESTRICT is rejected**: attribution is a niche feature and must never block a recommender from deleting their own recommendation. (chosen 2026-08-04)
- The card cannot use `SetUserStoryInteractionStateAsync`, which takes the whole six-bit set and would clobber the viewer's other flags unless the card first read per-story state for every rendered rec. (chosen 2026-08-04)
- **Direct link from the recommendation** (file line 17265, the *earlier* design, `?rec_source=ID`) — the same-session read-now path. Keep the URL as the carrier but **stop writing on page load**; persist the sources row at the 90%-of-Chapter-1 moment, in the same call that already runs `MarkStartedAsync`. The parent row is guaranteed there, so the FK-ordering hazard becomes structurally unreachable, both paths converge on one integrity rule (`a sources row exists`), and a URL-farm attempt must actually reach 90% of Chapter 1 per target. A direct-link reader who stops early and returns without the param gets no attribution — correct: the URL is the same-session path, RIL is the durable one. (chosen 2026-08-04)
- *Removal — five triggers.* Because the attribution describes the RIL bit, it dies when that bit does. Cascade-only is rejected: it lets a stale attribution outlive the RIL it describes, and in the un-RIL→re-RIL-from-a-different-rec case the already-exists early return credits **the wrong recommender**. (chosen 2026-08-04)
- Prompt answered (either control) → delete; consume, per entry #1359 line 32209 (`prevents the pop-up from appearing again if the user re-reads the chapter`). (chosen 2026-08-04)
- Recommendation taken down or author-`Rejected` → delete, service-level sweep; no cascade fires on a flag/status change. Rationale: the prompt shows the rec as a reminder, so a rec that cannot be displayed cannot be reminded, and leaving the row would let an invisible rec collect credit. **Consequence, accepted:** `Rejected` is reversible (`blocked until the author unblocks it`), so unblocking does not restore destroyed attributions. (chosen 2026-08-04)
- *The prompt.* Two controls only: **Yes (thumbs up)** and **X**. X → dismiss the widget and delete the sources row (X is the decline; a widget that returns after being dismissed is what line 32209 rules out). Show the prompt only when: a sources row exists, the rec is visible, `Recommendation.RecommenderId` is non-null (anonymous recs get no prompt — gate at read time, not write time, so a recommender deleting their account between RIL and read is covered), and no success is already recorded. (chosen 2026-08-04)
- *Gates on the write paths.* Record no attribution when the caller is the **story's author** (allow the RIL itself; skip the attribution, so no dormant row exists that can never be consumed). (chosen 2026-08-04)
- **The carrier is consumed once:** once `MarkStartedAsync` has run with it, the reading page drops `?rec=` from the address (`NavigateTo(..., replace: true)` — the history entry is replaced, so neither a reload nor Back carries it again; on .NET 10 a query-only change does not reset the scroll position). Without this, X deleted the row and a reload of the same address minted a fresh one, so the dismissed prompt came back — what D3's X ruling forbids. Following a recommendation's `Read now` link again is a new deliberate act and starts a new attribution, the direct-link twin of `a re-RIL after a clear starts a new one`. (incident 2026-09-30: reloading a `?rec=` address minted a fresh attribution, so a prompt the reader had dismissed came back)
