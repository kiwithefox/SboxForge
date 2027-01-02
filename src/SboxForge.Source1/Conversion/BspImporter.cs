using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Vfs;

namespace SboxForge.Source1.Conversion;

public sealed class ImportProgress
{
    public string Stage { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public string Message { get; set; } = "";
    public double Fraction => Total > 0 ? System.Math.Clamp((double)Current / Total, 0, 1) : 0;
}

public sealed class BspImportResult
{
    public MapDocument Document { get; set; } = new();
    public ImportReport Report { get; set; } = new();
    public BspFile? Bsp { get; set; }
    public string SkyName { get; set; } = "";
    public BspDependencyReport Dependencies { get; set; } = new();
    /// <summary>Source material id → resolved target path, collected during import.</summary>
    public Dictionary<string, AssetResolution> Materials { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Source model path → resolved target path, collected during import.</summary>
    public Dictionary<string, AssetResolution> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Orchestrates BSP → MapDocument import: entities, convex brush solids or merged render meshes, displacements and static props.</summary>
public sealed class BspImporter
{
    private readonly VirtualFileSystem _vfs;
    private readonly IAssetResolver _resolver;
    private readonly EntityMappingDatabase _mappings;
    private readonly DefaultAssetResolver? _defaultResolver;

    public VirtualFileSystem Vfs => _vfs;
    public IAssetResolver Resolver => _resolver;
    public EntityMappingDatabase Mappings => _mappings;

    public BspImporter(VirtualFileSystem vfs, IAssetResolver? resolver = null, EntityMappingDatabase? mappings = null)
    {
        _vfs = vfs ?? throw new ArgumentNullException(nameof(vfs));
        if (resolver == null)
        {
            _defaultResolver = new DefaultAssetResolver(vfs);
            _resolver = _defaultResolver;
        }
        else _resolver = resolver;
        _mappings = mappings ?? EntityMappingDatabase.LoadDefault();
    }

    public static string SanitizeMapName(string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (char c in (name ?? "").ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
            else if (c == '-' || c == ' ' || c == '.') sb.Append('_');
        }
        string s = sb.ToString().Trim('_');
        return s.Length == 0 ? "untitled_map" : s;
    }

    public BspImportResult ImportFile(string bspPath, ImportSettings settings, ImportReport? report = null, IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        var bsp = BspFile.Load(bspPath);
        if (bsp.PakfileBytes != null && bsp.PakfileBytes.Length > 0)
        {
            try { _vfs.AddPakfile(bsp.PakfileBytes, "BSP Pakfile: " + Path.GetFileName(bspPath), 1000); }
            catch (Exception ex) { report?.Warn("Pakfile could not be mounted: " + ex.Message); }
        }
        return Import(bsp, settings, report, progress, ct);
    }

    public BspImportResult Import(BspFile bsp, ImportSettings settings, ImportReport? report = null, IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bsp);
        settings = MapDocument.CloneSettings(settings ?? new ImportSettings());
        if (!(settings.WorldScale > 0) || double.IsInfinity(settings.WorldScale))
        {
            report ??= new ImportReport();
            report.Warn($"Invalid world scale {settings.WorldScale.ToString(CultureInfo.InvariantCulture)}; using 1.0.");
            settings.WorldScale = 1.0;
        }
        double scale = settings.WorldScale;
        bool scaleChanged = System.Math.Abs(scale - 1.0) > 1e-12;
        report ??= new ImportReport();
        report.SourceFile = bsp.SourceName;
        report.BspVersion = bsp.Version;
        var sw = Stopwatch.StartNew();

        var worldspawn = bsp.Entities.FirstOrDefault(e => e.ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase));
        string skyName = (worldspawn?.Get("skyname") ?? "").Trim().ToLowerInvariant();
        report.GameProfile = bsp.DetectGameProfile();
        foreach (string w in bsp.Warnings) report.Warn("BSP: " + w);

        var doc = new MapDocument
        {
            Name = string.IsNullOrWhiteSpace(bsp.SourceName) ? "Imported Map" : Path.GetFileNameWithoutExtension(bsp.SourceName),
            MapName = SanitizeMapName(Path.GetFileNameWithoutExtension(bsp.SourceName)),
            Settings = settings,
        };
        doc.Layers.Clear();
        doc.EnsureDefaultLayers();
        // Keep only the default layers for a freshly imported document.
        var defaults = new MapDocument();
        doc.Layers.Clear();
        foreach (var l in defaults.Layers) doc.Layers.Add(l);

        var result = new BspImportResult { Document = doc, Report = report, Bsp = bsp, SkyName = skyName };
        if (string.IsNullOrWhiteSpace(result.Document.Name) || result.Document.Name == "Imported Map") result.Document.Name = doc.MapName;

        report.EntityCount = bsp.Entities.Count;
        report.BrushCount = bsp.Brushes.Count;
        report.FaceCount = bsp.Faces.Count;
        report.DisplacementCount = bsp.DisplacementCount;
        report.StaticPropCount = bsp.StaticPropCount;
        report.ModelCount = bsp.Models.Count;
        report.PakfileBytes = bsp.PakfileBytes?.LongLength ?? 0;
        report.Info($"BSP v{bsp.Version} ({bsp.Layout} header), {bsp.DetectGameProfile()}.");
        if (bsp.PakfileCount > 0) report.Info($"Mounted embedded Pakfile with {bsp.PakfileCount} entries.");
        if (skyName.Length > 0) report.Info($"Skybox name: {skyName}");

        Report(progress, "Scanning dependencies", 0, 1, "Collecting materials and models");
        result.Dependencies = BspDependencyScanner.Scan(bsp);

        // Material/model resolution with caching and reporting.
        var materialCache = result.Materials;
        var modelCache = result.Models;
        string ResolveMaterial(string sourceMaterial, bool forceSky = false)
        {
            string raw = (sourceMaterial ?? "").Trim();
            string id = Vmt.VmtLoader.NormalizeMaterialId(raw);
            string key = forceSky && id.Length == 0 ? "skybox/" + skyName : id;
            if (key.Length == 0) key = "<empty>";
            if (materialCache.TryGetValue(key, out var cached)) return cached.TargetPath;
            AssetResolution res;
            if (id.Length == 0 && !string.IsNullOrWhiteSpace(skyName))
            {
                if (_defaultResolver != null) _defaultResolver.SkyName = skyName;
                res = _resolver.ResolveMaterial("", skyName);
            }
            else res = _resolver.ResolveMaterial(raw, skyName);
            materialCache[key] = res;
            if (res.RepairedId.Length > 0 && !string.Equals(res.RepairedId, key, StringComparison.OrdinalIgnoreCase))
            {
                report.RepairedMaterials[key] = res.RepairedId;
                report.Info($"Material name repaired: '{key}' -> '{res.RepairedId}'.");
            }
            if (res.ExistsInVfs)
            {
                if (!report.ConvertedMaterials.Contains(key, StringComparer.OrdinalIgnoreCase) && res.Message != "Generated tool material")
                    report.ConvertedMaterials.Add(key);
            }
            else
            {
                if (!report.MissingMaterials.Contains(key, StringComparer.OrdinalIgnoreCase)) report.MissingMaterials.Add(key);
                if (!report.FallbackMaterials.Contains(key, StringComparer.OrdinalIgnoreCase)) report.FallbackMaterials.Add(key);
            }
            return res.TargetPath;
        }
        AssetResolution ResolveModel(string model, int skin)
        {
            string key = (model ?? "").Trim().Replace('\\', '/').ToLowerInvariant();
            if (modelCache.TryGetValue(key, out var cached)) return cached;
            AssetResolution res;
            try { res = _resolver.ResolveModel(key, skin); }
            catch (Exception ex) { res = new AssetResolution(DefaultAssetResolver.MissingModelPath, false, true, ex.Message); }
            modelCache[key] = res;
            string label = key.Length == 0 ? "<empty>" : key;
            if (res.ExistsInVfs)
            {
                if (!report.ConvertedModels.Contains(label, StringComparer.OrdinalIgnoreCase)) report.ConvertedModels.Add(label);
            }
            else if (!report.MissingModels.Contains(label, StringComparer.OrdinalIgnoreCase)) report.MissingModels.Add(label);
            return res;
        }

        // ---------------------------------------------------------------- Entity + skybox room
        // The 3D skybox copy lives in a sealed toolsskybox room around sky_camera. Source hides that room behind the
        // skipped skybox faces; s&box draws what is inside, so helper solids in the room (walls, the day/night sky
        // backdrop brush, a scaled-down skybox copy) are left out of the map.
        var skyboxRoom = FindSkyboxRoom(bsp);
        int skyboxSolids = 0;

        // ---------------------------------------------------------------- Entities
        Report(progress, "Importing entities", 0, System.Math.Max(1, bsp.Entities.Count), "");
        var brushEntityByModel = new Dictionary<int, MapEntity>();
        var modelBrushes = new List<List<int>>();
        for (int m = 0; m < bsp.Models.Count; m++) modelBrushes.Add(bsp.GetModelBrushIndices(m));
        var worldBrushIndices = new List<int>(modelBrushes.Count > 0 ? modelBrushes[0] : new List<int>());
        var ownedByOtherModels = new HashSet<int>();
        for (int m = 1; m < modelBrushes.Count; m++) foreach (int bi in modelBrushes[m]) ownedByOtherModels.Add(bi);
        if (worldBrushIndices.Count == 0)
            for (int i = 0; i < bsp.Brushes.Count; i++) if (!ownedByOtherModels.Contains(i)) worldBrushIndices.Add(i);

        int entityProcessed = 0;
        var skippedByClass = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var be in bsp.Entities)
        {
            ct.ThrowIfCancellationRequested();
            entityProcessed++;
            string cls = (be.ClassName ?? "").Trim();
            if (cls.Length == 0) continue;
            bool isBrushEntity = TryGetBrushModelIndex(be, out int modelIndex);
            if (isBrushEntity && (modelIndex >= bsp.Models.Count || modelIndex >= modelBrushes.Count))
            {
                report.Warn($"Entity '{cls}' references missing brush model *{modelIndex}.");
                continue;
            }
            bool isWorld = cls.Equals("worldspawn", StringComparison.OrdinalIgnoreCase);
            if (!isWorld && ShouldSkipClass(cls, isBrushEntity, settings))
            {
                skippedByClass[cls] = skippedByClass.TryGetValue(cls, out int skipCount) ? skipCount + 1 : 1;
                continue;
            }

            var entity = new MapEntity
            {
                ClassName = cls,
                SourceModelIndex = isBrushEntity ? modelIndex : 0,
                Layer = isBrushEntity ? (cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) ? "Triggers" : "Brush Entities") : "Point Entities",
            };
            foreach (var kv in be.KeyValues) entity.KeyValues.Add(new EntityKeyValue(kv.Key, kv.Value));
            foreach (var c in be.Connections)
                entity.Connections.Add(new EntityConnection { Output = c.Output, Target = c.Target, Input = c.Input, Parameters = c.Parameters, Delay = c.Delay, TimesToFire = c.TimesToFire });

            var mapped = _mappings.Map(entity);
            entity.MappedClass = mapped.TargetClass;
            entity.Tags["source_class"] = cls;
            if (mapped.HasRule) entity.Tags["mapped_by"] = mapped.MatchedRule;
            if (!string.IsNullOrEmpty(mapped.Note)) entity.Tags["mapping_note"] = mapped.Note;
            if (mapped.Remapped)
            {
                report.RemappedEntities[cls] = mapped.TargetClass;
                if (mapped.Dropped) report.Info($"Dropped '{cls}' (remapped to {mapped.TargetClass}, dropped by entity mapping).");
            }
            if (!mapped.HasRule && !report.UnmappedEntities.Contains(cls, StringComparer.OrdinalIgnoreCase)) report.UnmappedEntities.Add(cls);
            else if (mapped.HasRule && !mapped.Remapped && mapped.Category == "unknown" && !report.UnmappedEntities.Contains(cls, StringComparer.OrdinalIgnoreCase)) report.UnmappedEntities.Add(cls);

            if (mapped.Dropped && !isWorld)
            {
                // Dropped helper entities do not enter the document (their geometry, if any, is not part of the world model).
                continue;
            }

            if (scaleChanged && !isWorld)
            {
                entity.Origin = entity.Origin * (float)scale;
                if (cls.Equals("sky_camera", StringComparison.OrdinalIgnoreCase))
                {
                    doc.HasSkyCamera = true;
                    doc.SkyCameraOrigin = entity.Origin;
                    doc.SkyboxScale = System.Math.Clamp(entity.GetDouble("scale", 16), 1.0, 1024.0);
                }
            }
            else if (cls.Equals("sky_camera", StringComparison.OrdinalIgnoreCase))
            {
                doc.HasSkyCamera = true;
                doc.SkyCameraOrigin = entity.Origin;
                doc.SkyboxScale = System.Math.Clamp(entity.GetDouble("scale", 16), 1.0, 1024.0);
            }
            doc.AddEntity(entity);
            if (isBrushEntity) brushEntityByModel[modelIndex] = entity;
            if (entityProcessed % 256 == 0) Report(progress, "Importing entities", entityProcessed, bsp.Entities.Count, cls);
        }
        Report(progress, "Importing entities", bsp.Entities.Count, System.Math.Max(1, bsp.Entities.Count), "");
        if (skippedByClass.Count > 0)
        {
            string list = string.Join(", ", skippedByClass.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key} ({kv.Value})"));
            report.Info($"Skipped {skippedByClass.Values.Sum()} entities (compile helpers or disabled by import settings): {list}.");
        }

        // ---------------------------------------------------------------- Brush entity geometry
        var mapper = new Func<string, string>(m => ResolveMaterial(m));
        if (settings.ImportBrushEntities)
        {
            int doneModels = 0, nodrawOnlySolids = 0;
            foreach (var kv in brushEntityByModel)
            {
                ct.ThrowIfCancellationRequested();
                int modelIndex = kv.Key;
                var ent = kv.Value;
                bool isTrigger = ent.ClassName.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase);
                Vector3 origin = ent.Origin;
                int builtObjects = 0;
                foreach (int bi in modelBrushes[modelIndex])
                {
                    if (worldBrushIndices.Contains(bi)) continue;
                    var brush = bsp.Brushes[bi];
                    bool clipBrush = BrushReconstructor.IsClipContents(brush.Contents);
                    var mesh = BrushReconstructor.ReconstructBrush(bsp, bi, out var buildStatus, mapper,
                        stripNodraw: !isTrigger && settings.StripNodrawFaces,
                        forcedSourceMaterial: isTrigger ? "tools/toolstrigger" : (clipBrush ? "tools/toolsplayerclip" : null),
                        skipDisplacementSides: false);
                    if (mesh == null || mesh.IsEmpty)
                    {
                        // An invisible (all nodraw) helper solid is expected, not a failure.
                        if (buildStatus == BrushBuildStatus.AllNoDraw) { nodrawOnlySolids++; continue; }
                        report.Warn($"Brush entity '{ent.ClassName}' (model *{modelIndex}) brush {bi} could not be reconstructed.");
                        continue;
                    }
                    if (skyboxRoom is { } entRoom && MeshInsideRoom(mesh, origin, entRoom))
                    {
                        skyboxSolids++;
                        continue;
                    }
                    if (isTrigger) SetAllMaterials(mesh, mapper("tools/toolstrigger"));
                    if (scaleChanged) mesh.ScalePositions(DVector3.Zero, new DVector3(scale, scale, scale));
                    Vector3 scaledOrigin = scaleChanged ? origin * (float)scale : origin;
                    if (scaledOrigin != Vector3.Zero)
                        mesh.Translate(new DVector3(-scaledOrigin.X, -scaledOrigin.Y, -scaledOrigin.Z));
                    var obj = new MapObject
                    {
                        Name = $"{ent.ClassName}_{modelIndex}_{bi}",
                        Kind = isTrigger ? MapObjectKind.Trigger : MapObjectKind.BrushEntity,
                        Mesh = mesh,
                        EntityId = ent.Id,
                        SourceBrushIndex = bi,
                        SourceModelIndex = modelIndex,
                        SourceMaterial = mesh.Materials.FirstOrDefault() ?? "",
                        Transform = Transform3D.Identity.WithPosition(scaledOrigin),
                        Layer = isTrigger ? "Triggers" : "Brush Entities",
                    };
                    obj.Tags["entity_class"] = ent.ClassName;
                    obj.Tags["contents"] = brush.Contents.ToString(CultureInfo.InvariantCulture);
                    doc.AddObject(obj);
                    builtObjects++;
                }
                // No visible solid was built: the entity is an invisible helper (all-nodraw or toolsinvisible brushes).
                // The exporter reports these instead of dropping them without a trace.
                if (builtObjects == 0) ent.Tags["brush_geometry"] = "invisible";                doneModels++;
                Report(progress, "Building brush entities", doneModels, System.Math.Max(1, brushEntityByModel.Count), ent.ClassName);
            }
            if (nodrawOnlySolids > 0) report.Info($"Skipped {nodrawOnlySolids} invisible (all-nodraw) brush entity solid(s).");
        }

        // ---------------------------------------------------------------- World geometry
        if (settings.GeometryMode == GeometryImportMode.MergedRenderMeshes)
            skyboxSolids += ImportMergedRenderMesh(bsp, doc, settings, report, mapper, scale, skyboxRoom, progress, ct);
        if (settings.GeometryMode == GeometryImportMode.EditableConvexSolids || doc.Objects.Count == 0)
            skyboxSolids += ImportEditableBrushes(bsp, doc, settings, report, mapper, worldBrushIndices, ownedByOtherModels, scale, skyboxRoom, progress, ct);

        // ---------------------------------------------------------------- Displacements
        if (settings.ImportDisplacements)
        {
            var dispFaces = GetWorldFaceIndices(bsp);
            int done = 0, total = System.Math.Max(1, dispFaces.Count);
            foreach (int fi in dispFaces)
            {
                ct.ThrowIfCancellationRequested();
                var face = bsp.Faces[fi];
                if (face.DispInfo < 0) continue;
                done++;
                if (skyboxRoom is { } dispRoom && DisplacementInsideRoom(bsp, face, dispRoom))
                {
                    skyboxSolids++;
                    continue;
                }
                var built = DisplacementBuilder.Build(bsp, fi, mapper, scale);
                if (built.Mesh == null || built.Mesh.IsEmpty)
                {
                    report.Warn($"Displacement on face {fi} skipped: {built.Error}");
                    continue;
                }
                var obj = new MapObject
                {
                    Name = $"displacement_{face.DispInfo}",
                    Kind = MapObjectKind.Displacement,
                    Mesh = built.Mesh,
                    SourceFaceIndex = fi,
                    SourceMaterial = built.SourceMaterial,
                    Layer = "Displacements",
                };
                obj.Tags["power"] = built.Power.ToString(CultureInfo.InvariantCulture);
                obj.Tags["grid"] = $"{built.GridSize}x{built.GridSize}";
                doc.AddObject(obj);
                if (done % 32 == 0) Report(progress, "Building displacements", done, total, "");
            }
            Report(progress, "Building displacements", total, total, "");
        }

        // ---------------------------------------------------------------- Static props
        if (settings.ImportStaticProps && bsp.StaticProps is { Props.Count: > 0 } sp)
        {
            for (int i = 0; i < sp.Props.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var p = sp.Props[i];
                string modelName = p.PropType >= 0 && p.PropType < sp.ModelNames.Count ? sp.ModelNames[p.PropType] : "";
                var mres = ResolveModel(modelName, p.Skin);
                Vector3 position = scaleChanged ? p.Origin * (float)scale : p.Origin;
                float propScale = p.UniformScale * (float)scale;
                if (!(propScale > 0) || float.IsNaN(propScale) || float.IsInfinity(propScale)) propScale = 1f;
                // Static props are scene objects (not entity-lump entities); the scene exporter adds a MapEntity component for them.
                var obj = new MapObject
                {
                    Name = $"staticprop_{i}_{Path.GetFileNameWithoutExtension(modelName)}",
                    Kind = MapObjectKind.StaticProp,
                    AssetPath = mres.TargetPath,
                    SourceMaterial = modelName,
                    Transform = new Transform3D(position, SourceAngles.ToQuaternion(p.Angles), new Vector3(propScale, propScale, propScale)),
                    Layer = "Static Props",
                };
                obj.Tags["model"] = modelName;
                obj.Tags["skin"] = p.Skin.ToString(CultureInfo.InvariantCulture);
                obj.Tags["placeholder"] = "true";
                obj.Tags["source"] = "sprp";
                obj.Tags["static_prop_index"] = i.ToString(CultureInfo.InvariantCulture);
                obj.Tags["solid"] = p.Solid.ToString(CultureInfo.InvariantCulture);
                obj.Tags["mapped_class"] = _mappings.MapClassName("prop_static").TargetClass;
                doc.AddObject(obj);
                if (i % 128 == 0) Report(progress, "Importing static props", i, sp.Props.Count, modelName);
            }
            Report(progress, "Importing static props", sp.Props.Count, sp.Props.Count, "");
        }

        // ---------------------------------------------------------------- Skybox resolution and report totals
        if (settings.ConvertSkybox && !string.IsNullOrWhiteSpace(skyName))
        {
            string skyMat = ResolveMaterial("", forceSky: true);
            doc.Settings.AddonIdent = string.IsNullOrWhiteSpace(doc.Settings.AddonIdent) ? "sboxforge_" + doc.MapName : doc.Settings.AddonIdent;
            report.Info($"Skybox '{skyName}' mapped to {skyMat}.");
        }

        report.ImportedObjectCount = doc.Objects.Count;
        if (skyboxSolids > 0) report.Info($"Skipped {skyboxSolids} 3D skybox helper solid(s) inside the sky camera room.");
        long tris = 0;
        foreach (var o in doc.Objects)
        {
            if (o.Mesh.IsEmpty) continue;
            foreach (int f in Enumerable.Range(0, o.Mesh.Faces.Count))
            {
                var tri = o.Mesh.TriangulateFace(f);
                tris += tri.Count;
            }
        }
        report.ImportedTriangleCount = (int)System.Math.Min(int.MaxValue, tris);
        report.ElapsedSeconds = sw.Elapsed.TotalSeconds;
        report.Info($"Imported {report.ImportedObjectCount} objects, {doc.Entities.Count} entities, {report.ImportedTriangleCount} triangles in {report.ElapsedSeconds:0.00}s.");
        doc.LastReport = report;
        Report(progress, "Done", 1, 1, "");
        return result;
    }

    /// <summary>Axis-aligned box (Source map units) that holds the sealed 3D skybox room around sky_camera.</summary>
    private readonly record struct SkyboxRoom(DVector3 Min, DVector3 Max)
    {
        public bool Contains(DVector3 p, double pad) =>
            p.X >= Min.X - pad && p.X <= Max.X + pad && p.Y >= Min.Y - pad && p.Y <= Max.Y + pad && p.Z >= Min.Z - pad && p.Z <= Max.Z + pad;
    }

    /// <summary>How far a helper solid may stick out of the room (the room walls are one unit thick).</summary>
    private const double SkyboxRoomPad = 1.5;
    private const double SkyboxRoomSearchRadius = 2048.0;

    /// <summary>
    /// Finds the 3D skybox room: the box formed by the world toolsskybox faces (floor, ceiling, walls) that enclose
    /// sky_camera. Toolsskybox faces farther from the camera are real sky ceilings or outer sky walls and do not count.
    /// Returns null when the map has no sky_camera or no such room.
    /// </summary>
    private static SkyboxRoom? FindSkyboxRoom(BspFile bsp)
    {
        var skyCam = bsp.Entities.FirstOrDefault(e => e.ClassName.Equals("sky_camera", StringComparison.OrdinalIgnoreCase));
        if (skyCam == null) return null;
        var o = MapEntity.ParseFloats(skyCam.Get("origin") ?? "");
        if (o.Length < 3 || !float.IsFinite(o[0]) || !float.IsFinite(o[1]) || !float.IsFinite(o[2])) return null;
        var cam = new DVector3(o[0], o[1], o[2]);
        double r2 = SkyboxRoomSearchRadius * SkyboxRoomSearchRadius;
        DVector3 min = new(double.MaxValue, double.MaxValue, double.MaxValue), max = new(double.MinValue, double.MinValue, double.MinValue);
        int faces = 0;
        foreach (int fi in GetWorldFaceIndices(bsp))
        {
            var face = bsp.Faces[fi];
            if (face.DispInfo >= 0) continue;
            string m = bsp.GetFaceMaterialName(face);
            if (!m.Contains("toolsskybox", StringComparison.OrdinalIgnoreCase)) continue;
            var idx = bsp.GetFaceVertexIndices(face, false);
            if (idx.Count < 3) continue;
            bool near = true;
            foreach (int vi in idx)
            {
                var p = bsp.Vertices[vi];
                if ((p - cam).LengthSquared > r2) { near = false; break; }
            }
            if (!near) continue;
            faces++;
            foreach (int vi in idx)
            {
                var p = bsp.Vertices[vi];
                min = new DVector3(System.Math.Min(min.X, p.X), System.Math.Min(min.Y, p.Y), System.Math.Min(min.Z, p.Z));
                max = new DVector3(System.Math.Max(max.X, p.X), System.Math.Max(max.Y, p.Y), System.Math.Max(max.Z, p.Z));
            }
        }
        // A room needs at least a floor and a ceiling (plus walls) around the camera.
        if (faces < 4) return null;
        var room = new SkyboxRoom(min, max);
        return room.Contains(cam, SkyboxRoomSearchRadius) ? room : null;
    }

    /// <summary>True when every vertex of the mesh (shifted by <paramref name="origin"/>) is inside the skybox room.</summary>
    private static bool MeshInsideRoom(HalfEdgeMesh mesh, Vector3 origin, SkyboxRoom room)
    {
        if (mesh.IsEmpty) return false;
        foreach (var v in mesh.Vertices)
        {
            var p = v.Position;
            if (!room.Contains(new DVector3(p.X + origin.X, p.Y + origin.Y, p.Z + origin.Z), SkyboxRoomPad)) return false;
        }
        return true;
    }

    /// <summary>True when every displaced grid vertex of the face is inside the skybox room.</summary>
    private static bool DisplacementInsideRoom(BspFile bsp, BspFace face, SkyboxRoom room)
    {
        if (face.DispInfo < 0 || face.DispInfo >= bsp.DispInfos.Count) return false;
        var info = bsp.DispInfos[face.DispInfo];
        int size = (1 << System.Math.Clamp(info.Power, 2, 4)) + 1;
        int count = size * size;
        if (info.DispVertStart < 0 || (long)info.DispVertStart + count > bsp.DispVerts.Count) return false;
        var corners = bsp.GetFaceVertexIndices(face, false);
        if (corners.Count != 4) return false;
        var pts = corners.Select(i => bsp.Vertices[i]).ToList();
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < 4; i++) { double d = (pts[i] - info.StartPosition).LengthSquared; if (d < bestDist) { bestDist = d; best = i; } }
        var c = new DVector3[4];
        for (int i = 0; i < 4; i++) c[i] = pts[(best + i) % 4];
        for (int row = 0; row < size; row++)
        for (int col = 0; col < size; col++)
        {
            double u = (double)row / (size - 1), v = (double)col / (size - 1);
            var flat = DVector3.Lerp(DVector3.Lerp(c[0], c[1], u), DVector3.Lerp(c[3], c[2], u), v);
            var dv = bsp.DispVerts[info.DispVertStart + row * size + col];
            var disp = DVector3.From(dv.Vec);
            if (!disp.IsFinite) disp = DVector3.Zero;
            var p = flat + disp * (double.IsFinite(dv.Dist) ? dv.Dist : 0);
            if (!room.Contains(p, SkyboxRoomPad)) return false;
        }
        return true;
    }

    private static void Report(IProgress<ImportProgress>? progress, string stage, int current, int total, string message)
        => progress?.Report(new ImportProgress { Stage = stage, Current = current, Total = total, Message = message });

    private static void SetAllMaterials(HalfEdgeMesh mesh, string material)
    {
        var polys = mesh.ToPolygons();
        foreach (var p in polys) p.Material = material;
        var rebuilt = HalfEdgeMesh.FromPolygons(mesh.Name, polys, 1e-4);
        mesh.ReplaceWith(rebuilt);
    }

    private static bool TryGetBrushModelIndex(BspEntity be, out int modelIndex)
    {
        modelIndex = 0;
        string? model = be.Get("model");
        if (string.IsNullOrEmpty(model)) return false;
        model = model.Trim();
        if (!model.StartsWith("*", StringComparison.Ordinal)) return false;
        return int.TryParse(model.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out modelIndex) && modelIndex > 0;
    }

    private static bool IsSkippedClassAlways(string lower) =>
        lower is "func_group" or "func_detail" or "func_instance" or "func_instance_io_proxy" or "func_instance_parms"
            or "func_viscluster" or "func_occluder" or "func_areaportal" or "func_areaportalwindow" or "func_lod"
            or "func_clip_vphysics" or "water_lod_control" or "info_hint" or "info_bounding_box" or "info_compile_parameters"
            or "env_debris_control" or "point_commentary_node" or "point_devshot_camera" or "info_overlay_accessor"
            or "info_texlights" or "info_entities" or "infodecal" or "env_shake";

    private static bool ShouldSkipClass(string cls, bool isBrushEntity, ImportSettings s)
    {
        string lower = cls.ToLowerInvariant();
        if (IsSkippedClassAlways(lower)) return true;
        if (lower.StartsWith("light", StringComparison.Ordinal) && !s.ImportLightsAndEnvironment) return true;
        if (!s.ImportLightsAndEnvironment && lower is "env_fog_controller" or "env_sun" or "shadow_control" or "env_tonemap_controller" or "env_color_correction" or "env_bloom_override" or "env_cubemap" or "sky_camera") return true;
        if (lower.StartsWith("trigger_", StringComparison.Ordinal) && !s.ImportTriggersAndClips) return true;
        if (isBrushEntity && !s.ImportBrushEntities) return true;
        if (lower.StartsWith("func_playerclip", StringComparison.Ordinal) && !s.ImportPlayerClips) return true;
        return false;
    }

    private static bool IsNoDrawToolMaterial(string material)
    {
        string m = (material ?? "").ToLowerInvariant();
        return m.StartsWith("tools/", StringComparison.Ordinal) || m.Contains("nodraw", StringComparison.Ordinal) || m.Contains("skybox", StringComparison.Ordinal);
    }

    private static int ImportEditableBrushes(BspFile bsp, MapDocument doc, ImportSettings settings, ImportReport report,
        Func<string, string> mapper, List<int> worldBrushIndices, HashSet<int> ownedByOther, double scale, SkyboxRoom? skyboxRoom, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        bool scaleChanged = System.Math.Abs(scale - 1.0) > 1e-12;
        int done = 0, total = System.Math.Max(1, worldBrushIndices.Count), failed = 0, skippedClips = 0, nodrawOnly = 0, skyboxSolids = 0;
        foreach (int bi in worldBrushIndices)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            if (ownedByOther.Contains(bi)) continue;
            if (bi < 0 || bi >= bsp.Brushes.Count) continue;
            var brush = bsp.Brushes[bi];
            bool clip = BrushReconstructor.IsClipContents(brush.Contents);
            bool trigger = BrushReconstructor.IsTriggerContents(brush.Contents);
            if (clip && !settings.ImportPlayerClips) { skippedClips++; continue; }
            if (trigger && !settings.ImportTriggersAndClips) { skippedClips++; continue; }
            string? forced = trigger ? "tools/toolstrigger" : (clip ? "tools/toolsplayerclip" : null);
            var mesh = BrushReconstructor.ReconstructBrush(bsp, bi, out var buildStatus, mapper,
                stripNodraw: settings.StripNodrawFaces && !clip && !trigger,
                forcedSourceMaterial: forced, skipDisplacementSides: true);
            if (mesh == null || mesh.IsEmpty)
            {
                // Brushes made only of nodraw faces and displacement footprints are invisible by design; skip them quietly.
                if (buildStatus == BrushBuildStatus.AllNoDraw) { nodrawOnly++; continue; }
                failed++;
                report.Warn($"Brush {bi} could not be reconstructed (degenerate or open plane set).");
                continue;
            }
            if (skyboxRoom is { } room && MeshInsideRoom(mesh, Vector3.Zero, room))
            {
                skyboxSolids++;
                continue;
            }
            if (scaleChanged) mesh.ScalePositions(DVector3.Zero, new DVector3(scale, scale, scale));
            MapObjectKind kind = MapObjectKind.WorldGeometry;
            string layer = "World Geometry";
            if (clip) { kind = MapObjectKind.Clip; layer = "Clips"; }
            else if (trigger) { kind = MapObjectKind.Trigger; layer = "Triggers"; }
            else if (mesh.Materials.Count > 0 && mesh.Materials.All(m => m.Contains("skybox", StringComparison.OrdinalIgnoreCase))) { kind = MapObjectKind.Skybox; layer = "Skybox"; }
            var obj = new MapObject
            {
                Name = $"brush_{bi}",
                Kind = kind,
                Mesh = mesh,
                SourceBrushIndex = bi,
                SourceMaterial = mesh.Materials.FirstOrDefault() ?? "",
                Layer = layer,
            };
            obj.Tags["contents"] = brush.Contents.ToString(CultureInfo.InvariantCulture);
            obj.Tags["faces"] = mesh.Faces.Count.ToString(CultureInfo.InvariantCulture);
            doc.AddObject(obj);
            if (done % 64 == 0) Report(progress, "Building convex brushes", done, total, $"brush {bi}");
        }
        if (skippedClips > 0) report.Info($"Skipped {skippedClips} clip/trigger brushes by import settings.");
        if (nodrawOnly > 0) report.Info($"Skipped {nodrawOnly} invisible (all-nodraw) world brush(es).");
        Report(progress, "Building convex brushes", total, total, "");
        return skyboxSolids;
    }

    private static List<int> GetWorldFaceIndices(BspFile bsp)
    {
        var list = new List<int>();
        if (bsp.Models.Count > 0 && bsp.Models[0].NumFaces > 0)
        {
            var (first, count) = bsp.GetModelFaceRange(0);
            for (int i = first; i < first + count; i++) list.Add(i);
        }
        else
        {
            for (int i = 0; i < bsp.Faces.Count; i++) list.Add(i);
        }
        return list;
    }

    private static int ImportMergedRenderMesh(BspFile bsp, MapDocument doc, ImportSettings settings, ImportReport report,
        Func<string, string> mapper, double scale, SkyboxRoom? skyboxRoom, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        bool scaleChanged = System.Math.Abs(scale - 1.0) > 1e-12;
        var faceIndices = GetWorldFaceIndices(bsp);
        var groups = new Dictionary<string, List<MeshPolygon>>(StringComparer.OrdinalIgnoreCase);
        var groupSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var groupSmooth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int done = 0, total = System.Math.Max(1, faceIndices.Count), skipped = 0, skyboxFaces = 0;
        foreach (int fi in faceIndices)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            var face = bsp.Faces[fi];
            if (face.DispInfo >= 0) continue;
            var ti = bsp.GetFaceTexInfo(face);
            if (ti == null) continue;
            string source = bsp.GetFaceMaterialName(face);
            if (source.Length == 0) source = "tools/toolsnodraw";
            bool noDrawFlag = (ti.Flags & (BspSurfaceFlags.NoDraw | BspSurfaceFlags.Sky2D | BspSurfaceFlags.Sky | BspSurfaceFlags.Hint | BspSurfaceFlags.Skip)) != 0;
            if (settings.StripNodrawFaces && (noDrawFlag || IsNoDrawToolMaterial(source))) { skipped++; continue; }
            var idx = bsp.GetFaceVertexIndices(face, counterClockwise: true);
            if (idx.Count < 3) { skipped++; continue; }
            if (skyboxRoom is { } room && idx.All(vi => room.Contains(bsp.Vertices[vi], SkyboxRoomPad))) { skyboxFaces++; continue; }
            var (tw, th) = bsp.GetFaceTextureSize(face);
            var corners = new List<MeshCorner>(idx.Count);
            foreach (int vi in idx)
            {
                var p = bsp.Vertices[vi];
                corners.Add(new MeshCorner(p, bsp.ComputeUV(ti, tw, th, p)));
            }
            string mapped = mapper(source);
            if (!groups.TryGetValue(mapped, out var list))
            {
                list = new List<MeshPolygon>();
                groups[mapped] = list;
                groupSource[mapped] = source;
                groupSmooth[mapped] = face.SmoothingGroups != 0 ? 1 : 0;
            }
            list.Add(new MeshPolygon(corners, mapped, face.SmoothingGroups != 0 ? 1 : 0));
            if (done % 512 == 0) Report(progress, "Merging render faces", done, total, "");
        }
        int groupIndex = 0, built = 0;
        foreach (var kv in groups)
        {
            ct.ThrowIfCancellationRequested();
            var polys = kv.Value;
            if (polys.Count == 0) continue;
            var mesh = HalfEdgeMesh.FromPolygons($"render_{groupIndex}", polys, 0.02);
            if (mesh.IsEmpty) { groupIndex++; continue; }
            if (settings.MergeCoplanarFaces && mesh.Faces.Count > 1)
            {
                try { mesh.DissolveCoplanarFaces(0.5, 0.05); }
                catch (Exception ex) { report.Warn($"Coplanar merge failed for {kv.Key}: {ex.Message}"); }
            }
            if (scaleChanged) mesh.ScalePositions(DVector3.Zero, new DVector3(scale, scale, scale));
            var obj = new MapObject
            {
                Name = $"render_{Path.GetFileNameWithoutExtension(kv.Key)}_{groupIndex}",
                Kind = MapObjectKind.WorldGeometry,
                Mesh = mesh,
                SourceMaterial = groupSource.TryGetValue(kv.Key, out string? src) ? src : kv.Key,
                Layer = "World Geometry",
            };
            obj.Tags["mode"] = "merged";
            obj.Tags["generated_material"] = kv.Key;
            obj.Tags["source_faces"] = polys.Count.ToString(CultureInfo.InvariantCulture);
            obj.Tags["skipped_faces"] = skipped.ToString(CultureInfo.InvariantCulture);
            doc.AddObject(obj);
            built++;
            groupIndex++;
        }
        report.Info($"Merged render geometry: {built} material groups from {faceIndices.Count - skipped - skyboxFaces} faces ({skipped} tool/nodraw faces stripped).");
        Report(progress, "Merging render faces", total, total, "");
        return skyboxFaces;
    }
}
