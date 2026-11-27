// Systems/MultiplayerGuard.cs
//
// PURPOSE: Keeps Crusader DE Handicap from changing anything in a multiplayer game.
//
// WHY: Both systems change simulation state on the local machine only (upkeep: AddPlayerGold
//   for the local player; production scaling: the shared building cost table). In multiplayer
//   every peer must run the same simulation, so a change made on one peer desyncs the game.
//   Until host-authoritative multiplayer support exists, the mod is inactive in multiplayer:
//   no upkeep billing, no gold changes and no cost scaling, for any player, on any peer.
//   The one cost-table write that can still happen in a multiplayer mission is at its
//   OnStartMap Pre: ProductionCostSystem.RestoreLeftovers puts back values this mod itself left
//   changed by an earlier single-player mission whose unload restore did not run (for example
//   after a restart, which raises no OnUnloadMap). It moves cells back toward base, so it only
//   removes a difference between peers, never adds one.
//
// HOW (one decision per mission):
//   Decided at OnStartMap Pre (the first event of a new game or of a multiplayer save load,
//   raised on every peer) and at OnLoadSave Post (a single-player save load, which raises no
//   OnStartMap). After a save load it is confirmed at OnPostLoad Post with FromSaveGame (SE 2.9.0+,
//   EditorDirector_Hooks.cs:14-26), without a reset: an undecided mission is decided there, a
//   decided one can only turn multiplayer. The two save-load steps are called by
//   Systems/MissionLifecycle.cs (OnSaveLoaded, ConfirmAfterSaveLoad) right before it builds the
//   mission state. The mission is multiplayer if ANY of these Script Extender (SE v2.14.1)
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
// LOGGING: one line per mission start with the decision and the three source values, and one
//   line when OnUnloadMap clears a decided mission (evidence for the save-load ordering below).
//
// AI AGENT NOTES:
// - Initialize BEFORE the systems (Plugin.cs) so the decision exists before their handlers.
// - Every gold change and every scaled-cost write must check WritesAllowed immediately before
//   writing. The only exceptions are ProductionCostSystem's two restore paths (see WHY above).
// - Undecided (no mission start seen since the last OnUnloadMap) blocks writes too.
// - Save-load ordering: SE raises OnLoadSave Pre, calls the game's DLL_LoadSaveGame, then raises
//   OnLoadSave Post (BulkMapLoaderDetours.cs:178-185). That the game's unload of the previous
//   map (OnUnloadMap) happens inside DLL_LoadSaveGame, so before Post and not after it, is
//   [unverified]: no log of a single-player save load has been read yet. If the unload came after
//   Post, the decision made there would be cleared; the OnPostLoad decision (Unity post-loading,
//   after the native load) restores it, and Systems/MissionLifecycle.cs builds the mission state
//   again at that point when the unload has cleared it. Without OnPostLoad (SE before 2.9.0) the mission would stay
//   Undecided (fail closed, mod inactive). The "Map unload" log line shows the real order.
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
            MapLoaderR3EventHooks.OnUnloadMap.Observable
                .Where(a => a.Phase == EventHookPhase.Pre)
                .Subscribe(_ => OnUnloadMap());
            // OnLoadSave Post and OnPostLoad: Systems/MissionLifecycle.cs calls OnSaveLoaded and
            // ConfirmAfterSaveLoad, so the decision always comes right before its build.

            Plugin.Logger.LogInfo("[Multiplayer] Initialized: inactive in multiplayer games, decided once per mission.");
        }

        private static void OnUnloadMap()
        {
            // Read before the reset: the line shows which mission's decision this unload ends.
            // Once per map unload, only when a mission was decided.
            if (_gate.IsDecided)
                Plugin.Logger.LogInfo(
                    $"[Multiplayer] Map unload: decision for the ended mission cleared (was {(_gate.IsMultiplayer ? "multiplayer" : "single-player")}).");
            _gate.Reset();
        }

        private static void OnStartMap(MapStartEventArgs args)
        {
            // Pre is the first event of a mission start: forget the previous mission. Post adds
            // the same evidence again (covers a start whose Pre was not seen); it can only turn
            // single-player into multiplayer, never the reverse. A start handler raises no
            // OnUnloadMap for the map it replaces (SE suppresses it while the start runs,
            // BulkMapLoaderDetours.cs:248-250, 281-287, 318-323), so this Reset is what makes a
            // restart or the next campaign mission a new mission with its own log line.
            if (args.Phase == EventHookPhase.Pre) _gate.Reset();
            Decide(args.bMultiplayerSave != 0);
        }

        /// <summary>OnLoadSave Post (not an editor map): a single-player save load starts a new mission.</summary>
        internal static void OnSaveLoaded()
        {
            _gate.Reset();
            Decide(false); // DLL_LoadSaveGame carries no multiplayer-save flag; roster and SE flag decide
        }

        /// <summary>
        /// OnPostLoad Post of a save: decides an undecided mission (for example after an unload that
        /// came after OnLoadSave Post); a decided one can only turn multiplayer (no reset).
        /// </summary>
        /// <returns>True when a single-player decision turned multiplayer here (the caller puts back what was written).</returns>
        internal static bool ConfirmAfterSaveLoad()
        {
            bool wasSingle = _gate.WritesAllowed;
            Decide(false);
            return wasSingle && _gate.IsMultiplayer;
        }

        /// <summary>
        /// Multiplayer evidence from another source (APIShared's real-multiplayer verdict, only with
        /// UseApiSharedLifecycle on; Systems/ApiSharedLifecycleAdapter.cs). It can only make the
        /// mission multiplayer (inactive), never single-player.
        /// </summary>
        /// <returns>True when a single-player mission turned multiplayer here (the caller puts back what was written).</returns>
        internal static bool ObserveExternalMultiplayer(string source)
        {
            bool wasSingle = _gate.WritesAllowed;
            if (_gate.Observe(true))
                Plugin.Logger.LogWarning(
                    $"[Multiplayer] {source} reports a real multiplayer game (this mission was {(wasSingle ? "single-player" : "undecided")}): " +
                    "Crusader DE Handicap is inactive for the rest of the mission.");
            return wasSingle;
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

            // Observe returns true only when the state changed since the last Reset (the first
            // decision of the mission, or single-player turned multiplayer): log exactly then.
            if (!_gate.Observe(MissionGate.DecideMultiplayer(seMultiplayer, multiplayerSave, networkPlayers)))
                return;

            string sources = $"network players={(networkPlayers < 0 ? "unknown" : networkPlayers.ToString())}, " +
                             $"SE multiplayer flag={seMultiplayer}, multiplayer save={multiplayerSave}";
            if (_gate.IsMultiplayer)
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
