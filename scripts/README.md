# Scripts — CrusaderDEHandicap

Development and release automation scripts.

---

## Release Pipeline

### `release.ps1` ⭐
**The main script. Runs the full release pipeline end-to-end.**

```powershell
.\scripts\release.ps1                        # auto-named backup
.\scripts\release.ps1 -BackupName "pre-v1.1" # named backup
```

**Steps (in order):**
1. `build.ps1` — compile plugin DLL
2. `backup_configs.ps1` — save your current configs
3. `reset_configs.ps1` — delete live configs
4. `launch_game.ps1` (from crusader-de-tweaker) — start game, wait for init, kill it (generates fresh default configs)
5. `package_release.ps1` — copy plugin + fresh configs to staging dir, create zip
6. `restore_configs.ps1` — put your personal configs back

Aborts at any step on failure. Your configs are always safe in the backup before they're deleted.

> **Note:** The launch step uses `crusader-de-tweaker/scripts/launch_game.ps1` (assumed to be a sibling repo at `../../crusader-de-tweaker/scripts`). Override with `-TweakerScriptsDir` if needed.

---

## Individual Scripts

### `build.ps1`
Compiles the plugin DLL using MSBuild (falls back to `dotnet build`).

```powershell
.\scripts\build.ps1
.\scripts\build.ps1 -Configuration Debug
```

Output: `{GamePath}\BepInEx\plugins\CrusaderDEHandicap\CrusaderDEHandicap.dll`

---

### `backup_configs.ps1`
Copies all config files to a named backup folder inside the game's config directory.

```powershell
.\scripts\backup_configs.ps1                  # timestamp name
.\scripts\backup_configs.ps1 -Name "pre-v1.1" # named backup
```

Backs up:
- `CrusaderDEHandicap_Settings.cfg`
- `CrusaderDEHandicap_ProductionCosts.toml`
- `CrusaderDEHandicap_Upkeep.toml`

Destination: `{GamePath}\BepInEx\config\CrusaderDEHandicap\Backups\<name>\`

---

### `reset_configs.ps1`
Deletes all live config files so the game regenerates defaults on next launch.

```powershell
.\scripts\reset_configs.ps1
```

---

### `restore_configs.ps1`
Restores configs from a previous backup.

```powershell
.\scripts\restore_configs.ps1                  # list available backups
.\scripts\restore_configs.ps1 -Name "pre-v1.1" # restore named backup
```

---

### `package_release.ps1`
Copies the live plugin folder and config folder (excluding `Backups/`) to the staging directory and repacks the release zip.

```powershell
.\scripts\package_release.ps1
```

Output: `D:\Game Mods\Stronghold\Crusader DE Handicap\Crusader DE Handicap.zip`
