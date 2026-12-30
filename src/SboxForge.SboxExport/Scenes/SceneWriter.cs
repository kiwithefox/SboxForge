using System.Text.Encodings.Web;
using System.Text.Json;

namespace SboxForge.SboxExport.Scenes;

/// <summary>
/// Writes the s&amp;box .scene file for an exported map: the real ResourceVersion 3 scene format with a single root
/// GameObject that carries a Sandbox.MapInstance component pointing at maps/&lt;map&gt;.vmap. Geometry, lights and
/// entities live inside the .vmap; the s&amp;box editor loads the compiled map through MapInstance.
/// </summary>
public static class SceneWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Save(string path, string mapName)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, Write(mapName));
    }

    public static string Write(string mapName)
    {
        string vmapRel = $"maps/{mapName}.vmap";

        var mapInstance = new Dictionary<string, object?>
        {
            ["__type"] = "Sandbox.MapInstance",
            ["__guid"] = Guid.NewGuid().ToString(),
            ["__enabled"] = true,
            ["Flags"] = 0,
            ["__version"] = 1,
            ["EnableCollision"] = true,
            ["MapName"] = vmapRel,
            ["NoOrigin"] = false,
            ["OnComponentDestroy"] = null,
            ["OnComponentDisabled"] = null,
            ["OnComponentEnabled"] = null,
            ["OnComponentFixedUpdate"] = null,
            ["OnComponentStart"] = null,
            ["OnComponentUpdate"] = null,
            ["OnMapLoaded"] = null,
            ["OnMapUnloaded"] = null,
            ["UseMapFromLaunch"] = false,
        };

        var root = new Dictionary<string, object?>
        {
            ["__guid"] = Guid.NewGuid().ToString(),
            ["__version"] = 2,
            ["Flags"] = 0,
            ["Name"] = "Map",
            ["Position"] = "0,0,0",
            ["Rotation"] = "0,0,0,1",
            ["Scale"] = "1,1,1",
            ["Tags"] = "",
            ["Enabled"] = true,
            ["NetworkMode"] = 2,
            ["NetworkFlags"] = 0,
            ["NetworkOrphaned"] = 0,
            ["NetworkTransmit"] = true,
            ["OwnerTransfer"] = 1,
            ["Components"] = new object?[] { mapInstance },
            ["Children"] = Array.Empty<object?>(),
        };

        var sceneProperties = new Dictionary<string, object?>
        {
            ["NetworkInterpolation"] = true,
            ["TimeScale"] = 1,
            ["WantsSystemScene"] = true,
            ["Metadata"] = new Dictionary<string, object?>(),
            ["NavMesh"] = new Dictionary<string, object?>
            {
                ["Enabled"] = false,
                ["IncludeStaticBodies"] = true,
                ["IncludeKeyframedBodies"] = true,
                ["EditorAutoUpdate"] = false,
                ["AgentHeight"] = 64,
                ["AgentRadius"] = 16,
                ["AgentStepSize"] = 18,
                ["AgentMaxSlope"] = 40,
                ["ExcludedBodies"] = "",
                ["IncludedBodies"] = "",
                ["CustomBounds"] = false,
            },
        };

        var scene = new Dictionary<string, object?>
        {
            ["__guid"] = Guid.NewGuid().ToString(),
            ["GameObjects"] = new object?[] { root },
            ["SceneProperties"] = sceneProperties,
            ["ResourceVersion"] = 3,
            ["Title"] = null,
            ["Description"] = null,
            ["__references"] = Array.Empty<object?>(),
            ["__version"] = 3,
        };
        return JsonSerializer.Serialize(scene, Options);
    }
}
