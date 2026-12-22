// What scripts/check.mjs counts as the code, and when it remembers a pass.
import { execFileSync } from 'node:child_process';
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { codeHash, notCode, passedAt } from './check.mjs';

test('Markdown, the workplan bookkeeping and the agents\' own files are not code; every other kind is', () => {
  for (const p of ['CLAUDE.md', 'workplan/WU-0002.md', '.claude/rules/cross-cutting/product.md', 'workplan/order', 'workplan/next-id', '.claude/workflows/tcl-run.js', '.claude/settings.json', 'scripts/tcl-run.test.mjs'])
    assert.ok(notCode.test(p), p);
  for (const p of ['scripts/check.mjs', 'TheCanalaveLibrary.Server/Program.cs', 'X/Page.razor', 'scripts/check.test.mjs', 'scripts/check-a11y.ps1', 'workplan/notes.txt'])
    assert.ok(!notCode.test(p), p);
});

test('the hash follows code and the SDK, not docs, and a pass is remembered only for its own code', () => {
  const root = mkdtempSync(join(tmpdir(), 'check-test-'));
  try {
    execFileSync('git', ['init', '-q'], { cwd: root });
    writeFileSync(join(root, 'A.cs'), 'class A {}');
    writeFileSync(join(root, 'notes.md'), 'one');
    const first = codeHash(root, '10.0.400');

    writeFileSync(join(root, 'notes.md'), 'two');
    assert.equal(codeHash(root, '10.0.400'), first, 'a doc edit is not a code change');
    assert.notEqual(codeHash(root, '10.0.401'), first, 'another SDK is another code');

    writeFileSync(join(root, 'A.cs'), 'class A { }');
    const second = codeHash(root, '10.0.400');
    assert.notEqual(second, first, 'a code edit is a code change');

    mkdirSync(join(root, '.claude', 'run'), { recursive: true });
    writeFileSync(join(root, '.claude', 'run', 'check-passed.json'), JSON.stringify({ code: first, at: 't1' }));
    assert.equal(passedAt(root, first), 't1');
    assert.equal(passedAt(root, second), undefined);
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
});
