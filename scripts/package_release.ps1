# scripts/package_release.ps1
#
# PURPOSE: Stage the latest plugin + config files and pack them into the release zip.
#
# USAGE:
#   .\scripts\package_release.ps1
#   .\scripts\package_release.ps1 -GamePath "D:\Games\SHCDE"
#   .\scripts\package_release.ps1 -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
#
# PARAMETERS:
#   -GamePath     Override Steam game install path
#   -StagingPath  Override staging/release folder path
#

param(
    [string]$GamePath    = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$StagingPath = "D:\Game Mods\Stronghold\Crusader DE Handicap"
)

$gamePlugin = Join-Path $GamePath    "BepInEx\plugins\CrusaderDEHandicap"
$gameConfig = Join-Path $GamePath    "BepInEx\config\CrusaderDEHandicap"

$stagingBepInEx = Join-Path $StagingPath "BepInEx"
$stagingPlugin  = Join-Path $StagingPath "BepInEx\plugins\CrusaderDEHandicap"
$stagingConfig  = Join-Path $StagingPath "BepInEx\config\CrusaderDEHandicap"
$zipPath        = Join-Path $StagingPath "Crusader DE Handicap.zip"

Write-Host "=== CrusaderDEHandicap Package Release ===" -ForegroundColor Cyan
Write-Host ""

# --- Validate sources ---
if (-not (Test-Path $gamePlugin)) {
    Write-Host "Plugin folder not found: $gamePlugin" -ForegroundColor Red
    exit 1
}
if (-not (Test-Path $gameConfig)) {
    Write-Host "Config folder not found: $gameConfig" -ForegroundColor Red
    exit 1
}

# --- Copy plugin folder ---
Write-Host "Copying plugin..." -ForegroundColor White
if (Test-Path $stagingPlugin) {
    Remove-Item $stagingPlugin -Recurse -Force
}
Copy-Item $gamePlugin $stagingPlugin -Recurse -Force
Write-Host "  plugins\CrusaderDEHandicap\" -ForegroundColor Green

# --- Copy config folder (excluding Backups subfolder) ---
Write-Host "Copying config..." -ForegroundColor White
if (Test-Path $stagingConfig) {
    Remove-Item $stagingConfig -Recurse -Force
}
Copy-Item $gameConfig $stagingConfig -Recurse -Force

# Remove Backups folder if it got copied (user-specific, not for distribution)
$stagingBackups = Join-Path $stagingConfig "Backups"
if (Test-Path $stagingBackups) {
    Remove-Item $stagingBackups -Recurse -Force
    Write-Host "  (excluded Backups subfolder)" -ForegroundColor Gray
}
Write-Host "  config\CrusaderDEHandicap\" -ForegroundColor Green

# --- Pack BepInEx folder into zip ---
Write-Host ""
Write-Host "Packing zip..." -ForegroundColor White

if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}

# Compress-Archive needs the contents to sit under BepInEx\ in the zip.
# We compress the BepInEx folder itself so the zip root contains BepInEx\.
Compress-Archive -Path $stagingBepInEx -DestinationPath $zipPath -CompressionLevel Optimal

$zipSize = [math]::Round((Get-Item $zipPath).Length / 1KB, 1)
Write-Host "  $zipPath ($zipSize KB)" -ForegroundColor Green

Write-Host ""
Write-Host "Done. Users can extract '$([System.IO.Path]::GetFileName($zipPath))' directly into their game folder." -ForegroundColor Cyan
