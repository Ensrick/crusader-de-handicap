// Systems/MissionLifecycle.cs
//
// PURPOSE: Builds the mod's mission state (production cost scaling, army upkeep registrations and
//   the live config comments) whenever a mission becomes playable, in one fixed order:
//     1. ProductionCostSystem.RestoreLeftovers   put back cost cells this mod still has changed
//     2. ConfigRefreshSystem.Refresh             read base costs and recruit prices into the TOML comments
//     3. ProductionCostSystem.BuildMissionState  apply the scaled next-placement costs (no cache since 1.3.3)
//     4. ArmyUpkeepSystem.BuildMissionState      register the local player's upkeep units
//   Every step is idempotent, so building twice for the same mission gives the same state.
//
// TRIGGERS (SE v2.14.1):
//   - OnStartMap Post: a new game, a restart, the next campaign mission, a multiplayer save load.
//     Raised only by the campaign, skirmish and non-skirmish start-handler detours
//     (Detours/BulkMapLoaderDetours.cs:235-339).
//   - OnLoadSave Post (not an editor-map load): a single-player save load. SE's DLL_LoadSaveGame
//     detour raises OnLoadSave Pre, runs the game's loader, then raises Post with the native state
//     restored (BulkMapLoaderDetours.cs:166-193); it raises no OnStartMap. SE raises Post whatever
//     the loader returned (:180-185), and which value means success is [unverified], so the build
//     runs either way and the [Mission] line logs the value. After a failed load the running
//     mission is rebuilt (its state was cleared at Pre): costs are scaled again, upkeep units are
//     registered at the current month (open: needs a verified success value to keep them).
//   - OnPostLoad Post with FromSaveGame, right after such a load: Unity's post-loading of the save
//     has finished (ManagedHooks/EditorDirector_Hooks.cs:14-26; EventAPI/MapLoaderR3EventHooks.cs:
//     39-44; SE 2.9.0+). SE starts a loaded save's Lua the same way (LUA/LuaManager.cs:253-269).
//     The decision is confirmed here, and the state is built again only when it was torn down since
//     the OnLoadSave Post build (an unload of the previous map after OnLoadSave Post: ordering
//     [unverified]), because post-loading may already run the simulation; every system locks its
//     own state for that case. If the confirmation turns the mission multiplayer, the costs this
//     mod wrote are put back at once.
//   Whether a single-player save load also raises OnStartMap is the open question of the
//   FWP-P1-02a probe (SE source says no). It does not matter here: any extra build of the same
//   mission changes nothing.
//
// SAVE-LOAD SEQUENCE (all called from here, in this order, so nothing depends on which class
//   subscribed first; each step is isolated, so a failing one never skips the others):
//   OnLoadSave Pre:  ArmyUpkeepSystem.BeginSaveLoad, ProductionCostSystem.RestoreLeftovers
//   OnLoadSave Post: MultiplayerGuard.OnSaveLoaded, ArmyUpkeepSystem.EndSaveLoad, Build
//   OnPostLoad Post: MultiplayerGuard.ConfirmAfterSaveLoad, Build if torn down, ArmyUpkeepSystem.EndSaveLoadWindow
//   Editor-map loads only reach ArmyUpkeepSystem.OnEditorMapLoad, and an OnPostLoad that does not
//   follow a single-player save load only closes the upkeep load window.
//   SE's own OnLoadSave handler (archive and mod save data, GameMapArchiveManagerAPI.cs:90-127)
//   was subscribed during SE's LibraryLoaded, before this plugin's (Bootstrap/Plugin.cs:375), so
//   the save's data is read before these steps.
//
// ORDER OF SUBSCRIPTION: Plugin.cs initializes this class LAST, after MultiplayerGuard, whose
//   OnStartMap handler (Pre and Post) must decide before the OnStartMap Post build (R3 notifies in
//   subscription order).
//
// MULTIPLAYER: the scaling and upkeep builds check MultiplayerGuard.WritesAllowed themselves and do
//   nothing in a multiplayer mission; the config refresh only reads and rewrites the mod's own
//   config files, as it always did at map start.
//
using System;
using System.Runtime.CompilerServices;
using R3;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.MapLoader;

namespace CrusaderDEHandicap.Systems
{
    internal static class MissionLifecycle
    {
        // A build has run for the current mission and nothing has torn it down since. Map events only.
        private static volatile bool _built;

        // A single-player save load has passed OnLoadSave Post and its OnPostLoad has not come yet.
        private static volatile bool _awaitingPostLoad;

        internal static void Initialize()
        {
            MapLoaderR3EventHooks.OnStartMap.Observable.Subscribe(OnStartMap);
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => _built = false);
            MapLoaderR3EventHooks.OnLoadSave.Observable.Subscribe(OnLoadSave);
            try { SavePostLoadHook.Subscribe(); }
            catch (Exception ex)
            {
                Plugin.Logger.LogInfo(
                    $"[Mission] SE OnPostLoad is not available ({ex.GetType().Name}; needs SE 2.9.0): the state of a loaded save is built at OnLoadSave only.");
            }
            Plugin.Logger.LogInfo("[Mission] Initialized: mission state is built at map start and after a single-player save load.");
        }

        /// <summary>
        /// OnPostLoad exists since SE 2.9.0. Its subscription, and the lambdas that name its event
        /// type, live in this nested class (the compiler puts them in this class's own closure
        /// type), so on an older SE only Subscribe fails, inside the caller's try, and nothing else
        /// in MissionLifecycle references the missing type.
        /// </summary>
        private static class SavePostLoadHook
        {
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static void Subscribe()
            {
                MapLoaderR3EventHooks.OnPostLoad.Observable
                    .Where(a => a.Phase == EventHookPhase.Post && a.FromSaveGame)
                    .Subscribe(_ => OnSavePostLoaded());
            }
        }

        private static void OnStartMap(MapStartEventArgs args)
        {
            if (args.Phase == EventHookPhase.Pre)
            {
                _built = false; // the systems' own Pre handlers put back and clear the previous mission
                return;
            }
            Build("map start");
        }

        private static void OnLoadSave(LoadSaveGameEventArgs args)
        {
            bool pre = args.Phase == EventHookPhase.Pre;
            if (args.LoadingEditorMap)
            {
                _awaitingPostLoad = false;
                Step("editor map load", () => ArmyUpkeepSystem.OnEditorMapLoad(pre));
                return;
            }

            if (pre)
            {
                _built = false;
                _awaitingPostLoad = false;
                Step("upkeep save-load start", ArmyUpkeepSystem.BeginSaveLoad);
                Step("cost restore", () => ProductionCostSystem.RestoreLeftovers("Save load", "the running mission had changed"));
                return;
            }

            Step("multiplayer decision", MultiplayerGuard.OnSaveLoaded);
            Step("upkeep save-load end", ArmyUpkeepSystem.EndSaveLoad);
            Build("save load", $"loader returned {args.ReturnValue}");
            _awaitingPostLoad = true;
        }

        private static void OnSavePostLoaded()
        {
            if (_awaitingPostLoad)
            {
                _awaitingPostLoad = false;
                bool turnedMultiplayer = false;
                Step("multiplayer confirmation", () => turnedMultiplayer = MultiplayerGuard.ConfirmAfterSaveLoad());
                if (turnedMultiplayer)
                    Step("cost restore", () => ProductionCostSystem.RestoreLeftovers("Multiplayer detected after the save load", "this mission had changed"));
                else if (!_built)
                    Build("save post-load");
            }
            Step("upkeep save-load window", ArmyUpkeepSystem.EndSaveLoadWindow);
        }

        /// <summary>Builds the mission state. Every step is isolated: one failing never skips the next.</summary>
        /// <param name="note">Extra detail for the [Mission] log line only.</param>
        /// <param name="markBuilt">
        /// False for the optional APIShared build (Systems/ApiSharedLifecycleAdapter.cs): it must not
        /// stop the OnPostLoad rebuild above, so the Script Extender path behaves as without it.
        /// </param>
        internal static void Build(string trigger, string note = null, bool markBuilt = true)
        {
            Plugin.Logger.LogInfo(
                $"[Mission] Building mission state ({trigger}{(note == null ? "" : "; " + note)}); handicap systems {(MultiplayerGuard.WritesAllowed ? "active" : "inactive (multiplayer or undecided)")}.");
            Step("cost restore", () => ProductionCostSystem.RestoreLeftovers($"Mission state ({trigger})", "an earlier build of this mission had changed"));
            Step("config refresh", ConfigRefreshSystem.Refresh);
            Step("cost scaling", () => ProductionCostSystem.BuildMissionState(trigger));
            Step("upkeep", () => ArmyUpkeepSystem.BuildMissionState(trigger));
            if (markBuilt) _built = true;
        }

        private static void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[Mission] Step '{name}' failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
