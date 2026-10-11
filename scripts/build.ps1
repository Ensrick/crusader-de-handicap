# scripts/build.ps1
#
# PURPOSE: Build the CrusaderDEHandicap BepInEx plugin (restore + build).
#
# USAGE:
#   .\scripts\build.ps1                         # Release build
#   .\scripts\build.ps1 -Configuration Debug
#   .\scripts\build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition"
#
# OUTPUT:
#   <repo>\bin\<Configuration>\  (the build never writes into the game folder; install with install.ps1)
#
# PARAMETERS:
#   -Configuration  Release (default) or Debug
#   -GameDir        Game install the references are read from (default: the csproj default, the
#                   standard Steam location)
#
# EXIT CODES:
#   0 = Build succeeded
#   1 = Build failed
#

param(
    [string]$Configuration = "Release",
    [string]$GameDir = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project  = Join-Path $repoRoot 'CrusaderDEHandicap.csproj'
$outDir   = Join-Path $repoRoot "bin\$Configuration"

Write-Host "=== Building CrusaderDEHandicap ($Configuration) ===" -ForegroundColor Cyan

$props = @("/p:Configuration=$Configuration")
if ($GameDir) { $props += "/p:GameDir=$GameDir" }

# Find MSBuild (Visual Studio or Build Tools); fall back to dotnet build.
$msbuildPath = $null
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhere) {
    $msbuildPath = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
}

if ($msbuildPath -and (Test-Path $msbuildPath)) {
    Write-Host "Using MSBuild: $msbuildPath" -ForegroundColor Gray
    & $msbuildPath $project -restore /t:Build /v:minimal /nologo @props
} else {
    Write-Host "MSBuild not found. Using dotnet build..." -ForegroundColor Yellow
    dotnet build $project --nologo -v minimal @props
}
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed!" -ForegroundColor Red
    exit 1
}

$dllPath = Join-Path $outDir 'CrusaderDEHandicap.dll'
if (-not (Test-Path $dllPath)) {
    Write-Host "Build completed but DLL not found at: $dllPath" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "Build successful: $dllPath ($((Get-Item $dllPath).Length) bytes)" -ForegroundColor Green
Write-Host "Install into the game only with the game closed: .\scripts\install.ps1 -Install" -ForegroundColor Gray
