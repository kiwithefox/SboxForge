using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Core.Project;

/// <summary>Native .sforge project persistence. JSON preserves topology, layers, bookmarks and mount settings.</summary>
public static class SboxForgeProject
{
    public const int CurrentFormatVersion = 1;
    public const string Extension = ".sforge";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Save(MapDocument document, string path)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, SaveToJson(document));
    }

    public static MapDocument Load(string path) => LoadFromJson(File.ReadAllText(path));

    public static string SaveToJson(MapDocument doc)
    {
        var dto = new ProjectDto
        {
            FormatVersion = CurrentFormatVersion,
            Name = doc.Name,
            MapName = doc.MapName,
            SkyboxScale = doc.SkyboxScale,
            SkyCameraOrigin = Vec(doc.SkyCameraOrigin),
            HasSkyCamera = doc.HasSkyCamera,
            Settings = MapDocument.CloneSettings(doc.Settings),
            Layers = doc.Layers.Select(CloneLayer).ToList(),
            SelectionSets = doc.SelectionSets.Select(s => new SelectionSet { Id = s.Id, Name = s.Name, ObjectIds = s.ObjectIds.ToList() }).ToList(),
            Bookmarks = doc.Bookmarks.Select(b => new CameraBookmark { Name = b.Name, Position = b.Position, Yaw = b.Yaw, Pitch = b.Pitch, Fov = b.Fov }).ToList(),
            Mounts = doc.Mounts.Select(m => new GameMountSetting { Name = m.Name, Path = m.Path, Game = m.Game, Kind = m.Kind, Enabled = m.Enabled, Priority = m.Priority }).ToList(),
            Objects = new List<ObjectDto>(),
            Entities = new List<EntityDto>(),
        };
        foreach (var o in doc.Objects)
        {
            dto.Objects.Add(new ObjectDto
            {
                Id = o.Id, Name = o.Name, Kind = o.Kind, Layer = o.Layer, Visible = o.Visible, Locked = o.Locked,
                EntityId = o.EntityId, SourceBrushIndex = o.SourceBrushIndex, SourceModelIndex = o.SourceModelIndex,
                SourceFaceIndex = o.SourceFaceIndex, AssetPath = o.AssetPath, SourceMaterial = o.SourceMaterial,
                Tags = new Dictionary<string, string>(o.Tags),
                Position = Vec(o.Transform.Position),
                Rotation = new[] { o.Transform.Rotation.X, o.Transform.Rotation.Y, o.Transform.Rotation.Z, o.Transform.Rotation.W },
                Scale = Vec(o.Transform.Scale),
                Mesh = o.Mesh.ToDto(),
            });
        }
        foreach (var e in doc.Entities)
        {
            dto.Entities.Add(new EntityDto
            {
                Id = e.Id, ClassName = e.ClassName, MappedClass = e.MappedClass, Layer = e.Layer,
                SourceModelIndex = e.SourceModelIndex, Visible = e.Visible, Locked = e.Locked,
                Tags = new Dictionary<string, string>(e.Tags),
                KeyValues = e.KeyValues.Select(k => new EntityKeyValue(k.Key, k.Value)).ToList(),
                Connections = e.Connections.Select(c => c.Clone()).ToList(),
            });
        }
        return JsonSerializer.Serialize(dto, Options);
    }

    public static MapDocument LoadFromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<ProjectDto>(json, Options) ?? throw new InvalidDataException("Project file is empty or invalid.");
        if (dto.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException($"Project format version {dto.FormatVersion} is newer than supported version {CurrentFormatVersion}.");
        var doc = new MapDocument
        {
            Name = dto.Name ?? "Untitled Map",
            MapName = dto.MapName ?? "untitled_map",
            SkyboxScale = dto.SkyboxScale,
            SkyCameraOrigin = Vec3(dto.SkyCameraOrigin),
            HasSkyCamera = dto.HasSkyCamera,
            Settings = dto.Settings ?? new ImportSettings(),
        };
        doc.Layers.Clear();
        if (dto.Layers != null) foreach (var l in dto.Layers) doc.Layers.Add(CloneLayer(l));
        doc.EnsureDefaultLayers();
        doc.SelectionSets = dto.SelectionSets ?? new List<SelectionSet>();
        doc.Bookmarks = dto.Bookmarks ?? new List<CameraBookmark>();
        doc.Mounts = dto.Mounts ?? new List<GameMountSetting>();
        if (dto.Objects != null)
        {
            foreach (var od in dto.Objects)
            {
                var mesh = od.Mesh != null ? HalfEdgeMesh.FromDto(od.Mesh) : new HalfEdgeMesh { Name = od.Name ?? "mesh" };
                var t = new Transform3D(Vec3(od.Position), Quat(od.Rotation), od.Scale is { Length: >= 3 } s ? new Vector3(s[0], s[1], s[2]) : Vector3.One);
                doc.Objects.Add(new MapObject
                {
                    Id = od.Id == Guid.Empty ? Guid.NewGuid() : od.Id, Name = od.Name ?? "object", Kind = od.Kind, Layer = od.Layer ?? "World Geometry",
                    Visible = od.Visible, Locked = od.Locked, EntityId = od.EntityId, SourceBrushIndex = od.SourceBrushIndex,
                    SourceModelIndex = od.SourceModelIndex, SourceFaceIndex = od.SourceFaceIndex, AssetPath = od.AssetPath ?? "",
                    SourceMaterial = od.SourceMaterial ?? "", Tags = od.Tags ?? new Dictionary<string, string>(), Mesh = mesh, Transform = t,
                });
            }
        }
        if (dto.Entities != null)
        {
            foreach (var ed in dto.Entities)
            {
                doc.Entities.Add(new MapEntity
                {
                    Id = ed.Id == Guid.Empty ? Guid.NewGuid() : ed.Id, ClassName = ed.ClassName ?? "info_null", MappedClass = ed.MappedClass ?? "",
                    Layer = ed.Layer ?? "Point Entities", SourceModelIndex = ed.SourceModelIndex, Visible = ed.Visible, Locked = ed.Locked,
                    Tags = ed.Tags ?? new Dictionary<string, string>(),
                    KeyValues = ed.KeyValues ?? new List<EntityKeyValue>(),
                    Connections = ed.Connections ?? new List<EntityConnection>(),
                });
            }
        }
        return doc;
    }

    private static MapLayer CloneLayer(MapLayer l) => new() { Id = l.Id == Guid.Empty ? Guid.NewGuid() : l.Id, Name = l.Name, Visible = l.Visible, Locked = l.Locked, ColorHex = l.ColorHex, IsVisgroup = l.IsVisgroup };
    private static float[] Vec(Vector3 v) => new[] { v.X, v.Y, v.Z };
    private static Vector3 Vec3(float[]? v) => v is { Length: >= 3 } ? new Vector3(v[0], v[1], v[2]) : Vector3.Zero;
    private static Quaternion Quat(float[]? v)
    {
        if (v is not { Length: >= 4 } || v.All(f => System.Math.Abs(f) < 1e-9f)) return Quaternion.Identity;
        var q = new Quaternion(v[0], v[1], v[2], v[3]);
        return q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;
    }

    private sealed class ProjectDto
    {
        public int FormatVersion { get; set; } = CurrentFormatVersion;
        public string? Name { get; set; }
        public string? MapName { get; set; }
        public double SkyboxScale { get; set; } = 16;
        public float[]? SkyCameraOrigin { get; set; }
        public bool HasSkyCamera { get; set; }
        public ImportSettings? Settings { get; set; }
        public List<MapLayer>? Layers { get; set; }
        public List<SelectionSet>? SelectionSets { get; set; }
        public List<CameraBookmark>? Bookmarks { get; set; }
        public List<GameMountSetting>? Mounts { get; set; }
        public List<ObjectDto>? Objects { get; set; }
        public List<EntityDto>? Entities { get; set; }
    }

    private sealed class ObjectDto
    {
        public Guid Id { get; set; }
        public string? Name { get; set; }
        public MapObjectKind Kind { get; set; }
        public string? Layer { get; set; }
        public bool Visible { get; set; } = true;
        public bool Locked { get; set; }
        public Guid? EntityId { get; set; }
        public int SourceBrushIndex { get; set; } = -1;
        public int SourceModelIndex { get; set; } = -1;
        public int SourceFaceIndex { get; set; } = -1;
        public string? AssetPath { get; set; }
        public string? SourceMaterial { get; set; }
        public Dictionary<string, string>? Tags { get; set; }
        public float[]? Position { get; set; }
        public float[]? Rotation { get; set; }
        public float[]? Scale { get; set; }
        public MeshDto? Mesh { get; set; }
    }

    private sealed class EntityDto
    {
        public Guid Id { get; set; }
        public string? ClassName { get; set; }
        public string? MappedClass { get; set; }
        public string? Layer { get; set; }
        public int SourceModelIndex { get; set; }
        public bool Visible { get; set; } = true;
        public bool Locked { get; set; }
        public Dictionary<string, string>? Tags { get; set; }
        public List<EntityKeyValue>? KeyValues { get; set; }
        public List<EntityConnection>? Connections { get; set; }
    }
}
