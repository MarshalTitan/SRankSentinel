using System.IO.Compression;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using SentinelCore.UI;
using SRankSentinel;

internal static partial class Program
{
    private static void TestHuntManifest()
    {
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Artwork"));
        using var bytes = new MemoryStream();
        foreach (var file in Directory.GetFiles(folder, "Hunts.part???").Order(StringComparer.Ordinal))
        {
            using var part = File.OpenRead(file);
            part.CopyTo(bytes);
        }
        bytes.Position = 0;
        using var bundle = new ZipArchive(bytes, ZipArchiveMode.Read);
        const string root = "Assets/Hunts/";
        using var stream = bundle.GetEntry(root + "manifest.json")!.Open();
        using var json = JsonDocument.Parse(stream);
        var marks = json.RootElement.GetProperty("marks");
        var keys = new HashSet<string>();
        var routes = new List<(ObsidianSubject Subject, string Banner, string Portrait)>();
        int regular = 0, elite = 0;
        foreach (var mark in marks.EnumerateArray())
        {
            var key = mark.GetProperty("key").GetString()!;
            var name = mark.GetProperty("name").GetString()!;
            Check(keys.Add(key), "Duplicate key " + key);
            foreach (var role in new[] { "banner", "portrait" })
                Check(bundle.GetEntry(root + mark.GetProperty(role).GetString())?.Length > 0, $"{key} missing {role}");
            foreach (var id in mark.GetProperty("territoryIds").EnumerateArray())
            {
                var territory = id.GetUInt32();
                var known = HuntCatalog.ResolveStrict(territory, name);
                Check(known != null && (mark.GetProperty("dataId").Deserialize<uint?>() ?? 0) == known.DataId,
                    $"Catalog mismatch for {key} in {territory}");
                var alert = new HuntAlertSnapshot("srank", "Balmung", known!.Name, territory, known.DataId, 0, 1, 0, 0, DateTime.UtcNow);
                var subject = Plugin.HuntArtSubject(alert);
                Check(subject.Territory == territory && subject.DataId == known.DataId, "Lost mark identity " + key);
                routes.Add((subject, mark.GetProperty("banner").GetString()!, mark.GetProperty("portrait").GetString()!));
                if (key.StartsWith("S."))
                {
                    Check(subject.Elite == ObsidianElite.None && known.DataId != 0 && key == $"S.{known.DataId}", key);
                    regular++;
                    continue;
                }
                var expected = key switch
                {
                    "SS.ShB" => ObsidianElite.Rebellion,
                    "SS.EW" => ObsidianElite.Ker,
                    "SS.DT" => ObsidianElite.ArchAethereater,
                    _ => throw new Exception("Unknown SS " + key)
                };
                Check(subject.Elite == expected, $"No SS art for {key} in {territory}");
                var precursor = HuntCatalog.GetSsProfileForTerritory(territory)!.PrecursorName;
                Check(Plugin.HuntArtSubject(alert with { CreatureName = precursor }).Elite == ObsidianElite.None,
                    "Precursor matched SS " + key);
                Check(Plugin.HuntArtSubject(alert with { CreatureName = "", MarkDataId = 0 }).Elite == ObsidianElite.None,
                    "Zero ID matched SS " + key);
                Check(Plugin.HuntArtSubject(alert with { TerritoryId = 397 }).Elite == ObsidianElite.None,
                    "SS outside profile " + key);
                elite++;
            }
        }
        Check(regular == 47 && elite == 18 && keys.Count == 50 && bundle.Entries.Count == 101,
            "Incomplete S and SS artwork collection");

        // Run all routes through the shared renderer with a real manifest and a
        // recording texture source. A failed lookup must not reuse the previous file.
        var temp = Directory.CreateTempSubdirectory("S-Rank-art-");
        try
        {
            var path = Path.Combine(temp.FullName, "manifest.json");
            bundle.GetEntry(root + "manifest.json")!.ExtractToFile(path);
            InContext(() =>
            {
                var requested = new List<string>();
                var options = new ObsidianOptions();
                var artwork = new ObsidianArtwork(static () => default, path, file =>
                {
                    requested.Add(Path.GetRelativePath(temp.FullName, file).Replace(Path.DirectorySeparatorChar, '/'));
                    return default; // Missing textures exercise the in-frame fallback.
                });
                foreach (var (subject, banner, portrait) in routes)
                {
                    requested.Clear();
                    ImGui.NewFrame();
                    ImGui.Begin("Artwork");
                    artwork.Banner(new(Vector2.Zero, 1, 1184, 240), options, subject, null);
                    artwork.Portrait(new(Vector2.Zero, 1, 80, 64), options, subject, "S");
                    ImGui.End();
                    ImGui.Render();
                    Check(requested.SequenceEqual([banner, portrait]), $"Wrong artwork for {subject}");
                }
                requested.Clear();
                ImGui.NewFrame();
                ImGui.Begin("Artwork");
                artwork.Portrait(new(Vector2.Zero, 1, 80, 64), options, new(1187), "S");
                artwork.Banner(new(Vector2.Zero, 1, 1184, 240), options, new(397, 999999), null);
                options.Artwork = false;
                artwork.Portrait(new(Vector2.Zero, 1, 80, 64), options, routes[0].Subject, "S");
                artwork.Banner(new(Vector2.Zero, 1, 1184, 240), options, routes[0].Subject, null);
                ImGui.End();
                ImGui.Render();
                Check(requested.Count == 0, "Missing identity or disabled art requested an image");
            });
        }
        finally { temp.Delete(true); }
    }

    private static void TestObsidianWindows() => InContext(() =>
    {
        var io = ImGui.GetIO();
        var config = new Configuration { WindowTheme = Obsidian.Theme, EnableCenturio = true };
        var plugin = CreateConsumer(config);
        LoadWindowPlacement(new Vector2(620, 520));
        foreach (var display in new[] { new Vector2(1920,1080), new Vector2(2560,1440), new Vector2(3840,2160) })
        foreach (var scale in new[] { 1f, 1.25f, 1.5f, 2f })
        foreach (var text in new[] { .85f, 1f, 1.35f })
        {
            io.DisplaySize = display;
            io.FontGlobalScale = scale;
            config.Design.TextScale = text;
            var snapshot = HuntSnapshot(config);
            var size = text == 1f ? Vector2.Min(new Vector2(1084, 702) * scale, display - new Vector2(160, 110)) :
                Plugin.ModernMinimumWindowSize * scale;
            foreach (var page in Enum.GetValues<ConfigurationPage>().Select(x => (int)x).Append(-1).Append(-2))
            {
                SetField(plugin, "huntControls", page == -1);
                SetField(plugin, "queueDetails", page == -2);
                config.WindowPage = Math.Max(page, 0);
                SetField(plugin, "pendingModernSize", size);
                for (int frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
                Check(!ObsidianStyle.Active && ImGui.GetDrawData().TotalVtxCount > 0,
                    $"Missing geometry or leaked style on page {page}, {display} {scale}/{text}");
                if (page == -1)
                    Check(FindWindow(Plugin.ConfigurationWindowId, "##MainSettings").Size.Y >= 90 * scale * text - 1,
                        "Hunt controls became inaccessible");
                if (page == (int)ConfigurationPage.DistanceProfiles)
                {
                    var profile = FindWindow(Plugin.ConfigurationWindowId, "close-safe-profile");
                    Check(profile.Active && profile.ScrollMax.Y <= 1 && profile.ScrollMax.X <= 1,
                        $"Clipped distance controls {display} {scale}/{text} {profile.ScrollMax}");
                }
            }
            Check(JsonNode.DeepEquals(snapshot, HuntSnapshot(config)), "Drawing altered hunt settings");
        }
    });

    private static void TestObsidianThemeSwitch() => InContext(() =>
    {
        var pi = DispatchProxy.Create<IDalamudPluginInterface, RecordingPluginInterface>();
        var store = (RecordingPluginInterface)pi;
        var config = new Configuration { WindowTheme = 1, WindowPage = (int)ConfigurationPage.Theme, WindowOpacity = .7f };
        config.Initialize(pi);
        config.Design.TextScale = 1.25f;
        config.Design.Artwork = false;
        var snapshot = HuntSnapshot(config);
        var plugin = CreateConsumer(config);
        LoadWindowPlacement(new(1084, 702));
        var switchTheme = typeof(Plugin).GetMethod("SetWindowTheme", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var theme in new[] { Obsidian.Theme, 1, 0, Obsidian.Theme })
        {
            ImGui.NewFrame();
            ImGui.Begin("Theme test");
            switchTheme.Invoke(plugin, [theme]);
            ImGui.End();
            ImGui.Render();
            for (var frame = 0; frame < 3; frame++) ConsumerFrame(plugin);
            var saved = JsonSerializer.Deserialize<Configuration>(store.SavedJson!)!;
            saved.MigrateWindowAppearance();
            Check(!ObsidianStyle.Active && saved.WindowTheme == theme && JsonNode.DeepEquals(snapshot, HuntSnapshot(saved)),
                "Theme switching lost a preference or leaked a style");
        }
        var window = FindWindow(Plugin.ConfigurationWindowId);
        var expanded = window.Size;
        void Toggle()
        {
            var factor = config.ModernWindowCollapsed ? 48f / 66 : ObsidianWindow.Unit(window.Size.X, 1) * config.Design.TextScale;
            ClickConsumer(plugin, window.Pos + new Vector2(window.Size.X - 94 * factor, 33 * factor));
            ConsumerFrame(plugin);
        }
        Toggle();
        Check(config.ModernWindowCollapsed && window.Size.Y < expanded.Y &&
            JsonSerializer.Deserialize<Configuration>(store.SavedJson!)!.ModernWindowCollapsed,
            "Obsidian minimize did not persist");
        Toggle();
        Check(!config.ModernWindowCollapsed && expanded == window.Size, "Obsidian restore lost previous size");
    });
}
