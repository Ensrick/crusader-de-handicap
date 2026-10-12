// Systems/ConfigRefreshSystem.cs
//
// PURPOSE: Refreshes the live "# Game base cost:" / "# Recruit cost:" comments in the TOML
//   config files from current game data, at every mission-state build (map start and
//   single-player save load; Systems/MissionLifecycle.cs).
//
// WHY A DEDICATED SYSTEM (and why it must init FIRST):
//   Game APIs (GetWoodCost, GetUnitGoldCost, ...) cannot be called during LibraryLoaded /
//   config Initialize() — doing so causes a native ACCESS_VIOLATION because no game session
//   exists yet. A mission-state build (map start or save load) is the first safe moment. This system snapshots the game's current
//   base costs / recruit costs and hands them to the config classes to rewrite their comments.
//
//   MissionLifecycle calls Refresh after ProductionCostSystem.RestoreLeftovers and before
//   ProductionCostSystem.BuildMissionState, so building costs are read at their true base value,
//   BEFORE any scaled cost is applied, on every build.
//
// AI AGENT NOTES:
// - This system never mutates game state — it only reads costs and rewrites config files.
// - The config classes write each file only when its content actually changed, so repeated
//   map loads with unchanged game data cause no disk churn.
//
using System;
using System.Collections.Generic;
using SHCDESE.Interop;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Systems
{
    internal static class ConfigRefreshSystem
    {
        internal static void Initialize()
        {
            // No event subscription of its own: Systems/MissionLifecycle.cs calls Refresh.
            Plugin.Logger.LogInfo("[ConfigRefreshSystem] Initialized.");
        }

        /// <summary>Reads live costs and rewrites the TOML comment lines (only when their content changed).</summary>
        internal static void Refresh()
        {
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
                Plugin.Logger.LogError($"[ConfigRefreshSystem] Refresh error: {ex.Message}\n{ex.StackTrace}");
            }
        }
    }
}
