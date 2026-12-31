---
name: expansion
description: The Canalave Library's expansion pass, for the agents of the TCL run's workflow (.claude/workflows/tcl-run.js) and for a session asked to work TODO-AGENT.md. Each entry is built, root causes first, into one commit that removes it and every entry its fix settles, its defaults recorded.
---

# Expansion

The plugin's `Kinds of work`, `TODO-AGENT.md` and `Doing a piece of work` hold how an entry is
built; this file adds how TCL runs the pass.

- **The queue:** the corrective work comes first, from one running list. A triage groups the open bugs
  by root cause, orders the groups and finds the same mistake's other places. The order has four steps,
  foundations first within each: what can lose or expose something, what a person typed included, or undo
  what another person decided; what people meet in normal use, moderators and those who use the keyboard or
  a screen reader among them; what a page says wrongly, or not at all, once something has failed; odd input,
  bad timing and tests that fail now and then. What puts itself right within a day and loses nothing, as a
  number that a nightly pass corrects, goes last of all. A bug found meanwhile is written down and comes after those in
  order, unless it can lose or corrupt stored data or expose private content: that one is worked next.
  Once enough have come in, all are triaged anew. When no bug is left, a use pass checks the fixed site
  before the rulings, features and polish follow in the plugin's kind order, and another use pass ends
  the pass. The session can ask for a use pass sooner, which then comes before the next item.
- **What is a `bug`:** something built does the wrong thing and the right answer is clear, wherever
  the entry came from. So is a page or an action that is built and that nothing on the site leads to,
  and what a person cannot do at all by the keyboard or a screen reader; any other fault of
  accessibility is `polish`. A `ruling` or a `feature` is new behaviour (incident 2026-12-24: thirteen
  faults, listed as rulings and features by their source, stood behind the hold on those kinds).
- **What the site offers without effect, or does without offering it, is taken out only once its origin is known,
  also where its entry says to take it out** (incident 2026-12-31: a setting went that Brian had asked for in the
  design talks). The spec, the `*_Deliberations.md` files, the design talks in `GeminiDiscussions/` and git
  history are searched for what it was for. Where all but its last step is built, and what it does, for whom and
  when is settled by the code or on record, as for a notification that is offered, worded and linked but never
  sent, that step is built. Otherwise it goes, unless a rule line keeps it. Where the design has it, with a
  reason or without, the same commit keeps it as a feature in a `decide` entry of `TODO-OWNER.md`, which says
  where the design has it and what building it takes. That entry puts it to Brian, so taking it out is no fix
  against a choice of his.
- **A defect is fixed at its root cause, everywhere it is:** where every path sharing the defect
  already goes through one piece of code, the fix goes there. Before fixing, search the codebase for
  every other place with the same mistake and correct them all in the item; its commit names the
  search and removes every entry the fix settles. An item changes at most about 20 product files, since
  one agent's context holds no more: where the places need more than that, correct those where the
  mistake costs a user most, and the rest go in one entry that lists them all. Places the reviews find
  missed are corrected only when they add no more than about five product files, and otherwise all go
  in that entry, for a builder and three reviewers of their own: one second look alone reads what a
  finisher adds (TA-0207's nine files brought a way to lose a draft, and the item was undone).
- **Small fixes on the same pages or in one area of the site are worked as one item, a bundle.** The triage puts
  together two to four fixes for which the same agent would read the same code or the same rules: on the same
  pages, among the pages of one feature, such as the moderators', or of one kind of layout or control across
  pages, such as layouts on a phone. None is of the order's first step, together they name about eight product
  files at most, and each is small: one to three product files, the right answer plain from the entry, its
  mistake in no other place, and nothing of stored data, sign-in, permissions, who sees what, the safety of
  links, a migration or a control that other pages rest on. They share the reading, the reviews, the check and the commit, never their code: each is
  corrected in its own terms and has the tests it would have alone, the commit's message says of each what was
  wrong and what was done, and a reviewer judges each by itself and names the entry a finding is about. An
  entry that is not real or already done goes in the same commit, which says why. A fix that fails, or turns
  out larger, more than about three product files with every place that has its mistake, is taken out of the
  change and its entry stays, with what was found; the others go on without it, and it is worked by itself.
- **A fault seen while an item is worked** is corrected in it in two cases. What the item's own change brought
  in is the item's, however minor, the finisher's to correct after the reviews and a mender's after the second
  look, where a comment that is merely inexact, and claims no control that is missing, is left to the batch
  outside the run; only a fault with no plain, small correction gets an entry, which says that the item brought it in. An older fault is corrected
  with the item where all of this holds: its builder or a reviewer saw it, it stands in one or two product files
  that the change already holds, its mistake in no other place, the right answer is plain, it needs no
  migration, no new default and nothing of Brian's to decide, and no `blocked:` line marks its entry; a bundle
  takes in none of the order's first step. At most three of them, each named in the commit's message, its entry
  removed where it has one. Every other fault gets an entry, for the triage to put in order and to bundle.
- **A bug is left unfixed only where all three hold:** only someone deliberately doing something odd
  can cause it, never an ordinary person, however rarely (two tabs, a slow connection, a double
  click, a delete at that moment, an ordinary copy and paste); only they are affected, and nothing is
  saved wrongly, lost, what was typed included, or shown to another; and the fix costs the site more
  than the fault, by many places changed or a rule that every later page must follow. Rare or small
  is never a reason. Its entry stays, or is written, with `blocked: won't fix: <who causes it and why the fix costs more>, <date>`, so that
  Brian can overrule it; one an ordinary person meets is a bug again.
- **The search finds places to correct, never code to merge:** each place is corrected where it
  stands, in its own terms, and keeps its own rule, message and shape. New shared code is written for
  them only where the reuse test below holds: they carry one decision, and would have to change
  together. Two places making the same mistake is not that. A place whose defect only looks like the
  others', or where it is in doubt, is a different defect and gets its own entry.
- **A mistake an earlier commit already fixed elsewhere** gets an automated check in the same item, as
  the plugin's `Mechanize a rule after its second failure` says, wherever a test or a gate can see it.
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
- **A fix that goes against a choice of Brian's is not built,** wherever that choice is on record: a rule file, a
  comment or a convention that names it as his, an answer of his in a commit or an old doc. The entry gets
  `blocked: goes against Brian's choice of <what, when, where it is on record>, <date>` and the outcome's note
  says so, for the session to put it to him; that the choice's reason seems to have fallen goes into the
  line and is his to judge. An item that can be done without going against it is done so (incident
  2026-12-27: a fix of the counts on profiles overturned his pick of 2026-08-08, which only its commit said).
- **Nothing else waits for Brian.** An entry needing what no default can answer, because it is
  outward-facing, irreversible, legal or costs money, gets `blocked:` naming the `TODO-OWNER.md`
  entry that tracks what it needs, in one commit; when none tracks it, that commit adds one, of the
  kind it needs (`decide`, `check` or `task`).
- **A last attempt that fails** sets its changes aside, then writes the entry's `blocked:` line
  and commits it alone.
