using System.Globalization;
using System.Numerics;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Core.Document;

public sealed class EntityKeyValue
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public EntityKeyValue() { }
    public EntityKeyValue(string key, string value) { Key = key; Value = value; }
}

public sealed class EntityConnection
{
    public string Output { get; set; } = "";
    public string Target { get; set; } = "";
    public string Input { get; set; } = "";
    public string Parameters { get; set; } = "";
    public float Delay { get; set; }
    public int TimesToFire { get; set; } = -1;

    public EntityConnection Clone() => new() { Output = Output, Target = Target, Input = Input, Parameters = Parameters, Delay = Delay, TimesToFire = TimesToFire };

    public override string ToString() => FormattableString.Invariant($"{Output} -> {Target}:{Input} ({Parameters}) delay {Delay:0.##}, fire {TimesToFire}");
}

public sealed class MapEntity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ClassName { get; set; } = "info_null";
    public string MappedClass { get; set; } = "";
    public string Layer { get; set; } = "Point Entities";
    public List<EntityKeyValue> KeyValues { get; set; } = new();
    public List<EntityConnection> Connections { get; set; } = new();
    /// <summary>Source inline brush model index ("*N"); 0 or negative for point entities.</summary>
    public int SourceModelIndex { get; set; }
    public bool IsBrushEntity => SourceModelIndex > 0;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();

    public string? Get(string key)
    {
        foreach (var kv in KeyValues)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public void Add(string key, string value) => KeyValues.Add(new EntityKeyValue(key, value));

    public void Set(string key, string value)
    {
        bool found = false;
        for (int i = KeyValues.Count - 1; i >= 0; i--)
        {
            if (!string.Equals(KeyValues[i].Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            if (!found)
            {
                KeyValues[i].Value = value;
                found = true;
            }
            else KeyValues.RemoveAt(i);
        }
        if (!found) KeyValues.Add(new EntityKeyValue(key, value));
    }

    public void Remove(string key) => KeyValues.RemoveAll(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase));

    public bool Has(string key) => Get(key) != null;

    public int GetInt(string key, int fallback = 0)
    {
        string? v = Get(key);
        return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : fallback;
    }

    public float GetFloat(string key, float fallback = 0)
    {
        string? v = Get(key);
        return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float r) ? r : fallback;
    }

    public double GetDouble(string key, double fallback = 0)
    {
        string? v = Get(key);
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : fallback;
    }

    public string TargetName
    {
        get => Get("targetname", "");
        set => Set("targetname", value);
    }

    private string? _originCacheRaw;
    private Vector3 _originCacheValue;

    public Vector3 Origin
    {
        get
        {
            // Origin is read for every entity marker on every frame; cache the parsed value for the current string.
            string? raw = Get("origin");
            if (ReferenceEquals(raw, _originCacheRaw)) return _originCacheValue;
            _originCacheRaw = raw;
            _originCacheValue = ParseVector(raw, Vector3.Zero);
            return _originCacheValue;
        }
        set => Set("origin", FormatVector(value));
    }

    public SourceAngles Angles
    {
        get
        {
            string? v = Get("angles");
            if (string.IsNullOrWhiteSpace(v)) return SourceAngles.Zero;
            float[] f = ParseFloats(v);
            return f.Length >= 3 ? new SourceAngles(f[0], f[1], f[2]) : SourceAngles.Zero;
        }
        set => Set("angles", FormattableString.Invariant($"{value.Pitch:0.######} {value.Yaw:0.######} {value.Roll:0.######}"));
    }

    public string ModelPath
    {
        get => Get("model", "");
        set => Set("model", value);
    }

    public MapEntity Clone()
    {
        var e = new MapEntity
        {
            Id = Id, ClassName = ClassName, MappedClass = MappedClass, Layer = Layer, SourceModelIndex = SourceModelIndex,
            Visible = Visible, Locked = Locked, Tags = new Dictionary<string, string>(Tags),
            KeyValues = KeyValues.Select(k => new EntityKeyValue(k.Key, k.Value)).ToList(),
            Connections = Connections.Select(c => c.Clone()).ToList(),
        };
        return e;
    }

    public static Vector3 ParseVector(string? text, Vector3 fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        float[] f = ParseFloats(text);
        return f.Length >= 3 ? new Vector3(f[0], f[1], f[2]) : fallback;
    }

    public static float[] ParseFloats(string text)
    {
        var parts = text.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<float>(parts.Length);
        foreach (var p in parts)
        {
            if (float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) list.Add(v);
        }
        return list.ToArray();
    }

    public static string FormatVector(Vector3 v) => FormattableString.Invariant($"{v.X:0.######} {v.Y:0.######} {v.Z:0.######}");
}

public enum MapObjectKind
{
    WorldGeometry,
    Displacement,
    StaticProp,
    BrushEntity,
    PointEntity,
    Trigger,
    Clip,
    Skybox,
    Brush,
    Mesh,
}

public sealed class MapObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "object";
    public MapObjectKind Kind { get; set; } = MapObjectKind.Brush;
    public HalfEdgeMesh Mesh { get; set; } = new();
    public Transform3D Transform { get; set; } = Transform3D.Identity;
    public Guid? EntityId { get; set; }
    public string Layer { get; set; } = "World Geometry";
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public int SourceBrushIndex { get; set; } = -1;
    public int SourceModelIndex { get; set; } = -1;
    public int SourceFaceIndex { get; set; } = -1;
    public string AssetPath { get; set; } = "";
    public string SourceMaterial { get; set; } = "";
    public Dictionary<string, string> Tags { get; set; } = new();

    public DBounds LocalBounds => Mesh.Bounds;
    public DBounds WorldBounds
    {
        get
        {
            var b = DBounds.Empty;
            foreach (var v in Mesh.Vertices) b.Include(Transform.Apply(v.Position));
            return b;
        }
    }

    public MapObject Clone() => new()
    {
        Id = Id, Name = Name, Kind = Kind, Mesh = Mesh.Clone(), Transform = Transform, EntityId = EntityId, Layer = Layer,
        Visible = Visible, Locked = Locked, SourceBrushIndex = SourceBrushIndex, SourceModelIndex = SourceModelIndex,
        SourceFaceIndex = SourceFaceIndex, AssetPath = AssetPath, SourceMaterial = SourceMaterial,
        Tags = new Dictionary<string, string>(Tags),
    };
}

public sealed class MapLayer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Layer";
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public string ColorHex { get; set; } = "#7aa2f7";
    public bool IsVisgroup { get; set; } = true;
}

public sealed class SelectionSet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Selection Set";
    public List<Guid> ObjectIds { get; set; } = new();
}

public sealed class CameraBookmark
{
    public string Name { get; set; } = "Bookmark";
    public Vector3 Position { get; set; }
    public float Yaw { get; set; }
    public float Pitch { get; set; }
    public float Fov { get; set; } = 70;
}

public enum GeometryImportMode
{
    EditableConvexSolids,
    MergedRenderMeshes,
}

public enum GameMountKind
{
    VpkDirectory,
    LooseDirectory,
    AddonDirectory,
    /// <summary>Single Garry's Mod addon archive (.gma).</summary>
    GmaArchive,
}

public sealed class GameMountSetting
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Game { get; set; } = "";
    public GameMountKind Kind { get; set; } = GameMountKind.VpkDirectory;
    public bool Enabled { get; set; } = true;
    public int Priority { get; set; }
}

public sealed class ImportSettings
{
    public GeometryImportMode GeometryMode { get; set; } = GeometryImportMode.EditableConvexSolids;
    public bool ImportDisplacements { get; set; } = true;
    public bool ImportStaticProps { get; set; } = true;
    public bool ImportBrushEntities { get; set; } = true;
    public bool ImportLightsAndEnvironment { get; set; } = true;
    public bool ImportTriggersAndClips { get; set; } = true;
    public bool ImportPlayerClips { get; set; } = false;
    public bool Bake3DSkybox { get; set; } = false;
    public bool StripNodrawFaces { get; set; } = true;
    public double WorldScale { get; set; } = 1.0;
    public float LightBrightnessScale { get; set; } = 1.0f;
    public bool FlipNormalMapY { get; set; } = true;
    public float LightIntensityMultiplier { get; set; } = 1f;
    public bool ConvertSkybox { get; set; } = true;
    public bool ExportVmap { get; set; } = true;
    public bool ExportScene { get; set; } = true;
    public bool MergeCoplanarFaces { get; set; } = true;
    public string OutputDirectory { get; set; } = "";
    public string AddonIdent { get; set; } = "sboxforge_map";
}

public sealed class ImportReport
{
    public string SourceFile { get; set; } = "";
    public int BspVersion { get; set; }
    public string GameProfile { get; set; } = "";
    public int EntityCount { get; set; }
    public int BrushCount { get; set; }
    public int FaceCount { get; set; }
    public int DisplacementCount { get; set; }
    public int StaticPropCount { get; set; }
    public int ModelCount { get; set; }
    public long PakfileBytes { get; set; }
    public int ImportedObjectCount { get; set; }
    public int ImportedTriangleCount { get; set; }
    public List<string> ConvertedMaterials { get; set; } = new();
    public List<string> FallbackMaterials { get; set; } = new();
    public List<string> MissingMaterials { get; set; } = new();
    /// <summary>Source material name → repaired VFS material id (BSPs sometimes store truncated material names).</summary>
    public Dictionary<string, string> RepairedMaterials { get; set; } = new();
    /// <summary>Game / addon top-level groups used by the import VFS (for the report).</summary>
    public List<string> ContentSources { get; set; } = new();
    public List<string> ConvertedModels { get; set; } = new();
    public List<string> MissingModels { get; set; } = new();
    public Dictionary<string, string> RemappedEntities { get; set; } = new();
    public List<string> UnmappedEntities { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<string> Log { get; set; } = new();
    public bool Succeeded => Errors.Count == 0;
    public double ElapsedSeconds { get; set; }

    public void Info(string message) => Log.Add(message);
    public void Warn(string message) { Warnings.Add(message); Log.Add("WARN: " + message); }
    public void Error(string message) { Errors.Add(message); Log.Add("ERROR: " + message); }
}

public sealed class MapDocument
{
    public string Name { get; set; } = "Untitled Map";
    public string MapName { get; set; } = "untitled_map";
    public List<MapObject> Objects { get; set; } = new();
    public List<MapEntity> Entities { get; set; } = new();
    public List<MapLayer> Layers { get; set; } = new();
    public List<SelectionSet> SelectionSets { get; set; } = new();
    public List<CameraBookmark> Bookmarks { get; set; } = new();
    public ImportSettings Settings { get; set; } = new();
    public List<GameMountSetting> Mounts { get; set; } = new();
    public ImportReport? LastReport { get; set; }
    public double SkyboxScale { get; set; } = 16.0;
    public Vector3 SkyCameraOrigin { get; set; } = Vector3.Zero;
    public bool HasSkyCamera { get; set; }

    public MapDocument()
    {
        EnsureDefaultLayers();
    }

    public void EnsureDefaultLayers()
    {
        (string Name, string Color)[] defaults =
        {
            ("World Geometry", "#7aa2f7"), ("Displacements", "#9ece6a"), ("Static Props", "#e0af68"),
            ("Brush Entities", "#bb9af7"), ("Point Entities", "#f7768e"), ("Triggers", "#2ac3de"),
            ("Clips", "#565f89"), ("Skybox", "#73daca"), ("Brush", "#7dcfff"), ("Mesh", "#c0caf5"),
        };
        foreach (var (name, color) in defaults)
        {
            if (!Layers.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
                Layers.Add(new MapLayer { Name = name, ColorHex = color, Visible = true, Locked = false });
        }
    }

    public static string DefaultLayerFor(MapObjectKind kind) => kind switch
    {
        MapObjectKind.WorldGeometry => "World Geometry",
        MapObjectKind.Displacement => "Displacements",
        MapObjectKind.StaticProp => "Static Props",
        MapObjectKind.BrushEntity => "Brush Entities",
        MapObjectKind.PointEntity => "Point Entities",
        MapObjectKind.Trigger => "Triggers",
        MapObjectKind.Clip => "Clips",
        MapObjectKind.Skybox => "Skybox",
        MapObjectKind.Brush => "Brush",
        _ => "Mesh",
    };

    public MapEntity? FindEntity(Guid? id) => id.HasValue ? Entities.FirstOrDefault(e => e.Id == id.Value) : null;
    public MapObject? FindObject(Guid id) => Objects.FirstOrDefault(o => o.Id == id);
    public MapEntity? FindEntityByModel(int modelIndex) => Entities.FirstOrDefault(e => e.SourceModelIndex == modelIndex);

    public MapObject AddObject(MapObject obj)
    {
        if (obj.Layer == "World Geometry" && obj.Kind != MapObjectKind.WorldGeometry && obj.Kind != MapObjectKind.Mesh) obj.Layer = DefaultLayerFor(obj.Kind);
        Objects.Add(obj);
        return obj;
    }

    public MapEntity AddEntity(MapEntity entity)
    {
        Entities.Add(entity);
        return entity;
    }

    public void RemoveObject(Guid id)
    {
        Objects.RemoveAll(o => o.Id == id);
    }

    public void RemoveEntity(Guid id)
    {
        Entities.RemoveAll(e => e.Id == id);
        Objects.RemoveAll(o => o.EntityId == id);
    }

    public MapLayer GetLayer(string name)
    {
        var layer = Layers.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        if (layer == null)
        {
            layer = new MapLayer { Name = name };
            Layers.Add(layer);
        }
        return layer;
    }

    public DBounds WorldBounds
    {
        get
        {
            var b = DBounds.Empty;
            foreach (var o in Objects) b.Include(o.WorldBounds);
            foreach (var e in Entities)
            {
                if (e.SourceModelIndex <= 0) b.Include(DVector3.From(e.Origin));
            }
            return b;
        }
    }

    public MapDocument Clone()
    {
        var d = new MapDocument
        {
            Name = Name, MapName = MapName, Settings = CloneSettings(Settings), LastReport = LastReport,
            SkyboxScale = SkyboxScale, SkyCameraOrigin = SkyCameraOrigin, HasSkyCamera = HasSkyCamera,
        };
        d.Layers.Clear();
        foreach (var l in Layers) d.Layers.Add(new MapLayer { Id = l.Id, Name = l.Name, Visible = l.Visible, Locked = l.Locked, ColorHex = l.ColorHex, IsVisgroup = l.IsVisgroup });
        d.Objects = Objects.Select(o => o.Clone()).ToList();
        d.Entities = Entities.Select(e => e.Clone()).ToList();
        d.SelectionSets = SelectionSets.Select(s => new SelectionSet { Id = s.Id, Name = s.Name, ObjectIds = s.ObjectIds.ToList() }).ToList();
        d.Bookmarks = Bookmarks.Select(b => new CameraBookmark { Name = b.Name, Position = b.Position, Yaw = b.Yaw, Pitch = b.Pitch, Fov = b.Fov }).ToList();
        d.Mounts = Mounts.Select(m => new GameMountSetting { Name = m.Name, Path = m.Path, Game = m.Game, Kind = m.Kind, Enabled = m.Enabled, Priority = m.Priority }).ToList();
        return d;
    }

    public static ImportSettings CloneSettings(ImportSettings s) => new()
    {
        GeometryMode = s.GeometryMode, ImportDisplacements = s.ImportDisplacements, ImportStaticProps = s.ImportStaticProps,
        ImportBrushEntities = s.ImportBrushEntities, ImportLightsAndEnvironment = s.ImportLightsAndEnvironment,
        ImportTriggersAndClips = s.ImportTriggersAndClips, ImportPlayerClips = s.ImportPlayerClips,
        Bake3DSkybox = s.Bake3DSkybox, StripNodrawFaces = s.StripNodrawFaces, WorldScale = s.WorldScale,
        LightBrightnessScale = s.LightBrightnessScale, FlipNormalMapY = s.FlipNormalMapY,
        LightIntensityMultiplier = s.LightIntensityMultiplier, ConvertSkybox = s.ConvertSkybox,
        ExportVmap = s.ExportVmap, ExportScene = s.ExportScene, MergeCoplanarFaces = s.MergeCoplanarFaces,
        OutputDirectory = s.OutputDirectory, AddonIdent = s.AddonIdent,
    };
}
