// Config/UpkeepConfig.cs
//
// PURPOSE: Manages army upkeep configuration loaded from TOML.
//   Each upkeep unit type has three values:
//     UpkeepPerMonth     — flat gold cost per unit instance per billing tick. 0 = no fee.
//     MonthsBeforeUpkeep — grace period in months from when the unit was registered.
//     UpkeepPeriodMonths — billing interval: 1 = every month, 3 = every 3 months.
//
// Upkeep is a fee this mod ADDS — the game has no upkeep stat — so 0 = "no fee" is the
// unambiguous no-op default (there is no game value to inherit). For reference, each unit
// shows a "# Recruit cost:" comment pulled from live game data.
//
// LIVE GAME-DATA COMMENTS:
//   The "# Recruit cost:" line under each unit is refreshed from live game data every time
//   a map loads (see RefreshFromGame, driven by ConfigRefreshSystem). Game APIs MUST NOT be
//   called during Initialize() (LibraryLoaded time) — that causes a native ACCESS_VIOLATION
//   because no game session exists yet. All cost reads are deferred to a mission-state build (map start or save load).
//
// READING THE TOML (since 1.3.4, FWP-F-06): entry by entry (Core/TomlEntries.cs). A broken entry
//   keeps all its previous values, a broken value keeps its own previous value (the defaults at
//   launch), and each is logged once with the file, line and entry; every other entry and value is
//   used. A file that had ANY problem (syntax error, value that is not a whole number, unknown
//   entry or setting, entry twice, file unreadable) is never rewritten, so the user's text stays
//   as it is until they fix it. Up to 1.3.3 one error made the next map start overwrite the whole
//   file with defaults.
//
// AI AGENT NOTES:
// - Get* methods return safe defaults (0 for costs, 1 for period) for unknown unit types.
// - User-set values are always preserved across refreshes; only the comment line and file
//   header are regenerated. The file is rewritten only when its content changes and it read
//   without any problem.
// - _values is replaced as a whole by each read, never changed in place: the Get* methods run from
//   the monthly billing pass on the simulation thread while a build may read the file.
//
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using SHCDESE.Interop;
using CrusaderDEHandicap.Core;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Config
{
    /// <summary>
    /// Stores per-unit upkeep configuration loaded from the Upkeep TOML.
    /// Reloaded from disk on each map start so edits take effect without a full restart.
    /// </summary>
    internal static class UpkeepConfig
    {
        /// <summary>The three upkeep values of one unit type.</summary>
        private struct UnitUpkeep
        {
            internal int PerMonth; // UpkeepPerMonth, >= 0
            internal int Grace;    // MonthsBeforeUpkeep, >= 0
            internal int Period;   // UpkeepPeriodMonths, >= 1
        }

        private static readonly UnitUpkeep Defaults = new UnitUpkeep { PerMonth = 0, Grace = 0, Period = 1 };

        // Values per unit type from the TOML. Replaced as a whole by each read (see AI AGENT NOTES).
        private static volatile Dictionary<eChimps, UnitUpkeep> _values = new Dictionary<eChimps, UnitUpkeep>();

        // Upkeep unit names as written in the TOML (eChimps names).
        private static readonly Dictionary<string, eChimps> _byName = new Dictionary<string, eChimps>(StringComparer.Ordinal);

        private static readonly TomlProblems _problems = new TomlProblems();

        private static string _tomlPath;

        // Section layout for the generated file. Order is preserved on every rewrite.
        private static readonly (string label, eChimps[] units)[] _sections =
            new (string, eChimps[])[]
        {
            ("Crusader (Barracks)", new[]
            {
                eChimps.CHIMP_TYPE_ARCHER, eChimps.CHIMP_TYPE_SPEARMAN, eChimps.CHIMP_TYPE_PIKEMAN,
                eChimps.CHIMP_TYPE_MACEMAN, eChimps.CHIMP_TYPE_XBOWMAN, eChimps.CHIMP_TYPE_SWORDSMAN,
                eChimps.CHIMP_TYPE_KNIGHT,
            }),
            ("Arab Mercenaries (Arab Slave excluded)", new[]
            {
                eChimps.CHIMP_TYPE_ARAB_BOW, eChimps.CHIMP_TYPE_ARAB_SLINGER, eChimps.CHIMP_TYPE_ARAB_ASSASIN,
                eChimps.CHIMP_TYPE_ARAB_HORSEMAN, eChimps.CHIMP_TYPE_ARAB_SWORDSMAN, eChimps.CHIMP_TYPE_ARAB_GRENADIER,
            }),
            ("Bedouin Mercenaries", new[]
            {
                eChimps.CHIMP_TYPE_BEDOUIN_SKIRMISHER, eChimps.CHIMP_TYPE_BEDOUIN_SAPPER,
                eChimps.CHIMP_TYPE_BEDOUIN_CAMEL_LANCER, eChimps.CHIMP_TYPE_BEDOUIN_HEAVY_CAMEL,
                eChimps.CHIMP_TYPE_BEDOUIN_DEMOLISHER, eChimps.CHIMP_TYPE_BEDOUIN_EUNUCH,
                eChimps.CHIMP_TYPE_BEDOUIN_HEALER, eChimps.CHIMP_TYPE_BEDOUIN_AMBUSHER,
            }),
            ("Support (Engineer's Guild)", new[]
            {
                eChimps.CHIMP_TYPE_ENGINEER, eChimps.CHIMP_TYPE_LADDERMAN, eChimps.CHIMP_TYPE_TUNNELER,
            }),
            ("Religious", new[]
            {
                eChimps.CHIMP_TYPE_MONK,
            }),
            ("Siege Equipment", new[]
            {
                eChimps.CHIMP_TYPE_CATAPULT, eChimps.CHIMP_TYPE_TREBUCHET, eChimps.CHIMP_TYPE_MANGONEL,
                eChimps.CHIMP_TYPE_BATTERING_RAM, eChimps.CHIMP_TYPE_SIEGE_TOWER,
                eChimps.CHIMP_TYPE_PORTABLE_SHIELD, eChimps.CHIMP_TYPE_BALLISTA, eChimps.CHIMP_TYPE_ARAB_BALLISTA,
            }),
        };

        /// <summary>Gold drained per billing tick for this unit type. 0 = no fee.</summary>
        internal static int GetUpkeepPerMonth(eChimps unit) =>
            _values.TryGetValue(unit, out UnitUpkeep v) ? v.PerMonth : 0;

        /// <summary>Months of grace before the unit is first billed.</summary>
        internal static int GetMonthsBeforeUpkeep(eChimps unit) =>
            _values.TryGetValue(unit, out UnitUpkeep v) ? v.Grace : 0;

        /// <summary>
        /// Billing interval in months. 1 = charge every month; 3 = charge every 3 months.
        /// Returns 1 (every month) for unknown unit types.
        /// </summary>
        internal static int GetUpkeepPeriodMonths(eChimps unit) =>
            _values.TryGetValue(unit, out UnitUpkeep v) ? Math.Max(1, v.Period) : 1;

        /// <summary>
        /// Loads upkeep config from the TOML file, or generates a skeleton on first launch.
        /// No game APIs are touched here (LibraryLoaded time is unsafe for them).
        /// </summary>
        internal static void Initialize(string tomlPath)
        {
            _tomlPath = tomlPath;
            foreach (eChimps u in UpkeepUnits.All)
                _byName[u.ToString()] = u;

            if (!File.Exists(tomlPath))
            {
                var defaults = new Dictionary<eChimps, UnitUpkeep>();
                foreach (eChimps u in UpkeepUnits.All)
                    defaults[u] = Defaults;
                _values = defaults;
                WriteIfChanged(tomlPath, BuildToml(null));
                Plugin.Logger.LogInfo($"[UpkeepConfig] Generated default TOML at {tomlPath}");
            }
            else
            {
                bool clean = LoadValuesFromFile(tomlPath);
                Plugin.Logger.LogInfo($"[UpkeepConfig] Loaded upkeep for {_values.Count} unit types" +
                                      (clean ? "." : $" ({_problems.Count} problems, see the warnings above; the file is not rewritten)."));
            }
        }

        // --- Live refresh (called from ConfigRefreshSystem at each mission-state build) ---

        /// <summary>
        /// Re-reads user values from disk (preserving any edits), then rewrites the TOML with
        /// fresh "# Recruit cost:" comments from live game data. Writes only if the content
        /// changed, and never when the file had a problem (it stays as the user wrote it).
        /// MUST be called when game APIs are safe (a mission-state build).
        /// </summary>
        internal static void RefreshFromGame(Func<eChimps, int> recruitGoldProvider)
        {
            if (_tomlPath == null) return;
            try
            {
                if (File.Exists(_tomlPath) && !LoadValuesFromFile(_tomlPath)) // pick up any user edits since launch
                    return; // a file with a problem is never rewritten
                WriteIfChanged(_tomlPath, BuildToml(recruitGoldProvider));
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] RefreshFromGame error: {ex.Message}");
            }
        }

        // --- TOML load / build ---

        /// <summary>
        /// Reads the upkeep values entry by entry (Core/TomlEntries.cs) and replaces _values. A
        /// broken entry keeps all its previous values, a broken value keeps its own; an entry or value
        /// missing from the file means its default, as before. Each problem is logged once.
        /// </summary>
        /// <returns>True when the file had no problem at all (only then may it be rewritten).</returns>
        private static bool LoadValuesFromFile(string path)
        {
            string file = Path.GetFileName(path);
            Dictionary<eChimps, UnitUpkeep> previous = _values;
            _problems.Begin();

            string text = null;
            try { text = File.ReadAllText(path); }
            catch (Exception ex)
            {
                _problems.Add($"{file}: could not be read ({ex.Message}); keeping the values read before.");
            }

            if (text != null)
            {
                var next = new Dictionary<eChimps, UnitUpkeep>(previous.Count + 1);
                var seen = new HashSet<eChimps>();

                foreach (TomlEntry entry in TomlEntries.Read(text))
                {
                    eChimps unit;
                    if (entry.Model == null)
                    {
                        if (entry.Name != null && _byName.TryGetValue(entry.Name, out unit) && seen.Add(unit))
                        {
                            UnitUpkeep keep = Previous(previous, unit);
                            next[unit] = keep;
                            _problems.Add($"{file} line {entry.Line}, [{entry.Name}]: cannot be read ({entry.Error}); keeping UpkeepPerMonth = {keep.PerMonth}, MonthsBeforeUpkeep = {keep.Grace}, UpkeepPeriodMonths = {keep.Period}.");
                        }
                        else
                        {
                            string where = entry.Name == null ? "before the first entry" : "[" + entry.Name + "]";
                            _problems.Add($"{file} line {entry.Line}, {where}: cannot be read ({entry.Error}).");
                        }
                        continue;
                    }

                    foreach (KeyValuePair<string, object> kv in entry.Model)
                    {
                        var table = kv.Value as TomlTable;
                        if (table == null)
                        {
                            _problems.Add($"{file} line {entry.Line}: '{kv.Key}' is outside any [unit] entry; not used.");
                            continue;
                        }
                        if (!_byName.TryGetValue(kv.Key, out unit))
                        {
                            _problems.Add($"{file} line {entry.Line}: [{kv.Key}] is not an upkeep unit; not used.");
                            continue;
                        }
                        if (!seen.Add(unit))
                        {
                            _problems.Add($"{file} line {entry.Line}: [{kv.Key}] appears a second time; only the first one is used.");
                            continue;
                        }

                        UnitUpkeep before = Previous(previous, unit);
                        UnitUpkeep value = Defaults; // a setting not in the entry: its default, as before
                        foreach (KeyValuePair<string, object> field in table)
                        {
                            int v;
                            bool ok = TomlEntries.TryGetInt(field.Value, out v);
                            switch (field.Key)
                            {
                                case "UpkeepPerMonth":
                                    value.PerMonth = ok ? Math.Max(0, v) : before.PerMonth;
                                    break;
                                case "MonthsBeforeUpkeep":
                                    value.Grace = ok ? Math.Max(0, v) : before.Grace;
                                    break;
                                case "UpkeepPeriodMonths":
                                    value.Period = ok ? Math.Max(1, v) : before.Period;
                                    break;
                                default:
                                    _problems.Add($"{file} line {entry.Line}, [{kv.Key}]: unknown setting '{field.Key}'; not used.");
                                    continue;
                            }
                            if (!ok)
                                _problems.Add($"{file} line {entry.Line}, [{kv.Key}] {field.Key}: {TomlEntries.Show(field.Value)} is not a whole number; keeping {Pick(before, field.Key)}.");
                        }
                        next[unit] = value;
                    }
                }

                foreach (eChimps u in UpkeepUnits.All)
                    if (!seen.Contains(u)) next[u] = Defaults; // entry not in the file: defaults, as before
                _values = next;
            }

            if (_problems.End(msg => Plugin.Logger.LogWarning("[UpkeepConfig] " + msg)) > 0)
                Plugin.Logger.LogWarning(
                    $"[UpkeepConfig] {file} is left as it is (not rewritten, comment lines not refreshed) until the problems above are fixed. All other entries are used.");
            return _problems.Count == 0;
        }

        private static UnitUpkeep Previous(Dictionary<eChimps, UnitUpkeep> previous, eChimps unit) =>
            previous.TryGetValue(unit, out UnitUpkeep v) ? v : Defaults;

        private static int Pick(UnitUpkeep u, string key) =>
            key == "UpkeepPerMonth" ? u.PerMonth : key == "MonthsBeforeUpkeep" ? u.Grace : u.Period;

        /// <summary>
        /// Builds the full TOML text from current in-memory values plus per-unit
        /// game-data comments. If <paramref name="recruitGoldProvider"/> is null (first launch,
        /// before any map), a placeholder comment is emitted instead.
        /// </summary>
        private static string BuildToml(Func<eChimps, int> recruitGoldProvider)
        {
            Dictionary<eChimps, UnitUpkeep> values = _values;
            var sb = new StringBuilder();
            sb.AppendLine("# CrusaderDEHandicap — Army Upkeep");
            sb.AppendLine("#");
            sb.AppendLine("# UpkeepPerMonth     Flat gold cost per unit per billing tick. 0 = no fee (default).");
            sb.AppendLine("# MonthsBeforeUpkeep Grace period in months from when the unit was registered.");
            sb.AppendLine("#                    Units that exist when a map starts are registered then;");
            sb.AppendLine("#                    recruits are registered when their recruitment finishes.");
            sb.AppendLine("#                    0 = charged from the first billing tick after registration.");
            sb.AppendLine("# UpkeepPeriodMonths How many months between billing ticks.");
            sb.AppendLine("#                    1 = charge every month. 3 = charge every 3 months.");
            sb.AppendLine("#                    Minimum effective value is 1.");
            sb.AppendLine("#");
            sb.AppendLine("# The '# Recruit cost:' line under each unit is the game's current gold price to");
            sb.AppendLine("# recruit it, refreshed live every time a map loads (a reference for tuning upkeep).");
            sb.AppendLine("# Editing those comment lines has no effect — they are overwritten. Your values are preserved.");
            sb.AppendLine("# A file with a mistake in it is left exactly as it is (not rewritten); the");
            sb.AppendLine("# BepInEx log names the file, line and entry. Every other entry is still used.");
            sb.AppendLine("#");
            sb.AppendLine("# Arab Slaves and non-combat units are excluded and will never be charged.");
            sb.AppendLine();

            foreach (var (label, units) in _sections)
            {
                sb.AppendLine($"## {label}");
                foreach (eChimps unit in units)
                {
                    sb.AppendLine($"[{unit}]");
                    sb.AppendLine(RecruitComment(unit, recruitGoldProvider));
                    UnitUpkeep u = values.TryGetValue(unit, out UnitUpkeep found) ? found : Defaults;
                    sb.AppendLine($"UpkeepPerMonth     = {u.PerMonth}");
                    sb.AppendLine($"MonthsBeforeUpkeep = {u.Grace}");
                    sb.AppendLine($"UpkeepPeriodMonths = {Math.Max(1, u.Period)}");
                    sb.AppendLine();
                }
            }

            return sb.ToString();
        }

        private static string RecruitComment(eChimps unit, Func<eChimps, int> recruitGoldProvider)
        {
            if (recruitGoldProvider == null)
                return "# Recruit cost: (updates when a map loads)";

            int gold = recruitGoldProvider(unit);
            return gold > 0
                ? $"# Recruit cost: {gold} gold"
                : "# Recruit cost: not gold-recruited";
        }

        private static void WriteIfChanged(string path, string content)
        {
            try
            {
                if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal))
                    return; // no change — skip the write to avoid needless churn
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, content);
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] Failed to write TOML: {ex.Message}");
            }
        }
    }
}
