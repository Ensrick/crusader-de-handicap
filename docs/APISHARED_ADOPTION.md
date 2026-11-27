# APIShared adoption: mission lifecycle and mode gate (design note)

Status: **design only, nothing implemented** (checked 2026-11-26 for Handicap 1.3.9). Handicap keeps
its Script Extender (SE) path. APIShared reference: `SHCDE-APIShared/APIShared` branch `develop` at
`162bf08` (package 0.73.4). The game install this was checked against runs APIShared 0.9.2.

## Why not now

The task was to move two things onto APIShared, but only if the change is a soft dependency, keeps
behavior identical and can be fully tested offline:

1. **Mission lifecycle.** Use `IMissionLifecycleCapability` Start/End instead of SE OnStartMap,
   OnLoadSave and OnPostLoad.
2. **Mode gate.** Use `GameplayModeGate` instead of `MultiplayerGuard` / `Core/MissionGate.cs`.

Neither one passes:

- **The behavior is not identical.** `GameplayModModePolicy.IsAllowed` fails closed on an unknown
  mode and on a conflicting customize origin (`src/GameModes/GameplayModModePolicy.cs:74`, `:82`).
  `ResolveContext` (`:98-126`) gives no context for a customized custom game, so that is refused
  too. Handicap today is active in every single-player mission (custom games, campaign, trails,
  loaded saves) and inactive only on multiplayer evidence. A profile gate would switch Handicap
  off in some single-player games where it works now.
- **The build could run at a different time.** Lifecycle Start comes after the whole managed
  operation has returned (`MissionInitializationPhase.ManagedReady`,
  `src/Missions/MissionLifecycleContracts.cs:59`). Whether that is before or after SE OnStartMap
  Post and OnLoadSave Post, where Handicap builds today, is [unverified]. Building later would move
  the month baseline and the first scaled price.
- **It cannot be tested offline.** The adapter's inputs come from APIShared's native publisher
  inside the game. The unit tests in `tests/` cover only `Core/`, so an adapter needs the in-game
  self-test with APIShared installed. The two-PC part needs the same APIShared version on both PCs,
  because APIShared is `NetworkMode: 1`.

## Mapping

| Handicap today (SE 2.14.x) | APIShared service (since) | Fit |
|---|---|---|
| `Systems/MissionLifecycle.cs`: builds at OnStartMap Post, OnLoadSave Post, OnPostLoad Post | `ModApiClient.TryGetMissionLifecycle` -> `TryRegisterObserver` Start with `StartKind` NewGame / LoadedSave (0.4.12; same signature at 0.9.2 and 0.73.4) | Can be added as one more idempotent build. The SE path stays as the fallback. Timing [unverified], see above |
| Mission end: OnUnloadMap Pre, OnStartMap Pre, OnLoadMap Pre (`ArmyUpkeepSystem.OnMissionBoundary`) | Lifecycle End with `EndReason` Replaced / Unloaded / SceneChanged / Failed / Exception (`MissionLifecycleContracts.cs:62-79`) | Useful: `Failed` and `Exception` report a save load that did not finish. 1.3.9 handles that case with the 60-tick timeout in `Core/SavedRecordSlot.cs` |
| Single-player gate: `MissionGate.DecideMultiplayer` (SE roster, `bMultiplayerSave`, `IsMultiplayerGame`) plus the per-write `IsMultiplayerGame` safety net | `GameplayModeGate` with `GameplayModActivationProfile(allowRealMultiplayer: false)` (gate 0.6.1); `GameModeSnapshot.IsRealMultiplayer` | Not identical as a gate (see above). The safe use is `snapshot.IsRealMultiplayer` added as a fourth multiplayer source, which can only switch Handicap off |
| Recruit registration: SE OnUnitTransition / OnUnitCreate plus the tick settle (`Core/UpkeepRules.Settle`) | `APIShared.Units.UnitSettledEvents` (0.9.1) | Does the same job. It does not rescan after a save load, so `BuildMissionState` is still needed |
| Upkeep record: SE `ModSaveDataAPI` entry `CrusaderDEHandicap.ArmyUpkeep` (`Core/UpkeepRecord.cs`), `Core/SavedRecordSlot.cs` load window | `APIShared.Savegames.VersionedSaveData` (0.9.1): versioned records, `NoRecord` load status | Would replace `SavedRecordSlot`, but it is a save-format change. Keep the SE record |
| Production cost scaling: SE building cost functions on the one shared price table (so AI lords pay the scaled price too) | `ConstructionCosts` (the same shared table); `HumanConstructionCosts` (0.55.0): extra costs for human players only, with saved payment receipts | `HumanConstructionCosts` would stop AI lords paying the scaled price, which is a behavior change for its own release. Limits: extra non-gold goods 0 to 100 per building, gold -10000 to 10000, registration on every peer, its own save data |
| Month clock: `GameTimeManagerAPI` OnTick and `CurrentMonthReactive` | `APIShared.Simulation.SimulationClock` (0.23.0) | No gain |

## Compatibility and saves

- **Soft dependency only.** `[BepInDependency("APIShared_Serp", SoftDependency)]`, and every
  APIShared type stays in a nested `NoInlining` class, the same pattern as `SavePostLoadHook` in
  `Systems/MissionLifecycle.cs`. Handicap must load and work without APIShared. Reference
  `APIShared.dll` with `Private=false` and never ship it.
- **NetworkMode stays 0.** Handicap stays inactive in multiplayer. A soft dependency does not change
  the lobby check. APIShared itself is NetworkMode 1 (all peers must run the same version).
- **SE floor.** APIShared needs SE 2.14.0 or later; Handicap's floor stays 2.8.0. On an older SE the
  adapter is just not used.
- **Saves.** Neither the lifecycle adapter nor the extra multiplayer source changes save data.
  `VersionedSaveData` or `HumanConstructionCosts` would each need the save gate: an old save on the
  new build, a new save on the old build, and a save loaded with the mod removed.

## What needs a current APIShared in the game

- The public surface Handicap would use (`TryGetMissionLifecycle`, `TryRegisterObserver`,
  `GameplayModeGate.Update`, `UnitSettledEvents`, `VersionedSaveData`) exists with the same
  signatures at 0.9.2 and 0.73.4. Mode capture changed a lot between them: `GameModeSnapshot` got
  its own file and new fields in 0.38.0. Acceptance tests should therefore run on 0.73.4 or later.
  That waits until 0.73.4 is installed, which is pending its voice-routing fix.
- `HumanConstructionCosts` needs 0.55.0 or later, so it cannot run on the installed 0.9.2.

## Order when the author wants it

1. Install a current APIShared (0.73.4 or later) in the test game. Both PCs need the same version.
2. Write the adapter as described in "Compatibility and saves". On Start (not editor), call
   `MissionLifecycle.Build("apishared start")` as an extra idempotent build. On End with
   `Failed`/`Exception` during a save load, call `ArmyUpkeepSystem.EndSaveLoadWindow`. Add
   `snapshot.IsRealMultiplayer` as a fourth source in `MissionGate.DecideMultiplayer`. Put it
   behind a config switch, default off for two releases, with one log line per mission.
3. Put the notification-to-action mapping in `Core/` with unit tests. Run the in-game self-test
   with and without APIShared, then `docs/TEST_CARD_1.3.x.md` with APIShared on both PCs.
