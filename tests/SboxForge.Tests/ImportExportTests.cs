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
using SboxForge.SboxExport.Dmx;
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
            Assert.Equal("models/sboxforge/missing_model.vmdl", propObj.AssetPath);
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
            Assert.Equal(Path.Combine(export.AddonRoot, "Assets", "maps", "synthetic_room.vmap"), export.VmapPath);
            Assert.Equal(Path.Combine(export.AddonRoot, "Assets", "scenes", "synthetic_room.scene"), export.ScenePath);

            string P(string rel) => Path.Combine(export.AddonRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string A(string rel) => P("Assets/" + rel);
            Assert.True(File.Exists(P("Config/entity_mappings.json")));
            Assert.True(File.Exists(A("materials/sboxforge/fallback.vmat")));
            Assert.True(File.Exists(A("materials/sboxforge/fallback_color.png")));
            Assert.True(File.Exists(A("materials/wall/wall.vmat")));
            Assert.True(File.Exists(A("materials/wall/wall_color.png")));
            Assert.True(File.Exists(A("materials/wall/wall_normal.png")));
            Assert.True(File.Exists(A("materials/floor/floor.vmat")));
            Assert.True(File.Exists(A("materials/floor/floor_color.png")));
            Assert.True(File.Exists(A("materials/floor/floor_translucency.png")));
            Assert.True(File.Exists(A("materials/patch/wall_patch.vmat")));
            Assert.True(File.Exists(A("materials/sboxforge/tools_toolstrigger.vmat")));
            Assert.True(File.Exists(A("materials/sboxforge/tools_toolstrigger_color.png")));
            Assert.True(File.Exists(A("materials/skybox/sky_test.vmat")));
            Assert.True(File.Exists(A("materials/skybox/sky_test.png")));
            Assert.True(File.Exists(A("models/sboxforge/missing_model.obj")));
            Assert.True(File.Exists(A("models/sboxforge/missing_model_materials.mtl")));
            Assert.True(File.Exists(A("models/sboxforge/missing_model.vmdl")));
            Assert.False(File.Exists(A("models/sboxforge/missing_model.glb")));
            // The placeholder OBJ must point at the MTL file that is written next to it (ModelDoc needs both).
            Assert.Contains("mtllib missing_model_materials.mtl", File.ReadAllText(A("models/sboxforge/missing_model.obj")));

            // PNG sanity (signature bytes 89 50 4E 47).
            byte[] png = File.ReadAllBytes(A("materials/wall/wall_color.png"));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png.Take(8).ToArray());

            // VMAT content checks (only variables and features the s&box shaders declare).
            string wallVmat = File.ReadAllText(A("materials/wall/wall.vmat"));
            Assert.Contains("shader \"shaders/complex.shader\"", wallVmat);
            Assert.Contains("TextureColor \"materials/wall/wall_color.png\"", wallVmat);
            Assert.Contains("TextureNormal \"materials/wall/wall_normal.png\"", wallVmat);
            Assert.DoesNotContain("F_TRANSLUCENT", wallVmat);
            Assert.DoesNotContain("F_UNLIT", wallVmat);
            Assert.DoesNotContain("TextureTranslucency", wallVmat);
            Assert.DoesNotContain("g_flRoughnessScale \"", wallVmat);
            Assert.Contains("g_vColorTint \"[1.000000 1.000000 1.000000 0.000000]\"", wallVmat);
            Assert.Contains("Generated by SboxForge from materials/wall/wall.vmt", wallVmat);

            string patchVmat = File.ReadAllText(A("materials/patch/wall_patch.vmat"));
            Assert.Contains("g_vColorTint \"[1.000000 0.500000 0.200000 0.000000]\"", patchVmat);
            // The patch inherits the wall picture, so its colour and derived normal PNGs are the wall's shared files.
            Assert.Contains("TextureNormal \"materials/wall/wall_normal.png\"", patchVmat);
            Assert.False(File.Exists(A("materials/patch/wall_patch_color.png")));
            Assert.False(File.Exists(A("materials/patch/wall_patch_normal.png")));

            string floorVmat = File.ReadAllText(A("materials/floor/floor.vmat"));
            Assert.Contains("F_TRANSLUCENT 1", floorVmat);
            Assert.Contains("TextureTranslucency \"materials/floor/floor_translucency.png\"", floorVmat);
            Assert.Contains("g_vColorTint \"[0.900000 0.850000 0.800000 0.000000]\"", floorVmat);

            string toolVmat = File.ReadAllText(A("materials/sboxforge/tools_toolstrigger.vmat"));
            Assert.Contains("shader \"shaders/standard.shader_c\"", toolVmat);
            Assert.Contains("F_UNLIT 1", toolVmat);
            Assert.Contains("materials/sboxforge/tools_toolstrigger_color.png", toolVmat);

            string skyVmat = File.ReadAllText(A("materials/skybox/sky_test.vmat"));
            Assert.Contains("shader \"shaders/sky.shader\"", skyVmat);
            Assert.Contains("SkyTexture \"materials/skybox/sky_test.png\"", skyVmat);
            Assert.Contains("F_TEXTURE_FORMAT2 1", skyVmat);

            // .vmap binary DMX 9 checks (real s&box vmap format).
            byte[] vmapBytes = File.ReadAllBytes(export.VmapPath);
            string vmapHeader = Encoding.UTF8.GetString(vmapBytes, 0, System.Math.Min(64, vmapBytes.Length));
            Assert.StartsWith("<!-- dmx encoding binary 9 format vmap 29 -->\n\0", vmapHeader);
            string vmap = Encoding.UTF8.GetString(vmapBytes);
            Assert.Contains("CMapRootElement", vmap);
            Assert.Contains("CMapWorld", vmap);
            Assert.Contains("CMapMesh", vmap);
            Assert.Contains("CDmePolygonMesh", vmap);
            Assert.Contains("CMapEntity", vmap);
            Assert.Contains("CDmePolygonMeshSubdivisionData", vmap);
            Assert.Contains("materials/wall/wall.vmat", vmap);
            Assert.Contains("materials/patch/wall_patch.vmat", vmap);
            Assert.Contains("materials/skybox/sky_test.vmat", vmap);
            Assert.Contains("light_environment", vmap);
            Assert.Contains("info_player_start", vmap);
            Assert.Contains("prop_dynamic", vmap);
            Assert.Contains("env_sky", vmap);
            Assert.Contains("models/sboxforge/missing_model.vmdl", vmap);
            Assert.DoesNotContain("logic_relay", vmap);
            Assert.DoesNotContain("custom_mod_entity", vmap);
            Assert.DoesNotContain("<cdme_map", vmap);

            // .scene JSON checks: real s&box ResourceVersion 3 scene with a Sandbox.MapInstance root.
            using (var sceneDoc = JsonDocument.Parse(File.ReadAllText(export.ScenePath)))
            {
                var root = sceneDoc.RootElement;
                Assert.Equal(3, root.GetProperty("ResourceVersion").GetInt32());
                Assert.Equal(3, root.GetProperty("__version").GetInt32());
                var gameObjects = root.GetProperty("GameObjects").EnumerateArray().ToList();
                Assert.Equal(3, gameObjects.Count); // map, main camera, player controller rig
                var mapGo = Assert.Single(gameObjects, o => o.GetProperty("Name").GetString() == "Map");
                Assert.Contains(gameObjects, o => o.GetProperty("Name").GetString() == "Main Camera");
                var playerGo = Assert.Single(gameObjects, o => o.GetProperty("Name").GetString() == "Player Controller");
                Assert.Contains(playerGo.GetProperty("Components").EnumerateArray(), c => c.GetProperty("__type").GetString() == "Sandbox.PlayerController");
                Assert.Equal(2, mapGo.GetProperty("__version").GetInt32());
                Assert.Empty(mapGo.GetProperty("Children").EnumerateArray());
                var comp = Assert.Single(mapGo.GetProperty("Components").EnumerateArray());
                Assert.Equal("Sandbox.MapInstance", comp.GetProperty("__type").GetString());
                Assert.Equal("maps/synthetic_room.vmap", comp.GetProperty("MapName").GetString());
                Assert.True(comp.GetProperty("EnableCollision").GetBoolean());
                Assert.Equal(0, root.GetProperty("__references").GetArrayLength());
                Assert.True(root.GetProperty("SceneProperties").GetProperty("WantsSystemScene").GetBoolean());
                string sceneText = File.ReadAllText(export.ScenePath);
                Assert.DoesNotContain("SboxForge.", sceneText);
                Assert.DoesNotContain("Sandbox.MapMesh", sceneText);
            }

            // .sbproj checks: ProjectConfig layout; Resources must be null (not an array), or the editor rejects the project.
            using (var projDoc = JsonDocument.Parse(File.ReadAllText(export.SbprojPath)))
            {
                var root = projDoc.RootElement;
                Assert.Equal("addon", root.GetProperty("Type").GetString());
                Assert.Equal("local", root.GetProperty("Org").GetString());
                Assert.Equal("sboxforge_synthetic", root.GetProperty("Ident").GetString());
                Assert.Equal(1, root.GetProperty("Schema").GetInt32());
                Assert.False(root.GetProperty("IncludeSourceFiles").GetBoolean());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("Resources").ValueKind);
                Assert.Equal(0, root.GetProperty("PackageReferences").GetArrayLength());
                Assert.Equal(JsonValueKind.Null, root.GetProperty("EditorReferences").ValueKind);
                Assert.False(root.GetProperty("IsWhitelistDisabled").GetBoolean());
                var meta = root.GetProperty("Metadata");
                Assert.Equal("scenes/synthetic_room.scene", meta.GetProperty("StartupScene").GetString());
                Assert.Equal("maps/synthetic_room.vmap", meta.GetProperty("PrimaryAsset").GetString());
                Assert.True(root.GetProperty("AI").GetProperty("EnableMcpCommunication").GetBoolean());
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
            Assert.Contains("Assets/models/sboxforge/missing_model.vmdl", export.Files);
            Assert.Contains("Assets/models/sboxforge/missing_model.obj", export.Files);
            Assert.Contains(export.Warnings, w => w.Contains("oildrum001", StringComparison.OrdinalIgnoreCase));
            // Export must not rewrite the document: static props keep their Source model tags.
            Assert.Equal("models/props_c17/oildrum001.mdl", doc.Objects.First(o => o.Kind == MapObjectKind.StaticProp).Tags["model"]);
            Assert.Contains(export.Warnings, w => w.Contains("have no s&box equivalent") && w.Contains("custom_mod_entity"));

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
            byte[] vmapBytes = File.ReadAllBytes(export.VmapPath);
            Assert.StartsWith("<!-- dmx encoding binary 9 format vmap 29 -->", Encoding.UTF8.GetString(vmapBytes, 0, System.Math.Min(64, vmapBytes.Length)));
            string vmap = Encoding.UTF8.GetString(vmapBytes);
            Assert.Contains("CDmePolygonMesh", vmap);
            Assert.Contains("materials/skybox/sky_test.vmat", vmap);
            Assert.Contains("light_environment", vmap);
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
            string A(string rel) => P("Assets/" + rel);
            Assert.True(File.Exists(A(fb.VmatPath)));
            string standInColor = fb.Textures.First(t => t.EndsWith("_color.png", StringComparison.OrdinalIgnoreCase));
            Assert.True(File.Exists(A(standInColor)));
            Assert.Contains("TextureColor \"" + standInColor + "\"", File.ReadAllText(A(fb.VmatPath)));
            // Auto polish does not build a normal map for a generated stand-in: it is a placeholder pattern, not art.
            Assert.False(fb.DerivedNormal);
            Assert.DoesNotContain(fb.Textures, t => t.EndsWith("_normal.png", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("TextureNormal \"materials/", File.ReadAllText(A(fb.VmatPath)));
            Assert.Contains(fb.Warnings, w => w.Contains("stand-in", StringComparison.OrdinalIgnoreCase));
            // The exported map must reference the generated VMAT, not the source path that does not exist.
            string vmapText = Encoding.UTF8.GetString(File.ReadAllBytes(result.VmapPath));
            Assert.Contains(fb.VmatPath, vmapText);
            Assert.DoesNotContain("materials/missing/thing.vmat", vmapText);
            // The generic fallback assets are still written for unexpected conversion failures.
            Assert.True(File.Exists(A("materials/sboxforge/fallback.vmat")));
            Assert.True(File.Exists(A("materials/sboxforge/fallback_color.png")));
            Assert.Contains("models/does/not/exist.mdl", result.MissingModels);
            Assert.Equal("", prop.AssetPath); // export resolves the model while writing the vmap; the document is unchanged
            Assert.True(File.Exists(A("models/sboxforge/missing_model.vmdl")));
            Assert.True(File.Exists(A("models/sboxforge/missing_model.obj")));
            Assert.Contains("prop_dynamic", vmapText);
            Assert.Contains("models/sboxforge/missing_model.vmdl", vmapText);
            Assert.Contains(result.Warnings, w => w.Contains("was not found", StringComparison.OrdinalIgnoreCase));

            // Empty output directory is a clean error, not an exception.
            var bad = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = "" });
            Assert.False(bad.Succeeded);
            Assert.Contains(bad.Errors, e => e.Contains("output directory", StringComparison.OrdinalIgnoreCase));
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    [Fact]
    public void ObjAndVmdlExporters_ProduceModelDocSources()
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

        var obj = ObjModelExporter.Export(model, id =>
        {
            Assert.Equal("test/mat", id);
            return "materials/test/mat.vmat";
        }, "tri_materials.mtl");
        Assert.Equal(1, obj.TriangleCount);
        Assert.Equal(new[] { "mat_0" }, obj.Slots);
        Assert.Equal(new[] { "materials/test/mat.vmat" }, obj.Materials);
        Assert.Contains("mtllib tri_materials.mtl", obj.ObjText);
        Assert.Contains("o mat_0", obj.ObjText);
        Assert.Contains("usemtl mat_0", obj.ObjText);
        Assert.Contains("newmtl mat_0", obj.MtlText);
        // Source clockwise triangles become counter-clockwise OBJ faces: corners 1 and 2 swap places.
        // Source (x, y, z) is written as (y, z, x) because s&box's OBJ importer maps OBJ (x, y, z) to engine (z, x, y).
        Assert.Contains("v 0 0 0\nv 50 0 0\nv 0 0 100\n", obj.ObjText.Replace("\r\n", "\n"));
        Assert.Contains("f 1/1/1 2/2/2 3/3/3", obj.ObjText);
        Assert.Contains("v 0 0 100", obj.ObjText);
        Assert.Contains("vt 1 1", obj.ObjText);
        Assert.Contains("vn 0 1 0", obj.ObjText);

        var placeholder = ObjModelExporter.CreatePlaceholder(_ => "materials/sboxforge/fallback.vmat", "box_materials.mtl");
        Assert.Equal(12, placeholder.TriangleCount); // 6 quads -> 12 triangles
        Assert.Contains("materials/sboxforge/fallback.vmat", placeholder.Materials);
        Assert.Contains("mtllib box_materials.mtl", placeholder.ObjText);
        Assert.Contains("newmtl mat_0", placeholder.MtlText);

        string vmdl = ObjModelExporter.WriteVmdl(obj, "test/tri", "models/test/tri.obj");
        Assert.Contains("format:modeldoc30", vmdl);
        Assert.Contains("_class = \"RootNode\"", vmdl);
        Assert.Contains("_class = \"DefaultMaterialGroup\"", vmdl);
        Assert.Contains("{ from = \"mat_0\" to = \"materials/test/mat.vmat\" }", vmdl);
        Assert.Contains("_class = \"RenderMeshFile\" name = \"tri\" filename = \"models/test/tri.obj\"", vmdl);
        Assert.Contains("_class = \"PhysicsHullFromRender\"", vmdl);
        Assert.Contains("_class = \"PhysicsBodyMarkup\"", vmdl);
        Assert.DoesNotContain(".glb", vmdl);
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
        Assert.Contains("shader \"shaders/standard.shader_c\"", unlitResult.Text);
        Assert.Contains("F_UNLIT 1", unlitResult.Text);
        Assert.Contains("// Generated by SboxForge from signs/neon (UnlitGeneric)", unlitResult.Text);
        Assert.DoesNotContain("shaders/complex.shader", unlitResult.Text);

        var alphaTest = new VmtMaterial { ShaderName = "LightmappedGeneric" };
        alphaTest.KeyValues["$alphatest"] = "1";
        alphaTest.KeyValues["$nocull"] = "1";
        var atResult = VmatTranspiler.Transpile(alphaTest, "foliage/leaf", (_, _) => "materials/foliage/leaf_color.png");
        Assert.True(atResult.AlphaTest);
        Assert.False(atResult.Translucent);
        Assert.True(atResult.TwoSided);
        Assert.Contains("F_ALPHA_TEST 1", atResult.Text);
        Assert.Contains("F_RENDER_BACKFACES 1", atResult.Text);
        // s&box takes cut-out opacity from TextureTranslucency's alpha, not from TextureColor's.
        Assert.Contains("TextureTranslucency \"materials/foliage/leaf_color.png\"", atResult.Text);
        Assert.DoesNotContain("g_flAlphaTestReference", atResult.Text);
        Assert.DoesNotContain("F_UNLIT", atResult.Text);
        Assert.DoesNotContain("F_TRANSLUCENT", atResult.Text);

        var unlitCutout = new VmtMaterial { ShaderName = "UnlitGeneric" };
        unlitCutout.KeyValues["$alphatest"] = "1";
        unlitCutout.KeyValues["$alphatestreference"] = "0.3";
        var ucResult = VmatTranspiler.Transpile(unlitCutout, "foliage/leaves", (_, _) => "materials/foliage/leaves_color.png");
        Assert.Contains("F_ALPHA_TEST 1", ucResult.Text);
        Assert.Contains("TextureTranslucency \"materials/foliage/leaves_color.png\"", ucResult.Text);
        Assert.Contains("g_flAlphaTestReference \"0.300000\"", ucResult.Text);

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
        Assert.DoesNotContain("F_UNLIT", wvtResult.Text);
        Assert.DoesNotContain("g_flRoughnessScale \"", wvtResult.Text);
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
            // No measured vertex alpha means the map shows the base texture only: no invented gradient.
            var pngBytes = File.ReadAllBytes(Path.Combine(addonRoot, "materials", "terrain", "blend_color.png"));
            var blended = ConvertPng(pngBytes);
            var top = blended.Get(4, 0);
            var bottom = blended.Get(4, 7);
            Assert.True(top.R > 180 && top.B < 60, $"base texture only: {top.R},{top.B}");
            Assert.True(bottom.R > 180 && bottom.B < 60, $"no top-to-bottom fade: {bottom.R},{bottom.B}");

            // A measured blend share mixes the second texture in as organic patches next to the first one.
            File.WriteAllText(Path.Combine(src, "materials", "terrain", "blend_mix.vmt"), "WorldVertexTransition\n{\n\t\"$basetexture\" \"terrain/a\"\n\t\"$basetexture2\" \"terrain/b\"\n}\n");
            var mixOptions = new MaterialConvertOptions { AddonRoot = addonRoot };
            mixOptions.WvtBlendWeights["terrain/blend_mix"] = 0.5f;
            var mix = new MaterialConverter(vfs, mixOptions).Convert("terrain/blend_mix");
            Assert.True(mix.Converted);
            var mixed = ConvertPng(File.ReadAllBytes(Path.Combine(addonRoot, "materials", "terrain", "blend_mix_color.png")));
            int reds = 0, blues = 0;
            for (int y = 0; y < mixed.Height; y++)
            for (int x = 0; x < mixed.Width; x++)
            {
                var c = mixed.Get(x, y);
                if (c.R > c.B) reds++; else blues++;
            }
            Assert.True(reds > 0, $"base texture must stay visible: reds={reds}");
            Assert.True(blues > 0, $"second texture must be mixed in: blues={blues}");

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
    public void MaterialConverter_BlendImages_MixesWithASeamlessMaskNotAGradient()
    {
        var a = RgbaImage.Solid(64, 64, 200, 30, 30);
        var b = RgbaImage.Solid(64, 64, 30, 30, 200);
        // Weight 0 and 1 keep one texture untouched.
        Assert.Equal(30, MaterialConverter.BlendImages(a, b, 0f, "terrain/x").Get(5, 5).B);
        Assert.Equal(30, MaterialConverter.BlendImages(a, b, 1f, "terrain/x").Get(5, 5).R);

        var mix = MaterialConverter.BlendImages(a, b, 0.5f, "terrain/x");
        Assert.Equal(64, mix.Width);
        Assert.Equal(64, mix.Height);
        int blended = 0;
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++) if (mix.Get(x, y).B > mix.Get(x, y).R) blended++;
        Assert.InRange(blended / (64.0 * 64.0), 0.25, 0.75);

        // No top-to-bottom fade: the top rows and the bottom rows hold about the same share of each texture.
        int topBlended = 0, bottomBlended = 0;
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 64; x++)
        {
            if (mix.Get(x, y).B > mix.Get(x, y).R) topBlended++;
            if (mix.Get(x, 63 - y).B > mix.Get(x, 63 - y).R) bottomBlended++;
        }
        Assert.True(System.Math.Abs(topBlended - bottomBlended) < 80, $"top={topBlended} bottom={bottomBlended}");

        // The mask repeats, so opposite edges continue each other like neighbouring columns inside the picture.
        int interiorGap = 0, seamGap = 0;
        for (int y = 0; y < 64; y++)
        {
            interiorGap += System.Math.Abs(mix.Get(0, y).R - mix.Get(1, y).R);
            seamGap += System.Math.Abs(mix.Get(0, y).R - mix.Get(63, y).R);
        }
        Assert.True(seamGap <= 2 * interiorGap + 64, $"seam={seamGap} interior={interiorGap}");

        // Different materials get different patterns.
        var other = MaterialConverter.BlendImages(a, b, 0.5f, "terrain/y");
        int differing = 0;
        for (int y = 0; y < 64; y++)
        for (int x = 0; x < 64; x++) if (other.Get(x, y).R != mix.Get(x, y).R) differing++;
        Assert.True(differing > 0, "the mask depends on the material name");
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
            // The refract normal is the same flat UV88 picture as the canal normal, so it shares that one PNG.
            Assert.Contains("materials/water/canal_normal.png", glass.Textures);
            Assert.False(File.Exists(Path.Combine(addonRoot, "materials", "water", "glass_normal.png")));

            var monitor = converter.Convert("water/monitor");
            Assert.True(monitor.Generated);
            Assert.Empty(monitor.Warnings);
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void AutoPolish_SmoothsShallowCreasesAndKeepsHardEdges()
    {
        // Face A is a flat floor quad; face B is hinged along its top edge and tilted 30 degrees, so the two
        // face normals differ by 30 degrees (a shallow crease that auto polish should blend).
        var positions = new List<Vector3>
        {
            new(-1, -1, 0), new(1, -1, 0), new(1, 0, 0), new(-1, 0, 0),
            new(-1, 0.8660254f, -0.5f), new(1, 0.8660254f, -0.5f),
        };
        var faces = new[] { new[] { 0, 1, 2, 3 }, new[] { 5, 4, 3, 2 } };
        var smoothed = VmapWriter.ComputeSmoothedNormals(positions, faces);
        Vector3 expectedBlend = Vector3.Normalize(new Vector3(0, 0, 1) + new Vector3(0, 0.5f, 0.8660254f));
        Assert.True(Vector3.Distance(Vector3.UnitZ, smoothed[0][0]) < 1e-4f, "a corner that is not on the crease keeps the flat normal");
        Assert.True(Vector3.Distance(expectedBlend, smoothed[0][2]) < 1e-3f, "the hinge corner blends both face normals");
        Assert.True(Vector3.Distance(expectedBlend, smoothed[1][3]) < 1e-3f);
        Assert.True(Vector3.Distance(new Vector3(0, 0.5f, 0.8660254f), smoothed[1][0]) < 1e-3f, "a far corner keeps its own face normal");

        // A vertical wall meets the floor at 90 degrees: sharper than the 60 degree limit, so both stay hard.
        var boxPositions = new List<Vector3>
        {
            new(-1, -1, 0), new(1, -1, 0), new(1, 0, 0), new(-1, 0, 0), new(-1, 0, 1), new(1, 0, 1),
        };
        var hard = VmapWriter.ComputeSmoothedNormals(boxPositions, faces);
        Assert.True(Vector3.Distance(Vector3.UnitZ, hard[0][2]) < 1e-4f, "the floor keeps its normal at a box corner");
        Assert.True(Vector3.Distance(new Vector3(0, -1, 0), hard[1][3]) < 1e-4f, "the wall keeps its normal at a box corner");
        Assert.True(Vector3.Distance(new Vector3(0, -1, 0), hard[1][0]) < 1e-4f);
    }

    [Fact]
    public void AutoPolish_DerivesNormalMapFromColourTextureAndSkipsUnlit()
    {
        string dir = TestEnv.NewTempDir("autopolish");
        try
        {
            using var vfs = new VirtualFileSystem();
            string src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "materials", "test"));
            File.WriteAllText(Path.Combine(src, "materials", "test", "plain.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n");
            // Left half dark, right half bright: the luminance step must tilt the derived normals sideways.
            File.WriteAllBytes(Path.Combine(src, "materials", "test", "plain.vtf"), SyntheticBspBuilder.CreateRgba8888Vtf(16, 16, (x, _) =>
            {
                byte v = x < 8 ? (byte)30 : (byte)220;
                return (v, v, v, (byte)255);
            }));
            File.WriteAllText(Path.Combine(src, "materials", "test", "glow.vmt"), "\"UnlitGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "cutout.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n\t\"$alphatest\" \"1\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "glass.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n\t\"$translucent\" \"1\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "decal.vmt"), "\"DecalModulate\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "mirror_glass.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "fence_nocull.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n\t\"$nocull\" \"1\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "solidalpha.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n\t\"$alpha\" \"1\"\n}\n");
            File.WriteAllText(Path.Combine(src, "materials", "test", "plain2.vmt"), "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n");
            vfs.AddLooseDirectory(src, "Test Source");

            string addonRoot = Path.Combine(dir, "addon");
            Directory.CreateDirectory(addonRoot);
            var polished = new MaterialConverter(vfs, new MaterialConvertOptions { AddonRoot = addonRoot, AutoPolish = true });
            var plain = polished.Convert("test/plain");
            Assert.True(plain.Converted);
            Assert.True(plain.DerivedNormal);
            Assert.Contains("materials/test/plain_normal.png", plain.Textures);
            Assert.True(File.Exists(Path.Combine(addonRoot, "materials", "test", "plain_normal.png")));
            string vmat = File.ReadAllText(Path.Combine(addonRoot, "materials", "test", "plain.vmat"));
            Assert.Contains("TextureNormal \"materials/test/plain_normal.png\"", vmat);
            var normal = ConvertPng(File.ReadAllBytes(Path.Combine(addonRoot, "materials", "test", "plain_normal.png")));
            Assert.Equal(16, normal.Width);
            var step = normal.Get(8, 8);
            Assert.True(step.R < 120 || step.R > 136, $"the luminance step should tilt the normal sideways: R={step.R}");
            Assert.InRange(step.B, 200, 255);
            Assert.InRange(normal.Get(4, 4).R, 120, 136); // flat area stays close to straight up

            // Unlit materials never shade normals, so auto polish does not derive a normal map for them.
            var glow = polished.Convert("test/glow");
            Assert.False(glow.DerivedNormal);
            Assert.DoesNotContain(glow.Textures, t => t.EndsWith("_normal.png", StringComparison.OrdinalIgnoreCase));
            // The unlit shader keeps its constant TextureNormal, but no normal-map texture path is written.
            Assert.DoesNotContain("TextureNormal \"materials/", File.ReadAllText(Path.Combine(addonRoot, "materials", "test", "glow.vmat")));

            // Cut-out, translucent, decal, glass and two-sided materials keep their plain colour texture: relief on them looks wrong.
            foreach (string skipped in new[] { "test/cutout", "test/glass", "test/decal", "test/mirror_glass", "test/fence_nocull" })
            {
                var mat = polished.Convert(skipped);
                Assert.False(mat.DerivedNormal, skipped + " should not get a derived normal map");
                Assert.DoesNotContain(mat.Textures, t => t.EndsWith("_normal.png", StringComparison.OrdinalIgnoreCase));
            }
            // "$alpha" only sets opacity on a solid surface; it is not a cut-out flag, so this one still gets relief.
            Assert.True(polished.Convert("test/solidalpha").DerivedNormal);
            // A second material with the same picture shares the one PNG instead of writing a copy.
            var plain2 = polished.Convert("test/plain2");
            Assert.True(plain2.DerivedNormal);
            Assert.Contains("materials/test/plain_color.png", plain2.Textures);
            Assert.Contains("materials/test/plain_normal.png", plain2.Textures);
            Assert.False(File.Exists(Path.Combine(addonRoot, "materials", "test", "plain2_color.png")));
            Assert.False(File.Exists(Path.Combine(addonRoot, "materials", "test", "plain2_normal.png")));
            Assert.Contains("TextureColor \"materials/test/plain_color.png\"", File.ReadAllText(Path.Combine(addonRoot, "materials", "test", "plain2.vmat")));

            // With auto polish off, the material stays exactly as before: colour only.
            string plainRoot = Path.Combine(dir, "plainaddon");
            Directory.CreateDirectory(plainRoot);
            var off = new MaterialConverter(vfs, new MaterialConvertOptions { AddonRoot = plainRoot, AutoPolish = false }).Convert("test/plain");
            Assert.False(off.DerivedNormal);
            Assert.False(File.Exists(Path.Combine(plainRoot, "materials", "test", "plain_normal.png")));
            Assert.DoesNotContain("TextureNormal", File.ReadAllText(Path.Combine(plainRoot, "materials", "test", "plain.vmat")));
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void Export_ResolvesModelMaterialNextToItsModel()
    {
        string dir = TestEnv.NewTempDir("model_material");
        try
        {
            using var vfs = new VirtualFileSystem();
            string src = Path.Combine(dir, "src");
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "props_equipment"));
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "other"));
            string vmt = "\"VertexLitGeneric\"\n{\n\t\"$basetexture\" \"test/plain\"\n}\n";
            File.WriteAllText(Path.Combine(src, "materials", "models", "props_equipment", "gas_pump.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "other", "gas_pump.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "props_equipment", "sign.vmt"), vmt);
            // Short names whose VMT lives under another game folder (gazebo, light_orange, plaster).
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "cs_havana"));
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "props_misc"));
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "cs_italy"));
            Directory.CreateDirectory(Path.Combine(src, "materials", "models", "highrise"));
            File.WriteAllText(Path.Combine(src, "materials", "models", "cs_havana", "gazebo.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "props_misc", "gazebo.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "cs_italy", "light_orange.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "highrise", "light_orange.vmt"), vmt);
            File.WriteAllText(Path.Combine(src, "materials", "models", "cs_italy", "plaster.vmt"), vmt);
            vfs.AddLooseDirectory(src, "Test Source");

            // A short name in the MDL resolves to the VMT beside the model, not to a same-named one elsewhere.
            Assert.Equal("models/props_equipment/gas_pump", SboxExporter.ResolveModelMaterialId(vfs, "models/props_equipment/gas_pump.mdl", "gas_pump"));
            Assert.Equal("models/props_equipment/sign", SboxExporter.ResolveModelMaterialId(vfs, "models\\props_equipment\\gas_pump.mdl", "sign.vmt"));

            // Short names whose VMT lives under another game folder resolve by the folders they share with the model
            // (gazebo.mdl under props/cs_havana uses models/cs_havana/gazebo.vmt, not the props_misc one).
            Assert.Equal("models/cs_havana/gazebo", SboxExporter.ResolveModelMaterialId(vfs, "models/props/cs_havana/gazebo.mdl", "gazebo"));
            Assert.Equal("models/cs_italy/light_orange", SboxExporter.ResolveModelMaterialId(vfs, "models/props/cs_italy/it_lantern1.mdl", "light_orange"));
            Assert.Equal("models/cs_italy/plaster", SboxExporter.ResolveModelMaterialId(vfs, "models/props/cs_italy/it_wndx1.mdl", "plaster"));
            // A material name that exists nowhere stays unchanged; the model name is not used as a guess.
            Assert.Equal("unknown_texture", SboxExporter.ResolveModelMaterialId(vfs, "models/props/cs_italy/it_wndx1.mdl", "unknown_texture"));
            // Names that already resolve, or that have no VMT anywhere, stay unchanged.
            Assert.Equal("models/props_equipment/sign", SboxExporter.ResolveModelMaterialId(vfs, "models/props_equipment/gas_pump.mdl", "materials/models/props_equipment/sign.vmt"));
            Assert.Equal("missing_thing", SboxExporter.ResolveModelMaterialId(vfs, "models/props_equipment/gas_pump.mdl", "missing_thing"));
            // A model at the root of models/ has no folder to look in.
            Assert.Equal("gas_pump", SboxExporter.ResolveModelMaterialId(vfs, "models/root_model.mdl", "gas_pump"));
            Assert.Equal("", SboxExporter.ResolveModelMaterialId(vfs, "models/props_equipment/gas_pump.mdl", ""));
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

    [Fact]
    public void Export_DoesNotChangeDocument_AndSecondExportWritesSamePropsAndModels()
    {
        string outDir = TestEnv.NewTempDir("export_twice");
        try
        {
            var doc = new MapDocument { Name = "Repeat Map", MapName = "repeat_map" };
            var wall = MeshPrimitives.Box(64, 64, 64, "materials/missing/wall.vmat");
            doc.AddObject(new MapObject { Name = "box", Kind = MapObjectKind.Brush, Mesh = wall, SourceMaterial = "missing/wall" });
            var propEntity = new MapEntity { ClassName = "prop_dynamic", Layer = "Point Entities" };
            propEntity.Set("model", "models/props_c17/oildrum001.mdl");
            propEntity.Set("origin", "32 64 8");
            doc.AddEntity(propEntity);
            var staticProp = new MapObject { Name = "static", Kind = MapObjectKind.StaticProp, SourceMaterial = "models/props_c17/oildrum002.mdl", Layer = "Static Props" };
            staticProp.Tags["model"] = "models/props_c17/oildrum002.mdl";
            doc.AddObject(staticProp);
            using var vfs = new VirtualFileSystem();
            var exporter = new SboxExporter();

            var first = exporter.Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "repeat_one" });
            var second = exporter.Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "repeat_two" });
            Assert.True(first.Succeeded, string.Join("; ", first.Errors));
            Assert.True(second.Succeeded, string.Join("; ", second.Errors));

            // The document still holds the Source references: keys, asset paths and mesh materials are unchanged.
            Assert.Equal("models/props_c17/oildrum001.mdl", propEntity.Get("model"));
            Assert.Single(propEntity.KeyValues, kv => kv.Key.Equals("model", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("", staticProp.AssetPath);
            Assert.Equal(new[] { "materials/missing/wall.vmat" }, wall.Materials);

            foreach (var export in new[] { first, second })
            {
                string vmap = Encoding.UTF8.GetString(File.ReadAllBytes(export.VmapPath));
                Assert.Contains("prop_dynamic", vmap);
                Assert.Contains("models/sboxforge/missing_model.vmdl", vmap);
                Assert.DoesNotContain("materials/missing/wall.vmat", vmap);
                Assert.Contains("materials/sboxforge/generated/", vmap);
                Assert.Contains("Assets/models/sboxforge/missing_model.vmdl", export.Files);
                Assert.Contains("models/props_c17/oildrum001.mdl", export.MissingModels);
                Assert.Contains("models/props_c17/oildrum002.mdl", export.MissingModels);
                string root = export.AddonRoot;
                Assert.True(File.Exists(Path.Combine(root, "Assets", "models", "sboxforge", "missing_model.vmdl")));
                Assert.True(File.Exists(Path.Combine(root, "Assets", "models", "sboxforge", "missing_model.obj")));
            }
        }
        finally { TestEnv.TryDelete(outDir); }
    }

    [Fact]
    public void Export_ReportsUnmappedEntitiesAndInvisibleBrushEntities()
    {
        string outDir = TestEnv.NewTempDir("export_report_drops");
        try
        {
            var doc = new MapDocument { Name = "Drops", MapName = "drops" };
            doc.AddEntity(new MapEntity { ClassName = "worldspawn", Layer = "Point Entities" });
            doc.AddEntity(new MapEntity { ClassName = "env_sprite", Layer = "Point Entities" });
            doc.AddEntity(new MapEntity { ClassName = "env_sprite", Layer = "Point Entities" });
            doc.AddEntity(new MapEntity { ClassName = "ambient_generic", Layer = "Point Entities" });
            var button = new MapEntity { ClassName = "func_button", Layer = "Brush Entities" };
            button.Tags["brush_geometry"] = "invisible"; // all-nodraw helper solid, as the importer marks it
            doc.AddEntity(button);
            using var vfs = new VirtualFileSystem();

            var export = new SboxExporter().Export(doc, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "drops" });
            Assert.True(export.Succeeded, string.Join("; ", export.Errors));
            Assert.Contains(export.Warnings, w => w.Contains("have no s&box equivalent") && w.Contains("env_sprite (2)") && w.Contains("ambient_generic (1)"));
            Assert.Contains(export.Warnings, w => w.Contains("no visible geometry") && w.Contains("func_button (1)"));
            string vmap = Encoding.UTF8.GetString(File.ReadAllBytes(export.VmapPath));
            Assert.DoesNotContain("env_sprite", vmap);
            Assert.DoesNotContain("ambient_generic", vmap);
            Assert.DoesNotContain("func_button", vmap);
            // The export report lists the same warnings, so nothing is dropped without a trace.
            using var rep = JsonDocument.Parse(File.ReadAllText(export.ReportPath));
            var warnings = rep.RootElement.GetProperty("warnings").EnumerateArray().Select(e => e.GetString() ?? "").ToList();
            Assert.Contains(warnings, w => w.Contains("env_sprite (2)"));
            Assert.Contains(warnings, w => w.Contains("func_button (1)"));
        }
        finally { TestEnv.TryDelete(outDir); }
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
