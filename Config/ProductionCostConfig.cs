// Config/ProductionCostConfig.cs
//
// PURPOSE: Manages production cost scaling configuration.
//   - BepInEx CFG: master switch + global/group exponents (real-time)
//   - TOML: per-building exponent overrides (requires restart)
//
// EXPONENT RESOLUTION (highest priority wins):
//   Per-building TOML value (if != -1)
//     → Group exponent from CFG (if != -1)
//       → GlobalExponent from CFG
//
// AI AGENT NOTES:
// - Exponent = -1 means "inherit from parent level".
// - The TOML is generated on first launch with all production buildings listed.
// - GetExponent() is the single entry point for resolving the effective exponent.
//
using System;
using System.Collections.Generic;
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
    /// Manages production cost scaling configuration.
    /// Exponent resolution (highest priority wins):
    ///   Per-building TOML value → Group CFG exponent → Global CFG exponent.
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

        internal static bool Enabled => _enabled.Value;

        internal static void Initialize(ConfigFile cfg, string tomlPath)
        {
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

            LoadOrGenerateToml(tomlPath);
        }

        internal static double GetExponent(eStructs type)
        {
            // 1. Per-building override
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

        // --- TOML load/generate ---

        private static void LoadOrGenerateToml(string path)
        {
            if (!File.Exists(path))
            {
                GenerateToml(path);
                return;
            }

            try
            {
                string text = File.ReadAllText(path);
                TomlTable doc = Toml.ToModel(text);

                foreach (eStructs building in ProductionStructures.All)
                {
                    string key = building.ToString();
                    if (doc.ContainsKey(key) && doc[key] is TomlTable table)
                    {
                        double val = table.ContainsKey("Exponent")
                            ? Convert.ToDouble(table["Exponent"])
                            : -1.0;
                        _perBuilding[building] = val;
                    }
                    else
                    {
                        _perBuilding[building] = -1.0;
                    }
                }

                Plugin.Logger.LogInfo($"[ProductionCostConfig] Loaded {_perBuilding.Count} building exponents from TOML.");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostConfig] Failed to load TOML: {ex.Message}. Using defaults.");
                foreach (eStructs b in ProductionStructures.All)
                    _perBuilding[b] = -1.0;
            }
        }

        private static void GenerateToml(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# CrusaderDEHandicap — Production Cost Scaling (per-building overrides)");
            sb.AppendLine("#");
            sb.AppendLine("# Exponent = -1   → inherit group/global exponent from Settings.cfg");
            sb.AppendLine("# Exponent = 0.0  → this building type never scales (always base cost)");
            sb.AppendLine("# Exponent = 2.0  → quadratic scaling for this building only");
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
                    sb.AppendLine($"[{b}]");
                    sb.AppendLine("Exponent = -1");
                    sb.AppendLine();

                    _perBuilding[b] = -1.0;
                }
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, sb.ToString());
                Plugin.Logger.LogInfo($"[ProductionCostConfig] Generated default TOML at {path}");
            }
            catch (Exception ex)
            {
                Plugin.Logger.LogError($"[ProductionCostConfig] Failed to write TOML: {ex.Message}");
            }
        }
    }
}
