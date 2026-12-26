using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin;
using SentinelCore.UI;
using SentinelCore.Navigation;
using Lumina.Excel.Sheets;

namespace SRankSentinel;

public sealed partial class Plugin
{
    private Task? companionEnableTask;
    private string? companionEnableName;
    private string? companionEnableStatus;

    private void DrawPluginsPage()
    {
        if (companionEnableTask is { IsCompleted: true } completed)
        {
            Interlocked.Exchange(ref companionInventoryDirty, 1);
            companionEnableStatus = completed.IsCompletedSuccessfully
                ? $"{companionEnableName} enabled."
                : completed.IsCanceled ? $"Enabling {companionEnableName} was cancelled."
                : $"Could not enable {companionEnableName}: {CompanionPluginActivation.Detail(completed.Exception!.GetBaseException())}";
            companionEnableTask = null;
        }
        var installed = ObsidianPlugins();
        var movementReady = CompanionPlugins.Usable(CompanionPlugins.Find(installed, CompanionPlugins.All[0]))
            && huntNavigation?.IsReadySafe() == true;
        var worldTravelReady = CompanionPlugins.Usable(CompanionPlugins.Find(installed, CompanionPlugins.All[1]))
            && lifestream?.HasRequiredIpc == true;
        var alertsReady = CompanionPlugins.HasAnnouncements(config, installed);
        RefreshCombatCardDetails(installed);
        var rotationName = CompanionPlugins.SelectedRotation(config);
        var boss = CompanionPlugins.Find(installed, CompanionPlugins.All[4]);
        var selectedRotation = CompanionPlugins.All.First(c => c.Name == rotationName);
        var solo = false;
        try { solo = SoloAssistAllowed; }
        catch { /* Services may not yet be available; readiness remains conservative. */ }
        var readiness = new PluginModeReadiness(movementReady, worldTravelReady, alertsReady, solo,
            CompanionPlugins.Usable(boss) ? combatCardDetails?.GetValueOrDefault("BossMod") switch {
                "Ready for the exact active mark" => null, var detail => detail ?? "Checking BossMod readiness" }
                : "BossMod is not enabled",
            CompanionPlugins.Usable(CompanionPlugins.Find(installed, selectedRotation))
                ? combatCardDetails?.GetValueOrDefault(rotationName) switch {
                    "Rotation ready for this job" => null, var detail => detail ?? "Checking rotation readiness" }
                : rotationName + " is not enabled", rotationName);
        var selectedReason = config.FullCombatAssist ? readiness.CombatReason : readiness.NormalReason;
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(SentinelModernStatusPill.ResolveColour(new("Readiness",
            selectedReason is null ? SentinelModernPillTone.Enabled : SentinelModernPillTone.Warning)),
            config.FullCombatAssist ? readiness.CombatLabel : readiness.NormalLabel);
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        if (UiSection("Plugins.Normal", "NORMAL TAGGING"))
        {
            ImGui.TextWrapped("Normal tagging requires MappingTheRealm, Lifestream and either HuntAlerts or Sonar. A loaded plugin can still be waiting for navigation, World travel or announcements.");
            foreach (var companion in CompanionPlugins.All.Where(c => c.CombatRole is null))
            {
                DrawCompanionCard(companion, CompanionPlugins.Find(installed, companion), alertsReady);
                ImGui.Spacing();
            }
        }
        if (UiSection("Plugins.Combat", "FULL COMBAT ASSIST"))
        {
            ImGui.TextWrapped("Full Combat Assist also requires BossMod AI and the selected rotation provider. Use Wrath Combo or Rotation Solver Reborn, never both. Expanding this section leaves the assist setting unchanged.");
            ImGui.TextWrapped(config.FullCombatAssist ? readiness.CombatLabel : "Optional mode is off. Missing combat integrations do not affect Normal Tagging.");
            ImGui.TextWrapped("The current RSR handoff remains unavailable until its IPC can verify job readiness and exclusive rotation control. SRank keeps safe tagging when a selected provider cannot pass its checks.");
            foreach (var companion in CompanionPlugins.All.Where(c => c.CombatRole is not null))
            {
                DrawCompanionCard(companion, CompanionPlugins.Find(installed, companion), alertsReady);
                ImGui.Spacing();
            }
        }
        if (CompanionButton("Installer", "Open Plugin Installer", 180f))
            pi?.OpenPluginInstallerTo();
        ImGui.TextWrapped("Use Installer to install or update a companion. Enable S-rank announcements and map links for your data center.");
        if (companionEnableStatus is not null) ImGui.TextWrapped(companionEnableStatus);
    }

    private Dictionary<string, string>? combatCardDetails;
    private DateTime combatCardRefresh;

    // The Plugins page only reads public readiness signals; rendering it cannot acquire a lease.
    private void RefreshCombatCardDetails(IExposedPlugin[] installed)
    {
        if (DateTime.UtcNow < combatCardRefresh) return;
        combatCardRefresh = DateTime.UtcNow.AddSeconds(1);
        combatCardDetails ??= new();
        combatCardDetails.Clear();
        foreach (var companion in CompanionPlugins.All.Where(c => c.CombatRole is not null &&
            CompanionPlugins.Usable(CompanionPlugins.Find(installed, c))))
        {
            try
            {
                combatCardDetails[companion.Name] = companion.Name switch
                {
                    "Wrath Combo" => RotationAdapters.Wrath.RotationUnavailable() ?? "Rotation ready for this job",
                    "Rotation Solver Reborn" => RotationAdapters.Reborn.Unavailable(default),
                    _ => BossModCombatReadiness.Unavailable(pi, ActiveEncounterOid()) ?? "Ready for the exact active mark",
                };
            }
            catch { combatCardDetails[companion.Name] = "Readiness unavailable"; }
        }
    }

    private uint ActiveEncounterOid() => current is not null && !killConfirmed && identifiedMarkGameObjectId != 0 &&
        objects.SearchById(identifiedMarkGameObjectId) is Dalamud.Game.ClientState.Objects.Types.IBattleChara target &&
        IsExactCheckpointMark(target) ? target.BaseId : 0;

    private Dictionary<string, string?>? activationHints;
    private void DrawCompanionCard(CompanionPlugin companion, IExposedPlugin? plugin, bool alertsReady)
    {
        var loaded = plugin?.IsLoaded == true;
        var usable = CompanionPlugins.Usable(plugin);
        var needed = companion.Needed(config, alertsReady);
        var incompatible = plugin is not null && (plugin.IsOutdated || plugin.IsBanned || plugin.IsDecommissioned);
        var status = companionSnapshot is null ? "UNKNOWN" : incompatible ? "INCOMPATIBLE" :
            loaded ? "LOADED" : plugin is null ? "NOT INSTALLED" : "DISABLED";
        string? reason = null;
        if (plugin is not null && !loaded)
        {
            activationHints ??= new();
            if (!activationHints.TryGetValue(companion.Name, out reason))
                activationHints[companion.Name] = reason = CompanionPluginActivation.UnavailableReason(plugin);
        }
        if (companion.Name == "MappingTheRealm")
        {
            DrawNavigationCard(companion, plugin, reason);
            return;
        }
        var readiness = companion.CombatRole is not null && loaded
            ? combatCardDetails?.GetValueOrDefault(companion.Name) ?? "Checking readiness"
            : "Readiness depends on the selected mode and available IPC";
        var requirement = companion.AlertProvider
            ? alertsReady ? "Announcement requirement met" : "One announcement provider required"
            : companion.Required ? companion.Role : needed ? "Required for Full Combat Assist" : "Optional for this setup";
        var details = new List<string> { requirement, readiness };
        if (plugin is not null)
        {
            details.Add("Installed version: " + plugin.Version);
            if (reason is not null) details.Add(reason);
        }

        SentinelCardAction? action;
        SentinelCardAction? installer = new("Installer", true, () => pi?.OpenPluginInstallerTo(searchText: companion.Name));
        if (loaded)
        {
            action = plugin!.HasConfigUi ? new("Open settings", true, () =>
            {
                try { plugin.OpenConfigUi(); }
                catch (Exception exception)
                {
                    companionEnableStatus = $"Could not open {companion.Name} settings: {exception.Message}";
                }
            }) : null;
            if (!incompatible) installer = null;
            else if (action is null) { action = installer; installer = null; }
        }
        else if (plugin is not null)
        {
            action = EnableCompanion(companion, plugin, reason);
        }
        else
        {
            action = installer;
            installer = null;
        }

        var description = companion.Setup;
        if (!usable && needed && companionSnapshot is not null)
            description = requirement + " · " + description;
        else if (usable && companion.AlertProvider &&
            !(companion.Name == "HuntAlerts" ? config.EnableHuntAlertsFallback : config.EnableSonarFallback))
            description = "Report monitoring is off for this provider.";
        SentinelStatusCard.DrawPlugin(companion.Name, companion.Name, status, usable,
            needed && companionSnapshot is not null, ControlScale, description, details, action, installer);
    }

    private void DrawNavigationCard(CompanionPlugin companion, IExposedPlugin? plugin, string? reason)
    {
        var dependency = MtrDependency.From(plugin, companionSnapshot is not null);
        var provider = huntNavigation?.Provider;
        var hasProviderStatus = dependency.Current && provider is { Enabled: true } && provider.Version == dependency.Version?.ToString();
        var description = companion.Setup;
        if (dependency.Guidance.Length > 0) description += " " + dependency.Guidance;
        var details = new List<string> { companion.Role };
        if (dependency.Version is { } version) details.Add("Installed version: " + version);
        if (dependency.Installed && !dependency.NeedsUpdate && reason is not null) details.Add(reason);

        SentinelCardAction? primary = null;
        SentinelCardAction? secondary = null;
        if (dependency.ShowRepository)
        {
            primary = new("Installer", true, () => pi?.OpenPluginInstallerTo(searchText: companion.Name));
            secondary = new(dependency.ActionLabel!, true, () => MtrDependency.CopyRepository(pi));
        }
        else if (dependency.Installed)
        {
            primary = new(dependency.ActionLabel!, true, () => MtrDependency.OpenSettings(pi));
            if (!dependency.Loaded && !dependency.NeedsUpdate && reason is null && plugin is not null)
                secondary = EnableCompanion(companion, plugin, reason);
        }
        SentinelStatusCard.DrawPlugin(companion.Name, companion.Name, hasProviderStatus ? provider!.Status : dependency.Status,
            dependency.Current && CompanionPlugins.Usable(plugin) && (!hasProviderStatus || provider!.Compatible), companion.Required && dependency.Known,
            ControlScale, description, details, primary, secondary);
    }

    private SentinelCardAction EnableCompanion(CompanionPlugin companion, IExposedPlugin plugin, string? reason) =>
        new("Enable", reason is null && companionEnableTask is null, () =>
        {
            companionEnableName = companion.Name;
            companionEnableStatus = $"Enabling {companion.Name}...";
            companionEnableTask = Task.Run(() => CompanionPluginActivation.EnableAsync(plugin));
        });

    private static bool CompanionButton(string id, string label, float width) =>
        SentinelModernActionDock.PrimaryButton("Companion." + id, label,
            new Vector2(width, 30f) * ControlScale, ControlScale);

    private void DrawHistoryPage()
    {
        var reports = History.VisibleReports();
        var today = DateTime.Now.Date;
        var scale = ControlScale;
        // Keep the destructive action outside the scrolling body. Short windows can scroll
        // the summary/chart while tall windows give all remaining body space to reports.
        var bodyHeight = MathF.Max(1f, ImGui.GetContentRegionAvail().Y
            - 30f * scale - ImGui.GetStyle().ItemSpacing.Y);
        var visible = ImGui.BeginChild("##HistoryBody", new Vector2(0f, bodyHeight));
        try
        {
            if (visible)
            {
                var metricColumns = ImGui.GetContentRegionAvail().X < 400f * scale ? 2 : 4;
                if (ImGui.BeginTable("##HistoryMetrics", metricColumns, ImGuiTableFlags.SizingStretchSame))
                {
                    try
                    {
                        DrawHistoryMetric("Reports", reports.Length);
                        DrawHistoryMetric("Today", reports.Count(entry => entry.ReportedAtUtc.ToLocalTime().Date == today));
                        DrawHistoryMetric("Tagged", reports.Count(entry => entry.TaggedAtUtc is not null));
                        DrawHistoryMetric("Credits", reports.Count(entry => entry.CreditedAtUtc is not null));
                    }
                    finally { ImGui.EndTable(); }
                }
                ImGui.Spacing();
                DrawSpawnActivity(reports, today);
                DrawPerformance(reports);
                ImGui.Spacing();
                ImGui.TextWrapped("Only enabled hunt expansions are shown and new reports recorded. Totals cover up to 500 saved reports; no earlier hunts are backfilled.");
                ImGui.Spacing();
                DrawHistorySection(reports);
            }
        }
        finally { ImGui.EndChild(); }
        var history = History.Snapshot();
        DrawClearHistoryButton(history.Spawns.Length + history.Credits.Length);
    }

    private void DrawClearHistoryButton(int count)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f,
            ImGui.GetContentRegionAvail().X - 180f * ControlScale));
        ImGui.BeginDisabled(count == 0);
        try
        {
            if (SentinelModernActionDock.DangerButton("History.Clear", "Clear history", new Vector2(180f, 30f) * ControlScale,
                    ControlScale))
                ObserveHistory(History.ClearAll);
        }
        finally { ImGui.EndDisabled(); }
    }

    private static void DrawHistoryMetric(string label, int count)
    {
        ImGui.TableNextColumn();
        using var card = SentinelModernGlassCard.Begin("History.Metric." + label,
            new SentinelModernGlassCardOptions { Size = new Vector2(0f, 68f) }, ControlScale);
        if (!card.IsVisible) return;
        SentinelModernActionDock.Status(label.ToUpperInvariant());
        ImGui.TextUnformatted(count.ToString("N0"));
    }

    private static void DrawSpawnActivity(IReadOnlyList<HuntHistoryEntry> entries, DateTime today)
    {
        var days = HuntHistoryActivity.BuildWeek(entries, today);
        const string title = "Spawned / tagged · last 7 days", untagged = "Untagged", tagged = "Tagged";
        var scale = ControlScale;
        var padding = new Vector2(14f, 12f);
        var width = MathF.Max(1f, ImGui.GetContentRegionAvail().X - 2f * padding.X * scale);
        var style = ImGui.GetStyle();
        var legendWidth = ImGui.CalcTextSize(untagged).X + style.ItemSpacing.X + ImGui.CalcTextSize(tagged).X;
        var inlineLegend = ImGui.CalcTextSize(title).X + style.ItemSpacing.X + legendWidth <= width - 1f;
        var headerHeight = ImGui.CalcTextSize(title, false, width).Y + (inlineLegend ? 0f : ImGui.GetTextLineHeightWithSpacing());
        var height = (2f * padding.Y + HuntHistoryActivity.BarHeight) * scale + headerHeight +
            ImGui.GetTextLineHeight() + 2f * (style.ItemSpacing.Y + style.CellPadding.Y);
        using var card = SentinelModernGlassCard.Begin("History.Activity",
            new SentinelModernGlassCardOptions { Size = new Vector2(0f, MathF.Ceiling(height) / scale), Padding = padding }, scale);
        if (!card.IsVisible) return;
        ImGui.TextWrapped(title);
        if (days.Sum(day => day.Reported) == 0)
        {
            ImGui.TextWrapped("No reports in this period for your enabled hunt expansions.");
            return;
        }
        if (inlineLegend)
            ImGui.SameLine(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - legendWidth);
        ImGui.TextColored(HuntHistoryActivity.UntaggedColor, untagged);
        ImGui.SameLine();
        ImGui.TextColored(HuntHistoryActivity.TaggedColor, tagged);
        HuntHistoryActivity.Draw(days, scale);
    }

    private void DrawHistorySection(IReadOnlyList<HuntHistoryEntry> entries)
    {
        if (!UiSection("History.Spawns", $"SPAWN REPORTS ({entries.Count})")) return;
        if (entries.Count == 0)
        {
            DrawSettingsRow("History.EmptySpawns", "Waiting for your first report",
                "New alerts for enabled hunt expansions appear here while Sentinel is enabled.",
                () => SentinelModernStatusPill.Draw(new("EMPTY"), modernShell.Motion, ControlScale),
                96f, ControlScale);
            return;
        }
        // Fill the viewport after the summary and chart, retaining a scrollable minimum
        // when the short body itself needs scrolling. There is no upper height cap.
        var height = MathF.Max(120f * ControlScale,
            ImGui.GetContentRegionAvail().Y - ImGui.GetScrollY());
        var visible = ImGui.BeginChild("##SpawnHistory", new(0, height));
        try
        {
            if (!visible) return;
            foreach (var entry in entries)
            {
                var timestamp = entry.ReportedAtUtc;
                var zone = data?.GetExcelSheet<TerritoryType>()?.GetRowOrDefault(entry.TerritoryId)?.PlaceName.Value.Name.ExtractText();
                var outcome = entry.CreditedAtUtc is not null ? "CREDIT" : entry.TaggedAtUtc is not null ? "TAGGED"
                    : entry.KilledAtUtc is not null ? "KILLED" : "REPORTED";
                var detail =
                    $"{entry.Source} · {(entry.CreditedAtUtc is not null ? "Credit confirmed" : entry.KilledAtUtc is not null
                        ? entry.TaggedAtUtc is null ? "Killed; no tag recorded" : "Tagged; credit unconfirmed"
                        : entry.TaggedAtUtc is not null ? "Tag confirmed" : "Spawn reported")}";
                if (entry.CreditedAtUtc is not null) detail += $" · Reward: {entry.Reward}";
                DrawSettingsRow("History.Spawn." + entry.Id,
                    $"{entry.Rank} · {entry.CreatureName}",
                    $"{timestamp.ToLocalTime():MMM d, HH:mm} · {entry.World} · {zone ?? $"Territory {entry.TerritoryId}"}{entry.InstanceLabel}\n{detail}",
                    () => SentinelModernStatusPill.Draw(new(outcome,
                        entry.CreditedAtUtc is not null ? SentinelModernPillTone.Enabled : SentinelModernPillTone.Neutral),
                        modernShell.Motion, ControlScale), 128f, ControlScale);
                ImGui.Spacing();
            }
        }
        finally { ImGui.EndChild(); }
    }
}
