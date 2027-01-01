using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using SboxForge.Core.Math;
using SboxForge.Source1.KeyValues;

namespace SboxForge.Source1.Bsp;

public enum BspHeaderLayout
{
    Standard,
    VersionFirstL4D2,
}

public readonly record struct BspEdge(int V0, int V1);

/// <summary>Source 1 VBSP v19-v21 reader with automatic L4D2 header layout detection and LZMA lumps.</summary>
public sealed class BspFile
{
    public const int VbspIdent = 0x50534256; // "VBSP"
    public const int HeaderSize = 1036;

    private byte[] _bytes = Array.Empty<byte>();
    private readonly byte[]?[] _lumpCache = new byte[]?[BspLumpIndex.LumpCount];
    private readonly bool[] _lumpDecoded = new bool[BspLumpIndex.LumpCount];

    public string SourceName { get; private set; } = "";
    public int Ident { get; private set; }
    public int Version { get; private set; }
    public int MapRevision { get; private set; }
    public BspHeaderLayout Layout { get; private set; }
    public BspLumpRaw[] RawLumps { get; } = new BspLumpRaw[BspLumpIndex.LumpCount];
    public List<string> Warnings { get; } = new();

    public List<BspEntity> Entities { get; private set; } = new();
    public List<BspPlane> Planes { get; private set; } = new();
    public List<BspTexData> TexDatas { get; private set; } = new();
    public List<BspTexInfo> TexInfos { get; private set; } = new();
    public List<DVector3> Vertices { get; private set; } = new();
    public List<BspEdge> Edges { get; private set; } = new();
    public List<int> SurfEdges { get; private set; } = new();
    public List<BspFace> Faces { get; private set; } = new();
    public List<BspModel> Models { get; private set; } = new();
    public List<BspNode> Nodes { get; private set; } = new();
    public List<BspLeaf> Leafs { get; private set; } = new();
    public List<int> LeafBrushes { get; private set; } = new();
    public List<BspBrush> Brushes { get; private set; } = new();
    public List<BspBrushSide> BrushSides { get; private set; } = new();
    public List<BspDispInfo> DispInfos { get; private set; } = new();
    public List<BspDispVert> DispVerts { get; private set; } = new();
    public List<BspGameLump> GameLumps { get; private set; } = new();
    public BspStaticPropLump? StaticProps { get; private set; }
    public byte[]? PakfileBytes { get; private set; }
    public int FaceLumpUsed { get; private set; }
    public int PakfileCount { get; private set; }

    public int DisplacementCount => Faces.Count(f => f.DispInfo >= 0 && f.DispInfo < DispInfos.Count);
    public int StaticPropCount => StaticProps?.Props.Count ?? 0;

    public static BspFile Load(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var file = Parse(bytes, path);
        return file;
    }

    public static BspFile Parse(byte[] bytes, string sourceName = "<memory>")
    {
        var bsp = new BspFile { _bytes = bytes, SourceName = sourceName };
        if (bytes.Length < 8) throw new BspParseException("File is too short to be a BSP.");
        bsp.Ident = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0, 4));
        bsp.Version = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4));
        if (bsp.Ident != VbspIdent)
        {
            string fourcc = Encoding.ASCII.GetString(bytes, 0, 4);
            string message = fourcc switch
            {
                "rBSP" => "This is a Respawn rBSP file (Titanfall/Apex Legends), not a Source 1 VBSP.",
                "IBSP" => "This is a Quake/Id Tech IBSP file, not a Source 1 VBSP.",
                "BSP2" or "2PSB" => "This is a Quake BSP2 file, not a Source 1 VBSP. Only Valve VBSP v19-v21 is supported.",
                _ => bsp.Ident == 30 || (bytes.Length > 4 && bytes[0] == 30)
                    ? "This is a GoldSrc BSP v30 map. Use a Source 1 (VBSP) map instead."
                    : $"Unknown BSP signature 0x{bsp.Ident:X8} ('{fourcc}').",
            };
            throw new BspParseException(message);
        }
        if (bsp.Version != 19 && bsp.Version != 20 && bsp.Version != 21)
            throw new BspParseException($"Unsupported VBSP version {bsp.Version}. SboxForge supports versions 19, 20 and 21.");
        if (bytes.Length < HeaderSize)
            throw new BspParseException($"BSP header is truncated ({bytes.Length} bytes, expected at least {HeaderSize}).");

        // Read the 64 raw 16-byte lump descriptors.
        var raw = new (uint A, uint B, uint C, uint D)[BspLumpIndex.LumpCount];
        for (int i = 0; i < BspLumpIndex.LumpCount; i++)
        {
            int o = 8 + i * 16;
            raw[i] = (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(o, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(o + 4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(o + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(o + 12, 4)));
        }
        bsp.MapRevision = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(1032, 4));

        int standardScore = ScoreLayout(bytes, raw, versionFirst: false);
        int l4d2Score = ScoreLayout(bytes, raw, versionFirst: true);
        bool useL4D2 = false;
        if (bsp.Version == 21)
        {
            useL4D2 = l4d2Score > standardScore;
        }
        else if (standardScore < 0 && l4d2Score > standardScore)
        {
            useL4D2 = true;
        }
        bsp.Layout = useL4D2 ? BspHeaderLayout.VersionFirstL4D2 : BspHeaderLayout.Standard;
        for (int i = 0; i < BspLumpIndex.LumpCount; i++)
        {
            var r = raw[i];
            if (useL4D2)
            {
                // L4D2: (version, fileofs, filelen, fourCC)
                bsp.RawLumps[i] = new BspLumpRaw((int)r.B, (int)r.C, (int)r.A, (int)r.D, false);
            }
            else
            {
                // Standard: (fileofs, filelen, version, fourCC)
                bsp.RawLumps[i] = new BspLumpRaw((int)r.A, (int)r.B, (int)r.C, (int)r.D, false);
            }
            if (bsp.RawLumps[i].FileLength < 0 || bsp.RawLumps[i].FileOffset < 0 || (long)bsp.RawLumps[i].FileOffset + bsp.RawLumps[i].FileLength > bytes.Length)
                throw new BspParseException($"BSP lump {i} lies outside the file (offset {bsp.RawLumps[i].FileOffset}, length {bsp.RawLumps[i].FileLength}, file {bytes.Length}).");
        }

        bsp.ParseAll();
        return bsp;
    }

    private static int ScoreLayout(byte[] bytes, (uint A, uint B, uint C, uint D)[] raw, bool versionFirst)
    {
        int score = 0;
        int validNonEmpty = 0, invalid = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            uint fileofs = versionFirst ? raw[i].B : raw[i].A;
            uint filelen = versionFirst ? raw[i].C : raw[i].B;
            uint version = versionFirst ? raw[i].A : raw[i].C;
            if (filelen == 0)
            {
                if (fileofs == 0) score += 2;
                else if (fileofs <= bytes.Length) score += 1;
                continue;
            }
            if (fileofs < HeaderSize || (ulong)fileofs + filelen > (ulong)bytes.Length) { invalid++; continue; }
            validNonEmpty++;
            score += 10;
            if (version <= 4) score += 2; else score -= 8;
        }
        // Strong signatures.
        uint entOfs = versionFirst ? raw[0].B : raw[0].A;
        uint entLen = versionFirst ? raw[0].C : raw[0].B;
        if (entLen > 0 && entOfs >= HeaderSize && (ulong)entOfs + entLen <= (ulong)bytes.Length)
        {
            long end = System.Math.Min(bytes.Length, (long)entOfs + System.Math.Min(entLen, 64u));
            for (long p = entOfs; p < end; p++)
            {
                if (bytes[p] == (byte)'{') { score += 20; break; }
                if (!char.IsWhiteSpace((char)bytes[p])) break;
            }
        }
        uint pakOfs = versionFirst ? raw[BspLumpIndex.Pakfile].B : raw[BspLumpIndex.Pakfile].A;
        uint pakLen = versionFirst ? raw[BspLumpIndex.Pakfile].C : raw[BspLumpIndex.Pakfile].B;
        if (pakLen >= 4 && pakOfs >= HeaderSize && (ulong)pakOfs + 4 <= (ulong)bytes.Length &&
            bytes[pakOfs] == (byte)'P' && bytes[pakOfs + 1] == (byte)'K') score += 20;
        score -= invalid * 25;
        return score;
    }

    public byte[]? GetLumpData(int lumpIndex)
    {
        if (lumpIndex < 0 || lumpIndex >= BspLumpIndex.LumpCount) return null;
        if (_lumpDecoded[lumpIndex]) return _lumpCache[lumpIndex];
        _lumpDecoded[lumpIndex] = true;
        var info = RawLumps[lumpIndex];
        if (info.FileLength <= 0) { _lumpCache[lumpIndex] = null; return null; }
        if (info.FileOffset < 0 || (long)info.FileOffset + info.FileLength > _bytes.Length)
            throw new BspParseException($"Lump {lumpIndex} is outside the BSP file bounds.");
        ReadOnlySpan<byte> raw = _bytes.AsSpan(info.FileOffset, info.FileLength);
        byte[] data;
        if (LzmaDecoder.IsValveLzmaLump(raw))
        {
            data = LzmaDecoder.DecompressLump(raw);
            RawLumps[lumpIndex] = info with { IsCompressed = true };
        }
        else data = raw.ToArray();
        _lumpCache[lumpIndex] = data;
        return data;
    }

    private void ParseAll()
    {
        ParseEntities();
        ParsePlanes();
        ParseVerticesEdges();
        ParseTexData();
        ParseTexInfo();
        ParseFaces();
        ParseModels();
        ParseNodesAndLeafs();
        ParseBrushes();
        ParseDisplacements();
        ParseGameLumps();
        ParsePakfile();
    }

    private void ParseEntities()
    {
        byte[]? data = GetLumpData(BspLumpIndex.Entities);
        Entities = new List<BspEntity>();
        if (data == null) return;
        string text = Encoding.UTF8.GetString(data).TrimEnd('\0');
        if (text.Length == 0) return;
        KeyValuesNode root;
        try { root = KeyValues1.Parse(text); }
        catch (Exception ex)
        {
            Warnings.Add("Entity lump parse issue: " + ex.Message);
            return;
        }
        foreach (var block in root.Children)
        {
            var entity = new BspEntity();
            foreach (var kv in block.Pairs)
            {
                entity.KeyValues.Add(kv);
                if (string.Equals(kv.Key, "classname", StringComparison.OrdinalIgnoreCase)) entity.ClassName = kv.Value;
                if (kv.Key.StartsWith("On", StringComparison.Ordinal) && kv.Value.Length > 0)
                {
                    entity.Connections.Add(ParseConnection(kv.Key, kv.Value));
                }
            }
            Entities.Add(entity);
        }
    }

    public static BspConnection ParseConnection(string output, string value)
    {
        string[] parts = value.IndexOf('\x1B') >= 0
            ? value.Split('\x1B')
            : value.Split(',');
        string target = parts.Length > 0 ? parts[0].Trim() : "";
        string input = parts.Length > 1 ? parts[1].Trim() : "";
        string param = parts.Length > 2 ? parts[2] : "";
        float delay = parts.Length > 3 && float.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float d) ? d : 0f;
        int times = parts.Length > 4 && int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) ? t : -1;
        return new BspConnection(output, target, input, param, delay, times);
    }

    private void ParsePlanes()
    {
        byte[]? data = GetLumpData(BspLumpIndex.Planes);
        Planes = new List<BspPlane>();
        if (data == null) return;
        int count = data.Length / 20;
        for (int i = 0; i < count; i++)
        {
            int o = i * 20;
            var n = new DVector3(F32(data, o), F32(data, o + 4), F32(data, o + 8));
            double dist = F32(data, o + 12);
            int type = I32(data, o + 16);
            double len = n.Length;
            if (len > 1e-9) { n /= len; dist /= len; }
            Planes.Add(new BspPlane(n, dist, type));
        }
    }

    private void ParseVerticesEdges()
    {
        byte[]? vdata = GetLumpData(BspLumpIndex.Vertexes);
        Vertices = new List<DVector3>();
        if (vdata != null)
        {
            int count = vdata.Length / 12;
            for (int i = 0; i < count; i++)
            {
                int o = i * 12;
                Vertices.Add(new DVector3(F32(vdata, o), F32(vdata, o + 4), F32(vdata, o + 8)));
            }
        }
        byte[]? edata = GetLumpData(BspLumpIndex.Edges);
        Edges = new List<BspEdge>();
        if (edata != null)
        {
            int count = edata.Length / 4;
            for (int i = 0; i < count; i++)
            {
                int o = i * 4;
                Edges.Add(new BspEdge(BinaryPrimitives.ReadUInt16LittleEndian(edata.AsSpan(o, 2)), BinaryPrimitives.ReadUInt16LittleEndian(edata.AsSpan(o + 2, 2))));
            }
        }
        byte[]? sdata = GetLumpData(BspLumpIndex.SurfEdges);
        SurfEdges = new List<int>();
        if (sdata != null)
        {
            int count = sdata.Length / 4;
            for (int i = 0; i < count; i++)
                SurfEdges.Add(BinaryPrimitives.ReadInt32LittleEndian(sdata.AsSpan(i * 4, 4)));
        }
    }

    private void ParseTexData()
    {
        TexDatas = new List<BspTexData>();
        byte[]? data = GetLumpData(BspLumpIndex.TexData);
        if (data == null) return;
        byte[]? strData = GetLumpData(BspLumpIndex.TexDataStringData) ?? Array.Empty<byte>();
        byte[]? table = GetLumpData(BspLumpIndex.TexDataStringTable) ?? Array.Empty<byte>();
        int tableCount = table.Length / 4;
        int count = data.Length / 32;
        for (int i = 0; i < count; i++)
        {
            int o = i * 32;
            var td = new BspTexData
            {
                Reflectivity = new Vector3(F32(data, o), F32(data, o + 4), F32(data, o + 8)),
                NameStringTableId = I32(data, o + 12),
                Width = I32(data, o + 16),
                Height = I32(data, o + 20),
                ViewWidth = I32(data, o + 24),
                ViewHeight = I32(data, o + 28),
            };
            if (td.NameStringTableId >= 0 && td.NameStringTableId < tableCount)
            {
                int strOffset = I32(table, td.NameStringTableId * 4);
                if (strOffset >= 0 && strOffset < strData.Length)
                {
                    int end = strOffset;
                    while (end < strData.Length && strData[end] != 0) end++;
                    td.MaterialName = NormalizeMaterialName(Encoding.UTF8.GetString(strData, strOffset, end - strOffset));
                }
            }
            TexDatas.Add(td);
        }
    }

    public static string NormalizeMaterialName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vmt", StringComparison.Ordinal)) s = s[..^4];
        return s.Trim();
    }

    private void ParseTexInfo()
    {
        byte[]? data = GetLumpData(BspLumpIndex.TexInfo);
        TexInfos = new List<BspTexInfo>();
        if (data == null) return;
        int count = data.Length / 72;
        for (int i = 0; i < count; i++)
        {
            int o = i * 72;
            var t = new BspTexInfo();
            for (int k = 0; k < 4; k++) t.S[k] = F32(data, o + k * 4);
            for (int k = 0; k < 4; k++) t.T[k] = F32(data, o + 16 + k * 4);
            for (int k = 0; k < 4; k++) t.LightS[k] = F32(data, o + 32 + k * 4);
            for (int k = 0; k < 4; k++) t.LightT[k] = F32(data, o + 48 + k * 4);
            t.Flags = I32(data, o + 64);
            t.TexDataIndex = I32(data, o + 68);
            TexInfos.Add(t);
        }
    }

    private void ParseFaces()
    {
        byte[]? data = GetLumpData(BspLumpIndex.Faces);
        FaceLumpUsed = BspLumpIndex.Faces;
        if (data == null || data.Length < 56)
        {
            data = GetLumpData(BspLumpIndex.FacesHdr);
            FaceLumpUsed = BspLumpIndex.FacesHdr;
        }
        Faces = new List<BspFace>();
        if (data == null || data.Length == 0) return;
        if (data.Length % 56 != 0)
        {
            Warnings.Add($"Face lump size {data.Length} is not a multiple of 56 bytes; trailing bytes were ignored.");
        }
        int count = data.Length / 56;
        for (int i = 0; i < count; i++)
        {
            int o = i * 56;
            var f = new BspFace
            {
                PlaneNum = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o, 2)),
                Side = data[o + 2],
                OnNode = data[o + 3],
                FirstEdge = I32(data, o + 4),
                NumEdges = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(o + 8, 2)),
                TexInfo = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(o + 10, 2)),
                DispInfo = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(o + 12, 2)),
                SurfaceFogVolumeId = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(o + 14, 2)),
                LightOfs = I32(data, o + 20),
                Area = F32(data, o + 24),
                LightmapMins = new[] { I32(data, o + 28), I32(data, o + 32) },
                LightmapSize = new[] { I32(data, o + 36), I32(data, o + 40) },
                OrigFace = I32(data, o + 44),
                NumPrims = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o + 48, 2)),
                FirstPrimId = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o + 50, 2)),
                SmoothingGroups = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(o + 52, 4)),
            };
            for (int k = 0; k < 4; k++) f.Styles[k] = data[o + 16 + k];
            Faces.Add(f);
        }
    }

    private void ParseModels()
    {
        byte[]? data = GetLumpData(BspLumpIndex.Models);
        Models = new List<BspModel>();
        if (data == null) return;
        int count = data.Length / 48;
        for (int i = 0; i < count; i++)
        {
            int o = i * 48;
            Models.Add(new BspModel
            {
                Mins = new Vector3(F32(data, o), F32(data, o + 4), F32(data, o + 8)),
                Maxs = new Vector3(F32(data, o + 12), F32(data, o + 16), F32(data, o + 20)),
                Origin = new Vector3(F32(data, o + 24), F32(data, o + 28), F32(data, o + 32)),
                HeadNode = I32(data, o + 36),
                FirstFace = I32(data, o + 40),
                NumFaces = I32(data, o + 44),
            });
        }
    }

    private void ParseNodesAndLeafs()
    {
        Nodes = new List<BspNode>();
        Leafs = new List<BspLeaf>();
        LeafBrushes = new List<int>();
        byte[]? ndata = GetLumpData(BspLumpIndex.Nodes);
        if (ndata != null && ndata.Length > 0)
        {
            int stride = ndata.Length % 32 == 0 ? 32 : 30;
            int count = ndata.Length / stride;
            for (int i = 0; i < count; i++)
            {
                int o = i * stride;
                var n = new BspNode
                {
                    PlaneNum = I32(ndata, o),
                    Children = new[] { I32(ndata, o + 4), I32(ndata, o + 8) },
                    FirstFace = BinaryPrimitives.ReadUInt16LittleEndian(ndata.AsSpan(o + 24, 2)),
                    NumFaces = BinaryPrimitives.ReadUInt16LittleEndian(ndata.AsSpan(o + 26, 2)),
                    Area = BinaryPrimitives.ReadInt16LittleEndian(ndata.AsSpan(o + 28, 2)),
                };
                for (int k = 0; k < 3; k++)
                {
                    n.Mins[k] = BinaryPrimitives.ReadInt16LittleEndian(ndata.AsSpan(o + 12 + k * 2, 2));
                    n.Maxs[k] = BinaryPrimitives.ReadInt16LittleEndian(ndata.AsSpan(o + 18 + k * 2, 2));
                }
                Nodes.Add(n);
            }
        }
        byte[]? ldata = GetLumpData(BspLumpIndex.Leafs);
        if (ldata != null && ldata.Length > 0)
        {
            int stride = ldata.Length % 32 == 0 ? 32 : 30;
            int count = ldata.Length / stride;
            for (int i = 0; i < count; i++)
            {
                int o = i * stride;
                var l = new BspLeaf
                {
                    Contents = I32(ldata, o),
                    Cluster = BinaryPrimitives.ReadInt16LittleEndian(ldata.AsSpan(o + 4, 2)),
                    AreaFlags = BinaryPrimitives.ReadUInt16LittleEndian(ldata.AsSpan(o + 6, 2)),
                    FirstLeafFace = BinaryPrimitives.ReadUInt16LittleEndian(ldata.AsSpan(o + 20, 2)),
                    NumLeafFaces = BinaryPrimitives.ReadUInt16LittleEndian(ldata.AsSpan(o + 22, 2)),
                    FirstLeafBrush = BinaryPrimitives.ReadUInt16LittleEndian(ldata.AsSpan(o + 24, 2)),
                    NumLeafBrushes = BinaryPrimitives.ReadUInt16LittleEndian(ldata.AsSpan(o + 26, 2)),
                    LeafWaterDataId = BinaryPrimitives.ReadInt16LittleEndian(ldata.AsSpan(o + 28, 2)),
                };
                for (int k = 0; k < 3; k++)
                {
                    l.Mins[k] = BinaryPrimitives.ReadInt16LittleEndian(ldata.AsSpan(o + 8 + k * 2, 2));
                    l.Maxs[k] = BinaryPrimitives.ReadInt16LittleEndian(ldata.AsSpan(o + 14 + k * 2, 2));
                }
                Leafs.Add(l);
            }
        }
        byte[]? bdata = GetLumpData(BspLumpIndex.LeafBrushes);
        if (bdata != null)
        {
            int count = bdata.Length / 2;
            for (int i = 0; i < count; i++)
                LeafBrushes.Add(BinaryPrimitives.ReadUInt16LittleEndian(bdata.AsSpan(i * 2, 2)));
        }
    }

    /// <summary>Walks the BSP tree of a model and returns the brushes owned by its leaves (Source brush model ownership).</summary>
    public List<int> GetModelBrushIndices(int modelIndex)
    {
        var result = new List<int>();
        if (modelIndex < 0 || modelIndex >= Models.Count) return result;
        int headNode = Models[modelIndex].HeadNode;
        var seenBrushes = new HashSet<int>();
        var visited = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(headNode);
        void AddLeaf(int leafIndex)
        {
            if (leafIndex < 0 || leafIndex >= Leafs.Count) return;
            var leaf = Leafs[leafIndex];
            for (int i = 0; i < leaf.NumLeafBrushes; i++)
            {
                int bi = leaf.FirstLeafBrush + i;
                if (bi < 0 || bi >= LeafBrushes.Count) continue;
                int brushIndex = LeafBrushes[bi];
                if (brushIndex >= 0 && brushIndex < Brushes.Count && seenBrushes.Add(brushIndex)) result.Add(brushIndex);
            }
        }
        int guard = 0;
        while (stack.Count > 0 && guard++ < 1_000_000)
        {
            int node = stack.Pop();
            if (node < 0) { AddLeaf(-node - 1); continue; }
            if (node >= Nodes.Count || !visited.Add(node)) continue;
            stack.Push(Nodes[node].Children[0]);
            stack.Push(Nodes[node].Children[1]);
        }
        result.Sort();
        if (result.Count == 0 && (Nodes.Count == 0 || headNode < 0 && Leafs.Count == 0))
        {
            // Files without a usable BSP tree: model 0 owns every brush, brush models fall back to bounds matching.
            if (modelIndex == 0)
            {
                for (int i = 0; i < Brushes.Count; i++) result.Add(i);
            }
            else
            {
                var m = Models[modelIndex];
                var bounds = new DBounds(new DVector3(m.Mins.X, m.Mins.Y, m.Mins.Z), new DVector3(m.Maxs.X, m.Maxs.Y, m.Maxs.Z)).Expanded(2);
                for (int i = 0; i < Brushes.Count; i++)
                {
                    var b = Brushes[i];
                    if (b.FirstSide <= 0 && b.NumSides == 0) continue;
                    var bm = BrushReconstructor.ReconstructBrush(this, i);
                    if (bm == null || bm.IsEmpty) continue;
                    if (bm.Bounds.Center.X >= bounds.Min.X && bm.Bounds.Center.X <= bounds.Max.X &&
                        bm.Bounds.Center.Y >= bounds.Min.Y && bm.Bounds.Center.Y <= bounds.Max.Y &&
                        bm.Bounds.Center.Z >= bounds.Min.Z && bm.Bounds.Center.Z <= bounds.Max.Z) result.Add(i);
                }
            }
        }
        return result;
    }

    private void ParseBrushes()
    {
        Brushes = new List<BspBrush>();
        BrushSides = new List<BspBrushSide>();
        byte[]? bdata = GetLumpData(BspLumpIndex.Brushes);
        if (bdata != null)
        {
            int count = bdata.Length / 12;
            for (int i = 0; i < count; i++)
            {
                int o = i * 12;
                Brushes.Add(new BspBrush(I32(bdata, o), I32(bdata, o + 4), I32(bdata, o + 8)));
            }
        }
        byte[]? sdata = GetLumpData(BspLumpIndex.BrushSides);
        if (sdata != null)
        {
            int count = sdata.Length / 8;
            for (int i = 0; i < count; i++)
            {
                int o = i * 8;
                int planenum = BinaryPrimitives.ReadUInt16LittleEndian(sdata.AsSpan(o, 2));
                short texinfo = BinaryPrimitives.ReadInt16LittleEndian(sdata.AsSpan(o + 2, 2));
                short dispinfo = BinaryPrimitives.ReadInt16LittleEndian(sdata.AsSpan(o + 4, 2));
                byte bevel = sdata[o + 6];
                byte thin = sdata[o + 7];
                BrushSides.Add(new BspBrushSide(planenum, texinfo, dispinfo, bevel != 0, thin != 0));
            }
        }
    }

    private void ParseDisplacements()
    {
        DispInfos = new List<BspDispInfo>();
        DispVerts = new List<BspDispVert>();
        byte[]? ddata = GetLumpData(BspLumpIndex.DispInfo);
        if (ddata != null)
        {
            int count = ddata.Length / 176;
            for (int i = 0; i < count; i++)
            {
                int o = i * 176;
                var d = new BspDispInfo
                {
                    StartPosition = new DVector3(F32(ddata, o), F32(ddata, o + 4), F32(ddata, o + 8)),
                    DispVertStart = I32(ddata, o + 12),
                    DispTriStart = I32(ddata, o + 16),
                    Power = I32(ddata, o + 20),
                    MinTess = I32(ddata, o + 24),
                    SmoothingAngle = F32(ddata, o + 28),
                    Contents = I32(ddata, o + 32),
                    MapFace = BinaryPrimitives.ReadUInt16LittleEndian(ddata.AsSpan(o + 36, 2)),
                    LightmapAlphaStart = I32(ddata, o + 40),
                    LightmapSamplePositionStart = I32(ddata, o + 44),
                };
                if (d.Power < 2 || d.Power > 4)
                {
                    Warnings.Add($"Displacement {i} has invalid power {d.Power}; using 2.");
                    d.Power = 2;
                }
                DispInfos.Add(d);
            }
        }
        byte[]? vdata = GetLumpData(BspLumpIndex.DispVerts);
        if (vdata != null)
        {
            int count = vdata.Length / 20;
            for (int i = 0; i < count; i++)
            {
                int o = i * 20;
                DispVerts.Add(new BspDispVert(new Vector3(F32(vdata, o), F32(vdata, o + 4), F32(vdata, o + 8)), F32(vdata, o + 12), F32(vdata, o + 16)));
            }
        }
    }

    private void ParseGameLumps()
    {
        GameLumps = new List<BspGameLump>();
        byte[]? data = GetLumpData(BspLumpIndex.GameLump);
        if (data == null || data.Length < 4) return;
        int count = I32(data, 0);
        if (count < 0 || count > 4096) { Warnings.Add("Game lump header has an invalid entry count."); return; }
        for (int i = 0; i < count; i++)
        {
            int o = 4 + i * 16;
            if (o + 16 > data.Length) break;
            int id = I32(data, o);
            ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o + 4, 2));
            ushort ver = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(o + 6, 2));
            int ofs = I32(data, o + 8);
            int len = I32(data, o + 12);
            string fourcc = new string(new[] { (char)(id & 0xFF), (char)((id >> 8) & 0xFF), (char)((id >> 16) & 0xFF), (char)((id >> 24) & 0xFF) });
            GameLumps.Add(new BspGameLump { Id = id, FourCC = fourcc, Flags = flags, Version = ver, FileOffset = ofs, FileLength = len });
            if (id == StaticPropParser.SprpFourCC || id == StaticPropParser.LegacySprpFourCC)
            {
                try
                {
                    if (ofs < 0 || len < 0 || (long)ofs + len > _bytes.Length) throw new BspParseException("Static prop game lump lies outside the file.");
                    byte[] raw = _bytes.AsSpan(ofs, len).ToArray();
                    byte[] lumpData = LzmaDecoder.IsValveLzmaLump(raw) ? LzmaDecoder.DecompressLump(raw) : raw;
                    StaticProps = StaticPropParser.Parse(lumpData, ver);
                }
                catch (Exception ex)
                {
                    Warnings.Add($"Static prop lump parse failed: {ex.Message}");
                }
            }
        }
    }

    private void ParsePakfile()
    {
        byte[]? data = GetLumpData(BspLumpIndex.Pakfile);
        if (data == null || data.Length == 0) return;
        // A few third-party packers prepend a small stub before the ZIP local header.
        int start = 0;
        if (!(data.Length >= 4 && data[0] == 'P' && data[1] == 'K'))
        {
            for (int i = 0; i + 4 <= data.Length; i++)
            {
                if (data[i] == 'P' && data[i + 1] == 'K' && (data[i + 2] == 3 || data[i + 2] == 5 || data[i + 2] == 6) && (data[i + 3] == 4 || data[i + 3] == 6 || data[i + 3] == 8))
                {
                    start = i;
                    break;
                }
            }
        }
        PakfileBytes = start == 0 ? data : data[start..];
        try
        {
            using var ms = new MemoryStream(PakfileBytes, writable: false);
            using var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true);
            PakfileCount = zip.Entries.Count;
        }
        catch (Exception ex)
        {
            Warnings.Add("Embedded Pakfile ZIP could not be opened: " + ex.Message);
            PakfileBytes = null;
            PakfileCount = 0;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Face and geometry accessors
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Front plane of a face. VBSP stores planes in opposite pairs and writes the face's own orientation into
    /// planenum; the side byte is just the low bit of planenum, not a flip flag. Face winding follows this plane.
    /// </summary>
    public (DVector3 Normal, double Dist) GetFacePlane(BspFace face)
    {
        if (face.PlaneNum < 0 || face.PlaneNum >= Planes.Count) return (DVector3.UnitZ, 0);
        var p = Planes[face.PlaneNum];
        return (p.Normal, p.Dist);
    }

    public BspTexInfo? GetFaceTexInfo(BspFace face) => face.TexInfo >= 0 && face.TexInfo < TexInfos.Count ? TexInfos[face.TexInfo] : null;

    public string GetFaceMaterialName(BspFace face)
    {
        var ti = GetFaceTexInfo(face);
        if (ti == null || ti.TexDataIndex < 0 || ti.TexDataIndex >= TexDatas.Count) return "";
        return TexDatas[ti.TexDataIndex].MaterialName;
    }

    public (int Width, int Height) GetFaceTextureSize(BspFace face)
    {
        var ti = GetFaceTexInfo(face);
        if (ti == null || ti.TexDataIndex < 0 || ti.TexDataIndex >= TexDatas.Count) return (64, 64);
        var td = TexDatas[ti.TexDataIndex];
        return (System.Math.Max(1, td.Width), System.Math.Max(1, td.Height));
    }

    public Vector2 ComputeUV(BspTexInfo ti, int texWidth, int texHeight, DVector3 p)
    {
        double u = (p.X * ti.S[0] + p.Y * ti.S[1] + p.Z * ti.S[2] + ti.S[3]) / System.Math.Max(1, texWidth);
        double v = (p.X * ti.T[0] + p.Y * ti.T[1] + p.Z * ti.T[2] + ti.T[3]) / System.Math.Max(1, texHeight);
        return new Vector2((float)u, (float)v);
    }

    /// <summary>Returns face vertex indices in s&box / OpenGL counter-clockwise winding. Source stores them clockwise.</summary>
    public List<int> GetFaceVertexIndices(BspFace face, bool counterClockwise = true)
    {
        var list = new List<int>(System.Math.Max(0, face.NumEdges));
        if (face.NumEdges <= 0 || face.FirstEdge < 0) return list;
        for (int i = 0; i < face.NumEdges; i++)
        {
            int seIndex = face.FirstEdge + i;
            if (seIndex < 0 || seIndex >= SurfEdges.Count) break;
            int se = SurfEdges[seIndex];
            if (se == 0) continue;
            int edgeIndex = se > 0 ? se : -se;
            if (edgeIndex < 0 || edgeIndex >= Edges.Count) continue;
            var e = Edges[edgeIndex];
            int vertex = se > 0 ? e.V0 : e.V1;
            if (vertex >= 0 && vertex < Vertices.Count) list.Add(vertex);
        }
        if (counterClockwise) list.Reverse();
        return list;
    }

    public int GetFaceEdgeIndex(BspFace face, int cornerIndex, out bool forward)
    {
        forward = true;
        int seIndex = face.FirstEdge + cornerIndex;
        if (seIndex < 0 || seIndex >= SurfEdges.Count) return -1;
        int se = SurfEdges[seIndex];
        if (se == 0) return -1;
        forward = se > 0;
        return se > 0 ? se : -se;
    }

    public (int First, int Count) GetModelFaceRange(int modelIndex)
    {
        if (modelIndex < 0 || modelIndex >= Models.Count) return (0, 0);
        var m = Models[modelIndex];
        int first = System.Math.Clamp(m.FirstFace, 0, Faces.Count);
        int count = System.Math.Clamp(m.NumFaces, 0, Faces.Count - first);
        return (first, count);
    }

    public bool IsHdr => RawLumps[BspLumpIndex.FacesHdr].FileLength > 0;

    public string DetectGameProfile()
    {
        var classes = new HashSet<string>(Entities.Select(e => e.ClassName), StringComparer.OrdinalIgnoreCase);
        bool Has(params string[] names) => names.Any(classes.Contains);
        bool Contains(string fragment) => classes.Any(c => c.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        if (Contains("gmod_") || Contains("lvs_") || classes.Contains("info_player_start") && classes.Contains("gmod_entity_manager")) return "Garry's Mod (Sandbox)";
        if (Version == 21)
        {
            if (Has("prop_weighted_cube", "prop_portal", "prop_laser_catcher", "prop_indicator_panel", "info_coop_start", "info_player_coop", "prop_wall_projector", "prop_tractor_beam")) return "Portal 2";
            if (Has("info_survivor_position", "info_survivor_rescue", "infected", "weapon_melee_spawn", "info_zombie_spawn")) return "Left 4 Dead 2";
            if (Has("planted_c4", "hostage_entity", "func_bomb_target", "func_hostage_rescue", "info_player_terrorist")) return "Counter-Strike: Global Offensive";
            return "Source 2010+ (Portal 2 / CS:GO / L4D2)";
        }
        if (Has("info_player_teamspawn", "team_control_point", "team_round_timer", "item_teamflag", "tf_gamerules", "func_respawnroom")) return "Team Fortress 2";
        if (Has("info_player_terrorist", "info_player_counterterrorist", "func_buyzone", "func_bomb_target", "func_hostage_rescue", "hostage_entity")) return "Counter-Strike: Source";
        if (Has("dod_control_point", "dod_capture_area", "dod_teamspawn")) return "Day of Defeat: Source";
        if (Has("prop_portal", "prop_weighted_cube", "prop_button", "trigger_portal_cleanser", "info_player_start") && !Has("info_player_teamspawn") &&
            Entities.Any(e => e.ClassName.Equals("prop_portal", StringComparison.OrdinalIgnoreCase) || e.ClassName.Equals("prop_weighted_cube", StringComparison.OrdinalIgnoreCase))) return "Portal";
        return Version == 20 ? "Half-Life 2 / Source 2013 (HL2, Episodes, Garry's Mod, CS:S, TF2, Portal)" : "Half-Life 2 (Source 1 v19)";
    }

    public byte[] GetPakfileBytesForLayer() => PakfileBytes ?? Array.Empty<byte>();

    private static float F32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4))) : 0f;
    private static int I32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4)) : 0;
}
