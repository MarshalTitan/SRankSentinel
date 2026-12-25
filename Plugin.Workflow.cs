using Dalamud.Plugin.Ipc;
using SentinelCore;
using SentinelCore.Diagnostics;
using SentinelCore.Ipc;
using SentinelCore.UI;

namespace SRankSentinel;

public sealed partial class Plugin
{
    private readonly SentinelActivityLease huntLease = new("SRankSentinel");
    private WorkflowPort? workflowPort;
    private ICallGateProvider<string>? huntSummary;
    private DateTime? workflowBegan;
    private bool workflowPaused;
    private int sessionCredits;
    private bool waitingForPeer;
    private bool HuntPending => current != null || state != SentinelState.Idle || pendingAlerts.Count > 0;

    private string? navigationControl;

    private void TickHuntNavigation()
    {
        huntNavigation.Provider.Tick();
        if (navigationControl is not { } command) return;
        navigationControl = null;
        switch (command)
        {
            case "pause" when config.Enabled && HuntPending: ControlHuntWorkflow("Pause"); break;
            case "resume" or "retry" when workflowPaused: ControlHuntWorkflow("Resume"); break;
            case "stop" or "cancel" when HuntPending: ControlHuntWorkflow("Stop"); break;
        }
    }

    private void OpenWorkflow()
    {
        huntNavigation.Provider.OnControl = command => navigationControl = command;
        performancePort = new(pi,"SRankSentinel",HuntOffers,
            snapshot:()=>System.Text.Json.JsonSerializer.Serialize(new { config.HistoryDays }),restore:ApplyHistory);
        framework.Update += ObserveAnalytics;
        workflowPort = new(pi, "SRankSentinel", ReadHuntWorkflow, ControlHuntWorkflow);
        try
        {
            var summary = pi.GetIpcProvider<string>("Sentinel.SRankSentinel.Summary.v1");
            summary.RegisterFunc(() =>
            {
                var w = ReadHuntWorkflow();
                return $"{w.Task} · {w.Phase}\n{pendingAlerts.Count} queued · {sessionCredits} confirmed this session";
            });
            huntSummary = summary;
        }
        catch { signals?.Emit(SignalKind.DependencyFailed); }
    }

    private void CloseWorkflow()
    {
        framework.Update -= ObserveAnalytics;
        CloseTrip();
        performancePort?.Dispose();
        workflowPort?.Dispose();
        try { huntSummary?.UnregisterFunc(); } catch { }
        huntNavigation.Dispose();
        huntLease.Dispose();
    }

    // Only the game catalogue can supply a label. Never relay a feed, world or actor name.
    private WorkflowState ReadHuntWorkflow()
    {
        string? markName = current is { } alert ? HuntCatalog.ResolveStrict(alert.TerritoryId, alert.CreatureName)?.Name : null;
        var name = markName is { Length: > 0 and <= 60 } ? markName : "S rank hunting";
        bool ready = huntJobPlayer.IsLoaded && objects.LocalPlayer != null && !persistentQueueRestorePending;
        var phase = HuntWorkflowPhase(config.Enabled, workflowPaused || HuntPending, HuntPending,
            waitingForPeer || !ready || previousLifestreamReadiness is LifestreamReadiness.Busy or LifestreamReadiness.Unavailable
            || state is SentinelState.SafeWait or SentinelState.WaitForMesh or SentinelState.SsWatch);
        string step = waitingForPeer ? "Waiting for another Sentinel activity" :
            !config.Enabled ? phase == "Paused" ? "Queue retained" : "Disabled" :
            !ready ? "Waiting for character" :
            state == SentinelState.Idle ? "Watching for hunt reports" : state.ToString();
        return new(phase, name, step, sessionCredits, 0,
            workflowBegan is { } start ? Math.Max(0, (int)(DateTime.UtcNow - start).TotalSeconds) : 0,
            Dependency: "Lifestream · MappingTheRealm",
            Error: config.Enabled && previousLifestreamReadiness == LifestreamReadiness.Unavailable ? "Lifestream unavailable" : "",
            CanStart: ready && phase == "Idle", CanResume: ready && phase == "Paused",
            CanPause: config.Enabled, CanStop: phase != "Idle");
    }

    internal static string HuntWorkflowPhase(bool enabled, bool retained, bool pending, bool waiting) =>
        !enabled ? retained ? "Paused" : "Idle" : !pending || waiting ? "Waiting" : "Running";

    private bool ControlHuntWorkflow(string action)
    {
        if (!framework.IsInFrameworkUpdateThread) return false;
        switch (action)
        {
            case "Start":
            case "Resume":
                if (!huntJobPlayer.IsLoaded || objects.LocalPlayer == null || persistentQueueRestorePending ||
                    (HuntPending && !huntLease.TryAcquire())) return false;
                SetHuntingEnabled(true);
                ObserveEnabled();
                StartFaloopWithSavedAuthentication();
                return true;
            case "Pause":
                SetHuntingEnabled(false);
                ObserveEnabled();
                return true;
            case "Stop":
                // The operator's emergency stop must never start the normal return teleport.
                SetHuntingEnabled(false);
                ObserveEnabled();
                pendingAlerts.Clear();
                unresolvedFaloopAlerts.Clear();
                faloopReportIdsByAlertKey.Clear();
                if (current != null || state != SentinelState.Idle) ClearCurrent();
                SetState(SentinelState.Idle, "Stopped by workflow control.");
                workflowPaused = false;
                workflowBegan = null;
                PersistQueue();
                signals?.Emit(SignalKind.Stopped);
                return true;
            default: return false;
        }
    }

    // Merely listening for hunt announcements must not block another activity.
    private bool ClaimHunt()
    {
        if (!config.Enabled || !HuntPending || !huntJobPlayer.IsLoaded || objects.LocalPlayer == null)
        {
            waitingForPeer = false;
            if (!config.Enabled || !HuntPending || !huntJobPlayer.IsLoaded)
            {
                huntNavigation.Provider.Release();
                huntLease.Release();
            }
            if (!HuntPending) workflowBegan = null;
            return config.Enabled && !HuntPending && huntJobPlayer.IsLoaded;
        }
        var provider = huntNavigation.Provider;
        if (huntLease.TryAcquire())
        {
            if (provider.Blocked || !provider.Reserve("S rank hunting"))
            {
                status = provider.Status;
                huntLease.Release();
                waitingForPeer = true;
                return false;
            }
            // Keep queue and death recovery intact when a zone mesh is building.
            // Do not launch a trip without a compatible navigation provider.
            if ((!provider.Compatible || (provider.Busy && !provider.Owns)) &&
                state != SentinelState.WorldVisit && worldTravel?.AwaitingArrival != true &&
                !condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Unconscious])
            {
                status = "MappingTheRealm · " + provider.Status;
                provider.Release();
                huntLease.Release();
                waitingForPeer = true;
                return false;
            }
            waitingForPeer = false;
            workflowBegan ??= DateTime.UtcNow;
            return true;
        }
        if (!waitingForPeer) signals?.Emit(SignalKind.Waiting);
        waitingForPeer = true;
        return false;
    }
}
