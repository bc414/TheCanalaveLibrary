// Every check a commit needs but the plugin's list check, in one command, from the repo root:
//   node scripts/check.mjs           the full check, unless the code already passed one
//   node scripts/check.mjs --full    the full check whatever passed before
// A full check is the build, the test tiers and the three code gates. The doc-hygiene gate and the scripts'
// tests take seconds and run every time; on code a full check already passed, nothing else does. The record of
// the last pass is .claude/run/check-passed.json, gitignored.
import { execFileSync, spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

/** What no build, test tier or code gate reads: a path matching this is not code. The scripts' tests, which run every
 *  time, are what checks the hooks and the run's workflow. */
export const notCode = /\.md$|^workplan\/(next-id|order)$|^\.claude\/|^scripts\/tcl-run\.test\.mjs$/;

/** A hash of `sdk` and of every other file git tracks or would track, as it is on disk; a deleted one hashes apart. */
export function codeHash(root, sdk) {
  const listed = execFileSync('git', ['-C', root, 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], {
    encoding: 'utf8',
  });
  const hash = createHash('sha256').update(sdk);
  for (const path of [...new Set(listed.split('\0'))].sort()) {
    if (path === '' || notCode.test(path)) continue;
    hash.update(`\0${path}\0`);
    hash.update(existsSync(join(root, path)) ? readFileSync(join(root, path)) : '\0deleted');
  }
  return hash.digest('hex');
}

const recordOf = (root) => join(root, '.claude', 'run', 'check-passed.json');

/** When a full check last passed on `code`, or undefined if the last one to pass was on other code. */
export function passedAt(root, code) {
  try {
    const record = JSON.parse(readFileSync(recordOf(root), 'utf8'));
    return record.code === code ? record.at : undefined;
  } catch {
    return undefined;
  }
}

function recordPass(root, code, at) {
  mkdirSync(dirname(recordOf(root)), { recursive: true });
  writeFileSync(recordOf(root), JSON.stringify({ code, at }));
}

function run(label, command, args, root) {
  console.log(`\n== ${label}`);
  const result = spawnSync(command, args, { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) {
    console.error(`\ncheck failed: ${label}`);
    process.exit(result.status ?? 1);
  }
}

const gate = (name) => ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', `scripts/${name}.ps1`];

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const root = join(dirname(fileURLToPath(import.meta.url)), '..');
  const sdk = execFileSync('dotnet', ['--version'], { cwd: root, encoding: 'utf8' }).trim();
  const before = codeHash(root, sdk);
  const passed = !process.argv.includes('--full') && passedAt(root, before);

  run('doc-hygiene gate', 'powershell', gate('check-doc-hygiene'), root);
  run('hooks, check and run-workflow tests', 'node', ['--test', '.claude/hooks/commit-guard.test.mjs', 'scripts/check.test.mjs', 'scripts/tcl-run.test.mjs'], root);
  if (passed) {
    console.log(`\ncheck passed: this code passed a full check at ${passed}; only the doc-hygiene gate and the scripts' tests ran (--full runs all)`);
    process.exit(0);
  }
  run('build', 'dotnet', ['build', 'TheCanalaveLibrary.sln', '-v', 'q'], root);
  run('tests (the Integration and Smoke tiers need Docker running, the Smoke tier Google Chrome)', 'dotnet', ['test', 'TheCanalaveLibrary.sln', '--no-build'], root);
  for (const name of ['check-design-tokens', 'check-a11y', 'check-render-modes']) run(`${name} gate`, 'powershell', gate(name), root);

  // Only code unchanged from the start of the run to its end is the code that passed.
  if (codeHash(root, sdk) === before) recordPass(root, before, new Date().toISOString());
  console.log('\ncheck passed');
}
