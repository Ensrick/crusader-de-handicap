// Systems/UpkeepMessage.cs
//
// PURPOSE: Shows each army upkeep bill in game (since 1.3.8, GitLab #11): one line in the game's
//   message area at the top of the screen, for example "Army upkeep: 34 gold for 12 units".
//
// HOW: the game's own message line, HUD_MPChatMessages.recieveIngameChat(name, playerId, text,
//   seconds) (Assembly-CSharp, CrusaderDE/HUD_MPChatMessages.cs:47-77, game 2.8.2). The game uses it
//   for chat and for its own messages (ally requests, trades, scenario events) in skirmish and
//   multiplayer games (FatControler.cs:2324-2367); whether the line is drawn in a campaign mission is
//   [unverified]. It is UI code, so the call is queued for Unity's main thread with the Script
//   Extender's UnityMainThreadDispatcher.EnqueueStatic (API/UnityMainThreadDispatcher.cs:167, present
//   from SE v2.8.0 to v2.14.1), which never touches a Unity object from the simulation thread that bills.
//   Local only: nothing is sent to other players (and the mod bills nobody in multiplayer).
//
// SWITCH: [Army Upkeep] UpkeepMessage in CrusaderDEHandicap_Settings.cfg (default true).
//
using System;
using SHCDESE.API;

namespace CrusaderDEHandicap.Systems
{
    internal static class UpkeepMessage
    {
        private const string Sender = "Army upkeep";
        private const int Seconds = 20;
        private static volatile bool _failedOnce;

        /// <summary>Queues the bill's line for Unity's main thread. Safe to call from any thread.</summary>
        internal static void Show(int playerId, int gold, int units)
        {
            string text = $"{gold} gold for {units} unit{(units == 1 ? "" : "s")}";
            UnityMainThreadDispatcher.EnqueueStatic(() => ShowNow(playerId, text));
        }

        private static void ShowNow(int playerId, string text)
        {
            try
            {
                var hud = global::CrusaderDE.MainViewModel.Instance?.HUDMPChatMessages;
                if (hud == null) return; // no in-game HUD (the map is closing): the log line remains
                hud.recieveIngameChat(Sender, playerId, text, Seconds);
            }
            catch (Exception ex)
            {
                if (_failedOnce) return;
                _failedOnce = true;
                Plugin.Logger.LogWarning($"[ArmyUpkeepSystem] The upkeep message could not be shown in game ({ex.GetType().Name}: {ex.Message}); bills are still logged.");
            }
        }
    }
}
