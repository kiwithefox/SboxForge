using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SboxForge.Core.Document;

namespace SboxForge.Core.Project;

/// <summary>Metadata of one recovery copy written by the autosave.</summary>
public sealed class RecoveryEntry
{
    public string SlotKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string MapName { get; set; } = "";
    public string OriginalProjectPath { get; set; } = "";
    public DateTime SavedUtc { get; set; }
    public int ObjectCount { get; set; }
    public int EntityCount { get; set; }
    /// <summary>Full path of the recovery .sforge file. Computed on load, not stored in the index.</summary>
    [JsonIgnore] public string FilePath { get; set; } = "";
}

/// <summary>
/// Crash recovery storage: one recovery copy per document (a .sforge file plus an optional .pak sidecar) and an index
/// file listing them. A recovery copy holds the current JSON of the document, so it opens with the regular project loader.
/// </summary>
public static class AutoSaveStore
{
    public const string IndexFileName = "recovery.json";
    public const string RecoveryExtension = ".sforge";
    public const string PakExtension = ".sforge.pak";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Default recovery folder: %APPDATA%\SboxForge\recovery.</summary>
    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SboxForge", "recovery");

    /// <summary>Stable, file-name-safe slot key for a document. Saved projects use their full path; untitled maps use their map name.</summary>
    public static string SlotKeyFor(string? projectPath, string mapName)
    {
        string key;
        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            string full;
            try { full = Path.GetFullPath(projectPath); }
            catch { full = projectPath; }
            key = "project:" + full.Replace('\\', '/').ToLowerInvariant();
        }
        else
        {
            key = "untitled:" + (mapName ?? "").Trim().ToLowerInvariant();
        }
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public static string RecoveryPath(string directory, string slotKey) => Path.Combine(directory, slotKey + RecoveryExtension);
    public static string PakPath(string directory, string slotKey) => Path.Combine(directory, slotKey + PakExtension);

    /// <summary>Writes a recovery copy of the document and registers it in the recovery index.</summary>
    public static RecoveryEntry SaveRecovery(string directory, MapDocument document, string? originalProjectPath = null, byte[]? pakfileBytes = null, DateTime? savedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(document);
        string slot = SlotKeyFor(originalProjectPath, document.MapName);
        return SaveRecoveryJson(directory, slot, SboxForgeProject.SaveToJson(document), document.Name, document.MapName,
            originalProjectPath ?? "", pakfileBytes, document.Objects.Count, document.Entities.Count, savedUtc ?? DateTime.UtcNow);
    }

    /// <summary>
    /// Writes an already serialized document snapshot (produced on the UI thread) into the recovery folder. Safe to call
    /// from a worker thread: files are written to a temp name first and then moved into place.
    /// </summary>
    public static RecoveryEntry SaveRecoveryJson(string directory, string slotKey, string projectJson, string name, string mapName,
        string? originalProjectPath, byte[]? pakfileBytes, int objectCount, int entityCount, DateTime savedUtc)
    {
        if (string.IsNullOrWhiteSpace(slotKey)) throw new ArgumentException("A slot key is required.", nameof(slotKey));
        Directory.CreateDirectory(directory);
        string path = RecoveryPath(directory, slotKey);
        WriteTextAtomic(path, projectJson ?? "");
        string pakPath = PakPath(directory, slotKey);
        if (pakfileBytes is { Length: > 0 }) WriteBytesAtomic(pakPath, pakfileBytes);
        else if (File.Exists(pakPath)) File.Delete(pakPath);

        var index = ReadIndex(directory);
        index.RemoveAll(e => string.Equals(e.SlotKey, slotKey, StringComparison.Ordinal));
        var entry = new RecoveryEntry
        {
            SlotKey = slotKey,
            Name = name ?? "",
            MapName = mapName ?? "",
            OriginalProjectPath = originalProjectPath ?? "",
            SavedUtc = savedUtc,
            ObjectCount = objectCount,
            EntityCount = entityCount,
            FilePath = path,
        };
        index.Add(entry);
        WriteIndex(directory, index);
        return entry;
    }

    /// <summary>Lists the readable recovery copies, newest first. Broken index entries and missing files are skipped.</summary>
    public static List<RecoveryEntry> ListRecoveries(string directory)
    {
        var result = new List<RecoveryEntry>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return result;
        var index = ReadIndex(directory);
        bool pruned = false;
        foreach (var entry in index)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.SlotKey)) { pruned = true; continue; }
            string path = RecoveryPath(directory, entry.SlotKey);
            bool present;
            try
            {
                var info = new FileInfo(path);
                present = info.Exists && info.Length > 0;
            }
            catch { present = false; }
            if (!present) { pruned = true; continue; }
            entry.FilePath = path;
            result.Add(entry);
        }
        if (pruned)
        {
            try { WriteIndex(directory, result); } catch { /* the next save repairs the index */ }
        }
        return result.OrderByDescending(e => e.SavedUtc).ToList();
    }

    /// <summary>Deletes one recovery copy (project file, pakfile sidecar and index entry).</summary>
    public static bool DeleteRecovery(string directory, string slotKey)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(slotKey)) return false;
        bool removed = false;
        if (Directory.Exists(directory))
        {
            try
            {
                string path = RecoveryPath(directory, slotKey);
                if (File.Exists(path)) { File.Delete(path); removed = true; }
            }
            catch { /* best effort */ }
            try
            {
                string pak = PakPath(directory, slotKey);
                if (File.Exists(pak)) { File.Delete(pak); removed = true; }
            }
            catch { /* best effort */ }
            try
            {
                var index = ReadIndex(directory);
                if (index.RemoveAll(e => string.Equals(e?.SlotKey, slotKey, StringComparison.Ordinal)) > 0)
                {
                    removed = true;
                    WriteIndex(directory, index);
                }
            }
            catch { /* best effort */ }
        }
        return removed;
    }

    /// <summary>Removes every recovery copy and the index file from the folder.</summary>
    public static void DeleteAll(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        try { foreach (string f in Directory.EnumerateFiles(directory, "*" + RecoveryExtension + "*")) File.Delete(f); } catch { }
        try { foreach (string f in Directory.EnumerateFiles(directory, "*.tmp")) File.Delete(f); } catch { }
        try
        {
            string index = Path.Combine(directory, IndexFileName);
            if (File.Exists(index)) File.Delete(index);
        }
        catch { }
        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch { }
    }

    private static List<RecoveryEntry> ReadIndex(string directory)
    {
        try
        {
            string index = Path.Combine(directory, IndexFileName);
            if (!File.Exists(index)) return new List<RecoveryEntry>();
            string text = File.ReadAllText(index);
            if (string.IsNullOrWhiteSpace(text)) return new List<RecoveryEntry>();
            return JsonSerializer.Deserialize<List<RecoveryEntry>>(text, JsonOptions) ?? new List<RecoveryEntry>();
        }
        catch
        {
            // A corrupt or half-written index must never crash the editor or hide a valid recovery file forever.
            return new List<RecoveryEntry>();
        }
    }

    private static void WriteIndex(string directory, List<RecoveryEntry> entries)
    {
        Directory.CreateDirectory(directory);
        string index = Path.Combine(directory, IndexFileName);
        if (entries.Count == 0)
        {
            if (File.Exists(index)) File.Delete(index);
            return;
        }
        WriteTextAtomic(index, JsonSerializer.Serialize(entries, JsonOptions));
    }

    private static void WriteTextAtomic(string path, string text)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, overwrite: true);
    }

    private static void WriteBytesAtomic(string path, byte[] bytes)
    {
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
