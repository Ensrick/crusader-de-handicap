# scripts/package_release.ps1
#
# PURPOSE: Pack the deployed plugin into the release zip.
#
# The zip contains ONLY the plugin folder (whitelisted files). Config files are deliberately NOT
# shipped: the plugin generates any missing config on first launch, and a config inside the zip
# would overwrite every user's own settings when they extract an update over their install.
#
# USAGE:
#   .\scripts\package_release.ps1
#   .\scripts\package_release.ps1 -GamePath "D:\Games\SHCDE"
#   .\scripts\package_release.ps1 -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
#
# PARAMETERS:
#   -GamePath     Override Steam game install path (the plugin is read from its plugins folder)
#   -StagingPath  Override release folder path (the zip is written there; an older zip is renamed
#                 to .bak.v<old version>, never deleted)
#

param(
    [string]$GamePath    = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$StagingPath = "D:\Game Mods\Stronghold\Crusader DE Handicap"
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$gamePlugin = Join-Path $GamePath "BepInEx\plugins\CrusaderDEHandicap"
$zipPath    = Join-Path $StagingPath "Crusader DE Handicap.zip"
$repoInfo   = Join-Path $PSScriptRoot "..\info.json"

# Plugin-relative files that ship. Anything else in the plugin folder (pdb, xml docs, backups) is left out.
$whitelist = @(
    'CrusaderDEHandicap.dll',
    'CrusaderDEHandicap.dll.config',
    'info.json',
    'Tomlyn.dll',
    'Override\Assets\GUI\Sprites\CrusaderDEHandicap.png'
)

Write-Host "=== CrusaderDEHandicap Package Release ===" -ForegroundColor Cyan

# --- Validate sources ---
foreach ($rel in $whitelist) {
    $p = Join-Path $gamePlugin $rel
    if (-not (Test-Path -LiteralPath $p)) { Write-Host "Missing plugin file: $p" -ForegroundColor Red; exit 1 }
}
$version = (Get-Content -LiteralPath $repoInfo -Raw | ConvertFrom-Json).Version
$deployedVersion = (Get-Content -LiteralPath (Join-Path $gamePlugin 'info.json') -Raw | ConvertFrom-Json).Version
$dllVersion = (Get-Item -LiteralPath (Join-Path $gamePlugin 'CrusaderDEHandicap.dll')).VersionInfo.FileVersion
if ($deployedVersion -ne $version) {
    Write-Host "Deployed info.json is $deployedVersion but the repo says $version - build/deploy first." -ForegroundColor Red; exit 1
}
Write-Host "  Version $version (repo = deployed info.json; DLL FileVersion $dllVersion)" -ForegroundColor Gray

# --- Move an older zip aside (never delete) ---
if (-not (Test-Path -LiteralPath $StagingPath)) { New-Item -ItemType Directory -Path $StagingPath | Out-Null }
if (Test-Path -LiteralPath $zipPath) {
    $oldVersion = 'unknown'
    try {
        $z = [IO.Compression.ZipFile]::OpenRead($zipPath)
        $e = $z.Entries | Where-Object { $_.FullName -eq 'BepInEx/plugins/CrusaderDEHandicap/info.json' } | Select-Object -First 1
        if ($e) { $r = New-Object IO.StreamReader($e.Open()); $oldVersion = ($r.ReadToEnd() | ConvertFrom-Json).Version; $r.Dispose() }
        $z.Dispose()
    } catch { }
    $bak = "$zipPath.bak.v$oldVersion"
    if (Test-Path -LiteralPath $bak) { $bak = "$bak.$(Get-Date -Format yyyyMMdd-HHmmss)" }
    Move-Item -LiteralPath $zipPath -Destination $bak
    Write-Host "  (previous zip moved aside: $bak)" -ForegroundColor Gray
}

# --- Pack (forward-slash entry names; zip root = BepInEx/) ---
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    foreach ($rel in $whitelist) {
        $entry = 'BepInEx/plugins/CrusaderDEHandicap/' + ($rel -replace '\\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $gamePlugin $rel), $entry, 'Optimal') | Out-Null
    }
} finally { $zip.Dispose() }

# --- Verify ---
$z = [IO.Compression.ZipFile]::OpenRead($zipPath)
$names = @($z.Entries | ForEach-Object FullName); $z.Dispose()
if ($names.Count -ne $whitelist.Count -or @($names | Where-Object { $_ -like 'BepInEx/config/*' }).Count) {
    Write-Host "Zip verification failed: $($names -join ', ')" -ForegroundColor Red; exit 1
}
$zipSize = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB, 1)
Write-Host "  $zipPath ($zipSize KB, $($names.Count) files, no config)" -ForegroundColor Green
Write-Host "Done. Users extract '$([IO.Path]::GetFileName($zipPath))' into their game folder; their configs are untouched." -ForegroundColor Cyan
