using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Mesh;

public enum UvProjectionMode
{
    FaceAligned,
    Planar,
    Box,
    World,
}

public enum UvJustifyMode
{
    Left,
    Right,
    Top,
    Bottom,
    Center,
}

public readonly record struct PlaneSplitResult(HalfEdgeMesh Front, HalfEdgeMesh Back);

public sealed partial class HalfEdgeMesh
{
    private void ApplyPolygons(string name, List<MeshPolygon> polygons, double weldTolerance = 5e-4)
    {
        var rebuilt = FromPolygons(name, polygons, weldTolerance);
        foreach (string m in Materials) rebuilt.GetOrAddMaterial(m);
        ReplaceWith(rebuilt);
    }

    private static MeshCorner WithPosition(MeshCorner c, DVector3 p) => new(p, c.Uv, c.Color, c.Normal, c.Tangent);

    private static DVector3 FaceNormal(MeshPolygon poly)
    {
        var pts = new List<DVector3>(poly.Corners.Count);
        foreach (var c in poly.Corners) pts.Add(c.Position);
        return DPlane.FromPolygon(pts).Normal;
    }

    private static MeshCorner PlanarCorner(DVector3 pos, DVector3 normal, double texSize = 64.0, float uOffset = 0, float vOffset = 0)
    {
        var plane = new DPlane(normal, DVector3.Dot(normal, pos));
        var uv = UvMath.Planar(pos, plane, texSize, texSize, 1, 1, uOffset, vOffset);
        return new MeshCorner(pos, uv);
    }

    // ---------------------------------------------------------------------------------------------
    // Materials, smoothing and transforms
    // ---------------------------------------------------------------------------------------------

    public void SetFaceMaterial(IEnumerable<int> faceIds, string material)
    {
        int m = GetOrAddMaterial(material);
        foreach (int f in faceIds)
            if (f >= 0 && f < Faces.Count) Faces[f].Material = m;
    }

    public void SetSmoothing(IEnumerable<int> faceIds, int smoothingGroup)
    {
        foreach (int f in faceIds)
            if (f >= 0 && f < Faces.Count) Faces[f].SmoothingGroup = smoothingGroup;
        RecalculateNormalsAndTangents();
    }

    public void SetSmoothAll(bool smooth)
    {
        foreach (var f in Faces) f.SmoothingGroup = smooth ? 1 : 0;
        RecalculateNormalsAndTangents();
    }

    public int[] FlipNormals()
    {
        var polys = ToPolygons();
        foreach (var p in polys) p.Corners.Reverse();
        ApplyPolygons(Name, polys, 1e-5);
        return Enumerable.Range(0, Faces.Count).ToArray();
    }

    // ---------------------------------------------------------------------------------------------
    // UV editing
    // ---------------------------------------------------------------------------------------------

    public void ProjectUV(IEnumerable<int> faceIds, UvProjectionMode mode, double textureWidth = 64, double textureHeight = 64,
        float scaleU = 1, float scaleV = 1, float shiftU = 0, float shiftV = 0, float rotationDegrees = 0)
    {
        textureWidth = System.Math.Max(1, textureWidth);
        textureHeight = System.Math.Max(1, textureHeight);
        foreach (int f in faceIds)
        {
            if (f < 0 || f >= Faces.Count) continue;
            DVector3 fn = GetFaceNormal(f);
            var hes = GetFaceHalfEdges(f);
            foreach (int h in hes)
            {
                var he = HalfEdges[h];
                DVector3 p = Vertices[he.Origin].Position;
                DVector3 n = fn;
                if (mode == UvProjectionMode.Box || mode == UvProjectionMode.World)
                {
                    double ax = System.Math.Abs(fn.X), ay = System.Math.Abs(fn.Y), az = System.Math.Abs(fn.Z);
                    if (ax >= ay && ax >= az) n = new DVector3(System.Math.Sign(fn.X) == 0 ? 1 : System.Math.Sign(fn.X), 0, 0);
                    else if (ay >= az) n = new DVector3(0, System.Math.Sign(fn.Y) == 0 ? 1 : System.Math.Sign(fn.Y), 0);
                    else n = new DVector3(0, 0, System.Math.Sign(fn.Z) == 0 ? 1 : System.Math.Sign(fn.Z));
                }
                Vector2 uv = UvMath.Planar(p, new DPlane(n, 0), textureWidth, textureHeight, scaleU, scaleV, shiftU, shiftV, rotationDegrees);
                if (mode == UvProjectionMode.Box || mode == UvProjectionMode.World)
                {
                    // World/Box axes are not mirrored: evaluate signed dot products directly.
                    var (uAxis, vAxis) = UvMath.TextureAxesFromNormal(n);
                    float x = (float)(DVector3.Dot(p, uAxis) / textureWidth);
                    float y = (float)(-DVector3.Dot(p, vAxis) / textureHeight);
                    uv = UvMath.ApplyUvTransform(new Vector2(x, y), scaleU, scaleV, shiftU, shiftV, rotationDegrees);
                }
                he.Uv = uv;
            }
        }
    }

    public void FitUV(IEnumerable<int> faceIds)
    {
        var corners = new List<MeshHalfEdge>();
        foreach (int f in faceIds)
        {
            if (f < 0 || f >= Faces.Count) continue;
            foreach (int h in GetFaceHalfEdges(f)) corners.Add(HalfEdges[h]);
        }
        if (corners.Count == 0) return;
        float minU = corners.Min(c => c.Uv.X), maxU = corners.Max(c => c.Uv.X);
        float minV = corners.Min(c => c.Uv.Y), maxV = corners.Max(c => c.Uv.Y);
        float su = maxU - minU > 1e-9f ? 1f / (maxU - minU) : 1f;
        float sv = maxV - minV > 1e-9f ? 1f / (maxV - minV) : 1f;
        foreach (var c in corners) c.Uv = new Vector2((c.Uv.X - minU) * su, (c.Uv.Y - minV) * sv);
    }

    public void JustifyUV(IEnumerable<int> faceIds, UvJustifyMode mode)
    {
        var corners = new List<MeshHalfEdge>();
        foreach (int f in faceIds)
        {
            if (f < 0 || f >= Faces.Count) continue;
            foreach (int h in GetFaceHalfEdges(f)) corners.Add(HalfEdges[h]);
        }
        if (corners.Count == 0) return;
        float minU = corners.Min(c => c.Uv.X), maxU = corners.Max(c => c.Uv.X);
        float minV = corners.Min(c => c.Uv.Y), maxV = corners.Max(c => c.Uv.Y);
        Vector2 delta = mode switch
        {
            UvJustifyMode.Left => new Vector2(-minU, 0),
            UvJustifyMode.Right => new Vector2(1 - maxU, 0),
            UvJustifyMode.Top => new Vector2(0, -minV),
            UvJustifyMode.Bottom => new Vector2(0, 1 - maxV),
            UvJustifyMode.Center => new Vector2(0.5f - (minU + maxU) * 0.5f, 0.5f - (minV + maxV) * 0.5f),
            _ => Vector2.Zero,
        };
        foreach (var c in corners) c.Uv += delta;
    }

    /// <summary>Applies a UV shift to selected faces while their geometry is translated (texture lock).</summary>
    public void ShiftUVForTranslation(IEnumerable<int> faceIds, DVector3 worldDelta, double texW = 64, double texH = 64)
    {
        foreach (int f in faceIds)
        {
            if (f < 0 || f >= Faces.Count) continue;
            DVector3 n = GetFaceNormal(f);
            var (uAxis, vAxis) = UvMath.TextureAxesFromNormal(n);
            float du = (float)(DVector3.Dot(worldDelta, uAxis) / System.Math.Max(1, texW));
            float dv = (float)(-DVector3.Dot(worldDelta, vAxis) / System.Math.Max(1, texH));
            foreach (int h in GetFaceHalfEdges(f)) HalfEdges[h].Uv -= new Vector2(du, dv);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Face and edge operations
    // ---------------------------------------------------------------------------------------------

    public int[] ExtrudeFaces(IEnumerable<int> faceIds, double distance, bool individualNormals = true)
    {
        var selected = new HashSet<int>(faceIds.Where(f => f >= 0 && f < Faces.Count));
        if (selected.Count == 0) return Array.Empty<int>();
        var polys = ToPolygons();
        var result = new List<MeshPolygon>();
        for (int f = 0; f < polys.Count; f++) if (!selected.Contains(f)) result.Add(polys[f]);

        DVector3 avg = DVector3.Zero;
        foreach (int f in selected) avg += GetFaceNormal(f);
        avg = avg.Normalized();
        if (avg.LengthSquared < 0.5) avg = DVector3.UnitZ;

        var newSelected = new List<int>();
        foreach (int f in selected.OrderBy(x => x))
        {
            var poly = polys[f];
            var hes = GetFaceHalfEdges(f);
            DVector3 n = individualNormals ? GetFaceNormal(f) : avg;
            DVector3 delta = n * distance;
            if (!n.IsFinite || n.LengthSquared < 0.5) continue;

            // Boundary side walls only where the neighbor face is not part of the extrusion.
            for (int i = 0; i < poly.Corners.Count; i++)
            {
                int heId = hes[i];
                var he = HalfEdges[heId];
                int twinFace = he.Twin >= 0 ? HalfEdges[he.Twin].Face : -1;
                if (twinFace >= 0 && selected.Contains(twinFace)) continue;
                MeshCorner a = poly.Corners[i];
                MeshCorner b = poly.Corners[(i + 1) % poly.Corners.Count];
                MeshCorner a2 = WithPosition(a, a.Position + delta);
                MeshCorner b2 = WithPosition(b, b.Position + delta);
                var side = new MeshPolygon(new[] { a, b, b2, a2 }, poly.Material, 0);
                result.Add(side);
            }
            var capCorners = new List<MeshCorner>();
            foreach (var c in poly.Corners)
            {
                var moved = WithPosition(c, c.Position + delta);
                moved.Uv = c.Uv + new Vector2(0, 0);
                capCorners.Add(moved);
            }
            newSelected.Add(result.Count);
            result.Add(new MeshPolygon(capCorners, poly.Material, poly.SmoothingGroup));
        }
        ApplyPolygons(Name, result, 1e-4);
        return newSelected.Where(i => i < Faces.Count).ToArray();
    }

    public int[] InsetFaces(IEnumerable<int> faceIds, double amount)
    {
        var selected = new HashSet<int>(faceIds.Where(f => f >= 0 && f < Faces.Count));
        if (selected.Count == 0 || amount <= 0) return Array.Empty<int>();
        var polys = ToPolygons();
        var result = new List<MeshPolygon>();
        for (int f = 0; f < polys.Count; f++) if (!selected.Contains(f)) result.Add(polys[f]);
        var newSelected = new List<int>();
        foreach (int f in selected.OrderBy(x => x))
        {
            var poly = polys[f];
            int n = poly.Corners.Count;
            if (n < 3) continue;
            DVector3 centroid = DVector3.Zero;
            foreach (var c in poly.Corners) centroid += c.Position;
            centroid /= n;
            var inner = new List<MeshCorner>(n);
            for (int i = 0; i < n; i++)
            {
                DVector3 p = poly.Corners[i].Position;
                DVector3 dir = centroid - p;
                double dist = dir.Length;
                double move = System.Math.Min(amount, dist * 0.92);
                DVector3 np = dist > 1e-9 ? p + dir / dist * move : p;
                inner.Add(WithPosition(poly.Corners[i], np));
            }
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                result.Add(new MeshPolygon(new[] { poly.Corners[i], poly.Corners[j], inner[j], inner[i] }, poly.Material, 0));
            }
            newSelected.Add(result.Count);
            result.Add(new MeshPolygon(inner, poly.Material, poly.SmoothingGroup));
        }
        ApplyPolygons(Name, result, 1e-4);
        return newSelected.Where(i => i < Faces.Count).ToArray();
    }

    private static DVector3 IntersectOffsetLines(DVector3 pPrev, DVector3 nPrev, DVector3 dPrev, DVector3 pCur, DVector3 nCur, DVector3 dCur, double wPrev, double wCur)
    {
        DVector3 a = pPrev + nPrev * wPrev;
        DVector3 b = pCur + nCur * wCur;
        DVector3 cr = DVector3.Cross(dPrev, dCur);
        double denom = cr.LengthSquared;
        if (denom < 1e-10)
            return pCur + (nPrev * wPrev + nCur * wCur) * 0.5;
        double t = DVector3.Dot(DVector3.Cross(b - a, dCur), cr) / denom;
        return a + dPrev * t;
    }

    private static DVector3 OffsetFaceCorner(DVector3 pPrev, DVector3 pCur, DVector3 pNext, bool selPrev, bool selCur, double width, DVector3 faceNormal)
    {
        if (!selPrev && !selCur) return pCur;
        DVector3 dPrev = (pCur - pPrev).Normalized();
        DVector3 dCur = (pNext - pCur).Normalized();
        if (dPrev.LengthSquared < 0.5 || dCur.LengthSquared < 0.5) return pCur;
        DVector3 nPrev = DVector3.Cross(faceNormal, dPrev).Normalized();
        DVector3 nCur = DVector3.Cross(faceNormal, dCur).Normalized();
        double lenPrev = DVector3.Distance(pPrev, pCur);
        double lenCur = DVector3.Distance(pCur, pNext);
        double allowed = System.Math.Min(0.45 * System.Math.Min(lenPrev, lenCur), width * 4 + 1e-6);
        if (width <= 0) return pCur;
        DVector3 q = IntersectOffsetLines(pPrev, nPrev, dPrev, pCur, nCur, dCur, selPrev ? width : 0, selCur ? width : 0);
        double shift = DVector3.Distance(q, pCur);
        // Clamp the offset so it never consumes more than 45 percent of either adjacent edge.
        double maxShift = 0.45 * System.Math.Min(lenPrev, lenCur);
        if (shift > maxShift && shift > 1e-12)
        {
            double f = maxShift / shift;
            q = IntersectOffsetLines(pPrev, nPrev, dPrev, pCur, nCur, dCur, selPrev ? width * f : 0, selCur ? width * f : 0);
        }
        return q;
    }

    public int[] BevelEdges(IEnumerable<int> edgeIds, double width, int segments = 1)
    {
        segments = System.Math.Clamp(segments, 1, 8);
        var selectedEdges = new HashSet<int>(edgeIds.Where(e => e >= 0 && e < Edges.Count));
        if (selectedEdges.Count == 0 || width <= 0) return Array.Empty<int>();

        var edgeAtVertex = new Dictionary<int, HashSet<int>>();
        foreach (int e in selectedEdges)
        {
            var he = HalfEdges[Edges[e].HalfEdge];
            int u = he.Origin, v = HalfEdgeDest(he.Id);
            if (!edgeAtVertex.TryGetValue(u, out var eu)) edgeAtVertex[u] = eu = new HashSet<int>();
            if (!edgeAtVertex.TryGetValue(v, out var ev)) edgeAtVertex[v] = ev = new HashSet<int>();
            eu.Add(e); ev.Add(e);
        }
        // Vertices touched by at least one selected edge need their corners trimmed.
        var touchedVertices = new HashSet<int>(edgeAtVertex.Keys);
        var polys = ToPolygons();
        var q = new Dictionary<int, List<DVector3>>(); // face -> new corner positions
        var faceNormals = new Dictionary<int, DVector3>();
        for (int f = 0; f < Faces.Count; f++)
            faceNormals[f] = GetFaceNormal(f);

        for (int f = 0; f < polys.Count; f++)
        {
            var poly = polys[f];
            int n = poly.Corners.Count;
            var hes = GetFaceHalfEdges(f);
            var corners = new List<DVector3>(n);
            for (int i = 0; i < n; i++) corners.Add(poly.Corners[i].Position);
            var selPrev = new bool[n];
            var selCur = new bool[n];
            for (int i = 0; i < n; i++) selCur[i] = selectedEdges.Contains(HalfEdges[hes[i]].Edge);
            for (int i = 0; i < n; i++) selPrev[i] = selCur[(i + n - 1) % n];
            var outCorners = new List<DVector3>(n);
            for (int i = 0; i < n; i++)
            {
                int v = HalfEdges[hes[i]].Origin;
                if (!touchedVertices.Contains(v) || (!selPrev[i] && !selCur[i]))
                    outCorners.Add(corners[i]);
                else
                    outCorners.Add(OffsetFaceCorner(corners[(i + n - 1) % n], corners[i], corners[(i + 1) % n], selPrev[i], selCur[i], width, faceNormals[f]));
            }
            q[f] = outCorners;
        }

        var result = new List<MeshPolygon>();
        for (int f = 0; f < polys.Count; f++)
        {
            var poly = polys[f];
            var corners = new List<MeshCorner>(poly.Corners.Count);
            for (int i = 0; i < poly.Corners.Count; i++)
                corners.Add(WithPosition(poly.Corners[i], q[f][i]));
            result.Add(new MeshPolygon(corners, poly.Material, poly.SmoothingGroup));
        }

        var newFaces = new List<int>();
        // Build bevel strips for every selected edge.
        foreach (int e in selectedEdges.OrderBy(x => x))
        {
            int h = Edges[e].HalfEdge;
            var he = HalfEdges[h];
            int twin = he.Twin;
            if (twin < 0) continue;
            int f1 = he.Face, f2 = HalfEdges[twin].Face;
            if (f1 < 0 || f2 < 0) continue;
            int u = he.Origin, v = HalfEdgeDest(h);
            int iu = IndexOfOrigin(f1, u), iv = IndexOfOrigin(f1, v);
            int ju = IndexOfOrigin(f2, u), jv = IndexOfOrigin(f2, v);
            if (iu < 0 || iv < 0 || ju < 0 || jv < 0) continue;
            DVector3 u1 = q[f1][iu], v1 = q[f1][iv];
            DVector3 u2 = q[f2][ju], v2 = q[f2][jv];
            string mat = Materials[Faces[f1].Material];
            DVector3 stripNormal = ((u2 - u1) + (v2 - v1)).Normalized();

            (MeshCorner a, MeshCorner b) Row(double t)
            {
                DVector3 pu = DVector3.Lerp(u1, u2, t);
                DVector3 pv = DVector3.Lerp(v1, v2, t);
                return (PlanarCorner(pu, stripNormal, 64, 0, 0), PlanarCorner(pv, stripNormal, 64, 0, 0));
            }
            var rows = new List<(MeshCorner a, MeshCorner b)>();
            for (int s = 0; s <= segments; s++) rows.Add(Row((double)s / segments));
            for (int s = 0; s < segments; s++)
            {
                // Row endpoints: u side connects to the twin face, orientation matches twin's reversed offset edge.
                newFaces.Add(result.Count);
                result.Add(new MeshPolygon(new[] { rows[s].a, rows[s + 1].a, rows[s + 1].b, rows[s].b }, mat, 0));
            }
        }

        // Vertex caps are needed where every edge at a vertex is selected.
        foreach (int v in touchedVertices.OrderBy(x => x))
        {
            var incidentEdges = new HashSet<int>();
            var incidentFaces = new HashSet<int>();
            for (int h = 0; h < HalfEdges.Count; h++)
            {
                if (HalfEdges[h].Origin == v)
                {
                    incidentEdges.Add(HalfEdges[h].Edge);
                    incidentFaces.Add(HalfEdges[h].Face);
                }
            }
            if (incidentEdges.Count < 3 || incidentEdges.Any(e => !selectedEdges.Contains(e))) continue;
            var points = new List<DVector3>();
            DVector3 normalSum = DVector3.Zero;
            string mat = Materials[Faces[incidentFaces.First()].Material];
            foreach (int f in incidentFaces)
            {
                int idx = IndexOfOrigin(f, v);
                if (idx >= 0) points.Add(q[f][idx]);
                normalSum += faceNormals[f];
            }
            var cap = BuildOrderedCap(points, Vertices[v].Position, normalSum.Normalized(), mat);
            if (cap == null) continue;
            newFaces.Add(result.Count);
            result.Add(cap);
        }

        ApplyPolygons(Name, result, 1e-4);
        return newFaces.Where(i => i < Faces.Count).ToArray();
    }

    private int IndexOfOrigin(int faceId, int vertexId)
    {
        var hes = GetFaceHalfEdges(faceId);
        for (int i = 0; i < hes.Count; i++)
            if (HalfEdges[hes[i]].Origin == vertexId) return i;
        return -1;
    }

    private static MeshPolygon? BuildOrderedCap(List<DVector3> points, DVector3 center, DVector3 outwardNormal, string material)
    {
        if (points.Count < 3) return null;
        if (outwardNormal.LengthSquared < 0.5) outwardNormal = DVector3.UnitZ;
        DVector3 helper = System.Math.Abs(outwardNormal.Z) < 0.9 ? DVector3.UnitZ : DVector3.UnitX;
        DVector3 uAxis = DVector3.Cross(outwardNormal, helper).Normalized();
        DVector3 vAxis = DVector3.Cross(outwardNormal, uAxis).Normalized();
        points = points.OrderBy(p =>
        {
            DVector3 d = p - center;
            return System.Math.Atan2(DVector3.Dot(d, vAxis), DVector3.Dot(d, uAxis));
        }).ToList();
        DVector3 n = DPlane.FromPolygon(points).Normal;
        if (DVector3.Dot(n, outwardNormal) < 0) points.Reverse();
        var corners = new List<MeshCorner>(points.Count);
        foreach (var p in points) corners.Add(PlanarCorner(p, outwardNormal, 64));
        return new MeshPolygon(corners, material, 0);
    }

    public int[] BevelVertices(IEnumerable<int> vertexIds, double width)
    {
        var selected = new HashSet<int>(vertexIds.Where(v => v >= 0 && v < Vertices.Count));
        if (selected.Count == 0 || width <= 0) return Array.Empty<int>();
        var polys = ToPolygons();
        var result = new List<MeshPolygon>();
        var capPoints = new Dictionary<int, List<(DVector3 a, DVector3 b, int face)>>();
        var normals = new Dictionary<int, DVector3>();
        for (int f = 0; f < Faces.Count; f++) normals[f] = GetFaceNormal(f);

        for (int f = 0; f < polys.Count; f++)
        {
            var poly = polys[f];
            int n = poly.Corners.Count;
            var hes = GetFaceHalfEdges(f);
            var corners = new List<MeshCorner>(n + 4);
            for (int i = 0; i < n; i++)
            {
                int v = HalfEdges[hes[i]].Origin;
                if (!selected.Contains(v))
                {
                    corners.Add(poly.Corners[i]);
                    continue;
                }
                MeshCorner cur = poly.Corners[i], prev = poly.Corners[(i + n - 1) % n], next = poly.Corners[(i + 1) % n];
                double lenPrev = DVector3.Distance(cur.Position, prev.Position);
                double lenNext = DVector3.Distance(cur.Position, next.Position);
                double tp = lenPrev > 1e-9 ? System.Math.Min(0.45, width / lenPrev) : 0;
                double tn = lenNext > 1e-9 ? System.Math.Min(0.45, width / lenNext) : 0;
                DVector3 pa = DVector3.Lerp(cur.Position, prev.Position, tp);
                DVector3 pb = DVector3.Lerp(cur.Position, next.Position, tn);
                Vector2 uva = Vector2.Lerp(cur.Uv, prev.Uv, (float)tp);
                Vector2 uvb = Vector2.Lerp(cur.Uv, next.Uv, (float)tn);
                corners.Add(new MeshCorner(pa, uva, cur.Color));
                corners.Add(new MeshCorner(pb, uvb, cur.Color));
                if (!capPoints.TryGetValue(v, out var list)) capPoints[v] = list = new List<(DVector3, DVector3, int)>();
                list.Add((pa, pb, f));
            }
            result.Add(new MeshPolygon(corners, poly.Material, poly.SmoothingGroup));
        }
        var newFaces = new List<int>();
        foreach (int v in selected.OrderBy(x => x))
        {
            if (!capPoints.TryGetValue(v, out var pairs) || pairs.Count < 3) continue;
            var points = new List<DVector3>();
            foreach (var p in pairs) points.Add(p.a);
            DVector3 normalSum = DVector3.Zero;
            foreach (var p in pairs) normalSum += normals[p.face];
            DVector3 outward = normalSum.Normalized();
            if (outward.LengthSquared < 0.5) outward = DVector3.UnitZ;
            DVector3 helper = System.Math.Abs(outward.Z) < 0.9 ? DVector3.UnitZ : DVector3.UnitX;
            DVector3 uAxis = DVector3.Cross(outward, helper).Normalized();
            DVector3 vAxis = DVector3.Cross(outward, uAxis).Normalized();
            DVector3 center = Vertices[v].Position;
            var ordered = pairs.OrderBy(p =>
            {
                DVector3 d = p.a - center;
                return System.Math.Atan2(DVector3.Dot(d, vAxis), DVector3.Dot(d, uAxis));
            }).ToList();
            // Cap must traverse b -> a because the trimmed face traverses a -> b.
            var first = pairs[0];
            int ia = ordered.FindIndex(p => (p.a - first.a).LengthSquared < 1e-10);
            int ib = ordered.FindIndex(p => (p.a - first.b).LengthSquared < 1e-10);
            int cnt = ordered.Count;
            bool forward = ia >= 0 && ib >= 0 && (ia + 1) % cnt == ib;
            if (forward) ordered.Reverse();
            else if (ia < 0 || ib < 0)
            {
                var pts = ordered.Select(p => p.a).ToList();
                if (DVector3.Dot(DPlane.FromPolygon(pts).Normal, outward) < 0) ordered.Reverse();
            }
            string mat = Materials[Faces[pairs[0].face].Material];
            var corners = new List<MeshCorner>();
            foreach (var p in ordered) corners.Add(PlanarCorner(p.a, outward, 64));
            newFaces.Add(result.Count);
            result.Add(new MeshPolygon(corners, mat, 0));
        }
        ApplyPolygons(Name, result, 1e-4);
        return newFaces.Where(i => i < Faces.Count).ToArray();
    }

    /// <summary>Weld/merge vertices. If ids is empty, all vertices within tolerance are merged.</summary>
    public int WeldVertices(IEnumerable<int>? vertexIds, double tolerance)
    {
        if (tolerance <= 0) return 0;
        var selected = vertexIds == null ? null : new HashSet<int>(vertexIds.Where(v => v >= 0 && v < Vertices.Count));
        var polys = ToPolygons();
        if (selected == null)
        {
            // FromPolygons does the spatial clustering. Count removed vertices.
            int before = Vertices.Count;
            ApplyPolygons(Name, polys, tolerance);
            return before - Vertices.Count;
        }
        var ids = selected.ToList();
        var parent = new Dictionary<int, int>();
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        foreach (int i in ids) parent[i] = i;
        for (int i = 0; i < ids.Count; i++)
        for (int j = i + 1; j < ids.Count; j++)
        {
            if ((Vertices[ids[i]].Position - Vertices[ids[j]].Position).Length <= tolerance)
            {
                int a = Find(ids[i]), b = Find(ids[j]);
                if (a != b) parent[b] = a;
            }
        }
        var clusters = ids.GroupBy(Find).ToDictionary(g => g.Key, g => g.ToList());
        var newPos = new Dictionary<int, DVector3>();
        foreach (var kv in clusters)
        {
            DVector3 sum = DVector3.Zero;
            foreach (int id in kv.Value) sum += Vertices[id].Position;
            DVector3 avg = sum / kv.Value.Count;
            foreach (int id in kv.Value) newPos[id] = avg;
        }
        foreach (var poly in polys)
        {
            foreach (var c in poly.Corners)
            {
            }
            for (int i = 0; i < poly.Corners.Count; i++)
            {
                var c = poly.Corners[i];
                int vid = FindVertexByPosition(c.Position);
                if (vid >= 0 && newPos.TryGetValue(vid, out DVector3 np))
                {
                    c.Position = np;
                    poly.Corners[i] = c;
                }
            }
        }
        int oldCount = Vertices.Count;
        ApplyPolygons(Name, polys, tolerance * 0.5);
        return System.Math.Max(0, oldCount - Vertices.Count);
    }

    private int FindVertexByPosition(DVector3 p)
    {
        int best = -1;
        double bestD = 1e-10;
        for (int i = 0; i < Vertices.Count; i++)
        {
            double d = (Vertices[i].Position - p).LengthSquared;
            if (d <= bestD) { bestD = d; best = i; }
        }
        return best;
    }

    public int CollapseEdge(int edgeId)
    {
        if (edgeId < 0 || edgeId >= Edges.Count) return 0;
        int h = Edges[edgeId].HalfEdge;
        int u = HalfEdges[h].Origin, v = HalfEdgeDest(h);
        if (u == v) return 0;
        DVector3 mid = (Vertices[u].Position + Vertices[v].Position) * 0.5;
        var polys = ToPolygons();
        int oldFaces = Faces.Count;
        foreach (var p in polys)
        {
            for (int i = 0; i < p.Corners.Count; i++)
            {
                var c = p.Corners[i];
                if ((c.Position - Vertices[u].Position).Length < 1e-6 || (c.Position - Vertices[v].Position).Length < 1e-6)
                {
                    c.Position = mid;
                    p.Corners[i] = c;
                }
            }
        }
        ApplyPolygons(Name, polys, 1e-4);
        return System.Math.Max(0, oldFaces - Faces.Count);
    }

    /// <summary>Merges adjacent coplanar faces that share an edge, preserving per-corner UVs.</summary>
    public int DissolveCoplanarFaces(double angleEpsilonDegrees = 0.5, double distanceEpsilon = 0.05, IReadOnlyCollection<int>? faceIds = null, bool sameMaterialOnly = true)
    {
        var polys = ToPolygons();
        var allowed = faceIds == null ? null : new HashSet<int>(faceIds.Where(f => f >= 0 && f < polys.Count));
        var planes = new List<DPlane>();
        foreach (var p in polys)
        {
            var pts = p.Corners.Select(c => c.Position).ToList();
            planes.Add(DPlane.FromPolygon(pts));
        }
        double cosEps = System.Math.Cos(angleEpsilonDegrees * DMath.DegToRad);
        int merged = 0;
        var alive = new bool[polys.Count];
        for (int i = 0; i < alive.Length; i++) alive[i] = allowed == null || allowed.Contains(i);
        bool changed = true;
        int guard = 0;
        while (changed && guard++ < 10000)
        {
            changed = false;
            var edgeMap = new Dictionary<(long, long, long, long, long, long), List<(int poly, int cornerIdx)>>();
            for (int pi = 0; pi < polys.Count; pi++)
            {
                if (!alive[pi]) continue;
                var corners = polys[pi].Corners;
                for (int ci = 0; ci < corners.Count; ci++)
                {
                    var a = corners[ci].Position;
                    var b = corners[(ci + 1) % corners.Count].Position;
                    var key = QKey(a, b);
                    if (!edgeMap.TryGetValue(key, out var list)) edgeMap[key] = list = new List<(int, int)>();
                    list.Add((pi, ci));
                }
            }
            bool didMerge = false;
            foreach (var kv in edgeMap)
            {
                var list = kv.Value;
                if (list.Count != 2) continue;
                var (pa, ca) = list[0];
                var (pb, cb) = list[1];
                if (pa == pb || !alive[pa] || !alive[pb]) continue;
                if (sameMaterialOnly && !string.Equals(polys[pa].Material, polys[pb].Material, StringComparison.OrdinalIgnoreCase)) continue;
                if (System.Math.Abs(DVector3.Dot(planes[pa].Normal, planes[pb].Normal)) < cosEps) continue;
                if (System.Math.Abs(planes[pa].SignedDistance(polys[pb].Corners[0].Position)) > distanceEpsilon) continue;
                var mergedPoly = TryMergePolygons(polys[pa], polys[pb], ca, cb);
                if (mergedPoly == null) continue;
                polys[pa] = mergedPoly;
                alive[pb] = false;
                planes[pa] = DPlane.FromPolygon(mergedPoly.Corners.Select(c => c.Position).ToList());
                merged++;
                didMerge = true;
                changed = true;
                break;
            }
            if (!didMerge) break;
        }
        if (merged == 0) return 0;
        var final = new List<MeshPolygon>();
        for (int i = 0; i < polys.Count; i++) if (alive[i]) final.Add(polys[i]);
        ApplyPolygons(Name, final, 1e-4);
        return merged;
    }

    private static (long, long, long, long, long, long) QKey(DVector3 a, DVector3 b)
    {
        const double q = 1e-4;
        (long, long, long) ka = ((long)System.Math.Round(a.X / q), (long)System.Math.Round(a.Y / q), (long)System.Math.Round(a.Z / q));
        (long, long, long) kb = ((long)System.Math.Round(b.X / q), (long)System.Math.Round(b.Y / q), (long)System.Math.Round(b.Z / q));
        // Undirected key, canonical order.
        bool aFirst = ka.Item1 < kb.Item1 || (ka.Item1 == kb.Item1 && (ka.Item2 < kb.Item2 || (ka.Item2 == kb.Item2 && ka.Item3 <= kb.Item3)));
        return aFirst ? (ka.Item1, ka.Item2, ka.Item3, kb.Item1, kb.Item2, kb.Item3) : (kb.Item1, kb.Item2, kb.Item3, ka.Item1, ka.Item2, ka.Item3);
    }

    private static MeshPolygon? TryMergePolygons(MeshPolygon a, MeshPolygon b, int edgeA, int edgeB)
    {
        // Find the shared edge in opposite directions: A has u->v at edgeA, B must have v->u.
        var ac = a.Corners;
        var bc = b.Corners;
        DVector3 u = ac[edgeA].Position;
        DVector3 v = ac[(edgeA + 1) % ac.Count].Position;
        int bEdge = -1;
        for (int i = 0; i < bc.Count; i++)
        {
            DVector3 p = bc[i].Position, qb = bc[(i + 1) % bc.Count].Position;
            if ((p - v).Length < 1e-3 && (qb - u).Length < 1e-3) { bEdge = i; break; }
        }
        if (bEdge < 0) return null;
        var merged = new List<MeshCorner>();
        // A from v around to u.
        for (int k = 0; k < ac.Count; k++) merged.Add(ac[(edgeA + 1 + k) % ac.Count]);
        // B from just after u around to just before v (u and v are already in the list from A).
        for (int k = 1; k < bc.Count - 1; k++) merged.Add(bc[(bEdge + 1 + k) % bc.Count]);
        // Reject non-simple result (repeated vertex). Edge-adjacent polygons can also share a chain of edges.
        const double q = 1e-3;
        var seen = new HashSet<(long, long, long)>();
        foreach (var c in merged)
        {
            var key = ((long)System.Math.Round(c.Position.X / q), (long)System.Math.Round(c.Position.Y / q), (long)System.Math.Round(c.Position.Z / q));
            if (!seen.Add(key)) return null;
        }
        if (merged.Count < 3) return null;
        // Reject zero-area merges.
        var plane = DPlane.FromPolygon(merged.Select(c => c.Position).ToList());
        if (!plane.IsValid) return null;
        return new MeshPolygon(merged, a.Material, a.SmoothingGroup);
    }

    // ---------------------------------------------------------------------------------------------
    // Plane slicing, clipping and loop cuts
    // ---------------------------------------------------------------------------------------------

    private static MeshPolygon? ClipPolygonToSide(MeshPolygon poly, DPlane plane, bool keepFront, double eps)
    {
        var result = new List<MeshCorner>();
        int n = poly.Corners.Count;
        for (int i = 0; i < n; i++)
        {
            MeshCorner a = poly.Corners[i], b = poly.Corners[(i + 1) % n];
            double da = plane.SignedDistance(a.Position), db = plane.SignedDistance(b.Position);
            bool ina = keepFront ? da >= -eps : da <= eps;
            bool inb = keepFront ? db >= -eps : db <= eps;
            if (ina) result.Add(a);
            bool crosses = keepFront ? (da > eps && db < -eps) || (da < -eps && db > eps)
                                     : (da > eps && db < -eps) || (da < -eps && db > eps);
            if (crosses)
            {
                double t = da / (da - db);
                DVector3 p = DVector3.Lerp(a.Position, b.Position, t);
                Vector2 uv = Vector2.Lerp(a.Uv, b.Uv, (float)t);
                Vector4 color = Vector4.Lerp(a.Color, b.Color, (float)t);
                result.Add(new MeshCorner(p, uv, color));
            }
        }
        // Remove consecutive duplicates.
        for (int i = result.Count - 1; i >= 0 && result.Count > 1; i--)
        {
            int j = (i + result.Count - 1) % result.Count;
            if (i != j && (result[i].Position - result[j].Position).Length < 1e-7) result.RemoveAt(i);
        }
        if (result.Count > 1 && (result[0].Position - result[^1].Position).Length < 1e-7) result.RemoveAt(result.Count - 1);
        if (result.Count < 3) return null;
        return new MeshPolygon(result, poly.Material, poly.SmoothingGroup);
    }

    private static HalfEdgeMesh BuildPieceWithCaps(string name, List<MeshPolygon> polygons, DPlane plane, bool isFrontPiece, bool fillCaps, string? capMaterial, Dictionary<int, string>? sourceFaceMaterial)
    {
        var piece = FromPolygons(name, polygons, 1e-5);
        foreach (var p in polygons) piece.GetOrAddMaterial(p.Material);
        if (!fillCaps || piece.IsEmpty) return piece;

        const double planeEps = 1e-4;
        var segments = new List<(DVector3 start, DVector3 end, string material)>();
        for (int h = 0; h < piece.HalfEdges.Count; h++)
        {
            var he = piece.HalfEdges[h];
            if (he.Twin >= 0) continue;
            DVector3 a = piece.Vertices[he.Origin].Position;
            DVector3 b = piece.Vertices[piece.HalfEdgeDest(h)].Position;
            if (System.Math.Abs(plane.SignedDistance(a)) > planeEps || System.Math.Abs(plane.SignedDistance(b)) > planeEps) continue;
            // Reverse the boundary half-edge to close the hole.
            string mat = capMaterial ?? piece.Materials[piece.Faces[he.Face].Material];
            segments.Add((b, a, mat));
        }
        if (segments.Count == 0) return piece;

        var used = new bool[segments.Count];
        DVector3 capNormal = isFrontPiece ? plane.Flipped().Normal : plane.Normal;
        const double joinEps = 1e-3;
        for (int s = 0; s < segments.Count; s++)
        {
            if (used[s]) continue;
            used[s] = true;
            var loop = new List<DVector3> { segments[s].start };
            DVector3 end = segments[s].end;
            string mat = segments[s].material;
            bool closed = false;
            int guard = 0;
            while (guard++ < segments.Count + 2)
            {
                if ((end - loop[0]).Length < joinEps) { closed = true; break; }
                loop.Add(end);
                int next = -1;
                for (int k = 0; k < segments.Count; k++)
                {
                    if (!used[k] && (segments[k].start - end).Length < joinEps) { next = k; break; }
                }
                if (next < 0) break;
                used[next] = true;
                end = segments[next].end;
            }
            if (!closed || loop.Count < 3) continue;
            DVector3 n = DPlane.FromPolygon(loop).Normal;
            if (DVector3.Dot(n, capNormal) < 0) loop.Reverse();
            var corners = new List<MeshCorner>();
            foreach (var p in loop) corners.Add(PlanarCorner(p, capNormal, 64));
            polygons.Add(new MeshPolygon(corners, mat, 0));
        }
        piece = FromPolygons(name, polygons, 1e-5);
        return piece;
    }

    public PlaneSplitResult SplitByPlane(DPlane plane, bool fillCaps = true, string? capMaterial = null)
    {
        plane = new DPlane(plane.Normal.Normalized(), plane.Dist / System.Math.Max(1e-12, plane.Normal.Length));
        var frontPolys = new List<MeshPolygon>();
        var backPolys = new List<MeshPolygon>();
        const double eps = 1e-5;
        foreach (var poly in ToPolygons())
        {
            bool anyFront = false, anyBack = false;
            foreach (var c in poly.Corners)
            {
                double d = plane.SignedDistance(c.Position);
                if (d > eps) anyFront = true;
                else if (d < -eps) anyBack = true;
            }
            if (!(anyFront && anyBack))
            {
                if (anyBack) backPolys.Add(poly);
                else frontPolys.Add(poly); // fully front or coplanar
                continue;
            }
            var f = ClipPolygonToSide(poly, plane, true, eps);
            var b = ClipPolygonToSide(poly, plane, false, eps);
            if (f != null) frontPolys.Add(f);
            if (b != null) backPolys.Add(b);
        }
        var front = BuildPieceWithCaps(Name + "_front", frontPolys, plane, true, fillCaps, capMaterial, null);
        var back = BuildPieceWithCaps(Name + "_back", backPolys, plane, false, fillCaps, capMaterial, null);
        return new PlaneSplitResult(front, back);
    }

    public HalfEdgeMesh SlicePlane(DPlane plane, bool keepFront = true, bool keepBack = false, bool fillCaps = true, string? capMaterial = null)
    {
        plane = new DPlane(plane.Normal.Normalized(), plane.Dist / System.Math.Max(1e-12, plane.Normal.Length));
        var result = new List<MeshPolygon>();
        const double eps = 1e-5;
        foreach (var poly in ToPolygons())
        {
            bool anyFront = false, anyBack = false;
            foreach (var c in poly.Corners)
            {
                double d = plane.SignedDistance(c.Position);
                if (d > eps) anyFront = true;
                else if (d < -eps) anyBack = true;
            }
            if (!(anyFront && anyBack))
            {
                bool onFront = !anyBack;
                if (keepFront && onFront) result.Add(poly);
                else if (keepBack && !onFront) result.Add(poly);
                continue;
            }
            if (keepFront)
            {
                var f = ClipPolygonToSide(poly, plane, true, eps);
                if (f != null) result.Add(f);
            }
            if (keepBack)
            {
                var b = ClipPolygonToSide(poly, plane, false, eps);
                if (b != null) result.Add(b);
            }
        }
        var piece = FromPolygons(Name, result, 1e-5);
        if (!fillCaps) return piece;
        // For a single kept side, cap through a temporary split call is simpler and guarantees matching normals.
        if (keepFront ^ keepBack)
        {
            var split = SplitByPlane(plane, true, capMaterial);
            return keepFront ? split.Front : split.Back;
        }
        return piece;
    }

    /// <summary>Adds an edge loop by splitting every polygon along the plane without removing either side.</summary>
    public int AddLoopCut(DPlane plane)
    {
        plane = new DPlane(plane.Normal.Normalized(), plane.Dist / System.Math.Max(1e-12, plane.Normal.Length));
        int before = Faces.Count;
        var result = new List<MeshPolygon>();
        const double eps = 1e-5;
        foreach (var poly in ToPolygons())
        {
            bool anyFront = false, anyBack = false;
            foreach (var c in poly.Corners)
            {
                double d = plane.SignedDistance(c.Position);
                if (d > eps) anyFront = true;
                else if (d < -eps) anyBack = true;
            }
            if (anyFront && anyBack)
            {
                var f = ClipPolygonToSide(poly, plane, true, eps);
                var b = ClipPolygonToSide(poly, plane, false, eps);
                if (f != null) result.Add(f);
                if (b != null) result.Add(b);
            }
            else result.Add(poly);
        }
        ApplyPolygons(Name, result, 1e-5);
        return Faces.Count - before;
    }

    /// <summary>Bridges two equal-sized edge loops with quads.</summary>
    public int[] BridgeEdgeLoops(IEnumerable<int> loopAEdges, IEnumerable<int> loopBEdges, string? material = null)
    {
        var a = OrderEdgeLoop(loopAEdges);
        var b = OrderEdgeLoop(loopBEdges);
        if (a.Count < 3 || b.Count < 3 || a.Count != b.Count) return Array.Empty<int>();
        int n = a.Count;
        // Find the rotation and direction of B that minimizes total distance to A.
        double bestCost = double.MaxValue;
        int bestShift = 0; bool bestReverse = false;
        for (int dir = 0; dir < 2; dir++)
        {
            for (int shift = 0; shift < n; shift++)
            {
                double cost = 0;
                for (int i = 0; i < n; i++)
                {
                    int bi = dir == 0 ? (i + shift) % n : (shift - i + n * 2) % n;
                    cost += (Vertices[a[i]].Position - Vertices[b[bi]].Position).LengthSquared;
                }
                if (cost < bestCost) { bestCost = cost; bestShift = shift; bestReverse = dir == 1; }
            }
        }
        var orderedB = new List<int>(n);
        for (int i = 0; i < n; i++)
            orderedB.Add(b[bestReverse ? (bestShift - i + n * 2) % n : (i + bestShift) % n]);

        // Orient quads consistently with faces adjacent to loop A.
        DVector3 referenceNormal = DVector3.Zero;
        foreach (int e in loopAEdges)
        {
            if (e < 0 || e >= Edges.Count) continue;
            int h = Edges[e].HalfEdge;
            referenceNormal += GetFaceNormal(HalfEdges[h].Face);
        }
        var polys = ToPolygons();
        // Use material of the face adjacent to loop A by default.
        string mat = material ?? DefaultMaterial;
        if (material == null && loopAEdges.Any())
        {
            int e0 = loopAEdges.First();
            if (e0 >= 0 && e0 < Edges.Count) mat = Materials[Faces[HalfEdges[Edges[e0].HalfEdge].Face].Material];
        }
        int start = polys.Count;
        int added = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            DVector3 p0 = Vertices[a[i]].Position, p1 = Vertices[a[j]].Position;
            DVector3 q0 = Vertices[orderedB[i]].Position, q1 = Vertices[orderedB[j]].Position;
            DVector3 nrm = DVector3.Cross(p1 - p0, q0 - p0);
            var corners = new List<MeshCorner>
            {
                PlanarCorner(p0, nrm.Normalized(), 64), PlanarCorner(p1, nrm.Normalized(), 64),
                PlanarCorner(q1, nrm.Normalized(), 64), PlanarCorner(q0, nrm.Normalized(), 64)
            };
            if (referenceNormal.LengthSquared > 0.5 && DVector3.Dot(nrm, referenceNormal) < 0) corners.Reverse();
            polys.Add(new MeshPolygon(corners, mat, 0));
            added++;
        }
        ApplyPolygons(Name, polys, 1e-4);
        return Enumerable.Range(start, added).Where(i => i < Faces.Count).ToArray();
    }

    private List<int> OrderEdgeLoop(IEnumerable<int> edgeIds)
    {
        var edges = edgeIds.Where(e => e >= 0 && e < Edges.Count).Distinct().ToList();
        if (edges.Count < 3) return new List<int>();
        var adjacency = new Dictionary<int, List<(int other, int edge)>>();
        foreach (int e in edges)
        {
            int h = Edges[e].HalfEdge;
            int u = HalfEdges[h].Origin, v = HalfEdgeDest(h);
            if (u == v) continue;
            if (!adjacency.TryGetValue(u, out var lu)) adjacency[u] = lu = new List<(int, int)>();
            if (!adjacency.TryGetValue(v, out var lv)) adjacency[v] = lv = new List<(int, int)>();
            lu.Add((v, e)); lv.Add((u, e));
        }
        if (adjacency.Count == 0) return new List<int>();
        int startVertex = adjacency.Keys.First();
        var loop = new List<int> { startVertex };
        var used = new HashSet<int>();
        int cur = startVertex;
        for (int guard = 0; guard < edges.Count + 2; guard++)
        {
            (int other, int edge) next = default;
            bool found = false;
            foreach (var cand in adjacency[cur])
            {
                if (!used.Contains(cand.edge)) { next = cand; found = true; break; }
            }
            if (!found) break;
            used.Add(next.edge);
            if (next.other == startVertex)
            {
                if (used.Count == edges.Count) return loop; // closed
                // hit start too early; pick another path would be needed for figure-eight
                break;
            }
            loop.Add(next.other);
            cur = next.other;
        }
        return loop;
    }

    // ---------------------------------------------------------------------------------------------
    // Selection helpers: edge loops and rings
    // ---------------------------------------------------------------------------------------------

    public List<int> SelectEdgeLoop(int edgeId)
    {
        var result = new HashSet<int>();
        if (edgeId < 0 || edgeId >= Edges.Count) return new List<int>();
        result.Add(edgeId);
        for (int dir = 0; dir < 2; dir++)
        {
            int h0 = Edges[edgeId].HalfEdge;
            int currentEdge = edgeId;
            int curHe = dir == 0 ? h0 : HalfEdges[h0].Twin;
            if (curHe < 0) continue;
            for (int guard = 0; guard < Edges.Count + 2; guard++)
            {
                int v = HalfEdgeDest(curHe);
                int prevVertex = HalfEdges[curHe].Origin;
                var incident = IncidentEdges(v);
                if (incident.Count != 4) break;
                DVector3 incoming = (Vertices[v].Position - Vertices[prevVertex].Position).Normalized();
                int bestEdge = -1; double bestDot = -2;
                foreach (int e in incident)
                {
                    if (e == currentEdge) continue;
                    int hh = Edges[e].HalfEdge;
                    int other = HalfEdges[hh].Origin == v ? HalfEdgeDest(hh) : HalfEdges[hh].Origin;
                    DVector3 dirOut = (Vertices[other].Position - Vertices[v].Position).Normalized();
                    double d = DVector3.Dot(dirOut, incoming);
                    if (d > bestDot) { bestDot = d; bestEdge = e; }
                }
                if (bestEdge < 0 || result.Contains(bestEdge)) break;
                result.Add(bestEdge);
                currentEdge = bestEdge;
                int h = Edges[bestEdge].HalfEdge;
                curHe = HalfEdges[h].Origin == v ? h : HalfEdges[h].Twin;
                if (curHe < 0) break;
            }
        }
        return result.ToList();
    }

    public List<int> SelectEdgeRing(int edgeId)
    {
        var result = new HashSet<int>();
        if (edgeId < 0 || edgeId >= Edges.Count) return new List<int>();
        result.Add(edgeId);
        int startHe = Edges[edgeId].HalfEdge;
        for (int dir = 0; dir < 2; dir++)
        {
            int cur = dir == 0 ? startHe : HalfEdges[startHe].Twin;
            if (cur < 0) continue;
            for (int guard = 0; guard < Edges.Count + 2; guard++)
            {
                int face = HalfEdges[cur].Face;
                var hes = GetFaceHalfEdges(face);
                if (hes.Count != 4) break;
                int pos = hes.IndexOf(cur);
                if (pos < 0) break;
                int oppositeHe = hes[(pos + 2) % 4];
                int oppEdge = HalfEdges[oppositeHe].Edge;
                if (oppEdge == edgeId || !result.Add(oppEdge)) break;
                int twin = HalfEdges[oppositeHe].Twin;
                if (twin < 0) break;
                cur = twin;
            }
        }
        return result.ToList();
    }

    private List<int> IncidentEdges(int vertexId)
    {
        var set = new HashSet<int>();
        foreach (var he in HalfEdges)
            if (he.Origin == vertexId && he.Edge >= 0) set.Add(he.Edge);
        return set.ToList();
    }

    // ---------------------------------------------------------------------------------------------
    // Topology serialization used by .sforge projects
    // ---------------------------------------------------------------------------------------------

    public MeshDto ToDto()
    {
        var dto = new MeshDto { Name = Name };
        foreach (var p in ToPolygons())
        {
            var pd = new PolygonDto { Material = p.Material, SmoothingGroup = p.SmoothingGroup };
            foreach (var c in p.Corners)
            {
                pd.Corners.Add(new CornerDto
                {
                    Position = new[] { c.Position.X, c.Position.Y, c.Position.Z },
                    Uv = new[] { c.Uv.X, c.Uv.Y },
                    Color = new[] { c.Color.X, c.Color.Y, c.Color.Z, c.Color.W },
                });
            }
            dto.Polygons.Add(pd);
        }
        return dto;
    }

    public static HalfEdgeMesh FromDto(MeshDto dto)
    {
        var polys = new List<MeshPolygon>();
        foreach (var pd in dto.Polygons)
        {
            var corners = new List<MeshCorner>();
            foreach (var cd in pd.Corners)
            {
                DVector3 p = cd.Position.Length >= 3 ? new DVector3(cd.Position[0], cd.Position[1], cd.Position[2]) : DVector3.Zero;
                Vector2 uv = cd.Uv.Length >= 2 ? new Vector2((float)cd.Uv[0], (float)cd.Uv[1]) : Vector2.Zero;
                Vector4 col = cd.Color.Length >= 4 ? new Vector4((float)cd.Color[0], (float)cd.Color[1], (float)cd.Color[2], (float)cd.Color[3]) : Vector4.One;
                corners.Add(new MeshCorner(p, uv, col));
            }
            polys.Add(new MeshPolygon(corners, pd.Material, pd.SmoothingGroup));
        }
        return FromPolygons(dto.Name, polys, 1e-5);
    }
}

public sealed class MeshDto
{
    public string Name { get; set; } = "mesh";
    public List<PolygonDto> Polygons { get; set; } = new();
}

public sealed class PolygonDto
{
    public string Material { get; set; } = HalfEdgeMesh.DefaultMaterial;
    public int SmoothingGroup { get; set; }
    public List<CornerDto> Corners { get; set; } = new();
}

public sealed class CornerDto
{
    public double[] Position { get; set; } = Array.Empty<double>();
    public float[] Uv { get; set; } = Array.Empty<float>();
    public float[] Color { get; set; } = Array.Empty<float>();
}
