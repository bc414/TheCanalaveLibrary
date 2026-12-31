---
paths:
  - TheCanalaveLibrary.Core/Comments/**
  - TheCanalaveLibrary.Server/Comments/**
  - TheCanalaveLibrary.Core/Recommendations/**
  - TheCanalaveLibrary.Server/Recommendations/**
  - TheCanalaveLibrary.Server/Data/Configurations/**
  - TheCanalaveLibrary.SharedUI/Comments/**
  - TheCanalaveLibrary.Server/Notifications/**
---

# Comments

What deleting a comment leaves behind, where a profile's comment setting is enforced, and why a story's author may delete comments on it.

## Comment deletion: placeholder vs reparent

- **Ratify the shipped behavior — hard delete + reparent replies to root. The `[Deleted Comment]` placeholder is declined, and spec §5.9 is superseded on this point.** A deleted comment leaves no trace: no tombstone row, no placeholder node, no `removed` affordance anywhere in the thread. Nothing is built; this entry exists to close the question and to retire the placeholder from the docs that still promise it. (chosen 2026-08-06)
- *Why the placeholder loses.* It buys exactly one thing — surviving replies keep their referent, so a promoted reply can't read as addressed to the chapter instead of to the comment it answered. That is real but bounded, and it costs a permanent third comment state (live / taken-down / deleted) that every read must tolerate, a render branch, a reap rule to stop dead rows accumulating on the site's hottest read path, and the tests to hold all of it. Two justifications examined and rejected as false: it recovers **nothing** (the placeholder holds no text), and it does **not** protect notification integrity — every comment notification stores the *context* entity in `RelatedEntityId` (chapterId / blogPostId / profileOwnerId, [NotificationEnricher.cs:112-119](TheCanalaveLibrary.Server/Notifications/NotificationEnricher.cs#L112-L119)), never the comment id, so a hard delete dangles no reference. (chosen 2026-08-06)
- *Also settled: the spec's mechanism never worked.* Spec §5.9 asks for orphans `displayed as children of [Deleted Comment]` *via* `ParentCommentId` SET NULL — but SET NULL destroys the only record of which parent an orphan had, so two deleted threads' replies end up indistinguishable from each other and from genuine top-level comments. Any future revival of the placeholder needs a retained row, not the cascade. Recorded so the next reader doesn't re-propose SET NULL as the way to get there. (chosen 2026-08-06)
- *The accepted cost, stated plainly.* Deletion is invisible by design. That includes the case where a story author deletes someone *else's* comment on their story ([ServerCommentWriteService.cs:442-455](TheCanalaveLibrary.Server/Comments/ServerCommentWriteService.cs#L442-L455)): the replies are promoted to root with no sign the comment they answered was removed. This is the known consequence, not an oversight. If author-side deletion ever needs accountability, the answer is a **moderation-visible log**, not a reader-facing placeholder — the two solve different problems and the log doesn't touch the read path. (chosen 2026-08-06)

## One-level threading

- **One-level threading is service-enforced.** A reply's parent must itself be top-level (`ParentCommentId IS NULL`). Each `Post*CommentAsync` runs its same-context parent check (a parent on another chapter/post/group/wall is a 404) and then the shared `RequireTopLevelParentAsync`: a parent that is itself a reply is a `CommentValidationException` (`Replies can only be made to top-level comments.`, 400). Before this the rule was UI-only (`CommentSection` withholds Reply from replies), so a direct API call created a depth-3 reply no read path renders — and under D12's reparent, deleting its parent then promoted it to root. A reply whose parent was later deleted is top-level by then (SET NULL) and may itself be replied to. (incident 2026-10-13: a UI-only threading rule let a direct API call create a depth-3 reply no read path renders)

## `AllowProfileComments` Gate

- **A member lets everyone who is signed in comment on their profile, only the people they follow, or nobody:** the
  middle choice is there since no member can block another, and without it whoever is bothered can only report or close
  the wall to all; taking the unfinished choice out of the code was put to him and not taken (chosen 2026-12-31).
- `User.PrivacySettings.AllowProfileComments` is enforced **in the write service** (`ServerCommentWriteService.PostUserProfileCommentAsync`), on every post by anyone but the wall's owner — root posts and replies alike. The setting was honored only by the `ProfilePage` dispatcher (which hides the wall for `Nobody`), so a direct POST bypassed it — the affordance-not-control anti-pattern (`identity-and-authorization.md` §`Security vs affordance`). (incident 2026-09-30: a direct POST bypassed a profile's `AllowProfileComments` setting, which only the page honored)

## Recommendation lifecycle + leak fix + author content control

- Scope grew during planning at the owner's direction: author-deletes-comments-on-their-story (the FFN `can't remove reviews` grievance), **D3.2** (rec↔story attribution validation), self-rec block. (chosen 2026-07-25)
