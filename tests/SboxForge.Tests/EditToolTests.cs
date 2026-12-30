using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.Core.Undo;

namespace SboxForge.Tests;

public class EditToolTests
{
    // ------------------------------------------------------------------ Undo history

    [Fact]
    public void UndoStack_LabelsAndJumpTo_MoveThroughHistory()
    {
        var stack = new UndoRedoStack(10);
        int value = 0;
        void Push(string name, int next)
        {
            int previous = value;
            stack.Push(new ActionCommand(name, () => value = next, () => value = previous));
            value = next;
        }
        Push("One", 1);
        Push("Two", 2);
        Push("Three", 3);

        Assert.Equal(new[] { "One", "Two", "Three" }, stack.UndoLabels);
        Assert.Empty(stack.RedoLabels);
        Assert.Equal(3, stack.UndoCount);

        Assert.True(stack.Undo());
        Assert.True(stack.Undo());
        Assert.Equal(1, value);
        Assert.Equal(new[] { "One" }, stack.UndoLabels);
        Assert.Equal(new[] { "Two", "Three" }, stack.RedoLabels);

        Assert.True(stack.JumpTo(3));
        Assert.Equal(3, value);
        Assert.Equal(new[] { "One", "Two", "Three" }, stack.UndoLabels);
        Assert.Empty(stack.RedoLabels);

        Assert.True(stack.JumpTo(0));
        Assert.Equal(0, value);
        Assert.Empty(stack.UndoLabels);
        Assert.Equal(new[] { "One", "Two", "Three" }, stack.RedoLabels);

        Assert.False(stack.JumpTo(0));
        Assert.True(stack.JumpTo(2));
        Assert.Equal(2, value);
        Assert.Equal(new[] { "One", "Two" }, stack.UndoLabels);
        Assert.Equal(new[] { "Three" }, stack.RedoLabels);

        // Targets outside the range are clamped to the available steps.
        Assert.True(stack.JumpTo(99));
        Assert.Equal(3, value);
        Assert.Equal(3, stack.UndoCount);
        Assert.Equal(0, stack.RedoCount);
    }

    [Fact]
    public void UndoStack_JumpTo_ClampsNegativeTargets()
    {
        var stack = new UndoRedoStack(10);
        int value = 0;
        stack.Push(new ActionCommand("Edit", () => value = 7, () => value = 0));
        value = 7;
        Assert.True(stack.JumpTo(-5));
        Assert.Equal(0, value);
        Assert.Equal(0, stack.UndoCount);
        Assert.Equal(1, stack.RedoCount);
        Assert.Equal(new[] { "Edit" }, stack.RedoLabels);

        // A new push after jumping clears the redo branch, as with normal undo.
        stack.Push(new ActionCommand("Other", () => value = 9, () => value = 0));
        Assert.Empty(stack.RedoLabels);
        Assert.Equal(new[] { "Other" }, stack.UndoLabels);
    }

    // ------------------------------------------------------------------ Prefabs

    private static MapObject Box(string name, Vector3 position, float width = 32f, float depth = 32f, float height = 32f, MapObjectKind kind = MapObjectKind.Mesh) => new()
    {
        Name = name,
        Kind = kind,
        Mesh = MeshPrimitives.Box(width, depth, height, "materials/test/box.vmat"),
        Transform = new Transform3D(position, Quaternion.Identity, Vector3.One),
        Layer = "Mesh",
    };

    private static (MapDocument Doc, MapObject Crate, MapObject LinkedBox, MapEntity Entity) BuildPrefabSource()
    {
        var doc = new MapDocument { Name = "Source", MapName = "source" };
        var crate = Box("Crate", new Vector3(100, 0, 0), 32, 32, 32);
        doc.AddObject(crate);
        var entity = new MapEntity { ClassName = "prop_dynamic", MappedClass = "Prop", Layer = "Point Entities" };
        entity.Origin = new Vector3(120, 0, 10);
        entity.Set("targetname", "crate_entity");
        entity.Set("model", "models/props/crate.mdl");
        entity.Connections.Add(new EntityConnection { Output = "OnBreak", Target = "door_1", Input = "Open" });
        doc.AddEntity(entity);
        var linked = Box("LinkedBrush", new Vector3(100, 32, 0), 16, 16, 16, MapObjectKind.BrushEntity);
        linked.EntityId = entity.Id;
        doc.AddObject(linked);
        return (doc, crate, linked, entity);
    }

    [Fact]
    public void PrefabFile_Capture_RoundTripsAndStoresRelativePositions()
    {
        var (doc, crate, linked, entity) = BuildPrefabSource();

        var prefab = PrefabFile.Capture(doc, new[] { crate.Id, linked.Id }, entity.Id, "CratePrefab");

        Assert.Equal("CratePrefab", prefab.Name);
        Assert.Equal(2, prefab.Objects.Count);
        Assert.Single(prefab.Entities);
        // Combined bounds: X 84..116 (centre 100), Y -16..40 (centre 12), Z 0..32 (centre 16).
        var storedCrate = prefab.Objects.Single(o => o.SourceId == crate.Id);
        Assert.Equal(-12f, storedCrate.Position[1], 3);
        Assert.Equal(-16f, storedCrate.Position[2], 3);
        Assert.NotNull(storedCrate.Mesh);
        Assert.Equal(6, storedCrate.Mesh!.Polygons.Count);
        Assert.Equal(entity.Id, prefab.Objects.Single(o => o.SourceId == linked.Id).EntitySourceId);
        var storedEntity = prefab.Entities[0];
        Assert.True(storedEntity.HasOrigin);
        Assert.Equal(20f, storedEntity.Origin[0], 3);
        Assert.Equal(-12f, storedEntity.Origin[1], 3);
        Assert.Equal(-6f, storedEntity.Origin[2], 3);
        Assert.DoesNotContain(storedEntity.KeyValues, kv => kv.Key.Equals("origin", StringComparison.OrdinalIgnoreCase));

        var json = PrefabFile.ToJson(prefab);
        var loaded = PrefabFile.FromJson(json);
        Assert.Equal(prefab.Objects.Count, loaded.Objects.Count);
        Assert.Equal(prefab.Entities.Count, loaded.Entities.Count);
        Assert.Equal(storedCrate.Position, loaded.Objects.Single(o => o.SourceId == crate.Id).Position);
        Assert.Equal(6, loaded.Objects.Single(o => o.SourceId == crate.Id).Mesh!.Polygons.Count);
        Assert.Equal("crate_entity", loaded.Entities[0].KeyValues.Single(kv => kv.Key == "targetname").Value);
        Assert.Single(loaded.Entities[0].Connections);
    }

    [Fact]
    public void PrefabFile_Capture_RejectsEmptySelection()
    {
        var doc = new MapDocument();
        var ex = Assert.Throws<InvalidOperationException>(() => PrefabFile.Capture(doc, Array.Empty<Guid>(), null, "empty"));
        Assert.Contains("at least one", ex.Message);
    }

    [Fact]
    public void PrefabFile_Instantiate_CreatesFreshIdsUniqueNamesAndKeepsLinks()
    {
        var (doc, crate, linked, entity) = BuildPrefabSource();
        var prefab = PrefabFile.Capture(doc, new[] { crate.Id, linked.Id }, entity.Id, "CratePrefab");

        var target = new MapDocument { Name = "Target", MapName = "target" };
        target.AddObject(Box("Crate", new Vector3(-500, 0, 0)));
        var placement = PrefabFile.Instantiate(target, prefab, new Vector3(500, 200, 50));

        Assert.Equal(2, placement.ObjectIds.Count);
        Assert.Single(placement.EntityIds);
        Assert.Equal(3, target.Objects.Count);
        Assert.Single(target.Entities);

        var placedCrate = target.FindObject(placement.ObjectIds[0])!;
        var placedLinked = target.FindObject(placement.ObjectIds[1])!;
        Assert.Equal("Crate_2", placedCrate.Name);
        Assert.Equal("LinkedBrush", placedLinked.Name);
        Assert.Equal(new Vector3(500, 188, 34), placedCrate.Transform.Position);
        Assert.Equal(new Vector3(500, 32f + 188f, 34f), placedLinked.Transform.Position);

        Assert.NotEqual(crate.Id, placedCrate.Id);
        Assert.NotEqual(linked.Id, placedLinked.Id);
        Assert.DoesNotContain(placement.ObjectIds, id => id == crate.Id || id == linked.Id || id == entity.Id);
        Assert.Null(placedCrate.EntityId);
        Assert.Equal(placement.EntityIds[0], placedLinked.EntityId);

        var placedEntity = target.FindEntity(placement.EntityIds[0])!;
        Assert.NotEqual(entity.Id, placedEntity.Id);
        Assert.Equal(new Vector3(520, 188, 44), placedEntity.Origin);
        Assert.Equal("crate_entity", placedEntity.Get("targetname"));
        Assert.Single(placedEntity.Connections);

        // Instance keeps a valid editable mesh.
        Assert.False(placedCrate.Mesh.IsEmpty);
        Assert.Empty(placedCrate.Mesh.ValidateTopology());
    }

    [Fact]
    public void PrefabFile_Instantiate_RotatesAroundZAndAddsYawToEntityAngles()
    {
        // Two 16x16x16 boxes at Y +-16 and Z -8 put the combined bounds centre exactly on the origin.
        var doc = new MapDocument();
        var box = Box("Spinner", new Vector3(0, -16, -8), 16, 16, 16);
        var partner = Box("Partner", new Vector3(0, 16, -8), 16, 16, 16);
        doc.AddObject(box);
        doc.AddObject(partner);
        var entity = new MapEntity { ClassName = "info_target", Layer = "Point Entities" };
        entity.Origin = new Vector3(20, -20, 6);
        entity.Angles = new SourceAngles(0, 10, 0);
        doc.AddEntity(entity);
        var prefab = PrefabFile.Capture(doc, new[] { box.Id, partner.Id }, entity.Id, "Spin");
        Assert.Equal(20f, prefab.Entities[0].Origin[0], 3);
        Assert.Equal(-20f, prefab.Entities[0].Origin[1], 3);
        Assert.Equal(6f, prefab.Entities[0].Origin[2], 3);

        var target = new MapDocument();
        var placement = PrefabFile.Instantiate(target, prefab, Vector3.Zero, 90f);

        var placedBox = target.FindObject(placement.ObjectIds[0])!;
        Assert.Equal(16f, placedBox.Transform.Position.X, 3);
        Assert.Equal(0f, placedBox.Transform.Position.Y, 3);
        Assert.Equal(-8f, placedBox.Transform.Position.Z, 3);
        var placedEntity = target.FindEntity(placement.EntityIds[0])!;
        Assert.Equal(20f, placedEntity.Origin.X, 3);
        Assert.Equal(20f, placedEntity.Origin.Y, 3);
        Assert.Equal(6f, placedEntity.Origin.Z, 3);
        Assert.Equal(100f, placedEntity.Angles.Yaw, 3);
    }

    [Fact]
    public void PrefabFile_SaveAndLoad_AddsExtensionAndRejectsNewerFormat()
    {
        var (doc, crate, _, entity) = BuildPrefabSource();
        var prefab = PrefabFile.Capture(doc, new[] { crate.Id }, entity.Id, "Single");
        string dir = Path.Combine(Path.GetTempPath(), "sboxforge_prefab_test_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string written = PrefabFile.Save(prefab, Path.Combine(dir, "single"));
            Assert.EndsWith(PrefabFile.Extension, written, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(written));
            var loaded = PrefabFile.Load(written);
            Assert.Equal("Single", loaded.Name);

            string badVersion = PrefabFile.ToJson(prefab).Replace("\"FormatVersion\": 1", "\"FormatVersion\": 99");
            var ex = Assert.Throws<InvalidDataException>(() => PrefabFile.FromJson(badVersion));
            Assert.Contains("newer", ex.Message);

            Assert.Throws<InvalidDataException>(() => PrefabFile.FromJson(""));
            Assert.Throws<InvalidDataException>(() => PrefabFile.FromJson("{ not json"));
            Assert.Throws<InvalidDataException>(() => PrefabFile.FromJson("{\"FormatVersion\":1,\"Objects\":[],\"Entities\":[]}"));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ Align and distribute

    [Fact]
    public void AlignTools_ComputeAlign_AlignsEdgesAndCentresToCombinedBounds()
    {
        var a = Box("A", new Vector3(0, 0, 0), 32, 32, 32);      // X bounds -16..16
        var b = Box("B", new Vector3(100, 0, 0), 32, 32, 32);    // X bounds 84..116
        var objects = new[] { a, b };

        var min = AlignTools.ComputeAlign(objects, AlignMode.Min, 0);
        Assert.Equal(0f, min[a.Id].X, 3);
        Assert.Equal(-100f, min[b.Id].X, 3);

        var center = AlignTools.ComputeAlign(objects, AlignMode.Center, 0);
        Assert.Equal(50f, center[a.Id].X, 3);
        Assert.Equal(-50f, center[b.Id].X, 3);

        var max = AlignTools.ComputeAlign(objects, AlignMode.Max, 0);
        Assert.Equal(100f, max[a.Id].X, 3);
        Assert.Equal(0f, max[b.Id].X, 3);
    }

    [Fact]
    public void AlignTools_ComputeAlign_WorksOnZAxis()
    {
        var a = Box("Low", new Vector3(0, 0, 0), 16, 16, 32);    // Z bounds 0..32
        var b = Box("High", new Vector3(0, 0, 100), 16, 16, 16); // Z bounds 100..116
        var objects = new[] { a, b };

        var min = AlignTools.ComputeAlign(objects, AlignMode.Min, 2);
        Assert.Equal(0f, min[a.Id].Z, 3);
        Assert.Equal(-100f, min[b.Id].Z, 3);

        var max = AlignTools.ComputeAlign(objects, AlignMode.Max, 2);
        Assert.Equal(84f, max[a.Id].Z, 3);   // combined max 116, A max 32
        Assert.Equal(0f, max[b.Id].Z, 3);
        Assert.Equal(0f, max[a.Id].X, 3);
        Assert.Equal(0f, max[a.Id].Y, 3);

        Assert.Empty(AlignTools.ComputeAlign(new[] { a }, AlignMode.Min, 0));
    }

    [Fact]
    public void AlignTools_ComputeDistribute_LeavesOuterObjectsAndMakesEqualGaps()
    {
        // Widths 32 each; bounds X: A -16..16, B 24..56, C 184..216. Span 232, widths 96, gap = 68.
        var a = Box("A", new Vector3(0, 0, 0), 32, 32, 32);
        var b = Box("B", new Vector3(40, 0, 0), 32, 32, 32);
        var c = Box("C", new Vector3(200, 0, 0), 32, 32, 32);

        var deltas = AlignTools.ComputeDistribute(new[] { a, b, c }, 0);

        Assert.False(deltas.ContainsKey(a.Id));
        Assert.False(deltas.ContainsKey(c.Id));
        Assert.True(deltas.ContainsKey(b.Id));
        Assert.Equal(60f, deltas[b.Id].X, 3);
        Assert.Equal(0f, deltas[b.Id].Y, 3);
        Assert.Equal(0f, deltas[b.Id].Z, 3);

        // Applying the offset gives equal gaps: 16 -> 84 (68) and 116 -> 184 (68).
        Vector3 moved = b.Transform.Position + deltas[b.Id];
        var movedBounds = AlignTools.WorldBoundsOf(Box("B2", moved, 32, 32, 32));
        Assert.Equal(68.0, movedBounds.Min.X - 16.0, 3);
        Assert.Equal(68.0, 184.0 - movedBounds.Max.X, 3);
    }

    [Fact]
    public void AlignTools_ComputeDistribute_SortsUnorderedInputAndNeedsThreeObjects()
    {
        var a = Box("A", new Vector3(200, 0, 0), 32, 32, 32);
        var b = Box("B", new Vector3(0, 0, 0), 32, 32, 32);
        var c = Box("C", new Vector3(40, 0, 0), 32, 32, 32);

        var deltas = AlignTools.ComputeDistribute(new[] { a, b, c }, 0);
        Assert.Single(deltas);
        Assert.True(deltas.ContainsKey(c.Id));
        Assert.Equal(60f, deltas[c.Id].X, 3);

        Assert.Empty(AlignTools.ComputeDistribute(new[] { a, b }, 0));
    }

    [Fact]
    public void AlignTools_WorldBounds_FallBackToPositionForEmptyMeshes()
    {
        var marker = new MapObject { Name = "Marker", Mesh = new HalfEdgeMesh(), Transform = new Transform3D(new Vector3(12, 34, 56), Quaternion.Identity, Vector3.One) };
        var bounds = AlignTools.WorldBoundsOf(marker);
        Assert.True(bounds.IsValid);
        Assert.Equal(12.0, bounds.Min.X, 3);
        Assert.Equal(56.0, bounds.Max.Z, 3);
    }
}
