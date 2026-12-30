using System.Globalization;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;

namespace SboxForge.SboxExport.Logic;

public enum LogicPortStatus
{
    /// <summary>The entity is not a supported logic class and has no logic port driver.</summary>
    NotLogic,
    /// <summary>The entity gets a SboxForge logic component in the exported scene.</summary>
    Ported,
    /// <summary>The entity mapping table drops the class from the export.</summary>
    Dropped,
}

/// <summary>One Source entity output after its target was resolved against the entities of the map.</summary>
public sealed class LogicPortLink
{
    public string Output { get; set; } = "";
    public string Target { get; set; } = "";
    public string Input { get; set; } = "";
    public string Parameters { get; set; } = "";
    public float Delay { get; set; }
    public int TimesToFire { get; set; } = -1;
    /// <summary>True when the target matches an entity targetname, a classname or a special target such as !activator.</summary>
    public bool Resolved { get; set; }
    /// <summary>True for engine targets that start with '!' (!activator, !caller, !self, !player).</summary>
    public bool SpecialTarget { get; set; }
    public string TargetEntityName { get; set; } = "";
    public string TargetEntityClass { get; set; } = "";
    /// <summary>Port component of the target entity (or of every matched target), when it has one.</summary>
    public string TargetComponentType { get; set; } = "";
    public int TargetEntityCount { get; set; }
}

/// <summary>Logic port plan for one map entity.</summary>
public sealed class LogicPortEntry
{
    public Guid EntityId { get; set; }
    /// <summary>Display name, matching the scene GameObject name for standalone entities.</summary>
    public string EntityName { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string MappedClass { get; set; } = "";
    public LogicPortStatus Status { get; set; }
    /// <summary>Component type written into the .scene for ported entities (empty otherwise).</summary>
    public string ComponentType { get; set; } = "";
    public string Reason { get; set; } = "";
    /// <summary>Driver settings extracted from the entity key-values (planning data for the ported component).</summary>
    public Dictionary<string, string> Driver { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LogicPortLink> Links { get; set; } = new();
}

/// <summary>
/// Result of <see cref="LogicPorter.BuildPlan"/>: every entity with its logic port status, driver settings and resolved
/// I/O connections. The scene writer turns ported entries into SboxForge logic components.
/// </summary>
public sealed class LogicPortPlan
{
    public List<LogicPortEntry> Entries { get; } = new();
    /// <summary>Distinct targets of ported entities that match no entity targetname or classname.</summary>
    public List<string> UnresolvedTargets { get; } = new();

    private readonly Dictionary<Guid, LogicPortEntry> _byId = new();

    public int PortedCount => Entries.Count(e => e.Status == LogicPortStatus.Ported);
    public int DroppedCount => Entries.Count(e => e.Status == LogicPortStatus.Dropped);
    public int OutputEntityCount => Entries.Count(e => e.Links.Count > 0);
    public int LinkCount => Entries.Sum(e => e.Links.Count);
    /// <summary>Number of connections of ported entities whose target was not found in the map.</summary>
    public int UnresolvedTargetCount => Entries.Where(e => e.Status == LogicPortStatus.Ported).Sum(e => e.Links.Count(l => !l.Resolved));

    public LogicPortEntry? Find(Guid entityId) => _byId.TryGetValue(entityId, out var entry) ? entry : null;

    /// <summary>Returns the ported logic component for an entity, or null when the entity is not ported.</summary>
    public Dictionary<string, object?>? BuildPortComponent(Guid entityId)
    {
        var entry = Find(entityId);
        if (entry == null || entry.Status != LogicPortStatus.Ported || entry.ComponentType.Length == 0) return null;
        return LogicPorter.BuildComponent(entry);
    }

    internal void Add(LogicPortEntry entry)
    {
        Entries.Add(entry);
        _byId[entry.EntityId] = entry;
    }
}

/// <summary>
/// Logic port helper: plans simple s&amp;box logic components for common Source logic entities (auto, relay, timer,
/// button, door, trigger) and resolves their entity I/O connections against the map. The exported .scene gets one
/// SboxForge.* component per ported entity with driver settings and resolved connections; game logic code is not ported.
/// </summary>
public static class LogicPorter
{
    public const string LogicAuto = "SboxForge.LogicAuto";
    public const string LogicRelay = "SboxForge.LogicRelay";
    public const string LogicTimer = "SboxForge.LogicTimer";
    public const string ButtonLogic = "SboxForge.ButtonLogic";
    public const string DoorLogic = "SboxForge.DoorLogic";
    public const string TriggerLogic = "SboxForge.TriggerLogic";

    private static readonly Dictionary<string, string> ClassComponents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["logic_auto"] = LogicAuto,
        ["logic_relay"] = LogicRelay,
        ["logic_timer"] = LogicTimer,
        ["func_button"] = ButtonLogic,
        ["func_door"] = DoorLogic,
        ["func_door_rotating"] = DoorLogic,
        ["trigger_multiple"] = TriggerLogic,
        ["trigger_once"] = TriggerLogic,
    };

    /// <summary>Component type used for a Source class, or null when the class has no port driver.</summary>
    public static string? ComponentTypeFor(string? className)
    {
        string cls = (className ?? "").Trim();
        return cls.Length > 0 && ClassComponents.TryGetValue(cls, out string? component) ? component : null;
    }

    /// <summary>Supported Source classes in display order (for help text and the Logic panel).</summary>
    public static IReadOnlyList<string> SupportedClasses { get; } = new[]
    {
        "logic_auto", "logic_relay", "logic_timer", "func_button", "func_door", "func_door_rotating", "trigger_multiple", "trigger_once",
    };

    /// <summary>Builds the logic port plan for a document. Results depend only on the document, so callers can cache it.</summary>
    public static LogicPortPlan BuildPlan(MapDocument doc, EntityMappingDatabase? mappings = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        mappings ??= EntityMappingDatabase.LoadDefault();
        var plan = new LogicPortPlan();
        var unresolvedPorted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Target resolution tables: by targetname and by classname (Source targets can name either).
        var byName = new Dictionary<string, List<MapEntity>>(StringComparer.OrdinalIgnoreCase);
        var byClass = new Dictionary<string, List<MapEntity>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in doc.Entities)
        {
            string name = (e.TargetName ?? "").Trim();
            if (name.Length > 0)
            {
                if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<MapEntity>();
                list.Add(e);
            }
            string cls = (e.ClassName ?? "").Trim();
            if (cls.Length > 0)
            {
                if (!byClass.TryGetValue(cls, out var list)) byClass[cls] = list = new List<MapEntity>();
                list.Add(e);
            }
        }

        // GameObject names follow SceneWriter: brush-entity entities use their first object's name, standalone entities
        // use their targetname or "<class>_<index>" in document order, and worldspawn produces no GameObject.
        var objectNameByEntity = new Dictionary<Guid, string>();
        foreach (var o in doc.Objects)
            if (o.EntityId.HasValue && !objectNameByEntity.ContainsKey(o.EntityId.Value))
                objectNameByEntity[o.EntityId.Value] = string.IsNullOrWhiteSpace(o.Name) ? "Object" : o.Name;

        int standaloneIndex = 0;
        foreach (var e in doc.Entities)
        {
            string cls = (e.ClassName ?? "").Trim();
            string targetName = (e.TargetName ?? "").Trim();
            bool worldspawn = cls.Equals("worldspawn", StringComparison.OrdinalIgnoreCase);
            bool attached = objectNameByEntity.TryGetValue(e.Id, out string? objectName);
            string entityName;
            if (attached) entityName = !string.IsNullOrEmpty(objectName) ? objectName! : "Object";
            else if (worldspawn) entityName = cls;
            else entityName = targetName.Length > 0 ? targetName : $"{cls}_{standaloneIndex}";
            if (!attached && !worldspawn) standaloneIndex++;

            var mapped = mappings.MapClassName(cls);
            string mappedClass = string.IsNullOrWhiteSpace(e.MappedClass) ? mapped.TargetClass : e.MappedClass;
            var entry = new LogicPortEntry
            {
                EntityId = e.Id,
                EntityName = entityName,
                TargetName = targetName,
                ClassName = cls,
                MappedClass = mappedClass,
            };
            string? component = ComponentTypeFor(cls);
            if (mapped.Dropped)
            {
                entry.Status = LogicPortStatus.Dropped;
                entry.Reason = "Dropped by the entity mapping table";
            }
            else if (component != null)
            {
                entry.Status = LogicPortStatus.Ported;
                entry.ComponentType = component;
                entry.Driver = ExtractDriver(e, cls, component);
            }
            else
            {
                entry.Status = LogicPortStatus.NotLogic;
            }
            foreach (var c in e.Connections)
            {
                var link = ResolveLink(c, byName, byClass);
                entry.Links.Add(link);
                if (entry.Status == LogicPortStatus.Ported && !link.Resolved && link.Target.Length > 0) unresolvedPorted.Add(link.Target);
            }
            plan.Add(entry);
        }

        plan.UnresolvedTargets.AddRange(unresolvedPorted.OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        return plan;
    }

    private static LogicPortLink ResolveLink(EntityConnection c, Dictionary<string, List<MapEntity>> byName, Dictionary<string, List<MapEntity>> byClass)
    {
        var link = new LogicPortLink
        {
            Output = c.Output ?? "",
            Target = (c.Target ?? "").Trim(),
            Input = c.Input ?? "",
            Parameters = c.Parameters ?? "",
            Delay = c.Delay,
            TimesToFire = c.TimesToFire,
        };
        string target = link.Target;
        if (target.Length == 0) return link;
        if (target[0] == '!')
        {
            // Engine targets (!activator, !caller, !self, !player) need no entity in the map.
            link.Resolved = true;
            link.SpecialTarget = true;
            link.TargetEntityName = target;
            link.TargetEntityClass = "special";
            link.TargetEntityCount = 1;
            return link;
        }
        if (byName.TryGetValue(target, out var named) && named.Count > 0)
        {
            link.Resolved = true;
            link.TargetEntityName = named[0].TargetName ?? target;
            link.TargetEntityClass = JoinDistinct(named.Select(m => m.ClassName));
            link.TargetComponentType = SharedComponent(named);
            link.TargetEntityCount = named.Count;
            return link;
        }
        if (byClass.TryGetValue(target, out var classified) && classified.Count > 0)
        {
            link.Resolved = true;
            link.TargetEntityName = target;
            link.TargetEntityClass = target;
            link.TargetComponentType = ComponentTypeFor(target) ?? "";
            link.TargetEntityCount = classified.Count;
            return link;
        }
        return link;
    }

    private static string SharedComponent(List<MapEntity> entities)
    {
        string? shared = null;
        foreach (var e in entities)
        {
            string? component = ComponentTypeFor(e.ClassName);
            if (shared == null) shared = component;
            else if (!string.Equals(shared, component, StringComparison.Ordinal)) return "";
        }
        return shared ?? "";
    }

    private static string JoinDistinct(IEnumerable<string> values) =>
        string.Join(", ", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ driver extraction

    private static Dictionary<string, string> ExtractDriver(MapEntity e, string className, string component)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        switch (component)
        {
            case LogicAuto:
                d["SpawnFlags"] = Int(e, "spawnflags", 0).ToString(CultureInfo.InvariantCulture);
                d["GlobalState"] = (e.Get("globalstate") ?? "").Trim();
                break;
            case LogicRelay:
                d["SpawnFlags"] = Int(e, "spawnflags", 0).ToString(CultureInfo.InvariantCulture);
                d["StartDisabled"] = Bool(KeyBool(e, "StartDisabled"));
                break;
            case LogicTimer:
            {
                int flags = Int(e, "spawnflags", 0);
                // logic_timer spawnflags: 1 = Start Disabled, 2 = Use Random Time.
                d["SpawnFlags"] = flags.ToString(CultureInfo.InvariantCulture);
                d["StartDisabled"] = Bool((flags & 1) != 0 || KeyBool(e, "StartDisabled"));
                d["UseRandomTime"] = Bool((flags & 2) != 0 || KeyBool(e, "UseRandomTime"));
                d["RefireTime"] = Num(e, "refire", "0");
                d["LowerRandomBound"] = Num(e, "lowerrandombound", "0");
                d["UpperRandomBound"] = Num(e, "upperrandombound", "0");
                break;
            }
            case ButtonLogic:
            {
                int flags = Int(e, "spawnflags", 0);
                // func_button spawnflags: 1 = Don't Move, 2 = Toggle.
                d["SpawnFlags"] = flags.ToString(CultureInfo.InvariantCulture);
                d["Speed"] = Num(e, "speed", "5");
                d["Lip"] = Num(e, "lip", "0");
                d["Wait"] = Num(e, "wait", "3");
                d["DontMove"] = Bool((flags & 1) != 0);
                d["Toggle"] = Bool((flags & 2) != 0);
                break;
            }
            case DoorLogic:
            {
                bool rotating = className.Equals("func_door_rotating", StringComparison.OrdinalIgnoreCase);
                int flags = Int(e, "spawnflags", 0);
                d["SpawnFlags"] = flags.ToString(CultureInfo.InvariantCulture);
                d["Speed"] = Num(e, "speed", "100");
                d["Lip"] = Num(e, "lip", "0");
                d["Wait"] = Num(e, "wait", "4");
                d["ForceClosed"] = Bool(KeyBool(e, "forceclosed"));
                // func_door spawnflags: 1 = Starts Open. Rotating doors use the same bit for "opens away from you".
                d["StartsOpen"] = Bool(rotating ? false : (flags & 1) != 0);
                if (rotating)
                {
                    d["Distance"] = Num(e, "distance", "90");
                }
                break;
            }
            case TriggerLogic:
                d["SpawnFlags"] = Int(e, "spawnflags", 0).ToString(CultureInfo.InvariantCulture);
                d["Once"] = Bool(className.Equals("trigger_once", StringComparison.OrdinalIgnoreCase));
                d["Wait"] = Num(e, "wait", "1");
                d["StartDisabled"] = Bool(KeyBool(e, "StartDisabled"));
                break;
        }
        return d;
    }

    private static string Num(MapEntity e, string key, string fallback)
    {
        string? raw = e.Get(key);
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        return float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)
            ? v.ToString("0.######", CultureInfo.InvariantCulture)
            : fallback;
    }

    private static int Int(MapEntity e, string key, int fallback)
    {
        string? raw = e.Get(key);
        return int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
    }

    private static bool KeyBool(MapEntity e, string key)
    {
        string? raw = e.Get(key)?.Trim();
        if (string.IsNullOrEmpty(raw)) return false;
        return raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Equals("yes", StringComparison.OrdinalIgnoreCase) || raw.Equals("on", StringComparison.OrdinalIgnoreCase);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    // ------------------------------------------------------------------ scene component

    /// <summary>Builds the scene component dictionary for a ported entry.</summary>
    public static Dictionary<string, object?> BuildComponent(LogicPortEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var driver = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in entry.Driver) driver[kv.Key] = kv.Value;
        var connections = new List<Dictionary<string, object?>>();
        foreach (var l in entry.Links)
        {
            connections.Add(new Dictionary<string, object?>
            {
                ["Output"] = l.Output,
                ["Target"] = l.Target,
                ["Input"] = l.Input,
                ["Parameters"] = l.Parameters,
                ["Delay"] = l.Delay,
                ["TimesToFire"] = l.TimesToFire,
                ["Resolved"] = l.Resolved,
                ["SpecialTarget"] = l.SpecialTarget,
                ["TargetEntity"] = l.TargetEntityName,
                ["TargetClass"] = l.TargetEntityClass,
                ["TargetComponent"] = l.TargetComponentType,
                ["TargetEntityCount"] = l.TargetEntityCount,
            });
        }
        return new Dictionary<string, object?>
        {
            ["__type"] = entry.ComponentType,
            ["__guid"] = Guid.NewGuid().ToString(),
            ["EntityId"] = entry.EntityId.ToString(),
            ["SourceClass"] = entry.ClassName,
            ["MappedClass"] = entry.MappedClass,
            ["TargetName"] = entry.TargetName,
            ["Ported"] = true,
            ["Driver"] = driver,
            ["Connections"] = connections,
        };
    }
}
