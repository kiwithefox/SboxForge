using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Math;

namespace SboxForge.Core.Project;

/// <summary>Options for merging a source document into a target document.</summary>
public sealed class MergeOptions
{
    /// <summary>World-space offset added to every copied object and point entity.</summary>
    public Vector3 Offset { get; set; }

    /// <summary>Optional prefix added to copied object names (before de-duplication).</summary>
    public string? NamePrefix { get; set; }
}

/// <summary>What a merge changed in the target document.</summary>
public sealed class MergeResult
{
    public int ObjectsAdded { get; set; }
    public int EntitiesAdded { get; set; }
    public int LayersAdded { get; set; }
    public int RenamedObjects { get; set; }
    public List<Guid> AddedObjectIds { get; } = new();
    public List<Guid> AddedEntityIds { get; } = new();
}

/// <summary>
/// Copies the contents of one map document into another: objects, entities, brush-entity links and missing layers.
/// Every copied item gets a fresh id and every copied object gets a unique name; the source document is not changed.
/// </summary>
public static class MapMerge
{
    public static MergeResult MergeInto(MapDocument target, MapDocument source, MergeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(target, source))
            throw new ArgumentException("A document cannot be merged into itself.", nameof(source));
        options ??= new MergeOptions();

        var result = new MergeResult();
        Vector3 offset = options.Offset;
        string prefix = options.NamePrefix ?? "";

        // Layers: add every source layer the target does not have yet (matched by name).
        foreach (var layer in source.Layers)
        {
            if (target.Layers.Any(l => string.Equals(l.Name, layer.Name, StringComparison.OrdinalIgnoreCase))) continue;
            target.Layers.Add(new MapLayer
            {
                Id = Guid.NewGuid(), Name = layer.Name, Visible = layer.Visible, Locked = layer.Locked,
                ColorHex = layer.ColorHex, IsVisgroup = layer.IsVisgroup,
            });
            result.LayersAdded++;
        }

        // Entities first, so copied objects can be linked to the copied entities.
        var entityIdMap = new Dictionary<Guid, Guid>(source.Entities.Count);
        foreach (var e in source.Entities)
        {
            var copy = e.Clone();
            copy.Id = Guid.NewGuid();
            entityIdMap[e.Id] = copy.Id;
            // Brush entities are built from objects that carry their own transforms; only point entities move with the origin key.
            if (e.SourceModelIndex <= 0 && !string.IsNullOrWhiteSpace(e.Get("origin")))
                copy.Set("origin", MapEntity.FormatVector(e.Origin + offset));
            target.Entities.Add(copy);
            result.AddedEntityIds.Add(copy.Id);
            result.EntitiesAdded++;
        }

        // Objects: fresh ids and unique names, with object -> entity links remapped to the copied entities.
        var names = new HashSet<string>(target.Objects.Select(o => o.Name ?? ""), StringComparer.OrdinalIgnoreCase);
        foreach (var o in source.Objects)
        {
            var copy = o.Clone();
            copy.Id = Guid.NewGuid();
            if (o.EntityId.HasValue && entityIdMap.TryGetValue(o.EntityId.Value, out Guid mapped)) copy.EntityId = mapped;
            else copy.EntityId = null;
            string baseName = string.IsNullOrWhiteSpace(o.Name) ? "object" : o.Name;
            if (prefix.Length > 0) baseName = prefix + baseName;
            string unique = UniqueName(baseName, names);
            if (!string.Equals(unique, baseName, StringComparison.Ordinal)) result.RenamedObjects++;
            copy.Name = unique;
            names.Add(unique);
            copy.Transform = copy.Transform.WithPosition(copy.Transform.Position + offset);
            // Add directly so the layer copied from the source is kept exactly.
            target.Objects.Add(copy);
            result.AddedObjectIds.Add(copy.Id);
            result.ObjectsAdded++;
        }

        return result;
    }

    private static string UniqueName(string baseName, HashSet<string> existing)
    {
        if (existing.Add(baseName)) return baseName;
        for (int i = 2; i < 100000; i++)
        {
            string candidate = baseName + "_" + i;
            if (existing.Add(candidate)) return candidate;
        }
        string fallback = baseName + "_" + Guid.NewGuid().ToString("N")[..6];
        existing.Add(fallback);
        return fallback;
    }
}
