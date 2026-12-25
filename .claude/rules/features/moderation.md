---
paths:
  - TheCanalaveLibrary.Core/Moderation/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.SharedUI/Moderation/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.Server/Profiles/**
  - TheCanalaveLibrary.Server/Identity/*UserDeletionService.cs
---

# Moderation

What a report means and what closes it, why review surfaces ignore a moderator's own rating setting, why removal is soft, nothing is auto-hidden and nobody is shadowbanned, and why a suspension needs a future end date.

## Sibling-report auto-resolution

- **Yes. `ResolveWithRemovalAsync` closes every other Open|UnderReview report on the same target, in the same unit of work — soft takedown and hard delete alike.** Closure is keyed on the **target**, `(ReportedEntityType, ReportedEntityId)` together — never on the id alone (story 5 and comment 5 are different targets, the same distinction D4 makes for `RelatedEntityId`) and never on the target's *author* (a ban does not answer reports about that author's other posts). (chosen 2026-08-04)
- *What this defines — the sentence the rest follows from.* `ActiveReportCount` is a cache of `COUNT(*) FROM reports WHERE (type, id) = target AND report_status_id IN (Open, UnderReview)` — **how many unanswered questions stand against this target**, which is exactly what the queue's triage sort (`GetReportQueueAsync`, ordered by `TargetActiveReportCount` desc) claims to rank. Removal answers the question once, for the target, so the count must go to zero — not to N−1. (chosen 2026-08-04)
- *The zombie class is the load-bearing argument, and hard delete makes it unavoidable.* Without sibling-closing, one hard delete leaves N−1 rows that are permanently `Open`, permanently invisible, and permanently unresolvable — while their +N sits on a counter that has no recompute path (§2.4.4). (chosen 2026-08-04)
- *The criterion is answerability, not irreversibility.* After a removal, a moderator opening a sibling report sees removed content and can do exactly one thing — resolve it. The queue item has no remaining decision in it. (chosen 2026-08-04)
- **`ResolveNoActionAsync` does not close siblings.** The target is unchanged and every other report is still genuinely actionable — a different reporter, a different reason, possibly a correct one the first moderator's reason did not cover. One moderator's `no` is a ruling on one complaint. (chosen 2026-08-04)
- **Neither account-action path bulk-closes.** Warn/Suspend/Ban change the *account*, not the reported artifact; the content stays live and each remaining report still asks a live question. For a User-typed target this is deliberate too: `ApplyAccountActionAsync` already resolves its own report and decrements, and the remaining reports on that account stay open because a warned or suspended user's conduct is still under review (and, per §2.1.3's fix, a ban is reversible via Reinstate). (chosen 2026-08-04)
- **A sibling claimed by another moderator (`UnderReview`) closes anyway.** A claim is triage bookkeeping, not a lock; exempting claimed rows would preserve the exact zombie in the exact case where two moderators are working the same target. (chosen 2026-08-04)
- *Siblings resolve as `ResolvedActionTaken`, not `ResolvedNoAction`.* Action **was** taken on their target; telling a reporter `no action` about content that was just removed is a false statement to the person the spec promises an outcome. **Nothing is deleted** — every reporter's row and reason survives, which is what D8's ban-signal reading and `GetUserModerationHistoryAsync` depend on. (chosen 2026-08-04)
- **Deriving the delta from rows-affected is what makes the counter self-correcting.** Do **not** zero the column outright; that would swallow the concurrent report. (chosen 2026-08-04)
- *Consequences, accepted and stated so they are not re-litigated.* (a) **Reversing a takedown does not reopen the closed siblings** — no pre-state is stored and D8 rules the Report row the ledger; content that is again problematic is reported again. (b) A reporter whose report was closed by someone else's resolution is told `resolved, action taken,` which is true, without being told that a different report drove it — correct, and it is the same de-identification posture as D5. (chosen 2026-08-04)

## Report reported-user column + takedown-reversal ratification

- **(a) Yes — denormalize now, as a nullable `ReportedUserId` (`reported_user_id`), populated at write time for every target type. The column is not named `author.`** **(b) Ratified — a takedown reversal that leaves nulled takedown metadata is acceptable *because* the `Report` row is the audit ledger. No takedown-history table.** (chosen 2026-08-05)
- *Why `user` and not `author.`* `reported_author_user_id` would be a misnomer on two of six rows, and — the failure this ruling is actually guarding against — it would invite the next reader into exactly the story-only reading that made B18 look like a stories problem. Semantics, stated once: **the account answerable for the reported artifact at the moment the report was filed.** (chosen 2026-08-05)
- `SubmitReportAsync` calls a **nullable-returning** sibling of it (extract the switch; the account-action path keeps its throw). Submit must not adopt that throw: anonymous or deleted-author content stays reportable, and the column simply goes NULL. (chosen 2026-08-05)
- A NULL therefore means `owner unknown, anonymized, or deleted,` never `this artifact has no owner.` (chosen 2026-08-05)
- *Snapshot at write, never re-resolved.* The column records who was answerable when the report was filed. It is not a cache of a live join and must not be recomputed to `correct` it — a moderator reading history needs what was true at report time. Recorded here so a later session does not file it as drift. (Practical consequence: nothing that reassigns content ownership rewrites report history.) (chosen 2026-08-05)
- So this ratification is forward-looking rather than a description of shipped behavior: **when reversal is built, it nulls `TakedownDate` and `TakedownReason` along with the flag** — the entity carries current state only, and the `Report` row (which survives user deletion, per §3.7) carries the history. Do not add a takedown-history table, and do not leave stale metadata behind as a pseudo-history. (chosen 2026-08-05)
- *`ReportedUserId` for a `Group` target is `groups.creator_id` when non-null, and NULL otherwise.* The resolver extracted from `ResolveActionTargetUserIdAsync` gains a `Group` arm reading `creator_id` directly — **not** a lookup of current admins, which would violate this entry's own snapshot-at-write rule and would in any case return nothing in D13's motivating scenario (its guard requires zero admins). A NULL here is **expected, not a write-path bug**, and it is the one target type where NULL is reachable by design rather than by anonymization: D13's account-deletion route nulls `creator_id` outright, so a group can be reportable while having no answerable account at any point in its life. (chosen 2026-08-08)
- *The accepted consequence, stated so it is not re-litigated.* A founder's moderation history (`Reports.Where(r => r.ReportedUserId == uid)`) will include reports about a group they founded and no longer administer — including, after D13's mod-assign action, one whose admin is someone else. That is correct under this entry's own semantics (`the account answerable **at the moment the report was filed**`), and it is the snapshot rule working as designed, not attribution drift. Moderators reading the history see the report's own `ReportedEntityType`, so a Group row is never mistakable for a content report against that user. (chosen 2026-08-08)

## Moderators may act on users who were never reported

- **Moderators may act on users who were never reported** (Brian, 2026-07-31 — the decision tracker item **B13** asked for). Implemented as a **mod-filed report**, not a new audit entity: the action opens and resolves a `Report` in one unit of work with `ReporterUserId == ModeratorUserId`, which is what marks it moderator-initiated. Rejected alternative: a separate `ModerationAction` table (cleaner conceptually, but forks the audit trail across two surfaces and buys nothing the `Report` row does not already carry). (chosen 2026-07-31)

## Report submission

- **A `Message` target is visible only to a participant of its conversation** (kind (g)). The check is `PrivateMessages.Any(m => m.MessageId == id && ConversationParticipants.Any(p => p.ConversationId == m.ConversationId && p.UserId == viewer))`, so a null reporter fails it. Before this the arm answered `true` on the assumption that a non-participant cannot learn a message id. Message ids are sequential `long`s, so that assumption let any signed-in user put a stranger's private message in front of moderators. (incident 2026-10-13: a signed-in non-participant could report a stranger's private message and put it in front of moderators)

## Account actions — target resolution and the report-as-audit-record rule

- **The action's target user is resolved from the report, not assumed to be the report's target.** `ResolveActionTargetUserIdAsync` maps `User` → the reported user; `Story`/`Comment`/`BlogPost`/`Recommendation` → the reported content's author; `Message` → the message's sender (the throwing form of `ResolveAnswerableUserIdAsync`). This is what a moderator means when warning or suspending over a reported story. An unresolvable author (anonymous or deleted) throws a `CanalaveValidationException` — a user-facing type, so the moderator sees the real reason rather than `ExceptionPresenter`'s generic message. Supersedes the rule `account actions require the report target to be a User.` Under that rule the Warn control on `/mod/reports` threw for every report the app could actually produce. (incident 2026-08-28: the Warn control on `/mod/reports` threw for every report the app could produce)

## Non-story report-target rating routing

- **Verdict: don't extend scoping — remove it instead.** Moderation review surfaces (report queue + pending submissions) are now work surfaces exempt from the moderator's personal `ShowMatureContent` comfort filter entirely; a moderator sees every open report and every pending submission regardless of rating. Three reasons: the setting is a personal comfort filter, not an access boundary; the write/action path (`ServerModerationWriteService`) was already unfiltered ground truth, so scoping only the read side was an incoherent middle state, not a real boundary; and rating-scoping a shared work queue creates a coverage hole (a report above every active moderator's cap would be invisible to all of them). This resolves the inconsistency by deletion (drop the Story arm's `ContentRating` bypass-exclusion) rather than by adding derived-rating joins for the other four target types. (chosen 2026-07-18)

## Soft-delete default, narrow hard-delete escape hatch

- **Soft-delete default, narrow hard-delete escape hatch.** Separate explicit `illegal content` path hard-deletes (CSAM/piracy only). Rationale: archive mission — mistakes must be reversible; authors are owed the reason. This is the opposite default from attention platforms. (chosen 2026-06-25)

## No auto-hide

- **No auto-hide.** `ActiveReportCount` drives mod-only queue ordering (most-reported first) and an inline badge — never an automatic action. Deliberations' `3 distinct reporters in 24h` threshold is dropped. Report counts are mod-only (no public display — that gamifies reporting and enables brigading). (chosen 2026-06-25)

## Account actions: model state + notify now; login enforcement staged

- **Shadowban rejected permanently** — deception-as-moderation, contradicts §13 transparency philosophy. (chosen 2026-06-25)

## Account-Status Enforcement

- **A suspension always carries a future end date (service §2.1.3(a)).** Both account-action entry points refuse a Suspend whose `suspendedUntilUtc` is NULL or not after now (`ModerationValidationException`). Before this, such a suspension was written verbatim: the stamp bump ejected the user, and `CanSignInAsync` (which blocks only a *future, non-null* date) let them straight back in. Every non-Suspend action clears `SuspendedUntilUtc` to NULL. The full transition table (Banned leavable only via Reinstate; no Warn over a ban or a live suspension) is in `layer2-services.md` §`Moderation Services`. (incident 2026-09-30: a Suspend with a missing or past end date ejected the user, and sign-in let them straight back in)
- **Banned is leavable only via Reinstate** (literal §2.1.3). A warning can no longer silently unban anyone. (incident 2026-10-01: a Warn on a banned account silently lifted the ban)

## `SiteDailyStat`/`DailyStoryStat` requirements

- **`new_`/`total_` rule**: a stock (`total_`) column exists only where the cumulative level is a headline platform-size curve AND the population can shrink (deletions/ takedowns) — exactly three: users, stories, words; everything else is flow-only. (chosen 2026-07-10)
- **Deliberately excluded** (settled, not oversights): `new_series` (rearranges existing stories, not new content), `new_vouches` (capped ≤5/user and swapped out as authors `make it` — not an accumulation metric), `new_badges_awarded` (badge semantics too non-uniform to sum meaningfully), message/conversation counts (private content, not tracked), and any **like** count — `CommentLike` and its siblings carry no date (why: the spec's §6.11). (chosen 2026-07-10)

## Undoing a removal

- **A moderator can put back what a soft removal hid,** since a removal made by mistake, or whose reason the author has
  since put right, otherwise stands until someone edits the database (typed 2026-12-24: "1 and 4 make sense.").
