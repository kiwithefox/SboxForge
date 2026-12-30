using System.Text;

namespace SboxForge.Source1.Vfs;

/// <summary>
/// Read-only VFS layer over a Garry's Mod addon archive (GMAD, version 3).
/// Layout: "GMAD", version byte, steamid (u64), timestamp (u64), required-content strings, title/description/author strings,
/// addon version (i32), file entries (name, size i64, crc u32) ended by an empty name, then data blocks (crc u32 + bytes).
/// </summary>
public sealed class GmaLayer : IVfsLayer
{
    private readonly FileStream _stream;
    private readonly object _lock = new();
    private readonly Dictionary<string, GmaEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public string Name { get; }
    public int Priority { get; }
    public VfsLayerCategory Category => VfsLayerCategory.AddonDirectory;
    public int EntryCount => _entries.Count;
    public string AddonTitle { get; private set; } = "";

    private readonly record struct GmaEntry(long DataOffset, int Size);

    public GmaLayer(string path, string name, int priority = 0)
    {
        Name = name;
        Priority = priority;
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { Parse(); }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    /// <summary>Returns true when the file starts with the GMAD signature (legacy binary .bin addons are not GMA files).</summary>
    public static bool HasGmaSignature(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[4];
            return fs.Read(head) == 4 && head[0] == (byte)'G' && head[1] == (byte)'M' && head[2] == (byte)'A' && head[3] == (byte)'D';
        }
        catch
        {
            return false;
        }
    }

    private void Parse()
    {
        using var br = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
        string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (magic != "GMAD") throw new InvalidDataException("Not a GMAD archive.");
        byte version = br.ReadByte();
        br.ReadUInt64(); // steamid
        br.ReadUInt64(); // timestamp

        if (version > 1)
        {
            // The required-content list is empty-string terminated. Some tools (gmpublisher) omit the terminator.
            long afterTimestamp = _stream.Position;
            if (TryParseBody(br, withRequiredContent: true)) return;
            _stream.Position = afterTimestamp;
            if (TryParseBody(br, withRequiredContent: false)) return;
            throw new InvalidDataException("GMA file list could not be read.");
        }
        if (!TryParseBody(br, withRequiredContent: false)) throw new InvalidDataException("GMA file list could not be read.");
    }

    private bool TryParseBody(BinaryReader br, bool withRequiredContent)
    {
        try
        {
            if (withRequiredContent)
            {
                while (ReadCString(br).Length > 0) { /* required content list */ }
            }
            string title = ReadCString(br);
            ReadCString(br); // description
            ReadCString(br); // author
            br.ReadInt32();  // addon version

            var list = new List<(string Name, long Size)>();
            long total = 0;
            while (true)
            {
                uint number = br.ReadUInt32(); // 1-based file number; 0 ends the list
                if (number == 0) break;
                if (number != list.Count + 1) return false;
                string entryName = ReadCString(br);
                long size = br.ReadInt64();
                br.ReadUInt32(); // file crc (not verified on read)
                if (entryName.Length == 0 || size < 0 || size > int.MaxValue) return false;
                string normalized = VfsPath.Normalize(entryName.Replace('\\', '/'));
                if (normalized.Length == 0) return false;
                list.Add((normalized, size));
                total += size;
            }
            if (list.Count == 0) return false;

            // File contents follow the list in index order. gmad.exe writes the raw bytes plus a 4-byte addon CRC;
            // gmpublisher puts a 4-byte CRC in front of every file. The size arithmetic tells the two layouts apart.
            long listEnd = _stream.Position;
            long remaining = _stream.Length - listEnd;
            long count = list.Count;
            bool perFilePrefix;
            if (remaining == total + 4 || remaining == total) perFilePrefix = false;
            else if (remaining == count * 4 + total + 4 || remaining == count * 4 + total) perFilePrefix = true;
            else return false;

            var entries = new Dictionary<string, GmaEntry>(StringComparer.OrdinalIgnoreCase);
            long offset = listEnd;
            foreach (var (name, size) in list)
            {
                if (perFilePrefix) offset += 4;
                if (offset + size > _stream.Length) return false;
                if (!entries.ContainsKey(name)) entries[name] = new GmaEntry(offset, (int)size);
                offset += size;
            }

            AddonTitle = title;
            _entries.Clear();
            foreach (var kv in entries) _entries[kv.Key] = kv.Value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadCString(BinaryReader br)
    {
        var bytes = new List<byte>(32);
        while (true)
        {
            int b = br.BaseStream.ReadByte();
            if (b <= 0) break;
            bytes.Add((byte)b);
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    public byte[]? TryRead(string normalizedPath)
    {
        if (!_entries.TryGetValue(normalizedPath, out var e)) return null;
        if (e.Size == 0) return Array.Empty<byte>();
        var buffer = new byte[e.Size];
        lock (_lock)
        {
            try
            {
                _stream.Position = e.DataOffset;
                int read = 0;
                while (read < e.Size)
                {
                    int n = _stream.Read(buffer, read, e.Size - read);
                    if (n <= 0) return null;
                    read += n;
                }
                return buffer;
            }
            catch
            {
                return null;
            }
        }
    }

    public IEnumerable<string> EnumerateFiles() => _entries.Keys;

    public void Dispose()
    {
        lock (_lock)
        {
            try { _stream.Dispose(); } catch { /* already closed */ }
        }
    }
}
