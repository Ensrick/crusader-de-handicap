// Core/MissionGate.cs
//
// PURPOSE: The per-mission multiplayer decision. Both handicap systems change simulation state
//   (player gold, the building cost table) on the local machine only, so in a multiplayer game
//   they must change nothing at all. This class holds that decision for the current mission.
//
// PURE LOGIC: no game, BepInEx or Script Extender types, so it is unit tested without the game
//   (tests/CrusaderDEHandicap.Tests). The SE-facing adapter is Systems/MultiplayerGuard.cs.
//
// STATE (one value per mission):
//   Undecided -> no mission has started since the last unload. Writes are NOT allowed.
//   Single    -> single-player mission. Writes allowed.
//   Multi     -> multiplayer mission. Writes never allowed for the rest of the mission.
//   Observe() can move Undecided -> Single/Multi and Single -> Multi, never Multi -> Single,
//   so later evidence can only make the mod more conservative, never less.
//
// AI AGENT NOTES:
// - Reset() is called at every mission start (OnStartMap Pre, single-player OnLoadSave Post)
//   and at OnUnloadMap Pre.
// - Threads: Reset() and the mission-start Observe() run from the map lifecycle events (mission
//   start, save load, unload). The state is also read, and MultiplayerGuard.WritesAllowed can
//   call Observe(true), from building and unit events, which can come from the game's
//   simulation thread. That write can only move the state to Multi, so a race with a lifecycle
//   Reset/Observe ends either in Multi (inactive) or in the new mission's own decision, never
//   in a wrong Single. Hence volatile and no lock.
// - No allocation anywhere: these members are called from per-event handlers.
//
namespace CrusaderDEHandicap.Core
{
    internal sealed class MissionGate
    {
        private const int Undecided = 0;
        private const int Single    = 1;
        private const int Multi     = 2;

        /// <summary>
        /// Steam IDs at or below this value are placeholders, not network players: single-player
        /// skirmish roster entries carry 0. Same rule as the game's own start handshake and as
        /// APIShared (src/GameModes/MissionModePolicy.cs): a network peer has a Steam ID above
        /// 1000 and no skirmish-AI flag.
        /// </summary>
        internal const ulong MaxPlaceholderSteamId = 1000;

        private volatile int _state = Undecided;

        /// <summary>True once a mission start has been observed since the last Reset.</summary>
        internal bool IsDecided => _state != Undecided;

        /// <summary>True when the current mission is a multiplayer game.</summary>
        internal bool IsMultiplayer => _state == Multi;

        /// <summary>
        /// True only for a decided single-player mission. Undecided means "no mission started",
        /// and nothing may be written then either.
        /// </summary>
        internal bool WritesAllowed => _state == Single;

        /// <summary>Forgets the decision: called when a mission ends or a new one starts.</summary>
        internal void Reset()
        {
            _state = Undecided;
        }

        /// <summary>
        /// Records the multiplayer evidence seen at this point of the mission.
        /// </summary>
        /// <returns>
        /// True when the state changed (first decision of the mission, or single-player turned
        /// into multiplayer). The caller logs exactly then, which gives one line per mission.
        /// </returns>
        internal bool Observe(bool multiplayer)
        {
            int next = multiplayer ? Multi : Single;
            int current = _state;
            if (current == Multi) return false;           // multiplayer is final for the mission
            if (current == next) return false;            // same verdict again
            _state = next;
            return true;
        }

        /// <summary>
        /// True for a roster entry that is a real network player: not a skirmish AI slot and a
        /// Steam ID above the placeholder range.
        /// </summary>
        internal static bool IsNetworkPlayer(ulong steamId, bool skirmishAI)
        {
            return !skirmishAI && steamId > MaxPlaceholderSteamId;
        }

        /// <summary>
        /// The mission is multiplayer when any one source says so. Each source is identical on
        /// every peer of a multiplayer game (see Systems/MultiplayerGuard.cs for why); together
        /// they cover a new multiplayer game, a multiplayer save load and the running game.
        /// </summary>
        /// <param name="seMultiplayerFlag">SE GameNetworkAPI.IsMultiplayerGame().</param>
        /// <param name="multiplayerSave">SE MapStartEventArgs.bMultiplayerSave != 0.</param>
        /// <param name="networkPlayers">
        /// Roster entries for which IsNetworkPlayer is true; negative when the roster could not be
        /// read, which counts as multiplayer (fail closed).
        /// </param>
        internal static bool DecideMultiplayer(bool seMultiplayerFlag, bool multiplayerSave, int networkPlayers)
        {
            return seMultiplayerFlag || multiplayerSave || networkPlayers != 0;
        }
    }
}
