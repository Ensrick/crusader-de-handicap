// Stand-ins for the public APIShared types that Core/ApiSharedLifecycle.cs reaches by reflection.
// Names, namespaces and member shapes follow APIShared 0.9.2 / 0.73.4 (src/Missions/
// MissionLifecycleContracts.cs, src/Core/Contracts.cs, src/Core/ModApiClient.cs); the behaviour is
// reduced to what the tests drive (availability, registration, publishing, replay).
using System;
using System.Collections.Generic;
using APIShared.GameModes;

namespace APIShared.GameModes
{
    public readonly struct GameModeSnapshot
    {
        public GameModeSnapshot(bool realMultiplayer) { IsRealMultiplayer = realMultiplayer; }
        public bool IsRealMultiplayer { get; }
    }
}

namespace APIShared
{
    public enum MissionStartKind { NewGame, LoadedSave, EditorCreated, EditorLoaded }
    public enum MissionLifecycleKind { Initialization, Start, End }
    public enum MissionEndReason { None, Replaced, Unloaded, SceneChanged, Failed, Exception, ApplicationExit }
    public enum NativeCapabilityState { Pending, Available, ValidationFailed, Faulted }

    public sealed class NativeCapabilityDiagnostic
    {
        public NativeCapabilityDiagnostic(NativeCapabilityState state, string reason) { State = state; Reason = reason; }
        public NativeCapabilityState State { get; }
        public string Reason { get; }
    }

    public sealed class MissionContext
    {
        public MissionContext(long id, MissionStartKind kind, GameModeSnapshot mode) { SessionId = id; StartKind = kind; Mode = mode; }
        public long SessionId { get; }
        public MissionStartKind StartKind { get; }
        public GameModeSnapshot Mode { get; }
        public bool IsEditor => StartKind == MissionStartKind.EditorCreated || StartKind == MissionStartKind.EditorLoaded;
    }

    public sealed class MissionLifecycleNotification
    {
        public MissionLifecycleNotification(MissionContext context, MissionLifecycleKind kind,
                                            MissionEndReason reason = MissionEndReason.None, bool replay = false)
        { Context = context; Kind = kind; EndReason = reason; IsReplay = replay; }
        public MissionContext Context { get; }
        public MissionLifecycleKind Kind { get; }
        public MissionEndReason EndReason { get; }
        public bool IsReplay { get; }
    }

    public interface IMissionLifecycleCapability
    {
        MissionContext Current { get; }
        bool TryRegisterObserver(string registrationId, Action<MissionLifecycleNotification> onStart,
            Action<MissionLifecycleNotification> onEnd, Action<MissionLifecycleNotification> onInitialization,
            out NativeCapabilityDiagnostic diagnostic);
    }

    public sealed class ModApiClient
    {
        internal ModApiClient(string ownerGuid) { OwnerGuid = ownerGuid; }
        public string OwnerGuid { get; }

        public bool TryGetMissionLifecycle(out IMissionLifecycleCapability capability, out NativeCapabilityDiagnostic diagnostic)
        {
            ApiShared.LastOwner = OwnerGuid;
            if (!ApiShared.LifecycleAvailable)
            {
                capability = null;
                diagnostic = new NativeCapabilityDiagnostic(NativeCapabilityState.Faulted, "lifecycle hooks missing");
                return false;
            }
            capability = ApiShared.Lifecycle;
            diagnostic = new NativeCapabilityDiagnostic(NativeCapabilityState.Available, "lifecycle ready");
            return true;
        }
    }

    public static class ApiShared
    {
        internal static bool LifecycleAvailable;
        internal static FakeLifecycle Lifecycle;
        internal static string LastOwner;

        internal static void Reset()
        {
            LifecycleAvailable = true;
            Lifecycle = new FakeLifecycle();
            LastOwner = null;
        }

        public static ModApiClient ForMod(string ownerGuid) => new ModApiClient(ownerGuid);
    }

    internal sealed class FakeLifecycle : IMissionLifecycleCapability
    {
        internal sealed class Observer
        {
            internal Action<MissionLifecycleNotification> OnStart, OnEnd, OnInitialization;
        }

        internal readonly Dictionary<string, Observer> Observers = new Dictionary<string, Observer>();
        internal bool RefuseRegistration;
        internal MissionLifecycleNotification ReplayOnRegister;

        public MissionContext Current => null;

        public bool TryRegisterObserver(string registrationId, Action<MissionLifecycleNotification> onStart,
            Action<MissionLifecycleNotification> onEnd, Action<MissionLifecycleNotification> onInitialization,
            out NativeCapabilityDiagnostic diagnostic)
        {
            if (RefuseRegistration || Observers.ContainsKey(registrationId) || (onStart == null && onEnd == null && onInitialization == null))
            {
                diagnostic = new NativeCapabilityDiagnostic(NativeCapabilityState.ValidationFailed,
                    "Registration requires the Unity thread and a unique owner-local ID.");
                return false;
            }
            Observers[registrationId] = new Observer { OnStart = onStart, OnEnd = onEnd, OnInitialization = onInitialization };
            if (ReplayOnRegister != null) onStart?.Invoke(ReplayOnRegister);   // APIShared replays a ready session before returning
            diagnostic = new NativeCapabilityDiagnostic(NativeCapabilityState.Available, "Mission observer registered.");
            return true;
        }

        /// <summary>Routes like APIShared: Start to onStart, End to onEnd, the rest to onInitialization.</summary>
        internal void Publish(MissionLifecycleNotification n)
        {
            foreach (Observer o in Observers.Values)
            {
                if (n.Kind == MissionLifecycleKind.Start) o.OnStart?.Invoke(n);
                else if (n.Kind == MissionLifecycleKind.End) o.OnEnd?.Invoke(n);
                else o.OnInitialization?.Invoke(n);
            }
        }
    }
}

// API shapes that lack what the adapter needs.
namespace ApiSharedShapes.NoForMod
{
    public static class ApiShared { }
}

namespace ApiSharedShapes.NoLifecycle
{
    public sealed class Client { }

    public static class ApiShared
    {
        public static Client ForMod(string ownerGuid) => new Client();
    }
}
