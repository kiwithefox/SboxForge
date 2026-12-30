using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SboxForge.Core.Math;
using SboxForge.Source1.Bsp;

namespace SboxForge.Tests.Fixtures;

/// <summary>
/// Builds a synthetic Source 1 VBSP v20 map in memory:
/// 6-brush room (floor frustum, ceiling, 4 walls) + trigger brush entity model, power-2 displacement on the floor,
/// LZMA-compressed entity lump (worldspawn, light_environment, info_player_start, trigger_multiple, logic_relay, info_node,
/// custom_mod_entity, sky_camera), an sprp v10 static prop and a Pakfile ZIP with DXT1/uncompressed VTFs, a Patch VMT and a Sky VMT.
/// </summary>
public static class SyntheticBspBuilder
{
    public const int VbspIdent = 0x50534256;
    public const int Version = 20;

    public static string FixturesDir => Path.Combine(AppContext.BaseDirectory, "Fixtures");
    public static string EntityText => File.ReadAllText(Path.Combine(FixturesDir, "entities.txt"));
    public static byte[] CompressedEntityBlob => Convert.FromBase64String(File.ReadAllText(Path.Combine(FixturesDir, "entities.lzma.b64")).Trim());

    private sealed class FaceRec
    {
        public int Plane;
        public int FirstEdge;
        public int NumEdges;
        public int TexInfo;
        public int DispInfo = -1;
    }

    private sealed record SideDef(double Nx, double Ny, double Nz, double D, string Material, bool IsDisp = false);

    private static SideDef Side(double nx, double ny, double nz, double d, string material, bool isDisp = false)
    {
        double len = System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
        return new SideDef(nx / len, ny / len, nz / len, d / len, material, isDisp);
    }

    private static List<SideDef> BoxSides((double X, double Y, double Z) min, (double X, double Y, double Z) max, Func<int, int, string> materialForFace)
    {
        // Axis 0 = X, 1 = Y, 2 = Z. Sign -1 = min plane, +1 = max plane.
        var sides = new List<SideDef>
        {
            Side(-1, 0, 0, -min.X, materialForFace(0, -1)),
            Side(1, 0, 0, max.X, materialForFace(0, 1)),
            Side(0, -1, 0, -min.Y, materialForFace(1, -1)),
            Side(0, 1, 0, max.Y, materialForFace(1, 1)),
            Side(0, 0, -1, -min.Z, materialForFace(2, -1)),
            Side(0, 0, 1, max.Z, materialForFace(2, 1)),
        };
        return sides;
    }

    public static byte[] Build()
    {
        var planes = new List<(double Nx, double Ny, double Nz, double D, int Type)>();
        int AddPlane(double nx, double ny, double nz, double d)
        {
            double len = System.Math.Sqrt(nx * nx + ny * ny + nz * nz);
            nx /= len; ny /= len; nz /= len; d /= len;
            int type = System.Math.Abs(nx) > 0.9 ? 0 : (System.Math.Abs(ny) > 0.9 ? 1 : (System.Math.Abs(nz) > 0.9 ? 2 : 3));
            planes.Add((nx, ny, nz, d, type));
            return planes.Count - 1;
        }

        var texDatas = new List<(string Material, int W, int H)>
        {
            ("wall/wall", 64, 64), ("floor/floor", 64, 64), ("patch/wall_patch", 64, 64), ("tools/toolsnodraw", 64, 64),
        };
        var matIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < texDatas.Count; i++) matIndex[texDatas[i].Material] = i;

        var texInfos = new List<(int TexData, float[] S, float[] T)>();
        var texInfoCache = new Dictionary<string, int>();
        int GetTexInfo(string material, double nx, double ny, double nz)
        {
            int axis, sign;
            if (System.Math.Abs(nx) >= System.Math.Abs(ny) && System.Math.Abs(nx) >= System.Math.Abs(nz)) { axis = 0; sign = nx >= 0 ? 1 : -1; }
            else if (System.Math.Abs(ny) >= System.Math.Abs(nz)) { axis = 1; sign = ny >= 0 ? 1 : -1; }
            else { axis = 2; sign = nz >= 0 ? 1 : -1; }
            string key = material + "|" + axis + "|" + sign;
            if (texInfoCache.TryGetValue(key, out int cached)) return cached;
            float[] s, t;
            switch (axis)
            {
                case 0: s = sign > 0 ? new[] { 0f, -1f, 0f, 0f } : new[] { 0f, 1f, 0f, 0f }; t = new[] { 0f, 0f, -1f, 0f }; break;
                case 1: s = sign > 0 ? new[] { 1f, 0f, 0f, 0f } : new[] { -1f, 0f, 0f, 0f }; t = new[] { 0f, 0f, -1f, 0f }; break;
                default: s = new[] { 1f, 0f, 0f, 0f }; t = sign > 0 ? new[] { 0f, -1f, 0f, 0f } : new[] { 0f, 1f, 0f, 0f }; break;
            }
            texInfos.Add((matIndex[material], s, t));
            texInfoCache[key] = texInfos.Count - 1;
            return texInfos.Count - 1;
        }

        var vertices = new List<(double X, double Y, double Z)>();
        var vertexLookup = new Dictionary<(long, long, long), int>();
        int AddVertex((double X, double Y, double Z) p)
        {
            var key = ((long)System.Math.Round(p.X * 1000), (long)System.Math.Round(p.Y * 1000), (long)System.Math.Round(p.Z * 1000));
            if (vertexLookup.TryGetValue(key, out int idx)) return idx;
            vertices.Add(p);
            idx = vertices.Count - 1;
            vertexLookup[key] = idx;
            return idx;
        }
        var edges = new List<(int V0, int V1)> { (0, 0) };
        var surfEdges = new List<int>();
        var faces = new List<FaceRec>();
        int AddFace(int planeNum, int texInfo, List<(double X, double Y, double Z)> cornersCw, int dispInfo = -1)
        {
            var vids = cornersCw.Select(AddVertex).ToList();
            int firstEdge = surfEdges.Count;
            for (int i = 0; i < vids.Count; i++)
            {
                edges.Add((vids[i], vids[(i + 1) % vids.Count]));
                surfEdges.Add(edges.Count - 1);
            }
            faces.Add(new FaceRec { Plane = planeNum, FirstEdge = firstEdge, NumEdges = vids.Count, TexInfo = texInfo, DispInfo = dispInfo });
            return faces.Count - 1;
        }

        List<(double X, double Y, double Z)> SortSideCorners(List<(double X, double Y, double Z)> hull, SideDef s)
        {
            var pts = hull.Where(p => System.Math.Abs(p.X * s.Nx + p.Y * s.Ny + p.Z * s.Nz - s.D) < 0.05).ToList();
            if (pts.Count < 3) return pts;
            double cx = pts.Average(p => p.X), cy = pts.Average(p => p.Y), cz = pts.Average(p => p.Z);
            var n = new DVector3(s.Nx, s.Ny, s.Nz);
            var helper = System.Math.Abs(n.Z) < 0.9 ? DVector3.UnitZ : DVector3.UnitX;
            var u = DVector3.Cross(n, helper).Normalized();
            var v = DVector3.Cross(n, u).Normalized();
            pts.Sort((a, b) =>
            {
                var da = new DVector3(a.X - cx, a.Y - cy, a.Z - cz);
                var db = new DVector3(b.X - cx, b.Y - cy, b.Z - cz);
                return System.Math.Atan2(DVector3.Dot(da, v), DVector3.Dot(da, u)).CompareTo(System.Math.Atan2(DVector3.Dot(db, v), DVector3.Dot(db, u)));
            });
            pts.Reverse(); // counter-clockwise → clockwise for Source
            return pts;
        }

        List<(double X, double Y, double Z)> ComputeHull(List<SideDef> sides)
        {
            var hull = new List<(double X, double Y, double Z)>();
            int n = sides.Count;
            for (int i = 0; i < n - 2; i++)
            for (int j = i + 1; j < n - 1; j++)
            for (int k = j + 1; k < n; k++)
            {
                var a = new DPlane(new DVector3(sides[i].Nx, sides[i].Ny, sides[i].Nz), sides[i].D);
                var b = new DPlane(new DVector3(sides[j].Nx, sides[j].Ny, sides[j].Nz), sides[j].D);
                var c = new DPlane(new DVector3(sides[k].Nx, sides[k].Ny, sides[k].Nz), sides[k].D);
                if (!DPlane.Intersect3(a, b, c, out DVector3 p)) continue;
                bool inside = true;
                foreach (var s in sides)
                {
                    if (p.X * s.Nx + p.Y * s.Ny + p.Z * s.Nz - s.D > 0.02) { inside = false; break; }
                }
                if (!inside) continue;
                bool dup = hull.Any(q => (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y) + (q.Z - p.Z) * (q.Z - p.Z) < 0.0004);
                if (!dup) hull.Add((p.X, p.Y, p.Z));
            }
            return hull;
        }

        var brushes = new List<(int FirstSide, int NumSides, int Contents)>();
        var brushSides = new List<(int Plane, int TexInfo, int DispInfo)>();
        int AddBrush(List<SideDef> sideDefs, int contents, out List<int> faceIndices)
        {
            var hull = ComputeHull(sideDefs);
            if (hull.Count < 4) throw new InvalidOperationException("Synthetic brush hull is degenerate.");
            int firstSide = brushSides.Count;
            faceIndices = new List<int>();
            foreach (var s in sideDefs)
            {
                int planeNum = AddPlane(s.Nx, s.Ny, s.Nz, s.D);
                int ti = GetTexInfo(s.Material, s.Nx, s.Ny, s.Nz);
                brushSides.Add((planeNum, ti, s.IsDisp ? 0 : -1));
                var corners = SortSideCorners(hull, s);
                if (corners.Count >= 3) faceIndices.Add(AddFace(planeNum, ti, corners, s.IsDisp ? 0 : -1));
            }
            brushes.Add((firstSide, sideDefs.Count, contents));
            return brushes.Count - 1;
        }

        const int Solid = BspContents.Solid;
        // Brush 0: floor frustum. Top face is the 512x512 displacement surface at z=0; bottom at z=-16 spans +-272.
        var floorSides = new List<SideDef>
        {
            Side(0, 0, 1, 0, "floor/floor", isDisp: true),
            Side(0, 0, -1, 16, "wall/wall"),
            Side(1, 0, 1, 256, "wall/wall"),
            Side(-1, 0, 1, 256, "wall/wall"),
            Side(0, 1, 1, 256, "wall/wall"),
            Side(0, -1, 1, 256, "wall/wall"),
        };
        AddBrush(floorSides, Solid, out var floorFaces);
        // Brush 1: ceiling.
        AddBrush(BoxSides((-272, -272, 256), (272, 272, 272), (_, _) => "wall/wall"), Solid, out _);
        // Brush 2: west wall. Brush 3: east wall. Brush 4: south wall. Brush 5: north wall (interior face uses a Patch material).
        AddBrush(BoxSides((-272, -272, 0), (-256, 272, 256), (_, _) => "wall/wall"), Solid, out _);
        AddBrush(BoxSides((256, -272, 0), (272, 272, 256), (_, _) => "wall/wall"), Solid, out _);
        AddBrush(BoxSides((-256, -272, 0), (256, -256, 256), (_, _) => "wall/wall"), Solid, out _);
        AddBrush(BoxSides((-256, 256, 0), (256, 272, 256), (axis, sign) => axis == 1 && sign < 0 ? "patch/wall_patch" : "wall/wall"), Solid, out _);
        int worldBrushCount = brushes.Count; // 6
        int worldFaceCount = faces.Count;    // 36
        // Brush 6: trigger brush entity model (model *1), located at origin (96, 0, 0).
        AddBrush(BoxSides((64, -32, 0), (128, 32, 64), (_, _) => "tools/toolsnodraw"), Solid, out _);
        int triggerBrushIndex = brushes.Count - 1;
        int triggerFaceStart = worldFaceCount;
        int triggerFaceCount = faces.Count - worldFaceCount;

        // Displacement (power 2 → 5x5 grid, 32 triangles). LUMP_DISP_VERTS is row-major: the row index walks from
        // corner 0 toward corner 1, the column index walks from corner 0 toward corner 3. The floor's raw corners
        // are c0=(-256,-256,0), c1=(-256,256,0) (+Y), c2=(256,256,0), c3=(256,-256,0) (+X), so row → +Y and
        // col → +X. The height is asymmetric along u (row) and the blend alpha varies, so a transposed grid or a
        // colour mix-up is visible in the built mesh. Grid vertex (row 1, col 3) sits at (128, -128) with height
        // 6.5625 and blend alpha 0.35; Source1Tests checks that exact vertex.
        var dispVerts = new List<(float X, float Y, float Z, float Dist, float Alpha)>();
        const int gridSize = 5;
        for (int row = 0; row < gridSize; row++) // u → corner 0 → corner 1 (+Y)
        for (int col = 0; col < gridSize; col++) // v → corner 0 → corner 3 (+X)
        {
            double u = row / (double)(gridSize - 1), v = col / (double)(gridSize - 1);
            float x = (float)(-256 + 512 * v);
            float y = (float)(-256 + 512 * u);
            float dist = (float)(14.0 * System.Math.Sin(System.Math.PI * u) * System.Math.Sin(System.Math.PI * v) * (1.0 + 0.25 * (u - 0.5)));
            float alpha = (float)(255.0 * (0.2 + 0.6 * u));
            dispVerts.Add((0f, 0f, 1f, dist, alpha));
        }

        // ------------------------------------------------------------------ serialize lumps
        var lumps = new Dictionary<int, (byte[] Data, int Version)>();

        // Entities (LZMA compressed blob).
        byte[] entityBlob = CompressedEntityBlob;
        lumps[BspLumpIndex.Entities] = (entityBlob, 0);

        // Planes.
        byte[] planeData = new byte[planes.Count * 20];
        for (int i = 0; i < planes.Count; i++)
        {
            int o = i * 20;
            Wf(planeData, o, (float)planes[i].Nx); Wf(planeData, o + 4, (float)planes[i].Ny); Wf(planeData, o + 8, (float)planes[i].Nz);
            Wf(planeData, o + 12, (float)planes[i].D); W32(planeData, o + 16, planes[i].Type);
        }
        lumps[BspLumpIndex.Planes] = (planeData, 0);

        // TexData + strings.
        var stringData = new List<byte>();
        var stringTable = new List<int>();
        foreach (var td in texDatas)
        {
            stringTable.Add(stringData.Count);
            stringData.AddRange(Encoding.ASCII.GetBytes(td.Material));
            stringData.Add(0);
        }
        byte[] texDataBytes = new byte[texDatas.Count * 32];
        for (int i = 0; i < texDatas.Count; i++)
        {
            int o = i * 32;
            Wf(texDataBytes, o, 0.5f); Wf(texDataBytes, o + 4, 0.5f); Wf(texDataBytes, o + 8, 0.5f);
            W32(texDataBytes, o + 12, i);
            W32(texDataBytes, o + 16, texDatas[i].W); W32(texDataBytes, o + 20, texDatas[i].H);
            W32(texDataBytes, o + 24, texDatas[i].W); W32(texDataBytes, o + 28, texDatas[i].H);
        }
        lumps[BspLumpIndex.TexData] = (texDataBytes, 0);
        lumps[BspLumpIndex.TexDataStringData] = (stringData.ToArray(), 0);
        byte[] tableBytes = new byte[stringTable.Count * 4];
        for (int i = 0; i < stringTable.Count; i++) W32(tableBytes, i * 4, stringTable[i]);
        lumps[BspLumpIndex.TexDataStringTable] = (tableBytes, 0);

        // Vertices / edges / surfedges.
        byte[] vertexBytes = new byte[vertices.Count * 12];
        for (int i = 0; i < vertices.Count; i++)
        {
            Wf(vertexBytes, i * 12, (float)vertices[i].X); Wf(vertexBytes, i * 12 + 4, (float)vertices[i].Y); Wf(vertexBytes, i * 12 + 8, (float)vertices[i].Z);
        }
        lumps[BspLumpIndex.Vertexes] = (vertexBytes, 0);
        byte[] edgeBytes = new byte[edges.Count * 4];
        for (int i = 0; i < edges.Count; i++) { W16(edgeBytes, i * 4, (ushort)edges[i].V0); W16(edgeBytes, i * 4 + 2, (ushort)edges[i].V1); }
        lumps[BspLumpIndex.Edges] = (edgeBytes, 0);
        byte[] surfEdgeBytes = new byte[surfEdges.Count * 4];
        for (int i = 0; i < surfEdges.Count; i++) W32(surfEdgeBytes, i * 4, surfEdges[i]);
        lumps[BspLumpIndex.SurfEdges] = (surfEdgeBytes, 0);

        // TexInfo.
        byte[] texInfoBytes = new byte[texInfos.Count * 72];
        for (int i = 0; i < texInfos.Count; i++)
        {
            int o = i * 72;
            for (int k = 0; k < 4; k++) { Wf(texInfoBytes, o + k * 4, texInfos[i].S[k]); Wf(texInfoBytes, o + 16 + k * 4, texInfos[i].T[k]); }
            W32(texInfoBytes, o + 68, texInfos[i].TexData);
        }
        lumps[BspLumpIndex.TexInfo] = (texInfoBytes, 0);

        // Faces.
        byte[] faceBytes = new byte[faces.Count * 56];
        for (int i = 0; i < faces.Count; i++)
        {
            int o = i * 56;
            var f = faces[i];
            W16(faceBytes, o, (ushort)f.Plane);
            faceBytes[o + 2] = 0; // side: plane used as-is
            faceBytes[o + 3] = 0;
            W32(faceBytes, o + 4, f.FirstEdge);
            W16(faceBytes, o + 8, (ushort)f.NumEdges);
            W16(faceBytes, o + 10, (ushort)f.TexInfo);
            W16(faceBytes, o + 12, unchecked((ushort)(short)f.DispInfo));
            W16(faceBytes, o + 14, 0);
            W32(faceBytes, o + 20, unchecked((int)0xFFFFFFFF)); // lightofs
            W32(faceBytes, o + 44, i); // origface
        }
        lumps[BspLumpIndex.Faces] = (faceBytes, 0);

        // Models.
        byte[] modelBytes = new byte[2 * 48];
        void WriteModel(int index, (float X, float Y, float Z) mins, (float X, float Y, float Z) maxs, int headNode, int firstFace, int numFaces)
        {
            int o = index * 48;
            Wf(modelBytes, o, mins.X); Wf(modelBytes, o + 4, mins.Y); Wf(modelBytes, o + 8, mins.Z);
            Wf(modelBytes, o + 12, maxs.X); Wf(modelBytes, o + 16, maxs.Y); Wf(modelBytes, o + 20, maxs.Z);
            W32(modelBytes, o + 36, headNode); W32(modelBytes, o + 40, firstFace); W32(modelBytes, o + 44, numFaces);
        }
        WriteModel(0, (-272, -272, -16), (272, 272, 272), 0, 0, worldFaceCount);
        WriteModel(1, (64, -32, 0), (128, 32, 64), -3, triggerFaceStart, triggerFaceCount);
        lumps[BspLumpIndex.Models] = (modelBytes, 0);

        // Nodes (1 node, 32 bytes) and leafs (3 leafs, 32 bytes each).
        byte[] nodeBytes = new byte[32];
        W32(nodeBytes, 0, 0);      // planenum
        W32(nodeBytes, 4, -1);     // child 0 → leaf 0
        W32(nodeBytes, 8, -2);     // child 1 → leaf 1
        short[] nodeMins = { -272, -272, -16 }, nodeMaxs = { 272, 272, 272 };
        for (int k = 0; k < 3; k++) { W16(nodeBytes, 12 + k * 2, unchecked((ushort)nodeMins[k])); W16(nodeBytes, 18 + k * 2, unchecked((ushort)nodeMaxs[k])); }
        W16(nodeBytes, 24, 0); W16(nodeBytes, 26, (ushort)worldFaceCount); W16(nodeBytes, 28, 0);
        lumps[BspLumpIndex.Nodes] = (nodeBytes, 0);

        byte[] leafBytes = new byte[3 * 32];
        void WriteLeaf(int index, int contents, int cluster, short[] mins, short[] maxs, int firstLeafBrush, int numLeafBrushes, int firstLeafFace, int numLeafFaces)
        {
            int o = index * 32;
            W32(leafBytes, o, contents);
            W16(leafBytes, o + 4, unchecked((ushort)(short)cluster));
            W16(leafBytes, o + 6, 0);
            for (int k = 0; k < 3; k++) { W16(leafBytes, o + 8 + k * 2, unchecked((ushort)mins[k])); W16(leafBytes, o + 14 + k * 2, unchecked((ushort)maxs[k])); }
            W16(leafBytes, o + 20, (ushort)firstLeafFace); W16(leafBytes, o + 22, (ushort)numLeafFaces);
            W16(leafBytes, o + 24, (ushort)firstLeafBrush); W16(leafBytes, o + 26, (ushort)numLeafBrushes);
            W16(leafBytes, o + 28, unchecked((ushort)(short)-1));
        }
        short[] zeroMin = { 0, 0, 0 }, zeroMax = { 0, 0, 0 };
        short[] roomMin = { -272, -272, -16 }, roomMax = { 272, 272, 272 };
        short[] trigMin = { 64, -32, 0 }, trigMax = { 128, 32, 64 };
        WriteLeaf(0, Solid, 0, zeroMin, zeroMax, 0, 0, 0, 0);
        WriteLeaf(1, 0, 0, roomMin, roomMax, 0, worldBrushCount, 0, 0);
        WriteLeaf(2, 0, 1, trigMin, trigMax, worldBrushCount, 1, triggerFaceStart, triggerFaceCount);
        lumps[BspLumpIndex.Leafs] = (leafBytes, 0);

        byte[] leafBrushBytes = new byte[(worldBrushCount + 1) * 2];
        for (int i = 0; i < worldBrushCount; i++) W16(leafBrushBytes, i * 2, (ushort)i);
        W16(leafBrushBytes, worldBrushCount * 2, (ushort)triggerBrushIndex);
        lumps[BspLumpIndex.LeafBrushes] = (leafBrushBytes, 0);

        // Brushes / brush sides.
        byte[] brushBytes = new byte[brushes.Count * 12];
        for (int i = 0; i < brushes.Count; i++) { W32(brushBytes, i * 12, brushes[i].FirstSide); W32(brushBytes, i * 12 + 4, brushes[i].NumSides); W32(brushBytes, i * 12 + 8, brushes[i].Contents); }
        lumps[BspLumpIndex.Brushes] = (brushBytes, 0);
        byte[] sideBytes = new byte[brushSides.Count * 8];
        for (int i = 0; i < brushSides.Count; i++)
        {
            W16(sideBytes, i * 8, (ushort)brushSides[i].Plane);
            W16(sideBytes, i * 8 + 2, unchecked((ushort)(short)brushSides[i].TexInfo));
            W16(sideBytes, i * 8 + 4, unchecked((ushort)(short)brushSides[i].DispInfo));
            sideBytes[i * 8 + 6] = 0; sideBytes[i * 8 + 7] = 0;
        }
        lumps[BspLumpIndex.BrushSides] = (sideBytes, 0);

        // DispInfo (176 bytes) + DispVerts.
        byte[] dispInfoBytes = new byte[176];
        Wf(dispInfoBytes, 0, -256f); Wf(dispInfoBytes, 4, -256f); Wf(dispInfoBytes, 8, 0f);
        W32(dispInfoBytes, 12, 0);   // dispVertStart
        W32(dispInfoBytes, 16, 0);   // dispTriStart
        W32(dispInfoBytes, 20, 2);   // power
        W32(dispInfoBytes, 24, 0);   // minTess
        Wf(dispInfoBytes, 28, 0f);   // smoothingAngle
        W32(dispInfoBytes, 32, Solid);
        W16(dispInfoBytes, 36, (ushort)floorFaces[0]); // mapFace
        lumps[BspLumpIndex.DispInfo] = (dispInfoBytes, 0);
        byte[] dispVertBytes = new byte[dispVerts.Count * 20];
        for (int i = 0; i < dispVerts.Count; i++)
        {
            int o = i * 20;
            Wf(dispVertBytes, o, dispVerts[i].X); Wf(dispVertBytes, o + 4, dispVerts[i].Y); Wf(dispVertBytes, o + 8, dispVerts[i].Z);
            Wf(dispVertBytes, o + 12, dispVerts[i].Dist); Wf(dispVertBytes, o + 16, dispVerts[i].Alpha);
        }
        lumps[BspLumpIndex.DispVerts] = (dispVertBytes, 0);

        // Game lump: sprp v10 with one static prop.
        byte[] sprp = BuildSprpV10("models/props_c17/oildrum001.mdl", 0f, 30f);
        int gameHeader = 20;
        byte[] gameLump = new byte[gameHeader + sprp.Length];
        W32(gameLump, 0, 1);
        W32(gameLump, 4, StaticPropParser.SprpFourCC);
        W16(gameLump, 8, 0);
        W16(gameLump, 10, 10);
        W32(gameLump, 12, 0); // patched to absolute file offset during assembly
        W32(gameLump, 16, sprp.Length);
        Buffer.BlockCopy(sprp, 0, gameLump, gameHeader, sprp.Length);
        lumps[BspLumpIndex.GameLump] = (gameLump, 0);

        // Pakfile ZIP.
        lumps[BspLumpIndex.Pakfile] = (BuildPakfile(), 0);

        // ------------------------------------------------------------------ assemble file
        byte[] file = new byte[1036];
        W32(file, 0, VbspIdent);
        W32(file, 4, Version);
        int writePos = 1036;
        int[] offsets = new int[BspLumpIndex.LumpCount];
        foreach (var kv in lumps.OrderBy(k => k.Key))
        {
            int idx = kv.Key;
            if (idx < 0 || idx >= BspLumpIndex.LumpCount) continue;
            writePos = (writePos + 3) & ~3;
            byte[] data = kv.Value.Data;
            Array.Resize(ref file, writePos + data.Length);
            Buffer.BlockCopy(data, 0, file, writePos, data.Length);
            offsets[idx] = writePos;
            int h = 8 + idx * 16;
            W32(file, h, writePos);
            W32(file, h + 4, data.Length);
            W32(file, h + 8, kv.Value.Version);
            W32(file, h + 12, 0);
            writePos += data.Length;
        }
        W32(file, 1032, 1); // map revision
        // Patch the sprp game lump entry to the absolute offset of its payload.
        int gameStart = offsets[BspLumpIndex.GameLump];
        W32(file, gameStart + 12, gameStart + gameHeader);
        return file;
    }

    private static byte[] BuildSprpV10(string modelName, float originX, float yaw)
    {
        byte[] data = new byte[4 + 128 + 4 + 2 + 4 + 72];
        int p = 0;
        W32(data, p, 1); p += 4;
        byte[] nameBytes = Encoding.ASCII.GetBytes(modelName);
        Buffer.BlockCopy(nameBytes, 0, data, p, System.Math.Min(nameBytes.Length, 127)); p += 128;
        W32(data, p, 1); p += 4; // numLeaves
        W16(data, p, 0); p += 2; // leaf 0
        W32(data, p, 1); p += 4; // propCount
        int b = p;
        Wf(data, b, originX); Wf(data, b + 4, 0f); Wf(data, b + 8, 0f);
        Wf(data, b + 12, 0f); Wf(data, b + 16, yaw); Wf(data, b + 20, 0f);
        W16(data, b + 24, 0); // propType = model name index
        W16(data, b + 26, 0); // firstLeaf
        W16(data, b + 28, 1); // leafCount
        data[b + 30] = 6;     // solid BSP
        data[b + 31] = 0;
        W32(data, b + 32, 0); // skin
        Wf(data, b + 56, 1f); // forcedFadeScale
        return data;
    }

    // ---------------------------------------------------------------------------------------------
    // Pakfile with VTFs and VMTs
    // ---------------------------------------------------------------------------------------------

    public static byte[] BuildPakfile()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var s = entry.Open();
                s.Write(data, 0, data.Length);
            }
            void AddText(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

            AddText("materials/wall/wall.vmt", "LightmappedGeneric\n{\n\t\"$basetexture\" \"wall/wall\"\n\t\"$bumpmap\" \"wall/wall_normal\"\n\t\"$surfaceprop\" \"brick\"\n\t\"$envmap\" \"env_cubemap\"\n}\n");
            AddText("materials/floor/floor.vmt", "LightmappedGeneric\n{\n\t\"$basetexture\" \"floor/floor\"\n\t\"$translucent\" \"1\"\n\t\"$color\" \"[0.9 0.85 0.8]\"\n}\n");
            AddText("materials/patch/wall_patch.vmt", "Patch\n{\n\tinclude \"materials/wall/wall.vmt\"\n\tinsert\n\t{\n\t\t\"$color\" \"[1 0.5 0.2]\"\n\t}\n\treplace\n\t{\n\t\t\"$surfaceprop\" \"tile\"\n\t}\n}\n");
            AddText("materials/skybox/sky_test.vmt", "Sky\n{\n\t\"$basetexture\" \"skybox/sky_test\"\n\t\"$hdrbasetexture\" \"skybox/sky_test\"\n\t\"$sunangle\" \"45\"\n}\n");
            AddText("materials/wall/wall.vmt", "LightmappedGeneric\n{\n\t\"$basetexture\" \"wall/wall\"\n\t\"$bumpmap\" \"wall/wall_normal\"\n\t\"$surfaceprop\" \"brick\"\n\t\"$envmap\" \"env_cubemap\"\n}\n");

            Add("materials/wall/wall.vtf", CreateDxt1Vtf(32, 32, 150, 90, 70));
            // Flat tangent-space normal (128,128,255): stored as BGR bytes [255,128,128] in the VTF.
            Add("materials/wall/wall_normal.vtf", CreateBgr888Vtf(8, 8, (_, _) => ((byte)128, (byte)128, (byte)255)));
            Add("materials/floor/floor.vtf", CreateRgba8888Vtf(16, 16, (x, y) =>
            {
                double dx = (x + 0.5 - 8) / 8.0, dy = (y + 0.5 - 8) / 8.0;
                double falloff = System.Math.Clamp(1.0 - System.Math.Sqrt(dx * dx + dy * dy), 0, 1);
                byte a = (byte)(120 + 135 * falloff);
                return ((byte)140, (byte)120, (byte)100, a);
            }));
            foreach (var (suffix, color) in new (string, (byte R, byte G, byte B))[]
                     {
                         ("up", (80, 120, 200)), ("dn", (60, 50, 45)), ("lf", (120, 150, 210)),
                         ("rt", (140, 170, 220)), ("ft", (110, 140, 205)), ("bk", (100, 130, 195)),
                     })
            {
                var c = color;
                Add($"materials/skybox/sky_test{suffix}.vtf", CreateRgba8888Vtf(8, 8, (_, _) => (c.R, c.G, c.B, (byte)255)));
            }
        }
        return ms.ToArray();
    }

    public static byte[] CreateVtf(int width, int height, int format, byte[] imageData)
    {
        const int headerSize = 80;
        byte[] data = new byte[headerSize + imageData.Length];
        data[0] = (byte)'V'; data[1] = (byte)'T'; data[2] = (byte)'F'; data[3] = 0;
        W32(data, 4, 7);       // major
        W32(data, 8, 2);       // minor
        W32(data, 12, headerSize);
        W16(data, 16, (ushort)width);
        W16(data, 18, (ushort)height);
        W32(data, 20, 0);      // flags
        W16(data, 24, 1);      // frame count
        W16(data, 26, 0);      // first frame
        Wf(data, 32, 0.5f); Wf(data, 36, 0.5f); Wf(data, 40, 0.5f);
        Wf(data, 48, 1f);      // bump scale
        W32(data, 52, format);
        data[56] = 1;          // mip count (single mip)
        W32(data, 57, unchecked((int)0xFFFFFFFF)); // low res format = none
        data[61] = 0; data[62] = 0;
        W16(data, 63, 1);      // depth
        Buffer.BlockCopy(imageData, 0, data, headerSize, imageData.Length);
        return data;
    }

    public static byte[] CreateDxt1Vtf(int width, int height, byte r, byte g, byte b)
    {
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        byte[] blocks = new byte[bw * bh * 8];
        ushort c0 = (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
        // c0 > c1 (0) selects the opaque 4-color palette, so every pixel with index 0 decodes to color0 with alpha 255.
        for (int i = 0; i < bw * bh; i++)
        {
            int o = i * 8;
            W16(blocks, o, c0);
            W16(blocks, o + 2, 0);
        }
        return CreateVtf(width, height, 13, blocks);
    }

    public static byte[] CreateBgr888Vtf(int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        byte[] data = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var c = pixel(x, y);
            int o = (y * width + x) * 3;
            data[o] = c.B; data[o + 1] = c.G; data[o + 2] = c.R;
        }
        return CreateVtf(width, height, 3, data);
    }

    public static byte[] CreateRgba8888Vtf(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        byte[] data = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var c = pixel(x, y);
            int o = (y * width + x) * 4;
            data[o] = c.R; data[o + 1] = c.G; data[o + 2] = c.B; data[o + 3] = c.A;
        }
        return CreateVtf(width, height, 0, data);
    }

    public static byte[] CreateUv88Vtf(int width, int height, Func<int, int, (byte U, byte V)> pixel)
    {
        byte[] data = new byte[width * height * 2];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var c = pixel(x, y);
            int o = (y * width + x) * 2;
            data[o] = c.U; data[o + 1] = c.V;
        }
        return CreateVtf(width, height, 22, data);
    }

    private static void W16(byte[] d, int o, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(d.AsSpan(o, 2), v);
    private static void W32(byte[] d, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(o, 4), v);
    private static void Wf(byte[] d, int o, float v) => W32(d, o, BitConverter.SingleToInt32Bits(v));
}
