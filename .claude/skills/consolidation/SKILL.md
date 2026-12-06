---
name: consolidation
description: The Canalave Library's consolidation pass, for the agents of the TCL run's workflow (.claude/workflows/tcl-run.js) and for a session asked to consolidate. Audits of the whole repo by slice give each round a fixed queue of findings, each worked once into its own commit, behaviour kept.
---

# Consolidation

The plugin's `Kinds of work` holds what consolidation may and may not do; this file adds how TCL
runs it.

## The audit

- **Its reach is the whole repo:** every project, `scripts/` and `.claude/hooks/`. Never
  `TODO-AGENT.md`'s queue, generated code (`bin/`, `obj/`, `wwwroot/lib/`, anything generated at
  build), `TheCanalaveLibrary.Server/Migrations/`, which holds the migrations and the model
  snapshot, or the rest of `.claude/`, which holds the run itself.
- **One audit agent per slice,** read-only:

  | Slice | What it reads |
  |---|---|
  | `core` | `TheCanalaveLibrary.Core`: the interfaces and DTOs |
  | `services` | `TheCanalaveLibrary.Server` but its endpoints and Razor files, with `AppHost`, `ServiceDefaults`, `TheCanalaveLibrary.SeedTool`, `TheCanalaveLibrary.PerfBaseline`, `scripts/` and `.claude/hooks/` |
  | `endpoints` | the server's `*Endpoints.cs` files and `Program.cs` |
  | `client` | `TheCanalaveLibrary.Client` |
  | `razor` | every `.razor` file and its code-behind, `TheCanalaveLibrary.SharedUI` whole |
  | `tests` | the four `TheCanalaveLibrary.Tests.*` projects |
  | `flows` | flows followed end to end, page to service to database and back, across slices |

- **A finding** is one change that keeps every behaviour and leaves the code smaller or plainer:
  duplicated code merged; dead code removed, plumbing nothing drives included unless a ruling of
  Brian's protects it (`.claude/rules/cross-cutting/product.md`); an indirection with one use
  inlined; a test duplicated in another test merged; code brought back to a convention Claude
  wrote where it drifted. It names its files, the change, and the evidence (the callers searched,
  the duplicate's location).
- **A merge joins only copies of one decision:** copies that would have to change together, so a
  change to one is a change to all. Copies that only look alike stay apart, and so do the two
  sides of a boundary meant to change on its own schedule (an API's DTOs and the internal models,
  a client check and the server's, a migration). A merge shares mechanism and never takes a
  feature's policy into the shared code as an option; a shared test helper keeps what each test
  sets up and asserts readable at its call site, and a shared fake covers only the copies it fits
  without options. The finding's evidence says why its copies are one decision.
- **A change of behaviour** (a bug, a missing check, a behaviour that should differ) is reported
  as kind `behaviour`, never as a consolidation finding.
- **A capped queue:** each audit returns at most twelve findings, the most valuable first, and
  says whether it left findings out.
- **The second round** audits, in each slice, only the files changed by the first round's
  commits (after the base the prompt names), or the whole slice when its first audit left
  findings out; a slice with neither returns nothing.

## A finding's work

- **A `behaviour` finding** becomes one `TODO-AGENT.md` entry, with the finding's id in `why:`,
  committed alone; so does a change that would want a `DEFAULTS.md` line.
- **A tier whose test count drops** names in the commit the duplicates it removed.
- **One commit per finding.** A move, rename or formatting pass the finding mixes with edits,
  which the plugin's `Commits` puts in a commit of its own, is committed first, its subject starting
  with the finding's id and then `move only:`, so that commit is never taken for the finding's.
