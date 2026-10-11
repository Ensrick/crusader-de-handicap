// Systems/ConfigRefreshSystem.cs
//
// PURPOSE: Refreshes the live "# Game base cost:" / "# Recruit cost:" comments in the TOML
//   config files from current game data, once per map load.
//
// WHY A DEDICATED SYSTEM (and why it must init FIRST):
//   Game APIs (GetWoodCost, GetUnitGoldCost, ...) cannot be called during LibraryLoaded /
//   config Initialize() — doing so causes a native ACCESS_VIOLATION because no game session
//   exists yet. OnStartMap is the first safe moment. This system snapshots the game's current
//   base costs / recruit costs and hands them to the config classes to rewrite their comments.
//
//   It is initialized BEFORE ProductionCostSystem in Plugin.cs so that its OnStartMap handler
//   runs first (R3 notifies observers in subscription order). That guarantees building costs
//   are read at their true base value, BEFORE ProductionCostSystem applies any scaled costs.
//
// AI AGENT NOTES:
// - This system never mutates game state — it only reads costs and rewrites config files.
// - The config classes write each file only when its content actually changed, so repeated
//   map loads with unchanged game data cause no disk churn.
//
using System;
using System.Collections.Generic;
using R3;
using SHCDESE.EventAPI;
using SHCDESE.Interop;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Systems
{
    internal static class ConfigRefreshSystem
    {
        internal static void Initialize()
        {
            // OnStartMap is raised TWICE per map load (Phase.Pre BEFORE the game's start
            // handler, Phase.Post AFTER). We only want Post — that is when the map/player are
            // loaded AND it matches the phase ProductionCostSystem scales on. Because this
            // system is initialized before ProductionCostSystem, our Post handler runs first
            // and reads building costs at their true, unscaled base value.
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Post)
                .Subscribe(_ => OnStartMap());
            MapLoaderR3EventHooks.OnLoadSave.Observable
                .Subscribe(a => Plugin.Logger.LogInfo($"[FWP-PROBE] OnLoadSave {a.Phase} (editorMap={a.LoadingEditorMap})"));
            Plugin.Logger.LogInfo("[ConfigRefreshSystem] Initialized.");
        }

        private static void OnStartMap()
        {
            Plugin.Logger.LogInfo("[FWP-PROBE] OnStartMap Post handler entered");
            try
            {
                // Snapshot live base costs BEFORE any other system mutates them.
                var buildingCosts = new Dictionary<eStructs, BaseCostSnapshot>();
                foreach (eStructs b in ProductionStructures.All)
                {
                    buildingCosts[b] = new BaseCostSnapshot
                    {
                        Wood  = Plugin.BuildingApi.GetWoodCost(b),
                        Stone = Plugin.BuildingApi.GetStoneCost(b),
                        Iron  = Plugin.BuildingApi.GetIronIngotCost(b),
                        Pitch = Plugin.BuildingApi.GetRawPitchCost(b),
                        Gold  = Plugin.BuildingApi.GetGoldCost(b),
                    };
                }

                var unitRecruitGold = new Dictionary<eChimps, int>();
                foreach (eChimps u in UpkeepUnits.All)
                    unitRecruitGold[u] = Plugin.UnitApi.GetUnitGoldCost(u);

                ProductionCostConfig.RefreshFromGame(
                    b => buildingCosts.TryGetValue(b, out BaseCostSnapshot c) ? c : default(BaseCostSnapshot));
                UpkeepConfig.RefreshFromGame(
                    u => unitRecruitGold.TryGetValue(u, out int g) ? g : 0);

                Plugin.Logger.LogInfo(
                    $"[ConfigRefreshSystem] Refreshed config comments from game data " +
                    $"({buildingCosts.Count} buildings, {unitRecruitGold.Count} units).");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ConfigRefreshSystem] OnStartMap error: {ex.Message}\n{ex.StackTrace}");
            }
        }
    }
}
