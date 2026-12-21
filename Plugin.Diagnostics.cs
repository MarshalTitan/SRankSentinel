using Dalamud.Plugin.Ipc;
using SentinelCore.Diagnostics;
using SentinelCore.UI;

namespace SRankSentinel;

public sealed partial class Plugin
{
    // Read-only observations. No service calls or control actions are exposed to consumers.
    private SentinelSignals? signals;
    private ICallGateProvider<bool>? workflowBusy;
    private int reportedQueueDepth;
    private bool reportedEnabled;

    private void OpenDiagnostics()
    {
        signals = new SentinelSignals(pi, SignalSource.SRank);
        reportedEnabled = config.Enabled;
        try
        {
            var provider = pi.GetIpcProvider<bool>("SentinelSRank.Workflow.IsBusy");
            provider.RegisterFunc(() => config.Enabled && huntLease.IsHeld && (current is not null || state != SentinelState.Idle));
            workflowBusy = provider;
        }
        catch (Exception) { /* Optional coordination must never prevent a hunt. */ }
    }

    private void CloseDiagnostics()
    {
        signals?.Dispose();
        try { workflowBusy?.UnregisterFunc(); }
        catch (Exception) { /* The host may already have stopped IPC. */ }
    }

    private void ObserveEnabled()
    {
        if (reportedEnabled == config.Enabled) return;
        reportedEnabled = config.Enabled;
        workflowPaused = !config.Enabled;
        signals?.Emit(reportedEnabled ? SignalKind.Resumed : SignalKind.Paused);
    }

    private void ObserveQueueDepth()
    {
        var count = pendingAlerts.Count;
        if (count == reportedQueueDepth) return;
        var kind = count > reportedQueueDepth ? SignalKind.QueueAdded : SignalKind.QueueRemoved;
        reportedQueueDepth = count;
        signals?.Emit(kind);
        signals?.Emit(SignalKind.QueueCount, count);
    }

    private void ObserveTransition(SentinelState previous, SentinelState next, HuntExitRequestSource exit)
    {
        if (previous == next || signals is null) return;
        if (exit == HuntExitRequestSource.ManualSkip) signals.Emit(SignalKind.Skipped);
        else if (exit == HuntExitRequestSource.RecoveryBudget) signals.Emit(SignalKind.TimedOut);
        else if (exit == HuntExitRequestSource.FailCurrent) signals.Emit(SignalKind.ActionFailed);

        // A state is emitted only after the existing live-entity veto and transition checks.
        var kind = next switch
        {
            SentinelState.Idle => SignalKind.Idle,
            SentinelState.WorldVisit => SignalKind.TravelRequested,
            SentinelState.WaitForTerritory => SignalKind.TeleportRequested,
            SentinelState.ChangeInstance => SignalKind.InstanceRequested,
            SentinelState.WaitForPlayerReady or SentinelState.WaitForMesh or SentinelState.SafeWait
                or SentinelState.SsWatch => SignalKind.Waiting,
            SentinelState.AvoidIncidentalAggro => SignalKind.Recovery,
            SentinelState.AssistedCombat => SignalKind.CombatStarted,
            SentinelState.TagApproach => SignalKind.Checkpoint,
            _ => SignalKind.StateChanged
        };
        signals.Emit(kind, kind == SignalKind.StateChanged ? (int)next : 0);
    }
}
