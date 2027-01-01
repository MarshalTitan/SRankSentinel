using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using SentinelCore.Navigation;

namespace SRankSentinel;

// Hunt policy still chooses every parking, retreat, tag and SS staging point.
// Core owns the native IPC context. Never substitute a direct move when an
// exclusion-aware route is unavailable or ask MTR to replan a reviewed path.
internal sealed class HuntNavigation : IDisposable
{
    internal MtrNavigation Provider { get; }
    private readonly IPluginLog log;
    private readonly Func<bool> canStopMovement;
    private CancellationTokenSource? pending;
    private Task<List<Vector3>>? query;

    public HuntNavigation(IDalamudPluginInterface pi, IPluginLog log, Func<bool> canStopMovement,
        Func<uint> territory, Func<Vector3?> position)
    {
        this.log = log;
        this.canStopMovement = canStopMovement;
        Provider = new(pi, "SRankSentinel", territory, position, "S rank hunting", priority: 70) { AllowReplay = false };
    }

    public bool IsReadySafe() => Provider is { IsReady: true, Blocked: false };
    public bool MoveCloseToSafe(Vector3 destination, bool fly, float range) =>
        IsReadySafe() && Provider.MoveClose(destination, fly, range);
    public bool MoveToSafe(Vector3 destination, bool fly) => MoveCloseToSafe(destination, fly, 0);

    public Task<List<Vector3>>? PathfindAvoidSafe(
        Vector3 from, Vector3 destination, bool fly, Vector3 avoidCenter, float avoidRadius) =>
        BeginQuery(token => Provider.CalculateAvoid(from, destination, fly, avoidCenter, avoidRadius, token));

    public Task<List<Vector3>>? PathfindSafe(Vector3 from, Vector3 destination, bool fly) =>
        BeginQuery(token => Provider.Calculate(from, destination, fly, token));

    private Task<List<Vector3>>? BeginQuery(Func<CancellationToken, Task<List<Vector3>>> calculate)
    {
        if (!IsReadySafe()) return null;
        CancelQuery();
        pending = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            query = calculate(pending.Token);
            return query;
        }
        catch (Exception ex)
        {
            CancelQuery();
            log.Warning(ex, "MappingTheRealm route request failed");
            return null;
        }
    }

    private void CancelQuery()
    {
        pending?.Cancel();
        pending?.Dispose();
        pending = null;
        if (query != null)
            _ = query.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        query = null;
    }

    public bool MovePathSafe(List<Vector3> waypoints, bool fly) =>
        waypoints.Count != 0 && IsReadySafe() && Provider.Follow(waypoints, fly);
    // Only the ordinary report-coordinate leg may change intermediate points.
    // Ground is selected only when this loaded territory denies flight.
    public bool MoveReportApproachSafe(List<Vector3> path, bool fly) =>
        fly ? MovePathSafe(path, true)
            : path.Count != 0 && IsReadySafe() && Provider.FollowRecoverable(path, false, allowFlight: false);

    public bool IsPathRunningSafe() => Provider is { Owns: true };
    public bool IsPathfindInProgressSafe() => Provider is { Owns: true, IsPathfinding: true };
    public bool IsNavPathfindInProgressSafe() => query is { IsCompleted: false } || IsPathfindInProgressSafe();
    public int PathWaypointCountSafe() => IsPathRunningSafe() ? Provider.Waypoints.Count : 0;
    public List<Vector3> PathWaypointsSafe() => IsPathRunningSafe() ? [.. Provider.Waypoints] : [];
    public bool IsMovementAllowedSafe() => Provider is { MovementAllowed: true };
    public Vector3? PointOnFloorSafe(Vector3 destination, float halfExtentXZ = 10f)
        => IsReadySafe() ? Provider.Floor(destination, false, halfExtentXZ) : null;

    public void StopOwnedMovementSafe(string reason) => StopSafe(reason);

    public void StopSafe(string reason = "unspecified", [CallerMemberName] string caller = "unknown")
    {
        CancelQuery();
        if (!IsPathRunningSafe() || !canStopMovement()) return;
        if (reason.Contains("stalled", StringComparison.OrdinalIgnoreCase)) Provider.Report("MovementStalled");
        else if (reason.Contains("flight-startup", StringComparison.OrdinalIgnoreCase)) Provider.Report("TakeoffFailed");
        else if (reason.Contains("landing attempt timed out", StringComparison.OrdinalIgnoreCase)) Provider.Report("LandingFailed");
        if (Provider.Stop()) log.Debug("Stopped owned MTR route for {Caller}: {Reason}", caller, reason);
    }

    public void Dispose()
    {
        CancelQuery();
        Provider.Dispose();
    }
}
