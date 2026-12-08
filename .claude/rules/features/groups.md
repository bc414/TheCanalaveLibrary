---
paths:
  - TheCanalaveLibrary.Core/Groups/**
  - TheCanalaveLibrary.Server/Groups/**
  - TheCanalaveLibrary.SharedUI/Groups/**
  - TheCanalaveLibrary.Server/Moderation/**
  - TheCanalaveLibrary.Core/Moderation/**
  - TheCanalaveLibrary.Core/Lookups/**
  - TheCanalaveLibrary.Server/Profiles/**
---

# Groups

Who may join and administer a group, who administers it once its admins are gone, what membership counts, and who sees a folder's stories.

## Membership — open join, permanent

- No approval, no kicking. Any authenticated user may join any visible group. (chosen 2026-06-24)

## Member list

- A group's member list is shown to anyone who can reach the group's page, an M-audience group's interstitial included: the roster is never gated on the viewer's mature-content setting or a reveal of the group (typed 2026-11-30: "Anyone who can reach the group's page can see its member list")
- **Non-issue — ratified** (Brian: `nothing to obscure about a member list`) (chosen 2026-07-19)

## Story↔folder membership

- **First-draft design mistake, caught in review, then corrected:** the initial fix patched the missing `GroupStoryId` read path with a brand-new admin-only `GetGroupStoriesAsync` endpoint. The user rejected this on two grounds: (1) no decision anywhere ever gated *read* access to story→folder membership to admins — only the write actions are settled-admin-only (WU32) — and shipping an admin-only fetch would have left a real display gap open for every other viewer (`GroupPage.RenderFolders` had never rendered folder *contents*, for anyone, since WU32); (2) a parallel endpoint next to `GroupDetailDto.StoryIds`/`GroupFolderDto.StoryIds` — which already carried almost what was needed, missing only `GroupStoryId` — would be a workaround, not a fix: `don't make shortcuts or tech debt due to existing code... if a refactor is warranted, do it.` (chosen 2026-07-25)

## Roles — Member / Admin only

- No `GroupRole.Moderator` category — permanent decision, not a deferral. (chosen 2026-06-24)

## User-deletion survival set ratification

- *Edge (b) — admin-less groups: a moderator assigns a new admin on request.* Auto-promotion and member self-claim are both **rejected** — each hands authority to someone unvetted, automatically: auto-promote conscripts an arbitrary member who never asked, and first-come claiming is a race that rewards whoever is watching. Ratifying permanent dormancy is also rejected, and the codebase is why: **there is no group-deletion path at all** (no `DeleteGroupAsync`, and nothing on the moderation surface), so a dormant group whose name or description turns inappropriate would have *no* remedy — the `mods can always delete it` fallback does not exist. A moderator action is therefore the only available remedy, and it puts human judgment exactly where it is needed. Until a request arrives the group is unadministered, but that is a waiting state, not a ratified end state. (chosen 2026-08-06)
- **The group must actually be admin-less** (zero `GroupMember` rows with `Role == Admin`). Without this guard the method is a mod override of a functioning group's leadership, a far larger power than the one being granted. Member-to-member transfer of a *living* admin role remains absent, and stays absent. (chosen 2026-08-06)
- **The target must already be a member** — promoting a non-member would have to invent a membership, and handing a group to someone who never joined is not a rescue. (chosen 2026-08-06)

## Creating a group

- `CreateGroupAsync` adds the creator's Admin `GroupMember` through `group.GroupMembers` before its **single** `SaveChangesAsync`, so the group and its first admin commit together — a crash between two saves used to leave an admin-less group. (incident 2026-10-13: a crash between `CreateGroupAsync`'s two saves could leave a group with no admin)

## Does creating a group count as joining?

- *The alternative is foreclosed by D13, independently of the argument above.* `Creating does not count` would require the recompute to exclude the founder — `WHERE m.user_id <> g.creator_id`. D13's account-deletion ruling leaves the group alive with **NULL `creator_id`** (its own test says so), at which point the exclusion silently stops applying and every surviving member's counter changes retroactively for a reason unrelated to their membership. A recompute whose answer depends on whether some *other* user has since deleted their account is not a recompute over ground truth. The chosen answer never reads `creator_id` at all and is immune to this. (chosen 2026-08-08)
- **D23** would file `GroupsJoined` in its *accept* column on the reader test (display-only, backs no badge — it is absent from [`BadgeCounterSpecs`](TheCanalaveLibrary.Server/Profiles/UserStatRecalculator.cs#L272-L273) — and gates nothing), but D23's subject is **concurrent** check-then-act races where `accept` means tolerating a bounded overshoot under load. This defect is deterministic and single-threaded. Accepting it would mean shipping a write path known to disagree with its own recompute, which is the false-confidence failure D23 spends three paragraphs rejecting. (chosen 2026-08-08)
- *It is not an edge case, and the framing mattered.* Create a group, then leave it: two first-class UI actions, no concurrency, no failure required, `GroupsJoined = −1` on a public profile. A floor-at-zero would hide the symptom while leaving the oscillation, and is rejected for the same reason D23 rejects convention-as-constraint. (chosen 2026-08-08)
