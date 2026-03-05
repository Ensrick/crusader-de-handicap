// Config/UpkeepConfig.cs
//
// PURPOSE: Manages army upkeep configuration loaded from TOML.
//   Each upkeep unit type has three values:
//     UpkeepPerMonth     — flat gold cost per unit instance per billing tick
//     MonthsBeforeUpkeep — grace period in months from when the unit was registered
//     UpkeepPeriodMonths — billing interval: 1 = every month, 3 = every 3 months
//
// AI AGENT NOTES:
// - TOML is generated on first launch with all upkeep units listed, upkeep at 0, period at 1.
// - Get* methods return safe defaults (0 for costs, 1 for period) for unknown unit types.
// - This class is read-only after Initialize(); no runtime mutation.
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
    /// Read-only after Initialize().
    /// </summary>
    internal static class UpkeepConfig
    {
        private static readonly Dictionary<eChimps, int> _upkeepPerMonth     = new Dictionary<eChimps, int>();
        private static readonly Dictionary<eChimps, int> _monthsBeforeUpkeep = new Dictionary<eChimps, int>();
        private static readonly Dictionary<eChimps, int> _upkeepPeriodMonths = new Dictionary<eChimps, int>();

        /// <summary>Gold drained per billing tick for this unit type. 0 = no upkeep.</summary>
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
        /// Loads upkeep config from the TOML file, or generates it on first launch.
        /// </summary>
        internal static void Initialize(string tomlPath)
        {
            if (!File.Exists(tomlPath))
            {
                GenerateToml(tomlPath);
                return;
            }

            try
            {
                string text = File.ReadAllText(tomlPath);
                TomlTable doc = Toml.ToModel(text);

                foreach (eChimps unit in UpkeepUnits.All)
                {
                    string key = unit.ToString();
                    if (doc.ContainsKey(key) && doc[key] is TomlTable table)
                    {
                        _upkeepPerMonth[unit] = table.ContainsKey("UpkeepPerMonth")
                            ? Convert.ToInt32(table["UpkeepPerMonth"])
                            : 0;

                        _monthsBeforeUpkeep[unit] = table.ContainsKey("MonthsBeforeUpkeep")
                            ? Convert.ToInt32(table["MonthsBeforeUpkeep"])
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

                Plugin.Logger.LogInfo($"[UpkeepConfig] Loaded upkeep for {_upkeepPerMonth.Count} unit types.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] Failed to load TOML: {ex.Message}. Using defaults.");
                foreach (eChimps u in UpkeepUnits.All)
                {
                    _upkeepPerMonth[u]     = 0;
                    _monthsBeforeUpkeep[u] = 0;
                    _upkeepPeriodMonths[u] = 1;
                }
            }
        }

        private static void GenerateToml(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# CrusaderDEHandicap — Army Upkeep");
            sb.AppendLine("#");
            sb.AppendLine("# UpkeepPerMonth     Flat gold cost per unit per billing tick. 0 = no upkeep.");
            sb.AppendLine("# MonthsBeforeUpkeep Grace period in months from when the unit was registered.");
            sb.AppendLine("#                    Units that exist at map load are registered at that moment.");
            sb.AppendLine("#                    0 = charged from the first billing tick after registration.");
            sb.AppendLine("# UpkeepPeriodMonths How many months between billing ticks.");
            sb.AppendLine("#                    1 = charge every month. 3 = charge every 3 months.");
            sb.AppendLine("#                    Minimum effective value is 1.");
            sb.AppendLine("#");
            sb.AppendLine("# Arab Slaves and non-combat units are excluded and will never be charged.");
            sb.AppendLine();

            var sections = new (string label, eChimps[] units)[]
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

            foreach (var (label, units) in sections)
            {
                sb.AppendLine($"## {label}");
                foreach (eChimps unit in units)
                {
                    sb.AppendLine($"[{unit}]");
                    sb.AppendLine("UpkeepPerMonth     = 0");
                    sb.AppendLine("MonthsBeforeUpkeep = 0");
                    sb.AppendLine("UpkeepPeriodMonths = 1");
                    sb.AppendLine();

                    _upkeepPerMonth[unit]     = 0;
                    _monthsBeforeUpkeep[unit] = 0;
                    _upkeepPeriodMonths[unit] = 1;
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, sb.ToString());
                Plugin.Logger.LogInfo($"[UpkeepConfig] Generated default TOML at {path}");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[UpkeepConfig] Failed to write TOML: {ex.Message}");
            }
        }
    }
}
