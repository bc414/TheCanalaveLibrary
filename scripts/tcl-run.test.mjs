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
    calls.push({ label: opts.label, prompt, type: opts.agentType, effort: opts.effort });
    return answer(opts.label, prompt);
  };
  const parallel = (thunks) => Promise.all(thunks.map((t) => t().catch(() => null)));
  const result = await workflow(agent, parallel, () => {}, { repo: 'R', date: '2026-12-03', model: 'M', ...args });
  return { result, calls, labels: calls.map((c) => c.label), prompt: (label) => calls.find((c) => c.label === label)?.prompt };
}

/** Launches once, and again through the checkpoints of a use pass under way: all of it as one launch. */
async function launchPass(args, answer) {
  const l = await launch(args, answer);
  if (!l.result.reason.startsWith('the use pass: still to go')) return l;
  const rest = await launchPass({ ...l.result.next }, answer);
  return { ...rest, labels: [...l.labels, ...rest.labels], prompt: (label) => l.prompt(label) ?? rest.prompt(label) };
}

/** Relaunches from each result's `next`, as the session does at a checkpoint, until the phase leaves `expand`. */
async function untilPhaseEnds(args, answer) {
  const labels = [];
  let next = args, result;
  for (let i = 0; i < 20 && next.phase === 'expand'; i++) {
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
  if (label.startsWith('second:')) return { pass: true, mustFix: [], outside: [], skipped: '' };
  if (label.startsWith('mend:')) return { outcome: 'failed', note: 'it reaches further', commit: '', outside: [], urgent: [], skipped: '' };
  if (label.startsWith('revert:')) return { outcome: 'reverted', note: '', commit: 'r1', skipped: '' };
  if (label.startsWith('pair:')) return { stop: false, beside: '', why: '', skipped: '' };
  if (label.startsWith('use:')) return { entries: [], commit: '', urgent: [], skipped: '' };
  if (label.startsWith('visit:')) return { defects: [], skipped: '' };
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

  const fixed = await launchPass({ ...triaged.result.next }, answer);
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

test('a use pass the session asks for comes before any item, two visitors to a launch in places of their own, and sends every bug back to the triage', async () => {
  const seen = { where: '/tags', did: 'd', expected: 'e', happened: 'nothing' };
  const args = { phase: 'expand', useDue: '2026-12-24', hold: true, priority: [{ cause: 'c', ids: ['TA-0001'], sites: [] }], sorted: ['TA-0001'] };
  let dying = [], scribe = { entries: ['TA-0009'], commit: 'u1', urgent: ['TA-0009'], skipped: '' };
  const answer = (label) => {
    if (dying.includes(label)) return null;
    if (label.startsWith('visit:')) return { defects: label === 'visit:reader' ? [seen] : [], skipped: '' };
    return label === 'use:expand:asked' ? scribe : healthy(label);
  };
  const one = await launch(args, answer);
  assert.equal(one.result.status, 'checkpoint', 'what two visitors saw is written down before the next two go');
  assert.deepEqual(one.labels, ['preflight', 'visit:newcomer', 'visit:reader']);
  assert.deepEqual(one.calls.slice(1).map((c) => c.type), ['run-browser-agent', 'browser-agent']);
  assert.match(one.prompt('visit:newcomer'), /on port 5028[^]*use-2026-12-24-newcomer/);
  assert.match(one.prompt('visit:newcomer'), /none of the lists \(TODO-AGENT/, 'a visitor sorts nothing by what is known');
  assert.match(one.prompt('visit:reader'), /TheCanalaveLibraryDB_B[^]*lanes\/b switch --detach master[^]*a member who reads/);

  dying = ['visit:author'];
  const cut = await launch({ ...one.result.next }, answer);
  assert.equal(cut.result.status, 'halted');
  assert.deepEqual(cut.labels, ['preflight', 'visit:author', 'visit:moderator']);
  const again = await launch({ ...cut.result.next }, answer);
  assert.deepEqual(again.labels, ['preflight', 'visit:author', 'visit:phone'], 'who has reported is not sent again');
  const third = await launch({ ...again.result.next }, answer);
  assert.deepEqual([third.labels.slice(1), third.result.status], [['visit:author'], 'halted'], 'the keyboard waits for the fixed site; a death halts, so that the app it left is stopped');

  scribe = { ...scribe, commit: '' };
  const lost = await launch({ ...third.result.next }, answer);
  assert.deepEqual(lost.labels, ['preflight', 'use:expand:asked'], 'a visitor that died three times holds nothing up');
  assert.deepEqual([lost.result.status, lost.result.next.visits.reader], ['halted', [seen]], 'entries that were not committed count as none');
  const twice = await launch({ ...lost.result.next }, answer), thrice = await launch({ ...twice.result.next }, answer);
  assert.equal(twice.result.reason, 'dead agent: the use pass');
  assert.equal(thrice.result.reason, 'three scribes of the use pass in a row gave nothing');
  scribe = { ...scribe, commit: 'u1' };
  const last = await launch({ ...lost.result.next }, answer);
  assert.deepEqual(last.labels, ['preflight', 'use:expand:asked']);
  assert.match(last.prompt('use:expand:asked'), /before its known bugs are all fixed/);
  assert.match(last.prompt('use:expand:asked'), /"reader": \[\s+\{\s+"where": "\/tags"/, 'the scribe reads what an earlier launch heard');
  assert.match(last.prompt('use:expand:asked'), /The author died before reporting[^\n]*use-2026-12-24-author\/report\.md/);
  assert.equal(last.result.status, 'checkpoint');
  const { useDue, priority, visits, urgent, deaths } = last.result.next;
  assert.deepEqual({ useDue, priority, visits, urgent, deaths }, { useDue: null, priority: null, visits: {}, urgent: ['TA-0009'], deaths: {} });

  const alone = await launch({ ...args, pairs: false }, answer);
  assert.deepEqual(alone.labels, ['preflight', 'visit:newcomer'], 'without the copies there is one place to go');
});

test('bugs come from one running list: one found meanwhile comes after those in order, an urgent one next, and a hold stops before the rulings', async () => {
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
  const round = ['triage', 'build:TA-0006', 'build:TA-0008', 'build:TA-0004', 'build:TA-0005', 'build:TA-0007', 'use:expand:fixed'];

  const held = await runAll({ phase: 'expand', hold: true });
  assert.deepEqual(held.labels, round, 'the ruling is not built, not even from a group');
  assert.equal(held.result.status, 'stopped');
  assert.match(held.result.reason, /the rulings are held/);
  const freed = await launchPass({ ...held.result.next, hold: false }, held.answer);
  assert.deepEqual(work(freed.labels), ['build:TA-0002', 'use:expand']);

  const free = await runAll({ phase: 'expand' });
  assert.deepEqual(free.labels, [...round.slice(0, 3), 'build:TA-0002', ...round.slice(3)]);
  assert.equal(free.result.next.phase, 'consolidate-2');
});

test('small fixes on the same pages or in one area are one item, each told apart from the others, and a mender may take out one of them', async () => {
  const entries = ['TA-0001', 'TA-0002', 'TA-0003', 'TA-0004'].map((id) => ({ id, kind: 'bug', title: id, blocked: false }));
  const priority = [{ cause: 'On the story page: TA-0001 is cut off; TA-0002 is not told.', ids: ['TA-0001', 'TA-0002'], sites: [], bundle: true },
    { cause: 'One cause.', ids: ['TA-0003', 'TA-0004'], sites: [], bundle: false }];
  let done = [];
  const l = await launch({ phase: 'expand', pairs: false, hold: true, priority, sorted: entries.map((e) => e.id) }, (label) => {
    if (label === 'queue') return { entries: entries.filter((e) => !done.includes(e.id)), skipped: '' };
    if (label.startsWith('finish:')) done.push(...(label.endsWith('0001') ? ['TA-0001', 'TA-0002'] : ['TA-0003', 'TA-0004']));
    if (label.startsWith('second:')) return { pass: false, mustFix: [{ file: 'A', finding: 'f', evidence: 'e' }], outside: [], skipped: '' };
    return healthy(label);
  });
  assert.match(l.prompt('build:TA-0001'), /worked in one item with TA-0002, a bundle .*TA-0002 is not told/);
  assert.doesNotMatch(l.prompt('build:TA-0001'), /shares a root cause/);
  assert.match(l.prompt('review:lean:TA-0001'), /a bundle as the expansion skill describes it/);
  assert.match(l.prompt('mend:TA-0001'), /take it out, put its entry back/);
  assert.match(l.prompt('second:TA-0001'), /this entry's own included, leaves its entry in the list/);
  assert.match(l.prompt('build:TA-0003'), /shares a root cause with TA-0004: One cause\./);
  assert.doesNotMatch(l.prompt('mend:TA-0003'), /bundle/);
  const side = await launch({ phase: 'expand', pairs: false, hold: true, priority, sorted: entries.map((e) => e.id) }, (label) => (label === 'queue' ? { entries, skipped: '' }
    : label.startsWith('second:') ? { pass: true, mustFix: [], sideEffects: [{ file: 'A', finding: 'f', evidence: 'e' }], outside: [], skipped: '' } : healthy(label)));
  assert.doesNotMatch(side.prompt('mend:TA-0001'), /take it out/, 'a fix that passed is not taken out for a side effect');
});

/** Works a bundle of three, with `answer` before the healthy one; `open` is the list as the queue reads it. */
async function bundle(open, answer, args = {}) {
  const priority = [{ cause: 'On one page.', ids: ['TA-0001', 'TA-0002', 'TA-0003'], sites: [], bundle: true, effort: 'medium' }];
  const l = await launch({ date: '2027-01-04', phase: 'expand', pairs: false, hold: true, fixedPassDone: true, priority, sorted: [...open], ...args }, (label, prompt) =>
    answer(label, prompt) ?? (label === 'queue' ? { entries: [...open].map((id) => ({ id, kind: 'bug', title: id, blocked: false })), skipped: '' } : healthy(label)));
  return { ...l, builds: l.calls.filter((c) => c.label.startsWith('build:')).map((c) => `${c.label.slice(6)} ${c.effort}`) };
}

test('a smaller fault that the item brought in is mended at once, and nothing that comes of it undoes the item', async () => {
  const small = [{ file: 'A.razor', finding: 'no sign that it loads', evidence: 'e' }];
  const run = (looks, mend) => {
    let done = false;
    return launch({ phase: 'expand', pairs: false, hold: true, fixedPassDone: true, priority: [], sorted: ['TA-0001'] }, (label) => {
      if (label === 'queue') return { entries: done ? [] : [{ id: 'TA-0001', kind: 'bug', title: 't', blocked: false }], skipped: '' };
      if (label.startsWith('finish:')) done = true;
      if (label.startsWith('mend:')) return mend;
      return label.startsWith('second:') && looks.length ? looks.shift() : healthy(label);
    });
  };
  const pass = (side) => ({ pass: true, mustFix: [], sideEffects: side, outside: [], skipped: '' });
  const mendOf = (outcome, commit) => ({ outcome, note: 'n', commit, outside: [], urgent: [], skipped: '' });
  const of = (l) => l.labels.filter((x) => /^(build|mend|second|revert):/.test(x)).map((x) => x.split(':')[0]);
  const loose = (l) => l.result.steps.filter((x) => /not queued/.test(x)).length;

  const mended = await run([pass(small), pass(small)], mendOf('committed', 'm1'));
  assert.deepEqual(of(mended), ['build', 'second', 'mend', 'second'], 'once, whatever the second of them sees');
  assert.match(mended.prompt('mend:TA-0001'), /passed it, and saw these smaller faults[^]*no sign that it loads[^]*the item stands as it is/);
  assert.doesNotMatch(mended.prompt('mend:TA-0001'), /undone and built afresh/);
  assert.doesNotMatch(mended.prompt('second:TA-0001'), /a failed one is undone/);
  assert.match(nth(mended, 'second:TA-0001', 1), /the mender has reported it[^]*what the mend brought in only when you pass it/, 'nothing is reported twice, or after it is gone');
  assert.deepEqual([mended.result.accounted[0].outcome, mended.result.accounted[0].commit, loose(mended)], ['committed', 'm1', 1]);

  const left = await run([pass(small)], mendOf('failed', ''));
  assert.deepEqual(of(left), ['build', 'second', 'mend']);
  assert.deepEqual([left.result.accounted[0].outcome, left.result.accounted[0].commit, loose(left)], ['committed', 'c1', 1], 'it is left to the list');

  const worse = await run([pass(small), { pass: false, mustFix: [{ file: 'A.razor', finding: 'now it never ends', evidence: 'e' }], sideEffects: [], outside: [], skipped: '' }], mendOf('committed', 'm1'));
  assert.deepEqual(of(worse), ['build', 'second', 'mend', 'second', 'revert']);
  assert.match(worse.prompt('revert:TA-0001'), /`c1` passed its second look; the mend `m1`[^]*Undo the mend alone/);
  assert.doesNotMatch(worse.prompt('revert:TA-0001'), /built afresh/);
  assert.deepEqual([worse.result.accounted[0].outcome, worse.result.accounted[0].commit], ['committed', 'c1']);
  assert.deepEqual(worse.result.next.attempts, {});
  assert.match(worse.result.steps.find((x) => /not queued/.test(x)), /not queued: no sign that it loads$/, 'what the undone mend brought in went with it');

  const refuted = await run([pass(small)], mendOf('refuted', ''));
  assert.deepEqual([of(refuted), loose(refuted)], [['build', 'second', 'mend'], 0]);
  assert.ok(refuted.result.steps.includes('mend TA-0001, side effects refuted: no sign that it loads: n'));

  const unread = await run([pass(small), null], mendOf('committed', 'm1'));
  assert.equal(unread.result.reason, 'dead agent: the second look, on TA-0001');
  const third = await launch({ ...unread.result.next, deaths: { 'TA-0001': 3 } }, (label) => (label === 'queue' ? { entries: [], skipped: '' } : healthy(label)));
  assert.deepEqual([third.result.accounted[0].outcome, third.result.next.blocksInARow, loose(third)], ['committed', 0, 1], 'an item that had passed is not blocked for its mend');

  const dead = await run([pass(small)], null);
  assert.equal(dead.result.reason, 'dead agent: the mender, on TA-0001');
  const resumed = await launch({ ...dead.result.next }, (label) => (label === 'queue' ? { entries: [], skipped: '' } : label.startsWith('mend:') ? mendOf('committed', 'm1') : healthy(label)));
  assert.deepEqual(of(resumed), ['mend', 'second'], 'a dead mender is followed by another');

  const both = await run([{ pass: false, mustFix: [{ file: 'A.razor', finding: 'it loses text', evidence: 'e' }], sideEffects: small, outside: [], skipped: '' }], mendOf('committed', 'm1'));
  assert.match(both.prompt('mend:TA-0001'), /it loses text[^]*no sign that it loads[^]*marked `side effect` never makes it so/);
});

test('a fix taken out of a bundle, its first one too, is worked by itself afterwards and no other is', async () => {
  for (const out of ['TA-0001', 'TA-0003']) {
    const open = new Set(['TA-0001', 'TA-0002', 'TA-0003']);
    let commits = 0;
    const l = await bundle(open, (label) => {
      if (label.startsWith('finish:')) for (const id of [...open]) if (++commits && (id !== out || label.endsWith(out) && commits > 3)) open.delete(id);
    });
    assert.deepEqual(l.builds, ['TA-0001 medium', `${out} xhigh`]);
    assert.match(l.calls.filter((c) => c.label.startsWith('build:')).at(-1).prompt, /The commit c1 settled other fixes of the bundle/);
    assert.equal(l.result.status, 'stopped', 'and nothing is left');
  }
});

test('a bundle that fails is worked apart, each fix with two attempts of its own and what was found', async () => {
  const open = new Set(['TA-0001', 'TA-0002', 'TA-0003']);
  let n = 0;
  const l = await bundle(open, (label) => {
    if (label.startsWith('build:') && ++n === 1) return { outcome: 'failed', note: 'too much', commit: '', tree: '', skipped: '' };
    if (label.startsWith('finish:')) open.delete(label.slice(7));
  });
  assert.deepEqual(l.builds, ['TA-0001 medium', 'TA-0001 xhigh', 'TA-0002 xhigh', 'TA-0003 xhigh']);
  assert.match(l.calls.filter((c) => c.label === 'build:TA-0001')[1].prompt, /attempt 1 of 2/);
  assert.deepEqual(l.result.next.attempts, {});
});

test('a bundle that could not land beside another is worked whole and alone; where it then fails, no fix is told of its commit', async () => {
  const ids = ['TA-0001', 'TA-0002', 'TA-0003', 'TA-0004'], open = new Set(ids);
  const priority = [{ cause: 'c', ids: ['TA-0001'], sites: [], bundle: false, effort: 'xhigh' }, { cause: 'On one page.', ids: ['TA-0002', 'TA-0003'], sites: [], bundle: true, effort: 'medium' },
    { cause: 'c', ids: ['TA-0004'], sites: [], bundle: false, effort: 'medium' }];
  let whole = 0;
  const l = await launch({ phase: 'expand', pairs: true, hold: true, fixedPassDone: true, priority, sorted: ids, urgent: ['TA-0004'] }, (label, prompt) => {
    const lane = /lanes\//.test(prompt);
    if (label === 'queue') return { entries: [...open].map((id) => ({ id, kind: 'bug', title: id, blocked: false })), skipped: '' };
    if (label.startsWith('pair:')) return { stop: false, beside: 'TA-0002', why: '', skipped: '' };
    if (!lane && label === 'build:TA-0002' && /a bundle as/.test(prompt) && ++whole) return { outcome: 'failed', note: 'n', commit: '', tree: '', skipped: '' };
    if (label.startsWith('finish:') && !lane) open.delete(label.slice(7));
    if (label.startsWith('land:')) { open.delete('TA-0004'); return { items: [{ id: 'TA-0004', outcome: 'committed', commit: 'm4', note: '' }, { id: 'TA-0002', outcome: 'conflict', commit: '', note: 'c' }], added: [], outside: [], note: '', skipped: '' }; }
    return healthy(label);
  });
  const builds = l.calls.filter((c) => c.label.startsWith('build:'));
  assert.deepEqual(builds.map((c) => c.label.slice(6)), ['TA-0004', 'TA-0002', 'TA-0001', 'TA-0002', 'TA-0002', 'TA-0003']);
  assert.doesNotMatch(l.prompt('pair:TA-0004'), /entry TA-0003 /, 'a group is offered once, by its first entry');
  assert.equal(l.labels.filter((x) => x.startsWith('land:')).length, 1, 'neither of its entries goes beside another again');
  assert.match(builds[3].prompt, /Do not build it again/, 'the whole is told of its finished commit');
  assert.ok(builds.slice(4).every((c) => !/Do not build it again/.test(c.prompt)));
});

test('beside a job of the first step normal use is offered first, a bundle ahead only within its own step', async () => {
  const group = (n, step, bundle = false) => ({ cause: 'c', ids: bundle ? [`TA-000${n}`, `TA-001${n}`] : [`TA-000${n}`], sites: [], bundle, step, effort: 'xhigh' });
  const offered = async (priority, args = {}) => {
    const ids = priority.flatMap((g) => g.ids);
    const l = await launch({ phase: 'expand', pairs: true, hold: true, priority, sorted: ids, ...args }, (label) => (label === 'queue' ? { entries: ids.map((id) => ({ id, kind: 'bug', title: id, blocked: false })), skipped: '' }
      : label.startsWith('pair:') ? { stop: true, beside: '', why: '', skipped: '' } : healthy(label)));
    const p = l.prompt('pair:TA-0001');
    return `${p.split('The candidates')[1].match(/entry TA-000\d/g).map((x) => x.slice(-1)).join('')}${/take the earliest of the bundles/.test(p) ? ' bundle' : ''}${/one of these is still to change/.test(p) ? ` after ${p.match(/come before any later one: (.*)\./)[1]}` : ''}`;
  };
  assert.equal(await offered([group(1, 1), group(2, 1), group(3, 2), group(4, 2, true), group(5, 4, true)]), '4352 bundle after TA-0002 (TA-0002)', 'what of the first step waits is named, so that nothing is built on what it will change');
  assert.equal(await offered([group(1, 1), group(3, 2), group(5, 4, true)]), '35', 'a late bundle does not go ahead of normal use');
  assert.equal(await offered([group(1, 1), group(2, 1)]), '2 after TA-0002 (TA-0002)', 'with no later one left, the first step is worked in pairs of its own');
  assert.equal(await offered([group(2, 2), group(1, 2), group(3, 1)], { urgent: ['TA-0001'] }), '23 after TA-0003 (TA-0003)', 'an urgent one counts as of the first step');
  assert.equal(await offered([group(1), group(2), group(5, undefined, true)]), '52 bundle', 'an order that names no steps is worked as before');
});

test('a bundle has no last attempt, though its first entry had one by itself before', async () => {
  const open = new Set(['TA-0001', 'TA-0002', 'TA-0003']);
  const l = await bundle(open, (label) => { if (label.startsWith('finish:')) open.clear(); }, { attempts: { 'TA-0001': 1 } });
  assert.match(l.prompt('build:TA-0001'), /attempt 1 of 2/);
  assert.doesNotMatch(l.prompt('build:TA-0001'), /being the last attempt/);
  const before = await bundle(new Set(['TA-0001']), () => undefined, { date: '2027-01-03' });
  assert.equal(before.builds[0], 'TA-0001 xhigh', 'every builder has xhigh until the doubled usage ends');
});

test('a bundle that three launches died on is worked apart', async () => {
  const open = new Set(['TA-0001', 'TA-0002', 'TA-0003']);
  const l = await bundle(open, (label) => { if (label.startsWith('finish:')) open.delete(label.slice(7)); }, { deaths: { 'TA-0001': 3 } });
  assert.deepEqual(l.builds, ['TA-0001 xhigh', 'TA-0002 xhigh', 'TA-0003 xhigh']);
  assert.deepEqual(l.result.accounted.map((a) => a.outcome), ['committed', 'committed', 'committed'], 'none is blocked for it');
});

test('a bundle is offered first beside an item that is none, and the lander may take one fix out of it', async () => {
  const ids = ['TA-0001', 'TA-0002', 'TA-0003', 'TA-0004'], open = new Set(ids);
  const priority = [{ cause: 'c', ids: ['TA-0001'], sites: [], bundle: false, effort: 'xhigh' }, { cause: 'c', ids: ['TA-0002'], sites: [], bundle: false, effort: 'medium' },
    { cause: 'On one page.', ids: ['TA-0003', 'TA-0004'], sites: [], bundle: true, effort: 'medium' }];
  const l = await launch({ date: '2027-01-04', phase: 'expand', pairs: true, hold: true, fixedPassDone: true, priority, sorted: ids }, (label, prompt) => {
    if (label === 'queue') return { entries: [...open].map((id) => ({ id, kind: 'bug', title: id, blocked: false })), skipped: '' };
    if (label.startsWith('pair:')) return { stop: false, beside: 'TA-0003', why: '', skipped: '' };
    if (label.startsWith('finish:') && !/lanes\//.test(prompt)) open.delete(label.slice(7));
    if (label.startsWith('land:')) { ['TA-0001', 'TA-0004'].forEach((id) => open.delete(id)); return { items: ['TA-0001', 'TA-0003'].map((id) => ({ id, outcome: 'committed', commit: `m-${id}`, note: '' })), added: [], outside: [], note: '', skipped: '' }; }
    return healthy(label);
  });
  const p = l.prompt('pair:TA-0001');
  assert.ok(p.indexOf('entry TA-0003 ') < p.indexOf('entry TA-0002 '), 'the bundle comes first');
  assert.match(p, /take the earliest of the bundles at the head of the list, and where none of them does one of about the same size/);
  assert.match(l.prompt('build:TA-0001'), /no entry of your item \(TA-0001\) names .*an entry of the other item \(TA-0003, TA-0004\) names/, 'every fix of the bundle keeps its files');
  assert.match(l.prompt('build:TA-0003'), /no entry of your item \(TA-0003, TA-0004\) names .*an entry of the other item \(TA-0001\) names/);
  assert.match(l.prompt('land:TA-0001+TA-0003'), /But TA-0003 is a bundle/);
  assert.deepEqual(l.calls.filter((c) => c.label.startsWith('build:')).map((c) => `${c.label.slice(6)} ${c.effort}`), ['TA-0001 xhigh', 'TA-0003 medium', 'TA-0002 medium', 'TA-0003 xhigh']);
  assert.equal(l.labels.filter((x) => x.startsWith('land:')).length, 1, 'the fix taken out is never landed beside another, where its bundle\'s commit would be taken for its own');
});

test('a bug found while the rulings are built comes before the next of them', async () => {
  let entries = [{ id: 'TA-0002', kind: 'ruling', title: 'r', blocked: false }, { id: 'TA-0003', kind: 'feature', title: 'f', blocked: false }];
  const answer = (label) => {
    if (label === 'queue') return { entries, skipped: '' };
    if (label.startsWith('finish:')) entries = entries.filter((e) => !label.endsWith(e.id));
    if (label === 'finish:TA-0002') entries = [...entries, { id: 'TA-0009', kind: 'bug', title: 'b', blocked: false }];
    return healthy(label);
  };
  const { labels, result } = await untilPhaseEnds({ phase: 'expand', priority: [], sorted: [], fixedPassDone: true }, answer);
  assert.deepEqual(labels.filter((l) => /^(build:|use:|triage)/.test(l)), ['build:TA-0002', 'build:TA-0009', 'build:TA-0003', 'use:expand']);
  assert.equal(result.next.phase, 'consolidate-2');
});

test("enough new bugs send the whole list back to the triage, at a launch's start alone", async () => {
  const bug = (n) => ({ id: `TA-${String(n).padStart(4, '0')}`, kind: 'bug', title: 'b', blocked: false });
  let entries = [bug(1), bug(2), bug(3)];
  const answer = (label) => {
    if (label === 'queue') return { entries, skipped: '' };
    if (label.startsWith('finish:')) entries = entries.filter((e) => !label.endsWith(e.id));
    if (label === 'finish:TA-0001') entries = [...entries, ...Array.from({ length: 19 }, (_, i) => bug(10 + i))];
    return healthy(label);
  };
  const args = { phase: 'expand', pairs: false, priority: [{ cause: 'c', ids: ['TA-0003'], sites: [] }] };
  const first = await launch(args, answer);
  assert.deepEqual(first.labels.filter((l) => /^(build|triage)/.test(l)).slice(0, 4), ['build:TA-0003', 'build:TA-0001', 'build:TA-0002', 'build:TA-0010'], 'what came in waits behind what is in order, and stops nothing');
  assert.deepEqual(first.result.next.sorted, ['TA-0003', 'TA-0001', 'TA-0002']);
  const few = await launch({ ...first.result.next }, answer);
  assert.ok(!few.labels.includes('triage'), 'a dozen new ones do not');

  entries = Array.from({ length: 20 }, (_, i) => bug(40 + i));
  const many = await launch({ ...first.result.next }, answer);
  assert.deepEqual(many.labels, ['preflight', 'queue', 'triage']);
  assert.deepEqual([many.result.status, many.result.next.sorted], ['checkpoint', null]);
  const after = await launch({ ...many.result.next }, answer);
  assert.equal(after.labels[2], 'build:TA-0040');
  assert.equal(after.result.next.sorted.length, 20);
});

test('what a second look finds is mended on master and looked at again; only a mend that fails undoes the item', async () => {
  const queue = [{ ...finding('merge A into B'), slice: 'core', id: 'C1R1-01' }];
  const wrong = (text) => ({ pass: false, mustFix: [{ file: 'A.cs', finding: text, evidence: 'e' }], outside: [], skipped: '' });
  const ofItem = (labels) => labels.filter((l) => /^(build|mend|second|revert):/.test(l)).map((l) => l.split(':')[0]);
  const run = (looks, over = () => undefined) => launch({ queue, base: 'h0' }, (l) => (over(l) !== undefined ? over(l)
    : l.startsWith('second:') && looks.length ? looks.shift() : l.startsWith('mend:') ? { outcome: 'committed', note: '', commit: 'm1', outside: [], urgent: [], skipped: '' } : healthy(l)));

  const mended = await run([wrong('the page jumps')]);
  assert.deepEqual(ofItem(mended.labels), ['build', 'second', 'mend', 'second']);
  assert.match(mended.prompt('mend:C1R1-01'), /committed to master as `c1`[^]*the page jumps[^]*Drive what was found/);
  const again = nth(mended, 'second:C1R1-01', 1);
  assert.match(again, /found what is below in `c1`, and a mender answered it on master in `m1`[^]*the page jumps[^]*Look only at the mend: `git -C R show m1`/);
  assert.doesNotMatch(again, /diff t1/);
  assert.deepEqual([mended.result.next.outcomes['C1R1-01'], mended.result.next.pending], ['committed', {}]);
  assert.equal(mended.result.accounted[0].commit, 'm1');

  const twice = await run([wrong('the page jumps'), wrong('now it stands still')]);
  assert.deepEqual(ofItem(twice.labels), ['build', 'second', 'mend', 'second', 'revert', 'build', 'second'], 'one mend to an attempt');
  assert.match(twice.prompt('revert:C1R1-01'), /`c1` failed its second look, and so did the mend `m1`[^]*after `t1\^1`[^]*that is m1, c1 and any/);
  assert.match(nth(twice, 'build:C1R1-01', 1), /attempt 2 of 2[^]*the page jumps[^]*now it stands still/);

  const beyond = await run([wrong('the approach fails')], (l) => (l.startsWith('mend:') ? { outcome: 'failed', note: 'n', commit: '', outside: [], urgent: [], skipped: '' } : undefined));
  assert.deepEqual(ofItem(beyond.labels), ['build', 'second', 'mend', 'revert', 'build', 'second']);

  assert.match(again, /finisher then answered their findings and committed `c1`/);
  assert.match(nth(beyond, 'build:C1R1-01', 1), /the approach fails[^]*"the mender"[^]*"finding": "n"/, 'the next builder hears why');

  const none = { outcome: 'refuted', note: 'it stands still', commit: '', outside: [], urgent: [], skipped: '' };
  const refuted = await run([wrong('the page jumps')], (l) => (l.startsWith('mend:') ? none : undefined));
  assert.deepEqual(ofItem(refuted.labels), ['build', 'second', 'mend', 'second'], 'a finding that does not hold undoes nothing');
  assert.match(nth(refuted, 'second:C1R1-01', 1), /found "the page jumps", and a mender could confirm none of it: it stands still[^]*diff t1 c1/);
  const stands = await run([wrong('the page jumps'), wrong('it does jump')], (l) => (l.startsWith('mend:') ? none : undefined));
  assert.deepEqual(ofItem(stands.labels), ['build', 'second', 'mend', 'second', 'mend', 'revert', 'build', 'second'], 'one that is found again, and refuted again, does');
  assert.equal(refuted.result.next.outcomes['C1R1-01'], 'committed');

  const dead = await run([wrong('the page jumps')], (l) => (l.startsWith('mend:') ? null : undefined));

  assert.deepEqual([dead.result.status, dead.result.reason], ['halted', 'dead agent: the mender, on C1R1-01']);
  const resumed = await launch({ ...dead.result.next }, (l) => (l.startsWith('mend:') ? { outcome: 'committed', note: '', commit: 'm1', outside: [], urgent: [], skipped: '' } : healthy(l)));
  assert.deepEqual(ofItem(resumed.labels), ['mend', 'second'], 'a dead mender is followed by another');
});

/** A round of bugs, four unless `count` says otherwise, each paired with the first candidate offered; `over` answers a label before the healthy stubs do. */
function pairs(over = () => undefined, count = 4) {
  let entries = Array.from({ length: count }, (_, i) => ({ id: `TA-${String(i + 1).padStart(4, '0')}`, kind: 'bug', title: 'b', blocked: false }));
  const list = { remove: (...ids) => { entries = entries.filter((e) => !ids.includes(e.id)); }, add: (id) => { entries = [...entries, { id, kind: 'bug', title: 'b', blocked: false }]; } };
  return (label, prompt) => {
    const own = over(label, list, prompt);
    if (own !== undefined) return own;
    if (label === 'queue') return { entries, skipped: '' };
    if (label.startsWith('pair:')) return { stop: false, beside: offered(prompt)[0] ?? '', why: 'they share nothing', skipped: '' };
    if (label.startsWith('finish:')) { if (!/lanes\//.test(prompt)) list.remove(label.slice(7)); return { outcome: 'committed', note: '', commit: `c-${label.slice(7)}`, outside: [], urgent: [], skipped: '' }; }
    if (label.startsWith('land:')) { list.remove(...label.slice(5).split('+')); return landed(label.slice(5).split('+')); }
    return healthy(label);
  };
}
const offered = (prompt) => [...prompt.split('The candidates')[1].split('A candidate qualifies')[0].matchAll(/^- TODO-AGENT\.md entry (TA-\d{4})/gm)].map((m) => m[1]);
const landed = (ids, outcomes = {}, more = {}) => ({ items: ids.map((id) => ({ id, outcome: outcomes[id] ?? 'committed', commit: `m-${id}`, note: '' })), added: [], outside: [], note: '', skipped: '', ...more });
const once = (label, value) => { let done = false; return (l) => { if (l !== label || done) return undefined; done = true; return value; }; };
const ROUND = { phase: 'expand', priority: [], hold: true };
const PAIR_A = 'land:TA-0001+TA-0002';
const roles = (labels) => labels.filter((l) => /^(pair|build|land|second|revert):/.test(l));
const nth = (l, label, n) => l.calls.filter((c) => c.label === label)[n].prompt;
const again = (next) => JSON.parse(JSON.stringify(next));

test('two items that can share a step are built in copies of their own, landed together once, and each looked at', async () => {
  const { result, calls, labels, prompt } = await launch(ROUND, pairs());
  assert.deepEqual(roles(labels), ['pair:TA-0001', 'build:TA-0001', 'build:TA-0002', PAIR_A, 'second:TA-0001', 'second:TA-0002',
    'pair:TA-0003', 'build:TA-0003', 'build:TA-0004', 'land:TA-0003+TA-0004', 'second:TA-0003', 'second:TA-0004']);
  assert.deepEqual(Object.values(result.next.outcomes), Array(4).fill('committed'));
  assert.deepEqual([result.next.landing, result.next.pending], [null, {}]);

  assert.match(prompt('preflight'), /two copies exist[\s\S]*lanes\/a and .*lanes\/b/);
  const [a, b] = [prompt('build:TA-0001'), prompt('build:TA-0002')];
  assert.match(a, /lanes\/a[\s\S]*port 5028 with database TheCanalaveLibraryDB:[\s\S]*`run-browser-a`/);
  assert.match(b, /lanes\/b[\s\S]*port 5038 with database TheCanalaveLibraryDB_B:[\s\S]*`agent-browser-a`/);
  assert.match(a, /The item beside it\s+TODO-AGENT\.md entry TA-0002/);
  for (const p of [a, b, prompt('finish:TA-0001'), prompt('finish:TA-0002')]) {
    assert.match(p, /git -C "R\/\S+lanes\/[ab]" commit -F/, 'the commit guard refuses a commit with a cd before it');
    assert.doesNotMatch(p, /git -C R (add|stash)/, 'nothing is staged or set aside in the main tree');
    assert.doesNotMatch(p, /stop-requested|run every check/, 'a stop is seen before the pair is made, and the full check is the lander\'s');
  }
  assert.match(prompt(PAIR_A), /`c-TA-0001`[\s\S]*`c-TA-0002`[\s\S]*write-tree[\s\S]*Run the full check once[\s\S]*read-tree/);
  assert.match(prompt('second:TA-0002'), /diff t1 c-TA-0002[\s\S]*diff c-TA-0002 m-TA-0002/);
  const typesOf = (id) => [...new Set(calls.filter((c) => c.label.endsWith(`:${id}`) && !c.label.startsWith('pair')).map((c) => c.type))];
  assert.deepEqual([typesOf('TA-0001'), typesOf('TA-0002')], [['run-browser-agent'], ['browser-agent']], 'the two never share a browser');

  const twelve = await launch(ROUND, pairs(undefined, 12));
  assert.equal(twelve.result.status, 'checkpoint');
  assert.equal(Object.keys(twelve.result.next.outcomes).length, 10, 'a pair counts as two');
});

test('an item is offered beside another on a first attempt only, and not with its own group; pairs can be off', async () => {
  const { prompt } = await launch({ ...ROUND, attempts: { 'TA-0002': 1 }, deaths: { 'TA-0003': 2 }, alone: ['TA-0004'],
    priority: [{ cause: 'c', ids: ['TA-0001', 'TA-0005'], sites: [] }] }, pairs(undefined, 6));
  assert.deepEqual(offered(prompt('pair:TA-0001')), ['TA-0006']);
  assert.match(prompt('build:TA-0002'), /attempt 2 of 2/);
  for (const id of ['TA-0002', 'TA-0003', 'TA-0004']) assert.doesNotMatch(prompt(`build:${id}`), /lanes\//);

  const none = await launch(ROUND, pairs((l) => (l.startsWith('pair:') ? { stop: false, beside: '', why: '', skipped: '' } : undefined)));
  const off = await launch({ ...ROUND, pairs: false }, pairs());
  for (const l of [none, off]) {
    assert.ok(!l.labels.some((x) => x.startsWith('land:')));
    assert.deepEqual(Object.values(l.result.next.outcomes), Array(4).fill('committed'));
  }
  assert.ok(!off.labels.some((l) => l.startsWith('pair:')));
  assert.doesNotMatch(off.prompt('preflight'), /two copies/);
  assert.equal(off.result.next.pairs, false, 'the setting is carried on');
});

test('one of a pair failing, or needing to be alone, or needing no change, does not hold up the other', async () => {
  const red = await launch(ROUND, pairs(once('build:TA-0002', { outcome: 'failed', note: 'red', skipped: '' })));
  assert.ok(red.labels.includes('land:TA-0001'), 'the other lands by itself');
  assert.match(nth(red, 'build:TA-0002', 1), /attempt 2 of 2/);
  assert.ok(red.labels.includes('pair:TA-0003'), 'the item that failed is not offered again beside the next');

  const unfixed = await launch(ROUND, pairs(once('finish:TA-0002', { outcome: 'failed', note: 'red', commit: '', outside: [{ finding: 'a leak', entry: 'NEW-1' }], urgent: ['NEW-1'], skipped: '' })));
  assert.ok(unfixed.result.steps.includes('finish TA-0002: outside the item, not queued: urgent: a leak'), 'a fault it saw is not lost with it');
  assert.ok(unfixed.labels.includes('land:TA-0001'));

  const apart = await launch(ROUND, pairs(once('build:TA-0002', { outcome: 'alone', note: 'needs a move', skipped: '' })));
  assert.match(nth(apart, 'build:TA-0002', 1), /attempt 1 of 2/, 'it costs no attempt');
  assert.doesNotMatch(nth(apart, 'build:TA-0002', 1), /lanes\//);

  const unreal = await launch(ROUND, pairs(once('build:TA-0002', { outcome: 'not-real', note: 'no such fault', skipped: '' })));
  assert.match(unreal.prompt(PAIR_A), /TA-0002 needs no change \(not-real\): no such fault[\s\S]*read-tree HEAD` when that item needs no change/);
  assert.equal(unreal.result.next.outcomes['TA-0002'], 'not-real');
  assert.ok(!unreal.labels.includes('second:TA-0002'), 'there is no change to look at');
});

test('a dead agent halts the pair and loses nothing made: the other item lands, a lander or a look is tried again', async () => {
  for (const label of ['build:TA-0002', 'review:lean:TA-0002', 'finish:TA-0002']) {
    const { result } = await launch(ROUND, pairs((l) => (l === label ? null : undefined)));
    assert.deepEqual([result.status, result.next.outcomes['TA-0001'], result.next.outcomes['TA-0002'], result.next.deaths['TA-0002']], ['halted', 'committed', undefined, 1], label);
  }

  // A result that names no commit, or leaves an item out, is a dead lander's too: the item may be on master.
  for (const bad of [null, landed(['TA-0001']), landed(['TA-0001', 'TA-0002'], {}, { items: [{ id: 'TA-0001', outcome: 'committed', commit: 'm', note: '' }, { id: 'TA-0002', outcome: 'committed', commit: '', note: '' }] })]) {
    let dying = true;
    const answer = pairs((l) => (l === PAIR_A && dying ? bad : undefined));
    let l = await launch(ROUND, answer);
    assert.deepEqual([l.result.status, l.result.next.landing.parts.map((p) => p.fixed)], ['halted', ['c-TA-0001', 'c-TA-0002']]);
    assert.deepEqual(l.result.next.deaths, {}, 'the items are not at fault');
    l = await launch(again(l.result.next), answer);
    l = await launch(again(l.result.next), answer);
    assert.match(l.result.reason, /three landers in a row/, 'which the session looks into before it launches again');
    dying = false;
    l = await launch(again(l.result.next), answer);
    assert.deepEqual(roles(l.labels).slice(0, 4), [PAIR_A, 'second:TA-0001', 'second:TA-0002', 'pair:TA-0003'], 'nothing is built twice');
  }

  for (const dead of ['TA-0001', 'TA-0002']) {
    let dying = true;
    const answer = pairs((l) => (l === `second:${dead}` && dying ? null : undefined));
    const halted = await launch(ROUND, answer);
    assert.equal(halted.result.status, 'halted');
    dying = false;
    const resumed = await launch(again(halted.result.next), answer);
    assert.deepEqual(roles(resumed.labels).slice(0, 2), [`second:${dead}`, 'pair:TA-0003'], 'its entry is gone from the list, and it is still looked at');
    assert.deepEqual([resumed.result.next.outcomes['TA-0001'], resumed.result.next.outcomes['TA-0002']], ['committed', 'committed']);
  }
});

test('a failed look undoes that item alone; a conflict is worked alone; an urgent draft is worked next under the id it got', async () => {
  const fail = once('second:TA-0001', { pass: false, mustFix: [{ file: 'A.cs', finding: 'still broken', evidence: 'e' }], outside: [], skipped: '' });
  const undone = await launch(ROUND, pairs((l, { add }) => { if (l === 'revert:TA-0001') add('TA-0001'); return fail(l); }));
  assert.deepEqual(undone.labels.filter((l) => l.startsWith('revert:')), ['revert:TA-0001']);
  assert.equal(undone.result.next.outcomes['TA-0002'], 'committed');
  assert.match(nth(undone, 'build:TA-0001', 1), /attempt 2 of 2[\s\S]*still broken/);

  const reviewed = { findings: [{ severity: 'should-fix', file: 'A.cs', finding: 'a stale comment', evidence: 'e' }], skipped: '' };
  for (const outcome of ['conflict', 'failed']) {
    let first = true;
    const l = await launch(ROUND, pairs((x, { remove }) => {
      if (x === 'review:lean:TA-0002') return reviewed;
      if (x !== PAIR_A || !first) return undefined;
      first = false;
      remove('TA-0001');
      return landed(['TA-0001', 'TA-0002'], { 'TA-0002': outcome });
    }));
    assert.match(nth(l, 'build:TA-0002', 1), new RegExp(`attempt ${outcome === 'conflict' ? 1 : 2} of 2[\\s\\S]*a stale comment`), 'it starts from what its reviewers found');
    assert.doesNotMatch(nth(l, 'build:TA-0002', 1), /lanes\//);
    assert.equal(/cherry-pick --no-commit c-TA-0002\b/.test(nth(l, 'build:TA-0002', 1)), outcome === 'conflict', 'a conflict leaves out finished work, which the next builder takes up; a failed change is built afresh');
  }

  // The finished commit is the next builder's to bring in: its finisher has it in the tree, and a failed look ends its use.
  let landings = 0;
  const again = await launch(ROUND, pairs((x, { remove, add }) => {
    if (x === PAIR_A && !landings++) { remove('TA-0001'); return landed(['TA-0001', 'TA-0002'], { 'TA-0002': 'conflict' }); }
    if (x === 'revert:TA-0002') add('TA-0002');
    return x === 'second:TA-0002' ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'still broken', evidence: 'e' }], outside: [], skipped: '' } : undefined;
  }));
  assert.match(nth(again, 'build:TA-0002', 1), /cherry-pick --no-commit/);
  assert.doesNotMatch(nth(again, 'finish:TA-0002', 1), /cherry-pick --no-commit/);
  assert.match(nth(again, 'build:TA-0002', 2), /attempt 2 of 2[\s\S]*still broken/);
  assert.doesNotMatch(nth(again, 'build:TA-0002', 2), /cherry-pick --no-commit/, 'the commit its look failed is not taken up again');

  const urgent = await launch(ROUND, pairs((l, { remove, add }) => {
    if (l === 'finish:TA-0002') return { outcome: 'committed', note: '', commit: 'c2', outside: [{ finding: 'it leaks', entry: 'NEW-1' }, { finding: 'lost', entry: 'NEW-2' }], urgent: ['NEW-1'], skipped: '' };
    if (l !== PAIR_A) return undefined;
    remove('TA-0001', 'TA-0002');
    add('TA-0009');
    return landed(['TA-0001', 'TA-0002'], {}, { added: [{ item: 'TA-0002', draft: 'NEW-1', id: 'TA-0009' }], outside: [{ finding: 'a test failed at random', entry: '' }], note: 'a stray file, set aside' });
  }));
  assert.equal(roles(urgent.labels)[6], 'pair:TA-0009', 'the urgent bug is next');
  assert.ok(urgent.result.steps.includes('finish TA-0002: outside the item, not queued: lost'), 'a draft that got no entry is flagged');
  assert.ok(urgent.result.steps.includes('finish TA-0001: outside the item, not queued: a test failed at random'), "so is a fault the lander saw");
  assert.ok(urgent.result.steps.includes('land: a stray file, set aside'));
});

test('each of a pair is sent to look at what the other copy has changed', async () => {
  const l = await launch(ROUND, pairs(() => undefined));
  for (const [id, other] of [['TA-0001', 'b'], ['TA-0002', 'a']])
    for (const role of ['build', 'finish']) assert.match(l.prompt(`${role}:${id}`), new RegExp(`git -C \\S+lanes/${other} diff --name-only master`), `${role}:${id}`);
  assert.doesNotMatch((await launch({ ...ROUND, pairs: false }, pairs(() => undefined))).prompt('build:TA-0001'), /diff --name-only master/);
});

test('a fault a second look saw with no entry is flagged in the steps, one with an entry is not', async () => {
  const outside = [{ finding: 'a stale message', entry: '' }, { finding: 'known', entry: 'TA-0007' }, { finding: 'near', entry: 'none (TA-0007 is the nearest)' }];
  const l = await launch(ROUND, pairs((x) => x === 'second:TA-0001' ? { pass: true, mustFix: [], outside, skipped: '' } : undefined));
  assert.deepEqual(l.result.steps.filter((x) => /not queued/.test(x)), ['finish TA-0001: outside the item, not queued: a stale message | near']);
});

test('the pairing sees a stop request, and a dead pairing halts', async () => {
  const stopped = await launch(ROUND, pairs((l) => (l.startsWith('pair:') ? { stop: true, beside: '', why: '', skipped: '' } : undefined)));
  assert.deepEqual([stopped.result.status, stopped.labels.some((l) => l.startsWith('build:'))], ['stopped', false]);
  const dead = await launch(ROUND, pairs((l) => (l.startsWith('pair:') ? null : undefined)));
  assert.equal(dead.result.reason, 'dead agent: the pairing');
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
    ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'the fix left the title empty', evidence: 'e' }], outside: [], skipped: '' }
    : reviewed(label));
  const retried = await launch({ queue, base: 'h0' }, failsOnce);
  assert.deepEqual(ofItem(retried.labels),
    ['build:C1R1-01', ...reviews, 'finish:C1R1-01', 'second:C1R1-01', 'mend:C1R1-01', 'revert:C1R1-01', 'build:C1R1-01', ...reviews, 'finish:C1R1-01', 'second:C1R1-01']);
  assert.match(retried.prompt('revert:C1R1-01'), /c1[\s\S]*the fix left the title empty/);
  const rebuild = retried.calls.filter((c) => c.label === 'build:C1R1-01')[1].prompt;
  assert.match(rebuild, /none of the earlier change is in it[\s\S]*the page lost its title[\s\S]*the fix left the title empty/);
  assert.equal(retried.result.next.outcomes['C1R1-01'], 'committed');
  assert.equal(retried.result.next.pending['C1R1-01'], undefined);

  const neverPasses = await launch({ queue, base: 'h0' }, (l) => (l.startsWith('second:')
    ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'still broken', evidence: 'e' }], outside: [], skipped: '' }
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

  // An item whose second look always dies is given up in the same way, never halted on for ever.
  let args = { queue, base: 'h0' }, looks = 0, l;
  do { l = await launch(args, (x) => (x.startsWith('second:C1R1') ? (looks++, null) : healthy(x))); args = { ...l.result.next }; } while (l.result.status === 'halted');
  assert.equal(looks, 3);
  assert.deepEqual([l.result.next.outcomes['C1R1-01'], l.result.next.pending], ['blocked', {}]);
  assert.match(l.result.accounted[0].note, /c1 stays on master with no second look/);
  args = { queue, base: 'h0' };
  do { l = await launch(args, (x) => (x.startsWith('revert:') ? null : x.startsWith('second:C1R1') ? { pass: false, mustFix: [{ file: 'A.cs', finding: 'it drops a line', evidence: 'e' }], outside: [], skipped: '' } : healthy(x))); args = { ...l.result.next }; } while (l.result.status === 'halted');
  assert.ok(l.result.steps.includes('finish C1R1-01: outside the item, not queued: it drops a line'), 'a known fault left on master is not forgotten');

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
  const closing = await launchPass({ phase: 'consolidate-2', round: 3 }, healthy);
  assert.ok(closing.labels.includes('use:consolidate-2'), 'the last consolidation still ends with a use pass');
  assert.ok(closing.labels.includes('visit:keyboard'), 'by the keyboard too');

  const bare = await workflow(async () => assert.fail('no agent starts without args'), async () => [], () => {}, undefined);
  assert.equal(bare.status, 'refused');
});
