# scripts/package_release.ps1
#
# PURPOSE: Pack a build into the release zip.
#
# The zip contains ONLY the plugin folder (whitelisted files, see _plugin_files.ps1). Config files are
# deliberately NOT shipped: the plugin generates any missing config on first launch, and a config
# inside the zip would overwrite every user's own settings when they extract an update over their
# install. The zip is packed from the build output, never from the game folder.
#
# USAGE:
#   .\scripts\package_release.ps1
#   .\scripts\package_release.ps1 -BuildDir bin\Release
#   .\scripts\package_release.ps1 -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
#
# PARAMETERS:
#   -BuildDir     Build output to pack (default: <repo>\bin\Release)
#   -StagingPath  Override release folder path (the zip is written there; an older zip is renamed
#                 to .bak.v<old version>, never deleted)
#

param(
    [string]$BuildDir    = "",
    [string]$StagingPath = "D:\Game Mods\Stronghold\Crusader DE Handicap"
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot '_plugin_files.ps1')

if (-not $BuildDir) { $BuildDir = Join-Path $script:RepoRoot 'bin\Release' }
if (-not [IO.Path]::IsPathRooted($BuildDir)) { $BuildDir = Join-Path $script:RepoRoot $BuildDir }
$zipPath  = Join-Path $StagingPath "Crusader DE Handicap.zip"
$repoInfo = Join-Path $script:RepoRoot "info.json"

Write-Host "=== CrusaderDEHandicap Package Release ===" -ForegroundColor Cyan
Write-Host "  From: $BuildDir" -ForegroundColor Gray

# --- Validate sources ---
foreach ($rel in $script:PluginFiles) {
    $p = Join-Path $BuildDir $rel
    if (-not (Test-Path -LiteralPath $p)) { Write-Host "Missing plugin file: $p (build first)" -ForegroundColor Red; exit 1 }
}
$version      = (Get-Content -LiteralPath $repoInfo -Raw | ConvertFrom-Json).Version
$builtVersion = (Get-Content -LiteralPath (Join-Path $BuildDir 'info.json') -Raw | ConvertFrom-Json).Version
$dllVersion   = (Get-Item -LiteralPath (Join-Path $BuildDir 'CrusaderDEHandicap.dll')).VersionInfo.FileVersion
if ($builtVersion -ne $version) {
    Write-Host "Built info.json is $builtVersion but the repo says $version - rebuild first." -ForegroundColor Red; exit 1
}
Write-Host "  Version $version (repo = built info.json; DLL FileVersion $dllVersion)" -ForegroundColor Gray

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
    foreach ($rel in $script:PluginFiles) {
        $entry = 'BepInEx/plugins/CrusaderDEHandicap/' + ($rel -replace '\\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $BuildDir $rel), $entry, 'Optimal') | Out-Null
    }
} finally { $zip.Dispose() }

# --- Verify ---
$z = [IO.Compression.ZipFile]::OpenRead($zipPath)
$names = @($z.Entries | ForEach-Object FullName); $z.Dispose()
if ($names.Count -ne $script:PluginFiles.Count -or @($names | Where-Object { $_ -like 'BepInEx/config/*' }).Count) {
    Write-Host "Zip verification failed: $($names -join ', ')" -ForegroundColor Red; exit 1
}
$zipSize = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1KB, 1)
Write-Host "  $zipPath ($zipSize KB, $($names.Count) files, no config)" -ForegroundColor Green
Write-Host "Done. Users extract '$([IO.Path]::GetFileName($zipPath))' into their game folder; their configs are untouched." -ForegroundColor Cyan
