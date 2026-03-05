# scripts/build.ps1
#
# PURPOSE: Build the CrusaderDEHandicap BepInEx plugin using MSBuild.
#
# USAGE:
#   .\scripts\build.ps1                    # Standard release build
#   .\scripts\build.ps1 -Configuration Debug
#
# OUTPUT:
#   DLL built directly to: {GamePath}\BepInEx\plugins\CrusaderDEHandicap\CrusaderDEHandicap.dll
#
# EXIT CODES:
#   0 = Build succeeded
#   1 = Build failed
#

param(
    [string]$Configuration = "Release",
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Stronghold Crusader Definitive Edition"
)

$ErrorActionPreference = "Stop"

Write-Host "=== Building CrusaderDEHandicap ===" -ForegroundColor Cyan
Write-Host ""

# Find MSBuild
$msbuildPath = $null
$vsPaths = @(
    "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
    "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe"
)

foreach ($path in $vsPaths) {
    if (Test-Path $path) {
        $msbuildPath = $path
        break
    }
}

if ($null -eq $msbuildPath) {
    Write-Host "MSBuild not found. Trying dotnet build..." -ForegroundColor Yellow
    dotnet build --configuration $Configuration
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Build failed!" -ForegroundColor Red
        exit 1
    }
} else {
    Write-Host "Using MSBuild: $msbuildPath" -ForegroundColor Gray
    Write-Host "Configuration: $Configuration" -ForegroundColor Gray
    Write-Host ""

    Write-Host "Restoring NuGet packages..." -ForegroundColor Yellow
    & $msbuildPath /t:Restore /p:Configuration=$Configuration CrusaderDEHandicap.csproj | Out-Null

    Write-Host "Building project..." -ForegroundColor Yellow
    & $msbuildPath /t:Build /p:Configuration=$Configuration CrusaderDEHandicap.csproj

    if ($LASTEXITCODE -ne 0) {
        Write-Host "Build failed!" -ForegroundColor Red
        exit 1
    }
}

$dllPath = Join-Path $GamePath "BepInEx\plugins\CrusaderDEHandicap\CrusaderDEHandicap.dll"

if (Test-Path $dllPath) {
    $dllSize = (Get-Item $dllPath).Length
    Write-Host ""
    Write-Host "Build successful!" -ForegroundColor Green
    Write-Host "  DLL: $dllPath ($dllSize bytes)" -ForegroundColor Green

    $infoJsonSource = Join-Path $PSScriptRoot "..\info.json"
    $infoJsonDest   = Join-Path $GamePath "BepInEx\plugins\CrusaderDEHandicap\info.json"
    if (Test-Path $infoJsonSource) {
        Copy-Item $infoJsonSource $infoJsonDest -Force
        Write-Host "  Copied info.json to plugin folder." -ForegroundColor Green
    }
} else {
    Write-Host "Build completed but DLL not found at expected path!" -ForegroundColor Red
    Write-Host "  Expected: $dllPath" -ForegroundColor Red
    exit 1
}
