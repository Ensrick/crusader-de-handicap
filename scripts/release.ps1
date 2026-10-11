# scripts/release.ps1
#
# PURPOSE: Release pipeline for CrusaderDEHandicap: build, then pack the release zip.
#
# It never starts, stops or kills a process and never reads, writes or deletes the game's config
# files. It does not install into the game (that is install.ps1 -Install) and does not upload
# anything; publishing the zip is a separate, manual step.
#
# USAGE:
#   .\scripts\release.ps1
#   .\scripts\release.ps1 -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
#   .\scripts\release.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition"
#
# STEPS:
#   1. Build    - build.ps1 (Release) into <repo>\bin\Release
#   2. Package  - package_release.ps1 packs bin\Release into the release zip (no config files)
#
# PARAMETERS:
#   -GameDir      Game install the build reads its references from (default: the csproj default)
#   -StagingPath  Folder the zip is written to (default: package_release.ps1's default)
#

param(
    [string]$GameDir = "",
    [string]$StagingPath = ""
)

$ErrorActionPreference = "Stop"
$ScriptsDir = $PSScriptRoot

Write-Host ""
Write-Host "=======================================" -ForegroundColor Cyan
Write-Host "  CrusaderDEHandicap Release Pipeline  " -ForegroundColor Cyan
Write-Host "=======================================" -ForegroundColor Cyan
Write-Host ""

# --- Step 1: Build ---
Write-Host "[1/2] Building..." -ForegroundColor Yellow
$buildArgs = @{ Configuration = 'Release' }
if ($GameDir) { $buildArgs.GameDir = $GameDir }
& (Join-Path $ScriptsDir "build.ps1") @buildArgs
if ($LASTEXITCODE -ne 0) { Write-Host "BUILD FAILED. Aborting." -ForegroundColor Red; exit 1 }
Write-Host ""

# --- Step 2: Package release ---
Write-Host "[2/2] Packaging release..." -ForegroundColor Yellow
$packageArgs = @{}
if ($StagingPath) { $packageArgs.StagingPath = $StagingPath }
& (Join-Path $ScriptsDir "package_release.ps1") @packageArgs
if ($LASTEXITCODE -ne 0) { Write-Host "PACKAGE FAILED. Aborting." -ForegroundColor Red; exit 1 }

Write-Host ""
Write-Host "=======================================" -ForegroundColor Green
Write-Host "  Release pipeline complete!           " -ForegroundColor Green
Write-Host "=======================================" -ForegroundColor Green
