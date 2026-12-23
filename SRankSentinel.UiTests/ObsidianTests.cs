using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using SentinelCore.UI;
using SRankSentinel;

internal static partial class Program
{
    internal static Action Capture(bool fallback)
    {
        var config = new Configuration
        {
            WindowTheme = Obsidian.Theme,
            EnableCenturio = true,
            CloseSafeProfile = new() { FlagApproachDistance = 13, WaitingDistance = 9, EmergencyDistance = 5, EngageHpPercent = 95 },
            ProximitySensitiveProfile = new() { FlagApproachDistance = 24, WaitingDistance = 20, EmergencyDistance = 18, EngageHpPercent = 95 }
        };
        config.Design.Artwork = !fallback;
        var p = CreateConsumer(config);
        var now = DateTime.UtcNow;
        HuntAlertSnapshot Hunt(string world, string name, uint territory, uint data) =>
            new("srank", world, name, territory, data, 0, 1, 0, 0, now);
        var current = Hunt("Balmung", "Kaiser Behemoth", 397, 4374);
        var next = Hunt("Mateus", "Nunyunuwi", 146, 2960);
        var last = Hunt("Zalera", "Croakadile", 135, 2963);
        HuntTile Tile(HuntAlertSnapshot a, string zone) => new(a.CreatureName, zone, a.World, null, new(a.TerritoryId, a.MarkDataId));
        SetField(p, "current", current);
        SetField(p, "observedTarget", current);
        SetField(p, "pendingAlerts", new Queue<HuntAlertSnapshot>([next, last]));
        SetField(p, "observedNext", next);
        SetField(p, "state", Enum.Parse(typeof(Plugin).GetNestedType("SentinelState", BindingFlags.NonPublic)!, "SafeWait"));
        SetField(p, "sources", new ObsidianSignal[] { new("HuntAlerts", Obsidian.Mint), new("Sonar", Obsidian.Mint) });
        SetField(p, "companionSnapshot", CompanionPlugins.All.Where(x => x.AlertProvider).Select(provider =>
        {
            var exposed = DispatchProxy.Create<IExposedPlugin, ExposedPluginFixture>();
            var stub = (ExposedPluginFixture)exposed;
            stub.InternalName = provider.InternalNames[0];
            stub.IsLoaded = stub.HasConfigUi = true;
            return exposed;
        }).ToArray());
        SetField(p, "nextProviders", long.MaxValue);
        SetField(p, "nextPresentation", long.MaxValue);
        SetField(p, "display", new HuntDisplay(Tile(current, "Coerthas Western Highlands"),
            [Tile(next, "Southern Thanalan"), Tile(last, "Lower La Noscea")], 2, "Waiting for pull", "32 yalms", new(1, 31, "Machinist")));
        SetField(p, "huntArtwork", new ObsidianArtwork(static () => new(42UL, 1536, 1024)));
        var first = DateTime.Today.AddDays(-((int)DateTime.Today.DayOfWeek + 6) % 7);
        var totals = new[] { 9, 14, 10, 15, 19, 15, 10 };
        var tagged = new[] { 6, 10, 7, 12, 14, 12, 10 };
        var events = new List<HuntHistoryEntry>();
        for (int i = 0; i < 7; i++)
            for (int j = 0; j < totals[i]; j++)
            {
                var time = first.AddDays(i).AddMinutes(13 * j).ToUniversalTime();
                var hunt = (j % 3) switch { 0 => current, 1 => next, _ => last };
                events.Add(new()
                {
                    CreatureName = hunt.CreatureName, World = hunt.World, TerritoryId = hunt.TerritoryId,
                    ReportedAtUtc = time, TaggedAtUtc = j < tagged[i] ? time : null,
                    KilledAtUtc = time.AddMinutes(1),
                    CreditedAtUtc = j < tagged[i] && (i != 0 || j != 0) ? time.AddMinutes(1) : null,
                    Reward = hunt == current ? "Centurio Seals" : "Allied Seals",
                    Source = j % 2 == 0 ? "HuntAlerts" : "Sonar"
                });
            }
        var chart = Plugin.BuildChart(events, first.AddDays(6), 7);
        Check(chart.Summary == "92 reports   ·   71 tagged   ·   70 confirmed", "Summary mismatch");
        // Keep the History fixture in the current rolling week on every capture date.
        var offset = DateTime.Today - first.AddDays(6);
        config.SpawnHistory = events.Select(e => e with
        {
            ReportedAtUtc = e.ReportedAtUtc.Add(offset),
            TaggedAtUtc = e.TaggedAtUtc?.Add(offset),
            KilledAtUtc = e.KilledAtUtc?.Add(offset),
            CreditedAtUtc = e.CreditedAtUtc?.Add(offset)
        }).ToList();
        SetField(p, "historyJournal", new HuntHistoryJournal(config));
        SetField(p, "bars", chart.Bars);
        SetField(p, "summary", chart.Summary);
        SetField(p, "nextChart", long.MaxValue);
        ImGui.LoadIniSettingsFromMemory($"[Window][{Plugin.ConfigurationWindowId}]\nPos=15,23\nSize=1506,974\nCollapsed=0\n");
        return () => DrawConsumer(p);
    }

    private static void TestObsidian() => InContext(() =>
    {
        var config = new Configuration { WindowTheme = Obsidian.Theme, HistoryDays = 14 };
        config.MigrateWindowAppearance();
        Check(config.WindowTheme == 2 && config.HistoryDays == 14, "Theme migration");
        var p = CreateConsumer(config);
        foreach (var scale in new[] { 1f, 1.25f, 1.5f, 2f })
            foreach (var width in new[] { 1084f, 480f, 1506f })
            {
                ImGui.GetIO().FontGlobalScale = scale;
                config.Design.Artwork = width > 480;
                config.Design.Compact = width < 900;
                config.WindowOpacity = width == 480 ? .2f : 1;
                for (int frame = 0; frame < 6; frame++)
                {
                    ImGui.NewFrame();
                    SetField(p, "pendingModernSize", new Vector2(width, 700) * scale);
                    DrawConsumer(p);
                    ImGui.Render();
                    Check(ImGui.GetDrawData().TotalVtxCount > 0, "Missing dashboard geometry");
                }
            }
        ImGui.GetIO().FontGlobalScale = 1;
        var capture = Capture(false);
        ImGui.NewFrame(); capture(); ImGui.Render();
        var originalTheme = config.WindowTheme;
        config.WindowTheme = (int)SentinelThemeKind.Classic;
        foreach (var theme in ThemeSpec.BuiltIns.Where(t => t.Kind is SentinelThemeKind.Crystal or SentinelThemeKind.Imperial))
        {
            using (Appearance.Preview(theme))
            {
                Check(Appearance.Resolve(config.WindowTheme) == Obsidian.Theme, "Managed theme did not replace the Classic shell");
                foreach (var scale in new[] { 1f, 1.5f })
                {
                    ImGui.GetIO().FontGlobalScale = scale;
                    ImGui.NewFrame();
                    DrawConsumer(p);
                    ImGui.Render();
                    Check(ImGui.GetDrawData().TotalVtxCount > 0 && !ObsidianStyle.Active, "Empty dashboard or leaked style");
                    ImGui.NewFrame(); capture(); ImGui.Render();
                    Check(ImGui.GetDrawData().TotalVtxCount > 0, "Missing themed hunt cards");
                    if (theme == ThemeSpec.LiquidCrystal)
                    {
                        int page = config.WindowPage;
                        config.WindowPage = (int)ConfigurationPage.Theme;
                        ImGui.NewFrame(); DrawConsumer(p); ImGui.Render();
                        Check(ImGui.GetDrawData().TotalVtxCount > 0 && !ObsidianStyle.Active &&
                            Appearance.Current == theme && config.WindowTheme == (int)SentinelThemeKind.Classic,
                            "Liquid Crystal picker changed the active palette, layout or style scope");
                        config.WindowPage = page;
                    }
                }
            }
            Check(!Appearance.Managed && config.WindowTheme == (int)SentinelThemeKind.Classic, "A preview overwrote the saved local theme");
        }
        config.WindowTheme = originalTheme;
        ImGui.GetIO().FontGlobalScale = 1;
        Check(config.Enabled && config.HistoryDays == 14 && !config.FullCombatAssist, "Drawing changed hunt policy");
    });
}
