using System.Runtime.CompilerServices;

namespace SboxForge.Source1.Vfs;

/// <summary>
/// Matches broken or shortened Source material/texture names (for example "roof07" for "buildings/roof07") to
/// files that exist in a virtual file system. The index is cached per VFS instance.
/// </summary>
public sealed class VfsNameRepair
{
    private static readonly ConditionalWeakTable<VirtualFileSystem, VfsNameRepair> Cache = new();

    private readonly VirtualFileSystem _vfs;
    private readonly object _lock = new();
    private List<string>? _vmtIds;
    private Dictionary<string, List<string>>? _vmtByBasename;
    private List<string>? _vtfIds;
    private Dictionary<string, List<string>>? _vtfByBasename;

    private VfsNameRepair(VirtualFileSystem vfs) => _vfs = vfs;

    public static VfsNameRepair For(VirtualFileSystem vfs) => Cache.GetValue(vfs, v => new VfsNameRepair(v));

    /// <summary>Returns the VFS material id for <paramref name="id"/>: the id itself when it exists, a repaired id when a unique match exists, otherwise null.</summary>
    public string? RepairVmt(string id)
    {
        id = Clean(id);
        if (id.Length == 0) return null;
        if (_vfs.Exists("materials/" + id + ".vmt")) return id;
        lock (_lock)
        {
            if (_vmtIds == null) BuildIndex(".vmt", out _vmtIds, out _vmtByBasename);
            return Match(id, _vmtIds!, _vmtByBasename!);
        }
    }

    /// <summary>Returns the VFS texture id (relative to materials/, without extension) for a VMT texture reference.</summary>
    public string? RepairVtf(string id)
    {
        id = Clean(id);
        if (id.Length == 0) return null;
        if (_vfs.Exists("materials/" + id + ".vtf")) return id;
        lock (_lock)
        {
            if (_vtfIds == null) BuildIndex(".vtf", out _vtfIds, out _vtfByBasename);
            return Match(id, _vtfIds!, _vtfByBasename!);
        }
    }

    private static string Clean(string? id)
    {
        string s = (id ?? "").Replace('\\', '/').Trim().Trim('/').ToLowerInvariant();
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vmt", StringComparison.Ordinal)) s = s[..^4];
        if (s.EndsWith(".vtf", StringComparison.Ordinal)) s = s[..^4];
        return s.Trim();
    }

    private void BuildIndex(string extension, out List<string> ids, out Dictionary<string, List<string>> byBasename)
    {
        const string prefix = "materials/";
        ids = new List<string>();
        byBasename = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in _vfs.EnumerateAllFiles(prefix, extension))
        {
            if (!file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
            string id = file[prefix.Length..^extension.Length];
            // High-resolution variants (<name>.hdr.vtf) are not separate materials.
            if (id.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(id)) continue;
            ids.Add(id);
            int slash = id.LastIndexOf('/');
            string basename = slash >= 0 ? id[(slash + 1)..] : id;
            if (!byBasename.TryGetValue(basename, out var list)) byBasename[basename] = list = new List<string>();
            list.Add(id);
        }
    }

    private static string? Match(string id, List<string> ids, Dictionary<string, List<string>> byBasename)
    {
        // 1) Path suffix: "<anything>/<id>" (also covers an exact id when present).
        var suffix = new List<string>();
        foreach (string c in ids)
        {
            if (c.Length < id.Length || !c.EndsWith(id, StringComparison.OrdinalIgnoreCase)) continue;
            if (c.Length == id.Length || c[c.Length - id.Length - 1] == '/') suffix.Add(c);
        }
        string? picked = PickBest(suffix);
        if (picked != null) return picked;

        // 2) Same file name at another location (handles names truncated by the map compiler).
        int slash = id.LastIndexOf('/');
        string basename = slash >= 0 ? id[(slash + 1)..] : id;
        if (byBasename.TryGetValue(basename, out var list))
        {
            picked = PickBest(list);
            if (picked != null) return picked;
        }
        return null;
    }

    private static string? PickBest(List<string> candidates)
    {
        if (candidates.Count == 0) return null;
        var distinct = candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count == 1) return distinct[0];
        // Prefer the shallowest path (fewest folders); accept it only when that choice is unique.
        int minDepth = distinct.Min(Depth);
        var shallow = distinct.Where(c => Depth(c) == minDepth).ToList();
        if (shallow.Count == 1) return shallow[0];
        var mapScoped = shallow.Where(c => c.StartsWith("maps/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (mapScoped.Count == 1) return mapScoped[0];
        return null;
    }

    private static int Depth(string id)
    {
        int n = 0;
        foreach (char c in id) if (c == '/') n++;
        return n;
    }
}
