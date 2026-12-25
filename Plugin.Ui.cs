using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using SentinelCore.UI;

namespace SRankSentinel;

public sealed partial class Plugin
{
    // Keep the exact original top-level identity so ImGui retains saved position/collapse state.
    internal const string ConfigurationWindowId = "S Rank Sentinel###SRankSentinel";
    // Core's default rail/content/dock minimum is 384 x 408. Keep its layout intact,
    // with enough consumer width for the header and 520 logical pixels for usable pages.
    internal static Vector2 ModernMinimumWindowSize =>
        Vector2.Max(new Vector2(480f, 520f), SentinelModernAppLayout.MinimumWindowSize(hasActionDock: true));
    private readonly SentinelModernStyleScope modernStyle = new();
    private readonly SentinelModernAppShellState modernShell = new();
    private readonly Func<ImFontPtr> modernIconFont = static () => UiBuilder.IconFont;
    private SentinelModernNavItem[]? modernNavigation;
    private Action<string>? selectModernPage;
    private Action? drawModernContent;
    private Action? drawModernActionDock;
    private Vector2 modernFrameWindowSize;
    private Vector2? pendingModernSize;
    private bool modernUiFrame;
    private readonly SentinelPluginCrest? pluginCrest;
    private SentinelWindowOpacity Opacity => new(config.WindowOpacity, value => config.WindowOpacity = value, config.Save);

    // Content follows the text scale. Window position and minimize/restore sizes
    // remain in Dalamud coordinates across theme and text-size changes.
    private static float ControlScale => ObsidianStyle.Active ? ObsidianStyle.Scale : ImGuiHelpers.GlobalScale;

    private void DrawUi()
    {
        if (!configOpen)
            return;

        var theme = Appearance.Resolve(config.WindowTheme);
        var obsidian = theme == Obsidian.Theme;
        using var style = obsidian ? ObsidianStyle.Push(config.Design, obsidianFonts) : default;
        modernUiFrame = obsidian || theme == (int)SentinelThemeKind.Modern;
        using var classicStyle = !modernUiFrame && Appearance.Managed
            ? SentinelStyleScope.PushWindow(ImGuiHelpers.GlobalScale) : null;
        var scale = ImGuiHelpers.GlobalScale;
        if (modernUiFrame)
            modernStyle.PushAppShell(ControlScale);
        try
        {
            if (modernUiFrame)
            {
                var headerHeight = SentinelModernAppLayoutOptions.Compact.HeaderHeight;
                ImGui.SetNextWindowSizeConstraints(new Vector2(ModernMinimumWindowSize.X,
                        config.ModernWindowCollapsed ? headerHeight : ModernMinimumWindowSize.Y) * scale,
                    new Vector2(float.MaxValue, config.ModernWindowCollapsed ? headerHeight * scale : float.MaxValue));
            }
            if (pendingModernSize is { } requestedSize)
            {
                ImGui.SetNextWindowSize(requestedSize, ImGuiCond.Always);
                pendingModernSize = null;
            }
            else if (obsidian)
                ImGui.SetNextWindowSize(new Vector2(1084, 702) * scale, ImGuiCond.FirstUseEver);
            else
                ImGui.SetNextWindowSize(new Vector2(680, 720), ImGuiCond.FirstUseEver);
            var flags = modernUiFrame
                ? SentinelModernWindowChrome.UseCustomHeader(ImGuiWindowFlags.None)
                : ImGuiWindowFlags.None;
            if (obsidian)
            {
                ImGui.SetNextWindowCollapsed(false, ImGuiCond.Always);
                flags |= ImGuiWindowFlags.NoBackground;
            }
            SentinelWindowOpacity.Prepare(config.WindowOpacity, modernUiFrame);
            using var classicOpacity = SentinelWindowOpacity.PushForeground(modernUiFrame ? 1f : config.WindowOpacity);
            var visible = ImGui.Begin(ConfigurationWindowId, ref configOpen, flags);
            try
            {
                if (!visible || ImGui.IsWindowCollapsed())
                    return;
                if (modernUiFrame)
                {
                    modernFrameWindowSize = ImGui.GetWindowSize();
                    if (obsidian)
                    {
                        DrawObsidian(scale);
                        return;
                    }
                    modernNavigation ??= CreateModernNavigation();
                    selectModernPage ??= SelectModernPage;
                    drawModernContent ??= DrawModernContent;
                    drawModernActionDock ??= DrawModernActionDock;
                    SentinelModernAppShell.Draw(
                        new SentinelModernAppShellOptions("SRankSentinel", "S Rank Sentinel",
                            ((ConfigurationPage)config.WindowPage).ToString())
                        {
                            Scale = scale,
                            DeltaTime = ImGui.GetIO().DeltaTime,
                            ReducedMotion = pi?.UiBuilder.ShouldUseReducedMotion ?? false,
                            ContextLabel = ModernPageLabel((ConfigurationPage)config.WindowPage),
                            Status = new SentinelModernStatusPillOptions(config.Enabled ? "ENABLED" : "DISABLED",
                                config.Enabled ? SentinelModernPillTone.Enabled : SentinelModernPillTone.Neutral),
                            DrawPluginIcon = DrawWindowCrest,
                            WindowOpacity = Opacity,
                            CanvasOpacity = SentinelWindowOpacity.Normalize(config.WindowOpacity),
                            Layout = SentinelModernAppLayoutOptions.Compact,
                            SurfaceStyle = SentinelModernAppSurfaceStyle.Unified,
                            AmbientIntensity = 0.9f,
                            EnableWindowDragging = true,
                            RequestClose = () => configOpen = false,
                            RequestCollapse = ToggleModernCollapse,
                            CollapseTooltip = config.ModernWindowCollapsed ? "Expand" : "Minimize",
                            IsCollapsed = config.ModernWindowCollapsed,
                        }, modernShell, modernNavigation, selectModernPage, drawModernContent,
                        drawActionDock: !config.ModernWindowCollapsed && config.WindowPage == (int)ConfigurationPage.Theme
                            ? drawModernActionDock : null);
                }
                else
                {
                    DrawClassicUi();
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        finally
        {
            if (modernUiFrame)
                modernStyle.Pop();
        }
    }

    private void DrawWindowCrest(SentinelModernIconDrawContext context)
    {
        if (pluginCrest is null) DrawDefaultCrest(context);
        else pluginCrest.Draw(context, DrawDefaultCrest);
    }

    private void DrawDefaultCrest(SentinelModernIconDrawContext context)
        => DrawModernIcon(FontAwesomeIcon.Crosshairs, context.DrawList, context.Minimum, context.Maximum, ImGui.GetColorU32(ImGuiCol.Text));

    private void DrawClassicUi()
    {
        Opacity.DrawClassic(ImGuiHelpers.GlobalScale);
        DrawEnabledControl();
        ImGui.Separator();
        DrawHuntStatus();
        ImGui.Separator();
        ImGui.TextUnformatted("EXPANSION HUNTING");
        DrawExpansionControls();
        ImGui.Separator();
        ImGui.TextUnformatted("DATA CENTER HUNTING");
        DrawDataCenterControls();
        ImGui.Separator();
        ImGui.TextUnformatted("MOUNTING");
        DrawPreferredMount();
        ImGui.Separator();
        ImGui.TextUnformatted("TAGGING");
        DrawTagCheckpointControls();
        ImGui.Separator();
        ImGui.TextUnformatted("DISTANCE PROFILES");
        DrawDistanceControls();
        DrawRecoveryControls();
        ImGui.Separator();
        DrawAppearanceControls();
    }

    private SentinelModernNavItem[] CreateModernNavigation() =>
    [
        CreateModernNavItem(ConfigurationPage.Main.ToString(), "Main", FontAwesomeIcon.Crosshairs),
        CreateModernNavItem(ConfigurationPage.DistanceProfiles.ToString(), "Distance Profiles", FontAwesomeIcon.RulerHorizontal),
        CreateModernNavItem(ConfigurationPage.Plugins.ToString(), "Plugins", FontAwesomeIcon.Plug),
        CreateModernNavItem(ConfigurationPage.History.ToString(), "History", FontAwesomeIcon.History),
        CreateModernNavItem(ConfigurationPage.Theme.ToString(), "Theme", FontAwesomeIcon.Palette),
    ];

    private SentinelModernNavItem CreateModernNavItem(string id, string label, FontAwesomeIcon icon) =>
        new(id, null, label)
        {
            DrawIcon = context =>
            {
                DrawModernIcon(icon, context.DrawList, context.Minimum, context.Maximum,
                    ImGui.GetColorU32(context.Colour));
                if (ImGui.GetIO().NavVisible && ImGui.IsItemFocused() && !ImGui.IsItemHovered())
                    SentinelModernNavigationPresentation.Tooltip(label, ImGuiHelpers.GlobalScale, besideItem: true);
            },
        };

    private void DrawModernIcon(FontAwesomeIcon icon, ImDrawListPtr drawList, Vector2 minimum, Vector2 maximum, uint colour)
    {
        ImGui.PushFont(modernIconFont());
        try
        {
            var glyph = icon.ToIconString();
            drawList.AddText(minimum + ((maximum - minimum - ImGui.CalcTextSize(glyph)) * 0.5f), colour, glyph);
        }
        finally { ImGui.PopFont(); }
    }

    private void SelectModernPage(string id)
    {
        if (Enum.TryParse<ConfigurationPage>(id, out var page) && Enum.IsDefined(page))
        {
            config.WindowPage = (int)page;
            config.Save();
        }
    }

    private static string ModernPageLabel(ConfigurationPage page) => page == ConfigurationPage.DistanceProfiles
        ? "Distance Profiles" : page.ToString();

    private void DrawModernActionDock()
    {
        if (SentinelModernActionDock.PrimaryButton("SRankSentinel.SwitchToClassic", "Use Classic Theme",
                new Vector2(170f, 34f) * ImGuiHelpers.GlobalScale, ImGuiHelpers.GlobalScale))
            ChooseWindowTheme((int)SentinelThemeKind.Classic);
    }

    private void DrawModernContent()
    {
        if (config.ModernWindowCollapsed)
            return;
        var page = (ConfigurationPage)config.WindowPage;

        switch (page)
        {
            case ConfigurationPage.Theme:
                SentinelModernActionDock.Status("Sentinel Modern 2 is active.");
                DrawAppearanceControls();
                if (ImGui.Button("Use Modern 3 / Obsidian"))
                    ChooseWindowTheme(Obsidian.Theme);
                ImGui.TextWrapped("Use the button below to switch to Classic Theme.");
                break;
            case ConfigurationPage.Plugins:
                DrawPluginsPage();
                break;
            case ConfigurationPage.History:
                DrawHistoryPage();
                break;
            case ConfigurationPage.DistanceProfiles:
                DrawDistanceControls();
                if (DrawActionButton("Save settings"))
                    config.Save();
                break;
            default:
                DrawHuntSettingsPage();
                break;
        }
    }

    private bool DrawBoolean(string label, ref bool value) => modernUiFrame
        ? SentinelModernSwitch.Draw(label, label, ref value, modernShell.Motion, ControlScale)
        : ImGui.Checkbox(label, ref value);

    private bool DrawActionButton(string label, bool danger = false)
    {
        if (!modernUiFrame) return ImGui.Button(label);
        var size = ActionButtonSize(label);
        var wrapped = WrapSettingsLabel(label, MathF.Max(1f, size.X - 24f * ControlScale));
        return danger ? SentinelModernActionDock.DangerButton(label, wrapped, size, ControlScale)
            : SentinelModernActionDock.PrimaryButton(label, wrapped, size, ControlScale);
    }

    private void ToggleModernCollapse()
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (config.ModernWindowCollapsed)
            pendingModernSize = new Vector2(modernFrameWindowSize.X, MathF.Max(520f, config.ModernExpandedHeight) * scale);
        else
        {
            config.ModernExpandedWidth = modernFrameWindowSize.X / scale;
            config.ModernExpandedHeight = modernFrameWindowSize.Y / scale;
            pendingModernSize = new Vector2(modernFrameWindowSize.X,
                SentinelModernAppLayoutOptions.Compact.HeaderHeight * scale);
        }
        config.ModernWindowCollapsed = !config.ModernWindowCollapsed;
        config.Save();
    }

    private void DrawEnabledControl()
    {
        var enabled = config.Enabled;
        if (DrawBoolean("Enabled", ref enabled))
            SetHuntingEnabled(enabled);
    }

    private void SetHuntingEnabled(bool enabled)
    {
            if (enabled && !config.Enabled) huntNavigation?.Provider?.Reset();
            config.Enabled = enabled;
            if (!enabled && state == SentinelState.AssistedCombat) fullAssist.End("Sentinel disabled");
            if (!enabled)
            {
                huntNavigation.StopOwnedMovementSafe("Hunting disabled");
                huntNavigation?.Provider?.Release();
                huntLease?.Release();
                waitingForPeer = false;
                faloop.Stop("Sentinel disabled");
            }
            config.Save();
    }

    private void DrawHuntStatus()
    {
        ImGui.TextUnformatted($"State: {state}");
        var huntStatus = config.Enabled && lifestream?.HasRequiredIpc != true ? LifestreamRequiredMessage : status;
        ImGui.TextWrapped($"Status: {huntStatus}");
        if (current is not null)
            ImGui.TextWrapped($"Current: {current.CreatureName} | {current.World} | territory {current.TerritoryId} | instance {current.Instance}");
        if (pendingAlerts.Count > 0)
            ImGui.TextWrapped($"Queued: {pendingAlerts.Count} | Next: {pendingAlerts.Peek().CreatureName}");
    }

    private void DrawExpansionControls()
    {
        var expansionChanged = false;
        var centurio = config.EnableCenturio;
        if (DrawBoolean("Centurio (ARR / HW / SB)", ref centurio))
        {
            config.EnableCenturio = centurio;
            expansionChanged = true;
        }
        var shadowbringers = config.EnableShadowbringers;
        if (DrawBoolean("Shadowbringers", ref shadowbringers))
        {
            config.EnableShadowbringers = shadowbringers;
            expansionChanged = true;
        }
        var endwalker = config.EnableEndwalker;
        if (DrawBoolean("Endwalker", ref endwalker))
        {
            config.EnableEndwalker = endwalker;
            expansionChanged = true;
        }
        var dawntrail = config.EnableDawntrail;
        if (DrawBoolean("Dawntrail", ref dawntrail))
        {
            config.EnableDawntrail = dawntrail;
            expansionChanged = true;
        }
        var evercold = false;
        ImGui.BeginDisabled();
        DrawBoolean("Evercold", ref evercold);
        ImGui.EndDisabled();
        ImGui.TextWrapped("Preparing for Evercold");
        if (expansionChanged)
        {
            RemoveDisabledQueuedAlerts();
            config.Save();
        }
    }

    private void DrawDataCenterControls()
    {
        var enabled = config.HuntDataCenters;
        void Switch(string label, NorthAmericanDataCenters center)
        {
            var selected = (enabled & center) != 0;
            if (DrawBoolean(label, ref selected))
                enabled = selected ? enabled | center : enabled & ~center;
        }

        Switch("Aether", NorthAmericanDataCenters.Aether);
        Switch("Crystal", NorthAmericanDataCenters.Crystal);
        Switch("Dynamis", NorthAmericanDataCenters.Dynamis);
        Switch("Primal", NorthAmericanDataCenters.Primal);
        if (enabled == config.HuntDataCenters)
            return;
        config.HuntDataCenters = enabled;
        RemoveDisabledQueuedAlerts();
        config.Save();
    }

    private static readonly string[] RotationNames = ["Wrath Combo", "Rotation Solver Reborn"];

    private void DrawTagCheckpointControls()
    {
        DrawHuntGearset();
        var at75 = config.TagAt75Percent;
        var at50 = config.TagAt50Percent;
        var at25 = config.TagAt25Percent;
        var afterRaise = config.RetagAfterRaise;
        var changed = DrawBoolean("Additional tag at 75%", ref at75);
        changed |= DrawBoolean("Additional tag at 50%", ref at50);
        changed |= DrawBoolean("Additional tag at 25%", ref at25);
        changed |= DrawBoolean("Retag after Raise", ref afterRaise);
        ImGui.Spacing();
        ImGui.TextUnformatted("FULL COMBAT ASSIST");
        var assist = config.FullCombatAssist;
        changed |= DrawBoolean("Stay and fight with combat rotation + BossMod", ref assist);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Solo: after a confirmed initial tag, the selected rotation and BossMod can take over if both are ready. Otherwise Sentinel uses normal safe tagging.");
        var selected = (int)config.RotationProvider;
        if (ImGui.Combo("Rotation provider", ref selected, RotationNames, RotationNames.Length))
        {
            config.RotationProvider = (CombatRotationProvider)selected;
            if (fullAssist is { Active: true } or { AwaitingRaise: true })
            {
                fullAssist.End("Rotation provider changed; safe tagging until the next hunt");
                assistReadiness = fullAssist.Detail;
            }
            changed = true;
        }
        if (config.RotationProvider == CombatRotationProvider.RotationSolverReborn)
            ImGui.TextWrapped(RotationSolverRebornIpc.Unsupported);
        else if (assist) ImGui.TextWrapped(assistReadiness ?? "Waiting for the initial confirmed tag");
        if (!changed)
            return;
        config.TagAt75Percent = at75;
        config.TagAt50Percent = at50;
        config.TagAt25Percent = at25;
        config.RetagAfterRaise = afterRaise;
        config.FullCombatAssist = assist;
        if (!assist && state == SentinelState.AssistedCombat) fullAssist.End("Combat assist disabled");
        config.Save();
    }

    private void DrawDistanceControls()
    {
        if (!modernUiFrame)
            ImGui.TextWrapped("Behavior profiles are independent from the expansion hunting checkboxes.");
        DrawDistanceProfile(
            "Close-safe profile — Centurio + Shadowbringers + Endwalker",
            "close-safe",
            config.CloseSafeProfile,
            5f,
            5f,
            5f);
        DrawDistanceProfile(
            "Proximity-sensitive profile — Dawntrail + Evercold",
            "proximity-sensitive",
            config.ProximitySensitiveProfile,
            20f,
            20f,
            15f);
    }

    private void DrawRecoveryControls()
    {
        var freshnessMinutes = config.AlertFreshnessMinutes;
        const string freshnessLabel = "Queued-alert freshness (minutes)";
        var freshnessChanged = false;
        if (modernUiFrame)
        {
            DrawSettingsRow("Freshness", freshnessLabel, null,
                () => freshnessChanged = ImGui.InputInt("##Value", ref freshnessMinutes), scale: ControlScale);
        }
        else
        {
            ImGui.TextWrapped(freshnessLabel);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            freshnessChanged = ImGui.InputInt("##QueuedAlertFreshness", ref freshnessMinutes);
        }
        if (freshnessChanged)
            config.AlertFreshnessMinutes = Math.Clamp(freshnessMinutes, 10, 180);

        if (DrawActionButton("Save settings"))
            config.Save();
        ImGui.BeginDisabled(current is null);
        if (DrawActionButton("SKIP CURRENT + KEEP QUEUE", danger: true))
            SkipCurrentKeepQueue();
        ImGui.EndDisabled();
        if (DrawActionButton("STOP + RESET THROUGH UL'DAH", danger: true))
            StopAndResetThroughUldah();
    }

    private void DrawAppearanceControls()
    {
        var selected = Appearance.Resolve(config.WindowTheme);
        if (ObsidianStyle.SelectTheme(ref selected))
            SetWindowTheme(selected);
        ImGui.TextWrapped("Select Prism / Liquid Crystal here for this window. Use /shub liquid to preview it across Sentinel plugins.");
    }

    private void ChooseWindowTheme(int selected)
    {
        Appearance.ChooseLocal(selected);
        SetWindowTheme(selected);
    }

    private void SetWindowTheme(int selected)
    {
        if (selected == Obsidian.Theme && ImGui.GetWindowSize().X < 910 * ImGuiHelpers.GlobalScale)
            pendingModernSize = new Vector2(1084,702) * ImGuiHelpers.GlobalScale;
        config.WindowTheme = (int)SentinelThemeState<ConfigurationPage>.NormalizeTheme(selected);
        if (modernUiFrame && config.WindowTheme == (int)SentinelThemeKind.Classic && config.ModernWindowCollapsed)
            pendingModernSize = new Vector2(modernFrameWindowSize.X, MathF.Max(520f, config.ModernExpandedHeight) * ImGuiHelpers.GlobalScale);
        config.Save();
    }

    // Core 0.3.1 measures multiline labels but does not insert line breaks itself.
    // Supply wrapped consumer text while leaving all row geometry and controls to Core.
    private static string WrapSettingsLabel(string label, float width)
    {
        var lines = new List<string>();
        foreach (var paragraph in label.Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && ImGui.CalcTextSize(candidate).X > width)
                {
                    lines.Add(line);
                    line = word;
                }
                else line = candidate;
            }
            lines.Add(line);
        }
        return string.Join("\n", lines);
    }

    private static void DrawSettingsRow(string id, string label, string? description,
        Action drawControl, float controlWidth = 180f, float scale = 1f)
    {
        var options = SentinelModernSettingsRowLayoutOptions.Default with
        {
            PreferredControlWidth = controlWidth,
            MinimumControlWidth = MathF.Min(controlWidth, SentinelModernSettingsRowLayoutOptions.Default.MinimumControlWidth),
        };
        var columns = SentinelModernSettingsRowLayout.ResolveColumns(ImGui.GetContentRegionAvail().X, scale, options);
        SentinelModernSettingsRow.Draw(id, WrapSettingsLabel(label, columns.TextWidth),
            description, drawControl, options, scale);
    }

    private float DrawFloat(string label, float value, float min, float max, string format = "%.0f y")
    {
        if (modernUiFrame)
        {
            var changed = false;
            // ImGui draws the readout above the thumb. Use a darker emerald
            // underneath it so the number stays legible throughout the drag.
            var obsidian = ObsidianStyle.Active && !Appearance.Styled;
            if (obsidian)
            {
                ImGui.PushStyleColor(ImGuiCol.SliderGrab, Obsidian.Color(0x087958));
                ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Obsidian.Color(0x11654c));
            }
            try
            {
                DrawSettingsRow(label, label.Split("##", 2)[0], null,
                    () => changed = ImGui.SliderFloat("##Value", ref value, min, max, format),
                    scale: ControlScale);
            }
            finally
            {
                if (obsidian) ImGui.PopStyleColor(2);
            }
            return changed ? MathF.Round(value) : value;
        }
        ImGui.TextWrapped(label.Split("##", 2)[0]);
        ImGui.PushID(label);
        try
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            return ImGui.SliderFloat("##Value", ref value, min, max, format)
                ? MathF.Round(value) : value;
        }
        finally { ImGui.PopID(); }
    }

    private void DrawDistanceProfile(
        string heading,
        string id,
        HuntDistanceProfile profile,
        float flagMinimum,
        float safeMinimum,
        float emergencyMinimum)
    {
        if (modernUiFrame)
        {
            var scale = ControlScale;
            var width = ImGui.GetContentRegionAvail().X - (28f * scale);
            var columns = SentinelModernSettingsRowLayout.ResolveColumns(width, scale);
            var wasExpanded = config.CollapsedUiSections?.Contains("Distance." + id) != true;
            string[] labels = ["Initial coordinate stop", "Safe parking clearance",
                "Emergency clearance", "Engage only at/below HP %"];
            var rowsHeight = labels.Sum(label => SentinelModernSettingsRowLayout.Resolve(width,
                ImGui.CalcTextSize(WrapSettingsLabel(label, columns.TextWidth)).Y, 0f,
                ImGui.GetFrameHeight(), false, scale).Size.Y);
            if (ObsidianStyle.Active)
            {
                DrawObsidianDistanceProfile(heading, id, profile, flagMinimum, safeMinimum, emergencyMinimum,
                    wasExpanded, rowsHeight);
                return;
            }
            var headingHeight = SentinelModernDisclosure.Measure(heading, width, scale);
            var height = headingHeight + (28f * scale) + (wasExpanded
                ? rowsHeight + 5f * ImGui.GetStyle().ItemSpacing.Y : 0f);
            using var card = SentinelModernGlassCard.Begin(id + "-profile",
                new SentinelModernGlassCardOptions { Size = new Vector2(0f, height / scale) }, scale);
            if (card.IsVisible)
            {
                var expanded = UiSection("Distance." + id, heading, accent: false);
                // The retained card height follows the new disclosure state next frame.
                // Never submit sliders into the short card on its first expansion frame.
                if (expanded && wasExpanded)
                    DrawDistanceProfileValues(id, profile, flagMinimum, safeMinimum, emergencyMinimum);
            }
            return;
        }
        ImGui.Spacing();
        ImGui.TextWrapped(heading);
        DrawDistanceProfileValues(id, profile, flagMinimum, safeMinimum, emergencyMinimum);
    }

    private void DrawDistanceProfileValues(string id, HuntDistanceProfile profile,
        float flagMinimum, float safeMinimum, float emergencyMinimum)
    {
        profile.FlagApproachDistance = DrawFloat($"Initial coordinate stop##{id}",
            profile.FlagApproachDistance, flagMinimum, 35f);
        profile.WaitingDistance = DrawFloat($"Safe parking clearance##{id}",
            profile.WaitingDistance, safeMinimum, 35f);
        var emergencyMaximum = Math.Min(35f, profile.WaitingDistance);
        profile.EmergencyDistance = DrawFloat($"Emergency clearance##{id}",
            Math.Min(profile.EmergencyDistance, emergencyMaximum), emergencyMinimum, emergencyMaximum);
        profile.EngageHpPercent = DrawFloat($"Engage only at/below HP %##{id}",
            profile.EngageHpPercent, 1f, 99f, "%.0f%%");
        profile.EnforceClearanceInvariant();
    }
}

internal enum ConfigurationPage
{
    Main = 0,
    // Keep the persisted Distance Profiles ID. Former Hunting (1), Recovery Controls (3),
    // and Appearance (4) selections normalize to Main through the existing config migration.
    DistanceProfiles = 2,
    Plugins = 5,
    History = 6,
    Theme = 7,
}
