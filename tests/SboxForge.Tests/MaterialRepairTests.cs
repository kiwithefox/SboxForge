using System.Text;
using SboxForge.Core.Document;
using SboxForge.Core.Mesh;
using SboxForge.SboxExport;
using SboxForge.SboxExport.Materials;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;
using SboxForge.Tests.Fixtures;

namespace SboxForge.Tests;

public class MaterialRepairTests
{
    // ------------------------------------------------------------------ ids

    [Fact]
    public void FlatColorId_RoundTripsAndRejectsBadIds()
    {
        string id = MaterialAudit.FlatColorId(0xFF, 0x88, 0x00);
        Assert.Equal("sboxforge/flat_ff8800", id);
        Assert.True(MaterialAudit.IsFlatColorId(id));
        Assert.True(MaterialAudit.TryParseFlatColor(id, out byte r, out byte g, out byte b));
        Assert.Equal((0xFF, 0x88, 0x00), ((int)r, (int)g, (int)b));
        Assert.Equal("ff8800", MaterialAudit.FlatColorHex(id));

        // Mesh material paths and source keys resolve to the same id.
        Assert.True(MaterialAudit.TryParseFlatColor("materials/sboxforge/flat_0a141e.vmat", out r, out g, out b));
        Assert.Equal((0x0A, 0x14, 0x1E), ((int)r, (int)g, (int)b));
        Assert.True(MaterialAudit.TryParseFlatColor("SBoxForge\\Flat_ABCDEF", out r, out g, out b));
        Assert.Equal((0xAB, 0xCD, 0xEF), ((int)r, (int)g, (int)b));

        string fromVector = MaterialAudit.FlatColorId(new System.Numerics.Vector4(1f, 0f, 0.5f, 1f));
        Assert.Equal("sboxforge/flat_ff0080", fromVector);

        Assert.False(MaterialAudit.IsFlatColorId("sboxforge/flat_12345"));
        Assert.False(MaterialAudit.IsFlatColorId("sboxforge/flat_zzzzzz"));
        Assert.False(MaterialAudit.IsFlatColorId("sboxforge/flat_ff88000"));
        Assert.False(MaterialAudit.IsFlatColorId("brick/brick_red"));
        Assert.False(MaterialAudit.IsFlatColorId(null));
        Assert.False(MaterialAudit.IsFlatColorId(""));
    }

    [Fact]
    public void ToSourceId_NormalizesMeshPathsAndSourceKeys()
    {
        Assert.Equal("wall/wall", MaterialAudit.ToSourceId("materials/wall/wall.vmat"));
        Assert.Equal("wall/wall", MaterialAudit.ToSourceId("wall/wall"));
        Assert.Equal("wall/wall", MaterialAudit.ToSourceId("Materials\\Wall\\Wall.VMT"));
        Assert.Equal("tools/toolstrigger", MaterialAudit.ToSourceId("tools/toolstrigger"));
        Assert.Equal("tools/toolstrigger", MaterialAudit.ToSourceId("materials/tools/toolstrigger.vmat"));
        Assert.Equal("tools/toolstrigger", MaterialAudit.ToSourceId("materials/sboxforge/tools_toolstrigger.vmat"));
        Assert.Equal("sboxforge/flat_ff8800", MaterialAudit.ToSourceId("materials/sboxforge/flat_ff8800.vmat"));
        Assert.Equal("", MaterialAudit.ToSourceId("models/props_c17/oildrum001.mdl"));
        Assert.Equal("", MaterialAudit.ToSourceId("prop_static_model.mdl"));
        Assert.Equal("", MaterialAudit.ToSourceId(""));
        Assert.Equal("", MaterialAudit.ToSourceId(null));
    }

    // ------------------------------------------------------------------ audit

    [Fact]
    public void Audit_WithoutContent_ReportsMissingAndBuiltInMaterials()
    {
        var doc = new MapDocument { Name = "Audit", MapName = "audit" };
        var box = MeshPrimitives.Box(64, 64, 64, "materials/missing/thing.vmat");
        doc.AddObject(new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = box, SourceMaterial = "missing/thing" });
        var tool = MeshPrimitives.Box(32, 32, 32, "materials/tools/toolsclip.vmat");
        doc.AddObject(new MapObject { Name = "clip", Kind = MapObjectKind.Clip, Mesh = tool, SourceMaterial = "tools/toolsclip" });
        var flat = MeshPrimitives.Box(16, 16, 16, "materials/sboxforge/flat_ff8800.vmat");
        doc.AddObject(new MapObject { Name = "flat", Kind = MapObjectKind.Brush, Mesh = flat, SourceMaterial = "sboxforge/flat_ff8800" });
        var prop = new MapObject { Name = "prop", Kind = MapObjectKind.StaticProp, SourceMaterial = "models/props/test/prop.mdl", Layer = "Static Props" };
        prop.Tags["model"] = "models/props/test/prop.mdl";
        doc.AddObject(prop);

        var report = MaterialAudit.Audit(doc, null);
        Assert.Equal(3, report.Entries.Count);
        Assert.DoesNotContain(report.Entries, e => e.Material.Contains("prop.mdl", StringComparison.OrdinalIgnoreCase));

        var missing = report.Entries[0];
        Assert.Equal("missing/thing", missing.Material);
        Assert.Equal(MaterialAuditState.MissingVmt, missing.State);
        Assert.Equal(6, missing.FaceCount);
        Assert.Equal(1, missing.ObjectCount);
        Assert.Contains("No content", missing.Detail);

        var clip = report.Entries.First(e => e.Material == "tools/toolsclip");
        Assert.Equal(MaterialAuditState.BuiltIn, clip.State);
        Assert.Equal(6, clip.FaceCount);

        var flatEntry = report.Entries.First(e => e.Material == "sboxforge/flat_ff8800");
        Assert.Equal(MaterialAuditState.BuiltIn, flatEntry.State);
        Assert.True(flatEntry.IsFlat);
        Assert.Contains("#ff8800", flatEntry.Detail);

        Assert.Equal(0, report.OkCount);
        Assert.Equal(1, report.MissingVmtCount);
        Assert.Equal(0, report.MissingTextureCount);
        Assert.Equal(2, report.BuiltInCount);
        Assert.Equal(1, report.MissingCount);

        // Missing materials sort before OK and built-in materials.
        Assert.Equal(MaterialAuditState.MissingVmt, report.Entries[0].State);
        Assert.Equal(MaterialAuditState.BuiltIn, report.Entries[^1].State);
    }

    [Fact]
    public void Audit_WithMountedContent_DistinguishesOkMissingVmtAndMissingTexture()
    {
        string dir = TestEnv.NewTempDir("material_audit");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "materials", "good"));
            Directory.CreateDirectory(Path.Combine(dir, "materials", "notexture"));
            Directory.CreateDirectory(Path.Combine(dir, "materials", "water"));
            File.WriteAllText(Path.Combine(dir, "materials", "good", "good.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"good/good\"\n}\n");
            File.WriteAllBytes(Path.Combine(dir, "materials", "good", "good.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(8, 8, (_, _) => ((byte)200, (byte)40, (byte)40, (byte)255)));
            File.WriteAllText(Path.Combine(dir, "materials", "notexture", "notexture.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"notexture/absent\"\n}\n");
            File.WriteAllText(Path.Combine(dir, "materials", "water", "canal.vmt"), "\"Water\"\n{\n\t\"$bottommaterial\" \"water/canal_bottom\"\n}\n");
            using var vfs = new VirtualFileSystem();
            vfs.AddLooseDirectory(dir, "Repair Test Content");

            var doc = new MapDocument { Name = "Audit", MapName = "audit" };
            void AddBox(string name, string material) =>
                doc.AddObject(new MapObject { Name = name, Kind = MapObjectKind.Brush, Mesh = MeshPrimitives.Box(32, 32, 32, "materials/" + material + ".vmat"), SourceMaterial = material });
            AddBox("a", "good/good");
            AddBox("b", "notexture/notexture");
            AddBox("c", "gone/gone");
            AddBox("d", "water/canal");

            var report = MaterialAudit.Audit(doc, vfs);
            Assert.Equal(4, report.Entries.Count);

            var good = report.Entries.First(e => e.Material == "good/good");
            Assert.Equal(MaterialAuditState.Ok, good.State);
            Assert.Equal(6, good.FaceCount);
            Assert.Equal(1, good.ObjectCount);

            var missingTexture = report.Entries.First(e => e.Material == "notexture/notexture");
            Assert.Equal(MaterialAuditState.MissingTexture, missingTexture.State);
            Assert.Contains("notexture/absent", missingTexture.Detail);

            var missingVmt = report.Entries.First(e => e.Material == "gone/gone");
            Assert.Equal(MaterialAuditState.MissingVmt, missingVmt.State);

            var water = report.Entries.First(e => e.Material == "water/canal");
            Assert.Equal(MaterialAuditState.Ok, water.State);

            Assert.Equal(1, report.MissingVmtCount);
            Assert.Equal(1, report.MissingTextureCount);
            Assert.Equal(2, report.OkCount);
            // Missing VMT first, then missing texture, then OK.
            var order = report.Entries.Select(e => e.State).ToList();
            Assert.Equal(MaterialAuditState.MissingVmt, order[0]);
            Assert.Equal(MaterialAuditState.MissingTexture, order[1]);

            // The picker lists the materials from the mounted content, filtered and sorted.
            var available = MaterialAudit.ListAvailableMaterials(vfs, "", 100);
            Assert.Contains("good/good", available);
            Assert.Contains("notexture/notexture", available);
            Assert.DoesNotContain("gone/gone", available);
            Assert.Equal(available.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), available);
            var filtered = MaterialAudit.ListAvailableMaterials(vfs, "GOOD", 100);
            Assert.Equal(new[] { "good/good" }, filtered);
            Assert.Empty(MaterialAudit.ListAvailableMaterials(vfs, "", 0));
            Assert.Empty(MaterialAudit.ListAvailableMaterials(null, "good", 10));

            // A state cache avoids repeated VMT lookups and still produces the same report.
            var cache = new Dictionary<string, (MaterialAuditState State, string Detail)>(StringComparer.OrdinalIgnoreCase);
            var first = MaterialAudit.Audit(doc, vfs, cache);
            int cachedCount = cache.Count;
            var second = MaterialAudit.Audit(doc, vfs, cache);
            Assert.Equal(cachedCount, cache.Count);
            Assert.Equal(first.Entries.Select(e => (e.Material, e.State)), second.Entries.Select(e => (e.Material, e.State)));
        }
        finally { TestEnv.TryDelete(dir); }
    }

    // ------------------------------------------------------------------ repair

    [Fact]
    public void ApplyRepair_RemapsMeshMaterialsAndSourceMaterial_WithoutMutatingOldMeshes()
    {
        var doc = new MapDocument { Name = "Repair", MapName = "repair" };
        var mesh = MeshPrimitives.Box(64, 64, 64, "materials/missing/thing.vmat");
        var obj = new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = mesh, SourceMaterial = "missing/thing" };
        doc.AddObject(obj);
        var other = MeshPrimitives.Box(32, 32, 32, "materials/keep/keep.vmat");
        var otherObj = new MapObject { Name = "keep", Kind = MapObjectKind.Brush, Mesh = other, SourceMaterial = "keep/keep" };
        doc.AddObject(otherObj);

        var (objects, faces) = MaterialAudit.ApplyRepair(doc, "missing/thing", "brick/brick_red");
        Assert.Equal(1, objects);
        Assert.Equal(6, faces);

        Assert.NotSame(mesh, obj.Mesh);
        // The original mesh still holds the old material, so a snapshot taken before the repair undoes cleanly.
        Assert.All(mesh.Materials, m => Assert.Equal("materials/missing/thing.vmat", m));
        Assert.Equal(new[] { "materials/brick/brick_red.vmat" }, obj.Mesh.Materials);
        Assert.Equal("brick/brick_red", obj.SourceMaterial);
        Assert.All(obj.Mesh.Faces, f => Assert.Equal("materials/brick/brick_red.vmat", obj.Mesh.Materials[f.Material]));

        // The untouched object keeps its mesh instance and material.
        Assert.Same(other, otherObj.Mesh);
        Assert.Equal(new[] { "materials/keep/keep.vmat" }, otherObj.Mesh.Materials);

        // The rebuilt palette lookup agrees with the renamed entry: editing the mesh later does not duplicate it.
        int paletteCount = obj.Mesh.Materials.Count;
        int index = obj.Mesh.GetOrAddMaterial("materials/brick/brick_red.vmat");
        Assert.Equal(0, index);
        Assert.Equal(paletteCount, obj.Mesh.Materials.Count);

        // Repairing the same material again changes nothing.
        Assert.Equal((0, 0), MaterialAudit.ApplyRepair(doc, "missing/thing", "brick/brick_red"));
        Assert.Equal((0, 0), MaterialAudit.ApplyRepair(doc, "", "brick/brick_red"));
        Assert.Equal((0, 0), MaterialAudit.ApplyRepair(doc, "keep/keep", "keep/keep"));
    }

    [Fact]
    public void ApplyRepair_MultiMaterialObject_ToFlatColor_RecordsFlatIdForTheExporter()
    {
        var mesh = MeshPrimitives.Box(64, 64, 64, "materials/wall/wall.vmat");
        mesh.Materials.Add("materials/brick/brick.vmat");
        for (int f = 0; f < mesh.Faces.Count; f++) mesh.Faces[f].Material = f % 2;
        var doc = new MapDocument { Name = "Flat", MapName = "flat" };
        var obj = new MapObject { Name = "walls", Kind = MapObjectKind.WorldGeometry, Mesh = mesh, SourceMaterial = "wall/wall" };
        doc.AddObject(obj);

        string flatId = MaterialAudit.FlatColorId(0x11, 0x22, 0x33);
        var (objects, faces) = MaterialAudit.ApplyRepair(doc, "brick/brick", flatId);
        Assert.Equal(1, objects);
        Assert.Equal(mesh.Faces.Count / 2, faces);

        Assert.Equal("materials/wall/wall.vmat", obj.Mesh.Materials[0]);
        Assert.Equal("materials/sboxforge/flat_112233.vmat", obj.Mesh.Materials[1]);
        // The flat colour also lands in the source key so the exporter's material collection picks it up.
        Assert.Equal("sboxforge/flat_112233", obj.SourceMaterial);
        Assert.NotSame(mesh, obj.Mesh);
        Assert.Equal("materials/brick/brick.vmat", mesh.Materials[1]);

        // Mesh faces still point at their material indexes after the palette rewrite.
        for (int f = 0; f < obj.Mesh.Faces.Count; f++)
        {
            string expected = f % 2 == 0 ? "materials/wall/wall.vmat" : "materials/sboxforge/flat_112233.vmat";
            Assert.Equal(expected, obj.Mesh.Materials[obj.Mesh.Faces[f].Material]);
        }

        // The audit sees the flat material as built-in and the wall material as still missing (no VFS).
        var report = MaterialAudit.Audit(doc, null);
        Assert.Equal(MaterialAuditState.BuiltIn, report.Entries.First(e => e.Material == flatId).State);
        Assert.Equal(MaterialAuditState.MissingVmt, report.Entries.First(e => e.Material == "wall/wall").State);
        Assert.Equal(mesh.Faces.Count / 2, report.Entries.First(e => e.Material == flatId).FaceCount);

        // ObjectUsesMaterial works for source ids and mesh paths.
        Assert.True(MaterialAudit.ObjectUsesMaterial(obj, flatId));
        Assert.True(MaterialAudit.ObjectUsesMaterial(obj, "materials/sboxforge/flat_112233.vmat"));
        Assert.False(MaterialAudit.ObjectUsesMaterial(obj, "brick/brick"));
    }

    // ------------------------------------------------------------------ flat colour export

    [Fact]
    public void Exporter_WritesFlatColorMaterialAndRemapsVmapToIt()
    {
        string outDir = TestEnv.NewTempDir("export_flat");
        try
        {
            var doc = new MapDocument { Name = "Flat Export", MapName = "flat_export" };
            var mesh = MeshPrimitives.Box(64, 64, 64, "materials/sboxforge/flat_ff8800.vmat");
            doc.AddObject(new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = mesh, SourceMaterial = "sboxforge/flat_ff8800" });
            using var vfs = new VirtualFileSystem();

            var result = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "flat_export" });
            Assert.True(result.Succeeded, string.Join("; ", result.Errors) + " " + string.Join("; ", result.Warnings));

            var material = Assert.Single(result.Materials);
            Assert.Equal("sboxforge/flat_ff8800", material.SourceMaterial);
            Assert.Equal("materials/sboxforge/flat_ff8800.vmat", material.VmatPath);
            Assert.True(material.Converted);
            Assert.False(material.Fallback);
            Assert.False(material.Generated);
            Assert.Equal("flat", material.Shader);
            Assert.Contains("#ff8800", material.Message);
            Assert.Equal(1, result.ConvertedMaterialCount);
            Assert.Equal(0, result.GeneratedMaterialCount);
            Assert.Equal(0, result.FallbackMaterialCount);

            string P(string rel) => Path.Combine(result.AddonRoot, "Assets", rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(P(material.VmatPath)));
            string colorRel = Assert.Single(material.Textures);
            Assert.Equal("materials/sboxforge/flat_ff8800_color.png", colorRel);
            Assert.True(File.Exists(P(colorRel)));
            Assert.True(material.Images.ContainsKey("color"));

            string vmat = File.ReadAllText(P(material.VmatPath));
            Assert.Contains("shaders/complex.shader", vmat);
            Assert.Contains("TextureColor \"" + colorRel + "\"", vmat);
            Assert.Contains("g_vColorTint \"[1.000000 0.533333 0.000000 0.000000]\"", vmat);
            Assert.DoesNotContain("F_UNLIT", vmat);
            Assert.DoesNotContain("F_TRANSLUCENT", vmat);

            // The solid colour texture holds the repaired colour.
            using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(File.ReadAllBytes(P(colorRel)));
            var px = image[0, 0];
            Assert.Equal(((byte)255, (byte)136, (byte)0, (byte)255), (px.R, px.G, px.B, px.A));

            // The vmap and scene reference the flat material path that was written, not a dangling source path.
            string vmap = File.ReadAllText(result.VmapPath);
            Assert.Contains(material.VmatPath, vmap);
            Assert.DoesNotContain("materials/sboxforge/generated/", vmap);
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    // ------------------------------------------------------------------ exporter end to end after repair

    [Fact]
    public void RepairThenExport_UsesReplacementFromContentAndFlatColor()
    {
        string outDir = TestEnv.NewTempDir("export_repaired");
        string content = TestEnv.NewTempDir("repair_content");
        try
        {
            Directory.CreateDirectory(Path.Combine(content, "materials", "brick"));
            File.WriteAllText(Path.Combine(content, "materials", "brick", "brick_red.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"brick/brick_red\"\n}\n");
            File.WriteAllBytes(Path.Combine(content, "materials", "brick", "brick_red.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(8, 8, (_, _) => ((byte)160, (byte)60, (byte)50, (byte)255)));
            using var vfs = new VirtualFileSystem();
            vfs.AddLooseDirectory(content, "Repair Content");

            var doc = new MapDocument { Name = "Repaired", MapName = "repaired" };
            var box = MeshPrimitives.Box(64, 64, 64, "materials/gone/one.vmat");
            doc.AddObject(new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = box, SourceMaterial = "gone/one" });
            var box2 = MeshPrimitives.Box(32, 32, 32, "materials/gone/two.vmat");
            doc.AddObject(new MapObject { Name = "box2", Kind = MapObjectKind.Brush, Mesh = box2, SourceMaterial = "gone/two" });

            Assert.Equal((1, 6), MaterialAudit.ApplyRepair(doc, "gone/one", "brick/brick_red"));
            Assert.Equal((1, 6), MaterialAudit.ApplyRepair(doc, "gone/two", "sboxforge/flat_3366cc"));

            var audit = MaterialAudit.Audit(doc, vfs);
            Assert.Equal(0, audit.MissingCount);
            Assert.Equal(MaterialAuditState.Ok, audit.Entries.First(e => e.Material == "brick/brick_red").State);
            Assert.Equal(MaterialAuditState.BuiltIn, audit.Entries.First(e => e.Material == "sboxforge/flat_3366cc").State);

            var result = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "repaired" });
            Assert.True(result.Succeeded, string.Join("; ", result.Errors) + " " + string.Join("; ", result.Warnings));
            Assert.Equal(0, result.GeneratedMaterialCount);
            var brick = result.Materials.First(m => m.SourceMaterial == "brick/brick_red");
            Assert.True(brick.Converted);
            Assert.False(brick.Generated);
            Assert.Equal("materials/brick/brick_red.vmat", brick.VmatPath);
            var flat = result.Materials.First(m => m.SourceMaterial == "sboxforge/flat_3366cc");
            Assert.Equal("materials/sboxforge/flat_3366cc.vmat", flat.VmatPath);
            Assert.True(flat.Converted);
            string P(string rel) => Path.Combine(result.AddonRoot, "Assets", rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(P(flat.VmatPath)));
            Assert.True(File.Exists(P("materials/sboxforge/flat_3366cc_color.png")));
            string vmap = File.ReadAllText(result.VmapPath);
            Assert.DoesNotContain("gone/one", vmap);
            Assert.DoesNotContain("gone/two", vmap);
            Assert.Contains("materials/sboxforge/flat_3366cc.vmat", vmap);
        }
        finally
        {
            TestEnv.TryDelete(outDir);
            TestEnv.TryDelete(content);
        }
    }
}
