// tests/CrusaderDEHandicap.SelfTest/HeadlessSelfTest.Costs.cs
//
// PURPOSE: Production cost scaling stages of the self-test (GitLab #5 Hovel, #8 writes only what it scales).
//
// WHAT IT DOES (first mission, in the month it starts in):
//   1. The whole building cost table (Script Extender getters, every eStructs value, five materials) and
//      the build panel's table (GameData.getStructureCosts, read by HUD_Main.cs:895) are read once the
//      Handicap has built the mission state: the reference T0.
//   2. "Another mod" changes a tracked building's price during the mission: the Bakery's gold cost is
//      raised by 7 (Bakery exponent left at -1, so it never scales).
//   3. Four Hovels are placed for player 1 like a player places them (SE CreatePrefab, paid): the wood
//      paid for each, and the next-placement price in both tables after each. Runner file:
//      [STRUCT_HOVEL] Exponent = 1.0, so from 1.3.7 the n-th Hovel costs n x base. Versions before 1.3.7
//      do not track the Hovel: there the stage places Woodcutter's huts ([STRUCT_WOODCUTTERS_HUT]
//      Exponent = 1.0, tracked since 1.0) instead.
//   4. One Hovel is demolished through the game's own demolish action (EngineInterface.DeleteBuilding,
//      what the demolish tool calls, EditorDirector.cs:1108); the price after it; a fifth Hovel is placed
//      at that price.
//   5. A Bakery is placed at "the other mod's" price: the game must charge it and the Handicap must
//      not write it back. Then the whole table is compared with T0: only the Hovel cells and that one
//      Bakery cell may differ.
//   6. Second mission (HeadlessSelfTest.Upkeep.cs starts it): read at its OnStartMap Pre, after the
//      Handicap's restore: Hovel prices back to T0, the other mod's Bakery price kept.
//
using System;
using System.Collections.Generic;
using System.Linq;
using R3;
using SHCDESE.API;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.Buildings;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;

namespace CrusaderDEHandicap.SelfTest
{
    internal sealed partial class HeadlessSelfTest
    {
        // Written by the self-test runner (scenario H1; tools/selftest/h1_handicap) into CrusaderDEHandicap_ProductionCosts.toml.
        internal const double HovelExponent = 1.0;
        internal const int OtherModGold = 7;   // added to the Bakery's gold cost during the mission
        private const int Materials = 5;       // wood, stone, iron, pitch, gold
        private static readonly string[] MaterialNames = { "wood", "stone", "iron", "pitch", "gold" };

        private int[] _t0, _menu0;
        private int _structCount;
        private int _keepX, _keepY, _enemyX, _enemyY;
        private bool _enemyFound;
        private int _hovelBase;          // wood: the Hovel's only material in the game
        private int _otherGold0;
        private readonly List<int> _hovels = new List<int>();
        private readonly List<KeyValuePair<int, int>> _hovelTiles = new List<KeyValuePair<int, int>>();
        private int _costStep, _costWaitTick, _demolishTries;
        private readonly List<string> _buildingEvents = new List<string>();   // under _sync
        private int[] _restartTable;
        private readonly HashSet<long> _usedTiles = new HashSet<long>();

        private void SubscribeCostEvents()
        {
            BuildingR3EventHooks.OnBuildingSpawn.Observable.Subscribe(OnSpawnForPlace);
            BuildingR3EventHooks.OnBuildingBulldoze.Observable.Subscribe(a => NoteBuildingEvent("bulldoze", a.Phase, a.BuildingId));
            BuildingR3EventHooks.OnBuildingDelete.Observable.Subscribe(a => NoteBuildingEvent("delete", a.Phase, a.BuildingId));
        }

        private void NoteBuildingEvent(string what, EventHookPhase phase, int id)
        {
            if (!_hovels.Contains(id)) return;
            string alive = "?";
            try
            {
                unsafe
                {
                    if (GameBuildingManagerAPI.Instance.TryGetBuildingById(id, out GameBuilding* b)) alive = b->r_AliveState.ToString();
                }
            }
            catch { }
            lock (_sync) _buildingEvents.Add($"{what} {phase} building {id} (state {alive}) at sim tick {_simTicks}");
        }

        // ===================================================
        // Tables
        // ===================================================

        private int[] ReadTable()
        {
            var b = GameBuildingManagerAPI.Instance;
            var t = new int[_structCount * Materials];
            for (int s = 1; s < _structCount; s++)
            {
                var type = (eStructs)s;
                t[s * Materials + 0] = b.GetWoodCost(type);
                t[s * Materials + 1] = b.GetStoneCost(type);
                t[s * Materials + 2] = b.GetIronIngotCost(type);
                t[s * Materials + 3] = b.GetRawPitchCost(type);
                t[s * Materials + 4] = b.GetGoldCost(type);
            }
            return t;
        }

        private int[] ReadMenuTable()
        {
            var t = new int[_structCount * Materials];
            for (int s = 1; s < _structCount; s++)
            {
                int w = 0, st = 0, i = 0, p = 0, g = 0;
                global::GameData.getStructureCosts(s, ref w, ref st, ref i, ref p, ref g);
                t[s * Materials + 0] = w; t[s * Materials + 1] = st; t[s * Materials + 2] = i; t[s * Materials + 3] = p; t[s * Materials + 4] = g;
            }
            return t;
        }

        private static string Cell(int index) => $"{(eStructs)(index / Materials)} {MaterialNames[index % Materials]}";

        private static List<string> Diff(int[] a, int[] b)
        {
            var d = new List<string>();
            for (int i = 0; i < a.Length && i < b.Length; i++)
                if (a[i] != b[i]) d.Add($"{Cell(i)} {a[i]} -> {b[i]}");
            return d;
        }

        private static int ReadCell(eStructs type, int material)
        {
            var b = GameBuildingManagerAPI.Instance;
            switch (material)
            {
                case 0: return b.GetWoodCost(type);
                case 1: return b.GetStoneCost(type);
                case 2: return b.GetIronIngotCost(type);
                case 3: return b.GetRawPitchCost(type);
                default: return b.GetGoldCost(type);
            }
        }

        private static int MenuWood(eStructs type)
        {
            int w = 0, s = 0, i = 0, p = 0, g = 0;
            global::GameData.getStructureCosts((int)type, ref w, ref s, ref i, ref p, ref g);
            return w;
        }

        private static int Wood() => GamePlayerManagerAPI.Instance.GetGoodAmount(1, eGoods.STORED_WOOD_PLANKS);
        private static int Gold() => GamePlayerManagerAPI.Instance.GetPlayerGold(1);

        private int ExpectedPrice(int ordinal) => (int)Math.Round(_hovelBase * Math.Pow(ordinal, HovelExponent));

        // The building the cost stage places: the Hovel from 1.3.7 (#5); for older versions, which do not track
        // the Hovel, the Woodcutter's hut (tracked since 1.0, wood only), so the placement count is measured too.
        private eStructs _scaled = eStructs.STRUCT_HOVEL;
        private eMappers _scaledMapper = eMappers.MAPPER_HOVEL;
        private int _scaledSize = 4;
        private string _name = "Hovel";

        private void ChooseScaledType()
        {
            if (HovelScales) return;
            _scaled = eStructs.STRUCT_WOODCUTTERS_HUT; _scaledMapper = eMappers.MAPPER_WOODSMAN; _scaledSize = 3; _name = "Woodcutter's hut";
            Note($"Handicap {_version} does not track the Hovel: the cost stage uses the Woodcutter's hut (runner file: Exponent = {HovelExponent}) instead");
        }

        // ===================================================
        // Fixture: keeps, resources, placement
        // ===================================================

        /// <returns>True when player 1's keep was found (player 2's is optional: a point 50 tiles away stands in).</returns>
        private bool TryFindKeeps()
        {
            var all = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            bool own = false, enemy = false;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].r_AliveState != AliveState.IsAlive && all[i].r_AliveState != AliveState.NeedsInit) continue;
                var t = all[i].r_BuildingType;
                if (t != eStructs.STRUCT_KEEP_ONE && t != eStructs.STRUCT_KEEP_TWO && t != eStructs.STRUCT_KEEP_THREE
                    && t != eStructs.STRUCT_KEEP_FOUR && t != eStructs.STRUCT_KEEP_FIVE) continue;
                if (all[i].r_PlayerIdOwner == 1 && !own) { _keepX = all[i].r_TilePositionXBegin; _keepY = all[i].r_TilePositionYBegin; own = true; }
                else if (all[i].r_PlayerIdOwner == 2 && !enemy) { _enemyX = all[i].r_TilePositionXBegin; _enemyY = all[i].r_TilePositionYBegin; enemy = true; }
            }
            _enemyFound = enemy;
            if (own && !enemy) { _enemyX = _keepX + 50; _enemyY = _keepY + 50; }
            return own;
        }

        /// <summary>Player 1's buildings (type, state, tile) for a failure message.</summary>
        private static string Player1Buildings()
        {
            var all = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            var list = new List<string>();
            for (int i = 0; i < all.Length && list.Count < 12; i++)
                if (all[i].r_PlayerIdOwner == 1 && all[i].r_AliveState != AliveState.None)
                    list.Add($"{i + 1} {all[i].r_BuildingType} {all[i].r_AliveState} at {all[i].r_TilePositionXBegin},{all[i].r_TilePositionYBegin}");
            return $"{all.Length} building slots; player 1: " + (list.Count == 0 ? "none" : string.Join("; ", list));
        }

        /// <summary>
        /// Candidate spots on rings around player 1's keep, between <paramref name="from"/> and <paramref name="to"/> tiles
        /// out, 16 directions per ring. Each kind of building gets its own band, so test buildings never overlap. The game's
        /// own placement rules decide (CreatePrefab without the bypass): a refused spot builds and charges nothing.
        /// </summary>
        private IEnumerable<KeyValuePair<int, int>> Spots(int from, int to)
        {
            int cx = _keepX + 6, cy = _keepY + 6;
            for (int dist = from; dist <= to; dist += 5)
                for (int a = 0; a < 16; a++)
                {
                    double angle = a * Math.PI / 8;
                    yield return new KeyValuePair<int, int>((int)Math.Round(cx + Math.Cos(angle) * dist), (int)Math.Round(cy + Math.Sin(angle) * dist));
                }
        }

        /// <summary>A tile for the n-th test unit: on a ring 10 tiles around the keep.</summary>
        private KeyValuePair<int, int> UnitSpot(int n)
        {
            double angle = n * Math.PI / 10;
            return new KeyValuePair<int, int>((int)Math.Round(_keepX + 6 + Math.Cos(angle) * 10), (int)Math.Round(_keepY + 6 + Math.Sin(angle) * 10));
        }

        // Bands (tiles from the keep) per kind of test building: from, to.
        private static readonly int[] HovelBand = { 14, 24 }, OtherModBand = { 26, 40 }, MercBand = { 42, 56 }, BarracksBand = { 58, 72 }, ArmouryBand = { 74, 88 };

        /// <summary>
        /// Places a building for player 1 like a player would (SE CreatePrefab, the game's placement rules apply) at the
        /// first spot the game accepts. The new building's id is the ReturnValue of the OnBuildingSpawn Post event raised
        /// inside the call (SE's CreatePrefab documentation, GameBuildingManagerAPI.cs:440-446 at v2.14.1). The wood and
        /// gold the successful call took are returned; a refused spot that took anything is noted.
        /// </summary>
        private int Place(eMappers mapper, eStructs type, int size, int[] band, bool free, out int x, out int y, out int paidWood, out int paidGold)
        {
            var api = GameBuildingManagerAPI.Instance;
            int tried = 0;
            foreach (var spot in Spots(band[0], band[1]))
            {
                long key = ((long)spot.Key << 32) | (uint)spot.Value;
                if (_usedTiles.Contains(key)) continue;
                _usedTiles.Add(key);
                tried++;
                lock (_sync) _spawned.Clear();
                int w0 = Wood(), g0 = Gold();
                _capturingSpawns = true;
                long result;
                try { result = api.CreatePrefab(1, spot.Key, spot.Value, mapper, size, 0, free, false); }
                finally { _capturingSpawns = false; }
                paidWood = w0 - Wood(); paidGold = g0 - Gold();
                int id = 0;
                lock (_sync)
                    foreach (var s in _spawned)
                        if (s.Key == type && s.Value > 0) id = (int)s.Value;
                if (id > 0)
                {
                    unsafe
                    {
                        if (api.TryGetBuildingById(id, out GameBuilding* b) && b->r_BuildingType == type && b->r_PlayerIdOwner == 1)
                        {
                            x = b->r_TilePositionXBegin; y = b->r_TilePositionYBegin;
                            if (_placeNotes++ < 4) Note($"{mapper} placed at {Pos(spot.Key, spot.Value)} after {tried} spot(s): building {id}, state {b->r_AliveState}, tiles from {Pos(x, y)} (CreatePrefab returned {result})");
                            return id;
                        }
                    }
                }
                if (paidWood != 0 || paidGold != 0)
                    Note($"{mapper} at {Pos(spot.Key, spot.Value)}: no building, but {paidWood} wood and {paidGold} gold were taken (CreatePrefab returned {result}, spawn event id {id})");
            }
            Note($"{mapper}: none of {tried} spots between {band[0]} and {band[1]} tiles from the keep was accepted");
            x = y = paidWood = paidGold = 0;
            return 0;
        }

        private int _placeNotes;
        private volatile bool _capturingSpawns;
        private readonly List<KeyValuePair<eStructs, long>> _spawned = new List<KeyValuePair<eStructs, long>>();   // under _sync

        private void OnSpawnForPlace(BuildingSpawnEventArgs a)
        {
            if (!_capturingSpawns || a.Phase != EventHookPhase.Post || a.PlayerId != 1) return;
            lock (_sync) _spawned.Add(new KeyValuePair<eStructs, long>(a.Building, a.ReturnValue));
        }

        /// <summary>Player 1's buildings of a type that are placed and not being removed (IsAlive, or NeedsInit right after placement).</summary>
        private static int CountOwned(eStructs type)
        {
            int n = 0;
            var all = GameBuildingManagerAPI.Instance.GetBuildingsAsSpan();
            for (int i = 0; i < all.Length; i++)
                if ((all[i].r_AliveState == AliveState.IsAlive || all[i].r_AliveState == AliveState.NeedsInit)
                    && all[i].r_BuildingType == type && all[i].r_PlayerIdOwner == 1) n++;
            return n;
        }

        // ===================================================
        // Stage: costs (one step per driver tick, inside the engine lock)
        // ===================================================

        private void BeginCosts()
        {
            _structCount = (int)eStructs.STRUCT_MAX;
            ChooseScaledType();
            _t0 = ReadTable();
            _menu0 = ReadMenuTable();
            _hovelBase = _t0[(int)_scaled * Materials + 0];
            _otherGold0 = _t0[(int)_otherType * Materials + 4];
            var hovelCells = Enumerable.Range(0, Materials).Select(m => $"{MaterialNames[m]} {_t0[(int)_scaled * Materials + m]}");
            Note($"Mission start table (T0): {_name} {string.Join(", ", hovelCells)}; {_otherName} gold {_otherGold0}, wood {_t0[(int)_otherType * Materials]}; " +
                 $"{_structCount - 1} building types x {Materials} materials read; player 1 owns {CountOwned(_scaled)} of them");
            var menuDiff = Diff(_t0, _menu0).Where(d => !d.Contains("STRUCT_NULL")).ToList();
            Note($"Build panel table (GameData.getStructureCosts) vs Script Extender table at the start: {(menuDiff.Count == 0 ? "identical" : menuDiff.Count + " differences, e.g. " + string.Join("; ", menuDiff.Take(6)))}");
            if (_hovelBase <= 0) throw new InvalidOperationException($"the {_name} costs no wood in this game; the cost stage cannot be judged");

            GamePlayerManagerAPI.Instance.SetPlayerGold(1, 50000);
            for (int i = 0; i < 6 && Wood() < 300; i++) GamePlayerManagerAPI.Instance.TryAddGood(1, eGoods.STORED_WOOD_PLANKS, 100);
            Note($"Fixture: player 1 gold set to {Gold()}, wood {Wood()}");
            _costStep = 0;
        }

        /// <returns>True when the cost stage is complete.</returns>
        private bool CostsTick()
        {
            var b = GameBuildingManagerAPI.Instance;
            if (_costStep == 0)
            {
                b.SetGoldCost(_otherType, _otherGold0 + OtherModGold);
                Note($"'Another mod' sets the {_otherName}'s gold cost {_otherGold0} -> {b.GetGoldCost(_otherType)} during the mission");
                _costStep = 1;
                return false;
            }
            if (_costStep >= 1 && _costStep <= 4)
            {
                PlaceHovel(_costStep);
                _costStep++;
                return false;
            }
            if (_costStep == 5)
            {
                // Demolish the 4th Hovel the way the demolish tool does (mouse press, EditorDirector.cs:1108).
                int id = _hovels[3];
                var tile = _hovelTiles[3];
                _priceBeforeDemolish = b.GetWoodCost(_scaled);
                global::EngineInterface.DeleteBuilding(tile.Key + 1, tile.Value + 1, 1, inGameNotEditor: true, mouseState: 1);
                _demolishTries++;
                _costWaitTick = _simTicks;
                Note($"Demolish: EngineInterface.DeleteBuilding at {Pos(tile.Key + 1, tile.Value + 1)} ({_name} {id}, mouse press) at sim tick {_simTicks}");
                _costStep = 6;
                return false;
            }
            if (_costStep == 6)
            {
                int id = _hovels[3];
                var placed = _hovelTiles[3];
                bool gone = true;
                unsafe
                {
                    // Same slot AND still player 1's building on the same tiles: the game reuses a freed slot at
                    // once, and the AI can place its own Hovel there (run selftest-20261128-092550: the demolish
                    // happened, the Handicap logged the removal and the new price, then player 2's Hovel took
                    // slot 25 and this check took it for ours).
                    if (b.TryGetBuildingById(id, out GameBuilding* bp) && bp->r_AliveState == AliveState.IsAlive && bp->r_BuildingType == _scaled &&
                        bp->r_PlayerIdOwner == 1 && bp->r_TilePositionXBegin == placed.Key && bp->r_TilePositionYBegin == placed.Value) gone = false;
                }
                int waited = _simTicks - _costWaitTick;
                if (!gone && waited < 150) return false;
                if (!gone && _demolishTries == 1)
                {
                    var tile = _hovelTiles[3];
                    global::EngineInterface.DeleteBuilding(tile.Key + 1, tile.Value + 1, 1, inGameNotEditor: true, mouseState: 2);
                    _demolishTries++;
                    _costWaitTick = _simTicks;
                    Note($"Demolish: the {_name} was still standing after {waited} ticks; DeleteBuilding again with mouse state 2 (held)");
                    return false;
                }
                if (!gone)
                {
                    Skip($"{_name} price after a demolish", $"the game's demolish action did not remove {_name} {id} within {waited} ticks (mouse states 1 and 2)");
                    _costStep = 8;
                    return false;
                }
                if (waited < 30) return false;   // let a deferred delete run too
                CheckAfterDemolish(waited);
                _costStep = 7;
                return false;
            }
            if (_costStep == 7)
            {
                PlaceHovel(5);   // at the price after the demolish
                _costStep = 8;
                return false;
            }
            if (_costStep == 8)
            {
                PlaceOtherModBuilding();
                _costStep = 9;
                return false;
            }
            CompareWithT0();
            return true;
        }

        private int _priceBeforeDemolish;

        /// <summary>
        /// Places one more building of the scaled type and checks the price paid and the price shown next. Measured
        /// 2026-10-12 (Core/OwnedCount.cs in the Handicap): the game charges a placement after its OnBuildingSpawn event
        /// at the price then in the table, so the n-th building must cost base x n, and right after the call (the
        /// Handicap sets the next price at OnBuildStructure Post, inside the same call) the table and the build panel
        /// must show the price of building n+1.
        /// </summary>
        private void PlaceHovel(int ordinal)
        {
            var b = GameBuildingManagerAPI.Instance;
            int owned = CountOwned(_scaled);
            int priceBefore = b.GetWoodCost(_scaled), menuBefore = MenuWood(_scaled);
            int id = Place(_scaledMapper, _scaled, _scaledSize, HovelBand, free: false, out int x, out int y, out int paid, out int paidGold);
            if (id <= 0) throw new InvalidOperationException($"{_name} {ordinal} could not be placed at any spot");
            int next = b.GetWoodCost(_scaled), menuNext = MenuWood(_scaled);
            int ownedAfter = CountOwned(_scaled);
            if (_hovels.Count < 4) { _hovels.Add(id); _hovelTiles.Add(new KeyValuePair<int, int>(x, y)); }
            int number = owned + 1;   // after a demolish that is not the call count
            int expectPaid = ExpectedPrice(number), expectNext = ExpectedPrice(number + 1);
            Check($"{_name} {ordinal} (number {number}): price paid", paid == expectPaid,
                $"paid {paid} wood (expected {expectPaid}: base {_hovelBase} x {number}^{HovelExponent}); shown before placing: table {priceBefore}, build panel {menuBefore}; building {id} at {Pos(x, y)}");
            Check($"{_name} {ordinal}: the table and the build panel show the next price", next == expectNext && menuNext == next && ownedAfter == number,
                $"owned now {ownedAfter}; next one: Script Extender table {next} wood, build panel {menuNext} wood (expected {expectNext}, number {number + 1})");
        }

        private void CheckAfterDemolish(int waited)
        {
            var b = GameBuildingManagerAPI.Instance;
            List<string> events;
            lock (_sync) events = new List<string>(_buildingEvents);
            int owned = CountOwned(_scaled);
            int price = b.GetWoodCost(_scaled), menu = MenuWood(_scaled);
            int expect = ExpectedPrice(owned + 1);
            Note($"Demolish events for the test buildings: {(events.Count == 0 ? "none" : string.Join("; ", events))}");
            Check($"{_name} price after demolishing one", owned == 3 && price == expect && menu == price,
                $"owned {owned} (was 4); price before the demolish {_priceBeforeDemolish}, after {price} wood, build panel {menu} (expected {expect} for the next one, number {owned + 1}); measured {waited} ticks after the demolish");
        }

        /// <summary>A tracked building at exponent -1 (Bakery) whose gold price "another mod" (the test) raised during the mission.</summary>
        private void PlaceOtherModBuilding()
        {
            var b = GameBuildingManagerAPI.Instance;
            int wood0 = b.GetWoodCost(_otherType), gold0 = b.GetGoldCost(_otherType);
            GamePlayerManagerAPI.Instance.SetPlayerGold(1, 50000);
            for (int i = 0; i < 3 && Wood() < wood0 + 20; i++) GamePlayerManagerAPI.Instance.TryAddGood(1, eGoods.STORED_WOOD_PLANKS, 100);
            int id = Place(_otherMapper, _otherType, 4, OtherModBand, free: false, out int x, out int y, out int paidWood, out int paidGold);
            if (id <= 0) { Skip("Another mod's price", $"no spot took a {_otherName}"); return; }
            int goldAfter = b.GetGoldCost(_otherType);
            Check($"A price another mod set during the mission is charged and kept ({_otherName}, exponent -1)",
                paidGold == _otherGold0 + OtherModGold && paidWood == wood0 && goldAfter == _otherGold0 + OtherModGold,
                $"{_otherName} {id} at {Pos(x, y)} cost {paidWood} wood + {paidGold} gold (table {wood0} wood + {gold0} gold); gold cost after the Handicap's placement handlers {goldAfter} " +
                $"(1.3.2 wrote its start-of-mission copy, {_otherGold0}, back here)");
        }

        private readonly eStructs _otherType = eStructs.STRUCT_BAKERS_WORKSHOP;
        private readonly eMappers _otherMapper = eMappers.MAPPER_BAKER;
        private const string _otherName = "Bakery";

        private void CompareWithT0()
        {
            var now = ReadTable();
            var diff = Diff(_t0, now);
            int hovel = (int)_scaled, otherGold = (int)_otherType * Materials + 4;
            var unexpected = new List<string>();
            for (int i = 0; i < now.Length; i++)
            {
                if (now[i] == _t0[i]) continue;
                if (i == otherGold) continue;                              // the test's own "other mod" write
                if (i == hovel * Materials + 0) continue;   // the scaled wood cost
                unexpected.Add($"{Cell(i)} {_t0[i]} -> {now[i]}");
            }
            Check("Cost scaling wrote only the prices it scales (whole table vs mission start)", unexpected.Count == 0,
                $"{diff.Count} cells differ from T0: {(diff.Count == 0 ? "none" : string.Join("; ", diff))}; unexpected: {(unexpected.Count == 0 ? "none" : string.Join("; ", unexpected))}");
            var menuNow = ReadMenuTable();
            var menuVsTable = Diff(now, menuNow).Where(d => !d.Contains("STRUCT_NULL")).ToList();
            var menuStart = Diff(_t0, _menu0).Where(d => !d.Contains("STRUCT_NULL")).ToList();
            Check("The build panel shows the same prices as the table", menuVsTable.Count == menuStart.Count,
                $"build panel vs table now: {menuVsTable.Count} differences (at the start {menuStart.Count}){(menuVsTable.Count > 0 ? ": " + string.Join("; ", menuVsTable.Take(6)) : "")}");
        }

        // ===================================================
        // Mission end (second mission's OnStartMap Pre, after the Handicap's restore)
        // ===================================================

        private void CaptureRestartTable()
        {
            if (_t0 == null || _restartTable != null) return;
            _restartTable = ReadTable();
        }

        private void CheckRestartCosts()
        {
            if (_restartTable == null) { Skip("Prices put back at mission end", "the cost table was not read at the second mission's start"); return; }
            int hovel = (int)_scaled * Materials, otherGold = (int)_otherType * Materials + 4;
            var hovelCells = Enumerable.Range(0, Materials).Select(m => $"{MaterialNames[m]} {_restartTable[hovel + m]} (T0 {_t0[hovel + m]})");
            bool hovelBack = Enumerable.Range(0, Materials).All(m => _restartTable[hovel + m] == _t0[hovel + m]);
            string putBack = string.Join(" | ", HandicapLog.Find("put back", _missionStartLogIndex));
            if (putBack.Length == 0) putBack = "no 'put back' line";
            Check("Prices put back at mission end", hovelBack,
                $"{_name} at the next mission's start: {string.Join(", ", hovelCells)}; Handicap: {putBack}");
            Check("A price another mod set is not put back by the Handicap", _restartTable[otherGold] == _otherGold0 + OtherModGold,
                $"{_otherName} gold at the next mission's start {_restartTable[otherGold]} (other mod {_otherGold0 + OtherModGold}, T0 {_otherGold0})");
            var other = new List<string>();
            for (int i = 0; i < _t0.Length; i++)
                if (_restartTable[i] != _t0[i] && i != otherGold) other.Add($"{Cell(i)} {_t0[i]} -> {_restartTable[i]}");
            Note($"Table at the next mission's start vs T0, other cells: {(other.Count == 0 ? "identical" : string.Join("; ", other.Take(10)))}");
            GameBuildingManagerAPI.Instance.SetGoldCost(_otherType, _otherGold0);
            Note($"Test cleanup: {_otherName} gold cost set back to {GameBuildingManagerAPI.Instance.GetGoldCost(_otherType)}");
        }
    }
}
