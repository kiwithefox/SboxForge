using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Mesh;

public sealed class MeshVertex
{
    public int Id { get; internal set; }
    public DVector3 Position;
}

public sealed class MeshHalfEdge
{
    public int Id { get; internal set; }
    public int Origin;
    public int Twin = -1;
    public int Next = -1;
    public int Prev = -1;
    public int Face = -1;
    public int Edge = -1;
    public Vector2 Uv;
    public Vector3 Normal;
    public Vector3 Tangent;
    public Vector4 Color = Vector4.One;
}

public sealed class MeshEdge
{
    public int Id { get; internal set; }
    public int HalfEdge;
}

public sealed class MeshFace
{
    public int Id { get; internal set; }
    public int HalfEdge;
    public int Material;
    public int SmoothingGroup;
}

/// <summary>One polygon corner in a polygon-soup representation.</summary>
public struct MeshCorner
{
    public DVector3 Position;
    public Vector2 Uv;
    public Vector4 Color;
    public Vector3 Normal;
    public Vector3 Tangent;

    public MeshCorner(DVector3 position, Vector2 uv, Vector4? color = null, Vector3 normal = default, Vector3 tangent = default)
    {
        Position = position;
        Uv = uv;
        Color = color ?? Vector4.One;
        Normal = normal;
        Tangent = tangent;
    }
}

/// <summary>A convex or simple polygon with per-corner attributes and a material name.</summary>
public sealed class MeshPolygon
{
    public List<MeshCorner> Corners { get; set; } = new();
    public string Material { get; set; } = HalfEdgeMesh.DefaultMaterial;
    public int SmoothingGroup { get; set; }

    public MeshPolygon() { }

    public MeshPolygon(IEnumerable<MeshCorner> corners, string material, int smoothingGroup = 0)
    {
        Corners = corners.ToList();
        Material = material;
        SmoothingGroup = smoothingGroup;
    }
}

/// <summary>Flattened triangle with per-corner attributes for rendering, baking and export.</summary>
public readonly record struct MeshRenderTriangle(
    DVector3 P0, DVector3 P1, DVector3 P2,
    Vector2 U0, Vector2 U1, Vector2 U2,
    Vector4 C0, Vector4 C1, Vector4 C2,
    Vector3 N0, Vector3 N1, Vector3 N2,
    Vector3 T0, Vector3 T1, Vector3 T2,
    int FaceId, int Material, int SmoothingGroup);

/// <summary>
/// Half-edge topology mesh. Vertices, half-edges, edges and faces use stable integer indices.
/// Half-edges wind counter-clockwise around the face normal (viewed from outside).
/// </summary>
public sealed partial class HalfEdgeMesh
{
    public const string DefaultMaterial = "materials/dev/gray_grid.vmat";

    public string Name { get; set; } = "mesh";
    public List<MeshVertex> Vertices { get; } = new();
    public List<MeshHalfEdge> HalfEdges { get; } = new();
    public List<MeshEdge> Edges { get; } = new();
    public List<MeshFace> Faces { get; } = new();
    // Material palette: only materials actually used by faces (or explicitly added) appear here.
    public List<string> Materials { get; } = new();
    private readonly Dictionary<string, int> _materialLookup = new(StringComparer.OrdinalIgnoreCase);

    public int FaceCount => Faces.Count;
    public int VertexCount => Vertices.Count;
    public int EdgeCount => Edges.Count;
    public bool IsEmpty => Faces.Count == 0;

    public DBounds Bounds
    {
        get
        {
            var b = DBounds.Empty;
            foreach (var v in Vertices) b.Include(v.Position);
            return b;
        }
    }

    public int GetOrAddMaterial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) name = DefaultMaterial;
        name = NormalizeMaterialName(name);
        if (_materialLookup.TryGetValue(name, out int idx)) return idx;
        idx = Materials.Count;
        Materials.Add(name);
        _materialLookup[name] = idx;
        return idx;
    }

    public static string NormalizeMaterialName(string name)
    {
        name = name.Replace('\\', '/').Trim();
        while (name.StartsWith('/')) name = name[1..];
        if (!name.StartsWith("materials/", StringComparison.OrdinalIgnoreCase))
            name = "materials/" + name;
        if (!name.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
            name += ".vmat";
        return name.ToLowerInvariant();
    }

    private void RebuildMaterialLookup()
    {
        _materialLookup.Clear();
        for (int i = 0; i < Materials.Count; i++) _materialLookup[Materials[i]] = i;
        if (Materials.Count == 0)
        {
            Materials.Add(DefaultMaterial);
            _materialLookup[DefaultMaterial] = 0;
        }
    }

    public int HalfEdgeDest(int he) => HalfEdges[HalfEdges[he].Next].Origin;

    public List<int> GetFaceHalfEdges(int faceId)
    {
        var result = new List<int>();
        if (faceId < 0 || faceId >= Faces.Count) return result;
        int start = Faces[faceId].HalfEdge;
        int cur = start;
        int guard = 0;
        do
        {
            result.Add(cur);
            cur = HalfEdges[cur].Next;
            if (++guard > HalfEdges.Count + 1) break;
        } while (cur != start && cur >= 0);
        return result;
    }

    public List<int> GetFaceVertices(int faceId)
    {
        var hes = GetFaceHalfEdges(faceId);
        var list = new List<int>(hes.Count);
        foreach (int h in hes) list.Add(HalfEdges[h].Origin);
        return list;
    }

    public List<int> GetFaceNeighbors(int faceId)
    {
        var result = new HashSet<int>();
        foreach (int h in GetFaceHalfEdges(faceId))
        {
            int t = HalfEdges[h].Twin;
            if (t >= 0 && HalfEdges[t].Face >= 0) result.Add(HalfEdges[t].Face);
        }
        result.Remove(faceId);
        return result.ToList();
    }

    public List<int> GetVertexHalfEdges(int vertexId)
    {
        var result = new List<int>();
        for (int i = 0; i < HalfEdges.Count; i++)
            if (HalfEdges[i].Origin == vertexId) result.Add(i);
        return result;
    }

    public List<int> GetEdgeHalfEdges(int edgeId)
    {
        var result = new List<int>();
        if (edgeId < 0 || edgeId >= Edges.Count) return result;
        int h = Edges[edgeId].HalfEdge;
        if (h < 0) return result;
        result.Add(h);
        if (HalfEdges[h].Twin >= 0) result.Add(HalfEdges[h].Twin);
        return result;
    }

    public List<int> GetFaceEdges(int faceId)
    {
        var result = new List<int>();
        foreach (int h in GetFaceHalfEdges(faceId)) result.Add(HalfEdges[h].Edge);
        return result;
    }

    public DVector3 GetFaceCentroid(int faceId)
    {
        var hes = GetFaceHalfEdges(faceId);
        if (hes.Count == 0) return DVector3.Zero;
        DVector3 sum = DVector3.Zero;
        foreach (int h in hes) sum += Vertices[HalfEdges[h].Origin].Position;
        return sum / hes.Count;
    }

    public DVector3 GetFaceNormal(int faceId)
    {
        var hes = GetFaceHalfEdges(faceId);
        var pts = new List<DVector3>(hes.Count);
        foreach (int h in hes) pts.Add(Vertices[HalfEdges[h].Origin].Position);
        return DPlane.FromPolygon(pts).Normal;
    }

    public double GetFaceArea(int faceId)
    {
        var hes = GetFaceHalfEdges(faceId);
        if (hes.Count < 3) return 0;
        var pts = new List<DVector3>(hes.Count);
        foreach (int h in hes) pts.Add(Vertices[HalfEdges[h].Origin].Position);
        DVector3 sum = DVector3.Zero;
        for (int i = 1; i + 1 < pts.Count; i++)
            sum += DVector3.Cross(pts[i] - pts[0], pts[i + 1] - pts[0]);
        return sum.Length * 0.5;
    }

    public List<MeshPolygon> ToPolygons()
    {
        var result = new List<MeshPolygon>(Faces.Count);
        foreach (var face in Faces)
        {
            var poly = new MeshPolygon { Material = Materials[face.Material], SmoothingGroup = face.SmoothingGroup };
            foreach (int h in GetFaceHalfEdges(face.Id))
            {
                var he = HalfEdges[h];
                poly.Corners.Add(new MeshCorner(Vertices[he.Origin].Position, he.Uv, he.Color, he.Normal, he.Tangent));
            }
            result.Add(poly);
        }
        return result;
    }

    public static HalfEdgeMesh FromPolygons(string name, IEnumerable<MeshPolygon> polygons, double weldTolerance = 5e-4)
    {
        var mesh = new HalfEdgeMesh { Name = name };
        double tol = System.Math.Max(weldTolerance, 0.0);
        double cell = System.Math.Max(tol, 1e-7);
        var buckets = new Dictionary<(long, long, long), List<int>>();

        (long, long, long) CellKey(DVector3 p) => ((long)System.Math.Floor(p.X / cell), (long)System.Math.Floor(p.Y / cell), (long)System.Math.Floor(p.Z / cell));

        int GetOrCreateVertex(DVector3 pos)
        {
            if (tol <= 0)
            {
                mesh.Vertices.Add(new MeshVertex { Id = mesh.Vertices.Count, Position = pos });
                return mesh.Vertices.Count - 1;
            }
            var key = CellKey(pos);
            double tolSq = tol * tol;
            for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
            for (long dz = -1; dz <= 1; dz++)
            {
                if (!buckets.TryGetValue((key.Item1 + dx, key.Item2 + dy, key.Item3 + dz), out var list)) continue;
                foreach (int vi in list)
                {
                    if ((mesh.Vertices[vi].Position - pos).LengthSquared <= tolSq) return vi;
                }
            }
            int id = mesh.Vertices.Count;
            mesh.Vertices.Add(new MeshVertex { Id = id, Position = pos });
            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = new List<int>();
                buckets[key] = bucket;
            }
            bucket.Add(id);
            return id;
        }

        foreach (var poly in polygons)
        {
            if (poly.Corners.Count < 3) continue;
            var keptCorners = new List<MeshCorner>(poly.Corners.Count);
            var keptVerts = new List<int>(poly.Corners.Count);
            foreach (var c in poly.Corners)
            {
                if (!c.Position.IsFinite) continue;
                int vid = GetOrCreateVertex(c.Position);
                if (keptVerts.Count > 0 && keptVerts[^1] == vid) continue;
                keptVerts.Add(vid);
                keptCorners.Add(c);
            }
            // Remove wrap-around duplicate.
            while (keptVerts.Count > 1 && keptVerts[0] == keptVerts[^1])
            {
                keptVerts.RemoveAt(keptVerts.Count - 1);
                keptCorners.RemoveAt(keptCorners.Count - 1);
            }
            if (keptVerts.Count < 3) continue;

            var pts = keptCorners.Select(c => c.Position).ToList();
            var plane = DPlane.FromPolygon(pts);
            if (!plane.IsValid) continue;

            int material = mesh.GetOrAddMaterial(poly.Material);
            int faceId = mesh.Faces.Count;
            var face = new MeshFace { Id = faceId, Material = material, SmoothingGroup = poly.SmoothingGroup };
            mesh.Faces.Add(face);

            int firstHe = mesh.HalfEdges.Count;
            face.HalfEdge = firstHe;
            int count = keptVerts.Count;
            for (int i = 0; i < count; i++)
            {
                mesh.HalfEdges.Add(new MeshHalfEdge
                {
                    Id = firstHe + i,
                    Origin = keptVerts[i],
                    Next = firstHe + ((i + 1) % count),
                    Prev = firstHe + ((i + count - 1) % count),
                    Face = faceId,
                    Uv = keptCorners[i].Uv,
                    Color = keptCorners[i].Color,
                });
            }
        }

        // Pair opposite half-edges to construct edges and twins.
        var unmatched = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < mesh.HalfEdges.Count; i++)
        {
            var he = mesh.HalfEdges[i];
            int u = he.Origin;
            int v = mesh.HalfEdgeDest(i);
            if (u == v) continue;
            var key = u < v ? (u, v) : (v, u);
            int twin = -1;
            if (unmatched.TryGetValue(key, out var candidates))
            {
                for (int k = 0; k < candidates.Count; k++)
                {
                    int cand = candidates[k];
                    var ch = mesh.HalfEdges[cand];
                    if (ch.Twin == -1 && ch.Origin == v && mesh.HalfEdgeDest(cand) == u)
                    {
                        twin = cand;
                        candidates.RemoveAt(k);
                        break;
                    }
                }
            }
            if (twin >= 0)
            {
                int edgeId = mesh.Edges.Count;
                mesh.Edges.Add(new MeshEdge { Id = edgeId, HalfEdge = i });
                he.Twin = twin;
                he.Edge = edgeId;
                var th = mesh.HalfEdges[twin];
                th.Twin = i;
                th.Edge = edgeId;
            }
            else
            {
                if (!unmatched.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    unmatched[key] = list;
                }
                list.Add(i);
            }
        }
        // Unpaired half-edges (open boundaries) still get a unique edge record.
        for (int i = 0; i < mesh.HalfEdges.Count; i++)
        {
            var he = mesh.HalfEdges[i];
            if (he.Edge == -1)
            {
                he.Edge = mesh.Edges.Count;
                mesh.Edges.Add(new MeshEdge { Id = he.Edge, HalfEdge = i });
            }
        }

        mesh.RecalculateNormalsAndTangents();
        return mesh;
    }

    public void RecalculateNormalsAndTangents()
    {
        int faceCount = Faces.Count;
        var faceNormals = new Vector3[faceCount];
        var faceHes = new List<int>[faceCount];
        for (int f = 0; f < faceCount; f++)
        {
            faceHes[f] = GetFaceHalfEdges(f);
            faceNormals[f] = GetFaceNormal(f).ToVector3();
        }

        // Accumulate angle-weighted normals at vertices for smooth faces.
        var accum = new Dictionary<(int vertex, int group), Vector3>();
        for (int f = 0; f < faceCount; f++)
        {
            int sg = Faces[f].SmoothingGroup;
            if (sg == 0) continue;
            Vector3 fn = faceNormals[f];
            var hes = faceHes[f];
            for (int i = 0; i < hes.Count; i++)
            {
                var cur = HalfEdges[hes[i]];
                var next = HalfEdges[hes[(i + 1) % hes.Count]];
                var prev = HalfEdges[hes[(i + hes.Count - 1) % hes.Count]];
                int v = cur.Origin;
                DVector3 p = Vertices[v].Position;
                DVector3 a = (Vertices[prev.Origin].Position - p).Normalized();
                DVector3 b = (Vertices[next.Origin].Position - p).Normalized();
                double angle = System.Math.Acos(DMath.Clamp(DVector3.Dot(a, b), -1, 1));
                if (double.IsNaN(angle)) angle = 0;
                var key = (v, sg);
                accum.TryGetValue(key, out Vector3 existing);
                accum[key] = existing + fn * (float)angle;
            }
        }

        for (int f = 0; f < faceCount; f++)
        {
            int sg = Faces[f].SmoothingGroup;
            Vector3 fn = faceNormals[f];
            if (fn.LengthSquared() < 1e-12f) fn = Vector3.UnitZ;
            var hes = faceHes[f];
            for (int i = 0; i < hes.Count; i++)
            {
                var he = HalfEdges[hes[i]];
                Vector3 n = fn;
                if (sg != 0 && accum.TryGetValue((he.Origin, sg), out Vector3 sum) && sum.LengthSquared() > 1e-12f)
                {
                    n = Vector3.Normalize(sum);
                    // Never let a smooth normal point to the back of its own face.
                    if (Vector3.Dot(n, fn) < 0.05f) n = Vector3.Normalize(n + fn * 0.5f);
                }
                he.Normal = n;
            }
            // Tangents from UV derivatives.
            for (int i = 0; i < hes.Count; i++)
            {
                var cur = HalfEdges[hes[i]];
                var next = HalfEdges[hes[(i + 1) % hes.Count]];
                var prev = HalfEdges[hes[(i + hes.Count - 1) % hes.Count]];
                DVector3 p0 = Vertices[cur.Origin].Position;
                DVector3 p1 = Vertices[next.Origin].Position;
                DVector3 p2 = Vertices[prev.Origin].Position;
                Vector2 uv0 = cur.Uv, uv1 = next.Uv, uv2 = prev.Uv;
                DVector3 e1 = p1 - p0, e2 = p2 - p0;
                Vector2 d1 = uv1 - uv0, d2 = uv2 - uv0;
                double det = (double)d1.X * d2.Y - (double)d2.X * d1.Y;
                Vector3 tangent;
                if (System.Math.Abs(det) > 1e-12)
                {
                    DVector3 t = (e1 * d2.Y - e2 * d1.Y) / det;
                    tangent = t.Normalized().ToVector3();
                }
                else
                {
                    var (u, _) = UvMath.TextureAxesFromNormal(DVector3.From(cur.Normal));
                    tangent = u.ToVector3();
                }
                Vector3 n = cur.Normal;
                tangent -= n * Vector3.Dot(n, tangent);
                if (tangent.LengthSquared() < 1e-10f)
                {
                    Vector3 arbitrary = System.Math.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
                    tangent = Vector3.Cross(arbitrary, n);
                }
                cur.Tangent = Vector3.Normalize(tangent);
            }
        }
    }

    /// <summary>Returns the topology errors found. Empty means the mesh is valid.</summary>
    public List<string> ValidateTopology()
    {
        var errors = new List<string>();
        if (Faces.Count == 0) { errors.Add("Mesh has no faces."); return errors; }
        var seenEdges = new HashSet<int>();
        for (int i = 0; i < Vertices.Count; i++) if (Vertices[i].Id != i) errors.Add($"Vertex {i} has wrong id {Vertices[i].Id}.");
        for (int i = 0; i < Faces.Count; i++)
        {
            var f = Faces[i];
            if (f.Id != i) errors.Add($"Face {i} id mismatch.");
            if (f.Material < 0 || f.Material >= Materials.Count) errors.Add($"Face {i} has invalid material {f.Material}.");
            if (f.HalfEdge < 0 || f.HalfEdge >= HalfEdges.Count) { errors.Add($"Face {i} has invalid half-edge."); continue; }
            int cur = f.HalfEdge;
            int guard = 0;
            do
            {
                if (cur < 0 || cur >= HalfEdges.Count) { errors.Add($"Face {i} loop points to invalid half-edge {cur}."); break; }
                var he = HalfEdges[cur];
                if (he.Face != i) errors.Add($"Half-edge {cur} face mismatch.");
                if (he.Next < 0 || he.Next >= HalfEdges.Count) { errors.Add($"Half-edge {cur} invalid next."); break; }
                if (HalfEdges[he.Next].Prev != cur) errors.Add($"Half-edge {cur} next/prev mismatch.");
                if (he.Origin < 0 || he.Origin >= Vertices.Count) errors.Add($"Half-edge {cur} invalid origin.");
                cur = he.Next;
                if (++guard > HalfEdges.Count + 1) { errors.Add($"Face {i} loop does not close."); break; }
            } while (cur != f.HalfEdge);
        }
        for (int i = 0; i < HalfEdges.Count; i++)
        {
            var he = HalfEdges[i];
            if (he.Id != i) errors.Add($"Half-edge {i} id mismatch.");
            if (he.Face < 0 || he.Face >= Faces.Count) errors.Add($"Half-edge {i} invalid face.");
            if (he.Twin >= 0)
            {
                if (he.Twin >= HalfEdges.Count) { errors.Add($"Half-edge {i} invalid twin."); continue; }
                var tw = HalfEdges[he.Twin];
                if (tw.Twin != i) errors.Add($"Half-edge {i} twin is not symmetric.");
                if (tw.Origin != HalfEdgeDest(i)) errors.Add($"Half-edge {i} twin origins do not match.");
            }
            if (he.Edge < 0 || he.Edge >= Edges.Count) errors.Add($"Half-edge {i} invalid edge {he.Edge}.");
            else if (!seenEdges.Add(he.Edge)) { /* second half-edge shares the edge */ }
        }
        for (int e = 0; e < Edges.Count; e++)
        {
            int h = Edges[e].HalfEdge;
            if (h < 0 || h >= HalfEdges.Count) { errors.Add($"Edge {e} invalid half-edge."); continue; }
            if (HalfEdges[h].Edge != e) errors.Add($"Edge {e} half-edge does not point back.");
        }
        foreach (int e in seenEdges) if (e < 0 || e >= Edges.Count) errors.Add($"Half-edge references missing edge {e}.");
        return errors;
    }

    public HalfEdgeMesh Clone()
    {
        var copy = FromPolygons(Name, ToPolygons(), 0.0);
        // Preserve the full palette even if some materials are unused.
        foreach (string m in Materials) copy.GetOrAddMaterial(m);
        return copy;
    }

    public void ReplaceWith(HalfEdgeMesh other)
    {
        Name = other.Name;
        Vertices.Clear(); Vertices.AddRange(other.Vertices);
        HalfEdges.Clear(); HalfEdges.AddRange(other.HalfEdges);
        Edges.Clear(); Edges.AddRange(other.Edges);
        Faces.Clear(); Faces.AddRange(other.Faces);
        Materials.Clear(); Materials.AddRange(other.Materials);
        RebuildMaterialLookup();
    }

    public void Transform(Func<DVector3, DVector3> fn)
    {
        foreach (var v in Vertices) v.Position = fn(v.Position);
        RecalculateNormalsAndTangents();
    }

    public void Transform(Transform3D transform) => Transform(p => transform.Apply(p));
    public void Translate(DVector3 delta) => Transform(p => p + delta);

    public void ScalePositions(DVector3 pivot, DVector3 scale)
    {
        Transform(p =>
        {
            DVector3 d = p - pivot;
            return pivot + new DVector3(d.X * scale.X, d.Y * scale.Y, d.Z * scale.Z);
        });
    }

    private static float Cross2(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static Vector2 ProjectForTriangulation(DVector3 p, int dropAxis)
    {
        var v = p.ToVector3();
        return dropAxis switch
        {
            0 => new Vector2(v.Y, v.Z),
            1 => new Vector2(v.X, v.Z),
            _ => new Vector2(v.X, v.Y),
        };
    }

    /// <summary>Triangulates one polygon face using ear clipping. Works for convex and concave simple polygons.</summary>
    public List<(int a, int b, int c)> TriangulateFace(int faceId)
    {
        var result = new List<(int, int, int)>();
        var hes = GetFaceHalfEdges(faceId);
        int n = hes.Count;
        if (n < 3) return result;
        if (n == 3)
        {
            result.Add((hes[0], hes[1], hes[2]));
            return result;
        }
        DVector3 normal = GetFaceNormal(faceId);
        Vector3 nf = normal.ToVector3();
        int drop = System.Math.Abs(nf.X) > System.Math.Abs(nf.Y)
            ? (System.Math.Abs(nf.X) > System.Math.Abs(nf.Z) ? 0 : 2)
            : (System.Math.Abs(nf.Y) > System.Math.Abs(nf.Z) ? 1 : 2);

        var pts = new List<Vector2>(n);
        foreach (int h in hes) pts.Add(ProjectForTriangulation(Vertices[HalfEdges[h].Origin].Position, drop));

        // Quick convexity test.
        bool convex = true;
        float orientation = 0;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = pts[i], b = pts[(i + 1) % n], c = pts[(i + 2) % n];
            float cr = Cross2(b - a, c - b);
            if (System.Math.Abs(cr) > 1e-9f)
            {
                if (orientation == 0) orientation = System.Math.Sign(cr);
                else if (System.Math.Sign(cr) != System.Math.Sign(orientation)) { convex = false; break; }
            }
        }
        if (convex || orientation == 0)
        {
            for (int i = 1; i + 1 < n; i++) result.Add((hes[0], hes[i], hes[i + 1]));
            return result;
        }

        var idx = new List<int>(n);
        for (int i = 0; i < n; i++) idx.Add(i);
        int guard = 0;
        while (idx.Count > 3 && guard++ < n * n + 16)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int ia = idx[(i + idx.Count - 1) % idx.Count];
                int ib = idx[i];
                int ic = idx[(i + 1) % idx.Count];
                Vector2 a = pts[ia], b = pts[ib], c = pts[ic];
                float cr = Cross2(b - a, c - b) * orientation;
                if (cr <= 1e-9f) continue;
                bool contains = false;
                for (int j = 0; j < idx.Count; j++)
                {
                    int ip = idx[j];
                    if (ip == ia || ip == ib || ip == ic) continue;
                    Vector2 p = pts[ip];
                    float c1 = Cross2(b - a, p - a) * orientation;
                    float c2 = Cross2(c - b, p - b) * orientation;
                    float c3 = Cross2(a - c, p - c) * orientation;
                    if (c1 >= -1e-9f && c2 >= -1e-9f && c3 >= -1e-9f) { contains = true; break; }
                }
                if (contains) continue;
                result.Add((hes[ia], hes[ib], hes[ic]));
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break;
        }
        if (idx.Count == 3)
        {
            result.Add((hes[idx[0]], hes[idx[1]], hes[idx[2]]));
        }
        else if (idx.Count > 3)
        {
            // Degenerate self-intersecting polygon: fall back to a fan over the remaining vertices.
            for (int i = 1; i + 1 < idx.Count; i++) result.Add((hes[idx[0]], hes[idx[i]], hes[idx[i + 1]]));
        }
        return result;
    }

    public List<MeshRenderTriangle> GetRenderTriangles(Transform3D? transform = null)
    {
        var result = new List<MeshRenderTriangle>();
        Transform3D t = transform ?? Transform3D.Identity;
        bool identity = t.Position == Vector3.Zero && t.Rotation == Quaternion.Identity && t.Scale == Vector3.One;
        foreach (var face in Faces)
        {
            foreach (var (ha, hb, hc) in TriangulateFace(face.Id))
            {
                var a = HalfEdges[ha];
                var b = HalfEdges[hb];
                var c = HalfEdges[hc];
                DVector3 pa = Vertices[a.Origin].Position;
                DVector3 pb = Vertices[b.Origin].Position;
                DVector3 pc = Vertices[c.Origin].Position;
                Vector3 na = a.Normal, nb = b.Normal, nc = c.Normal;
                Vector3 ta = a.Tangent, tb = b.Tangent, tc = c.Tangent;
                if (!identity)
                {
                    pa = t.Apply(pa); pb = t.Apply(pb); pc = t.Apply(pc);
                }
                result.Add(new MeshRenderTriangle(pa, pb, pc, a.Uv, b.Uv, c.Uv, a.Color, b.Color, c.Color,
                    na, nb, nc, ta, tb, tc, face.Id, face.Material, face.SmoothingGroup));
            }
        }
        return result;
    }

    public List<MeshPolygon> GetFacePolygons(IEnumerable<int> faceIds)
    {
        var result = new List<MeshPolygon>();
        foreach (int f in faceIds)
        {
            if (f < 0 || f >= Faces.Count) continue;
            var face = Faces[f];
            var poly = new MeshPolygon { Material = Materials[face.Material], SmoothingGroup = face.SmoothingGroup };
            foreach (int h in GetFaceHalfEdges(f))
            {
                var he = HalfEdges[h];
                poly.Corners.Add(new MeshCorner(Vertices[he.Origin].Position, he.Uv, he.Color, he.Normal, he.Tangent));
            }
            result.Add(poly);
        }
        return result;
    }
}
