// Plugin.cs
//
// PURPOSE: Main BepInEx plugin entry point for CrusaderDEHandicap.
//
// INITIALIZATION FLOW:
// 1. Awake() - Registers SHCDE-SE library load event
// 2. CrusaderLibrary_LibraryLoaded() - Acquires APIs, loads config, initializes systems
//
// AI AGENT NOTES:
// - Plugin GUID "CrusaderDEHandicap" MUST match folder name in BepInEx/plugins/
// - Hard dependency on SHCDE-SE; soft dependencies (load order only) on CrusaderDETweaker and on
//   APIShared ("APIShared_Serp"). APIShared is used only with UseApiSharedLifecycle on, by
//   reflection, never referenced at compile time (Systems/ApiSharedLifecycleAdapter.cs)
// - All API access goes through static properties on this class
// - Systems subscribe to SE events inside their own Initialize() calls; the mission state itself
//   (cost scaling, upkeep registrations, config comments) is built by Systems/MissionLifecycle.cs
//   at map start and after a single-player save load
// - Multiplayer: the mod changes nothing in a multiplayer game (Systems/MultiplayerGuard.cs).
//   info.json declares NetworkMode 0 (client-side) for that reason; switch to 1 only together
//   with real multiplayer support.
// - Version: PluginInfo.Version and info.json "Version" must always agree.
//
using System;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using SHCDESE.API;
using SHCDESE.GameGlobals;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Systems;

namespace CrusaderDEHandicap
{
    internal static class PluginInfo
    {
        internal const string Guid    = "CrusaderDEHandicap";
        internal const string Name    = "Crusader DE Handicap";
        internal const string Version = "1.3.10"; // must match info.json "Version"
    }

    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    [BepInDependency(SHCDESE.BepInEx.Bootstrap.Plugin.PLUGIN_GUID, "2.8.0")] // SE 2.0 is ABI-breaking; built against 2.8.0
    [BepInDependency("CrusaderDETweaker", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(ApiSharedLifecycleAdapter.ApiSharedGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        internal static Plugin Instance { get; private set; }
        internal new static ManualLogSource Logger;

        internal static GameUnitManagerAPI     UnitApi     { get; private set; }
        internal static GameBuildingManagerAPI BuildingApi { get; private set; }
        internal static GamePlayerManagerAPI   PlayerApi   { get; private set; }
        internal static GameGlobalsManager     GlobalsApi  { get; private set; }

        private bool _isInitialized;

        private void Awake()
        {
            Instance = this;
            Logger = base.Logger;
            Logger.LogInfo("CrusaderDEHandicap loading...");
            ApiSharedLifecycleAdapter.CaptureUnityThread();   // Awake runs on the Unity thread

            SHCDESE.API.LowLevel.CrusaderLibrary.Instance.LibraryLoaded += _ => OnLibraryLoaded();
        }

        private void OnLibraryLoaded()
        {
            if (_isInitialized) return;

            try
            {
                UnitApi     = GameUnitManagerAPI.Instance;
                BuildingApi = GameBuildingManagerAPI.Instance;
                PlayerApi   = GamePlayerManagerAPI.Instance;
                GlobalsApi  = GameGlobalsManager.Instance;

                if (UnitApi == null || BuildingApi == null || PlayerApi == null)
                {
                    Logger.LogError("Failed to acquire game APIs — plugin cannot function.");
                    return;
                }

                HandicapConfig.Initialize();
                // MultiplayerGuard first: it decides single-player vs multiplayer at OnStartMap
                // Pre, OnLoadSave Post and OnPostLoad, before any system handler can write.
                MultiplayerGuard.Initialize();
                ConfigRefreshSystem.Initialize();
                ProductionCostSystem.Initialize();
                ArmyUpkeepSystem.Initialize();
                // MissionLifecycle LAST: its OnStartMap Post build must run after MultiplayerGuard's
                // decision for the same event (R3 notifies in subscription order). On a save load it
                // calls every step itself, in order: decision, upkeep bookkeeping, RestoreLeftovers,
                // config refresh (true base costs), then the cost and upkeep builds.
                MissionLifecycle.Initialize();
                // Optional, default off (UseApiSharedLifecycle): APIShared mission starts add a build.
                // After everything above, so the Script Extender path is complete without it.
                try { ApiSharedLifecycleAdapter.Initialize(); }
                catch (Exception ex) { Logger.LogError($"[APIShared] Lifecycle adapter failed to start: {ex.GetType().Name}: {ex.Message}"); }

                _isInitialized = true;
                Logger.LogInfo("CrusaderDEHandicap initialized successfully.");
            }
            catch (Exception ex)
            {
                Logger.LogError($"CrusaderDEHandicap failed to initialize: {ex.Message}");
                Logger.LogError(ex.StackTrace);
            }
        }

    }
}
