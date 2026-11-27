# Test card: multiplayer does nothing (#4), Handicap 1.3.x

Goal: show on two PCs that Crusader DE Handicap changes no gold and no building cost in a
multiplayer game, even when both systems are configured. The single-player side was checked by the
self-test (#4 comment, 2026-10-12). This card checks the multiplayer side.

PC A hosts. PC B joins. Time: about 40 minutes.

## Before you start (both PCs)

1. Use the same game version, Script Extender version and Handicap version on both PCs (1.3.9, or
   the build under test). With the game closed, back up `BepInEx\config\CrusaderDEHandicap\`.
2. Turn both systems on with values you will notice:
   - `CrusaderDEHandicap_Settings.cfg`, `[Production Cost Scaling]`: `GlobalExponent = 1.0`.
     Settings take effect at the next game start.
   - `CrusaderDEHandicap_Upkeep.toml`, `[CHIMP_TYPE_SPEARMAN]`: `UpkeepPerMonth = 50`.
3. Start the game. `BepInEx\LogOutput.log` must contain exactly one line
   `Loading [Crusader DE Handicap 1.3.9]`. If it shows another version, or the line appears twice,
   stop: two copies or an old copy are installed. 1.2.2 and older bill and scale in multiplayer.

## Steps

| # | Do | Expect on BOTH PCs |
|---|----|--------------------|
| 1 | Control, each PC on its own: start a single-player skirmish, place 3 Woodcutter's huts, then quit to the main menu. Keep the game running. | `[Multiplayer] Single-player mission (...): handicap systems active.` The 2nd hut costs 2x base and the 3rd 3x base (shows the settings are active). |
| 2 | PC A hosts a custom multiplayer game and PC B joins. Give each player a few Spearmen (start troops or barracks). | `[Multiplayer] Multiplayer mission (network players=2, SE multiplayer flag=..., multiplayer save=False): Crusader DE Handicap is inactive.` Write down the three values on each PC (the client's SE flag can read False at start: expected). |
| 3 | Each player places 3 Woodcutter's huts. | Each hut costs the base price. No `[ProductionCostSystem] ... next placement cost` line. The first hut costs base, not the 4x that step 1 left as its next price, so nothing carried over. |
| 4 | Play on through at least 2 in-game month changes (about 10 minutes). | No `[ArmyUpkeepSystem] absMonth=...: drained` line and no `Army upkeep:` message on screen. Gold changes only from normal play. No out-of-sync message. |
| 5 | PC A saves. Both quit to the menu and load that save as a multiplayer game. | A new `Multiplayer mission (...)` line with `multiplayer save=True`, or `network players=2`. Steps 3 and 4 give the same results again. |
| 6 | Optional: turn Handicap off on PC B (move its plugin folder out with the game closed) and join PC A again. | The lobby lets PC B join (`NetworkMode: 0`). No desync in 5 minutes of play. |

**1.3.10 and later, second round (optional):** set `UseApiSharedLifecycle = true` under
`[APIShared]` on both PCs, with the same APIShared version on both, and repeat steps 2 to 5. The
expectations are the same. In addition, each mission start logs `[APIShared] Mission start (...;
real multiplayer True): ...`, and nothing else from APIShared changes gold or prices.

## Pass / fail

- **Pass:** every multiplayer mission logs `Multiplayer mission ... inactive` on both PCs, and no
  multiplayer mission has a `drained` line, a `next placement cost` line, an `Army upkeep:`
  message or an out-of-sync message. Step 1 shows that scaling was active in single player.
- **Fail:** any `Single-player mission` line during a multiplayer game, any bill or scaled price in
  multiplayer, or a desync. Also report the warning
  `The Script Extender reports a multiplayer game after this mission started as single-player`
  if it appears: it means the mission-start decision missed.

## Evidence to send

Both `BepInEx\LogOutput.log` files, copied right after the session (the game overwrites the file at
each launch), the version line from each, and which steps passed. Then restore the backed-up config
folder on both PCs.
