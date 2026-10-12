// Config/ProductionCostConfig.cs
//
// PURPOSE: Manages production cost scaling configuration.
//   - BepInEx CFG: master switch + global/group exponents (real-time)
//   - TOML: per-building exponent overrides (loaded at launch; reloaded each map start)
//
// EXPONENT RESOLUTION (highest priority wins):
//   Per-building TOML value (if >= 0)
//     -> Group exponent from CFG (if >= 0)
//       -> GlobalExponent from CFG
//
// SENTINEL CONVENTION (TOML has no null type, so -1 is the "leave it alone" marker):
//   Exponent = -1  -> inherit group/global; do NOT override this building. (default)
//   Exponent = 0   -> a REAL value: flat, never scales (always base cost).
//   Exponent > 0   -> pin this building to that exponent (1 = linear, 2 = quadratic).
//
// LIVE GAME-DATA COMMENTS:
//   Each building gets a "# Game base cost:" comment that is refreshed from live game
//   data every time a map loads (see RefreshFromGame, driven by ConfigRefreshSystem).
//   Game APIs MUST NOT be called during Initialize() (LibraryLoaded time) — that causes
//   a native ACCESS_VIOLATION because no game session exists yet. All cost reads are
//   therefore deferred to a mission-state build (map start or save load).
//
// AI AGENT NOTES:
// - GetExponent() is the single entry point for resolving the effective exponent.
// - User-set values are always preserved across refreshes; only the comment line and
//   file header are regenerated. The file is rewritten only when its content changes.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using Tomlyn;
using Tomlyn.Model;
using SHCDESE.Interop;
using CrusaderDEHandicap.Data;

namespace CrusaderDEHandicap.Config
{
    /// <summary>
    /// Live base costs for one building type (per the game's current cost tables).
    /// </summary>
    internal struct BaseCostSnapshot
    {
        public int Wood, Stone, Iron, Pitch, Gold;
    }

    /// <summary>
    /// Manages production cost scaling configuration.
    /// Exponent resolution (highest priority wins):
    ///   Per-building TOML value -> Group CFG exponent -> Global CFG exponent.
    /// </summary>
    internal static class ProductionCostConfig
    {
        // --- BepInEx config entries ---
        private static ConfigEntry<bool>   _enabled;
        private static ConfigEntry<double> _globalExponent;
        private static ConfigEntry<double> _farmsExponent;
        private static ConfigEntry<double> _foodWorkshopsExponent;
        private static ConfigEntry<double> _rawResourcesExponent;
        private static ConfigEntry<double> _equipmentWorkshopsExponent;

        // Per-building overrides loaded from TOML. -1 = inherit group.
        private static readonly Dictionary<eStructs, double> _perBuilding =
            new Dictionary<eStructs, double>();

        private static string _tomlPath;

        internal static bool Enabled => _enabled.Value;

        internal static void Initialize(ConfigFile cfg, string tomlPath)
        {
            _tomlPath = tomlPath;

            const string section = "Production Cost Scaling";

            _enabled = cfg.Bind(section, "ProductionCostScalingEnabled", true,
                "Master switch. When false, no surcharge is applied.");

            _globalExponent = cfg.Bind(section, "GlobalExponent", -1.0,
                "Exponent applied to N (count of this building type placed).\n" +
                "totalCost = baseCost * N ^ Exponent.\n" +
                "-1 or 0 = disabled (no scaling), 1.0 = linear, 2.0 = quadratic. Applies to all groups unless overridden.");

            _farmsExponent = cfg.Bind(section, "FarmsExponent", -1.0,
                "Exponent for Farms group. -1 = inherit GlobalExponent.");

            _foodWorkshopsExponent = cfg.Bind(section, "FoodWorkshopsExponent", -1.0,
                "Exponent for Food Workshops group. -1 = inherit GlobalExponent.");

            _rawResourcesExponent = cfg.Bind(section, "RawResourcesExponent", -1.0,
                "Exponent for Raw Resources group. -1 = inherit GlobalExponent.");

            _equipmentWorkshopsExponent = cfg.Bind(section, "EquipmentWorkshopsExponent", -1.0,
                "Exponent for Equipment Workshops group. -1 = inherit GlobalExponent.");

            if (!File.Exists(tomlPath))
            {
                // First launch: no game session yet, so emit a skeleton with placeholder
                // comments. The real "# Game base cost:" lines are filled in on first map load.
                foreach (eStructs b in ProductionStructures.All)
                    _perBuilding[b] = -1.0;
                WriteIfChanged(tomlPath, BuildToml(null));
                Plugin.Logger.LogInfo($"[ProductionCostConfig] Generated default TOML at {tomlPath}");
            }
            else
            {
                LoadValuesFromFile(tomlPath);
                Plugin.Logger.LogInfo($"[ProductionCostConfig] Loaded {_perBuilding.Count} building exponents from TOML.");
            }
        }

        internal static double GetExponent(eStructs type)
        {
            // 1. Per-building override (0 is a real value: flat/no-scaling)
            if (_perBuilding.TryGetValue(type, out double perBuilding) && perBuilding >= 0)
                return perBuilding;

            // 2. Group exponent
            if (ProductionStructures.TryGetGroup(type, out ProductionGroup group))
            {
                double groupExp = GetGroupExponent(group);
                if (groupExp >= 0) return groupExp;
            }

            // 3. Global fallback
            return Math.Max(0, _globalExponent.Value);
        }

        private static double GetGroupExponent(ProductionGroup group)
        {
            switch (group)
            {
                case ProductionGroup.Farms:              return _farmsExponent.Value;
                case ProductionGroup.FoodWorkshops:      return _foodWorkshopsExponent.Value;
                case ProductionGroup.RawResources:       return _rawResourcesExponent.Value;
                case ProductionGroup.EquipmentWorkshops: return _equipmentWorkshopsExponent.Value;
                default:                                 return -1;
            }
        }

        // --- Live refresh (called from ConfigRefreshSystem at each mission-state build) ---

        /// <summary>
        /// Re-reads user values from disk (preserving any edits), then rewrites the TOML
        /// with fresh "# Game base cost:" comments from live game data. Writes only if the
        /// content changed. MUST be called when game APIs are safe (a mission-state build), and BEFORE
        /// ProductionCostSystem applies its scaled costs, so base costs read clean.
        /// </summary>
        internal static void RefreshFromGame(Func<eStructs, BaseCostSnapshot> costProvider)
        {
            if (_tomlPath == null) return;
            try
            {
                if (File.Exists(_tomlPath))
                    LoadValuesFromFile(_tomlPath); // pick up any user edits since launch
                WriteIfChanged(_tomlPath, BuildToml(costProvider));
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostConfig] RefreshFromGame error: {ex.Message}");
            }
        }

        // --- TOML load / build ---

        private static void LoadValuesFromFile(string path)
        {
            try
            {
                string text = File.ReadAllText(path);
                TomlTable doc = Toml.ToModel(text);

                foreach (eStructs building in ProductionStructures.All)
                {
                    string key = building.ToString();
                    if (doc.ContainsKey(key) && doc[key] is TomlTable table && table.ContainsKey("Exponent"))
                        _perBuilding[building] = Convert.ToDouble(table["Exponent"], CultureInfo.InvariantCulture);
                    else
                        _perBuilding[building] = -1.0;
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostConfig] Failed to parse TOML: {ex.Message}. Using defaults.");
                foreach (eStructs b in ProductionStructures.All)
                    if (!_perBuilding.ContainsKey(b)) _perBuilding[b] = -1.0;
            }
        }

        /// <summary>
        /// Builds the full TOML text from current in-memory values plus per-building
        /// game-data comments. If <paramref name="costProvider"/> is null (first launch,
        /// before any map), a placeholder comment is emitted instead.
        /// </summary>
        private static string BuildToml(Func<eStructs, BaseCostSnapshot> costProvider)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# CrusaderDEHandicap — Production Cost Scaling (per-building overrides)");
            sb.AppendLine("#");
            sb.AppendLine("# Exponent = -1   -> leave this building's cost alone: inherit the group/global");
            sb.AppendLine("#                   exponent from CrusaderDEHandicap_Settings.cfg. (default)");
            sb.AppendLine("# Exponent = 0    -> flat: this building never scales (always its base cost).");
            sb.AppendLine("# Exponent = 1.0  -> linear (2nd costs 2x base, 3rd 3x, ...). 2.0 -> quadratic.");
            sb.AppendLine("#");
            sb.AppendLine("# The '# Game base cost:' line under each building is refreshed from live game");
            sb.AppendLine("# data every time a map loads. Editing those comment lines has no effect — they");
            sb.AppendLine("# are overwritten. Your Exponent values are always preserved.");
            sb.AppendLine();

            var groups = new (string label, ProductionGroup group)[]
            {
                ("Farms",               ProductionGroup.Farms),
                ("Food Workshops",      ProductionGroup.FoodWorkshops),
                ("Raw Resources",       ProductionGroup.RawResources),
                ("Equipment Workshops", ProductionGroup.EquipmentWorkshops),
            };

            foreach (var (label, group) in groups)
            {
                sb.AppendLine($"## {label}");
                foreach (eStructs b in ProductionStructures.All)
                {
                    if (!ProductionStructures.TryGetGroup(b, out ProductionGroup g) || g != group)
                        continue;

                    double val = _perBuilding.TryGetValue(b, out double v) ? v : -1.0;
                    sb.AppendLine($"[{b}]");
                    sb.AppendLine(CostComment(b, costProvider));
                    sb.AppendLine($"Exponent = {FormatExponent(val)}");
                    sb.AppendLine();
                }
            }

            return sb.ToString();
        }

        private static string CostComment(eStructs b, Func<eStructs, BaseCostSnapshot> costProvider)
        {
            if (costProvider == null)
                return "# Game base cost: (updates when a map loads)";

            BaseCostSnapshot c = costProvider(b);
            var parts = new List<string>(5);
            if (c.Gold  > 0) parts.Add($"{c.Gold} gold");
            if (c.Wood  > 0) parts.Add($"{c.Wood} wood");
            if (c.Stone > 0) parts.Add($"{c.Stone} stone");
            if (c.Iron  > 0) parts.Add($"{c.Iron} iron");
            if (c.Pitch > 0) parts.Add($"{c.Pitch} pitch");
            return parts.Count == 0
                ? "# Game base cost: free"
                : "# Game base cost: " + string.Join(", ", parts);
        }

        private static string FormatExponent(double v)
        {
            if (!double.IsInfinity(v) && !double.IsNaN(v) && v == Math.Floor(v))
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            return v.ToString("0.###", CultureInfo.InvariantCulture);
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
                Plugin.Logger.LogError($"[ProductionCostConfig] Failed to write TOML: {ex.Message}");
            }
        }
    }
}
