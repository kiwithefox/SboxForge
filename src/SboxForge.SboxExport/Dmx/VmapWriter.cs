using System.Globalization;
using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.SboxExport.Dmx;

/// <summary>
/// Writes s&amp;box .vmap files: binary DMX 9 with a CMapRootElement / CMapWorld tree, one CMapMesh per solid and
/// CMapEntity elements with EditGameClassProps keys. Meshes use the CDmePolygonMesh half-edge layout that Hammer
/// itself writes: opposite half-edges sit at consecutive indices, and open surfaces use boundary half-edges that
/// have no owning face (-1) instead of hidden faces.
/// </summary>
public static class VmapWriter
{
    public const int FormatVersion = 29;
    public const string HeaderText = "<!-- dmx encoding binary 9 format vmap 29 -->";
    /// <summary>Largest angle between two faces that auto polish blends into one smooth vertex normal.</summary>
    public const float PolishSmoothingAngle = 60f;

    /// <summary>
    /// Auto polish normal smoothing. Every face corner averages the area-weighted normals of the faces around its
    /// welded vertex whose geometric normal lies within <paramref name="smoothingAngle"/> of the corner's own face.
    /// Flat faces keep their normal and edges sharper than the angle stay hard (box corners do not blend), so curved
    /// brushwork and terrain shade smoothly without rounding off sharp architecture.
    /// </summary>
    /// <param name="positions">Welded vertex positions.</param>
    /// <param name="faceCorners">Per face, the vertex index of each corner in winding order.</param>
    /// <returns>Per face, the unit normal of each corner in the same order as <paramref name="faceCorners"/>.</returns>
    public static Vector3[][] ComputeSmoothedNormals(IReadOnlyList<Vector3> positions, IReadOnlyList<int[]> faceCorners, float smoothingAngle = PolishSmoothingAngle)
    {
        int faceCount = faceCorners.Count;
        var faceNormal = new Vector3[faceCount];
        var faceWeight = new float[faceCount];
        var result = new Vector3[faceCount][];
        for (int f = 0; f < faceCount; f++)
        {
            var ids = faceCorners[f];
            result[f] = new Vector3[ids.Length];
            Vector3 n = Vector3.Zero;
            int count = ids.Length;
            for (int i = 0; i < count; i++)
            {
                Vector3 a = positions[ids[i]];
                Vector3 b = positions[ids[(i + 1) % count]];
                n.X += (a.Y - b.Y) * (a.Z + b.Z);
                n.Y += (a.Z - b.Z) * (a.X + b.X);
                n.Z += (a.X - b.X) * (a.Y + b.Y);
            }
            float len = n.Length();
            faceWeight[f] = len > 1e-8f ? len : 1e-8f;
            faceNormal[f] = len > 1e-12f ? n / len : Vector3.Zero;
            for (int i = 0; i < count; i++) result[f][i] = faceNormal[f];
        }

        var vertexFaces = new Dictionary<int, List<int>>(positions.Count);
        for (int f = 0; f < faceCount; f++)
        {
            var ids = faceCorners[f];
            for (int k = 0; k < ids.Length; k++)
            {
                int v = ids[k];
                if (!vertexFaces.TryGetValue(v, out var list)) { list = new List<int>(6); vertexFaces[v] = list; }
                list.Add(f);
            }
        }

        float cosLimit = MathF.Cos(smoothingAngle * (MathF.PI / 180f));
        for (int f = 0; f < faceCount; f++)
        {
            Vector3 fn = faceNormal[f];
            if (fn.LengthSquared() < 0.5f) continue;
            var ids = faceCorners[f];
            for (int k = 0; k < ids.Length; k++)
            {
                if (!vertexFaces.TryGetValue(ids[k], out var incident)) continue;
                Vector3 sum = Vector3.Zero;
                for (int i = 0; i < incident.Count; i++)
                {
                    int g = incident[i];
                    Vector3 gn = faceNormal[g];
                    if (g != f && Vector3.Dot(fn, gn) < cosLimit) continue;
                    sum += gn * faceWeight[g];
                }
                float sumLen = sum.Length();
                if (sumLen < 1e-8f) continue;
                Vector3 smooth = sum / sumLen;
                // A blend that points away from the face would light the polygon from behind; keep the face normal.
                if (Vector3.Dot(smooth, fn) > 0f) result[f][k] = smooth;
            }
        }
        return result;
    }

    /// <summary>
    /// Writes the vmap. materialRemap maps source material ids to the VMAT paths that were actually written and
    /// modelRemap maps source model ids (see <see cref="ModelSourceKey"/>) to the exported VMDL paths. Both remaps
    /// are applied while writing, so the document itself is never changed by an export.
    /// </summary>
    public static void Save(MapDocument doc, string path, string? skyName = null, string? skyMaterial = null, List<string>? warnings = null,
        IReadOnlyDictionary<string, string>? materialRemap = null, IReadOnlyDictionary<string, string>? modelRemap = null, bool autoPolish = false)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, Write(doc, skyName, skyMaterial, warnings, materialRemap, modelRemap, autoPolish));
    }

    public static byte[] Write(MapDocument doc, string? skyName = null, string? skyMaterial = null, List<string>? warnings = null,
        IReadOnlyDictionary<string, string>? materialRemap = null, IReadOnlyDictionary<string, string>? modelRemap = null, bool autoPolish = false)
    {
        var builder = new VmapBuilder(doc, skyName ?? "", skyMaterial ?? "", warnings ?? new List<string>(), materialRemap, modelRemap, autoPolish);
        return new DmxDocument("vmap", FormatVersion, builder.Build()).ToBytes();
    }

    private static string F(float v) => float.IsFinite(v) ? v.ToString("0.######", CultureInfo.InvariantCulture) : "0";

    private static int Clamp255(float v) => (int)System.Math.Clamp(System.MathF.Round(v), 0f, 255f);

    /// <summary>Lookup key for a model reference: "models/props/x.mdl", "props/x.mdl" and "props/x" all give "props/x".</summary>
    public static string ModelSourceKey(string? source)
    {
        string s = (source ?? "").Replace('\\', '/').Trim().ToLowerInvariant();
        if (s.Length == 0) return "";
        if (s.StartsWith("models/", StringComparison.Ordinal)) s = s["models/".Length..];
        if (s.EndsWith(".mdl", StringComparison.Ordinal)) s = s[..^4];
        return s.Trim('/');
    }

    private struct Corner
    {
        public int Vertex;
        public Vector2 Uv;
        public Vector3 Normal;
    }

    private sealed class BuildFace
    {
        public Corner[] Corners = Array.Empty<Corner>();
        public string Material = HalfEdgeMesh.DefaultMaterial;
    }

    private readonly struct MeshArrays
    {
        // Half-edges in Hammer's vmap layout: opposite half-edges sit at consecutive indices (2e, 2e + 1).
        // Boundary half-edges (the back side of an open edge) have Face = -1.
        public readonly int[] Origin, Dest, Next, Twin, Face;
        public readonly int[] FaceFirst;   // new half-edge index of the first corner of each face
        public readonly int[] CornerHe;    // corner in face order -> new half-edge index
        public MeshArrays(int[] origin, int[] dest, int[] next, int[] twin, int[] face, int[] faceFirst, int[] cornerHe)
        {
            Origin = origin; Dest = dest; Next = next; Twin = twin; Face = face; FaceFirst = faceFirst; CornerHe = cornerHe;
        }
    }

    private sealed class VmapBuilder
    {
        private const int MaxRealtimeCubemaps = 24;
        private readonly MapDocument _doc;
        private readonly string _skyName;
        private readonly string _skyMaterial;
        private readonly List<string> _warnings;
        private readonly Random _rng = new(0x5B0F);
        private readonly Dictionary<Guid, MapEntity> _entityById = new();
        // Source id -> exported VMAT and source model id -> exported VMDL. The exporter passes its remap tables so the
        // document (meshes, entity keys, object asset paths) is never rewritten by an export.
        private readonly Dictionary<string, string> _materialMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _modelMap = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _unmappedClasses = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _invisibleBrushClasses = new(StringComparer.OrdinalIgnoreCase);
        private readonly bool _autoPolish;
        private int _nextNodeId = 2;

        public VmapBuilder(MapDocument doc, string skyName, string skyMaterial, List<string> warnings,
            IReadOnlyDictionary<string, string>? materialRemap = null, IReadOnlyDictionary<string, string>? modelRemap = null, bool autoPolish = false)
        {
            _doc = doc;
            _skyName = skyName;
            _skyMaterial = NormalizeMaterialPath(skyMaterial);
            _warnings = warnings;
            _autoPolish = autoPolish;
            if (materialRemap != null)
            {
                foreach (var kv in materialRemap)
                {
                    string key = (kv.Key ?? "").Trim();
                    if (key.Length > 0 && !string.IsNullOrWhiteSpace(kv.Value)) _materialMap[key] = kv.Value.Trim();
                }
            }
            if (modelRemap != null)
            {
                foreach (var kv in modelRemap)
                {
                    string key = ModelSourceKey(kv.Key);
                    if (key.Length > 0 && !string.IsNullOrWhiteSpace(kv.Value)) _modelMap[key] = kv.Value.Trim();
                }
            }
        }

        private int NextNodeId() => _nextNodeId++;

        private ulong NextRefId()
        {
            ulong hi = (uint)_rng.Next();
            ulong lo = (uint)_rng.Next();
            ulong v = (hi << 32) | lo;
            return v == 0 ? 1UL : v;
        }

        public DmxElement Build()
        {
            foreach (var e in _doc.Entities) _entityById.TryAdd(e.Id, e);

            var worldObjects = new List<MapObject>();
            var props = new List<MapObject>();
            var entityObjects = new Dictionary<Guid, List<MapObject>>();
            int skipped = 0;
            foreach (var o in _doc.Objects)
            {
                if (o.Kind == MapObjectKind.StaticProp) { props.Add(o); continue; }
                if (o.Mesh.IsEmpty) continue;
                // Clips and triggers are invisible helper volumes in Source; keeping their solid geometry would
                // make invisible walls in s&box, so they are left out.
                if (o.Kind is MapObjectKind.Clip or MapObjectKind.Trigger) { skipped++; continue; }
                if (o.EntityId is Guid eid && _entityById.TryGetValue(eid, out var ent))
                {
                    string cls = (ent.ClassName ?? "").ToLowerInvariant();
                    if (cls == "worldspawn") { worldObjects.Add(o); continue; }
                    if (cls.StartsWith("trigger_", StringComparison.Ordinal)) { skipped++; continue; }
                    if (!entityObjects.TryGetValue(eid, out var list)) { list = new List<MapObject>(); entityObjects[eid] = list; }
                    list.Add(o);
                    continue;
                }
                worldObjects.Add(o);
            }
            if (skipped > 0) _warnings.Add($"vmap: skipped {skipped} invisible trigger/clip solid(s).");

            var children = new List<DmxElement?>();
            foreach (var o in worldObjects)
            {
                var mesh = BuildMesh(o, physicsNone: false);
                if (mesh != null) children.Add(mesh);
            }

            int cubemaps = 0, skippedCubemaps = 0;
            foreach (var ent in _doc.Entities)
            {
                if (string.Equals(ent.ClassName, "worldspawn", StringComparison.OrdinalIgnoreCase)) continue;
                if (entityObjects.TryGetValue(ent.Id, out var objs))
                {
                    var el = BuildBrushEntity(ent, objs);
                    if (el != null) children.Add(el);
                    continue;
                }
                // Brush entity without visible solids: the importer built only all-nodraw/toolsinvisible brushes.
                if (ent.Tags.TryGetValue("brush_geometry", out string? brushGeo) && string.Equals(brushGeo, "invisible", StringComparison.OrdinalIgnoreCase))
                {
                    Tally(_invisibleBrushClasses, (ent.ClassName ?? "").ToLowerInvariant());
                    continue;
                }
                var point = MapPointEntity(ent, ref cubemaps, ref skippedCubemaps);
                if (point != null) children.Add(point);
            }
            if (skippedCubemaps > 0)
                _warnings.Add($"vmap: skipped {skippedCubemaps} extra env_cubemap entities (limit {MaxRealtimeCubemaps}); each one becomes a realtime reflection probe in s&box.");

            // Static props: the s&box map loader only creates props for prop_dynamic / prop_animated / prop_physics.
            foreach (var o in props)
            {
                string sourceModel = o.Tags.TryGetValue("model", out string? tagModel) && tagModel.Length > 0 ? tagModel : (o.AssetPath ?? "");
                string? model = ResolveModel(sourceModel) ?? ResolveModel(o.AssetPath);
                if (model == null) { Tally(_unmappedClasses, "prop_static"); continue; }
                var sa = SourceAngles.FromQuaternion(o.Transform.Rotation);
                Vector3 av = new(sa.Pitch, sa.Yaw, sa.Roll);
                var keys = new List<(string, string)>
                {
                    ("classname", "prop_dynamic"),
                    ("model", model),
                    ("origin", MapEntity.FormatVector(o.Transform.Position)),
                    ("angles", MapEntity.FormatVector(av)),
                    ("scales", MapEntity.FormatVector(o.Transform.Scale)),
                    ("skin", o.Tags.TryGetValue("skin", out string? skin) && skin.Length > 0 ? skin : "0"),
                };
                children.Add(BuildEntity(o.Transform.Position, av, keys, null));
            }
            AddUnmappedWarnings();

            if (_skyMaterial.Length > 0)
            {
                var keys = new List<(string, string)>
                {
                    ("classname", "env_sky"),
                    ("targetname", "sky"),
                    ("skyname", _skyMaterial),
                    ("tint_color", "255 255 255 255"),
                };
                children.Add(BuildEntity(Vector3.Zero, Vector3.Zero, keys, null));
            }

            var root = new DmxElement("CMapRootElement", "root");
            root.Add("isprefab", DmxValue.Bool(false));
            root.Add("editorbuild", DmxValue.Int(9760));
            root.Add("editorversion", DmxValue.Int(400));
            root.Add("showgrid", DmxValue.Bool(true));
            root.Add("snaprotationangle", DmxValue.Int(15));
            root.Add("gridspacing", DmxValue.Float(64f));
            root.Add("show3dgrid", DmxValue.Bool(true));
            root.Add("itemFile", DmxValue.String(""));
            root.Add("defaultcamera", new DmxElement("CStoredCamera", "")
                .Add("position", DmxValue.Vector3(new Vector3(0, 0, 128)))
                .Add("lookat", DmxValue.Vector3(new Vector3(0, 128, 128))));
            root.Add("3dcameras", new DmxElement("CStoredCameras", "")
                .Add("activecamera", DmxValue.Int(-1))
                .Add("cameras", DmxValue.Elements(Array.Empty<DmxElement?>())));
            root.Add("world", BuildWorld(children));
            root.Add("visbility", BuildVisibility());
            root.Add("mapVariables", new DmxElement("CMapVariableSet", "")
                .Add("variableNames", DmxValue.Strings(Array.Empty<string>()))
                .Add("variableValues", DmxValue.Strings(Array.Empty<string>()))
                .Add("variableTypeNames", DmxValue.Strings(Array.Empty<string>()))
                .Add("variableTypeParameters", DmxValue.Strings(Array.Empty<string>()))
                .Add("m_ChoiceGroups", DmxValue.Elements(Array.Empty<DmxElement?>())));
            root.Add("rootSelectionSet", new DmxElement("CMapSelectionSet", "")
                .Add("children", DmxValue.Elements(Array.Empty<DmxElement?>()))
                .Add("selectionSetName", DmxValue.String(""))
                .Add("selectionSetData", DmxValue.Element(null)));
            root.Add("m_ReferencedMeshSnapshots", DmxValue.Elements(Array.Empty<DmxElement?>()));
            root.Add("m_bIsCordoning", DmxValue.Bool(false));
            root.Add("m_bCordonsVisible", DmxValue.Bool(false));
            root.Add("nodeInstanceData", DmxValue.Elements(Array.Empty<DmxElement?>()));
            return root;
        }

        private DmxElement BuildWorld(List<DmxElement?> children)
        {
            var world = new DmxElement("CMapWorld", "");
            world.Add("origin", DmxValue.Vector3(Vector3.Zero));
            world.Add("angles", DmxValue.QAngle(Vector3.Zero));
            world.Add("scales", DmxValue.Vector3(Vector3.One));
            world.Add("nodeID", DmxValue.Int(1));
            world.Add("referenceID", DmxValue.UInt64(0));
            world.Add("children", DmxValue.Elements(children));
            world.Add("editorOnly", DmxValue.Bool(false));
            world.Add("force_hidden", DmxValue.Bool(false));
            world.Add("transformLocked", DmxValue.Bool(false));
            world.Add("variableTargetKeys", DmxValue.Strings(Array.Empty<string>()));
            world.Add("variableNames", DmxValue.Strings(Array.Empty<string>()));
            world.Add("relayPlugData", BuildPlugList());
            world.Add("connectionsData", DmxValue.Elements(Array.Empty<DmxElement?>()));
            world.Add("entity_properties", new DmxElement("EditGameClassProps", ""));
            world.Add("nextDecalID", DmxValue.Int(0));
            world.Add("fixupEntityNames", DmxValue.Bool(true));
            world.Add("mapUsageType", DmxValue.String("standard"));
            return world;
        }

        private static DmxElement BuildPlugList() => new DmxElement("DmePlugList", "")
            .Add("names", DmxValue.Strings(Array.Empty<string>()))
            .Add("dataTypes", DmxValue.Ints(Array.Empty<int>()))
            .Add("plugTypes", DmxValue.Ints(Array.Empty<int>()))
            .Add("descriptions", DmxValue.Strings(Array.Empty<string>()));

        private static DmxElement BuildVisibility()
        {
            var vis = new DmxElement("CVisibilityMgr", "");
            vis.Add("origin", DmxValue.Vector3(Vector3.Zero));
            vis.Add("angles", DmxValue.QAngle(Vector3.Zero));
            vis.Add("scales", DmxValue.Vector3(Vector3.One));
            vis.Add("nodeID", DmxValue.Int(0));
            vis.Add("referenceID", DmxValue.UInt64(0));
            vis.Add("children", DmxValue.Elements(Array.Empty<DmxElement?>()));
            vis.Add("editorOnly", DmxValue.Bool(false));
            vis.Add("force_hidden", DmxValue.Bool(false));
            vis.Add("transformLocked", DmxValue.Bool(false));
            vis.Add("variableTargetKeys", DmxValue.Strings(Array.Empty<string>()));
            vis.Add("variableNames", DmxValue.Strings(Array.Empty<string>()));
            vis.Add("nodes", DmxValue.Elements(Array.Empty<DmxElement?>()));
            vis.Add("hiddenFlags", DmxValue.Ints(Array.Empty<int>()));
            return vis;
        }

        // ------------------------------------------------------------------ entities

        private DmxElement BuildEntity(Vector3 origin, Vector3 angles, List<(string Key, string Value)> props, List<DmxElement?>? children)
        {
            var propsEl = new DmxElement("EditGameClassProps", "");
            foreach (var (k, v) in props) propsEl.Add(k, DmxValue.String(v));

            var el = new DmxElement("CMapEntity", "");
            el.Add("origin", DmxValue.Vector3(origin));
            el.Add("angles", DmxValue.QAngle(angles));
            el.Add("scales", DmxValue.Vector3(Vector3.One));
            el.Add("nodeID", DmxValue.Int(NextNodeId()));
            el.Add("referenceID", DmxValue.UInt64(NextRefId()));
            el.Add("children", DmxValue.Elements(children ?? new List<DmxElement?>()));
            el.Add("editorOnly", DmxValue.Bool(false));
            el.Add("force_hidden", DmxValue.Bool(false));
            el.Add("transformLocked", DmxValue.Bool(false));
            el.Add("variableTargetKeys", DmxValue.Strings(Array.Empty<string>()));
            el.Add("variableNames", DmxValue.Strings(Array.Empty<string>()));
            el.Add("relayPlugData", BuildPlugList());
            el.Add("connectionsData", DmxValue.Elements(Array.Empty<DmxElement?>()));
            el.Add("entity_properties", propsEl);
            el.Add("hitNormal", DmxValue.Vector3(Vector3.UnitZ));
            el.Add("isProceduralEntity", DmxValue.Bool(false));
            return el;
        }

        private DmxElement? BuildBrushEntity(MapEntity ent, List<MapObject> objs)
        {
            string cls = (ent.ClassName ?? "").ToLowerInvariant();
            string solidKey = (ent.Get("solid") ?? "1").Trim();
            bool nonSolid = cls is "func_illusionary" or "func_water" || solidKey == "0" || solidKey == "2";

            var childMeshes = new List<DmxElement?>();
            foreach (var o in objs)
            {
                var mesh = BuildMesh(o, physicsNone: nonSolid);
                if (mesh != null) childMeshes.Add(mesh);
            }
            if (childMeshes.Count == 0)
            {
                // Invisible helpers (all-nodraw or toolsinvisible brushes) have no geometry to draw; report them so
                // nothing leaves the export without a trace.
                Tally(_invisibleBrushClasses, cls);
                return null;
            }

            var keys = new List<(string, string)>
            {
                ("classname", "func_brush"),
                ("solid", nonSolid ? "0" : "1"),
                ("rendercolor", ent.Get("rendercolor", "255 255 255")),
            };
            string target = ent.TargetName;
            if (target.Length > 0) keys.Add(("targetname", target));
            // The child meshes carry baked world-space vertices, so the entity sits at the origin.
            return BuildEntity(Vector3.Zero, Vector3.Zero, keys, childMeshes);
        }

        private DmxElement? MapPointEntity(MapEntity ent, ref int cubemaps, ref int skippedCubemaps)
        {
            string cls = (ent.ClassName ?? "").ToLowerInvariant();
            Vector3 origin = ent.Origin;
            var sa = ReadAngles(ent);
            Vector3 angles = new(sa.Pitch, sa.Yaw, sa.Roll);
            var keys = new List<(string, string)>();
            string target = ent.TargetName;

            if (cls.StartsWith("info_player_", StringComparison.Ordinal))
            {
                keys.Add(("classname", "info_player_start"));
                keys.Add(("origin", MapEntity.FormatVector(origin)));
                keys.Add(("angles", MapEntity.FormatVector(angles)));
                if (target.Length > 0) keys.Add(("targetname", target));
                return BuildEntity(origin, angles, keys, null);
            }

            switch (cls)
            {
                case "light_environment":
                {
                    ReadLightColor(ent, out int r, out int g, out int b, out float raw);
                    float mult = _doc.Settings.LightIntensityMultiplier > 0 ? _doc.Settings.LightIntensityMultiplier : 1f;
                    float brightness = System.Math.Clamp(raw / 255f * mult, 0.1f, 8f);
                    // Source stores the sun height as a negative pitch; s&box QAngle pitch is positive downwards.
                    float sunPitch = -ent.GetFloat("pitch", -45f);
                    float yaw = sa.Yaw;
                    var envAngles = new Vector3(sunPitch, yaw, 0f);
                    keys.Add(("classname", "light_environment"));
                    keys.Add(("enabled", "1"));
                    keys.Add(("color", $"{r} {g} {b}"));
                    keys.Add(("brightness", F(brightness)));
                    string amb = ent.Get("_ambient") ?? ent.Get("AmbientColor") ?? "";
                    var af = MapEntity.ParseFloats(amb);
                    keys.Add(("skycolor", af.Length >= 3 ? $"{Clamp255(af[0])} {Clamp255(af[1])} {Clamp255(af[2])}" : "128 160 200"));
                    keys.Add(("skyintensity", "1.0"));
                    keys.Add(("castshadows", "1"));
                    keys.Add(("fog_lighting", "2"));
                    if (target.Length > 0) keys.Add(("targetname", target));
                    return BuildEntity(origin, envAngles, keys, null);
                }
                case "light_spot":
                {
                    ReadLightColor(ent, out int r, out int g, out int b, out float raw);
                    float mult = _doc.Settings.LightIntensityMultiplier > 0 ? _doc.Settings.LightIntensityMultiplier : 1f;
                    float brightness = System.Math.Clamp(raw / 255f * mult, 0.05f, 8f);
                    float outer = ParseFloat(ent.Get("_cone") ?? ent.Get("OuterCone"), 60f);
                    float inner = ParseFloat(ent.Get("_inner_cone") ?? ent.Get("InnerCone"), 45f);
                    outer = System.Math.Clamp(outer, 1f, 90f);
                    inner = System.Math.Clamp(inner, 1f, System.MathF.Max(1f, outer - 1f));
                    float range = ParseFloat(ent.Get("_distance") ?? ent.Get("Range"), 512f);
                    keys.Add(("classname", "light_spot"));
                    keys.Add(("enabled", "1"));
                    keys.Add(("color", $"{r} {g} {b} 255"));
                    keys.Add(("brightness", F(brightness)));
                    keys.Add(("range", F(System.Math.Clamp(range, 32f, 32768f))));
                    keys.Add(("innerconeangle", F(inner)));
                    keys.Add(("outerconeangle", F(outer)));
                    keys.Add(("castshadows", "1"));
                    if (target.Length > 0) keys.Add(("targetname", target));
                    return BuildEntity(origin, angles, keys, null);
                }
                case "env_fog_controller":
                {
                    string fogColor = ent.Get("fogcolor") ?? ent.Get("FogColor") ?? "128 140 160";
                    var fc = MapEntity.ParseFloats(fogColor);
                    string colorText = fc.Length >= 3 ? $"{Clamp255(fc[0])} {Clamp255(fc[1])} {Clamp255(fc[2])}" : "128 140 160";
                    float start = ParseFloat(ent.Get("fogstart") ?? ent.Get("Start"), 0f);
                    float end = ParseFloat(ent.Get("fogend") ?? ent.Get("End"), 1024f);
                    float maxOpacity = ParseFloat(ent.Get("fogmaxdensity") ?? ent.Get("MaxDensity"), 1f);
                    keys.Add(("classname", "env_gradient_fog"));
                    keys.Add(("fogenabled", "1"));
                    keys.Add(("fogcolor", colorText));
                    keys.Add(("FogStart", F(start)));
                    keys.Add(("FogEnd", F(System.MathF.Max(end, start + 1f))));
                    keys.Add(("fogmaxopacity", F(System.Math.Clamp(maxOpacity, 0f, 1f))));
                    return BuildEntity(Vector3.Zero, Vector3.Zero, keys, null);
                }
                case "env_cubemap":
                case "env_cubemap_box":
                {
                    if (cubemaps >= MaxRealtimeCubemaps) { skippedCubemaps++; return null; }
                    string bmin = ent.Get("box_mins", "");
                    string bmax = ent.Get("box_maxs", "");
                    if (bmin.Length == 0 || bmax.Length == 0)
                    {
                        bmin = MapEntity.FormatVector(origin - new Vector3(64f));
                        bmax = MapEntity.FormatVector(origin + new Vector3(64f));
                    }
                    keys.Add(("classname", "env_cubemap"));
                    keys.Add(("box_mins", bmin));
                    keys.Add(("box_maxs", bmax));
                    keys.Add(("indoor_outdoor_level", ent.Get("indoor_outdoor_level", "0")));
                    keys.Add(("cubemap_feathering", "0"));
                    cubemaps++;
                    return BuildEntity(Vector3.Zero, Vector3.Zero, keys, null);
                }
            }

            // Additive prop entities: the s&box map loader creates props for prop_dynamic and treats it as static.
            if (cls.StartsWith("prop_", StringComparison.Ordinal))
            {
                string? model = ResolveModel(ent.Get("model") ?? ent.Get("Model"));
                if (model == null) { Tally(_unmappedClasses, cls); return null; }
                float scale = ParseFloat(ent.Get("scales") ?? ent.Get("Scale") ?? ent.Get("uniformscale") ?? ent.Get("modelscale"), 1f);
                if (!(scale > 0f)) scale = 1f;
                keys.Add(("classname", "prop_dynamic"));
                keys.Add(("model", model));
                keys.Add(("origin", MapEntity.FormatVector(origin)));
                keys.Add(("angles", MapEntity.FormatVector(angles)));
                keys.Add(("scales", $"{F(scale)} {F(scale)} {F(scale)}"));
                keys.Add(("skin", ent.Get("skin") ?? ent.Get("Skin") ?? "0"));
                string rc = ent.Get("rendercolor") ?? "";
                if (rc.Length > 0) keys.Add(("rendercolor", rc));
                if (target.Length > 0) keys.Add(("targetname", target));
                return BuildEntity(origin, angles, keys, null);
            }

            // Any remaining Source light class becomes a point light.
            if (cls == "light" || cls.StartsWith("light_", StringComparison.Ordinal))
            {
                ReadLightColor(ent, out int r, out int g, out int b, out float raw);
                float mult = _doc.Settings.LightIntensityMultiplier > 0 ? _doc.Settings.LightIntensityMultiplier : 1f;
                float brightness = System.Math.Clamp(raw / 255f * mult, 0.05f, 8f);
                float range = ParseFloat(ent.Get("_distance") ?? ent.Get("Range"), 512f);
                keys.Add(("classname", "light_omni"));
                keys.Add(("enabled", "1"));
                keys.Add(("color", $"{r} {g} {b} 255"));
                keys.Add(("brightness", F(brightness)));
                keys.Add(("range", F(System.Math.Clamp(range, 32f, 32768f))));
                keys.Add(("castshadows", "1"));
                if (target.Length > 0) keys.Add(("targetname", target));
                return BuildEntity(origin, Vector3.Zero, keys, null);
            }
            Tally(_unmappedClasses, cls.Length > 0 ? cls : "(no classname)");
            return null;
        }

        /// <summary>Entity mapping renames "angles" to "Angles" for props; read both spellings.</summary>
        private static SourceAngles ReadAngles(MapEntity ent)
        {
            string? raw = ent.Get("angles") ?? ent.Get("Angles");
            if (string.IsNullOrWhiteSpace(raw)) return SourceAngles.Zero;
            var f = MapEntity.ParseFloats(raw);
            return f.Length >= 3 ? new SourceAngles(f[0], f[1], f[2]) : SourceAngles.Zero;
        }

        private static void ReadLightColor(MapEntity ent, out int r, out int g, out int b, out float rawBrightness)
        {
            string raw = ent.Get("_light") ?? ent.Get("LightColor") ?? "";
            var f = MapEntity.ParseFloats(raw);
            r = f.Length > 0 ? Clamp255(f[0]) : 255;
            g = f.Length > 1 ? Clamp255(f[1]) : 255;
            b = f.Length > 2 ? Clamp255(f[2]) : 255;
            rawBrightness = f.Length > 3 ? f[3] : 255f;
            if (!float.IsFinite(rawBrightness) || rawBrightness <= 0f) rawBrightness = 255f;
        }

        private static float ParseFloat(string? text, float fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            return float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : fallback;
        }

        // ------------------------------------------------------------------ meshes

        // Vertices closer than this (world units) are treated as one corner. Reconstructed Source brushes can have
        // slivers where the same corner appears several times within a fraction of a unit; Hammer's mesh loader
        // crashes on such polygons, so they are merged and the collapsed faces are removed.
        private const float WeldEpsilon = 0.1f;
        private const float MinFaceArea = 0.001f;

        private DmxElement? BuildMesh(MapObject obj, bool physicsNone)
        {
            var mesh = obj.Mesh;
            var transform = obj.Transform;
            Quaternion rot = transform.Rotation;
            var positions = new List<Vector3>();
            var faces = new List<BuildFace>(mesh.Faces.Count);

            // Weld mesh vertices by world position (spatial hash with cells of WeldEpsilon).
            float eps2 = WeldEpsilon * WeldEpsilon;
            var weld = new int[mesh.Vertices.Count];
            Array.Fill(weld, -1);
            var cells = new Dictionary<(int X, int Y, int Z), List<int>>();
            var sourcePos = new Vector3[mesh.Vertices.Count];
            for (int v = 0; v < mesh.Vertices.Count; v++)
            {
                var p = transform.Apply(mesh.Vertices[v].Position);
                sourcePos[v] = new Vector3((float)p.X, (float)p.Y, (float)p.Z);
            }

            int Weld(int v)
            {
                if (v < 0 || v >= mesh.Vertices.Count) return -1;
                if (weld[v] >= 0) return weld[v];
                Vector3 p = sourcePos[v];
                if (!IsFinite(p)) return -1;
                int cx = (int)System.MathF.Floor(p.X / WeldEpsilon), cy = (int)System.MathF.Floor(p.Y / WeldEpsilon), cz = (int)System.MathF.Floor(p.Z / WeldEpsilon);
                int best = -1;
                float bestD = eps2;
                for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dz = -1; dz <= 1; dz++)
                {
                    if (!cells.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                    foreach (int w in list)
                    {
                        float d = Vector3.DistanceSquared(positions[w], p);
                        if (d <= bestD) { bestD = d; best = w; }
                    }
                }
                if (best < 0)
                {
                    best = positions.Count;
                    positions.Add(p);
                    if (!cells.TryGetValue((cx, cy, cz), out var own)) { own = new List<int>(4); cells[(cx, cy, cz)] = own; }
                    own.Add(best);
                }
                weld[v] = best;
                return best;
            }

            // Faces that cover the same corners as an earlier face (overlapping duplicates of a reconstructed brush
            // with repeated planes) are dropped; they have no half-edge twins and break Hammer's mesh loader.
            var seenFaces = new HashSet<string>();

            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                var face = mesh.Faces[f];
                var hes = mesh.GetFaceHalfEdges(f);
                int n = hes.Count;
                if (n < 3) continue;

                // Collect the welded corners. Repeated corners (a pinched polygon) collapse into one and the
                // duplicates are removed.
                var vs = new List<int>(n);
                var us = new List<Vector2>(n);
                var ns = new List<Vector3>(n);
                bool valid = true;
                for (int i = 0; i < n; i++)
                {
                    var he = mesh.HalfEdges[hes[i]];
                    int w = Weld(he.Origin);
                    if (w < 0) { valid = false; break; }
                    if (vs.Count > 0 && vs[^1] == w) continue;
                    Vector3 nrm = Vector3.Transform(he.Normal, rot);
                    if (!IsFinite(nrm) || nrm.LengthSquared() < 1e-12f) nrm = Vector3.Zero;
                    vs.Add(w);
                    us.Add(IsFinite(he.Uv) ? he.Uv : Vector2.Zero);
                    ns.Add(nrm);
                }
                if (!valid) continue;
                while (vs.Count > 1 && vs[0] == vs[^1]) { vs.RemoveAt(vs.Count - 1); us.RemoveAt(us.Count - 1); ns.RemoveAt(ns.Count - 1); }

                // Remove corners that continue a straight edge (no turn, no area).
                bool changed = true;
                while (changed && vs.Count > 3)
                {
                    changed = false;
                    for (int i = 0; i < vs.Count && vs.Count > 3; i++)
                    {
                        Vector3 a = positions[vs[(i + vs.Count - 1) % vs.Count]], b = positions[vs[i]], c = positions[vs[(i + 1) % vs.Count]];
                        Vector3 ab = b - a, bc = c - b;
                        float crossLen = Vector3.Cross(ab, bc).Length();
                        float scale = System.MathF.Max(ab.Length() * bc.Length(), 1e-12f);
                        if (crossLen <= 1e-4f * scale && Vector3.Dot(ab, bc) > 0f)
                        {
                            vs.RemoveAt(i); us.RemoveAt(i); ns.RemoveAt(i);
                            changed = true;
                            i--;
                        }
                    }
                }
                if (vs.Count < 3) continue;

                var corners = new Corner[vs.Count];
                for (int i = 0; i < corners.Length; i++) corners[i] = new Corner { Vertex = vs[i], Uv = us[i], Normal = ns[i] };
                Vector3 fn = PolygonNormal(corners, positions);
                if (!IsFinite(fn) || fn.Length() < 2f * MinFaceArea) continue; // zero-area face

                // Claim the corner set only after the face survives the area test, so a dropped sliver cannot
                // hide a later valid face with the same corners. Faces are compared as corner sets: two
                // coincident faces with opposite winding also count as duplicates and one is dropped.
                var key = new int[vs.Count];
                vs.CopyTo(key);
                Array.Sort(key);
                if (!seenFaces.Add(string.Join(",", key))) continue;

                fn = Vector3.Normalize(fn);
                for (int i = 0; i < corners.Length; i++)
                {
                    Vector3 cn = corners[i].Normal;
                    corners[i].Normal = cn.LengthSquared() < 1e-12f ? fn : Vector3.Normalize(cn);
                }
                string mat = HalfEdgeMesh.DefaultMaterial;
                if (face.Material >= 0 && face.Material < mesh.Materials.Count && !string.IsNullOrWhiteSpace(mesh.Materials[face.Material]))
                    mat = ResolveMaterial(mesh.Materials[face.Material]);
                faces.Add(new BuildFace { Corners = corners, Material = mat });
            }
            if (faces.Count == 0) return null;

            // Auto polish: blend the face normals of shallow creases into smooth vertex normals. Flat faces keep
            // their own normal, and edges sharper than PolishSmoothingAngle stay hard (a 90 degree box corner is
            // unchanged), so curved brushwork and terrain shade smoothly without rounding off sharp architecture.
            if (_autoPolish)
            {
                var cornerVerts = new int[faces.Count][];
                for (int f = 0; f < faces.Count; f++)
                {
                    var cornersOfFace = faces[f].Corners;
                    var ids = new int[cornersOfFace.Length];
                    for (int i = 0; i < ids.Length; i++) ids[i] = cornersOfFace[i].Vertex;
                    cornerVerts[f] = ids;
                }
                var smoothed = ComputeSmoothedNormals(positions, cornerVerts);
                for (int f = 0; f < faces.Count; f++)
                {
                    var cornersOfFace = faces[f].Corners;
                    for (int i = 0; i < cornersOfFace.Length; i++) cornersOfFace[i].Normal = smoothed[f][i];
                }
            }

            // Keep only vertices that a surviving face uses.
            var compact = new int[positions.Count];
            Array.Fill(compact, -1);
            var used = new List<Vector3>(positions.Count);
            foreach (var face in faces)
            {
                for (int i = 0; i < face.Corners.Length; i++)
                {
                    int w = face.Corners[i].Vertex;
                    if (compact[w] < 0) { compact[w] = used.Count; used.Add(positions[w]); }
                    face.Corners[i].Vertex = compact[w];
                }
            }
            positions = used;

            if (!TryBuildArrays(faces, out var arrays)) return null;

            var meshData = BuildMeshData(faces, arrays, positions);
            var node = new DmxElement("CMapMesh", "");
            node.Add("origin", DmxValue.Vector3(Vector3.Zero));
            node.Add("angles", DmxValue.QAngle(Vector3.Zero));
            node.Add("scales", DmxValue.Vector3(Vector3.One));
            node.Add("nodeID", DmxValue.Int(NextNodeId()));
            node.Add("referenceID", DmxValue.UInt64(NextRefId()));
            node.Add("children", DmxValue.Elements(Array.Empty<DmxElement?>()));
            node.Add("editorOnly", DmxValue.Bool(false));
            node.Add("force_hidden", DmxValue.Bool(false));
            node.Add("transformLocked", DmxValue.Bool(false));
            node.Add("variableTargetKeys", DmxValue.Strings(Array.Empty<string>()));
            node.Add("variableNames", DmxValue.Strings(Array.Empty<string>()));
            node.Add("cubeMapName", DmxValue.String(""));
            node.Add("lightGroup", DmxValue.String(""));
            node.Add("visexclude", DmxValue.Bool(false));
            node.Add("renderwithdynamic", DmxValue.Bool(false));
            node.Add("disableHeightDisplacement", DmxValue.Bool(false));
            node.Add("fademindist", DmxValue.Float(-1f));
            node.Add("fademaxdist", DmxValue.Float(0f));
            node.Add("bakelighting", DmxValue.Bool(true));
            node.Add("precomputelightprobes", DmxValue.Bool(true));
            node.Add("renderToCubemaps", DmxValue.Bool(true));
            node.Add("disableShadows", DmxValue.Bool(false));
            node.Add("smoothingAngle", DmxValue.Float(_autoPolish ? PolishSmoothingAngle : obj.Kind is MapObjectKind.Displacement or MapObjectKind.Mesh ? 45f : 0f));
            node.Add("tintColor", DmxValue.Color(255, 255, 255, 255));
            node.Add("physicsType", DmxValue.String(physicsNone ? "none" : "default"));
            node.Add("meshData", DmxValue.Element(meshData));
            node.Add("physicsSimplificationOverride", DmxValue.Bool(false));
            node.Add("physicsSimplificationError", DmxValue.Float(0.1f));
            node.Add("physicsTags", DmxValue.String("solid"));
            node.Add("physicsGroup", DmxValue.String(""));
            node.Add("physicsInteractsAs", DmxValue.String(""));
            node.Add("physicsInteractsWith", DmxValue.String(""));
            node.Add("physicsInteractsExclude", DmxValue.String(""));
            return node;
        }

        private static bool TryBuildArrays(List<BuildFace> faces, out MeshArrays arrays)
        {
            arrays = default;
            int faceCount = faces.Count;
            int cornerCount = 0;
            foreach (var f in faces) cornerCount += f.Corners.Length;
            if (cornerCount == 0) return false;

            // Original half-edges: one per face corner, in face order.
            var cornerNext = new int[cornerCount];
            var twin = new int[cornerCount];
            Array.Fill(twin, -1);
            var pairs = new Dictionary<long, (List<int> Fwd, List<int> Rev)>(cornerCount / 2 + 1);
            int cursor = 0;
            for (int fi = 0; fi < faceCount; fi++)
            {
                var corners = faces[fi].Corners;
                int n = corners.Length;
                for (int k = 0; k < n; k++)
                {
                    int idx = cursor + k;
                    int a = corners[k].Vertex, b = corners[(k + 1) % n].Vertex;
                    if (a == b) return false;
                    cornerNext[idx] = k + 1 == n ? cursor : idx + 1;
                    long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                    if (!pairs.TryGetValue(key, out var lists))
                    {
                        lists = (new List<int>(1), new List<int>(1));
                        pairs[key] = lists;
                    }
                    if (a < b) lists.Fwd.Add(idx); else lists.Rev.Add(idx);
                }
                cursor += n;
            }

            // Pair opposite corners of every shared edge. A well-formed oriented surface has one corner in each
            // direction per edge; any extra corner (non-manifold or two faces on the same side) stays a boundary.
            foreach (var kv in pairs)
            {
                var (fwd, rev) = kv.Value;
                int common = System.Math.Min(fwd.Count, rev.Count);
                for (int i = 0; i < common; i++)
                {
                    twin[fwd[i]] = rev[i];
                    twin[rev[i]] = fwd[i];
                }
            }

            // Emit half-edges so every opposite pair sits at consecutive indices (2e, 2e + 1). A corner without an
            // opposite corner gets a boundary half-edge with no face (Face = -1), as Hammer writes for open meshes.
            var cornerHe = new int[cornerCount];
            var boundaryHe = new int[cornerCount];
            Array.Fill(cornerHe, -1);
            Array.Fill(boundaryHe, -1);
            int pairCount = 0;
            for (int i = 0; i < cornerCount; i++)
            {
                if (cornerHe[i] >= 0) continue;
                int first = pairCount * 2;
                cornerHe[i] = first;
                int t = twin[i];
                if (t >= 0) cornerHe[t] = first + 1;
                else boundaryHe[i] = first + 1;
                pairCount++;
            }

            int heCount = pairCount * 2;
            var origin = new int[heCount];
            var dest = new int[heCount];
            var next = new int[heCount];
            var opp = new int[heCount];
            var face = new int[heCount];
            Array.Fill(face, -1);
            for (int e = 0; e < pairCount; e++)
            {
                opp[2 * e] = 2 * e + 1;
                opp[2 * e + 1] = 2 * e;
            }

            var faceFirst = new int[faceCount];
            cursor = 0;
            for (int fi = 0; fi < faceCount; fi++)
            {
                var corners = faces[fi].Corners;
                int n = corners.Length;
                int start = cursor;
                faceFirst[fi] = cornerHe[start];
                for (int k = 0; k < n; k++)
                {
                    int idx = start + k;
                    int he = cornerHe[idx];
                    origin[he] = corners[k].Vertex;
                    dest[he] = corners[(k + 1) % n].Vertex;
                    face[he] = fi;
                    next[he] = cornerHe[start + (k + 1) % n];
                }
                cursor += n;
            }
            for (int i = 0; i < cornerCount; i++)
            {
                int p = boundaryHe[i];
                if (p < 0) continue;
                int he = cornerHe[i];
                origin[p] = dest[he];
                dest[p] = origin[he];
            }

            // Boundary half-edges trace the open rim of the surface: from a boundary corner, step along its face,
            // and when the next edge is shared, cross it into the neighbouring face and continue. The no-face
            // half-edges follow each rim loop backwards.
            var rim = new List<int>();
            for (int i = 0; i < cornerCount; i++) if (boundaryHe[i] >= 0) rim.Add(i);
            if (rim.Count > 0)
            {
                var successor = new Dictionary<int, int>(rim.Count);
                bool closed = true;
                foreach (int h in rim)
                {
                    int x = h, found = -1;
                    for (int guard = 0; guard <= cornerCount; guard++)
                    {
                        int y = cornerNext[x];
                        if (boundaryHe[y] >= 0) { found = y; break; }
                        int t = twin[y];
                        if (t < 0) break;
                        x = t;
                    }
                    if (found < 0) { closed = false; break; }
                    successor[h] = found;
                }
                var previous = new Dictionary<int, int>(rim.Count);
                if (closed)
                {
                    foreach (var kv in successor)
                    {
                        if (previous.ContainsKey(kv.Value)) { closed = false; break; }
                        previous[kv.Value] = kv.Key;
                    }
                    if (closed && previous.Count != rim.Count) closed = false;
                }
                foreach (int h in rim)
                {
                    int p = boundaryHe[h];
                    // A degenerate, non-manifold rim keeps a valid half-edge graph by closing the half-edge on itself.
                    next[p] = closed ? boundaryHe[previous[h]] : p;
                }
            }

            arrays = new MeshArrays(origin, dest, next, opp, face, faceFirst, cornerHe);
            return true;
        }

        private static Vector3 PolygonNormal(Corner[] corners, List<Vector3> positions)
        {
            Vector3 n = Vector3.Zero;
            int count = corners.Length;
            for (int i = 0; i < count; i++)
            {
                Vector3 a = positions[corners[i].Vertex];
                Vector3 b = positions[corners[(i + 1) % count].Vertex];
                n.X += (a.Y - b.Y) * (a.Z + b.Z);
                n.Y += (a.Z - b.Z) * (a.X + b.X);
                n.Z += (a.X - b.X) * (a.Y + b.Y);
            }
            return n;
        }

        private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        private static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

        private static int[] Range(int count)
        {
            var arr = new int[count];
            for (int i = 0; i < count; i++) arr[i] = i;
            return arr;
        }

        private DmxElement BuildMeshData(List<BuildFace> faces, MeshArrays a, List<Vector3> positions)
        {
            int heCount = a.Origin.Length;
            int faceCount = faces.Count;
            int vertexCount = positions.Count;

            // vertexEdgeIndices: one half-edge leaving each vertex; like Hammer, prefer a half-edge that owns a face.
            var vertexEdge = new int[vertexCount];
            Array.Fill(vertexEdge, -1);
            for (int i = 0; i < heCount; i++)
            {
                if (a.Face[i] < 0) continue;
                int o = a.Origin[i];
                if (vertexEdge[o] < 0) vertexEdge[o] = i;
            }
            for (int i = 0; i < heCount; i++)
            {
                int o = a.Origin[i];
                if (vertexEdge[o] < 0) vertexEdge[o] = i;
            }

            var uvs = new Vector2[heCount];
            var normals = new Vector3[heCount];
            var faceMat = new int[faceCount];
            var materials = new List<string>();
            var materialIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            int cursor = 0;
            for (int fi = 0; fi < faceCount; fi++)
            {
                var face = faces[fi];
                int n = face.Corners.Length;
                for (int k = 0; k < n; k++)
                {
                    int he = a.CornerHe[cursor + k];
                    uvs[he] = face.Corners[k].Uv;
                    normals[he] = face.Corners[k].Normal;
                }
                cursor += n;
                if (!materialIndex.TryGetValue(face.Material, out int mi))
                {
                    mi = materials.Count;
                    materials.Add(face.Material);
                    materialIndex[face.Material] = mi;
                }
                faceMat[fi] = mi;
            }

            // One edge data row per undirected edge: both half-edges of pair e use row e.
            int edgeRows = heCount / 2;
            var edgeDataIndex = new int[heCount];
            for (int i = 0; i < heCount; i++) edgeDataIndex[i] = i >> 1;

            var texScale = new Vector2[faceCount];
            var axisU = new Vector4[faceCount];
            var axisV = new Vector4[faceCount];
            for (int i = 0; i < faceCount; i++)
            {
                texScale[i] = new Vector2(0.25f, 0.25f);
                axisU[i] = new Vector4(1, 0, 0, 0);
                axisV[i] = new Vector4(0, 1, 0, 0);
            }

            var data = new DmxElement("CDmePolygonMesh", "");
            data.Add("vertexEdgeIndices", DmxValue.Ints(vertexEdge));
            data.Add("vertexDataIndices", DmxValue.Ints(Range(vertexCount)));
            data.Add("edgeVertexIndices", DmxValue.Ints(a.Dest));
            data.Add("edgeOppositeIndices", DmxValue.Ints(a.Twin));
            data.Add("edgeNextIndices", DmxValue.Ints(a.Next));
            data.Add("edgeFaceIndices", DmxValue.Ints(a.Face));
            data.Add("edgeDataIndices", DmxValue.Ints(edgeDataIndex));
            data.Add("edgeVertexDataIndices", DmxValue.Ints(Range(heCount)));
            data.Add("faceEdgeIndices", DmxValue.Ints(a.FaceFirst));
            data.Add("faceDataIndices", DmxValue.Ints(Range(faceCount)));
            data.Add("materials", DmxValue.Strings(materials));
            data.Add("vertexData", DataArray(vertexCount,
                Stream("position", 3, DmxValue.Vector3s(positions.ToArray()))));
            data.Add("faceVertexData", DataArray(heCount,
                Stream("texcoord", 1, DmxValue.Vector2s(uvs)),
                Stream("normal", 1, DmxValue.Vector3s(normals))));
            data.Add("edgeData", DataArray(edgeRows,
                Stream("flags", 3, DmxValue.Ints(new int[edgeRows]))));
            data.Add("faceData", DataArray(faceCount,
                Stream("textureScale", 0, DmxValue.Vector2s(texScale)),
                Stream("textureAxisU", 0, DmxValue.Vector4s(axisU)),
                Stream("textureAxisV", 0, DmxValue.Vector4s(axisV)),
                Stream("materialindex", 8, DmxValue.Ints(faceMat)),
                Stream("flags", 3, DmxValue.Ints(new int[faceCount])),
                Stream("lightmapScaleBias", 1, DmxValue.Ints(new int[faceCount]))));
            data.Add("subdivisionData", new DmxElement("CDmePolygonMeshSubdivisionData", "")
                .Add("subdivisionLevels", DmxValue.Ints(new int[heCount]))
                .Add("streams", DmxValue.Elements(Array.Empty<DmxElement?>())));
            return data;
        }

        private static DmxElement DataArray(int size, params DmxElement[] streams) => new DmxElement("CDmePolygonMeshDataArray", "")
            .Add("size", DmxValue.Int(size))
            .Add("streams", DmxValue.Elements(streams));

        private static DmxElement Stream(string semantic, int dataStateFlags, DmxValue data) => new DmxElement("CDmePolygonMeshDataStream", semantic + ":0")
            .Add("standardAttributeName", DmxValue.String(semantic))
            .Add("semanticName", DmxValue.String(semantic))
            .Add("semanticIndex", DmxValue.Int(0))
            .Add("vertexBufferLocation", DmxValue.Int(0))
            .Add("dataStateFlags", DmxValue.Int(dataStateFlags))
            .Add("subdivisionBinding", DmxValue.Element(null))
            .Add("data", data);

        // ------------------------------------------------------------------ remap

        private string? ResolveModel(string? source)
        {
            string raw = (source ?? "").Replace('\\', '/').Trim();
            if (raw.Length == 0) return null;
            // Already an exported model reference: pass it through.
            if (raw.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
                return raw.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? raw : "models/" + raw.TrimStart('/');
            string key = ModelSourceKey(raw);
            return key.Length > 0 && _modelMap.TryGetValue(key, out string? mapped) && mapped.Length > 0 ? mapped : null;
        }

        private string ResolveMaterial(string? source)
        {
            string path = NormalizeMaterialPath(source);
            const string prefix = "materials/";
            if (_materialMap.Count > 0 && path.StartsWith(prefix, StringComparison.Ordinal))
            {
                string id = path[prefix.Length..];
                if (id.EndsWith(".vmat", StringComparison.Ordinal)) id = id[..^5];
                if (id.StartsWith("sboxforge/tools_", StringComparison.OrdinalIgnoreCase)) id = "tools/" + id["sboxforge/tools_".Length..];
                if (_materialMap.TryGetValue(id, out string? mapped) && mapped.Length > 0) return NormalizeMaterialPath(mapped);
            }
            return path;
        }

        private static void Tally(Dictionary<string, int> counts, string key)
        {
            key = (key ?? "").Trim().ToLowerInvariant();
            if (key.Length == 0) key = "(no classname)";
            counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
        }

        private static string FormatCounts(Dictionary<string, int> counts)
        {
            var ordered = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
            const int max = 20;
            string text = string.Join(", ", ordered.Take(max).Select(kv => $"{kv.Key} ({kv.Value})"));
            if (ordered.Count > max) text += $", and {ordered.Count - max} more class(es)";
            return text;
        }

        private void AddUnmappedWarnings()
        {
            if (_unmappedClasses.Count > 0)
            {
                int total = _unmappedClasses.Values.Sum();
                _warnings.Add($"vmap: {total} entities have no s&box equivalent and were not exported: {FormatCounts(_unmappedClasses)}.");
            }
            if (_invisibleBrushClasses.Count > 0)
            {
                int total = _invisibleBrushClasses.Values.Sum();
                _warnings.Add($"vmap: {total} brush entities have no visible geometry (all-nodraw or toolsinvisible brushes) and were not exported: {FormatCounts(_invisibleBrushClasses)}.");
            }
        }

        private static string NormalizeMaterialPath(string? material)
        {
            string s = (material ?? "").Replace('\\', '/').Trim().ToLowerInvariant();
            if (s.Length == 0) return "";
            if (!s.StartsWith("materials/", StringComparison.Ordinal)) s = "materials/" + s;
            if (!s.EndsWith(".vmat", StringComparison.Ordinal))
            {
                if (s.EndsWith(".png", StringComparison.Ordinal) || s.EndsWith(".tga", StringComparison.Ordinal) || s.EndsWith(".jpg", StringComparison.Ordinal)) return s;
                s += ".vmat";
            }
            return s;
        }
    }
}
