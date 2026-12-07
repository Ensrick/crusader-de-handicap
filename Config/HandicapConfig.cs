// Config/HandicapConfig.cs
//
// PURPOSE: Orchestrates config initialization for both systems.
//   Resolves file paths and passes the correct ConfigFile / TOML paths to each sub-config.
//
// Config folder: {GameDir}\BepInEx\config\CrusaderDEHandicap\
// Files:
//   CrusaderDEHandicap_Settings.cfg        - BepInEx (master switches, group exponents, debug, APIShared)
//
// WHEN SETTINGS APPLY (FWP-F-09): BepInEx reads the .cfg once, at game start. It does not watch the
//   file (BepInEx.dll 5.4.23.5, the installed core, references no FileSystemWatcher), and this mod
//   never calls ConfigFile.Reload, so edits to the file apply after a game restart. The code reads
//   each entry's Value at use, so a change made in game through a configuration-manager plugin
//   applies at once in code terms [not tested in game]: exponents from the next placement or
//   removal, ArmyUpkeepEnabled from the next month change, DebugLogging at once; turning
//   ProductionCostScalingEnabled off mid-mission leaves the prices already raised until the
//   mission ends (building events return early; the unload restore puts them back). User docs
//   promise only the restart behaviour. The TOML files are re-read at every mission-state build.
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
        private static ConfigEntry<bool> _upkeepMessage;
        private static ConfigEntry<bool> _debugLogging;
        private static ConfigEntry<bool> _useApiSharedLifecycle;

        /// <summary>Whether army upkeep billing is active (BepInEx config; see WHEN SETTINGS APPLY).</summary>
        internal static bool UpkeepEnabled => _upkeepEnabled.Value;

        /// <summary>Whether each upkeep bill is shown in the game's message area (since 1.3.8, Systems/UpkeepMessage.cs).</summary>
        internal static bool UpkeepMessage => _upkeepMessage.Value;

        /// <summary>
        /// When true, both systems emit verbose per-event logs covering every computation step.
        /// BepInEx config; see WHEN SETTINGS APPLY.
        /// </summary>
        internal static bool DebugLogging => _debugLogging.Value;

        /// <summary>
        /// Optional APIShared mission lifecycle (since 1.3.10, Systems/ApiSharedLifecycleAdapter.cs).
        /// Used once, at game start, when the adapter registers.
        /// </summary>
        internal static bool UseApiSharedLifecycle => _useApiSharedLifecycle.Value;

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

            _upkeepMessage = cfg.Bind("Army Upkeep", "UpkeepMessage", true,
                "When true, each upkeep bill is shown as a line in the game's message area at the top of the screen\n" +
                "(for example: Army upkeep: 34 gold for 12 units). Bills are always written to BepInEx/LogOutput.log.");

            _useApiSharedLifecycle = cfg.Bind("APIShared", "UseApiSharedLifecycle", false,
                "Experimental, default false. When true and APIShared (0.9.2 or later) is installed, the mod also builds its\n" +
                "mission state when APIShared reports a mission start, and APIShared's multiplayer detection can switch the mod\n" +
                "off for a mission. The Script Extender events build the mission state as before either way. Read at game start.");

            ProductionCostConfig.Initialize(cfg, productionToml);
            UpkeepConfig.Initialize(upkeepToml);

            Plugin.Logger.LogInfo("[HandicapConfig] Configuration loaded.");
            Plugin.Logger.LogInfo($"[HandicapConfig] DebugLogging:          {(DebugLogging ? "ON" : "off")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] ArmyUpkeep:           {(UpkeepEnabled ? "ENABLED" : "DISABLED")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] ProductionCostScaling: {(ProductionCostConfig.Enabled ? "ENABLED" : "DISABLED")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] UseApiSharedLifecycle: {(UseApiSharedLifecycle ? "ON" : "off")}");
            Plugin.Logger.LogInfo($"[HandicapConfig] Config file: {cfgPath}");
        }
    }
}
