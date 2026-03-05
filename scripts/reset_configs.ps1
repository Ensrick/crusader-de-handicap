# scripts/reset_configs.ps1
#
# PURPOSE: Delete all generated CrusaderDEHandicap config files so they are
#          regenerated fresh on the next game launch.
#
# USAGE:
#   .\scripts\reset_configs.ps1                    # Delete all 3 config files
#   .\scripts\reset_configs.ps1 -GamePath "D:\Games\SHCDE"
#
# PARAMETERS:
#   -GamePath   Override Steam game install path
#

param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition"
)

$configDir = Join-Path $GamePath "BepInEx\config\CrusaderDEHandicap"

if (-not (Test-Path $configDir)) {
    Write-Host "Config directory not found: $configDir" -ForegroundColor Yellow
    exit 0
}

Write-Host "=== Resetting CrusaderDEHandicap Configs ===" -ForegroundColor Cyan
Write-Host "Config dir: $configDir" -ForegroundColor Gray
Write-Host ""

$files = @(
    "CrusaderDEHandicap_Settings.cfg",
    "CrusaderDEHandicap_ProductionCosts.toml",
    "CrusaderDEHandicap_Upkeep.toml"
)

$deleted = 0
$skipped = 0

foreach ($file in $files) {
    $path = Join-Path $configDir $file
    if (Test-Path $path) {
        Remove-Item $path -Force
        Write-Host "  Deleted: $file" -ForegroundColor Green
        $deleted++
    } else {
        Write-Host "  Missing: $file" -ForegroundColor Gray
        $skipped++
    }
}

Write-Host ""
Write-Host "Done. Deleted=$deleted, Already missing=$skipped" -ForegroundColor Cyan
Write-Host "Launch the game to regenerate all configs." -ForegroundColor Gray
