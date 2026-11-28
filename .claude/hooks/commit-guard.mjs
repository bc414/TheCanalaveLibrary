// PreToolUse hook (Bash, PowerShell): guards Claude's git commits. A commit runs as its own
// command and takes its whole message from a file; every quote near Brian's name in it, and every
// new `(typed YYYY-MM-DD: "...")` quote in the staged lines of rule files and unit files, must be
// text Brian typed in the session making the commit. Why: commit messages and rule lines are the
// decision record, and a misquote reads as his ruling (CLAUDE.md, "Git"). It also refuses a range
// of ids, which `git log --grep` cannot find inside (incident 2026-10-23, in StoryPlanner 3: its
// WU-0001's build and done commits named their defaults as ranges, and `git log --grep DF-0007` found nothing).
import { spawnSync } from 'node:child_process';
import { existsSync, readFileSync, realpathSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const normalize = (s) =>
  s.replace(/[\u201C\u201D\u201E]/g, '"').replace(/[\u2018\u2019]/g, "'").replace(/\s+/g, ' ').trim();

const DENIAL = "The user doesn't want to proceed with this tool use";
const REASON = 'The user provided the following reason for the rejection:';

// What Brian typed in a transcript, recognized by the record's structure, never by its text:
// records the harness marks as human (his prompts and mid-turn messages), the reason he typed
// when rejecting a tool call, and his own text in an AskUserQuestion answer. Tagged blocks the
// harness puts inside his text (IDE notices, system reminders) split it rather than join it, and
// a piece with a stray tag left in it is dropped: when in doubt, text is not his.
export function brianTexts(jsonl) {
  const texts = [];
  const add = (text) => {
    for (const piece of text.replace(/<([A-Za-z][\w-]*)\b[^>]*>[\s\S]*?<\/\1>/g, '\0').split('\0')) {
      if (/<\/?[A-Za-z][\w-]*[\s>/]/.test(piece)) continue;
      const t = normalize(piece);
      if (t) texts.push(t.replace(/"/g, "'")); // his double quotes appear as single ones
    }
  };
  const addContent = (content) => (typeof content === 'string' ? [content]
    : Array.isArray(content) ? content.filter((p) => p?.type === 'text').map((p) => p.text ?? '') : []).forEach(add);
  const toolNames = new Map(); // tool_use id -> tool name
  for (const line of jsonl.split('\n')) {
    let r;
    try { r = JSON.parse(line); } catch { continue; } // blank, or the torn last line of a live file
    if (r?.type === 'assistant') {
      for (const p of r.message?.content ?? []) if (p?.type === 'tool_use') toolNames.set(p.id, p.name);
    } else if (r?.type === 'user' && r.origin?.kind === 'human' && !r.isMeta && !r.isCompactSummary) {
      addContent(r.message?.content);
    } else if (r?.type === 'attachment' && r.attachment?.type === 'queued_command' &&
               r.attachment.origin?.kind === 'human') {
      addContent(r.attachment.prompt);
    } else if (r?.type === 'user' && Array.isArray(r.message?.content)) {
      for (const p of r.message.content) {
        if (p?.type !== 'tool_result') continue;
        // The harness marks a rejection (toolDenialKind) and puts his reason after a fixed marker;
        // a tool's output that merely contains the marker carries no such mark.
        if (r.toolDenialKind && typeof p.content === 'string' && p.content.startsWith(DENIAL)) {
          const at = p.content.indexOf(REASON);
          if (at >= 0) add(p.content.slice(at + REASON.length));
        }
        if (toolNames.get(p.tool_use_id) === 'AskUserQuestion') typedAnswers(r.toolUseResult).forEach(add);
      }
    }
  }
  return texts;
}

// His own text in an AskUserQuestion result. An offered label he picked is Claude's wording.
// Labels match exactly, so a single-choice answer that is not a label is all his; a multi-select
// answer joins his picks and any text of his with ", ", and only the text left once picks are
// taken out counts.
function typedAnswers(result) {
  if (!Array.isArray(result?.questions) || typeof result.answers !== 'object') return [];
  const typed = [];
  for (const q of result.questions) {
    const answer = result.answers?.[q?.question];
    if (typeof answer !== 'string') continue;
    const labels = (q.options ?? []).map((o) => o?.label).filter(Boolean);
    if (!q.multiSelect) { if (!labels.includes(answer)) typed.push(answer); continue; }
    const pieces = answer.split(', '); // labels may themselves hold ", "
    let run = [];
    for (let i = 0; i < pieces.length;) {
      let j = pieces.length;
      while (j > i && !labels.includes(pieces.slice(i, j).join(', '))) j--;
      if (j > i) { if (run.length) typed.push(run.join(', ')); run = []; i = j; } else run.push(pieces[i++]);
    }
    if (run.length) typed.push(run.join(', '));
  }
  return typed;
}

// The quotes near Brian's name: a passage starts at any line naming him and runs to a blank line
// or the next section label ("Risk:", ...). Double-quoted spans count, and single-quoted ones
// outside them. `unbalanced` flags a passage whose double quotes do not pair up.
export function brianQuotes(message) {
  const passages = [];
  let passage = null;
  for (const line of message.split(/\r?\n/)) {
    if (/\bBrian\b/.test(line)) passages.push((passage = [line]));
    else if (!line.trim() || /^[A-Z][\w-]*:/.test(line)) passage = null;
    else if (passage) passage.push(line);
  }
  const quotes = [];
  let unbalanced = false;
  for (const p of passages.map((lines) => normalize(lines.join(' ')))) {
    if ((p.match(/"/g) ?? []).length % 2) unbalanced = true;
    for (const m of p.matchAll(/"([^"]+)"/g)) quotes.push(m[1].trim());
    for (const m of p.replace(/"[^"]*"/g, ' ').matchAll(/(?<!\w)'([^']+?)'(?!\w)/g)) quotes.push(m[1].trim());
  }
  return { quotes, unbalanced };
}

// True when q occurs in t without starting or ending inside a word ("acceptable" is not in
// "unacceptable").
const occursIn = (t, q) => {
  for (let i = t.indexOf(q); i >= 0; i = t.indexOf(q, i + 1)) {
    const cutStart = /\w/.test(q[0]) && /\w/.test(t[i - 1] ?? '');
    const cutEnd = /\w/.test(q.at(-1)) && /\w/.test(t[i + q.length] ?? '');
    if (!cutStart && !cutEnd) return true;
  }
  return false;
};

// The ranges of ids in a message: two ids of one kind joined by to, through, .. or a dash, with an
// id between them that the message does not name elsewhere.
export function idRanges(message) {
  const named = new Set(message.match(/\b(?:DF|TA|TO|WU)-\d{4}\b/g) ?? []);
  const ranges = [];
  for (const m of message.matchAll(/\b(DF|TA|TO|WU)-(\d{4})\s*(?:to|through|\.\.|-|–|—)\s*(?:(DF|TA|TO|WU)-)?(\d{4})\b/g)) {
    const [whole, kind, from, other, to] = m;
    if (other && other !== kind) continue;
    for (let n = Number(from) + 1; n < Number(to); n++) {
      if (!named.has(`${kind}-${String(n).padStart(4, '0')}`)) { ranges.push(whole); break; }
    }
  }
  return ranges;
}

export const unmatchedQuotes = (message, jsonl) => {
  const texts = brianTexts(jsonl);
  return brianQuotes(message).quotes.filter((q) => !texts.some((t) => occursIn(t, q)));
};

// The quotes in the typed form on the added lines of a diff, hunk by hunk, minus any quote the same
// diff also removes, in any hunk: a moved or rewrapped line is not a new quote, and a line moved far
// lands in a hunk apart from its removal (incident 2026-11-27, in StoryPlanner 3: Parked entries moved
// between groups of its WU-0010 were refused). A wrapped quote whose other line is unchanged has no closing mark among the
// added lines and is skipped; it was checked when added.
export function typedQuotes(diff) {
  const hunks = diff
    .split(/^@@.*$/m)
    .slice(1)
    .map((hunk) => {
      const added = [];
      const removed = [];
      for (const line of hunk.split(/\r?\n/)) {
        if (line[0] === '+') added.push(line.slice(1));
        else if (line[0] === '-') removed.push(line.slice(1));
      }
      return { added, removed };
    });
  const old = new Set(
    hunks.flatMap((h) => [...normalize(h.removed.join(' ')).matchAll(/"([^"]+)"/g)].map((m) => m[1].trim())),
  );
  return hunks.flatMap((h) =>
    [...normalize(h.added.join(' ')).matchAll(/\(typed \d{4}-\d{2}-\d{2}: "([^"]+)"/g)]
      .map((m) => m[1].trim())
      .filter((q) => !old.has(q)),
  );
}

// The staged diff of the rule files and unit files, from the repo the commit runs in (`-C <dir>`,
// else the session's cwd). With -a, the unstaged changes commit too, so the diff is against HEAD.
export function stagedDiff(command, cwd, all) {
  const c = command.match(/(?<![\w.-])git(?:\.exe)?\s+(?:-\S+\s+)*?-C\s+(?:"([^"]*)"|'([^']*)'|(\S+))/);
  const dir = c ? (c[1] ?? c[2] ?? c[3]) : cwd;
  const args = ['-C', dir, 'diff', all ? 'HEAD' : '--cached', '-U0', '--no-color', '--', '.claude/rules', 'workplan'];
  const r = spawnSync('git', args, { encoding: 'utf8' });
  if (r.status !== 0) throw new Error(`git diff failed: ${r.stderr}`);
  return r.stdout;
}

// The commit in a shell command. The raw text is searched, so a commit is never hidden by quoting
// or comments; it must then be the whole command, so nothing in the same command can rewrite the
// message file after this check. A quoted mention such as grep "git commit" is blocked too.
// shortcut: `& "git" commit` and a commit split by a line continuation are not seen. Upgrade if
// one slips through.
const COMMIT = /(?<![\w.-])git(?:\.exe)?(?:\s+-\S*(?:\s+(?:"[^"]*"|'[^']*'|[^\s-]\S*))?)*?\s+commit(?![\w-])/;
const OWN_COMMAND = new RegExp(`^${COMMIT.source}((?:[^;&|<>\`(){}$\\n"']|"[^"\\n]*"|'[^'\\n]*')*)$`);

export function parseCommit(command) {
  if (!COMMIT.test(command)) return null;
  const own = command.trim().match(OWN_COMMAND);
  if (!own) return { own: false };
  const tokens = (own[1].match(/(?:[^\s"']+|"[^"]*"|'[^']*')+/g) ?? [])
    .map((t) => t.replace(/"([^"]*)"|'([^']*)'/g, '$1$2'));
  let file = null;
  let all = false; // -a: unstaged changes to tracked files commit too
  const unchecked = []; // options that add or edit message text outside the file
  for (let i = 0; i < tokens.length; i++) {
    const t = tokens[i];
    if (t === '--file') file = tokens[++i] ?? '';
    else if (t.startsWith('--file=')) file = t.slice('--file='.length);
    else if (t === '--all') all = true;
    else if (/^--(message|edit|trailer|template|reedit-message|reuse-message|fixup|squash)\b/.test(t)) unchecked.push(t);
    else if (/^-[a-zA-Z]/.test(t)) {
      // A short-option cluster such as -qaF: read letters up to the first option taking a value.
      for (let j = 1; j < t.length; j++) {
        if (t[j] === 'a') all = true;
        if (t[j] === 'F') { file = t.slice(j + 1) || (tokens[++i] ?? ''); break; }
        if ('meCct'.includes(t[j])) { unchecked.push(`-${t[j]}`); break; }
      }
    }
  }
  return { own: true, file, unchecked, all };
}

function main(raw) {
  const input = JSON.parse(raw);
  const commit = parseCommit(input.tool_input?.command ?? '');
  if (!commit) return 0;
  const block = (msg) => { process.stderr.write(`Commit blocked: ${msg}\n`); return 2; };
  const usage = 'write the message to a file with Write, then run `git commit -F <absolute path>` as its own command';
  if (!commit.own) return block(`run the commit with nothing chained before or after it: ${usage}.`);
  if (commit.unchecked.length) return block(`${commit.unchecked.join(', ')} adds or edits message text the guard cannot check; ${usage}.`);
  if (!commit.file || commit.file === '-') return block(`${usage}.`);
  if (!/^(?:[A-Za-z]:[\\/]|\/[A-Za-z]\/)/.test(commit.file)) return block(`the message file needs an absolute path (C:/...): ${commit.file}`);
  const path = commit.file.replace(/^\/([A-Za-z])\//, '$1:/'); // Git Bash's /c/... form
  if (!existsSync(path)) return block(`message file not found: ${path}`);
  const message = readFileSync(path, 'utf8');
  const ranges = idRanges(message);
  if (ranges.length) return block(`name each id in full, never as a range, since git log --grep matches exact text (CLAUDE.md, "Commits"): ${ranges.join(', ')}`);
  const { quotes, unbalanced } = brianQuotes(message);
  if (unbalanced) return block('a passage naming Brian has an unpaired quotation mark.');
  const typed = typedQuotes(stagedDiff(input.tool_input.command, input.cwd ?? process.cwd(), commit.all));
  if (!quotes.length && !typed.length) return 0;
  if (!input.transcript_path || !existsSync(input.transcript_path)) {
    return block('the commit quotes Brian, but the transcript of the session making it is not readable.');
  }
  const texts = brianTexts(readFileSync(input.transcript_path, 'utf8'));
  const unmatched = (qs) => qs.filter((q) => !texts.some((t) => occursIn(t, q)));
  const inMessage = unmatched(quotes);
  const inFiles = unmatched(typed);
  if (!inMessage.length && !inFiles.length) return 0;
  return block([
    ...(inMessage.length ? ['these quotes on lines naming Brian are not text he typed in the session making the commit:',
      ...inMessage.map((q) => `  "${q}"`)] : []),
    ...(inFiles.length ? ['these typed-form quotes in staged rule or unit files are not text he typed in the session making the commit:',
      ...inFiles.map((q) => `  "${q}"`)] : []),
    'Quote only what he typed in this session, verbatim, his double quotes as single ones. For an ' +
      'earlier ruling, cite the commit that recorded it. Put other quoted text near his name in backticks.',
  ].join('\n'));
}

if (process.argv[1] && import.meta.url === pathToFileURL(realpathSync(process.argv[1])).href) {
  const raw = readFileSync(0, 'utf8');
  try {
    process.exitCode = main(raw);
  } catch (e) {
    // Only exit 2 blocks; a crash must not let a commit through.
    const commitLike = /\bgit\b[\s\S]*\bcommit\b/.test(raw);
    if (commitLike) process.stderr.write(`Commit blocked: the commit guard failed: ${e.message}\n`);
    process.exitCode = commitLike ? 2 : 0;
  }
}
