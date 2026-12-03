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
- **Nothing waits for Brian.** What only he or an outside party can settle, and no default can
  answer because it is outward-facing, irreversible, legal or costs money, becomes a `decide`
  entry in `TODO-OWNER.md`, and the entry gets `blocked:` naming it, in one commit.
- **A last attempt that fails** sets its changes aside, then writes the entry's `blocked:` line
  and commits it alone.
