# scripts/workshop.ps1
#
# PURPOSE: Publish CrusaderDEHandicap to the Steam Workshop (Stronghold Crusader DE, app 3024040) as a
#          Script Extender Workshop mod: stage the plugin folder + info.json + preview, pack it into a .map
#          with the SHCDE-SE Workshop Packager, and upload it with shcde-workshop-uploader (repos\
#          shcde-workshop-uploader; pdengine.steamugc.tool's flags, but it hangs on any "[SE]" title).
#          Ported from the Crusader DE Tweaker's ship.ps1 workshop stage and workshop_description.ps1.
#
# DRY RUN IS THE DEFAULT. Without -Publish it runs the preflight, stages and packs the .map locally
# (under <repo>\bin\workshop\, git-ignored) and prints the exact uploader command; nothing is sent to
# Steam. -Publish uploads, and needs an explicit -Version naming the release (the per-version go).
#
# TITLE RULE: the Workshop title must be "[SE] <Mod Name>" (default "[SE] Handicap"). Every Script
# Extender mod on the SHCDE Workshop is titled this way; the preflight refuses any other title.
#
# MODES:
#   create       -WorkshopId "": makes a new item with -Visibility. The new item id is printed and
#                written to the receipt. Done once: the live item is 3819758251 (2026-10-14, 1.3.8).
#   update       (default, item 3819758251): new content + title + description + preview + change note.
#   description  -DescriptionOnly: title + description only, no content.
#
# USAGE:
#   .\scripts\build.ps1; .\scripts\workshop.ps1                  # dry run (prints the uploader command)
#   .\scripts\workshop.ps1 -Version 1.3.8 -Publish               # the real upload
#   .\scripts\workshop.ps1 -DescriptionOnly                      # dry run of a page-text update
#   .\scripts\workshop.ps1 -DescriptionOnly -Version 1.3.8 -Publish
#
# PARAMETERS:
#   -Publish          Upload for real (default: dry run). Requires -Version.
#   -Version          Release version (default: repo info.json). Must equal info.json, Plugin.cs
#                     PluginInfo.Version and the built bin\Release\info.json.
#   -WorkshopId       Existing item id (default 3819758251, "[SE] Handicap"; "" = create a new item)
#   -Title            Workshop title, must start with "[SE] " (default "[SE] Handicap")
#   -Visibility       Public (default), FriendsOnly, Private or Unlisted; create mode only
#   -DescriptionOnly  Update title + description only (needs -WorkshopId)
#   -Description      Description file, <= 8000 chars, first line names the version
#                     (default workshop\workshop-description.txt)
#   -Preview          Preview image, <= 1 MB (default workshop\steam-preview.png)
#   -Force            Upload again although bin\workshop\receipt-<version>.json exists
#   -SteamAppId, -PackagerExe, -UploaderExe, -SteamDir   Tool locations (defaults below)
#   -VerifyTimeoutSec How long -Publish waits for workshop_log.txt + the Web API to agree (default 300)
#
# VERIFIED BY: the .map's zip lists every staged file at its path and size (every run), then with
# -Publish: Steam\logs\workshop_log.txt "Uploaded new content ... for item <id>" after the
# start (never the tool's own "Upload finished"), and Web API GetPublishedFileDetails file_size == .map
# size and title == -Title. Receipt: bin\workshop\receipt-<version>.json.
#
# It never writes into the game folder, never starts a process other than the packager and (with
# -Publish) the uploader, and never deletes: a previous stage folder is renamed to stage.bak.<timestamp>.
#
# EXIT CODES:
#   0 = dry run complete, or upload verified
#   1 = preflight, staging, upload or verification failed
#

param(
    [switch]$Publish,
    [string]$Version = "",
    [string]$WorkshopId = "3819758251",
    [string]$Title = "[SE] Handicap",
    [ValidateSet('Public', 'FriendsOnly', 'Private', 'Unlisted')]
    [string]$Visibility = "Public",
    [switch]$DescriptionOnly,
    [string]$Description = "",
    [string]$Preview = "",
    [switch]$Force,
    [string]$SteamAppId  = "3024040",
    # Defaults: sibling checkouts next to this repository (resolved from this script's folder).
    [string]$PackagerExe = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\_shcdese_v1.31.0\packager\SHCDESE.WorkshopPackager.exe')),
    [string]$UploaderExe = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\shcde-workshop-uploader\bin\Release\publish\shcde-workshop-uploader.exe')),
    [string]$SteamDir    = "C:\Program Files (x86)\Steam",
    [int]$VerifyTimeoutSec = 300
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot '_plugin_files.ps1')

$ChangelogUrl = 'https://www.nexusmods.com/strongholdcrusaderdefinitiveedition/mods/102?tab=files'
$DetailsApi   = 'https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/'
$buildDir     = Join-Path $script:RepoRoot 'bin\Release'
$wsDir        = Join-Path $script:RepoRoot 'bin\workshop'
$wsRoot       = Join-Path $wsDir 'stage'
$wsStage      = Join-Path $wsRoot "$script:PluginGuid-Workshop"
$wsUpload     = Join-Path $wsRoot 'upload'          # holds ONLY the .map: the uploader ships the whole folder
$map          = Join-Path $wsUpload "$script:PluginGuid.map"
$repoInfoPath = Join-Path $script:RepoRoot 'info.json'
if (-not $Description) { $Description = Join-Path $script:RepoRoot 'workshop\workshop-description.txt' }
if (-not $Preview)     { $Preview     = Join-Path $script:RepoRoot 'workshop\steam-preview.png' }
$repoVersion = (Get-Content -LiteralPath $repoInfoPath -Raw | ConvertFrom-Json).Version
if (-not $Version) { $Version = $repoVersion }
$mode = if ($DescriptionOnly) { 'description' } elseif ($WorkshopId) { 'update' } else { 'create' }
$receipt = Join-Path $wsDir "receipt-$Version.json"

# ---------------------------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------------------------

# Run a native command: Code, Out (stdout lines), Err (stderr lines). EAP is relaxed locally because
# Windows PowerShell 5.1 turns redirected native stderr into terminating errors under 'Stop'.
function Invoke-Exe([scriptblock]$Block) {
    $ErrorActionPreference = 'Continue'
    $all = @(& $Block 2>&1)
    $code = $LASTEXITCODE
    $err = @($all | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" } | Where-Object { $_ -ne '' })
    $out = @($all | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" } | Where-Object { $_ -ne '' })
    return [pscustomobject]@{ Code = $code; Out = $out; Err = $err }
}

function Move-Aside([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $null }
    $dest = "$Path.bak.$(Get-Date -Format 'yyyyMMdd-HHmmss')"
    Move-Item -LiteralPath $Path -Destination $dest
    return $dest
}

# The CHANGELOG block for $Version. Header "1.3.8 - Title (2026-10-12, #11):"; the entry runs to the
# next line that starts in column 0 (every bullet is indented 7 spaces), version or not.
function Get-ChangelogEntry([string]$Version) {
    $lines = @(Get-Content -LiteralPath (Join-Path $script:RepoRoot 'CHANGELOG.md') -Encoding UTF8)
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match ('^' + [regex]::Escape($Version) + ' - ')) { $start = $i; break }
    }
    if ($start -lt 0) { return $null }
    $end = $lines.Count
    for ($j = $start + 1; $j -lt $lines.Count; $j++) {
        if ($lines[$j] -match '^\S') { $end = $j; break }
    }
    $title = $lines[$start] -replace '\s*\(\d{4}-\d{2}-\d{2}[^)]*\)\s*:?\s*$', '' -replace ':\s*$', ''
    $body = ''
    if ($end -gt $start + 1) { $body = ($lines[($start + 1)..($end - 1)] | ForEach-Object { $_ -replace '^\s{7}', '' }) -join "`n" }
    return [pscustomobject]@{ Title = $title; Body = $body.Trim() }
}

# Steam Workshop "Change Notes" text: a CHANGELOG entry converted from Markdown to Steam BBCode
# (bullets -> [list][*], **bold** -> [b], `code` -> plain), capped under Steam's 8000-char limit.
# Same rules as the Tweaker's _release_common.ps1 ConvertTo-SteamChangeNote.
function ConvertTo-SteamChangeNote([string]$Version, [string]$Title, [string]$Body, [string]$ChangelogUrl) {
    $out = New-Object System.Collections.Generic.List[string]
    $head = if ($Title.StartsWith($Version)) { $Title } else { "$Version - $Title" }
    $out.Add("[b]$head[/b]")
    $inList = $false
    foreach ($raw in (($Body -replace "`r", '') -split "`n")) {
        $line = $raw.Trim()
        if (-not $line) { continue }
        $line = [regex]::Replace($line, '\*\*(.+?)\*\*', '[b]$1[/b]')
        $line = $line -replace '`', ''
        if ($line -match '^[-*]\s+(.*)$') {
            if (-not $inList) { $out.Add('[list]'); $inList = $true }
            $out.Add("[*]$($Matches[1])")
        } else {
            if ($inList) { $out.Add('[/list]'); $inList = $false }
            $out.Add($line)
        }
    }
    if ($inList) { $out.Add('[/list]') }
    $note = ($out -join "`n")
    if ($note.Length -gt 7900) { $note = $note.Substring(0, 7900) + "`n... full notes: $ChangelogUrl" }
    return $note
}

# One argument as a PowerShell literal, so the printed command can be pasted as is.
function Format-PsArg([string]$a) {
    if ($a -match '^[\w\-.:\\/]+$') { return $a }
    return "'" + ($a -replace "['\u2018\u2019\u201A\u201B]", '$0$0') + "'"
}

# Entries (Name, Size) of the zip the packager writes at the end of the .map. The .map is the game map
# packager\data\template.map with that zip extended; its offsets count from the zip's start inside the
# map, which .NET's ZipArchive cannot open, so the central directory is read here directly.
function Get-MapEntries([string]$Path) {
    $b = [IO.File]::ReadAllBytes($Path)
    $eocd = -1
    for ($i = $b.Length - 22; $i -ge [math]::Max(0, $b.Length - 65557); $i--) {
        if ([BitConverter]::ToUInt32($b, $i) -eq 0x06054b50) { $eocd = $i; break }
    }
    if ($eocd -lt 0) { throw "$Path has no zip end-of-central-directory record" }
    $count = [BitConverter]::ToUInt16($b, $eocd + 10)
    $pos = $eocd - [BitConverter]::ToUInt32($b, $eocd + 12)
    $entries = @()
    for ($n = 0; $n -lt $count; $n++) {
        if ($pos -lt 0 -or [BitConverter]::ToUInt32($b, $pos) -ne 0x02014b50) { throw "$Path central directory entry $n is unreadable" }
        $nameLen = [BitConverter]::ToUInt16($b, $pos + 28)
        $entries += [pscustomobject]@{
            Name = [Text.Encoding]::UTF8.GetString($b, $pos + 46, $nameLen)
            Size = [BitConverter]::ToUInt32($b, $pos + 24)
        }
        $pos += 46 + $nameLen + [BitConverter]::ToUInt16($b, $pos + 30) + [BitConverter]::ToUInt16($b, $pos + 32)
    }
    return $entries
}

function Get-ItemDetails([string]$Id) {
    $r = Invoke-RestMethod -Method Post -Uri $DetailsApi -Body @{ itemcount = 1; 'publishedfileids[0]' = $Id }
    return $r.response.publishedfiledetails[0]
}

function Get-HeadSha {
    $r = Invoke-Exe { git -C $script:RepoRoot rev-parse HEAD }
    if ($r.Code -ne 0) { return $null }
    return ($r.Out -join '').Trim()
}

function Fail([string]$Message) {
    Write-Host "[FAIL] $Message" -ForegroundColor Red
    exit 1
}

# ---------------------------------------------------------------------------------------------
# Preflight (nothing is staged, packed or sent until every check passes)
# ---------------------------------------------------------------------------------------------

$runKind = if ($Publish) { 'PUBLISH' } else { 'DRY RUN (nothing is sent to Steam)' }
Write-Host "=== CrusaderDEHandicap Workshop $mode $Version - $runKind ===" -ForegroundColor Cyan

$problems = @(); $warnings = @()

if (-not $Title.StartsWith('[SE] ') -or $Title.Trim().Length -le 5) {
    $problems += "Workshop title '$Title' must be '[SE] <Mod Name>': every Script Extender mod on the SHCDE Workshop is titled with the '[SE] ' prefix"
}
if ($Title.Length -gt 128) { $problems += "Workshop title is $($Title.Length) chars (Steam cap 128)" }
if ($Publish -and -not $PSBoundParameters.ContainsKey('Version')) { $problems += '-Publish requires an explicit -Version <x.y.z> naming the release' }
if ($DescriptionOnly -and -not $WorkshopId) { $problems += '-DescriptionOnly needs -WorkshopId (there is no item to update yet)' }
if ($WorkshopId -and $WorkshopId -notmatch '^\d+$') { $problems += "-WorkshopId '$WorkshopId' is not a number" }
if ($mode -ne 'create' -and $PSBoundParameters.ContainsKey('Visibility')) { $warnings += "-Visibility is used only when creating an item; ignored in $mode mode" }

# Version: -Version == info.json == Plugin.cs (== built info.json, checked with the build below).
if ($Version -ne $repoVersion) { $problems += "-Version $Version != repo info.json Version $repoVersion" }
$pv = Select-String -LiteralPath (Join-Path $script:RepoRoot 'Plugin.cs') -Pattern 'const string Version = "([^"]+)"'
if (-not $pv) { $problems += 'PluginInfo.Version not found in Plugin.cs' }
elseif ($pv.Matches[0].Groups[1].Value -ne $Version) { $problems += "Plugin.cs PluginInfo.Version $($pv.Matches[0].Groups[1].Value) != $Version" }

# Description: exists, <= 8000 chars (-z fails with k_EResultInvalidParam above it), first line names the version.
if (-not (Test-Path -LiteralPath $Description)) { $problems += "missing Workshop description: $Description" }
else {
    $desc = [IO.File]::ReadAllText($Description)
    if ($desc.Length -gt 8000) { $problems += "Workshop description is $($desc.Length) chars (Steam cap 8000)" }
    $first = ($desc -split "`r?`n")[0]
    if ($first -notmatch ('(?<![\d.])' + [regex]::Escape($Version) + '(?!\.?\d)')) {
        $problems += "Workshop description first line '$first' does not name $Version"
    }
}

if (-not $DescriptionOnly) {
    # Preview: exists, <= 1 MB (Steam's preview limit).
    if (-not (Test-Path -LiteralPath $Preview)) { $problems += "missing preview image: $Preview" }
    elseif ((Get-Item -LiteralPath $Preview).Length -gt 1MB) { $problems += "preview image is $((Get-Item -LiteralPath $Preview).Length) bytes (Steam cap 1 MB = 1048576)" }

    if (-not (Test-Path -LiteralPath $PackagerExe)) { $problems += "missing tool: $PackagerExe" }

    # Build: every shipped file present, built info.json == $Version, Manifest 1 (BepInEx mod).
    $missing = @($script:PluginFiles | Where-Object { -not (Test-Path -LiteralPath (Join-Path $buildDir $_)) })
    if ($missing.Count) { $problems += "no complete build in $buildDir (missing: $($missing -join ', ')); run .\scripts\build.ps1" }
    else {
        $built = Get-Content -LiteralPath (Join-Path $buildDir 'info.json') -Raw | ConvertFrom-Json
        if ($built.Version -ne $Version) { $problems += "built bin\Release\info.json Version $($built.Version) != $Version; rebuild" }
        if ($built.Manifest -ne 1) { $problems += "built info.json Manifest is '$($built.Manifest)', must be 1 (BepInEx mod)" }
        if ($built.GUID -ne $script:PluginGuid) { $problems += "built info.json GUID '$($built.GUID)' != $script:PluginGuid" }
    }

    $entry = Get-ChangelogEntry $Version
    if (-not $entry -or -not $entry.Body) { $problems += "CHANGELOG.md has no '$Version - ...' entry" }
}
if (-not (Test-Path -LiteralPath $UploaderExe)) { $problems += "missing tool: $UploaderExe" }

if ($Publish -and -not $DescriptionOnly) {
    if ((Test-Path -LiteralPath $receipt) -and -not $Force) { $problems += "$receipt exists: $Version was already uploaded (-Force to upload again)" }
    if ($mode -eq 'create') {
        # Never create a second item: once one exists, its id belongs in -WorkshopId.
        foreach ($rf in @(Get-ChildItem -LiteralPath $wsDir -Filter 'receipt-*.json' -ErrorAction SilentlyContinue)) {
            $item = (Get-Content -LiteralPath $rf.FullName -Raw | ConvertFrom-Json).Item
            if ($item) { $problems += "an item was already created ($item, $($rf.Name)); pass -WorkshopId $item (and make it the default)" }
        }
    }
}

$dirty = Invoke-Exe { git -C $script:RepoRoot status --porcelain }
if ($dirty.Code -eq 0 -and $dirty.Out.Count) { $warnings += "working tree has $($dirty.Out.Count) uncommitted change(s); the receipt's git HEAD will not describe them" }

foreach ($w in $warnings) { Write-Host "  [WARN] $w" -ForegroundColor Yellow }
if ($problems.Count) {
    foreach ($p in $problems) { Write-Host "  [PREFLIGHT] $p" -ForegroundColor Red }
    Fail "preflight: $($problems.Count) problem(s); nothing staged or sent"
}
Write-Host "  [OK] preflight: title '$Title', version $Version (info.json = Plugin.cs$(if (-not $DescriptionOnly) { ' = build' })), description $($desc.Length) chars" -ForegroundColor Green

# ---------------------------------------------------------------------------------------------
# Stage + pack (local), uploader arguments
# ---------------------------------------------------------------------------------------------

New-Item -ItemType Directory -Force -Path $wsDir | Out-Null
$old = Move-Aside $wsRoot
if ($old) { Write-Host "  (previous stage moved aside: $old)" -ForegroundColor Gray }
New-Item -ItemType Directory -Force -Path $wsRoot | Out-Null
$descCopy = Join-Path $wsRoot 'workshop-description.txt'   # the uploader reads this snapshot
Copy-Item -LiteralPath $Description -Destination $descCopy

if ($DescriptionOnly) {
    $upArgs = @('-v', '-a', $SteamAppId, '-i', $WorkshopId, '-u', '-k', $Title, '-z', $descCopy)
} else {
    # <stage>\CrusaderDEHandicap-Workshop\BepInEx\plugins\CrusaderDEHandicap\<plugin files> + info.json + steam-preview.png
    $pluginDir = Join-Path $wsStage "BepInEx\plugins\$script:PluginGuid"
    foreach ($rel in $script:PluginFiles) {
        $dest = Join-Path $pluginDir $rel
        New-Item -ItemType Directory -Force -Path (Split-Path $dest -Parent) | Out-Null
        Copy-Item -LiteralPath (Join-Path $buildDir $rel) -Destination $dest
    }
    Copy-Item -LiteralPath (Join-Path $buildDir 'info.json') -Destination (Join-Path $wsStage 'info.json')
    $previewCopy = Join-Path $wsStage 'steam-preview.png'
    Copy-Item -LiteralPath $Preview -Destination $previewCopy

    New-Item -ItemType Directory -Force -Path $wsUpload | Out-Null
    $pk = Invoke-Exe { & $PackagerExe -s $wsStage -o $map }
    if ($pk.Code -ne 0 -or -not (Test-Path -LiteralPath $map)) { Fail "WorkshopPackager failed (exit $($pk.Code)): $(($pk.Err + $pk.Out) -join ' ')" }
    $extra = @(Get-ChildItem -LiteralPath $wsUpload -Force | Where-Object { $_.FullName -ne $map })
    if ($extra.Count) { Fail "upload dir must contain ONLY the .map; also found: $($extra.Name -join ', ')" }
    $mapLen = (Get-Item -LiteralPath $map).Length

    # The .map must hold every staged file at its path, same size (template entries such as preview.png may sit beside them).
    $mapEntries = @(Get-MapEntries $map)
    $bad = @()
    foreach ($f in Get-ChildItem -LiteralPath $wsStage -Recurse -File) {
        $rel = $f.FullName.Substring($wsStage.Length + 1).Replace('\', '/')
        $e = @($mapEntries | Where-Object { $_.Name -eq $rel })
        if (-not $e.Count) { $bad += "$rel missing" } elseif ($e[0].Size -ne $f.Length) { $bad += "$rel is $($e[0].Size) bytes, staged $($f.Length)" }
    }
    if ($bad.Count) { Fail ".map content check: $($bad -join '; ')" }
    Write-Host "  [OK] staged $wsStage; packed $map ($mapLen bytes, $($mapEntries.Count) zip entries, every staged file inside)" -ForegroundColor Green

    $note = ConvertTo-SteamChangeNote -Version $Version -Title $entry.Title -Body $entry.Body -ChangelogUrl $ChangelogUrl
    if ($mode -eq 'create') {
        $upArgs = @('-v', '-a', $SteamAppId, '-n', '-k', $Title, '-z', $descCopy, '-s', $wsUpload, '-o', $previewCopy, '-h', $Visibility, '-c', $note)
    } else {
        $upArgs = @('-v', '-a', $SteamAppId, '-i', $WorkshopId, '-u', '-k', $Title, '-z', $descCopy, '-s', $wsUpload, '-o', $previewCopy, '-c', $note)
    }
}

# Windows PowerShell 5.1 (and pwsh before 7.3) mangle embedded double quotes in native arguments.
if ($PSVersionTable.PSVersion -lt [version]'7.3' -and @($upArgs | Where-Object { $_ -match '"' }).Count) {
    $msg = 'an uploader argument contains a double quote, which this PowerShell passes wrongly; run with pwsh 7.3+'
    if ($Publish) { Fail $msg } else { Write-Host "  [WARN] $msg" -ForegroundColor Yellow }
}

$cmd = '& ' + (Format-PsArg $UploaderExe) + ' ' + (($upArgs | ForEach-Object { Format-PsArg $_ }) -join ' ')
if (-not $Publish) {
    Write-Host ""
    Write-Host "Uploader command (not run):" -ForegroundColor Yellow
    Write-Host $cmd
    Write-Host ""
    $target = if ($mode -eq 'create') { "a NEW item ($Visibility)" } else { "item $WorkshopId" }
    if ($mode -eq 'description') {
        Write-Host "Would verify: GetPublishedFileDetails title == '$Title' and description == $Description." -ForegroundColor Yellow
    } else {
        Write-Host "Would verify: $SteamDir\logs\workshop_log.txt '[AppID $SteamAppId] Uploaded new content ... for item <id>' + GetPublishedFileDetails file_size == $mapLen and title == '$Title'." -ForegroundColor Yellow
    }
    Write-Host "DRY RUN complete: $mode of $target not performed. Upload with: .\scripts\workshop.ps1 -Version $Version -Publish$(if ($WorkshopId) { " -WorkshopId $WorkshopId" })$(if ($DescriptionOnly) { ' -DescriptionOnly' })" -ForegroundColor Cyan
    exit 0
}

# ---------------------------------------------------------------------------------------------
# Upload (public) + verify from ground truth, not the tool's own "Upload finished"
# ---------------------------------------------------------------------------------------------

$start = Get-Date
Write-Host "  uploading ($mode)..." -ForegroundColor Cyan
$up = Invoke-Exe { & $UploaderExe @upArgs }
($up.Out + $up.Err) | Out-Host
if ($up.Code -ne 0) { Fail "uploader exit $($up.Code)" }

if ($mode -eq 'description') {
    $norm = { param($s) (($s -replace "`r", '') -replace '\s+', ' ').Trim() }
    $deadline = $start.AddSeconds($VerifyTimeoutSec)
    do {
        $d = $null
        try { $d = Get-ItemDetails $WorkshopId } catch { }
        if ($d -and $d.result -eq 1 -and $d.title -eq $Title -and (& $norm $d.description) -eq (& $norm $desc)) {
            Write-Host "[OK] item ${WorkshopId}: live title '$Title' and description ($($d.description.Length) chars) match" -ForegroundColor Green
            exit 0
        }
        Start-Sleep -Seconds 15
    } while ((Get-Date) -lt $deadline)
    Fail "item ${WorkshopId}: live title/description do not match after $VerifyTimeoutSec s (Steam may still be caching; check before re-running)"
}

$itemId = $WorkshopId
if ($mode -eq 'create') {
    # The uploader prints "Updating Item: <id> As <title>" after creating the item; workshop_log.txt confirms it below.
    $m = [regex]::Match(($up.Out -join "`n"), '(?:Updating Item:|Created)\D{0,40}?(\d{8,})')
    if ($m.Success) { $itemId = $m.Groups[1].Value }
}

$log = Join-Path $SteamDir 'logs\workshop_log.txt'
$logRx = '^\[(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\] \[AppID ' + [regex]::Escape($SteamAppId) + '\] Uploaded new content.*for item (\d+)'
$logOk = $false; $d = $null
$deadline = $start.AddSeconds($VerifyTimeoutSec)
do {
    if (-not $logOk -and (Test-Path -LiteralPath $log)) {
        $ids = @()
        foreach ($l in (Get-Content -LiteralPath $log -Tail 400)) {
            if ($l -match $logRx -and [datetime]::ParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss', $null) -ge $start.AddSeconds(-5)) { $ids += $Matches[2] }
        }
        $ids = @($ids | Select-Object -Unique)
        if ($itemId) { $logOk = ($ids -contains $itemId) }
        elseif ($ids.Count -eq 1) { $itemId = $ids[0]; $logOk = $true }
        elseif ($ids.Count -gt 1) { Fail "workshop_log.txt shows uploads for several items since ${start}: $($ids -join ', '); cannot tell which one was created" }
    }
    if ($itemId) {
        try { $d = Get-ItemDetails $itemId } catch { $d = $null }
    }
    if ($logOk -and $d -and $d.result -eq 1 -and [int64]$d.file_size -eq $mapLen -and $d.title -eq $Title) { break }
    Start-Sleep -Seconds 15
} while ((Get-Date) -lt $deadline)

if ($mode -eq 'create' -and $itemId) {
    Write-Host ""
    Write-Host "############################################################" -ForegroundColor Magenta
    Write-Host "  NEW WORKSHOP ITEM ID: $itemId" -ForegroundColor Magenta
    Write-Host "  Make it the -WorkshopId default in scripts\workshop.ps1." -ForegroundColor Magenta
    Write-Host "############################################################" -ForegroundColor Magenta
    Write-Host ""
}
if (-not $itemId) { Fail "no item id: neither the uploader output nor $log names the new item" }
if (-not $logOk)  { Fail "no '[AppID $SteamAppId] Uploaded new content ... for item $itemId' in $log since $start" }
if (-not $d -or $d.result -ne 1) { Fail "Web API GetPublishedFileDetails has no details for item $itemId (result $(if ($d) { $d.result }); a Private / FriendsOnly item is invisible to this anonymous call)" }
if ([int64]$d.file_size -ne $mapLen) { Fail "Web API file_size $($d.file_size) != .map size $mapLen" }
if ($d.title -ne $Title) { Fail "Web API title '$($d.title)' != '$Title'" }

$data = [ordered]@{ Item = $itemId; Mode = $mode; Version = $Version; Title = $Title; MapBytes = $mapLen; ApiFileSize = [int64]$d.file_size; Time = (Get-Date).ToString('s'); Head = Get-HeadSha }
[IO.File]::WriteAllText($receipt, ($data | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
Write-Host "[OK] item $itemId ($mode): workshop_log 'Uploaded new content' + API file_size $($d.file_size) == .map + title '$Title'. Receipt: $receipt" -ForegroundColor Green
Write-Host "Restart Steam fully before testing the Workshop copy (Steam re-downloads a self-authored item only on restart)." -ForegroundColor Yellow
exit 0
