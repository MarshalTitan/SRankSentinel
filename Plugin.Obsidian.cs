using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Lumina.Excel.Sheets;
using SentinelCore.UI;
using static SentinelCore.UI.Obsidian;

namespace SRankSentinel;

internal readonly record struct HuntTile(string Name, string Zone, string World, string? Region, ObsidianSubject Art)
{
    internal string Rank => Art.Elite == ObsidianElite.None ? "S" : "SS";
}

internal sealed record HuntDisplay(HuntTile? Active, HuntTile[] Queue, int Total, string Phase, string? Distance, HuntGearset? Gearset);

public sealed partial class Plugin
{
    private static readonly ObsidianPage[] HuntPages =
    [
        new((int)ConfigurationPage.Main,"Main",ObsidianIcon.Target),
        new((int)ConfigurationPage.DistanceProfiles,"Distance Profiles",ObsidianIcon.Ruler),
        new((int)ConfigurationPage.Plugins,"Plugins",ObsidianIcon.Plug),
        new((int)ConfigurationPage.History,"History",ObsidianIcon.History),
        new((int)ConfigurationPage.Theme,"Theme",ObsidianIcon.Palette),
        new(-1,"Hunt controls",ObsidianIcon.Tune,true)
    ];

    private readonly ObsidianFonts? obsidianFonts;
    private ObsidianArtwork? huntArtwork;
    private ObsidianSignal[]? sources;
    private IExposedPlugin[]? companionSnapshot;
    private int companionInventoryDirty;
    private void CompanionInventoryChanged(IActivePluginsChangedEventArgs _) =>
        Interlocked.Exchange(ref companionInventoryDirty, 1);
    private HuntDisplay? display;
    private HuntAlertSnapshot? observedTarget, observedNext;
    private long nextProviders, nextPresentation, nextChart, nextQueue;
    private HuntTile[]? allQueued;
    private HuntAlertSnapshot? firstQueued;
    private bool huntControls, queueDetails;
    private ObsidianBar[]? bars;
    private string? summary;

    // Snapshots are read only. Never call travel, IPC commands, or combat actions from a sampler.
    private IExposedPlugin[] ObsidianPlugins()
    {
        var now = Environment.TickCount64;
        if (Interlocked.Exchange(ref companionInventoryDirty, 0) == 0 && sources != null && now < nextProviders)
            return companionSnapshot ?? [];
        combatCardRefresh = default;
        activationHints?.Clear();
        nextProviders = now + 2000;
        sources ??= new ObsidianSignal[2];
        try
        {
            companionSnapshot = pi?.InstalledPlugins?.Where(plugin => CompanionPlugins.IsSupported(plugin.InternalName)).ToArray();
            for (int i = 0; i < 2; i++)
            {
                var companion = CompanionPlugins.All[i + 2];
                var loaded = CompanionPlugins.Find(companionSnapshot ?? [], companion);
                var watching = i == 0 ? config.EnableHuntAlertsFallback : config.EnableSonarFallback;
                var state = companionSnapshot == null ? "Unknown" : loaded == null ? "Missing" : !loaded.IsLoaded ? "Disabled" : !CompanionPlugins.Usable(loaded) ? "Incompatible" : !watching ? "Off" : "Loaded";
                sources[i] = new(companion.Name, state == "Loaded" ? Mint : state == "Unknown" ? Muted : Gold,
                    $"{companion.Name} · {state}\nLoaded indicates plugin availability. Report delivery is unverified.");
            }
        }
        catch (Exception)
        {
            companionSnapshot = null;
            sources[0] = new("HuntAlerts", Muted, "Status unavailable");
            sources[1] = new("Sonar", Muted, "Status unavailable");
        }
        return companionSnapshot ?? [];
    }

    private HuntTile Present(HuntAlertSnapshot alert)
    {
        string? zone = null, region = null;
        bool? instances = null;
        try
        {
            var row = data?.GetExcelSheet<TerritoryType>().GetRowOrDefault(alert.TerritoryId);
            zone = row?.PlaceName.Value.Name.ExtractText();
            region = row?.LoadingImage.Value.FileName.ExtractText();
            if (clientState != null && travel != null) instances = ReadHistoryTopology(alert.World, alert.TerritoryId);
        }
        catch (Exception) { /* Game data can be temporarily unavailable on login. */ }
        if (string.IsNullOrEmpty(zone)) zone = $"Territory {alert.TerritoryId}";
        if (alert.Instance > 0 && (instances ?? alert.Instance > 1)) zone += $" · Instance {alert.Instance}";
        return new(alert.CreatureName, zone, alert.World, region, HuntArtSubject(alert));
    }

    internal static ObsidianSubject HuntArtSubject(HuntAlertSnapshot alert)
    {
        // The catalog supplies a confirmed S id. SS portraits require a matching profile
        // and name, including Dawntrail where no stable battle-NPC id is available.
        var profile = HuntCatalog.GetSsProfileForTerritory(alert.TerritoryId);
        if (profile is null || !HuntCatalog.IsSsName(alert.CreatureName, profile))
            return new(alert.TerritoryId, alert.MarkDataId);
        var elite = profile.Expansion switch
        {
            SupportedExpansion.Shadowbringers => ObsidianElite.Rebellion,
            SupportedExpansion.Endwalker => ObsidianElite.Ker,
            SupportedExpansion.Dawntrail => ObsidianElite.ArchAethereater,
            _ => ObsidianElite.None
        };
        return new(alert.TerritoryId, profile.SsDataId, elite);
    }

    private string Phase()
    {
        if (!config.Enabled) return "Paused";
        if (objects?.LocalPlayer?.IsDead == true) return "Waiting for Raise";
        if (jobPause != null) return "Waiting for combat job";
        return state switch
        {
            SentinelState.Idle => pendingAlerts.Count > 0 ? "Queued" : "Waiting for reports",
            SentinelState.WorldVisit => "World Visit",
            SentinelState.ResetToUldah => "Returning to Ul'dah",
            SentinelState.SafeWait => pullCycleTagged ? "Monitoring fight" : "Waiting for pull",
            SentinelState.TagApproach => "Approaching to tag",
            SentinelState.GroundRetreat => "Retreating",
            SentinelState.AvoidIncidentalAggro => "Avoiding aggro",
            SentinelState.AssistedCombat => "Assisted combat",
            SentinelState.PostKillSsGrace or SentinelState.SsWatch => "SS watch",
            SentinelState.Landing or SentinelState.ParkingSettle or SentinelState.MoveToSafePoint => "Safe parking",
            SentinelState.CheckNormalSPresence or SentinelState.LocateMark => "Locating mark",
            SentinelState.WaitForMesh => "Waiting for navigation",
            SentinelState.ChangeInstance or SentinelState.SelectInstance or SentinelState.WaitForInstance => "Changing instance",
            _ => "Traveling"
        };
    }

    private HuntDisplay DashboardSnapshot()
    {
        var now = Environment.TickCount64;
        pendingAlerts.TryPeek(out var first);
        var target = killConfirmed || state is SentinelState.ResetToUldah or SentinelState.Idle ? null : current;
        if (display != null && now < nextPresentation && ReferenceEquals(target, observedTarget) &&
            ReferenceEquals(first, observedNext) && display.Total == pendingAlerts.Count) return display;
        nextPresentation = now + 400;
        observedTarget = target;
        observedNext = first;
        string? distance = null;
        try
        {
            if (target != null && identifiedMarkGameObjectId != 0 && clientState?.TerritoryType == target.TerritoryId &&
                travel.CurrentWorld.Equals(target.World, StringComparison.OrdinalIgnoreCase) &&
                objects?.LocalPlayer != null && objects.SearchById(identifiedMarkGameObjectId) is IBattleChara actor &&
                !actor.IsDead && actor.CurrentHp > 0 && actor.GameObjectId == identifiedMarkGameObjectId)
                distance = $"{ClearanceFromMark(actor):0} yalms";
        }
        catch (Exception) { /* Omit unavailable distances rather than reporting an old one. */ }
        var queue = new HuntTile[Math.Min(2, pendingAlerts.Count)];
        int index = 0;
        foreach (var alert in pendingAlerts)
        {
            if (index == queue.Length) break;
            queue[index++] = Present(alert);
        }
        return display = new(target == null ? null : Present(target), queue, pendingAlerts.Count, Phase(), distance,
            CharacterContentId == 0 ? null : ChosenSet(CharacterContentId));
    }

    private void DrawObsidian(float scale)
    {
        huntArtwork ??= new(static () => default);
        modernShell.Motion.BeginFrame(ImGui.GetIO().DeltaTime, config.Design.ReducedMotion || pi?.UiBuilder?.ShouldUseReducedMotion == true);
        ObsidianPlugins();
        var subtitle = config.ModernWindowCollapsed ? Phase() : string.Empty;
        ObsidianWindow.Draw("S Rank Sentinel", scale, config.Design, Opacity, config.ModernWindowCollapsed,
            ToggleModernCollapse, () => configOpen = false, subtitle, HuntPages, huntControls ? -1 : config.WindowPage,
            NavigateObsidian, sources, DrawHuntContent);
    }

    private void NavigateObsidian(int page)
    {
        huntControls = page < 0;
        queueDetails = false;
        nextPresentation = nextChart = nextQueue = 0;
        if (!huntControls && config.WindowPage != page)
        {
            config.WindowPage = page;
            config.Save();
        }
    }

    private void DrawHuntContent(ObsidianCanvas c)
    {
        var page = (ConfigurationPage)config.WindowPage;
        if (huntControls || queueDetails || page != ConfigurationPage.Main)
        {
            c.Text(huntControls ? "Hunt controls" : queueDetails ? "Hunt queue" : ModernPageLabel(page), 6, 42, 34, c.Width - 160, bold: true);
            if (huntControls || queueDetails)
                if (c.Button("##Back", "Back", c.Width - 113, 18, 112, 45)) NavigateObsidian((int)ConfigurationPage.Main);
            c.Cursor(0, 84);
            if (queueDetails) DrawAllQueued(c);
            else if (huntControls) DrawHuntSettingsPage();
            else if (page == ConfigurationPage.Theme)
            {
                DrawAppearanceControls();
                ImGui.Separator();
                config.Design.Draw(config.Save);
            }
            else if (page == ConfigurationPage.DistanceProfiles)
            {
                DrawDistanceControls();
                if (DrawActionButton("Save settings")) config.Save();
            }
            else if (page == ConfigurationPage.Plugins) DrawPluginsPage();
            else if (page == ConfigurationPage.History) DrawHistoryPage();
            return;
        }
        var model = DashboardSnapshot();
        var grid = new ObsidianDashboard(c, config.Design.Compact, false);
        var slim = c.Width < 720;
        c.Text("Active hunt", 6, 42, 35, c.Width - (slim ? 175 : 341), bold: true);
        if (!slim) c.Pill(config.Enabled ? "Running" : "Paused", c.Width - 323, 21, 155, 43, config.Enabled ? Mint : Gold, true);
        if (c.Button("##Run", config.Enabled ? "Pause" : "Resume", c.Width - 147, 20, 146, 45,
            config.Enabled ? ObsidianIcon.Pause : ObsidianIcon.Play, hint: config.Enabled ? "Disable Sentinel and stop owned movement" : "Enable Sentinel"))
        {
            SetHuntingEnabled(!config.Enabled);
            nextPresentation = 0;
        }
        DrawActive(grid.Banner, model);
        DrawQueue(grid.Widget(0), model);
        DrawFilters(grid.Widget(1));
        DrawTags(grid.Widget(2), model);
        DrawActivity(grid.Widget(3));
        grid.End();
    }

    private void DrawObsidianDistanceProfile(string heading, string id, HuntDistanceProfile profile,
        float flagMinimum, float safeMinimum, float emergencyMinimum, bool expanded, float rowsHeight)
    {
        // Reuse the exact slider handlers and disclosure keys. Keep the profile name and
        // eligible expansions on separate lines, even at the minimum window width.
        var key = "Distance." + id;
        var labels = heading.Split(" — ", 2);
        var scale = ControlScale;
        var unit = .76f * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var padding = 14f * scale;
        var body = rowsHeight + 4 * ImGui.GetStyle().ItemSpacing.Y;
        var height = 96 * unit + (expanded ? body + padding : 0);
        var card = new ObsidianCanvas(ImGui.GetCursorScreenPos(), unit, width / unit, height / unit);
        card.Card(labels[0], ObsidianIcon.Ruler, reserve: 33, head: 54);
        card.Icon(expanded ? ObsidianIcon.Down : ObsidianIcon.Right, card.Width - 31, 27, 22, Mint);
        if (labels.Length == 2) card.Text(labels[1], 22, 75, 20, card.Width - 44, Silver);
        if (card.Hit(key, 0, 0, card.Width, 94, heading))
        {
            config.CollapsedUiSections ??= [];
            if (expanded) config.CollapsedUiSections.Add(key);
            else config.CollapsedUiSections.Remove(key);
            config.Save();
        }

        if (expanded)
        {
            card.Cursor(padding / unit, 96);
            var visible = ImGui.BeginChild(id + "-profile", new(width - 2 * padding, body),
                false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
            try
            {
                if (visible)
                    DrawDistanceProfileValues(id, profile, flagMinimum, safeMinimum, emergencyMinimum);
            }
            finally { ImGui.EndChild(); }
        }
        card.Finish();
    }

    private void DrawActive(ObsidianCanvas c, HuntDisplay model)
    {
        var active = model.Active;
        huntArtwork!.Banner(c, config.Design, active?.Art ?? default, active?.Region);
        var mid = c.Height / 2;
        var limit = Math.Min(c.Width - 42, c.Width * .67f + 100);
        var gap = config.Design.Compact ? 41 : 46;
        float title = mid - gap * .72f;
        if (active is { } a)
        {
            c.Icon(ObsidianIcon.Star, 45, title, 54, Gold);
            c.Text(a.Rank, 28, title, a.Rank == "SS" ? 16 : 25, 34, Gold, true, .5f);
            c.Text(a.Name, 85, title, config.Design.Compact ? 34 : 41, limit - 83, bold: true);
            c.Text($"{a.Zone}   ·   {a.World}", 27, mid + 10, 22, limit - 26, Silver);
        }
        else
        {
            c.Text(model.Total > 0 ? "Hunts queued" : "No active hunt", 27, title, 38, limit - 25, bold: true);
            c.Text(config.Enabled ? status : "Hunting is disabled", 27, mid + 10, 21, limit - 25, Silver);
        }
        var center = mid + gap + 9;
        c.Dot(36, center, 8, config.Enabled ? Mint : Gold);
        var label = model.Distance == null ? model.Phase : $"{model.Phase}   |   {model.Distance}";
        c.Text(label, 58, center, 24, limit - 56);
        if (c.Hit("##HuntStatus", 0, 0, c.Width, c.Height, status + "\nOpen hunt controls and recovery")) NavigateObsidian(-1);
    }

    private void DrawQueue(ObsidianCanvas b, HuntDisplay model)
    {
        b.Card("Hunt queue", ObsidianIcon.Layers, true, 62, 59);
        b.Pill(model.Total.ToString(), b.Width - 102, 12, 47, 34, Silver);
        if (b.Hit("##AllQueued", 0, 0, b.Width, 59, "Show all queued hunts")) queueDetails = true;
        if (model.Total == 0) b.Text("No hunts queued", 24, 106, 22, b.Width - 48, Muted);
        for (int i = 0; i < model.Queue.Length; i++) QueueItem(b.At(0, 63 + i * 77, b.Width, 77), model.Queue[i], i > 0);
    }

    private void QueueItem(ObsidianCanvas b, HuntTile item, bool divider)
    {
        if (divider) b.Line(120, 0, b.Width - 22, 0);
        huntArtwork!.Portrait(b.At(22, 8, 80, 64), config.Design, item.Art, item.Rank);
        var w = Math.Clamp(b.Measure(item.World, 22), 90, b.Width * .28f);
        b.Text(item.Name, 121, 26, 24, b.Width - w - 161, bold: true);
        b.Text(item.Zone, 121, 54, 20, b.Width - w - 161, Silver);
        b.Text(item.World, b.Width - w - 22, 39, 22, w, align: 1);
    }

    private void DrawAllQueued(ObsidianCanvas c)
    {
        var now = Environment.TickCount64;
        pendingAlerts.TryPeek(out var first);
        if (allQueued == null || now >= nextQueue || !ReferenceEquals(first, firstQueued) || allQueued.Length != pendingAlerts.Count)
        {
            allQueued = pendingAlerts.Select(Present).ToArray();
            firstQueued = first;
            nextQueue = now + 1000;
        }
        for (int i = 0; i < allQueued.Length; i++)
        {
            var row = c.At(0, 84 + i * 78, c.Width, 78);
            if (ImGui.IsRectVisible(row.Origin, row.Point(row.Width, row.Height)))
                QueueItem(row, allQueued[i], i > 0);
        }
        if (allQueued.Length == 0) ImGui.TextWrapped("No hunts queued.");
        else c.At(0, 0, c.Width, 88 + 78 * allQueued.Length).Finish();
    }

    private void DrawFilters(ObsidianCanvas b)
    {
        b.Card("Expansions", ObsidianIcon.Tune, head: 59);
        Filter(0, "Centurio", config.EnableCenturio);
        Filter(1, "Shadowbringers", config.EnableShadowbringers);
        Filter(2, "Endwalker", config.EnableEndwalker);
        Filter(3, "Dawntrail", config.EnableDawntrail);

        void Filter(int i, string name, bool enabled)
        {
            float y = 81 + i * 38;
            if (i > 0) b.Line(23, y - 19, b.Width - 22, y - 19);
            b.Text(name, 25, y, 22, b.Width - 110);
            b.Toggle(b.Width - 69, y, enabled);
            if (!b.Hit(name, 16, y - 18, b.Width - 32, 36, i == 0 ? "A Realm Reborn, Heavensward and Stormblood" : null)) return;
            switch (i)
            {
                case 0: config.EnableCenturio = !enabled; break;
                case 1: config.EnableShadowbringers = !enabled; break;
                case 2: config.EnableEndwalker = !enabled; break;
                case 3: config.EnableDawntrail = !enabled; break;
            }
            RemoveDisabledQueuedAlerts();
            nextChart = nextPresentation = 0;
            config.Save();
        }
    }

    private void DrawTags(ObsidianCanvas b, HuntDisplay model)
    {
        b.Card("Tagging", ObsidianIcon.Target, true);
        if (b.Hit("##Advanced", 0, 0, b.Width, 61, "Gearsets, recovery, rotation provider and retag after Raise"))
            NavigateObsidian(-1);
        float split = b.Width * .45f;
        b.Text("Combat gearset", 25, 96, 22, split - 38);
        b.Fill(split, 75, b.Width - split - 23, 43, 0x17191b, 9);
        b.Edge(split, 75, b.Width - split - 23, 43, 0x96999c, 9);
        var set = model.Gearset;
        if (set != null) huntArtwork!.Job(b.At(split + 13, 79, 34, 34), set.Job);
        b.Text(set?.Name ?? "Manual", split + 59, 96, 22, b.Width - split - 132);
        b.Icon(ObsidianIcon.Down, b.Width - 48, 96, 20);
        if (b.Hit("##Gearset", split, 75, b.Width - split - 23, 43)) ImGui.OpenPopup("Select combat gearset");
        if (ImGui.BeginPopup("Select combat gearset"))
        {
            try
            {
                var owner = CharacterContentId;
                if (owner != 0 && travel?.IsBusy == false) GearsetChoices(owner, ChosenSet(owner));
                else ImGui.TextUnformatted("Available when logged in and not traveling.");
                nextPresentation = 0;
            }
            finally { ImGui.EndPopup(); }
        }
        b.Line(25, 131, b.Width - 23, 131);
        b.Text("Full Combat Assist", 25, 160, 22, b.Width - 125);
        b.Toggle(b.Width - 81, 160, config.FullCombatAssist, 58, 30);
        var detail = config.RotationProvider == CombatRotationProvider.RotationSolverReborn
            ? RotationSolverRebornIpc.Unsupported : assistReadiness ?? "Requires BossMod, the selected rotation and a confirmed first tag.";
        if (b.Hit("##Assist", 17, 134, b.Width - 34, 53, detail))
        {
            config.FullCombatAssist = !config.FullCombatAssist;
            if (!config.FullCombatAssist && state == SentinelState.AssistedCombat) fullAssist.End("Combat assist disabled");
            config.Save();
        }
        b.Line(25, 190, b.Width - 23, 190);
        b.Text("HP checkpoints", 25, 225, 22, b.Width * .37f - 25);
        var first = ActiveDistanceProfile.EngageHpPercent;
        float x = b.Width * .39f, step = (b.Width - x - 9) / 4;
        if (Chip(0, $"{first:0.#}%", true, "Initial tag threshold. Edit in Distance Profiles."))
            NavigateObsidian((int)ConfigurationPage.DistanceProfiles);
        if (Chip(1, "75%", config.TagAt75Percent)) { config.TagAt75Percent = !config.TagAt75Percent; config.Save(); }
        if (Chip(2, "50%", config.TagAt50Percent)) { config.TagAt50Percent = !config.TagAt50Percent; config.Save(); }
        if (Chip(3, "25%", config.TagAt25Percent)) { config.TagAt25Percent = !config.TagAt25Percent; config.Save(); }

        bool Chip(int i, string label, bool on, string? hint = null)
        {
            ImGui.PushID(i);
            try { return b.Button("##Checkpoint", label, x + step * i, 205, step - 13, 40, color: on ? Mint : Muted, hint: hint); }
            finally { ImGui.PopID(); }
        }
    }

    private void DrawActivity(ObsidianCanvas b)
    {
        b.Card("Hunt history", ObsidianIcon.History, reserve: 162);
        if (b.Hit("##Journal", 0, 0, b.Width - 163, 60, "Detailed history")) NavigateObsidian((int)ConfigurationPage.History);
        b.Edge(b.Width - 139, 12, 123, 37, 0x898c90, 8);
        b.Text($"{config.HistoryDays} days", b.Width - 135, 31, 20, 90, align: .5f);
        b.Icon(ObsidianIcon.Down, b.Width - 38, 31, 19);
        if (b.Hit("##Period", b.Width - 139, 12, 123, 37)) ImGui.OpenPopup("History period");
        if (ImGui.BeginPopup("History period"))
        {
            try
            {
                foreach (int days in (ReadOnlySpan<int>)[7, 14, 30])
                    if (ImGui.Selectable($"{days} days", config.HistoryDays == days))
                    {
                        config.HistoryDays = days;
                        nextChart = 0;
                        config.Save();
                    }
            }
            finally { ImGui.EndPopup(); }
        }
        var now = Environment.TickCount64;
        if (bars == null || now >= nextChart)
        {
            (bars, summary) = BuildChart(History.VisibleReports(), DateTime.Today, config.HistoryDays);
            nextChart = now + 5000;
        }
        b.At(0, 78, b.Width, b.Height - 78).Chart(bars, summary!);
    }

    internal static (ObsidianBar[] Bars, string Summary) BuildChart(IEnumerable<HuntHistoryEntry> reports, DateTime today, int period)
    {
        var count = period is 14 or 30 ? period : 7;
        var first = today.Date.AddDays(1 - count);
        var totals = new (int Reports, int Tagged, int Credits)[count];
        int all = 0, tags = 0, credits = 0;
        foreach (var report in reports)
        {
            int i = (report.ReportedAtUtc.ToLocalTime().Date - first).Days;
            if (i < 0 || i >= count) continue;
            totals[i].Reports++;
            all++;
            if (report.TaggedAtUtc != null) { totals[i].Tagged++; tags++; }
            if (report.CreditedAtUtc != null) { totals[i].Credits++; credits++; }
        }
        var chart = new ObsidianBar[count];
        for (int i = 0; i < count; i++)
        {
            var date = first.AddDays(i);
            var day = totals[i];
            var label = count == 7 ? date.ToString("ddd")[..1] : count == 14 || i % 6 == 0 ? date.Day.ToString() : "";
            chart[i] = new(label, day.Reports, day.Tagged,
                $"{date:MMM d} · {day.Reports} reports · {day.Tagged} tagged · {day.Credits} confirmed");
        }
        return (chart, $"{all} reports   ·   {tags} tagged   ·   {credits} confirmed");
    }
}
