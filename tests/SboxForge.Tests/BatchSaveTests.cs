using System.Numerics;
using System.Text.Json;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.Core.Support;

namespace SboxForge.Tests;

public class BatchSaveTests
{
    // ------------------------------------------------------------------ AutoSaveStore

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "sboxforge_autosave_test_" + Guid.NewGuid().ToString("N")[..8]);

    private static MapDocument RecoveryDocument(string name = "Recovered Map", string mapName = "recovered_map")
    {
        var doc = new MapDocument { Name = name, MapName = mapName };
        doc.AddObject(new MapObject
        {
            Name = "Box", Kind = MapObjectKind.Mesh, Mesh = MeshPrimitives.Box(32, 32, 32, "materials/test/box.vmat"),
            Transform = new Transform3D(new Vector3(16, 0, 0), Quaternion.Identity, Vector3.One), Layer = "Mesh",
        });
        var entity = new MapEntity { ClassName = "info_player_start", Layer = "Point Entities" };
        entity.Origin = new Vector3(1, 2, 3);
        doc.AddEntity(entity);
        return doc;
    }

    [Fact]
    public void AutoSaveStore_SaveListAndLoad_RoundTripsDocumentPakAndMetadata()
    {
        string dir = TempDir();
        try
        {
            var doc = RecoveryDocument();
            var saved = new DateTime(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);
            byte[] pak = { 1, 2, 3, 4 };
            var entry = AutoSaveStore.SaveRecovery(dir, doc, @"C:\projects\MyMap.sforge", pak, saved);

            Assert.True(File.Exists(entry.FilePath));
            Assert.Equal(dir, Path.GetDirectoryName(entry.FilePath));
            Assert.True(File.Exists(AutoSaveStore.PakPath(dir, entry.SlotKey)));
            Assert.Equal(entry.SlotKey, AutoSaveStore.SlotKeyFor(@"C:\projects\MyMap.sforge", doc.MapName));
            Assert.Equal(entry.SlotKey, AutoSaveStore.SlotKeyFor(@"c:\PROJECTS\mymap.SFORGE", doc.MapName));
            Assert.NotEqual(entry.SlotKey, AutoSaveStore.SlotKeyFor(@"C:\projects\Other.sforge", doc.MapName));

            var list = AutoSaveStore.ListRecoveries(dir);
            var one = Assert.Single(list);
            Assert.Equal(entry.SlotKey, one.SlotKey);
            Assert.Equal("Recovered Map", one.Name);
            Assert.Equal("recovered_map", one.MapName);
            Assert.Equal(@"C:\projects\MyMap.sforge", one.OriginalProjectPath);
            Assert.Equal(saved, one.SavedUtc);
            Assert.Equal(DateTimeKind.Utc, one.SavedUtc.Kind);
            Assert.Equal(1, one.ObjectCount);
            Assert.Equal(1, one.EntityCount);
            Assert.Equal(entry.FilePath, one.FilePath);

            var loaded = SboxForgeProject.Load(one.FilePath);
            Assert.Single(loaded.Objects);
            Assert.Equal("Box", loaded.Objects[0].Name);
            Assert.Single(loaded.Entities);
            Assert.Equal("info_player_start", loaded.Entities[0].ClassName);
            Assert.Equal(pak, File.ReadAllBytes(AutoSaveStore.PakPath(dir, one.SlotKey)));
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void AutoSaveStore_SecondSave_OverwritesEntryAndDropsOldPak()
    {
        string dir = TempDir();
        try
        {
            var doc = RecoveryDocument("First", "first");
            var first = AutoSaveStore.SaveRecovery(dir, doc, "", new byte[] { 9, 9 }, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(File.Exists(AutoSaveStore.PakPath(dir, first.SlotKey)));

            doc.Name = "Second";
            doc.AddEntity(new MapEntity { ClassName = "light", Layer = "Point Entities" });
            var second = AutoSaveStore.SaveRecovery(dir, doc, "", null, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            Assert.Equal(first.SlotKey, second.SlotKey);
            Assert.False(File.Exists(AutoSaveStore.PakPath(dir, first.SlotKey)));
            var one = Assert.Single(AutoSaveStore.ListRecoveries(dir));
            Assert.Equal("Second", one.Name);
            Assert.Equal(2, one.EntityCount);
            Assert.Equal(2, SboxForgeProject.Load(one.FilePath).Entities.Count);
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void AutoSaveStore_ListRecoveries_SortsNewestFirstAndSeparatesSlots()
    {
        string dir = TempDir();
        try
        {
            AutoSaveStore.SaveRecovery(dir, RecoveryDocument("Older", "map_a"), "", null, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            AutoSaveStore.SaveRecovery(dir, RecoveryDocument("Newer", "map_b"), "", null, new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

            var list = AutoSaveStore.ListRecoveries(dir);
            Assert.Equal(2, list.Count);
            Assert.Equal("Newer", list[0].Name);
            Assert.Equal("Older", list[1].Name);
            Assert.NotEqual(list[0].SlotKey, list[1].SlotKey);
            Assert.Equal(list[0].SlotKey, AutoSaveStore.SlotKeyFor(null, "MAP_B"));
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void AutoSaveStore_DeleteRecovery_RemovesFilesIndexEntryAndKeepsOthers()
    {
        string dir = TempDir();
        try
        {
            var a = AutoSaveStore.SaveRecovery(dir, RecoveryDocument("A", "a"), @"C:\proj\a.sforge", new byte[] { 5 }, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var b = AutoSaveStore.SaveRecovery(dir, RecoveryDocument("B", "b"), @"C:\proj\b.sforge", null, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            Assert.True(AutoSaveStore.DeleteRecovery(dir, a.SlotKey));
            Assert.False(File.Exists(a.FilePath));
            Assert.False(File.Exists(AutoSaveStore.PakPath(dir, a.SlotKey)));
            var rest = Assert.Single(AutoSaveStore.ListRecoveries(dir));
            Assert.Equal(b.SlotKey, rest.SlotKey);
            Assert.True(File.Exists(b.FilePath));

            Assert.True(AutoSaveStore.DeleteRecovery(dir, b.SlotKey));
            Assert.Empty(AutoSaveStore.ListRecoveries(dir));
            Assert.False(File.Exists(Path.Combine(dir, AutoSaveStore.IndexFileName)));
            Assert.False(AutoSaveStore.DeleteRecovery(dir, b.SlotKey));
            Assert.False(AutoSaveStore.DeleteRecovery(dir, ""));
            Assert.False(AutoSaveStore.DeleteRecovery(TempDir(), "missing"));
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void AutoSaveStore_ListRecoveries_HandlesCorruptIndexAndMissingFiles()
    {
        string dir = TempDir();
        try
        {
            Assert.Empty(AutoSaveStore.ListRecoveries(dir));
            Assert.Empty(AutoSaveStore.ListRecoveries(TempDir()));

            var entry = AutoSaveStore.SaveRecovery(dir, RecoveryDocument("A", "a"), "", null, DateTime.UtcNow);
            Assert.Single(AutoSaveStore.ListRecoveries(dir));

            // A missing recovery file is skipped and its index entry is pruned.
            File.Delete(entry.FilePath);
            Assert.Empty(AutoSaveStore.ListRecoveries(dir));
            Assert.False(File.Exists(Path.Combine(dir, AutoSaveStore.IndexFileName)));

            // A corrupt index must not throw; the next save repairs it.
            AutoSaveStore.SaveRecovery(dir, RecoveryDocument("B", "b"), "", null, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(dir, AutoSaveStore.IndexFileName), "{ this is not json");
            Assert.Empty(AutoSaveStore.ListRecoveries(dir));
            var repaired = AutoSaveStore.SaveRecovery(dir, RecoveryDocument("C", "c"), "", null, DateTime.UtcNow);
            var one = Assert.Single(AutoSaveStore.ListRecoveries(dir));
            Assert.Equal(repaired.SlotKey, one.SlotKey);
            Assert.Equal("C", one.Name);
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void AutoSaveStore_DeleteAll_RemovesEverything()
    {
        string dir = TempDir();
        try
        {
            AutoSaveStore.SaveRecovery(dir, RecoveryDocument("A", "a"), @"C:\proj\a.sforge", new byte[] { 1, 2 }, DateTime.UtcNow);
            AutoSaveStore.SaveRecovery(dir, RecoveryDocument("B", "b"), "", null, DateTime.UtcNow);
            Assert.Equal(2, AutoSaveStore.ListRecoveries(dir).Count);

            AutoSaveStore.DeleteAll(dir);
            Assert.Empty(AutoSaveStore.ListRecoveries(dir));
            Assert.False(Directory.Exists(dir));
            AutoSaveStore.DeleteAll(dir); // deleting twice is harmless
            Assert.True(AutoSaveStore.SlotKeyFor(@"C:\a\b.sforge", "x").Length >= 8);
        }
        finally { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }

    // ------------------------------------------------------------------ BatchImportPlan

    private sealed class FakeFs
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Dirs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> FolderBsps { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string Dir, bool Recursive)> Enumerated { get; } = new();

        public BatchImportPlan Parse(params string[] args) => BatchImportPlan.Parse(args,
            Files.Contains, Dirs.Contains,
            (dir, recursive) =>
            {
                Enumerated.Add((dir, recursive));
                return FolderBsps.TryGetValue(dir, out var list) ? list : new List<string>();
            },
            path => Lists.TryGetValue(path, out var lines) ? lines : new List<string>(),
            path => path);
    }

    [Fact]
    public void BatchImportPlan_ParsesSingleMapWithAllOptions()
    {
        var fs = new FakeFs();
        fs.Files.Add(@"C:\maps\de_dust2.bsp");
        var plan = fs.Parse("--import", @"C:\maps\de_dust2.bsp", "--out", @"C:\out", "--ident", "my_addon", "--scale", "2.5",
            "--merged", "--clips", "--no-props", "--no-displacements", "--no-brush-entities", "--no-lights", "--no-steam",
            "--vpk", @"C:\g1", "--vpk", @"C:\g2", "--summary", @"C:\out\s.json");

        Assert.True(plan.Succeeded);
        Assert.False(plan.IsBatch);
        Assert.Equal(new[] { @"C:\maps\de_dust2.bsp" }, plan.Maps);
        Assert.Equal(@"C:\out", plan.OutputDirectory);
        Assert.Equal("my_addon", plan.Ident);
        Assert.Equal(2.5, plan.Scale);
        Assert.True(plan.Merged);
        Assert.True(plan.Clips);
        Assert.False(plan.ImportProps);
        Assert.False(plan.ImportDisplacements);
        Assert.False(plan.ImportBrushEntities);
        Assert.False(plan.ImportLights);
        Assert.False(plan.AutoSteam);
        Assert.Equal(new[] { @"C:\g1", @"C:\g2" }, plan.VpkDirectories);
        Assert.Equal(@"C:\out\s.json", plan.SummaryPath);
        Assert.True(plan.SummaryPathExplicit);
        Assert.Equal(@"C:\out\s.json", plan.ResolveSummaryPath());
    }

    [Fact]
    public void BatchImportPlan_DefaultsMatchTheOldSingleMapCli()
    {
        var fs = new FakeFs();
        fs.Files.Add("a.bsp");
        var plan = fs.Parse("--import", "a.bsp");

        Assert.True(plan.Succeeded);
        Assert.Equal(new[] { "a.bsp" }, plan.Maps);
        Assert.Equal("", plan.OutputDirectory);
        Assert.Equal("", plan.Ident);
        Assert.Equal(1.0, plan.Scale);
        Assert.True(plan.AutoSteam);
        Assert.True(plan.ImportProps);
        Assert.True(plan.ImportDisplacements);
        Assert.True(plan.ImportBrushEntities);
        Assert.True(plan.ImportLights);
        Assert.False(plan.Clips);
        Assert.False(plan.Merged);
        Assert.False(plan.Recursive);
        Assert.False(plan.SummaryPathExplicit);
        Assert.Empty(plan.VpkDirectories);
        Assert.Equal("", plan.ResolveSummaryPath());
        Assert.Empty(plan.Errors);
    }

    [Fact]
    public void BatchImportPlan_CollectsMultipleMapsUntilNextOptionAndDerivesSummaryPath()
    {
        var fs = new FakeFs();
        fs.Files.Add("a.bsp");
        fs.Files.Add("b.bsp");
        fs.Files.Add("c.bsp");
        var plan = fs.Parse("--import", "a.bsp", "b.bsp", "c.bsp", "--out", "out", "--ident", "pack");

        Assert.True(plan.Succeeded);
        Assert.True(plan.IsBatch);
        Assert.Equal(new[] { "a.bsp", "b.bsp", "c.bsp" }, plan.Maps);
        Assert.Equal(new[] { "a.bsp", "b.bsp", "c.bsp" }, plan.RawInputs);
        Assert.Equal("pack", plan.Ident);
        Assert.Equal(Path.Combine("out", BatchImportPlan.SummaryFileName), plan.ResolveSummaryPath());
        Assert.False(plan.SummaryPathExplicit);
    }

    [Fact]
    public void BatchImportPlan_ExpandsFoldersListsAndSkipsDuplicatesInOrder()
    {
        var fs = new FakeFs();
        fs.Files.Add(@"C:\maps\x.bsp");
        fs.Files.Add(@"C:\maps\y.bsp");
        fs.Files.Add(@"C:\maps\z.bsp");
        fs.Dirs.Add(@"C:\maps");
        fs.FolderBsps[@"C:\maps"] = new List<string> { @"C:\maps\y.bsp", @"C:\maps\x.bsp", @"C:\maps\y.bsp" };
        fs.Files.Add(@"C:\maps.txt");
        fs.Lists[@"C:\maps.txt"] = new List<string> { "# comment", "", "  C:\\maps\\x.bsp  ", @"C:\maps\z.bsp", @"C:\maps\x.bsp" };

        var plan = fs.Parse("--import", @"C:\maps", @"@C:\maps.txt", @"C:\maps\x.bsp", "--out", "out", "--recursive");

        Assert.True(plan.Succeeded);
        Assert.Equal(new[] { @"C:\maps\x.bsp", @"C:\maps\y.bsp", @"C:\maps\z.bsp" }, plan.Maps);
        Assert.Equal(new[] { @"C:\maps", @"@C:\maps.txt", @"C:\maps\x.bsp" }, plan.RawInputs);
        Assert.Equal(new[] { (@"C:\maps", true) }, fs.Enumerated);
        Assert.True(plan.Recursive);
    }

    [Fact]
    public void BatchImportPlan_NonRecursiveFolderEnumerationIsTheDefault()
    {
        var fs = new FakeFs();
        fs.Dirs.Add("folder");
        fs.FolderBsps["folder"] = new List<string> { "folder\\one.bsp" };
        var plan = fs.Parse("--import", "folder", "--out", "out");
        Assert.True(plan.Succeeded);
        Assert.Equal(new[] { "folder\\one.bsp" }, plan.Maps);
        Assert.Equal(new[] { ("folder", false) }, fs.Enumerated);
    }

    [Fact]
    public void BatchImportPlan_ReportsMissingPathsEmptyFoldersMissingListsAndBadOptionValues()
    {
        var fs = new FakeFs();
        fs.Dirs.Add("empty");
        var plan = fs.Parse("--import", "empty", "missing.bsp", "@nolist.txt", "--out", "--ident");

        Assert.False(plan.Succeeded);
        Assert.Empty(plan.Maps);
        Assert.Contains(plan.Errors, e => e.Contains("No .bsp files found in folder 'empty'"));
        Assert.Contains(plan.Errors, e => e.Contains("Import path not found: 'missing.bsp'"));
        Assert.Contains(plan.Errors, e => e.Contains("Import list not found: 'nolist.txt'"));
        Assert.Contains(plan.Errors, e => e.Contains("Option '--out' needs a value."));
        Assert.Contains(plan.Errors, e => e.Contains("Option '--ident' needs a value."));
    }

    [Fact]
    public void BatchImportPlan_ReportsUnknownOptionsUnexpectedArgumentsAndMissingImport()
    {
        var fs = new FakeFs();
        fs.Files.Add("a.bsp");
        var unknown = fs.Parse("--import", "a.bsp", "--bogus", "--scale", "notanumber", "stray");
        Assert.False(unknown.Succeeded);
        Assert.Contains(unknown.Errors, e => e.Contains("Unknown option '--bogus'"));
        Assert.Contains(unknown.Errors, e => e.Contains("Unexpected argument 'stray'"));
        Assert.Equal(1.0, unknown.Scale);
        Assert.Equal(new[] { "a.bsp" }, unknown.Maps);

        var none = fs.Parse("--out", "out");
        Assert.False(none.Succeeded);
        Assert.Contains(none.Errors, e => e.Contains("Missing --import"));
        Assert.Empty(none.Maps);
    }

    [Fact]
    public void BatchImportPlan_AcceptsBareImportMarkerAndNestedListsWithDepthLimit()
    {
        var fs = new FakeFs();
        fs.Files.Add("a.bsp");
        fs.Files.Add("list1.txt");
        fs.Files.Add("list2.txt");
        fs.Lists["list1.txt"] = new List<string> { "@list2.txt" };
        fs.Lists["list2.txt"] = new List<string> { "a.bsp" };

        var plan = fs.Parse("import", "@list1.txt");
        Assert.True(plan.Succeeded);
        Assert.Equal(new[] { "a.bsp" }, plan.Maps);

        var loopFs = new FakeFs();
        loopFs.Files.Add("loop.txt");
        loopFs.Lists["loop.txt"] = new List<string> { "@loop.txt" };
        var loopPlan = loopFs.Parse("--import", "@loop.txt");
        Assert.False(loopPlan.Succeeded);
        Assert.Contains(loopPlan.Errors, e => e.Contains("too deep"));
    }

    // ------------------------------------------------------------------ BatchSummary

    [Fact]
    public void BatchSummary_FromAndJson_RoundTripTotalsAndPerMapFields()
    {
        var a = new BatchMapSummary
        {
            Source = "a.bsp", Map = "a", Status = "ok", Exported = true, AddonRoot = "out/a", Ident = "a",
            Objects = 3, Triangles = 30, ConvertedMaterials = 2, GeneratedMaterials = 1, Warnings = 2, ElapsedSeconds = 1.25,
            MissingMaterials = { "x/y" }, MissingModels = { "models/props/crate.mdl" },
        };
        var b = new BatchMapSummary { Source = "b.bsp", Map = "b", Status = "failed", Errors = { "boom" }, Warnings = 1, ElapsedSeconds = 0.5 };
        var generated = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        var total = BatchSummary.From(new[] { a, b }, 2.5, "out", generated);

        Assert.Equal(2, total.Total);
        Assert.Equal(1, total.Succeeded);
        Assert.Equal(1, total.Failed);
        Assert.Equal(3, total.TotalObjects);
        Assert.Equal(30, total.TotalTriangles);
        Assert.Equal(3, total.TotalWarnings);
        Assert.Equal(2.5, total.ElapsedSeconds);
        Assert.Equal("out", total.OutputDirectory);
        Assert.Equal(2, total.Maps.Count);

        string json = total.ToJson();
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            Assert.Equal(2, root.GetProperty("Total").GetInt32());
            Assert.Equal(1, root.GetProperty("Succeeded").GetInt32());
            Assert.Equal(1, root.GetProperty("Failed").GetInt32());
            Assert.Equal(3, root.GetProperty("TotalObjects").GetInt32());
            Assert.Equal(JsonValueKind.Array, root.GetProperty("Maps").ValueKind);
            Assert.Equal("ok", root.GetProperty("Maps")[0].GetProperty("Status").GetString());
            Assert.Equal("x/y", root.GetProperty("Maps")[0].GetProperty("MissingMaterials")[0].GetString());
            Assert.Equal("boom", root.GetProperty("Maps")[1].GetProperty("Errors")[0].GetString());
        }

        var back = BatchSummary.FromJson(json);
        Assert.Equal(2, back.Total);
        Assert.Equal(1, back.Succeeded);
        Assert.Equal(1, back.Failed);
        Assert.Equal(generated, back.GeneratedUtc);
        Assert.Equal(30, back.TotalTriangles);
        Assert.Equal("out/a", back.Maps[0].AddonRoot);
        Assert.Equal(2, back.Maps[0].ConvertedMaterials);
        Assert.Equal(1, back.Maps[0].GeneratedMaterials);
        Assert.Equal(new[] { "x/y" }, back.Maps[0].MissingMaterials);
        Assert.Equal(new[] { "models/props/crate.mdl" }, back.Maps[0].MissingModels);
        Assert.False(back.Maps[1].Exported);
        Assert.Equal(new[] { "boom" }, back.Maps[1].Errors);
        Assert.Throws<InvalidDataException>(() => BatchSummary.FromJson(""));
    }
}
