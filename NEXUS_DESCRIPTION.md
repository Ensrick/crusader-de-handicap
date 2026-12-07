[size=4][b]Reporting a Problem or Requesting a Feature[/b][/size]

[list]
[*][b]Report a bug:[/b] [url=https://gitlab.com/ensrick7/crusader-de-handicap/-/issues/new?issuable_template=Bug%20report]on GitLab[/url] (a form that walks you through it), or the Bugs tab here. Attach [i]BepInEx\LogOutput.log[/i] from a session that shows the problem (it is overwritten on every launch) and the config file you edited.
[*][b]Request a feature:[/b] [url=https://gitlab.com/ensrick7/crusader-de-handicap/-/issues/new?issuable_template=Feature%20request]on GitLab[/url], or the Posts tab here.
[*][b]Source code:[/b] [url=https://gitlab.com/ensrick7/crusader-de-handicap]gitlab.com/ensrick7/crusader-de-handicap[/url]. Open source, MIT license.
[*][b]Steam Workshop:[/b] [url=https://steamcommunity.com/sharedfiles/filedetails/?id=3819758251][SE] Handicap[/url] (Steam keeps it updated for you).
[*][b]What changed:[/b] the [url=https://gitlab.com/ensrick7/crusader-de-handicap/-/blob/main/CHANGELOG.md]CHANGELOG[/url].
[/list]

[b]Crusader DE Handicap[/b] adds two optional difficulty systems for the local human player. Army upkeep never bills AI lords; production cost scaling raises prices AI lords pay too (see below).

[b]Production Cost Scaling[/b]: each additional building of the same production type (farms, food and equipment workshops, raw resource buildings, and since 1.3.7 the Hovel) costs more than the last. The formula is [i]baseCost × N^Exponent[/i], where N is how many of that building you already own. The scaled cost is enforced by the game and shown correctly in the build panel. Costs scale back down if you demolish buildings. The exponent is fully configurable per building type, per group, or globally. The mod only changes a price when the scaled price differs from the base one (never at the default settings), scales the price that is in the game when it first changes it (so a price another mod set is respected), and when a mission ends puts back only the prices it changed itself. [b]AI lords pay the scaled price too:[/b] the game keeps one price per building type for all players, so while your scaled price is in effect, an AI lord placing that building pays it as well. It does nothing until you set an exponent above 0: [i]GlobalExponent[/i] or a group exponent in the settings file, or a building's [i]Exponent[/i].

[b]Army Upkeep[/b]: charges the player a flat gold cost per unit per month. Each unit type has its own upkeep amount, grace period (months before billing begins), and billing interval (every N months). Troops you recruit count from the month their recruitment finishes, and units that are killed or disbanded stop costing upkeep. Each unit's upkeep months are stored in your saves. Both systems work in single-player games you load from a save, not only in new ones. The month a game starts in is never billed. Each bill is shown in game as a line in the message area at the top of the screen, for example [i]Army upkeep: 124 gold for 19 units[/i] (switch: [i]UpkeepMessage[/i] in the settings file). It does nothing until you set an [i]UpkeepPerMonth[/i] above 0 for a unit type in [i]CrusaderDEHandicap_Upkeep.toml[/i] (its master switch [i]ArmyUpkeepEnabled[/i] is already on).

[b]Multiplayer[/b]: the mod does nothing in multiplayer games. No upkeep, no gold changes and no building cost changes for any player, whatever the settings say. It is marked client-side, so players with and without it can still play together. Costs it changed in a single-player mission are put back before the next mission starts.

[b]Everyone who has the mod installed must use 1.3.0 or later before playing multiplayer.[/b] Version 1.2.2 and older still bill upkeep and change building costs in multiplayer games, on that player's machine only, which desyncs the game, and the lobby does not stop an older version from joining.

All settings are in [i]BepInEx/config/CrusaderDEHandicap/[/i] and generate automatically on first launch. A config file with a mistake in it is never overwritten: the mod uses every other entry, keeps the previous value for the broken one, and names the file, line and entry in the BepInEx log.

[b]APIShared (optional, since 1.3.10)[/b]: with [url=https://github.com/SHCDE-APIShared/APIShared]APIShared[/url] 0.9.2 or later installed, setting [i]UseApiSharedLifecycle = true[/i] (section APIShared of the settings file, default false) makes the mod also build its mission state when APIShared reports a mission start. The mod does not need APIShared.

[size=4][b]Requirements[/b][/size]

[list]
[*][url=https://www.nexusmods.com/strongholdcrusaderdefinitiveedition/mods/36]BepInEx 5 Bootstrapper[/url] — mod loader
[*][url=https://www.nexusmods.com/strongholdcrusaderdefinitiveedition/mods/35]SHCDE Script Extender (SHCDE-SE)[/url] [b]2.8.0 or newer[/b] — required API. Handicap 1.2.2 and later do not load on Script Extender 1.x.
[/list]

[size=4][b]Installation[/b][/size]

[list=1]
[*]Install BepInEx 5 and SHCDE Script Extender first.
[*]Download [b]Crusader DE Handicap.zip[/b].
[*]Extract the zip and drag the [b]BepInEx[/b] folder into your game directory, merging with the existing one. The zip contains no config files, so updating never overwrites your settings.
[*]Launch the game. Config files will generate automatically in [i]BepInEx/config/CrusaderDEHandicap/[/i].
[*]Edit the config files to set the values you want; both systems do nothing until you do. The settings file is read when the game starts (restart after editing it); the two .toml files are read at every map start and save load.
[/list]
