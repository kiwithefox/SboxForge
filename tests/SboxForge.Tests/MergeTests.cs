using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;

namespace SboxForge.Tests;

public class MergeTests
{
    private static MapDocument MakeTarget()
    {
        var doc = new MapDocument { Name = "Target", MapName = "target" };
        doc.Objects.Add(new MapObject
        {
            Name = "Crate", Kind = MapObjectKind.Mesh, Layer = "Mesh",
            Mesh = MeshPrimitives.Box(32, 32, 32, "materials/target/crate.vmat"),
            Transform = new Transform3D(new Vector3(1, 2, 3), Quaternion.Identity, Vector3.One),
        });
        return doc;
    }

    private static MapDocument MakeSource()
    {
        var doc = new MapDocument { Name = "Source Map", MapName = "source_map" };
        doc.Layers.Add(new MapLayer { Name = "Custom Layer", ColorHex = "#123456", Visible = false, Locked = true });

        var door = new MapEntity { ClassName = "func_door", MappedClass = "Door", SourceModelIndex = 3, Layer = "Brush Entities" };
        door.Set("targetname", "door_a");
        door.Set("origin", "0 0 0");
        doc.AddEntity(door);
        doc.Objects.Add(new MapObject
        {
            Name = "Door Brush", Kind = MapObjectKind.BrushEntity, Layer = "Brush Entities", EntityId = door.Id,
            Mesh = MeshPrimitives.Box(64, 64, 96, "materials/source/door.vmat"),
            Transform = new Transform3D(new Vector3(10, 20, 30), Quaternion.Identity, Vector3.One),
            Tags = { ["source"] = "door" },
        });

        var light = new MapEntity { ClassName = "light", MappedClass = "PointLight", Layer = "Point Entities" };
        light.Set("origin", "100 200 300");
        light.Set("_light", "255 240 200 300");
        light.Tags["role"] = "lighting";
        light.Connections.Add(new EntityConnection { Output = "OnTrigger", Target = "door_a", Input = "Open", Parameters = "1", Delay = 0.5f, TimesToFire = 2 });
        doc.AddEntity(light);

        doc.Objects.Add(new MapObject
        {
            Name = "Crate", Kind = MapObjectKind.Mesh, Layer = "Custom Layer",
            Mesh = MeshPrimitives.Box(32, 32, 32, "materials/source/crate.vmat"),
            Transform = new Transform3D(new Vector3(-5, 5, 15), Quaternion.Identity, Vector3.One),
        });
        doc.Objects.Add(new MapObject
        {
            Name = "Light Marker", Kind = MapObjectKind.PointEntity, Layer = "Point Entities", EntityId = light.Id,
            Mesh = new HalfEdgeMesh(), Transform = new Transform3D(new Vector3(100, 200, 300), Quaternion.Identity, Vector3.One),
        });
        return doc;
    }

    [Fact]
    public void MergeInto_ShiftsObjectsAndPointEntities_AndAddsMissingLayers()
    {
        var target = MakeTarget();
        var source = MakeSource();
        var result = MapMerge.MergeInto(target, source, new MergeOptions { Offset = new Vector3(100, 0, 0) });

        Assert.Equal(3, result.ObjectsAdded);
        Assert.Equal(2, result.EntitiesAdded);
        Assert.Equal(1, result.LayersAdded);

        var crate = target.Objects.Single(o => o.Name == "Crate_2");
        Assert.Equal(new Vector3(95, 5, 15), crate.Transform.Position);
        var doorBrush = target.Objects.Single(o => o.Name == "Door Brush");
        Assert.Equal(new Vector3(110, 20, 30), doorBrush.Transform.Position);
        var lightEntity = target.Entities.Single(e => e.ClassName == "light");
        Assert.Equal(new Vector3(200, 200, 300), lightEntity.Origin);
        var doorEntity = target.Entities.Single(e => e.ClassName == "func_door");
        Assert.Equal("0 0 0", doorEntity.Get("origin"));
        // The target's own object keeps its id and transform.
        var original = target.Objects.Single(o => o.Name == "Crate");
        Assert.Equal(new Vector3(1, 2, 3), original.Transform.Position);

        var layer = target.Layers.Single(l => l.Name == "Custom Layer");
        Assert.Equal("#123456", layer.ColorHex);
        Assert.False(layer.Visible);
        Assert.True(layer.Locked);
    }

    [Fact]
    public void MergeInto_GivesFreshIds_RemapsEntityLinks_AndRenamesDuplicates()
    {
        var target = MakeTarget();
        var source = MakeSource();
        var targetObjectIds = target.Objects.Select(o => o.Id).ToHashSet();
        var targetEntityIds = target.Entities.Select(e => e.Id).ToHashSet();
        var sourceEntityIds = source.Entities.Select(e => e.Id).ToHashSet();
        var sourceObjectIds = source.Objects.Select(o => o.Id).ToHashSet();
        var sourceCrate = source.Objects.Single(o => o.Name == "Crate");
        var sourceDoorEntity = source.Entities.Single(e => e.ClassName == "func_door");

        var result = MapMerge.MergeInto(target, source);

        Assert.Equal(1, result.RenamedObjects);
        // Fresh ids: none of the added items reuse a source id or collide with the target.
        Assert.All(result.AddedObjectIds, id => { Assert.DoesNotContain(id, sourceObjectIds); Assert.DoesNotContain(id, targetObjectIds); });
        Assert.All(result.AddedEntityIds, id => { Assert.DoesNotContain(id, sourceEntityIds); Assert.DoesNotContain(id, targetEntityIds); });
        Assert.Equal(4, target.Objects.Select(o => o.Id).Distinct().Count());
        Assert.Equal(2, target.Entities.Select(e => e.Id).Distinct().Count());

        // Brush object links to the copied entity, not to the source entity.
        var doorBrush = target.Objects.Single(o => o.Name == "Door Brush");
        var copiedDoor = target.Entities.Single(e => e.ClassName == "func_door");
        var copiedLight = target.Entities.Single(e => e.ClassName == "light");
        Assert.NotEqual(sourceDoorEntity.Id, copiedDoor.Id);
        Assert.Equal(copiedDoor.Id, doorBrush.EntityId);
        Assert.Equal(copiedLight.Id, target.Objects.Single(o => o.Name == "Light Marker").EntityId);
        Assert.NotEqual(sourceDoorEntity.Id, copiedLight.Id);

        // Source document is untouched.
        Assert.Equal("Crate", sourceCrate.Name);
        Assert.Equal(3, source.Objects.Count);
        Assert.Equal(2, source.Entities.Count);
    }

    [Fact]
    public void MergeInto_PreservesConnectionsTagsAndSourceIndices()
    {
        var target = MakeTarget();
        var source = MakeSource();
        MapMerge.MergeInto(target, source);

        var copiedLight = target.Entities.Single(e => e.ClassName == "light");
        var connection = Assert.Single(copiedLight.Connections);
        Assert.Equal("OnTrigger", connection.Output);
        Assert.Equal("door_a", connection.Target);
        Assert.Equal("Open", connection.Input);
        Assert.Equal("1", connection.Parameters);
        Assert.Equal(0.5f, connection.Delay);
        Assert.Equal(2, connection.TimesToFire);
        Assert.Equal("lighting", copiedLight.Tags["role"]);
        // Connection objects are copies, not shared with the source.
        Assert.NotSame(source.Entities.Single(e => e.ClassName == "light").Connections[0], connection);

        var copiedDoor = target.Entities.Single(e => e.ClassName == "func_door");
        Assert.Equal(3, copiedDoor.SourceModelIndex);
        Assert.Equal("Door", copiedDoor.MappedClass);
        Assert.Equal("door_a", copiedDoor.TargetName);
        var doorBrush = target.Objects.Single(o => o.Name == "Door Brush");
        Assert.Equal("door", doorBrush.Tags["source"]);
        Assert.Equal("materials/source/door.vmat", doorBrush.Mesh.Materials.First());
    }

    [Fact]
    public void MergeInto_WithPrefix_PrefixesObjectNames()
    {
        var target = MakeTarget();
        var source = MakeSource();
        MapMerge.MergeInto(target, source, new MergeOptions { NamePrefix = "src_" });

        Assert.Contains(target.Objects, o => o.Name == "src_Crate");
        Assert.Contains(target.Objects, o => o.Name == "src_Door Brush");
        Assert.Contains(target.Objects, o => o.Name == "src_Light Marker");
        Assert.Contains(target.Objects, o => o.Name == "Crate");
    }

    [Fact]
    public void MergeInto_Twice_KeepsNamesIdsUnique_AndAddsLayerOnce()
    {
        var target = MakeTarget();
        var source = MakeSource();
        var first = MapMerge.MergeInto(target, source, new MergeOptions { Offset = new Vector3(100, 0, 0) });
        var second = MapMerge.MergeInto(target, source, new MergeOptions { Offset = new Vector3(200, 0, 0) });

        Assert.Equal(1, first.LayersAdded);
        Assert.Equal(0, second.LayersAdded);
        Assert.Equal(3, second.RenamedObjects); // Crate, Door Brush and Light Marker are all renamed
        Assert.Equal(7, target.Objects.Count);
        Assert.Equal(7, target.Objects.Select(o => o.Id).Distinct().Count());
        Assert.Equal(7, target.Objects.Select(o => o.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(4, target.Entities.Count);
        Assert.Equal(4, target.Entities.Select(e => e.Id).Distinct().Count());
        Assert.Equal(1, target.Layers.Count(l => l.Name == "Custom Layer"));

        var crates = target.Objects.Where(o => o.Name.StartsWith("Crate", StringComparison.OrdinalIgnoreCase)).OrderBy(o => o.Name).ToList();
        Assert.Equal(new[] { "Crate", "Crate_2", "Crate_3" }, crates.Select(o => o.Name).ToArray());
        Assert.Equal(new[] { 1f, 95f, 195f }, crates.Select(o => o.Transform.Position.X).ToArray());
        // Both copies of the door brush point at their own door entity.
        var doorBrushes = target.Objects.Where(o => o.Name.StartsWith("Door Brush", StringComparison.Ordinal)).ToList();
        Assert.Equal(new[] { "Door Brush", "Door Brush_2" }, doorBrushes.Select(o => o.Name).ToArray());
        Assert.NotEqual(doorBrushes[0].EntityId, doorBrushes[1].EntityId);
        foreach (var brush in doorBrushes) Assert.NotNull(target.Entities.SingleOrDefault(e => e.Id == brush.EntityId && e.ClassName == "func_door"));
    }

    [Fact]
    public void MergeInto_EmptySource_ChangesNothing()
    {
        var target = MakeTarget();
        var source = new MapDocument { Name = "Empty" };
        source.Layers.Clear();
        int layersBefore = target.Layers.Count;

        var result = MapMerge.MergeInto(target, source);

        Assert.Equal(0, result.ObjectsAdded);
        Assert.Equal(0, result.EntitiesAdded);
        Assert.Equal(0, result.LayersAdded);
        Assert.Single(target.Objects);
        Assert.Empty(target.Entities);
        Assert.Equal(layersBefore, target.Layers.Count);
    }

    [Fact]
    public void MergeInto_SameOrNullDocument_Throws()
    {
        var doc = MakeTarget();
        Assert.Throws<ArgumentException>(() => MapMerge.MergeInto(doc, doc));
        Assert.Throws<ArgumentNullException>(() => MapMerge.MergeInto(doc, null!));
        Assert.Throws<ArgumentNullException>(() => MapMerge.MergeInto(null!, doc));
    }
}
