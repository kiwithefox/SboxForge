using System.Buffers.Binary;
using System.Numerics;

namespace SboxForge.Source1.Models;

public sealed class CollisionSolid
{
    public List<Vector3> Vertices { get; set; } = new();
    public List<(int A, int B, int C)> Triangles { get; set; } = new();
}

/// <summary>Parses VPHY/IVPS compact surface convex collision models from Source .phy files.</summary>
public static class PhyParser
{
    public const float MetersToInches = 1f / 0.0254f; // 39.3700787

    public static List<CollisionSolid> Parse(byte[] data, List<string>? warnings = null)
    {
        var result = new List<CollisionSolid>();
        if (data.Length < 16) { warnings?.Add(".phy file is too short."); return result; }
        int headerSize = I32(data, 0);
        uint ident = U32(data, 4);
        int solidCount = I32(data, 8);
        // ident is 'VPHY' (0x59485056) in valid files; checksum sits at offset 12.
        if (solidCount < 0 || solidCount > 4096 || headerSize < 16 || headerSize > data.Length)
        {
            warnings?.Add("Invalid .phy header.");
            return result;
        }
        var starts = new List<int>();
        if (headerSize >= 16 + solidCount * 4)
        {
            for (int i = 0; i < solidCount; i++)
            {
                int off = I32(data, 16 + i * 4);
                if (off > 0 && off < data.Length) starts.Add(off);
            }
        }
        if (starts.Count != solidCount)
        {
            starts.Clear();
            int ofs = headerSize;
            for (int i = 0; i < solidCount && ofs + 4 <= data.Length; i++)
            {
                starts.Add(ofs);
                int solidSize = I32(data, ofs);
                int step = 4 + solidSize;
                if (step < 16) step = 16;
                ofs += step;
            }
        }
        for (int i = 0; i < starts.Count; i++)
        {
            try
            {
                int solidStart = starts[i];
                int solidEnd = data.Length;
                int solidSize = I32(data, solidStart);
                if (solidSize > 0 && solidStart + 4 + solidSize <= data.Length) solidEnd = solidStart + 4 + solidSize;
                int nextStart = i + 1 < starts.Count ? starts[i + 1] : data.Length;
                if (nextStart > solidStart && nextStart < solidEnd) solidEnd = nextStart;
                var solid = ParseSolid(data, solidStart, solidEnd, warnings);
                if (solid != null && solid.Triangles.Count > 0) result.Add(solid);
            }
            catch (Exception ex)
            {
                warnings?.Add($"PHY solid {i} parse failed: {ex.Message}");
            }
        }
        return result;
    }

    private static CollisionSolid? ParseSolid(byte[] d, int solidStart, int solidEnd, List<string>? warnings)
    {
        if (solidStart + 48 > solidEnd) return null;
        int cmStart;
        uint ident = U32(d, solidStart + 4);
        if (ident == 0x59485056) // "VPHY"
        {
            cmStart = solidStart + 32;
        }
        else
        {
            // Legacy solid: locate the compact surface via its IVPS marker at offset 44.
            int searchEnd = System.Math.Min(solidEnd - 4, solidStart + 64);
            int ivps = -1;
            for (int p = solidStart + 4; p <= searchEnd; p++)
            {
                if (d[p] == (byte)'I' && d[p + 1] == (byte)'V' && d[p + 2] == (byte)'P' && d[p + 3] == (byte)'S') { ivps = p; break; }
            }
            if (ivps < 44) return null;
            cmStart = ivps - 44;
        }
        if (cmStart + 48 > solidEnd) return null;
        if (U32(d, cmStart + 44) != 0x53505649) // "IVPS"
        {
            // Some files carry zero instead of IVPS; tree offset is still valid if in bounds.
        }
        int offsetTree = I32(d, cmStart + 32);
        int treeStart = cmStart + offsetTree;
        var ledges = new List<Ledge>();
        if (treeStart > cmStart && treeStart + 28 <= solidEnd)
        {
            var visited = new HashSet<int>();
            ParseTreeNode(d, treeStart, cmStart, solidEnd, visited, ledges, 0);
        }
        if (ledges.Count == 0)
        {
            // Triangle soup fallback: scan for valid compact ledges inside the solid.
            ScanForLedges(d, cmStart + 48, solidEnd, ledges);
        }
        var solid = new CollisionSolid();
        var vertexMap = new Dictionary<(int leaf, int index), int>();
        foreach (var ledge in ledges)
        {
            foreach (var tri in ledge.Triangles)
            {
                int[] outIds = new int[3];
                bool valid = true;
                for (int k = 0; k < 3; k++)
                {
                    int vi = k == 0 ? tri.V0 : (k == 1 ? tri.V1 : tri.V2);
                    if (!vertexMap.TryGetValue((ledge.Start, vi), out int outIndex))
                    {
                        int baseOff = ledge.VertexDataStart + vi * 16;
                        if (baseOff + 12 > d.Length) { valid = false; break; }
                        float ix = F32(d, baseOff), iy = F32(d, baseOff + 4), iz = F32(d, baseOff + 8);
                        if (!float.IsFinite(ix) || !float.IsFinite(iy) || !float.IsFinite(iz)) { valid = false; break; }
                        Vector3 hl = new(ix * MetersToInches, iz * MetersToInches, -iy * MetersToInches);
                        outIndex = solid.Vertices.Count;
                        solid.Vertices.Add(hl);
                        vertexMap[(ledge.Start, vi)] = outIndex;
                    }
                    outIds[k] = outIndex;
                }
                if (!valid) continue;
                if (outIds[0] == outIds[1] || outIds[1] == outIds[2] || outIds[0] == outIds[2]) continue;
                solid.Triangles.Add((outIds[0], outIds[1], outIds[2]));
            }
        }
        if (solid.Triangles.Count == 0) return null;
        OrientOutward(solid);
        return solid;
    }

    private static void OrientOutward(CollisionSolid solid)
    {
        if (solid.Vertices.Count == 0) return;
        Vector3 center = Vector3.Zero;
        foreach (var v in solid.Vertices) center += v;
        center /= solid.Vertices.Count;
        for (int i = 0; i < solid.Triangles.Count; i++)
        {
            var t = solid.Triangles[i];
            Vector3 a = solid.Vertices[t.A], b = solid.Vertices[t.B], c = solid.Vertices[t.C];
            Vector3 n = Vector3.Cross(b - a, c - a);
            Vector3 outward = (a + b + c) / 3f - center;
            if (Vector3.Dot(n, outward) < 0) solid.Triangles[i] = (t.A, t.C, t.B);
        }
    }

    private sealed class Ledge
    {
        public int Start;
        public int VertexDataStart;
        public List<(int V0, int V1, int V2)> Triangles = new();
    }

    private static void ParseTreeNode(byte[] d, int nodeStart, int cmStart, int solidEnd, HashSet<int> visited, List<Ledge> ledges, int depth)
    {
        if (depth > 64 || nodeStart < cmStart || nodeStart + 28 > solidEnd) return;
        if (U32(d, nodeStart) == 0 && U32(d, nodeStart + 4) == 0) return;
        if (!visited.Add(nodeStart)) return;
        int rightOffset = I32(d, nodeStart);
        int convexOffset = I32(d, nodeStart + 4);
        if (convexOffset != 0)
        {
            int leafStart = nodeStart + convexOffset;
            var ledge = TryParseLedge(d, leafStart, cmStart, solidEnd);
            if (ledge != null) ledges.Add(ledge);
        }
        if (rightOffset == 0) return;
        // Left child is immediately after this 28 byte node; right child is at rightOffset.
        ParseTreeNode(d, nodeStart + 28, cmStart, solidEnd, visited, ledges, depth + 1);
        ParseTreeNode(d, nodeStart + rightOffset, cmStart, solidEnd, visited, ledges, depth + 1);
    }

    private static Ledge? TryParseLedge(byte[] d, int leafStart, int cmStart, int solidEnd)
    {
        if (leafStart < cmStart || leafStart + 16 > solidEnd) return null;
        int vertexOffset = I32(d, leafStart);
        int triangleCount = (ushort)BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(leafStart + 12, 2));
        if (vertexOffset <= 0 || triangleCount <= 0 || triangleCount > 512) return null;
        int vertexDataStart = leafStart + vertexOffset;
        if (vertexDataStart <= leafStart || vertexDataStart + 16 > solidEnd) return null;
        long triBytes = (long)triangleCount * 16;
        if (leafStart + 16 + triBytes > solidEnd) return null;
        var ledge = new Ledge { Start = leafStart, VertexDataStart = vertexDataStart };
        int maxIndex = -1;
        for (int i = 0; i < triangleCount; i++)
        {
            int o = leafStart + 16 + i * 16;
            int v0 = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 4, 2));
            int v1 = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 8, 2));
            int v2 = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(o + 12, 2));
            if (v0 > 255 || v1 > 255 || v2 > 255) return null;
            maxIndex = System.Math.Max(maxIndex, System.Math.Max(v0, System.Math.Max(v1, v2)));
            ledge.Triangles.Add((v0, v1, v2));
        }
        if (maxIndex < 0 || vertexDataStart + (maxIndex + 1) * 16 > solidEnd) return null;
        return ledge;
    }

    private static void ScanForLedges(byte[] d, int start, int end, List<Ledge> ledges)
    {
        int from = (start + 15) & ~15;
        for (int p = from; p + 32 < end; p += 16)
        {
            var ledge = TryParseLedge(d, p, start, end);
            if (ledge != null && ledge.Triangles.Count >= 4) ledges.Add(ledge);
        }
    }

    private static int I32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4)) : 0;
    private static uint U32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4)) : 0;
    private static float F32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4))) : 0f;
}
