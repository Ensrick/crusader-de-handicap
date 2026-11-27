// Core/ApiSharedLifecycle.cs
//
// PURPOSE: The optional APIShared mission lifecycle, used without a compile-time reference to
//   APIShared (Systems/ApiSharedLifecycleAdapter.cs, switch UseApiSharedLifecycle, default off).
//   - ApiSharedLifecycleBinding finds APIShared's public lifecycle API by reflection and registers
//     one observer. Every type it needs is reached from the entry type APIShared.ApiShared, so the
//     same code runs against APIShared 0.9.2 and 0.73.4 (same public surface at both; see
//     docs/APISHARED_ADOPTION.md). Anything missing or refused is a "false" with a reason, never
//     an exception, and the mod then keeps the Script Extender path alone.
//   - LifecycleRules decides what a notification means for the mod.
//
// APISHARED SURFACE USED (src/Missions/MissionLifecycleContracts.cs, src/Core/Contracts.cs,
//   src/Core/ModApiClient.cs at APIShared 0.9.2 and 0.73.4):
//   ApiShared.ForMod(string) -> ModApiClient
//   ModApiClient.TryGetMissionLifecycle(out IMissionLifecycleCapability, out NativeCapabilityDiagnostic)
//   IMissionLifecycleCapability.TryRegisterObserver(string, Action<N> onStart, Action<N> onEnd,
//       Action<N> onInitialization, out NativeCapabilityDiagnostic)   (Unity thread only)
//   N = MissionLifecycleNotification: Kind, Context, EndReason, IsReplay
//   MissionContext: SessionId, StartKind, IsEditor, Mode; GameModeSnapshot: IsRealMultiplayer
//   Enum values are compared by name, so a renumbered enum still reads right.
//
// PURE LOGIC: no BepInEx, Unity or Script Extender types; unit tests in
//   tests/CrusaderDEHandicap.Tests/ApiSharedLifecycleTests.cs run it against stand-in types.
//
using System;
using System.Reflection;

namespace CrusaderDEHandicap.Core
{
    /// <summary>One APIShared mission lifecycle notification as the mod reads it.</summary>
    internal struct LifecycleEvent
    {
        /// <summary>"Initialization", "Start" or "End"; null when unreadable.</summary>
        internal string Kind;
        /// <summary>"NewGame", "LoadedSave", "EditorCreated" or "EditorLoaded"; null when unreadable.</summary>
        internal string StartKind;
        /// <summary>"None", "Replaced", "Unloaded", "SceneChanged", "Failed", "Exception", "ApplicationExit"; null when unreadable.</summary>
        internal string EndReason;
        /// <summary>APIShared's session id; -1 when unreadable.</summary>
        internal long SessionId;
        internal bool IsEditor;
        internal bool IsReplay;
        /// <summary>APIShared's real-multiplayer verdict for the mission; null when unreadable.</summary>
        internal bool? RealMultiplayer;
    }

    [Flags]
    internal enum LifecycleAction
    {
        None = 0,
        /// <summary>Build the mission state again (Systems/MissionLifecycle.Build; idempotent).</summary>
        Build = 1,
        /// <summary>A save load ended without success: close the upkeep load window (Core/SavedRecordSlot.cs).</summary>
        CloseLoadWindow = 2,
        /// <summary>APIShared says real multiplayer: the mod must be inactive for this mission.</summary>
        Multiplayer = 4,
    }

    internal static class LifecycleRules
    {
        /// <summary>
        /// Start of a new game or a loaded save (not the editor): build. Start with real multiplayer:
        /// multiplayer evidence (it can only switch the mod off). End of a save load that failed or
        /// threw: close the load window. Everything else (initialization checkpoints, other ends,
        /// unreadable notifications) changes nothing.
        /// </summary>
        internal static LifecycleAction Decide(LifecycleEvent e)
        {
            LifecycleAction action = LifecycleAction.None;
            if (e.Kind == "Start")
            {
                if (e.RealMultiplayer == true) action |= LifecycleAction.Multiplayer;
                if (!e.IsEditor && (e.StartKind == "NewGame" || e.StartKind == "LoadedSave")) action |= LifecycleAction.Build;
            }
            else if (e.Kind == "End")
            {
                if (e.StartKind == "LoadedSave" && (e.EndReason == "Failed" || e.EndReason == "Exception"))
                    action |= LifecycleAction.CloseLoadWindow;
            }
            return action;
        }
    }

    /// <summary>One registered observer of APIShared's mission lifecycle, bound by reflection.</summary>
    internal sealed class ApiSharedLifecycleBinding
    {
        /// <summary>Full name of APIShared's static entry type.</summary>
        internal const string EntryTypeName = "APIShared.ApiShared";

        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public;

        private readonly Action<LifecycleEvent> _sink;
        private readonly Action<Exception> _onError;
        private PropertyInfo _kind, _context, _endReason, _isReplay;
        private PropertyInfo _sessionId, _startKind, _isEditor, _mode, _realMultiplayer;

        private ApiSharedLifecycleBinding(Action<LifecycleEvent> sink, Action<Exception> onError)
        {
            _sink = sink;
            _onError = onError;
        }

        /// <summary>
        /// Registers one observer (Start and End) with APIShared's mission lifecycle. Must run on the
        /// Unity thread (APIShared refuses other threads). APIShared may replay a ready session's
        /// Start into <paramref name="sink"/> before this returns. <paramref name="sink"/> runs on
        /// APIShared's publisher thread; an exception from it goes to <paramref name="onError"/> and
        /// never back into APIShared.
        /// </summary>
        /// <param name="entryType">APIShared.ApiShared from the loaded APIShared assembly; null when not found.</param>
        /// <param name="detail">What was registered, or why not.</param>
        internal static bool TryRegister(Type entryType, string ownerGuid, string registrationId,
                                         Action<LifecycleEvent> sink, Action<Exception> onError, out string detail)
        {
            if (sink == null) throw new ArgumentNullException(nameof(sink));
            if (entryType == null) { detail = "type " + EntryTypeName + " not found"; return false; }

            MethodInfo forMod = entryType.GetMethod("ForMod", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string) }, null);
            if (forMod == null) { detail = EntryTypeName + ".ForMod(string) not found"; return false; }
            object client = forMod.Invoke(null, new object[] { ownerGuid });
            if (client == null) { detail = EntryTypeName + ".ForMod returned null"; return false; }

            MethodInfo tryGet = FindMethod(client.GetType(), "TryGetMissionLifecycle", 2);
            if (tryGet == null || !AllOut(tryGet)) { detail = "ModApiClient.TryGetMissionLifecycle(out, out) not found"; return false; }
            object[] getArgs = new object[2];
            bool got = tryGet.Invoke(client, getArgs) is bool b && b;
            object capability = getArgs[0];
            if (!got || capability == null) { detail = "APIShared did not provide its mission lifecycle (" + Describe(getArgs[1]) + ")"; return false; }

            Type capabilityType = tryGet.GetParameters()[0].ParameterType.GetElementType();
            MethodInfo register = capabilityType == null ? null : FindMethod(capabilityType, "TryRegisterObserver", 5);
            if (register == null) { detail = "IMissionLifecycleCapability.TryRegisterObserver (5 parameters) not found"; return false; }
            ParameterInfo[] p = register.GetParameters();
            Type callbackType = p[1].ParameterType;
            if (p[0].ParameterType != typeof(string) || !p[4].ParameterType.IsByRef || !callbackType.IsGenericType ||
                callbackType.GetGenericTypeDefinition() != typeof(Action<>) || p[2].ParameterType != callbackType || p[3].ParameterType != callbackType)
            { detail = "TryRegisterObserver has an unknown signature"; return false; }
            Type notificationType = callbackType.GetGenericArguments()[0];

            var binding = new ApiSharedLifecycleBinding(sink, onError);
            if (!binding.BindReaders(notificationType, out detail)) return false;

            // Action<N> built for the runtime type N, forwarding to Receive(object).
            MethodInfo adapt = typeof(ApiSharedLifecycleBinding).GetMethod(nameof(Adapt), BindingFlags.Static | BindingFlags.NonPublic)
                                                                .MakeGenericMethod(notificationType);
            object callback = adapt.Invoke(null, new object[] { new Action<object>(binding.Receive) });

            object[] registerArgs = { registrationId, callback, callback, null, null };
            bool registered = register.Invoke(capability, registerArgs) is bool r && r;
            if (!registered) { detail = "APIShared refused the observer (" + Describe(registerArgs[4]) + ")"; return false; }
            detail = "observer '" + registrationId + "' registered (" + Describe(registerArgs[4]) + ")";
            return true;
        }

        private bool BindReaders(Type notificationType, out string detail)
        {
            _kind = notificationType.GetProperty("Kind", Instance);
            _context = notificationType.GetProperty("Context", Instance);
            _endReason = notificationType.GetProperty("EndReason", Instance);
            _isReplay = notificationType.GetProperty("IsReplay", Instance);
            if (_kind == null || _context == null) { detail = notificationType.Name + " has no Kind or Context"; return false; }

            Type contextType = _context.PropertyType;
            _startKind = contextType.GetProperty("StartKind", Instance);
            _sessionId = contextType.GetProperty("SessionId", Instance);
            _isEditor = contextType.GetProperty("IsEditor", Instance);
            _mode = contextType.GetProperty("Mode", Instance);
            if (_startKind == null) { detail = contextType.Name + " has no StartKind"; return false; }
            _realMultiplayer = _mode?.PropertyType.GetProperty("IsRealMultiplayer", Instance);
            detail = null;
            return true;
        }

        private static Action<T> Adapt<T>(Action<object> receive) => notification => receive(notification);

        private void Receive(object notification)
        {
            try { _sink(Read(notification)); }
            catch (Exception ex)
            {
                try { _onError?.Invoke(ex); } catch { /* never throw into APIShared */ }
            }
        }

        /// <summary>Reads a notification. Exposed for tests; missing members give the "unreadable" values.</summary>
        internal LifecycleEvent Read(object notification)
        {
            var e = new LifecycleEvent { SessionId = -1 };
            if (notification == null) return e;
            e.Kind = _kind.GetValue(notification, null)?.ToString();
            e.EndReason = _endReason?.GetValue(notification, null)?.ToString();
            e.IsReplay = _isReplay != null && _isReplay.GetValue(notification, null) is bool replay && replay;

            object context = _context.GetValue(notification, null);
            if (context == null) return e;
            e.StartKind = _startKind.GetValue(context, null)?.ToString();
            e.IsEditor = _isEditor != null
                ? _isEditor.GetValue(context, null) is bool editor && editor
                : e.StartKind != null && e.StartKind.StartsWith("Editor", StringComparison.Ordinal);
            if (_sessionId != null && _sessionId.GetValue(context, null) is long id) e.SessionId = id;
            object mode = _mode?.GetValue(context, null);
            if (mode != null && _realMultiplayer != null && _realMultiplayer.GetValue(mode, null) is bool mp) e.RealMultiplayer = mp;
            return e;
        }

        private static MethodInfo FindMethod(Type type, string name, int parameters)
        {
            foreach (MethodInfo m in type.GetMethods(Instance))
                if (m.Name == name && m.GetParameters().Length == parameters) return m;
            return null;
        }

        private static bool AllOut(MethodInfo m)
        {
            foreach (ParameterInfo p in m.GetParameters())
                if (!p.ParameterType.IsByRef) return false;
            return true;
        }

        /// <summary>NativeCapabilityDiagnostic as "State: Reason" (both read by name), else its text.</summary>
        internal static string Describe(object diagnostic)
        {
            if (diagnostic == null) return "no diagnostic";
            try
            {
                Type t = diagnostic.GetType();
                object state = t.GetProperty("State", Instance)?.GetValue(diagnostic, null);
                object reason = t.GetProperty("Reason", Instance)?.GetValue(diagnostic, null);
                if (state != null || reason != null) return state + ": " + reason;
                return diagnostic.ToString();
            }
            catch (Exception ex) { return "diagnostic unreadable: " + ex.Message; }
        }
    }
}
