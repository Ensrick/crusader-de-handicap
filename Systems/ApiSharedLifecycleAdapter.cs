// Systems/ApiSharedLifecycleAdapter.cs
//
// PURPOSE: Optional use of APIShared's mission lifecycle (since 1.3.10, plan item P6-02), switch
//   UseApiSharedLifecycle in CrusaderDEHandicap_Settings.cfg, DEFAULT OFF. The Script Extender path
//   (Systems/MissionLifecycle.cs, Systems/MultiplayerGuard.cs) runs unchanged either way; this only
//   adds to it:
//   - APIShared mission Start of a new game or a loaded save (not the editor): one more build of the
//     mission state (MissionLifecycle.Build, idempotent). It never marks the mission as built for
//     the Script Extender path, so that path rebuilds exactly when it did before.
//   - Start with APIShared's real-multiplayer verdict true: multiplayer evidence, which can only
//     switch the mod off for the mission (MultiplayerGuard.ObserveExternalMultiplayer).
//   - End of a save load that failed or threw: closes the upkeep load window at once
//     (ArmyUpkeepSystem.EndSaveLoadWindow; otherwise the window closes on the first tick after
//     OnLoadSave Post or after 60 ticks, Core/SavedRecordSlot.cs).
//
// SOFT DEPENDENCY: no compile-time reference to APIShared. Plugin.cs declares a BepInEx soft
//   dependency on "APIShared_Serp" (load order only); this class finds the loaded assembly through
//   BepInEx's plugin list and binds by reflection (Core/ApiSharedLifecycle.cs). Without APIShared,
//   with an APIShared that lacks the lifecycle, or with the switch off, it logs one line and the
//   mod works exactly as 1.3.9.
//
// THREADS: APIShared accepts the registration only on the Unity thread. The Script Extender runs the
//   mod's LibraryLoaded handler inside Plugin.Awake (Unity thread) when the library is already
//   loaded; otherwise the registration is posted to the Unity synchronization context captured in
//   Plugin.Awake (runs at the next Unity frame).
//   Notifications come on APIShared's publisher thread; every system the build touches locks its
//   own state, as for the Script Extender events.
//
using System;
using System.Reflection;
using System.Threading;
using BepInEx.Bootstrap;
using CrusaderDEHandicap.Config;
using CrusaderDEHandicap.Core;

namespace CrusaderDEHandicap.Systems
{
    internal static class ApiSharedLifecycleAdapter
    {
        internal const string ApiSharedGuid = "APIShared_Serp";
        private const string RegistrationId = "mission-state";

        private static int _unityThreadId = -1;
        private static SynchronizationContext _unityContext;
        private static Assembly _assembly;
        private static string _apiSharedVersion;
        private static volatile bool _active;

        /// <summary>True once the observer is registered with APIShared.</summary>
        internal static bool Active => _active;

        /// <summary>Plugin.Awake (Unity thread): remembers the thread and its synchronization context.</summary>
        internal static void CaptureUnityThread()
        {
            _unityThreadId = Thread.CurrentThread.ManagedThreadId;
            _unityContext = SynchronizationContext.Current;
        }

        /// <summary>Called last in Plugin.OnLibraryLoaded, after the Script Extender path is set up.</summary>
        internal static void Initialize()
        {
            FindApiShared();
            string installed = _apiSharedVersion == null ? "not loaded" : _apiSharedVersion;
            if (!HandicapConfig.UseApiSharedLifecycle)
            {
                Plugin.Logger.LogInfo($"[APIShared] Lifecycle adapter off (UseApiSharedLifecycle = false; APIShared {installed}): the Script Extender events build the mission state.");
                return;
            }
            if (_assembly == null)
            {
                Plugin.Logger.LogInfo("[APIShared] Lifecycle adapter on, but APIShared is not installed (not loaded): the Script Extender events build the mission state.");
                return;
            }
            if (Thread.CurrentThread.ManagedThreadId == _unityThreadId) Register("plugin start");
            else if (_unityContext != null) _unityContext.Post(_ => Register("the next Unity frame"), null);
            else Plugin.Logger.LogWarning("[APIShared] Lifecycle adapter on, but the mod started outside the Unity thread and has no Unity context to register from: the Script Extender events build the mission state.");
        }

        private static void FindApiShared()
        {
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(ApiSharedGuid, out BepInEx.PluginInfo info) || info == null) return;
                _apiSharedVersion = info.Metadata?.Version?.ToString() ?? "?";
                _assembly = info.Instance != null ? info.Instance.GetType().Assembly : null;
                if (_assembly == null)
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                        if (a.GetName().Name == "APIShared") { _assembly = a; break; }
            }
            catch (Exception ex)
            {
                _assembly = null;
                Plugin.Logger.LogWarning($"[APIShared] Could not look up APIShared ({ex.GetType().Name}: {ex.Message}).");
            }
        }

        private static void Register(string when)
        {
            string detail;
            bool ok;
            try
            {
                Type entry = _assembly.GetType(ApiSharedLifecycleBinding.EntryTypeName, false);
                ok = ApiSharedLifecycleBinding.TryRegister(entry, PluginInfo.Guid, RegistrationId, OnEvent, OnCallbackError, out detail);
            }
            catch (Exception ex)
            {
                ok = false;
                Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                detail = inner.GetType().Name + ": " + inner.Message;
            }
            _active = ok;
            if (ok)
                Plugin.Logger.LogInfo($"[APIShared] Lifecycle adapter on: APIShared {_apiSharedVersion}, {detail} at {when}. The Script Extender events build the mission state as before; APIShared mission starts add a build.");
            else
                Plugin.Logger.LogWarning($"[APIShared] Lifecycle adapter on, but APIShared {_apiSharedVersion}'s mission lifecycle cannot be used: {detail}. The Script Extender events build the mission state.");
        }

        private static void OnEvent(LifecycleEvent e)
        {
            LifecycleAction action = LifecycleRules.Decide(e);
            string what = $"session {e.SessionId}, {e.StartKind ?? "?"}{(e.IsReplay ? ", replay" : "")}";

            if (e.Kind == "Start")
            {
                string mp = e.RealMultiplayer.HasValue ? e.RealMultiplayer.Value.ToString() : "unknown";
                string outcome = (action & LifecycleAction.Build) != 0 ? "building the mission state" : e.IsEditor ? "editor, nothing built" : "nothing built";
                Plugin.Logger.LogInfo($"[APIShared] Mission start ({what}; real multiplayer {mp}): {outcome}.");
            }
            else if ((action & LifecycleAction.CloseLoadWindow) != 0)
                Plugin.Logger.LogInfo($"[APIShared] Mission end ({what}, {e.EndReason}): the save load did not finish; closing the upkeep load window.");
            else if (HandicapConfig.DebugLogging)
                Plugin.Logger.LogInfo($"[APIShared] {e.Kind ?? "?"} ({what}{(e.EndReason != null && e.EndReason != "None" ? ", " + e.EndReason : "")}): nothing to do.");

            if ((action & LifecycleAction.Multiplayer) != 0)
            {
                bool wasSingle = false;
                Step("multiplayer evidence", () => wasSingle = MultiplayerGuard.ObserveExternalMultiplayer("APIShared"));
                if (wasSingle)
                    Step("cost restore", () => ProductionCostSystem.RestoreLeftovers("Multiplayer reported by APIShared", "this mission had changed"));
            }
            if ((action & LifecycleAction.Build) != 0)
                MissionLifecycle.Build("APIShared start", what, markBuilt: false);   // isolates its own steps
            if ((action & LifecycleAction.CloseLoadWindow) != 0)
                Step("upkeep save-load window", ArmyUpkeepSystem.EndSaveLoadWindow);
        }

        private static void OnCallbackError(Exception ex) =>
            Plugin.Logger.LogError($"[APIShared] Lifecycle notification failed: {ex.GetType().Name}: {ex.Message}");

        private static void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception ex) { Plugin.Logger.LogError($"[APIShared] Step '{name}' failed: {ex.GetType().Name}: {ex.Message}"); }
        }
    }
}
