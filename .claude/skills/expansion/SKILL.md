---
name: expansion
description: The Canalave Library's expansion pass, for the agents of the TCL run's workflow (.claude/workflows/tcl-run.js) and for a session asked to work TODO-AGENT.md. Each entry is built in kind order into one commit that removes it, its defaults recorded.
---

# Expansion

The plugin's `Kinds of work`, `TODO-AGENT.md` and `Doing a piece of work` hold how an entry is
built; this file adds how TCL runs the pass.

- **The queue:** the next entry is chosen after each one is done, so an entry added while the
  pass runs joins it in its place.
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
