---
paths:
  - TheCanalaveLibrary.Core/Stories/**
  - TheCanalaveLibrary.Server/Stories/**
  - TheCanalaveLibrary.Core/Chapters/**
  - TheCanalaveLibrary.Server/Chapters/**
  - TheCanalaveLibrary.SharedUI/Stories/**
  - TheCanalaveLibrary.SharedUI/Chapters/**
  - TheCanalaveLibrary.Server/Seo/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.Server/Data/**
  - TheCanalaveLibrary.Server/Discovery/**
  - TheCanalaveLibrary.Core/Moderation/*IModerationWriteService.cs
  - TheCanalaveLibrary.Core/Identity/*User.cs
---

# Stories

What the story lifecycle, author control over stories, the story save's tag validation and the story routes rest on.

## Is the F48 approval queue mandatory?

- **Mandatory, but only for authors who have never had a story approved.** The queue's sole purpose is **spam prevention** — not editorial standards, not tag/rating sanity. (chosen 2026-08-04)
- *Trust waiver.* An author with `ApprovedStorySubmissions >= 1` and an uncleared `CanAutoApprove` flag publishes `Draft→published` directly. The counter is **monotonic — never decremented** by deletion, takedown, or revoke; a decrementable counter is farmable. Spam is an account-level property, so one approved story is the whole signal and re-checking it on story N tests nothing. Any moderator may revoke the flag; the grant is automatic. Rationale for gating first submissions only rather than everything: the queue cannot deliver a standards guarantee anyway, because post-approval edits are ungated under every answer (pass at T, edit to M tomorrow) — so mandatory review buys a snapshot that expires immediately, while costing author friction and the volunteer attention that low-yield reviews burn. (chosen 2026-08-04)
- *`Rejected` is reachable only from `PendingApproval`.* Published content is removed via `IsTakenDown`, which already exists with a reversal path. Allowing rejection of published work would leave two overlapping invisibility mechanisms with undefined ordering (`can a taken-down story be approved`, `does reversing a takedown restore a story that was `Rejected` underneath`); confining rejection to pre-publication makes both vacuous. Because trusted authors never enter the queue, `Rejected` is only ever reachable by an author's first submission — which is why the resubmit cap Fimfiction uses is unnecessary here. (chosen 2026-08-04)
- *Unpublish re-enters the gate*, which the trust waiver then skips for trusted authors. Deliberate, and recorded so it isn't read as a stronger guarantee than it is: approve-once-then-rewrite is closed for an author's **first** story and open thereafter. That is Fimfiction's posture too (trust is enforced by ban, not by re-gate); `CanAutoApprove` revocation is the lever if it matters. (chosen 2026-08-04)
- *Import-verification submissions never take the waiver* — spec §5.23 queues imports to verify **authorship**, a different question than `will this person post garbage.` (chosen 2026-08-04)
- Keep it anyway: its real guarantee is that **zero spam ever reaches a reader**, whereas every reactive path lets a spam story pollute Explore, tree search, and new-stories until someone reports it — the worst failure mode for a site whose premise is discovery. (chosen 2026-08-04)
- Chapter-level gating never happens. (chosen 2026-08-04)

## Published-date semantics

- *Why nullable, not `date-created-until-published` — D1 supplied the deciding argument the audits didn't have.* D1 made `published→Draft` (unpublish) a legal author transition, so `StoryStatusId` can no longer answer `has this ever been published`: a Draft story may be virgin or pulled back. Under the NOT NULL model **no column can answer it**. Under the nullable model one already does, for free. And D1's anti-bump rule — feed events are first-publication-only, permanently, per artifact — needs exactly that durable fact to be enforceable at all. `published_date IS NULL` *is* the `never published` predicate; making it carry a creation date instead destroys the only cheap place to put it. Zero cost now, unrecoverable once real dates exist. (chosen 2026-08-04)
- *Consequence, stated because it is counterintuitive:* a story published, unpublished for a year, then republished keeps its original `published_date` and sorts as year-old on New Stories. That is correct and is exactly Fimfiction's Revoke-Submission behavior (re-approval `goes right back to where it was,` no front-page repost). Republication is not a publication event. (chosen 2026-08-04)
- **Live bump vector:** adding an alternate version and promoting it to primary moves the chapter's publish date forward, which would re-anchor the `New` badge and mis-fire the new-chapter fan-out. (chosen 2026-08-04)
- *Ruling on that fork:* the publish anchor is a **chapter-level** fact, not a version-level one. Adding or promoting a version is an *update*, never a publish event. Lower-churn alternative if the extra column is unwanted: define the anchor as `MIN(publish_date)` over published versions — same semantics, but every recency surface pays for the aggregate, so the column is preferred. (chosen 2026-08-04)
- *Site-local vs. provenance — keep these from being conflated.* `published_date` / `FirstPublishedDate` always mean `went live **on this site**.` `original_published_date` / `ChapterContent.OriginalPublishDate` (spec §5.23 import fields) are display-only provenance. An import must **not** backdate `published_date` — doing so buries imported work on arrival; conversely the import's arrival is a genuine site-local publication and sorts as one. Discovery sorts on the site-local column, always. (chosen 2026-08-04)

## Legality rules — enforced at service layer

- `ValidateStructuredTagGatesAsync` rejects a pairing whose `MemberIndexes` repeats an index (`[0,0,1]` passes the ≥2-distinct rule, then the mapper adds two members with one primary key — a raw 500); a `StoryTags.TagId` or `StoryCharacters.CharacterTagId` that is not a `Tag` row (a missing id was a raw FK 500); a `StoryTagDTO.TagTypeEnum` that differs from the row's `Tag.TagTypeId` (a forged type bypassed `CanSave`'s required Setting/Genre rule and the Primary-Genre cap); and a Character-type tag in `StoryTags`, or a non-Character tag as `CharacterTagId`. The first block of `ValidateStructuredTagGatesAsync` loads `TagId → TagTypeId` for every referenced id; once it passes, the DTO's types are the database's, so `CanSave`'s type rules and the mapper's ContentWarning coercion are sound. (incident 2026-10-13: a repeated pairing member and a missing tag id each answered a raw 500, and a forged tag type bypassed `CanSave`'s type rules)

## Author story deletion (archive permanence)

- **Archive permanence is rejected. Build author-facing hard delete: an author has absolute control over their own stories** — self-service, no reason required, no moderator in the loop, irreversible. Everything below follows from that. (chosen 2026-08-07)
- *The position, stated for the docs.* Deletion is a true delete, not a withdrawal state: no grace window, no tombstone, no `[deleted story]` placeholder page, no mod approval, no cooldown. The standing objection to author deletion — that the record is lost — is **answered outside TCL**: third-party archives, the Wayback Machine, and crawlers will inevitably hold copies, and anyone who wants the fossil of a story its author withdrew can reach for it through those channels. TCL does not undertake to be that fossil record against the author's wishes. This also settles the softer alternatives that were on the table (permanence-plus-unpublish, a self-service `IsWithdrawn` soft state): unpublish (D1's `published→Draft`) remains available as the *reversible* option and is offered in the confirm dialog, but it is not the ceiling on what an author may do. (chosen 2026-08-07)
- *Why D11/D13's collateral principle does not transfer, so those rulings stand unamended.* D11 refused poll-death-with-owner and D13 kept a departing user's poll votes and DM thread, both on the same test: **does the record retain meaning once the actor is gone?** A poll result is a dated artifact the thread argues about; a DM is equally the other participant's mail. Nothing attached to a story passes that test — a comment, a reading-progress row, a favorite, a recommendation are all *about* the story and do not outlive their subject. The ownership claim is also different in kind: a poll vote is one user's act on **someone else's** post, whereas a story is the author's own work. `Absolute control over what I wrote` is not a claim over other people's records, so the two rulings do not collide. (chosen 2026-08-07)
- *The two accepted casualties, named rather than discovered later.* **(i) Recommendations** are other users' authored prose and cascade with the story ([StoryConfigurations.cs:52-53](TheCanalaveLibrary.Server/Data/Configurations/StoryConfigurations.cs#L52-L53)). Accepted: a recommendation of a story nobody can open is not a readable artifact, and preserving it would require the tombstone this ruling rejects. **(ii) `StoryLineage`** rows naming the story as source cascade too — a derived work keeps existing but loses its attribution link upward. Accepted on the same ground; the surviving child story is untouched. (chosen 2026-08-07)
- *Scope of `own` — primary author only.* `AuthorId` gates the delete, matching every existing story write gate ([ServerStoryWriteService.cs:99](TheCanalaveLibrary.Server/Stories/ServerStoryWriteService.cs#L99), [ServerChapterWriteService.cs:301-302](TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs#L301-L302)). `CoAuthor` is credit and access, not ownership — it carries no role or permission column ([CoAuthor.cs](TheCanalaveLibrary.Core/Collaboration/CoAuthor.cs)) — and `BetaReader` less so. A co-author therefore cannot delete, and the primary author can delete work a co-author contributed to. That edge is real and is **not** a deferral: joint deletion rights presuppose a joint-ownership model that does not exist, and inventing one inside a delete button is the wrong place to design it. (chosen 2026-08-07)
- *Deletion is unconditional, including under moderation.* An open report, a pending-approval status, or an active `IsTakenDown` does not block it, and no `you can't delete evidence` gate is added. The moderation record survives without the content: `Report` has no FK to `stories`, D8 added the reported-**user** column, and sanctions are account-level — so an author who deletes a reported story stays exactly as attributable and as sanctionable as before. Adding a gate would buy nothing and would contradict the position on its most load-bearing case (the author who wants the work gone *because* it drew attention). (chosen 2026-08-07)
- **Use D10's shared base-row helper once, scoped to the whole story** — one statement over `base_comments` for the comment ids of *all* the story's chapters. Explicitly **not** a loop calling `DeleteChapterAsync` per chapter: that path also renumbers survivors and refreshes the word count ([ServerChapterWriteService.cs:328-358](TheCanalaveLibrary.Server/Chapters/ServerChapterWriteService.cs#L328-L358)), which is pure waste when the parent is going away, and it is O(chapters) transactions. (chosen 2026-08-07)
- **Everything else cascades at the DB** — fifteen `Cascade` FKs off `stories` plus `ProfileBlogPost.StoryId → SetNull` ([StoryConfigurations.cs:17-100](TheCanalaveLibrary.Server/Data/Configurations/StoryConfigurations.cs#L17-L100)), including listing/detail, chapters, tags, arcs, USI, series entries, custom-list entries, group stories, external links. No hand-enumeration in service code. (chosen 2026-08-07)
- *Counters.* `ApprovedStorySubmissions` is **monotonic per D1** — deleting an approved story never decrements it and never revokes `CanAutoApprove`; a decrementable counter is farmable and that reasoning is unaffected by who does the deleting. (chosen 2026-08-07)

## Settled design — chapter presentation, manual read-marks, reorder/delete

- Chat deliberation with Brian (Fimfiction reference pages inspected directly: DOM + CSS + JS of two real story pages — behavioral reference only, deliberately NOT a mechanism port; Fimfiction is progressive-enhancement JS, TCL re-derives from Blazor first principles). (chosen 2026-07-12)
- Reorder = drag-to-reorder of existing chapters only (published AND drafts), on the author edit surface. **Silent — no link-breakage or arc-crossing warning (explicitly waived 2026-07-12).** (chosen 2026-07-12)

## Story Arcs

- **Model:** range-based (`StartChapterNumber`/`EndChapterNumber`) as built; the early `join table linking chapters` alternative from the source conversations was considered and rejected. **`SortOrder` is eliminated** (redundant: non-overlapping ranges order by `StartChapterNumber`; ordinal `Arc X` labels are computed, not stored). (chosen 2026-07-12)
- **Author UI:** separate arc-manager panel (not merged into chapter reorder UI): editable rows (Title/Start/End) + live read-only chapter-list preview highlighting each arc's span. Range fields are the source of truth; no drag-reorder of arcs (order follows ranges). (chosen 2026-07-12)

## Author lockout

- **STANDS — ratified** (Brian: authors always see their own story) (chosen 2026-07-19)

## AutoLoadNextChapter reading behavior — OFFICIALLY CUT

- No site-specific rationale was ever given for it, and the owner determined on review that auto-advancing past a chapter boundary works against the site's mission — it denies the natural pause point for reflection and per-chapter commenting. Cutting it outright rather than leaving it `post-MVP` (which implied it was still on a future roadmap). (chosen 2026-07-24)

## Primary long-form content (Story, Chapter): view-page / edit-page split

- Story: `/story/{id}/edit` vs `/story/{id}/{slug}`. The third segment is shared by the editor literal, the chapter number and the slug, so `StorySlug.IsReservedRouteSegment` (`edit`, any integer) is the one rule both sides read: the canonical-slug 301 middleware never treats such a segment as a stale slug, and the slug generator never mints one (it suffixes: `edit-2`). Before the browser pass the middleware 301'd every full load of a published story's editor to the story page. (incident 2026-09-30: the canonical-slug middleware redirected every full load of a published story's editor to the story page)
