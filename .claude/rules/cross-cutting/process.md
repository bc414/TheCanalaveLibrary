# How this repo's work is run

What the units and skills cannot say because it is a rejection or a reason, and outlives them.

- **Old docs are lifted, never converted:** a line recording a choice of Brian's moves into
  `.claude/rules/` word for word, cited by its record's date; converting the audit files, the
  design docs or the conventions skill into rule files whole was rejected, being the shape of
  StoryPlanner 3's 2026-10-20 drain and leaving thousands of Claude's lines with no source form
  (typed 2026-11-27: "I agree that they should be lifted, not converted.").
- **Consolidation ends on a count, never on a clean round:** each phase runs a fixed number of
  rounds shaped like TCL's 2026-09-30 campaign, each round's findings a fixed queue worked once;
  ending a phase when a round finds nothing above `nice to have` was rejected, since an audit of a
  codebase this size does not come back empty, and so was splitting slices until no audit hits its
  finding cap (chosen 2026-11-28).
- **Expansion works by root cause, not by the plugin's kind order:** entries that share a root cause are
  fixed once, in the code all of them go through, and within each step of the bugs' order the foundations
  come first; with no users and no real data, engineering soundness is what the pass is
  for (typed 2026-12-08: "The site isn't ready for any usage. I want the best path to
  engineering soundness. There isn't any real data yet.").
- **The run's expansion works two items in one step wherever two can share it, to put the usage
  that is doubled until 2027-01-03 into real bugs sooner:** each is built, reviewed and fixed in a git
  worktree of its own, then one agent combines them on master, runs one full check on both and commits them one
  after the other. For the run this replaces the plugin's `Only one agent writes to a repo at a time`,
  and the first commit rests on a check that also held the second. Two independent lanes, each landing
  by itself, were put to him and not taken (typed 2026-12-22: "What about if it's still single threaded
  workflow but the agents are duplicated and the full check is shared and two commits back to back?").
- **The site is made as sound as agents alone can make it before people try it:** the bug fixing goes on
  until no bug that can be worked is left but those the next line lets stand, and no date is set by
  which the site must be shown. Ending it once a round finds nothing serious was put to him and not
  taken, since in hands-on use "all the hidden bugs will arise" (typed 2026-12-22: "I want as much done
  autonomously as possible before humans spend their precious volunteer time using it").
- **Bugs are worked from one running list, never in closed rounds:** all of them are put in order anew once
  enough have come in. A round's fixed list had a bug that stops people wait until the round was worked, and
  ended on a few wide items that could share no step; the sorting was what it was worth, not the waiting
  (chosen 2026-12-24).
- **A use pass comes while bugs are still open:** agents use the site as several kinds of visitor would, so
  that what people meet in normal use is known before the rest is put in order. Waiting with the pass until
  no bug is left, which a list that grows may never reach, was put to him and not taken (chosen 2026-12-24).
- **The bugs are worked in the expansion skill's four steps, what people meet in normal use second, right after
  what can lose or expose something:** the run finds about as many bugs as it fixes, so with foundations first
  throughout, the order until then, the usage that is doubled until 2027-01-03 would end with what every visitor
  meets still unfixed. Of two groups alike within a step, the one people meet in normal use goes ahead
  (chosen 2026-12-27).
- **What can lose or expose something is worked beside what people meet in normal use, not before all of it:** the
  first step fills about as fast as it is worked, so each of its groups is paired with one of normal use and, once none
  of those is left, with one of the steps after it, wherever the two can be worked at once. Clearing the first step alone
  was put to him and not taken (typed 2026-12-30: "Keep doing both at once").
- **Small bugs on the same pages or in the same area of the site are worked in one item, the expansion skill's
  bundles:** about two fifths of what a small fix costs goes into agents reading the rules and the code anew,
  which such fixes can share. The same pages alone, the rule until 2026-12-30, left most small bugs without a
  partner. A bundle takes nothing marked for the batch outside the run. One sweep over many bugs was weighed and
  not taken, as reviewers miss more in a large mixed change and one bad fix holds up the rest; nor is a reviewer
  dropped, and what can lose or expose something is never bundled (chosen 2026-12-30).
- **From 2027-01-04 the triage picks the builder's effort by group, and until then every builder has extra high,**
  since the doubled usage would go unused and what bundles save is then measured by itself: extra high for what can lose or expose something and for a
  large fix, medium for a small one and for a bundle, since on Opus 5.6 medium was cheaper on small fixes alone
  and left about twice the faults in large ones (chosen 2026-12-29).
- **A fault seen while an item is worked is corrected on the spot only where the item brought it in, or where it
  is small, plain and in files already open;** the expansion skill has the test. A repair at the second look
  costs about a quarter of a fix by itself, but what is added after the reviews is read by that one look alone. Correcting all of them on the spot was
  weighed and not taken: rare faults would go before pressing ones, and a cause that several share would be
  patched in each place (chosen 2026-12-29).
- **What puts itself right within a day and loses nothing is an improvement and is worked last,** however many places
  show it: a deleted story still counted on a profile until the nightly recount was fixed among the bugs that lose what
  people type (typed 2026-12-27: "it's an already built improvement. It just had the wrong priority.").
- **A bug may be left unfixed for who causes it and whom it harms, never for being rare or small:** the
  three conditions are the expansion skill's (chosen 2026-12-22).
- **What a person meets in normal use, and what they meet when something goes wrong around them, a slow
  connection, a double click, two tabs or two people at once, are both the run's to fix.** Whether a page is
  confusing is for Brian and his volunteers to judge, and no agent files it as a fault (typed 2026-12-23:
  "The first and middle groups are definitely in scope.").
- **Small fixes are made outside the run,** whose reviews and handovers cost several times the fix: one or two
  product files, the right answer plain from the entry, nothing of stored data, sign-in, permissions or the
  safety of links, and no code that other pages rest on. The session marks such an entry
  `blocked: small, for the batch outside the run`, works them all once the bug fixing is done, one commit each
  on one full check and one fresh review, and gives one that turns out larger back to the run (typed
  2026-12-23: "I mean we can put trivials outside the workflow").
- **The run's skills and workflow are TCL's own:** expansion, consolidation and the run's workflow
  live in this repo and nowhere in the plugin, since StoryPlanner 3, the plugin's other user, has no
  use for them and plugin edits go live in its sessions (typed 2026-11-28: "Go with A, only in
  TCL").
- **The run drives Playwright MCP, not Claude in Chrome:** it gives isolated browsers, two users
  signed in at once and a forced first visit; keeping Claude in Chrome as the run's browser was
  rejected (chosen 2026-11-27).

## Branch convention going forward

- commit to `master` directly; feature branches are optional/throwaway (no push, no PR) rather than mandatory per-work-unit. Superseded the v1/v2-draft default of `feature branches off master, merged per work-unit` — that ceremony (PR review, branch protection) exists to coordinate multiple people or to protect a *deployed* branch, neither of which applies solo pre-launch; revisit once a collaborator appears or at launch (see the CI-hardening entry above, same trigger). PRs remain available any time Brian wants one (e.g. as a changelog view) but are never required to reach master. (chosen 2026-07-05)
