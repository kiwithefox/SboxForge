using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Core.Project;

/// <summary>Serializable snapshot of part of a map: objects and entities stored relative to the selection pivot.</summary>
public sealed class PrefabDefinition
{
    public int FormatVersion { get; set; } = PrefabFile.CurrentFormatVersion;
    public string Name { get; set; } = "Prefab";
    public List<PrefabObject> Objects { get; set; } = new();
    public List<PrefabEntity> Entities { get; set; } = new();
}

public sealed class PrefabObject
{
    public Guid SourceId { get; set; }
    public string Name { get; set; } = "object";
    public MapObjectKind Kind { get; set; }
    public string Layer { get; set; } = "World Geometry";
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    /// <summary>Source id of the brush entity that owns this object, when it has one.</summary>
    public Guid? EntitySourceId { get; set; }
    public int SourceBrushIndex { get; set; } = -1;
    public int SourceModelIndex { get; set; } = -1;
    public int SourceFaceIndex { get; set; } = -1;
    public string AssetPath { get; set; } = "";
    public string SourceMaterial { get; set; } = "";
    public Dictionary<string, string> Tags { get; set; } = new();
    /// <summary>Object position relative to the prefab pivot.</summary>
    public float[] Position { get; set; } = new float[3];
    public float[] Rotation { get; set; } = { 0f, 0f, 0f, 1f };
    public float[] Scale { get; set; } = { 1f, 1f, 1f };
    public MeshDto? Mesh { get; set; }
}

public sealed class PrefabEntity
{
    public Guid SourceId { get; set; }
    public string ClassName { get; set; } = "info_null";
    public string MappedClass { get; set; } = "";
    public string Layer { get; set; } = "Point Entities";
    public int SourceModelIndex { get; set; }
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    /// <summary>True when the original entity had an origin key-value.</summary>
    public bool HasOrigin { get; set; }
    /// <summary>Entity origin relative to the prefab pivot (only meaningful when <see cref="HasOrigin"/> is true).</summary>
    public float[] Origin { get; set; } = new float[3];
    public Dictionary<string, string> Tags { get; set; } = new();
    /// <summary>All key-values except the origin, which is stored relative in <see cref="Origin"/>.</summary>
    public List<EntityKeyValue> KeyValues { get; set; } = new();
    public List<EntityConnection> Connections { get; set; } = new();
}

/// <summary>New object and entity ids created by <see cref="PrefabFile.Instantiate"/>.</summary>
public sealed class PrefabPlacement
{
    public List<Guid> ObjectIds { get; } = new();
    public List<Guid> EntityIds { get; } = new();
}

/// <summary>
/// Native .sfprefab persistence: saves the selected objects and entities of a map relative to their combined bounds
/// centre, and places them into any map again with fresh ids and unique names.
/// </summary>
public static class PrefabFile
{
    public const int CurrentFormatVersion = 1;
    public const string Extension = ".sfprefab";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Captures the objects with the given ids, the selected entity and the brush entities that own the objects.</summary>
    public static PrefabDefinition Capture(MapDocument doc, IReadOnlyCollection<Guid> objectIds, Guid? selectedEntityId, string name)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(objectIds);
        var objects = new List<MapObject>();
        var seenObjects = new HashSet<Guid>();
        foreach (Guid id in objectIds)
        {
            var o = doc.FindObject(id);
            if (o != null && seenObjects.Add(o.Id)) objects.Add(o);
        }
        var entities = new List<MapEntity>();
        var seenEntities = new HashSet<Guid>();
        foreach (var o in objects)
        {
            if (o.EntityId is Guid ownerId && doc.FindEntity(ownerId) is { } owner && seenEntities.Add(ownerId)) entities.Add(owner);
        }
        if (selectedEntityId is Guid entityId && doc.FindEntity(entityId) is { } selected && seenEntities.Add(entityId)) entities.Add(selected);
        return CaptureObjects(objects, entities, name);
    }

    /// <summary>Captures the given objects and entities relative to the centre of their combined world bounds.</summary>
    public static PrefabDefinition CaptureObjects(IEnumerable<MapObject> objects, IEnumerable<MapEntity> entities, string name)
    {
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(entities);
        var objectList = objects.ToList();
        var entityList = entities.ToList();
        if (objectList.Count == 0 && entityList.Count == 0)
            throw new InvalidOperationException("Select at least one object or entity to save as a prefab.");

        var bounds = DBounds.Empty;
        foreach (var o in objectList) bounds.Include(WorldBoundsOf(o));
        if (!bounds.IsValid)
        {
            foreach (var e in entityList) bounds.Include(DVector3.From(e.Origin));
        }
        if (!bounds.IsValid) bounds = new DBounds(DVector3.Zero, DVector3.Zero);
        Vector3 pivot = bounds.Center.ToVector3();

        var prefab = new PrefabDefinition
        {
            FormatVersion = CurrentFormatVersion,
            Name = string.IsNullOrWhiteSpace(name) ? "Prefab" : name.Trim(),
        };
        foreach (var o in objectList)
        {
            Vector3 relative = o.Transform.Position - pivot;
            Quaternion q = o.Transform.Rotation;
            Vector3 s = o.Transform.Scale;
            prefab.Objects.Add(new PrefabObject
            {
                SourceId = o.Id,
                Name = o.Name,
                Kind = o.Kind,
                Layer = o.Layer,
                Visible = o.Visible,
                Locked = o.Locked,
                EntitySourceId = o.EntityId,
                SourceBrushIndex = o.SourceBrushIndex,
                SourceModelIndex = o.SourceModelIndex,
                SourceFaceIndex = o.SourceFaceIndex,
                AssetPath = o.AssetPath,
                SourceMaterial = o.SourceMaterial,
                Tags = new Dictionary<string, string>(o.Tags),
                Position = new[] { relative.X, relative.Y, relative.Z },
                Rotation = new[] { q.X, q.Y, q.Z, q.W },
                Scale = new[] { s.X, s.Y, s.Z },
                Mesh = o.Mesh.IsEmpty ? null : o.Mesh.ToDto(),
            });
        }
        foreach (var e in entityList)
        {
            bool hasOrigin = e.Has("origin");
            Vector3 relativeOrigin = hasOrigin ? e.Origin - pivot : Vector3.Zero;
            prefab.Entities.Add(new PrefabEntity
            {
                SourceId = e.Id,
                ClassName = e.ClassName,
                MappedClass = e.MappedClass,
                Layer = e.Layer,
                SourceModelIndex = e.SourceModelIndex,
                Visible = e.Visible,
                Locked = e.Locked,
                HasOrigin = hasOrigin,
                Origin = new[] { relativeOrigin.X, relativeOrigin.Y, relativeOrigin.Z },
                Tags = new Dictionary<string, string>(e.Tags),
                KeyValues = e.KeyValues
                    .Where(kv => !(hasOrigin && kv.Key.Equals("origin", StringComparison.OrdinalIgnoreCase)))
                    .Select(kv => new EntityKeyValue(kv.Key, kv.Value))
                    .ToList(),
                Connections = e.Connections.Select(c => c.Clone()).ToList(),
            });
        }
        return prefab;
    }

    /// <summary>
    /// Adds a copy of the prefab to <paramref name="target"/> with the prefab pivot placed at <paramref name="position"/>.
    /// Every copy gets a new id and a unique object name; object-to-entity links are kept.
    /// </summary>
    public static PrefabPlacement Instantiate(MapDocument target, PrefabDefinition prefab, Vector3 position, float yawDegrees = 0f)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(prefab);
        var placement = new PrefabPlacement();
        Quaternion yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yawDegrees * (float)DMath.DegToRad);
        bool rotate = System.Math.Abs(yawDegrees) > 1e-4f;
        var entityIds = new Dictionary<Guid, Guid>();
        var existingNames = new HashSet<string>(target.Objects.Select(o => o.Name), StringComparer.OrdinalIgnoreCase);

        foreach (var pe in prefab.Entities ?? new List<PrefabEntity>())
        {
            var entity = new MapEntity
            {
                Id = Guid.NewGuid(),
                ClassName = string.IsNullOrWhiteSpace(pe.ClassName) ? "info_null" : pe.ClassName,
                MappedClass = pe.MappedClass ?? "",
                Layer = string.IsNullOrWhiteSpace(pe.Layer) ? "Point Entities" : pe.Layer,
                SourceModelIndex = pe.SourceModelIndex,
                Visible = pe.Visible,
                Locked = pe.Locked,
                Tags = pe.Tags != null ? new Dictionary<string, string>(pe.Tags) : new Dictionary<string, string>(),
                KeyValues = pe.KeyValues != null
                    ? pe.KeyValues.Select(kv => new EntityKeyValue(kv.Key, kv.Value)).ToList()
                    : new List<EntityKeyValue>(),
                Connections = pe.Connections != null
                    ? pe.Connections.Select(c => c.Clone()).ToList()
                    : new List<EntityConnection>(),
            };
            if (pe.HasOrigin)
            {
                Vector3 relative = Vec3(pe.Origin);
                Vector3 world = (rotate ? Vector3.Transform(relative, yaw) : relative) + position;
                entity.Origin = world;
                if (rotate && entity.Has("angles"))
                {
                    SourceAngles angles = entity.Angles;
                    entity.Angles = new SourceAngles(angles.Pitch, angles.Yaw + yawDegrees, angles.Roll);
                }
            }
            target.GetLayer(entity.Layer);
            target.AddEntity(entity);
            if (pe.SourceId != Guid.Empty) entityIds[pe.SourceId] = entity.Id;
            placement.EntityIds.Add(entity.Id);
        }

        foreach (var po in prefab.Objects ?? new List<PrefabObject>())
        {
            Vector3 relative = Vec3(po.Position);
            Vector3 worldPosition = (rotate ? Vector3.Transform(relative, yaw) : relative) + position;
            Quaternion rotation = Quat(po.Rotation);
            if (rotate) rotation = Quaternion.Normalize(yaw * rotation);
            Vector3 scale = po.Scale is { Length: >= 3 } ? new Vector3(po.Scale[0], po.Scale[1], po.Scale[2]) : Vector3.One;
            string layer = string.IsNullOrWhiteSpace(po.Layer) ? "Mesh" : po.Layer;
            string name = UniqueName(po.Name, existingNames);
            existingNames.Add(name);
            Guid? entityId = po.EntitySourceId is Guid sourceId && entityIds.TryGetValue(sourceId, out Guid mapped) ? mapped : null;
            var obj = new MapObject
            {
                Id = Guid.NewGuid(),
                Name = name,
                Kind = po.Kind,
                Layer = layer,
                Visible = po.Visible,
                Locked = po.Locked,
                EntityId = entityId,
                SourceBrushIndex = po.SourceBrushIndex,
                SourceModelIndex = po.SourceModelIndex,
                SourceFaceIndex = po.SourceFaceIndex,
                AssetPath = po.AssetPath ?? "",
                SourceMaterial = po.SourceMaterial ?? "",
                Tags = po.Tags != null ? new Dictionary<string, string>(po.Tags) : new Dictionary<string, string>(),
                Transform = new Transform3D(worldPosition, rotation, scale),
                Mesh = po.Mesh != null ? HalfEdgeMesh.FromDto(po.Mesh) : new HalfEdgeMesh { Name = name },
            };
            target.GetLayer(layer);
            target.AddObject(obj);
            placement.ObjectIds.Add(obj.Id);
        }
        return placement;
    }

    public static string ToJson(PrefabDefinition prefab)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        return JsonSerializer.Serialize(prefab, JsonOptions);
    }

    public static PrefabDefinition FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Prefab file is empty or invalid.");
        PrefabDefinition? prefab;
        try
        {
            prefab = JsonSerializer.Deserialize<PrefabDefinition>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Prefab file is not valid JSON: " + ex.Message, ex);
        }
        if (prefab == null) throw new InvalidDataException("Prefab file is empty or invalid.");
        if (prefab.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"Prefab format version {prefab.FormatVersion} is newer than supported version {CurrentFormatVersion}.");
        prefab.Objects ??= new List<PrefabObject>();
        prefab.Entities ??= new List<PrefabEntity>();
        if (prefab.Objects.Count == 0 && prefab.Entities.Count == 0)
            throw new InvalidDataException("Prefab file contains no objects or entities.");
        return prefab;
    }

    /// <summary>Writes the prefab file and returns the full path that was written (the extension is added when missing).</summary>
    public static string Save(PrefabDefinition prefab, string path)
    {
        ArgumentNullException.ThrowIfNull(prefab);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A prefab file path is required.", nameof(path));
        string full = path.Trim().Trim('"');
        if (!full.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) full += Extension;
        full = Path.GetFullPath(full);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, ToJson(prefab));
        return full;
    }

    public static PrefabDefinition Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A prefab file path is required.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("Prefab file not found: " + path, path);
        return FromJson(File.ReadAllText(path));
    }

    private static DBounds WorldBoundsOf(MapObject o)
    {
        var b = o.WorldBounds;
        if (b.IsValid) return b;
        var p = DVector3.From(o.Transform.Position);
        return new DBounds(p, p);
    }

    private static Vector3 Vec3(float[]? v) => v is { Length: >= 3 } ? new Vector3(v[0], v[1], v[2]) : Vector3.Zero;

    private static Quaternion Quat(float[]? v)
    {
        if (v is not { Length: >= 4 } || v.All(f => System.Math.Abs(f) < 1e-9f)) return Quaternion.Identity;
        var q = new Quaternion(v[0], v[1], v[2], v[3]);
        return q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private static string UniqueName(string? baseName, HashSet<string> existing)
    {
        string name = string.IsNullOrWhiteSpace(baseName) ? "object" : baseName.Trim();
        if (!existing.Contains(name)) return name;
        for (int i = 2; i < 10000; i++)
        {
            string candidate = name + "_" + i;
            if (!existing.Contains(candidate)) return candidate;
        }
        return name + "_" + Guid.NewGuid().ToString("N")[..6];
    }
}
