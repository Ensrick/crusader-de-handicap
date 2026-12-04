<#
.SYNOPSIS
    Windowless in-game self-test of Crusader DE Handicap, run through the shcde-byzantine-mod self-test runner
    (tools/selftest/run_headless.ps1 -Scenario H1). This script never starts the game itself.

.DESCRIPTION
    Since 2026-12-04 this script only delegates. The game is started by the shcde-byzantine-mod runner, which adds what
    this script's own launcher lacked: a WORK_LOG claim, the runner lock (one self-test at a time on the PC), memory
    admission with a job memory cap and kill floors, the private desktop, the attributed restore of the game folder, the
    game's user folder and Documents\SHCDE, and the Saves and user Maps checks.

    Scenario H1 runs this repository's test-only driver plugin (tests\CrusaderDEHandicap.SelfTest) against the INSTALLED
    Handicap (1.3.6 or later): the runner installs the driver DLL for one run and archives it afterwards, writes the
    three test configs (they live in the runner's tools/selftest/h1_handicap and must stay in sync with
    HeadlessSelfTest.Upkeep.cs and .Costs.cs), passes -hc-selftest <run folder>\hc-result.txt, checks #9 (the Upkeep
    file with a syntax error is not rewritten) and puts the author's files back byte for byte. The Crusader DE Tweaker
    must not be installed (the driver's exact price and bill checks).

    -Build <folder> tests a build that is not installed (for example bin\Release before a release), in three steps:
      1. The build's plugin files (scripts\_plugin_files.ps1) that differ from the installed ones are installed through
         the runner repository's ABI installer (tools/abi/install_abi_migration.py, new-files bundle written to
         bin\h1-install\<stamp>): game closed, install lock, every replaced file kept in
         BepInEx\plugins_archive\abi-migration-<stamp>, AbiCheck over the whole plugin set, install journal and a
         receipt (runtime/abi/receipts/<stamp>.json in that repository).
      2. The runner runs H1 in the foreground against that installed build.
      3. The install is rolled back by its receipt (tools/abi/rollback_abi_migration.py) whatever the run's result, so
         the installed Handicap comes back byte for byte. If the rollback refuses (for example the game is still
         running), the script prints the exact rollback command and exits 1.
    When every build file equals the installed one, nothing is installed. -Build cannot be combined with -Detach (the
    rollback has to wait for the run). With -DryRun the installer and the runner only check and print their plans.

    Requires: a checkout of shcde-byzantine-mod (not public) next to this repository, or -ByzantineRepo <folder>, or the
    environment variable BYZANTINE_REPO; PowerShell 7 (pwsh); Python 3 (py -3) for -Build; the driver built:
        msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release
    and a claim line in that checkout's WORK_LOG.md (its CONVENTIONS.md section 10), passed as -WorkLogClaim. With
    -Build the claim covers the temporary install as well.

    Evidence: the runner's run folder (<byzantine repo>\_work\selftest\run-<stamp>\: overall.txt, result.txt,
    hc-result.txt, LogOutput.log, unity.log, the configs as written and at the end); with -Build also the install and
    rollback receipts named in the output.

.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<your WORK_LOG.md claim line>"
.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release -ApiSharedLifecycle   # a not-installed build, adapter on (1.3.10+)
.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -ApiSharedLifecycle -Detach            # the installed Handicap, runner in the background
.EXAMPLE
    .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release -DryRun              # install and runner preflight only
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$WorkLogClaim,
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$Build = '',            # a not-installed Handicap build folder to test (installed for the run by receipt, then rolled back)
    [string]$ByzantineRepo = '',
    [string]$SelfTestBuild = '',    # driver plugin folder (default: tests\CrusaderDEHandicap.SelfTest\bin\Release)
    [switch]$ApiSharedLifecycle,    # UseApiSharedLifecycle = true for this run (1.3.10+)
    [ValidateRange(0, 3690)][int]$TimeoutSeconds = 0,   # 0: the runner's H1 default
    [string]$EvidenceRoot = '',     # the runner's evidence root (default: its _work\selftest)
    [switch]$Detach,                # the runner continues in the background; follow <run folder>\runner.log (not with -Build)
    [switch]$DryRun                 # installer and runner preflight and plan only: nothing written, no lock, no launch
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_plugin_files.ps1')
$repo = $script:RepoRoot

if (-not $ByzantineRepo) {
    $ByzantineRepo = if ($env:BYZANTINE_REPO) { $env:BYZANTINE_REPO } else { Join-Path (Split-Path -Parent $repo) 'shcde-byzantine-mod' }
}
$ByzantineRepo = [IO.Path]::GetFullPath($ByzantineRepo)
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
$GamePath = [IO.Path]::GetFullPath($GamePath)
$liveDir = Join-Path $GamePath "BepInEx\plugins\$script:PluginGuid"

# Native commands with their stderr merged into the output: never terminating, also under Windows PowerShell 5.1.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    $lines = @(& $exe @arguments 2>&1 | ForEach-Object { "$_" })
    return [pscustomobject]@{ Code = $LASTEXITCODE; Lines = $lines }
}

function Get-Version([string]$infoJson) {
    if (-not (Test-Path -LiteralPath $infoJson)) { return 'none' }
    return (Get-Content -LiteralPath $infoJson -Raw | ConvertFrom-Json).Version
}

# ---- -Build: the files that differ from the installed Handicap ----
$install = @()
if ($Build) {
    if (-not [IO.Path]::IsPathRooted($Build)) { $Build = Join-Path $repo $Build }
    $Build = [IO.Path]::GetFullPath($Build)
    if ($Detach) { throw '-Build cannot be combined with -Detach: the install is rolled back right after the run, so this script waits for it.' }
    foreach ($rel in $script:PluginFiles) {
        $src = Join-Path $Build $rel
        if (-not (Test-Path -LiteralPath $src -PathType Leaf)) { throw "Build file missing: $src (run scripts\build.ps1)" }
        $new = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        $dst = Join-Path $liveDir $rel
        $old = if (Test-Path -LiteralPath $dst -PathType Leaf) { (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash } else { $null }
        if ($old -ne $new) { $install += [pscustomobject]@{ Rel = $rel; Source = $src; Sha = $new; Replaces = $old } }
    }
    $buildVersion = Get-Version (Join-Path $Build 'info.json')
    $liveVersion = Get-Version (Join-Path $liveDir 'info.json')
    if ($install.Count -eq 0) {
        Write-Host "Build $buildVersion ($Build) equals the installed Handicap file for file: nothing to install."
    } else {
        Write-Host "Build $buildVersion ($Build) differs from the installed Handicap $liveVersion in: $(($install | ForEach-Object Rel) -join ', ')"
        $installer = Join-Path $ByzantineRepo 'tools\abi\install_abi_migration.py'
        $rollback = Join-Path $ByzantineRepo 'tools\abi\rollback_abi_migration.py'
        foreach ($tool in $installer, $rollback) {
            if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw "The ABI installer tool was not found: $tool" }
        }
        if (-not (Get-Command py -ErrorAction SilentlyContinue)) { throw 'Python 3 (py -3) is required for -Build (the ABI installer).' }
        # Never install while another self-test run owns the game (the runner's own lock comes only after the install).
        $active = Join-Path $ByzantineRepo '_work\selftest\ACTIVE_RUN.json'
        if (Test-Path -LiteralPath $active) {
            $phase = (Get-Content -LiteralPath $active -Raw | ConvertFrom-Json).phase
            if ($phase -ne 'done') { throw "Another self-test run is active ($active, phase '$phase'); nothing was installed." }
        }
    }
}

# Build-only settings for the child processes (installer, AbiCheck, runner); put back in finally.
$envNames = 'DOTNET_ADD_GLOBAL_TOOLS_TO_PATH', 'DOTNET_GENERATE_ASPNET_CERTIFICATE', 'DOTNET_NOLOGO'
$envBefore = @{}; foreach ($n in $envNames) { $envBefore[$n] = [Environment]::GetEnvironmentVariable($n, 'Process') }
$receipt = $null
$exitCode = 1
try {
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'; $env:DOTNET_NOLOGO = '1'

    # ---- Install the build by receipt ----
    if ($install.Count -gt 0) {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $bundle = Join-Path $repo "bin\h1-install\$stamp"
        New-Item -ItemType Directory -Path $bundle -Force | Out-Null
        $commit = ((Invoke-Native 'git' @('-C', $repo, 'rev-parse', '--short', 'HEAD')).Lines | Select-Object -First 1)
        if ((Invoke-Native 'git' @('-C', $repo, 'status', '--porcelain', '--', '.')).Lines.Count) { $commit = "$commit+uncommitted" }
        $rows = foreach ($f in $install) {
            $name = 'files/' + ($f.Rel -replace '\\', '/')
            $dest = Join-Path $bundle $name
            New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
            Copy-Item -LiteralPath $f.Source -Destination $dest
            $row = [ordered]@{ target = "BepInEx/plugins/$script:PluginGuid/" + ($f.Rel -replace '\\', '/'); source = $name
                               sha256 = $f.Sha; sourceCommit = $commit; version = $buildVersion }
            if ($f.Replaces) { $row.replaces = $f.Replaces }
            [pscustomobject]$row
        }
        [IO.File]::WriteAllText((Join-Path $bundle 'new-files.json'), (ConvertTo-Json -InputObject @($rows) -Depth 3),
                                (New-Object Text.UTF8Encoding($false)))
        $installArgs = @('-3', $installer, '--game', $GamePath, '--bundle', $bundle)
        if ($DryRun) { $installArgs += '--dry-run' }
        Write-Host "Installing for the run: py $($installArgs -join ' ')"
        $result = Invoke-Native 'py' $installArgs
        $installExit = $result.Code
        $out = $result.Lines
        $out | ForEach-Object { Write-Host $_ }
        $line = $out | Where-Object { $_ -match '^Receipt: (.+)$' } | Select-Object -Last 1
        if ($line) {
            $receipt = ($line -replace '^Receipt: ', '').Trim()
            if (-not [IO.Path]::IsPathRooted($receipt)) { $receipt = Join-Path $ByzantineRepo $receipt }
        }
        if ($installExit -ne 0) { throw "The ABI installer refused or failed (exit $installExit); see its output above." }
        if (-not $DryRun -and -not $receipt) { throw 'The ABI installer reported success without a Receipt line; check the game folder before anything else.' }
    }

    # ---- The run ----
    $runnerArgs = @('-NoProfile', '-NonInteractive', '-File', $runner, '-Scenario', 'H1', '-GamePath', $GamePath,
        '-HandicapDriver', $driver, '-WorkLogClaim', $WorkLogClaim)
    if ($ApiSharedLifecycle) { $runnerArgs += '-HandicapApiSharedLifecycle' }
    if ($TimeoutSeconds -gt 0) { $runnerArgs += @('-TimeoutSeconds', [string]$TimeoutSeconds) }
    if ($EvidenceRoot) { $runnerArgs += @('-EvidenceRoot', $EvidenceRoot) }
    if ($Detach) { $runnerArgs += '-Detach' }
    if ($DryRun) { $runnerArgs += '-DryRun' }
    Write-Host "Delegating to the self-test runner: $runner -Scenario H1 (driver $driver; Handicap $(Get-Version (Join-Path $liveDir 'info.json')) installed)"
    & $pwsh.Source @runnerArgs
    $exitCode = $LASTEXITCODE
}
finally {
    # ---- Roll the install back by its receipt, whatever happened ----
    if ($receipt) {
        Write-Host "Rolling back the install: py -3 $rollback --receipt $receipt"
        $back = Invoke-Native 'py' @('-3', $rollback, '--receipt', $receipt)
        $back.Lines | ForEach-Object { Write-Host $_ }
        if ($back.Code -ne 0) {
            Write-Warning ("The rollback refused or failed (exit $($back.Code)). The test build is still installed. With the game " +
                           "closed, run: py -3 `"$rollback`" --receipt `"$receipt`"")
            $exitCode = 1
        } else {
            Write-Host "Installed Handicap is back: $(Get-Version (Join-Path $liveDir 'info.json'))"
        }
    }
    foreach ($n in $envNames) { [Environment]::SetEnvironmentVariable($n, $envBefore[$n], 'Process') }
}
exit $exitCode
