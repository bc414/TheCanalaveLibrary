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
- **Expansion works by root cause, foundations first, not by the plugin's kind order or by severity
  to users:** entries that share a root cause are fixed once, in the code all of them go through,
  and their groups come before the rest; with no users and no real data, engineering soundness
  sets the order (typed 2026-12-08: "The site isn't ready for any usage. I want the best path to
  engineering soundness. There isn't any real data yet.").
- **The run's skills and workflow are TCL's own:** expansion, consolidation and the run's workflow
  live in this repo and nowhere in the plugin, since StoryPlanner 3, the plugin's other user, has no
  use for them and plugin edits go live in its sessions (typed 2026-11-28: "Go with A, only in
  TCL").
- **The run drives Playwright MCP, not Claude in Chrome:** it gives isolated browsers, two users
  signed in at once and a forced first visit; keeping Claude in Chrome as the run's browser was
  rejected (chosen 2026-11-27).

## Branch convention going forward

- commit to `master` directly; feature branches are optional/throwaway (no push, no PR) rather than mandatory per-work-unit. Superseded the v1/v2-draft default of `feature branches off master, merged per work-unit` — that ceremony (PR review, branch protection) exists to coordinate multiple people or to protect a *deployed* branch, neither of which applies solo pre-launch; revisit once a collaborator appears or at launch (see the CI-hardening entry above, same trigger). PRs remain available any time Brian wants one (e.g. as a changelog view) but are never required to reach master. (chosen 2026-07-05)
