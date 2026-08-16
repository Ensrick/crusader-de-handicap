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
// - Hard dependency on SHCDE-SE, soft dependency on CrusaderDETweaker (load order only)
// - All API access goes through static properties on this class
// - Systems subscribe to SE events inside their own Initialize() calls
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
    [BepInPlugin("CrusaderDEHandicap", "Crusader DE Handicap", "1.2.0")]
    [BepInDependency(SHCDESE.BepInEx.Bootstrap.Plugin.PLUGIN_GUID, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("CrusaderDETweaker", BepInDependency.DependencyFlags.SoftDependency)]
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

            SHCDESE.API.LowLevel.CrusaderLibrary.Instance.LibraryLoaded += (handle, memory) => OnLibraryLoaded();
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
                // ConfigRefreshSystem must init BEFORE ProductionCostSystem so its OnStartMap
                // handler runs first and reads building costs at their true base value
                // (before ProductionCostSystem applies scaled costs).
                ConfigRefreshSystem.Initialize();
                ProductionCostSystem.Initialize();
                ArmyUpkeepSystem.Initialize();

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
