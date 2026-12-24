export const meta = {
  name: 'tcl-run',
  description: "The Canalave Library's run: consolidate, expand through TODO-AGENT.md, consolidate again, each item built, reviewed, finished and committed; returns at a checkpoint, a halt, a stop or the end",
  phases: [
    { title: 'Preflight', detail: 'Docker, Postgres, the dev port, a browser' },
    { title: 'Audit', detail: "one read-only audit per slice gives a round's fixed queue" },
    { title: 'Queue', detail: "the expansion's root-cause groups, then the next TODO-AGENT.md entry in kind order" },
    { title: 'Build', detail: 'one builder per item, two items side by side where they can share a step' },
    { title: 'Review', detail: 'correctness, fidelity and lean, read-only, in parallel; then a second look at what the finisher changed' },
    { title: 'Finish', detail: 'confirm and fix the findings, run the checks, commit; a pair is combined and checked once; a revert when the second look fails' },
    { title: 'Use', detail: "a stand-in use pass once expansion's fixes are done, at its end, and after the last consolidation" },
  ],
}
// CLAUDE.md points here. The launching session, left open, runs this script and keeps its state, since the script
// reaches no file and no clock:
// - State: .claude/run/tcl-run/, gitignored. state.json holds `args`, the next launch's args, and `active`, the running
//   launch's task id, run id and output file; log.md gets one entry per return; a file named `stop` is a stop request.
// - Setting the tree aside: if `git status --short` shows changes, `git add -A`, without which a stash is refused in
//   the middle of a conflict, then `git stash push -m "tcl-run <what was running>, <date>"`, and log the stash.
// - Launch: refuse while `stop` exists; set the tree aside. Take state.json's args, `date` set to today and `model` to
//   the session's model as the attribution line names it; a first launch's args are { repo, date, model }, the repo's
//   path written with forward slashes. With node, write launch.js into the state folder: this script with its one
//   `const A = args ?? {}` line made `const A = <those args as JSON>`, since args holding a queue pass 100 KB, too long
//   to copy into a call by hand. Then Workflow({ scriptPath: <launch.js's absolute path> }); record `active`.
// - Watchdog: one recurring CronCreate job, every 30 minutes at an off minute, prompt `TCL run watchdog: follow the
//   watchdog step of .claude/workflows/tcl-run.js`. It fires only while the session is idle, dies with the session,
//   and ends after 30 days, so it is created again when it says it is on its last run.
// - Watchdog step: a launch active, its output file still empty and a file in its transcript folder
//   (subagents/workflows/<run id>/ in the session's folder) changed in the last 90 minutes: do nothing. None changed:
//   TaskStop the task, add one to `deaths` in state.json's args for each item whose agent was running (every
//   `started` label in the folder's journal.jsonl with no `result`, its id after the role, as in `build:C1R1-03`; a
//   `land:` label adds none), and handle it as a halt by a dead agent. A launch that ended in an error, with no result, is a halt by a dead agent
//   too; its args stay as they were, and the work since its last checkpoint is found again through git or redone: an
//   item it committed and did not revert goes in the args' `pending`, as { item: { id, kind, title }, tree: '<commit>^', commit, note,
//   findings: [] }, for the second look it may not have had. An
//   output file holding the result: handle the return. No launch active and the last return a halt the watchdog
//   relaunches: launch.
// - On a return: set the tree aside, so a halt leaves it clean; write the result's `next` to state.json's args, clear
//   `active`, and append to log.md the status, the reason, the steps, every item accounted for with its outcome and
//   commit, and any stash. A step saying `outside the item, not queued` gets its TODO-AGENT.md entry, committed, before
//   any relaunch, its id added to the args' `urgent` if the step calls it urgent. Then by status:
//   - `checkpoint`: launch again at once.
//   - `halted` by a dead agent or the preflight: after a dead agent, stop the app it may have left running
//     (`scripts/stop-dev-server.ps1`, and with `-Port 5038` the second copy's). The watchdog's next firing relaunches, since a usage limit kills every agent
//     until it resets and a relaunch before then dies the same way. An agent whose transcript ends in `Prompt is too
//     long` died of its item's size instead: its change is in its copy, or in the stash the next agent there made. Put
//     what it finished and that stash's commit id in the args' `earlier` for the item, for the next builder to take up.
//   - `halted` by items blocked in a row, by three landers in a row or by a revert, `stopped` or `done`: no relaunch; delete the watchdog job. For `done`, end
//     log.md with the run's report: the commits, the TODO-AGENT.md and TODO-OWNER.md entries and DEFAULTS.md lines the
//     run added, and the items blocked.
// - A stop: when Brian asks the session to stop the run, it creates `stop`, and the run stops before its next item.
//   Resuming deletes it, launches and creates the watchdog again.
// - `hold` in state.json's args: while it is set, expansion works only its bugs, round after round, and returns
//   `stopped` once none is left; clearing it lets the rulings, features and polish begin, on Brian's word alone. At that
//   stop the session works the entries `blocked: small, for the batch outside the run` (process.md).
// - `pairs` in state.json's args: unless it is false, expansion works two items in one step wherever two can share it
//   (owner ruling, 2026-12-22). Each is built, reviewed and fixed in a git worktree of its own, lanes/a and lanes/b in
//   the state folder, with its own app port, database and browsers; one lander then combines them on master, runs one
//   full check on both and commits them one after the other. Launch with the session's shell in the repo root, since an
//   agent's shell starts where the session's stands. At `done`, `git worktree remove` both copies.
// - `resume the TCL run`, in a new session once the launching session is gone: read state.json and log.md; a launch
//   still `active` died with that session, so handle it as above for a task that ended in an error; then launch and
//   create the watchdog.

const A = args ?? {}
const R = A.repo, D = A.date, MODEL = A.model
if (!R || !D || !MODEL) return { status: 'refused', reason: 'the run needs args { repo, date, model }: see the header of .claude/workflows/tcl-run.js' }
const STATE = `${R}/.claude/run/tcl-run`
// Where an item is worked: the repo's own tree, or one of a pair's two copies. The copies share the repo's objects and
// its stash, and nothing the run drives: a browser, a port or a database used by both would mix their evidence. An
// agent's type keeps it from every browser but the two of its place, and only one agent at a time drives those.
const MAIN = { dir: R, port: 5028, db: 'TheCanalaveLibraryDB', type: 'run-browser-agent', browsers: ['run-browser-a', 'run-browser-b'] }
const LANES = [
  { ...MAIN, lane: 'a', dir: `${STATE}/lanes/a` },
  { lane: 'b', dir: `${STATE}/lanes/b`, port: 5038, db: 'TheCanalaveLibraryDB_B', type: 'browser-agent', browsers: ['agent-browser-a', 'agent-browser-b'] },
]
const SLICES = ['core', 'services', 'endpoints', 'client', 'razor', 'tests', 'flows']
const KINDS = ['bug', 'ruling', 'feature', 'polish']
// Rehearsal only: an agent whose label starts with a key here returns its value instead of running, null being the
// nothing a dead agent returns. Never carried on.
const CANNED = A.rehearse ?? {}
const next = {
  repo: R, date: D, model: MODEL,
  phase: A.phase ?? 'consolidate-1', round: A.round ?? 1, base: A.base ?? null, queue: A.queue ?? null, priority: A.priority ?? null,
  leftOut: A.leftOut ?? [], reported: A.reported ?? [], usePassDone: A.usePassDone ?? false, fixedPassDone: A.fixedPassDone ?? false,
  blocksInARow: A.blocksInARow ?? 0,
  outcomes: { ...A.outcomes }, attempts: { ...A.attempts }, deaths: { ...A.deaths }, earlier: { ...A.earlier },
  pending: { ...A.pending },
  // The bugs of the round being worked, those worked at once whatever the round, and Brian's hold on the rulings.
  batch: A.batch ?? null, urgent: A.urgent ?? [], hold: A.hold ?? false,
  // Pairs: whether they are made, the items that cannot share a step, and a pair on its way from its copies to master.
  pairs: A.pairs ?? true, alone: A.alone ?? [], landing: A.landing ?? null,
}
const accounted = [], steps = []
// A launch returns a checkpoint after this many items, which bounds what a stopped launch loses and keeps every launch
// far below the runtime's limit on agents.
const ITEMS_PER_LAUNCH = 10
let worked = 0
const end = (status, reason) => ({ status, reason, steps, accounted, next })
const call = (label, prompt, opts) => {
  const canned = Object.keys(CANNED).find(p => label.startsWith(p))
  return canned === undefined ? agent(prompt, { label, agentType: MAIN.type, ...opts }) : Promise.resolve(CANNED[canned])
}

const S = { type: 'string' }, B = { type: 'boolean' }, L = { type: 'array', items: S }
const oneOf = (...values) => ({ type: 'string', enum: values })
const obj = p => ({ type: 'object', properties: p, required: Object.keys(p) })
const report = p => obj({ ...p, skipped: { type: 'string', description: 'what you searched, read or ran, and what you skipped' } })
const PRE = report({ ok: B, problems: L, head: S })
const AUDIT = report({ findings: { type: 'array', items: obj({ kind: oneOf('consolidation', 'behaviour'), finding: S, files: L, evidence: S }) }, leftOut: B })
const QUEUE = report({ entries: { type: 'array', items: obj({ id: S, kind: S, title: S, blocked: B }) } })
const TRIAGE = report({ groups: { type: 'array', items: obj({ cause: S, ids: L,
  sites: { type: 'array', items: S, description: 'every other place with the same mistake that no entry names: its file and method' } }) } })
const TREE = { type: 'string', description: 'for built: the id `git stash create` printed, the tree the reviewers read; otherwise empty' }
const FAULTS = { type: 'array', items: obj({ finding: S, entry: { type: 'string', description: 'the TA- id of the TODO-AGENT.md entry that covers it, or the NEW- number of its draft in lists.md' } }) }
const BUILD = report({ outcome: oneOf('built', 'not-real', 'already-done', 'queued', 'parked', 'failed', 'stop-requested'), note: S, commit: S, tree: TREE })
const REVIEW = report({ findings: { type: 'array', items: obj({ severity: oneOf('must-fix', 'should-fix', 'note'), file: S, finding: S, evidence: S }) } })
const FINISH = report({ outcome: oneOf('committed', 'failed'), note: S, commit: S, outside: FAULTS,
  urgent: { type: 'array', items: S, description: 'of the entries you wrote, the ids of the bugs that can lose or corrupt stored data or show private content to someone who may not see it' } })
const SECOND = report({ pass: B, mustFix: { type: 'array', items: obj({ file: S, finding: S, evidence: S }) }, outside: FAULTS })
const PAIR = report({ stop: B, beside: { type: 'string', description: 'the id of the item to work beside it, or empty' }, why: S })
const LANE_BUILD = report({ outcome: oneOf('built', 'not-real', 'already-done', 'alone', 'failed'), note: S,
  tree: TREE })
const LAND = report({ outside: FAULTS,
  note: { type: 'string', description: 'what you found in the main tree and set aside; empty if nothing' },
  items: { type: 'array', items: obj({ id: S, outcome: oneOf('committed', 'conflict', 'failed'), commit: S, note: S }) },
  added: { type: 'array', items: obj({ item: S, draft: { type: 'string', description: 'its NEW- number in that item\'s lists.md' }, id: { type: 'string', description: 'the TA- id it got' } }) } })
const REVERT = report({ outcome: oneOf('reverted', 'failed'), note: S, commit: S })
const USE = report({ entries: L, commit: S })

const common = (w = MAIN) => `
## The run
- Repo ${R}, on master. You are one agent of The Canalave Library's run (.claude/workflows/tcl-run.js), which works one item, or one pair of items, at a time; only an item's builder, finisher and reverter, a pair's lander, or the use pass, write to the repo.${w.lane ? `
- Your item is one of a pair. Each is worked in a git worktree of its own, on no branch: yours is ${w.dir}. Every file you read, change, build, test or run is your copy's, by its full path, and every command starts with \`cd "${w.dir}" &&\`, since your shell starts in ${R} each time; only a commit does not, which the commit guard wants as a command of its own: \`git -C "${w.dir}" commit -F <message file>\`. A path under ${R} that an entry, a finding or a rule names means the same path in your copy. Write nowhere else but ${STATE}/scratch/<item id>/.
- Some rule files (.claude/rules/) load by path for ${R} alone. Before you change or review a file, Read the first line of the same path under ${R}, or of a file beside it if yours is new: that brings the rules which govern it.
- The stash is shared with every other tree: name what you push, and never pop, apply or drop.` : `
- Before every commit, CLAUDE.md's checks pass; the plugin's list check is \`node "C:/Users/Brian/Documents/GitHub/brians-claude-code-plugin/scripts/check-lists.mjs"\`.`}
- Commits, from a message file in ${STATE}/scratch/<item id>/ as CLAUDE.md says: the subject starts with the item's id; never quote Brian; end with a blank line and \`Co-Authored-By: ${MODEL} <noreply@anthropic.com>\`.
- The app, by the run-server skill's server-only path on port ${w.port}${w.lane ? ` with database ${w.db}: \`scripts/start-dev-server.ps1 -Background -Port ${w.port} -Database ${w.db}\` starts it, \`scripts/stop-dev-server.ps1 -Port ${w.port}\` stops it, and never without those arguments, since the other copy runs its own; where a skill or a rule names port 5028 or another database, yours are these` : ''}: stop it before any build or test, since the running app locks the build output. Wipe and reseed its database (\`scripts/reset-dev-db.ps1${w.lane ? ` -ServerPort ${w.port} -Database ${w.db}` : ''}\`) whenever your work needs a fresh seed, without asking: Brian backed his workbench up before the run, so the skill's ask-before-wiping does not apply to the run.
- Browsers: only the preflight, an item's builder, correctness reviewer and second look, and the use pass drive one, and only \`${w.browsers[0]}\` and \`${w.browsers[1]}\`; every other agent drives none. Whatever a \`browser_evaluate\` awaits is raced against a timer of its own of at most 60 seconds, since nothing else ends the call (incident 2026-12-23: a promise that never settled held a second look for a quarter of an hour, until its tab was closed from outside).
- Wait for a long command in the foreground, never by ending your turn: your turn is your whole run, and ending it returns your result. Never let one tool call wait more than 4 minutes, since your prompt cache lapses after 5 minutes without a request and rewriting it costs far more than a check-in: start a long command, such as a full \`node scripts/check.mjs\`, in the background with its output in a log, then block on that log in foreground calls of at most 240000 ms each until it exits.
- Files of your own, such as logs, probes and copies of the code, go in ${STATE}/scratch/<item id>/. The session's scratchpad is one folder for every agent and for the session that launched you, whatever you are told of it, so take nothing out of it. Delete only what you made yourself, each by its full path, never by a wildcard or a folder others use (incident 2026-12-23: a reviewer emptied the scratchpad, and with it the session's own scripts).
- Never wait for Brian: what only he could settle takes a default, recorded, or is parked as your mode's skill says. Never touch another repo.
- Report facts only, never argument for Brian.
`
const COMMON = common()
const groupOf = id => (next.priority ?? []).find(g => g.ids.includes(id))
const describe = (item, mode) => {
  if (mode === 'consolidation') return `consolidation finding ${item.id} (slice ${item.slice}, kind ${item.kind}): ${item.finding}\nFiles: ${item.files.join(', ')}\nThe audit's evidence: ${item.evidence}`
  const g = groupOf(item.id), mates = g ? g.ids.filter(x => x !== item.id) : []
  return `TODO-AGENT.md entry ${item.id} (${item.kind}): ${item.title}; its full text is in TODO-AGENT.md${mates.length ? `
By the triage, it shares a root cause with ${mates.join(', ')}: ${g.cause} The cause is fixed once, as the expansion skill says, and the item's commit removes each of those entries the fix settles.` : ''}${g?.sites?.length ? `
The triage found the same mistake in these places, which no entry names; the item fixes them too: ${g.sites.join('; ')}.` : ''}`
}
const skill = mode => `.claude/skills/${mode}/SKILL.md`
const lastTry = (mode, attempt) => attempt === 2 && mode === 'expansion' ? ", then, this being the last attempt, write the entry's `blocked:` line as the expansion skill says and commit it" : ''

const PREFLIGHT_COPIES = `
5. Nothing listens on port ${LANES[1].port}.
6. The pair's two copies exist: \`git -C ${R} worktree list\` shows ${LANES.map(w => w.dir).join(' and ')}. Add one that is missing with \`git -C ${R} worktree add --detach <its path> master\`, and build it once (\`dotnet build TheCanalaveLibrary.sln -v q\` in it).`
const PREFLIGHT = `You are the preflight of a launch of The Canalave Library's run, in ${R}. Change no tracked file, and leave nothing running. Check:
1. Docker answers \`docker info\`.
2. Postgres answers on localhost:5432 (\`pg_isready -h localhost -p 5432\`).
3. Nothing listens on port 5028 (\`netstat -ano\`).
4. Your own browser opens: load mcp__run-browser-a__browser_navigate and mcp__run-browser-a__browser_close with ToolSearch, navigate to about:blank, close it.${next.pairs && next.phase === 'expand' ? PREFLIGHT_COPIES : ''}
Return ok when all of them hold, each problem met, and \`git rev-parse HEAD\` as head.`

const auditPrompt = (slice, P) => `You are the read-only audit of the \`${slice}\` slice, round ${next.round} of consolidation phase ${P}, in a fresh context; edit nothing, and run no build, test or app. ${COMMON}
Read ${skill('consolidation')} whole: its audit section is your brief.${next.round === 2 ? ` The first round's commits follow ${next.base}, and your slice's first audit ${next.leftOut.includes(slice) ? 'left findings out' : 'left nothing out'}. The first round already reported these in your slice, with what came of each; report none of them again:
${JSON.stringify(next.reported.filter(f => f.slice === slice).map(({ finding, outcome }) => ({ finding, outcome })), null, 1)}` : ''}`

const TRIAGE_PROMPT = `You are the read-only triage of the expansion phase's queue, at its start or after a use pass added to it, in a fresh context; edit nothing, and run no build, test or app. ${COMMON}
Read ${R}/TODO-AGENT.md whole and ${skill('expansion')}. Group the open bugs, and any polish entry with the same cause, by root cause: a defect or a missing control that one fix would settle, in code all of them go through or by the same correction in each place. Read the code each entry names to confirm the cause is shared, and keep apart an entry that only looks like the others. For each cause, search the whole codebase for every other place with the same mistake, and confirm each by reading it: the same correction must apply there. Leave out every ruling, every feature and every entry with a \`blocked:\` line. Order the groups foundations first: how a write is committed and what a failed one leaves behind; validation at the API boundary and the value domains the database enforces; the path a refusal or a fault takes to the user; who may see and do what; concurrent writes and paging; then any other group, larger groups first. An entry is in at most one group, and a bug that shares its cause with none is a group of its own. For each group give its cause in one sentence, its entries' ids, the most foundational first, and the other places you confirmed.`

const QUEUE_PROMPT = `Read ${R}/TODO-AGENT.md's entry headings and \`blocked:\` lines (\`grep -n -e '^### TA-' -e '^- blocked:' TODO-AGENT.md\`) and return every entry: its id, its kind (the heading's second field), its title, and whether it has a \`blocked:\` line. Edit nothing.`

const pairPrompt = (item, others) => `You choose what is worked beside ${item.id}, in The Canalave Library's repo, ${R}, in a fresh context; edit nothing, and run no build, test or app.
If ${STATE}/stop exists, return stop true and nothing else.
${item.id} is next. It and one of the candidates below can be built at the same time, each in its own copy of master, neither seeing the other, and then land together. Read ${R}/TODO-AGENT.md's entries for them and the code they name, and grep for what else each fix will reach.
The next item: ${describe(item, 'expansion')}
The candidates, in the order they would be worked:
${others.map(e => `- ${describe(e, 'expansion')}`).join('\n')}
A candidate qualifies when all of these hold:
- No source or test file is likely to be changed by both. The conventions under .claude/skills/ do not count, nor do TODO-AGENT.md and DEFAULTS.md.
- It builds on nothing that comes before it in this list and is still to be done: the order is foundations first.
- They answer no common question, and neither changes behaviour, shared code or a convention that the other builds on or must follow.
- At most one of them needs a database migration, and at most one touches packages, project files, the app's startup (Program.cs) or set-up that tests share.
Of those that qualify take one of about the same size as ${item.id}, since the quicker of the two waits for the slower, and otherwise the earliest. Return its id as \`beside\`; empty when none qualifies or you cannot tell.`

const draftLists = item => `TODO-AGENT.md, TODO-OWNER.md and DEFAULTS.md stay as they are in your copy, since both copies would take the same next id. What the item changes in them is drafted in ${STATE}/scratch/${item.id}/lists.md, for the lander: the ids of the entries it removes; each line to add or change, whole; a new entry's or line's id written NEW-1, NEW-2 and so on.`
// Three of launch 41's four pairs ended in a conflict (2026-12-22): each fix had spread, as the skill has it, into files
// that the other had changed by then.
const apart = (item, w, mate) => `Change nothing that is its to change. Before you change a source or test file that ${item.id}'s entry does not name and your change does not hold yet, run \`git -C ${LANES.find(l => l.lane !== w.lane).dir} diff --name-only master\`, which lists what the other copy has changed: a file it lists, or one ${mate.id}'s entry names, is the other item's in this step. A place there with ${item.id}'s mistake is a fault outside this item, and one drafted entry lists them all. The conventions under .claude/skills/ are open to both.`
const toMaster = w => `Bring your copy to master: if \`git -C ${w.dir} status --short\` lists anything, set it aside with \`git -C ${w.dir} stash push -u -m "tcl-run copy ${w.lane} found changed, ${D}"\`; then \`git -C ${w.dir} switch --detach master\`.`

// The full check runs once per item or pair, before the commit (owner ruling, 2026-12-22): it takes 5 to 6 minutes, and
// of about 250 builders' runs two met a failure the change had caused outside its own tests. One of those was a package
// update, so a single item's change of that reach still gets the builder's own.
const buildPrompt = (item, mode, attempt, w = MAIN, mate) => `You are the builder of ${item.id}, attempt ${attempt} of 2. ${common(w)}
## Your item
${describe(item, mode)}${mate ? `
## The item beside it
${describe(mate, mode)}
It is being built at the same time in the other copy, and the two land together. ${apart(item, w, mate)} ${draftLists(item)} Start that file afresh. The full check and the list check are the lander's, on both items together.` : ''}${(next.earlier[item.id] ?? []).length ? `
## What an earlier attempt or launch on this item met
Start from the tree as it is: none of the earlier change is in it, and where a finding names a commit that holds it, that finding says how to bring it in. Take the findings as guidance; a must-fix from a second look is a fault the earlier change still had after its fixes.
${JSON.stringify(next.earlier[item.id], null, 1)}` : ''}
## Do
1. ${mate ? toMaster(w) : `If ${STATE}/stop exists, return outcome stop-requested at once, doing nothing else.`}${mode === 'consolidation' ? `
2. If \`git -C ${R} log --oneline ${next.base}..HEAD --grep "${item.id}"\` shows this finding's commit, return already-done with it; a commit whose subject says \`move only:\` is not that commit, and its finding is still to be built on top of it.` : ''}
3. Read ${skill(mode)} whole and follow it.
4. Smoke test first: the app builds and starts (start it, load /, stop it).
5. Build the item's change, with tests where it adds behaviour; build the solution, and run the tests that cover what you changed, in every tier that has them, picked by class: a whole Integration or Smoke tier takes 4 to 5 minutes and is the full check's. ${mate ? '' : `Leave the full check (\`node scripts/check.mjs\`) to the finisher, which runs it before the commit, unless the change touches packages or project files, the app's startup (Program.cs) or set-up that tests share: then run it too. `}Leave the change uncommitted, since the reviewers read the tree and the finisher commits: stage all of it with \`git -C ${w.dir} add -A\`, then return as \`tree\` the id that \`git -C ${w.dir} stash create\` prints, the tree the reviewers will read.
6. Your outcome: built, the change in the tree, the solution building and those tests passing; ${mate ? `not-real or already-done, nothing changed, the note giving the evidence, for the lander to remove the entry; alone, when the item cannot share a step after all: it needs a file, a convention or a decision that ${mate.id} also changes, a move, rename or formatting commit of its own, or parking, on a TODO-OWNER.md entry or as one the skill's test leaves unfixed; failed, no change passing them after real effort. For alone and failed, set your changes aside with \`git -C ${w.dir} stash push -u -m "tcl-run ${item.id} builder, ${D}"\`. Your copy is clean when you return anything but built.` : `not-real or already-done, nothing changed or, for an entry whose work the code already does, the entry removed in a commit saying so; queued, a consolidation finding that changes behaviour, its TODO-AGENT.md entry committed; parked, an entry blocked on a TODO-OWNER.md entry, or as one the skill's test leaves unfixed, committed; failed, no change passing them after real effort: set your changes aside with \`git -C ${w.dir} stash push -u -m "tcl-run ${item.id} builder, ${D}"\`${lastTry(mode, attempt)}. The tree is clean when you return anything but built.`}`

const reviewBrief = (item, mode, w, mate) => `${common(w)}
## The change under review
The builder of ${item.id} left it uncommitted: \`git -C ${w.dir} status --short\` and \`git -C ${w.dir} diff HEAD\`, and any untracked file the status lists.${mate ? ` What it would change in TODO-AGENT.md, TODO-OWNER.md and DEFAULTS.md is drafted in ${STATE}/scratch/${item.id}/lists.md, a new id written NEW-1 and so on, and is under review too. ${mate.id} is being built in the other copy and lands with it: a change here to what is that item's is a must-fix, and a place left out because its file is that item's is no finding once lists.md drafts an entry for it.` : ''} Edit nothing and commit nothing. The item: ${describe(item, mode)}. The mode's rules: ${skill(mode)}. Its builder ran the tests that cover it; the full check comes later, before the commit, so one not yet run is no finding.
Each finding is must-fix (wrong behaviour, an assertion lost or loosened, a failing check, the item not done, a rule broken), should-fix or note; its evidence is what you ran or read and saw.`
const REVIEWERS = [
  { key: 'correctness', prompt: (item, mode, w, mate) => `You are the read-only CORRECTNESS reviewer of ${item.id}, in a fresh context. ${reviewBrief(item, mode, w, mate)}
Does the change work on the running app? Run the tests that cover it, picked by class; then start the app, drive the surfaces the change touches with your own browsers as the users they serve (signed out, and signed in through /dev/wu12/login-as/<user>), in server and WebAssembly mode as the run-server skill says, try the edge cases a user would hit, and stop the app.${mode === 'consolidation' ? ' The change must keep every behaviour: compare against the code before it.' : ' If the item is a defect, search the codebase yourself for other places with the same mistake, where the same correction applies: each one the change missed is a must-fix of this item, never a fault outside it, unless an entry it adds lists the place because the item is at the limit of files the skill sets, the file belongs to the other item of its pair, or the skill leaves such a place unfixed. Ask for the correction in its own place, never for the places to be merged; one you doubt is the same mistake is a fault outside the item.'}` },
  { key: 'fidelity', prompt: (item, mode, w, mate) => `You are the read-only FIDELITY reviewer of ${item.id}, in a fresh context; run no build, test or app, which the correctness reviewer runs beside you. ${reviewBrief(item, mode, w, mate)}
Does the change contradict a ruling of Brian's (.claude/rules/ and the commits that recorded them) or a DEFAULTS.md line (read it whole)? ${mode === 'expansion' ? 'Does every new choice meeting a DEFAULTS.md condition get its line, does every line added or changed meet a condition and state a decision rather than the code, and is the entry removed?' : "Does it change behaviour, write a DEFAULTS.md line, or change a convention of Brian's?"} Are the members' grammar and the source forms right?${mate ? ` The builder may not have been given every rule file that governs its files: list the \`paths:\` of ${R}/.claude/rules/*/*.md, and read each file whose paths cover a changed one.` : ''}` },
  { key: 'lean', prompt: (item, mode, w, mate) => `You are the read-only LEAN reviewer of ${item.id}, in a fresh context; run no build, test or app, which the correctness reviewer runs beside you. ${reviewBrief(item, mode, w, mate)}
Is every line of the change needed, and is it the smallest change that does the item?${mode === 'expansion' ? ' Code the change merged or put behind one abstraction, though its places carry different decisions by the skill\'s reuse test, is a must-fix: they are to be corrected apart.' : ''} Flag only gaps against what the item requires, never taste.` },
]

const finishPrompt = (item, mode, attempt, findings, earlier, w = MAIN, mate) => `You are the finisher of ${item.id}, attempt ${attempt} of 2. ${common(w)}
## Your item
${describe(item, mode)}. Its builder left the change uncommitted in the tree. The mode's rules: ${skill(mode)}.${mate ? ` ${mate.id} is being finished in the other copy, and the two land together. ${apart(item, w, mate)} ${draftLists(item)} The builder began that file.` : ''}
## The reviewers' findings
${JSON.stringify(findings, null, 1)}${earlier.length ? `
## Findings from an earlier attempt or launch on this item, which the change may since have fixed
${JSON.stringify(earlier, null, 1)}` : ''}
## Do
1. Confirm each must-fix and should-fix yourself against the tree before fixing it: reviewers can be wrong. Fix what is confirmed, and with it every other place with the item's own mistake that the change missed, as the mode's skill says${mode === 'expansion' ? `: count first the product files these places would add to the reviewed change, and where they are more than about five, correct none of them and put them all in one entry, though a reviewer calls each a must-fix` : ''}; a confirmed finding outside the item becomes a TODO-AGENT.md entry, ${mate ? 'drafted in lists.md under its NEW- number' : "committed after the item's commit and never before it, since a relaunched builder takes the first commit under the item's id for the item's own"}. Every fault outside the item that you or a reviewer saw and you confirmed, however small, goes in \`outside\` with the id of the entry that covers it: one you wrote, or one already in the list. In \`urgent\`, name those of the entries you wrote that cannot wait for the next grouping round.
${mate ? `2. Verify: after your last edit, build the solution and run the tests that cover the change, picked by class. The full check and the list check are the lander's, on both items together: run neither, though CLAUDE.md asks for them before a commit. Drive no app: a second look in a fresh context reads what you changed and drives it before the item counts as done.
3. Commit the item in your copy, in one commit, from ${STATE}/scratch/${item.id}/message.txt, written afresh, listing the findings you refuted and why. It carries the change to the lander, who writes it to master under the same message once the full check has passed on the pair: say nothing in it of a full check. ${STATE}/scratch/${item.id}/lists.md is final too.
4. Your outcome: committed, with your copy's commit; or failed, no passing and verified change after real effort: set the changes aside with \`git -C ${w.dir} stash push -u -m "tcl-run ${item.id} finisher, ${D}"\`. Your copy is clean when you return.` : `2. Verify: run every check, \`node scripts/check.mjs\` without \`--full\`, after your last edit. It is usually the first full check this change meets, so a failure far from the change may still be the change's: read it before calling it random. ${RANDOM} Drive no app: a second look in a fresh context reads what you changed and drives it before the item counts as done.
3. Commit the item in one commit, listing the findings you refuted and why. A move, rename or formatting pass it mixes with edits, which CLAUDE.md's Commits puts in a commit of its own, is committed first, its subject starting with the item's id and then \`move only:\`.
4. Your outcome: committed; or failed, no passing and verified change after real effort: set the changes aside with \`git -C ${w.dir} stash push -u -m "tcl-run ${item.id} finisher, ${D}"\`${lastTry(mode, attempt)}. The tree is clean when you return.`}`
const RANDOM = 'One that is random is run again, and never left untracked: its case joins the TODO-AGENT.md entry that covers it, a blocked one included, or gets an entry.'

const landPrompt = parts => `You are the LANDER of ${parts.map(p => p.item.id).join(' and ')}: you alone write to master in this step. ${COMMON}
## What is ready
${parts.map(p => p.removed ? `- ${p.item.id} needs no change (${p.removed}): ${p.note} It is committed by removing its entry.` : `- ${p.item.id}: ${p.item.title}. Its change is the commit \`${p.fixed}\`, built, reviewed and fixed in a copy of its own on \`${p.fixed}^\`; its message is ${STATE}/scratch/${p.item.id}/message.txt, and what it changes in the lists ${STATE}/scratch/${p.item.id}/lists.md, new ids written NEW-1 and so on.`).join('\n')}
## Do
To set the tree aside, here and below: \`git -C ${R} add -A\`, without which a stash is refused after a conflict, then \`git -C ${R} stash push -m "tcl-run lander ${parts.map(p => p.item.id).join('+')}, ${D}"\`.
1. \`git -C ${R} status --short\` is empty. Anything there strayed from a copy, or is an earlier lander's half: set it aside and say so in your note. If \`git -C ${R} log --oneline -12\` already shows an item's commit, an earlier lander made it: leave that item out of steps 2 to 5, but report it committed, and do step 6 for it unless its follow-up is there too.
2. Bring each change into the tree without committing it, in the order above: \`git -C ${R} cherry-pick --no-commit <its commit>\`. After the first, keep the id that \`git -C ${R} write-tree\` prints: that tree holds the first item's change alone. Then read both diffs together. Where both changed a conventions file under .claude/skills/, keep both. Where both changed one source or test file and git merged them, read that file's two changes together: both land when neither undoes the other nor relies on what it changed. Where git stopped on one, where they give two answers to one question, or where one relies on what the other changed, they cannot share a step: the first lands and the second's outcome is conflict.
3. Run the full check once on what the tree now holds: \`node scripts/check.mjs\`. A failure may be either change's, or come only of the two together: read it before calling it random. ${RANDOM} Mend a small fault yourself, for the item it belongs to, say so in that item's message, and run the full check again. Where an item's change is at fault beyond that, its outcome is failed.
4. To leave an item out, set the tree aside, bring back the item that stays as in 2, its mends with it, and run the full check on that alone.
5. Commit the items one after the other, in the order above. For the first of two, \`git -C ${R} read-tree <the id from 2>\`, or \`git -C ${R} read-tree HEAD\` when that item needs no change, makes the index hold its change alone and leaves the files as they are; then stage what you mended for it: by path a file that it alone changed, and in one that both changed the mend alone, its \`git diff -- <file>\` saved to a patch before the read-tree and brought in with \`git apply --cached\`, since by path that file would take the other item's lines along. For the last, or the only one, stage everything with \`git -C ${R} add -A\`. Before each commit make that item's own changes to TODO-AGENT.md, TODO-OWNER.md and DEFAULTS.md, with real ids from each file's \`next id:\`, stage those files, and run the list check. Each commit is from the item's message file, to whose verification you add that the full check passed on ${parts.length > 1 ? 'both items together, naming the other, or on it alone if the other was left out' : 'it'}. An item that needs no change has no message file: write its message afresh, saying why its entry goes.
6. Commit the new TODO-AGENT.md entries that lists.md drafts for faults outside the item, each item's in one commit, its subject starting "<the item's id> follow-up:". Leave out one that an entry already covers, and report that entry's id as the draft's.
Return every item: committed, with its commit on master; or conflict or failed, with why. In \`added\`, give the id each draft got; in \`outside\`, each fault you saw yourself that is neither item's, with the entry that covers it. The tree is clean when you return.`

// The finisher's changes get an independent look, since agents judging their own work skew positive (owner ruling).
const secondPrompt = (item, mode, p, w) => `You are the read-only SECOND LOOK at ${item.id}, in a fresh context: edit nothing and commit nothing. ${common(w)}
## What happened
The item: ${describe(item, mode)}. The mode's rules: ${skill(mode)}. The reviewers read its builder's change as the tree \`${p.tree}\`. Its finisher then answered their findings, below, and committed \`${p.fixed ?? p.commit}\`; the commit's message lists the findings it refuted and why.${p.fixed ? ` A lander then wrote it to master as \`${p.commit}\`, where it may stand beside another item's change.` : ''}
${JSON.stringify(p.findings, null, 1)}
## Do
${w.lane ? `First: ${toMaster(w)}
` : ''}Look only at what changed after the review: \`git -C ${R} diff ${p.tree} ${p.fixed ?? p.commit}\`${p.fixed ? `, the finisher's; and what the lander made of it, its mends and the lines in the lists: \`cd "${R}" && git diff ${p.fixed} ${p.commit} -- $(git diff --name-only --no-renames ${p.fixed}^ ${p.fixed}; git diff --name-only --no-renames ${p.commit}^ ${p.commit})\`. A line there that neither \`git -C ${R} show ${p.commit}\` nor \`git -C ${R} show ${p.fixed}\` has is another item's` : ''}.
1. Read the diff against the findings: does each fix do what its finding asked, does any change break behaviour, a check, a ruling of Brian's (.claude/rules/) or a DEFAULTS.md line, and was any must-fix refuted wrongly?${p.fixed ? ' A place left in a file of the item it landed with, an entry listing it, was rightly left. Is the item whole on master, its entry gone and its lines in the lists there?' : ''}
2. Run the tests that cover the changed code. If the diff changes what the app does, start the app, drive the surfaces it touches with your own browsers as the users they serve, in server and WebAssembly mode as the run-server skill says, and stop the app.
3. Return pass false only with a must-fix: a fix that does not do what its finding asked, a wrongly refuted must-fix, or a change that breaks something; its evidence is what you ran or read and saw. Every other fault you saw, however small, goes in \`outside\` with the id of the TODO-AGENT.md entry that covers it, or none; the item's own among them when you pass it, since a failed one is undone.`

const revertPrompt = (item, mode, attempt, p) => `You are the reverter of ${item.id}, attempt ${attempt} of 2. ${COMMON}
${describe(item, mode)}. Its commit \`${p.commit}\` failed its second look:
${JSON.stringify(p.mustFix, null, 1)}
Undo the item's own commits so that it can be built afresh: those after \`${p.tree}^1\` whose subject starts with ${item.id}, that is ${p.commit} and any \`move only:\` commit before it, but no commit that only adds TODO-AGENT.md entries. Revert them newest first with \`git -C ${R} revert --no-commit\`, keeping what later commits changed, run CLAUDE.md's checks, then commit once from a message file, its subject starting with "${item.id} revert:" and naming the must-fix findings${lastTry(mode, attempt)}. Your outcome: reverted, with the revert's commit; or failed, the tree clean.`

const usePrompt = stage => `You are the stand-in use pass ${stage ? `of phase ${next.phase}, once its root-cause groups and its bugs are fixed and before its rulings, features and polish` : `at the end of phase ${next.phase}`}, in a fresh context. ${COMMON}
Use the site the way its people would, beyond any diff: start the app and, with your own browsers, as a reader signed out and as the seeded member, author and moderator (signed in through /dev/wu12/login-as/<user>), do what each comes to the site to do: find and read stories, follow, comment, write and publish, moderate, in both render modes. Note every defect you meet: what you did, what you expected, what happened. Stop the app.
For each defect that happens again when you repeat it, write one TODO-AGENT.md entry, kind bug or polish, by the plugin's TODO-AGENT.md rules, unless an entry already covers it; commit the entries in one commit, its subject starting with "use ${next.phase}${stage ? ` ${stage}` : ''}". Report each entry's id.`

// What the run keeps of one item: its outcome, its attempts and deaths, and the findings its next attempt starts from.
const tracker = item => {
  const id = item.id, attempt = (next.attempts[id] ?? 0) + 1
  const account = (outcome, note, commit) => {
    next.outcomes[id] = outcome
    accounted.push({ id, outcome, note, commit })
    if (outcome !== 'blocked') next.blocksInARow = 0
  }
  const carry = findings => { if (findings.length) next.earlier[id] = [...(next.earlier[id] ?? []), ...findings] }
  // The count starts again after the halt, so a run resumed on Brian's word does not halt at its next block.
  const block = () => {
    if (++next.blocksInARow < 3) return null
    next.blocksInARow = 0
    return end('halted', 'three items blocked in a row')
  }
  // Costs no attempt: the item itself is not at fault.
  const setApart = (note, findings) => { next.alone.push(id); carry(findings); accounted.push({ id, outcome: 'to be worked alone', note }) }
  const died = (who, findings) => { next.deaths[id] = (next.deaths[id] ?? 0) + 1; carry(findings); return end('halted', `dead agent: ${who}, on ${id}`) }
  const failed = (note, findings) => {
    next.attempts[id] = attempt
    if (next.earlier[id]) next.earlier[id] = next.earlier[id].filter(e => e.reviewer !== LANDER)
    carry(findings)
    if (attempt < 2) { accounted.push({ id, outcome: 'failed, tried again', note }); return null }
    account('blocked', note)
    return block()
  }
  return { id, attempt, account, block, setApart, died, failed }
}

// A commit counts once its second look passes; one that fails is reverted, and the item goes to its next attempt.
async function look(item, mode, w = MAIN) {
  const { id, attempt } = tracker(item), p = next.pending[id]
  if (p.passed || p.mustFix || next.deaths[id] >= 3) return
  const s = await call(`second:${id}`, secondPrompt(item, mode, p, w), { phase: 'Review', schema: SECOND, effort: 'xhigh', agentType: w.type })
  steps.push(`second ${id}#${attempt}: ${s ? (s.pass ? 'pass' : `${s.mustFix.length} must-fix`) : 'no result'}`)
  if (!s) return
  flagLoose(id, (s.outside ?? []).filter(o => !hasEntry(o)))
  if (s.pass) p.passed = true
  else p.mustFix = s.mustFix.map(m => ({ ...m, severity: 'must-fix', reviewer: 'second look' }))
}
async function settle(item, mode) {
  const { id, attempt, account, block, died, failed } = tracker(item), p = next.pending[id]
  if (p.passed) { delete next.pending[id]; delete next.earlier[id]; account('committed', p.note, p.commit); return null }
  if (next.deaths[id] >= 3) {
    // Its entry went with its commit, so a fault its look found is written down anew or it is lost.
    flagLoose(id, p.mustFix ?? [])
    delete next.pending[id]
    account('blocked', `three launches died on it; its commit ${p.commit} stays on master ${p.mustFix ? 'though its second look failed' : 'with no second look'}`, p.commit)
    return block()
  }
  if (!p.mustFix) return died('the second look', [])
  phase('Finish')
  const r = await call(`revert:${id}`, revertPrompt(item, mode, attempt, p), { phase: 'Finish', schema: REVERT, effort: 'low' })
  steps.push(`revert ${id}#${attempt}: ${r ? r.outcome : 'no result'}`)
  if (!r) return died('the reverter', [])
  if (r.outcome !== 'reverted') return end('halted', `the revert of ${id} failed: ${r.note}`)
  delete next.pending[id]
  return failed(`second look: ${p.mustFix.map(m => m.finding).join(' | ')}`, [...p.findings, ...p.mustFix])
}

async function review(item, mode, w, mate) {
  const reviews = await parallel(REVIEWERS.map(rv => () => call(`review:${rv.key}:${item.id}`, rv.prompt(item, mode, w, mate),
    { phase: 'Review', schema: REVIEW, effort: 'xhigh', agentType: w.type })))
  REVIEWERS.forEach((rv, i) => steps.push(`review:${rv.key} ${item.id}: ${reviews[i] ? `${reviews[i].findings.length} findings` : 'no result'}`))
  // A reviewer that returns nothing halts the run as a dead agent does; it never counts as one with no findings.
  return { dead: reviews.some(r => !r), findings: reviews.flatMap((r, i) => r ? r.findings.map(f => ({ ...f, reviewer: REVIEWERS[i].key })) : []) }
}
// A fault seen outside the item is never left to a note (incident 2026-12-09: two finishers saw faults and queued none).
// `none, though TA-0284 is near` names no entry that covers it.
const hasEntry = o => /^\W*TA-\d{4}\b/.test(o.entry ?? '')
const flagLoose = (id, faults) => { if (faults.length) steps.push(`finish ${id}: outside the item, not queued: ${faults.map(o => o.finding).join(' | ')}`) }
const queueUrgent = ids => { next.urgent = [...new Set([...next.urgent, ...ids])] }
// Xhigh (owner ruling, 2026-12-21): usage is no bottleneck until 2027-01-03, and reviewers find fewer problems in an
// xhigh builder's work. After that date he rules again; medium, at about 37% less usage per ordinary bug, is the
// other setting that has been measured (on Opus 5.5).
const BUILDER_EFFORT = 'xhigh'

async function workItem(item, mode) {
  const { id, attempt, account, block, died, failed } = tracker(item)
  if (!next.pending[id]) {
    if (next.deaths[id] >= 3) { account('blocked', 'three launches died on it'); return block() }
    phase('Build')
    const b = await call(`build:${id}`, buildPrompt(item, mode, attempt), { phase: 'Build', schema: BUILD, effort: BUILDER_EFFORT })
    steps.push(`build ${id}#${attempt}: ${b ? b.outcome : 'no result'}`)
    if (!b) return died('the builder', [])
    if (b.outcome === 'stop-requested') return end('stopped', 'a stop request')
    if (b.outcome === 'failed') return failed(b.note, [])
    if (b.outcome !== 'built') { account(b.outcome, b.note, b.commit); return null }

    phase('Review')
    const { dead, findings } = await review(item, mode, MAIN)
    if (dead) return died('a reviewer, which returned nothing', findings)

    phase('Finish')
    const f = await call(`finish:${id}`, finishPrompt(item, mode, attempt, findings, (next.earlier[id] ?? []).filter(e => e.reviewer !== LANDER)),
      { phase: 'Finish', schema: FINISH, effort: 'xhigh' })
    steps.push(`finish ${id}#${attempt}: ${f ? f.outcome : 'no result'}`)
    if (!f) return died('the finisher', findings)
    flagLoose(id, (f.outside ?? []).filter(o => !hasEntry(o)))
    queueUrgent(f.urgent ?? [])
    if (f.outcome === 'failed') return failed(f.note, findings)
    next.pending[id] = { item, tree: b.tree || `${f.commit}^`, commit: f.commit, note: f.note, findings }
  }
  phase('Review')
  await look(item, mode)
  return settle(item, mode)
}

// One item of a pair, from its build to a finished commit in its own copy.
async function prepare(item, w, mate) {
  const mode = 'expansion', { id, attempt } = tracker(item)
  const b = await call(`build:${id}`, buildPrompt(item, mode, attempt, w, mate), { phase: 'Build', schema: LANE_BUILD, effort: BUILDER_EFFORT, agentType: w.type })
  steps.push(`build ${id}#${attempt} in copy ${w.lane}: ${b ? b.outcome : 'no result'}`)
  if (!b) return { died: 'the builder', findings: [] }
  if (b.outcome === 'alone' || b.outcome === 'failed') return { [b.outcome]: b.note || b.outcome, findings: [] }
  if (b.outcome !== 'built') return { ready: { item, removed: b.outcome, note: b.note } }
  const { dead, findings } = await review(item, mode, w, mate)
  if (dead) return { died: 'a reviewer, which returned nothing', findings }
  const f = await call(`finish:${id}`, finishPrompt(item, mode, attempt, findings, next.earlier[id] ?? [], w, mate),
    { phase: 'Finish', schema: FINISH, effort: 'xhigh', agentType: w.type })
  steps.push(`finish ${id}#${attempt} in copy ${w.lane}: ${f ? f.outcome : 'no result'}`)
  if (!f) return { died: 'the finisher', findings }
  if (f.outcome === 'failed') {
    flagLoose(id, (f.outside ?? []).filter(o => !hasEntry(o)).map(o => (f.urgent ?? []).includes(o.entry) ? { finding: `urgent: ${o.finding}` } : o))
    return { failed: f.note || f.outcome, findings }
  }
  return { ready: { item, tree: b.tree || `${f.commit}^`, fixed: f.commit, note: f.note, findings, outside: f.outside ?? [], urgent: f.urgent ?? [] } }
}

const LANDER = 'the lander'
const finished = (id, commit, why) => ({ severity: 'note', reviewer: LANDER, file: 'the whole change',
  finding: `This item's change is finished, reviewed and corrected, and waits as the commit ${commit}: it only could not land beside another item's. Do not build it again. After the smoke test bring it in with \`git cherry-pick --no-commit ${commit}\`, settle what conflicts, and fit it to the code as it now is; then build, test and stage it as any change. Its message and the list changes it drafted are in ${STATE}/scratch/${id}/; the entries drafted there for faults outside it are on master already.`,
  evidence: why })

// Takes what the copies made ready to master, then gives each commit its second look. `next.landing` holds it until it
// is there, so a lander that dies is followed by another that lands the copies' commits, and nothing is built again.
async function land() {
  const { parts } = next.landing
  phase('Finish')
  const l = await call(`land:${parts.map(p => p.item.id).join('+')}`, landPrompt(parts), { phase: 'Finish', schema: LAND, effort: 'xhigh' })
  const said = parts.map(p => l?.items.find(i => i.id === p.item.id))
  // A result that leaves an item out, or names no commit for one, is a dead lander's: the item may be on master, and the
  // next lander finds it there.
  if (said.some(x => !x || (x.outcome === 'committed' && !x.commit))) {
    if (++next.landing.died < 3) return end('halted', `dead agent: the lander of ${parts.map(p => p.item.id).join(' and ')}`)
    next.landing.died = 0
    return end('halted', `three landers in a row died on ${parts.map(p => p.item.id).join(' and ')}`)
  }
  if (l.note) steps.push(`land: ${l.note}`)
  flagLoose(parts[0].item.id, l.outside.filter(o => !hasEntry(o)))
  const landed = []
  parts.forEach((p, i) => {
    const { id, account, setApart, failed } = tracker(p.item), x = said[i]
    steps.push(`land ${id}: ${x.outcome}`)
    const idOf = ref => /\bTA-\d{4}\b/.exec(ref ?? '')?.[0] ?? l.added.find(a => a.item === id && a.draft === /\bNEW-\d+\b/.exec(ref ?? '')?.[0])?.id
    flagLoose(id, (p.outside ?? []).filter(o => !idOf(o.entry)))
    queueUrgent((p.urgent ?? []).map(idOf).filter(Boolean))
    if (x.outcome === 'conflict') setApart(x.note, [...(p.findings ?? []), ...(p.fixed ? [finished(id, p.fixed, x.note)] : [])])
    else if (x.outcome === 'failed') failed(x.note, p.findings ?? [])
    else if (p.removed) account(p.removed, x.note || p.note, x.commit)
    else {
      next.pending[id] = { item: p.item, tree: p.tree, fixed: p.fixed, commit: x.commit, note: p.note, findings: p.findings }
      landed.push(p.item)
    }
  })
  next.landing = null
  phase('Review')
  await parallel(landed.map((item, i) => () => look(item, 'expansion', LANES[i])))
  for (const item of landed) {
    const r = await settle(item, 'expansion')
    if (r) return r
  }
  return null
}

async function workPair(pair) {
  const made = await parallel(pair.map((item, i) => () => prepare(item, LANES[i], pair[1 - i])))
  let stop = null
  pair.forEach((item, i) => {
    const m = made[i] ?? { died: 'its copy', findings: [] }, { setApart, failed, died } = tracker(item)
    if (m.alone) setApart(m.alone, [])
    else if (m.failed) failed(m.failed, m.findings)
    else if (m.died) stop = died(m.died, m.findings)
  })
  const ready = made.flatMap(m => m?.ready ?? [])
  if (ready.length) {
    // What one copy finished lands even when the other died, so its work is never built twice.
    next.landing = { parts: ready, died: 0 }
    stop = (await land()) ?? stop
  }
  worked += pair.length
  return stop
}

// Works one item, or a pair, then returns a checkpoint once this launch has worked its share.
const share = () => worked >= ITEMS_PER_LAUNCH ? end('checkpoint', `${worked} items worked in this launch`) : null
async function work(item, mode) {
  const r = await workItem(item, mode)
  worked++
  return r ?? share()
}

// An item goes beside another on its first attempt only: a last attempt may have to block its entry on master.
const canPair = e => next.pairs && !next.attempts[e.id] && (next.deaths[e.id] ?? 0) < 2 && !next.alone.includes(e.id)
async function step(item, rest) {
  const mates = groupOf(item.id)?.ids ?? []
  const others = canPair(item) ? rest.filter(e => canPair(e) && !mates.includes(e.id)).slice(0, 8) : []
  if (!others.length) return work(item, 'expansion')
  phase('Queue')
  const c = await call(`pair:${item.id}`, pairPrompt(item, others), { phase: 'Queue', schema: PAIR, model: 'fable', effort: 'medium' })
  if (!c) return end('halted', 'dead agent: the pairing')
  if (c.stop) return end('stopped', 'a stop request')
  const mate = others.find(e => e.id === c.beside)
  steps.push(`pair ${item.id}: ${mate ? mate.id : 'none'}, ${c.why}`)
  return mate ? (await workPair([item, mate])) ?? share() : work(item, 'expansion')
}

async function usePass(stage) {
  phase('Use')
  const label = `use:${next.phase}${stage ? `:${stage}` : ''}`
  const u = await call(label, usePrompt(stage), { phase: 'Use', schema: USE, effort: 'xhigh' })
  steps.push(`${label}: ${u ? `entries ${u.entries.join(', ') || 'none'}, commit ${u.commit || 'none'}` : 'no result'}`)
  if (!u) return end('halted', 'dead agent: the use pass')
  // A pass that adds entries sends expansion's queue back to the triage, so its findings join a root-cause group too.
  if (next.phase === 'expand' && u.entries.length) next.priority = null
  return null
}

async function consolidate(head) {
  const P = next.phase === 'consolidate-1' ? 'C1' : 'C2'
  while (next.round <= 2) {
    if (!next.queue) {
      phase('Audit')
      if (next.round === 1) next.base = head
      const audits = await parallel(SLICES.map(s => () => call(`audit:${P}R${next.round}:${s}`, auditPrompt(s, P), { phase: 'Audit', schema: AUDIT, effort: 'xhigh' })))
      SLICES.forEach((s, i) => steps.push(`audit ${P}R${next.round} ${s}: ${audits[i] ? `${audits[i].findings.length} findings${audits[i].leftOut ? ', some left out' : ''}` : 'no result'}`))
      if (audits.some(a => !a)) return end('halted', 'dead agent: an audit')
      if (next.round === 1) next.leftOut = SLICES.filter((s, i) => audits[i].leftOut)
      let k = 0
      next.queue = audits.flatMap((a, i) => a.findings.map(f => ({ ...f, slice: SLICES[i], id: `${P}R${next.round}-${String(++k).padStart(2, '0')}` })))
      // The queue lives only in the result until the session writes it down: return it before working it.
      return end('checkpoint', `the queue of ${P}R${next.round}: ${next.queue.length} findings`)
    }
    for (const item of next.queue) {
      while (!next.outcomes[item.id]) {
        const r = await work(item, 'consolidation')
        if (r) return r
      }
    }
    if (next.round === 1) next.reported = next.queue.map(f => ({ slice: f.slice, finding: f.finding, outcome: next.outcomes[f.id] }))
    next.round++
    next.queue = null
  }
  // No use pass ends the first consolidation (owner ruling): the known bugs are fixed first, and a pass before them
  // only finds them again.
  if (next.usePassDone || next.phase === 'consolidate-1') return null
  const r = await usePass()
  if (!r) next.usePassDone = true
  return r
}

// The corrective work comes first, in rounds (owner ruling, 2026-12-22): a triage groups every open bug by root cause,
// foundations first, and finds the same mistake's other places; the round works those groups, each cause fixed once. A
// bug found meanwhile is collected for the next round, unless it is urgent. When a round leaves no bug, a use pass checks
// the fixed site before the rulings, features and polish build on it. Bugs found while those are built make a last round,
// and another use pass ends the phase.
async function expand() {
  // What an ended launch left between its copies and master, or between a commit and its second look: the entry of a
  // committed item is gone from the list, so the queue would never bring it back.
  if (next.landing) { const r = await land(); if (r) return r }
  for (const { item } of Object.values(next.pending)) {
    await look(item, 'expansion')
    const r = await settle(item, 'expansion')
    if (r) return r
  }
  for (;;) {
    if (!next.priority) {
      phase('Queue')
      // Fable at high effort (owner ruling): the triage's order steers the whole phase, and its cross-entry reasoning
      // is the run's hardest.
      const t = await call('triage', TRIAGE_PROMPT, { phase: 'Queue', schema: TRIAGE, model: 'fable', effort: 'high' })
      steps.push(`triage: ${t ? `${t.groups.length} root-cause groups` : 'no result'}`)
      if (!t) return end('halted', 'dead agent: the triage')
      next.priority = t.groups
      next.batch = null
      // The order lives only in the result until the session writes it down: return it before working by it.
      return end('checkpoint', `the expansion order: ${t.groups.length} root-cause groups`)
    }
    const order = next.priority.flatMap(g => g.ids)
    const rank = id => { const i = order.indexOf(id); return i < 0 ? order.length : i }
    phase('Queue')
    // Haiku (owner ruling): the queue only lists TODO-AGENT.md's headings, and runs before every item.
    const q = await call('queue', QUEUE_PROMPT, { phase: 'Queue', schema: QUEUE, model: 'haiku', effort: 'low' })
    if (!q) return end('halted', 'dead agent: the queue')
    const isUrgent = e => next.urgent.includes(e.id)
    const open = q.entries.filter(e => !e.blocked && !next.outcomes[e.id])
      .sort((a, b) => isUrgent(b) - isUrgent(a) || rank(a.id) - rank(b.id) || KINDS.indexOf(a.kind) - KINDS.indexOf(b.kind) || a.id.localeCompare(b.id))
    const bugs = open.filter(e => e.kind === 'bug')
    next.batch ??= bugs.map(e => e.id)
    const due = open.filter(e => isUrgent(e) || next.batch.includes(e.id) || (order.includes(e.id) && !(next.hold && ['ruling', 'feature'].includes(e.kind))))
    const [item, ...rest] = due.length ? due : next.fixedPassDone && !next.hold ? open.filter(e => e.kind !== 'bug') : []
    if (item) {
      const r = await step(item, rest)
      if (r) return r
      continue
    }
    // The round is worked: the bugs collected during it make the next one.
    if (bugs.length) { next.priority = null; continue }
    if (next.fixedPassDone && next.hold) return end('stopped', 'no bug is left, and the rulings are held until Brian clears `hold`')
    if (next.fixedPassDone && next.usePassDone) return null
    const stage = next.fixedPassDone ? '' : 'fixed'
    const r = await usePass(stage)
    if (r) return r
    // With nothing queued before or after it (a pass that added entries left priority null), the pass on the fixed
    // site is also the phase's last.
    if (next.fixedPassDone || (!open.length && next.priority)) next.usePassDone = true
    next.fixedPassDone = true
    // A pass is an hour's work: its flags are written down at once, so a launch that dies later never repeats it.
    return end('checkpoint', `use pass ${stage || 'at the end'} of phase expand`)
  }
}

phase('Preflight')
const pre = await call('preflight', PREFLIGHT, { phase: 'Preflight', schema: PRE, effort: 'low' })
steps.push(`preflight: ${pre ? (pre.ok ? 'ok' : pre.problems.join('; ')) : 'no result'}`)
if (!pre) return end('halted', 'dead agent: the preflight')
if (!pre.ok) return end('halted', `preflight: ${pre.problems.join('; ')}`)
if (next.phase === 'done') return end('done', 'the run is done')

const r = next.phase === 'expand' ? await expand() : await consolidate(pre.head)
if (r) return r
next.phase = { 'consolidate-1': 'expand', expand: 'consolidate-2', 'consolidate-2': 'done' }[next.phase]
Object.assign(next, { round: 1, base: null, queue: null, priority: null, batch: null, urgent: [], alone: [], landing: null, leftOut: [], reported: [], usePassDone: false, fixedPassDone: false, outcomes: {}, attempts: {}, deaths: {}, earlier: {}, pending: {} })
// A phase starts in a launch of its own, so the preflight's head is the base its first audits diff from.
return end(next.phase === 'done' ? 'done' : 'checkpoint', next.phase === 'done' ? 'the run is done' : `phase ${next.phase} begins`)
