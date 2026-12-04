// tests/CrusaderDEHandicap.SelfTest/HeadlessSelfTest.Upkeep.cs
//
// PURPOSE: Army upkeep stages of the self-test (GitLab #4, #6, #7, #9, #10, #11) and the second mission.
//
// MEASUREMENT: ArmyUpkeepSystem.OnMonthTick(uint absMonth) is the Handicap's only billing method and
//   holds its only gold write (AddPlayerGold, ArmyUpkeepSystem.cs:668 at 1.3.6). It is wrapped with a
//   MonoMod Hook: player 1's gold right before and right after the call is the exact bill. Every call is
//   recorded, so a bill in the wrong month cannot hide. The expected bill is computed independently from
//   the game's unit list (alive units of player 1 by type) with the runner's rates below and, for the
//   troops that join during the mission, the month in which the test saw each one become a soldier.
//
// RATES (written by the self-test runner, scenario H1, into CrusaderDEHandicap_Upkeep.toml; keep in sync):
//   Archer 2, Spearman 3 (the Normal start army), no grace period;
//   Swordsman 17 (created on the map: OnUnitCreate), Arab bow 11 (mercenary post: OnUnitTransition
//   MercenaryOutpost), Maceman 13 (barracks: OnUnitTransition EuropeanBarracks), each with
//   MonthsBeforeUpkeep = 1. With one month of grace, a joiner registered when it joins (month J) is
//   first billed at J+1; one the monthly pass only finds at J+1 would be registered then and first
//   billed at J+2. So the J+1 bill shows the join path worked.
//   Pikeman: "UpkeepPerMonth = 5x", a TOML syntax error (#9): the entry keeps its default 0.
//
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using R3;
using SHCDESE.API;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.Units;
using SHCDESE.Interop;

namespace CrusaderDEHandicap.SelfTest
{
    internal sealed partial class HeadlessSelfTest
    {
        private static readonly Dictionary<eChimps, int> StartRates = new Dictionary<eChimps, int>
        {
            { eChimps.CHIMP_TYPE_ARCHER, 2 }, { eChimps.CHIMP_TYPE_SPEARMAN, 3 },
        };
        private static readonly Dictionary<eChimps, int> JoinRates = new Dictionary<eChimps, int>
        {
            { eChimps.CHIMP_TYPE_SWORDSMAN, 17 }, { eChimps.CHIMP_TYPE_ARAB_BOW, 11 }, { eChimps.CHIMP_TYPE_MACEMAN, 13 },
        };
        internal const int JoinGrace = 1;
        private const int Swordsmen = 2, ArabBows = 3, Macemen = 2;

        // ===================================================
        // Bill measurement (simulation thread)
        // ===================================================

        private sealed class Bill
        {
            internal uint Month;
            internal int Tick, GoldBefore, GoldAfter, Expected;
            internal string Breakdown;
            internal int Actual => GoldBefore - GoldAfter;
            internal bool MessageChecked;
        }

        private readonly List<Bill> _bills = new List<Bill>();   // under _sync
        private delegate void MonthTickOrig(uint month);
        private static Hook _billHook;

        private int BillCount() { lock (_sync) return _bills.Count; }

        private void InstallBillHook()
        {
            MethodInfo target = HandicapType("Systems.ArmyUpkeepSystem").GetMethod("OnMonthTick", BindingFlags.Static | BindingFlags.NonPublic);
            if (target == null) throw new InvalidOperationException("ArmyUpkeepSystem.OnMonthTick not found in the Handicap under test");
            _billHook = new Hook(target, typeof(HeadlessSelfTest).GetMethod(nameof(MonthTickDetour), BindingFlags.Static | BindingFlags.NonPublic));
            Note("Bill measurement: MonoMod Hook on ArmyUpkeepSystem.OnMonthTick installed");
        }

        private static void MonthTickDetour(MonthTickOrig orig, uint month)
        {
            HeadlessSelfTest t = _test;
            Bill bill = null;
            try { if (t != null) bill = t.BeforeBill(month); }
            catch (Exception ex) { t?.Note("Bill measurement error (before): " + ex.Message); }
            orig(month);
            try
            {
                if (bill != null)
                {
                    bill.GoldAfter = Gold();
                    lock (t._sync) t._bills.Add(bill);
                    t.Note($"Bill measured: absMonth {bill.Month} at sim tick {bill.Tick}: gold {bill.GoldBefore} -> {bill.GoldAfter} = {bill.Actual} (expected {bill.Expected}: {bill.Breakdown})");
                }
            }
            catch (Exception ex) { t?.Note("Bill measurement error (after): " + ex.Message); }
        }

        private Bill BeforeBill(uint month)
        {
            var units = GameUnitManagerAPI.Instance;
            var billed = new SortedDictionary<string, int[]>();   // type -> {count, rate}
            var notBilled = new SortedDictionary<string, int>();
            int expected = 0;
            int local = LocalPlayer();
            foreach (int id in units.GetAllAliveUnits())
            {
                if (id <= 0 || units.GetOwner(id) != local) continue;
                eChimps type = units.GetType(id);
                int rate;
                bool due;
                if (StartRates.TryGetValue(type, out rate)) due = true;
                else if (JoinRates.TryGetValue(type, out rate))
                {
                    uint joined;
                    lock (_sync) due = _joinMonth.TryGetValue(GlobalId(id), out joined) && month >= joined + JoinGrace;
                }
                else continue;
                string key = type.ToString().Replace("CHIMP_TYPE_", "");
                if (!due) { notBilled.TryGetValue(key, out int n); notBilled[key] = n + 1; continue; }
                if (!billed.TryGetValue(key, out int[] c)) billed[key] = c = new[] { 0, rate };
                c[0]++;
                expected += rate;
            }
            string breakdown = billed.Count == 0 ? "nothing due" : string.Join(" + ", billed.Select(kv => $"{kv.Value[0]} {kv.Key} x {kv.Value[1]}"));
            if (notBilled.Count > 0) breakdown += "; not due yet (grace): " + string.Join(", ", notBilled.Select(kv => $"{kv.Value} {kv.Key}"));
            return new Bill { Month = month, Tick = _simTicks, GoldBefore = Gold(), Expected = expected, Breakdown = breakdown };
        }

        // ===================================================
        // Joiners: the month each new soldier joined (simulation thread)
        // ===================================================

        private readonly Dictionary<int, uint> _joinMonth = new Dictionary<int, uint>();       // GlobalId -> absMonth, under _sync
        private readonly Dictionary<int, eChimps> _pendingRecruits = new Dictionary<int, eChimps>();   // unit id -> target type, under _sync
        private readonly List<string> _transitions = new List<string>();   // under _sync
        private readonly Dictionary<eChimps, string> _joinPath = new Dictionary<eChimps, string>();   // under _sync

        private void SubscribeUnitEvents()
        {
            // Units created on the map for player 1 join when they are created: the test's own Swordsmen, and units the game
            // (or another mod) creates during the mission (seen 2026-10-12: Arab bows and Bedouin troops for player 1).
            UnitR3EventHooks.OnUnitCreate.Observable.Subscribe(a =>
            {
                if (a.Phase != EventHookPhase.Post || a.PlayerOwnerId != 1 || a.ReturnValue <= 0) return;
                int gid = GlobalId((int)a.ReturnValue);
                if (gid == 0) return;
                lock (_sync)
                {
                    if (JoinRates.ContainsKey(a.UnitType) && !_joinMonth.ContainsKey(gid))
                    {
                        _joinMonth[gid] = AbsMonth();
                        if (!_joinPath.ContainsKey(a.UnitType)) _joinPath[a.UnitType] = "created on the map (OnUnitCreate)";
                    }
                    if (_creations.Count < 30) _creations.Add($"{a.UnitType} unit {a.ReturnValue} at sim tick {_simTicks}");
                }
            });
            UnitR3EventHooks.OnUnitTransition.Observable.Subscribe(a =>
            {
                if (a.PlayerOwnerId != 1) return;
                lock (_sync)
                {
                    if (_transitions.Count < 20) _transitions.Add($"{a.Source} unit {a.UnitId} -> {a.NextUnitType} at sim tick {_simTicks}");
                    if (JoinRates.ContainsKey(a.NextUnitType)) { _pendingRecruits[a.UnitId] = a.NextUnitType; _joinPath[a.NextUnitType] = "OnUnitTransition " + a.Source; }
                }
            });
        }

        private static unsafe int GlobalId(int unitId)
        {
            return GameUnitManagerAPI.Instance.TryGetUnitById(unitId, out GameUnit* u) ? (int)u->r_GlobalId : 0;
        }

        private void SettleJoiners()
        {
            if (_pendingRecruits.Count == 0) return;
            lock (_sync)
            {
                if (_pendingRecruits.Count == 0) return;
                var units = GameUnitManagerAPI.Instance;
                var done = new List<int>();
                foreach (var kv in _pendingRecruits)
                {
                    if (units.GetType(kv.Key) != kv.Value || units.GetOwner(kv.Key) != 1) continue;
                    int gid = GlobalId(kv.Key);
                    if (gid == 0) continue;
                    _joinMonth[gid] = AbsMonth();
                    _joinNotes.Add($"{kv.Value} unit {kv.Key} became a soldier at sim tick {_simTicks}, absMonth {AbsMonth()}");
                    done.Add(kv.Key);
                }
                foreach (int id in done) _pendingRecruits.Remove(id);
            }
        }

        private readonly List<string> _joinNotes = new List<string>();   // under _sync
        private readonly List<string> _creations = new List<string>();   // units created on the map for player 1, under _sync

        /// <summary>The Handicap's own list of upkeep unit types (Data/UpkeepUnits.IsUpkeepUnit), by reflection.</summary>
        private bool IsUpkeepUnit(eChimps type)
        {
            var m = HandicapType("Data.UpkeepUnits").GetMethod("IsUpkeepUnit", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return m != null && (bool)m.Invoke(null, new object[] { type });
        }

        private int CountUpkeepUnits()
        {
            var units = GameUnitManagerAPI.Instance;
            int n = 0;
            foreach (int id in units.GetAllAliveUnits())
                if (id > 0 && units.GetOwner(id) == 1 && IsUpkeepUnit(units.GetType(id))) n++;
            return n;
        }

        // ===================================================
        // Mission start (#4, #10, #9)
        // ===================================================

        private uint _m0;
        private int _missionTick0;

        /// <returns>True once the Handicap has built the mission state and the first tick has run.</returns>
        private bool MissionStarted(float now)
        {
            if (HandicapLog.Find("[Mission] Building mission state (map start", _missionStartLogIndex).Count == 0) return false;
            // Ticks of this mission (the counter also ran on the editor map), the month clock's first tick, and the keep.
            int ticks = _simTicks - _startMapTick;
            bool clockSeen = HandicapLog.Last("Month clock started at absMonth=", _missionStartLogIndex) != null;
            if (ticks < 30 || (!clockSeen && ticks < 600) || (!TryFindKeeps() && ticks < 600)) return false;
            if (!_enemyFound && ticks < 200) return false;
            if (!_enemyFound)
            {
                // Seen 2026-10-12 (runs selftest-20261012-134204, -135531): on this 5-player map the AI lord sometimes gets
                // no keep, and the game then ends the mission as won about 600 ticks in (GameMap.processTestMap ->
                // setGameOverState). Start the skirmish again: the start positions change each time.
                if (++_startAttempts >= 5) throw new InvalidOperationException($"player 2 got no keep in {_startAttempts} skirmish starts");
                Note($"Player 2 (AI) has no keep after {ticks} ticks (the game would end the mission as won): starting the skirmish again (attempt {_startAttempts + 1})");
                Advance(Stage.StartSkirmish, 240);
                return false;
            }
            _m0 = AbsMonth();
            _missionTick0 = _simTicks;
            Note($"Mission 1 running: date {GameTimeManagerAPI.Instance.GetCurrentYear()}-{GameTimeManagerAPI.Instance.GetCurrentMonth()}-{GameTimeManagerAPI.Instance.GetCurrentDay()} (absMonth {_m0}), " +
                 $"{GameTimeManagerAPI.Instance.GetDaysInMonth()} days per month, sim tick {_simTicks}; game type {GamePlayerManagerAPI.Instance.GetCurrentGameTypeMode()}");

            // #4: the single-player decision.
            string mp = HandicapLog.Last("[Multiplayer]", _missionStartLogIndex);
            Check("#4 single-player mission: the Handicap is active", WritesAllowed() && mp != null && mp.Contains("Single-player mission ("),
                $"MultiplayerGuard.WritesAllowed {WritesAllowed()}; log: {mp ?? "no [Multiplayer] line"}");

            // #10: the month clock baseline is the month the mission starts in.
            string clock = HandicapLog.Last("Month clock started at absMonth=", _missionStartLogIndex);
            bool clockOk = clock != null && clock.Contains($"absMonth={_m0} ");
            Check("#10 month clock baseline = the month the mission starts in", clockOk, $"log: {clock ?? "no 'Month clock started' line yet"}; mission start absMonth {_m0}");

            // #8: the mission start writes nothing (no tracked building owned yet).
            string costs = HandicapLog.Last("[ProductionCostSystem] Mission state (map start)", _missionStartLogIndex);
            Check("#8 mission start writes no building price (no tracked building owned)", costs != null && costs.Contains(": 0 cost values written"),
                $"log: {costs ?? "no '[ProductionCostSystem] Mission state (map start)' line"}");

            // #9: the broken Pikeman entry is named, the file is left as it is, the other entries are used.
            string broken = HandicapLog.Last("CrusaderDEHandicap_Upkeep.toml line") ?? HandicapLog.LastOnDisk("CrusaderDEHandicap_Upkeep.toml line");
            string left = HandicapLog.Last("CrusaderDEHandicap_Upkeep.toml is left as it is") ?? HandicapLog.LastOnDisk("CrusaderDEHandicap_Upkeep.toml is left as it is");
            Check("#9 a broken Upkeep entry is named in the log and the file is not rewritten", broken != null && broken.Contains("[CHIMP_TYPE_PIKEMAN]") && left != null,
                $"log: {broken ?? "no line naming the broken entry"} | {left ?? "no 'left as it is' line"} (the runner compares the file's hash before and after the run)");
            string upkeepLine = HandicapLog.Last("[ArmyUpkeepSystem] Mission state (map start)", _missionStartLogIndex);
            Note("Handicap: " + (upkeepLine ?? "no '[ArmyUpkeepSystem] Mission state (map start)' line"));

            // Peasants for the recruitments of the next month: the skirmish start brings few.
            if (!TryFindKeeps()) throw new InvalidOperationException($"player 1 has no keep after {ticks} ticks of the mission; {Player1Buildings()}");
            Note($"Fixture: player 1 keep at {Pos(_keepX, _keepY)}, player 2 keep at {Pos(_enemyX, _enemyY)}");
            int peasants = CountUnits(eChimps.CHIMP_TYPE_PEASANT);
            for (int i = peasants; i < 8; i++) { var t = UnitSpot(i); Spawn(eChimps.CHIMP_TYPE_PEASANT, t.Key, t.Value); }
            Note($"Player 1 peasants: {peasants} at the start, {CountUnits(eChimps.CHIMP_TYPE_PEASANT)} after the fixture added some");
            return true;
        }

        private static int CountUnits(eChimps type)
        {
            var units = GameUnitManagerAPI.Instance;
            int n = 0;
            foreach (int id in units.GetAllAliveUnits())
                if (id > 0 && units.GetOwner(id) == 1 && units.GetType(id) == type) n++;
            return n;
        }

        private int Spawn(eChimps type, int x, int y)
        {
            int id = (int)GameUnitManagerAPI.Instance.CreateUnitLocal(1, 1, x, y, 8, type);
            if (id <= 0) throw new InvalidOperationException($"could not create {type} for player 1 at {Pos(x, y)}");
            return id;
        }

        // ===================================================
        // First bill (#10, #6 start army, #11)
        // ===================================================

        private Bill BillFor(uint month) { lock (_sync) return _bills.FirstOrDefault(b => b.Month == month); }

        private bool Bill1Tick()
        {
            CheckBillMessages();
            Bill bill = BillFor(_m0 + 1);
            if (bill == null || _simTicks - bill.Tick < 15) return false;   // the bill message (#11) is shown a frame or more later
            CheckBillMessages();
            List<Bill> early;
            lock (_sync) early = _bills.Where(b => b.Month <= _m0).ToList();
            Check("#10 no upkeep bill in the month the mission starts", early.Count == 0,
                early.Count == 0 ? $"no billing call for absMonth <= {_m0} in {bill.Tick - _missionTick0} ticks" : "billed: " + string.Join("; ", early.Select(b => $"absMonth {b.Month}: {b.Actual}")));
            string change;
            lock (_sync) change = _monthChanges.FirstOrDefault(c => c.StartsWith($"absMonth {_m0 + 1} "));
            Check("#10 first bill when the next month begins, exact amount", bill.Actual == bill.Expected && bill.Expected > 0,
                $"absMonth {bill.Month} ({change ?? "month change not seen"}): {bill.Actual} gold taken, expected {bill.Expected} ({bill.Breakdown})");
            NoteHandicapBillLine(bill);
            return true;
        }

        private void NoteHandicapBillLine(Bill bill)
        {
            string line = HandicapLog.Last($"absMonth={bill.Month}: ");
            Note("Handicap: " + (line ?? $"no line for absMonth={bill.Month}"));
        }

        /// <summary>#11 (1.3.8+): the bill's line in the game's message area (view model of HUD_MPChatMessages).</summary>
        private void CheckBillMessages()
        {
            List<Bill> open;
            lock (_sync) open = _bills.Where(b => !b.MessageChecked && b.Actual > 0).ToList();
            foreach (Bill bill in open)
            {
                if (_simTicks - bill.Tick < 10) continue;   // the message is shown on Unity's main thread, a frame or more later
                bill.MessageChecked = true;
                if (!HasBillMessage)
                {
                    if (_messageSkips++ == 0) Skip("#11 upkeep bill shown in game", $"Handicap {_version} has no in-game bill message (added in 1.3.8)");
                    continue;
                }
                var vm = global::CrusaderDE.MainViewModel.Instance;
                var rows = new List<string>();
                for (int i = 0; i < vm.MPChat_Text.Count; i++)
                    if (i < vm.MPChat_Rows.Count && vm.MPChat_Rows[i]) rows.Add($"{vm.MPChat_Names[i]}: {vm.MPChat_Text[i]}");
                string wanted = $"{bill.Actual} gold";
                bool shown = vm.Show_HUD_MPChatMessages && rows.Any(r => r.Contains(wanted));
                Check($"#11 bill of absMonth {bill.Month} shown in the game's message area", shown,
                    $"message rows: {(rows.Count == 0 ? "none" : string.Join(" | ", rows))}; Show_HUD_MPChatMessages {vm.Show_HUD_MPChatMessages}; looked for '{wanted}'");
            }
        }

        private int _messageSkips;

        // ===================================================
        // Joiners (#6): three ways into the army during the first billed month
        // ===================================================

        private int _mercPost, _barracks, _armoury, _joinStep;
        private uint _joinSetupMonth;

        /// <returns>True when the joiners are set up (two driver ticks: the new buildings finish their set-up in between).</returns>
        private bool JoinersSetup()
        {
            if (_joinStep == 0)
            {
                _joinSetupMonth = AbsMonth();
                GamePlayerManagerAPI.Instance.SetPlayerGold(1, 50000);

                // 1. Created on the map (SE CreateUnitLocal -> c_game_unit_spawn_ex -> OnUnitCreate).
                for (int i = 0; i < Swordsmen; i++)
                {
                    var t = UnitSpot(9 + i); int id = Spawn(eChimps.CHIMP_TYPE_SWORDSMAN, t.Key, t.Value);
                    lock (_sync) { _joinMonth[GlobalId(id)] = AbsMonth(); _joinPath[eChimps.CHIMP_TYPE_SWORDSMAN] = "created on the map (OnUnitCreate)"; }
                }
                Note($"Joiners, absMonth {_joinSetupMonth}: {Swordsmen} Swordsmen created on the map for player 1 at sim tick {_simTicks}");

                // 2. Mercenary post (STRUCT_BARRACKS_WOOD: KeyManager.cs:144 places it with PlaceMercPost); 3. barracks and armoury.
                _mercPost = Place(eMappers.MAPPER_BARRACKS_WOOD, eStructs.STRUCT_BARRACKS_WOOD, 5, MercBand, free: true, out int mx, out int my, out _, out _);
                _barracks = Place(eMappers.MAPPER_BARRACKS_STONE, eStructs.STRUCT_BARRACKS_STONE, 5, BarracksBand, free: true, out int bx, out int by, out _, out _);
                _armoury = Place(eMappers.MAPPER_ARMOURY, eStructs.STRUCT_ARMOURY, 4, ArmouryBand, free: true, out int ax, out int ay, out _, out _);
                Note($"Joiners: mercenary post {_mercPost} at {Pos(mx, my)}, barracks {_barracks} at {Pos(bx, by)}, armoury {_armoury} at {Pos(ax, ay)}");
                _joinStep = 1;
                return false;
            }

            var players = GamePlayerManagerAPI.Instance;
            bool maces = players.TryAddGood(1, eGoods.STORED_MACES, Macemen), armour = players.TryAddGood(1, eGoods.STORED_LEATHER_ARMOUR, Macemen);
            Note($"Joiners: maces added {maces} ({players.GetGoodAmount(1, eGoods.STORED_MACES)}), leather armour added {armour} ({players.GetGoodAmount(1, eGoods.STORED_LEATHER_ARMOUR)}); " +
                 $"player 1 peasants {CountUnits(eChimps.CHIMP_TYPE_PEASANT)}, gold {Gold()}");
            // The recruit buttons act on the building whose panel is open (MainViewModel.cs:35968): select it as a click would.
            Recruit("mercenary post", _mercPost, ArabBows, eChimps.CHIMP_TYPE_ARAB_BOW);
            Recruit("barracks", _barracks, Macemen, eChimps.CHIMP_TYPE_MACEMAN);
            return true;
        }

        private unsafe void Recruit(string where, int building, int amount, eChimps type)
        {
            if (building <= 0) { Note($"Joiners: no {where}, no {type} recruited"); return; }
            var players = GamePlayerManagerAPI.Instance;
            var field = typeof(GamePlayerManagerAPI).GetField("_selectedBuildingId", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            uint* selected = field != null ? (uint*)System.Reflection.Pointer.Unbox(field.GetValue(players)) : null;
            uint before = selected != null ? *selected : 0;
            if (selected != null) *selected = (uint)building;
            int result = global::EngineInterface.GameAction(global::Enums.GameActionCommand.MakeTroop, amount, (int)type);
            var manager = GameUnitManagerAPI.Instance.GetUnitManager().Pointer;
            Note($"Joiners: MakeTroop {amount} {type} at the {where} {building} (selected building {before} -> {(selected != null ? (*selected).ToString() : "not settable")}) returned {result}; " +
                 $"game recruit result: failure reason {manager->r_RecruitmentResultFailureReason}, missing good {manager->r_RecruitmentResultMissingGoodId}");
        }

        private bool Bill2Tick()
        {
            CheckBillMessages();
            Bill bill = BillFor(_m0 + 2);
            if (bill == null || _simTicks - bill.Tick < 15) return false;   // the bill message (#11) is shown a frame or more later
            CheckBillMessages();
            List<string> joins, transitions;
            Dictionary<eChimps, string> paths;
            lock (_sync) { joins = new List<string>(_joinNotes); transitions = new List<string>(_transitions); paths = new Dictionary<eChimps, string>(_joinPath); }
            Note("Join events (player 1): " + (transitions.Count == 0 ? "no OnUnitTransition" : string.Join("; ", transitions)));
            lock (_sync) Note("Units created on the map for player 1: " + (_creations.Count == 0 ? "none" : string.Join("; ", _creations)));
            Note("Recruits seen becoming soldiers: " + (joins.Count == 0 ? "none" : string.Join("; ", joins)));
            Check("#6 bill with the troops that joined during the mission, exact amount", bill.Actual == bill.Expected,
                $"absMonth {bill.Month}: {bill.Actual} gold taken, expected {bill.Expected} ({bill.Breakdown})");
            NoteHandicapBillLine(bill);

            foreach (var kv in JoinRates)
            {
                string key = kv.Key.ToString().Replace("CHIMP_TYPE_", "");
                int alive = CountUnits(kv.Key);
                int joinedThen = AliveJoinedIn(kv.Key, _joinSetupMonth);
                int billedCount = BilledCount(bill, key);
                paths.TryGetValue(kv.Key, out string path);
                if (joinedThen == 0)
                {
                    Skip($"#6 join path {key}", $"no {key} of player 1 became a soldier in absMonth {_joinSetupMonth} ({alive} alive now; path: {path ?? "no event"}); see the MakeTroop notes above");
                    continue;
                }
                Check($"#6 {key} that joined in absMonth {_joinSetupMonth} billed at absMonth {bill.Month} ({path ?? "path unknown"})", billedCount == joinedThen,
                    $"{joinedThen} joined then ({alive} alive now): {billedCount} x {kv.Value} = {billedCount * kv.Value} gold in the expected bill, which the Handicap's bill matched " +
                    $"{(bill.Actual == bill.Expected ? "exactly" : "NOT")} (grace {JoinGrace} month: only a unit registered when it joined is due now)");
            }
            var registered = HandicapLog.Find("[AUS-DBG] Registered", _missionStartLogIndex).Where(l => JoinRates.Keys.Any(t => l.Contains(t.ToString()))).ToList();
            Note($"Handicap registrations of the joiners (DebugLogging): {(registered.Count == 0 ? "none" : string.Join(" | ", registered))}");
            return true;
        }

        private int AliveJoinedIn(eChimps type, uint month)
        {
            var units = GameUnitManagerAPI.Instance;
            int n = 0;
            foreach (int id in units.GetAllAliveUnits())
            {
                if (id <= 0 || units.GetOwner(id) != 1 || units.GetType(id) != type) continue;
                int gid = GlobalId(id);
                lock (_sync) if (_joinMonth.TryGetValue(gid, out uint m) && m == month) n++;
            }
            return n;
        }

        private static int BilledCount(Bill bill, string key)
        {
            foreach (string part in bill.Breakdown.Split(';')[0].Split('+'))
            {
                string[] w = part.Trim().Split(' ');
                if (w.Length >= 2 && w[1] == key && int.TryParse(w[0], out int n)) return n;
            }
            return 0;
        }

        // ===================================================
        // Save and load (#7)
        // ===================================================

        private string _savePath;
        private int _saveLogIndex, _hovelsAtSave;
        private uint _saveMonth;

        private void SaveGame()
        {
            if (!SkirmishRunning(global::CrusaderDE.MainViewModel.Instance)) return;
            _savePath = Path.Combine(Path.GetDirectoryName(_result), "hc-selftest.sav");
            _saveLogIndex = HandicapLog.Count;
            lock (_engineLock) { _saveMonth = AbsMonth(); _hovelsAtSave = CountOwned(_scaled); }
            Note($"Saving the game into the run folder: {_savePath} (absMonth {_saveMonth}, {_hovelsAtSave} of the cost stage's buildings, sim tick {_simTicks})");
            try { global::EditorDirector.instance.SaveSaveGameOrMap(_savePath, ""); }
            catch (Exception ex)
            {
                Skip("#7 save and load", "saving windowless failed: " + ex.GetType().Name + ": " + ex.Message);
                Advance(Stage.Restart, 240);
                return;
            }
            bool exists = File.Exists(_savePath);
            Note($"Save written: {exists}{(exists ? ", " + new FileInfo(_savePath).Length + " bytes" : "")}; Handicap: {HandicapLog.Last("[ArmyUpkeepSystem] Save:", _saveLogIndex) ?? "no save line"}");
            if (!exists) { Skip("#7 save and load", "the game wrote no save file"); Advance(Stage.Restart, 240); return; }
            Advance(Stage.Load, 60);
        }

        private int _loadLogIndex, _loadTick;

        private void LoadGame()
        {
            var header = global::MapFileManager.Instance.GetFileInfoFromFileName(_savePath, _savePath, 0, loadRestartInfo: true);
            if (header == null) { Skip("#7 save and load", "the game could not read the header of the save it just wrote"); Advance(Stage.Restart, 240); return; }
            _loadLogIndex = HandicapLog.Count;
            _loadTick = _simTicks;
            Note($"Loading the save through EditorDirector.loadSaveGame (as the in-game Load menu, HUD_IngameMenu.cs:1021-1025) at sim tick {_simTicks}");
            global::EditorDirector.instance.stopGameSim();
            global::Platform_Multiplayer.Instance.gameMembers = null;
            global::EditorDirector.instance.loadSaveGame(_savePath, "hc-selftest", header);
            _missionStartLogIndex = _loadLogIndex;
            Advance(Stage.WaitLoaded, 300);
        }

        private bool LoadedTick()
        {
            if (HandicapLog.Find("[Mission] Building mission state (save load", _loadLogIndex).Count == 0) return false;
            if (_loadedAtTick == 0) { _loadedAtTick = _simTicks; return false; }
            if (_simTicks - _loadedAtTick < 30) return false;
            uint now = AbsMonth();
            string mission = HandicapLog.Last("[Mission] Building mission state (save load", _loadLogIndex);
            string upkeep = HandicapLog.Last("[ArmyUpkeepSystem] Mission state (save load)", _loadLogIndex);
            string costs = HandicapLog.Last("[ProductionCostSystem] Mission state (save load)", _loadLogIndex);
            string loadLine = HandicapLog.Last("[ArmyUpkeepSystem] Load:", _loadLogIndex);
            string mp = HandicapLog.Last("[Multiplayer]", _loadLogIndex);
            Note($"Save loaded: absMonth {now} (saved at {_saveMonth}); Handicap: {mission} | {loadLine ?? "no Load line"} | {upkeep ?? "no upkeep line"} | {costs ?? "no cost line"} | {mp ?? "no [Multiplayer] line"}");

            int alive = CountUpkeepUnits();   // every upkeep type, as the Handicap registers them (rate 0 included)
            Check("#7 save load builds the upkeep state from the save", upkeep != null && upkeep.Contains($": {alive} units registered") && upkeep.Contains("save record used"),
                $"{alive} upkeep units of player 1 alive; log: {upkeep ?? "none"}");
            int owned = CountOwned(_scaled);
            int price = GameBuildingManagerAPI.Instance.GetWoodCost(_scaled), menu = MenuWood(_scaled);
            int expect = ExpectedPrice(owned + 1);
            Check("#7 save load builds the cost scaling again", price == expect && menu == price && WritesAllowed(),
                $"{owned} {_name} after the load (saved with {_hovelsAtSave}); next one: table {price} wood, build panel {menu} (expected {expect}); WritesAllowed {WritesAllowed()}");
            List<Bill> atLoad;
            lock (_sync) atLoad = _bills.Where(b => b.Tick >= _loadTick).ToList();
            Check("#7 the month the save was made in is not billed again at the load", atLoad.Count == 0,
                atLoad.Count == 0 ? $"no billing call between the load and now (absMonth {now})" : "billed: " + string.Join("; ", atLoad.Select(b => $"absMonth {b.Month}: {b.Actual}")));
            return true;
        }

        private int _loadedAtTick;

        private bool Bill3Tick()
        {
            CheckBillMessages();
            Bill bill;
            lock (_sync) bill = _bills.FirstOrDefault(b => b.Tick >= _loadTick && b.Month > _saveMonth);
            if (bill == null || _simTicks - bill.Tick < 15) return false;   // the bill message (#11) is shown a frame or more later
            CheckBillMessages();
            Check("#7 billing continues after the load, exact amount", bill.Actual == bill.Expected && bill.Month == _saveMonth + 1,
                $"absMonth {bill.Month} (save made at {_saveMonth}): {bill.Actual} gold taken, expected {bill.Expected} ({bill.Breakdown})");
            NoteHandicapBillLine(bill);
            _lastSeenMonth = AbsMonth();
            return true;
        }

        // ===================================================
        // Second mission (#8 restore, #10 no day-1 bill)
        // ===================================================

        private int _mission2Tick;
        private uint _mission2Month, _mission1LastMonth;

        private bool RestartStarted()
        {
            if (HandicapLog.Find("[Mission] Building mission state (map start", _missionStartLogIndex).Count == 0) return false;
            if (_mission2Tick == 0) { _mission2Tick = _simTicks; _mission1LastMonth = _lastSeenMonth; return false; }
            if (_simTicks - _mission2Tick < 5) return false;
            _mission2Month = AbsMonth();
            Note($"Mission 2 running at absMonth {_mission2Month}; mission 1 ended in absMonth {_mission1LastMonth}; Handicap: " +
                 string.Join(" | ", HandicapLog.Find("[Multiplayer]", _missionStartLogIndex)));
            CheckRestartCosts();
            return true;
        }

        private uint _lastSeenMonth;

        private bool WatchRestartTick()
        {
            if (_simTicks - _mission2Tick < 400) return false;
            List<Bill> early;
            lock (_sync) early = _bills.Where(b => b.Tick >= _mission2Tick - 5).ToList();
            string clock = HandicapLog.Last("Month clock started at absMonth=", _missionStartLogIndex);
            Check("#10 no bill on the first days of the next mission", early.Count == 0 && clock != null && clock.Contains($"absMonth={_mission2Month} "),
                $"{_simTicks - _mission2Tick} ticks into mission 2 (absMonth {_mission2Month}; mission 1 ended in absMonth {_mission1LastMonth}, so 1.3.4 billed here on day 1): " +
                $"{(early.Count == 0 ? "no billing call" : "billed " + string.Join("; ", early.Select(b => $"absMonth {b.Month}: {b.Actual}")))}; log: {clock ?? "no 'Month clock started' line"}");
            return true;
        }
    }
}
