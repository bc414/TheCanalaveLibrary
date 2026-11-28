# check-doc-hygiene.ps1 — process-doc staleness gate (local + CI), sibling of check-design-tokens.ps1.
#
# When a WU retires a pattern, term, or component, its name is APPENDED to $retiredTerms below in the same WU — from then on, any
# non-historical mention of it in a live doc fails the build. Prose rules alone already failed
# twice (the Global Flip and the Desktop/Mobile removal each left 8+ stale passages that survived
# five months of sessions until the 2026-07-27 WU-DocHygiene sweep found them).
#
# Four checks, all heuristic line-level lints (not proofs):
#   1. Retired terms in LIVE docs (skills, CLAUDE.md, status/grid_axes/folder_clusters,
#      roadmap.md) — a hit passes only if the same line carries a historical marker word
#      ("retired", "replaced", "former", ...). Dated ledgers (workplan*, audit/, retired plans)
#      are exempt: entries there are as-of-date records and legitimately name dead things.
#   2. Session-relative language ("this session", "just now", ...) anywhere in the process docs
#      except workplan* (whose dated DONE blocks anchor such phrases to the entry date).
#      CLAUDE.md bans it outright in persistent docs.
#   3. Live pointers into the retired plan files (forward_plan.md, middle_plan.md, middle_plan_v2.md)
#      from live docs, unless the line marks them as retired/carried-forward.
#
# Exit 0 = clean; exit 1 = violations listed. False positive? Add a marker word to the line
# (say WHY the dead name is mentioned — that's the fix a reader needs anyway).

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

# ---------------------------------------------------------------------------------------------
# Retired-term registry. APPEND a line per retirement WU; never delete (the term stays dead).
# Format: label = regex (case-sensitive where the identifier is).
$retiredTerms = [ordered]@{
    'Blazored.Typeahead (removed at Global Flip, 2026-07-13)' = 'Blazored\.?Typeahead'
    'Device-fork components (WU-ResponsiveMerge, 2026-07-18)' = '(?<!WU-)\b[A-Z]\w+(Desktop|Mobile)\b(?!-)'
    'IDeviceDetectionService / device layouts (2026-07-18)'   = 'IDeviceDetectionService|\b(Desktop|Mobile)Layout\b'
    'SettingDetail (folded onto junction, WU-TagFanon 2026-07-26)' = '\bSettingDetail\b'
    'CharacterRelationshipType (deleted WU37.5, 2026-06-26)'  = 'CharacterRelationshipType'
    'MessagesHub (SignalR permanently ruled out, 2026-07-07)' = '\bMessagesHub\b'
    'layer7-redis.md (L7 dissolved, 2026-07-06)'              = 'layer7-redis'
    'GetRecentListingsAsync (removed 2026-07-28, WU-Home)'    = 'GetRecentListingsAsync'
    'ExecuteWriteAsync (renamed to ExecuteAsync, WU-ErrorHandling2 2026-07-30)' = '\bExecuteWriteAsync\b'
    'ExpandWithChildrenAsync (folded into ITagHierarchyReadService, WU-ApplyFiltersPurity 2026-07-30)' = '\bExpandWithChildrenAsync\b'
    'ApplyFiltersAsync (reverted to sync ApplyFilters, WU-ApplyFiltersPurity 2026-07-30)' = '\bApplyFiltersAsync\b'
    'RecommenderSilver badge tier (tiers retired site-wide, WU-StatBadgeProducers 2026-07-30)' = '\bRecommenderSilver\b'
    'PrefersDataSaverMode (cut as inert, WU-DataSaver 2026-07-31)' = '\bPrefersDataSaverMode\b|\bprefers_data_saver_mode\b|\bprefersDataSaver\b'
    'UserCustomFilter / FilterEntityType (cut, both directions unbuilt/unrequested, WU-DiscoveryOverrideUI 2026-07-31)' = '\bUserCustomFilter\b|\bFilterEntityType\b|\buser_custom_filters?\b'
    'RecordAttributionSourceAsync (on-load attribution write retired; owner ruling D3, WU-InertFeatures 2026-09-30)' = '\bRecordAttributionSourceAsync\b'
    'GetHelpfulPromptRecommendationIdAsync (replaced by the DTO-returning GetHelpfulPromptAsync, WU-InertFeatures 2026-09-30)' = '\bGetHelpfulPromptRecommendationIdAsync\b'
    # (?-i) makes this one case-sensitive (Select-String ignores case by default), so the live
    # moderation-history label "[deleted Comment]" (D8's "[deleted {type}]") never trips it.
    '"[Deleted Comment]" placeholder (declined, worksheet D12 / WU-TptHardDelete review fixes 2026-09-30)' = '(?-i)\[Deleted Comment\]'
    # Case-sensitive and not preceded by a word char, so the per-field EmailIsDefault /
    # CollapsedIsDefault that replaced it never trip it.
    'NotificationSettingDto.IsDefault (split into EmailIsDefault / CollapsedIsDefault, owner ruling D19, WU-NotificationCorrectness 2026-10-12)' = '(?-i)(?<![\w*])IsDefault\b'
    'UserStoryInteractionFilterSettingId (surrogate key dropped for the natural composite PK, WU-SchemaHardening 2026-10-13)' = '\bUserStoryInteractionFilterSettingId\b|\buser_story_interaction_filter_setting_id\b'
    'SelectedCoverFile (the two-step cover protocol, retired by owner ruling D14, WU-BlobCleanup 2026-10-13)' = '\bSelectedCoverFile\b'
    'rateLimitedAction / ReadRetryAfterSecondsAsync (the client reads the throttled kind off the 429 body, WU-ThrottleCoverage 2026-10-13)' = '\brateLimitedAction\b|\bReadRetryAfterSecondsAsync\b'
    'NotificationEmailBuffer / Worker / Flusher (generalized to the (kind, id) OutboundEmail* pipeline in Server/Email/, owner ruling D18, WU-PrivateMessageEmail 2026-10-13)' = '\bNotificationEmail(Buffer|Worker|Flusher)\b'
    'SiteConstants.cs (split into Core/Discovery/SiteSearchModes.cs and Server/Badges/SiteBadges.cs, WU-StatBadgeProducers 2026-07-31; registered by the WU-DocCorrections doc-audit probes 2026-10-14)' = '\bSiteConstants\b'
}

# A line mentioning a retired term is legitimate when it says so. Loose by design — this is a
# lint over terms that are ALREADY dead; past-tense/negation words are strong-enough signal.
# Check 1 strips the term itself from the line before testing for a marker: a term that contains a
# marker word ("[Deleted Comment]" contains "deleted") would otherwise exempt every line naming it.
$historicalMarker = 'retired|superseded|replaced|REMOVED|removed|deleted|dissolved|former|pre-merge|absorbed|carri|historical|archived|cancelled|\bruled\b|dropped|exorcised|no longer|\bno\b|\bnot\b|\bCUT\b|folded|renamed|merged|used to|\bmoot\b|proposed|\bwas\b|\bwere\b'
# Check 4 (missing files) uses a narrower marker: the bare negation/past-tense words no/not/was/were
# appear on most prose lines, so on a line-wide test they hid real dead file names (the 2026-10-14
# doc-audit probes found `SiteConstants.cs` and `ServerSpriteReadService.cs` cited as current behind
# an unrelated "no" or "not"). A legitimate as-of-date mention of a missing file says so explicitly.
$fileRefMarker = 'retired|superseded|replaced|REMOVED|removed|deleted|dissolved|former|pre-merge|absorbed|carri|historical|archived|cancelled|\bruled\b|dropped|exorcised|no longer|\bCUT\b|folded|renamed|merged|used to|\bmoot\b|proposed|moved'

# Live docs: loaded-as-current conventions and orientation. Everything else is a dated record.
# Deliberate exemptions:
#  - .claude/audit/  — dated Stage-note ledgers; entries are as-of-date records and legitimately
#    name dead things (e.g. the 2026-06-21 HomeDesktop test-harness notes).
#  - workplan*.md    — dated WU ledgers, same reasoning.
#  - surface-registry.md — halted-session artifact (Brian, 2026-07-27): its per-component
#    inventory predates WU-ResponsiveMerge and will be REWRITTEN FROM THE GROUND UP once the
#    foundation work (most of hidden-deferrals-tracker) completes. Linting it until then is
#    noise; its banner carries the caveat. Remove this exemption at the rewrite.
#  - audit-decision-worksheet.md, from Check 1 only — it is the decision-capture record where terms
#    get retired, so its entries necessarily quote them (D12 quotes "[Deleted Comment]"). It stays in
#    $liveDocs, so Checks 3 and 4 still apply to it.
#  - gitignored files (handoffs, run state under .claude/run/): never committed, so not docs.
#  - CLAUDE.md from its copy of the plugin's Instructions.md on: the plugin's list check keeps that
#    text verbatim, and it names `this session's plugin context` and files of other repos.
$notIgnored = { git check-ignore -q -- $_.FullName; $LASTEXITCODE -ne 0 }
$liveDocs = @(
    Get-Item 'CLAUDE.md'
    Get-Item '.claude/status.md'
    Get-Item '.claude/grid_axes.md'
    Get-Item '.claude/folder_clusters.md'
    Get-Item '.claude/roadmap.md'
    Get-ChildItem '.claude/skills' -Recurse -Filter '*.md'
    Get-ChildItem '.claude/design' -Filter '*.md' | Where-Object { $_.Name -ne 'surface-registry.md' }
) | Where-Object $notIgnored
$claudeMd = (Get-Item 'CLAUDE.md').FullName
$pluginStart = (Select-String -Path $claudeMd -Pattern "^# Brian's Claude Code plugin" | Select-Object -First 1).LineNumber
function Test-PluginText($hit) { $pluginStart -and $hit.Path -eq $claudeMd -and $hit.LineNumber -ge $pluginStart }

$violations = New-Object System.Collections.Generic.List[string]

# --- Check 1: retired terms in live docs -------------------------------------------------------
$check1Docs = $liveDocs | Where-Object { $_.Name -ne 'audit-decision-worksheet.md' }
foreach ($doc in $check1Docs) {
    foreach ($entry in $retiredTerms.GetEnumerator()) {
        $hits = Select-String -Path $doc.FullName -Pattern $entry.Value
        foreach ($hit in $hits) {
            if (Test-PluginText $hit) { continue }
            # The term itself is stripped before the marker test (see $historicalMarker's comment).
            if (($hit.Line -replace $entry.Value, '') -notmatch $historicalMarker) {
                $violations.Add(("RETIRED TERM [{0}] {1}:{2}: {3}" -f $entry.Key, $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
            }
        }
    }
}

# --- Check 2: session-relative language --------------------------------------------------------
$sessionRelative = 'this session|last session|previous session|earlier today|just now'
$processDocs = @(Get-ChildItem '.claude' -Recurse -Filter '*.md') + @(Get-Item 'CLAUDE.md') |
    Where-Object { $_.Name -notlike 'workplan*' } | Where-Object $notIgnored
foreach ($doc in $processDocs) {
    $hits = Select-String -Path $doc.FullName -Pattern $sessionRelative
    foreach ($hit in $hits) {
        if (Test-PluginText $hit) { continue }
        $violations.Add(("SESSION-RELATIVE {0}:{1}: {2}" -f $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
    }
}

# --- Check 3: live pointers into retired plan files --------------------------------------------
$retiredPlanPointer = 'forward_plan(\.md)?|middle_plan\.md|middle_plan_v2\.md'
# resol(ved/ution)/dissolved/closes/settled cover the dominant "§Resolved '…'" citation shape into
# middle_plan_v2.md's still-valid historical Resolved index (a permanent, correct citation — not
# stale routing) without loosening this check to $historicalMarker's very broad no/not/was/were.
$planMarker = 'retired|carri|superseded|historical|mapping|Successor|resol|dissolved|closes?|settled'
# roadmap.md is the successor doc — it references its ancestry (the forward_plan/middle_plan/
# middle_plan_v2 chain, why it was renamed) by design, so it is exempt from this check only.
$check3Docs = $liveDocs | Where-Object { $_.Name -ne 'roadmap.md' }
foreach ($doc in $check3Docs) {
    $hits = Select-String -Path $doc.FullName -Pattern $retiredPlanPointer
    foreach ($hit in $hits) {
        if (Test-PluginText $hit) { continue }
        if ($hit.Line -notmatch $planMarker) {
            $violations.Add(("RETIRED-PLAN POINTER {0}:{1}: {2}" -f $hit.Path, $hit.LineNumber, $hit.Line.Trim()))
        }
    }
}

# --- Check 4: backticked file references must exist ---------------------------------------------
# Docs rot silently when files are renamed/deleted (2026-07-27 found five such references:
# LookupConfigurations.cs, HomeDesktop.razor, ImportModePicker, ...). Any `Name.ext` in a live doc
# must exist somewhere in the repo (basename match — docs cite by name, not path), unless the line
# carries a historical marker ($fileRefMarker, narrower than Check 1's — see its comment).
# Wildcards/placeholders (* { } < >) are skipped.
$fileExtPattern = '`([A-Za-z0-9_\-./\\]+\.(?:cs|razor|ps1|md|js|csproj|sln|sql|yml|json))(?::\d+)?`'
# Pedagogical placeholders and framework-served assets that are correct despite not existing on disk,
# plus files the docs name only to say the project does not use them (Tailwind v4 has no config file).
$fileCheckAllowlist = '^(Foo\w*\.|Component\.razor\.|dotnet\.runtime\.js$|blazor\.web\.js$|tailwind\.config\.js$)'
$repoFileIndex = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
# -Force and the either-separator exclusion keep CI (Linux) in parity with Windows: on Linux every
# dot-prefixed directory is hidden, so without -Force the index never sees .claude/ or .github/ and
# every doc cross-reference reads as MISSING (411 false violations on CI until 2026-09-29).
Get-ChildItem -Recurse -File -Force -Path . |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules|\.git|TestResults)[\\/]' } |
    ForEach-Object { [void]$repoFileIndex.Add($_.Name) }
foreach ($doc in $liveDocs) {
    # -CaseSensitive: real file extensions are lowercase; skips namespace-shaped tokens
    # like `System.Text.Json` / `Results.Json` that only match case-insensitively.
    $hits = Select-String -Path $doc.FullName -Pattern $fileExtPattern -AllMatches -CaseSensitive
    foreach ($hit in $hits) {
        if ((Test-PluginText $hit) -or $hit.Line -match $fileRefMarker) { continue }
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
    Write-Host "Fix the text, or add a historical marker word to the line if the mention is a deliberate as-of-date record."
    exit 1
}

Write-Host ("check-doc-hygiene: clean ({0} live docs, {1} retired terms, {2} process docs swept)." -f `
    $liveDocs.Count, $retiredTerms.Count, $processDocs.Count)
exit 0
