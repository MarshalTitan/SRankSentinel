using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using SentinelCore.UI;
using SentinelCore.Navigation;
using SRankSentinel;

internal static partial class Program
{
    private static unsafe void TestNavigationTooltips()
    {
        foreach (var page in Enum.GetValues<ConfigurationPage>()) InContext(() =>
        {
            var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
            var config = new Configuration { WindowTheme = 1 };
            config.Initialize(pi);
            var plugin = CreateConsumer(config);
            var nav = (SentinelModernNavItem[])typeof(Plugin).GetMethod("CreateModernNavigation",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(plugin, null)!;
            var itemIndex = Array.FindIndex(nav, item => item.Id == page.ToString());
            var item = nav[itemIndex];
            Vector2 center = default;
            var focus = false;
            nav[itemIndex] = item with { DrawIcon = context =>
            {
                center = (context.Minimum + context.Maximum) / 2;
                if (focus) ImGui.SetKeyboardFocusHere(-1);
                item.DrawIcon!(context);
            } };
            SetField(plugin, "modernNavigation", nav);
            LoadWindowPlacement(new(620, 520));
            for (var frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
            ClickConsumer(plugin, center);
            ImGui.GetIO().AddMousePosEvent(650, 250);
            for (var frame = 0; frame < 4; frame++) ConsumerFrame(plugin);
            Check(config.WindowPage == (int)page, "Mouse did not select the requested page.");
            Check(!HasTooltip(), "A clicked navigation label followed the mouse into the page.");
            ImGui.GetIO().AddMousePosEvent(-100, -100);
            focus = true;
            ConsumerFrame(plugin);
            focus = false;
            var ctx = ImGui.GetCurrentContext();
            ctx.NavDisableHighlight = false;
            ctx.NavDisableMouseHover = true;
            for (var frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
            Check(HasTooltip(), "Keyboard/controller navigation lost its icon label.");
        });
    }

    private static unsafe bool HasTooltip()
    {
        var windows = ImGui.GetCurrentContext().Windows;
        for (var index = 0; index < windows.Size; index++)
            if (windows[index].Active && (windows[index].Flags & ImGuiWindowFlags.Tooltip) != 0) return true;
        return false;
    }

    private static void TestCompanionPlugins() => InContext(() =>
    {
        Check(CompanionPlugins.All.Select(x => x.Name).SequenceEqual(new[] { "MappingTheRealm", "Lifestream", "HuntAlerts", "Sonar", "BossMod", "Wrath Combo", "Rotation Solver Reborn" }),
            "A requested companion is missing.");
        Check(CompanionPlugins.All.Where(x => x.Required).Select(x => x.Name).SequenceEqual(new[] { "MappingTheRealm", "Lifestream" }),
            "Movement and World travel must be required, while alert providers remain alternatives.");
        Check(CompanionPlugins.All[0].InternalNames.SequenceEqual(new[] { "MappingTheRealm" }) &&
            !CompanionPlugins.All[0].Setup.Contains("Install") &&
            SentinelCore.Navigation.MtrNavigation.Repository == "https://love.puni.sh/ment.json",
            "Movement must target the current Puni.sh provider only.");
        Check(CompanionPlugins.All.Where(c => c.AlertProvider).Select(c => c.Name).SequenceEqual(new[] { "HuntAlerts", "Sonar" }),
            "Optional combat plugins must not satisfy alert readiness.");
        Check(!CompanionPlugins.IsSupported("SRankSentinel") && !CompanionPlugins.IsSupported("arbitrary-plugin"),
            "Activation allowlist permits unrelated plugins.");
        var installed = CompanionPlugins.All.Select((companion, index) =>
        {
            var plugin = DispatchProxy.Create<IExposedPlugin, ExposedPluginFixture>();
            var fixture = (ExposedPluginFixture)plugin;
            fixture.InternalName = companion.InternalNames[0];
            fixture.IsLoaded = index % 2 == 0;
            return plugin;
        }).ToArray();
        Check(CompanionPlugins.Find(installed, CompanionPlugins.All[3])?.InternalName == "SonarPlugin", "Sonar's real internal ID is not recognized.");
        var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
        ((RecordingPluginInterface)pi).InstalledPlugins = installed;
        var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.Plugins };
        var plugin = CreateConsumer(config);
        SetField(plugin, "pi", pi);
        LoadWindowPlacement(new(620, 520));
        for (var frame = 0; frame < 4; frame++) ConsumerFrame(plugin);
        foreach (var companion in CompanionPlugins.All)
            Check(CompanionPlugins.Find(installed, companion) is not null, "Installed companion was not found.");
        Check(CompanionPluginActivation.UnavailableReason(installed[1])!.Contains("unavailable"),
            "Unknown Dalamud wrappers must fail closed and direct the user to the installer.");
        ((ExposedPluginFixture)installed[1]).IsOutdated = true;
        Check(CompanionPluginActivation.UnavailableReason(installed[1])!.StartsWith("Update"), "Outdated plugins must not enable.");
        ((RecordingPluginInterface)pi).InstalledPlugins = [];
        typeof(Plugin).GetMethod("CompanionInventoryChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(plugin, [null]);
        for (var frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
        Check(((IExposedPlugin[])typeof(Plugin).GetField("companionSnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(plugin)!).Length == 0, "Plugin removal left the card inventory stale.");
        Check(ImGui.GetDrawData().TotalVtxCount > 0, "Missing-plugin state did not render.");
    });

    private static void TestCompanionRequirements()
    {
        static IExposedPlugin Alert(string name, bool loaded, bool outdated = false)
        {
            var plugin = DispatchProxy.Create<IExposedPlugin, ExposedPluginFixture>();
            var fixture = (ExposedPluginFixture)plugin;
            fixture.InternalName = name;
            fixture.IsLoaded = loaded;
            fixture.IsOutdated = outdated;
            return plugin;
        }

        var config = new Configuration();
        foreach (var assist in new[] { false, true })
        foreach (var rotation in Enum.GetValues<CombatRotationProvider>())
        foreach (var hunt in new[] { false, true })
        foreach (var sonar in new[] { false, true })
        foreach (var watchHunt in new[] { false, true })
        foreach (var watchSonar in new[] { false, true })
        {
            config.FullCombatAssist = assist;
            config.RotationProvider = rotation;
            config.EnableHuntAlertsFallback = watchHunt;
            config.EnableSonarFallback = watchSonar;
            IExposedPlugin[] installed = [Alert("HuntAlerts", hunt), Alert("SonarPlugin", sonar)];
            bool alerts = CompanionPlugins.HasAnnouncements(config, installed);
            Check(alerts == (hunt && watchHunt || sonar && watchSonar), "An unwatched or disabled source satisfied readiness.");
            foreach (var companion in CompanionPlugins.All)
            {
                var expected = companion.Name switch
                {
                    "HuntAlerts" or "Sonar" => !alerts,
                    "BossMod" => assist,
                    "Wrath Combo" => assist && rotation == CombatRotationProvider.WrathCombo,
                    "Rotation Solver Reborn" => assist && rotation == CombatRotationProvider.RotationSolverReborn,
                    _ => true,
                };
                Check(companion.Needed(config, alerts) == expected, companion.Name + " dependency did not follow the active mode.");
            }
        }
        Check(!CompanionPlugins.HasAnnouncements(config, [Alert("Sonar", true, true)]), "An incompatible source claimed readiness.");
        Check(CompanionPlugins.HasAnnouncements(config, [Alert("SonarPlugin", false), Alert("Sonar", true)]),
            "Disabled copy hid the loaded announcement provider.");
        Check(!CompanionPlugins.HasAnnouncements(config, []), "Missing sources claimed readiness.");
    }

    private static void TestActivationContract()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var assembly = typeof(IDalamudPluginInterface).Assembly;
        var exposed = assembly.GetType("Dalamud.Plugin.ExposedPlugin", true)!;
        var local = assembly.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin", true)!;
        Check(exposed.GetFields(flags).Count(field => field.FieldType == local) == 1,
            "Dalamud's exposed-plugin backing field changed.");
        foreach (var name in new[] { "IsInDefaultProfile", "State", "Manifest", "EffectiveWorkingPluginId" })
            Check(local.GetProperty(name, flags) is not null, "Missing loader contract: " + name);
        var load = local.GetMethods(flags).Single(method => method.Name == "LoadAsync" && method.GetParameters().Length == 3);
        Check(load.GetParameters()[1].ParameterType == typeof(bool) &&
            load.GetParameters()[2].ParameterType == typeof(CancellationToken) &&
            Enum.GetNames(load.GetParameters()[0].ParameterType).Contains("Installer"), "Loader signature changed.");
        var profile = assembly.GetType("Dalamud.Plugin.Internal.Profiles.Profile", true)!;
        Check(profile.GetMethod("AddOrUpdateAsync", flags, [typeof(Guid), typeof(string), typeof(bool), typeof(bool)]) is not null,
            "Persistent profile enable operation changed.");
        Check(assembly.GetType("Dalamud.Plugin.Internal.PluginManager", true)!.GetProperty("SafeMode", flags) is not null &&
            assembly.GetType("Dalamud.Plugin.Internal.Profiles.ProfileManager", true)!.GetProperty("IsBusy", flags) is not null &&
            assembly.GetType("Dalamud.Plugin.Internal.Profiles.ProfileManager", true)!.GetProperty("DefaultProfile", flags) is not null &&
            local.GetProperty("Manifest", flags)!.PropertyType.GetProperty("ScheduledForDeletion", flags) is not null,
            "Dalamud's safe-mode, collection, or removal guard changed.");
        foreach (var name in new[] { "Dalamud.Plugin.Internal.PluginManager", "Dalamud.Plugin.Internal.Profiles.ProfileManager" })
        {
            var type = assembly.GetType(name, true)!;
            var service = assembly.GetType("Dalamud.Service`1", true)!.MakeGenericType(type);
            Check(service.GetMethod("Get", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is not null,
                "Dalamud service accessor changed.");
        }
    }

    private static HuntAlertSnapshot HistoryAlert(DateTime time, string name = "Tyger", int instance = 1) =>
        new("srank", "Coeurl", name, 813, name == "Tyger" ? 8910u : 8911u, 0, instance, 13, 17, time);

    private static void TestHistoryPersistence()
    {
        var config = new Configuration();
        var journal = new HuntHistoryJournal(config);
        var now = DateTime.UtcNow;
        var alert = HistoryAlert(now);
        Check(journal.Spawn(alert, "HuntAlerts"), "First spawn was not recorded.");
        Check(!journal.Spawn(alert with { ReceivedAtUtc = now.AddMinutes(15) }, "Sonar"), "Two sources duplicated the same live spawn.");
        Check(journal.Spawn(alert with { ReceivedAtUtc = now.AddHours(3) }, "Sonar"), "A later spawn was lost.");
        for (var index = 0; index < 600; index++) journal.Spawn(HistoryAlert(now.AddHours(index * 3 + 6)), "HuntAlerts");
        Check(config.SpawnHistory.Count == HuntHistoryJournal.Capacity, "Spawn history is not bounded.");
        var reloaded = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
        Check(new HuntHistoryJournal(reloaded).Snapshot().Spawns.Length == 500 &&
            reloaded.WindowTheme == config.WindowTheme && reloaded.CloseSafeProfile.WaitingDistance == config.CloseSafeProfile.WaitingDistance,
            "History persistence changed theme or hunt values.");
        var view = journal.Snapshot().Spawns;
        view[0].CreatureName = "mutated snapshot";
        Check(config.SpawnHistory[^1].CreatureName == "Tyger", "UI snapshot mutated persistent history.");
        var old = JsonSerializer.Deserialize<Configuration>("{\"Version\":16,\"WindowTheme\":1,\"WindowPage\":2}")!;
        Check(old.SpawnHistory.Count == 0 && old.CreditedHistory.Count == 0 && old.WindowTheme == 1 && old.WindowPage == 2,
            "Existing installs did not start with empty history while retaining their appearance.");
        var creditedConfig = new Configuration();
        var creditedJournal = new HuntHistoryJournal(creditedConfig);
        for (var index = 0; index < 510; index++)
        {
            var time = now.AddHours(index * 3);
            var next = HistoryAlert(time);
            creditedJournal.Tag(next, time);
            creditedJournal.Kill(next, true, time.AddSeconds(1));
            creditedJournal.Reward("Coeurl", 813, 1, next, true, time.AddSeconds(2), "Sack of Nuts");
        }
        Check(creditedConfig.CreditedHistory.Count == 500 && creditedConfig.SpawnHistory.Count == 500,
            "Credited history is not bounded independently.");
    }

    private static void TestWorldVisitDeathHistory()
    {
        var config = new Configuration();
        var journal = new HuntHistoryJournal(config);
        var now = DateTime.UtcNow;
        var alert = HistoryAlert(now) with { World = "Kraken" };
        Check(journal.Spawn(alert, "Sonar"), "The destination hunt report was lost.");
        journal.Kill(alert, false, now.AddSeconds(15));

        var restored = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
        var killed = restored.SpawnHistory.Single();
        Check(killed.World == alert.World && killed.KilledAtUtc is not null &&
            killed.TaggedAtUtc is null && killed.CreditedAtUtc is null && restored.CreditedHistory.Count == 0,
            "The killed destination must remain in History without a tag or personal credit.");
    }

    private static void TestHistoryCredit()
    {
        foreach (var rewardFirst in new[] { false, true })
        {
            var config = new Configuration();
            var journal = new HuntHistoryJournal(config);
            var now = DateTime.UtcNow;
            var alert = HistoryAlert(now);
            journal.Spawn(alert, "Sonar");
            journal.Tag(alert, now.AddSeconds(1));
            if (rewardFirst)
                Check(!journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(5), "Sack of Nuts"), "Reward alone became credit.");
            journal.Kill(alert, true, now.AddSeconds(6));
            if (!rewardFirst)
                Check(journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(7), "Sack of Nuts"), "Tagged killed hunt did not receive credit.");
            Check(config.CreditedHistory.Count == 1 && config.SpawnHistory[0].CreditedAtUtc is not null, "Credit was not recorded in both views.");
            Check(journal.TakeConfirmedS() == 1 && journal.TakeConfirmedS() == 0, "A fresh S credit must emit exactly once.");
            Check(new HuntHistoryJournal(config).TakeConfirmedS() == 0, "Never replay credits on reload.");
            Check(!journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(8), "Sack of Nuts") && config.CreditedHistory.Count == 1,
                "Repeated reward lines duplicated credit.");
            Check(journal.TakeConfirmedS() == 0, "A repeated receipt emitted a duplicate event.");

            var ss = alert with { HuntType = "ssrank", ReceivedAtUtc = now.AddHours(4) };
            var ssJournal = new HuntHistoryJournal(new Configuration());
            ssJournal.Spawn(ss, "Sonar");
            ssJournal.Tag(ss, ss.ReceivedAtUtc.AddSeconds(1));
            ssJournal.Kill(ss, true, ss.ReceivedAtUtc.AddSeconds(6));
            Check(ssJournal.Reward("Coeurl", 813, 1, ss, true, ss.ReceivedAtUtc.AddSeconds(7), "Sack of Nuts")
                && ssJournal.TakeConfirmedS() == 0, "An SS credit must never increment the S goal.");
            var reload = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
            Check(reload.CreditedHistory[0].Reward == "Sack of Nuts" && reload.CreditedHistory[0].TaggedAtUtc is not null,
                "Confirmed tag/credit did not survive reload.");
        }
    }

    private static void TestHistoryCreditRejections()
    {
        var config = new Configuration();
        var journal = new HuntHistoryJournal(config);
        var now = DateTime.UtcNow;
        var alert = HistoryAlert(now);
        journal.Spawn(alert, "HuntAlerts");
        journal.Kill(alert, false, now.AddSeconds(3));
        Check(!journal.Reward("Coeurl", 813, 1, alert, false, now.AddSeconds(4), "Allied Seal"), "Dead-on-arrival mark earned credit.");
        alert = alert with { ReceivedAtUtc = now.AddHours(3) };
        now = alert.ReceivedAtUtc;
        journal.Tag(alert, now);
        journal.Kill(alert, false, now.AddSeconds(3));
        Check(!journal.Reward("Coeurl", 813, 1, alert, false, now.AddSeconds(4), "Allied Seal"), "Reset pull without re-tag earned credit.");
        alert = alert with { ReceivedAtUtc = now.AddHours(3) };
        now = alert.ReceivedAtUtc;
        journal.Tag(alert, now);
        journal.Kill(alert, true, now.AddSeconds(3));
        Check(!journal.Reward("Gilgamesh", 813, 1, alert, true, now.AddSeconds(4), "Allied Seal") &&
            !journal.Reward("Coeurl", 814, 1, alert, true, now.AddSeconds(4), "Allied Seal") &&
            !journal.Reward("Coeurl", 813, 2, alert, true, now.AddSeconds(4), "Allied Seal") &&
            !journal.Reward("Coeurl", 813, 1, alert, true, now.AddMinutes(1), "Allied Seal"), "Reward escaped its hunt context/time window.");
        var reload = new HuntHistoryJournal(JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!);
        Check(!reload.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(4), "Allied Seal"), "Reload restored an unconfirmed credit candidate.");
        var other = HistoryAlert(now, "Other mark");
        journal.Tag(other, now);
        journal.Kill(other, true, now.AddSeconds(3));
        Check(!journal.Reward("Coeurl", 813, 1, null, false, now.AddSeconds(4), "Allied Seal") && config.CreditedHistory.Count == 0,
            "Ambiguous generic currency was assigned to a hunt.");
    }

    private static void TestRewardReceipts()
    {
        var names = new[] { "Allied Seal", "Centurio Seal", "Sack of Nuts", "Sacks of Nuts", "同盟記章" };
        foreach (var text in new[] { "You obtain 100 Allied Seals.", "You receive 100 Centurio Seals.",
                     "You obtain 100 sacks of Nuts.", "同盟記章を１００入手した！" })
            Check(HuntRewardReceipt.Match(text, names) is not null, "Positive reward was not recognized: " + text);
        foreach (var text in new[] { "Tyger was defeated.", "You obtain 100 gil.", "You spend 100 Allied Seals.",
                     "You obtain 0 Allied Seals.", "You cannot obtain 100 Allied Seals.", "同盟記章を０入手した！" })
            Check(HuntRewardReceipt.Match(text, names) is null, "Non-reward became credit: " + text);
    }

    private static unsafe void TestPopulatedHistory()
    {
        foreach (var scale in new[] { 1f, 1.5f, 2f }) InContext(() =>
        {
            ImGui.GetIO().FontGlobalScale = scale;
            var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.History };
            var journal = new HuntHistoryJournal(config);
            for (var index = 0; index < 30; index++)
            {
                var now = DateTime.UtcNow.AddHours(-index * 3);
                var alert = HistoryAlert(now);
                if (index % 3 == 0)
                {
                    journal.Spawn(alert, "Sonar");
                    continue;
                }
                journal.Tag(alert, now);
                if (index % 3 == 1) continue;
                journal.Kill(alert, true, now.AddSeconds(5));
                journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(6), "Sack of Nuts");
            }
            var plugin = CreateConsumer(config);
            var savedHistory = JsonSerializer.Serialize(config);
            foreach (var size in new[] { new Vector2(620, 520), new Vector2(1040, 860) })
            {
                LoadWindowPlacement(size * scale);
                for (var frame = 0; frame < 20; frame++) ConsumerFrame(plugin);
                CheckShellGeometry(Plugin.ConfigurationWindowId, scale);
                var spawns = FindWindow(Plugin.ConfigurationWindowId, "##SpawnHistory");
                Check(spawns.ContentSize.Y > spawns.Size.Y && spawns.ContentSize.X <= spawns.Size.X + 1,
                    "Spawn history cannot scroll independently or overflows horizontally.");
                var activity = FindWindow(Plugin.ConfigurationWindowId, "History.Activity");
                Check(activity.DC.CursorMaxPos.X <= activity.Pos.X + activity.Size.X + 1f &&
                    activity.DC.CursorMaxPos.Y <= activity.Pos.Y + activity.Size.Y + 1f && !activity.ScrollbarX && !activity.ScrollbarY,
                    "Stacked history chart overflows its Core card.");
                var datePadding = activity.InnerClipRect.Max.Y - activity.DC.CursorMaxPos.Y;
                Check(datePadding >= 8f * scale - 1f,
                    $"History date labels reach the clip boundary at scale {scale}: {datePadding}px.");
                Check(activity.Size.Y < 176f * scale, "The compact chart retained the old footer height.");
                var windows = ImGui.GetCurrentContext().Windows;
                for (var index = 0; index < windows.Size; index++)
                    Check(!Marshal.PtrToStringUTF8((nint)windows[index].Name)!.Contains("##CreditedHistory"),
                        "The redundant credit section returned.");
                Check(JsonSerializer.Serialize(config) == savedHistory, "Rendering unified history changed saved reports or credit evidence.");
            }
        });
    }

    private static void TestMovementDependency() => InContext(() =>
    {
        var exposed = DispatchProxy.Create<IExposedPlugin, ExposedPluginFixture>();
        var fixture = (ExposedPluginFixture)exposed;
        fixture.InternalName = "MappingTheRealm";
        var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
        var inventory = (RecordingPluginInterface)pi;
        var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.Plugins };
        var plugin = CreateConsumer(config);
        SetField(plugin, "pi", pi);
        LoadWindowPlacement(new(780, 590));
        var changed = typeof(Plugin).GetMethod("CompanionInventoryChanged", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var read = typeof(Plugin).GetMethod("ObsidianPlugins", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Check(MtrDependency.From(null, false).ActionLabel is null, "Unknown inventory offered a dependency action.");
        foreach (var theme in ThemeSpec.BuiltIns)
        {
            using var preview = Appearance.Preview(theme);
            foreach (var state in new[] { "missing", "disabled", "outdated", "loaded", "missing" })
            {
                inventory.InstalledPlugins = state == "missing" ? [] : [exposed];
                fixture.IsLoaded = state is "loaded" or "outdated";
                fixture.IsOutdated = state == "outdated";
                changed.Invoke(plugin, [null]);
                for (int frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
                var installed = (IExposedPlugin[])read.Invoke(plugin, null)!;
                var decision = MtrDependency.From(CompanionPlugins.Find(installed, CompanionPlugins.All[0]));
                Check(decision.ShowRepository == (state == "missing") &&
                    decision.ActionLabel == (state == "missing" ? "Copy Puni.sh repository" : "Open Settings") &&
                    decision.Current == (state == "loaded") && decision.NeedsUpdate == (state == "outdated"),
                    $"Stale MTR action or status for {theme.Name}/{state}");
                Check(ImGui.GetDrawData().TotalVtxCount > 0 && !ObsidianStyle.Active, $"Theme failed for {theme.Name}/{state}");
            }
        }
    });

    private static unsafe void TestCompanionCardLayout()
    {
        foreach (var scale in new[] { 1f, 1.5f, 2f })
        foreach (var size in new[] { new Vector2(480, 520), new Vector2(620, 520) })
        foreach (var state in new[] { "missing", "disabled", "outdated", "loaded" }) InContext(() =>
        {
            ImGui.GetIO().FontGlobalScale = scale;
            var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
            if (state != "missing") ((RecordingPluginInterface)pi).InstalledPlugins = CompanionPlugins.All.Select(companion =>
            {
                var exposed = DispatchProxy.Create<IExposedPlugin, ExposedPluginFixture>();
                var fixture = (ExposedPluginFixture)exposed;
                fixture.InternalName = companion.InternalNames[0];
                fixture.IsLoaded = state is "loaded" or "outdated";
                fixture.IsOutdated = state == "outdated";
                fixture.HasConfigUi = true;
                return exposed;
            }).ToArray();
            var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.Plugins };
            var plugin = CreateConsumer(config);
            SetField(plugin, "pi", pi);
            LoadWindowPlacement(size * scale);
            for (var frame = 0; frame < 20; frame++) ConsumerFrame(plugin);
            var page = FindWindow(Plugin.ConfigurationWindowId, "##Modern2Page");
            Check(page.ContentSize.X <= page.Size.X + 1f && !page.ScrollbarX,
                $"Companion page overflow at {size.X}/{scale}/{state}.");
            var background = Obsidian.Color(state == "loaded" ? 0x12362cu : 0x3b1e23u);
            var expected = ImGui.ColorConvertFloat4ToU32(background);
            var vertices = page.DrawList.VtxBuffer;
            var coloured = 0;
            for (var index = 0; index < vertices.Size; index++)
            {
                var vertex = vertices[index];
                if (vertex.Col != expected) continue;
                coloured++;
                Check(vertex.Pos.X >= page.Pos.X - 1f && vertex.Pos.X <= page.Pos.X + page.Size.X + 1f,
                    $"Status card leaves the page at {size.X}/{scale}/{state}.");
            }
            Check(coloured >= 16, $"No status-dependent card fill at {size.X}/{scale}/{state}.");
        });
    }

    private static void TestEmptyHistoryLayout()
    {
        foreach (var scale in new[] { 1f, 1.5f, 2f }) InContext(() =>
        {
            ImGui.GetIO().FontGlobalScale = scale;
            var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.History };
            var before = JsonSerializer.Serialize(config);
            var plugin = CreateConsumer(config);
            LoadWindowPlacement(new Vector2(620, 520) * scale);
            for (var frame = 0; frame < 20; frame++) ConsumerFrame(plugin);
            foreach (var label in new[] { "Reports", "Today", "Tagged", "Credits" })
            {
                var metric = FindWindow(Plugin.ConfigurationWindowId, "History.Metric." + label);
                Check(metric.ContentSize.X <= metric.Size.X + 1f && !metric.ScrollbarY,
                    "Empty-history metric card is clipped.");
            }
            Check(config.SpawnHistory.Count == 0 && config.CreditedHistory.Count == 0 && JsonSerializer.Serialize(config) == before,
                "Rendering empty History fabricated records or changed configuration.");
        });
    }

    private static void TestHistoryClearing()
    {
        foreach (var credited in new[] { false, true })
        {
            var config = new Configuration();
            var journal = new HuntHistoryJournal(config);
            var now = DateTime.UtcNow;
            var alert = HistoryAlert(now);
            journal.Tag(alert, now);
            journal.Kill(alert, true, now.AddSeconds(1));
            journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(2), "Sack of Nuts");
            var other = JsonSerializer.Serialize(credited ? config.SpawnHistory : config.CreditedHistory);
            Check(journal.Clear(credited), "Nonempty history did not clear.");
            Check((credited ? config.CreditedHistory : config.SpawnHistory).Count == 0 &&
                JsonSerializer.Serialize(credited ? config.SpawnHistory : config.CreditedHistory) == other,
                "Clearing one history altered the other section.");
            Check(!journal.Clear(credited), "Empty history claimed to change.");
            Check(!journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(3), "Sack of Nuts"), "Clearing history duplicated an existing credit.");
            var reload = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!;
            Check((credited ? reload.CreditedHistory : reload.SpawnHistory).Count == 0,
                "Cleared history reappeared after reload.");
        }
        foreach (var rewardFirst in new[] { false, true })
        foreach (var betweenEvidence in new[] { false, true })
        {
            var config = new Configuration();
            var journal = new HuntHistoryJournal(config);
            var now = DateTime.UtcNow;
            var alert = HistoryAlert(now);
            journal.Tag(alert, now);
            if (betweenEvidence)
            {
                if (rewardFirst) journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(1), "Sack of Nuts");
                else journal.Kill(alert, true, now.AddSeconds(1));
            }
            journal.Clear(false);
            if (rewardFirst)
            {
                if (!betweenEvidence) journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(1), "Sack of Nuts");
                journal.Kill(alert, true, now.AddSeconds(2));
            }
            else
            {
                if (!betweenEvidence) journal.Kill(alert, true, now.AddSeconds(1));
                journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(2), "Sack of Nuts");
            }
            Check(config.SpawnHistory.Count == 0 && config.CreditedHistory.Count == 1,
                "Clearing reports lost an active tag/receipt or restored the cleared reports.");
        }
    }

    private static void TestHistoryClearInput()
    {
        foreach (var key in new[] { ImGuiKey.None, ImGuiKey.Space, ImGuiKey.GamepadFaceDown }) InContext(() =>
        {
            var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
            var store = (RecordingPluginInterface)pi;
            var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.History };
            config.Initialize(pi);
            var journal = new HuntHistoryJournal(config);
            var now = DateTime.UtcNow;
            var alert = HistoryAlert(now);
            journal.Tag(alert, now);
            journal.Kill(alert, true, now.AddSeconds(1));
            journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(2), "Sack of Nuts");
            var plugin = CreateConsumer(config);
            SetField(plugin, "historyJournal", journal);
            var draw = typeof(Plugin).GetMethod("DrawClearHistoryButton", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var savedBefore = store.SaveCalls;
            var focus = false;
            Vector2 minimum = default, maximum = default;
            using var style = new SentinelModernStyleScope();
            void Frame()
            {
                ImGui.NewFrame();
                style.PushAppShell();
                try
                {
                    ImGui.SetNextWindowPos(Vector2.Zero, ImGuiCond.Always);
                    ImGui.SetNextWindowSize(new Vector2(520, 320), ImGuiCond.Always);
                    ImGui.Begin("History-clear-test", ImGuiWindowFlags.NoSavedSettings);
                    try
                    {
                        if (focus) ImGui.SetKeyboardFocusHere();
                        draw.Invoke(plugin, [config.SpawnHistory.Count + config.CreditedHistory.Count]);
                        minimum = ImGui.GetItemRectMin(); maximum = ImGui.GetItemRectMax();
                    }
                    finally { ImGui.End(); }
                }
                finally { style.Pop(); }
                ImGui.Render();
            }
            Frame(); Frame();
            var io = ImGui.GetIO();
            if (key == ImGuiKey.None)
            {
                var center = (minimum + maximum) / 2;
                io.AddMousePosEvent(center.X, center.Y); Frame();
                io.AddMouseButtonEvent(0, true); Frame();
                io.AddMouseButtonEvent(0, false); Frame();
            }
            else
            {
                focus = true; Frame(); focus = false; Frame();
                io.AddKeyEvent(key, true); Frame();
                io.AddKeyEvent(key, false); Frame();
            }
            Check(config.SpawnHistory.Count == 0 && config.CreditedHistory.Count == 0 && store.SaveCalls == savedBefore + 1,
                $"{key} did not clear unified history and save exactly once.");
            var reloaded = JsonSerializer.Deserialize<Configuration>(store.SavedJson!)!;
            Check(reloaded.SpawnHistory.Count == 0 && reloaded.CreditedHistory.Count == 0 && reloaded.WindowTheme == 1 &&
                reloaded.WindowPage == (int)ConfigurationPage.History, "Clear-history persistence changed appearance.");
            io.AddKeyEvent(ImGuiKey.Space, true); Frame();
            io.AddKeyEvent(ImGuiKey.Space, false); Frame();
            Check(store.SaveCalls == savedBefore + 1, "Disabled empty clear button saved again.");
        });
    }

    private static void TestHistoryDataCenterFilters()
    {
        var config = JsonSerializer.Deserialize<Configuration>("{\"Version\":16}")!;
        Check(config.HuntDataCenters == NorthAmericanDataCenters.All && config.TagAt75Percent &&
            config.TagAt50Percent && config.TagAt25Percent && config.RetagAfterRaise,
            "Existing settings did not default to all DCs and all new checkpoints.");
        var worlds = new Dictionary<string, VisitWorld>
        {
            ["Balmung"] = new(91, "Balmung", 8, "Crystal", 2),
            ["Seraph"] = new(405, "Seraph", 11, "Dynamis", 2),
            ["Midgardsormr"] = new(65, "Midgardsormr", 4, "Aether", 2),
            ["Leviathan"] = new(64, "Leviathan", 5, "Primal", 2),
        };
        var now = DateTime.UtcNow;
        var journal = new HuntHistoryJournal(config, name =>
            DataCenterHunting.Allows(worlds.GetValueOrDefault(name), config.HuntDataCenters));
        var report = HistoryAlert(now);
        var primal = report with { World = "Leviathan" };
        Check(journal.Spawn(primal, "Sonar"), "An initially enabled Primal report was dropped.");
        config.HuntDataCenters = NorthAmericanDataCenters.Crystal | NorthAmericanDataCenters.Dynamis;
        var aether = report with { World = "Midgardsormr" };
        Check(!journal.Spawn(aether, "Sonar") && !journal.Spawn(aether, "HuntAlerts"),
            "A provider bypassed the disabled DC history gate.");
        Check(journal.Spawn(report with { World = "Balmung" }, "Sonar") &&
            journal.Spawn(report with { World = "Seraph" }, "HuntAlerts") && journal.VisibleReports().Length == 2,
            "Enabled DCs did not contribute the expected reports.");
        Check(!journal.MarkKnownDeaths(primal.World, primal.TerritoryId, primal.Instance, now.AddSeconds(1),
            _ => true, _ => false, primal.Key), "Passive history bypassed the active kill guard.");
        Check(journal.MarkKnownDeaths(primal.World, primal.TerritoryId, primal.Instance, now.AddSeconds(2),
            _ => true, _ => false, null), "A disabled DC prevented cleanup of an existing report.");
        Check(!journal.MarkKnownDeaths(aether.World, aether.TerritoryId, aether.Instance, now.AddSeconds(2),
            _ => true, _ => false, null), "Unknown death created a History report.");
        config.HuntDataCenters = NorthAmericanDataCenters.All;
        Check(journal.Spawn(aether, "HuntAlerts") && journal.VisibleReports().Length == 4 &&
            journal.VisibleReports().Single(entry => entry.World == primal.World).KilledAtUtc is not null,
            "Re-enabling a DC did not admit new reports or retain known kill evidence.");
    }

    private static void TestHistoryExpansionFilters()
    {
        var config = new Configuration();
        var journal = new HuntHistoryJournal(config);
        var now = DateTime.UtcNow;
        var centurio = HistoryAlert(now, "Chernobog") with { TerritoryId = HuntCatalog.ChernobogTerritoryId };
        Check(!journal.Spawn(centurio, "Sonar") && !journal.Tag(centurio, now) && !journal.Kill(centurio, false, now),
            "Disabled Centurio reports or local observations were recorded.");
        config.EnableCenturio = true;
        Check(journal.Spawn(centurio, "Sonar"), "Enabling Centurio did not allow new reports.");
        var alert = HistoryAlert(now);
        Check(journal.Spawn(alert, "HuntAlerts"), "Enabled Shadowbringers report was dropped.");
        var saved = JsonSerializer.Serialize(config.SpawnHistory);
        config.EnableCenturio = false;
        Check(journal.VisibleReports().Length == 1 && journal.VisibleReports()[0].TerritoryId == 813 &&
            JsonSerializer.Serialize(config.SpawnHistory) == saved, "Filtering erased saved history or displayed disabled reports.");
        config.EnableCenturio = true;
        Check(journal.VisibleReports().Length == 2, "Re-enabling Centurio did not reveal its previously saved report.");
        foreach (var territory in HuntCatalog.SupportedTerritoryIds)
        {
            var expansion = HuntCatalog.GetExpansion(territory);
            var filtered = new Configuration
            {
                EnableCenturio = false, EnableShadowbringers = false, EnableEndwalker = false, EnableDawntrail = false,
            };
            var filteredJournal = new HuntHistoryJournal(filtered);
            var report = alert with { TerritoryId = territory };
            Check(!filteredJournal.Spawn(report, "Sonar"), "Disabled expansion was recorded: " + expansion);
            switch (expansion)
            {
                case SupportedExpansion.Centurio: filtered.EnableCenturio = true; break;
                case SupportedExpansion.Shadowbringers: filtered.EnableShadowbringers = true; break;
                case SupportedExpansion.Endwalker: filtered.EnableEndwalker = true; break;
                case SupportedExpansion.Dawntrail: filtered.EnableDawntrail = true; break;
            }
            Check(filteredJournal.Spawn(report, "Sonar"), "Enabled expansion was not recorded: " + expansion);
        }
        var ss = alert with { HuntType = "ssrank", CreatureName = HuntCatalog.ForgivenRebellionName,
            MarkDataId = HuntCatalog.ForgivenRebellionDataId };
        config.EnableShadowbringers = false;
        Check(!journal.Spawn(ss, "Sonar"), "Disabled SS expansion was recorded.");
        config.EnableShadowbringers = true;
        Check(journal.Spawn(ss, "Sonar"), "Enabled SS expansion was not recorded.");
        // A filter change must not destroy proof for a hunt already recorded and tagged.
        journal.Tag(alert, now);
        config.EnableShadowbringers = false;
        journal.Kill(alert, true, now.AddSeconds(1));
        Check(journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(2), "Sack of Nuts"),
            "Changing an expansion filter lost active credit evidence.");
        var reload = new HuntHistoryJournal(JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!);
        Check(reload.VisibleReports().Length == 1 && reload.Snapshot().Spawns.Length == 3,
            "Filtered display or saved history failed to survive reload.");
        // These early rejections must not touch game services or save a fabricated report.
        var plugin = CreateConsumer(new Configuration { Enabled = false, EnableCenturio = true });
        var observe = typeof(Plugin).GetMethod("ObserveHistorySpawn", BindingFlags.Instance | BindingFlags.NonPublic)!;
        observe.Invoke(plugin, ["srank", "Coeurl", "Chernobog", HuntCatalog.ChernobogTerritoryId, 1, "Sonar", now]);
        SetField(plugin, "config", new Configuration());
        observe.Invoke(plugin, ["srank", "Coeurl", "Chernobog", HuntCatalog.ChernobogTerritoryId, 1, "Sonar", now]);
        Check(typeof(Plugin).GetField("historyJournal", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(plugin) is null,
            "Disabled plugin/expansion reached the recorder.");
    }

    private static void TestHistoryActivity()
    {
        var today = new DateTime(2026, 10, 6);
        HuntHistoryEntry Entry(int daysAgo, bool tagged = false) => new()
        {
            ReportedAtUtc = today.AddDays(-daysAgo).AddHours(12).ToUniversalTime(),
            TaggedAtUtc = tagged ? today.AddHours(13).ToUniversalTime() : null,
        };
        var entries = new[] { Entry(0), Entry(0, true), Entry(0, true), Entry(6), Entry(6, true), Entry(7, true), Entry(-1, true) };
        entries[1].CreditedAtUtc = entries[1].TaggedAtUtc;
        entries[5].CreditedAtUtc = entries[5].TaggedAtUtc; // outside this week
        var week = HuntHistoryActivity.BuildWeek(entries, today.AddHours(19));
        Check(week.Sum(day => day.Tagged) == 3 && week.Sum(day => day.Confirmed) == 1,
            "Weekly counts mixed report dates or counted tags as credit.");
        var now = DateTime.UtcNow;
        var alert = HistoryAlert(now);
        var cfg = new Configuration();
        var journal = new HuntHistoryJournal(cfg);
        journal.Spawn(alert, "Sonar");
        var saved = journal.Snapshot().Spawns.Single();
        Check(saved.InstanceLabel == "" && (saved with { Instance = 2 }).InstanceLabel == " · Instance 2", "Legacy instance display.");
        Check(journal.ObserveTopology(alert, true) && !journal.ObserveTopology(alert, false), "First observed topology was lost.");
        var first = journal.Snapshot().Spawns.Single();
        Check(first.InstanceLabel == " · Instance 1" && first.AlertKey == saved.AlertKey && first.Instance == saved.Instance, "Topology changed hunt identity.");
        Check((first with { HadPublicInstances = false }).InstanceLabel == "" &&
            JsonSerializer.Deserialize<HuntHistoryEntry>(JsonSerializer.Serialize(first))!.InstanceLabel == first.InstanceLabel, "Topology did not survive reload.");
        Check(week.Length == 7 && week[0].Date == today.AddDays(-6) && week[^1].Date == today,
            "Activity did not use seven local calendar days.");
        Check(week[0].Reported == 2 && week[0].Tagged == 1 && week[0].Untagged == 1 &&
            week[^1].Reported == 3 && week[^1].Tagged == 2 && week[^1].Untagged == 1,
            "Tagged segments were double counted or assigned to tag date instead of report date.");
        Check(week.Sum(day => day.Reported) == 5 && week.All(day => day.Tagged + day.Untagged == day.Reported) &&
            week.Skip(1).Take(5).All(day => day.Reported == 0), "Outside-week or empty-day data was fabricated.");
        Check(HuntHistoryActivity.BuildWeek([], today).All(day => day.Reported == 0 && day.Tagged == 0),
            "Empty history fabricated chart data.");
    }

    private static void TestUnifiedHistoryClearing()
    {
        foreach (var rewardFirst in new[] { false, true })
        {
            var config = new Configuration();
            var journal = new HuntHistoryJournal(config);
            var now = DateTime.UtcNow;
            var alert = HistoryAlert(now);
            journal.Tag(alert, now);
            if (rewardFirst) journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(1), "Sack of Nuts");
            else journal.Kill(alert, true, now.AddSeconds(1));
            config.CreditedHistory.Add(new HuntHistoryEntry { CreatureName = "Legacy credit", CreditedAtUtc = now });
            Check(journal.ClearAll() && config.SpawnHistory.Count == 0 && config.CreditedHistory.Count == 0,
                "Unified clear left visible or legacy records.");
            Check(!journal.ClearAll(), "Empty unified history claimed a change.");
            if (rewardFirst) journal.Kill(alert, true, now.AddSeconds(2));
            else journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(2), "Sack of Nuts");
            Check(config.SpawnHistory.Count == 0 && config.CreditedHistory.Count == 1,
                "Unified clear discarded active credit evidence or restored cleared reports.");
            Check(!journal.Reward("Coeurl", 813, 1, alert, true, now.AddSeconds(3), "Sack of Nuts"),
                "Unified clear duplicated confirmed credit.");
        }
    }
}

public class ExposedPluginFixture : DispatchProxy
{
    public string InternalName { get; set; } = string.Empty;
    public bool IsLoaded { get; set; }
    public bool IsOutdated { get; set; }
    public bool HasConfigUi { get; set; }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
    {
        "get_InternalName" => InternalName,
        "get_Name" => InternalName,
        "get_Version" => InternalName == "MappingTheRealm" ? new Version(2, 0, 0, 0) : new Version(1, 0, 0, 0),
        "get_IsLoaded" => IsLoaded,
        "get_IsOutdated" => IsOutdated,
        "get_HasConfigUi" => HasConfigUi,
        "get_IsBanned" or "get_IsOrphaned" or "get_IsDecommissioned" => false,
        _ => throw new NotSupportedException(targetMethod?.Name),
    };
}
