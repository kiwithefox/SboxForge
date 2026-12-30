using System.Text.Json;
using System.Text.Json.Serialization;
using SboxForge.Core.Document;

namespace SboxForge.Core.Conversion;

public sealed class EntityMappingRule
{
    public string? Target { get; set; }
    public bool Drop { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
    [JsonPropertyName("key_map")] public Dictionary<string, string>? KeyMap { get; set; }
    [JsonPropertyName("key_remove")] public List<string>? KeyRemove { get; set; }
    [JsonPropertyName("key_add")] public Dictionary<string, string>? KeyAdd { get; set; }
}

public sealed class EntityPrefixRule
{
    public string Prefix { get; set; } = "";
    public string? Target { get; set; }
    public bool Drop { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
    [JsonPropertyName("key_map")] public Dictionary<string, string>? KeyMap { get; set; }
    [JsonPropertyName("key_remove")] public List<string>? KeyRemove { get; set; }
    [JsonPropertyName("key_add")] public Dictionary<string, string>? KeyAdd { get; set; }
}

public sealed class EntityMappingFile
{
    public int Version { get; set; } = 1;
    public string? Description { get; set; }
    [JsonPropertyName("global_key_map")] public Dictionary<string, string>? GlobalKeyMap { get; set; }
    public Dictionary<string, EntityMappingRule>? Entities { get; set; }
    public List<EntityPrefixRule>? Prefixes { get; set; }
}

public sealed class EntityMappingResult
{
    public string OriginalClass { get; set; } = "";
    public string TargetClass { get; set; } = "";
    public bool Dropped { get; set; }
    public bool HasRule { get; set; }
    public bool Remapped { get; set; }
    public string Category { get; set; } = "unknown";
    public string Note { get; set; } = "";
    public string MatchedRule { get; set; } = "";
    public List<string> RenamedKeys { get; set; } = new();
}

/// <summary>Loads Config/entity_mappings.json and remaps Source 1 entities (class names + key names) to s&amp;box-friendly targets.</summary>
public sealed class EntityMappingDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public int Version { get; set; } = 1;
    public string Description { get; set; } = "";
    public Dictionary<string, string> GlobalKeyMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, EntityMappingRule> Entities { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<EntityPrefixRule> Prefixes { get; set; } = new();
    public string SourcePath { get; private set; } = "";

    public static EntityMappingDatabase LoadFromFile(string path)
    {
        var db = ParseJson(File.ReadAllText(path));
        db.SourcePath = Path.GetFullPath(path);
        return db;
    }

    /// <summary>Loads the mapping file next to the app or in a parent directory, or returns the built-in table when none exists.</summary>
    public static EntityMappingDatabase LoadDefault(string? explicitPath = null)
    {
        string found = explicitPath ?? FindConfigFile() ?? "";
        if (found.Length > 0 && File.Exists(found)) return LoadFromFile(found);
        return CreateBuiltin();
    }

    public static string? FindConfigFile(string fileName = "entity_mappings.json")
    {
        var candidates = new List<string>();
        string baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "Config", fileName));
        candidates.Add(Path.Combine(baseDir, fileName));
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "Config", fileName));
            candidates.Add(Path.Combine(dir.FullName, fileName));
        }
        candidates.Add(Path.Combine(Environment.CurrentDirectory, "Config", fileName));
        foreach (string c in candidates)
        {
            if (File.Exists(c)) return Path.GetFullPath(c);
        }
        return null;
    }

    public static EntityMappingDatabase ParseJson(string json)
    {
        var file = JsonSerializer.Deserialize<EntityMappingFile>(json, JsonOptions) ?? throw new InvalidDataException("Entity mapping file is empty or invalid.");
        var db = new EntityMappingDatabase
        {
            Version = file.Version,
            Description = file.Description ?? "",
        };
        if (file.GlobalKeyMap != null)
            foreach (var kv in file.GlobalKeyMap) db.GlobalKeyMap[kv.Key] = kv.Value;
        if (file.Entities != null)
            foreach (var kv in file.Entities) db.Entities[kv.Key] = kv.Value;
        if (file.Prefixes != null)
        {
            db.Prefixes = file.Prefixes.Where(p => !string.IsNullOrEmpty(p.Prefix)).ToList();
            db.Prefixes.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
        }
        return db;
    }

    public string ToJson()
    {
        var file = new EntityMappingFile
        {
            Version = Version,
            Description = Description,
            GlobalKeyMap = new Dictionary<string, string>(GlobalKeyMap),
            Entities = new Dictionary<string, EntityMappingRule>(Entities),
            Prefixes = Prefixes.OrderBy(p => p.Prefix, StringComparer.OrdinalIgnoreCase).ToList(),
        };
        return JsonSerializer.Serialize(file, JsonOptions);
    }

    public EntityMappingResult Map(MapEntity entity, bool applyToKeys = true) => MapClassName(entity.ClassName, entity.KeyValues, applyToKeys);

    public EntityMappingResult MapClassName(string className, List<EntityKeyValue>? keyValues = null, bool applyToKeys = true)
    {
        string cls = (className ?? "").Trim();
        string lower = cls.ToLowerInvariant();
        var result = new EntityMappingResult { OriginalClass = cls, TargetClass = cls };
        EntityMappingRule? rule = null;
        string matched = "";
        if (Entities.TryGetValue(lower, out var exact))
        {
            rule = exact;
            matched = "entity:" + lower;
        }
        else
        {
            foreach (var prefix in Prefixes)
            {
                if (lower.StartsWith(prefix.Prefix, StringComparison.OrdinalIgnoreCase))
                {
                    rule = new EntityMappingRule
                    {
                        Target = prefix.Target, Drop = prefix.Drop, Category = prefix.Category, Note = prefix.Note,
                        KeyMap = prefix.KeyMap, KeyRemove = prefix.KeyRemove, KeyAdd = prefix.KeyAdd,
                    };
                    matched = "prefix:" + prefix.Prefix;
                    break;
                }
            }
        }
        if (rule == null)
        {
            result.Category = "unknown";
            return result;
        }
        result.HasRule = true;
        result.MatchedRule = matched;
        result.Category = rule.Category ?? "unknown";
        result.Note = rule.Note ?? "";
        result.Dropped = rule.Drop;
        if (rule.Drop) result.TargetClass = rule.Target ?? cls;
        else result.TargetClass = string.IsNullOrWhiteSpace(rule.Target) ? cls : rule.Target!.Trim();
        result.Remapped = rule.Drop || !string.Equals(result.TargetClass, cls, StringComparison.Ordinal);

        if (applyToKeys && keyValues != null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in GlobalKeyMap) map[kv.Key] = kv.Value;
            if (rule.KeyMap != null) foreach (var kv in rule.KeyMap) map[kv.Key] = kv.Value;
            var remove = new HashSet<string>(rule.KeyRemove ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in keyValues)
            {
                if (map.TryGetValue(kv.Key, out string? mapped) && !string.Equals(mapped, kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    result.RenamedKeys.Add($"{kv.Key} -> {mapped}");
                    kv.Key = mapped;
                    result.Remapped = true;
                }
            }
            if (remove.Count > 0) keyValues.RemoveAll(kv => remove.Contains(kv.Key));
            if (rule.KeyAdd != null)
            {
                foreach (var kv in rule.KeyAdd)
                {
                    if (!keyValues.Any(k => string.Equals(k.Key, kv.Key, StringComparison.OrdinalIgnoreCase)))
                        keyValues.Add(new EntityKeyValue(kv.Key, kv.Value));
                    result.RenamedKeys.Add("+ " + kv.Key);
                }
            }
        }
        return result;
    }

    /// <summary>Small built-in table used when no Config/entity_mappings.json is found at runtime.</summary>
    public static EntityMappingDatabase CreateBuiltin()
    {
        var db = new EntityMappingDatabase { Description = "Built-in SboxForge entity mappings." };
        void Add(string source, string target, string category, bool drop = false, Dictionary<string, string>? keyMap = null, string? note = null)
            => db.Entities[source] = new EntityMappingRule { Target = target, Category = category, Drop = drop, KeyMap = keyMap, Note = note };
        Add("worldspawn", "WorldSettings", "world", note: "Map-wide settings and sky name.");
        Add("info_player_start", "PlayerSpawn", "spawn");
        Add("info_player_teamspawn", "PlayerSpawn", "spawn");
        Add("info_player_terrorist", "PlayerSpawn", "spawn");
        Add("info_player_counterterrorist", "PlayerSpawn", "spawn");
        Add("light", "PointLight", "light", keyMap: new() { ["_light"] = "LightColor", ["_distance"] = "Range" });
        Add("light_environment", "DirectionalLight", "light", keyMap: new() { ["_light"] = "LightColor", ["_ambient"] = "AmbientColor", ["pitch"] = "Pitch" });
        Add("light_spot", "SpotLight", "light");
        Add("prop_static", "StaticProp", "prop", keyMap: new() { ["model"] = "Model", ["skin"] = "Skin", ["uniformscale"] = "Scale" });
        Add("prop_dynamic", "Prop", "prop", keyMap: new() { ["model"] = "Model", ["skin"] = "Skin", ["modelscale"] = "Scale" });
        Add("prop_physics", "PhysicsProp", "prop", keyMap: new() { ["model"] = "Model", ["skin"] = "Skin" });
        Add("trigger_multiple", "Trigger", "trigger");
        Add("trigger_once", "Trigger", "trigger");
        Add("trigger_hurt", "HazardVolume", "trigger");
        Add("trigger_teleport", "TeleportVolume", "trigger");
        Add("func_door", "Door", "brush");
        Add("func_door_rotating", "RotatingDoor", "brush");
        Add("func_breakable", "Breakable", "brush");
        Add("func_button", "Button", "brush");
        Add("func_brush", "BrushEntity", "brush");
        Add("func_detail", "MeshGroup", "brush");
        Add("func_illusionary", "BrushEntity", "brush");
        Add("func_lod", "BrushEntity", "brush", drop: true);
        Add("func_occluder", "Occluder", "brush", drop: true);
        Add("func_areaportal", "AreaPortal", "brush", drop: true);
        Add("func_viscluster", "VisCluster", "brush", drop: true);
        Add("env_fog_controller", "FogVolume", "environment");
        Add("env_sun", "DirectionalLight", "light");
        Add("shadow_control", "ShadowSettings", "environment");
        Add("sky_camera", "SkyCamera", "environment");
        Add("env_sprite", "Sprite", "visual");
        Add("env_cubemap", "ReflectionProbe", "visual");
        Add("ambient_generic", "SoundSource", "audio");
        Add("logic_relay", "LogicRelay", "logic");
        Add("logic_auto", "LogicRelay", "logic");
        Add("logic_timer", "LogicTimer", "logic");
        Add("math_counter", "LogicCounter", "logic");
        Add("point_template", "PointTemplate", "logic");
        Add("info_target", "TargetPoint", "logic");
        Add("info_null", "TargetPoint", "logic");
        Add("info_node", "NavNode", "ai", drop: true);
        Add("info_overlay", "Decal", "visual");
        db.Prefixes = new List<EntityPrefixRule>
        {
            new() { Prefix = "light_", Target = "PointLight", Category = "light" },
            new() { Prefix = "env_", Target = "EnvironmentEntity", Category = "environment" },
            new() { Prefix = "trigger_", Target = "Trigger", Category = "trigger" },
            new() { Prefix = "func_", Target = "BrushEntity", Category = "brush" },
            new() { Prefix = "prop_", Target = "Prop", Category = "prop" },
            new() { Prefix = "info_", Target = "InfoEntity", Category = "info" },
            new() { Prefix = "logic_", Target = "LogicEntity", Category = "logic" },
            new() { Prefix = "math_", Target = "LogicMath", Category = "logic" },
            new() { Prefix = "point_", Target = "LogicEntity", Category = "logic" },
            new() { Prefix = "filter_", Target = "LogicEntity", Category = "logic" },
            new() { Prefix = "weapon_", Target = "ItemSpawn", Category = "item" },
            new() { Prefix = "item_", Target = "ItemPickup", Category = "item" },
            new() { Prefix = "npc_", Target = "NpcSpawn", Category = "ai", Drop = true },
            new() { Prefix = "monster_", Target = "NpcSpawn", Category = "ai", Drop = true },
            new() { Prefix = "ambient_", Target = "SoundSource", Category = "audio" },
        };
        db.Prefixes.Sort((a, b) => b.Prefix.Length.CompareTo(a.Prefix.Length));
        db.GlobalKeyMap["_light"] = "LightColor";
        db.GlobalKeyMap["_distance"] = "Range";
        return db;
    }
}
