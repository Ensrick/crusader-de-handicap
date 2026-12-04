<#
.SYNOPSIS
    Windowless in-game self-test of the INSTALLED Crusader DE Handicap, run through the shcde-byzantine-mod self-test
    runner (tools/selftest/run_headless.ps1 -Scenario H1). This script does not start the game itself.

.DESCRIPTION
    Since 2026-12-04 this script only delegates. The game is started by the shcde-byzantine-mod runner, which adds what
    this script's own launcher lacked: a WORK_LOG claim, the runner lock (one self-test at a time on the PC), memory
    admission with a job memory cap and kill floors, the private desktop, the attributed restore of the game folder, the
    game's user folder and Documents\SHCDE, and the Saves and user Maps checks.

    Scenario H1 runs this repository's test-only driver plugin (tests\CrusaderDEHandicap.SelfTest, unchanged) against
    the installed Handicap (1.3.6 or later): the runner installs the driver DLL for one run and archives it afterwards,
    writes the three test configs this script used to write (same bytes; they live in the runner's
    tools/selftest/h1_handicap and must stay in sync with HeadlessSelfTest.Upkeep.cs and .Costs.cs), passes
    -hc-selftest <run folder>\hc-result.txt, checks #9 (the Upkeep file with a syntax error is not rewritten) and puts
    the author's files back byte for byte. The Crusader DE Tweaker must not be installed (the driver's exact price and
    bill checks).

    Testing a build that is not installed (the former -Build) is no longer offered: install the build first. The former
    -Session, -LockTool, -LogBackupDir and -TimeoutSeconds are gone (the runner owns the lock, the logs and the timeout).

    Requires: a checkout of shcde-byzantine-mod (not public) next to this repository, or -ByzantineRepo <folder>, or the
    environment variable BYZANTINE_REPO; PowerShell 7 (pwsh); the driver built:
        msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release
    and a claim line in that checkout's WORK_LOG.md (its CONVENTIONS.md section 10), passed as -WorkLogClaim.

    Evidence: the runner's run folder (<byzantine repo>\_work\selftest\run-<stamp>\: overall.txt, result.txt,
    hc-result.txt, LogOutput.log, unity.log, the configs as written and at the end).

.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<your WORK_LOG.md claim line>"
.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -ApiSharedLifecycle -Detach   # 1.3.10+: UseApiSharedLifecycle = true for the run
.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -DryRun                       # the runner's preflight and plan only
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$WorkLogClaim,
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$ByzantineRepo = '',
    [string]$SelfTestBuild = '',    # driver plugin folder (default: tests\CrusaderDEHandicap.SelfTest\bin\Release)
    [switch]$ApiSharedLifecycle,    # UseApiSharedLifecycle = true for this run (1.3.10+)
    [switch]$Detach,                # the runner continues in the background; follow <run folder>\runner.log
    [switch]$DryRun,                # the runner's preflight and plan only: nothing written, no lock, no launch
    [string]$Build = ''             # retired, refused with a pointer
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

if ($Build) {
    throw "-Build is retired: the self-test runner tests the INSTALLED Handicap. Install that build first (scripts\install.ps1 -Install), then run this script."
}
if (-not $ByzantineRepo) {
    $ByzantineRepo = if ($env:BYZANTINE_REPO) { $env:BYZANTINE_REPO } else { Join-Path (Split-Path -Parent $repo) 'shcde-byzantine-mod' }
}
$runner = Join-Path $ByzantineRepo 'tools\selftest\run_headless.ps1'
if (-not (Test-Path -LiteralPath $runner -PathType Leaf)) {
    throw "The self-test runner was not found at $runner. Pass -ByzantineRepo <checkout of shcde-byzantine-mod> or set BYZANTINE_REPO. This script no longer starts the game itself."
}
if (-not $SelfTestBuild) { $SelfTestBuild = Join-Path $repo 'tests\CrusaderDEHandicap.SelfTest\bin\Release' }
$driver = Join-Path $SelfTestBuild 'CrusaderDEHandicap.SelfTest.dll'
if (-not (Test-Path -LiteralPath $driver -PathType Leaf)) {
    throw "Driver plugin missing: $driver. Build it: msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release"
}
$pwsh = Get-Command pwsh -ErrorAction SilentlyContinue
if (-not $pwsh) { throw 'PowerShell 7 (pwsh) is required by the self-test runner.' }

$runnerArgs = @('-NoProfile', '-NonInteractive', '-File', $runner, '-Scenario', 'H1', '-GamePath', $GamePath,
    '-HandicapDriver', $driver, '-WorkLogClaim', $WorkLogClaim)
if ($ApiSharedLifecycle) { $runnerArgs += '-HandicapApiSharedLifecycle' }
if ($Detach) { $runnerArgs += '-Detach' }
if ($DryRun) { $runnerArgs += '-DryRun' }
Write-Host "Delegating to the self-test runner: $runner -Scenario H1 (driver $driver)"
& $pwsh.Source @runnerArgs
exit $LASTEXITCODE
