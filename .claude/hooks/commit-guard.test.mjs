// Tests for commit-guard.mjs; the command that runs them is in CLAUDE.md ("Checks").
// The transcript records mirror shapes seen in a real Claude Code transcript on 2026-10-12.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { brianQuotes, brianTexts, idRanges, parseCommit, typedQuotes, unmatchedQuotes } from './commit-guard.mjs';

const line = (o) => JSON.stringify(o);
const DENIAL = "The user doesn't want to proceed with this tool use";
const REASON = 'The user provided the following reason for the rejection:';
const transcript = [
  // His prompt, with the IDE notice and a system reminder the harness put into the same record.
  line({ type: 'user', origin: { kind: 'human' }, message: { role: 'user', content: [
    { type: 'text', text: '<ide_opened_file>The user opened CLAUDE.md</ide_opened_file>' },
    { type: 'text', text: '<system-reminder>Old data is fine</system-reminder>' },
    { type: 'text', text: 'Keep it "lean" and small.\nNo old stuff.' },
  ] } }),
  // His text with markup in it, and a harness tag left unclosed.
  line({ type: 'user', origin: { kind: 'human' }, message: { role: 'user', content: [
    { type: 'text', text: 'I do <em>not</em> approve unacceptable plans' },
    { type: 'text', text: '<system-reminder>SHIP IT unclosed' },
  ] } }),
  // His mid-turn message.
  line({ type: 'attachment', attachment: { type: 'queued_command', origin: { kind: 'human' },
    prompt: [{ type: 'text', text: 'Old data IS suspect.' }] } }),
  // Not his: a queued task notification, a subagent report, Claude, an interrupt marker.
  line({ type: 'attachment', attachment: { type: 'queued_command', commandMode: 'task-notification',
    origin: { kind: 'task-notification' }, prompt: 'Agent finished early' } }),
  line({ type: 'user', isMeta: true, origin: { kind: 'peer' }, message: { role: 'user', content: 'Subagent says ship it' } }),
  line({ type: 'assistant', message: { role: 'assistant', content: [{ type: 'text', text: 'I recommend option A' }] } }),
  line({ type: 'user', message: { role: 'user', content: [{ type: 'text', text: '[Request interrupted by user]' }] } }),
  // An AskUserQuestion exchange: a picked label, a typed single-choice answer, and a multi-select
  // answer mixing picks (one holding ", ") with his own text.
  line({ type: 'assistant', message: { role: 'assistant', content: [{ type: 'tool_use', id: 'ask1', name: 'AskUserQuestion' }] } }),
  line({ type: 'user', message: { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'ask1', content: 'Answered' }] },
    toolUseResult: { questions: [
      { question: 'Which?', multiSelect: false, options: [{ label: 'A: keep it' }, { label: 'B: cut it' }] },
      { question: 'Why?', multiSelect: false, options: [{ label: 'A: keep it' }] },
      { question: 'What else?', multiSelect: true, options: [{ label: 'Plans, verdicts' }, { label: 'Notes' }] },
    ], answers: { 'Which?': 'A: keep it', 'Why?': "I can't see the options. Use plain text",
      'What else?': 'Plans, verdicts, my own note, Notes' } } }),
  // A rejection he gave a reason for (text as Claude Code 2.1.259 writes it).
  line({ type: 'user', toolDenialKind: 'permission-rule', message: { role: 'user', content: [{ type: 'tool_result',
    tool_use_id: 'x1', is_error: true, content: `${DENIAL}. The tool use was rejected. ${REASON}  Only the canon tracks.` }] } }),
  // Not his: tool output quoting the rejection text, a question-shaped result of another tool, a hook's denial.
  line({ type: 'assistant', message: { role: 'assistant', content: [{ type: 'tool_use', id: 'bash1', name: 'Bash' }] } }),
  line({ type: 'user', message: { role: 'user', content: [{ type: 'tool_result', tool_use_id: 'bash1',
    content: `${DENIAL}. ${REASON}  ship it now` }] },
    toolUseResult: { questions: [{ question: 'Q', options: [] }], answers: { Q: 'approve everything' } } }),
  line({ type: 'user', toolDenialKind: 'permission-rule', message: { role: 'user', content: [{ type: 'tool_result',
    tool_use_id: 'bash2', is_error: true, content: 'PreToolUse:Bash hook error: approve the hook' }] } }),
  '{"type":"user","origin":{"kind":"hu', // torn last line of a live transcript
].join('\n');

test('only his typing counts, told by record structure; injected tags split it and stray tags drop it', () => {
  assert.deepEqual(brianTexts(transcript), ["Keep it 'lean' and small. No old stuff.", 'I do',
    'approve unacceptable plans', 'Old data IS suspect.', "I can't see the options. Use plain text", 'my own note',
    'Only the canon tracks.']);
});

test('his words pass, wrapped across lines and with his double quotes as single ones', () => {
  const msg = "Change.\n\nBrian, 2026-10-12: \"Keep it 'lean' and\nsmall.\"\nBrian, 2026-10-12: \"Old data IS suspect.\"\n" +
    'Brian, 2026-10-12: "my own note"\nBrian, 2026-10-12: "Only the canon tracks."\n' +
    "Brian, 2026-10-12: \"I can't see the options.\"\n";
  assert.deepEqual(unmatchedQuotes(msg, transcript), []);
});

test('known-bad: quotes of anything but his typing are caught', () => {
  for (const q of ['Old data is fine', 'Subagent says ship it', 'I recommend option A', 'Agent finished early',
    'Request interrupted by user', 'Keep it lean', 'I do approve', 'acceptable plans', 'SHIP IT', 'A: keep it',
    'Plans, verdicts', 'Which?', 'ship it now', 'approve everything', 'approve the hook']) {
    assert.deepEqual(unmatchedQuotes(`Brian, 2026-10-12: "${q}"`, transcript), [q], q);
  }
});

test('known-bad: every way of quoting near his name is checked', () => {
  for (const msg of ['"Subagent says ship it" Brian said.', 'Brian asked for "a hook on every commit".',
    "Brian, 2026-10-12: 'Subagent says ship it'", 'Adds X (Brian, 2026-10-12: \u201ESubagent says ship it\u201C).']) {
    assert.equal(unmatchedQuotes(msg, transcript).length, 1, msg);
  }
  assert.equal(brianQuotes('Brian, 2026-10-12: "Keep it\n\nPlan: ship it today."').unbalanced, true);
});

test('text away from his name, in backticks or with apostrophes is not a quote', () => {
  for (const msg of ['Uses the "lean" path.\n\nBrian, 2026-10-12: chose A.\n\nRisk: "anything"\n',
    "Brian's ruling in 754f8d1: the `lean` rule stays.", "Brian's call, and Claude's default."]) {
    assert.deepEqual(brianQuotes(msg), { quotes: [], unbalanced: false }, msg);
  }
});

test('parseCommit: a commit is found anywhere and must be the whole command', () => {
  for (const c of ['git status && git log', 'git log --grep commit', 'git commit-tree HEAD^{tree}', 'ls .git']) {
    assert.equal(parseCommit(c), null, c);
  }
  // Each of these could change the message after the check, check the wrong file, or hide the commit.
  for (const c of ['cd /c/x && git commit -F C:/m.txt', 'printf x > C:/m.txt && git commit -F C:/m.txt',
    "cat > C:/m.txt <<'EOF'\nx\nEOF\ngit commit -F C:/m.txt", "# don't amend\ngit commit -F C:/m.txt && echo 'ok'",
    'git add -A; if ($?) { git commit -F C:/m.txt }', 'git commit -F C:/a.txt && git commit -m b',
    'grep "git commit" notes.txt']) {
    assert.deepEqual(parseCommit(c), { own: false }, c);
  }
  const ok = (file, all = false) => ({ own: true, file, unchecked: [], all });
  assert.deepEqual(parseCommit('git commit -F "C:\\Users\\a b\\msg.txt"'), ok('C:\\Users\\a b\\msg.txt'));
  assert.deepEqual(parseCommit('git -C "my repo" commit -qaFC:/m.txt'), ok('C:/m.txt', true));
  assert.deepEqual(parseCommit('git commit --all -F C:/m.txt'), ok('C:/m.txt', true));
  assert.deepEqual(parseCommit(' git --no-pager commit --file=/c/tmp/m.txt '), ok('/c/tmp/m.txt'));
  assert.deepEqual(parseCommit('git.exe commit --amend --no-edit'), ok(null));
  for (const [c, opt] of [['git commit -m x', '-m'], ['git commit -am x', '-m'], ['git commit -e -F C:/m.txt', '-e'],
    ['git commit -F C:/m.txt --trailer "Brian: x"', '--trailer'], ['git commit -c HEAD', '-c']]) {
    assert.deepEqual(parseCommit(c).unchecked, [opt], c);
  }
});

test('typedQuotes: new typed-form quotes on added lines, not moved ones, not other quotes', () => {
  const diff = [
    'diff --git a/.claude/rules/cross-cutting/a.md b/.claude/rules/cross-cutting/a.md',
    '--- a/.claude/rules/cross-cutting/a.md', '+++ b/.claude/rules/cross-cutting/a.md',
    '@@ -3,2 +3,3 @@',
    '-- Old rule (Brian, 2026-10-12: "Old data IS suspect.").',
    '+- Old rule, converted (typed 2026-10-12: "Old data IS',
    '+  suspect.").',
    '+- New rule (typed 2026-10-21: "ship it now"). Not a quote: "in backticks" (chosen 2026-10-21)',
    '@@ -9,0 +11,1 @@',
    '+- Another (typed 2026-10-21: "Only the canon tracks.").',
    'diff --git a/workplan/WU-0001.md b/workplan/WU-0001.md',
    '@@ -5,1 +5,1 @@',
    '-- An entry (typed)',
    '+- An entry, reworded (typed)',
    '+- A unit entry quoting (typed 2026-10-21: "approve everything")',
  ].join('\n');
  assert.deepEqual(typedQuotes(diff), ['ship it now', 'Only the canon tracks.', 'approve everything']);
  assert.deepEqual(typedQuotes(''), []);
  // A line moved far lands in a hunk apart from its removal and is still no new quote; a changed one still is.
  const moved = [
    '@@ -4,1 +3,0 @@',
    '-- A claim (typed 2026-11-20: "Park that as a claim for later.")',
    '@@ -40,0 +39,2 @@',
    '+- A claim (typed 2026-11-20: "Park that as a claim for later.")',
    '+- Another (typed 2026-11-20: "Park that as a claim for now.")',
  ].join('\n');
  assert.deepEqual(typedQuotes(moved), ['Park that as a claim for now.']);
});

test('known-bad: a range of ids is caught; ids in full, neighbours and other kinds pass', () => {
  assert.deepEqual(idRanges('DF-0001 to DF-0009 added'), ['DF-0001 to DF-0009']);
  assert.deepEqual(idRanges('DF-0001..DF-0011, TO-0003-0005 and WU-0002–WU-0004'),
    ['DF-0001..DF-0011', 'TO-0003-0005', 'WU-0002–WU-0004']);
  assert.deepEqual(idRanges('DF-0010 and DF-0011; WU-0001 to WU-0002; DF-0001 to DF-0003, DF-0002'), []);
  assert.deepEqual(idRanges('parked from WU-0001 to DF-0015'), []);
});

test('the hook blocks with exit 2 and passes with exit 0', (t) => {
  const dir = mkdtempSync(join(tmpdir(), 'commit-guard-'));
  t.after(() => rmSync(dir, { recursive: true, force: true, maxRetries: 10 }));
  const transcriptPath = join(dir, 'session.jsonl');
  const msgPath = join(dir, 'msg.txt');
  writeFileSync(transcriptPath, transcript);
  const git = (...args) => {
    const r = spawnSync('git', ['-C', dir, '-c', 'user.name=t', '-c', 'user.email=t@t', ...args], { encoding: 'utf8' });
    assert.equal(r.status, 0, r.stderr);
  };
  git('init', '-q');
  mkdirSync(join(dir, '.claude', 'rules'), { recursive: true });
  const rule = join(dir, '.claude', 'rules', 'a.md');
  const stage = (text) => { writeFileSync(rule, text); git('add', '-A'); };
  const hook = (stdin) => spawnSync(process.execPath, [fileURLToPath(new URL('./commit-guard.mjs', import.meta.url))],
    { input: stdin, encoding: 'utf8' });
  const run = (command, message = 'No quotes.\n') => {
    writeFileSync(msgPath, message);
    return hook(JSON.stringify({ cwd: dir, transcript_path: transcriptPath, tool_name: 'Bash', tool_input: { command } }));
  };
  const commit = `git commit -F "${msgPath}"`;
  assert.equal(run('npm test').status, 0);
  assert.equal(run(commit).status, 0);
  assert.equal(run(commit, 'Brian, 2026-10-12: "Old data IS suspect."\n').status, 0);
  for (const [command, message] of [['git commit -m "x"'], ['git commit -F msg.txt'], [`${commit} && git commit -m y`],
    [commit, 'Brian, 2026-10-12: "Keep it\n\nRisk: none."\n'], [commit, 'Adds DF-0001 to DF-0009.\n']]) {
    assert.equal(run(command, message).status, 2, command);
  }
  const bad = run(commit, 'Brian, 2026-10-12: "Subagent says ship it"\n');
  assert.equal(bad.status, 2);
  assert.match(bad.stderr, /Subagent says ship it/);
  // Staged rule files: his typed words pass, a rewrap of a committed quote passes, anything else blocks.
  stage('- A rule (typed 2026-10-12: "Old data IS suspect.").\n');
  assert.equal(run(commit).status, 0);
  git('commit', '-q', '-m', 'init');
  stage('- A rule, rewrapped (typed 2026-10-12: "Old data IS\n  suspect.").\n');
  assert.equal(run(commit).status, 0);
  stage('- A rule (typed 2026-10-12: "Old data IS suspect.").\n- Another (typed 2026-10-12: "Subagent says ship it").\n');
  const badFile = run(commit);
  assert.equal(badFile.status, 2);
  assert.match(badFile.stderr, /staged rule or unit files[\s\S]*Subagent says ship it/);
  assert.equal(run(`git -C "${dir}" commit -F "${msgPath}"`).status, 2); // the repo named by -C
  git('reset', '-q', '--hard'); // unstaged edits commit with -a, so they are checked then
  writeFileSync(rule, '- Another (typed 2026-10-12: "Subagent says ship it").\n');
  assert.equal(run(commit).status, 0);
  assert.equal(run(`git commit -aF "${msgPath}"`).status, 2);
  assert.equal(hook('{"tool_input":{"command":"git commit -F msg.txt"').status, 2); // a crash on a commit blocks
  assert.equal(hook('{"tool_input":{"command":"ls"').status, 0);
});
