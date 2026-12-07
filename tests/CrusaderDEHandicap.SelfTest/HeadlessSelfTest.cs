// tests/CrusaderDEHandicap.SelfTest/HeadlessSelfTest.cs
//
// PURPOSE: Windowless in-game self-test of Crusader DE Handicap (GitLab #4-#11), driven by
//          scripts/test_headless.ps1 ("-batchmode ... -hc-selftest <result>"), which hands the run to the
//          shcde-byzantine-mod self-test runner (scenario H1). The runner writes the test config values
//          (its tools/selftest/h1_handicap; constants in HeadlessSelfTest.Upkeep.cs / .Costs.cs, keep in
//          sync) and puts the user's files back afterwards.
//
// WHAT IT DOES (one launch, one real custom skirmish, then a save/load and a second mission):
//   1. Main menu -> a disposable editor map -> a real custom skirmish started through the game's own
//      skirmish restart path (FRONT_Multiplayer.RestartSkirmishGame, pattern of the Crusader DE
//      Tweaker's self-test): player 1 human, player 2 AI, start option Normal.
//   2. Mission start (#4, #10, #8): the Handicap's single-player decision, its month clock baseline
//      (must be the month the mission starts in) and "0 cost values written" at the start.
//   3. Costs (HeadlessSelfTest.Costs.cs; #5, #8): four paid Hovels, the price paid for each, the
//      next-placement price in the Script Extender's table and in the build panel's table
//      (GameData.getStructureCosts), one Hovel demolished through the game's demolish action, a fifth
//      Hovel at the price after the demolish; a Wheat farm whose price "another mod" (the test) set
//      during the mission; the whole cost table compared with the start of the mission.
//   4. Upkeep (HeadlessSelfTest.Upkeep.cs; #10, #6, #11): the Handicap's monthly billing method is
//      wrapped (MonoMod Hook on ArmyUpkeepSystem.OnMonthTick), so every bill is measured as the exact
//      gold the call took. Expected bills are computed independently from the game's unit list and
//      the join month the test saw for each new unit. Troops join in the first billed month by three
//      paths: created on the map (OnUnitCreate), mercenary post and barracks recruitment
//      (EngineInterface.GameAction MakeTroop -> OnUnitTransition).
//   5. Save and load (#7): the game is saved into the run folder (never the user's Saves folder)
//      and loaded through EditorDirector.loadSaveGame; the cost scaling and the next bill after the
//      load are measured.
//   6. Mission end (#8, #10): the same skirmish is started again; prices must be back, the price
//      "another mod" set must be kept, and the new mission must not be billed on its first days.
//   7. APIShared lifecycle adapter (HeadlessSelfTest.ApiShared.cs; 1.3.10+): with the switch on
//      (test_headless.ps1 -ApiSharedLifecycle) every APIShared start of steps 1-6 built the mission
//      state once and the checks above still pass; with it off, nothing came from APIShared.
//   8. Writes PASS / FAIL (first line) and every check to the result file, then quits the game.
//
// IMPORTANT FOR AI AGENTS:
// - Native calls run under EngineInterface.threadLock (the game's own simulation lock), except the
//   ones that stop or swap the simulation thread (skirmish start, save, load), as in the Tweaker's test.
// - Unmeasurable checks are SKIP lines with a reason, never a PASS.
//
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Bootstrap;
using R3;
using SHCDESE.API;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.MapLoader;
using SHCDESE.Interop;
using UnityEngine;

namespace CrusaderDEHandicap.SelfTest
{
    internal sealed partial class HeadlessSelfTest
    {
        private enum Stage
        {
            MainMenu, EditorMap, StartSkirmish, WaitSkirmish, Costs, WaitBill1, Joiners, WaitBill2,
            Save, Load, WaitLoaded, WaitBill3, Restart, WaitRestart, WatchRestart, Done,
        }

        private static HeadlessSelfTest _test;

        private readonly string _result;
        private readonly StringBuilder _details = new StringBuilder();
        private readonly object _engineLock;
        private readonly object _sync = new object();   // state shared with the simulation thread
        private Stage _stage = Stage.MainMenu;
        private int _failures, _passes, _skips;
        private float _next, _deadline;
        private readonly float _hardDeadline;
        private bool _done;

        // Handicap under test.
        private Assembly _handicap;
        private Version _version;
        private bool HovelScales => _version >= new Version(1, 3, 7);
        private bool HasBillMessage => _version >= new Version(1, 3, 8);

        // Simulation clock, written on the simulation thread.
        private volatile int _simTicks;
        private readonly List<string> _monthChanges = new List<string>();   // under _sync

        private HeadlessSelfTest(string result)
        {
            _result = Path.GetFullPath(result);
            _engineLock = typeof(global::EngineInterface).GetField("threadLock", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null)
                          ?? new object();
            _hardDeadline = Time.realtimeSinceStartup + 3000;
            _deadline = Time.realtimeSinceStartup + 300;
        }

        /// <summary>Called on the Script Extender's LibraryLoaded (after the Handicap's own handler).</summary>
        internal static void Start(string result)
        {
            if (_test != null) return;
            _test = new HeadlessSelfTest(result);
            _test.Begin();
        }

        private void Begin()
        {
            try
            {
                _handicap = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "CrusaderDEHandicap");
                _version = Chainloader.PluginInfos.TryGetValue("CrusaderDEHandicap", out var info) ? info.Metadata.Version : new Version(0, 0);
                Note($"START Crusader DE Handicap {_version} windowless self-test (driver plugin 1.0.0; Script Extender {SeVersion()})");
                WriteResult(provisional: true);

                // The intro video ending late switches the game to the front end (Tweaker run selftest-20261011-202404).
                global::CrusaderDE.IntroSequence.forceSkipIntro = true;

                InstallBillHook();
                WatchSimStops();
                GameTimeManagerAPI.Instance.OnTick += OnSimTick;
                GameTimeManagerAPI.CurrentMonthReactive.Subscribe(OnMonthChanged);
                MapLoaderR3EventHooks.OnStartMap.Observable.Subscribe(OnStartMap);
                MapLoaderR3EventHooks.OnUnloadMap.Observable.Subscribe(a => Note($"Event: OnUnloadMap {a.Phase} at sim tick {_simTicks}"));
                MapLoaderR3EventHooks.OnLoadSave.Observable.Subscribe(a => Note($"Event: OnLoadSave {a.Phase} (editor map {a.LoadingEditorMap})"));
                SubscribeCostEvents();
                SubscribeUnitEvents();
                SelfTestDriver.Run(Tick);
            }
            catch (Exception ex)
            {
                _failures++;
                Note("FAIL could not start the self-test: " + ex);
                Finish();
            }
        }

        private static string SeVersion()
        {
            try { return Chainloader.PluginInfos.TryGetValue(SHCDESE.BepInEx.Bootstrap.Plugin.PLUGIN_GUID, out var se) ? se.Metadata.Version.ToString() : "?"; }
            catch { return "?"; }
        }

        // ===================================================
        // Reporting
        // ===================================================

        private void Note(string text)
        {
            SelfTestPlugin.Log.LogInfo("[SelfTest] " + text);
            lock (_details) _details.AppendLine(text);
        }

        private void Check(string name, bool ok, string detail)
        {
            if (ok) _passes++; else _failures++;
            Note($"{(ok ? "PASS" : "FAIL")} {name}: {detail}");
        }

        private void Skip(string name, string reason)
        {
            _skips++;
            Note($"SKIP {name}: {reason}");
        }

        private void WriteResult(bool provisional)
        {
            string head = provisional ? "FAIL" : (_failures == 0 ? "PASS" : "FAIL");
            string text;
            lock (_details) text = _details.ToString();
            if (provisional) text += "FAIL the run did not finish (the game stopped, hung or crashed before the end)" + Environment.NewLine;
            try { File.WriteAllText(_result, head + Environment.NewLine + text); }
            catch (Exception ex) { SelfTestPlugin.Log.LogError("[SelfTest] could not write the result: " + ex.Message); }
        }

        private void Finish()
        {
            if (_done) return;
            _done = true;
            _stage = Stage.Done;
            Note($"END {(_failures == 0 ? "PASS" : "FAIL")} ({_passes} PASS, {_failures} FAIL, {_skips} SKIP)");
            lock (_sync) Note("Month changes seen: " + string.Join("; ", _monthChanges));
            WriteResult(provisional: false);
            Application.Quit();
        }

        // ===================================================
        // Driver
        // ===================================================

        private void Tick()
        {
            if (_done) return;
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now < _next) return;
                _next = now + 0.25f;
                if (now > _hardDeadline) throw new TimeoutException("the whole run took longer than 3000 s");
                if (now > _deadline) throw new TimeoutException("timed out at stage " + _stage);

                var vm = global::CrusaderDE.MainViewModel.Instance;
                switch (_stage)
                {
                    case Stage.MainMenu:
                        if (vm == null || !global::CrusaderDE.MainViewModel.viewModelLoaded || vm.HUDmain == null || vm.IngameUI == null ||
                            global::Director.instance == null || global::EditorDirector.instance == null || global::GameMap.instance == null) return;
                        if (global::Director.instance.SimRunning) throw new InvalidOperationException("a map is already running");
                        if (vm.Intro_Sequence != null) vm.Intro_Sequence.ForceStopVideo();
                        Note("Main menu reached");
                        global::Director.instance.SetWaitCursor();
                        vm.InitNewScene(global::Enums.SceneIDS.MapEditor);
                        global::EditorDirector.instance.createNewMap(160, global::Enums.GameModes.BUILD, false, false);
                        Note("Created a disposable editor map (not saved), the starting point of the Tweaker's proven skirmish start");
                        Advance(Stage.EditorMap, 120);
                        _next = now + 2;
                        return;

                    case Stage.EditorMap:
                        if (!vm.IsMapEditorMode || !global::Director.instance.SimRunning) return;
                        Advance(Stage.StartSkirmish, 240);
                        return;

                    case Stage.StartSkirmish:
                    case Stage.Restart:
                        StartSkirmish(_stage == Stage.Restart);   // outside the lock: the game swaps simulation threads
                        return;

                    case Stage.Save:
                        SaveGame();   // outside the lock: SaveSaveGame waits for the simulation's safe point
                        return;

                    case Stage.Load:
                        LoadGame();   // outside the lock: loading stops and restarts the simulation
                        return;
                }

                bool running = SkirmishRunning(vm);
                if (SimStalled(now)) return;   // also when the game has stopped its simulation (game over, a screen)
                if (!running) return;
                lock (_engineLock)
                {
                    switch (_stage)
                    {
                        case Stage.WaitSkirmish: if (MissionStarted(now)) { BeginCosts(); Advance(Stage.Costs, 300); } return;
                        case Stage.Costs: if (CostsTick()) Advance(Stage.WaitBill1, 1200); return;
                        case Stage.WaitBill1: if (Bill1Tick()) Advance(Stage.Joiners, 60); return;
                        case Stage.Joiners: if (JoinersSetup()) Advance(Stage.WaitBill2, 1200); return;
                        case Stage.WaitBill2: if (Bill2Tick()) Advance(Stage.Save, 120); return;
                        case Stage.WaitLoaded: if (LoadedTick()) Advance(Stage.WaitBill3, 1200); return;
                        case Stage.WaitBill3: if (Bill3Tick()) Advance(Stage.Restart, 240); return;
                        case Stage.WaitRestart: if (RestartStarted()) Advance(Stage.WatchRestart, 300); return;
                        case Stage.WatchRestart: if (WatchRestartTick()) { CheckApiSharedAdapter(); Finish(); } return;
                    }
                }
            }
            catch (Exception ex)
            {
                _failures++;
                Note($"FAIL exception at stage {_stage}: {ex}");
                Note("progress: " + Progress());
                Finish();
            }
        }

        private void Advance(Stage stage, float seconds)
        {
            _stage = stage;
            _deadline = Time.realtimeSinceStartup + seconds;
            _watchTick = _simTicks; _watchTime = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// The skirmish is running. Closes the briefing (it pauses a single-player game), the in-game menu
        /// and a pause the hidden game can open by itself (Tweaker: KeepSimRunning, seen 2026-10-08).
        /// </summary>
        private bool SkirmishRunning(global::CrusaderDE.MainViewModel vm)
        {
            var director = global::Director.instance;
            if (vm == null || director == null) return false;
            bool briefing = vm.Show_HUD_Briefing, menu = vm.Show_HUD_IngameMenu, paused = director.Paused;
            if (briefing) vm.ButtonBriefingResume(null);
            if (menu) vm.Show_HUD_IngameMenu = false;
            if (paused) director.SetPausedState(state: false);
            if ((menu || (paused && !briefing)) && _resumeNotes++ < 10)
                Note($"The game had stopped its simulation (in-game menu {menu}, paused {paused}) at sim tick {_simTicks}, stage {_stage}; resumed");
            return director.SimRunning && !vm.IsMapEditorMode;   // a loaded skirmish save included
        }

        private int _resumeNotes;
        private int _watchTick;
        private float _watchTime, _lastProgress;

        /// <summary>Fails when the simulation has not advanced for 90 s; notes progress every 60 s.</summary>
        private bool SimStalled(float now)
        {
            int tick = _simTicks;
            if (tick != _watchTick) { _watchTick = tick; _watchTime = now; }
            if (now - _lastProgress >= 60f) { _lastProgress = now; Note("progress: " + Progress()); }
            if (now - _watchTime < 90f) return false;
            Check("Simulation keeps running", false, $"no simulation tick for 90 s at stage {_stage}; {Progress()}");
            Finish();
            return true;
        }

        private string Progress()
        {
            string date = "?", state = "?";
            try { date = $"{GameTimeManagerAPI.Instance.GetCurrentYear()}-{GameTimeManagerAPI.Instance.GetCurrentMonth()}-{GameTimeManagerAPI.Instance.GetCurrentDay()} (absMonth {AbsMonth()})"; } catch { }
            try
            {
                var d = global::Director.instance;
                var vm = global::CrusaderDE.MainViewModel.Instance;
                state = $"sim running {d?.SimRunning}, paused {d?.Paused}, game tick {d?.getSimTickCount()}, editor {vm?.IsMapEditorMode}, screens {OpenScreens()}";
            }
            catch (Exception ex) { state = "state unreadable: " + ex.Message; }
            return $"stage {_stage}, sim ticks seen {_simTicks}, date {date}, bills {BillCount()}; {state}";
        }

        /// <summary>The MainViewModel "Show_*" flags that are true (which screen is open), as in the Tweaker's self-test.</summary>
        private static string OpenScreens()
        {
            var vm = global::CrusaderDE.MainViewModel.Instance;
            if (vm == null) return "no view model";
            var shown = vm.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(pr => pr.PropertyType == typeof(bool) && pr.Name.StartsWith("Show_") && pr.GetIndexParameters().Length == 0)
                .Where(pr => { try { return (bool)pr.GetValue(vm); } catch { return false; } })
                .Select(pr => pr.Name).ToList();
            return shown.Count > 0 ? string.Join(", ", shown) : "none";
        }

        // ===================================================
        // Simulation-thread hooks
        // ===================================================

        private void OnSimTick(int tick)
        {
            _simTicks++;
            try { SettleJoiners(); }
            catch (Exception ex) { if (_settleErrors++ < 3) Note("Join tracking error: " + ex.Message); }
        }

        private int _settleErrors;

        // Who stops the game's simulation thread (the Tweaker's WatchSimStops, read only): game over, leaving the map.
        private delegate void DirectorAction(global::Director self);
        private static MonoMod.RuntimeDetour.Hook _stopHook;
        private int _simStops;

        private void WatchSimStops()
        {
            try
            {
                var target = typeof(global::Director).GetMethod("stopSimThread", BindingFlags.Instance | BindingFlags.Public);
                if (target != null) _stopHook = new MonoMod.RuntimeDetour.Hook(target, (Action<DirectorAction, global::Director>)StopSimDetour);
            }
            catch (Exception ex) { Note("Simulation stop watch not installed: " + ex.Message); }
        }

        private static void StopSimDetour(DirectorAction orig, global::Director self)
        {
            var t = _test;
            if (t != null && !t._done && self != null && self.SimRunning && t._simStops++ < 6)
                t.Note($"The game stops its simulation thread at game tick {self.getSimTickCount()}, stage {t._stage}; screens shown: {OpenScreens()}; called from: " +
                       new System.Diagnostics.StackTrace(1, false).ToString().Replace(Environment.NewLine, " | "));
            orig(self);
        }

        private void OnMonthChanged(uint month)
        {
            uint abs = AbsMonth();
            if (abs == 0) return;
            lock (_sync)
                if (_monthChanges.Count < 40) _monthChanges.Add($"absMonth {abs} at sim tick {_simTicks}");
        }

        internal static uint AbsMonth()
        {
            uint year = GameTimeManagerAPI.Instance.GetCurrentYear();
            uint month = GameTimeManagerAPI.Instance.GetCurrentMonth();
            return year == 0 && month == 0 ? 0u : year * 12 + month;
        }

        // ===================================================
        // Skirmish start (Tweaker's Tests/HeadlessSelfTest.Economy.cs StartRealSkirmish, read only)
        // ===================================================

        private int _missions, _startAttempts;
        private bool _restarting;

        private void StartSkirmish(bool restart)
        {
            var maps = global::MapFileManager.Instance;
            if (maps == null || !maps.fileListLoaded) return;   // wait for the map list
            var headers = maps.GetMultiplayerMaps(0, true, 2, true, false, false);
            if (headers == null || headers.Count == 0) throw new InvalidOperationException("no built-in multiplayer map found");
            global::FileHeader map = headers[0];

            _missionStartLogIndex = HandicapLog.Count;   // before stopGameSim: the old mission's unload lines belong to this start
            global::EditorDirector.instance.stopGameSim();
            var setup = global::EngineInterface.initMultiplayerGame(skirmishGame: true);
            setup.starting_goods_level = 1;   // Normal
            setup.starting_gamespeed = global::ConfigSettings.Settings_GameSpeed;
            var info = new global::CrusaderDE.HUD_IngameMenu.RestartSkirmishMapInfo
            {
                selectedHeader = map,
                MPsetupData = setup,
                customisedExtremeTrail = false,
            };
            for (int i = 0; i < 8; i++)
            {
                info.lordTypes.Add(i == 0 ? -1 : i == 1 ? 1 : -9999);   // human, AI lord, empty
                info.teams.Add(0);
                info.colours.Add(i + 1);
            }
            _missions++;
            _restarting = restart;
            Note($"{(restart ? "Second mission: starting the same skirmish again" : "Starting a custom skirmish")} on {map.display_filename} " +
                 $"({map.maxPlayers} players), player 1 human, player 2 AI, start option Normal, game speed {setup.starting_gamespeed}");
            global::CrusaderDE.MainViewModel.Instance.FRONTMultiplayer.RestartSkirmishGame(info);
            Advance(restart ? Stage.WaitRestart : Stage.WaitSkirmish, 300);
        }

        private int _missionStartLogIndex;
        private volatile int _startMapTick;

        private void OnStartMap(MapStartEventArgs args)
        {
            Note($"Event: OnStartMap {args.Phase} at sim tick {_simTicks}");
            if (args.Phase == EventHookPhase.Post) _startMapTick = _simTicks;
            if (args.Phase == EventHookPhase.Pre && _restarting)
            {
                // Runs after the Handicap's own OnStartMap Pre handlers (subscribed earlier): its restore is done.
                try { CaptureRestartTable(); }
                catch (Exception ex) { Note("Could not read the cost table at the second mission's start: " + ex.Message); }
            }
        }

        // ===================================================
        // Handicap internals (reflection: no compile-time reference to the DLL under test)
        // ===================================================

        private Type HandicapType(string name) =>
            _handicap?.GetType("CrusaderDEHandicap." + name) ?? throw new InvalidOperationException("Handicap type " + name + " not found");

        private bool WritesAllowed()
        {
            var p = HandicapType("Systems.MultiplayerGuard").GetProperty("WritesAllowed", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return p != null && (bool)p.GetValue(null);
        }

        private static int LocalPlayer() => GamePlayerManagerAPI.Instance.GetLocalPlayerId();

        private static string Pos(int x, int y) => x + "," + y;
    }
}
