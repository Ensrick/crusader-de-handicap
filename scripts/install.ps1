# scripts/install.ps1
#
# PURPOSE: Install a build into the game: <GamePath>\BepInEx\plugins\CrusaderDEHandicap\.
#          The ONLY script in this repo that writes into the game folder.
#
# USAGE:
#   .\scripts\install.ps1                      # refuses; lists what -Install would copy
#   .\scripts\install.ps1 -Install             # installs bin\Release\
#   .\scripts\install.ps1 -Install -BuildDir bin\Debug
#
# RULES (the game install is shared with other mods and other work sessions):
#   - Install only with the game closed, from a committed build, while holding the shared game
#     install lock: acquire the lock, record a journal entry, run this script, release the lock,
#     then run the ABI check. This script does NOT take the lock itself.
#   - It refuses without -Install and refuses while the game is running. It never starts, stops or
#     kills a process.
#   - It copies only the whitelisted plugin files (_plugin_files.ps1). Every file it replaces is
#     first copied to <repo>\.install-backups\<timestamp>-v<old version>\ (outside the game, so
#     BepInEx never loads a backup copy).
#   - It never touches BepInEx\config (user configs).
#
# EXIT CODES: 0 = installed, 1 = refused / failed
#

param(
    [switch]$Install,
    [string]$BuildDir = "",
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition"
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot '_plugin_files.ps1')

if (-not $BuildDir) { $BuildDir = Join-Path $script:RepoRoot 'bin\Release' }
if (-not [IO.Path]::IsPathRooted($BuildDir)) { $BuildDir = Join-Path $script:RepoRoot $BuildDir }
$pluginsDir = Join-Path $GamePath 'BepInEx\plugins'
$targetDir  = Join-Path $pluginsDir $script:PluginGuid

Write-Host "=== Installing CrusaderDEHandicap ===" -ForegroundColor Cyan
Write-Host "  From: $BuildDir" -ForegroundColor Gray
Write-Host "  To  : $targetDir" -ForegroundColor Gray

foreach ($rel in $script:PluginFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $BuildDir $rel))) {
        Write-Host "Missing in build output: $rel (build first: .\scripts\build.ps1)" -ForegroundColor Red
        exit 1
    }
}

if (-not $Install) {
    Write-Host ""
    Write-Host "Refusing: pass -Install to write into the game folder." -ForegroundColor Yellow
    Write-Host "Install only with the game closed and while holding the shared game install lock." -ForegroundColor Yellow
    Write-Host "Would copy:" -ForegroundColor Gray
    foreach ($rel in $script:PluginFiles) { Write-Host "  $rel" -ForegroundColor Gray }
    exit 1
}

if (-not (Test-Path -LiteralPath $pluginsDir)) {
    Write-Host "BepInEx plugins folder not found: $pluginsDir" -ForegroundColor Red
    exit 1
}
# Hard guard: only the plugin folder is ever a target, never BepInEx\config.
$fullTarget = [IO.Path]::GetFullPath($targetDir)
if ($fullTarget -match '\\BepInEx\\config(\\|$)' -or (Split-Path $fullTarget -Leaf) -ne $script:PluginGuid) {
    Write-Host "Refusing: target $fullTarget is not BepInEx\plugins\$script:PluginGuid." -ForegroundColor Red
    exit 1
}
# Read-only check; this script never stops the game.
if (Get-Process -Name 'Stronghold Crusader Definitive Edition' -ErrorAction SilentlyContinue) {
    Write-Host "Refusing: Stronghold Crusader DE is running. Close the game, then install again." -ForegroundColor Red
    exit 1
}

$oldVersion = 'none'
$oldInfo = Join-Path $targetDir 'info.json'
if (Test-Path -LiteralPath $oldInfo) {
    try { $oldVersion = (Get-Content -LiteralPath $oldInfo -Raw | ConvertFrom-Json).Version } catch { $oldVersion = 'unknown' }
}
$backupDir = Join-Path $script:RepoRoot (".install-backups\" + (Get-Date -Format 'yyyyMMdd-HHmmss') + "-v$oldVersion")

foreach ($rel in $script:PluginFiles) {
    $src  = Join-Path $BuildDir $rel
    $dest = Join-Path $targetDir $rel
    if (Test-Path -LiteralPath $dest) {
        $bak = Join-Path $backupDir $rel
        New-Item -ItemType Directory -Path (Split-Path $bak -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $dest -Destination $bak
    }
    New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
    Copy-Item -LiteralPath $src -Destination $dest -Force
}

$newVersion = (Get-Content -LiteralPath (Join-Path $targetDir 'info.json') -Raw | ConvertFrom-Json).Version
Write-Host ""
Write-Host "Installed $newVersion (replaced $oldVersion). Replaced files backed up to: $backupDir" -ForegroundColor Green
Write-Host "SHA256 of installed files (for the install journal):" -ForegroundColor Gray
foreach ($rel in $script:PluginFiles) {
    $h = (Get-FileHash -LiteralPath (Join-Path $targetDir $rel) -Algorithm SHA256).Hash
    Write-Host "  $h  $rel"
}
Write-Host "Release the install lock and run the ABI check now." -ForegroundColor Yellow
