<#
.SYNOPSIS
    Windowless in-game self-test of Crusader DE Handicap (tests/CrusaderDEHandicap.SelfTest).

.DESCRIPTION
    One whole cycle on the shared game install, under the game install lock:
      1. Refuses when the game is running, Steam is not, the BepInEx console is on, the Crusader DE Tweaker is
         installed, or the lock is held by another session.
      2. Hashes the installed Handicap plugin folder and its config folder, copies the configs and
         BepInEx\LogOutput.log into the run folder (and LogOutput.log to -LogBackupDir), snapshots the game's
         user files (settings .cfg files and the Saves folder listing).
      3. Moves the installed Handicap folder to BepInEx\plugins_archive\CrusaderDEHandicap.live-<stamp>, installs
         the build under test and the test-only driver plugin, writes the test configs.
      4. Starts the game with -batchmode -nosound -silent-crashes -hc-selftest on a private desktop inside a
         kill-on-close job (scripts/HiddenDesktopProcess.cs), SteamAppId set so Steam never restarts it through
         itself. While it runs, every 250 ms: any visible window of the job's processes on the user's desktop
         stops the run at once (counted in the report).
      5. Afterwards (always): the test plugin folders go to BepInEx\plugins_archive\<name>.bak.<stamp>, the user's
         Handicap folder comes back, every config file is put back byte for byte (files the run created are moved
         into the run folder), the game's user files are compared (changed ones put back); the hashes must equal
         the ones from step 2. Every game-folder change is recorded in the lock journal; the lock is released.
      6. Writes overall.txt: OVERALL PASS / FAIL from the driver's result plus the runner's own checks
         (#9: the broken Upkeep file kept byte for byte; no window on the user's desktop; files restored).

    Evidence: logs\selftest-<stamp>\ (overall.txt, result.txt, unity.log, LogOutput.log, LogOutput.before.log,
    config-before\, config-after\, windows.txt, hc-selftest.sav).

    -ApiSharedLifecycle writes UseApiSharedLifecycle = true into the run's Settings.cfg (Handicap 1.3.10+,
    the optional APIShared mission lifecycle adapter; APIShared itself is used as installed, never touched).
    Without it the switch is off, as for every user by default. The driver checks the adapter either way.

.EXAMPLE
    .\scripts\build.ps1; .\scripts\test_headless.ps1 -Session "hc-support"
.EXAMPLE
    .\scripts\test_headless.ps1 -Session "hc-apishared" -ApiSharedLifecycle
#>
[CmdletBinding()]
param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$Build = '',            # Handicap build to test (default: bin\Release)
    [string]$SelfTestBuild = '',    # driver plugin (default: tests\CrusaderDEHandicap.SelfTest\bin\Release)
    [string]$Session = 'hc-selftest',
    [string]$LockTool = 'C:\Users\danjo\source\repos\shcde-byzantine-mod\tools\game_install\install_lock.py',
    [string]$LogBackupDir = '',
    [int]$TimeoutSeconds = 3300,
    [switch]$ApiSharedLifecycle     # UseApiSharedLifecycle = true for this run (1.3.10+)
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Build) { $Build = Join-Path $repo 'bin\Release' }
if (-not $SelfTestBuild) { $SelfTestBuild = Join-Path $repo 'tests\CrusaderDEHandicap.SelfTest\bin\Release' }
$processName = 'Stronghold Crusader Definitive Edition'
$utf8 = New-Object System.Text.UTF8Encoding($false)
. (Join-Path $PSScriptRoot '_plugin_files.ps1')

# ---- Test configs (keep in sync with tests/CrusaderDEHandicap.SelfTest/HeadlessSelfTest.Upkeep.cs and .Costs.cs) ----
$upkeepToml = @'
# Crusader DE Handicap windowless self-test (scripts/test_headless.ps1); your own file is put back after the run.
[CHIMP_TYPE_ARCHER]
UpkeepPerMonth     = 2
MonthsBeforeUpkeep = 0
UpkeepPeriodMonths = 1

[CHIMP_TYPE_SPEARMAN]
UpkeepPerMonth     = 3
MonthsBeforeUpkeep = 0
UpkeepPeriodMonths = 1

[CHIMP_TYPE_SWORDSMAN]
UpkeepPerMonth     = 17
MonthsBeforeUpkeep = 1
UpkeepPeriodMonths = 1

[CHIMP_TYPE_ARAB_BOW]
UpkeepPerMonth     = 11
MonthsBeforeUpkeep = 1
UpkeepPeriodMonths = 1

[CHIMP_TYPE_MACEMAN]
UpkeepPerMonth     = 13
MonthsBeforeUpkeep = 1
UpkeepPeriodMonths = 1

[CHIMP_TYPE_PIKEMAN]
UpkeepPerMonth     = 5x
MonthsBeforeUpkeep = 0
UpkeepPeriodMonths = 1
'@
$productionToml = @'
# Crusader DE Handicap windowless self-test (scripts/test_headless.ps1); your own file is put back after the run.
[STRUCT_HOVEL]
Exponent = 1.0

[STRUCT_WOODCUTTERS_HUT]
Exponent = 1.0
'@
$settingsCfg = @'
[Army Upkeep]

ArmyUpkeepEnabled = true

[Debug]

DebugLogging = true

[Production Cost Scaling]

ProductionCostScalingEnabled = true
GlobalExponent = -1
FarmsExponent = -1
FoodWorkshopsExponent = -1
RawResourcesExponent = -1
EquipmentWorkshopsExponent = -1
'@
if ($ApiSharedLifecycle) { $settingsCfg += "`n`n[APIShared]`n`nUseApiSharedLifecycle = true`n" }

# ---- Preflight ----
if (Get-Process -Name $processName -ErrorAction SilentlyContinue) { throw 'The game is running (the user may be playing). Nothing was touched.' }
if (-not (Get-Process -Name steam -ErrorAction SilentlyContinue)) { throw 'Steam must already be running. This script will not open it.' }
$exe = Join-Path $GamePath "$processName.exe"
$bepinex = Join-Path $GamePath 'BepInEx'
$plugins = Join-Path $bepinex 'plugins'
$archive = Join-Path $bepinex 'plugins_archive'
$livePlugin = Join-Path $plugins $PluginGuid
$testPlugin = Join-Path $plugins 'CrusaderDEHandicap.SelfTest'
$configDir = Join-Path $bepinex 'config\CrusaderDEHandicap'
$bepLog = Join-Path $bepinex 'LogOutput.log'
if (Test-Path -LiteralPath (Join-Path $plugins 'CrusaderDETweaker')) { throw 'The Crusader DE Tweaker is installed; it must not be during this test.' }
if (Test-Path -LiteralPath $testPlugin) { throw "A self-test plugin folder is already installed ($testPlugin); move it away first." }
foreach ($f in $PluginFiles) { if (-not (Test-Path -LiteralPath (Join-Path $Build $f))) { throw "Build file missing: $Build\$f" } }
$selfTestDll = Join-Path $SelfTestBuild 'CrusaderDEHandicap.SelfTest.dll'
if (-not (Test-Path -LiteralPath $selfTestDll)) { throw "Driver plugin missing: $selfTestDll" }
$bepCfg = Get-Content -LiteralPath (Join-Path $bepinex 'config\BepInEx.cfg') -Raw
$console = [regex]::Match($bepCfg, '(?ms)^\[Logging\.Console\]\s*\r?\n(?<body>.*?)(?=^\[|\z)').Groups['body'].Value
if ($console -match '(?m)^Enabled\s*=\s*true\s*$') { throw 'BepInEx console is enabled; a windowless run needs it off.' }
$appInfo = Get-Content -LiteralPath (Join-Path $GamePath "$processName`_Data\app.info")
$userData = Join-Path $env:USERPROFILE ("AppData\LocalLow\" + $appInfo[0] + "\" + $appInfo[1])
$seVersion = (Get-Content -LiteralPath (Join-Path $plugins '000shcdese\info.json') -Raw | ConvertFrom-Json).Version
$buildVersion = (Get-Content -LiteralPath (Join-Path $Build 'info.json') -Raw | ConvertFrom-Json).Version
$apiSharedInfo = Join-Path $plugins 'APIShared_Serp\info.json'
$apiSharedVersion = if (Test-Path -LiteralPath $apiSharedInfo) { (Get-Content -LiteralPath $apiSharedInfo -Raw | ConvertFrom-Json).Version } else { 'not installed' }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$run = Join-Path $repo "logs\selftest-$stamp"
New-Item -ItemType Directory -Path $run -Force | Out-Null
$runnerChecks = New-Object System.Collections.Generic.List[string]
function Add-RunnerCheck([string]$name, [bool]$ok, [string]$detail) {
    $line = "$(if ($ok) { 'PASS' } else { 'FAIL' }) [runner] ${name}: $detail"
    $script:runnerChecks.Add($line); Write-Host $line
}
function Get-Hashes([string]$dir) {
    $map = [ordered]@{}
    if (Test-Path -LiteralPath $dir) {
        Get-ChildItem -LiteralPath $dir -Recurse -File | Sort-Object FullName | ForEach-Object {
            $map[$_.FullName.Substring($dir.Length).TrimStart('\')] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    }
    return $map
}
function Format-Hashes($map) { ($map.Keys | ForEach-Object { "$($map[$_])  $_" }) -join "`n" }
function Same-Hashes($a, $b) { ($a.Count -eq $b.Count) -and -not ($a.Keys | Where-Object { $b[$_] -ne $a[$_] }) }

# ---- Lock ----
$lockOut = & py -3 $LockTool acquire --game $GamePath --session $Session --purpose "Crusader DE Handicap $buildVersion windowless self-test (plugin swap to plugins_archive, test configs, game run on a private desktop, restore)" --minutes 75 2>&1
if ($LASTEXITCODE -ne 0) { throw "Install lock not acquired: $lockOut" }
$token = ($lockOut | Select-Object -Last 1).ToString().Trim()
function Lock-Record([string]$summary) { & py -3 $LockTool record --game $GamePath --session $Session --summary $summary | Out-Null }
Write-Host "Lock acquired (session $Session); run folder $run"

function Get-SavesListing { (Get-ChildItem -LiteralPath (Join-Path $userData 'Saves') -File -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object { "$($_.Name)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join "`n" }
$liveArchived = Join-Path $archive "$PluginGuid.live-$stamp"
$moved = $false; $installed = $false; $haveBefore = $false
$game = $null; $windowHits = 0; $privateWindows = @{}; $endedAt = $null; $finalAt = $null
$oldApp = $env:SteamAppId; $oldGame = $env:SteamGameId
$result = Join-Path $run 'result.txt'
$userCfgDir = Join-Path $run 'userdata-before'
try {
    # ---- Before-state (inside the try: the lock is released whatever happens) ----
    $startedAt = Get-Date
    if (Get-Process -Name $processName -ErrorAction SilentlyContinue) { throw 'The game started while the lock was being taken; nothing was touched.' }
    $liveBefore = Get-Hashes $livePlugin
    $configBefore = Get-Hashes $configDir
    Set-Content -LiteralPath (Join-Path $run 'live-before.txt') -Value ("plugin:`n" + (Format-Hashes $liveBefore) + "`nconfig:`n" + (Format-Hashes $configBefore)) -Encoding utf8
    Copy-Item -LiteralPath $configDir -Destination (Join-Path $run 'config-before') -Recurse
    if (Test-Path -LiteralPath $bepLog) {
        Copy-Item -LiteralPath $bepLog -Destination (Join-Path $run 'LogOutput.before.log')
        if ($LogBackupDir) { New-Item -ItemType Directory -Path $LogBackupDir -Force | Out-Null; Copy-Item -LiteralPath $bepLog -Destination (Join-Path $LogBackupDir "LogOutput.before-$stamp.log") }
    }
    New-Item -ItemType Directory -Path $userCfgDir -Force | Out-Null
    $userFiles = @(Get-ChildItem -LiteralPath $userData -File -Filter '*.cfg' -ErrorAction SilentlyContinue)
    foreach ($f in $userFiles) { Copy-Item -LiteralPath $f.FullName -Destination $userCfgDir }
    $userBefore = @{}; foreach ($f in $userFiles) { $userBefore[$f.Name] = (Get-FileHash -LiteralPath $f.FullName).Hash }
    $savesBefore = Get-SavesListing
    $haveBefore = $true

    # ---- Swap in the build under test ----
    New-Item -ItemType Directory -Path $archive -Force | Out-Null
    if (Test-Path -LiteralPath $livePlugin) { Move-Item -LiteralPath $livePlugin -Destination $liveArchived; $moved = $true }
    Lock-Record "moved the installed $PluginGuid plugin folder to $liveArchived (put back after the run)"
    New-Item -ItemType Directory -Path $livePlugin | Out-Null
    $installed = $true
    foreach ($f in $PluginFiles) {
        $dest = Join-Path $livePlugin $f
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $Build $f) -Destination $dest
    }
    New-Item -ItemType Directory -Path $testPlugin | Out-Null
    Copy-Item -LiteralPath $selfTestDll -Destination $testPlugin
    Copy-Item -LiteralPath (Join-Path $repo 'tests\CrusaderDEHandicap.SelfTest\info.json') -Destination $testPlugin   # the Script Extender expects one
    [IO.File]::WriteAllText((Join-Path $configDir 'CrusaderDEHandicap_Upkeep.toml'), $upkeepToml.Replace("`r`n", "`n").Replace("`n", "`r`n"), $utf8)
    [IO.File]::WriteAllText((Join-Path $configDir 'CrusaderDEHandicap_ProductionCosts.toml'), $productionToml.Replace("`r`n", "`n").Replace("`n", "`r`n"), $utf8)
    [IO.File]::WriteAllText((Join-Path $configDir 'CrusaderDEHandicap_Settings.cfg'), $settingsCfg.Replace("`r`n", "`n").Replace("`n", "`r`n"), $utf8)
    $upkeepTestHash = (Get-FileHash -LiteralPath (Join-Path $configDir 'CrusaderDEHandicap_Upkeep.toml')).Hash
    $prodTestHash = (Get-FileHash -LiteralPath (Join-Path $configDir 'CrusaderDEHandicap_ProductionCosts.toml')).Hash
    Lock-Record "installed $PluginGuid $buildVersion (from $Build) and the test-only CrusaderDEHandicap.SelfTest plugin; wrote test values into BepInEx\config\CrusaderDEHandicap (originals copied to $run\config-before)"

    # ---- Run on a private desktop ----
    if (-not ('HiddenDesktopProcess' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'HiddenDesktopProcess.cs') }
    $arguments = '-batchmode -nosound -silent-crashes -hc-selftest "' + $result + '" -logFile "' + (Join-Path $run 'unity.log') + '"'
    $env:SteamAppId = '3024040'; $env:SteamGameId = '3024040'
    $launchAt = Get-Date
    $game = [HiddenDesktopProcess]::Start($exe, $arguments, $GamePath)
    $env:SteamAppId = $oldApp; $env:SteamGameId = $oldGame
    Write-Host "Game PID $($game.Pid) on private desktop $($game.DesktopName); Handicap $buildVersion, Script Extender $seVersion, APIShared $apiSharedVersion, UseApiSharedLifecycle $([bool]$ApiSharedLifecycle)"
    $deadline = $launchAt.AddSeconds($TimeoutSeconds)
    $lastNote = Get-Date
    while (-not $game.WaitForExit(250)) {
        $visible = $game.WindowsOnUserDesktop()
        if ($visible.Count -gt 0) {
            $windowHits++
            Set-Content -LiteralPath (Join-Path $run 'windows.txt') -Value ("WINDOW ON THE USER'S DESKTOP at $(Get-Date -Format o):`n" + ($visible -join "`n")) -Encoding utf8
            $game.Kill()
            throw "A window of the game appeared on the user's desktop; the game was stopped at once: $($visible -join '; ')"
        }
        # The Tweaker runner's check as well (MainWindowHandle looks at the caller's desktop, the user's when run in the foreground).
        $main = Get-Process -Id $game.Pid -ErrorAction SilentlyContinue
        if ($main -and $main.MainWindowHandle -ne [IntPtr]::Zero) {
            $windowHits++
            Set-Content -LiteralPath (Join-Path $run 'windows.txt') -Value ("MAIN WINDOW ON THE USER'S DESKTOP at $(Get-Date -Format o): handle $($main.MainWindowHandle) '$($main.MainWindowTitle)'") -Encoding utf8
            $game.Kill()
            throw "The game's main window appeared on the user's desktop; the game was stopped at once."
        }
        foreach ($w in $game.WindowsOnPrivateDesktop()) { $privateWindows[$w] = $true }
        if ((Get-Date) -gt $deadline) { $game.Kill(); throw "Timed out after $TimeoutSeconds s; see $run" }
        # The driver writes its final result, then asks the game to quit; a batch-mode quit can take minutes
        # (seen 2026-10-12: 9 min). One minute after a final result the runner ends its own process tree.
        if (-not $finalAt -and (Test-Path -LiteralPath $result) -and (Select-String -LiteralPath $result -Pattern '^END (PASS|FAIL) ' -Quiet)) { $finalAt = Get-Date }
        if ($finalAt -and ((Get-Date) - $finalAt).TotalSeconds -ge 60) { Write-Host 'Final result written 60 s ago and the game has not quit; ending its process tree.'; $game.Kill(); break }
        if (((Get-Date) - $lastNote).TotalSeconds -ge 60) {
            $lastNote = Get-Date
            $first = if (Test-Path -LiteralPath $result) { (Get-Content -LiteralPath $result -Tail 1) } else { 'no result yet' }
            Write-Host ("[{0:HH:mm:ss}] running {1:N0} s; last result line: {2}" -f (Get-Date), ((Get-Date) - $launchAt).TotalSeconds, $first)
        }
    }
    $endedAt = Get-Date
    Write-Host "Game exited with code $($game.ExitCode) after $([int]($endedAt - $launchAt).TotalSeconds) s"
}
finally {
    $env:SteamAppId = $oldApp; $env:SteamGameId = $oldGame
    if ($game) { $game.Dispose() }   # ends anything left in the job
    if (-not $endedAt) { $endedAt = Get-Date }
    Start-Sleep -Milliseconds 500
  if ($haveBefore) {
    if ($installed -and (Test-Path -LiteralPath $bepLog)) { Copy-Item -LiteralPath $bepLog -Destination (Join-Path $run 'LogOutput.log') }
    Copy-Item -LiteralPath $configDir -Destination (Join-Path $run 'config-after') -Recurse
    $upkeepAfterHash = (Get-FileHash -LiteralPath (Join-Path $configDir 'CrusaderDEHandicap_Upkeep.toml') -ErrorAction SilentlyContinue).Hash
    $prodAfterHash = (Get-FileHash -LiteralPath (Join-Path $configDir 'CrusaderDEHandicap_ProductionCosts.toml') -ErrorAction SilentlyContinue).Hash

    # ---- Put everything back ----
    $stampEnd = Get-Date -Format 'yyyyMMdd-HHmmss'
    if (Test-Path -LiteralPath $testPlugin) { Move-Item -LiteralPath $testPlugin -Destination (Join-Path $archive "CrusaderDEHandicap.SelfTest.bak.$stampEnd") }
    if ($installed -and (Test-Path -LiteralPath $livePlugin)) { Move-Item -LiteralPath $livePlugin -Destination (Join-Path $archive "$PluginGuid.test-$buildVersion.bak.$stampEnd") }
    if ($moved) { Move-Item -LiteralPath $liveArchived -Destination $livePlugin }
    $configNow = Get-Hashes $configDir
    foreach ($rel in $configBefore.Keys) {
        if ($configNow[$rel] -ne $configBefore[$rel]) { Copy-Item -LiteralPath (Join-Path (Join-Path $run 'config-before') $rel) -Destination (Join-Path $configDir $rel) -Force }
    }
    foreach ($rel in @($configNow.Keys)) {
        if (-not $configBefore.Contains($rel)) {
            $dest = Join-Path (Join-Path $run 'config-created') $rel
            New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
            Move-Item -LiteralPath (Join-Path $configDir $rel) -Destination $dest
        }
    }
    $userRestored = @()
    foreach ($f in $userFiles) {
        $now = (Get-FileHash -LiteralPath $f.FullName -ErrorAction SilentlyContinue).Hash
        if ($now -ne $userBefore[$f.Name]) { Copy-Item -LiteralPath (Join-Path $userCfgDir $f.Name) -Destination $f.FullName -Force; $userRestored += $f.Name }
    }
    $liveAfter = Get-Hashes $livePlugin
    $configAfter = Get-Hashes $configDir
    Set-Content -LiteralPath (Join-Path $run 'live-after.txt') -Value ("plugin:`n" + (Format-Hashes $liveAfter) + "`nconfig:`n" + (Format-Hashes $configAfter)) -Encoding utf8
    $samePlugin = Same-Hashes $liveBefore $liveAfter
    $sameConfig = Same-Hashes $configBefore $configAfter
    Lock-Record "self-test run $run ended: test plugin folders moved to $archive (*.bak.$stampEnd); the user's $PluginGuid folder is back (identical: $samePlugin); configs put back (identical: $sameConfig)"
  }
    & py -3 $LockTool release --game $GamePath --token $token | Out-Null
    Write-Host "Lock released. User plugin identical: $samePlugin; configs identical: $sameConfig"
}

# ---- Runner checks and overall verdict ----
Add-RunnerCheck 'No game window on the user''s desktop' ($windowHits -eq 0) "window checks every 250 ms over the job's processes: $windowHits hits; windows the game created on its private desktop: $(if ($privateWindows.Count) { ($privateWindows.Keys | Sort-Object) -join '; ' } else { 'none' })"
Add-RunnerCheck '#9 the Upkeep file with a syntax error is not rewritten' ($upkeepAfterHash -eq $upkeepTestHash) "SHA256 as written by the runner $upkeepTestHash, after the run $upkeepAfterHash"
Add-RunnerCheck 'The user''s Handicap plugin folder is back, byte for byte' $samePlugin "$($liveBefore.Count) files, SHA256 compared (live-before.txt / live-after.txt)"
Add-RunnerCheck 'The user''s Handicap configs are back, byte for byte' $sameConfig "$($configBefore.Count) files, SHA256 compared"
$savesAfter = Get-SavesListing
Add-RunnerCheck 'The user''s Saves folder is untouched' ($savesAfter -eq $savesBefore) "$(($savesBefore -split "`n").Count) files listed before and after (name, size, time)"
$runnerChecks.Add("NOTE [runner] Production costs TOML (valid for 1.3.7+): $(if ($prodAfterHash -ne $prodTestHash) { 'rewritten by the mod (comments refreshed)' } else { 'not rewritten' }); game user files put back after the run: $(if ($userRestored.Count) { $userRestored -join ', ' } else { 'none needed' })")
$runnerChecks.Add("NOTE [runner] run $($startedAt.ToString('yyyy-MM-dd HH:mm:ss')) to $($endedAt.ToString('yyyy-MM-dd HH:mm:ss')); Handicap $buildVersion; Script Extender $seVersion; APIShared $apiSharedVersion; UseApiSharedLifecycle $(if ($ApiSharedLifecycle) { 'true' } else { 'false (default)' })")

$driver = if (Test-Path -LiteralPath $result) { Get-Content -LiteralPath $result } else { @('FAIL', 'FAIL the driver wrote no result file') }
$ok = ($driver[0] -eq 'PASS') -and -not ($runnerChecks | Where-Object { $_.StartsWith('FAIL') })
$overall = @("OVERALL $(if ($ok) { 'PASS' } else { 'FAIL' })") + $runnerChecks + @('', '--- driver (result.txt) ---') + $driver
Set-Content -LiteralPath (Join-Path $run 'overall.txt') -Value $overall -Encoding utf8
$overall | Select-Object -First 1
Write-Host "Evidence: $run"
if (-not $ok) { exit 1 }
