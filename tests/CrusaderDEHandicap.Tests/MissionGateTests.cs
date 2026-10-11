using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class MissionGateTests
    {
        [Fact]
        public void NoMissionStarted_BlocksWrites()
        {
            var gate = new MissionGate();
            Assert.False(gate.IsDecided);
            Assert.False(gate.WritesAllowed);
            Assert.False(gate.IsMultiplayer);
        }

        [Fact]
        public void SinglePlayerMission_AllowsWrites_AndReportsOnce()
        {
            var gate = new MissionGate();
            Assert.True(gate.Observe(false));   // first decision: caller logs
            Assert.True(gate.WritesAllowed);
            Assert.False(gate.Observe(false));  // Post phase, same verdict: no second log line
            Assert.True(gate.WritesAllowed);
        }

        [Fact]
        public void MultiplayerMission_BlocksWrites_AndReportsOnce()
        {
            var gate = new MissionGate();
            Assert.True(gate.Observe(true));
            Assert.True(gate.IsMultiplayer);
            Assert.False(gate.WritesAllowed);
            Assert.False(gate.Observe(true));
        }

        [Fact]
        public void Multiplayer_IsFinalForTheMission()
        {
            var gate = new MissionGate();
            gate.Observe(true);
            Assert.False(gate.Observe(false));  // later "single-player" evidence never re-enables writes
            Assert.True(gate.IsMultiplayer);
            Assert.False(gate.WritesAllowed);
        }

        [Fact]
        public void SinglePlayer_CanStillTurnIntoMultiplayer()
        {
            var gate = new MissionGate();
            gate.Observe(false);
            Assert.True(gate.Observe(true));    // safety net: the change is reported
            Assert.False(gate.WritesAllowed);
        }

        [Fact]
        public void Reset_StartsTheNextMissionUndecided()
        {
            var gate = new MissionGate();
            gate.Observe(true);
            gate.Reset();
            Assert.False(gate.IsDecided);
            Assert.False(gate.WritesAllowed);
            Assert.True(gate.Observe(false));   // a following single-player mission is active again
            Assert.True(gate.WritesAllowed);
        }

        [Fact]
        public void SameVerdictNextMission_ReportsAgain()
        {
            // A restart or the next campaign mission raises no OnUnloadMap; the Reset at
            // OnStartMap Pre alone must make it a new mission with its own log line.
            var gate = new MissionGate();
            Assert.True(gate.Observe(false));
            gate.Reset();                       // OnStartMap Pre of the restarted mission
            Assert.True(gate.Observe(false));   // reported again
            Assert.False(gate.Observe(false));  // its Post phase: not reported twice
            Assert.True(gate.WritesAllowed);
        }

        [Fact]
        public void SinglePlayerThenMultiplayerMission_IsDecidedPerMission()
        {
            var gate = new MissionGate();
            gate.Observe(false);
            Assert.True(gate.WritesAllowed);
            gate.Reset();                       // OnUnloadMap Pre / next OnStartMap Pre
            Assert.True(gate.Observe(true));
            Assert.False(gate.WritesAllowed);
        }

        [Theory]
        [InlineData(0UL, false, false)]                  // single-player skirmish slot placeholder
        [InlineData(1000UL, false, false)]               // still placeholder range
        [InlineData(1001UL, false, true)]
        [InlineData(76561198000000000UL, false, true)]   // a real Steam ID
        [InlineData(76561198000000000UL, true, false)]   // skirmish AI slot in a multiplayer lobby
        public void IsNetworkPlayer(ulong steamId, bool skirmishAI, bool expected)
        {
            Assert.Equal(expected, MissionGate.IsNetworkPlayer(steamId, skirmishAI));
        }

        [Theory]
        [InlineData(false, false, 0, false)]  // single player: no source says multiplayer
        [InlineData(true, false, 0, true)]    // SE flag alone (host, or the game is running)
        [InlineData(false, true, 0, true)]    // multiplayer save load
        [InlineData(false, false, 2, true)]   // roster: joining client before the SE flag is set
        [InlineData(false, false, 1, true)]   // host alone with AI in a multiplayer lobby
        [InlineData(false, false, -1, true)]  // roster unreadable: fail closed
        public void DecideMultiplayer(bool seFlag, bool mpSave, int networkPlayers, bool expected)
        {
            Assert.Equal(expected, MissionGate.DecideMultiplayer(seFlag, mpSave, networkPlayers));
        }
    }
}
