# Scripts - CrusaderDEHandicap

Development and release automation scripts.

Ground rules for every script here:

- Builds write to `bin\<Configuration>\` inside the repository, never into the game folder.
- No script starts, stops or kills a process, except `test_headless.ps1`, which starts the game windowless and stops only the process tree it started.
- No script deletes or overwrites the game's config files (`BepInEx\config\CrusaderDEHandicap\`), except `test_headless.ps1`, which writes test values for one run and puts every file back byte for byte afterwards.
- `install.ps1` (only with `-Install`) and `test_headless.ps1` (for one run, under the game install lock) are the only scripts that write into the game folder.

---

## In-game self-test

### `test_headless.ps1`
**Windowless in-game test of a build, one whole cycle under the shared game install lock.**

```powershell
.\scripts\build.ps1
msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release
.\scripts\test_headless.ps1 -Session "<your session name>"
.\scripts\test_headless.ps1 -Build "<folder of another build>" -LogBackupDir "<folder>"
```

- Refuses while the game is running, without Steam, with the BepInEx console on, with the Crusader DE Tweaker installed, or while another session holds the install lock (`shcde-byzantine-mod\tools\game_install\install_lock.py`; every game-folder change is recorded in its journal).
- Moves the installed Handicap folder to `BepInEx\plugins_archive\CrusaderDEHandicap.live-<stamp>`, installs the build and the test-only driver plugin `tests\CrusaderDEHandicap.SelfTest` (never shipped), writes the test config values, and starts the game with `-batchmode -hc-selftest` on a private desktop inside a kill-on-close job (`HiddenDesktopProcess.cs`): no window of the game or of a child process can appear on your screen, and the runner also stops the run if one ever shows up there.
- Afterwards, always: the test plugin folders go to `BepInEx\plugins_archive\*.bak.<stamp>`, your Handicap folder comes back, every config file is put back byte for byte, and the hashes are compared with the ones taken before.
- Run it in the foreground (one run takes 2 to 12 minutes). A Tweaker self-test started from a background session once showed a game window for about 25 s (2026-10-11); this runner's private desktop keeps windows off your screen either way, and it also stops the run if the game's main window ever shows up on your desktop.
- What the driver checks (one real custom skirmish, a save and load into the run folder, a second mission) is listed at the top of `tests\CrusaderDEHandicap.SelfTest\HeadlessSelfTest.cs`.
- Evidence: `logs\selftest-<stamp>\` (git-ignored): `overall.txt` (first line `OVERALL PASS` or `OVERALL FAIL`), `result.txt`, `LogOutput.log`, `unity.log`, the configs before and after.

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
