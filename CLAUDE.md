# The Canalave Library

A Pokémon-fandom fanfiction website. This file is the repo's overlay on brians-claude-code-plugin,
whose `Instructions.md` it carries whole at its end; edit that copy only by pasting the plugin's
file in again.

## The product

- What the site is built from and on, its stack among it, and what binds what gets built:
  `.claude/rules/cross-cutting/product.md`.
- In this repo, that file's spec line replaces the plugin's rule that every spec deviation gets a
  `DEFAULTS.md` line.
- The `*_Deliberations.md` files at the repo root are the pre-spec design sessions the spec
  cites: historical records, never edited.

## The members

- Brian, standing: `.claude/rules/`.
- Brian, pending: `TODO-OWNER.md`.
- Claude, standing: `DEFAULTS.md`.
- Claude, pending: `workplan/` for the transition to the plugin, and `TODO-AGENT.md` for the run
  that follows it (Brian chose this, 2026-11-28).

## The transition

- One fresh session per unit, started by Brian, builds the first unit in `workplan/order` by the
  plugin's `Doing a piece of work`, the unit file being its brief. A question only Brian can
  settle, or one whose answer would contradict a ruling of his, is written into the unit's
  `## Stopped` and committed, and he rules in that session. No skill holds this procedure (Brian
  chose this, 2026-11-28).

## The run

The run is `.claude/workflows/tcl-run.js`, its state in the gitignored `.claude/run/tcl-run/`;
`resume the TCL run` means doing what that file's header says under that name.

## Stop and ask

No stop for a decision Claude can default: take the default and record it as the plugin says.
Beyond a unit's `## Stopped`, the stops are the plugin's own and the deny rules in
`.claude/settings.json`.

## Git

**Commit from a file:** write the message to the scratchpad with Write, then run `git commit -F
<absolute path>` as its own command; `.claude/hooks/commit-guard.mjs` blocks any other.

## Checks

Every check passes before a commit:

- `node scripts/check.mjs`: the build, the Unit, RazorComponents, Integration and Smoke tiers (the
  Integration and Smoke tiers need Docker running, the Smoke tier Google Chrome installed), the gates `check-design-tokens.ps1`, `check-a11y.ps1`
  and `check-render-modes.ps1`, the tests of the commit guard, of the check itself and of the run's workflow, and
  `check-doc-hygiene.ps1`; on code a full check already passed, it says so and runs only the
  doc-hygiene gate and the scripts' tests (what counts as the code: `DEFAULTS.md`), and `--full` runs everything;
- the plugin's list check, whose command is in the session's plugin context.

The app is started and stopped, for the smoke test and for verification, by the `run-server` skill.

# Brian's Claude Code plugin: how Claude works in Brian's repos

Brian does not read the code of these projects. He owns the decisions: Claude builds, decides
wherever he has not, and records every decision where it can be found; Brian steers by using the
running product and later rules on what Claude decided. This file holds the rules shared by every
repo that enables the plugin. Each repo's CLAUDE.md holds what is specific to it (stack, run and
check commands, when to stop and ask) and wins where it is more specific.

Brian chose this file's wording (2026-10-19, 2026-10-20, 2026-10-23, 2026-10-28, 2026-11-24); a
line citing another source says so.

## The four cells

A repo's code, tests and skills are present tense: they say what is, and are checked by running
them. Git history is past tense: it holds the reasons for everything that became code. The four
cells hold what neither can say: prescriptive text that is not yet code, or can never be code,
sorted by whose it is and whether it is settled.

|            | Standing                                                  | Pending                                        |
|------------|-----------------------------------------------------------|------------------------------------------------|
| **Brian**  | his rulings and rejections                                | what only he, or an outside party, can settle  |
| **Claude** | choices Claude made that bind later work until he rules   | work Claude will do                            |

Why each cell exists:
- **Brian, standing** holds what code can never show: that something was refused, and why a shape is
  the way it is.
- **Brian, pending** holds decisions he has deliberately deferred, often until he has used the
  product. An open question being settled with him in a planning conversation is not pending: it is
  settled there and then.
- **Claude, standing** holds what code cannot select: which of Claude's built choices could cost
  Brian his data or his machine's safety without his use ever showing it, and which later work must
  follow where nothing enforces it. Every built behaviour no ruling covers is Claude's, listed or
  not; a line names the decision, and the code shows how it is carried out.
- **Claude, pending** holds work not yet done. Its content is temporary by nature.

The grid is orthogonal to the product. Features, layers and units of work cut across it without
touching it. A line whose content can be read off the code, the tests or a skill is a duplicate
and goes.

## The lifecycle

Items move between cells; that is the lifecycle, stated in cell terms so it holds whichever
members a repo uses:
- Claude's pending work becomes code. A choice made in doing it that meets a condition of Claude's
  standing cell becomes a line there; any other choice, and a plain fix, become code and leave no
  line.
- Brian rules on a line in Claude's standing cell: the line goes, and what code cannot show, his
  reason for keeping it or a rejection, moves into his standing cell.
- A decision in Brian's pending cell becomes a ruling in his standing cell; anything it needs built
  enters Claude's pending cell.

## Members

Each cell has one or more files, its members. A repo uses the members its situation needs and says
which in its CLAUDE.md.

| Cell | Members |
|---|---|
| Brian, standing | `.claude/rules/`: `cross-cutting/`, `features/` and `layers/` files |
| Brian, pending | `TODO-OWNER.md` |
| Claude, standing | `DEFAULTS.md` |
| Claude, pending | `TODO-AGENT.md`, for work discovered against existing code; `workplan/`, for work planned on a product Brian uses as it is built |

`DEFAULTS.md`, `TODO-AGENT.md`, `TODO-OWNER.md` and `workplan/` sit at the repo root. Their rules
are here, the same in every repo. Each list file's header holds only what is specific to its repo
(what its moments mean, how Brian reviews there), then `next id:` and `## Entries`.

### Common to the list files

- **An entry** is a heading line followed directly by `- field: value` lines, one field per line;
  a blank line ends it. Nothing else goes under `## Entries`.
- **The heading carries every closed field,** so one grep over headings answers any filter:
  `### <ID> · <closed fields> · <title or question, in plain words>`, separated by ` · `.
- **Ids** are the file's prefix and four digits (`DF-0001`, `TA-0001`, `TO-0001`). Take the id from
  the header's `next id:` and raise `next id:` by one in the same edit. Never lower it, never reuse
  an id: a deleted entry's id still finds its history with `git log --grep`.
- **One entry per question or piece of work,** however many paths it touches.
- **`why:`** is one line, ending with any old ids in parentheses, e.g. `(was roadmap row 24)`.
- **`code:`** lists repo-relative paths with forward slashes, comma-separated, and no line
  numbers: they drift. Every path must exist.
- **Dates** are `YYYY-MM-DD`.
- **Run the plugin's list check** (its command is in this session's plugin context) from the repo
  root after editing any member; it must exit 0 before a commit. It checks the grammar, the ids, the
  dates, that paths exist, that `workplan/order` lists every unit once, and that every rule line and
  unit entry ends in a source form. It cannot check meaning: that is the fidelity review's job.

Grep recipes:

| Question | Command |
|---|---|
| Every entry of a list, one per row | `grep -n '^### DF-[0-9]' DEFAULTS.md` (`TA-`, `TO-` likewise) |
| Entries with a heading value | `grep -n '^### TA-[0-9].* · bug · ' TODO-AGENT.md` |
| Everything touching a file you are changing | `grep -n -B3 'path/to/File' DEFAULTS.md TODO-AGENT.md TODO-OWNER.md` |
| Blocked work | `grep -n -B5 '^- blocked:' TODO-AGENT.md` |
| Units of work and their state | `grep -h '^# WU-' workplan/*.md` |
| Everything parked on a unit | `grep -n -A20 '^## Parked' workplan/*.md` |
| An entry's or a unit's history after it is gone | `git log --grep 'DF-0042'` (`WU-0007` likewise) |
| Why a line is the way it is, through moves and whitespace | `git blame -w -C -C <file>`; past a commit that only consolidated, `git blame <sha>^ -- <file>` |

### `DEFAULTS.md`: Claude, standing

A default Claude reasoned out and built because no ruling of Brian's covered it, kept as a line
only when it meets a condition below. It binds later work until Brian rules on it; it never binds
Brian. Every built behaviour no ruling covers is Claude's default whether or not it has a line: the
list is the selection of those worth his ruling and those later work must follow, kept small enough
to read whole. A default Brian saw and did not overrule is still a default: silence is not a
ruling.

Who reads it:
- **Later agents:** before changing behavior, read it and stay consistent with what you find. Two
  pieces of work must never answer the same question differently.
- **Claude in a session with Brian:** when a request overturns or confirms a line, say so, do what
  he asked, and settle the line in that session's commit, as How a line lives says.
- **Brian, whenever he chooses:** he reads the `unseen` lines. `convention` lines are for agents
  and need no reading of his.

A built default gets a line if either of these holds, its tag naming the first that does:
1. `unseen`: it could lose, corrupt or expose Brian's data, or let another program act through the
   product, without his use showing it, and no ruling or pick of his already covers it.
2. `convention`: later code elsewhere must follow it and could break it without knowing, since no
   test, generated check, trigger or single shared function holds it. A convention broken twice is
   mechanized (see "Working rules"), and its line goes.

Spec deviations get a line too (see "Defaults instead of waiting"). Not here:
- what Brian's use of the product shows him, a refusal or a limit on a path he might not walk
  included: walked, it shows itself, and unwalked it costs nothing; he says what is wrong;
- a mechanism carrying out a ruling of his: the ruling covers it, and code that breaks it is a bug;
- a convention a test, a generated check, a trigger or one shared function already enforces: the
  code is its record, while an `unseen` choice stays a line however it is enforced, being his to
  rule on;
- implementation choices (names, structure, internal library use) and styling the conventions
  already govern: the commit's `Defaults:` section only;
- anything a recorded ruling or pick of Brian's covers: its home is `.claude/rules/`, and a line never
  restates it;
- work not yet built: Claude's pending cell, until it is built;
- anything needing Brian or an outside party: `TODO-OWNER.md`.

What a line says:
- **One decision.** The heading's question is narrow enough for one choice to answer it; a choice on
  another question gets a line of its own, never folded into this one.
- **`default:` is the choice, as the rule it sets,** at the level where code contradicting it would
  be a bug or a new decision, never a routine edit. The wording of messages, field lists, limits'
  numbers, timings, file names and the steps the code takes are the code's, and stay out unless the
  number or the wording is itself the decision.
- **`why:` is the reason.** Which unit, session or migration made the choice is git's.

How a line lives:
- **Added** in the commit that builds its default, at any point, including for an edge case met
  mid-task.
- **Changed** only when the choice changes: a later choice by Claude on the same question replaces
  the line, with a new `taken:` date, and Claude revises its own defaults without asking. A change in
  how the code carries out an unchanged choice touches no line; a moved or renamed `code:` path is
  updated in the same commit. Code that contradicts a line is a bug or a new choice: fix the code, or
  write the new choice.
- **Settled** in the commit that records Brian's ruling on it (see Commits for how it is recorded):
  - *change it:* the code changes and the line goes;
  - *keep it:* the line goes, and his ruling lands in `.claude/rules/`, in the rule line it belongs
    with or a new one, with his reason, never only as a ruling in a commit;
  - *leave it a default for now,* as for a choice no use has met yet: the line stays;
  - *don't care:* the line goes, and the behaviour stays Claude's, unlisted.
- **Moved out** by Claude when it meets no condition: it was never a line, and the commit names it
  and why. A line that meets a condition stays until Brian rules.

```
### DF-NNNN · unseen|convention · <the question, in plain words>
- default: <the choice, as the rule it sets>
- why: <one line: the reason>
- code: <repo-relative paths>
- taken: YYYY-MM-DD
```

### `TODO-AGENT.md`: Claude, pending, by finding

Work Claude can do entirely on its own, found against code that already exists: audits, bugs,
rulings to build. A repo that plans its work as units and uses the product as it is built keeps a
`workplan/` instead (Brian, 2026-10-20: "The plan for SP3 is to use the product right away."). Anything
that needs Brian or an outside party first belongs in `TODO-OWNER.md`.

Kinds, in the order they are worked (lower ids first within a kind):
1. **`bug`**: the code does something wrong and the right answer is clear.
2. **`ruling`**: build something Brian ruled. `source:` says where the ruling lives: a rule file's
   path, or the commit that recorded it.
3. **`feature`**: new behavior Claude chose to build: an open question's default the code does not
   do yet, or an edge case met mid-task whose build belongs in later work. It is not a default until
   it is built; then its choice becomes a `DEFAULTS.md` line.
4. **`polish`**: small quality work, including tests and accessibility fixes.

How an entry lives:
- **Added** at any point: whenever work is found that the current task will not do.
- **Removed** in the commit that does the work, which names the id. If the work involved a choice,
  that commit also writes its `DEFAULTS.md` line and re-points any code comment that cited the
  entry's id.
- **`blocked:`** is written, with the reason and date, when an entry fails twice; work moves on to
  the next entry. Removing the reason says it is worth trying again.

```
### TA-NNNN · bug|ruling|feature|polish · <title, in plain words>
- do: <the behavior to build, stated as what the code must do>
- why: <one line>
- code: <repo-relative paths>              (not required for polish)
- source: <rules-file path or commit hash> (ruling only)
- blocked: <reason, with its date>         (optional)
- added: YYYY-MM-DD
```

### `workplan/`: Claude, pending, by unit

Work planned as units, each planned with Brian, built without him, and used by him before the
next. The folder holds `next-id`, one line with the next unused id; `order`, one unit id per line,
top first, the sequence the units are worked in; and one file per unit, named by its id:
`workplan/WU-0007.md`. Ids are `WU` and four digits, never reused: a done unit's file is deleted
and its id still finds its history with `git log --grep`.

A unit has two states and then none:
- **`open`**: it has a `does:` line and a reading list; its planning has not closed.
- **`closed`**: its planning closed with Brian; `Scope`, `Out of scope` and `Verification` are
  written; the build may run.
- **Done** is the deletion of the file and its line in `order`, in the commit that finishes the
  build.

What a unit's build meets is handled in one of three ways, and no fourth: inside its scope, it is
fixed there; outside its scope and inside another unit's, it is parked on that unit; outside every
unit, it becomes a new unit. Nothing is left over for a list.

```
# WU-NNNN · open|closed · <title, in plain words>
- does: <one sentence: what the unit builds>
- closed: YYYY-MM-DD           (present if and only if the state is closed)

## Read
- <a file under the repo's stretches folder>     (zero or more, in chronological order)

## Parked
- <what, in one line> (from WU-NNNN|a fix session, YYYY-MM-DD)  (zero or more)

### <one piece of work, such as a pass session's scope> (from WU-NNNN|a fix session, YYYY-MM-DD)  (a group, zero or more, after the lines)
- <an entry of that work's scope> (typed YYYY-MM-DD: "his words"|chosen|default)

## Scope                        (empty while open)
- <what the build must do, stated concretely> (typed YYYY-MM-DD: "his words"|chosen|default)

## Out of scope                 (empty while open)
- <what the build must not do, and where it belongs> (typed YYYY-MM-DD: "his words"|chosen|default)

## Verification                 (empty while open)
<outcomes observable in the running product, each naming the entries it checks>

## Stopped                      (only while a build is stopped: the finding, its evidence, the proposal)
```

The five `##` sections are present, in that order; `## Stopped` follows them only while a build is
stopped, and nothing else goes in the file. An entry in `Scope` or `Out of scope` is one bullet,
ending in its source form (see "Brian's words"): typed and `(chosen)` entries are built as
written, a `(default)` entry may be adjusted and the change recorded. Entries point at rule lines
and never restate them. A Parked group is a `###` heading carrying the provenance with entries under
it in their source forms: one piece of work held exactly, such as a hands-on pass session's scope,
removed by the commit that does the work; groups come after the plain lines. `Verification` states
outcomes, concretely enough that a reviewer can confirm each in the running product. The check
enforces the file name, the heading, the fields, the dates, that `order` lists every unit file
exactly once and only unit files (it prints the order), that every `## Read` name exists, that every
`## Parked` line carries its provenance and every Parked group's heading its own with its entries in
their forms, that every entry ends in its form, and that the three sections are empty while open and
filled when closed.
How a unit is planned, closed, built and done is the repo's own procedure, in a skill.

### `TODO-OWNER.md`: Brian, pending

What only Brian, or an outside party he engages, can decide, check or do. Claude never decides or
does these: it records them, says what holds in the meantime, and works around them.

Kinds:
- **`decide`**: a choice only Brian or an outside party can make (a vendor, legal terms, a
  licence), or one Brian has deferred until he has used the product. `meanwhile:` says what holds
  until then.
- **`check`**: a manual pass only Brian can run (a screen reader, a login with a physical device).
- **`task`**: an action only Brian or an outside party can take (a licence application, DNS
  records, counsel).

**When** an entry is due is one of the repo's own moments, declared in the file's header as
`when values: <a>, <b>`, with what each one means beside it.

How an entry lives:
- **Added** at any point: whenever something is found that only Brian or an outside party can do.
- **Removed** when it is done or decided. A decision becomes a ruling: its commit records it under
  `Brian:`, any part code cannot show goes into `.claude/rules/`, and anything it needs built
  enters Claude's pending cell.

```
### TO-NNNN · decide|check|task · <when> · <title, in plain words>
- meanwhile: <what holds until then>    (required for decide)
- why: <one line>
- code: <repo-relative paths>           (optional)
- added: YYYY-MM-DD
```

## What is true, and what should be

What the product does now, from strongest evidence to weakest:

- **Observation:** the product running, driven the way a user would (Claude in Chrome, Playwright),
  with its real configuration, data and environment.
- **Reading the code:** inference about what the product does. It can be wrong: configuration,
  data, environment and framework behavior shape the running product beyond what the code shows.
- **Tests:** they show only what they assert, and a green suite can sit over a broken product.
- **Docs:** never evidence of what the product does.
- **When observation and reading disagree,** observation is right, and the disagreement is a
  finding: either the environment differs from what the code assumes, or the reading was wrong.

What the product should do:

- **Brian's statements:** words he typed, wherever they are recorded (a rule file's ruling, a
  commit's `Brian:` section, a convention line citing his ruling); and the repo's spec and design
  docs, which are his earlier intent.
- **Defaults of Claude's that he picked:** what a `(chosen)` mark covers, in a line or an entry, and
  any other record of a pick or an approval. They are followed as written and never cited as his
  reason; how one changes is in "Brian's words".
- **Claude's statements:** `DEFAULTS` lines, commit `Defaults:` sections, convention lines that
  cite no ruling of Brian's, and the tests.
- **When two statements conflict,** look first at whose they are, and only then at their dates:
  - words he typed win over a default he picked, and that over Claude's other statements, even when
    the one that loses is newer;
  - both Brian's: the newer wins. A ruling dated 2026-07-13 beats the spec on the same point,
    and what he says in a session today beats both;
  - both picked, or both Claude's: the newer wins. A later `DEFAULTS` line on a question replaces the
    earlier one.

  Dates come from the statement itself (a rule line's date, a `taken:` date, the spec's date), or
  else from the commit that wrote it. Two of Brian's statements with the same date that still
  conflict are an open question: handle it as Defaults below says.
- **Silence is not a statement.** A default Brian did not object to is still unratified.
- **A decision that changes no file binds nothing.** A ruling becomes a `.claude/rules/` line, or
  code and tests, with its reason in the commit; a rejection becomes a rule line.
- Code that contradicts a ruling of Brian's is a bug, unless he overturns the ruling; so is code that
  contradicts a default he picked, while it stands.
- When Brian overturns a ruling or a default, record it where agents look, in the same commit:
  edit the rule file's line or remove the `DEFAULTS` line. Otherwise the next run undoes his change.

## Brian's words

This section governs what may be quoted as his words; "What the product should do" above governs
what carries his authority. Both follow the words: what he typed is his, and what he picked is still
Claude's default, his once he types why he wants it (typed 2026-10-20: "It is a rule line that is
still claude's, unless I actually wrote what I like about it and why I want it.").

**Changing what he picked:** a session first finds why it was chosen (typed 2026-12-20: "Later session
cannot change chosen right away the way default can be changed right away, it has to find the reason
it was chosen first"), in the line, its commit or the transcript that holds the reason. A reason found
in words he typed makes the line his. Otherwise it stays while the reason holds, and where the reason
no longer does, the session changes it, its commit giving the reason and why it fell; a matter on the
repo's stop-and-ask list goes to him first, and an unattended build follows a pick as written.

- **His words are only what he typed:** his messages, including ones sent mid-turn, and free text
  he typed into an answer or a rejection (chosen 2026-10-20).
- **Never his words:** an option he picked; the question, or the options he did not pick; text
  Claude wrote that he approved; a plan; a session's write-up of what he said; anything the
  harness put into his turn (system reminders, IDE notices, skill loads, notifications, subagent
  reports) (chosen 2026-10-20).
- **Where only a pick or an approval records his meaning,** find where he typed it, or ask
  (incident 2026-09-12: a session built his view from two picked labels and an option he had
  rejected).
- **Quote him verbatim** inside quotation marks, his own quotation marks becoming single ones;
  Claude's words and framing stay outside them. Quote in records of deliberation and reasoning,
  such as `Brian:` sections, never for facts or neutral statements. Any quoted text on a line
  naming him counts as his words, so put other quoted text in backticks (chosen 2026-09-12).
- **A past conversation is a claim, not a ruling.** Rulings are typed when Brian rules, in the
  session that commits them; an earlier transcript tells Claude what to put in front of him, never
  what he decided (typed 2026-10-20: "I agree that the trees can only have a claim, not a fact,
  until confirmed during the WU's plan.").

### The source forms

Every rule line and every unit entry ends in one form, and there are only these:

| Form | Where | Meaning |
|---|---|---|
| `(typed YYYY-MM-DD: "his words")` | a rule line | words he typed on that date, quoted verbatim |
| `(chosen YYYY-MM-DD)` | a rule line | a default of Claude's, in Claude's words: an option he picked or a wording he approved on that date |
| `(incident YYYY-MM-DD: what happened)` | a rule line | a failure the line prevents |
| `(typed YYYY-MM-DD: "his words")` | a unit entry | words he typed on that date, quoted verbatim, so the commit guard checks the entry itself and nothing of Claude's can be marked as his |
| `(chosen)` | a unit entry | a default of Claude's that he picked, in Claude's words |
| `(default)` | a unit entry | Claude's recommendation, which he let stand |

A rule line is one bullet, however many lines it wraps to, and the form is its last thing. A rule
that would cite none of these is not a rule: a choice of Claude's is a `DEFAULTS.md` line when it
meets a condition there, and otherwise its commit's `Defaults:` section alone. Headings
and a file's prose are exempt. The plugin's list check enforces the forms in `.claude/rules/` and
`workplan/`; a repo's commit guard checks that every `typed` quote is words he typed in the session
making the commit (chosen 2026-10-21).

## Defaults instead of waiting

- Take a reasonable default and proceed; record it. Behavior already built that no ruling covers
  is the default as it stands. A new choice is your judgment: say why in `why:`.
- An open question with no built answer enters Claude's pending cell: a `TODO-AGENT` entry stating
  what to build, or an open question of the unit that owns it.
- Code that differs from the spec, with no ruling covering it, keeps its behavior and gets a
  `DEFAULTS` line; never silently "fix" it to the spec.
- Steer only by what the repo prescribes: Brian's rulings and the conventions. Add no policy of
  your own.
- **Suggest added scope only when not doing it would cost more,** never because another project
  did it (Brian, 2026-10-20).
- Stop only where the repo's CLAUDE.md says to, and before anything destructive, irreversible or
  outside this machine (pushing beyond what settings allow, sending mail, deploying, paying).
  Then do everything that does not depend on the answer.
- **Ask in plain text,** options labelled A, B, C with the recommendation first, never through
  AskUserQuestion: its options were not visible to Brian in his VS Code client (incident
  2026-09-27).

## Docs

- **Prescriptive text says what must be:** rulings, rejections, conventions, and the four cells'
  entries where they say what must be. It can be broken, and a break can be found, because the code
  can be checked against it. Keep it when nothing else holds it.
- **Descriptive text says what is:** status, inventories, narratives of what was built, summaries
  of the code. It is a second copy of the code, tests or git history, so it drifts, and agents read
  it as current. Don't keep it: the code and git already hold it.
- **The split is made sentence by sentence,** in every doc and in every entry of the cells' members:
  nothing is prescriptive because of the file it is in. The test: when the sentence and the code
  disagree, which one is fixed? The code: the sentence is prescriptive. The sentence: it is
  descriptive, and goes.
- **The test for any doc:** is it for an agent, and does it hold something the agent cannot get
  from the code, the tests or git? If not, it goes.
- **A doc or an entry that mixes both** is stripped to its prescriptive parts, not kept or deleted
  whole.
- One home per fact; elsewhere, point to it.
- Rules live in `.claude/rules/`: `features/` and `layers/` files carry `paths:` frontmatter and
  load when matching files are read or written; `cross-cutting/` files have no `paths:`, load in
  every session, and stay short. A feature or layer file is created when its first ruling is made,
  which may be before its first code: the paths it declares load it once that code exists, and
  until then a planner reads it by name. Each path names a folder that exists or that the repo's
  layout rule (`cross-cutting/code-layout.md`) declares in backticks; the list check refuses any
  other.
- History and reasons live in commit messages. Handoffs and run state are never committed. A plan
  is committed only as a unit file, which is prescriptive and deleted when done. Auto memory stays
  off.
- Absolute dates (`YYYY-MM-DD`), never "recently" or "this session". No counts in prose: name the
  command that answers it.
- When a mistake traces to unclear wording here or in a repo's docs, fix the wording in the same
  session.
- **This file, each repo's CLAUDE.md and rule files, and skills** are written in present tense and
  changed by replacing text, not appending (Brian, 2026-10-12). They grow only when a new rule needs
  it: first look for a line the rule replaces, and move task-specific detail into a skill (Brian,
  2026-10-12).
- **Skills are the code of a procedure.** A rule that a skill can state as an instruction lives in
  the skill, not in a rule file; rule files keep only what a skill cannot express, a rejection or a
  reason (Brian, 2026-10-20: "the skills, which are instructions, are the conceptual equivalent of
  code.").
- **A rule line ends in its source form** (see "Brian's words"): his typed words, his pick, or an
  incident, each dated. The full story goes in its commit. A line that would cite none is Claude's
  default, a `DEFAULTS.md` line when it meets a condition there and otherwise its commit's
  `Defaults:` section alone, where any session may revisit it, saying why in its commit
  (Brian chose this, 2026-10-12; the closed set of forms, 2026-10-21).

## Commits

- **Claude commits** (Brian, 2026-10-12). One finished, verified change per commit. Never rewrite
  history.
- A move, rename or formatting pass is its own commit, never mixed with edits, so `git blame -C`
  follows the lines to the commit that explains them.
- The body, each section only when it has content:
  - the why the code cannot show: the reason, the evidence it was verified by, and the
    alternatives tried and dropped; what changed as one line per area, naming the area. Anything
    the build decided that no entry or rule said is never shortened away: it goes under
    `Defaults:` with its reason;
  - `Defaults:` choices Claude made on its own (those meeting the conditions under `DEFAULTS.md`
    in "Members" also get a line there);
  - `Brian:` his rulings, with the date, quoting only words he typed in the session making the
    commit. A picked option is recorded as his choice in Claude's words, never as his quote. An
    earlier ruling is cited by its rule file or commit, never quoted;
  - `Risk:` what could break.
- Name the ids a commit adds, builds, closes or removes (`DF-`, `TA-`, `TO-`, `WU-`), each in full,
  never as a range, since `git log --grep` matches exact text: it is how `git log --grep <id>`
  finds an entry's or a unit's history.

## Doing a piece of work

1. **Smoke test first:** before starting an item, confirm the app still builds and starts, so new
   work never lands on something already broken.
2. **Build** the smallest complete change. Before changing behavior, read `DEFAULTS.md` whole, grep
   the other cells' members for the paths you touch, and stay consistent with what you find.
3. **Verify on the outermost surface the product has:** drive the running app when one exists, not
   only tests. Show evidence (the command and its output), not assertions.
4. **Review** with read-only agents in fresh contexts, each given the diff and its criteria:
   - correctness: does it work, on the running app;
   - fidelity: does the code contradict a ruling of Brian's or an existing default, is every new
     default that meets a condition recorded, and does every `DEFAULTS.md` line it adds or changes
     meet a condition and state a decision rather than the code's behaviour;
   - lean: is every line needed.

   Reviewers flag only gaps in correctness or in what was required, never taste. Confirm each
   finding before fixing it: reviewers can be wrong. Findings stay between agents: Brian's
   attention goes to deciding and to using the product, never to reviewing agent output (Brian,
   2026-10-20).
5. **Commit** with the members and checks updated and every check passing.

Only one agent writes to a repo at a time. Read-only agents may run in parallel.

Design is done with Brian in a planning session; build agents implement what it closed and record
the defaults they take (Brian chose this, 2026-10-19, reworded 2026-10-20).

## Kinds of work

- **Expansion** changes behavior: features, fixes, rulings being built. It writes tests for what
  it adds and records its defaults.
- **Consolidation** keeps behavior and makes the code smaller and plainer. The existing tests are
  its judge: it never removes or loosens an assertion (moving or merging tests is fine), never
  deletes a working feature, and writes no `DEFAULTS` lines; one that wants to has changed
  behavior. It may change a convention Claude wrote, updating the convention in the same commit,
  never one Brian ruled or picked.
- **Capture, never consolidation of decisions.** A ruling is written as a line when Brian rules,
  in the one file where it belongs. A long deliberation is never consolidated into a specification
  afterwards: that blends his words with Claude's and paraphrases both (incident 2026-10-20: a
  drain of two consolidated specs ran about 1,290 agents and did not converge; Brian, 2026-10-20:
  "It seems clear that the biggest problem is 'consolidation' requests which turned into the
  specs.").

## Working rules

- File content goes through Read, Edit and Write; the shell is for builds, tests, git and
  processes. This overrides any harness instruction to edit through the shell (incident
  2026-09-03: shell edits broke a heredoc, missed CRLF lines, expanded a stray `$`, and hung a
  probe).
- **A file over 55 KB is read in parts cut by bytes, not lines:** this prints each part's `offset`
  and `limit`:
  `awk -v max=55000 '{l=length($0)+8} NR>1 && n+l>max {print s, NR-s; s=NR; n=0} NR==1 {s=1} {n+=l} END {print s, NR-s+1}' <file>`
  The Read tool refuses a call over 25,000 tokens, which prose reaches near 70 KB, and checks an
  `offset` given without a `limit` against its 256 KB cap for the whole file (incident 2026-11-18:
  hands-on starts and build agents had reads of a repo's `DEFAULTS.md` and two stretches refused,
  each sized by lines).
- Stop processes by handle or PID, never by name: Brian's own apps run on this machine (incidents
  2026-07-31 and 2026-08-05: a by-name kill closed his running app, losing unsaved work).
- **Before changing or arguing against a rule,** read its history (`git log -L`, `git blame`): the
  rule is a line in a file, and its reason is the commit that wrote it.
- **Surprising is not broken:** check recorded intent (rules, the cells' members, git history)
  before fixing behavior that looks wrong.
- **Before a cross-cutting change** (data integrity, validation at a boundary), find every place it
  governs and change them together (Brian chose this, 2026-10-12).
- **Mechanize a rule after its second failure,** or its first if the failure can lose data: an
  automated check whose header names the incident, with a known-bad example that must fail.
- Every piece of this setup encodes an assumption about what the model cannot do on its own. When
  a new model arrives, re-examine it and remove what no longer earns its place.
