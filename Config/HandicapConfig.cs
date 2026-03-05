// Config/HandicapConfig.cs
//
// PURPOSE: Orchestrates config initialization for both systems.
//   Resolves file paths and passes the correct ConfigFile / TOML paths to each sub-config.
//
// Config folder: {GameDir}\BepInEx\config\CrusaderDEHandicap\
// Files:
//   CrusaderDEHandicap_Settings.cfg        — BepInEx real-time (master switches, group exponents)
//   CrusaderDEHandicap_ProductionCosts.toml — per-building exponent overrides
//   CrusaderDEHandicap_Upkeep.toml          — per-unit upkeep values
//
using System.IO;
using BepInEx;
using BepInEx.Configuration;

namespace CrusaderDEHandicap.Config
{
    /// <summary>
    /// Orchestrates config initialization for CrusaderDEHandicap.
    /// Owns the master BepInEx ConfigFile and delegates to sub-configs.
    /// </summary>
    internal static class HandicapConfig
    {
        private static ConfigEntry<bool> _upkeepEnabled;
        private static ConfigEntry<bool> _debugLogging;

        /// <summary>Whether army upkeep billing is active. Reads live from BepInEx config.</summary>
        internal static bool UpkeepEnabled => _upkeepEnabled.Value;

        /// <summary>
        /// When true, both systems emit verbose per-event logs covering every computation step.
        /// Reads live from BepInEx config — toggle without restarting the game.
        /// </summary>
        internal static bool DebugLogging => _debugLogging.Value;

        /// <summary>
        /// Initializes all config files. Called once from Plugin.OnLibraryLoaded().
        /// </summary>
        internal static void Initialize()
        {
            string configDir = Path.Combine(Paths.ConfigPath, "CrusaderDEHandicap");
            Directory.CreateDirectory(configDir);

            string cfgPath        = Path.Combine(configDir, "CrusaderDEHandicap_Settings.cfg");
            string productionToml = Path.Combine(configDir, "CrusaderDEHandicap_ProductionCosts.toml");
            string upkeepToml     = Path.Combine(configDir, "CrusaderDEHandicap_Upkeep.toml");

            var cfg = new ConfigFile(cfgPath, saveOnInit: true);

            _debugLogging = cfg.Bind("Debug", "DebugLogging", false,
                "When true, logs every computation step for both systems.\n" +
                "WARNING: Extremely verbose. Disable in normal play.");

            _upkeepEnabled = cfg.Bind("Army Upkeep", "ArmyUpkeepEnabled", true,
                "Master switch. When false, no upkeep is charged.");

            ProductionCostConfig.Initialize(cfg, productionToml);
            UpkeepConfig.Initialize(upkeepToml);

            Plugin.Logger.LogInfo("[HandicapConfig] Configuration loaded.");
            Plugin.Logger.LogInfo($"[HandicapConfig] DebugLogging:          {(DebugLogging ? "ON" : "off")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] ArmyUpkeep:           {(UpkeepEnabled ? "ENABLED" : "DISABLED")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] ProductionCostScaling: {(ProductionCostConfig.Enabled ? "ENABLED" : "DISABLED")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] Config file: {cfgPath}");
        }
    }
}
