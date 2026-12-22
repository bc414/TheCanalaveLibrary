# check-doc-hygiene.ps1 — process-doc staleness gate (local + CI), sibling of check-design-tokens.ps1.
#
# Two checks, both heuristic line-level lints (not proofs):
#   1. Session-relative language ("this session", "just now", ...) in any Markdown file under .claude/
#      and in CLAUDE.md: the next session reads these docs, and to it "this session" means nothing.
#   2. Every backticked file name in CLAUDE.md and the skills exists somewhere in the repo.
#
# Skipped by both: gitignored files (handoffs, run state under .claude/run/), never committed, so not
# docs; and CLAUDE.md from its copy of the plugin's Instructions.md on, which the plugin's list check
# keeps verbatim and which names `this session's plugin context` and files of other repos.

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$notIgnored = { git check-ignore -q -- $_.FullName; $LASTEXITCODE -ne 0 }
$claudeMd = Get-Item 'CLAUDE.md'
$pluginStart = (Select-String -Path $claudeMd.FullName -Pattern "^# Brian's Claude Code plugin" | Select-Object -First 1).LineNumber
function Test-PluginText($hit) { $pluginStart -and $hit.Path -eq $claudeMd.FullName -and $hit.LineNumber -ge $pluginStart }

$violations = New-Object System.Collections.Generic.List[string]

# --- Check 1: session-relative language --------------------------------------------------------
$sessionRelative = 'this session|last session|previous session|earlier today|just now'
$processDocs = @(Get-ChildItem '.claude' -Recurse -Filter '*.md') + @($claudeMd) | Where-Object $notIgnored
foreach ($doc in $processDocs) {
    $hits = Select-String -Path $doc.FullName -Pattern $sessionRelative
    foreach ($hit in $hits) {
        if (Test-PluginText $hit) { continue }
        $violations.Add(("SESSION-RELATIVE {0}:{1}: {2}" -f $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
    }
}

# --- Check 2: backticked file references must exist ---------------------------------------------
# Docs rot silently when files are renamed/deleted (2026-07-27 found five such references:
# LookupConfigurations.cs, HomeDesktop.razor, ImportModePicker, ...). Any `Name.ext` in a live doc
# must exist somewhere in the repo (basename match — docs cite by name, not path). Wildcards and
# placeholders (* { } < >) are skipped.
$liveDocs = @($claudeMd) + @(Get-ChildItem '.claude/skills' -Recurse -Filter '*.md') | Where-Object $notIgnored
$fileExtPattern = '`([A-Za-z0-9_\-./\\]+\.(?:cs|razor|ps1|md|js|csproj|sln|sql|yml|json))(?::\d+)?`'
# Pedagogical placeholders and framework-served assets that are correct despite not existing on disk,
# files the docs name only to say the project does not use them (Tailwind v4 has no config file), and
# the plugin's Instructions.md, which lives in the plugin's repo.
$fileCheckAllowlist = '^(Foo\w*\.|Component\.razor\.|dotnet\.runtime\.js$|tailwind\.config\.js$|Instructions\.md$)'
$repoFileIndex = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
# -Force and the either-separator exclusion keep CI (Linux) in parity with Windows: on Linux every
# dot-prefixed directory is hidden, so without -Force the index never sees .claude/ or .github/ and
# every doc cross-reference reads as MISSING (411 false violations on CI until 2026-09-29). The TCL run's
# copies of the repo, under .claude/run/, are left out: a file deleted here would still be found in one.
Get-ChildItem -Recurse -File -Force -Path . |
    Where-Object { $_.FullName.Substring($PWD.Path.Length) -notmatch '[\\/](bin|obj|node_modules|\.git|TestResults|\.claude[\\/]run)[\\/]' } |
    ForEach-Object { [void]$repoFileIndex.Add($_.Name) }
foreach ($doc in $liveDocs) {
    # -CaseSensitive: real file extensions are lowercase; skips namespace-shaped tokens
    # like `System.Text.Json` / `Results.Json` that only match case-insensitively.
    $hits = Select-String -Path $doc.FullName -Pattern $fileExtPattern -AllMatches -CaseSensitive
    foreach ($hit in $hits) {
        if (Test-PluginText $hit) { continue }
        foreach ($m in $hit.Matches) {
            $token = $m.Groups[1].Value
            # Normalize `\` first: Linux GetFileName treats it as a filename character.
            $base = [System.IO.Path]::GetFileName($token.Replace('\', '/'))
            if ($base -match $fileCheckAllowlist) { continue }
            if (-not $repoFileIndex.Contains($base)) {
                $violations.Add(("MISSING FILE [{0}] {1}:{2}: {3}" -f $base, $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
            }
        }
    }
}

# --- Report -------------------------------------------------------------------------------------
if ($violations.Count -gt 0) {
    Write-Host "check-doc-hygiene: $($violations.Count) violation(s):" -ForegroundColor Red
    $violations | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}

Write-Host ("check-doc-hygiene: clean ({0} process docs swept, {1} live docs checked for file names)." -f `
    $processDocs.Count, $liveDocs.Count)
exit 0
