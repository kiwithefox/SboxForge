using System.IO.Compression;
using System.Text;
using SboxForge.Source1.KeyValues;

namespace SboxForge.Source1.Vfs;

public static class VfsPath
{
    public static string Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        path = path.Replace('\\', '/').Trim();
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        while (path.StartsWith("/", StringComparison.Ordinal)) path = path[1..];
        while (path.Contains("//", StringComparison.Ordinal)) path = path.Replace("//", "/");
        return path.ToLowerInvariant();
    }

    public static string NormalizeMaterial(string path)
    {
        path = Normalize(path);
        if (!path.StartsWith("materials/", StringComparison.Ordinal)) path = "materials/" + path;
        return path;
    }

    public static string EnsureExtension(string path, string extension)
    {
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) path += extension;
        return path;
    }
}

public interface IVfsLayer : IDisposable
{
    string Name { get; }
    int Priority { get; }
    VfsLayerCategory Category { get; }
    byte[]? TryRead(string normalizedPath);
    IEnumerable<string> EnumerateFiles();
}

public enum VfsLayerCategory
{
    VpkArchive = 0,
    AddonDirectory = 1,
    LooseDirectory = 1,
    Pakfile = 2,
}

public sealed class LooseDirectoryLayer : IVfsLayer
{
    private readonly string _root;
    public string Name { get; }
    public int Priority { get; }
    public VfsLayerCategory Category { get; }

    public LooseDirectoryLayer(string root, string name, VfsLayerCategory category = VfsLayerCategory.LooseDirectory, int priority = 0)
    {
        _root = Path.GetFullPath(root);
        Name = name;
        Category = category;
        Priority = priority;
    }

    public byte[]? TryRead(string normalizedPath)
    {
        try
        {
            string full = Path.GetFullPath(Path.Combine(_root, normalizedPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        }
        catch
        {
            return null;
        }
    }

    public IEnumerable<string> EnumerateFiles()
    {
        if (!Directory.Exists(_root)) yield break;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories); }
        catch { yield break; }
        foreach (string f in files)
        {
            string rel = Path.GetRelativePath(_root, f).Replace('\\', '/').ToLowerInvariant();
            yield return rel;
        }
    }

    public void Dispose() { }
}

public sealed class PakfileLayer : IVfsLayer
{
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly MemoryStream _stream;
    private readonly object _readLock = new();
    public string Name { get; }
    public int Priority { get; }
    public VfsLayerCategory Category => VfsLayerCategory.Pakfile;

    public PakfileLayer(byte[] zipBytes, string name = "BSP Pakfile", int priority = 0)
    {
        Name = name;
        Priority = priority;
        _stream = new MemoryStream(zipBytes, writable: false);
        _archive = new ZipArchive(_stream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var e in _archive.Entries)
        {
            if (e.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
            string key = VfsPath.Normalize(e.FullName);
            _entries[key] = e;
        }
    }

    public int Count => _entries.Count;

    public byte[]? TryRead(string normalizedPath)
    {
        if (!_entries.TryGetValue(normalizedPath, out var entry)) return null;
        // ZipArchive is not thread-safe; editor texture prefetching reads the pakfile from worker threads.
        lock (_readLock)
        {
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    public IEnumerable<string> EnumerateFiles() => _entries.Keys;

    public void Dispose()
    {
        lock (_readLock)
        {
            _archive.Dispose();
            _stream.Dispose();
        }
    }
}

public sealed class VpkDirectoryLayer : IVfsLayer, IDisposable
{
    private readonly string _dirPath;
    private readonly Dictionary<string, VpkEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, FileStream> _archives = new();
    private readonly object _archiveLock = new();
    private readonly byte[] _dirBytes;
    private readonly int _dataStart;
    private bool _disposed;

    public string Name { get; }
    public int Priority { get; }
    public VfsLayerCategory Category => VfsLayerCategory.VpkArchive;
    public int Version { get; private set; }
    public int EntryCount => _entries.Count;

    public VpkDirectoryLayer(string dirVpkPath, string name, int priority = 0)
    {
        _dirPath = Path.GetFullPath(dirVpkPath);
        Name = name;
        Priority = priority;
        _dirBytes = File.ReadAllBytes(_dirPath);
        using var br = new BinaryReader(new MemoryStream(_dirBytes, writable: false), Encoding.UTF8, leaveOpen: false);
        uint sig = br.ReadUInt32();
        if (sig != 0x55AA1234) throw new InvalidDataException($"{_dirPath} is not a VPK archive (signature 0x{sig:X8}).");
        Version = (int)br.ReadUInt32();
        if (Version != 1 && Version != 2) throw new InvalidDataException($"Unsupported VPK version {Version}.");
        int treeSize = (int)br.ReadUInt32();
        int headerSize;
        if (Version == 2)
        {
            br.ReadUInt32(); // file data section size
            br.ReadUInt32(); // archive MD5 section size
            br.ReadUInt32(); // other MD5 section size
            br.ReadUInt32(); // signature section size
            headerSize = 28;
        }
        else headerSize = 12;
        _dataStart = headerSize + treeSize;
        if (_dataStart > _dirBytes.Length) throw new InvalidDataException("VPK tree size exceeds file length.");

        long treeEnd = headerSize + treeSize;
        while (br.BaseStream.Position < treeEnd)
        {
            string ext = ReadCString(br);
            if (ext.Length == 0) break;
            if (ext == " ") ext = "";
            while (true)
            {
                string dir = ReadCString(br);
                if (dir.Length == 0) break;
                if (dir == " ") dir = "";
                while (true)
                {
                    string baseName = ReadCString(br);
                    if (baseName.Length == 0) break;
                    uint crc = br.ReadUInt32();
                    ushort preload = br.ReadUInt16();
                    ushort archiveIndex = br.ReadUInt16();
                    uint offset = br.ReadUInt32();
                    uint length = br.ReadUInt32();
                    ushort terminator = br.ReadUInt16();
                    if (terminator != 0xFFFF) throw new InvalidDataException($"Invalid VPK directory entry terminator 0x{terminator:X4} for {baseName}.");
                    byte[] preloadData = br.ReadBytes(preload);
                    string file = string.IsNullOrEmpty(dir) ? baseName : dir + "/" + baseName;
                    if (!string.IsNullOrEmpty(ext)) file += "." + ext;
                    file = VfsPath.Normalize(file);
                    _entries[file] = new VpkEntry(archiveIndex, offset, length, preloadData, crc);
                }
            }
        }
    }

    private static string ReadCString(BinaryReader br)
    {
        var bytes = new List<byte>(32);
        while (true)
        {
            int b = br.BaseStream.ReadByte();
            if (b < 0) return "";
            if (b == 0) break;
            bytes.Add((byte)b);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private string ArchivePath(int index)
    {
        if (!_dirPath.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{_dirPath} references archive {index} but its name does not end in _dir.vpk.");
        return _dirPath[..^"_dir.vpk".Length] + $"_{index:000}.vpk";
    }

    private FileStream? GetArchive(int index)
    {
        lock (_archiveLock)
        {
            if (_disposed) return null;
            if (_archives.TryGetValue(index, out var fs)) return fs;
            string path = ArchivePath(index);
            if (!File.Exists(path)) return null;
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            _archives[index] = fs;
            return fs;
        }
    }

    public byte[]? TryRead(string normalizedPath)
    {
        if (!_entries.TryGetValue(normalizedPath, out var e)) return null;
        var result = new byte[e.Preload.Length + e.Length];
        Buffer.BlockCopy(e.Preload, 0, result, 0, e.Preload.Length);
        if (e.Length == 0) return result;
        if (e.ArchiveIndex == 0x7FFF)
        {
            long absolute = (long)_dataStart + e.Offset;
            if (absolute + e.Length > _dirBytes.Length) return null;
            Buffer.BlockCopy(_dirBytes, (int)absolute, result, e.Preload.Length, (int)e.Length);
            return result;
        }
        var fs = GetArchive(e.ArchiveIndex);
        if (fs == null) return null;
        lock (fs)
        {
            if (e.Offset + e.Length > (ulong)fs.Length) return null;
            fs.Position = e.Offset;
            int read = 0;
            while (read < e.Length)
            {
                int n = fs.Read(result, e.Preload.Length + read, (int)e.Length - read);
                if (n <= 0) return null;
                read += n;
            }
        }
        return result;
    }

    public IEnumerable<string> EnumerateFiles() => _entries.Keys;

    public void Dispose()
    {
        lock (_archiveLock)
        {
            _disposed = true;
            foreach (var fs in _archives.Values) fs.Dispose();
            _archives.Clear();
        }
    }

    private readonly record struct VpkEntry(ushort ArchiveIndex, uint Offset, uint Length, byte[] Preload, uint Crc);
}

public sealed class VfsReadResult
{
    public bool Found { get; init; }
    public string Path { get; init; } = "";
    public string LayerName { get; init; } = "";
    public byte[]? Data { get; init; }
}

/// <summary>
/// Layered case-insensitive Source asset file system. Lookup priority:
/// 1) BSP Pakfile ZIP, 2) custom addon/loose directories, 3) VPK archives (highest user priority first).
/// </summary>
public sealed class VirtualFileSystem : IDisposable
{
    private readonly List<IVfsLayer> _layers = new();
    private bool _disposed;

    public IReadOnlyList<IVfsLayer> Layers => _layers;
    public int Count => _layers.Count;

    public void AddLayer(IVfsLayer layer)
    {
        _layers.Add(layer);
        _layers.Sort((a, b) =>
        {
            int c = b.Category.CompareTo(a.Category);
            return c != 0 ? c : b.Priority.CompareTo(a.Priority);
        });
    }

    public IVfsLayer AddPakfile(byte[] zipBytes, string name = "BSP Pakfile", int priority = 1000)
    {
        var layer = new PakfileLayer(zipBytes, name, priority);
        AddLayer(layer);
        return layer;
    }

    public IVfsLayer AddLooseDirectory(string path, string name, VfsLayerCategory category = VfsLayerCategory.AddonDirectory, int priority = 100)
    {
        var layer = new LooseDirectoryLayer(path, name, category, priority);
        AddLayer(layer);
        return layer;
    }

    /// <summary>Mounts a Garry's Mod addon archive (.gma) as an addon layer.</summary>
    public IVfsLayer AddGma(string path, string name = "", int priority = 120)
    {
        var layer = new GmaLayer(path, string.IsNullOrWhiteSpace(name) ? "GMA: " + Path.GetFileName(path) : name, priority);
        AddLayer(layer);
        return layer;
    }

    /// <summary>Adds every *_dir.vpk under a VPK directory or game folder (depth limited, addon folders skipped).</summary>
    public List<VpkDirectoryLayer> AddVpkDirectory(string pathOrDirVpk, string name, int priority = 0)
    {
        var added = new List<VpkDirectoryLayer>();
        string full = Path.GetFullPath(pathOrDirVpk);
        if (File.Exists(full))
        {
            var layer = new VpkDirectoryLayer(full, name, priority);
            AddLayer(layer);
            added.Add(layer);
            return added;
        }
        if (!Directory.Exists(full)) return added;
        foreach (string dirVpk in DiscoverVpkFiles(full))
        {
            try
            {
                string label = name;
                string rel = Path.GetRelativePath(full, dirVpk);
                if (rel.Contains(Path.DirectorySeparatorChar) || rel.Contains('/')) label = name + " (" + Path.GetFileNameWithoutExtension(dirVpk).Replace("_dir", "") + ")";
                var layer = new VpkDirectoryLayer(dirVpk, label, priority);
                AddLayer(layer);
                added.Add(layer);
            }
            catch
            {
                // Ignore corrupt or unsupported side archives; the other layers remain usable.
            }
        }
        return added;
    }

    public static IEnumerable<string> DiscoverVpkFiles(string root)
    {
        root = Path.GetFullPath(root);
        var results = new List<string>();
        void Scan(string dir, int depth)
        {
            if (depth > 3) return;
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, "*_dir.vpk", SearchOption.TopDirectoryOnly))
                    results.Add(f);
                if (depth == 3) return;
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (name.Equals("addons", StringComparison.OrdinalIgnoreCase) || name.Equals("workshop", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("download", StringComparison.OrdinalIgnoreCase) || name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
                    Scan(sub, depth + 1);
                }
            }
            catch
            {
                // Unreadable directory: skip.
            }
        }
        Scan(root, 0);
        // Prefer game-root VPKs first, then subfolders.
        return results.OrderBy(p => p.Count(c => c == Path.DirectorySeparatorChar)).ThenBy(p => p, StringComparer.OrdinalIgnoreCase);
    }

    public VfsReadResult Find(string path)
    {
        string norm = VfsPath.Normalize(path);
        if (norm.Length == 0) return new VfsReadResult { Path = norm };
        foreach (var layer in _layers)
        {
            byte[]? data = layer.TryRead(norm);
            if (data != null) return new VfsReadResult { Found = true, Path = norm, LayerName = layer.Name, Data = data };
        }
        return new VfsReadResult { Path = norm };
    }

    public byte[]? ReadFile(string path) => Find(path).Data;
    public bool Exists(string path) => Find(path).Found;

    public IEnumerable<string> EnumerateAllFiles(string prefix = "", string extension = "")
    {
        string p = VfsPath.Normalize(prefix);
        string ext = extension.ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in _layers)
        {
            foreach (string file in layer.EnumerateFiles())
            {
                if (p.Length > 0 && !file.StartsWith(p, StringComparison.OrdinalIgnoreCase)) continue;
                if (ext.Length > 0 && !file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(file)) yield return file;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var l in _layers) l.Dispose();
        _layers.Clear();
    }
}

/// <summary>Finds Steam libraries and Source 1 game installations on Windows and Linux.</summary>
public static class SteamLibraryDetector
{
    public sealed class DetectedGame
    {
        public string Name { get; set; } = "";
        public string InstallDir { get; set; } = "";
        public string Path { get; set; } = "";
        public int AppId { get; set; }
        public bool Exists { get; set; }
    }

    private static readonly (int AppId, string Dir, string Name)[] KnownGames =
    {
        (4000, "GarrysMod", "Garry's Mod"),
        (240, "Counter-Strike Source", "Counter-Strike: Source"),
        (220, "Half-Life 2", "Half-Life 2"),
        (320, "Half-Life 2 Deathmatch", "Half-Life 2: Deathmatch"),
        (340, "Lost Coast", "Half-Life 2: Lost Coast"),
        (380, "Half-Life 2 Episodes", "Half-Life 2: Episode One"),
        (420, "Half-Life 2 Episodes", "Half-Life 2: Episode Two"),
        (440, "Team Fortress 2", "Team Fortress 2"),
        (400, "Portal", "Portal"),
        (620, "Portal 2", "Portal 2"),
        (550, "Left 4 Dead 2", "Left 4 Dead 2"),
        (730, "Counter-Strike Global Offensive", "Counter-Strike: Global Offensive"),
        (300, "dod", "Day of Defeat: Source"),
    };

    public static string DefaultSteamPath()
    {
        if (OperatingSystem.IsWindows())
        {
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string path = Path.Combine(pf, "Steam");
            if (Directory.Exists(path)) return path;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam");
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string candidate in new[]
                 {
                     Path.Combine(home, ".steam", "steam"),
                     Path.Combine(home, ".local", "share", "Steam"),
                     Path.Combine(home, "Library", "Application Support", "Steam"),
                 })
        {
            if (Directory.Exists(candidate)) return candidate;
        }
        return Path.Combine(home, ".steam", "steam");
    }

    public static List<string> GetLibraryFolders(string? steamPath = null)
    {
        steamPath ??= DefaultSteamPath();
        var libraries = new List<string>();
        if (!Directory.Exists(steamPath)) return libraries;
        libraries.Add(Path.GetFullPath(steamPath));
        foreach (string vdf in new[]
                 {
                     Path.Combine(steamPath, "steamapps", "libraryfolders.vdf"),
                     Path.Combine(steamPath, "config", "libraryfolders.vdf"),
                     Path.Combine(steamPath, "SteamApps", "libraryfolders.vdf"),
                 })
        {
            if (!File.Exists(vdf)) continue;
            try
            {
                var root = KeyValues1.Parse(File.ReadAllText(vdf));
                CollectLibraryPaths(root, libraries);
            }
            catch
            {
                // Skip unreadable library index.
            }
            break;
        }
        return libraries.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
    }

    private static void CollectLibraryPaths(KeyValuesNode node, List<string> libraries)
    {
        foreach (var child in node.Children)
        {
            foreach (var kv in child.Pairs)
            {
                if (kv.Key.Equals("path", StringComparison.OrdinalIgnoreCase) && kv.Value.Length > 0)
                    libraries.Add(kv.Value.Replace("\\\\", "\\"));
            }
            CollectLibraryPaths(child, libraries);
        }
    }

    public static List<DetectedGame> DetectGames(string? steamPath = null)
    {
        var results = new List<DetectedGame>();
        foreach (string library in GetLibraryFolders(steamPath))
        {
            string common = Path.Combine(library, "steamapps", "common");
            if (!Directory.Exists(common)) common = Path.Combine(library, "SteamApps", "common");
            foreach (var (appId, dir, name) in KnownGames)
            {
                if (results.Any(g => g.AppId == appId)) continue;
                string path = Path.Combine(common, dir);
                if (!Directory.Exists(path)) continue;
                results.Add(new DetectedGame { AppId = appId, InstallDir = dir, Name = name, Path = path, Exists = true });
            }
            // Additional games installed with a different folder name are picked up from appmanifest files.
            try
            {
                string steamApps = Path.GetDirectoryName(common) ?? library;
                if (Directory.Exists(steamApps))
                {
                    foreach (string manifest in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                    {
                        try
                        {
                            var root = KeyValues1.Parse(File.ReadAllText(manifest));
                            var state = root.Children.FirstOrDefault();
                            if (state == null) continue;
                            string name = state.Get("name") ?? "";
                            string installDir = state.Get("installdir") ?? "";
                            if (installDir.Length == 0) continue;
                            string path = Path.Combine(common, installDir);
                            if (!Directory.Exists(path) || results.Any(g => g.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
                            string appIdText = Path.GetFileNameWithoutExtension(manifest).Replace("appmanifest_", "");
                            int parsedId = int.TryParse(appIdText, out int id) ? id : 0;
                            results.Add(new DetectedGame { AppId = parsedId, InstallDir = installDir, Name = name, Path = path, Exists = true });
                        }
                        catch
                        {
                            // Ignore malformed manifests.
                        }
                    }
                }
            }
            catch
            {
                // Ignore unreadable steamapps.
            }
        }
        return results.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
