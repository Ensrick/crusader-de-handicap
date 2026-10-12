1.3.4 - A mistake in a config file no longer wipes it (2026-10-11, #9):

       - **Fix: one typo in `CrusaderDEHandicap_Upkeep.toml` or `CrusaderDEHandicap_ProductionCosts.toml` no longer costs you the whole file.** Up to 1.3.3 a single syntax error or wrong value (for example `UpkeepPerMonth = 5x`) made the whole file count as unreadable: every value fell back to its default, and the next map start overwrote the file with those defaults, so every value you had entered was lost.
       - **Each entry is read on its own.** A broken entry keeps the values it had (the defaults when the game has just started), a broken value keeps its own previous value, and every other entry and value is used as written.
       - **A file with any mistake is never rewritten.** It stays exactly as you wrote it, broken line included, until you fix it; the `# Game base cost:` and `# Recruit cost:` comment lines in it are not refreshed until then. Counted as mistakes: a line that is not valid TOML, a value that is not a number (or not a whole number for upkeep), an entry or setting the mod does not know, and an entry written twice (the first one is used). A file that cannot be opened keeps the values read before.
       - **Each problem is logged once** in `BepInEx/LogOutput.log` as a warning with the file name, line and entry, followed by one line saying the file is left as it is. The same problem is not logged again at every map start; after you fix the file, a new mistake is logged again.
       - `true` and `false` are now mistakes where a number belongs (they used to count as 1 and 0). Quoted numbers (`"5"`) are still read, and whole-number settings still accept a decimal value and round it, as before.
       - The settings read from the files are now swapped in as a whole, so a map start reading the files never overlaps a building placement or month change reading them half-updated.
       - The generated `.toml` headers say that a file with a mistake is left as it is (each file is rewritten once at the next map start to add these two comment lines; your values are kept).
       - Unit tests for reading entry by entry (a syntax error, an unclosed string, a broken header, line numbers, value checks, logging once).

1.3.3 - Cost scaling changes only the prices it scales (2026-10-11, #8):

       - **Fix: production cost scaling no longer writes building prices it does not change.** Up to 1.3.2 the mod read every tracked building's price when a mission started and wrote that copy back, for all five materials, every time you placed or demolished a tracked building, even at the default settings where nothing scales. A price another mod (or the game) set after the mission started was lost at your next placement of that type. Now nothing is written while the scaled price equals the base price: never for the first building of a type, never with an exponent of 0, and so never at the default settings.
       - **The base price is the one in the game when the mod first changes it** in a mission, not a copy taken at mission start, so a price another mod set before then is the one that gets scaled. If another mod changes a price the mod had scaled, that new price becomes the base at your next placement or demolition of that type.
       - **When a mission ends, only the prices the mod changed are put back** (1.3.2 wrote back every price it had read). A price another mod changed in the meantime is kept.
       - Every price the mod writes is read back; if the game did not take it, the mod's bookkeeping for that price stays as it was and a warning is logged.
       - **Docs: AI lords pay the scaled price too.** The game keeps one building price per building type for all players (the Script Extender's building cost functions take only a building type), so while your scaled price is in effect, an AI lord placing that building pays it as well. The README and the Nexus page said AI lords were never affected; that was true only for army upkeep. Unchanged until a per-player building cost function exists.
       - Counting your buildings of a type no longer creates a new list on every placement or demolition, and at exponent 0 the mod does not count at all.
       - Log lines: `[ProductionCostSystem] Mission state (...): W cost values written for T of 18 tracked types.` replaces `costs cached for ... types`; the per-placement line `[ProductionCostSystem] <type>: next placement cost → ...` now ends with `(N=..., exp=..., K values written)` and appears only when something was written; `[ProductionCostSystem] Map unload: put back N building cost values this mission had changed.` at map unload when the mission had scaled prices.
       - Unit tests for the price rules (scale, write nothing at scale 1, base at the first write, another mod's price, restore only what the mod changed).

1.3.2 - Works after loading a single-player save (2026-10-11, #7):

       - **Fix: production cost scaling and army upkeep work right after you load a single-player save.** The mod set up its state only when a map started, and loading a single-player save does not start one: up to 1.3.1, buildings cost their base price for the rest of that game. Now the state is built as soon as the save has loaded (and built again when the game has finished setting up the loaded map, if something cleared it in between). Building it again gives the same result, so this also holds if a save load should ever start a map as well.
       - Army upkeep after a load: the units you had get the months stored in the save right away (1.3.1 did this at the first month change after the load).
       - The `# Game base cost:` and `# Recruit cost:` comments, and your upkeep values from `CrusaderDEHandicap_Upkeep.toml`, are also re-read when you load a save, not only when a map starts.
       - Building costs the previous mission left changed are put back before a save is loaded.
       - Still inactive in multiplayer games (1.3.0); the single-player or multiplayer decision is also confirmed once the loaded map is set up, and if it turns out multiplayer there, the building costs the mod had just set are put back at once.
       - Log lines after a single-player save load: `[ProductionCostSystem] Save load: put back N building cost values the running mission had changed.` (only when the running mission had scaled costs), then `[Mission] Building mission state (save load; loader returned R); handicap systems active.` (R is the game loader's return value, logged to learn which value means success), then `[ProductionCostSystem] Mission state (save load): ...` (only with production cost scaling on) and `[ArmyUpkeepSystem] Mission state (save load): ...` (only with army upkeep on). A map start logs the last three with `(map start)`; `(save post-load)` appears only when the state had to be built again.
       - Unit tests: building the upkeep state twice gives the same registrations.

1.3.1 - Army upkeep bills recruited troops (2026-10-11, #6):

       - **Fix: troops recruited during a mission are now billed.** Barracks and mercenary-post recruits were never registered for upkeep (only the units present when the map started and units the game creates directly were), so they cost nothing. The game turns a peasant into the soldier over several updates after the purchase; a recruit is now registered on the game tick its recruitment finishes, and its grace period starts then.
       - **Fix: units that are killed or disbanded are no longer tracked.** A registration now belongs to the unit itself (its GlobalId, slot and type). It is dropped when the unit is killed, deleted or disbanded, or at the next month pass when the unit is gone for any other reason, so a new unit in a reused slot never inherits an old registration month.
       - **Any upkeep unit without a registration is registered at the next month change**, so a unit that joined your army in a way the Script Extender does not report (or whose recruitment the mod lost track of) is billed from then on instead of never.
       - **Saves store the upkeep registrations.** Each registered unit's month and the last billed month are written into the save through the Script Extender's mod save data (a versioned record, archive entry `_SE_ModData_CrusaderDEHandicap.ArmyUpkeep.msgpack`). Upkeep data this version cannot read is not used and is left unchanged in the save; one damaged entry never drops the others.
       - **Fix: after loading a single-player save, the units you had are billed again.** Up to 1.3.0 they were never billed for the rest of that game (the mod set up upkeep only when a map started, and loading a single-player save does not start one). 1.3.1 registers them at the first month change after the load, with the months stored in the save (a save from an older version has none: those units start their grace period then), and never bills the month the save was made in a second time. Production cost scaling after a single-player save load is fixed in 1.3.2.
       - Still inactive in multiplayer games (1.3.0): no registration, no billing and no save data in a multiplayer mission.
       - Log lines: `[ArmyUpkeepSystem] Mission state (map start): N units registered at absMonth=...` at each mission start; the monthly line now reads `drained X gold (B of N registered units; G gone, F newly found)`; `[ArmyUpkeepSystem] Save: N unit registrations written` and `[ArmyUpkeepSystem] Load: save has N unit registrations` around saves. Per-unit lines only with `DebugLogging`.
       - The generated `CrusaderDEHandicap_Upkeep.toml` header now says recruits are registered when their recruitment finishes (your values are kept).
       - Unit tests for the save record format, the billing and recruit-settling rules and the save-load bookkeeping.

1.3.0 - Inactive in multiplayer games (2026-10-11, #4):

       - **Fix: the mod no longer changes anything in a multiplayer game.** Army upkeep and production cost scaling changed gold and the building cost table on one player's machine only, which desyncs a multiplayer game. In multiplayer the mod now bills no upkeep, takes no gold and scales no building cost, for any player, whatever the config files say. The only building cost write it can still make in a multiplayer game is at its very start: putting back costs it left changed in an earlier single-player mission (see below).
       - **Every player who has the mod installed must use 1.3.0 or later before joining a multiplayer game.** 1.2.2 and older still bill upkeep and change building costs in multiplayer, on that player's machine only. The lobby's mod check does not stop them: it does not compare versions of client-side mods, and 1.2.2 and older count as client-side too.
       - **Decided once per mission, the same way on every machine.** At the start of each mission (and after a single-player save load) the mod checks the game's player list (any real network player), the Script Extender's multiplayer-save flag and its multiplayer-game flag; any one of them means multiplayer. This holds on the host, on every client and when a multiplayer save is loaded. If the player list cannot be read, the mission counts as multiplayer. Every gold or cost change also re-checks the decision right before it is made.
       - **One log line per mission start** in `BepInEx/LogOutput.log` (restarts and the next campaign mission included): `[Multiplayer] Multiplayer mission (...): Crusader DE Handicap is inactive. ...` or `[Multiplayer] Single-player mission (...): handicap systems active.`, and one when the map unloads: `[Multiplayer] Map unload: decision for the ended mission cleared (was ...).`
       - **Building costs changed in one mission are put back before the next one starts**, as a fallback for when the normal restore at map unload did not run, so they never carry over into a following (multiplayer) game.
       - `info.json` now declares `"NetworkMode": 0` (client-side): since the mod changes nothing in multiplayer, players with and without it can join the same lobby (but see the 1.3.0-or-later warning above).
       - Unit tests for the multiplayer decision and the cost restore rule (`tests/CrusaderDEHandicap.Tests`, `dotnet test`).

Build and release tooling, no plugin change (2026-10-11, #2):

       - **No change to the plugin itself** (no version of its own; 1.3.0 is the first release built with this tooling).
       - The build now writes to `bin\<Configuration>\` inside the repository and never into the game folder; a guard fails the build if the output path points into the game. Tomlyn 0.19.0 now comes from NuGet (PackageReference) instead of a machine-specific path, and the game and Script Extender references resolve through a `GameDir` property (default: the standard Steam location; override with `/p:GameDir=...`).
       - `scripts/release.ps1` now only builds and packages. It no longer launches or kills the game and no longer deletes, backs up or restores live config files. The release zip is packed from the build output instead of the game folder.
       - New `scripts/install.ps1` copies a build into the game's plugin folder. It refuses without `-Install` and while the game is running, copies only the shipped plugin files, never touches `BepInEx/config`, and backs up every file it replaces.
       - `reset_configs.ps1` and `restore_configs.ps1` retired (moved to `scripts/retired/`); `backup_configs.ps1` now writes its backups outside the game folder.
       - The mod icon (`Override/Assets/GUI/Sprites/CrusaderDEHandicap.png`) is now in the repository and copied into the build output.

1.2.2 - Ported to SHCDE-SE 2.8.0 (2026-09-22):

       - **Rebuilt for SHCDE-SE 2.8.0. Requires Script Extender 2.8.0 or newer; 1.2.1 does not load on SE 2.x.** SE 2.0 replaced its Zhuqiaomon library with RedBird and changed the `LibraryLoaded` callback; SE 2.x also made the in-game month/year `uint` (`CurrentMonthReactive`, `GetCurrentYear`/`GetCurrentMonth`), which the army-upkeep month tick now uses.
       - The SE floor is declared in `BepInDependency` (an older SE is refused with a log line) and `info.json` `Dependencies`.
       - No functional change.

1.2.1 - Rebuilt for SHCDE-SE 1.44.0 / game hotfix build 24816905 (2026-09-01):

       - **Rebuilt against SHCDE-SE 1.44.0** (the 24 Aug game hotfix kept the version string 2.8.0.1; SE 1.42-1.44 added a native crash handler and fixed the page-straddling memory-protection bug that crashed sibling mod Crusader DE Tweaker). **Requires Script Extender 1.44.0 or newer.**
       - No functional changes.

1.2.0 - Rebuilt for game patch 2.8.0.1 / SHCDE-SE 1.41.0 (2026-08-16):

       - **Rebuilt against SHCDE-SE 1.41.0 for the 11 Aug game patch (2.8.0.1)**; declares `SupportedGameVersions: 2.8.0.1`. Builds from the SE 1.34.0 era predate the patch and the 1.41.0 binary surface. **Requires Script Extender 1.41.0.**
       - **Inherits SE 1.41.0's one-based entity id convention** (the `ToIdList` breaking change). No code changes were needed: the mod never compensated for the old zero-based results - building queries only count matches, and unit ids are passed straight back to SE APIs. The `unitId <= 0` guards stay as harmless belt-and-suspenders.
       - **Fix: plugin version attribute now matches `info.json`.** The BepInEx load banner said "Crusader DE Handicap 1.0" while `info.json` said 1.1.0; both now single-truth from this release.
       - Audited for the 2.8.0.1 session-start crash class that hit Crusader DE Tweaker 2.6.0 (assembly-immediate global writes): this mod writes no game globals - not affected.
       - No functional changes.

1.1.0 - Live config comments (2026-06-06):

       - **Config files now show live game data as comments.** Each entry in `CrusaderDEHandicap_ProductionCosts.toml` displays the building's current base cost (`# Game base cost: …`), and each entry in `CrusaderDEHandicap_Upkeep.toml` shows the unit's current recruit price (`# Recruit cost: … gold`). These comment lines are refreshed from live game data every time a map loads, so they always reflect the real numbers (including any changes made by CrusaderDETweaker or a game patch). Your own values are always preserved — the file is only rewritten when its content actually changed.
       - **Clarified the sentinel convention.** TOML has no `null` type, so `-1` is the "leave it alone" marker. Production `Exponent = -1` inherits the group/global exponent from `Settings.cfg` (the default); `Exponent = 0` is a real value meaning "flat — this building never scales"; a positive value pins that building. Upkeep `UpkeepPerMonth = 0` means "no fee". Values are no longer hardcoded into the file on first run; the file generates with these no-op defaults and the live comments fill in once a map loads.
       - **Internal:** all game-data reads happen at map start (`OnStartMap`), never during plugin init — game-API calls before a session exists cause a native ACCESS_VIOLATION crash. The refresh runs before production-cost scaling is applied, so the displayed base costs are always the true unscaled values. Upkeep values are also re-read from disk on each map load, so edits take effect on the next map without a full game restart.
       - **Fix: stop "unit index out of range [0/10000]" log spam.** When army upkeep was enabled, the monthly billing tick iterated `GetAllAliveUnits()`, which can surface the engine's reserved unit slot 0. Calling `GetOwner(0)` on it made SHCDE-SE log an error+warning every billing tick (~once per in-game month). All unit loops now skip `unitId <= 0`, and `OnUnitCreate` ignores a `ReturnValue <= 0`.
       - Built against SHCDE-SE 1.34.0.

1.0 - Initial release (2026-03-05):

       - **New: Army Upkeep system** — charges the local human player a configurable amount of gold per unit per month. Configurable grace period (months before upkeep begins), billing interval (every N months), and per-unit-type cost. All settings in `CrusaderDEHandicap_Upkeep.toml`. Master switch: `ArmyUpkeepEnabled` in `CrusaderDEHandicap_Settings.cfg` (default: off).
       - **New: Production Cost Scaling** — each additional production building of the same type costs more than the last. Cost formula: `baseCost * N ^ Exponent`, where N is the count of that building type you own. Uses the game's native cost tables so both the GUI and placement enforcement reflect the scaled cost. Global and per-group exponents configurable in `CrusaderDEHandicap_Settings.cfg`; per-building overrides in `CrusaderDEHandicap_ProductionCosts.toml`. Master switch: `ProductionCostScalingEnabled` (default: off). Costs scale back down when buildings are demolished.
