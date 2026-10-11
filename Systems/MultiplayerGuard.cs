// Systems/MultiplayerGuard.cs
//
// PURPOSE: Keeps Crusader DE Handicap from changing anything in a multiplayer game.
//
// WHY: Both systems change simulation state on the local machine only (upkeep: AddPlayerGold
//   for the local player; production scaling: the shared building cost table). In multiplayer
//   every peer must run the same simulation, so a change made on one peer desyncs the game.
//   Until host-authoritative multiplayer support exists, the mod is inactive in multiplayer:
//   no gold changes, no cost-table writes, no upkeep billing, for any player, on any peer.
//
// HOW (one decision per mission):
//   Decided at OnStartMap Pre (the first event of a new game or of a multiplayer save load,
//   raised on every peer) and at OnLoadSave Post (a single-player save load, which raises no
//   OnStartMap). The mission is multiplayer if ANY of these Script Extender (SE v2.14.1)
//   sources says so (MissionGate.DecideMultiplayer):
//   1. The game roster: GameNetworkAPI.GetPlayers() (GameNetworkAPI.cs:1077-1083) returns the
//      game's member list. In the game's managed start code, a new multiplayer game and a
//      multiplayer save load both rebuild it from the Steam lobby BEFORE the map loads, on the
//      host and on every client, with each human's Steam ID; a single-player skirmish rebuilds
//      it with placeholder IDs (0). So "at least one member with a real Steam ID and no
//      skirmish-AI flag" is the same answer on every peer of a multiplayer game when OnStartMap
//      fires, and false in single player. The log line prints the count, so the two-PC test
//      confirms it on the client.
//   2. MapStartEventArgs.bMultiplayerSave (MapStartEventArgs.cs:9), passed by SE's start-game
//      detour (BulkMapLoaderDetours.cs:272-294): set when every peer loads a multiplayer save.
//   3. GameNetworkAPI.IsMultiplayerGame() (GameNetworkAPI.cs:1117-1120). Reliable once the
//      game runs, but not on its own at OnStartMap: in the game's managed start code a joining
//      client loads the map before either flag it reads is set (the host sets one during its
//      0.5 s start delay), so a check on it alone can say "single player" on a client while the
//      host says "multiplayer". The log line prints its value at mission start, so the two-PC
//      test shows it. It is still OR-ed in, and re-checked at every write (WritesAllowed).
//   Any source failing to read counts as multiplayer (fail closed: inactive, never desync).
//   Stale multiplayer state left by an unusual exit from a multiplayer game can only make a
//   following single-player mission count as multiplayer (inactive), never the reverse.
//
// LOGGING: one line per mission with the decision and the three source values.
//
// AI AGENT NOTES:
// - Initialize BEFORE the systems (Plugin.cs) so the decision exists before their handlers.
// - Every simulation write in this mod must check WritesAllowed immediately before writing.
// - Undecided (no mission start seen since the last OnUnloadMap) blocks writes too.
// - OnLoadSave Post comes after the unloads that a save load raises (BepInEx log: OnLoadSave
//   Pre, then c_game_unload_map, then OnLoadSave Post), so OnUnloadMap does not wipe it.
// - WritesAllowed is O(1) and allocation-free; it runs on the simulation thread.
//
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using R3;
using SHCDESE.API;
using SHCDESE.EventAPI;
using SHCDESE.EventAPI.MapLoader;
using CrusaderDEHandicap.Core;

namespace CrusaderDEHandicap.Systems
{
    internal static class MultiplayerGuard
    {
        private static readonly MissionGate _gate = new MissionGate();

        // Verdict already logged since the last OnUnloadMap: 0 none, 1 single-player, 2 multiplayer.
        private static int _loggedVerdict;

        /// <summary>
        /// True only in a decided single-player mission. Check it immediately before any
        /// gold change or cost-table write.
        /// </summary>
        internal static bool WritesAllowed
        {
            get
            {
                if (!_gate.WritesAllowed) return false;

                // Safety net: the game's own multiplayer flag is reliable once the game runs.
                // It cannot turn on during a single-player mission; if it ever does, stop.
                bool seMultiplayer;
                try { seMultiplayer = GameNetworkAPI.IsMultiplayerGame(); }
                catch (Exception) { seMultiplayer = true; }

                if (!seMultiplayer) return true;
                if (_gate.Observe(true))
                    Plugin.Logger.LogWarning(
                        "[Multiplayer] The Script Extender reports a multiplayer game after this mission " +
                        "started as single-player. Crusader DE Handicap is inactive for the rest of the mission.");
                return false;
            }
        }

        internal static void Initialize()
        {
            MapLoaderR3EventHooks.OnStartMap.Observable.Subscribe(OnStartMap);
            MapLoaderR3EventHooks.OnLoadSave.Observable
                .Where(a => a.Phase == EventHookPhase.Post && !a.LoadingEditorMap)
                .Subscribe(_ => OnSaveLoaded());
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnUnloadMap());

            Plugin.Logger.LogInfo("[Multiplayer] Initialized: inactive in multiplayer games, decided once per mission.");
        }

        private static void OnUnloadMap()
        {
            _gate.Reset();
            _loggedVerdict = 0;
        }

        private static void OnStartMap(MapStartEventArgs args)
        {
            // Pre is the first event of a mission start: forget the previous mission. Post adds
            // the same evidence again (covers a start whose Pre was not seen); it can only turn
            // single-player into multiplayer, never the reverse.
            if (args.Phase == EventHookPhase.Pre) _gate.Reset();
            Decide(args.bMultiplayerSave != 0);
        }

        private static void OnSaveLoaded()
        {
            _gate.Reset();
            Decide(false); // DLL_LoadSaveGame carries no multiplayer-save flag; roster and SE flag decide
        }

        private static void Decide(bool multiplayerSave)
        {
            bool seMultiplayer;
            try { seMultiplayer = GameNetworkAPI.IsMultiplayerGame(); }
            catch (Exception ex)
            {
                seMultiplayer = true;
                Plugin.Logger.LogWarning($"[Multiplayer] IsMultiplayerGame failed ({ex.Message}); treating the mission as multiplayer.");
            }

            int networkPlayers;
            try { networkPlayers = CountNetworkPlayers(); }
            catch (Exception ex)
            {
                networkPlayers = -1; // unknown: fail closed
                Plugin.Logger.LogWarning($"[Multiplayer] Could not read the game roster ({ex.GetType().Name}: {ex.Message}); treating the mission as multiplayer.");
            }

            _gate.Observe(MissionGate.DecideMultiplayer(seMultiplayer, multiplayerSave, networkPlayers));

            int verdict = _gate.IsMultiplayer ? 2 : 1;
            if (verdict == _loggedVerdict) return;
            _loggedVerdict = verdict;

            string sources = $"network players={(networkPlayers < 0 ? "unknown" : networkPlayers.ToString())}, " +
                             $"SE multiplayer flag={seMultiplayer}, multiplayer save={multiplayerSave}";
            if (verdict == 2)
                Plugin.Logger.LogInfo(
                    $"[Multiplayer] Multiplayer mission ({sources}): Crusader DE Handicap is inactive. " +
                    "No gold, building cost or upkeep changes this mission.");
            else
                Plugin.Logger.LogInfo($"[Multiplayer] Single-player mission ({sources}): handicap systems active.");
        }

        /// <summary>
        /// Counts roster members that are real network players. Kept in its own method so that a
        /// missing game member fails here (caught by the caller) and not in the caller's JIT.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CountNetworkPlayers()
        {
            List<Platform_Multiplayer.MPGameMember> members = GameNetworkAPI.GetPlayers();
            if (members == null) return 0;

            int count = 0;
            for (int i = 0; i < members.Count; i++)
            {
                Platform_Multiplayer.MPGameMember member = members[i];
                if (member != null && MissionGate.IsNetworkPlayer(member.steamID, member.skirmishAI))
                    count++;
            }
            return count;
        }
    }
}
