// Systems/ArmyUpkeepSystem.cs
//
// PURPOSE: Drains gold from the local human player on a configurable schedule as army upkeep.
//
// HOW IT WORKS:
//   1. Mission state (BuildMissionState, called by Systems/MissionLifecycle.cs at OnStartMap Post
//      and after a single-player save load): register every alive upkeep unit of the local player.
//      A registration is keyed by the unit's GlobalId and holds its slot id, type and the absolute
//      month it was registered (Core/RegistrationBuilder.cs).
//   2. Recruits: barracks and mercenary-post recruitment does not create a unit; the game turns an
//      existing peasant slot into the soldier over several updates. SE raises OnUnitTransition once,
//      at the purchase, before that happens. The unit is queued and registered on the game tick at
//      which its slot type has changed (settle). Disband is settled the same way and unregisters.
//      Units the game creates directly (SE OnUnitCreate) are queued and registered once alive.
//   3. Deaths: SE OnUnitKilledByMelee / OnUnitKilledByProjectile / OnUnitDelete remove the
//      registration at once; the monthly pass removes every registration whose unit is gone by any
//      other way (fire, pits, drowning, ...).
//   4. Month change (GameTimeManagerAPI.CurrentMonthReactive): first register any alive upkeep unit
//      of the local player that has no registration (a recruitment path SE does not report, a
//      settle that timed out, or the army of a just-loaded save), then, for each registration whose
//      unit is still there, apply the grace period and billing interval and drain the total in one call.
//      The month a mission starts in is never billed (month clock below). Each bill is also shown in
//      the game's message area (Systems/UpkeepMessage.cs, since 1.3.8, switch UpkeepMessage).
//   5. Saves: the registrations and the last billed month are written into the save through SE
//      ModSaveDataAPI (record format in Core/UpkeepRecord.cs) and read back on load. A loaded
//      record supplies the months of the units it names, the first time they are registered. At
//      the end of a save load the billed month is set to the save's last billed month (or, without
//      a readable record, the save's current month), so a reload never bills a month twice.
//      Units in a transient state (neither alive nor dead) keep their registration, and the record
//      stays readable until they are alive again. Saves opened in the map editor are ignored.
//
// SCRIPT EXTENDER FACTS (SE v2.14.1, file:line):
//   - OnUnitTransition is raised only with Phase Pre, from four context hooks inside the native
//     purchase/assignment code: MercenaryOutpost (BulkUnitDetours.cs:752-766, raised :762) and
//     EuropeanBarracks (:768-782, raised :778) are recruits; Worker (:784-804) is a peasant becoming
//     a worker; Disband (:806-821). There is no Post phase and no "finished" event. Sources enum:
//     EventAPI/Units/UnitTransitionEventArgs.cs:6-13. OnUnitCreate is raised only from the
//     c_game_unit_spawn_ex detour (BulkUnitDetours.cs:1620-1645), which recruitment does not call.
//   - While a recruit trains, the slot keeps the peasant type and holds the target in
//     r_TransformIntoUnitOfType (Interop/GameUnit.cs:227). The slot keeps its owner and GlobalId
//     and turns into the target type a few dozen unit updates later [per Serpens's native audit
//     RECRUIT_TRANSFORMATION.md, not SE source]. Settling on "slot type changed and alive" does not
//     depend on that count; MaxSettleTicks (Core/UpkeepRules.cs) drops a purchase that never completes.
//     Whether every recruitment building (guilds, cathedral) goes through these two hooks is
//     [unverified]; the monthly pass registers any unit they miss.
//   - Threads: OnTick is raised from a context hook inside the native main update loop, just before
//     the date update (BulkTimeDetours.cs:38-66, frame provider StrongholdFrameProvider.cs:68-112),
//     not while paused; CurrentMonthReactive is set from the c_game_update_datetime detour in the
//     same loop (BulkTimeDetours.cs:86-91, GameTimeManagerAPI.cs:126-131). Both run on the
//     simulation thread, settle before billing within a tick. Which thread runs the purchase hooks
//     (and so OnUnitTransition) is [unverified]; the queue takes a lock, so any thread works.
//   - Kills: OnUnitKilledByProjectile / OnUnitKilledByMelee, Phase Pre only (BulkUnitDetours.cs:74-96);
//     OnUnitDelete Pre/Post around c_game_unit_delete (:1498-1518).
//   - ModSaveDataAPI (API/ModSaveDataAPI.cs): one handler per identifier (:129-133, a second
//     registration returns false); the save callback runs from the save-file write hook
//     (BulkMapLoaderDetours.cs:70-108 -> GameMapArchiveManagerAPI.cs:361-389 -> ModSaveDataAPI.cs:169-220);
//     returning null leaves the archive entry that was loaded with the save unchanged (:184-188).
//     The load callback runs from SE's OnLoadSave handler for BOTH phases, editor-map loads
//     included, and from its OnLoadMap handler (GameMapArchiveManagerAPI.cs:97-143, 324-352 ->
//     ModSaveDataAPI.cs:228-267), and only when the archive holds this mod's entry.
//     ModSaveDataAPI's onUnload callback is never invoked: its InitializeSubscribers (:80-89) has no
//     caller in v2.14.1, so this mod clears its own state.
//   - OnPostLoad (Post, FromSaveGame) is raised after Unity's post-loading of a save
//     (ManagedHooks/EditorDirector_Hooks.cs:14-26, EventAPI/MapLoaderR3EventHooks.cs:39-44); it
//     exists since SE 2.9.0, so MissionLifecycle subscribes to it optionally (the SE floor is 2.8.0).
//   - GlobalId: SE keys its own per-unit save data (GameMetadataManagerAPI.cs:49-53) by r_GlobalId.
//     That a GlobalId is unique per unit and survives a save/load is relied on there but is
//     [unverified] here; the slot, owner and type checks in Core/UpkeepRules.cs keep a mismatch from
//     inheriting a month. Units with GlobalId 0 are not registered until they have one.
//
// MONTH CLOCK (since 1.3.5, FWP-F-07; rule in Core/UpkeepRules.AdvanceMonth): _lastAbsMonth is
//   the month last billed in this mission, 0 = no baseline yet. A new mission starts at 0; the
//   first date seen then only becomes the baseline and is not billed. That date is read at the
//   mission's first game tick, which SE raises just before the game's date update
//   (BulkTimeDetours.cs:38-60, StrongholdFrameProvider.cs:101-105 at SE v2.14.1), or at the first
//   month change SE reports, whichever comes first; both read the game's own date
//   (GameTimeManagerAPI.cs:149, 157). Up to 1.3.4 the baseline was 0, and SE's
//   CurrentMonthReactive is created once per process with value 0 and only reports changes
//   (GameTimeManagerAPI.cs:84-86, 126-131; not reset per map): the first date update of a new map
//   reported the previous map's last month changing to this map's month (always so on the first
//   map after launch), and every starting unit was billed on day 1. A save load sets the baseline
//   from the save instead (EndSaveLoad); inside the save-load window no baseline is taken from a
//   tick, so a date from before the load never becomes it.
//
// MISSION BOUNDARIES (Core/SavedRecordSlot.cs): from OnLoadSave Pre (BeginSaveLoad, called by
//   Systems/MissionLifecycle.cs) until the load is over is a save load; OnStartMap Pre / OnUnloadMap Pre inside it belong to the load. Outside it,
//   OnStartMap Pre starts a new mission and OnUnloadMap Pre ends one; OnLoadMap Pre (a map file is
//   loaded to play) always starts a new mission. A new mission clears the registrations, the
//   pending queue, the billed month and the save record.
//
// AI AGENT NOTES:
// - Absolute month = year * 12 + month.
// - Only the local human player is ever charged. Multiplayer (MultiplayerGuard): no registration,
//   no billing and no save record in a multiplayer mission; every handler checks WritesAllowed.
// - Steady state: OnTick is three volatile reads when nothing is pending (pending units, load
//   window, month baseline); unit events are O(1) with no allocation; the monthly pass is
//   O(unit slots) with reused buffers. Per-unit log lines only with DebugLogging.
// - Every registry access holds _sync (the simulation thread, map events and the save callback
//   can each touch it). The monthly pass holds it for the whole pass (a few milliseconds at most).
// - A single-player save load raises OnLoadSave, not OnStartMap (BulkMapLoaderDetours.cs:171-193
//   vs :239-339); MissionLifecycle builds the state there (since 1.3.2). The monthly pass still
//   registers, with the save's months, anything a build could not (fallback, and SE before 2.9.0).
//
using System;
using System.Collections.Generic;
using R3;
using SHCDESE.API;
using SHCDESE.API.Components.SaveData;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.MapLoader;
using SHCDESE.EventAPI.Units;
using SHCDESE.Interop;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Core;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Systems
{
    internal static class ArmyUpkeepSystem
    {
        /// <summary>SE ModSaveDataAPI identifier; the archive entry is "_SE_ModData_&lt;id&gt;.msgpack".</summary>
        internal const string SaveDataId = "CrusaderDEHandicap.ArmyUpkeep";

        private static readonly object _sync = new object();

        // GlobalId -> registration. Guarded by _sync. GlobalId 0 is never a key.
        private static readonly Dictionary<int, Registration> _registry = new Dictionary<int, Registration>(256);
        private static readonly RegistrationBuilder _builder = new RegistrationBuilder(new Dictionary<int, Registration>(256));

        // Unit events waiting for the game to finish them, in the order they were raised. Guarded by _sync.
        private static readonly List<PendingUnit> _pending = new List<PendingUnit>(64);

        private static readonly SavedRecordSlot _saved = new SavedRecordSlot(); // guarded by _sync

        // Lock-free hints for the per-tick and per-kill fast paths, written under _sync.
        private static volatile int _pendingCount;
        private static volatile int _registryCount;
        private static volatile bool _loadWindowOpen; // = _saved.InLoadWindow, set by SyncWindowFlagLocked

        // An editor-map load is in progress (between our OnLoadSave Pre and Post handlers): its record is ignored.
        private static volatile bool _editorLoad;

        // Last absolute month billed. 0 = no baseline yet on this mission (MONTH CLOCK). Guarded by
        // _sync; set only through SetLastBilledLocked, which keeps _baselinePending in step.
        private static uint _lastAbsMonth;

        // Lock-free hint for the tick fast path: _lastAbsMonth == 0, so the next tick takes the baseline.
        private static volatile bool _baselinePending;

        // Reused buffers (under _sync).
        private static readonly List<int> _scanBuffer = new List<int>(1024);
        private static readonly List<int> _removeBuffer = new List<int>(64);
        private static readonly List<KeyValuePair<int, Registration>> _rebaseBuffer = new List<KeyValuePair<int, Registration>>(16);
        private static readonly List<KeyValuePair<int, UpkeepRecordEntry>> _saveBuffer = new List<KeyValuePair<int, UpkeepRecordEntry>>(256);

        internal static void Initialize()
        {
            // Mission boundaries and the save-load window (see the header). The save-load steps
            // (BeginSaveLoad, EndSaveLoad, EndSaveLoadWindow, OnEditorMapLoad) are called by
            // Systems/MissionLifecycle.cs, which owns the OnLoadSave and OnPostLoad subscriptions.
            MapLoaderR3EventHooks.OnStartMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnMissionBoundary(false));
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnMissionBoundary(false));
            MapLoaderR3EventHooks.OnLoadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnMissionBoundary(true));

            // The mission state itself is built by Systems/MissionLifecycle.cs (BuildMissionState).

            UnitR3EventHooks.OnUnitTransition.Observable.Subscribe(OnUnitTransition);
            UnitR3EventHooks.OnUnitCreate.Observable.Subscribe(OnUnitCreate);
            UnitR3EventHooks.OnUnitKilledByMelee.Observable.Subscribe(a => OnUnitGone(a.AttackedUnitId));
            UnitR3EventHooks.OnUnitKilledByProjectile.Observable.Subscribe(a => OnUnitGone((int)a.AttackedUnitId));
            UnitR3EventHooks.OnUnitDelete.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(a => OnUnitGone((int)a.UnitId));

            GameTimeManagerAPI.Instance.OnTick += OnGameTick;

            // Month changes via the SE reactive (Plugin.Update() polling was found unreliable).
            GameTimeManagerAPI.CurrentMonthReactive.Subscribe(OnMonthReactiveChanged);

            if (!ModSaveDataAPI.Instance.RegisterModDataHandler(SaveDataId, OnSave, OnLoad))
                Plugin.Logger.LogWarning(
                    $"[ArmyUpkeepSystem] Could not register save data '{SaveDataId}' (already registered?). " +
                    "Upkeep registrations will not be stored in saves.");

            Plugin.Logger.LogInfo("[ArmyUpkeepSystem] Initialized.");
        }

        // --- Mission boundaries ---

        /// <summary>
        /// OnLoadSave of a map opened in the editor (Pre: true, Post: false): not a mission, so its
        /// record is never kept. SE delivers the Pre-phase record before this call, so it is
        /// discarded here; the Post-phase delivery is ignored while the flag is set.
        /// </summary>
        internal static void OnEditorMapLoad(bool pre)
        {
            _editorLoad = pre;
            lock (_sync)
                if (!_saved.InLoadWindow) _saved.Discard();
        }

        /// <summary>OnLoadSave Pre: the running mission ends; the save's record (delivered just before) is kept.</summary>
        internal static void BeginSaveLoad()
        {
            lock (_sync)
            {
                ClearMissionStateLocked();
                _saved.BeginLoad();
                SyncWindowFlagLocked();
            }
        }

        /// <summary>
        /// OnLoadSave Post, before the mission state is built: closes the record bookkeeping of this
        /// load and makes sure the month in progress at the save is never billed again (the save's
        /// last billed month when it has one, else the month the save was made in).
        /// </summary>
        internal static void EndSaveLoad()
        {
            uint loadMonth;
            try { loadMonth = GetAbsoluteMonth(); } // the save's date, now that it is loaded
            catch (Exception ex)
            {
                loadMonth = 0; // the bookkeeping below must run anyway
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] EndSaveLoad: date unreadable ({ex.Message}).");
            }
            lock (_sync)
            {
                _saved.EndLoad();
                uint lastBilled = UpkeepRules.ResolveLastBilled(_saved.Record, loadMonth);
                uint seed = lastBilled != 0 ? lastBilled : loadMonth;
                if (seed > _lastAbsMonth) SetLastBilledLocked(seed);
                SyncWindowFlagLocked();
            }
        }

        /// <summary>OnPostLoad of the save: the load is over (the first game tick would also end it).</summary>
        internal static void EndSaveLoadWindow()
        {
            lock (_sync)
            {
                _saved.EndWindow();
                SyncWindowFlagLocked();
            }
        }

        private static void SyncWindowFlagLocked() => _loadWindowOpen = _saved.InLoadWindow;

        private static void SetLastBilledLocked(uint month)
        {
            _lastAbsMonth = month;
            _baselinePending = month == 0;
        }

        /// <param name="mapFileLoad">OnLoadMap Pre: a map file is loaded to play, always a new mission.</param>
        private static void OnMissionBoundary(bool mapFileLoad)
        {
            lock (_sync)
            {
                if (mapFileLoad) _saved.EndWindow();
                else if (_saved.InLoadWindow) return; // part of a save load
                ClearMissionStateLocked();
                _saved.Discard();
                SyncWindowFlagLocked();
            }
        }

        private static void ClearMissionStateLocked()
        {
            _registry.Clear();
            _registryCount = 0;
            _pending.Clear();
            _pendingCount = 0;
            SetLastBilledLocked(0); // the next mission takes its own baseline
        }

        // --- Mission state ---

        /// <summary>
        /// Registers every alive upkeep unit of the local player: at the loaded save's month for the
        /// same unit, else at an earlier build's month (same mission), else at the current month; a
        /// unit in a transient state keeps the registration it has (Core/RegistrationBuilder.cs).
        /// Idempotent: building again in the same mission gives the same registrations.
        /// Called by Systems/MissionLifecycle.cs.
        /// </summary>
        internal static void BuildMissionState(string trigger)
        {
            if (!HandicapConfig.UpkeepEnabled) return;
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer: register nothing

            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (Plugin.PlayerApi.IsAIPlayer(localId)) return;

                uint currentMonth = GetAbsoluteMonth();
                int fromSave, kept, fresh, registered;
                bool hadRecord;

                lock (_sync)
                {
                    UpkeepRecord record = _saved.Record;
                    hadRecord = record != null;

                    _builder.Begin(_registry, record, localId, currentMonth);
                    UnitProbe.FillAllUnitIds(_scanBuffer);
                    for (int i = 0; i < _scanBuffer.Count; i++)
                    {
                        UnitSnapshot u = UnitProbe.Read(_scanBuffer[i]);
                        _builder.Add(_scanBuffer[i], u, u.Valid && UpkeepUnits.IsUpkeepUnit((eChimps)u.UnitType));
                    }
                    _scanBuffer.Clear();
                    fromSave = _builder.FromSave; kept = _builder.Kept; fresh = _builder.Fresh;
                    _builder.Commit();
                    registered = _registry.Count;
                    _registryCount = registered;

                    if (hadRecord)
                    {
                        uint lastBilled = UpkeepRules.ResolveLastBilled(record, currentMonth);
                        if (lastBilled > _lastAbsMonth) SetLastBilledLocked(lastBilled);
                        // The record stays unapplied: a unit the save names that no build could match
                        // yet (not alive, no GlobalId) gets its saved month from the first monthly
                        // pass, which marks the record applied.
                    }
                }

                Plugin.Logger.LogInfo(
                    $"[ArmyUpkeepSystem] Mission state ({trigger}): {registered} units registered at absMonth={currentMonth} " +
                    $"(from save {fromSave}, kept {kept}, new {fresh}; save record {(hadRecord ? "used" : "none")}).");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] BuildMissionState ({trigger}) error: {ex.Message}");
            }
        }

        // --- Unit events ---

        private static void OnUnitTransition(UnitTransitionEventArgs args)
        {
            PendingKind kind;
            switch (args.Source)
            {
                case UnitTransitionSource.MercenaryOutpost:
                case UnitTransitionSource.EuropeanBarracks:
                    kind = PendingKind.Recruit;
                    break;
                case UnitTransitionSource.Disband:
                    kind = PendingKind.Disband;
                    break;
                default:
                    return; // Worker: a peasant becoming a worker is never an upkeep unit
            }
            if (!HandicapConfig.UpkeepEnabled) return;
            if (!MultiplayerGuard.WritesAllowed) return;

            try
            {
                if (args.PlayerOwnerId != Plugin.PlayerApi.GetLocalPlayerId()) return; // AI recruits: no work
                Enqueue(args.UnitId, kind);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnUnitTransition error: {ex.Message}");
            }
        }

        private static void OnUnitCreate(UnitCreateEventArgs args)
        {
            if (args.Phase != EventHookPhase.Post) return;
            if (!HandicapConfig.UpkeepEnabled) return;
            if (!UpkeepUnits.IsUpkeepUnit(args.UnitType)) return;
            if (!MultiplayerGuard.WritesAllowed) return;

            try
            {
                int unitId = (int)args.ReturnValue;
                if (unitId <= 0) return;
                if (args.PlayerOwnerId != Plugin.PlayerApi.GetLocalPlayerId()) return;
                Enqueue(unitId, PendingKind.Spawn);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnUnitCreate error: {ex.Message}");
            }
        }

        private static void Enqueue(int unitId, PendingKind kind)
        {
            UnitSnapshot u = UnitProbe.Read(unitId);
            if (!u.Valid || u.Dead) return;

            var p = new PendingUnit { UnitId = unitId, GlobalId = u.GlobalId, Owner = u.Owner, FromType = u.UnitType, Kind = kind };
            lock (_sync)
            {
                _pending.Add(p);
                _pendingCount = _pending.Count;
            }
            if (HandicapConfig.DebugLogging)
                Plugin.Logger.LogInfo($"[AUS-DBG] Queued {kind} unitId={unitId} gid={u.GlobalId} type={(eChimps)u.UnitType}");
        }

        private static void OnUnitGone(int unitId)
        {
            if (_registryCount == 0) return; // nothing registered (also the multiplayer case)

            try
            {
                UnitSnapshot u = UnitProbe.Read(unitId);
                if (!u.Valid || u.GlobalId == 0) return;
                lock (_sync)
                {
                    Registration r;
                    if (_registry.TryGetValue(u.GlobalId, out r) && r.UnitId == unitId)
                    {
                        _registry.Remove(u.GlobalId);
                        _registryCount = _registry.Count;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] unit removal error: {ex.Message}");
            }
        }

        // --- Game tick: month baseline, settle pending units, end the save-load window ---

        private static void OnGameTick(int tick)
        {
            if (_pendingCount == 0 && !_loadWindowOpen && !_baselinePending) return; // steady state: nothing to do

            try
            {
                uint baseline = 0;
                lock (_sync)
                {
                    _saved.OnGameTick();
                    SyncWindowFlagLocked();
                    if (_lastAbsMonth == 0 && !_saved.InLoadWindow)
                    {
                        // First tick of the mission: the date it is in becomes the month baseline
                        // (MONTH CLOCK). SE raises OnTick just before the game's date update.
                        UpkeepRules.AdvanceMonth(ref _lastAbsMonth, GetAbsoluteMonth()); // from 0: baseline only, never bills
                        SetLastBilledLocked(_lastAbsMonth);
                        baseline = _lastAbsMonth;
                    }
                    if (_pending.Count > 0) SettlePendingLocked();
                }
                if (baseline != 0) LogBaseline(baseline, "first game tick");
            }
            catch (Exception ex)
            {
                // SE runs all OnTick subscribers in one try/catch: never let an exception escape.
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnTick error: {ex.Message}");
            }
        }

        /// <summary>Settles pending unit events in the order they were raised; keeps the ones still waiting.</summary>
        private static void SettlePendingLocked()
        {
            bool dbg = HandicapConfig.DebugLogging;
            bool writes = MultiplayerGuard.WritesAllowed;
            uint month = 0;
            bool monthRead = false;
            int keep = 0;

            for (int i = 0; i < _pending.Count; i++)
            {
                PendingUnit p = _pending[i];
                UnitSnapshot u = UnitProbe.Read(p.UnitId);
                bool upkeepType = u.Valid && UpkeepUnits.IsUpkeepUnit((eChimps)u.UnitType);
                SettleOutcome outcome = writes ? UpkeepRules.Settle(ref p, u, upkeepType) : SettleOutcome.Drop;

                switch (outcome)
                {
                    case SettleOutcome.Wait:
                        _pending[keep++] = p;
                        break;

                    case SettleOutcome.Register:
                    case SettleOutcome.RegisterIfAbsent:
                        if (outcome == SettleOutcome.Register || !_registry.ContainsKey(u.GlobalId))
                        {
                            if (!monthRead) { month = GetAbsoluteMonth(); monthRead = true; }
                            uint regMonth = month;
                            if (p.Kind == PendingKind.Spawn)
                            {
                                // A spawned unit the loaded save already names keeps its saved month.
                                MonthSource source;
                                regMonth = UpkeepRules.ResolveMonth(_saved.Unapplied, false, default(Registration),
                                                                    p.UnitId, u.GlobalId, u.UnitType, month, out source);
                            }
                            _registry[u.GlobalId] = new Registration { UnitId = p.UnitId, Month = regMonth, UnitType = u.UnitType };
                            if (dbg) Plugin.Logger.LogInfo(
                                $"[AUS-DBG] Registered {(eChimps)u.UnitType} (id={p.UnitId}, gid={u.GlobalId}, {p.Kind}) at absMonth={regMonth} after {p.Age} ticks.");
                        }
                        break;

                    case SettleOutcome.Unregister:
                        _registry.Remove(u.GlobalId);
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] Unregistered gid={u.GlobalId} ({p.Kind}): now {(eChimps)u.UnitType}.");
                        break;

                    default:
                        if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] Dropped pending {p.Kind} unitId={p.UnitId} gid={p.GlobalId} after {p.Age} ticks.");
                        break;
                }
            }

            if (keep < _pending.Count) _pending.RemoveRange(keep, _pending.Count - keep);
            _pendingCount = _pending.Count;
            _registryCount = _registry.Count;
        }

        // --- Month change detection via SHCDE-SE reactive API ---

        private static void OnMonthReactiveChanged(uint month)
        {
            if (!HandicapConfig.UpkeepEnabled) return;
            if (!MultiplayerGuard.WritesAllowed) return; // multiplayer (or no mission): never bill

            uint abs = GetAbsoluteMonth();
            if (abs == 0) return; // no map loaded yet

            uint prev;
            bool bill;
            lock (_sync)
            {
                // A loaded save continues its own billing: the month it billed last is not billed again.
                UpkeepRecord unapplied = _saved.Unapplied;
                if (unapplied != null && _lastAbsMonth == 0)
                    SetLastBilledLocked(UpkeepRules.ResolveLastBilled(unapplied, abs));

                // MONTH CLOCK: without a baseline yet (no game tick since the mission started), this
                // first month seen becomes the baseline and is not billed.
                prev = _lastAbsMonth;
                bill = UpkeepRules.AdvanceMonth(ref _lastAbsMonth, abs);
                SetLastBilledLocked(_lastAbsMonth);
            }
            if (!bill)
            {
                if (prev == 0) LogBaseline(abs, "first month change");
                return; // this month was already billed, or it is the baseline
            }
            if (HandicapConfig.DebugLogging) Plugin.Logger.LogInfo(
                $"[AUS-DBG] Month changed: year={GameTimeManagerAPI.Instance.GetCurrentYear()} month={month} abs={abs} (prev={prev})");
            OnMonthTick(abs);
        }

        /// <summary>Once per mission, when the month clock starts (only with army upkeep on).</summary>
        private static void LogBaseline(uint month, string source)
        {
            if (!HandicapConfig.UpkeepEnabled || !MultiplayerGuard.WritesAllowed) return;
            Plugin.Logger.LogInfo(
                $"[ArmyUpkeepSystem] Month clock started at absMonth={month} ({source}); upkeep is first billed when the next month begins.");
        }

        /// <summary>Absolute month counter = year * 12 + month. Avoids year-rollover issues.</summary>
        private static uint GetAbsoluteMonth()
        {
            uint year  = GameTimeManagerAPI.Instance.GetCurrentYear();
            uint month = GameTimeManagerAPI.Instance.GetCurrentMonth();
            if (year == 0 && month == 0) return 0;
            return year * 12 + month;
        }

        // --- Monthly drain ---

        private static void OnMonthTick(uint currentMonth)
        {
            bool dbg = HandicapConfig.DebugLogging;
            try
            {
                int localId = Plugin.PlayerApi.GetLocalPlayerId();
                if (dbg) Plugin.Logger.LogInfo($"[AUS-DBG] OnMonthTick absMonth={currentMonth} localId={localId} isAI={Plugin.PlayerApi.IsAIPlayer(localId)}");
                if (localId <= 0 || Plugin.PlayerApi.IsAIPlayer(localId)) return;

                int totalDrain = 0, unitsBilled = 0, removed = 0, found = 0, foundFromSave = 0, registered;

                lock (_sync)
                {
                    // 1. Register alive upkeep units that have no registration, with the loaded save's
                    //    month when it names them (the save's record is applied here at the latest;
                    //    while a unit it names is in a transient state, the record is kept for the next pass).
                    UpkeepRecord record = _saved.Unapplied;
                    bool deferApply = false;
                    UnitProbe.FillAllUnitIds(_scanBuffer);
                    for (int i = 0; i < _scanBuffer.Count; i++)
                    {
                        int unitId = _scanBuffer[i];
                        UnitSnapshot u = UnitProbe.Read(unitId);
                        if (!u.Valid || u.Dead) continue;
                        if (!UpkeepRules.IsRegistrable(u, localId, UpkeepUnits.IsUpkeepUnit((eChimps)u.UnitType)))
                        {
                            if (record != null && UpkeepRules.IsTransientLocal(u, localId) && record.Entries.ContainsKey(u.GlobalId))
                                deferApply = true;
                            continue;
                        }
                        if (_registry.ContainsKey(u.GlobalId)) continue;

                        MonthSource source;
                        uint month = UpkeepRules.ResolveMonth(record, false, default(Registration), unitId, u.GlobalId, u.UnitType, currentMonth, out source);
                        _registry[u.GlobalId] = new Registration { UnitId = unitId, Month = month, UnitType = u.UnitType };
                        found++;
                        if (source == MonthSource.Save) foundFromSave++;
                        if (dbg) Plugin.Logger.LogInfo(
                            $"[AUS-DBG]   Found unregistered {(eChimps)u.UnitType} (id={unitId}, gid={u.GlobalId}): registered at absMonth={month} ({source}).");
                    }
                    _scanBuffer.Clear();
                    if (record != null && !deferApply) _saved.MarkApplied();

                    // 2. Bill.
                    _removeBuffer.Clear();
                    _rebaseBuffer.Clear();
                    foreach (KeyValuePair<int, Registration> kv in _registry)
                    {
                        Registration r = kv.Value;
                        UnitSnapshot u = UnitProbe.Read(r.UnitId);
                        bool upkeepType = u.Valid && UpkeepUnits.IsUpkeepUnit((eChimps)u.UnitType);

                        switch (UpkeepRules.Classify(r, kv.Key, u, localId, upkeepType))
                        {
                            case BillAction.Remove:
                                _removeBuffer.Add(kv.Key);
                                break;
                            case BillAction.Rebase:
                                _rebaseBuffer.Add(new KeyValuePair<int, Registration>(kv.Key,
                                    new Registration { UnitId = r.UnitId, Month = currentMonth, UnitType = u.UnitType }));
                                break;
                            case BillAction.Evaluate:
                                eChimps type = (eChimps)r.UnitType;
                                int upkeep = UpkeepConfig.GetUpkeepPerMonth(type);
                                if (upkeep <= 0) break;
                                uint monthsAlive = UpkeepRules.MonthsAlive(currentMonth, r.Month);
                                int grace  = UpkeepConfig.GetMonthsBeforeUpkeep(type);
                                int period = UpkeepConfig.GetUpkeepPeriodMonths(type);
                                bool due = UpkeepRules.IsDue(monthsAlive, grace, period);
                                if (dbg) Plugin.Logger.LogInfo(
                                    $"[AUS-DBG]   gid={kv.Key} id={r.UnitId} {type}: {(due ? "BILLING" : "skip")} upkeep={upkeep} monthsAlive={monthsAlive} grace={grace} period={period}");
                                if (!due) break;
                                totalDrain += upkeep;
                                unitsBilled++;
                                break;
                            // BillAction.Skip: transient state, keep the registration
                        }
                    }

                    for (int i = 0; i < _removeBuffer.Count; i++) _registry.Remove(_removeBuffer[i]);
                    for (int i = 0; i < _rebaseBuffer.Count; i++) _registry[_rebaseBuffer[i].Key] = _rebaseBuffer[i].Value;
                    removed = _removeBuffer.Count;
                    _removeBuffer.Clear();
                    _rebaseBuffer.Clear();
                    registered = _registry.Count;
                    _registryCount = registered;
                }

                string counts = $"{registered} registered units; {removed} gone, {found} newly found" +
                                (foundFromSave > 0 ? $" ({foundFromSave} with their month from the save)" : "");
                if (totalDrain > 0 && MultiplayerGuard.WritesAllowed) // checked right before the gold write
                {
                    Plugin.PlayerApi.AddPlayerGold(localId, -totalDrain);
                    Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] absMonth={currentMonth}: drained {totalDrain} gold ({unitsBilled} of {counts}).");
                    if (HandicapConfig.UpkeepMessage) UpkeepMessage.Show(localId, totalDrain, unitsBilled); // in game (#11)
                }
                else if (found > 0 || dbg)
                {
                    Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] absMonth={currentMonth}: no upkeep due ({counts}).");
                }
                else
                {
                    Plugin.Logger.LogDebug($"[ArmyUpkeepSystem] absMonth={currentMonth}: no upkeep due.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] OnMonthTick error: {ex.Message}");
            }
        }

        // --- Save data (SE ModSaveDataAPI) ---

        /// <summary>
        /// Writes the registrations into a gameplay save. Returns null (leave the save's entry as it
        /// was loaded) in multiplayer, with upkeep off, outside a gameplay save, and when the loaded
        /// save carried a record this version cannot read.
        /// </summary>
        private static byte[] OnSave(SaveContext context)
        {
            try
            {
                if (context == null || !context.IsSaveFile || context.IsMapEditorSave) return null;
                if (!HandicapConfig.UpkeepEnabled) return null;
                if (!MultiplayerGuard.WritesAllowed) return null;

                byte[] bytes;
                int count;
                lock (_sync)
                {
                    if (_saved.KeepsForeignRecord)
                    {
                        Plugin.Logger.LogWarning(
                            "[ArmyUpkeepSystem] Save: the loaded save's upkeep data is from a newer or unknown format; kept unchanged.");
                        return null;
                    }

                    _saveBuffer.Clear();
                    foreach (KeyValuePair<int, Registration> kv in _registry)
                    {
                        if (kv.Value.Month == 0) continue;
                        _saveBuffer.Add(new KeyValuePair<int, UpkeepRecordEntry>(kv.Key,
                            new UpkeepRecordEntry { Month = kv.Value.Month, UnitType = kv.Value.UnitType }));
                    }

                    // Saved before the loaded record was applied (no month pass since the load):
                    // carry its entries over, so saving never drops them.
                    uint lastBilled = _lastAbsMonth;
                    UpkeepRecord loaded = _saved.Unapplied;
                    if (loaded != null)
                    {
                        foreach (KeyValuePair<int, UpkeepRecordEntry> kv in loaded.Entries)
                            if (!_registry.ContainsKey(kv.Key)) _saveBuffer.Add(kv);
                        if (lastBilled == 0) lastBilled = loaded.LastBilledAbsMonth;
                    }

                    count = _saveBuffer.Count;
                    bytes = UpkeepRecordCodec.Encode(lastBilled, _saveBuffer);
                    _saveBuffer.Clear();
                }

                Plugin.Logger.LogInfo($"[ArmyUpkeepSystem] Save: {count} unit registrations written ({bytes.Length} bytes).");
                return bytes;
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] Save error: {ex.Message}. The save keeps its previous upkeep data.");
                return null;
            }
        }

        /// <summary>
        /// Reads the record of a loaded gameplay save (called for both OnLoadSave phases). A map
        /// file's record is ignored: a mission started from a map starts fresh. An unreadable record
        /// changes nothing and is kept unchanged in later saves.
        /// </summary>
        private static void OnLoad(byte[] data, LoadContext context)
        {
            try
            {
                if (context == null || !context.IsSaveFile) return;
                if (_editorLoad) return; // a save opened in the map editor

                lock (_sync)
                    if (!_saved.AcceptsDelivery()) return; // the second phase delivers the same bytes again

                var record = new UpkeepRecord();
                UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(data, record);
                bool first;
                lock (_sync)
                    first = r.Status == UpkeepRecordStatus.Ok ? _saved.Deliver(record) : _saved.DeliverForeign();
                if (!first) return;

                if (r.Status == UpkeepRecordStatus.Ok)
                    Plugin.Logger.LogInfo(
                        $"[ArmyUpkeepSystem] Load: save has {r.Read} unit registrations (format v{r.FormatVersion}" +
                        (r.Skipped + r.Duplicates > 0 ? $", {r.Skipped} invalid and {r.Duplicates} duplicate entries skipped" : "") +
                        (r.Truncated ? ", record cut short" : "") + ").");
                else
                    Plugin.Logger.LogWarning(
                        $"[ArmyUpkeepSystem] Load: the save's upkeep data is {(r.Status == UpkeepRecordStatus.NewerFormat ? $"from a newer version (format v{r.FormatVersion})" : "unreadable")}; " +
                        "not used, and kept unchanged when you save.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ArmyUpkeepSystem] Load error: {ex.Message}");
            }
        }
    }
}
