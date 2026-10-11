// Systems/ProductionCostSystem.cs
//
// PURPOSE: Applies exponential cost scaling when the local human player places production buildings.
//
// HOW IT WORKS:
//   1. OnStartMap: cache base costs for all tracked types; apply initial scaled costs
//      based on any buildings already present (e.g., loaded save game).
//   2. OnBuildingSpawn (Post): N = count after placement; call SetXCost(type, base * (N+1)^exp)
//      so the NEXT placement of this type costs more. The game enforces the new cost
//      and the Noesis GUI updates automatically.
//   3. OnBuildingBulldoze / OnBuildingDelete (Pre): read type/owner before deletion;
//      M = count - 1 (after removal); call SetXCost to scale cost back down.
//   4. OnUnloadMap: restore all modified costs to their cached base values.
//   5. OnStartMap (Pre): if an earlier mission's changes were not restored (step 4 did not run
//      or failed), put them back before anything reads the table (RestoreLeftovers).
//
// MULTIPLAYER (MultiplayerGuard): in a multiplayer mission nothing is cached and no scaled cost
//   is written; every scaling path checks MultiplayerGuard.WritesAllowed first. The two restore
//   paths do not check it, by design: OnUnloadMap writes only what _baseCosts holds (empty in a
//   multiplayer mission), and RestoreLeftovers at OnStartMap Pre puts back only cells this mod
//   left changed by an earlier single-player mission (toward base, so never a new difference).
//
// AI AGENT NOTES:
// - SetWoodCost / SetStoneCost / etc. write to BOTH the native cost array (game enforcement)
//   AND the Noesis visual pointer (GUI display). No manual RemoveGood needed.
// - Base costs are cached from GetXCost at map start, before any SetXCost calls.
//   This captures any CrusaderDETweaker overrides that may be active.
// - Only fires for the local human player. AI is never affected.
// - OnBuildingBulldoze and OnBuildingDelete use Pre phase so building data is still
//   valid for type/owner lookup.
// - N^0 = 1 → exp=0 means cost never scales (always base). This is correct behaviour.
//
using System;
using System.Collections.Generic;
using R3;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.Buildings;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Core;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Systems
{
    internal static class ProductionCostSystem
    {
        // Cached base costs per building type, read once at map start.
        private static readonly Dictionary<eStructs, (int Wood, int Stone, int Iron, int Pitch, int Gold)> _baseCosts
            = new Dictionary<eStructs, (int, int, int, int, int)>();

        // Last values this mod wrote per building type in the current mission. Cleared once they
        // are restored; anything still here at the next mission start is put back then.
        private static readonly Dictionary<eStructs, (int Wood, int Stone, int Iron, int Pitch, int Gold)> _written
            = new Dictionary<eStructs, (int, int, int, int, int)>();

        internal static void Initialize()
        {
            // OnStartMap/OnUnloadMap are each raised TWICE per map transition (Phase.Pre and
            // Phase.Post). Without a phase filter, OnStartMap would run twice: the first pass
            // scales the costs, the second pass would re-read those SCALED costs as if they were
            // base and scale again (compound). Filter to a single phase:
            //   OnStartMap  -> Pre:  put back anything an earlier mission left (RestoreLeftovers),
            //                        before ConfigRefreshSystem and step 1 read the table at Post.
            //   OnStartMap  -> Post: the map, local player, and any loaded-save buildings exist.
            //   OnUnloadMap -> Pre:  restore base costs while the session is still valid.
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => RestoreLeftovers());
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Post)
                .Subscribe(_ => OnStartMap());
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnUnloadMap());
            BuildingR3EventHooks.OnBuildingSpawn.Observable.Subscribe(OnBuildingSpawn);
            BuildingR3EventHooks.OnBuildingBulldoze.Observable.Subscribe(OnBuildingBulldoze);
            BuildingR3EventHooks.OnBuildingDelete.Observable.Subscribe(OnBuildingDelete);

            Plugin.Logger.LogInfo("[ProductionCostSystem] Initialized.");
        }

        // --- Map lifecycle ---

        private static void OnStartMap()
        {
            RestoreLeftovers(); // no-op when the Pre-phase pass already ran
            _baseCosts.Clear();

            if (!ProductionCostConfig.Enabled) return;
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer: cache nothing, write nothing

            try
            {
                // Cache base costs before any SetXCost calls.
                foreach (eStructs type in ProductionStructures.All)
                {
                    _baseCosts[type] = (
                        Plugin.BuildingApi.GetWoodCost(type),
                        Plugin.BuildingApi.GetStoneCost(type),
                        Plugin.BuildingApi.GetIronIngotCost(type),
                        Plugin.BuildingApi.GetRawPitchCost(type),
                        Plugin.BuildingApi.GetGoldCost(type)
                    );
                }

                // Apply scaled costs based on buildings already present (e.g., loaded save).
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                int updated = 0;
                foreach (eStructs type in ProductionStructures.All)
                {
                    int M = CountBuildingsOfType(localId, type);
                    UpdateCostForNextPlacement(type, M);
                    if (M > 0) updated++;
                }

                Plugin.Logger.LogInfo($"[ProductionCostSystem] OnStartMap: costs cached for {_baseCosts.Count} types; {updated} types had existing buildings.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] OnStartMap error: {ex.Message}\n{ex.StackTrace}");
            }
        }

        private static void OnUnloadMap()
        {
            // Restore costs to base so a subsequent game session starts clean. In a multiplayer
            // mission _baseCosts is empty (nothing was cached), so this writes nothing.
            try
            {
                foreach (var kvp in _baseCosts)
                {
                    eStructs type = kvp.Key;
                    var (wood, stone, iron, pitch, gold) = kvp.Value;
                    Plugin.BuildingApi.SetWoodCost(type,     wood);
                    Plugin.BuildingApi.SetStoneCost(type,    stone);
                    Plugin.BuildingApi.SetIronIngotCost(type, iron);
                    Plugin.BuildingApi.SetRawPitchCost(type, pitch);
                    Plugin.BuildingApi.SetGoldCost(type,     gold);
                }
                _written.Clear();
                _baseCosts.Clear();
            }
            catch (Exception ex)
            {
                // Keep _baseCosts and _written: RestoreLeftovers puts them back at the next mission start.
                Plugin.Logger.LogError($"[ProductionCostSystem] OnUnloadMap restore error: {ex.Message}. Retrying at the next mission start.");
            }
        }

        /// <summary>
        /// Puts back cost cells an earlier mission changed and did not restore, so nothing this
        /// mod wrote in a single-player mission survives into the next mission (multiplayer
        /// included). Writes only cells this mod changed (see CostRestore). Runs at OnStartMap
        /// Pre, before anything reads the table; a no-op in the normal case.
        /// </summary>
        private static void RestoreLeftovers()
        {
            if (_written.Count == 0)
            {
                _baseCosts.Clear();
                return;
            }

            int restored = 0;
            try
            {
                foreach (var kvp in _written)
                {
                    eStructs type = kvp.Key;
                    if (!_baseCosts.TryGetValue(type, out var b)) continue;
                    var w = kvp.Value;
                    int v;
                    if (CostRestore.TryGetRestoreValue(b.Wood,  w.Wood,  Plugin.BuildingApi.GetWoodCost(type),      out v)) { Plugin.BuildingApi.SetWoodCost(type, v);      restored++; }
                    if (CostRestore.TryGetRestoreValue(b.Stone, w.Stone, Plugin.BuildingApi.GetStoneCost(type),     out v)) { Plugin.BuildingApi.SetStoneCost(type, v);     restored++; }
                    if (CostRestore.TryGetRestoreValue(b.Iron,  w.Iron,  Plugin.BuildingApi.GetIronIngotCost(type), out v)) { Plugin.BuildingApi.SetIronIngotCost(type, v); restored++; }
                    if (CostRestore.TryGetRestoreValue(b.Pitch, w.Pitch, Plugin.BuildingApi.GetRawPitchCost(type),  out v)) { Plugin.BuildingApi.SetRawPitchCost(type, v);  restored++; }
                    if (CostRestore.TryGetRestoreValue(b.Gold,  w.Gold,  Plugin.BuildingApi.GetGoldCost(type),      out v)) { Plugin.BuildingApi.SetGoldCost(type, v);      restored++; }
                }
                if (restored > 0)
                    Plugin.Logger.LogInfo($"[ProductionCostSystem] Mission start: put back {restored} building cost values left changed by the previous mission.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] RestoreLeftovers error: {ex.Message}");
            }
            finally
            {
                _written.Clear();
                _baseCosts.Clear();
            }
        }

        // --- Building events ---

        private static void OnBuildingSpawn(BuildingSpawnEventArgs args)
        {
            bool dbg = HandicapConfig.DebugLogging;

            if (args.Phase != EventHookPhase.Post)
            {
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG] OnBuildingSpawn phase={args.Phase} — skipping (not Post)");
                return;
            }
            if (!ProductionCostConfig.Enabled)
            {
                if (dbg) Plugin.Logger.LogInfo("[PCS-DBG] OnBuildingSpawn — feature disabled");
                return;
            }
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer (or no mission): no work at all

            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG] OnBuildingSpawn: {args.Building} playerId={args.PlayerId} localId={localId}");

                if (args.PlayerId != localId) { if (dbg) Plugin.Logger.LogInfo("[PCS-DBG]   Skip: not local player"); return; }
                if (Plugin.PlayerApi.IsAIPlayer(localId)) { if (dbg) Plugin.Logger.LogInfo("[PCS-DBG]   Skip: AI player"); return; }

                eStructs type = args.Building;
                if (!ProductionStructures.IsProduction(type)) { if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   Skip: {type} not tracked"); return; }

                int M = CountBuildingsOfType(localId, type);
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   {type}: count after placement M={M}, setting cost for next (M+1={M + 1})");

                UpdateCostForNextPlacement(type, M, dbg);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] OnBuildingSpawn error: {ex.Message}\n{ex.StackTrace}");
            }
        }

        private static void OnBuildingBulldoze(BuildingBulldozeEventArgs args)
        {
            if (args.Phase != EventHookPhase.Pre) return;
            if (!ProductionCostConfig.Enabled) return;
            if (!MultiplayerGuard.WritesAllowed) return;
            HandleBuildingRemoval(args.BuildingId);
        }

        private static void OnBuildingDelete(BuildingDeleteEventArgs args)
        {
            if (args.Phase != EventHookPhase.Pre) return;
            if (!ProductionCostConfig.Enabled) return;
            if (!MultiplayerGuard.WritesAllowed) return;
            HandleBuildingRemoval(args.BuildingId);
        }

        private static void HandleBuildingRemoval(int buildingId)
        {
            bool dbg = HandicapConfig.DebugLogging;
            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                int owner   = Plugin.BuildingApi.GetOwner(buildingId);
                if (owner != localId) return;
                if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                eStructs type = Plugin.BuildingApi.GetType(buildingId);
                if (!ProductionStructures.IsProduction(type)) return;

                // Pre phase: building still exists in count. After removal, M = count - 1.
                int M = Math.Max(0, CountBuildingsOfType(localId, type) - 1);
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG] BuildingRemoval: {type} id={buildingId} M_after={M}, setting cost for next (M+1={M + 1})");

                UpdateCostForNextPlacement(type, M, dbg);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] HandleBuildingRemoval error: {ex.Message}\n{ex.StackTrace}");
            }
        }

        // --- Cost update ---

        /// <summary>
        /// Sets the cost for this building type based on the player currently owning M of them.
        /// The next placement will be building #(M+1), so cost = base * (M+1)^exp.
        /// </summary>
        private static void UpdateCostForNextPlacement(eStructs type, int M, bool dbg = false)
        {
            if (!MultiplayerGuard.WritesAllowed) return; // checked right before every table write
            if (!_baseCosts.TryGetValue(type, out var b)) return;

            double exp  = ProductionCostConfig.GetExponent(type);
            int    nextN = M + 1; // ordinal of the next placement

            int wood  = NextCost(b.Wood,  nextN, exp);
            int stone = NextCost(b.Stone, nextN, exp);
            int iron  = NextCost(b.Iron,  nextN, exp);
            int pitch = NextCost(b.Pitch, nextN, exp);
            int gold  = NextCost(b.Gold,  nextN, exp);

            if (dbg) Plugin.Logger.LogInfo(
                $"[PCS-DBG]   {type} exp={exp:F2} N={nextN}: wood={wood} stone={stone} iron={iron} pitch={pitch} gold={gold}");

            // Recorded before writing, so a write that fails halfway is still put back later.
            _written[type] = (wood, stone, iron, pitch, gold);
            Plugin.BuildingApi.SetWoodCost(type,      wood);
            Plugin.BuildingApi.SetStoneCost(type,     stone);
            Plugin.BuildingApi.SetIronIngotCost(type, iron);
            Plugin.BuildingApi.SetRawPitchCost(type,  pitch);
            Plugin.BuildingApi.SetGoldCost(type,      gold);

            Plugin.Logger.LogInfo(
                $"[ProductionCostSystem] {type}: next placement cost → wood={wood} stone={stone} iron={iron} pitch={pitch} gold={gold} (N={nextN}, exp={exp:F2})");
        }

        private static int NextCost(int baseCost, int N, double exp)
        {
            if (baseCost <= 0 || N <= 0) return baseCost;
            double scaled = baseCost * Math.Pow(N, exp);
            return scaled >= int.MaxValue ? int.MaxValue : (int)scaled;
        }

        private static int CountBuildingsOfType(int playerId, eStructs type)
        {
            var results = new List<int>();
            Plugin.BuildingApi.GetAllBuildings(
                results,
                stateFilter:  AliveState.IsAlive,
                buildingType: type,
                relationship: PlayerRelationship.Self,
                povPlayerId:  playerId);
            return results.Count;
        }
    }
}
