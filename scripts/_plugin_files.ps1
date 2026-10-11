# scripts/_plugin_files.ps1
#
# PURPOSE: The single list of files that make up the shipped plugin folder
#          (BepInEx/plugins/CrusaderDEHandicap/). Dot-sourced by package_release.ps1 and install.ps1.
#          Anything else in the build output (pdb, xml docs) is neither packaged nor installed.
#
# Paths are relative to the plugin folder (and to the build output folder bin\<Configuration>\).

$script:PluginGuid  = 'CrusaderDEHandicap'
$script:RepoRoot    = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$script:PluginFiles = @(
    'CrusaderDEHandicap.dll',
    'CrusaderDEHandicap.dll.config',
    'info.json',
    'Tomlyn.dll',
    'Override\Assets\GUI\Sprites\CrusaderDEHandicap.png'
)
