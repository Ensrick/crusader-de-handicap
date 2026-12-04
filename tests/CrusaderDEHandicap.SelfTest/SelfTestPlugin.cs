// tests/CrusaderDEHandicap.SelfTest/SelfTestPlugin.cs
//
// PURPOSE: Entry point of the TEST-ONLY plugin that drives the windowless in-game self-test of
//          Crusader DE Handicap (HeadlessSelfTest*.cs). Never shipped: the shcde-byzantine-mod self-test
//          runner (scenario H1, started by scripts/test_headless.ps1) installs it for one run and moves it to
//          BepInEx\plugins_archive afterwards.
//
// ACTIVATION: only when the game was started with "-batchmode ... -hc-selftest <result file>".
//   Any other launch: Awake returns at once and nothing is hooked. Started with the flag but not
//   in batch mode (a window could exist): the plugin quits the game at once, before any map.
//
// ORDER: BepInDependency on the Handicap, so BepInEx runs this Awake after the Handicap's. The
//   Script Extender runs a LibraryLoaded handler at once when it is added after the library has
//   loaded (seen 2026-10-12: the Handicap's config warnings come before this Awake), so lines from
//   the Handicap's start are read from LogOutput.log on disk (HandicapLog.LastOnDisk).
//
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;

namespace CrusaderDEHandicap.SelfTest
{
    [BepInPlugin("CrusaderDEHandicap.SelfTest", "Crusader DE Handicap self-test", "1.0.0")]
    [BepInDependency("CrusaderDEHandicap")]
    public class SelfTestPlugin : BaseUnityPlugin
    {
        internal const string Flag = "-hc-selftest";
        internal static ManualLogSource Log;

        private void Awake()
        {
            Log = Logger;
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, Flag);
            if (index < 0) return;   // a normal launch: do nothing at all

            if (!Application.isBatchMode || index + 1 >= args.Length)
            {
                Logger.LogError($"[SelfTest] {Flag} needs -batchmode and a result path; quitting the game now.");
                Application.Quit();
                return;
            }

            HandicapLog.Install();
            string result = args[index + 1];
            SHCDESE.API.LowLevel.CrusaderLibrary.Instance.LibraryLoaded += _ => HeadlessSelfTest.Start(result);
            Logger.LogInfo("[SelfTest] Armed: waiting for the Script Extender.");
        }
    }

    /// <summary>Captures the Handicap's own log lines (BepInEx source "Crusader DE Handicap") for the checks.</summary>
    internal sealed class HandicapLog : ILogListener
    {
        internal const string Source = "Crusader DE Handicap";
        private static readonly object _sync = new object();
        private static readonly List<string> _lines = new List<string>(4096);
        private static HandicapLog _instance;

        internal static void Install()
        {
            if (_instance != null) return;
            _instance = new HandicapLog();
            BepInEx.Logging.Logger.Listeners.Add(_instance);
        }

        public void LogEvent(object sender, LogEventArgs eventArgs)
        {
            if (eventArgs?.Source == null || eventArgs.Source.SourceName != Source) return;
            string line = $"[{eventArgs.Level}] {eventArgs.Data}";
            lock (_sync) _lines.Add(line);
        }

        public void Dispose() { }

        internal static int Count { get { lock (_sync) return _lines.Count; } }

        /// <summary>Lines from index <paramref name="from"/> on that contain <paramref name="text"/>.</summary>
        internal static List<string> Find(string text, int from = 0)
        {
            var found = new List<string>();
            lock (_sync)
                for (int i = Math.Max(0, from); i < _lines.Count; i++)
                    if (_lines[i].IndexOf(text, StringComparison.Ordinal) >= 0) found.Add(_lines[i]);
            return found;
        }

        internal static string Last(string text, int from = 0)
        {
            List<string> f = Find(text, from);
            return f.Count > 0 ? f[f.Count - 1] : null;
        }

        /// <summary>
        /// The last line of BepInEx\LogOutput.log (read from disk, shared) that contains <paramref name="text"/>.
        /// For lines logged before this listener existed: the Handicap reads its configs in its LibraryLoaded
        /// handler, which the Script Extender runs at once inside the Handicap's Awake (seen 2026-10-12).
        /// </summary>
        internal static string LastOnDisk(string text)
        {
            try
            {
                string path = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");
                using (var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete))
                using (var reader = new System.IO.StreamReader(stream))
                {
                    string line, last = null;
                    while ((line = reader.ReadLine()) != null)
                        if (line.IndexOf(text, StringComparison.Ordinal) >= 0) last = line;
                    return last;
                }
            }
            catch (Exception ex) { return "(LogOutput.log not readable: " + ex.Message + ")"; }
        }
    }

    /// <summary>Per-frame driver on a hidden object that survives scene loads.</summary>
    internal sealed class SelfTestDriver : MonoBehaviour
    {
        private static Action _tick;

        internal static void Run(Action tick)
        {
            _tick = tick;
            var host = new GameObject("CrusaderDEHandicap.SelfTest") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<SelfTestDriver>();
        }

        private void Update() => _tick?.Invoke();
    }
}
