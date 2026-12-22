# Starts the Canalave Library dev server, SERVER-ONLY PATH (TheCanalaveLibrary.Server directly,
# Development environment, local PostgreSQL on 5432). On startup the app applies EF migrations
# (creating the database if it does not exist) and runs DataSeeder (mode per
# appsettings.Development.json "DevSeed"). For the Aspire-orchestrated path (containerized
# Postgres/Redis/MinIO + dashboard) use scripts\start-aspire.ps1 instead - both paths bind 5028.
#
#   .\scripts\start-dev-server.ps1                # foreground (Ctrl+C to stop) - manual use
#   .\scripts\start-dev-server.ps1 -Background    # detached, logs to file, waits for "Now listening"
#   .\scripts\start-dev-server.ps1 -Background -Port 5038 -Database TheCanalaveLibraryDB_B
#                                                 # a second app beside the first, on a database of its own
#
# NOTE: keep this file ASCII-only (PowerShell 5.1 + BOM-less file encoding trap).
# Workflow doc: .claude/skills/run-server/SKILL.md

param(
    [switch]$Background,
    [int]$Port = 5028,
    [string]$Database,
    [string]$LogPath = (Join-Path $env:TEMP $(if ($Port -eq 5028) { "canalave-dev-server.log" } else { "canalave-dev-server-$Port.log" }))
)

Set-StrictMode -Version Latest

$repoRoot   = Split-Path -Parent $PSScriptRoot
$serverProj = Join-Path $repoRoot "TheCanalaveLibrary.Server"
$urls       = "http://localhost:$Port"

# Refuse to double-start.
$existing = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue
if ($existing) {
    Write-Error "Port $Port already has a listener (pid $($existing.OwningProcess | Select-Object -Unique)). Run scripts\stop-dev-server.ps1 first."
    exit 1
}

$env:ASPNETCORE_ENVIRONMENT = "Development"
if ($Database) {
    # Dev-only credentials, mirroring appsettings.Development.json, whose database this replaces.
    $env:ConnectionStrings__canalavedb = "Server=localhost;Port=5432;Database=$Database;User Id=postgres;Password=butterfree;"
}

if (-not $Background) {
    Write-Host "Starting dev server (foreground) on $urls - Ctrl+C to stop."
    Set-Location $serverProj
    dotnet run --no-launch-profile --urls $urls
    exit $LASTEXITCODE
}

# Background: detached process, stdout+stderr to log, wait until listening.
if (Test-Path $LogPath) { Remove-Item $LogPath -Force }
$errPath = $LogPath + ".err"
if (Test-Path $errPath) { Remove-Item $errPath -Force }
Write-Host "Starting dev server (background) on $urls; log: $LogPath"

# cmd does the redirection, so Start-Process runs without -Redirect* and the server inherits none of the
# caller's handles: with -Redirect* it held a piped caller's stdout open, and `... | tail` then waited until
# the caller's own timeout (incident 2026-12-19: 29 of 31 piped starts in the run hung 5 to 10 minutes on a
# server that was up in 20 seconds).
$proc = Start-Process -FilePath "cmd.exe" `
    -ArgumentList "/c dotnet run --no-launch-profile --urls $urls 1>""$LogPath"" 2>""$errPath""" `
    -WorkingDirectory $serverProj `
    -PassThru -WindowStyle Hidden

$deadline = (Get-Date).AddSeconds(120)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 1
    if ($proc.HasExited) {
        Write-Error "Server process exited early (code $($proc.ExitCode)). Log tail:"
        if (Test-Path $LogPath) { Get-Content $LogPath -Tail 25 | Write-Host }
        if (Test-Path $errPath) { Get-Content $errPath -Tail 25 | Write-Host }
        exit 1
    }
    if ((Test-Path $LogPath) -and (Select-String -Path $LogPath -Pattern "Now listening on" -Quiet)) {
        $procId = $proc.Id
        Write-Host "Server is up: $urls (launcher pid $procId; stop with scripts\stop-dev-server.ps1)."
        exit 0
    }
}

Write-Error "Timed out (120s) waiting for 'Now listening on'. Log tail:"
if (Test-Path $LogPath) { Get-Content $LogPath -Tail 25 | Write-Host }
exit 1
