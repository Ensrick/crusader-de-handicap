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
// AI AGENT NOTES:
// - Get* methods return safe defaults (0 for costs, 1 for period) for unknown unit types.
// - User-set values are always preserved across refreshes; only the comment line and file
//   header are regenerated. The file is rewritten only when its content changes.
//
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using SHCDESE.Interop;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Config
{
    /// <summary>
    /// Stores per-unit upkeep configuration loaded from the Upkeep TOML.
    /// Reloaded from disk on each map start so edits take effect without a full restart.
    /// </summary>
    internal static class UpkeepConfig
    {
        private static readonly Dictionary<eChimps, int> _upkeepPerMonth     = new Dictionary<eChimps, int>();
        private static readonly Dictionary<eChimps, int> _monthsBeforeUpkeep = new Dictionary<eChimps, int>();
        private static readonly Dictionary<eChimps, int> _upkeepPeriodMonths = new Dictionary<eChimps, int>();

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
            _upkeepPerMonth.TryGetValue(unit, out int v) ? v : 0;

        /// <summary>Months of grace before the unit is first billed.</summary>
        internal static int GetMonthsBeforeUpkeep(eChimps unit) =>
            _monthsBeforeUpkeep.TryGetValue(unit, out int v) ? v : 0;

        /// <summary>
        /// Billing interval in months. 1 = charge every month; 3 = charge every 3 months.
        /// Returns 1 (every month) for unknown unit types.
        /// </summary>
        internal static int GetUpkeepPeriodMonths(eChimps unit) =>
            _upkeepPeriodMonths.TryGetValue(unit, out int v) ? Math.Max(1, v) : 1;

        /// <summary>
        /// Loads upkeep config from the TOML file, or generates a skeleton on first launch.
        /// No game APIs are touched here (LibraryLoaded time is unsafe for them).
        /// </summary>
        internal static void Initialize(string tomlPath)
        {
            _tomlPath = tomlPath;

            if (!File.Exists(tomlPath))
            {
                foreach (eChimps u in UpkeepUnits.All)
                {
                    _upkeepPerMonth[u]     = 0;
                    _monthsBeforeUpkeep[u] = 0;
                    _upkeepPeriodMonths[u] = 1;
                }
                WriteIfChanged(tomlPath, BuildToml(null));
                Plugin.Logger.LogInfo($"[UpkeepConfig] Generated default TOML at {tomlPath}");
            }
            else
            {
                LoadValuesFromFile(tomlPath);
                Plugin.Logger.LogInfo($"[UpkeepConfig] Loaded upkeep for {_upkeepPerMonth.Count} unit types.");
            }
        }

        // --- Live refresh (called from ConfigRefreshSystem at each mission-state build) ---

        /// <summary>
        /// Re-reads user values from disk (preserving any edits), then rewrites the TOML with
        /// fresh "# Recruit cost:" comments from live game data. Writes only if the content
        /// changed. MUST be called when game APIs are safe (a mission-state build).
        /// </summary>
        internal static void RefreshFromGame(Func<eChimps, int> recruitGoldProvider)
        {
            if (_tomlPath == null) return;
            try
            {
                if (File.Exists(_tomlPath))
                    LoadValuesFromFile(_tomlPath); // pick up any user edits since launch
                WriteIfChanged(_tomlPath, BuildToml(recruitGoldProvider));
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] RefreshFromGame error: {ex.Message}");
            }
        }

        // --- TOML load / build ---

        private static void LoadValuesFromFile(string path)
        {
            try
            {
                string text = File.ReadAllText(path);
                TomlTable doc = Toml.ToModel(text);

                foreach (eChimps unit in UpkeepUnits.All)
                {
                    string key = unit.ToString();
                    if (doc.ContainsKey(key) && doc[key] is TomlTable table)
                    {
                        _upkeepPerMonth[unit] = table.ContainsKey("UpkeepPerMonth")
                            ? Math.Max(0, Convert.ToInt32(table["UpkeepPerMonth"]))
                            : 0;

                        _monthsBeforeUpkeep[unit] = table.ContainsKey("MonthsBeforeUpkeep")
                            ? Math.Max(0, Convert.ToInt32(table["MonthsBeforeUpkeep"]))
                            : 0;

                        _upkeepPeriodMonths[unit] = table.ContainsKey("UpkeepPeriodMonths")
                            ? Math.Max(1, Convert.ToInt32(table["UpkeepPeriodMonths"]))
                            : 1;
                    }
                    else
                    {
                        _upkeepPerMonth[unit]     = 0;
                        _monthsBeforeUpkeep[unit] = 0;
                        _upkeepPeriodMonths[unit] = 1;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] Failed to parse TOML: {ex.Message}. Using defaults.");
                foreach (eChimps u in UpkeepUnits.All)
                {
                    if (!_upkeepPerMonth.ContainsKey(u))     _upkeepPerMonth[u]     = 0;
                    if (!_monthsBeforeUpkeep.ContainsKey(u)) _monthsBeforeUpkeep[u] = 0;
                    if (!_upkeepPeriodMonths.ContainsKey(u)) _upkeepPeriodMonths[u] = 1;
                }
            }
        }

        /// <summary>
        /// Builds the full TOML text from current in-memory values plus per-unit
        /// game-data comments. If <paramref name="recruitGoldProvider"/> is null (first launch,
        /// before any map), a placeholder comment is emitted instead.
        /// </summary>
        private static string BuildToml(Func<eChimps, int> recruitGoldProvider)
        {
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
                    sb.AppendLine($"UpkeepPerMonth     = {(_upkeepPerMonth.TryGetValue(unit, out int up) ? up : 0)}");
                    sb.AppendLine($"MonthsBeforeUpkeep = {(_monthsBeforeUpkeep.TryGetValue(unit, out int gr) ? gr : 0)}");
                    sb.AppendLine($"UpkeepPeriodMonths = {(_upkeepPeriodMonths.TryGetValue(unit, out int pe) ? Math.Max(1, pe) : 1)}");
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
