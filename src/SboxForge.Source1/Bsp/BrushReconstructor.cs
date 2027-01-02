using System.Numerics;
using System.Runtime.CompilerServices;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Source1.Bsp;

/// <summary>Outcome category of a brush reconstruction attempt.</summary>
public enum BrushBuildStatus
{
    /// <summary>The brush was rebuilt as a mesh.</summary>
    Ok,
    /// <summary>The plane set is degenerate, open or empty and cannot form a solid.</summary>
    Invalid,
    /// <summary>Every face of the brush is nodraw (or belongs to a displacement), so stripping nodraw leaves nothing to build.</summary>
    AllNoDraw,
}

/// <summary>Reconstructs editable convex brush solids from BSP plane equations using double precision.</summary>
public static class BrushReconstructor
{
    public const double PlaneEpsilon = 0.01;
    public const double VertexWeld = 0.02;

    private static readonly ConditionalWeakTable<BspFile, HashSet<int>> DisplacementSideCache = new();

    public static HalfEdgeMesh? ReconstructBrush(BspFile bsp, int brushIndex, Func<string, string>? materialMapper = null, bool stripNodraw = false, string? forcedSourceMaterial = null, bool skipDisplacementSides = false)
        => ReconstructBrush(bsp, brushIndex, out _, materialMapper, stripNodraw, forcedSourceMaterial, skipDisplacementSides);

    public static HalfEdgeMesh? ReconstructBrush(BspFile bsp, int brushIndex, out BrushBuildStatus status, Func<string, string>? materialMapper = null, bool stripNodraw = false, string? forcedSourceMaterial = null, bool skipDisplacementSides = false)
    {
        status = BrushBuildStatus.Invalid;
        if (brushIndex < 0 || brushIndex >= bsp.Brushes.Count) return null;
        materialMapper ??= HalfEdgeMesh.NormalizeMaterialName;
        var brush = bsp.Brushes[brushIndex];
        HashSet<int>? displacementSides = skipDisplacementSides ? GetDisplacementBrushSides(bsp) : null;
        var layers = new List<SidePlane>();
        var seenPlanes = new HashSet<string>();
        for (int i = 0; i < brush.NumSides; i++)
        {
            int si = brush.FirstSide + i;
            if (si < 0 || si >= bsp.BrushSides.Count) continue;
            var side = bsp.BrushSides[si];
            if (side.Bevel || side.Thin) continue;
            // A displacement parent face is replaced by the displacement mesh. Some map compilers store 0 instead of -1
            // in dbrushside.dispinfo on every side, so the parent sides are identified from the displacement faces instead.
            if (displacementSides != null && displacementSides.Contains(si)) continue;
            if (side.PlaneNum < 0 || side.PlaneNum >= bsp.Planes.Count) continue;
            var bp = bsp.Planes[side.PlaneNum];
            // Skip degenerate or duplicate plane definitions.
            string key = $"{System.Math.Round(bp.Normal.X, 4)},{System.Math.Round(bp.Normal.Y, 4)},{System.Math.Round(bp.Normal.Z, 4)},{System.Math.Round(bp.Dist, 3)}";
            if (!seenPlanes.Add(key)) continue;
            layers.Add(new SidePlane(new DPlane(bp.Normal, bp.Dist), side.TexInfo, side.DispInfo, bp.Type));
        }
        if (layers.Count < 4) return null;

        // All valid triple-plane intersections, filtered against every plane of the brush.
        var vertices = new List<DVector3>();
        var planes = layers.Select(l => l.Plane).ToList();
        int n = planes.Count;
        for (int i = 0; i < n - 2; i++)
        for (int j = i + 1; j < n - 1; j++)
        for (int k = j + 1; k < n; k++)
        {
            if (!DPlane.Intersect3(planes[i], planes[j], planes[k], out DVector3 p)) continue;
            if (!p.IsFinite || System.Math.Abs(p.X) > 1e7 || System.Math.Abs(p.Y) > 1e7 || System.Math.Abs(p.Z) > 1e7) continue;
            bool inside = true;
            for (int m = 0; m < n; m++)
            {
                if (planes[m].SignedDistance(p) > PlaneEpsilon) { inside = false; break; }
            }
            if (!inside) continue;
            bool duplicate = false;
            foreach (var v in vertices)
            {
                if (DVector3.Distance(v, p) <= VertexWeld) { duplicate = true; break; }
            }
            if (!duplicate) vertices.Add(p);
        }
        if (vertices.Count < 4) return null;

        var polygons = new List<MeshPolygon>();
        var noDrawFlags = new List<bool>();
        for (int li = 0; li < layers.Count; li++)
        {
            var layer = layers[li];
            var pts = new List<DVector3>();
            foreach (var v in vertices)
            {
                if (System.Math.Abs(layer.Plane.SignedDistance(v)) <= 0.035)
                {
                    bool dup = pts.Any(existing => DVector3.Distance(existing, v) <= VertexWeld);
                    if (!dup) pts.Add(v);
                }
            }
            if (pts.Count < 3) continue;

            // Sort counter-clockwise around the outward plane normal.
            DVector3 normal = layer.Plane.Normal;
            DVector3 centroid = DVector3.Zero;
            foreach (var p in pts) centroid += p;
            centroid /= pts.Count;
            DVector3 helper = System.Math.Abs(normal.Z) < 0.9 ? DVector3.UnitZ : DVector3.UnitX;
            DVector3 u = DVector3.Cross(normal, helper).Normalized();
            DVector3 vAxis = DVector3.Cross(normal, u).Normalized();
            pts = pts.OrderBy(p =>
            {
                DVector3 d = p - centroid;
                return System.Math.Atan2(DVector3.Dot(d, vAxis), DVector3.Dot(d, u));
            }).ToList();

            // Discard collinear points to keep faces clean.
            var cleaned = new List<DVector3>();
            for (int i = 0; i < pts.Count; i++)
            {
                DVector3 prev = pts[(i + pts.Count - 1) % pts.Count];
                DVector3 cur = pts[i];
                DVector3 next = pts[(i + 1) % pts.Count];
                DVector3 e1 = (cur - prev).Normalized();
                DVector3 e2 = (next - cur).Normalized();
                if (DVector3.Cross(e1, e2).Length > 1e-5) cleaned.Add(cur);
            }
            if (cleaned.Count < 3) continue;
            var plane = DPlane.FromPolygon(cleaned);
            if (!plane.IsValid) continue;
            // Reject faces with inverted winding.
            if (DVector3.Dot(plane.Normal, normal) < 0) cleaned.Reverse();

            BspTexInfo? ti = ResolveTexInfo(bsp, layer, centroid);
            string sourceMaterial = ResolveMaterialName(bsp, layer, ti, brush.Contents);
            if (forcedSourceMaterial != null) sourceMaterial = forcedSourceMaterial;
            bool noDraw = stripNodraw && IsNoDraw(sourceMaterial, ti);
            if (sourceMaterial.Length == 0)
                sourceMaterial = IsClipContents(brush.Contents) ? "tools/toolsplayerclip" : (IsTriggerContents(brush.Contents) ? "tools/toolstrigger" : "tools/toolsnodraw");
            string mapped = materialMapper(sourceMaterial);
            int width = 64, height = 64;
            if (ti != null && ti.TexDataIndex >= 0 && ti.TexDataIndex < bsp.TexDatas.Count)
            {
                width = System.Math.Max(1, bsp.TexDatas[ti.TexDataIndex].Width);
                height = System.Math.Max(1, bsp.TexDatas[ti.TexDataIndex].Height);
            }
            var corners = new List<MeshCorner>(cleaned.Count);
            foreach (var p in cleaned)
            {
                Vector2 uv = ti != null && ti.TexDataIndex >= 0
                    ? bsp.ComputeUV(ti, width, height, p)
                    : UvMath.Planar(p, plane, 64, 64);
                corners.Add(new MeshCorner(p, uv));
            }
            polygons.Add(new MeshPolygon(corners, mapped, 0));
            noDrawFlags.Add(noDraw);
        }

        if (stripNodraw && polygons.Count > 0)
        {
            int visible = 0;
            for (int i = 0; i < noDrawFlags.Count; i++) if (!noDrawFlags[i]) visible++;
            if (visible == 0)
            {
                // Nothing but nodraw (or the displacement footprint) is left: the brush is invisible, skip it.
                status = BrushBuildStatus.AllNoDraw;
                return null;
            }
            // Nodraw faces are invisible in Source whatever their number: drop every one of them. A ceiling slab or
            // door that keeps a few nodraw sides would show those sides as grey tool surfaces in s&box.
            var kept = new List<MeshPolygon>(visible);
            for (int i = 0; i < polygons.Count; i++) if (!noDrawFlags[i]) kept.Add(polygons[i]);
            polygons = kept;
        }
        // Only hidden faces were removed from a closed brush; the remaining visible faces still form the surface.
        // Three faces on a ceiling slab are as valid as six on a box, so the count check only rejects degenerate output.
        if (polygons.Count < 1) return null;
        var mesh = HalfEdgeMesh.FromPolygons($"brush_{brushIndex}", polygons, 0.02);
        if (mesh.IsEmpty) return null;
        status = BrushBuildStatus.Ok;
        return mesh;
    }

    /// <summary>
    /// Indices of brush sides that lie under a displacement face. The world solid below a displacement must not keep its
    /// flat top face, because the displacement mesh replaces it. The sides are found from the displacement faces (same
    /// plane, face corners inside the brush) because dbrushside.dispinfo is zeroed in some compiled maps.
    /// </summary>
    public static HashSet<int> GetDisplacementBrushSides(BspFile bsp) => DisplacementSideCache.GetValue(bsp, ComputeDisplacementBrushSides);

    private static HashSet<int> ComputeDisplacementBrushSides(BspFile bsp)
    {
        var result = new HashSet<int>();
        if (bsp.Faces.Count == 0 || bsp.Brushes.Count == 0 || bsp.BrushSides.Count == 0 || bsp.Planes.Count == 0) return result;
        var sidesByPlane = new Dictionary<int, List<int>>();
        for (int si = 0; si < bsp.BrushSides.Count; si++)
        {
            int plane = bsp.BrushSides[si].PlaneNum;
            if (plane < 0 || plane >= bsp.Planes.Count) continue;
            if (!sidesByPlane.TryGetValue(plane, out var list)) sidesByPlane[plane] = list = new List<int>();
            list.Add(si);
        }
        var sideBrush = new int[bsp.BrushSides.Count];
        Array.Fill(sideBrush, -1);
        for (int bi = 0; bi < bsp.Brushes.Count; bi++)
        {
            var br = bsp.Brushes[bi];
            for (int k = 0; k < br.NumSides; k++)
            {
                int si = br.FirstSide + k;
                if (si >= 0 && si < sideBrush.Length) sideBrush[si] = bi;
            }
        }
        foreach (var face in bsp.Faces)
        {
            if (face.DispInfo < 0 || face.DispInfo >= bsp.DispInfos.Count) continue;
            if (!sidesByPlane.TryGetValue(face.PlaneNum, out var candidates)) continue;
            var corners = bsp.GetFaceVertexIndices(face, counterClockwise: false);
            if (corners.Count < 3) continue;
            foreach (int si in candidates)
            {
                int bi = sideBrush[si];
                if (bi < 0) continue;
                var br = bsp.Brushes[bi];
                bool contains = true;
                for (int c = 0; c < corners.Count && contains; c++)
                {
                    var p = bsp.Vertices[corners[c]];
                    for (int k = 0; k < br.NumSides; k++)
                    {
                        int sj = br.FirstSide + k;
                        if (sj == si || sj < 0 || sj >= bsp.BrushSides.Count) continue;
                        var side = bsp.BrushSides[sj];
                        if (side.Bevel || side.Thin) continue;
                        if (side.PlaneNum < 0 || side.PlaneNum >= bsp.Planes.Count) continue;
                        if (bsp.Planes[side.PlaneNum].SignedDistance(p) > 0.25) { contains = false; break; }
                    }
                }
                if (contains) { result.Add(si); break; }
            }
        }
        return result;
    }

    private static BspTexInfo? ResolveTexInfo(BspFile bsp, SidePlane layer, DVector3 centroid)
    {
        if (layer.TexInfo >= 0 && layer.TexInfo < bsp.TexInfos.Count)
        {
            // A valid texinfo with a real material is preferred.
            var ti = bsp.TexInfos[layer.TexInfo];
            if (ti.TexDataIndex >= 0 && ti.TexDataIndex < bsp.TexDatas.Count) return ti;
        }
        // Fallback: nearest rendered dface on the same plane.
        BspTexInfo? best = null;
        double bestDist = double.MaxValue;
        foreach (var face in bsp.Faces)
        {
            if (face.TexInfo < 0 || face.TexInfo >= bsp.TexInfos.Count) continue;
            var (n, d) = bsp.GetFacePlane(face);
            if (DVector3.Dot(n, layer.Plane.Normal) < 0.999) continue;
            double dist = System.Math.Abs(d - layer.Plane.Dist);
            if (dist > 0.1) continue;
            // Prefer faces whose centroid is near this side.
            if (dist < bestDist)
            {
                bestDist = dist;
                best = bsp.TexInfos[face.TexInfo];
            }
        }
        if (best != null) return best;
        // Any structurally valid texinfo from the brush side, even if its texdata index is unusual.
        if (layer.TexInfo >= 0 && layer.TexInfo < bsp.TexInfos.Count) return bsp.TexInfos[layer.TexInfo];
        return null;
    }

    private static string ResolveMaterialName(BspFile bsp, SidePlane layer, BspTexInfo? ti, int contents)
    {
        if (ti != null && ti.TexDataIndex >= 0 && ti.TexDataIndex < bsp.TexDatas.Count)
        {
            string name = bsp.TexDatas[ti.TexDataIndex].MaterialName;
            if (!string.IsNullOrEmpty(name)) return name;
        }
        if (IsClipContents(contents)) return "tools/toolsplayerclip";
        if (IsTriggerContents(contents)) return "tools/toolstrigger";
        return "";
    }

    private static bool IsNoDraw(string material, BspTexInfo? ti)
    {
        if (material.Contains("toolsnodraw", StringComparison.OrdinalIgnoreCase) || material.Contains("toolsskybox", StringComparison.OrdinalIgnoreCase)) return true;
        return ti != null && (ti.Flags & BspSurfaceFlags.NoDraw) != 0 && (material.Length == 0 || material.Contains("tools/", StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsClipContents(int contents) =>
        (contents & (BspContents.PlayerClip | BspContents.MonsterClip)) != 0 && (contents & BspContents.Solid) == 0;

    public static bool IsTriggerContents(int contents) =>
        ((contents & 0x40000000) != 0 && contents != BspContents.Hitbox);

    public static DVector3 BrushCentroid(BspFile bsp, int brushIndex, Func<string, string>? materialMapper = null)
    {
        var mesh = ReconstructBrush(bsp, brushIndex, materialMapper, stripNodraw: false);
        return mesh != null && !mesh.IsEmpty ? mesh.Bounds.Center : DVector3.Zero;
    }

    private readonly record struct SidePlane(DPlane Plane, int TexInfo, int DispInfo, int Type);
}
