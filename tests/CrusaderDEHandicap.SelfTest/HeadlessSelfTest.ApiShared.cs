// tests/CrusaderDEHandicap.SelfTest/HeadlessSelfTest.ApiShared.cs
//
// PURPOSE: Checks of the optional APIShared mission lifecycle adapter (Handicap 1.3.10+,
//   Systems/ApiSharedLifecycleAdapter.cs), run once at the end of a complete self-test.
//   scripts/test_headless.ps1 -ApiSharedLifecycle (the runner's -HandicapApiSharedLifecycle) writes UseApiSharedLifecycle = true for the run;
//   without it the switch is off (the default every user has).
//   - Switch off: the adapter says so and no build came from APIShared.
//   - Switch on, APIShared not loaded: the adapter says so and no build came from APIShared.
//   - Switch on, APIShared loaded: the observer registered; every APIShared start of the run's
//     missions (the skirmish, the loaded save, the second mission) built the mission state once
//     ("APIShared start"); no APIShared warning or error and no multiplayer verdict in this
//     single-player run. Every other check of the run (exact bills and prices, the save load, the
//     restore at the second mission) ran with those extra builds, so it shows they change nothing.
//
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx.Bootstrap;

namespace CrusaderDEHandicap.SelfTest
{
    internal sealed partial class HeadlessSelfTest
    {
        private bool HasApiSharedAdapter => _version >= new Version(1, 3, 10);

        private void CheckApiSharedAdapter()
        {
            const string name = "APIShared lifecycle adapter";
            if (!HasApiSharedAdapter) { Skip(name, $"Handicap {_version} has no APIShared adapter (added in 1.3.10)"); return; }

            bool on = AdapterSwitchOn();
            string apiShared = Chainloader.PluginInfos.TryGetValue("APIShared_Serp", out var info) ? info.Metadata.Version.ToString() : null;
            // Logged in the Handicap's start, before this plugin's log listener existed: read from disk as well.
            string init = HandicapLog.Last("[APIShared] Lifecycle adapter") ?? HandicapLog.LastOnDisk("[APIShared] Lifecycle adapter");
            var starts = HandicapLog.Find("[APIShared] Mission start (");
            var builds = HandicapLog.Find("[Mission] Building mission state (APIShared start");
            var problems = HandicapLog.Find("[APIShared]").Where(l => l.StartsWith("[Error]") || l.StartsWith("[Warning]")).ToList();
            problems.AddRange(HandicapLog.Find("reports a real multiplayer game"));
            Note($"APIShared {apiShared ?? "not loaded"}; UseApiSharedLifecycle {(on ? "true" : "false")}; adapter: {init ?? "no line"}");

            if (!on)
            {
                Check(name + " off: only the Script Extender events build the mission state",
                    init != null && init.Contains("Lifecycle adapter off") && starts.Count == 0 && builds.Count == 0,
                    $"log: {init ?? "no adapter line"}; {starts.Count} APIShared start lines, {builds.Count} APIShared builds");
                return;
            }
            if (apiShared == null)
            {
                Check(name + " on without APIShared: nothing from APIShared",
                    init != null && init.Contains("not installed") && starts.Count == 0 && builds.Count == 0,
                    $"log: {init ?? "no adapter line"}; {starts.Count} APIShared start lines, {builds.Count} APIShared builds");
                return;
            }

            Check(name + " registered with APIShared's mission lifecycle", init != null && init.Contains("Lifecycle adapter on: APIShared"),
                $"APIShared {apiShared}; log: {init ?? "no adapter line"}");

            int newGames = starts.Count(l => l.Contains(", NewGame") && l.Contains("building the mission state"));
            int loads = starts.Count(l => l.Contains(", LoadedSave") && l.Contains("building the mission state"));
            Check(name + ": the skirmish, the loaded save and the second mission each built the mission state from APIShared",
                newGames >= 2 && loads >= 1 && builds.Count == newGames + loads,
                $"{newGames} new-game and {loads} save-load starts that build, {builds.Count} 'APIShared start' builds; starts: {string.Join(" | ", starts)}");

            Check(name + ": no APIShared warning or error and no multiplayer verdict in single player",
                problems.Count == 0 && !starts.Any(l => l.Contains("real multiplayer True")),
                problems.Count == 0 ? $"{starts.Count} start lines, none with 'real multiplayer True'" : string.Join(" | ", problems));

            // Informative: whether APIShared's start came after the Script Extender decision (systems active) or before it.
            Note("APIShared start builds: " + string.Join(" | ", builds));
        }

        /// <summary>The run's Settings.cfg, as the runner wrote it.</summary>
        private static bool AdapterSwitchOn()
        {
            try
            {
                string cfg = Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "CrusaderDEHandicap"), "CrusaderDEHandicap_Settings.cfg");
                return File.Exists(cfg) && Regex.IsMatch(File.ReadAllText(cfg), @"(?m)^\s*UseApiSharedLifecycle\s*=\s*true\s*$");
            }
            catch { return false; }
        }
    }
}
