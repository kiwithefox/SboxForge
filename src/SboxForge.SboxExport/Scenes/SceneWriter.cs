using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.SboxExport.Scenes;

/// <summary>Writes the s&amp;box .scene JSON: GameObjects with MapMesh/MapEntity components mirroring the .vmap contents.</summary>
public static class SceneWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Save(MapDocument doc, string path, string addonIdent, string mapName, string? skyName = null, string? skyMaterial = null)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, Write(doc, addonIdent, mapName, skyName, skyMaterial));
    }

    public static string Write(MapDocument doc, string addonIdent, string mapName, string? skyName = null, string? skyMaterial = null)
    {
        string vmapRel = $"maps/{mapName}.vmap";
        var objectsByEntity = new Dictionary<Guid, MapObject>();
        foreach (var o in doc.Objects)
            if (o.EntityId.HasValue && !objectsByEntity.ContainsKey(o.EntityId.Value)) objectsByEntity[o.EntityId.Value] = o;

        var entityComponentOnObject = new Dictionary<Guid, Dictionary<string, object?>>();
        var standaloneEntities = new List<MapEntity>();
        foreach (var e in doc.Entities)
        {
            if (objectsByEntity.ContainsKey(e.Id)) entityComponentOnObject[e.Id] = BuildEntityComponent(e);
            else if (!e.ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase)) standaloneEntities.Add(e);
        }

        var gameObjects = new List<Dictionary<string, object?>>();
        foreach (var o in doc.Objects)
        {
            var components = new List<Dictionary<string, object?>> { BuildMeshComponent(o, vmapRel) };
            if (o.EntityId.HasValue && entityComponentOnObject.TryGetValue(o.EntityId.Value, out var ec)) components.Add(ec);
            else if (o.Kind == MapObjectKind.StaticProp) components.Add(BuildPropEntityComponent(o));
            var go = new Dictionary<string, object?>
            {
                ["__guid"] = o.Id.ToString(),
                ["Name"] = string.IsNullOrWhiteSpace(o.Name) ? "Object" : o.Name,
                ["Enabled"] = o.Visible,
                ["Layer"] = o.Layer,
                ["Position"] = FormatVec(o.Transform.Position),
                ["Rotation"] = FormatQuat(o.Transform.Rotation),
                ["Scale"] = FormatVec(o.Transform.Scale),
                ["Tags"] = o.Kind + (o.Locked ? ",locked" : ""),
                ["Components"] = components,
            };
            gameObjects.Add(go);
        }

        int idx = 0;
        foreach (var e in standaloneEntities)
        {
            string name = e.TargetName.Length > 0 ? e.TargetName : $"{e.ClassName}_{idx}";
            idx++;
            var go = new Dictionary<string, object?>
            {
                ["__guid"] = Guid.NewGuid().ToString(),
                ["Name"] = name,
                ["Enabled"] = e.Visible,
                ["Layer"] = e.Layer,
                ["Position"] = FormatVec(e.Origin),
                ["Rotation"] = FormatQuat(SourceAngles.ToQuaternion(e.Angles)),
                ["Scale"] = "1,1,1",
                ["Tags"] = $"entity,{e.ClassName}" + (e.IsBrushEntity ? ",brush_entity" : ""),
                ["Components"] = new List<Dictionary<string, object?>> { BuildEntityComponent(e) },
            };
            gameObjects.Add(go);
        }

        var scene = new Dictionary<string, object?>
        {
            ["ResourceVersion"] = 2,
            ["Title"] = doc.Name,
            ["Description"] = "Exported by SboxForge from a Source 1 BSP map.",
            ["MapName"] = mapName,
            ["AddonIdent"] = addonIdent,
            ["Skybox"] = new Dictionary<string, object?>
            {
                ["Name"] = skyName ?? "",
                ["Material"] = skyMaterial ?? "",
                ["Scale"] = doc.SkyboxScale,
                ["CameraOrigin"] = FormatVec(doc.SkyCameraOrigin),
                ["HasCamera"] = doc.HasSkyCamera,
            },
            ["SceneProperties"] = new Dictionary<string, object?>
            {
                ["WorldScale"] = doc.Settings.WorldScale,
                ["ObjectCount"] = doc.Objects.Count,
                ["EntityCount"] = doc.Entities.Count,
                ["ImportedFrom"] = doc.LastReport?.SourceFile ?? "",
                ["GameProfile"] = doc.LastReport?.GameProfile ?? "",
                ["Generator"] = "SboxForge 1.0",
            },
            ["GameObjects"] = gameObjects,
        };
        return JsonSerializer.Serialize(scene, Options);
    }

    private static string FormatVec(Vector3 v) =>
        FormattableString.Invariant($"{v.X:0.######},{v.Y:0.######},{v.Z:0.######}");

    private static string FormatQuat(Quaternion q) =>
        FormattableString.Invariant($"{q.X:0.######},{q.Y:0.######},{q.Z:0.######},{q.W:0.######}");

    private static Dictionary<string, object?> BuildMeshComponent(MapObject o, string vmapRel)
    {
        int faceCount = o.Mesh.Faces.Count, vertexCount = o.Mesh.Vertices.Count, triangles = 0;
        for (int f = 0; f < faceCount; f++) triangles += System.Math.Max(0, o.Mesh.TriangulateFace(f).Count);
        string primaryMaterial = o.Mesh.IsEmpty ? "" : o.Mesh.Materials.FirstOrDefault() ?? "";
        var comp = new Dictionary<string, object?>
        {
            ["__type"] = "Sandbox.MapMesh",
            ["__guid"] = Guid.NewGuid().ToString(),
            ["VmapFile"] = vmapRel,
            ["ObjectId"] = o.Id.ToString(),
            ["Kind"] = o.Kind.ToString(),
            ["SourceBrush"] = o.SourceBrushIndex,
            ["SourceFace"] = o.SourceFaceIndex,
            ["SourceModel"] = o.SourceModelIndex,
            ["SourceMaterial"] = o.SourceMaterial,
            ["MaterialOverride"] = primaryMaterial,
            ["Materials"] = o.Mesh.Materials.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            ["VertexCount"] = vertexCount,
            ["FaceCount"] = faceCount,
            ["TriangleCount"] = triangles,
        };
        if (!string.IsNullOrEmpty(o.AssetPath))
        {
            comp["Model"] = o.AssetPath;
            comp["IsModelPlaceholder"] = o.Mesh.IsEmpty;
        }
        if (o.Tags.Count > 0) comp["ObjectTags"] = new Dictionary<string, string>(o.Tags);
        return comp;
    }

    private static Dictionary<string, object?> BuildPropEntityComponent(MapObject o)
    {
        string model = o.Tags.TryGetValue("model", out string? m) ? m : o.SourceMaterial;
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["classname"] = "prop_static",
            ["model"] = model,
            ["origin"] = FormatVec(o.Transform.Position),
            ["skin"] = o.Tags.TryGetValue("skin", out string? skin) ? skin : "0",
        };
        return new Dictionary<string, object?>
        {
            ["__type"] = "Sandbox.MapEntity",
            ["__guid"] = Guid.NewGuid().ToString(),
            ["EntityId"] = "",
            ["SourceClass"] = "prop_static",
            ["MappedClass"] = o.Tags.TryGetValue("mapped_class", out string? mapped) && mapped.Length > 0 ? mapped : "StaticProp",
            ["Layer"] = o.Layer,
            ["BrushModelIndex"] = 0,
            ["KeyValues"] = keys,
            ["Connections"] = new List<Dictionary<string, object?>>(),
            ["Tags"] = new Dictionary<string, string>(o.Tags),
        };
    }

    private static Dictionary<string, object?> BuildEntityComponent(MapEntity e)
    {
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in e.KeyValues) keys[kv.Key] = kv.Value;
        var connections = new List<Dictionary<string, object?>>();
        foreach (var c in e.Connections)
        {
            connections.Add(new Dictionary<string, object?>
            {
                ["Output"] = c.Output, ["Target"] = c.Target, ["Input"] = c.Input, ["Parameters"] = c.Parameters, ["Delay"] = c.Delay, ["TimesToFire"] = c.TimesToFire,
            });
        }
        return new Dictionary<string, object?>
        {
            ["__type"] = "Sandbox.MapEntity",
            ["__guid"] = Guid.NewGuid().ToString(),
            ["EntityId"] = e.Id.ToString(),
            ["SourceClass"] = e.ClassName,
            ["MappedClass"] = string.IsNullOrEmpty(e.MappedClass) ? e.ClassName : e.MappedClass,
            ["Layer"] = e.Layer,
            ["BrushModelIndex"] = e.SourceModelIndex,
            ["KeyValues"] = keys,
            ["Connections"] = connections,
            ["Tags"] = new Dictionary<string, string>(e.Tags),
        };
    }
}
