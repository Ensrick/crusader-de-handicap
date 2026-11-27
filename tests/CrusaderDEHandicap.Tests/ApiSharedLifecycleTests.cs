using System;
using System.Collections.Generic;
using APIShared;
using APIShared.GameModes;
using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    // The stand-in APIShared (ApiSharedFakes.cs) keeps static state: these tests run one at a time.
    [Collection("ApiSharedFakes")]
    public class ApiSharedLifecycleTests
    {
        private readonly List<LifecycleEvent> _events = new List<LifecycleEvent>();
        private readonly List<Exception> _errors = new List<Exception>();

        public ApiSharedLifecycleTests() => APIShared.ApiShared.Reset();

        private bool Register(Type entry, out string detail) =>
            ApiSharedLifecycleBinding.TryRegister(entry, "CrusaderDEHandicap", "mission-state", _events.Add, _errors.Add, out detail);

        private static MissionLifecycleNotification Note(MissionLifecycleKind kind, MissionStartKind start, long session = 1,
            bool realMultiplayer = false, MissionEndReason reason = MissionEndReason.None, bool replay = false) =>
            new MissionLifecycleNotification(new MissionContext(session, start, new GameModeSnapshot(realMultiplayer)), kind, reason, replay);

        // ---- Binding ----

        [Fact]
        public void Registers_OneObserver_ForStartAndEnd_UnderTheModsGuid()
        {
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            Assert.Contains("mission-state", detail);
            Assert.Equal("CrusaderDEHandicap", APIShared.ApiShared.LastOwner);
            FakeLifecycle.Observer o = APIShared.ApiShared.Lifecycle.Observers["mission-state"];
            Assert.NotNull(o.OnStart);
            Assert.NotNull(o.OnEnd);
            Assert.Null(o.OnInitialization);   // initialization checkpoints are never needed
        }

        [Fact]
        public void Start_IsReadByName_AndMeansBuild()
        {
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            APIShared.ApiShared.Lifecycle.Publish(Note(MissionLifecycleKind.Start, MissionStartKind.NewGame, session: 7));

            LifecycleEvent e = Assert.Single(_events);
            Assert.Equal("Start", e.Kind);
            Assert.Equal("NewGame", e.StartKind);
            Assert.Equal(7, e.SessionId);
            Assert.False(e.IsEditor);
            Assert.False(e.IsReplay);
            Assert.Equal((bool?)false, e.RealMultiplayer);
            Assert.Equal("None", e.EndReason);
            Assert.Equal(LifecycleAction.Build, LifecycleRules.Decide(e));
        }

        [Fact]
        public void End_CarriesItsReason()
        {
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            APIShared.ApiShared.Lifecycle.Publish(Note(MissionLifecycleKind.End, MissionStartKind.LoadedSave, reason: MissionEndReason.Failed));
            LifecycleEvent e = Assert.Single(_events);
            Assert.Equal("End", e.Kind);
            Assert.Equal("Failed", e.EndReason);
            Assert.Equal(LifecycleAction.CloseLoadWindow, LifecycleRules.Decide(e));
        }

        [Fact]
        public void ReplayDuringRegistration_IsDelivered()
        {
            APIShared.ApiShared.Lifecycle.ReplayOnRegister = Note(MissionLifecycleKind.Start, MissionStartKind.LoadedSave, session: 3, replay: true);
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            LifecycleEvent e = Assert.Single(_events);
            Assert.True(e.IsReplay);
            Assert.Equal("LoadedSave", e.StartKind);
            Assert.Equal(LifecycleAction.Build, LifecycleRules.Decide(e));
        }

        [Fact]
        public void LifecycleUnavailable_IsFalse_WithAPISharedsReason()
        {
            APIShared.ApiShared.LifecycleAvailable = false;
            Assert.False(Register(typeof(APIShared.ApiShared), out string detail));
            Assert.Contains("Faulted", detail);
            Assert.Contains("lifecycle hooks missing", detail);
        }

        [Fact]
        public void RefusedRegistration_IsFalse_WithAPISharedsReason()
        {
            APIShared.ApiShared.Lifecycle.RefuseRegistration = true;
            Assert.False(Register(typeof(APIShared.ApiShared), out string detail));
            Assert.Contains("ValidationFailed", detail);
            Assert.Contains("Unity thread", detail);
        }

        [Fact]
        public void MissingEntryType_IsFalse()
        {
            Assert.False(Register(null, out string detail));
            Assert.Contains(ApiSharedLifecycleBinding.EntryTypeName, detail);
        }

        [Fact]
        public void ApiWithoutForMod_IsFalse()
        {
            Assert.False(Register(typeof(ApiSharedShapes.NoForMod.ApiShared), out string detail));
            Assert.Contains("ForMod", detail);
        }

        [Fact]
        public void ApiWithoutMissionLifecycle_IsFalse()
        {
            Assert.False(Register(typeof(ApiSharedShapes.NoLifecycle.ApiShared), out string detail));
            Assert.Contains("TryGetMissionLifecycle", detail);
        }

        [Fact]
        public void AFailingHandler_GoesToOnError_AndNeverBackIntoAPIShared()
        {
            var errors = new List<Exception>();
            Assert.True(ApiSharedLifecycleBinding.TryRegister(typeof(APIShared.ApiShared), "CrusaderDEHandicap", "mission-state",
                _ => throw new InvalidOperationException("boom"), errors.Add, out string detail), detail);
            APIShared.ApiShared.Lifecycle.Publish(Note(MissionLifecycleKind.Start, MissionStartKind.NewGame));   // must not throw
            Exception ex = Assert.Single(errors);
            Assert.Equal("boom", ex.Message);
        }

        [Fact]
        public void ANotificationWithoutContext_ReadsAsUnknown_AndDoesNothing()
        {
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            APIShared.ApiShared.Lifecycle.Publish(new MissionLifecycleNotification(null, MissionLifecycleKind.Start));
            LifecycleEvent e = Assert.Single(_events);
            Assert.Null(e.StartKind);
            Assert.Equal(-1, e.SessionId);
            Assert.Null(e.RealMultiplayer);
            Assert.Equal(LifecycleAction.None, LifecycleRules.Decide(e));
        }

        [Fact]
        public void RealMultiplayerStart_IsBuildPlusMultiplayerEvidence()
        {
            Assert.True(Register(typeof(APIShared.ApiShared), out string detail), detail);
            APIShared.ApiShared.Lifecycle.Publish(Note(MissionLifecycleKind.Start, MissionStartKind.NewGame, realMultiplayer: true));
            LifecycleEvent e = Assert.Single(_events);
            Assert.Equal((bool?)true, e.RealMultiplayer);
            Assert.Equal(LifecycleAction.Build | LifecycleAction.Multiplayer, LifecycleRules.Decide(e));
        }

        // ---- Rules ----

        // multiplayer: -1 unknown, 0 false, 1 true. expected: LifecycleAction flags (1 Build, 2 CloseLoadWindow, 4 Multiplayer)
        [Theory]
        [InlineData("Start", "NewGame", false, null, 0, 1)]
        [InlineData("Start", "LoadedSave", false, null, 0, 1)]
        [InlineData("Start", "LoadedSave", false, null, -1, 1)]
        [InlineData("Start", "EditorCreated", true, null, 0, 0)]
        [InlineData("Start", "EditorLoaded", true, null, 0, 0)]
        [InlineData("Start", "NewGame", true, null, 0, 0)]            // IsEditor wins
        [InlineData("Start", "LoadedSave", false, null, 1, 3)]
        [InlineData("Start", null, false, null, 1, 4)]
        [InlineData("Start", "Unknown", false, null, 0, 0)]
        [InlineData("End", "LoadedSave", false, "Failed", 0, 2)]
        [InlineData("End", "LoadedSave", false, "Exception", 0, 2)]
        [InlineData("End", "LoadedSave", false, "Replaced", 0, 0)]
        [InlineData("End", "LoadedSave", false, "Unloaded", 0, 0)]
        [InlineData("End", "NewGame", false, "Failed", 0, 0)]
        [InlineData("End", "LoadedSave", false, "Failed", 1, 2)]   // end: no multiplayer evidence
        [InlineData("Initialization", "NewGame", false, null, 1, 0)]
        [InlineData(null, "NewGame", false, null, 1, 0)]
        public void Decide(string kind, string startKind, bool editor, string endReason, int multiplayer, int expected)
        {
            var e = new LifecycleEvent
            {
                Kind = kind, StartKind = startKind, IsEditor = editor, EndReason = endReason, SessionId = 1,
                RealMultiplayer = multiplayer < 0 ? (bool?)null : multiplayer > 0,
            };
            Assert.Equal((LifecycleAction)expected, LifecycleRules.Decide(e));
        }

        [Fact]
        public void Describe_ReadsStateAndReason_OrFallsBack()
        {
            Assert.Equal("Faulted: x", ApiSharedLifecycleBinding.Describe(new NativeCapabilityDiagnostic(NativeCapabilityState.Faulted, "x")));
            Assert.Equal("no diagnostic", ApiSharedLifecycleBinding.Describe(null));
            Assert.Equal("plain", ApiSharedLifecycleBinding.Describe("plain"));
        }
    }
}
