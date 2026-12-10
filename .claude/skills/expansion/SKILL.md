---
name: expansion
description: The Canalave Library's expansion pass, for the agents of the TCL run's workflow (.claude/workflows/tcl-run.js) and for a session asked to work TODO-AGENT.md. Each entry is built, root causes first, into one commit that removes it and every entry its fix settles, its defaults recorded.
---

# Expansion

The plugin's `Kinds of work`, `TODO-AGENT.md` and `Doing a piece of work` hold how an entry is
built; this file adds how TCL runs the pass.

- **The queue:** the next entry is chosen after each one is done, so an entry added while the
  pass runs joins it in its place. The pass starts with a triage that groups the entries sharing
  one root cause and orders the groups foundations first. The corrective work comes first: the
  groups, then the remaining bugs. A use pass then checks the fixed site before the rulings,
  features and polish follow in the plugin's kind order, and another ends the pass; a use pass
  that adds entries sends the queue back to the triage.
- **A defect is fixed at its root cause, once:** the fix goes in the code every path sharing the
  defect goes through, and its commit removes every entry the fix settles; a path whose defect
  only looks like the others', by the same one-decision test as reuse below, keeps its own entry.
- **A value with a fixed domain** (an enum, a range, a length) is refused at the API boundary with
  a 400 and enforced by the database as well; while the site holds no real data, the migration
  that adds such a constraint needs no backfill.
- **A `ruling` entry** is built against its `source:` as well as its `do:`.
- **Tests** go at the tier `canalave-conventions/testing.md` names.
- **Reuse what shares a decision, never what only looks alike:** before writing a helper, a
  projection, a base class or a loop, search for one the code already has, and use it where the
  new code would have to change with it; where the purpose or the design differs, write the new
  code apart. A reviewer flags a change that re-creates what the code already has for the same
  reason, and never asks to merge code whose decisions differ.
- **Nothing waits for Brian.** An entry needing what no default can answer, because it is
  outward-facing, irreversible, legal or costs money, gets `blocked:` naming the `TODO-OWNER.md`
  entry that tracks what it needs, in one commit; when none tracks it, that commit adds one, of the
  kind it needs (`decide`, `check` or `task`).
- **A last attempt that fails** sets its changes aside, then writes the entry's `blocked:` line
  and commits it alone.
