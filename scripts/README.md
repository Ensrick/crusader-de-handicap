# Scripts - CrusaderDEHandicap

Development and release automation scripts.

Ground rules for every script here:

- Builds write to `bin\<Configuration>\` inside the repository, never into the game folder.
- No script starts, stops or kills a process. `test_headless.ps1` hands the windowless self-test to the shcde-byzantine-mod self-test runner, which alone starts the game (since 2026-12-04).
- No script here deletes or overwrites the game's config files (`BepInEx\config\CrusaderDEHandicap\`); during a self-test the runner writes the test values for one run and puts every file back byte for byte.
- `install.ps1` (only with `-Install`) and `test_headless.ps1 -Build` (for one run, through the runner repository's ABI installer, rolled back by receipt afterwards) are the only scripts here that write into the game folder.

---

## In-game self-test

### `test_headless.ps1`
**Windowless in-game test of the installed Handicap, or of a build installed for the run, through the shcde-byzantine-mod self-test runner (scenario H1).**

```powershell
.\scripts\build.ps1
msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release
.\scripts\test_headless.ps1 -WorkLogClaim "<your WORK_LOG.md claim line>"                        # the installed Handicap
.\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release                           # this build, installed for the run, then rolled back
.\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release -ApiSharedLifecycle       # 1.3.10+: UseApiSharedLifecycle = true for the run
.\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release -DryRun                   # installer and runner preflight and plans only
```

- Since 2026-12-04 this script does not start the game itself (ISSUES SELFTEST-OWNLAUNCH-01 in shcde-byzantine-mod). It
  calls `tools\selftest\run_headless.ps1 -Scenario H1` of a shcde-byzantine-mod checkout (not public; a sibling folder of
  this repository by default, else `-ByzantineRepo <folder>` or the `BYZANTINE_REPO` environment variable) with this
  repository's driver DLL (`-HandicapDriver`). The runner brings the WORK_LOG claim, the runner lock, memory admission with
  a job memory cap and kill floors, the private desktop, the restore of the game folder, the game's user folder and
  Documents\SHCDE, and the Saves and user Maps checks.
- H1 installs the test-only driver plugin `tests\CrusaderDEHandicap.SelfTest` (never shipped) for one run and archives it
  afterwards, writes the three test configs (the same bytes this script used to write; the runner keeps them in
  `tools/selftest/h1_handicap`, in sync with `HeadlessSelfTest.Upkeep.cs` and `.Costs.cs`), checks #9 (the Upkeep file
  with a syntax error is not rewritten) and puts your files back byte for byte. It refuses with the Crusader DE Tweaker
  installed. The driver itself still quits the game at its end; the runner holds that quit until it has read the result.
- `-Build <folder>` tests a build that is not installed. The build's plugin files (`_plugin_files.ps1`) that differ from
  the installed ones go into a new-files bundle (`bin\h1-install\<stamp>`, git-ignored) and are installed by that
  checkout's `tools\abi\install_abi_migration.py`: game closed, no self-test run active, install lock, every replaced
  file kept in `BepInEx\plugins_archive\abi-migration-<stamp>`, AbiCheck over the whole plugin set, install journal and
  a receipt in its `runtime\abi\receipts`. H1 then runs in the foreground, and the install is rolled back by
  `tools\abi\rollback_abi_migration.py --receipt <receipt>` whatever the result. If the rollback refuses (for example the
  game is still running), the script prints that command and exits 1. Identical files are not installed. Not with
  `-Detach`. A run of H1 took 79 s (2026-12-04).
- `-ApiSharedLifecycle`, `-TimeoutSeconds` (default: the runner's H1 1200 s) and `-EvidenceRoot` are passed through to
  the runner. `-Session`, `-LockTool` and `-LogBackupDir` are gone (the runner owns the lock and the logs).
- What the driver checks (one real custom skirmish, a save and load into the run folder, a second mission) is listed at
  the top of `tests\CrusaderDEHandicap.SelfTest\HeadlessSelfTest.cs`.
- Evidence: the runner's run folder `<shcde-byzantine-mod>\_work\selftest\run-<stamp>\` (`overall.txt`, `result.txt`,
  `hc-result.txt`, `LogOutput.log`, `unity.log`, the configs as written and at the end). First live run through the
  runner: 2026-12-04, Handicap 1.3.9, OVERALL PASS (34 PASS, 0 FAIL, 1 SKIP: the APIShared adapter that 1.3.9 does not
  have).

---

## Release Pipeline

### `release.ps1`
**Build, then pack the release zip.**

```powershell
.\scripts\release.ps1
.\scripts\release.ps1 -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
```

**Steps (in order):**
1. `build.ps1` - Release build into `bin\Release\`
2. `package_release.ps1` - pack `bin\Release\` into the release zip (plugin files only, no configs)

It does not install, launch the game or upload anything. Publishing the zip is a separate, manual step.

---

### `workshop.ps1`
**Steam Workshop publish as a Script Extender Workshop mod. Dry run by default.**

```powershell
.\scripts\build.ps1; .\scripts\workshop.ps1                  # dry run: preflight, stage + .map, prints the uploader command
.\scripts\workshop.ps1 -Version 1.3.8 -Publish               # the real upload (only with the author's go for that version)
.\scripts\workshop.ps1 -DescriptionOnly -WorkshopId <id>     # title + page text only (dry run; add -Version <x.y.z> -Publish)
```

- **Title: `[SE] Handicap`.** Every Script Extender mod on the SHCDE Workshop is titled `[SE] <Mod Name>`; the preflight refuses a title without the `[SE] ` prefix.
- Preflight, before anything is staged: `-Version` = `info.json` = `Plugin.cs` `PluginInfo.Version` = the built `bin\Release\info.json` (Manifest 1); `workshop\workshop-description.txt` exists, is at most 8000 characters and names the version on its first line; `workshop\steam-preview.png` exists and is at most 1 MB; a CHANGELOG entry for the version; packager and uploader present. `-Publish` also needs an explicit `-Version`.
- Stage, in `bin\workshop\stage\` (git-ignored; the previous one is renamed to `stage.bak.<timestamp>`): `CrusaderDEHandicap-Workshop\` holds `BepInEx\plugins\CrusaderDEHandicap\` (the `_plugin_files.ps1` list from `bin\Release\`), `info.json` and `steam-preview.png`; the SE Workshop Packager packs it into `upload\CrusaderDEHandicap.map`, the only file in `upload\` (the uploader sends the whole folder). The .map is the packager's template game map with a zip at its end; the script reads that zip's directory and checks that every staged file is inside at the same size.
- Change note: the version's CHANGELOG entry in Steam BBCode.
- The `-WorkshopId` default is the live item 3819758251 (`[SE] Handicap`, created 2026-10-14 with 1.3.8): it updates content, title, description, preview and change note. `-WorkshopId ""` creates a new item (`-Visibility`, default Public) and prints the new id.
- `-Publish` verifies from Steam, not from the uploader's own "Upload finished": `Steam\logs\workshop_log.txt` must show `Uploaded new content ... for item <id>` after the start, and the Web API must report the .map size and the title. Receipt: `bin\workshop\receipt-<version>.json`. It refuses to upload a version that has a receipt (`-Force` to repeat) and to create a second item.
- After an upload, restart Steam fully before testing the Workshop copy (Steam re-downloads a self-authored item only on restart).

---

## Individual Scripts

### `build.ps1`
Restores NuGet packages (Tomlyn) and builds with MSBuild (found through vswhere), falling back to `dotnet build`.

```powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Configuration Debug
.\scripts\build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Stronghold Crusader Definitive Edition"
```

Output: `bin\<Configuration>\CrusaderDEHandicap.dll` (plus `info.json`, `Tomlyn.dll`, the `.dll.config` and the icon under `Override\`).

The game folder (`GameDir`) is only read, for the BepInEx, Script Extender and Unity references. The default is the standard Steam location; override it with `-GameDir`, `/p:GameDir=...` or a `GameDir` environment variable.

---

### `package_release.ps1`
Packs a build output folder into the release zip. The file list lives in `_plugin_files.ps1`; config files are never shipped, so extracting an update never overwrites a user's settings. An older zip is renamed to `.bak.v<old version>`, never deleted.

```powershell
.\scripts\package_release.ps1
.\scripts\package_release.ps1 -BuildDir bin\Release -StagingPath "E:\Mods\Stronghold\Crusader DE Handicap"
```

---

### `install.ps1`
Copies a build into `<game>\BepInEx\plugins\CrusaderDEHandicap\`.

```powershell
.\scripts\install.ps1            # refuses; lists what would be copied
.\scripts\install.ps1 -Install   # installs bin\Release\
```

- Refuses without `-Install`, and refuses while the game is running (it never stops the game).
- Copies only the whitelisted plugin files; never touches `BepInEx\config`.
- Backs up every file it replaces to `.install-backups\<timestamp>-v<old version>\` in the repo (git-ignored).
- The game install is shared with other mods and work sessions: install only with the game closed and while holding the shared game install lock (acquire, record a journal entry, install, release), then run the ABI check. The script does not take the lock itself.

---

### `backup_configs.ps1`
Copies the three config files to `.config-backups\<name>\` in the repo (git-ignored). Read-only on the game side.

```powershell
.\scripts\backup_configs.ps1                  # timestamp name
.\scripts\backup_configs.ps1 -Name "pre-v1.1" # named backup
```

Restoring is manual: with the game closed, copy the files back into `BepInEx\config\CrusaderDEHandicap\`.

---

### Retired

`retired\reset_configs.ps1.bak.v1.2.2` and `retired\restore_configs.ps1.bak.v1.2.2` deleted or overwrote the live config files for the old release flow (which launched the game to regenerate default configs). The release zip has shipped no configs since 1.2.2's packaging change, so they are no longer used. Kept for reference only.
