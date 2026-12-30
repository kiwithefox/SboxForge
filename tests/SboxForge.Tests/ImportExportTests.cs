using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.SboxExport;
using SboxForge.SboxExport.Materials;
using SboxForge.SboxExport.Models;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Models;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;
using SboxForge.Tests.Fixtures;

namespace SboxForge.Tests;

public class ImportExportTests
{
    private static ImportSettings EditableSettings() => new()
    {
        GeometryMode = GeometryImportMode.EditableConvexSolids,
        ImportDisplacements = true, ImportStaticProps = true, ImportBrushEntities = true,
        ImportLightsAndEnvironment = true, ImportTriggersAndClips = true, ImportPlayerClips = false,
        StripNodrawFaces = true, MergeCoplanarFaces = true, WorldScale = 1.0,
    };

    [Fact]
    public void Importer_EditableMode_BuildsObjectsEntitiesAndReport()
    {
        var (vfs, bsp, importer) = TestEnv.LoadImporter();
        try
        {
            var progress = new List<ImportProgress>();
            var result = importer.Import(bsp, EditableSettings(), null, new SyncProgress<ImportProgress>(progress.Add));
            var doc = result.Document;
            var report = result.Report;

            Assert.True(report.Succeeded, string.Join("; ", report.Errors));
            Assert.Equal("synthetic_room.bsp", report.SourceFile);
            Assert.Equal(20, report.BspVersion);
            Assert.Contains("Half-Life 2", report.GameProfile);
            Assert.Equal(8, report.EntityCount);
            Assert.Equal(7, report.BrushCount);
            Assert.Equal(42, report.FaceCount);
            Assert.Equal(1, report.DisplacementCount);
            Assert.Equal(1, report.StaticPropCount);
            Assert.Equal(2, report.ModelCount);
            Assert.True(report.PakfileBytes > 0);
            Assert.Equal("synthetic_room", doc.MapName);
            Assert.Equal(9, doc.Objects.Count);
            Assert.Equal(9, report.ImportedObjectCount);
            Assert.True(report.ImportedTriangleCount > 40, $"triangles {report.ImportedTriangleCount}");
            Assert.NotEmpty(report.Log);
            Assert.Contains("sky_test", result.SkyName);
            Assert.True(progress.Count >= 3);
            Assert.Contains(progress, p => p.Stage == "Done" && p.Fraction >= 0.99);

            // Entities: worldspawn, light_environment, info_player_start, trigger_multiple, logic_relay, custom_mod_entity, sky_camera
            Assert.Equal(7, doc.Entities.Count);
            Assert.DoesNotContain(doc.Entities, e => e.ClassName == "info_node");
            Assert.Equal("WorldSettings", doc.Entities.First(e => e.ClassName == "worldspawn").MappedClass);
            var le = doc.Entities.First(e => e.ClassName == "light_environment");
            Assert.Equal("DirectionalLight", le.MappedClass);
            Assert.Equal("255 244 224 300", le.Get("LightColor"));
            Assert.Equal("60 70 90 20", le.Get("AmbientColor"));
            Assert.Equal("-45", le.Get("Pitch"));
            var spawn = doc.Entities.First(e => e.ClassName == "info_player_start");
            Assert.Equal("PlayerSpawn", spawn.MappedClass);
            Assert.Equal("spawn_a", spawn.TargetName);
            Assert.Equal("spawn_a", spawn.Get("targetname"));
            var trigEnt = doc.Entities.First(e => e.ClassName == "trigger_multiple");
            Assert.Equal("Trigger", trigEnt.MappedClass);
            Assert.Equal(1, trigEnt.SourceModelIndex);
            Assert.Equal("Triggers", trigEnt.Layer);
            var conn = Assert.Single(trigEnt.Connections);
            Assert.Equal("OnTrigger", conn.Output);
            Assert.Equal("relay1", conn.Target);
            Assert.Equal("Trigger", conn.Input);
            Assert.Equal(0.25f, conn.Delay, 3);
            Assert.Equal(-1, conn.TimesToFire);
            var custom = doc.Entities.First(e => e.ClassName == "custom_mod_entity");
            Assert.Equal("custom_mod_entity", custom.MappedClass);
            Assert.Contains("custom_mod_entity", report.UnmappedEntities);
            Assert.Equal("DirectionalLight", report.RemappedEntities["light_environment"]);
            Assert.Equal("PlayerSpawn", report.RemappedEntities["info_player_start"]);
            Assert.Equal("NavNode", report.RemappedEntities["info_node"]);
            Assert.Equal("SkyCamera", doc.Entities.First(e => e.ClassName == "sky_camera").MappedClass);
            Assert.True(doc.HasSkyCamera);
            Assert.Equal(128, doc.SkyCameraOrigin.Z, 3);
            Assert.Equal(16, doc.SkyboxScale, 3);

            // Objects
            var worldBrushes = doc.Objects.Where(o => o.Kind == MapObjectKind.WorldGeometry).ToList();
            Assert.Equal(6, worldBrushes.Count);
            Assert.All(worldBrushes, o => Assert.Equal("World Geometry", o.Layer));
            Assert.All(worldBrushes, o => Assert.True(o.SourceBrushIndex >= 0 && o.SourceBrushIndex <= 5));
            var floorObj = doc.Objects.First(o => o.SourceBrushIndex == 0);
            Assert.Equal(5, floorObj.Mesh.FaceCount); // flat displacement parent face skipped
            var triggerObj = Assert.Single(doc.Objects, o => o.Kind == MapObjectKind.Trigger);
            Assert.Equal("Triggers", triggerObj.Layer);
            Assert.Equal(trigEnt.Id, triggerObj.EntityId);
            Assert.Equal(1, triggerObj.SourceModelIndex);
            Assert.Equal(96f, triggerObj.Transform.Position.X, 3);
            Assert.InRange(triggerObj.Mesh.Bounds.Min.X, -32.01, -31.99);
            Assert.InRange(triggerObj.Mesh.Bounds.Max.X, 31.99, 32.01);
            Assert.InRange(triggerObj.Mesh.Bounds.Min.Y, -32.01, -31.99);
            Assert.InRange(triggerObj.Mesh.Bounds.Max.Z, 63.99, 64.01);
            Assert.Contains("materials/sboxforge/tools_toolstrigger.vmat", triggerObj.Mesh.Materials);
            Assert.Equal(6, triggerObj.Mesh.FaceCount);

            var dispObj = Assert.Single(doc.Objects, o => o.Kind == MapObjectKind.Displacement);
            Assert.Equal("Displacements", dispObj.Layer);
            Assert.Equal(32, dispObj.Mesh.FaceCount);
            Assert.Equal(25, dispObj.Mesh.VertexCount);
            Assert.Equal(14, dispObj.Mesh.Bounds.Max.Z, 2);
            Assert.Equal("floor/floor", dispObj.SourceMaterial);

            var propObj = Assert.Single(doc.Objects, o => o.Kind == MapObjectKind.StaticProp);
            Assert.Equal("Static Props", propObj.Layer);
            Assert.Equal("models/sboxforge/missing_model.glb", propObj.AssetPath);
            Assert.Equal("models/props_c17/oildrum001.mdl", propObj.Tags["model"]);
            Assert.Equal(30f, SourceAngles.FromQuaternion(propObj.Transform.Rotation).Yaw, 1);
            Assert.Equal("StaticProp", propObj.Tags["mapped_class"]);
            Assert.DoesNotContain(doc.Entities, e => e.ClassName == "prop_static");
            Assert.Contains("models/props_c17/oildrum001.mdl", report.MissingModels);

            Assert.Contains("wall/wall", report.ConvertedMaterials);
            Assert.Contains("floor/floor", report.ConvertedMaterials);
            Assert.Contains("patch/wall_patch", report.ConvertedMaterials);
            Assert.True(doc.WorldBounds.IsValid);
            Assert.Same(report, doc.LastReport);
            Assert.NotEmpty(result.Materials);
            Assert.NotEmpty(result.Dependencies.Materials);
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void Importer_MergedRenderMeshMode_GroupsByMaterialAndStripsToolFaces()
    {
        var (vfs, bsp, importer) = TestEnv.LoadImporter();
        try
        {
            var settings = EditableSettings();
            settings.GeometryMode = GeometryImportMode.MergedRenderMeshes;
            var result = importer.Import(bsp, settings);
            var doc = result.Document;
            var merged = doc.Objects.Where(o => o.Kind == MapObjectKind.WorldGeometry).ToList();
            Assert.Equal(2, merged.Count);
            Assert.All(merged, o => Assert.Equal("merged", o.Tags["mode"]));
            Assert.Contains(merged, o => o.Mesh.Materials.Contains("materials/wall/wall.vmat"));
            Assert.Contains(merged, o => o.Mesh.Materials.Contains("materials/patch/wall_patch.vmat"));
            Assert.All(merged, o => Assert.DoesNotContain(o.Mesh.Materials, m => m.Contains("tools/")));
            var wallGroup = merged.First(o => o.Mesh.Materials.Contains("materials/wall/wall.vmat"));
            Assert.True(wallGroup.Mesh.FaceCount >= 20, $"wall group faces {wallGroup.Mesh.FaceCount}");
            Assert.Equal("wall/wall", wallGroup.SourceMaterial);
            Assert.True(wallGroup.Tags.ContainsKey("source_faces"));
            Assert.Equal(5, doc.Objects.Count); // 2 merged groups + trigger + displacement + static prop
            Assert.Equal(1, doc.Objects.Count(o => o.Kind == MapObjectKind.Trigger));
            Assert.Equal(1, doc.Objects.Count(o => o.Kind == MapObjectKind.Displacement));
            Assert.True(result.Report.Succeeded);
            Assert.Contains(result.Report.Log, l => l.Contains("Merged render geometry", StringComparison.OrdinalIgnoreCase));
            Assert.True(result.Report.ImportedTriangleCount > 30);
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void Importer_WorldScaleAndOptions_AreRespected()
    {
        var (vfs, bsp, importer) = TestEnv.LoadImporter();
        try
        {
            var settings = EditableSettings();
            settings.WorldScale = 0.5;
            settings.ImportStaticProps = false;
            settings.ImportDisplacements = false;
            settings.ImportLightsAndEnvironment = false;
            settings.ImportBrushEntities = false;
            var result = importer.Import(bsp, settings);
            Assert.True(result.Report.Succeeded);
            var doc = result.Document;
            Assert.DoesNotContain(doc.Objects, o => o.Kind == MapObjectKind.Trigger);
            Assert.DoesNotContain(doc.Objects, o => o.Kind == MapObjectKind.Displacement);
            Assert.DoesNotContain(doc.Objects, o => o.Kind == MapObjectKind.StaticProp);
            Assert.DoesNotContain(doc.Entities, e => e.ClassName.StartsWith("light"));
            Assert.DoesNotContain(doc.Entities, e => e.ClassName == "sky_camera");
            var floor = doc.Objects.First(o => o.SourceBrushIndex == 0);
            Assert.InRange(floor.Mesh.Bounds.Max.X, 135.99, 136.01);
            Assert.InRange(floor.Mesh.Bounds.Min.Z, -8.01, -7.99);
            var spawn = doc.Entities.First(e => e.ClassName == "info_player_start");
            Assert.InRange(spawn.Origin.Z, 7.99f, 8.01f);
            Assert.Equal(6, doc.Objects.Count);

            settings.WorldScale = -1;
            var invalid = importer.Import(bsp, settings);
            Assert.Contains(invalid.Report.Warnings, w => w.Contains("world scale", StringComparison.OrdinalIgnoreCase));
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void EndToEnd_ImportThenExport_WritesCompleteAddon()
    {
        string outDir = TestEnv.NewTempDir("export_e2e");
        try
        {
            var (vfs, bsp, importer) = TestEnv.LoadImporter();
            var importResult = importer.Import(bsp, EditableSettings());
            var doc = importResult.Document;
            var report = importResult.Report;
            var exporter = new SboxExporter();
            var progress = new List<ExportProgress>();
            var options = new ExportOptions
            {
                OutputDirectory = outDir, AddonIdent = "sboxforge_synthetic", FlipNormalMapY = true,
                WriteVmap = true, WriteScene = true, WriteSbproj = true, CopyEntityMappings = true,
            };
            var export = exporter.Export(doc, vfs, options, report, importer.Mappings, new SyncProgress<ExportProgress>(progress.Add));
            Assert.True(export.Succeeded, string.Join("; ", export.Errors));
            Assert.EndsWith("sboxforge_synthetic", export.AddonRoot.Replace('\\', '/'));
            Assert.NotEmpty(export.Files);
            Assert.True(progress.Count >= 3);
            Assert.True(File.Exists(export.VmapPath));
            Assert.True(File.Exists(export.ScenePath));
            Assert.True(File.Exists(export.SbprojPath));
            Assert.True(File.Exists(export.ReportPath));
            Assert.Equal(Path.Combine(export.AddonRoot, "maps", "synthetic_room.vmap"), export.VmapPath);
            Assert.Equal(Path.Combine(export.AddonRoot, "scenes", "synthetic_room.scene"), export.ScenePath);

            string P(string rel) => Path.Combine(export.AddonRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(P("Config/entity_mappings.json")));
            Assert.True(File.Exists(P("materials/sboxforge/fallback.vmat")));
            Assert.True(File.Exists(P("materials/sboxforge/fallback_color.png")));
            Assert.True(File.Exists(P("materials/wall/wall.vmat")));
            Assert.True(File.Exists(P("materials/wall/wall_color.png")));
            Assert.True(File.Exists(P("materials/wall/wall_normal.png")));
            Assert.True(File.Exists(P("materials/floor/floor.vmat")));
            Assert.True(File.Exists(P("materials/floor/floor_color.png")));
            Assert.True(File.Exists(P("materials/floor/floor_translucency.png")));
            Assert.True(File.Exists(P("materials/patch/wall_patch.vmat")));
            Assert.True(File.Exists(P("materials/sboxforge/tools_toolstrigger.vmat")));
            Assert.True(File.Exists(P("materials/sboxforge/tools_toolstrigger_color.png")));
            Assert.True(File.Exists(P("materials/skybox/sky_test.vmat")));
            Assert.True(File.Exists(P("materials/skybox/sky_test.png")));
            Assert.True(File.Exists(P("models/sboxforge/missing_model.glb")));
            Assert.True(File.Exists(P("models/sboxforge/missing_model.vmdl")));

            // PNG sanity (signature bytes 89 50 4E 47).
            byte[] png = File.ReadAllBytes(P("materials/wall/wall_color.png"));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png.Take(8).ToArray());

            // VMAT content checks.
            string wallVmat = File.ReadAllText(P("materials/wall/wall.vmat"));
            Assert.Contains("shader \"shaders/complex.shader\"", wallVmat);
            Assert.Contains("TextureColor \"materials/wall/wall_color.png\"", wallVmat);
            Assert.Contains("TextureNormal \"materials/wall/wall_normal.png\"", wallVmat);
            Assert.Contains("F_TRANSLUCENT 0", wallVmat);
            Assert.Contains("g_vColorTint \"[1.000000 1.000000 1.000000 0.000000]\"", wallVmat);
            Assert.Contains("Generated by SboxForge from materials/wall/wall.vmt", wallVmat);

            string patchVmat = File.ReadAllText(P("materials/patch/wall_patch.vmat"));
            Assert.Contains("g_vColorTint \"[1.000000 0.500000 0.200000 0.000000]\"", patchVmat);
            Assert.Contains("TextureNormal \"materials/patch/wall_patch_normal.png\"", patchVmat);

            string floorVmat = File.ReadAllText(P("materials/floor/floor.vmat"));
            Assert.Contains("F_TRANSLUCENT 1", floorVmat);
            Assert.Contains("TextureTranslucency \"materials/floor/floor_translucency.png\"", floorVmat);
            Assert.Contains("g_vColorTint \"[0.900000 0.850000 0.800000 0.000000]\"", floorVmat);

            string toolVmat = File.ReadAllText(P("materials/sboxforge/tools_toolstrigger.vmat"));
            Assert.Contains("F_UNLIT 1", toolVmat);
            Assert.Contains("materials/sboxforge/tools_toolstrigger_color.png", toolVmat);

            string skyVmat = File.ReadAllText(P("materials/skybox/sky_test.vmat"));
            Assert.Contains("shader \"shaders/sky.shader\"", skyVmat);
            Assert.Contains("SkyTexture \"materials/skybox/sky_test.png\"", skyVmat);
            Assert.Contains("F_TEXTURE_FORMAT2 1", skyVmat);

            // .vmap KeyValues2 DMX checks.
            string vmap = File.ReadAllText(export.VmapPath);
            Assert.StartsWith("<!-- dmx encoding keyvalues2_noids 1 format dmx 14 -->", vmap);
            Assert.Contains("<cdme_map", vmap);
            Assert.Contains("\"addon_ident\" \"string\" \"sboxforge_synthetic\"", vmap);
            Assert.Contains("\"skybox\" \"string\" \"sky_test\"", vmap);
            Assert.Contains("\"skybox_material\" \"string\" \"materials/skybox/sky_test.vmat\"", vmap);
            Assert.Contains("<cdme_polygonmesh", vmap);
            Assert.Contains("\"CDmePolygonMesh\"", vmap);
            Assert.Contains("<cdme_vertex_stream", vmap);
            Assert.Contains("\"semantic\" \"string\" \"position\"", vmap);
            Assert.Contains("\"semantic\" \"string\" \"texcoord\"", vmap);
            Assert.Contains("<cdme_face_stream", vmap);
            Assert.Contains("\"semantic\" \"string\" \"face\"", vmap);
            Assert.Contains("\"face_vertex_counts\" \"int_array\"", vmap);
            Assert.Contains("<cdme_game_entity", vmap);
            Assert.Contains("\"classname\" \"string\" \"light_environment\"", vmap);
            Assert.Contains("\"mapped_class\" \"string\" \"DirectionalLight\"", vmap);
            Assert.Contains("\"kind\" \"string\" \"Displacement\"", vmap);
            Assert.Contains("\"kind\" \"string\" \"Trigger\"", vmap);
            Assert.Contains("\"kind\" \"string\" \"StaticProp\"", vmap);
            Assert.Contains("\"material\" \"string\" \"materials/wall/wall.vmat\"", vmap);
            Assert.Contains("\"material\" \"string\" \"materials/patch/wall_patch.vmat\"", vmap);
            Assert.Contains("\"output\" \"string\" \"OnTrigger\"", vmap);
            int polygonMeshes = CountOccurrences(vmap, "<cdme_polygonmesh");
            Assert.Equal(9, polygonMeshes);
            Assert.Equal(7, CountOccurrences(vmap, "<cdme_game_entity"));
            Assert.True(CountOccurrences(vmap, "<cdme_material_layer") >= 7);

            // The displacement's colour stream must be opaque white: Source vertex alpha is a blend weight, not
            // opacity, and the fixture's displacement carries alpha values below 1.
            string dispBlock = vmap.Split("<cdme_polygonmesh").First(b => b.Contains("\"kind\" \"string\" \"Displacement\""));
            int colorSemantic = dispBlock.IndexOf("\"semantic\" \"string\" \"color\"", StringComparison.Ordinal);
            Assert.True(colorSemantic > 0);
            int colorStart = dispBlock.IndexOf('[', colorSemantic);
            int colorEnd = dispBlock.IndexOf(']', colorStart);
            var colorValues = dispBlock[(colorStart + 1)..colorEnd]
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Assert.True(colorValues.Count > 0 && colorValues.Count % 4 == 0);
            for (int i = 0; i < colorValues.Count; i += 4)
            {
                Assert.Equal(1.0, colorValues[i], 3);
                Assert.Equal(1.0, colorValues[i + 1], 3);
                Assert.Equal(1.0, colorValues[i + 2], 3);
                Assert.Equal(1.0, colorValues[i + 3], 3);
            }

            // .scene JSON checks.
            using (var sceneDoc = JsonDocument.Parse(File.ReadAllText(export.ScenePath)))
            {
                var root = sceneDoc.RootElement;
                Assert.Equal(2, root.GetProperty("ResourceVersion").GetInt32());
                Assert.Equal("synthetic_room", root.GetProperty("MapName").GetString());
                Assert.Equal("sboxforge_synthetic", root.GetProperty("AddonIdent").GetString());
                Assert.Equal("sky_test", root.GetProperty("Skybox").GetProperty("Name").GetString());
                Assert.Equal("materials/skybox/sky_test.vmat", root.GetProperty("Skybox").GetProperty("Material").GetString());
                var gameObjects = root.GetProperty("GameObjects");
                Assert.Equal(14, gameObjects.GetArrayLength());
                int meshComponents = 0, entityComponents = 0;
                var mappedClasses = new HashSet<string>();
                foreach (var go in gameObjects.EnumerateArray())
                {
                    Assert.False(string.IsNullOrEmpty(go.GetProperty("__guid").GetString()));
                    foreach (var comp in go.GetProperty("Components").EnumerateArray())
                    {
                        string? type = comp.GetProperty("__type").GetString();
                        if (type == "Sandbox.MapMesh") meshComponents++;
                        if (type == "Sandbox.MapEntity")
                        {
                            entityComponents++;
                            mappedClasses.Add(comp.GetProperty("MappedClass").GetString() ?? "");
                        }
                    }
                }
                Assert.Equal(9, meshComponents);
                Assert.Equal(7, entityComponents);
                Assert.Contains("DirectionalLight", mappedClasses);
                Assert.Contains("PlayerSpawn", mappedClasses);
                Assert.Contains("StaticProp", mappedClasses);
                Assert.Contains("LogicRelay", mappedClasses);
            }

            // .sbproj checks.
            using (var projDoc = JsonDocument.Parse(File.ReadAllText(export.SbprojPath)))
            {
                Assert.Equal("addon", projDoc.RootElement.GetProperty("Type").GetString());
                Assert.Equal("sboxforge_synthetic", projDoc.RootElement.GetProperty("Ident").GetString());
                var resources = projDoc.RootElement.GetProperty("Resources").EnumerateArray().Select(e => e.GetString() ?? "").ToList();
                Assert.Contains("maps/synthetic_room.vmap", resources);
                Assert.Contains("scenes/synthetic_room.scene", resources);
                Assert.Contains("materials/wall/wall.vmat", resources);
                Assert.Contains("models/sboxforge/missing_model.vmdl", resources);
            }

            // Export report JSON checks.
            using (var rep = JsonDocument.Parse(File.ReadAllText(export.ReportPath)))
            {
                Assert.True(rep.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.Equal("sboxforge_synthetic", rep.RootElement.GetProperty("addon_ident").GetString());
                Assert.Equal("sky_test", rep.RootElement.GetProperty("skybox").GetString());
                Assert.Equal(5, rep.RootElement.GetProperty("materials").GetArrayLength());
                Assert.Equal(0, rep.RootElement.GetProperty("errors").GetArrayLength());
            }

            // Materials + models results.
            Assert.Equal(5, export.Materials.Count);
            Assert.Equal(5, export.ConvertedMaterialCount);
            Assert.Equal(0, export.FallbackMaterialCount);
            Assert.Equal("wall/wall", export.Materials.First(m => m.SourceMaterial == "wall/wall").SourceMaterial);
            var wallResult = export.Materials.First(m => m.SourceMaterial == "wall/wall");
            Assert.Contains("materials/wall/wall_color.png", wallResult.Textures);
            Assert.Contains("materials/wall/wall_normal.png", wallResult.Textures);
            var floorResult = export.Materials.First(m => m.SourceMaterial == "floor/floor");
            Assert.True(floorResult.Translucent);
            Assert.Contains("materials/floor/floor_translucency.png", floorResult.Textures);
            Assert.Contains("models/props_c17/oildrum001.mdl", export.MissingModels);
            Assert.Contains("models/sboxforge/missing_model.glb", export.Files);
            Assert.Contains(export.Warnings, w => w.Contains("oildrum001", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("models/sboxforge/missing_model.glb", doc.Objects.First(o => o.Kind == MapObjectKind.StaticProp).AssetPath);

            // Import report is updated with conversion outcomes.
            Assert.Contains("wall/wall", report.ConvertedMaterials);
            Assert.Empty(report.FallbackMaterials);
            Assert.Contains("models/props_c17/oildrum001.mdl", report.MissingModels);
            vfs.Dispose();
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    [Fact]
    public void SforgeSaveLoad_ThenExport_ProducesEquivalentAddon()
    {
        string outDir = TestEnv.NewTempDir("export_roundtrip");
        try
        {
            var (vfs, bsp, importer) = TestEnv.LoadImporter();
            var imported = importer.Import(bsp, EditableSettings());
            string json = SboxForgeProject.SaveToJson(imported.Document);
            var loaded = SboxForgeProject.LoadFromJson(json);
            Assert.Equal(imported.Document.Objects.Count, loaded.Objects.Count);
            Assert.Equal(imported.Document.Entities.Count, loaded.Entities.Count);
            Assert.Equal(imported.Document.Settings.GeometryMode, loaded.Settings.GeometryMode);
            var trigger = loaded.Objects.First(o => o.Kind == MapObjectKind.Trigger);
            Assert.Equal(6, trigger.Mesh.FaceCount);
            Assert.Equal(96f, trigger.Transform.Position.X, 3);

            var export = new SboxExporter().Export(loaded, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "sboxforge_roundtrip" }, null, null);
            Assert.True(export.Succeeded, string.Join("; ", export.Errors) + " " + string.Join("; ", export.Warnings));
            Assert.True(File.Exists(export.VmapPath));
            Assert.True(File.Exists(export.ScenePath));
            string vmap = File.ReadAllText(export.VmapPath);
            Assert.Contains("\"skybox\" \"string\" \"sky_test\"", vmap);
            Assert.Contains("\"mapped_class\" \"string\" \"DirectionalLight\"", vmap);
            Assert.Contains("<cdme_polygonmesh", vmap);
            Assert.Equal(5, export.Materials.Count);
            vfs.Dispose();
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    [Fact]
    public void Exporter_FallsBackForMissingMaterialAndModel()
    {
        string outDir = TestEnv.NewTempDir("export_fallback");
        try
        {
            var doc = new MapDocument { Name = "Fallback Map", MapName = "fallback_map" };
            var mesh = MeshPrimitives.Box(64, 64, 64, "materials/missing/thing.vmat");
            doc.AddObject(new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = mesh });
            var prop = new MapObject { Name = "prop", Kind = MapObjectKind.StaticProp, SourceMaterial = "models/does/not/exist.mdl", Layer = "Static Props" };
            prop.Tags["model"] = "models/does/not/exist.mdl";
            doc.AddObject(prop);
            using var vfs = new VirtualFileSystem();
            var result = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "fallback_test" });
            Assert.True(result.Succeeded, string.Join("; ", result.Errors));
            // A material whose VMT cannot be found becomes a procedural stand-in (never the missing-texture checker).
            var fb = result.Materials.First(m => m.SourceMaterial == "missing/thing");
            Assert.True(fb.Generated);
            Assert.True(fb.Converted);
            Assert.False(fb.Fallback);
            Assert.StartsWith("materials/sboxforge/generated/", fb.VmatPath);
            Assert.Equal(1, result.GeneratedMaterialCount);
            Assert.Equal(0, result.FallbackMaterialCount);
            string P(string rel) => Path.Combine(result.AddonRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(P(fb.VmatPath)));
            string standInColor = fb.Textures.Single();
            Assert.True(File.Exists(P(standInColor)));
            Assert.Contains("TextureColor \"" + standInColor + "\"", File.ReadAllText(P(fb.VmatPath)));
            Assert.Contains(fb.Warnings, w => w.Contains("stand-in", StringComparison.OrdinalIgnoreCase));
            // The exported map must reference the generated VMAT, not the source path that does not exist.
            string vmapText = File.ReadAllText(result.VmapPath);
            Assert.Contains(fb.VmatPath, vmapText);
            Assert.DoesNotContain("materials/missing/thing.vmat", vmapText);
            // The generic fallback assets are still written for unexpected conversion failures.
            Assert.True(File.Exists(P("materials/sboxforge/fallback.vmat")));
            Assert.True(File.Exists(P("materials/sboxforge/fallback_color.png")));
            Assert.Contains("models/does/not/exist.mdl", result.MissingModels);
            Assert.Equal("models/sboxforge/missing_model.glb", prop.AssetPath);
            Assert.True(File.Exists(P("models/sboxforge/missing_model.glb")));
            Assert.Contains(result.Warnings, w => w.Contains("was not found", StringComparison.OrdinalIgnoreCase));

            // Empty output directory is a clean error, not an exception.
            var bad = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = "" });
            Assert.False(bad.Succeeded);
            Assert.Contains(bad.Errors, e => e.Contains("output directory", StringComparison.OrdinalIgnoreCase));
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    [Fact]
    public void GlbAndVmdlExporters_ProduceValidGltf2Container()
    {
        var model = new StudioModel { Name = "tri_model", SourcePath = "models/test/tri.mdl", Mass = 25f };
        var part = new StudioBodyPart { Name = "body" };
        var mesh = new StudioMesh { Name = "tri", Material = "test/mat" };
        mesh.Vertices.Add(new StudioVertex { Position = new Vector3(0, 0, 0), Normal = new Vector3(0, 0, 1), Uv = new Vector2(0, 1) });
        mesh.Vertices.Add(new StudioVertex { Position = new Vector3(100, 0, 0), Normal = new Vector3(0, 0, 1), Uv = new Vector2(1, 1) });
        mesh.Vertices.Add(new StudioVertex { Position = new Vector3(0, 50, 0), Normal = new Vector3(0, 0, 1), Uv = new Vector2(0, 0) });
        mesh.Indices.AddRange(new[] { 0, 1, 2 });
        part.Meshes.Add(mesh);
        model.BodyParts.Add(part);
        byte[] colorPng = RgbaImage.Solid(4, 4, 200, 50, 50).ToPngBytes();

        byte[] glb = GlbExporter.Export(model, id =>
        {
            Assert.Equal("test/mat", id);
            return new GlbMaterialInfo(id, colorPng, null, 0f, 0.85f, true);
        });
        Assert.True(glb.Length > 200);
        Assert.Equal("glTF", Encoding.ASCII.GetString(glb, 0, 4));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(4, 4)));
        Assert.Equal((uint)glb.Length, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(8, 4)));
        uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(12, 4));
        Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(16, 4)));
        Assert.Equal(0u, jsonLen % 4);
        string jsonText = Encoding.UTF8.GetString(glb, 20, (int)jsonLen);
        using (var doc = JsonDocument.Parse(jsonText))
        {
            var root = doc.RootElement;
            Assert.Equal("2.0", root.GetProperty("asset").GetProperty("version").GetString());
            Assert.Equal("SboxForge 1.0", root.GetProperty("asset").GetProperty("generator").GetString());
            Assert.Equal(0, root.GetProperty("scene").GetInt32());
            Assert.Equal("tri_model", root.GetProperty("nodes")[0].GetProperty("name").GetString());
            Assert.Equal("tri_model", root.GetProperty("meshes")[0].GetProperty("name").GetString());
            var prim = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
            Assert.Equal(4, prim.GetProperty("mode").GetInt32());
            Assert.True(prim.GetProperty("attributes").TryGetProperty("POSITION", out _));
            Assert.True(prim.TryGetProperty("NORMAL", out _) == false);
            Assert.True(prim.GetProperty("attributes").TryGetProperty("NORMAL", out _));
            Assert.True(prim.GetProperty("attributes").TryGetProperty("TEXCOORD_0", out _));
            Assert.Equal("test/mat", root.GetProperty("materials")[0].GetProperty("name").GetString());
            Assert.Equal("image/png", root.GetProperty("images")[0].GetProperty("mimeType").GetString());
            Assert.Equal(4, root.GetProperty("accessors").GetArrayLength());
            // Source Z-up → glTF Y-up: (x, y, z) → (x, z, -y).
            var posAccessor = root.GetProperty("accessors")[0];
            Assert.Equal(0, posAccessor.GetProperty("min")[1].GetSingle(), 3);
            Assert.Equal(-50, posAccessor.GetProperty("min")[2].GetSingle(), 3);
            Assert.Equal(100, posAccessor.GetProperty("max")[0].GetSingle(), 3);
            Assert.Equal(3, posAccessor.GetProperty("count").GetInt32());
        }
        int binHeader = 20 + (int)jsonLen;
        uint binLen = BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binHeader, 4));
        Assert.Equal(0x004E4942u, BinaryPrimitives.ReadUInt32LittleEndian(glb.AsSpan(binHeader + 4, 4)));
        Assert.True(binLen > 0);
        Assert.Equal(binHeader + 8 + (int)binLen, glb.Length);

        byte[] placeholder = GlbExporter.CreatePlaceholder("box_placeholder");
        Assert.Equal("glTF", Encoding.ASCII.GetString(placeholder, 0, 4));
        Assert.Equal((uint)placeholder.Length, BinaryPrimitives.ReadUInt32LittleEndian(placeholder.AsSpan(8, 4)));
        uint pjsonLen = BinaryPrimitives.ReadUInt32LittleEndian(placeholder.AsSpan(12, 4));
        using (var pdoc = JsonDocument.Parse(Encoding.UTF8.GetString(placeholder, 20, (int)pjsonLen)))
        {
            Assert.Contains("box_placeholder", pdoc.RootElement.GetProperty("nodes")[0].GetProperty("name").GetString());
            Assert.Equal(3, pdoc.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes").EnumerateObject().Count());
            Assert.Equal(36, pdoc.RootElement.GetProperty("accessors")[3].GetProperty("count").GetInt32());
        }

        string vmdl = VmdlWriter.Write(model, "test/tri", "models/test/tri.glb", new[] { "materials/test/mat.vmat" }, new[] { "solid 0: 3 vertices, 1 triangles" });
        Assert.Contains("rootNode = \"Model\"", vmdl);
        Assert.Contains("meshFile = \"models/test/tri.glb\"", vmdl);
        Assert.Contains("materials/test/mat.vmat", vmdl);
        Assert.Contains("vertexCount = 3", vmdl);
        Assert.Contains("solidCount = 1", vmdl);
        Assert.Contains("format:modeldoc30", vmdl);
    }

    [Fact]
    public void VmatTranspiler_HandlesWaterUnlitTranslucentAndSky()
    {
        var water = new VmtMaterial { ShaderName = "Water", SourcePath = "water/canal" };
        water.KeyValues["$basetexture"] = "water/canal";
        water.KeyValues["$bumpmap"] = "water/canal_normal";
        water.KeyValues["$color2"] = "[0.5 0.8 0.9]";
        string? Lookup(string key, string semantic) => key switch
        {
            "$basetexture" when semantic == "color" => "materials/water/canal_color.png",
            "$basetexture" when semantic == "translucency" => "materials/water/canal_translucency.png",
            "$bumpmap" when semantic == "normal" => "materials/water/canal_normal.png",
            _ => null,
        };
        var waterResult = VmatTranspiler.Transpile(water, "water/canal", Lookup);
        Assert.Equal("water", waterResult.Shader);
        Assert.True(waterResult.IsWater);
        Assert.True(waterResult.Translucent);
        Assert.True(waterResult.TwoSided);
        Assert.Contains("F_TRANSLUCENT 1", waterResult.Text);
        Assert.Contains("F_RENDER_BACKFACES 1", waterResult.Text);
        Assert.Contains("TextureColor \"materials/water/canal_color.png\"", waterResult.Text);
        Assert.Contains("TextureNormal \"materials/water/canal_normal.png\"", waterResult.Text);
        Assert.Contains("TextureTranslucency \"materials/water/canal_translucency.png\"", waterResult.Text);
        Assert.Contains("g_vColorTint \"[0.500000 0.800000 0.900000 0.000000]\"", waterResult.Text);

        var unlit = new VmtMaterial { ShaderName = "UnlitGeneric" };
        unlit.KeyValues["$basetexture"] = "signs/neon";
        var unlitResult = VmatTranspiler.Transpile(unlit, "signs/neon", (_, _) => "materials/signs/neon_color.png");
        Assert.True(unlitResult.IsUnlit);
        Assert.Contains("F_UNLIT 1", unlitResult.Text);
        Assert.Contains("// Generated by SboxForge from materials/signs/neon.vmt (UnlitGeneric)", unlitResult.Text);

        var alphaTest = new VmtMaterial { ShaderName = "LightmappedGeneric" };
        alphaTest.KeyValues["$alphatest"] = "1";
        alphaTest.KeyValues["$nocull"] = "1";
        var atResult = VmatTranspiler.Transpile(alphaTest, "foliage/leaf", (_, _) => "materials/foliage/leaf_color.png");
        Assert.True(atResult.AlphaTest);
        Assert.False(atResult.Translucent);
        Assert.True(atResult.TwoSided);
        Assert.Contains("F_ALPHA_TEST 1", atResult.Text);

        var skyResult = VmatTranspiler.Transpile(new VmtMaterial { ShaderName = "Sky" }, "skybox/sky_day", (_, semantic) => semantic == "sky" ? "materials/skybox/sky_day.png" : null);
        Assert.True(skyResult.IsSky);
        Assert.Contains("shader \"shaders/sky.shader\"", skyResult.Text);
        Assert.Contains("SkyTexture \"materials/skybox/sky_day.png\"", skyResult.Text);
        Assert.Contains("F_TEXTURE_FORMAT2 1", skyResult.Text);

        // WorldVertexTransition uses the pre-blended color path supplied by the pipeline.
        var wvt = new VmtMaterial { ShaderName = "WorldVertexTransition" };
        wvt.KeyValues["$basetexture"] = "terrain/grass";
        wvt.KeyValues["$basetexture2"] = "terrain/rock";
        var wvtResult = VmatTranspiler.Transpile(wvt, "terrain/blend", (_, _) => null, new VmatTranspileOptions { BlendColorPath = "materials/terrain/blend_color.png" });
        Assert.Contains("TextureColor \"materials/terrain/blend_color.png\"", wvtResult.Text);
        Assert.Contains("shader \"shaders/complex.shader\"", wvtResult.Text);
    }

    [Fact]
    public void MaterialConverter_BlendsWorldVertexTransitionAndWritesTools()
    {
        string dir = TestEnv.NewTempDir("matconv");
        try
        {
            var imgA = RgbaImage.Solid(8, 8, 200, 40, 40).ToPngBytes();
            var imgB = RgbaImage.Solid(8, 8, 40, 40, 200).ToPngBytes();
            using var vfs = new VirtualFileSystem();
            string src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "materials", "terrain"));
            File.WriteAllText(Path.Combine(src, "materials", "terrain", "blend.vmt"), "WorldVertexTransition\n{\n\t\"$basetexture\" \"terrain/a\"\n\t\"$basetexture2\" \"terrain/b\"\n}\n");
            File.WriteAllBytes(Path.Combine(src, "materials", "terrain", "a.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(8, 8, (_, _) => ((byte)200, (byte)40, (byte)40, (byte)255)));
            File.WriteAllBytes(Path.Combine(src, "materials", "terrain", "b.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(8, 8, (_, _) => ((byte)40, (byte)40, (byte)200, (byte)255)));
            vfs.AddLooseDirectory(src, "Test Source");

            string addonRoot = Path.Combine(dir, "addon");
            Directory.CreateDirectory(addonRoot);
            var converter = new MaterialConverter(vfs, new MaterialConvertOptions { AddonRoot = addonRoot });
            var result = converter.Convert("terrain/blend");
            Assert.True(result.Converted);
            Assert.False(result.Fallback);
            Assert.Equal("materials/terrain/blend.vmat", result.VmatPath);
            Assert.Contains("materials/terrain/blend_color.png", result.Textures);
            string vmat = File.ReadAllText(Path.Combine(addonRoot, "materials", "terrain", "blend.vmat"));
            Assert.Contains("shader \"shaders/complex.shader\"", vmat);
            Assert.Contains("TextureColor \"materials/terrain/blend_color.png\"", vmat);
            // The blended texture must contain both source colors.
            var pngBytes = File.ReadAllBytes(Path.Combine(addonRoot, "materials", "terrain", "blend_color.png"));
            Assert.Equal(8, pngBytes.Length > 0 ? 8 : 0);
            var blended = ConvertPng(pngBytes);
            var top = blended.Get(4, 0);
            var bottom = blended.Get(4, 7);
            Assert.True(top.R > top.B, $"top should lean red: {top.R},{top.B}");
            Assert.True(bottom.B > bottom.R, $"bottom should lean blue: {bottom.R},{bottom.B}");

            var tool = converter.Convert("tools/toolsplayerclip");
            Assert.True(tool.Converted);
            Assert.False(tool.Fallback);
            Assert.Equal("materials/sboxforge/tools_toolsplayerclip.vmat", tool.VmatPath);
            Assert.True(File.Exists(Path.Combine(addonRoot, "materials", "sboxforge", "tools_toolsplayerclip.vmat")));
            Assert.True(File.Exists(Path.Combine(addonRoot, "materials", "sboxforge", "tools_toolsplayerclip_color.png")));
            Assert.Contains("F_TRANSLUCENT 1", File.ReadAllText(Path.Combine(addonRoot, "materials", "sboxforge", "tools_toolsplayerclip.vmat")));
            Assert.Equal(tool.VmatPath, converter.Convert("tools/toolsplayerclip").VmatPath);

            // An empty material name also becomes a generated stand-in (never the missing-texture checker).
            var empty = converter.Convert("");
            Assert.True(empty.Generated);
            Assert.False(empty.Fallback);
            Assert.StartsWith("materials/sboxforge/generated/", empty.VmatPath);
            Assert.True(File.Exists(Path.Combine(addonRoot, empty.VmatPath)));
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void MaterialConverter_ResolvesWaterBottomMaterialAndUv88Normal()
    {
        string dir = TestEnv.NewTempDir("matconv_water");
        try
        {
            using var vfs = new VirtualFileSystem();
            string src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "materials", "water"));
            File.WriteAllText(Path.Combine(src, "materials", "water", "canal.vmt"), "\"Water\"\n{\n\t\"$bottommaterial\" \"water/canal_bottom\"\n\t\"$normalmap\" \"water/canal_dudv\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "water", "canal_bottom.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"water/canal_bottom\"\n}\n");
            File.WriteAllBytes(Path.Combine(src, "materials", "water", "canal_bottom.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(8, 8, (_, _) => ((byte)10, (byte)200, (byte)30, (byte)255)));
            File.WriteAllBytes(Path.Combine(src, "materials", "water", "canal_dudv.vtf"), SyntheticBspBuilder.CreateUv88Vtf(8, 8, (_, _) => ((byte)128, (byte)128)));
            // Refract glass has no base texture at all: a generated stand-in is expected, not a warning.
            File.WriteAllText(Path.Combine(src, "materials", "water", "glass.vmt"), "\"Refract\"\n{\n\t\"$normalmap\" \"water/canal_dudv\"\n}\n");
            // "_rt_*" base textures are runtime render targets: also an expected stand-in.
            File.WriteAllText(Path.Combine(src, "materials", "water", "monitor.vmt"), "\"UnlitTwoTexture\"\n{\n\t\"$basetexture\" \"_rt_Camera\"\n}\n");
            vfs.AddLooseDirectory(src, "Test Source");

            string addonRoot = Path.Combine(dir, "addon");
            Directory.CreateDirectory(addonRoot);
            var converter = new MaterialConverter(vfs, new MaterialConvertOptions { AddonRoot = addonRoot });

            var water = converter.Convert("water/canal");
            Assert.True(water.Converted);
            Assert.False(water.Generated);
            Assert.Empty(water.Warnings);
            Assert.Contains("materials/water/canal_color.png", water.Textures);
            Assert.Contains("materials/water/canal_normal.png", water.Textures);
            var color = ConvertPng(File.ReadAllBytes(Path.Combine(addonRoot, "materials", "water", "canal_color.png")));
            Assert.Equal(10, color.Get(2, 2).R);
            Assert.Equal(200, color.Get(2, 2).G);
            var normal = ConvertPng(File.ReadAllBytes(Path.Combine(addonRoot, "materials", "water", "canal_normal.png")));
            Assert.InRange(normal.Get(2, 2).B, 250, 255);
            Assert.Contains("F_TRANSLUCENT 1", File.ReadAllText(Path.Combine(addonRoot, "materials", "water", "canal.vmat")));

            var glass = converter.Convert("water/glass");
            Assert.True(glass.Converted);
            Assert.True(glass.Generated);
            Assert.Empty(glass.Warnings);
            Assert.Contains("materials/water/glass_normal.png", glass.Textures);

            var monitor = converter.Convert("water/monitor");
            Assert.True(monitor.Generated);
            Assert.Empty(monitor.Warnings);
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void ResourceCompilerBridge_BuildsArgumentsAndFindsNothingInvalid()
    {
        var args = ResourceCompilerBridge.BuildArguments("C:/addon", "C:/addon/maps/foo.vmap");
        Assert.Equal(new[] { "-i", "C:/addon/maps/foo.vmap", "-game", "C:/addon", "-quiet" }, args);
        Assert.Null(ResourceCompilerBridge.FindCompiler(Path.Combine(Path.GetTempPath(), "definitely_missing_resourcecompiler.exe")));
        bool ok = ResourceCompilerBridge.Run(Path.Combine(Path.GetTempPath(), "definitely_missing_resourcecompiler.exe"), "C:/addon", "C:/addon/maps/foo.vmap", out string log);
        Assert.False(ok);
        Assert.Contains("resourcecompiler", log, StringComparison.OrdinalIgnoreCase);
    }

    private static RgbaImage ConvertPng(byte[] png)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(png);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return new RgbaImage(image.Width, image.Height, pixels);
    }

    private static int CountOccurrences(string text, string needle)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SyncProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
