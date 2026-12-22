// The control flow of .claude/workflows/tcl-run.js, with stub agents standing in for every agent it starts.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';

const source = readFileSync(new URL('../.claude/workflows/tcl-run.js', import.meta.url), 'utf8').replace('export const meta', 'const meta');
const AsyncFunction = (async () => {}).constructor;
const workflow = new AsyncFunction('agent', 'parallel', 'phase', 'args', source);

/** Runs one launch with `answer(label)` as every agent; returns its result and the agents it started. */
async function launch(args, answer) {
  const calls = [];
  const agent = async (prompt, opts) => {
    calls.push({ label: opts.label, prompt, type: opts.agentType });
    return answer(opts.label);
  };
  const parallel = (thunks) => Promise.all(thunks.map((t) => t().catch(() => null)));
  const result = await workflow(agent, parallel, () => {}, { repo: 'R', date: '2026-12-03', model: 'M', ...args });
  return { result, calls, labels: calls.map((c) => c.label), prompt: (label) => calls.find((c) => c.label === label)?.prompt };
}

/** Relaunches from each result's `next`, as the session does at a checkpoint, until the phase leaves `expand`. */
async function untilPhaseEnds(args, answer) {
  const labels = [];
  let next = args, result;
  for (let i = 0; i < 10 && next.phase === 'expand'; i++) {
    const l = await launch(next, answer);
    labels.push(...l.labels);
    result = l.result;
    next = { ...result.next };
  }
  return { labels, result };
}

const finding = (text) => ({ kind: 'consolidation', finding: text, files: ['A.cs'], evidence: 'e' });
const healthy = (label) => {
  if (label === 'preflight') return { ok: true, problems: [], head: 'h0', skipped: '' };
  if (label.startsWith('audit:')) return { findings: label.endsWith(':core') ? [finding('merge A into B')] : [], leftOut: label.endsWith(':tests'), skipped: '' };
  if (label.startsWith('build:')) return { outcome: 'built', note: '', commit: '', tree: 't1', skipped: '' };
  if (label.startsWith('review:')) return { findings: [], skipped: '' };
  if (label.startsWith('finish:')) return { outcome: 'committed', note: '', commit: 'c1', skipped: '' };
  if (label.startsWith('second:')) return { pass: true, mustFix: [], notes: [], skipped: '' };
  if (label.startsWith('revert:')) return { outcome: 'reverted', note: '', commit: 'r1', skipped: '' };
  if (label.startsWith('use:')) return { entries: [], commit: '', skipped: '' };
  if (label === 'triage') return { groups: [], skipped: '' };
  throw new Error(`no stub for ${label}`);
};

test('a round is audited, returned as a checkpoint, then worked; the second round reads what the first changed', async () => {
  const first = await launch({}, healthy);
  assert.equal(first.result.status, 'checkpoint');
  assert.deepEqual(first.result.next.queue.map((f) => [f.id, f.slice]), [['C1R1-01', 'core']]);
  assert.equal(first.result.next.base, 'h0');
  assert.deepEqual(first.result.next.leftOut, ['tests']);
  assert.ok(!first.labels.some((l) => l.startsWith('build:')), 'nothing is worked before the queue is written down');

  const second = await launch({ ...first.result.next }, healthy);
  assert.deepEqual(second.labels.slice(1, 6), ['build:C1R1-01', 'review:correctness:C1R1-01', 'review:fidelity:C1R1-01', 'review:lean:C1R1-01', 'finish:C1R1-01']);
  assert.match(second.prompt('build:C1R1-01'), /Leave the full check \(`node scripts\/check\.mjs`\) to the finisher/);
  assert.match(second.prompt('finish:C1R1-01'), /run every check, `node scripts\/check\.mjs`/, 'nothing is committed without a full check');
  assert.match(second.prompt('build:C1R1-01'), /log --oneline h0\.\.HEAD --grep "C1R1-01"/, 'a finding is looked for only in its own run');
  assert.equal(second.result.next.outcomes['C1R1-01'], 'committed');
  assert.equal(second.result.status, 'checkpoint');
  assert.deepEqual(second.result.next.queue.map((f) => f.id), ['C1R2-01']);
  assert.match(second.prompt('audit:C1R2:core'), /commits follow h0, and your slice's first audit left nothing out/);
  assert.match(second.prompt('audit:C1R2:tests'), /first audit left findings out/);
  assert.match(second.prompt('audit:C1R2:core'), /report none of them again[\s\S]*merge A into B[\s\S]*committed/);
  assert.ok(second.calls.every((c) => c.type === 'run-browser-agent'), 'every agent of the run is of its own type');

  const third = await launch({ ...second.result.next }, healthy);
  assert.ok(!third.labels.some((l) => l.startsWith('use:')), 'no use pass before the known bugs are fixed');
  assert.equal(third.result.status, 'checkpoint');
  assert.equal(third.result.next.phase, 'expand');
  assert.equal(third.result.next.priority, null, 'expansion starts untriaged');
});

test('expansion is triaged, fixes its root-cause groups and bugs, checks the fixed site, then builds the rest in kind order and checks again', async () => {
  let entries = [
    { id: 'TA-0005', kind: 'polish', title: 'p', blocked: false },
    { id: 'TA-0002', kind: 'ruling', title: 'r', blocked: false },
    { id: 'TA-0009', kind: 'bug', title: 'b', blocked: true },
    { id: 'TA-0007', kind: 'bug', title: 'b', blocked: false },
    { id: 'TA-0004', kind: 'bug', title: 'b', blocked: false },
    { id: 'TA-0003', kind: 'feature', title: 'f', blocked: false },
  ];
  const answer = (label) => {
    if (label === 'triage') return { groups: [{ cause: 'One save path.', ids: ['TA-0005', 'TA-0002'] }], skipped: '' };
    if (label === 'queue') return { entries, skipped: '' };
    if (label.startsWith('finish:')) entries = entries.filter((e) => !label.endsWith(e.id));
    return healthy(label);
  };
  const triaged = await launch({ phase: 'expand' }, answer);
  assert.equal(triaged.result.status, 'checkpoint');
  assert.deepEqual(triaged.result.next.priority.map((g) => g.ids), [['TA-0005', 'TA-0002']]);
  assert.ok(!triaged.labels.some((l) => l.startsWith('build:')), 'nothing is built before the order is written down');

  const fixed = await launch({ ...triaged.result.next }, answer);
  assert.equal(fixed.result.status, 'checkpoint', "a use pass's flags are written down as soon as it ends");
  assert.deepEqual(fixed.labels.filter((l) => l.startsWith('build:') || l.startsWith('use:')),
    ['build:TA-0005', 'build:TA-0002', 'build:TA-0004', 'build:TA-0007', 'use:expand:fixed']);
  assert.match(fixed.prompt('use:expand:fixed'), /once its root-cause groups and its bugs are fixed/);

  assert.match(fixed.prompt('build:TA-0005'), /shares a root cause with TA-0002: One save path\./);
  assert.match(fixed.prompt('finish:TA-0002'), /shares a root cause with TA-0005/);
  assert.doesNotMatch(fixed.prompt('build:TA-0007'), /shares a root cause/);

  const { result, labels } = await untilPhaseEnds({ ...fixed.result.next }, answer);
  assert.ok(!labels.includes('triage'), 'a pass that adds nothing sends nothing back to the triage');
  assert.deepEqual(labels.filter((l) => l.startsWith('build:') || l.startsWith('use:')), ['build:TA-0003', 'use:expand']);
  assert.equal(result.status, 'checkpoint');
  assert.equal(result.next.phase, 'consolidate-2');
  assert.equal(result.next.priority, null, 'the order does not outlive its phase');
  assert.equal(result.next.fixedPassDone, false, 'nor does the pass on the fixed site');
});

test('a use pass that adds entries sends them to the triage; a lone pass on an empty queue is also the last', async () => {
  let entries = [
    { id: 'TA-0004', kind: 'bug', title: 'b', blocked: false },
    { id: 'TA-0003', kind: 'feature', title: 'f', blocked: false },
  ];
  let triages = 0;
  const answer = (label) => {
    if (label === 'triage') { triages++; return { groups: [], skipped: '' }; }
    if (label === 'queue') return { entries, skipped: '' };
    if (label === 'use:expand:fixed') { entries = [...entries, { id: 'TA-0010', kind: 'bug', title: 'new', blocked: false }]; return { entries: ['TA-0010'], commit: 'u1', skipped: '' }; }
    if (label.startsWith('finish:')) entries = entries.filter((e) => !label.endsWith(e.id));
    return healthy(label);
  };
  const run = await untilPhaseEnds({ phase: 'expand', priority: [] }, answer);
  assert.deepEqual(run.labels.filter((l) => l.startsWith('build:') || l.startsWith('use:') || l === 'triage'),
    ['build:TA-0004', 'use:expand:fixed', 'triage', 'build:TA-0010', 'build:TA-0003', 'use:expand'],
    "the pass's bug is triaged, then fixed before the feature, and no second pass on the fixed site runs");
  assert.equal(triages, 1);

  const lone = await untilPhaseEnds({ phase: 'expand', priority: [] }, (l) => (l === 'queue' ? { entries: [], skipped: '' } : healthy(l)));
  assert.deepEqual(lone.labels.filter((l) => l.startsWith('use:')), ['use:expand:fixed'], 'a pass that adds nothing to an empty queue is also the last');
  assert.equal(lone.result.next.phase, 'consolidate-2');

  // A pass on an empty queue that adds entries is not the last: what it found gets a pass after its fix.
  let found = [];
  const finds = await untilPhaseEnds({ phase: 'expand', priority: [] }, (l) => {
    if (l === 'queue') return { entries: found, skipped: '' };
    if (l === 'use:expand:fixed') { found = [{ id: 'TA-0011', kind: 'bug', title: 'new', blocked: false }]; return { entries: ['TA-0011'], commit: 'u1', skipped: '' }; }
    if (l.startsWith('finish:')) found = [];
    return healthy(l);
  });
  assert.deepEqual(finds.labels.filter((l) => l.startsWith('build:') || l.startsWith('use:')), ['use:expand:fixed', 'build:TA-0011', 'use:expand']);
});

test('bugs are worked in rounds: one found meanwhile waits for the next triage, an urgent one goes first, and a hold stops before the rulings', async () => {
  const bug = (id) => ({ id, kind: 'bug', title: 'b', blocked: false });
  const start = () => [{ id: 'TA-0002', kind: 'ruling', title: 'r', blocked: false }, bug('TA-0004'), bug('TA-0005'), bug('TA-0006')];
  const stub = () => {
    let entries = start(), triages = 0;
    return (label) => {
      if (label === 'triage') return { groups: ++triages === 1 ? [{ cause: 'One cause.', ids: ['TA-0006', 'TA-0002'], sites: ['B.cs Save'] }] : [], skipped: '' };
      if (label === 'queue') return { entries, skipped: '' };
      if (label.startsWith('finish:')) {
        entries = entries.filter((e) => !label.endsWith(e.id));
        if (label === 'finish:TA-0006') { entries = [...entries, bug('TA-0007'), bug('TA-0008')]; return { ...healthy(label), urgent: ['TA-0008'] }; }
      }
      return healthy(label);
    };
  };
  const work = (labels) => labels.filter((l) => /^(build:|use:|triage)/.test(l));
  const runAll = async (args) => {
    const labels = [], answer = stub();
    let next = args, l;
    do { l = await launch(next, answer); labels.push(...l.labels); next = { ...l.result.next }; if (l.prompt('build:TA-0006')) assert.match(l.prompt('build:TA-0006'), /no entry names; the item fixes them too: B\.cs Save/); }
    while (l.result.status === 'checkpoint' && next.phase === 'expand');
    return { labels: work(labels), result: l.result, answer };
  };
  const round = ['triage', 'build:TA-0006', 'build:TA-0008', 'build:TA-0004', 'build:TA-0005', 'triage', 'build:TA-0007', 'use:expand:fixed'];

  const held = await runAll({ phase: 'expand', hold: true });
  assert.deepEqual(held.labels, round, 'the ruling is not built, not even from a group');
  assert.equal(held.result.status, 'stopped');
  assert.match(held.result.reason, /the rulings are held/);
  const freed = await launch({ ...held.result.next, hold: false }, held.answer);
  assert.deepEqual(work(freed.labels), ['build:TA-0002', 'use:expand']);

  const free = await runAll({ phase: 'expand' });
  assert.deepEqual(free.labels, [...round.slice(0, 3), 'build:TA-0002', ...round.slice(3)]);
  assert.equal(free.result.next.phase, 'consolidate-2');
});

test('a bug found while the rulings are built waits for one last round at the end', async () => {
  let entries = [{ id: 'TA-0002', kind: 'ruling', title: 'r', blocked: false }, { id: 'TA-0003', kind: 'feature', title: 'f', blocked: false }];
  const answer = (label) => {
    if (label === 'queue') return { entries, skipped: '' };
    if (label.startsWith('finish:')) entries = entries.filter((e) => !label.endsWith(e.id));
    if (label === 'finish:TA-0002') entries = [...entries, { id: 'TA-0009', kind: 'bug', title: 'b', blocked: false }];
    return healthy(label);
  };
  const { labels, result } = await untilPhaseEnds({ phase: 'expand', priority: [], batch: [], fixedPassDone: true }, answer);
  assert.deepEqual(labels.filter((l) => /^(build:|use:|triage)/.test(l)), ['build:TA-0002', 'build:TA-0003', 'triage', 'build:TA-0009', 'use:expand']);
  assert.equal(result.next.phase, 'consolidate-2');
});

test('a fault a finisher saw outside its item with no entry is flagged in the steps', async () => {
  const queue = [{ ...finding('x'), slice: 'core', id: 'C1R1-01' }];
  const answer = (label) => (label.startsWith('finish:')
    ? { outcome: 'committed', note: '', commit: 'c1', outside: [{ finding: 'the bell drops a refusal', entry: '' }, { finding: 'queued one', entry: 'TA-0120' }], skipped: '' }
    : healthy(label));
  const { result } = await launch({ queue, base: 'h0' }, answer);
  assert.ok(result.steps.includes('finish C1R1-01: outside the item, not queued: the bell drops a refusal'));
});

test('a reviewer that returns nothing halts the run, and the relaunch starts fresh with the other findings for its finisher', async () => {
  const queue = [{ ...finding('merge A into B'), slice: 'core', id: 'C1R1-01' }];
  const answer = (label) =>
    label.startsWith('review:correctness') ? { findings: [{ severity: 'must-fix', file: 'A.cs', finding: 'the page lost its title', evidence: 'e' }], skipped: '' } : healthy(label);
  const halted = await launch({ queue, base: 'h0', rehearse: { 'review:lean': null } }, answer);
  assert.equal(halted.result.status, 'halted');
  assert.match(halted.result.reason, /a reviewer, which returned nothing, on C1R1-01/);
  assert.ok(!halted.labels.includes('finish:C1R1-01'), 'no finisher works on a review that is missing a reviewer');
  assert.equal(halted.result.next.earlier['C1R1-01'][0].finding, 'the page lost its title');
  assert.equal(halted.result.next.rehearse, undefined, 'a rehearsal hook is never carried to the relaunch');

  const relaunch = await launch({ ...halted.result.next }, healthy);
  assert.equal(relaunch.labels[1], 'build:C1R1-01', 'the relaunch starts the item fresh');
  assert.match(relaunch.prompt('finish:C1R1-01'), /earlier attempt or launch[\s\S]*the page lost its title/);
  assert.equal(relaunch.result.next.earlier['C1R1-01'], undefined);
});

test("a second look reads the finisher's changes alone; a failed one is reverted and the item rebuilt with its findings; a dead one resumes alone", async () => {
  const queue = [{ ...finding('merge A into B'), slice: 'core', id: 'C1R1-01' }];
  const reviewed = (label) => (label.startsWith('review:correctness')
    ? { findings: [{ severity: 'must-fix', file: 'A.cs', finding: 'the page lost its title', evidence: 'e' }], skipped: '' }
    : healthy(label));
  const ofItem = (labels) => labels.filter((l) => l.endsWith('C1R1-01'));
  const reviews = ['review:correctness:C1R1-01', 'review:fidelity:C1R1-01', 'review:lean:C1R1-01'];

  const passed = await launch({ queue, base: 'h0' }, reviewed);
  assert.deepEqual(ofItem(passed.labels), ['build:C1R1-01', ...reviews, 'finish:C1R1-01', 'second:C1R1-01']);
  assert.match(passed.prompt('second:C1R1-01'), /diff t1 c1/);
  assert.match(passed.prompt('second:C1R1-01'), /the page lost its title/);
  assert.doesNotMatch(passed.prompt('finish:C1R1-01'), /drive the surfaces/, 'the finisher drives no app');
  assert.equal(passed.result.next.outcomes['C1R1-01'], 'committed');

  let looks = 0;
  const failsOnce = (label) => (label.startsWith('second:') && ++looks === 1
    ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'the fix left the title empty', evidence: 'e' }], notes: [], skipped: '' }
    : reviewed(label));
  const retried = await launch({ queue, base: 'h0' }, failsOnce);
  assert.deepEqual(ofItem(retried.labels),
    ['build:C1R1-01', ...reviews, 'finish:C1R1-01', 'second:C1R1-01', 'revert:C1R1-01', 'build:C1R1-01', ...reviews, 'finish:C1R1-01', 'second:C1R1-01']);
  assert.match(retried.prompt('revert:C1R1-01'), /c1[\s\S]*the fix left the title empty/);
  const rebuild = retried.calls.filter((c) => c.label === 'build:C1R1-01')[1].prompt;
  assert.match(rebuild, /none of the earlier change is in it[\s\S]*the page lost its title[\s\S]*the fix left the title empty/);
  assert.equal(retried.result.next.outcomes['C1R1-01'], 'committed');
  assert.equal(retried.result.next.pending['C1R1-01'], undefined);

  const neverPasses = await launch({ queue, base: 'h0' }, (l) => (l.startsWith('second:')
    ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'still broken', evidence: 'e' }], notes: [], skipped: '' }
    : reviewed(l)));
  assert.equal(ofItem(neverPasses.labels).filter((l) => l.startsWith('revert:')).length, 2, 'every failed look is reverted');
  assert.equal(neverPasses.result.next.outcomes['C1R1-01'], 'blocked');

  const dead = await launch({ queue, base: 'h0' }, (l) => (l.startsWith('second:') ? null : reviewed(l)));
  assert.equal(dead.result.status, 'halted');
  assert.match(dead.result.reason, /the second look, on C1R1-01/);
  const resumed = await launch({ ...dead.result.next }, reviewed);
  assert.deepEqual(ofItem(resumed.labels), ['second:C1R1-01'], 'a committed item resumes at its second look, never rebuilt');
  assert.equal(resumed.result.next.outcomes['C1R1-01'], 'committed');
});

test('an item gets two attempts and is then blocked, and three items blocked in a row halt the run', async () => {
  const queue = ['x', 'y', 'z'].map((t, i) => ({ ...finding(t), slice: 'core', id: `C1R1-0${i + 1}` }));
  const answer = (label) => (label.startsWith('build:') ? { outcome: 'failed', note: 'red', commit: '', skipped: '' } : healthy(label));
  const { result, labels } = await launch({ queue, base: 'h0' }, answer);
  assert.deepEqual(labels.filter((l) => l.startsWith('build:')), ['build:C1R1-01', 'build:C1R1-01', 'build:C1R1-02', 'build:C1R1-02', 'build:C1R1-03', 'build:C1R1-03']);
  assert.equal(result.reason, 'three items blocked in a row');
  assert.deepEqual(Object.values(result.next.outcomes), ['blocked', 'blocked', 'blocked']);
  assert.equal(result.next.blocksInARow, 0, 'a resumed run counts afresh');

  const broken = ['x', 'y', 'z', 'w'].map((t, i) => ({ ...finding(t), slice: 'core', id: `C1R1-0${i + 1}` }));
  const apart = await launch({ queue: broken, base: 'h0' }, (l) =>
    l === 'build:C1R1-02' ? { outcome: 'not-real', note: '', commit: '', skipped: '' } : answer(l));
  assert.notEqual(apart.result.reason, 'three items blocked in a row', 'blocks with another outcome between them are not in a row');
});

test('a builder that dies in three launches blocks its item; a launch works ten items, then returns a checkpoint', async () => {
  const queue = [{ ...finding('x'), slice: 'core', id: 'C1R1-01' }];
  const died = await launch({ queue, base: 'h0', deaths: { 'C1R1-01': 2 } }, (l) => (l.startsWith('build:') ? null : healthy(l)));
  assert.deepEqual([died.result.status, died.result.next.deaths['C1R1-01']], ['halted', 3]);
  const after = await launch({ ...died.result.next }, healthy);
  assert.equal(after.result.next.outcomes['C1R1-01'], 'blocked');
  assert.ok(!after.labels.includes('build:C1R1-01'));

  const eleven = Array.from({ length: 11 }, (_, i) => ({ ...finding(`f${i}`), slice: 'core', id: `C1R1-${String(i + 1).padStart(2, '0')}` }));
  const tenth = await launch({ queue: eleven, base: 'h0' }, healthy);
  assert.equal(tenth.result.status, 'checkpoint');
  assert.equal(Object.keys(tenth.result.next.outcomes).length, 10);
  assert.ok(!tenth.labels.includes('build:C1R1-11'));
});

test('a stop request, a dead preflight and a failed preflight each end the launch; the last phase ends the run', async () => {
  const queue = [{ ...finding('x'), slice: 'core', id: 'C1R1-01' }];
  const stopping = await launch({ queue, base: 'h0' }, (l) => (l.startsWith('build:') ? { outcome: 'stop-requested', note: '', commit: '', skipped: '' } : healthy(l)));
  assert.equal(stopping.result.status, 'stopped');
  assert.equal(stopping.result.next.outcomes['C1R1-01'], undefined, 'the item is still to do');

  const dead = await launch({}, (l) => (l === 'preflight' ? null : healthy(l)));
  assert.deepEqual([dead.result.status, dead.result.reason], ['halted', 'dead agent: the preflight']);
  const docker = await launch({}, (l) => (l === 'preflight' ? { ok: false, problems: ['Docker is down'], head: 'h0', skipped: '' } : healthy(l)));
  assert.deepEqual([docker.result.status, docker.result.reason], ['halted', 'preflight: Docker is down']);

  const last = await launch({ phase: 'consolidate-2', round: 3, usePassDone: true }, healthy);
  assert.equal(last.result.status, 'done');
  const closing = await launch({ phase: 'consolidate-2', round: 3 }, healthy);
  assert.ok(closing.labels.includes('use:consolidate-2'), 'the last consolidation still ends with a use pass');

  const bare = await workflow(async () => assert.fail('no agent starts without args'), async () => [], () => {}, undefined);
  assert.equal(bare.status, 'refused');
});
