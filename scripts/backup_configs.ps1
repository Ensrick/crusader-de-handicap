# scripts/backup_configs.ps1
#
# PURPOSE: Back up the CrusaderDEHandicap config files to a named or timestamped folder.
#          Read-only on the game side: the backup is written OUTSIDE the game folder,
#          to <repo>\.config-backups\<name>\ (git-ignored).
#
# USAGE:
#   .\scripts\backup_configs.ps1                        # Timestamp backup (e.g. 2026-03-02_143022)
#   .\scripts\backup_configs.ps1 -Name "pre-v1.1"       # Named backup
#   .\scripts\backup_configs.ps1 -GamePath "D:\Games\SHCDE"
#
# PARAMETERS:
#   -Name        Optional name for the backup folder (defaults to timestamp)
#   -GamePath    Override Steam game install path (configs are read from its BepInEx\config)
#   -BackupRoot  Override where backups are written (default: <repo>\.config-backups)
#
# Restoring is manual: with the game closed, copy the files you want back into
# BepInEx\config\CrusaderDEHandicap\ yourself. No script here overwrites or deletes live configs.
#

param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition",
    [string]$Name = "",
    [string]$BackupRoot = ""
)

$configDir = Join-Path $GamePath "BepInEx\config\CrusaderDEHandicap"
if (-not $BackupRoot) { $BackupRoot = Join-Path (Resolve-Path (Join-Path $PSScriptRoot '..')).Path '.config-backups' }

if (-not (Test-Path $configDir)) {
    Write-Host "Config directory not found: $configDir" -ForegroundColor Red
    exit 1
}

if ($Name -eq "") {
    $Name = Get-Date -Format "yyyy-MM-dd_HHmmss"
}

$dest = Join-Path $BackupRoot $Name

if (Test-Path $dest) {
    Write-Host "Backup '$Name' already exists: $dest" -ForegroundColor Red
    Write-Host "Choose a different name." -ForegroundColor Yellow
    exit 1
}

New-Item -ItemType Directory -Path $dest -Force | Out-Null

Write-Host "=== Backing Up CrusaderDEHandicap Configs ===" -ForegroundColor Cyan
Write-Host "Backup name: $Name" -ForegroundColor White
Write-Host "Destination: $dest" -ForegroundColor Gray
Write-Host ""

$files = @(
    "CrusaderDEHandicap_Settings.cfg",
    "CrusaderDEHandicap_ProductionCosts.toml",
    "CrusaderDEHandicap_Upkeep.toml"
)

$copied = 0
$missing = 0

foreach ($file in $files) {
    $src = Join-Path $configDir $file
    if (Test-Path $src) {
        Copy-Item $src (Join-Path $dest $file)
        Write-Host "  Backed up: $file" -ForegroundColor Green
        $copied++
    } else {
        Write-Host "  Missing:   $file" -ForegroundColor Gray
        $missing++
    }
}

Write-Host ""
Write-Host "Done. Copied=$copied, Missing=$missing" -ForegroundColor Cyan
