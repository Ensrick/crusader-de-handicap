// Systems/ArmyUpkeepSystem.cs
//
// PURPOSE: Drains gold from the local human player on a configurable schedule as army upkeep.
//
// HOW IT WORKS:
//   1. OnStartMap: scan all existing units and register them with the current absolute month.
//   2. OnUnitCreate (Post): register newly recruited units with their spawn absolute month.
//   3. GameTimeManagerAPI.CurrentMonthReactive: fires whenever the in-game month changes.
//   4. OnMonthTick: for each alive unit owned by the local player:
//       a. Check MonthsBeforeUpkeep (grace period).
//       b. Check UpkeepPeriodMonths (billing interval: every N months after grace ends).
//       c. Accumulate flat gold upkeep and drain it in one call.
//
// AI AGENT NOTES:
// - Absolute month = year * 12 + month (e.g. March 1178 = 1178*12+3 = 14139).
//   This avoids year-rollover issues when computing monthsAlive.
// - Units without a registration entry are SKIPPED in OnMonthTick (not defaulted to month 0).
// - OnUnloadMap clears _unitRegisteredMonth and resets _lastAbsMonth to prevent stale state.
// - Only the local human player is ever charged.
// - UpkeepPeriodMonths is per-unit: 1 = every month, 3 = every 3 months after grace ends.
// - Month detection uses GameTimeManagerAPI.CurrentMonthReactive (NOT Update() polling),
//   because Plugin.Update() was found to never fire in this game engine setup.
// - Multiplayer (MultiplayerGuard): no registration and no billing in a multiplayer mission.
//   Every handler checks MultiplayerGuard.WritesAllowed before doing any work.
//
using System;
using System.Collections.Generic;
using R3;
using SHCDESE.API;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.Units;
using SHCDESE.Interop;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Systems
{
    /// <summary>
    /// Drains gold from the local human player on a configurable monthly schedule.
    /// Billing is per-unit: each unit type has its own upkeep cost, grace period, and billing interval.
    /// </summary>
    internal static class ArmyUpkeepSystem
    {
        // unit instance ID → absolute month (year*12+month) it was registered
        private static readonly Dictionary<int, uint> _unitRegisteredMonth = new Dictionary<int, uint>();

        // Last absolute month billed. 0 = not yet initialized on a map.
        private static uint _lastAbsMonth;

        internal static void Initialize()
        {
            // OnStartMap/OnUnloadMap are each raised TWICE per map transition (Phase.Pre and
            // Phase.Post). Filter to a single phase so registration/cleanup runs exactly once:
            //   OnStartMap  -> Post: units from a loaded save exist and the local player is set.
            //   OnUnloadMap -> Pre:  clear state while the session is still valid.
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Post)
                .Subscribe(_ => OnStartMap());
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnUnloadMap());

            UnitR3EventHooks.OnUnitCreate.Observable.Subscribe(OnUnitCreate);

            // Subscribe to month changes via the proper SHCDE-SE reactive API.
            // CurrentMonthReactive fires whenever the in-game month value changes.
            // Plugin.Update() polling was found unreliable in this game engine setup.
            GameTimeManagerAPI.CurrentMonthReactive.Subscribe(OnMonthReactiveChanged);

            Plugin.Logger.LogInfo("[ArmyUpkeepSystem] Initialized.");
        }

        // --- Month change detection via SHCDE-SE reactive API ---

        private static void OnMonthReactiveChanged(uint month)
        {
            if (!HandicapConfig.UpkeepEnabled) return;
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer (or no mission): never bill

            uint abs = GetAbsoluteMonth();
            if (abs == 0) return; // no map loaded yet
            if (abs == _lastAbsMonth) return; // same month (shouldn't happen, but guard)

            bool dbg = HandicapConfig.DebugLogging;
            if (dbg) Plugin.Logger.LogInfo(
                $"[AUS-DBG] Month changed: year={GameTimeManagerAPI.Instance.GetCurrentYear()} month={month} abs={abs} (prev={_lastAbsMonth})");

            _lastAbsMonth = abs;
            OnMonthTick(abs);
        }

        /// <summary>Absolute month counter = year * 12 + month. Avoids year-rollover issues.</summary>
        private static uint GetAbsoluteMonth()
        {
            uint year  = GameTimeManagerAPI.Instance.GetCurrentYear();
            uint month = GameTimeManagerAPI.Instance.GetCurrentMonth();
            if (year == 0 && month == 0) return 0;
            return year * 12 + month;
        }

        // --- Event handlers ---

        private static void OnStartMap()
        {
            _unitRegisteredMonth.Clear();
            _lastAbsMonth = 0;

            if (!HandicapConfig.UpkeepEnabled) return;
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer: register nothing

            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                uint currentMonth = GetAbsoluteMonth();

                int registered = 0;
                foreach (int unitId in Plugin.UnitApi.GetAllAliveUnits())
                {
                    if (unitId <= 0) continue; // GetAllAliveUnits can surface the reserved slot 0; GetOwner(0) logs an error
                    if (Plugin.UnitApi.GetOwner(unitId) != localId) continue;
                    eChimps type = Plugin.UnitApi.GetType(unitId);
                    if (!UpkeepUnits.IsUpkeepUnit(type)) continue;

                    _unitRegisteredMonth[unitId] = currentMonth;
                    registered++;
                }

                Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] OnStartMap: registered {registered} existing units at absMonth={currentMonth}.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnStartMap error: {ex.Message}");
            }
        }

        private static void OnUnloadMap()
        {
            _unitRegisteredMonth.Clear();
            _lastAbsMonth = 0;
        }

        private static void OnUnitCreate(UnitCreateEventArgs args)
        {
            bool dbg = HandicapConfig.DebugLogging;
            if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] OnUnitCreate phase={args.Phase} type={args.UnitType}");

            if (args.Phase != EventHookPhase.Post) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: not Post phase"); return; }
            if (!HandicapConfig.UpkeepEnabled) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: upkeep disabled"); return; }
            if (!MultiplayerGuard.WritesAllowed) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: multiplayer or no mission"); return; }

            try
            {
                eChimps type = args.UnitType;
                if (!UpkeepUnits.IsUpkeepUnit(type)) { if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   Skip: {type} is not an upkeep unit"); return; }

                int unitId  = (int)args.ReturnValue;
                if (unitId <= 0) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: invalid unitId (ReturnValue <= 0)"); return; }
                int owner   = Plugin.UnitApi.GetOwner(unitId);
                int localId = Plugin.PlayerApi.GetLocalPlayerId();

                if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} owner={owner} localId={localId} isAI={Plugin.PlayerApi.IsAIPlayer(owner)}");

                if (owner != localId) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: not local player's unit"); return; }
                if (Plugin.PlayerApi.IsAIPlayer(owner)) { if (dbg) Plugin.Logger.LogInfo("[AUS-DBG]   Skip: local player is AI"); return; }

                uint month = GetAbsoluteMonth();
                _unitRegisteredMonth[unitId] = month;

                int upkeep = UpkeepConfig.GetUpkeepPerMonth(type);
                int grace  = UpkeepConfig.GetMonthsBeforeUpkeep(type);
                int period = UpkeepConfig.GetUpkeepPeriodMonths(type);
                Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] Registered {type} (id={unitId}) at absMonth={month}. upkeep={upkeep}/tick, grace={grace}mo, period={period}mo.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnUnitCreate error: {ex.Message}");
            }
        }

        // --- Monthly drain ---

        private static void OnMonthTick(uint currentMonth)
        {
            bool dbg = HandicapConfig.DebugLogging;
            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] OnMonthTick absMonth={currentMonth} localId={localId} isAI={Plugin.PlayerApi.IsAIPlayer(localId)}");
                if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                int[] allUnits = Plugin.UnitApi.GetAllAliveUnits();
                if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   Total alive units: {allUnits.Length}");

                int totalDrain  = 0;
                int unitsBilled = 0;

                foreach (int unitId in allUnits)
                {
                    if (unitId <= 0) continue; // GetAllAliveUnits can surface the reserved slot 0; GetOwner(0) logs an error
                    int owner = Plugin.UnitApi.GetOwner(unitId);
                    if (owner != localId) continue;

                    eChimps type = Plugin.UnitApi.GetType(unitId);
                    if (!UpkeepUnits.IsUpkeepUnit(type))
                    {
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: skip (not upkeep unit)");
                        continue;
                    }

                    int upkeep = UpkeepConfig.GetUpkeepPerMonth(type);
                    if (upkeep <= 0)
                    {
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: skip (upkeep=0)");
                        continue;
                    }

                    // Skip units that were never explicitly registered (avoid charging pre-mod units)
                    if (!_unitRegisteredMonth.TryGetValue(unitId, out uint registeredAt))
                    {
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: skip (no registration entry)");
                        continue;
                    }

                    uint monthsAlive = currentMonth >= registeredAt ? currentMonth - registeredAt : 0u;

                    // Grace period: skip until the unit has existed for MonthsBeforeUpkeep months
                    int grace = UpkeepConfig.GetMonthsBeforeUpkeep(type);
                    if (monthsAlive < (uint)grace)
                    {
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: skip (grace monthsAlive={monthsAlive} < grace={grace})");
                        continue;
                    }

                    // Period check: only bill every UpkeepPeriodMonths months after grace ends
                    int period = UpkeepConfig.GetUpkeepPeriodMonths(type);
                    if (period > 1)
                    {
                        uint effectiveAge = monthsAlive - (uint)grace;
                        if (effectiveAge % (uint)period != 0)
                        {
                            if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: skip (period effectiveAge={effectiveAge} % {period} != 0)");
                            continue;
                        }
                    }

                    if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG]   unitId={unitId} type={type}: BILLING upkeep={upkeep} (monthsAlive={monthsAlive} grace={grace} period={period})");

                    totalDrain += upkeep;
                    unitsBilled++;
                }

                if (totalDrain > 0 && MultiplayerGuard.WritesAllowed) // checked right before the gold write
                {
                    Plugin.PlayerApi.AddPlayerGold(localId, -totalDrain);
                    Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] absMonth={currentMonth}: drained {totalDrain} gold ({unitsBilled} units).");
                }
                else
                {
                    if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] absMonth={currentMonth}: no upkeep due.");
                    else     Plugin.Logger.LogDebug($"[ArmyUpkeepSystem] absMonth={currentMonth}: no upkeep due.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnMonthTick error: {ex.Message}");
            }
        }
    }
}
