using System.Numerics;
using System.Runtime.CompilerServices;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.App;

/// <summary>Deterministic 64-bit fingerprint used to detect whether a snapshot differs from the live document.</summary>
internal sealed class Fingerprint64
{
    private ulong _h = 0xCBF29CE484222325UL;
    private const ulong Prime = 1099511628211UL;

    public ulong Value => _h;

    private void Mix(ulong v)
    {
        _h ^= v;
        _h *= Prime;
    }

    public void Add(int v) => Mix((uint)v);
    public void Add(bool v) => Mix(v ? 1UL : 0UL);
    public void Add(double v) => Mix((ulong)BitConverter.DoubleToInt64Bits(v));
    public void Add(float v) => Mix((ulong)BitConverter.SingleToInt32Bits(v));
    public void Add(Guid v)
    {
        foreach (byte b in v.ToByteArray()) Mix(b);
    }
    public void Add(string? v)
    {
        if (v == null) { Mix(0x9E3779B97F4A7C15UL); return; }
        Mix((ulong)v.Length);
        foreach (char c in v) Mix(c);
    }
    public void Add(Vector3 v) { Add(v.X); Add(v.Y); Add(v.Z); }
    public void Add(Quaternion v) { Add(v.X); Add(v.Y); Add(v.Z); Add(v.W); }
}

/// <summary>
/// Lightweight snapshot of the edited document: all object, entity, layer and document metadata is copied, meshes are
/// shared by reference (mesh edits always work on a fresh copy, see <see cref="EditorState.ApplyMeshEdit"/>). Restoring
/// a snapshot is fast even for maps with thousands of objects and hundreds of thousands of triangles.
/// </summary>
internal sealed class DocumentSnapshot
{
    public string Name = "";
    public string MapName = "";
    public double SkyboxScale = 16;
    public Vector3 SkyCameraOrigin;
    public bool HasSkyCamera;
    public ImportSettings Settings = new();
    public List<MapLayer> Layers = new();
    public List<SelectionSet> SelectionSets = new();
    public List<CameraBookmark> Bookmarks = new();
    public List<GameMountSetting> Mounts = new();
    public List<MapObject> Objects = new();
    public List<MapEntity> Entities = new();
    public ulong Fingerprint;

    public static DocumentSnapshot Capture(MapDocument d)
    {
        var s = new DocumentSnapshot
        {
            Name = d.Name, MapName = d.MapName, SkyboxScale = d.SkyboxScale, SkyCameraOrigin = d.SkyCameraOrigin,
            HasSkyCamera = d.HasSkyCamera, Settings = MapDocument.CloneSettings(d.Settings),
        };
        var h = new Fingerprint64();
        h.Add(s.Name); h.Add(s.MapName); h.Add(s.SkyboxScale); h.Add(s.SkyCameraOrigin); h.Add(s.HasSkyCamera);
        AddSettings(h, s.Settings);
        foreach (var l in d.Layers)
        {
            s.Layers.Add(new MapLayer { Id = l.Id, Name = l.Name, Visible = l.Visible, Locked = l.Locked, ColorHex = l.ColorHex, IsVisgroup = l.IsVisgroup });
            h.Add(l.Id); h.Add(l.Name); h.Add(l.Visible); h.Add(l.Locked); h.Add(l.ColorHex);
        }
        foreach (var ss in d.SelectionSets)
        {
            s.SelectionSets.Add(new SelectionSet { Id = ss.Id, Name = ss.Name, ObjectIds = ss.ObjectIds.ToList() });
            h.Add(ss.Id); h.Add(ss.Name); h.Add(ss.ObjectIds.Count);
            foreach (var id in ss.ObjectIds) h.Add(id);
        }
        foreach (var b in d.Bookmarks)
        {
            s.Bookmarks.Add(new CameraBookmark { Name = b.Name, Position = b.Position, Yaw = b.Yaw, Pitch = b.Pitch, Fov = b.Fov });
            h.Add(b.Name); h.Add(b.Position); h.Add(b.Yaw); h.Add(b.Pitch); h.Add(b.Fov);
        }
        foreach (var m in d.Mounts)
        {
            s.Mounts.Add(new GameMountSetting { Name = m.Name, Path = m.Path, Game = m.Game, Kind = m.Kind, Enabled = m.Enabled, Priority = m.Priority });
            h.Add(m.Name); h.Add(m.Path); h.Add(m.Game); h.Add((int)m.Kind); h.Add(m.Enabled); h.Add(m.Priority);
        }
        h.Add(d.Objects.Count);
        foreach (var o in d.Objects)
        {
            var copy = new MapObject
            {
                Id = o.Id, Name = o.Name, Kind = o.Kind, Mesh = o.Mesh, Transform = o.Transform, EntityId = o.EntityId,
                Layer = o.Layer, Visible = o.Visible, Locked = o.Locked, SourceBrushIndex = o.SourceBrushIndex,
                SourceModelIndex = o.SourceModelIndex, SourceFaceIndex = o.SourceFaceIndex, AssetPath = o.AssetPath,
                SourceMaterial = o.SourceMaterial, Tags = new Dictionary<string, string>(o.Tags),
            };
            s.Objects.Add(copy);
            h.Add(o.Id); h.Add(o.Name); h.Add((int)o.Kind); h.Add(o.Layer); h.Add(o.Visible); h.Add(o.Locked);
            h.Add(o.EntityId ?? Guid.Empty); h.Add(o.SourceBrushIndex); h.Add(o.SourceModelIndex); h.Add(o.SourceFaceIndex);
            h.Add(o.AssetPath); h.Add(o.SourceMaterial);
            h.Add(o.Transform.Position); h.Add(o.Transform.Rotation); h.Add(o.Transform.Scale);
            h.Add(RuntimeHelpers.GetHashCode(o.Mesh));
            h.Add(o.Tags.Count);
            foreach (var kv in o.Tags) { h.Add(kv.Key); h.Add(kv.Value); }
        }
        h.Add(d.Entities.Count);
        foreach (var e in d.Entities)
        {
            s.Entities.Add(e.Clone());
            h.Add(e.Id); h.Add(e.ClassName); h.Add(e.MappedClass); h.Add(e.Layer); h.Add(e.SourceModelIndex); h.Add(e.Visible); h.Add(e.Locked);
            h.Add(e.KeyValues.Count);
            foreach (var kv in e.KeyValues) { h.Add(kv.Key); h.Add(kv.Value); }
            h.Add(e.Connections.Count);
            foreach (var c in e.Connections) { h.Add(c.Output); h.Add(c.Target); h.Add(c.Input); h.Add(c.Parameters); h.Add(c.Delay); h.Add(c.TimesToFire); }
            h.Add(e.Tags.Count);
            foreach (var kv in e.Tags) { h.Add(kv.Key); h.Add(kv.Value); }
        }
        s.Fingerprint = h.Value;
        return s;
    }

    /// <summary>Builds a fresh document from this snapshot. Stored metadata is copied again so snapshots stay immutable.</summary>
    public MapDocument ToDocument()
    {
        var doc = new MapDocument
        {
            Name = Name, MapName = MapName, SkyboxScale = SkyboxScale, SkyCameraOrigin = SkyCameraOrigin,
            HasSkyCamera = HasSkyCamera, Settings = MapDocument.CloneSettings(Settings),
        };
        doc.Layers.Clear();
        foreach (var l in Layers)
            doc.Layers.Add(new MapLayer { Id = l.Id, Name = l.Name, Visible = l.Visible, Locked = l.Locked, ColorHex = l.ColorHex, IsVisgroup = l.IsVisgroup });
        doc.SelectionSets = SelectionSets.Select(ss => new SelectionSet { Id = ss.Id, Name = ss.Name, ObjectIds = ss.ObjectIds.ToList() }).ToList();
        doc.Bookmarks = Bookmarks.Select(b => new CameraBookmark { Name = b.Name, Position = b.Position, Yaw = b.Yaw, Pitch = b.Pitch, Fov = b.Fov }).ToList();
        doc.Mounts = Mounts.Select(m => new GameMountSetting { Name = m.Name, Path = m.Path, Game = m.Game, Kind = m.Kind, Enabled = m.Enabled, Priority = m.Priority }).ToList();
        foreach (var o in Objects)
        {
            doc.Objects.Add(new MapObject
            {
                Id = o.Id, Name = o.Name, Kind = o.Kind, Mesh = o.Mesh, Transform = o.Transform, EntityId = o.EntityId,
                Layer = o.Layer, Visible = o.Visible, Locked = o.Locked, SourceBrushIndex = o.SourceBrushIndex,
                SourceModelIndex = o.SourceModelIndex, SourceFaceIndex = o.SourceFaceIndex, AssetPath = o.AssetPath,
                SourceMaterial = o.SourceMaterial, Tags = new Dictionary<string, string>(o.Tags),
            });
        }
        foreach (var e in Entities) doc.Entities.Add(e.Clone());
        return doc;
    }

    private static void AddSettings(Fingerprint64 h, ImportSettings s)
    {
        h.Add((int)s.GeometryMode); h.Add(s.ImportDisplacements); h.Add(s.ImportStaticProps); h.Add(s.ImportBrushEntities);
        h.Add(s.ImportLightsAndEnvironment); h.Add(s.ImportTriggersAndClips); h.Add(s.ImportPlayerClips); h.Add(s.Bake3DSkybox);
        h.Add(s.StripNodrawFaces); h.Add(s.WorldScale); h.Add(s.LightBrightnessScale); h.Add(s.FlipNormalMapY);
        h.Add(s.LightIntensityMultiplier); h.Add(s.ConvertSkybox); h.Add(s.ExportVmap); h.Add(s.ExportScene);
        h.Add(s.MergeCoplanarFaces); h.Add(s.OutputDirectory); h.Add(s.AddonIdent);
    }
}
