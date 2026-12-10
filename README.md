# Crusader DE Handicap

Crusader DE Handicap is a difficulty mod for Stronghold Crusader: Definitive Edition that adds two optional economic handicap systems for the local human player. Army upkeep never bills AI lords; production cost scaling raises prices that AI lords pay too (see [AI lords pay the scaled price too](#ai-lords-pay-the-scaled-price-too)). It uses **BepInEx 5** alongside the **Stronghold Crusader DE Script Extender (SHCDE-SE)** as its API.

**Report a bug:** [new issue, Bug report form](https://gitlab.com/ensrick7/crusader-de-handicap/-/issues/new?issuable_template=Bug%20report) · **Request a feature:** [Feature request form](https://gitlab.com/ensrick7/crusader-de-handicap/-/issues/new?issuable_template=Feature%20request) · **Download:** [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3819758251) or [Nexus Mods](https://www.nexusmods.com/strongholdcrusaderdefinitiveedition/mods/102) · Open source, [MIT license](LICENSE).

Both systems **do nothing until you set values for them**: production cost scaling until you set an exponent above 0, army upkeep until you give a unit type an `UpkeepPerMonth` above 0. Their master switches (`ProductionCostScalingEnabled` and `ArmyUpkeepEnabled` in `CrusaderDEHandicap_Settings.cfg`) are on by default; set one to `false` to turn that system off completely.

## Systems

### Production Cost Scaling

Each additional production building of the same type costs progressively more than the last.

**Formula:** `totalCost = baseCost × N ^ Exponent`

Where N is the number of that building type you already own. The scaled cost is enforced natively by the game and shown in the build panel: since 1.3.7 the panel shows the price of your next building right after each placement and demolition (up to 1.3.6 it kept showing the price you had just paid until your next placement; the amount charged was right). Costs scale back down when you demolish buildings. Scaling is set up when a map starts and when you load a single-player save, from the buildings you own at that moment.

| N (buildings owned) | exp = 1.0 (linear) | exp = 1.5 | exp = 2.0 (quadratic) |
|---------------------|--------------------|-----------|-----------------------|
| 1st placement       | base               | base      | base                  |
| 2nd placement       | 2× base            | 2.8× base | 4× base               |
| 3rd placement       | 3× base            | 5.2× base | 9× base               |
| 4th placement       | 4× base            | 8× base   | 16× base              |

Tracked building types: farms, food workshops, raw resource buildings, equipment workshops, and (since 1.3.7) the Hovel in its own Housing group (`HousingExponent`; if you set `GlobalExponent` above 0, hovels scale too unless you set `HousingExponent = 0`).

**What it writes.** The mod changes a building's price only when the scaled price differs from the unscaled one: never for the first building of a type, never with an exponent of 0, and so never at the default settings. The unscaled price is the one in the game's price table when the mod first changes it in a mission, so a price that another mod set before then is the one that gets scaled. If another mod changes the price later, the mod scales from that new price at your next placement or demolition of that type. When a mission ends, the mod puts back only the prices it changed itself.

#### AI lords pay the scaled price too

The game keeps one building price per building type for all players (the Script Extender's building cost functions take only a building type, not a player). So while your scaled price is in effect, an AI lord placing that building type pays it as well: with linear scaling and 3 wheat farms of yours, the next wheat farm costs 4x base for you and for every AI lord. Army upkeep is not affected by this; it only ever bills you. This stays so until a per-player building cost function exists.

Configure via `CrusaderDEHandicap_Settings.cfg` (global and per-group exponents) and `CrusaderDEHandicap_ProductionCosts.toml` (per-building overrides).

**Per-building `Exponent` values** (TOML has no `null`, so `-1` is the "leave it alone" marker):

| Value | Meaning |
|-------|---------|
| `-1`  | Inherit the group/global exponent from `Settings.cfg` *(default — no per-building override)* |
| `0`   | Flat: this building never scales (always its base cost) |
| `> 0` | Pin this building to that exponent (`1` = linear, `2` = quadratic) |

Each building also shows a `# Game base cost:` comment pulled from live game data, refreshed every time a map starts or a save is loaded.

### Army Upkeep

Charges the player a flat gold cost per unit per month. Each unit type has individually configurable:

- **Upkeep cost** — gold drained per billing tick
- **Grace period** — months before billing begins after recruitment
- **Billing interval** — charge every N months after the grace period ends

**Which units count.** A unit is registered, and its grace period starts, when it joins your army: the units you have when a map starts, troops you recruit at the barracks or a mercenary post (registered when their recruitment finishes, not when you click), and units the game creates directly on the map. Any of your upkeep units that is still unregistered at a month change (for example one that joined your army in a way the Script Extender does not report) is registered then. A unit that is killed or disbanded stops costing upkeep. Units of AI lords are never billed.

**First bill.** The month a mission starts in is never billed: upkeep is first due when the next month begins (then grace period and billing interval apply as configured). Up to 1.3.4 the units you started with could be billed on the first day of a new map, depending on the month the previous map had ended in.

**Saves.** Since 1.3.1 each unit's registration month and the last billed month are stored in your save (through the Script Extender's mod save data). When you load a single-player save, the units you had keep the months stored in the save (a save from an older version has none, so those units start their grace period at the load), and the month the save was made in is never billed a second time. Upkeep data the installed version cannot read (for example from a newer version) is not used and is kept unchanged in the save.

`UpkeepPerMonth = 0` means "no fee" (the default). Each unit shows a `# Recruit cost: … gold` comment pulled from live game data — a handy reference for tuning upkeep — refreshed every time a map starts or a save is loaded.

**Seeing the bills in game.** Since 1.3.8 each bill is shown as a line in the game's message area at the top of the screen (where chat and messages from allies appear), for example `Army upkeep: 124 gold for 19 units`. A month in which nothing is due shows nothing. Switch it off with `UpkeepMessage = false` under `[Army Upkeep]` in `CrusaderDEHandicap_Settings.cfg`; every bill is also written to `BepInEx/LogOutput.log` (`[ArmyUpkeepSystem] absMonth=...: drained X gold (...)`). Checked in custom skirmish games; whether the line is shown in campaign missions is not checked yet.

Configure via `CrusaderDEHandicap_Upkeep.toml`.

## Multiplayer

Crusader DE Handicap is a single-player mod. **In a multiplayer game it does nothing**: no upkeep is billed, no gold is taken and no building cost changes, for any player, whatever the config files say. It decides this once at the start of each mission, the same way on the host and on every client, including when a multiplayer save is loaded, and writes one line to `BepInEx/LogOutput.log`:

```
[Multiplayer] Multiplayer mission (network players=2, SE multiplayer flag=..., multiplayer save=...): Crusader DE Handicap is inactive. No gold, building cost or upkeep changes this mission.
```

A single-player mission logs `[Multiplayer] Single-player mission (...): handicap systems active.` instead. A restarted mission and the next campaign mission get their own line. When a mission's map unloads, the mod logs `[Multiplayer] Map unload: decision for the ended mission cleared (was single-player).` (or `was multiplayer`).

Because it changes nothing in multiplayer, the mod is marked client-side (`"NetworkMode": 0` in `info.json`), so players with and without it can join the same lobby.

**Every player who has the mod installed must use 1.3.0 or later before joining a multiplayer game.** Version 1.2.2 and older still bill upkeep and change building costs in multiplayer, on that player's machine only, which desyncs the game. The lobby's mod check does not stop them: it does not compare versions of client-side mods, and older versions count as client-side too.

Building costs the mod changed in a single-player mission are put back before the next mission starts, so they never carry over into a multiplayer game. That put-back, at the very start of a mission, is the only building cost change the mod can make in a multiplayer game.

## APIShared (optional, off by default)

Since 1.3.10 the mod can also use [APIShared](https://github.com/SHCDE-APIShared/APIShared)'s mission lifecycle, if you have APIShared 0.9.2 or later installed. It is off by default; switch it on with `UseApiSharedLifecycle = true` under `[APIShared]` in `CrusaderDEHandicap_Settings.cfg` (with the game closed).

With it on, the mod also builds its mission state when APIShared reports that a new game or a loaded save has started, and it stays inactive in any mission APIShared reports as real multiplayer. Everything described above works the same with it off, on, or without APIShared: the Script Extender events still build the mission state, and building it again changes nothing. The mod does not need APIShared and does not include it. `BepInEx/LogOutput.log` says at game start whether it is used (`[APIShared] Lifecycle adapter ...`).

## Requirements

- [BepInEx 5](https://docs.bepinex.dev/) — mod loader
- [SHCDE Script Extender (SHCDE-SE)](https://gitlab.com/rawra-stronghold-crusader/shcde-script-extender) — required API

Both are installed by drag-and-drop into the game directory.

## Installation

1. Install **BepInEx 5** and **SHCDE-SE**.
2. Download `Crusader DE Handicap.zip`.
3. Extract and drag the `BepInEx` folder into your game directory, merging with the existing one.
4. Launch the game — config files generate automatically in `BepInEx/config/CrusaderDEHandicap/`.
5. Edit the config files to set the values you want. Both systems do nothing until you do.

## Configuration

All config files are in `BepInEx/config/CrusaderDEHandicap/` and are generated on first launch.

| File | Purpose |
|------|---------|
| `CrusaderDEHandicap_Settings.cfg` | Master switches, global/group exponents, upkeep message, debug logging, optional APIShared use |
| `CrusaderDEHandicap_ProductionCosts.toml` | Per-building exponent overrides |
| `CrusaderDEHandicap_Upkeep.toml` | Per-unit upkeep cost, grace period, billing interval |

**When changes take effect.** `CrusaderDEHandicap_Settings.cfg` is read when the game starts: edit it with the game closed, or restart the game after editing it. The two `.toml` files are read again at every map start and save load, so edits to them apply from the next mission or loaded save.

Your settings are always preserved. The two `.toml` files are re-written on each map start and save load to refresh the live `# Game base cost:` / `# Recruit cost:` comment lines, so edits to those comment lines won't stick, but your `Exponent` / `UpkeepPerMonth` values are kept as you wrote them (up to 1.3.5 a rewrite rounded each `Exponent` to 3 decimals). The `.cfg` is managed by BepInEx as usual.

**A `.toml` file with a mistake in it is never overwritten** (since 1.3.4). If an entry cannot be read (a typo such as `UpkeepPerMonth = 5x`, a value that is not a number, an unknown entry or setting, an entry written twice), the mod still uses every other entry, keeps the value it had for the broken one (its default when the game has just started), and names the file, line and entry once in `BepInEx/LogOutput.log`, for example:

```
[Warning:Crusader DE Handicap] [UpkeepConfig] CrusaderDEHandicap_Upkeep.toml line 12, [CHIMP_TYPE_SPEARMAN]: cannot be read (line 13: ...); keeping UpkeepPerMonth = 0, MonthsBeforeUpkeep = 0, UpkeepPeriodMonths = 1.
[Warning:Crusader DE Handicap] [UpkeepConfig] CrusaderDEHandicap_Upkeep.toml is left as it is (not rewritten, comment lines not refreshed) until the problems above are fixed. All other entries are used.
```

The file stays exactly as you wrote it until you fix it; the fix is picked up at the next map start or save load. Up to 1.3.3 one such mistake made the mod overwrite the whole file with default values.

## Tests

The game-independent unit tests in `tests/CrusaderDEHandicap.Tests` (`dotnet test tests/CrusaderDEHandicap.Tests`) run in GitLab CI on every push and merge request; the in-game self-test in `tests/CrusaderDEHandicap.SelfTest` needs the game and runs only locally.

## Authors and Acknowledgments

- **Ensrick** — Creator of this mod.
- **Rawra** — Created the Stronghold Crusader DE Script Extender API used by this mod.

## License

This project is licensed under the **MIT License**: see [LICENSE](LICENSE).
