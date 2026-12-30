using System.Numerics;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.Core.Spatial;
using SboxForge.Core.Undo;
using SboxForge.Renderer;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;
using SboxForge.SboxExport;

namespace SboxForge.App;

public enum SubObjectMode { Object, Face, Edge, Vertex }

public enum PrimitiveKind { Box, Wedge, Cylinder, Sphere, Torus, Arch, Stairs, Terrain }

public enum LogLevel { Info, Success, Warning, Error }

public sealed record LogLine(DateTime Time, LogLevel Level, string Text);

public sealed class PickResult
{
    public Guid? ObjectId { get; set; }
    public Guid? EntityId { get; set; }
    public Vector3 Point { get; set; }
    public int FaceId { get; set; } = -1;
    public int EdgeId { get; set; } = -1;
    public int VertexId { get; set; } = -1;
    public double Distance { get; set; }
    public bool HasHit => ObjectId.HasValue || EntityId.HasValue;
}

/// <summary>All editor state and document operations. The UI layer only calls into this class.</summary>
public sealed partial class EditorState
{
    public MapDocument Document { get; private set; } = new();
    public string? ProjectPath { get; set; }
    public bool Dirty { get; private set; }
    public VirtualFileSystem? Vfs { get; private set; }
    public byte[]? PakfileBytes { get; private set; }
    public EntityMappingDatabase Mappings { get; } = EntityMappingDatabase.LoadDefault();
    public UndoRedoStack Undo { get; } = new(48);
    public List<Guid> Selection { get; } = new();
    public Guid? SelectedEntityId { get; set; }
    public SubObjectMode SubMode { get; private set; } = SubObjectMode.Object;
    public HashSet<int> SelectedFaces { get; } = new();
    public HashSet<int> SelectedEdges { get; } = new();
    public HashSet<int> SelectedVertices { get; } = new();
    public List<LogLine> Log { get; } = new();
    public ImportReport? LastReport { get; private set; }
    public BspFile? LastBsp { get; private set; }
    public BspDependencyReport? LastDependencies { get; private set; }
    public long Version { get; private set; }
    public long MeshRevision { get; private set; }
    public event Action? DocumentLoaded;

    private readonly Bvh _bvh = new();
    private readonly List<MapObject> _bvhObjects = new();
    private bool _bvhDirty = true;
    private DocumentSnapshot? _fieldBefore;
    private string? _fieldLabel;
    private DocumentSnapshot? _gizmoBefore;
    private string? _gizmoLabel;

    public MapObject? SingleObject => Selection.Count == 1 ? Document.FindObject(Selection[0]) : null;
    public MapEntity? SelectedEntity => SelectedEntityId.HasValue ? Document.Entities.FirstOrDefault(e => e.Id == SelectedEntityId.Value) : null;
    /// <summary>True while a field or gizmo edit is in progress (live changes that are committed as one undo step).</summary>
    public bool IsEditingLive => _fieldBefore != null || _gizmoBefore != null;
    public List<MapObject> SelectedObjects
    {
        get
        {
            var list = new List<MapObject>(Selection.Count);
            if (Selection.Count == 0) return list;
            if (Selection.Count <= 2)
            {
                foreach (var id in Selection) { var one = Document.FindObject(id); if (one != null) list.Add(one); }
                return list;
            }
            var byId = new Dictionary<Guid, MapObject>(Document.Objects.Count);
            foreach (var o in Document.Objects) byId[o.Id] = o;
            foreach (var id in Selection) if (byId.TryGetValue(id, out var o)) list.Add(o);
            return list;
        }
    }
    public MapObject? ActiveObject => SingleObject;

    public void Info(string text) => AddLog(LogLevel.Info, text);
    public void Success(string text) => AddLog(LogLevel.Success, text);
    public void Warn(string text) => AddLog(LogLevel.Warning, text);
    public void Error(string text) => AddLog(LogLevel.Error, text);

    private void AddLog(LogLevel level, string text)
    {
        Log.Add(new LogLine(DateTime.Now, level, text));
        if (Log.Count > 600) Log.RemoveRange(0, Log.Count - 600);
    }

    public void ClearLog() => Log.Clear();

    private void Touch(bool meshChanged)
    {
        Version++;
        if (meshChanged) MeshRevision++;
        _bvhDirty = true;
    }

    private DocumentSnapshot CaptureSnapshot() => DocumentSnapshot.Capture(Document);

    private void ApplySnapshotState(DocumentSnapshot snapshot)
    {
        Document = snapshot.ToDocument();
        PruneSelection();
        Dirty = true;
        Touch(true);
    }

    private void PruneSelection()
    {
        var objIds = new HashSet<Guid>(Document.Objects.Select(o => o.Id));
        Selection.RemoveAll(id => !objIds.Contains(id));
        if (SelectedEntityId.HasValue && !Document.Entities.Any(e => e.Id == SelectedEntityId.Value)) SelectedEntityId = null;
        if (Selection.Count != 1)
        {
            SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
        }
        else ClampSubSelection();
    }

    private void ClampSubSelection()
    {
        var o = SingleObject;
        if (o == null || o.Mesh.IsEmpty)
        {
            SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
            return;
        }
        SelectedFaces.RemoveWhere(f => f < 0 || f >= o.Mesh.FaceCount);
        SelectedEdges.RemoveWhere(e => e < 0 || e >= o.Mesh.EdgeCount);
        SelectedVertices.RemoveWhere(v => v < 0 || v >= o.Mesh.VertexCount);
    }

    // ------------------------------------------------------------------ Undo / transaction helpers

    /// <summary>Runs a mutation and records one undo step when the document actually changed.</summary>
    public void Edit(string label, Action action, bool meshChanged = true)
    {
        var before = CaptureSnapshot();
        action();
        var after = CaptureSnapshot();
        if (before.Fingerprint == after.Fingerprint) return;
        Undo.Push(new SnapshotCommand<DocumentSnapshot>(label, before, after, s => ApplySnapshotState(s)));
        Dirty = true;
        Touch(meshChanged);
    }

    public void BeginFieldEdit(string label)
    {
        _fieldBefore = CaptureSnapshot();
        _fieldLabel = label;
    }

    /// <summary>Call when a field changes live (without recording undo yet).</summary>
    public void ApplyLiveChange(bool meshChanged = false)
    {
        Dirty = true;
        Touch(meshChanged);
    }

    public void CommitFieldEdit()
    {
        if (_fieldBefore == null) return;
        var before = _fieldBefore;
        string label = _fieldLabel ?? "Edit";
        _fieldBefore = null;
        _fieldLabel = null;
        var after = CaptureSnapshot();
        if (before.Fingerprint == after.Fingerprint) return;
        Undo.Push(new SnapshotCommand<DocumentSnapshot>(label, before, after, s => ApplySnapshotState(s)));
        Dirty = true;
    }

    public bool UndoStep()
    {
        if (!Undo.CanUndo) return false;
        string name = Undo.UndoName ?? "action";
        bool ok = Undo.Undo();
        if (ok) { Dirty = true; Info("Undo: " + name); }
        return ok;
    }

    public bool RedoStep()
    {
        if (!Undo.CanRedo) return false;
        string name = Undo.RedoName ?? "action";
        bool ok = Undo.Redo();
        if (ok) { Dirty = true; Info("Redo: " + name); }
        return ok;
    }

    // ------------------------------------------------------------------ Document lifecycle

    private void ResetDocumentState(bool keepVfs)
    {
        Selection.Clear();
        SelectedEntityId = null;
        SubMode = SubObjectMode.Object;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
        Undo.Clear();
        _fieldBefore = null;
        _gizmoBefore = null;
        _bvhDirty = true;
        if (!keepVfs)
        {
            Vfs?.Dispose();
            Vfs = null;
            PakfileBytes = null;
            LastBsp = null;
            LastDependencies = null;
            LastReport = null;
        }
        Dirty = false;
        Touch(true);
        DocumentLoaded?.Invoke();
    }

    public void NewEmpty()
    {
        Document = new MapDocument { Name = "Untitled Map", MapName = "untitled_map" };
        ProjectPath = null;
        ResetDocumentState(keepVfs: false);
        if (AutoMountScanned) RebuildVfs();
        Info("Created a new empty map.");
    }

    public void CreateSampleScene()
    {
        var doc = new MapDocument { Name = "SboxForge Sample", MapName = "sample_scene" };
        doc.Settings.AddonIdent = "sboxforge_sample";
        MapObject Add(string name, HalfEdgeMesh mesh, Vector3 pos, MapObjectKind kind = MapObjectKind.Mesh)
        {
            var o = new MapObject
            {
                Name = name, Kind = kind, Mesh = mesh,
                Transform = new Transform3D(pos, Quaternion.Identity, Vector3.One),
                Layer = MapDocument.DefaultLayerFor(kind),
            };
            doc.AddObject(o);
            return o;
        }
        Add("Floor", MeshPrimitives.Box(768, 768, 32, "dev/gray_grid"), new Vector3(0, 0, -32), MapObjectKind.WorldGeometry);
        Add("Platform", MeshPrimitives.Box(256, 256, 64, "brick/brick_red"), new Vector3(256, 128, 0), MapObjectKind.WorldGeometry);
        Add("Ramp", MeshPrimitives.Wedge(128, 256, 96, "metal/metal_wall"), new Vector3(-192, 0, 0), MapObjectKind.WorldGeometry);
        Add("Step A", MeshPrimitives.Box(192, 96, 24, "brick/brick_red"), new Vector3(288, -96, 0));
        Add("Step B", MeshPrimitives.Box(192, 96, 48, "brick/brick_red"), new Vector3(288, -192, 0));
        Add("Pillar 1", MeshPrimitives.Cylinder(20, 28, 224, "metal/metal_wall"), new Vector3(-320, -320, 0));
        Add("Pillar 2", MeshPrimitives.Cylinder(20, 28, 224, "metal/metal_wall"), new Vector3(320, -320, 0));
        var archMesh = MeshPrimitives.Arch(160, 32, 224, 180, 0, 20, "brick/brick_red");
        archMesh.Translate(new DVector3(-320, 320, 0));
        Add("Arch", archMesh, Vector3.Zero);
        Add("Sphere", MeshPrimitives.Sphere(56, 24, 14, "dev/gray_grid"), new Vector3(0, 0, 64));
        Add("Torus", MeshPrimitives.Torus(72, 20, 28, 14, "metal/metal_wall"), new Vector3(0, 224, 48));

        void AddEntity(string cls, string origin, params (string Key, string Value)[] kv)
        {
            var e = new MapEntity { ClassName = cls, MappedClass = Mappings.MapClassName(cls).TargetClass, Layer = "Point Entities" };
            e.Set("classname", cls);
            e.Set("origin", origin);
            foreach (var (k, v) in kv) e.Set(k, v);
            doc.AddEntity(e);
        }
        AddEntity("light_environment", "0 0 320", ("angles", "35 210 0"), ("_light", "255 244 224 500"), ("_ambient", "120 130 150 60"), ("pitch", "-35"));
        AddEntity("info_player_start", "-64 -96 8", ("angles", "0 90 0"));
        AddEntity("light", "0 64 192", ("_light", "255 214 170 300"), ("_distance", "480"));

        Document = doc;
        ProjectPath = null;
        ResetDocumentState(keepVfs: false);
        if (AutoMountScanned) RebuildVfs();
        Info("Created the SboxForge sample scene.");
    }

    public void SaveProject(string path)
    {
        try
        {
            if (!path.EndsWith(SboxForgeProject.Extension, StringComparison.OrdinalIgnoreCase)) path += SboxForgeProject.Extension;
            SboxForgeProject.Save(Document, path);
            // The embedded BSP pakfile is binary; keep it in a sidecar next to the project so reopening keeps textures.
            string sidecar = path + ".pak";
            if (PakfileBytes is { Length: > 0 }) File.WriteAllBytes(sidecar, PakfileBytes);
            else if (File.Exists(sidecar)) File.Delete(sidecar);
            ProjectPath = path;
            Dirty = false;
            Success("Saved project: " + path + (PakfileBytes is { Length: > 0 } ? " (with pakfile sidecar)" : ""));
        }
        catch (Exception ex)
        {
            Error("Save failed: " + ex.Message);
        }
    }

    public bool OpenProject(string path)
    {
        try
        {
            var loaded = SboxForgeProject.Load(path);
            Document = loaded;
            ProjectPath = path;
            LastReport = loaded.LastReport;
            Vfs?.Dispose();
            Vfs = null;
            PakfileBytes = null;
            ResetDocumentState(keepVfs: false);
            LastReport = loaded.LastReport;
            string sidecar = path + ".pak";
            if (File.Exists(sidecar))
            {
                try
                {
                    PakfileBytes = File.ReadAllBytes(sidecar);
                    RebuildVfs();
                }
                catch (Exception ex)
                {
                    PakfileBytes = null;
                    Warn("Pakfile sidecar could not be loaded: " + ex.Message);
                }
            }
            Success($"Opened project: {path} ({Document.Objects.Count} objects, {Document.Entities.Count} entities)");
            return true;
        }
        catch (Exception ex)
        {
            Error("Open failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Content mounts detected on this machine (Steam games, GMod addons, workshop items). They are kept beside the document, not inside it.</summary>
    public List<GameMountSetting> AutoMounts { get; } = new();
    public bool AutoMountScanned { get; private set; }

    public sealed record AutoMountSummary(int Mounts, int GameFolders, int LooseAddons, int GmaArchives, int WorkshopItems, List<string> Games);

    /// <summary>Scans Steam libraries for Source 1 content, keeps the result in <see cref="AutoMounts"/> and rebuilds the VFS.</summary>
    public AutoMountSummary ScanAutoMounts(bool rebuild = true)
    {
        ContentAutoMount.AutoMountResult found;
        try
        {
            found = ContentAutoMount.Discover();
        }
        catch (Exception ex)
        {
            Warn("Steam content scan failed: " + ex.Message);
            return new AutoMountSummary(0, 0, 0, 0, 0, new List<string>());
        }
        AutoMounts.Clear();
        AutoMounts.AddRange(found.Mounts);
        AutoMountScanned = true;
        if (found.Mounts.Count == 0)
            Info("Steam content scan: no Source 1 games or Garry's Mod content were found on this machine.");
        else
            Info($"Steam content scan: {found.Mounts.Count} content source(s) - {found.GameFolderCount} game VPK folder(s), {found.LooseCount} loose addon folder(s), {found.GmaCount} GMA archive(s), {found.WorkshopCount} workshop item(s).");
        if (rebuild) RebuildVfs();
        return new AutoMountSummary(found.Mounts.Count, found.GameFolderCount, found.LooseCount, found.GmaCount, found.WorkshopCount, found.Games);
    }

    /// <summary>Document mounts plus automatically detected Steam content (deduplicated, existing paths only).</summary>
    public List<GameMountSetting> EffectiveMounts()
    {
        var list = new List<GameMountSetting>();
        void Add(GameMountSetting m)
        {
            if (!m.Enabled || string.IsNullOrWhiteSpace(m.Path)) return;
            bool exists = m.Kind == GameMountKind.GmaArchive ? File.Exists(m.Path) : Directory.Exists(m.Path);
            if (!exists) return;
            if (list.Any(x => x.Kind == m.Kind && string.Equals(x.Path, m.Path, StringComparison.OrdinalIgnoreCase))) return;
            list.Add(m);
        }
        foreach (var m in Document.Mounts) Add(m);
        foreach (var m in AutoMounts) Add(m);
        return list;
    }

    public static GameMountSetting CloneMount(GameMountSetting m) => new()
    {
        Name = m.Name, Path = m.Path, Game = m.Game, Kind = m.Kind, Enabled = m.Enabled, Priority = m.Priority,
    };

    /// <summary>Rebuilds the virtual file system from the document mounts, the detected Steam content and the stored BSP pakfile.</summary>
    public void RebuildVfs()
    {
        var errors = new List<string>();
        var mounts = EffectiveMounts();
        var newVfs = EditorServices.CreateVfs(mounts, PakfileBytes, errors);
        Vfs?.Dispose();
        Vfs = newVfs;
        foreach (string e in errors) Warn(e);
        Info($"VFS rebuilt: {Vfs.Count} layer(s) from {mounts.Count} content source(s).");
    }

    public void ApplyImportResult(BspImportResult result, VirtualFileSystem vfs, byte[]? pakfile)
    {
        if (!ReferenceEquals(Vfs, vfs)) Vfs?.Dispose();
        // The import VFS is built from the content mounts only; mount the map's embedded pakfile (its own materials,
        // textures and models) so the viewport and the asset browser can see them right away.
        if (pakfile is { Length: > 0 } && !vfs.Layers.Any(l => l.Category == VfsLayerCategory.Pakfile))
        {
            try { vfs.AddPakfile(pakfile, "BSP Pakfile", 1000); }
            catch (Exception ex) { Warn("BSP pakfile layer failed: " + ex.Message); }
        }
        Document = result.Document;
        Vfs = vfs;
        PakfileBytes = pakfile;
        LastReport = result.Report;
        LastBsp = result.Bsp;
        LastDependencies = result.Dependencies;
        ProjectPath = null;
        ResetDocumentState(keepVfs: true);
        string mapName = Path.GetFileName((result.Bsp?.SourceName ?? "").Replace('\\', '/'));
        if (mapName.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase)) mapName = mapName[..^4];
        if (string.IsNullOrWhiteSpace(mapName)) mapName = "map";
        Document.MapName = BspImporter.SanitizeMapName(mapName);
        if (string.IsNullOrWhiteSpace(Document.Name) || Document.Name == "Untitled Map" || Document.Name.Contains('/') || Document.Name.Contains('\\')) Document.Name = mapName;
        Success($"Imported {result.Bsp?.SourceName ?? "BSP"}: {result.Report.ImportedObjectCount} objects, {result.Report.ImportedTriangleCount} triangles, {result.SkyName} sky.");
    }

    // ------------------------------------------------------------------ Selection

    public void SelectObject(Guid id, bool additive)
    {
        if (!additive)
        {
            Selection.Clear();
            SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
        }
        SelectedEntityId = null;
        if (Selection.Contains(id)) { if (additive) Selection.Remove(id); }
        else Selection.Add(id);
        if (Selection.Count != 1) { SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear(); }
    }

    public void SelectEntity(Guid id, bool additive = false)
    {
        if (!additive) { Selection.Clear(); }
        SelectedEntityId = SelectedEntityId == id && additive ? null : id;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
    }

    public void ClearSelection()
    {
        Selection.Clear();
        SelectedEntityId = null;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
    }

    public void SelectAll()
    {
        Selection.Clear();
        Selection.AddRange(Document.Objects.Where(IsObjectVisible).Select(o => o.Id));
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
    }

    public void SetSubMode(SubObjectMode mode)
    {
        if (SubMode == mode) return;
        SubMode = mode;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
    }

    public bool IsObjectVisible(MapObject o)
    {
        if (!o.Visible) return false;
        var layers = Document.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (string.Equals(layers[i].Name, o.Layer, StringComparison.OrdinalIgnoreCase)) return layers[i].Visible;
        return true;
    }

    public bool IsObjectLocked(MapObject o)
    {
        if (o.Locked) return true;
        var layers = Document.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (string.Equals(layers[i].Name, o.Layer, StringComparison.OrdinalIgnoreCase)) return layers[i].Locked;
        return false;
    }

    public bool IsEntityVisible(MapEntity e)
    {
        if (!e.Visible) return false;
        var layers = Document.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (string.Equals(layers[i].Name, e.Layer, StringComparison.OrdinalIgnoreCase)) return layers[i].Visible;
        return true;
    }

    // ------------------------------------------------------------------ Bounds helpers

    public static DBounds MarkerBoundsForObject(MapObject o)
    {
        var b = o.WorldBounds;
        if (b.IsValid) return b;
        float s = MathF.Max(MathF.Abs(o.Transform.Scale.X), MathF.Max(MathF.Abs(o.Transform.Scale.Y), MathF.Abs(o.Transform.Scale.Z)));
        if (!(s > 1e-4f)) s = 1f;
        double half = o.Kind == MapObjectKind.StaticProp ? 28.0 * s : 12.0 * s;
        Vector3 p = o.Transform.Position;
        return new DBounds(new DVector3(p.X - half, p.Y - half, p.Z - half), new DVector3(p.X + half, p.Y + half, p.Z + half));
    }

    public static DBounds MarkerBoundsForEntity(MapEntity e)
    {
        Vector3 p = e.Origin;
        double half = 10.0;
        return new DBounds(new DVector3(p.X - half, p.Y - half, p.Z - half), new DVector3(p.X + half, p.Y + half, p.Z + half));
    }

    // ------------------------------------------------------------------ Object operations

    public MapObject AddPrimitive(PrimitiveKind kind, Vector3 position)
    {
        var names = Document.Objects.Select(o => o.Name);
        HalfEdgeMesh mesh;
        string baseName;
        switch (kind)
        {
            case PrimitiveKind.Wedge: mesh = MeshPrimitives.Wedge(128, 128, 64); baseName = "Wedge"; break;
            case PrimitiveKind.Cylinder: mesh = MeshPrimitives.Cylinder(24, 48, 128); baseName = "Cylinder"; break;
            case PrimitiveKind.Sphere: mesh = MeshPrimitives.Sphere(56, 24, 16); baseName = "Sphere"; break;
            case PrimitiveKind.Torus: mesh = MeshPrimitives.Torus(72, 22, 28, 14); baseName = "Torus"; break;
            case PrimitiveKind.Arch: mesh = MeshPrimitives.Arch(160, 32, 192, 180, 0, 20); baseName = "Arch"; break;
            case PrimitiveKind.Stairs: mesh = MeshPrimitives.Stairs(8, 32, 20, 160); baseName = "Stairs"; break;
            case PrimitiveKind.Terrain: mesh = MeshPrimitives.TerrainPatch(512, 512, 16, (x, y) => MeshPrimitives.FractalNoise(x * 0.01, y * 0.01, 4) * 48.0); baseName = "Terrain"; break;
            default: mesh = MeshPrimitives.Box(128, 128, 128); baseName = "Box"; break;
        }
        string name = EditorServices.UniqueName(baseName, names);
        var obj = new MapObject
        {
            Name = name, Kind = MapObjectKind.Mesh, Mesh = mesh,
            Transform = new Transform3D(position, Quaternion.Identity, Vector3.One),
            Layer = "Mesh",
        };
        Edit("Add " + baseName, () => { Document.AddObject(obj); }, meshChanged: true);
        Selection.Clear();
        Selection.Add(obj.Id);
        SelectedEntityId = null;
        SubMode = SubObjectMode.Object;
        Info($"Added {baseName} '{name}'.");
        return obj;
    }

    public void DeleteSelection()
    {
        if (Selection.Count == 0 && !SelectedEntityId.HasValue) return;
        int objects = Selection.Count, entities = SelectedEntityId.HasValue ? 1 : 0;
        Edit("Delete selection", () =>
        {
            foreach (var id in Selection.ToList())
            {
                if (Document.Entities.Any(e => e.Id == id)) Document.RemoveEntity(id);
                else Document.RemoveObject(id);
            }
            if (SelectedEntityId.HasValue) Document.RemoveEntity(SelectedEntityId.Value);
        });
        Selection.Clear();
        SelectedEntityId = null;
        SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
        Info($"Deleted {objects} object(s), {entities} entity(ies).");
    }

    public void DuplicateSelection()
    {
        var sources = SelectedObjects;
        if (sources.Count == 0) return;
        var copies = new List<Guid>();
        Edit("Duplicate selection", () =>
        {
            foreach (var src in sources)
            {
                var copy = src.Clone();
                copy.Id = Guid.NewGuid();
                copy.EntityId = null;
                copy.Name = EditorServices.UniqueName(src.Name + "_copy", Document.Objects.Select(o => o.Name));
                copy.Transform = copy.Transform.WithPosition(src.Transform.Position + new Vector3(64, 0, 0));
                Document.AddObject(copy);
                copies.Add(copy.Id);
            }
        });
        Selection.Clear();
        Selection.AddRange(copies);
        SelectedEntityId = null;
        Info($"Duplicated {copies.Count} object(s).");
    }

    public void MoveSelection(Vector3 delta)
    {
        if (Selection.Count == 0) return;
        Edit("Move selection", () =>
        {
            foreach (var o in SelectedObjects)
            {
                if (IsObjectLocked(o)) continue;
                o.Transform = o.Transform.WithPosition(o.Transform.Position + delta);
            }
        }, meshChanged: false);
    }

    public void SetObjectTransformLive(Guid id, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var obj = Document.FindObject(id);
        if (obj == null) return;
        obj.Transform = new Transform3D(position, rotation, scale);
        ApplyLiveChange(meshChanged: false);
    }

    public void BeginGizmoEdit(string label)
    {
        _gizmoBefore = CaptureSnapshot();
        _gizmoLabel = label;
    }

    public void EndGizmoEdit()
    {
        if (_gizmoBefore == null) return;
        var before = _gizmoBefore;
        string label = _gizmoLabel ?? "Transform";
        _gizmoBefore = null;
        _gizmoLabel = null;
        var after = CaptureSnapshot();
        if (before.Fingerprint == after.Fingerprint) return;
        Undo.Push(new SnapshotCommand<DocumentSnapshot>(label, before, after, s => ApplySnapshotState(s)));
        Dirty = true;
    }

    /// <summary>Applies a mesh-level operation to the single selected object and records one undo step.</summary>
    public bool ApplyMeshEdit(string label, Action<MapObject, HalfEdgeMesh> edit)
    {
        var obj = SingleObject;
        if (obj == null || obj.Mesh.IsEmpty)
        {
            Warn("Select one mesh object first.");
            return false;
        }
        var before = CaptureSnapshot();
        try
        {
            // Mesh edits may change the mesh in place. The edit gets a copy, so the snapshot keeps the original mesh.
            var original = obj.Mesh;
            obj.Mesh = original.Clone();
            edit(obj, obj.Mesh);
        }
        catch (Exception ex)
        {
            Error($"{label} failed: {ex.Message}");
            foreach (var o in before.Objects) if (o.Id == obj.Id) { obj.Mesh = o.Mesh; break; }
            return false;
        }
        var after = CaptureSnapshot();
        if (before.Fingerprint != after.Fingerprint)
        {
            Undo.Push(new SnapshotCommand<DocumentSnapshot>(label, before, after, s => ApplySnapshotState(s)));
            Dirty = true;
        }
        Touch(true);
        ClampSubSelection();
        return true;
    }

    public bool ApplyCsg(string operation)
    {
        var objs = SelectedObjects.Where(o => o.Kind != MapObjectKind.StaticProp && !o.Mesh.IsEmpty).ToList();
        if (objs.Count < 2)
        {
            Warn("CSG needs two selected mesh objects (target first, operand second).");
            return false;
        }
        var a = objs[0];
        var b = objs[1];
        try
        {
            Edit("CSG " + operation, () =>
            {
                HalfEdgeMesh ma = a.Mesh.Clone(), mb = b.Mesh.Clone();
                HalfEdgeMesh result = operation switch
                {
                    "Union" => CsgSolver.Union(ma, mb, a.Name + "_union"),
                    "Intersect" => CsgSolver.Intersect(ma, mb, a.Name + "_intersect"),
                    _ => CsgSolver.Subtract(ma, mb, a.Name + "_subtract"),
                };
                a.Mesh = result;
                Document.RemoveObject(b.Id);
            }, meshChanged: true);
            Selection.Clear();
            Selection.Add(a.Id);
            SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
            Info($"CSG {operation}: '{a.Name}' with '{b.Name}'.");
            return true;
        }
        catch (Exception ex)
        {
            Error($"CSG {operation} failed: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ Layers

    public void AddLayer(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return;
        if (Document.Layers.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            Warn($"Layer '{name}' already exists.");
            return;
        }
        Edit("Add layer", () => Document.Layers.Add(new MapLayer { Name = name, ColorHex = "#7dcfff" }), meshChanged: false);
    }

    public void RemoveLayer(string name)
    {
        var layer = Document.Layers.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
        if (layer == null) return;
        int used = Document.Objects.Count(o => string.Equals(o.Layer, name, StringComparison.OrdinalIgnoreCase)) + Document.Entities.Count(e => string.Equals(e.Layer, name, StringComparison.OrdinalIgnoreCase));
        if (used > 0)
        {
            Warn($"Layer '{name}' still contains {used} item(s); move or delete them first.");
            return;
        }
        Edit("Remove layer", () => Document.Layers.Remove(layer), meshChanged: false);
    }

    // ------------------------------------------------------------------ Picking / BVH

    private void EnsureBvh()
    {
        if (!_bvhDirty) return;
        _bvhDirty = false;
        _bvhObjects.Clear();
        var tris = new List<(int ObjectId, HalfEdgeMesh Mesh, Transform3D Transform)>();
        foreach (var o in Document.Objects)
        {
            if (o.Mesh.IsEmpty || !IsObjectVisible(o)) continue;
            tris.Add((_bvhObjects.Count, o.Mesh, o.Transform));
            _bvhObjects.Add(o);
        }
        if (tris.Count == 0) _bvh.Clear();
        else _bvh.BuildFromMeshes(tris, 8);
    }

    public PickResult Pick(Camera camera, Vector2 ndc, float aspect, bool includeMarkers = true)
    {
        var (origin, dir) = camera.ScreenRay(ndc, aspect);
        DVector3 ro = DVector3.From(origin);
        DVector3 rd = DVector3.From(Vector3.Normalize(dir));
        var result = new PickResult { Distance = double.MaxValue };

        if (SubMode != SubObjectMode.Object)
        {
            PickSubObject(ro, rd, result);
            return result;
        }

        EnsureBvh();
        if (_bvh.IsBuilt)
        {
            var hit = _bvh.Raycast(ro, rd, double.PositiveInfinity, idx =>
            {
                if (idx < 0 || idx >= _bvhObjects.Count) return false;
                var o = _bvhObjects[idx];
                return IsObjectVisible(o) && !IsObjectLocked(o);
            });
            if (hit.HasValue)
            {
                var o = _bvhObjects[hit.Value.ObjectId];
                result.ObjectId = o.Id;
                result.Point = hit.Value.Point.ToVector3();
                result.Distance = hit.Value.Distance;
                result.FaceId = FindFaceAtPoint(o, hit.Value.Point);
            }
        }

        if (includeMarkers)
        {
            foreach (var o in Document.Objects)
            {
                if (!o.Mesh.IsEmpty || !IsObjectVisible(o) || IsObjectLocked(o)) continue;
                double t = RayBoxDistance(ro, rd, MarkerBoundsForObject(o));
                if (t >= 0 && t < result.Distance)
                {
                    result.Distance = t;
                    result.ObjectId = o.Id;
                    result.EntityId = null;
                    result.FaceId = -1;
                    result.Point = (ro + rd * t).ToVector3();
                }
            }
            foreach (var e in Document.Entities)
            {
                if (e.SourceModelIndex > 0 || !IsEntityVisible(e)) continue;
                double t = RayBoxDistance(ro, rd, MarkerBoundsForEntity(e));
                if (t >= 0 && t < result.Distance)
                {
                    result.Distance = t;
                    result.ObjectId = null;
                    result.EntityId = e.Id;
                    result.FaceId = -1;
                    result.Point = (ro + rd * t).ToVector3();
                }
            }
        }
        return result;
    }

    private void PickSubObject(DVector3 ro, DVector3 rd, PickResult result)
    {
        var obj = SingleObject;
        if (obj == null || obj.Mesh.IsEmpty)
        {
            var any = PickObjectOnly(ro, rd);
            if (any != null) { result.ObjectId = any.ObjectId; result.Point = any.Point; result.FaceId = any.FaceId; result.Distance = any.Distance; }
            return;
        }
        // Transform the ray into object local space.
        DVector3 lo = obj.Transform.InverseApply(ro);
        DVector3 ldRaw = obj.Transform.InverseApply(ro + rd) - lo;
        double len = ldRaw.Length;
        if (len < 1e-9) return;
        DVector3 ld = ldRaw / len;
        var mesh = obj.Mesh;
        double bestFaceT = double.MaxValue;
        int bestFace = -1;
        double bestEdgeDist = double.MaxValue;
        int bestEdge = -1;
        double bestVertDist = double.MaxValue;
        int bestVert = -1;
        double along = 0; // local distance along ray for chosen feature
        for (int f = 0; f < mesh.FaceCount; f++)
        {
            var tris = mesh.TriangulateFace(f);
            foreach (var (a, b, c) in tris)
            {
                if (RayTriangle(lo, ld, mesh.Vertices[a].Position, mesh.Vertices[b].Position, mesh.Vertices[c].Position, out double t))
                {
                    if (t < bestFaceT) { bestFaceT = t; bestFace = f; }
                }
            }
        }
        if (bestFace < 0) return;
        DVector3 hitLocal = lo + ld * bestFaceT;
        along = bestFaceT;
        result.ObjectId = obj.Id;
        result.Point = obj.Transform.Apply(hitLocal).ToVector3();
        result.Distance = bestFaceT;
        if (SubMode == SubObjectMode.Face)
        {
            result.FaceId = bestFace;
            return;
        }
        if (SubMode == SubObjectMode.Edge)
        {
            for (int e = 0; e < mesh.Edges.Count; e++)
            {
                int he = mesh.Edges[e].HalfEdge;
                if (he < 0 || he >= mesh.HalfEdges.Count) continue;
                DVector3 p0 = mesh.Vertices[mesh.HalfEdges[he].Origin].Position;
                DVector3 p1 = mesh.Vertices[mesh.HalfEdgeDest(he)].Position;
                double d = PointSegmentDistance(hitLocal, p0, p1);
                if (d < bestEdgeDist) { bestEdgeDist = d; bestEdge = e; }
            }
            result.EdgeId = bestEdge;
            result.FaceId = bestFace;
        }
        else if (SubMode == SubObjectMode.Vertex)
        {
            for (int v = 0; v < mesh.VertexCount; v++)
            {
                double d = (mesh.Vertices[v].Position - hitLocal).Length;
                if (d < bestVertDist) { bestVertDist = d; bestVert = v; }
            }
            result.VertexId = bestVert;
            result.FaceId = bestFace;
        }
    }

    private PickResult? PickObjectOnly(DVector3 ro, DVector3 rd)
    {
        EnsureBvh();
        if (!_bvh.IsBuilt) return null;
        var hit = _bvh.Raycast(ro, rd, double.PositiveInfinity, idx => idx >= 0 && idx < _bvhObjects.Count && IsObjectVisible(_bvhObjects[idx]) && !IsObjectLocked(_bvhObjects[idx]));
        if (!hit.HasValue) return null;
        var o = _bvhObjects[hit.Value.ObjectId];
        return new PickResult { ObjectId = o.Id, Point = hit.Value.Point.ToVector3(), Distance = hit.Value.Distance, FaceId = FindFaceAtPoint(o, hit.Value.Point) };
    }

    public void HandlePick(PickResult pick, bool additive, bool frameOnDoubleClick = false)
    {
        if (SubMode != SubObjectMode.Object)
        {
            var single = SingleObject;
            if (single != null && pick.ObjectId == single.Id)
            {
                if (SubMode == SubObjectMode.Face && pick.FaceId >= 0)
                {
                    if (!additive) SelectedFaces.Clear();
                    if (!SelectedFaces.Add(pick.FaceId)) SelectedFaces.Remove(pick.FaceId);
                }
                else if (SubMode == SubObjectMode.Edge && pick.EdgeId >= 0)
                {
                    if (!additive) SelectedEdges.Clear();
                    if (!SelectedEdges.Add(pick.EdgeId) && additive) SelectedEdges.Remove(pick.EdgeId);
                }
                else if (SubMode == SubObjectMode.Vertex && pick.VertexId >= 0)
                {
                    if (!additive) SelectedVertices.Clear();
                    if (!SelectedVertices.Add(pick.VertexId) && additive) SelectedVertices.Remove(pick.VertexId);
                }
                return;
            }
            if (pick.ObjectId.HasValue)
            {
                // Clicking another object while in sub-object mode switches to it (object selection mode stays).
                Selection.Clear();
                Selection.Add(pick.ObjectId.Value);
                SelectedEntityId = null;
                SelectedFaces.Clear(); SelectedEdges.Clear(); SelectedVertices.Clear();
            }
            return;
        }

        if (pick.ObjectId.HasValue)
        {
            SelectObject(pick.ObjectId.Value, additive);
            return;
        }
        if (pick.EntityId.HasValue)
        {
            SelectEntity(pick.EntityId.Value, additive);
            return;
        }
        if (!additive) ClearSelection();
    }

    private static int FindFaceAtPoint(MapObject o, DVector3 worldPoint)
    {
        if (o.Mesh.IsEmpty) return -1;
        DVector3 local = o.Transform.InverseApply(worldPoint);
        var polys = o.Mesh.ToPolygons();
        int best = -1;
        double bestDist = 0.25;
        for (int f = 0; f < polys.Count; f++)
        {
            var pts = polys[f].Corners.Select(c => c.Position).ToList();
            var plane = DPlane.FromPolygon(pts);
            if (!plane.IsValid) continue;
            double d = Math.Abs(plane.SignedDistance(local));
            if (d > bestDist) continue;
            if (PointInPolygon(local, pts, plane.Normal))
            {
                bestDist = d;
                best = f;
            }
        }
        return best;
    }

    private static bool PointInPolygon(DVector3 p, List<DVector3> poly, DVector3 normal)
    {
        // Works for convex and star-shaped polygons: check that the point is on the same side of every edge relative to the normal.
        int n = poly.Count;
        for (int i = 0; i < n; i++)
        {
            DVector3 a = poly[i], b = poly[(i + 1) % n];
            DVector3 edge = b - a;
            if (edge.LengthSquared < 1e-12) continue;
            if (DVector3.Dot(DVector3.Cross(edge, p - a), normal) < -1e-6) return false;
        }
        return true;
    }

    private static double RayBoxDistance(DVector3 origin, DVector3 dir, DBounds box)
    {
        if (!box.IsValid) return -1;
        double tmin = 0, tmax = double.MaxValue;
        for (int axis = 0; axis < 3; axis++)
        {
            double o = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
            double d = axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z;
            double mn = axis == 0 ? box.Min.X : axis == 1 ? box.Min.Y : box.Min.Z;
            double mx = axis == 0 ? box.Max.X : axis == 1 ? box.Max.Y : box.Max.Z;
            if (Math.Abs(d) < 1e-12)
            {
                if (o < mn || o > mx) return -1;
                continue;
            }
            double t1 = (mn - o) / d, t2 = (mx - o) / d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tmin = Math.Max(tmin, t1);
            tmax = Math.Min(tmax, t2);
            if (tmin > tmax) return -1;
        }
        return tmin >= 0 ? tmin : -1;
    }

    private static bool RayTriangle(DVector3 o, DVector3 d, DVector3 a, DVector3 b, DVector3 c, out double t)
    {
        t = 0;
        DVector3 e1 = b - a, e2 = c - a;
        DVector3 p = DVector3.Cross(d, e2);
        double det = DVector3.Dot(e1, p);
        if (Math.Abs(det) < 1e-10) return false;
        double inv = 1.0 / det;
        DVector3 tv = o - a;
        double u = DVector3.Dot(tv, p) * inv;
        if (u < -1e-6 || u > 1 + 1e-6) return false;
        DVector3 q = DVector3.Cross(tv, e1);
        double v = DVector3.Dot(d, q) * inv;
        if (v < -1e-6 || u + v > 1 + 1e-6) return false;
        t = DVector3.Dot(e2, q) * inv;
        return t > 1e-5;
    }

    private static double PointSegmentDistance(DVector3 p, DVector3 a, DVector3 b)
    {
        DVector3 ab = b - a;
        double len2 = ab.LengthSquared;
        if (len2 < 1e-12) return (p - a).Length;
        double t = System.Math.Clamp(DVector3.Dot(p - a, ab) / len2, 0, 1);
        return (p - (a + ab * t)).Length;
    }
}
