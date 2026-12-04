# APIShared adoption: mission lifecycle and mode gate (design note)

Status: **added to the SE path in 1.3.10, switched off by default** (`UseApiSharedLifecycle` in
`CrusaderDEHandicap_Settings.cfg`, section `[APIShared]`). Windowless self-tests passed with the switch on
(selftest-20261128-092550, and selftest-20261128-093316 after the self-test's demolish-check fix, no SKIP)
and off (selftest-20261128-092708) on SE 2.14.6 and APIShared 0.73.4; not yet tested on two PCs. Handicap keeps
its Script Extender (SE) path as the one that always runs. APIShared reference: `SHCDE-APIShared/APIShared` branch `develop` at
`162bf08` (package 0.73.4); the same public surface exists at 0.9.2.

## What 1.3.10 does (switch on)

Code: `Systems/ApiSharedLifecycleAdapter.cs` (wiring, logging), `Core/ApiSharedLifecycle.cs`
(reflection binding and the rules, unit-tested).

| APIShared notification | Handicap action |
|---|---|
| Start, `StartKind` NewGame or LoadedSave, not editor | `MissionLifecycle.Build("APIShared start", ...)`. It is idempotent like every build, and it uses `markBuilt: false`, so it never stops the SE path's OnPostLoad rebuild |
| Start with `Context.Mode.IsRealMultiplayer == true` | `MultiplayerGuard.ObserveExternalMultiplayer`: can only make the mission multiplayer (inactive). If it was single-player, the costs the mod wrote are put back |
| End of a LoadedSave with `EndReason` Failed or Exception | `ArmyUpkeepSystem.EndSaveLoadWindow` (instead of waiting for the 60-tick limit) |
| Anything else (editor, initialization checkpoints, other ends) | nothing (logged only with `DebugLogging`) |

- **Soft dependency.** `[BepInDependency("APIShared_Serp", SoftDependency)]` sets the load order
  only. There is no compile-time reference: the adapter finds the loaded assembly through BepInEx's
  plugin list and reaches every type from `APIShared.ApiShared` (`ForMod`, `TryGetMissionLifecycle`,
  `TryRegisterObserver`). Enum values are read by name. With the switch off it only logs that it is off.
- **Unity thread.** APIShared accepts registrations only on the Unity thread. The adapter registers
  inside `Plugin.Awake`'s LibraryLoaded handler when that runs on the Unity thread. Otherwise it posts
  the registration to the Unity synchronization context captured in Awake.
- **Logs.** At game start, `[APIShared] Lifecycle adapter off|on: ...` or the reason it cannot be
  used. One `[APIShared] Mission start (session N, <kind>; real multiplayer <x>): ...` line per start.

## Why not a replacement

The task was to move two things onto APIShared, but only if the change is a soft dependency, keeps
behavior identical and can be fully tested offline:

1. **Mission lifecycle.** Use `IMissionLifecycleCapability` Start/End instead of SE OnStartMap,
   OnLoadSave and OnPostLoad.
2. **Mode gate.** Use `GameplayModeGate` instead of `MultiplayerGuard` / `Core/MissionGate.cs`.

Neither one passes as a replacement, which is why 1.3.10 only adds to the SE path:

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
  0.73.4 has been installed in the test game since 2026-11-27.
- `HumanConstructionCosts` needs 0.55.0 or later.

## Testing

- Offline: `dotnet test tests\CrusaderDEHandicap.Tests` (the `ApiSharedLifecycleTests` bind
  `Core/ApiSharedLifecycle.cs` to stand-in types with APIShared's names and shapes).
- In game, windowless, with the switch on:
  `.\scripts\build.ps1; msbuild tests\CrusaderDEHandicap.SelfTest\CrusaderDEHandicap.SelfTest.csproj -restore /p:Configuration=Release; .\scripts\test_headless.ps1 -WorkLogClaim "<claim>" -Build bin\Release -ApiSharedLifecycle` (since 2026-12-04 run by the shcde-byzantine-mod self-test runner, scenario H1; `-Build` installs the not-installed build for the run by receipt and rolls it back afterwards).
  Every check of the normal run must still pass. In addition: the adapter registered, and each
  APIShared start of the run (the skirmish, the loaded save, the second mission) built the mission
  state once, with no APIShared warning and no multiplayer verdict. Without `-ApiSharedLifecycle`, the
  same run checks that nothing came from APIShared.
- Two PCs: `docs/TEST_CARD_1.3.x.md` with the switch on and the same APIShared version on both.

## Open

- Answered for the self-test's routes (run selftest-20261128-092550, APIShared 0.73.4): APIShared's
  Start came right after the SE build each time: a new skirmish after OnStartMap Post, the loaded save
  after OnLoadSave Post, and the second mission likewise. All three builds logged "handicap systems
  active". Campaign and trail starts and multiplayer are not covered by that run.
- The old path stays the only required path for at least two releases after 1.3.10 (plan rule);
  only then could the switch default change, and only after in-game and two-PC evidence.
