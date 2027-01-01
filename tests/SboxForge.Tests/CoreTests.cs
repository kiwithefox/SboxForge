using System.Numerics;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.Core.Spatial;
using SboxForge.Core.Undo;

namespace SboxForge.Tests;

public class CoreTests
{
    private static MeshPolygon Quad(params DVector3[] pts)
    {
        var corners = pts.Select(p => new MeshCorner(p, new Vector2((float)p.X / 64f, (float)p.Y / 64f))).ToList();
        return new MeshPolygon(corners, "materials/test/quad.vmat");
    }

    private static int TopFace(HalfEdgeMesh mesh) =>
        Enumerable.Range(0, mesh.FaceCount).First(f => mesh.GetFaceNormal(f).Z > 0.9);

    [Fact]
    public void BoxPrimitive_HasClosedTopologyAndRenderTriangles()
    {
        var box = MeshPrimitives.Box(128, 64, 32, "materials/test/box.vmat");
        Assert.Equal(6, box.FaceCount);
        Assert.Equal(8, box.VertexCount);
        Assert.Equal(12, box.EdgeCount);
        Assert.Equal(24, box.HalfEdges.Count);
        Assert.Empty(box.ValidateTopology());
        Assert.Equal(0, box.Bounds.Min.Z, 3);
        Assert.Equal(32, box.Bounds.Max.Z, 3);
        var tris = box.GetRenderTriangles();
        Assert.Equal(12, tris.Count);
        Assert.All(tris, t => Assert.Equal("materials/test/box.vmat", box.Materials[t.Material]));
        Assert.Equal(8192, box.GetFaceArea(TopFace(box)), 1);
    }

    [Fact]
    public void PrimitiveGenerators_ProduceNonEmptyGeometry()
    {
        var meshes = new[]
        {
            MeshPrimitives.Wedge(64, 64, 32), MeshPrimitives.Cylinder(12, 24, 64), MeshPrimitives.Arch(48, 8, 64),
            MeshPrimitives.Stairs(6, 16, 12, 96), MeshPrimitives.Sphere(32, 16, 10), MeshPrimitives.Torus(40, 10, 20, 10),
        };
        foreach (var m in meshes)
        {
            Assert.False(m.IsEmpty, m.Name);
            Assert.True(m.VertexCount >= 4, m.Name);
            Assert.NotEmpty(m.GetRenderTriangles());
            Assert.True(m.Bounds.IsValid, m.Name);
        }
        Assert.True(MeshPrimitives.Sphere(32, 24, 12).GetFaceArea(0) > 0);
        Assert.True(MeshPrimitives.Cylinder(16, 16, 48).Bounds.Max.Z >= 47.9);
    }

    [Fact]
    public void ExtrudeInsetBevel_KeepValidTopology()
    {
        var extrudeBox = MeshPrimitives.Box(64, 64, 64);
        var created = extrudeBox.ExtrudeFaces(new[] { TopFace(extrudeBox) }, 16);
        Assert.NotEmpty(created);
        Assert.True(extrudeBox.FaceCount > 6);
        Assert.Equal(80, extrudeBox.Bounds.Max.Z, 2);
        Assert.Empty(extrudeBox.ValidateTopology());

        var insetBox = MeshPrimitives.Box(64, 64, 64);
        int insetTop = TopFace(insetBox);
        var insetFaces = insetBox.InsetFaces(new[] { insetTop }, 8);
        Assert.NotEmpty(insetFaces);
        Assert.True(insetBox.FaceCount >= 10);
        Assert.Empty(insetBox.ValidateTopology());

        var bevelBox = MeshPrimitives.Box(64, 64, 64);
        var bevelFaces = bevelBox.BevelEdges(new[] { bevelBox.Edges[0].Id }, 2, 1);
        Assert.NotEmpty(bevelFaces);
        Assert.True(bevelBox.FaceCount > 6);
        Assert.Empty(bevelBox.ValidateTopology());
    }

    [Fact]
    public void SplitSliceAndDissolve_WorkOnCoplanarQuads()
    {
        var box = MeshPrimitives.Box(64, 64, 64);
        var split = box.SplitByPlane(new DPlane(new DVector3(0, 0, 1), 32), fillCaps: true, capMaterial: "materials/test/cap.vmat");
        Assert.False(split.Front.IsEmpty);
        Assert.False(split.Back.IsEmpty);
        Assert.True(split.Front.Bounds.Min.Z >= 31.99);
        Assert.True(split.Back.Bounds.Max.Z <= 32.01);
        Assert.Empty(split.Front.ValidateTopology());
        Assert.Empty(split.Back.ValidateTopology());

        var half = MeshPrimitives.Box(64, 64, 64).SlicePlane(new DPlane(new DVector3(0, 0, 1), 32), keepFront: true, keepBack: false, fillCaps: true);
        Assert.False(half.IsEmpty);
        Assert.True(half.Bounds.Min.Z >= 31.99);
        Assert.True(half.Bounds.Max.Z <= 64.01);
        Assert.Empty(half.ValidateTopology());

        var twoQuads = HalfEdgeMesh.FromPolygons("quads", new[]
        {
            Quad(new DVector3(0, 0, 0), new DVector3(32, 0, 0), new DVector3(32, 32, 0), new DVector3(0, 32, 0)),
            Quad(new DVector3(32, 0, 0), new DVector3(64, 0, 0), new DVector3(64, 32, 0), new DVector3(32, 32, 0)),
        }, 1e-6);
        Assert.Equal(2, twoQuads.FaceCount);
        Assert.Empty(twoQuads.ValidateTopology());
        int merged = twoQuads.DissolveCoplanarFaces(0.5, 0.05);
        Assert.Equal(1, twoQuads.FaceCount);
        Assert.True(merged >= 1);
        Assert.Empty(twoQuads.ValidateTopology());
    }

    [Fact]
    public void LoopCutAndFlipNormals_PreserveMeshIntegrity()
    {
        var box = MeshPrimitives.Box(64, 64, 64);
        int before = box.FaceCount;
        int added = box.AddLoopCut(new DPlane(new DVector3(1, 0, 0), 0));
        Assert.True(box.FaceCount > before, $"loop cut added faces: {added}");
        Assert.NotEmpty(added >= 0 ? new[] { 1 } : Array.Empty<int>());
        var flipped = MeshPrimitives.Box(16, 16, 16);
        flipped.FlipNormals();
        Assert.True(flipped.GetFaceArea(0) > 0);
    }

    [Fact]
    public void UvTools_ProjectFitJustifyAndDtoRoundtrip()
    {
        var box = MeshPrimitives.Box(128, 128, 64);
        var faces = Enumerable.Range(0, box.FaceCount).ToArray();
        box.ProjectUV(faces, UvProjectionMode.Box, 64, 64);
        Assert.All(box.HalfEdges, h => Assert.True(float.IsFinite(h.Uv.X) && float.IsFinite(h.Uv.Y)));
        box.FitUV(faces);
        float minU = box.HalfEdges.Min(h => h.Uv.X), maxU = box.HalfEdges.Max(h => h.Uv.X);
        float minV = box.HalfEdges.Min(h => h.Uv.Y), maxV = box.HalfEdges.Max(h => h.Uv.Y);
        Assert.InRange(minU, -0.001f, 1.001f);
        Assert.InRange(maxU, -0.001f, 1.001f);
        Assert.InRange(minV, -0.001f, 1.001f);
        Assert.InRange(maxV, -0.001f, 1.001f);
        box.JustifyUV(faces, UvJustifyMode.Center);
        box.SetFaceMaterial(faces, "materials/test/override.vmat");
        box.SetSmoothAll(true);
        Assert.All(box.Faces, f => Assert.Equal(1, f.SmoothingGroup));

        var dto = box.ToDto();
        var round = HalfEdgeMesh.FromDto(dto);
        Assert.Equal(box.FaceCount, round.FaceCount);
        Assert.Equal(box.VertexCount, round.VertexCount);
        Assert.Contains("materials/test/override.vmat", round.Materials);
        Assert.All(round.HalfEdges, h => Assert.True(float.IsFinite(h.Uv.X) && float.IsFinite(h.Uv.Y)));
    }

    [Fact]
    public void CsgOperations_ProduceExpectedBounds()
    {
        var a = MeshPrimitives.CreateBoxFromBounds(new DBounds(new DVector3(0, 0, 0), new DVector3(64, 64, 64)));
        var b = MeshPrimitives.CreateBoxFromBounds(new DBounds(new DVector3(32, 0, 0), new DVector3(96, 64, 64)));

        var union = CsgSolver.Union(a, b);
        Assert.False(union.IsEmpty);
        Assert.True(union.GetRenderTriangles().Count > 12);
        Assert.InRange(union.Bounds.Min.X, -0.01, 0.01);
        Assert.InRange(union.Bounds.Max.X, 95.99, 96.01);

        var subtract = CsgSolver.Subtract(a, b);
        Assert.False(subtract.IsEmpty);
        Assert.InRange(subtract.Bounds.Max.X, 31.99, 32.01);
        Assert.True(subtract.GetRenderTriangles().Count >= 12);

        var intersect = CsgSolver.Intersect(a, b);
        Assert.False(intersect.IsEmpty);
        Assert.InRange(intersect.Bounds.Min.X, 31.99, 32.01);
        Assert.InRange(intersect.Bounds.Max.X, 63.99, 64.01);
    }

    [Fact]
    public void Bvh_RaycastsAgainstBoxPrimitive()
    {
        var box = MeshPrimitives.CreateBoxFromBounds(new DBounds(new DVector3(-32, -32, 0), new DVector3(32, 32, 64)));
        var bvh = new Bvh();
        bvh.BuildFromMeshes(new[] { (7, box, Transform3D.Identity) });
        Assert.True(bvh.IsBuilt);
        var hit = bvh.Raycast(new DVector3(0, 0, 200), new DVector3(0, 0, -1));
        Assert.NotNull(hit);
        Assert.Equal(7, hit!.Value.ObjectId);
        Assert.InRange(hit.Value.Distance, 135.99, 136.01);
        Assert.InRange(hit.Value.Point.Z, 63.99, 64.01);
        Assert.Null(bvh.Raycast(new DVector3(500, 0, 200), new DVector3(0, 0, -1)));
        Assert.Empty(bvh.QueryAabb(new DBounds(new DVector3(-10, -10, 10), new DVector3(10, 10, 20))));
        Assert.NotEmpty(bvh.QueryAabb(new DBounds(new DVector3(-40, -10, 10), new DVector3(10, 10, 20))));
    }

    [Fact]
    public void UndoRedoStack_AppliesAndRevertsCommands()
    {
        var stack = new UndoRedoStack();
        int value = 0;
        stack.Execute(new ActionCommand("inc", () => value++, () => value--));
        stack.Execute(new ActionCommand("add10", () => value += 10, () => value -= 10));
        Assert.Equal(11, value);
        Assert.True(stack.CanUndo);
        Assert.True(stack.Undo());
        Assert.Equal(1, value);
        Assert.True(stack.CanRedo);
        Assert.True(stack.Redo());
        Assert.Equal(11, value);
        int changed = 0;
        stack.Changed += () => changed++;
        stack.Undo();
        stack.Undo();
        Assert.Equal(0, value);
        Assert.False(stack.CanUndo);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Project_SaveLoadRoundtrip_PreservesObjectsEntitiesAndMesh()
    {
        var doc = new MapDocument { Name = "Roundtrip Map", MapName = "roundtrip_map" };
        doc.Settings.WorldScale = 0.5;
        doc.Bookmarks.Add(new CameraBookmark { Name = "Start", Position = new Vector3(1, 2, 3), Yaw = 45, Pitch = -10 });
        doc.SelectionSets.Add(new SelectionSet { Name = "Set A" });
        var entity = doc.AddEntity(new MapEntity { ClassName = "light", MappedClass = "PointLight" });
        entity.Add("origin", "10 20 30");
        entity.Add("_light", "255 255 255 200");
        entity.Connections.Add(new EntityConnection { Output = "OnTrigger", Target = "door1", Input = "Open", Delay = 0.5f });
        var box = MeshPrimitives.Box(64, 64, 64, "materials/test/box.vmat");
        doc.AddObject(new MapObject { Name = "box_1", Kind = MapObjectKind.WorldGeometry, EntityId = entity.Id, Mesh = box, Layer = "World Geometry", SourceBrushIndex = 4 });

        string json = SboxForgeProject.SaveToJson(doc);
        var loaded = SboxForgeProject.LoadFromJson(json);
        Assert.Equal(doc.Name, loaded.Name);
        Assert.Equal("roundtrip_map", loaded.MapName);
        Assert.Equal(0.5, loaded.Settings.WorldScale, 6);
        Assert.Single(loaded.Entities);
        Assert.Equal("light", loaded.Entities[0].ClassName);
        Assert.Equal("PointLight", loaded.Entities[0].MappedClass);
        Assert.Single(loaded.Entities[0].Connections);
        Assert.Single(loaded.Objects);
        Assert.Equal(box.FaceCount, loaded.Objects[0].Mesh.FaceCount);
        Assert.Equal(box.VertexCount, loaded.Objects[0].Mesh.VertexCount);
        Assert.Equal(entity.Id, loaded.Objects[0].EntityId);
        Assert.Equal(4, loaded.Objects[0].SourceBrushIndex);
        Assert.Single(loaded.Bookmarks);
        Assert.Equal("Start", loaded.Bookmarks[0].Name);
        Assert.Contains(loaded.Layers, l => l.Name == "World Geometry");
        Assert.True(loaded.WorldBounds.IsValid);
    }

    [Fact]
    public void SourceAngles_QuaternionRoundtrip_PreservesOrientation()
    {
        foreach (var angles in new[] { new SourceAngles(15, 40, -10), new SourceAngles(0, 270, -2), new SourceAngles(0, 90, 180), new SourceAngles(-5, 120, 80), new SourceAngles(0, 0, 9) })
        {
            var q = SourceAngles.ToQuaternion(angles);
            Assert.InRange(q.Length(), 0.999f, 1.001f);
            var back = SourceAngles.FromQuaternion(q);
            var q2 = SourceAngles.ToQuaternion(back);
            // Check forward and up: checking forward alone misses a flipped roll (a ceiling lamp turned upside down).
            Assert.InRange(Vector3.Distance(Vector3.Transform(Vector3.UnitX, q), Vector3.Transform(Vector3.UnitX, q2)), 0f, 0.001f);
            Assert.InRange(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, q), Vector3.Transform(Vector3.UnitZ, q2)), 0f, 0.001f);
        }
        // A pure roll of +9 degrees must come back as +9, not -9.
        var rolled = SourceAngles.FromQuaternion(SourceAngles.ToQuaternion(new SourceAngles(0, 0, 9)));
        Assert.InRange(rolled.Pitch, -0.01f, 0.01f);
        Assert.InRange(rolled.Yaw, -0.01f, 0.01f);
        Assert.InRange(rolled.Roll, 8.99f, 9.01f);
        var forward = Vector3.Transform(Vector3.UnitX, SourceAngles.ToQuaternion(new SourceAngles(0, 90, 0)));
        Assert.InRange(forward.Length(), 0.999f, 1.001f);
        Assert.True(System.Math.Abs(forward.Y) > 0.9f);
    }

    [Fact]
    public void EntityMappings_RemapLightsPrefixesKeysAndUnmappedClasses()
    {
        var db = EntityMappingDatabase.LoadDefault();
        Assert.NotNull(db);
        Assert.True(db.Entities.Count > 50);
        Assert.EndsWith("entity_mappings.json", db.SourcePath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

        var light = new MapEntity { ClassName = "light" };
        light.Add("origin", "0 0 64");
        light.Add("_light", "255 128 0 300");
        light.Add("_distance", "512");
        var result = db.Map(light);
        Assert.Equal("PointLight", result.TargetClass);
        Assert.True(result.Remapped);
        Assert.Equal("light", result.Category);
        Assert.Equal("255 128 0 300", light.Get("LightColor"));
        Assert.Equal("512", light.Get("Range"));
        Assert.True(light.Has("origin"));

        var env = new MapEntity { ClassName = "env_sprite" };
        env.Add("model", "sprites/glow.vmt");
        env.Add("scale", "2");
        var envResult = db.Map(env);
        Assert.Equal("Sprite", envResult.TargetClass);
        Assert.Equal("sprites/glow.vmt", env.Get("Sprite"));

        var custom = new MapEntity { ClassName = "my_custom_entity" };
        var unknown = db.Map(custom);
        Assert.False(unknown.HasRule);
        Assert.False(unknown.Remapped);
        Assert.Equal("my_custom_entity", unknown.TargetClass);

        var prefix = new MapEntity { ClassName = "func_my_wall" };
        var prefixResult = db.Map(prefix);
        Assert.True(prefixResult.HasRule);
        Assert.Equal("BrushEntity", prefixResult.TargetClass);

        var dropped = db.MapClassName("info_node");
        Assert.True(dropped.Dropped);
        Assert.Equal("NavNode", dropped.TargetClass);
    }
}
