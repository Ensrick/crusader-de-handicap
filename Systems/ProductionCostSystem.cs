// Systems/ProductionCostSystem.cs
//
// PURPOSE: Applies exponential cost scaling when the local human player places production buildings.
//
// HOW IT WORKS (cell rules in Core/CostScaling.cs):
//   1. Mission state (BuildMissionState, called by Systems/MissionLifecycle.cs at OnStartMap Post
//      and after a single-player save load): for every tracked type the local player already owns
//      (e.g., a loaded save), set the scaled cost of the next placement.
//   2. OnBuildingSpawn (Post): the game charges this placement AFTER the event, at the price then in
//      the table, so the event sets the price of this placement: number N+1 where N is owned before it
//      (the new building is still NeedsInit, not counted). Once the game has charged it (OnBuildStructure
//      Post, or the next game tick for a building placed another way) the price of the next placement,
//      N+2, is set, so the build panel shows it (since 1.3.7, Core/OwnedCount.cs; up to 1.3.6 the panel
//      kept showing the price just paid until the next placement). Cost = unscaled * number^exp.
//   3. OnBuildingBulldoze / OnBuildingDelete (Pre): read type/owner before deletion;
//      M = count - 1 (after removal); the cost scales back down to unscaled * (M+1)^exp. The game's
//      demolish raises Delete Pre (still IsAlive) and then Bulldoze Pre (already MarkedForDeletion):
//      only a building that still counts is subtracted (since 1.3.7; up to 1.3.6 both subtracted one).
//   4. OnUnloadMap (Pre): give back every cell the mod holds (Core/CostRestore.cs decides the value).
//   5. OnStartMap (Pre), and OnLoadSave (Pre) through MissionLifecycle: if an earlier mission's
//      cells were not given back (step 4 did not run or failed), give them back before anything
//      reads the table (RestoreLeftovers). MissionLifecycle also calls it before every build, so a
//      second build of the same mission starts from unscaled values again (idempotent).
//
// WHAT IS WRITTEN (since 1.3.3; FWP-F-05, FWP-C-05):
//   - Nothing while the scaled cost equals the unscaled one (next placement is the first of its
//     type, exponent 0, or a cost of 0). At the default config (every exponent -1, which resolves
//     to 0) the mod never writes the table.
//   - The unscaled cost of a cell is read from the table at the mod's first write of that cell in
//     the mission, so a cost another mod set before then is the one that gets scaled. A value
//     another mod writes later replaces it as the unscaled cost at the next placement or removal
//     of that type (Core/CostScaling.cs).
//   - Restores write only cells the mod holds, never the others.
//   Every scaling write (ApplyLocked) is read back; one that did not land leaves the cell's state
//   as it was. SE's setters return without writing only for an index out of bounds or a null
//   Unity-side pointer (GameBuildingManagerAPI.cs:1303-1314 at SE v2.14.1), and that pointer is
//   null only for building index 0 (GetCostVisualPtr, :1260-1266), STRUCT_NULL, never tracked
//   (Interop/EStructs.cs:9). Restores are not read back: they write a cell the same setter already
//   wrote and read back in this mission. A restore that throws keeps the cell held and is retried
//   at the next restore.
//
// AI LORDS PAY THE SCALED COST TOO (FWP-F-02): SE's cost getters and setters take only a building
//   type, no player (GameBuildingManagerAPI.cs:1287-1448 at SE v2.14.1, one cell per type), so
//   the table holds one price per type for every player. While the local player's scaled cost is
//   in the table, an AI lord placing that type pays it as well. Documented in README and Nexus
//   page; a per-player cost API (FWP-FW-12) would be needed to change it.
//
// THREADS: building events come from the simulation; builds and restores from map events (and a
//   save's post-loading may already run the simulation). Every access to the cell state, and each
//   event's count-and-write, holds _sync. Uncontended in normal play.
//
// COST: every building event of every player is O(1) and allocation-free up to the tracked-type
//   check. A local placement or removal of a tracked type then reads the exponent; at exponent 0
//   with no held cell it returns there. Above 0 it counts the player's buildings of that type in one
//   pass over SE's building array (no allocation; was a list per event up to 1.3.2) and plans five
//   cells. One log line per placement that wrote something.
//
// MULTIPLAYER (MultiplayerGuard): in a multiplayer mission no scaled cost is written; every scaling
//   path checks MultiplayerGuard.WritesAllowed first. The restore paths do not check it, by design:
//   they write only cells this mod holds from a single-player mission (toward the unscaled cost,
//   so never a new difference between peers); in a multiplayer mission the mod holds none.
//
// AI AGENT NOTES:
// - SetWoodCost / SetStoneCost / etc. write to BOTH the native cost array (game enforcement)
//   AND the Unity-side table (build panel display). No manual RemoveGood needed.
// - OnBuildingBulldoze and OnBuildingDelete use Pre phase so building data is still
//   valid for type/owner lookup.
// - N^0 = 1 -> exp=0 means cost never scales (always base). This is correct behaviour.
//
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using R3;
using SHCDESE.API;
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
        // Material order of a row of cells. Names for the log line.
        private const int Materials = 5;
        private const int Wood = 0, Stone = 1, Iron = 2, Pitch = 3, Gold = 4;

        // Tracked types in a fixed order, and their row index. Built once in Initialize.
        private static eStructs[] _types;
        private static Dictionary<eStructs, int> _row;

        // The mod's state per cell: _cells[row * Materials + material]. Guarded by _sync.
        private static CostCell[] _cells;

        // Guards _cells (see THREADS in the header).
        private static readonly object _sync = new object();

        // Placements whose next price is still to be set (row -> building id), under _sync; lock-free hint below.
        private static readonly Dictionary<int, int> _pendingNext = new Dictionary<int, int>();
        private static readonly List<KeyValuePair<int, int>> _pendingBuffer = new List<KeyValuePair<int, int>>(4);
        private static volatile int _pendingCount;

        internal static void Initialize()
        {
            var types = new List<eStructs>(ProductionStructures.All);
            _types = types.ToArray();
            _row = new Dictionary<eStructs, int>(_types.Length);
            for (int i = 0; i < _types.Length; i++) _row[_types[i]] = i;
            _cells = new CostCell[_types.Length * Materials];

            // OnStartMap/OnUnloadMap are each raised TWICE (Phase.Pre and Phase.Post).
            //   OnStartMap  -> Pre:  give back anything an earlier mission left (RestoreLeftovers),
            //                        before anything reads the table.
            //   OnUnloadMap -> Pre:  give back every held cell while the session is still valid.
            // Systems/MissionLifecycle.cs runs RestoreLeftovers at OnLoadSave Pre (before a save
            // replaces the running mission) and runs the build (BuildMissionState) after
            // RestoreLeftovers and ConfigRefreshSystem.Refresh.
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => RestoreLeftovers("Mission start", "left changed by the previous mission"));
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnUnloadMap());
            BuildingR3EventHooks.OnBuildingSpawn.Observable.Subscribe(OnBuildingSpawn);
            BuildingR3EventHooks.OnBuildingBulldoze.Observable.Subscribe(OnBuildingBulldoze);
            BuildingR3EventHooks.OnBuildingDelete.Observable.Subscribe(OnBuildingDelete);
            // The next price after a placement, once the game has charged it (since 1.3.7; Core/OwnedCount.cs).
            BuildingR3EventHooks.OnBuildStructure.Observable
                .Where(a => a.Phase == EventHookPhase.Post)
                .Subscribe(_ => RefreshAfterPlacement());
            GameTimeManagerAPI.Instance.OnTick += _ => RefreshAfterPlacement();

            Plugin.Logger.LogInfo("[ProductionCostSystem] Initialized.");
        }

        // --- Map lifecycle ---

        /// <summary>
        /// Sets the scaled cost of the next placement for every tracked type the local player already
        /// owns. Idempotent: it first gives back what an earlier build wrote, so it always scales from
        /// unscaled values. Called by Systems/MissionLifecycle.cs.
        /// </summary>
        internal static void BuildMissionState(string trigger)
        {
            lock (_sync)
            {
                // MissionLifecycle restored already; this pass only matters if a building event wrote
                // in between (a save's post-loading can run the simulation). No-op otherwise.
                RestoreLeftovers($"Mission state ({trigger})", "an earlier build of this mission had changed");

                if (!ProductionCostConfig.Enabled) return;
                if (!MultiplayerGuard.WritesAllowed) return; // multiplayer: write nothing

                try
                {
                    int localId = Plugin.PlayerApi.GetLocalPlayerId();
                    if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                    bool dbg = HandicapConfig.DebugLogging;
                    int scaledTypes = 0, written = 0;
                    for (int row = 0; row < _types.Length; row++)
                    {
                        eStructs type = _types[row];
                        double exp = ProductionCostConfig.GetExponent(type);
                        if (!(exp > 0)) continue; // never scales: no count, no write
                        int owned = CountOwned(localId, type);
                        if (owned == 0) continue; // next placement is the first: no write
                        int w = ApplyLocked(row, owned + 1, exp, dbg);
                        if (w > 0) { scaledTypes++; written += w; }
                    }

                    Plugin.Logger.LogInfo(
                        $"[ProductionCostSystem] Mission state ({trigger}): {written} cost values written for {scaledTypes} of {_types.Length} tracked types.");
                }
                catch (Exception ex)
                {
                    Plugin.Logger.LogError($"[ProductionCostSystem] BuildMissionState ({trigger}) error: {ex.Message}\n{ex.StackTrace}");
                }
            }
        }

        private static void OnUnloadMap()
        {
            // Give every held cell back so a following game starts clean. A cell whose write-back
            // throws stays held and is retried at the next mission start (RestoreLeftovers).
            RestoreLeftovers("Map unload", "this mission had changed");
        }

        /// <summary>
        /// Gives back every cell this mod holds (Core/CostScaling.cs, Release; the value written is
        /// Core/CostRestore.cs's rule), so nothing this mod wrote in a single-player mission survives
        /// into the next mission (multiplayer included). Cells the mod does not hold are never
        /// written. Runs at OnUnloadMap Pre, OnStartMap Pre, OnLoadSave Pre and before every build;
        /// a no-op when nothing is held.
        /// </summary>
        /// <param name="when">Log prefix: the moment ("Mission start", "Save load", ...).</param>
        /// <param name="whose">Log text: whose values are put back.</param>
        internal static void RestoreLeftovers(string when, string whose)
        {
            lock (_sync)
            {
                if (_cells == null) return;
                _pendingNext.Clear(); // placements of the mission that ends
                _pendingCount = 0;
                int restored = 0;
                for (int i = 0; i < _cells.Length; i++)
                {
                    if (!_cells[i].Held) continue;
                    try
                    {
                        eStructs type = _types[i / Materials];
                        int material = i % Materials;
                        CostCell cell = _cells[i];
                        int value;
                        if (CostScaling.Release(ref cell, GetCost(type, material), out value))
                        {
                            SetCost(type, material, value);
                            restored++;
                        }
                        _cells[i] = cell; // given back only once the write did not throw
                    }
                    catch (Exception ex)
                    {
                        Plugin.Logger.LogError($"[ProductionCostSystem] {when}: restore of a cost value failed ({ex.Message}); retried at the next restore.");
                    }
                }
                if (restored > 0)
                    Plugin.Logger.LogInfo($"[ProductionCostSystem] {when}: put back {restored} building cost values {whose}.");
            }
        }

        // --- Building events ---

        private static void OnBuildingSpawn(BuildingSpawnEventArgs args)
        {
            bool dbg = HandicapConfig.DebugLogging;

            if (args.Phase != EventHookPhase.Post)
            {
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG] OnBuildingSpawn phase={args.Phase}: skipping (not Post)");
                return;
            }
            if (!ProductionCostConfig.Enabled)
            {
                if (dbg) Plugin.Logger.LogInfo("[PCS-DBG] OnBuildingSpawn: feature disabled");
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
                int row;
                if (!_row.TryGetValue(type, out row)) { if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   Skip: {type} not tracked"); return; }

                int buildingId = (int)args.ReturnValue; // the new building (SE CreatePrefab docs, GameBuildingManagerAPI.cs:440-446)
                if (buildingId <= 0) { if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   Skip: {type} spawn returned {args.ReturnValue}"); return; }
                // The game charges this placement after this event, at the price in the table now: set the price
                // of this placement here, and the next one once it has charged (RefreshAfterPlacement).
                if (OnOwnedCountChanged(row, localId, buildingId, CountMoment.ThisPlacement, dbg))
                    lock (_sync)
                    {
                        _pendingNext[row] = buildingId;
                        _pendingCount = _pendingNext.Count;
                    }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] OnBuildingSpawn error: {ex.Message}\n{ex.StackTrace}");
            }
        }

        /// <summary>
        /// After a placement has been charged: OnBuildStructure Post (the end of the player's placement function,
        /// BulkBuildingDetours.cs:986-1015 at SE v2.14.1, also raised while paused) or, for a building placed
        /// another way, the next game tick. Sets the price of the next placement of each type placed since.
        /// </summary>
        private static void RefreshAfterPlacement()
        {
            if (_pendingCount == 0) return; // steady state: one volatile read per tick
            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                bool dbg = HandicapConfig.DebugLogging;
                lock (_sync)
                {
                    _pendingBuffer.Clear();
                    foreach (KeyValuePair<int, int> kv in _pendingNext) _pendingBuffer.Add(kv);
                    _pendingNext.Clear();
                    _pendingCount = 0;
                }
                for (int i = 0; i < _pendingBuffer.Count; i++)
                    OnOwnedCountChanged(_pendingBuffer[i].Key, localId, _pendingBuffer[i].Value, CountMoment.AfterPlacement, dbg);
                _pendingBuffer.Clear();
            }
            catch (Exception ex)
            {
                // Runs from SE's OnTick, which calls every subscriber in one try/catch: never let it escape.
                Plugin.Logger.LogError($"[ProductionCostSystem] Next-price refresh error: {ex.Message}");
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
                int row;
                if (!_row.TryGetValue(type, out row)) return;

                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG] BuildingRemoval: {type} id={buildingId}");
                // Pre phase: one fewer after the removal, while the building still counts (Core/OwnedCount.cs).
                OnOwnedCountChanged(row, localId, buildingId, CountMoment.Removal, dbg);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostSystem] HandleBuildingRemoval error: {ex.Message}\n{ex.StackTrace}");
            }
        }

        /// <summary>When a count is taken, relative to the building of the event (Core/OwnedCount.cs).</summary>
        private enum CountMoment { ThisPlacement, AfterPlacement, Removal }

        /// <summary>
        /// The local player's count of one tracked type changed: set the price the table must hold now (the
        /// price of the placement being charged, or of the next placement). At exponent 0 with no held cell
        /// this returns without counting or writing (the default config).
        /// </summary>
        /// <param name="buildingId">The building placed or being removed.</param>
        /// <returns>True when the type scales or holds cells (a next-price refresh is worth queueing).</returns>
        private static bool OnOwnedCountChanged(int row, int localId, int buildingId, CountMoment moment, bool dbg)
        {
            eStructs type = _types[row];
            double exp = ProductionCostConfig.GetExponent(type);
            lock (_sync) // count and write together, so a concurrent build cannot interleave
            {
                bool scales = exp > 0;
                if (!scales && !RowHeldLocked(row))
                {
                    if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   {type}: exponent {exp:F2}, nothing held: no write");
                    return false;
                }
                int owned = 0;
                if (scales)
                {
                    int counted = CountOwned(localId, type);
                    AliveState state = StateOf(buildingId);
                    bool eventOneCounted = state == AliveState.IsAlive;
                    switch (moment)
                    {
                        case CountMoment.ThisPlacement: owned = OwnedCount.BeforePlacement(counted, eventOneCounted); break;
                        case CountMoment.AfterPlacement: owned = OwnedCount.AfterPlacement(counted, eventOneCounted, state == AliveState.NeedsInit); break;
                        default: owned = OwnedCount.AfterRemoval(counted, eventOneCounted); break;
                    }
                    if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   {type} ({moment}): {counted} counted (IsAlive), building {buildingId} {state}");
                }
                if (dbg) Plugin.Logger.LogInfo($"[PCS-DBG]   {type}: owned M={owned}, price set for placement N={owned + 1}");
                ApplyLocked(row, owned + 1, exp, dbg);
                return true;
            }
        }

        // --- Cost update ---

        /// <summary>
        /// Plans and writes the five cells of one type for "the next placement is number
        /// <paramref name="ordinal"/>" (Core/CostScaling.cs). Writes only cells whose value changes;
        /// reads each write back and keeps the cell's previous state when it did not land.
        /// </summary>
        /// <returns>The number of cells written.</returns>
        private static int ApplyLocked(int row, int ordinal, double exp, bool dbg)
        {
            if (!MultiplayerGuard.WritesAllowed) return 0; // checked right before every table write

            eStructs type = _types[row];
            int written = 0, failed = 0;
            for (int m = 0; m < Materials; m++)
            {
                int i = row * Materials + m;
                CostCell before = _cells[i];
                int value;
                if (!CostScaling.Plan(ref _cells[i], GetCost(type, m), ordinal, exp, out value)) continue;
                try { SetCost(type, m, value); }
                catch { _cells[i] = before; throw; }
                if (GetCost(type, m) != value) { _cells[i] = before; failed++; continue; }
                written++;
            }

            if (written > 0)
                Plugin.Logger.LogInfo(
                    $"[ProductionCostSystem] {type}: next placement cost → wood={GetCost(type, Wood)} stone={GetCost(type, Stone)} iron={GetCost(type, Iron)} pitch={GetCost(type, Pitch)} gold={GetCost(type, Gold)} (N={ordinal}, exp={exp:F2}, {written} values written)");
            else if (dbg)
                Plugin.Logger.LogInfo($"[PCS-DBG]   {type}: N={ordinal} exp={exp:F2}: no value changes, nothing written");
            if (failed > 0)
                Plugin.Logger.LogWarning($"[ProductionCostSystem] {type}: {failed} cost values did not take the written value; left as they are.");
            return written;
        }

        private static bool RowHeldLocked(int row)
        {
            int start = row * Materials;
            for (int m = 0; m < Materials; m++)
                if (_cells[start + m].Held) return true;
            return false;
        }

        private static int GetCost(eStructs type, int material)
        {
            switch (material)
            {
                case Wood:  return Plugin.BuildingApi.GetWoodCost(type);
                case Stone: return Plugin.BuildingApi.GetStoneCost(type);
                case Iron:  return Plugin.BuildingApi.GetIronIngotCost(type);
                case Pitch: return Plugin.BuildingApi.GetRawPitchCost(type);
                default:    return Plugin.BuildingApi.GetGoldCost(type);
            }
        }

        private static void SetCost(eStructs type, int material, int value)
        {
            switch (material)
            {
                case Wood:  Plugin.BuildingApi.SetWoodCost(type, value);      break;
                case Stone: Plugin.BuildingApi.SetStoneCost(type, value);     break;
                case Iron:  Plugin.BuildingApi.SetIronIngotCost(type, value); break;
                case Pitch: Plugin.BuildingApi.SetRawPitchCost(type, value);  break;
                default:    Plugin.BuildingApi.SetGoldCost(type, value);      break;
            }
        }

        /// <summary>
        /// Alive buildings of <paramref name="type"/> owned by <paramref name="playerId"/>: the same
        /// match as SE's GetAllBuildings(IsAlive, type, Self, player) (GameBuildingManagerAPI.cs:1750-1783,
        /// 1806 at SE v2.14.1), counted in one pass over SE's building array without allocating
        /// (QueryBuildings, :1738-1741; GameStructQuery.Enumerator, Interop/Query/GameStructQuery.cs:189-226).
        /// r_AliveState, r_BuildingType and r_PlayerIdOwner have the same name and type from SE v2.8.0
        /// to v2.14.1 (Interop/GameBuilding.cs). NoInlining: a missing member fails here, inside the
        /// caller's try/catch.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CountOwned(int playerId, eStructs type)
        {
            int count = 0;
            var e = Plugin.BuildingApi.QueryBuildings().GetEnumerator();
            while (e.MoveNext())
            {
                ref GameBuilding b = ref e.Current;
                if (b.r_AliveState == AliveState.IsAlive && b.r_BuildingType == type && b.r_PlayerIdOwner == playerId)
                    count++;
            }
            return count;
        }

        /// <summary>
        /// The state of the building of an event (CountOwned counts IsAlive only). A building just placed is
        /// still NeedsInit inside OnBuildingSpawn Post; one being demolished is IsAlive at OnBuildingDelete Pre
        /// and already MarkedForDeletion at the OnBuildingBulldoze Pre that follows (Core/OwnedCount.cs).
        /// TryGetBuildingById exists with this signature from SE v2.8.0 to v2.14.1 (GameBuildingManagerAPI.cs).
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static unsafe AliveState StateOf(int buildingId)
        {
            GameBuilding* b;
            if (buildingId <= 0 || !Plugin.BuildingApi.TryGetBuildingById(buildingId, out b) || b == null) return AliveState.None;
            return b->r_AliveState;
        }
    }
}
