using System.Globalization;
using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.SboxExport;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private string _outlinerFilter = "";
    private string _materialInput = "";
    private string _newKey = "";
    private string _newValue = "";
    private string _newLayerName = "";
    private float _extrudeDist = 32f;
    private float _insetAmount = 8f;
    private float _bevelWidth = 6f;
    private float _weldTolerance = 0.05f;
    private float _loopOffset = 0f;
    private int _loopAxis = 2;
    private bool _sliceKeepFront = true;
    private bool _sliceKeepBack = true;
    private int _uvProjectionIndex = 2;
    private int _uvJustifyIndex = 4;
    private float _uvTexW = 64f, _uvTexH = 64f;
    private float _uvScaleU = 1f, _uvScaleV = 1f, _uvShiftU = 0f, _uvShiftV = 0f, _uvRotation = 0f;
    private string _assetFilter = "";
    private int _assetExtIndex = 0;
    private string _assetSelected = "";
    private string _assetListKey = "";
    private readonly List<string> _assetFiles = new();
    private string _mountPath = "";
    private string _mountName = "";
    private int _mountKindIndex = 0;
    private bool _logAutoScroll = true;
    private bool _showAssetPreview = true;
    private List<SteamLibraryDetector.DetectedGame>? _detectedGames;

    private static readonly string[] AssetExtensions = { "", ".vmt", ".vtf", ".mdl", ".vvd", ".vtx", ".phy", ".txt" };
    private static readonly string[] AssetExtLabels = { "All files", ".vmt materials", ".vtf textures", ".mdl models", ".vvd vertices", ".vtx indices", ".phy collision", ".txt data" };
    private static readonly string[] MountKindLabels = { "VPK directory (game dir)", "Loose directory", "Addon directory", "GMA archive (.gma)" };
    private bool _showAllMounts;
    private static readonly string[] UvProjectionLabels = { "Face aligned", "Planar", "Box", "World" };

    // Cached outliner grouping (rebuilt when the filter or the document version changes) and small per-frame UI caches.
    private MapDocument? _outlinerCacheDoc;
    private long _outlinerCacheVersion = long.MinValue;
    private string _outlinerCacheFilter = "\u0001";
    private readonly List<(MapLayer Layer, List<MapObject> Objects, List<MapEntity> Entities)> _outlinerGroups = new();
    private readonly Dictionary<string, (int Objects, int Entities)> _layerCounts = new(StringComparer.OrdinalIgnoreCase);
    private MapObject? _triCountObject;
    private HalfEdgeMesh? _triCountMesh;
    private long _triCountRevision = long.MinValue;
    private int _triCountValue;
    private VirtualFileSystem? _vfsCountFor;
    private int _vfsCountLayers = -1;
    private int _vfsFileCount;
    private MapDocument? _boundsDoc;
    private long _boundsVersion = long.MinValue;
    private DBounds _docBounds;

    private static uint HexCol(float r, float g, float b, float a = 1f)
        => ((uint)Math.Clamp((int)(a * 255), 0, 255) << 24) | ((uint)Math.Clamp((int)(b * 255), 0, 255) << 16) | ((uint)Math.Clamp((int)(g * 255), 0, 255) << 8) | (uint)Math.Clamp((int)(r * 255), 0, 255);

    private static ImTextureRef TexRef(uint glTexture) => new(null, new ImTextureID((ulong)glTexture));

    private void DrawUi()
    {
        DrawViewportsWindow();
        DrawOutliner();
        DrawInspector();
        DrawTools();
        DrawLayers();
        DrawAssetBrowser();
        DrawMaterialRepairPanel();
        DrawLogicPanel();
        DrawLogPanel();
    }

    private void BeginDockPanel(string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
    {
        ImGui.SetNextWindowDockID(_dockId, ImGuiCond.FirstUseEver);
        ImGui.Begin(name, flags);
    }

    private void CheckboxEdit(string label, bool value, Action<bool> apply, string undoLabel)
    {
        bool v = value;
        bool changed = ImGui.Checkbox(label, ref v);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit(undoLabel);
        if (changed) { apply(v); _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();
    }

    // ------------------------------------------------------------------ Outliner

    /// <summary>Rebuilds the outliner grouping and the per-layer counts only when the filter or the document changed.</summary>
    private void EnsureOutlinerCache()
    {
        var doc = _state.Document;
        if (ReferenceEquals(_outlinerCacheDoc, doc) && _outlinerCacheVersion == _state.Version
            && string.Equals(_outlinerCacheFilter, _outlinerFilter, StringComparison.Ordinal)) return;
        _outlinerCacheDoc = doc;
        _outlinerCacheVersion = _state.Version;
        _outlinerCacheFilter = _outlinerFilter;
        _outlinerGroups.Clear();
        _layerCounts.Clear();
        string filter = _outlinerFilter;
        var objLists = new Dictionary<string, List<MapObject>>(StringComparer.OrdinalIgnoreCase);
        var entLists = new Dictionary<string, List<MapEntity>>(StringComparer.OrdinalIgnoreCase);
        var totalObjects = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totalEntities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in doc.Objects)
        {
            totalObjects[o.Layer] = totalObjects.TryGetValue(o.Layer, out int n) ? n + 1 : 1;
            if (filter.Length > 0 && !o.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!objLists.TryGetValue(o.Layer, out var list)) objLists[o.Layer] = list = new List<MapObject>();
            list.Add(o);
        }
        foreach (var e in doc.Entities)
        {
            totalEntities[e.Layer] = totalEntities.TryGetValue(e.Layer, out int n) ? n + 1 : 1;
            if (filter.Length > 0 && !e.ClassName.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (!entLists.TryGetValue(e.Layer, out var list)) entLists[e.Layer] = list = new List<MapEntity>();
            list.Add(e);
        }
        foreach (var layer in doc.Layers)
        {
            totalObjects.TryGetValue(layer.Name, out int oc);
            totalEntities.TryGetValue(layer.Name, out int ec);
            _layerCounts[layer.Name] = (oc, ec);
            objLists.TryGetValue(layer.Name, out var ol);
            entLists.TryGetValue(layer.Name, out var el);
            _outlinerGroups.Add((layer, ol ?? new List<MapObject>(), el ?? new List<MapEntity>()));
        }
    }

    private void DrawOutliner()
    {
        BeginDockPanel("Outliner");
        var io = ImGui.GetIO();
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputText("##outliner_filter", ref _outlinerFilter, 128);
        ImGui.TextDisabled($"{_state.Document.Objects.Count} objects | {_state.Document.Entities.Count} entities");
        ImGui.Separator();
        EnsureOutlinerCache();
        float rowHeight = MathF.Ceiling(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y);
        float rowItemHeight = MathF.Ceiling(ImGui.GetFrameHeight());
        if (ImGui.BeginChild("outliner_list", new Vector2(0, 0), ImGuiChildFlags.Borders))
        {
            foreach (var (layer, objs, ents) in _outlinerGroups)
            {
                if (objs.Count == 0 && ents.Count == 0 && _outlinerFilter.Length > 0) continue;
                ImGui.PushID("layer_" + layer.Name);
                bool vis = layer.Visible; bool locked = layer.Locked;
                if (ImGui.Checkbox("##layervis", ref vis)) _state.Edit("Toggle layer visibility", () => { layer.Visible = vis; }, meshChanged: false);
                ImGui.SameLine();
                string header = $"{layer.Name}  ({objs.Count + ents.Count})";
                bool open = ImGui.CollapsingHeader(header + "###layerheader", layer.Visible ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.Selected);
                if (open)
                {
                    // Only the rows inside the visible scroll window are submitted, so thousands of objects cost nothing.
                    if (objs.Count > 0)
                    {
                        var clipper = new ImGuiListClipper();
                        clipper.Begin(objs.Count, rowHeight);
                        while (clipper.Step())
                        {
                            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd && i < objs.Count; i++)
                            {
                                var o = objs[i];
                                ImGui.PushID(o.Id.ToString());
                                bool ov = o.Visible;
                                if (ImGui.Checkbox("##vis", ref ov)) _state.Edit("Toggle object visibility", () => { DocumentObject(o.Id)!.Visible = ov; }, meshChanged: false);
                                ImGui.SameLine();
                                bool selected = _state.Selection.Contains(o.Id);
                                string suffix = o.Kind switch
                                {
                                    MapObjectKind.StaticProp => "  [prop]",
                                    MapObjectKind.Displacement => "  [disp]",
                                    MapObjectKind.Trigger => "  [trigger]",
                                    MapObjectKind.BrushEntity => "  [brush]",
                                    _ => "",
                                };
                                if (ImGui.Selectable(o.Name + suffix, selected, ImGuiSelectableFlags.AllowDoubleClick, new Vector2(0, rowItemHeight)))
                                {
                                    _state.SelectObject(o.Id, io.KeyCtrl || io.KeyShift);
                                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) FrameObjectOnViewport(o.Id);
                                }
                                if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) _state.SelectObject(o.Id, false);
                                ImGui.PopID();
                            }
                        }
                        clipper.End();
                    }
                    if (ents.Count > 0)
                    {
                        var clipper = new ImGuiListClipper();
                        clipper.Begin(ents.Count, rowHeight);
                        while (clipper.Step())
                        {
                            for (int i = clipper.DisplayStart; i < clipper.DisplayEnd && i < ents.Count; i++)
                            {
                                var e = ents[i];
                                ImGui.PushID(e.Id.ToString());
                                string label = $"{e.ClassName}  -> {e.MappedClass}";
                                if (e.TargetName.Length > 0) label += $"  '{e.TargetName}'";
                                if (ImGui.Selectable(label, _state.SelectedEntityId == e.Id, ImGuiSelectableFlags.None, new Vector2(0, rowItemHeight)))
                                {
                                    _state.SelectEntity(e.Id, io.KeyCtrl || io.KeyShift);
                                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) FrameObjectOnViewport(Guid.Empty);
                                }
                                ImGui.PopID();
                            }
                        }
                        clipper.End();
                    }
                    if (objs.Count == 0 && ents.Count == 0) ImGui.TextDisabled("  (empty)");
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
        ImGui.End();
    }

    private MapObject? DocumentObject(Guid id) => _state.Document.FindObject(id);

    // ------------------------------------------------------------------ Inspector

    private void DrawInspector()
    {
        BeginDockPanel("Inspector");
        var obj = _state.SingleObject;
        var ent = _state.SelectedEntity;
        if (obj != null) DrawObjectInspector(obj);
        else if (ent != null) DrawEntityInspector(ent);
        else if (_state.Selection.Count > 1) DrawMultiSelectionInspector();
        else DrawDocumentInspector();
        ImGui.End();
    }

    private void DrawObjectInspector(MapObject obj)
    {
        ImGui.SeparatorText(obj.Kind + " object");
        string name = obj.Name;
        bool nameChanged = ImGui.InputText("Name", ref name, 128);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Rename object");
        if (nameChanged) { obj.Name = name; _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

        if (ImGui.BeginCombo("Layer", obj.Layer))
        {
            foreach (var layer in _state.Document.Layers)
            {
                if (!ImGui.Selectable(layer.Name, string.Equals(layer.Name, obj.Layer, StringComparison.OrdinalIgnoreCase))) continue;
                string target = layer.Name;
                _state.Edit("Change layer", () => DocumentObject(obj.Id)!.Layer = target, meshChanged: false);
            }
            ImGui.EndCombo();
        }
        CheckboxEdit("Visible", obj.Visible, v => DocumentObject(obj.Id)!.Visible = v, "Toggle object visibility");
        ImGui.SameLine();
        CheckboxEdit("Locked", obj.Locked, v => DocumentObject(obj.Id)!.Locked = v, "Toggle object lock");

        if (ImGui.CollapsingHeader("Transform", ImGuiTreeNodeFlags.DefaultOpen))
        {
            Vector3 pos = obj.Transform.Position;
            bool posChanged = ImGui.DragFloat3("Position", ref pos, 1f);
            if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Move object");
            if (posChanged) { obj.Transform = obj.Transform.WithPosition(pos); _state.ApplyLiveChange(); }
            if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

            var angles = SourceAngles.FromQuaternion(obj.Transform.Rotation);
            Vector3 rot = new(angles.Pitch, angles.Yaw, angles.Roll);
            bool rotChanged = ImGui.DragFloat3("Rotation (P/Y/R)", ref rot, 0.5f);
            if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Rotate object");
            if (rotChanged)
            {
                obj.Transform = new Transform3D(obj.Transform.Position, SourceAngles.ToQuaternion(new SourceAngles(rot.X, rot.Y, rot.Z)), obj.Transform.Scale);
                _state.ApplyLiveChange();
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

            Vector3 scl = obj.Transform.Scale;
            bool sclChanged = ImGui.DragFloat3("Scale", ref scl, 0.01f, 0.001f, 1000f);
            if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Scale object");
            if (sclChanged)
            {
                scl = new Vector3(MathF.Abs(scl.X) < 1e-3f ? 1e-3f : scl.X, MathF.Abs(scl.Y) < 1e-3f ? 1e-3f : scl.Y, MathF.Abs(scl.Z) < 1e-3f ? 1e-3f : scl.Z);
                obj.Transform = new Transform3D(obj.Transform.Position, obj.Transform.Rotation, scl);
                _state.ApplyLiveChange();
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();
            if (ImGui.SmallButton("Reset rotation")) _state.Edit("Reset rotation", () => DocumentObject(obj.Id)!.Transform = new Transform3D(DocumentObject(obj.Id)!.Transform.Position, Quaternion.Identity, DocumentObject(obj.Id)!.Transform.Scale), meshChanged: false);
            ImGui.SameLine();
            if (ImGui.SmallButton("Reset scale")) _state.Edit("Reset scale", () => DocumentObject(obj.Id)!.Transform = new Transform3D(DocumentObject(obj.Id)!.Transform.Position, DocumentObject(obj.Id)!.Transform.Rotation, Vector3.One), meshChanged: false);
        }

        if (ImGui.CollapsingHeader("Mesh", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var mesh = obj.Mesh;
            if (mesh.IsEmpty)
            {
                ImGui.TextDisabled("No mesh (placeholder object).");
                if (obj.Kind == MapObjectKind.StaticProp)
                {
                    ImGui.TextWrapped("Model: " + (obj.Tags.TryGetValue("model", out string? mdl) ? mdl : obj.SourceMaterial));
                    ImGui.TextWrapped("Target asset: " + obj.AssetPath);
                }
            }
            else
            {
                if (!ReferenceEquals(_triCountObject, obj) || !ReferenceEquals(_triCountMesh, mesh) || _triCountRevision != _state.MeshRevision)
                {
                    int triTotal = 0;
                    for (int f = 0; f < mesh.FaceCount; f++) triTotal += mesh.TriangulateFace(f).Count;
                    _triCountObject = obj; _triCountMesh = mesh; _triCountRevision = _state.MeshRevision; _triCountValue = triTotal;
                }
                ImGui.Text($"{mesh.VertexCount} verts | {mesh.EdgeCount} edges | {mesh.FaceCount} faces | {_triCountValue} tris");
                var b = mesh.Bounds;
                if (b.IsValid)
                    ImGui.TextDisabled(string.Format(CultureInfo.InvariantCulture, "Local bounds: ({0:0.#}, {1:0.#}, {2:0.#}) .. ({3:0.#}, {4:0.#}, {5:0.#})", b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z));
                ImGui.Spacing();
                ImGui.TextDisabled("Materials");
                foreach (string mat in mesh.Materials.ToList())
                {
                    ImGui.PushID("mat_" + mat);
                    string key = "mat:" + mat.ToLowerInvariant();
                    if (_renderer.Textures.TryGet(key, () => EditorServices.LoadMaterialRgba(_state.Vfs, mat), out uint tex))
                    {
                        ImGui.Image(TexRef(tex), new Vector2(42, 42), new Vector2(0, 1), new Vector2(1, 0));
                        ImGui.SameLine();
                    }
                    ImGui.BeginGroup();
                    ImGui.TextUnformatted(mat);
                    ImGui.TextDisabled(_state.Vfs != null && _state.Vfs.Exists("materials/" + VmtLoader.NormalizeMaterialId(mat) + ".vmt") ? "source VMT found in VFS" : "no source material (shaded grey)");
                    ImGui.EndGroup();
                    ImGui.PopID();
                }
                ImGui.SetNextItemWidth(-1f);
                if (_materialInput.Length == 0) _materialInput = mesh.Materials.FirstOrDefault() ?? "";
                ImGui.InputText("##material_override", ref _materialInput, 256);
                if (ImGui.Button("Apply material to object"))
                {
                    string m = _materialInput;
                    if (_state.ApplyMeshEdit("Set object material", (o, me) => me.SetFaceMaterial(Enumerable.Range(0, me.FaceCount).ToArray(), m)))
                        _state.Info("Material set to " + m);
                }
                ImGui.SameLine();
                if (ImGui.Button("Coplanar dissolve")) _state.ApplyMeshEdit("Dissolve coplanar faces", (o, me) => me.DissolveCoplanarFaces(0.5, 0.05, null, true));
            }
            string asset = obj.AssetPath;
            if (!string.IsNullOrWhiteSpace(asset)) ImGui.TextWrapped("Asset path: " + asset);
            if (!string.IsNullOrWhiteSpace(obj.SourceMaterial)) ImGui.TextWrapped("Source material: " + obj.SourceMaterial);
        }

        if (obj.Tags.Count > 0 && ImGui.CollapsingHeader("Tags"))
        {
            foreach (var kv in obj.Tags) ImGui.TextUnformatted($"{kv.Key} = {kv.Value}");
        }
        if ((obj.SourceBrushIndex >= 0 || obj.SourceFaceIndex >= 0 || obj.SourceModelIndex >= 0) && ImGui.CollapsingHeader("Source info"))
        {
            if (obj.SourceBrushIndex >= 0) ImGui.Text($"Source brush: {obj.SourceBrushIndex}");
            if (obj.SourceFaceIndex >= 0) ImGui.Text($"Source face: {obj.SourceFaceIndex} (displacement parent)");
            if (obj.SourceModelIndex >= 0) ImGui.Text($"Source model: *{obj.SourceModelIndex}");
        }
    }

    private void DrawEntityInspector(MapEntity ent)
    {
        ImGui.SeparatorText("Entity");
        ImGui.TextUnformatted(ent.ClassName);
        ImGui.SameLine();
        ImGui.TextDisabled("-> " + (string.IsNullOrEmpty(ent.MappedClass) ? "(unmapped)" : ent.MappedClass));
        if (ent.Layer.Length > 0) ImGui.TextDisabled("Layer: " + ent.Layer);
        if (ent.Tags.TryGetValue("mapping_note", out string? note) && note.Length > 0) ImGui.TextWrapped(note);

        Vector3 pos = ent.Origin;
        bool posChanged = ImGui.DragFloat3("Origin", ref pos, 1f);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Move entity");
        if (posChanged) { ent.Origin = pos; _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

        SourceAngles angles = ent.Angles;
        Vector3 rot = new(angles.Pitch, angles.Yaw, angles.Roll);
        bool rotChanged = ImGui.DragFloat3("Angles (P/Y/R)", ref rot, 0.5f);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Rotate entity");
        if (rotChanged) { ent.Angles = new SourceAngles(rot.X, rot.Y, rot.Z); _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

        ImGui.SeparatorText("Key-values");
        string? removeKey = null;
        var keyValues = ent.KeyValues.ToList();
        for (int kvIndex = 0; kvIndex < keyValues.Count; kvIndex++)
        {
            var kv = keyValues[kvIndex];
            ImGui.PushID(kvIndex);
            ImGui.TextUnformatted(kv.Key);
            ImGui.SameLine(150f);
            ImGui.SetNextItemWidth(-28f);
            string val = kv.Value;
            bool changed = ImGui.InputText("##val", ref val, 512);
            if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Edit entity key");
            if (changed) { kv.Value = val; _state.ApplyLiveChange(); }
            if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();
            ImGui.SameLine();
            if (ImGui.SmallButton("x")) removeKey = kv.Key;
            ImGui.PopID();
        }
        if (removeKey != null)
        {
            string key = removeKey;
            _state.Edit("Remove entity key", () => _state.SelectedEntity?.Remove(key), meshChanged: false);
        }
        ImGui.SetNextItemWidth(120f);
        ImGui.InputText("##newkey", ref _newKey, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-70f);
        ImGui.InputText("##newvalue", ref _newValue, 256);
        ImGui.SameLine();
        if (ImGui.Button("Add") && _newKey.Trim().Length > 0)
        {
            string k = _newKey.Trim(), v = _newValue;
            _state.Edit("Add entity key", () => _state.SelectedEntity?.Add(k, v), meshChanged: false);
            _newKey = ""; _newValue = "";
        }

        if (ent.Connections.Count > 0)
        {
            ImGui.SeparatorText("Connections");
            foreach (var c in ent.Connections) ImGui.TextWrapped(c.ToString());
        }
        if (ent.SourceModelIndex > 0) ImGui.Text($"Brush model: *{ent.SourceModelIndex}");
        if (ent.Tags.Count > 0 && ImGui.CollapsingHeader("Entity tags"))
        {
            foreach (var kv in ent.Tags) ImGui.TextUnformatted($"{kv.Key} = {kv.Value}");
        }
    }

    private void DrawMultiSelectionInspector()
    {
        ImGui.SeparatorText($"{_state.Selection.Count} objects selected");
        foreach (var o in _state.SelectedObjects.Take(24)) ImGui.BulletText($"{o.Name} ({o.Kind})");
        if (_state.Selection.Count > 24) ImGui.TextDisabled("...");
        ImGui.Spacing();
        if (ImGui.Button("Duplicate")) _state.DuplicateSelection();
        ImGui.SameLine();
        if (ImGui.Button("Delete")) _state.DeleteSelection();
        ImGui.SameLine();
        if (ImGui.Button("Frame")) FrameSelection();
        ImGui.SeparatorText("CSG (first two objects)");
        if (ImGui.Button("Union")) _state.ApplyCsg("Union");
        ImGui.SameLine();
        if (ImGui.Button("Subtract")) _state.ApplyCsg("Subtract");
        ImGui.SameLine();
        if (ImGui.Button("Intersect")) _state.ApplyCsg("Intersect");
    }

    private void DrawDocumentInspector()
    {
        var doc = _state.Document;
        ImGui.SeparatorText("Document");
        string name = doc.Name;
        bool nChanged = ImGui.InputText("Name", ref name, 128);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Rename document");
        if (nChanged) { doc.Name = name; _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();
        string mapName = doc.MapName;
        bool mChanged = ImGui.InputText("Map name", ref mapName, 128);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Rename map");
        if (mChanged) { doc.MapName = mapName; _state.ApplyLiveChange(); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();
        string ident = doc.Settings.AddonIdent;
        bool iChanged = ImGui.InputText("Addon ident", ref ident, 96);
        if (ImGui.IsItemActivated()) _state.BeginFieldEdit("Change addon ident");
        if (iChanged) { doc.Settings.AddonIdent = ident; _state.ApplyLiveChange(false); }
        if (ImGui.IsItemDeactivatedAfterEdit()) _state.CommitFieldEdit();

        ImGui.SeparatorText("Statistics");
        ImGui.Text($"{doc.Objects.Count} objects, {doc.Entities.Count} entities, {doc.Layers.Count} layers");
        // World bounds and the VFS file count are expensive; cache them instead of recomputing every frame.
        if (!ReferenceEquals(_boundsDoc, doc) || _boundsVersion != _state.Version)
        {
            _boundsDoc = doc; _boundsVersion = _state.Version; _docBounds = doc.WorldBounds;
        }
        var b = _docBounds;
        if (b.IsValid)
            ImGui.Text(string.Format(CultureInfo.InvariantCulture, "World bounds: ({0:0} {1:0} {2:0}) .. ({3:0} {4:0} {5:0})", b.Min.X, b.Min.Y, b.Min.Z, b.Max.X, b.Max.Y, b.Max.Z));
        ImGui.Text($"Skybox: {SboxExporter.FindSkyName(doc)}   scale {doc.SkyboxScale:0.#}");
        ImGui.Text($"History: {_state.Undo.UndoCount} undo / {_state.Undo.RedoCount} redo");
        var vfs = _state.Vfs;
        if (vfs != null)
        {
            if (!ReferenceEquals(_vfsCountFor, vfs) || _vfsCountLayers != vfs.Count)
            {
                _vfsCountFor = vfs; _vfsCountLayers = vfs.Count; _vfsFileCount = vfs.EnumerateAllFiles().Count();
            }
            ImGui.Text($"VFS: {vfs.Count} layers, {_vfsFileCount} files");
        }
        ImGui.Spacing();
        if (ImGui.Button("Frame all viewports")) FrameAll();
        ImGui.SameLine();
        if (ImGui.Button("Create sample scene")) Schedule(() => ConfirmDiscard("Sample scene", () => _state.CreateSampleScene()));
        ImGui.Spacing();
        ImGui.TextDisabled("Select an object or entity in the Outliner or a viewport to inspect it.");
        if (doc.Bookmarks.Count > 0)
        {
            ImGui.SeparatorText("Camera bookmarks");
            foreach (var bm in doc.Bookmarks.ToList())
            {
                if (ImGui.SmallButton(bm.Name)) { _cameras[0].Target = bm.Position + Vector3.Transform(new Vector3(bm.Fov > 0 ? 640 : 640, 0, 0), SourceAngles.ToQuaternion(new SourceAngles(0, bm.Yaw, 0))); _cameras[0].YawDeg = bm.Yaw; _cameras[0].PitchDeg = bm.Pitch; }
            }
        }
    }

    // ------------------------------------------------------------------ Tools

    private int[] TargetFaces(HalfEdgeMesh mesh) =>
        _state.SelectedFaces.Count > 0 ? _state.SelectedFaces.Where(f => f >= 0 && f < mesh.FaceCount).ToArray() : Enumerable.Range(0, mesh.FaceCount).ToArray();

    private void DrawTools()
    {
        BeginDockPanel("Tools");
        DrawSculptPanelSection();
        var obj = _state.SingleObject;
        ImGui.TextDisabled("Sub-object mode");
        foreach (var mode in new[] { SubObjectMode.Object, SubObjectMode.Face, SubObjectMode.Edge, SubObjectMode.Vertex })
        {
            if (mode != SubObjectMode.Object) ImGui.SameLine();
            if (ImGui.Button((_state.SubMode == mode ? "[" : "") + mode + (_state.SubMode == mode ? "]" : ""))) _state.SetSubMode(mode);
        }
        if (_state.SubMode != SubObjectMode.Object)
            ImGui.TextDisabled("Click in a viewport to pick " + _state.SubMode.ToString().ToLowerInvariant() + "s on the selected object (Ctrl/Shift adds).");
        if (obj == null)
        {
            ImGui.Separator();
            ImGui.TextWrapped("Select exactly one mesh object to use modeling and UV tools.");
        }
        else
        {
            ImGui.Separator();
            ImGui.Text($"{obj.Name}: {_state.SelectedFaces.Count} faces, {_state.SelectedEdges.Count} edges, {_state.SelectedVertices.Count} vertices selected");
            if (ImGui.SmallButton("All faces")) { _state.SelectedFaces.Clear(); for (int i = 0; i < obj.Mesh.FaceCount; i++) _state.SelectedFaces.Add(i); }
            ImGui.SameLine();
            if (ImGui.SmallButton("Clear sub-selection")) { _state.SelectedFaces.Clear(); _state.SelectedEdges.Clear(); _state.SelectedVertices.Clear(); }

            if (ImGui.CollapsingHeader("Mesh editing", ImGuiTreeNodeFlags.DefaultOpen))
            {
                ImGui.SetNextItemWidth(110f);
                ImGui.DragFloat("Extrude dist", ref _extrudeDist, 1f, -2048f, 2048f);
                ImGui.SameLine();
                if (ImGui.Button("Extrude faces") && _state.SelectedFaces.Count > 0)
                {
                    int[] faces = _state.SelectedFaces.ToArray();
                    float d = _extrudeDist;
                    int[] created = Array.Empty<int>();
                    if (_state.ApplyMeshEdit("Extrude faces", (o, m) => created = m.ExtrudeFaces(faces, d)))
                    {
                        _state.SelectedFaces.Clear();
                        _state.SelectedFaces.UnionWith(created);
                    }
                }
                ImGui.SetNextItemWidth(110f);
                ImGui.DragFloat("Inset amount", ref _insetAmount, 0.5f, 0f, 1024f);
                ImGui.SameLine();
                if (ImGui.Button("Inset faces") && _state.SelectedFaces.Count > 0)
                {
                    int[] faces = _state.SelectedFaces.ToArray();
                    float a = _insetAmount;
                    int[] created = Array.Empty<int>();
                    if (_state.ApplyMeshEdit("Inset faces", (o, m) => created = m.InsetFaces(faces, a)))
                    {
                        _state.SelectedFaces.Clear();
                        _state.SelectedFaces.UnionWith(created);
                    }
                }
                ImGui.SetNextItemWidth(110f);
                ImGui.DragFloat("Bevel width", ref _bevelWidth, 0.5f, 0.01f, 512f);
                ImGui.SameLine();
                if (ImGui.Button("Bevel edges") && _state.SelectedEdges.Count > 0)
                {
                    int[] edges = _state.SelectedEdges.ToArray();
                    float w = _bevelWidth;
                    _state.ApplyMeshEdit("Bevel edges", (o, m) => m.BevelEdges(edges, w, 1));
                    _state.SelectedEdges.Clear();
                }
                ImGui.SetNextItemWidth(110f);
                ImGui.DragFloat("Weld tolerance", ref _weldTolerance, 0.005f, 0.0001f, 10f, "%.4f");
                ImGui.SameLine();
                if (ImGui.Button("Weld vertices"))
                {
                    int[] verts = _state.SelectedVertices.Count > 0 ? _state.SelectedVertices.ToArray() : Array.Empty<int>();
                    double tol = _weldTolerance;
                    _state.ApplyMeshEdit("Weld vertices", (o, m) => m.WeldVertices(verts.Length > 0 ? verts : null, tol));
                    _state.SelectedVertices.Clear();
                }
                if (ImGui.Button("Collapse selected edge") && _state.SelectedEdges.Count == 1)
                {
                    int e = _state.SelectedEdges.First();
                    _state.ApplyMeshEdit("Collapse edge", (o, m) => m.CollapseEdge(e));
                    _state.SelectedEdges.Clear();
                }
                ImGui.SameLine();
                if (ImGui.Button("Flip normals")) _state.ApplyMeshEdit("Flip normals", (o, m) => m.FlipNormals());
                if (ImGui.Button("Dissolve coplanar"))
                {
                    int[] faces = _state.SelectedFaces.Count > 0 ? _state.SelectedFaces.ToArray() : Array.Empty<int>();
                    bool ok = _state.ApplyMeshEdit("Dissolve coplanar faces", (o, m) => m.DissolveCoplanarFaces(0.5, 0.05, faces.Length > 0 ? faces : null, true));
                    if (ok) { _state.SelectedFaces.Clear(); _state.SelectedEdges.Clear(); }
                }

                ImGui.SeparatorText("Loop cut / slice");
                ImGui.SetNextItemWidth(90f);
                if (ImGui.BeginCombo("Axis", _loopAxis == 0 ? "X" : _loopAxis == 1 ? "Y" : "Z"))
                {
                    if (ImGui.Selectable("X", _loopAxis == 0)) _loopAxis = 0;
                    if (ImGui.Selectable("Y", _loopAxis == 1)) _loopAxis = 1;
                    if (ImGui.Selectable("Z", _loopAxis == 2)) _loopAxis = 2;
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                ImGui.SetNextItemWidth(110f);
                ImGui.DragFloat("Plane offset", ref _loopOffset, 1f, -8192f, 8192f);
                if (ImGui.Button("Loop cut"))
                {
                    var n = _loopAxis == 0 ? DVector3.UnitX : _loopAxis == 1 ? DVector3.UnitY : DVector3.UnitZ;
                    var pl = new DPlane(n, _loopOffset);
                    _state.ApplyMeshEdit("Loop cut", (o, m) => m.AddLoopCut(pl));
                    _state.SelectedFaces.Clear(); _state.SelectedEdges.Clear(); _state.SelectedVertices.Clear();
                }
                ImGui.SameLine();
                if (ImGui.Button("Slice mesh"))
                {
                    var n = _loopAxis == 0 ? DVector3.UnitX : _loopAxis == 1 ? DVector3.UnitY : DVector3.UnitZ;
                    var pl = new DPlane(n, _loopOffset);
                    bool kf = _sliceKeepFront, kb = _sliceKeepBack;
                    _state.ApplyMeshEdit("Slice mesh", (o, m) => o.Mesh = m.SlicePlane(pl, kf, kb, true));
                    _state.SelectedFaces.Clear(); _state.SelectedEdges.Clear(); _state.SelectedVertices.Clear();
                }
                ImGui.SameLine();
                ImGui.Checkbox("Front", ref _sliceKeepFront);
                ImGui.SameLine();
                ImGui.Checkbox("Back", ref _sliceKeepBack);
            }

            if (ImGui.CollapsingHeader("UV tools", ImGuiTreeNodeFlags.DefaultOpen))
            {
                if (ImGui.BeginCombo("Projection", UvProjectionLabels[_uvProjectionIndex]))
                {
                    for (int i = 0; i < UvProjectionLabels.Length; i++)
                        if (ImGui.Selectable(UvProjectionLabels[i], _uvProjectionIndex == i)) _uvProjectionIndex = i;
                    ImGui.EndCombo();
                }
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Tex W", ref _uvTexW, 1f, 1f, 4096f); ImGui.SameLine();
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Tex H", ref _uvTexH, 1f, 1f, 4096f);
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Scale U", ref _uvScaleU, 0.01f, 0.01f, 100f); ImGui.SameLine();
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Scale V", ref _uvScaleV, 0.01f, 0.01f, 100f);
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Shift U", ref _uvShiftU, 0.01f, -100f, 100f); ImGui.SameLine();
                ImGui.SetNextItemWidth(80f); ImGui.DragFloat("Shift V", ref _uvShiftV, 0.01f, -100f, 100f);
                ImGui.SetNextItemWidth(90f); ImGui.DragFloat("Rotation", ref _uvRotation, 0.5f, -360f, 360f);
                if (ImGui.Button("Project UV"))
                {
                    var mode = (UvProjectionMode)_uvProjectionIndex;
                    float tw = _uvTexW, th = _uvTexH, su = _uvScaleU, sv = _uvScaleV, shu = _uvShiftU, shv = _uvShiftV, rot = _uvRotation;
                    _state.ApplyMeshEdit("Project UV", (o, m) => m.ProjectUV(TargetFaces(m), mode, tw, th, su, sv, shu, shv, rot));
                }
                ImGui.SameLine();
                if (ImGui.Button("Fit UV")) _state.ApplyMeshEdit("Fit UV", (o, m) => m.FitUV(TargetFaces(m)));
                if (ImGui.BeginCombo("Justify", ((UvJustifyMode)_uvJustifyIndex).ToString()))
                {
                    foreach (var jm in Enum.GetValues<UvJustifyMode>())
                        if (ImGui.Selectable(jm.ToString(), (int)jm == _uvJustifyIndex)) _uvJustifyIndex = (int)jm;
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                if (ImGui.Button("Apply justify"))
                {
                    var jm = (UvJustifyMode)_uvJustifyIndex;
                    _state.ApplyMeshEdit("Justify UV", (o, m) => m.JustifyUV(TargetFaces(m), jm));
                }
                if (_state.SelectedFaces.Count > 0 && ImGui.Button("Set material on selected faces"))
                {
                    string mat = _materialInput;
                    if (mat.Trim().Length > 0)
                    {
                        int[] faces = _state.SelectedFaces.ToArray();
                        _state.ApplyMeshEdit("Set face material", (o, m) => m.SetFaceMaterial(faces, mat));
                    }
                    else ImGui.TextDisabled("Enter a material in the Inspector first.");
                }
            }
        }

        ImGui.SeparatorText("CSG booleans");
        var csgObjs = _state.SelectedObjects.Where(o => !o.Mesh.IsEmpty).ToList();
        if (csgObjs.Count >= 2)
            ImGui.TextWrapped($"A: {csgObjs[0].Name}   B: {csgObjs[1].Name}");
        else
            ImGui.TextDisabled("Select two mesh objects in the Outliner or viewports (Ctrl+click).");
        if (ImGui.Button("Union") && csgObjs.Count >= 2) _state.ApplyCsg("Union");
        ImGui.SameLine();
        if (ImGui.Button("Subtract") && csgObjs.Count >= 2) _state.ApplyCsg("Subtract");
        ImGui.SameLine();
        if (ImGui.Button("Intersect") && csgObjs.Count >= 2) _state.ApplyCsg("Intersect");

        ImGui.SeparatorText("Create primitive");
        Vector3 spawn = _cameras[_activeViewport].Target;
        spawn = new Vector3(MathF.Round(spawn.X / 16f) * 16f, MathF.Round(spawn.Y / 16f) * 16f, MathF.Max(0, MathF.Round(spawn.Z / 16f) * 16f));
        ImGui.TextDisabled(string.Format(CultureInfo.InvariantCulture, "Spawn at ({0:0}, {1:0}, {2:0}) - the active viewport target", spawn.X, spawn.Y, spawn.Z));
        foreach (PrimitiveKind kind in Enum.GetValues<PrimitiveKind>())
        {
            if (kind != PrimitiveKind.Box) ImGui.SameLine();
            if (ImGui.Button(kind.ToString())) _state.AddPrimitive(kind, spawn);
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ Layers

    private void DrawLayers()
    {
        BeginDockPanel("Layers");
        var doc = _state.Document;
        EnsureOutlinerCache();
        foreach (var layer in doc.Layers.ToList())
        {
            ImGui.PushID("layerrow_" + layer.Name);
            bool vis = layer.Visible, locked = layer.Locked;
            if (ImGui.Checkbox("##vis", ref vis)) _state.Edit("Toggle layer visibility", () => layer.Visible = vis, meshChanged: false);
            ImGui.SameLine();
            if (ImGui.Checkbox("##lock", ref locked)) _state.Edit("Toggle layer lock", () => layer.Locked = locked, meshChanged: false);
            ImGui.SameLine();
            _layerCounts.TryGetValue(layer.Name, out var counts);
            ImGui.TextUnformatted($"{layer.Name}  ({counts.Objects + counts.Entities})");
            ImGui.SameLine(ImGui.GetWindowWidth() - 42f);
            if (ImGui.SmallButton("x")) _state.RemoveLayer(layer.Name);
            ImGui.PopID();
        }
        ImGui.Separator();
        ImGui.SetNextItemWidth(-72f);
        ImGui.InputText("##newlayer", ref _newLayerName, 64);
        ImGui.SameLine();
        if (ImGui.Button("Add layer") && _newLayerName.Trim().Length > 0)
        {
            _state.AddLayer(_newLayerName.Trim());
            _newLayerName = "";
        }
        ImGui.TextDisabled("First checkbox: visible. Second: locked.");
        ImGui.End();
    }

    // ------------------------------------------------------------------ Asset browser

    private void OnVfsChanged()
    {
        _assetListKey = "";
        _assetSelected = "";
        InvalidateAssetCaches();
    }

    private void DrawAssetBrowser()
    {
        BeginDockPanel("Asset Browser");
        var vfs = _state.Vfs;
        if (ImGui.CollapsingHeader("Content & mounts", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var autoMounts = _state.AutoMounts;
            if (!_state.AutoMountScanned || autoMounts.Count == 0)
            {
                ImGui.TextWrapped("Mount every Source 1 game, Garry's Mod addon and Workshop item installed on this PC. Maps then resolve their materials and models automatically.");
                if (ImGui.Button("Scan Steam content", new Vector2(170, 0)))
                {
                    var scan = _state.ScanAutoMounts();
                    OnVfsChanged();
                    if (scan.Mounts > 0) _state.Success($"Mounted {scan.Mounts} content source(s).");
                }
                ImGui.SameLine();
                ImGui.TextDisabled("games, addons, .gma archives, workshop");
            }
            else
            {
                foreach (var group in autoMounts.GroupBy(m => m.Game).OrderByDescending(g => g.Max(m => m.Priority)))
                {
                    ImGui.PushID("autogroup_" + group.Key);
                    bool v = group.All(m => m.Enabled);
                    if (ImGui.Checkbox("##grp", ref v))
                    {
                        bool on = v;
                        foreach (var m in group) m.Enabled = on;
                        _state.RebuildVfs();
                        OnVfsChanged();
                    }
                    ImGui.SameLine();
                    ImGui.TextUnformatted(group.Key);
                    ImGui.SameLine();
                    ImGui.TextDisabled($"({group.Count()})");
                    ImGui.PopID();
                }
                if (ImGui.Button("Rescan Steam content")) { _state.ScanAutoMounts(); OnVfsChanged(); }
                ImGui.SameLine();
                if (ImGui.Button(_showAllMounts ? "Hide content sources" : "Show content sources")) _showAllMounts = !_showAllMounts;
                ImGui.SameLine();
                ImGui.TextDisabled($"{vfs?.Count ?? 0} VFS layers");
                if (_showAllMounts)
                {
                    if (ImGui.BeginChild("automounts_list", new Vector2(0, 170), ImGuiChildFlags.Borders))
                    {
                        foreach (var m in autoMounts.ToList())
                        {
                            ImGui.PushID("am_" + m.Kind + m.Path);
                            bool en = m.Enabled;
                            if (ImGui.Checkbox("##en", ref en)) { m.Enabled = en; _state.RebuildVfs(); OnVfsChanged(); }
                            ImGui.SameLine();
                            ImGui.TextUnformatted(m.Name);
                            if (ImGui.IsItemHovered()) ImGui.SetTooltip(m.Path);
                            ImGui.PopID();
                        }
                    }
                    ImGui.EndChild();
                }
            }
            ImGui.SeparatorText("Project mounts");
            foreach (var m in _state.Document.Mounts.ToList())
            {
                ImGui.PushID("mount_" + m.Name + m.Path);
                bool en = m.Enabled;
                if (ImGui.Checkbox("##en", ref en)) _state.Edit("Toggle mount", () => m.Enabled = en, meshChanged: false);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{m.Kind}: {m.Path}");
                ImGui.SameLine();
                if (ImGui.SmallButton("x")) _state.Edit("Remove mount", () => _state.Document.Mounts.Remove(m), meshChanged: false);
                ImGui.PopID();
            }
            ImGui.SetNextItemWidth(-1f);
            ImGui.InputTextWithHint("##mountpath", "Game folder, addon folder or mod folder path...", ref _mountPath, 512);
            ImGui.SetNextItemWidth(150f);
            ImGui.InputTextWithHint("##mountname", "Name", ref _mountName, 64);
            ImGui.SameLine();
            if (ImGui.BeginCombo("##mountkind", MountKindLabels[_mountKindIndex]))
            {
                for (int i = 0; i < MountKindLabels.Length; i++)
                    if (ImGui.Selectable(MountKindLabels[i], _mountKindIndex == i)) _mountKindIndex = i;
                ImGui.EndCombo();
            }
            if (ImGui.Button("Add mount") && _mountPath.Trim().Length > 0)
            {
                string path = _mountPath.Trim().Trim('"');
                var kind = _mountKindIndex == 0 ? GameMountKind.VpkDirectory : _mountKindIndex == 1 ? GameMountKind.LooseDirectory : _mountKindIndex == 2 ? GameMountKind.AddonDirectory : GameMountKind.GmaArchive;
                string name = _mountName.Trim().Length > 0 ? _mountName.Trim() : Path.GetFileName(path.TrimEnd('/', '\\'));
                _state.Edit("Add mount", () => _state.Document.Mounts.Add(new GameMountSetting { Name = name, Path = path, Kind = kind, Enabled = true, Priority = 10 }), meshChanged: false);
                _mountPath = ""; _mountName = "";
                _state.Info($"Added mount '{name}' ({kind}). Press 'Rebuild VFS' to apply.");
            }
            ImGui.SameLine();
            if (ImGui.Button("Rebuild VFS")) { _state.RebuildVfs(); OnVfsChanged(); _assetListKey = ""; }
            if (ImGui.Button("Choose Steam game folders"))
            {
                _detectedGames = SteamLibraryDetector.DetectGames().Where(g => g.Exists).ToList();
                _state.Info($"Steam detection found {_detectedGames.Count} game(s).");
            }
            if (_detectedGames != null)
            {
                foreach (var g in _detectedGames)
                {
                    ImGui.PushID("game_" + g.AppId + g.Name);
                    ImGui.TextUnformatted($"{g.Name} (app {g.AppId})");
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Add VPK mount"))
                    {
                        string folder = string.IsNullOrWhiteSpace(g.Path) ? g.InstallDir : g.Path;
                        string name = g.Name;
                        _state.Edit("Add game mount", () => _state.Document.Mounts.Add(new GameMountSetting { Name = name, Path = folder, Game = g.Name, Kind = GameMountKind.VpkDirectory, Enabled = true, Priority = 0 }), meshChanged: false);
                        _state.Info($"Added mount '{name}' -> {folder}. Press 'Rebuild VFS'.");
                    }
                    ImGui.PopID();
                }
            }
        }

        if (vfs == null)
        {
            ImGui.Separator();
            ImGui.TextWrapped("No virtual file system is mounted. Import a BSP map (its pakfile is mounted automatically) or add a game / addon folder above and press 'Rebuild VFS'.");
            ImGui.End();
            return;
        }
        ImGui.Separator();
        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##assetfilter", "Filter files...", ref _assetFilter, 128);
        ImGui.SetNextItemWidth(170f);
        if (ImGui.BeginCombo("##assetext", AssetExtLabels[_assetExtIndex]))
        {
            for (int i = 0; i < AssetExtLabels.Length; i++)
                if (ImGui.Selectable(AssetExtLabels[i], _assetExtIndex == i)) _assetExtIndex = i;
            ImGui.EndCombo();
        }
        string listKey = vfs.Count + "|" + _assetFilter + "|" + AssetExtensions[_assetExtIndex];
        if (listKey != _assetListKey)
        {
            _assetListKey = listKey;
            _assetFiles.Clear();
            string filter = _assetFilter.Trim();
            foreach (string f in vfs.EnumerateAllFiles("", AssetExtensions[_assetExtIndex]))
            {
                if (filter.Length > 0 && !f.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                _assetFiles.Add(f);
                if (_assetFiles.Count >= 600) break;
            }
            _assetFiles.Sort(StringComparer.OrdinalIgnoreCase);
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"{_assetFiles.Count} files, {vfs.Count} layers");
        float listHeight = _showAssetPreview ? MathF.Max(80f, ImGui.GetContentRegionAvail().Y * 0.45f) : 0f;
        if (ImGui.BeginChild("asset_list", new Vector2(0, listHeight), ImGuiChildFlags.Borders))
        {
            float assetRowHeight = MathF.Ceiling(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y);
            float assetItemHeight = MathF.Ceiling(ImGui.GetFrameHeight());
            var clipper = new ImGuiListClipper();
            clipper.Begin(_assetFiles.Count, assetRowHeight);
            while (clipper.Step())
            {
                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd && i < _assetFiles.Count; i++)
                {
                    string f = _assetFiles[i];
                    if (ImGui.Selectable(f, f == _assetSelected, ImGuiSelectableFlags.None, new Vector2(0, assetItemHeight))) _assetSelected = f;
                }
            }
            clipper.End();
            if (_assetFiles.Count == 0) ImGui.TextDisabled("No files match the filter.");
        }
        ImGui.EndChild();
        if (_assetSelected.Length > 0)
        {
            ImGui.SeparatorText("Preview");
            var found = vfs.Find(_assetSelected);
            ImGui.TextWrapped(_assetSelected);
            ImGui.TextDisabled($"Layer: {found.LayerName}  |  {(found.Data != null ? EditorServices.FormatBytes(found.Data.Length) : "missing")}");
            string ext = Path.GetExtension(_assetSelected).ToLowerInvariant();
            if (ext == ".vtf" && found.Data != null)
            {
                try
                {
                    var vtf = VtfTexture.Parse(found.Data);
                    ImGui.Text($"{vtf.Width}x{vtf.Height}, {vtf.FormatName}, {vtf.MipCount} mips, v{vtf.Major}.{vtf.Minor}, {vtf.FrameCount} frame(s)");
                    string key = "asset:" + _assetSelected;
                    if (_renderer.Textures.TryGet(key, () => EditorServices.LoadVtfRgba(vfs, _assetSelected), out uint tex))
                    {
                        float side = MathF.Max(48f, MathF.Min(180f, ImGui.GetContentRegionAvail().Y));
                        ImGui.Image(TexRef(tex), new Vector2(side, side), new Vector2(0, 1), new Vector2(1, 0));
                    }
                }
                catch (Exception ex) { ImGui.TextWrapped("VTF parse error: " + ex.Message); }
            }
            else if (ext == ".vmt" && found.Data != null)
            {
                try
                {
                    string text = System.Text.Encoding.UTF8.GetString(found.Data).TrimEnd('\0');
                    var vmt = VmtLoader.LoadFromBytes(found.Data, _assetSelected, vfs);
                    if (vmt != null)
                    {
                        ImGui.Text($"Shader: {vmt.ShaderName}");
                        string? baseTex = vmt.Get("$basetexture");
                        if (!string.IsNullOrWhiteSpace(baseTex))
                        {
                            ImGui.TextDisabled("$basetexture: " + baseTex);
                            string key = "tex:" + baseTex.ToLowerInvariant();
                            if (_renderer.Textures.TryGet(key, () =>
                                {
                                    var img = VmtLoader.TryLoadTexture(vfs, baseTex!, false);
                                    return img == null ? null : (img.Width, img.Height, img.Pixels);
                                }, out uint tex))
                            {
                                ImGui.Image(TexRef(tex), new Vector2(128, 128), new Vector2(0, 1), new Vector2(1, 0));
                            }
                        }
                    }
                    if (ImGui.BeginChild("vmt_text", new Vector2(0, 0), ImGuiChildFlags.Borders))
                        ImGui.TextWrapped(text.Length > 1500 ? text[..1500] + "..." : text);
                    ImGui.EndChild();
                }
                catch (Exception ex) { ImGui.TextWrapped("VMT parse error: " + ex.Message); }
            }
            else if (ext is ".txt" or ".cfg" or ".json" && found.Data != null)
            {
                string text = System.Text.Encoding.UTF8.GetString(found.Data).TrimEnd('\0');
                if (ImGui.BeginChild("txt_preview", new Vector2(0, 0), ImGuiChildFlags.Borders))
                    ImGui.TextWrapped(text.Length > 2000 ? text[..2000] + "..." : text);
                ImGui.EndChild();
            }
            else if (found.Data != null)
            {
                ImGui.TextDisabled(ext == ".mdl" ? "Source model (MDL). Export converts its geometry, textures and physics to GLB." : "No inline preview for this file type.");
            }
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ Log / report

    private void DrawLogPanel()
    {
        BeginDockPanel("Log");
        if (ImGui.BeginTabBar("log_tabs"))
        {
            if (ImGui.BeginTabItem("Activity log"))
            {
                if (ImGui.SmallButton("Clear")) _state.ClearLog();
                ImGui.SameLine();
                ImGui.Checkbox("Auto-scroll", ref _logAutoScroll);
                ImGui.SameLine();
                ImGui.TextDisabled($"{_state.Log.Count} lines");
                if (ImGui.BeginChild("log_scroll", new Vector2(0, 0), ImGuiChildFlags.Borders))
                {
                    foreach (var line in _state.Log.ToList())
                    {
                        Vector4 col = line.Level switch
                        {
                            LogLevel.Success => _theme.Success,
                            LogLevel.Warning => _theme.Warning,
                            LogLevel.Error => _theme.Error,
                            _ => _theme.Info,
                        };
                        ImGui.PushStyleColor(ImGuiCol.Text, col);
                        ImGui.TextWrapped($"[{line.Time:HH:mm:ss}] {line.Text}");
                        ImGui.PopStyleColor();
                    }
                    if (_logAutoScroll) ImGui.SetScrollHereY(1f);
                }
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Import report"))
            {
                DrawImportReportTab();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Selection"))
            {
                DrawSelectionTab();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.End();
    }

    private void DrawImportReportTab()
    {
        var r = _state.LastReport;
        if (r == null)
        {
            ImGui.TextDisabled("No BSP has been imported yet. Use File > Import BSP map...");
            return;
        }
        if (ImGui.BeginChild("report_scroll", new Vector2(0, 0), ImGuiChildFlags.Borders))
        {
            ImGui.SeparatorText("Source");
            ImGui.TextWrapped($"{r.SourceFile}  (VBSP v{r.BspVersion}, profile {r.GameProfile})");
            ImGui.Text($"Brushes {r.BrushCount} | Faces {r.FaceCount} | Entities {r.EntityCount} | Displacements {r.DisplacementCount} | Static props {r.StaticPropCount}");
            ImGui.Text($"Imported objects {r.ImportedObjectCount} | Triangles {r.ImportedTriangleCount} | Pakfile {EditorServices.FormatBytes(r.PakfileBytes)} | {r.ElapsedSeconds:0.00}s");
            ImGui.TextColored(_theme.Success, $"Succeeded: {r.Succeeded}   Errors: {r.Errors.Count}   Warnings: {r.Warnings.Count}");
            if (r.Errors.Count > 0)
            {
                ImGui.SeparatorText("Errors");
                foreach (string e in r.Errors) { ImGui.PushStyleColor(ImGuiCol.Text, _theme.Error); ImGui.TextWrapped(e); ImGui.PopStyleColor(); }
            }
            if (r.Warnings.Count > 0)
            {
                ImGui.SeparatorText($"Warnings ({r.Warnings.Count})");
                foreach (string w in r.Warnings.Take(120)) { ImGui.PushStyleColor(ImGuiCol.Text, _theme.Warning); ImGui.TextWrapped(w); ImGui.PopStyleColor(); }
            }
            if (r.RemappedEntities.Count > 0)
            {
                ImGui.SeparatorText($"Remapped entities ({r.RemappedEntities.Count})");
                foreach (var kv in r.RemappedEntities) ImGui.TextUnformatted($"{kv.Key} -> {kv.Value}");
            }
            if (r.UnmappedEntities.Count > 0)
            {
                ImGui.SeparatorText($"Unmapped entities ({r.UnmappedEntities.Count})");
                ImGui.TextWrapped(string.Join(", ", r.UnmappedEntities));
            }
            if (r.ConvertedMaterials.Count + r.MissingMaterials.Count > 0)
            {
                ImGui.SeparatorText("Materials");
                bool allFound = r.MissingMaterials.Count == 0;
                ImGui.TextColored(allFound ? _theme.Success : _theme.Warning,
                    $"Found in content: {r.ConvertedMaterials.Count}   Repaired names: {r.RepairedMaterials.Count}   Missing: {r.MissingMaterials.Count}");
                if (r.RepairedMaterials.Count > 0)
                {
                    ImGui.TextDisabled("Repaired material names (shortened in the BSP, matched in the mounted content):");
                    foreach (var kv in r.RepairedMaterials.Take(60)) ImGui.TextWrapped($"  '{kv.Key}' -> '{kv.Value}'");
                }
                if (r.MissingMaterials.Count > 0)
                {
                    ImGui.TextWrapped($"Not found on this machine (the exporter writes procedural stand-in textures for these): {string.Join(", ", r.MissingMaterials)}");
                }
                ImGui.TextWrapped("Missing models: " + (r.MissingModels.Count > 0 ? string.Join(", ", r.MissingModels) : "(none)"));
                if (r.ConvertedMaterials.Count > 0 && ImGui.CollapsingHeader($"Found materials ({r.ConvertedMaterials.Count})"))
                    ImGui.TextWrapped(string.Join(", ", r.ConvertedMaterials));
            }
            ImGui.SeparatorText("Log");
            foreach (string line in r.Log.Take(200)) ImGui.TextWrapped(line);
        }
        ImGui.EndChild();
    }

    private void DrawSelectionTab()
    {
        if (ImGui.BeginChild("sel_scroll", new Vector2(0, 0), ImGuiChildFlags.Borders))
        {
            ImGui.SeparatorText("Selected objects");
            if (_state.Selection.Count == 0) ImGui.TextDisabled("(none)");
            foreach (var o in _state.SelectedObjects)
            {
                ImGui.TextUnformatted($"{o.Name}  [{o.Kind}]  layer '{o.Layer}'  {o.Mesh.FaceCount} faces, {o.Mesh.VertexCount} verts");
                ImGui.TextDisabled($"  pos ({o.Transform.Position.X:0.##}, {o.Transform.Position.Y:0.##}, {o.Transform.Position.Z:0.##})");
            }
            ImGui.SeparatorText("Sub-object selection");
            ImGui.Text($"Mode: {_state.SubMode}   Faces: {_state.SelectedFaces.Count}   Edges: {_state.SelectedEdges.Count}   Verts: {_state.SelectedVertices.Count}");
            if (_state.SelectedFaces.Count > 0) ImGui.TextWrapped("Faces: " + string.Join(", ", _state.SelectedFaces.OrderBy(x => x).Take(60)));
            if (_state.SelectedEdges.Count > 0) ImGui.TextWrapped("Edges: " + string.Join(", ", _state.SelectedEdges.OrderBy(x => x).Take(60)));
            if (_state.SelectedVertices.Count > 0) ImGui.TextWrapped("Verts: " + string.Join(", ", _state.SelectedVertices.OrderBy(x => x).Take(60)));
            ImGui.SeparatorText("VFS layers");
            if (_state.Vfs == null) ImGui.TextDisabled("(no VFS mounted)");
            else foreach (var layer in _state.Vfs.Layers) ImGui.TextUnformatted($"{layer.Name}  [{layer.Category}]  priority {layer.Priority}");
        }
        ImGui.EndChild();
    }
}
