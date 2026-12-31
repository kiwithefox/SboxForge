using System.Numerics;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Source1.Bsp;

/// <summary>Rebuilds terrain displacement grids (5x5, 9x9, 17x17) from LUMP_DISPINFO and LUMP_DISP_VERTS.</summary>
public static class DisplacementBuilder
{
    public sealed class DisplacementBuildResult
    {
        public HalfEdgeMesh? Mesh { get; init; }
        public string SourceMaterial { get; init; } = "";
        public string Error { get; init; } = "";
        public int Power { get; init; }
        public int GridSize { get; init; }
    }

    public static DisplacementBuildResult Build(BspFile bsp, int faceIndex, Func<string, string>? materialMapper = null, double worldScale = 1.0)
    {
        materialMapper ??= HalfEdgeMesh.NormalizeMaterialName;
        if (faceIndex < 0 || faceIndex >= bsp.Faces.Count) return new DisplacementBuildResult { Error = "Face index out of range." };
        var face = bsp.Faces[faceIndex];
        if (face.DispInfo < 0 || face.DispInfo >= bsp.DispInfos.Count) return new DisplacementBuildResult { Error = "Face has no displacement info." };
        var info = bsp.DispInfos[face.DispInfo];
        int power = System.Math.Clamp(info.Power, 2, 4);
        int size = (1 << power) + 1;

        // Source face loops are clockwise from the front. Keep that winding for displacement corner ordering.
        var cornerIndices = bsp.GetFaceVertexIndices(face, counterClockwise: false);
        if (cornerIndices.Count > 4)
        {
            // Remove collinear split points that can appear on displacement parent faces.
            var pts = cornerIndices.Select(i => bsp.Vertices[i]).ToList();
            var reduced = new List<int>();
            for (int i = 0; i < cornerIndices.Count; i++)
            {
                DVector3 prev = pts[(i + pts.Count - 1) % pts.Count];
                DVector3 cur = pts[i];
                DVector3 next = pts[(i + 1) % pts.Count];
                if (DVector3.Cross((cur - prev).Normalized(), (next - cur).Normalized()).Length > 1e-4) reduced.Add(cornerIndices[i]);
            }
            if (reduced.Count == 4) cornerIndices = reduced;
        }
        if (cornerIndices.Count != 4)
            return new DisplacementBuildResult { Error = $"Displacement face {faceIndex} has {cornerIndices.Count} corners; expected 4.", Power = power, GridSize = size };

        var corners = cornerIndices.Select(i => bsp.Vertices[i]).ToList();
        // Rotate corners so corner 0 is nearest to dispinfo.startPosition.
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            double d = (corners[i] - info.StartPosition).LengthSquared;
            if (d < bestDist) { bestDist = d; best = i; }
        }
        var c = new List<DVector3>(4);
        for (int i = 0; i < 4; i++) c.Add(corners[(best + i) % 4]);

        // u runs from corner 0 to corner 1, v runs from corner 0 to corner 3.
        DVector3 Bilinear(double u, double v)
        {
            DVector3 top = DVector3.Lerp(c[0], c[1], u);
            DVector3 bottom = DVector3.Lerp(c[3], c[2], u);
            return DVector3.Lerp(top, bottom, v);
        }
        // BSP face corner loops are clockwise, so a Newell normal points into the surface; flip it to the front side.
        var plane = DPlane.FromPolygon(c);
        DVector3 nFlat = plane.Normal * -1.0;
        if (!nFlat.IsFinite || nFlat.LengthSquared < 0.5) nFlat = DVector3.UnitZ;

        var ti = bsp.GetFaceTexInfo(face);
        int texW = 64, texH = 64;
        if (ti != null && ti.TexDataIndex >= 0 && ti.TexDataIndex < bsp.TexDatas.Count)
        {
            texW = System.Math.Max(1, bsp.TexDatas[ti.TexDataIndex].Width);
            texH = System.Math.Max(1, bsp.TexDatas[ti.TexDataIndex].Height);
        }
        string sourceMaterial = bsp.GetFaceMaterialName(face);
        if (string.IsNullOrEmpty(sourceMaterial)) sourceMaterial = "tools/toolsnodraw";
        string mappedMaterial = materialMapper(sourceMaterial);

        int vertStart = info.DispVertStart;
        if (vertStart < 0 || (long)vertStart + (long)size * size > bsp.DispVerts.Count)
            return new DisplacementBuildResult { Error = $"Displacement {face.DispInfo} references vertices outside LUMP_DISP_VERTS.", Power = power, GridSize = size };

        var positions = new DVector3[size, size];
        var uvs = new Vector2[size, size];
        var colors = new Vector4[size, size];
        // LUMP_DISP_VERTS stores the grid row-major: the row index walks from corner 0 toward corner 1 and the
        // column index walks from corner 0 toward corner 3 (the same order the Source SDK's CCoreDispInfo uses).
        // Neighbouring displacements only line up at shared edges with this order.
        for (int row = 0; row < size; row++) // corner 0 -> corner 1
        {
            double u = (double)row / (size - 1);
            for (int col = 0; col < size; col++) // corner 0 -> corner 3
            {
                double v = (double)col / (size - 1);
                DVector3 flat = Bilinear(u, v);
                var dv = bsp.DispVerts[vertStart + row * size + col];
                DVector3 disp = DVector3.From(dv.Vec);
                if (!disp.IsFinite) disp = DVector3.Zero;
                double dist = double.IsFinite(dv.Dist) ? dv.Dist : 0;
                positions[row, col] = flat + disp * dist;
                uvs[row, col] = ti != null && ti.TexDataIndex >= 0
                    ? bsp.ComputeUV(ti, texW, texH, flat)
                    : new Vector2((float)(DVector3.Dot(flat, DVector3.UnitX) / 64.0), (float)(-DVector3.Dot(flat, DVector3.UnitY) / 64.0));
                // Alpha is the Source blend weight between two terrain textures (0 on most surfaces), not opacity.
                // The RGB tint stays white so the terrain never turns dark or transparent.
                float alpha = (float)DMath.Clamp01(dv.Alpha / 255.0);
                colors[row, col] = new Vector4(1f, 1f, 1f, alpha);
            }
        }

        MeshCorner Corner(int row, int col) => new(positions[row, col], uvs[row, col], colors[row, col]);

        // Wind every triangle from the grid parity alone (never per triangle). A displacement can fold, and
        // reversing single folded triangles makes them share an edge with a neighbour in the same direction.
        // That leaves duplicate edges in the mesh and makes Hammer's mesh loader crash. The patch orientation
        // is chosen once from the first grid cell of the flat corner quad (a = c0, b = toward c3, cc = c2).
        DVector3 flatN = DVector3.Cross(c[3] - c[0], c[2] - c[0]);
        bool flipWinding = DVector3.Dot(flatN, nFlat) < 0;

        var polygons = new List<MeshPolygon>();
        for (int row = 0; row < size - 1; row++)
        {
            for (int col = 0; col < size - 1; col++)
            {
                // Alternating diagonal pattern. This matches the Source displacement tessellation parity
                // and keeps every 2x2 cell strictly split into two triangles.
                MeshCorner a = Corner(row, col), b = Corner(row, col + 1), cc = Corner(row + 1, col + 1), d = Corner(row + 1, col);
                List<MeshCorner> t1, t2;
                if (((row + col) & 1) == 0)
                {
                    t1 = new List<MeshCorner> { a, b, cc };
                    t2 = new List<MeshCorner> { a, cc, d };
                }
                else
                {
                    t1 = new List<MeshCorner> { a, b, d };
                    t2 = new List<MeshCorner> { b, cc, d };
                }
                if (flipWinding)
                {
                    t1.Reverse();
                    t2.Reverse();
                }
                polygons.Add(new MeshPolygon(t1, mappedMaterial, 1));
                polygons.Add(new MeshPolygon(t2, mappedMaterial, 1));
            }
        }
        if (System.Math.Abs(worldScale - 1.0) > 1e-12)
        {
            foreach (var poly in polygons)
            {
                var scaled = new List<MeshCorner>(poly.Corners.Count);
                foreach (var corner in poly.Corners)
                {
                    var c2 = corner;
                    c2.Position *= worldScale;
                    scaled.Add(c2);
                }
                poly.Corners = scaled;
            }
        }
        var mesh = HalfEdgeMesh.FromPolygons($"displacement_{face.DispInfo}", polygons, 1e-4);
        return new DisplacementBuildResult { Mesh = mesh, SourceMaterial = sourceMaterial, Power = power, GridSize = size };
    }
}
