namespace SRankSentinel;

[Serializable]
public sealed record HuntHistoryEntry
{
    public HuntLeg? Trip { get; set; }
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string AlertKey { get; set; } = string.Empty;
    public string CreatureName { get; set; } = string.Empty;
    public string World { get; set; } = string.Empty;
    public uint TerritoryId { get; set; }
    public int Instance { get; set; }
    // Null on legacy/remote records with no direct topology observation.
    public bool? HadPublicInstances { get; set; }
    internal string InstanceLabel => (HadPublicInstances ?? Instance > 1) ? $" · Instance {Instance}" : string.Empty;
    public string Rank { get; set; } = "S";
    public string Source { get; set; } = string.Empty;
    // Feed receipt times, not an invented exact server spawn time.
    public DateTime ReportedAtUtc { get; set; }
    public DateTime? TaggedAtUtc { get; set; }
    public DateTime? KilledAtUtc { get; set; }
    public DateTime? CreditedAtUtc { get; set; }
    public string Reward { get; set; } = string.Empty;
}

/// <summary>Passive bounded history. No queue, targeting, or travel decisions depend on it.</summary>
internal sealed class HuntHistoryJournal(Configuration config, Func<string, bool>? worldEnabled = null)
{
    internal const int Capacity = 500;
    internal static readonly TimeSpan RewardWindow = TimeSpan.FromSeconds(20);
    private readonly object sync = new();
    // A fresh credit is observed once, even at capacity and with reward/kill in either order.
    // No event is emitted while the journal lock is held and no restored credit is replayed.
    private int pendingSCredits;
    internal int TakeConfirmedS() => Interlocked.Exchange(ref pendingSCredits, 0);
    // Unconfirmed credit is deliberately session-local: reloading cannot turn an old tag into credit.
    private readonly HashSet<string> taggedThisSession = [];
    private readonly HashSet<string> completedTaggedPulls = [];
    private readonly Dictionary<string, (DateTime At, string Reward)> pendingRewards = [];
    // Clearing the visible list must not discard a tag/receipt still awaiting its kill or reward.
    private readonly List<HuntHistoryEntry> clearedActiveSpawns = [];
    private IEnumerable<HuntHistoryEntry> CreditCandidates => (config.SpawnHistory ?? []).Concat(clearedActiveSpawns);

    internal bool Clear(bool credited)
    {
        lock (sync)
        {
            var entries = credited ? config.CreditedHistory : config.SpawnHistory;
            if (entries is null || entries.Count == 0) return false;
            if (!credited)
                clearedActiveSpawns.AddRange(entries.Where(entry => entry.CreditedAtUtc is null && taggedThisSession.Contains(entry.Id)));
            entries.Clear();
            Trim();
            return true;
        }
    }

    internal (HuntHistoryEntry[] Spawns, HuntHistoryEntry[] Credits) Snapshot()
    {
        lock (sync)
            return ((config.SpawnHistory ?? []).OrderByDescending(x => x.ReportedAtUtc).Select(x => x with { }).ToArray(),
                (config.CreditedHistory ?? []).OrderByDescending(x => x.CreditedAtUtc).Select(x => x with { }).ToArray());
    }

    internal HuntHistoryEntry[] VisibleReports() => Snapshot().Spawns
        .Where(entry => config.IsExpansionEnabled(HuntCatalog.GetExpansion(entry.TerritoryId)) &&
                        (worldEnabled?.Invoke(entry.World) ?? true)).ToArray();

    internal bool ClearAll()
    {
        lock (sync)
        {
            // Retain active credit evidence through Clear(false), and save both lists once.
            var changed = Clear(false);
            return Clear(true) || changed;
        }
    }

    internal bool Spawn(HuntAlertSnapshot alert, string source, bool? hadPublicInstances = null) =>
        Spawn(alert, source, active: false, hadPublicInstances);

    private bool Spawn(HuntAlertSnapshot alert, string source, bool active, bool? hadPublicInstances = null)
    {
        lock (sync)
        {
            config.SpawnHistory ??= [];
            var existing = Find(alert);
            if (existing is not null) return NoteTopology(existing, hadPublicInstances);
            if (!config.IsExpansionEnabled(HuntCatalog.GetExpansion(alert.TerritoryId))) return false;
            if (!active && worldEnabled?.Invoke(alert.World) == false) return false;
            config.SpawnHistory.Add(new()
            {
                AlertKey = alert.Key, CreatureName = alert.CreatureName, World = alert.World,
                TerritoryId = alert.TerritoryId, Instance = alert.Instance, HadPublicInstances = hadPublicInstances,
                Rank = alert.HuntType == "ssrank" ? "SS" : "S", Source = source,
                ReportedAtUtc = alert.ReceivedAtUtc,
            });
            Trim();
            return true;
        }
    }

    internal bool ObserveTopology(HuntAlertSnapshot alert, bool multiple)
    {
        lock (sync) return NoteTopology(Find(alert), multiple);
    }

    private static bool NoteTopology(HuntHistoryEntry? entry, bool? multiple)
    {
        if (entry is null || entry.HadPublicInstances.HasValue || !multiple.HasValue) return false;
        entry.HadPublicInstances = multiple;
        return true;
    }

    internal bool Attach(HuntAlertSnapshot alert, HuntLeg leg)
    {
        lock (sync)
        {
            var entry = Find(alert);
            if (entry == null) return false;
            entry.Trip = leg;
            leg.Tagged |= entry.TaggedAtUtc.HasValue;
            if (entry.CreditedAtUtc.HasValue) { leg.Credited = true; leg.Missed = false; }
            return true;
        }
    }
    internal bool Tag(HuntAlertSnapshot alert, DateTime now, bool firstTagOfPull = true)
    {
        lock (sync)
        {
            Spawn(alert, "Local observation", active: true);
            var entry = Find(alert);
            if (entry is null) return false;
            taggedThisSession.Add(entry.Id);
            if (firstTagOfPull)
                pendingRewards.Remove(entry.Id);
            entry.TaggedAtUtc = now;
            if (entry.Trip is {} leg) leg.Tagged=true;
            return true;
        }
    }

    internal bool Kill(HuntAlertSnapshot alert, bool taggedFinalPull, DateTime now)
    {
        lock (sync)
        {
            Spawn(alert, "Local observation", active: true);
            var entry = Find(alert);
            if (entry is null) return false;
            entry.KilledAtUtc ??= now;
            if (taggedFinalPull && taggedThisSession.Contains(entry.Id))
                completedTaggedPulls.Add(entry.Id);
            else
            {
                completedTaggedPulls.Remove(entry.Id);
                pendingRewards.Remove(entry.Id);
            }
            TryCredit(entry, now);
            return true;
        }
    }

    internal bool MarkKnownDeaths(string world, uint territory, int instance, DateTime when,
        Func<string, bool> matchesName, Func<HuntHistoryEntry, bool> singleInstance, string? activeKey,
        Func<HuntHistoryEntry, bool>? hasRequiredContext = null)
    {
        lock (sync)
        {
            var changed = false;
            foreach (var entry in CreditCandidates.Where(entry => entry.KilledAtUtc is null &&
                entry.AlertKey != activeKey && entry.World.Equals(world, StringComparison.OrdinalIgnoreCase) &&
                (territory == 0 || entry.TerritoryId == territory) &&
                (instance <= 0 || entry.Instance == instance || singleInstance(entry)) &&
                when >= entry.ReportedAtUtc.AddMinutes(-1) &&
                when <= entry.ReportedAtUtc.AddMinutes(Math.Max(10, config.AlertFreshnessMinutes)) && matchesName(entry.CreatureName) &&
                (hasRequiredContext?.Invoke(entry) ?? true)))
            {
                entry.KilledAtUtc = when;
                changed = true;
            }
            return changed;
        }
    }

    internal bool Reward(string world, uint territory, int instance, HuntAlertSnapshot? current,
        bool currentPullTagged, DateTime now, string reward, bool currentVisiblyAlive = false)
    {
        lock (sync)
        {
            if (currentVisiblyAlive) return false;
            var candidates = CreditCandidates.Where(entry =>
                taggedThisSession.Contains(entry.Id) &&
                entry.World.Equals(world, StringComparison.OrdinalIgnoreCase) &&
                entry.TerritoryId == territory && entry.Instance == Math.Max(1, instance) &&
                (entry.KilledAtUtc is { } killed && now >= killed && now - killed <= RewardWindow &&
                    completedTaggedPulls.Contains(entry.Id) ||
                 entry.KilledAtUtc is null && currentPullTagged && current is not null &&
                    Find(current)?.Id == entry.Id)).ToArray();
            // A second line from an already credited kill must not spill onto a different hunt.
            if (candidates.Length != 1 || candidates[0].CreditedAtUtc is not null) return false;
            var entry = candidates[0];
            pendingRewards[entry.Id] = (now, reward);
            return TryCredit(entry, now);
        }
    }

    private bool TryCredit(HuntHistoryEntry entry, DateTime now)
    {
        if (entry.CreditedAtUtc is not null || entry.KilledAtUtc is not { } killed ||
            !completedTaggedPulls.Contains(entry.Id) || !pendingRewards.TryGetValue(entry.Id, out var receipt) ||
            (killed - receipt.At).Duration() > RewardWindow || now - receipt.At > RewardWindow)
            return false;
        entry.CreditedAtUtc = receipt.At;
        if (entry.Trip is {} leg) {leg.Credited=true;leg.Missed=false;leg.EndUtc??=now;}
        entry.Reward = receipt.Reward;
        config.CreditedHistory ??= [];
        config.CreditedHistory.Add(entry with { });
        if (entry.Rank == "S") Interlocked.Increment(ref pendingSCredits);
        pendingRewards.Remove(entry.Id);
        Trim();
        return true;
    }

    private HuntHistoryEntry? Find(HuntAlertSnapshot alert) => CreditCandidates
        .LastOrDefault(entry => entry.AlertKey == alert.Key &&
            (entry.ReportedAtUtc - alert.ReceivedAtUtc).Duration() < TimeSpan.FromHours(2));

    private void Trim()
    {
        if (config.SpawnHistory is { Count: > Capacity })
            config.SpawnHistory.RemoveRange(0, config.SpawnHistory.Count - Capacity);
        if (config.CreditedHistory is { Count: > Capacity })
            config.CreditedHistory.RemoveRange(0, config.CreditedHistory.Count - Capacity);
        if (clearedActiveSpawns.Count > Capacity)
            clearedActiveSpawns.RemoveRange(0, clearedActiveSpawns.Count - Capacity);
        var retained = CreditCandidates.Select(entry => entry.Id).ToHashSet();
        taggedThisSession.IntersectWith(retained);
        completedTaggedPulls.IntersectWith(retained);
        foreach (var key in pendingRewards.Keys.Where(key => !retained.Contains(key)).ToArray())
            pendingRewards.Remove(key);
    }
}
