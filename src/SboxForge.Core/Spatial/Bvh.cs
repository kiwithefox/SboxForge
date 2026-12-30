using System.Numerics;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Core.Spatial;

public readonly record struct BvhTriangle(DVector3 A, DVector3 B, DVector3 C, int ObjectId, int FaceId, int Material = 0)
{
    public DBounds Bounds
    {
        get
        {
            var b = DBounds.Empty;
            b.Include(A); b.Include(B); b.Include(C);
            return b;
        }
    }

    public DVector3 Centroid => (A + B + C) / 3.0;
}

public readonly record struct BvhHit(double Distance, DVector3 Point, DVector3 Normal, int ObjectId, int FaceId, int TriangleIndex);

/// <summary>
/// Bounding volume hierarchy for frustum culling and sub-millisecond ray picking.
/// Rebuild after edits; leaf buckets and median splits keep build time linear-logarithmic.
/// </summary>
public sealed class Bvh
{
    private struct Node
    {
        public DBounds Bounds;
        public int Left, Right;
        public int Start, Count;
        public bool IsLeaf => Count > 0 || (Left < 0 && Right < 0);
    }

    private BvhTriangle[] _triangles = Array.Empty<BvhTriangle>();
    private Node[] _nodes = Array.Empty<Node>();
    private int _nodeCount;
    private int _maxLeafSize = 4;

    public int TriangleCount => _triangles.Length;
    public int NodeCount => _nodeCount;
    public bool IsBuilt => _nodeCount > 0;
    public DBounds Bounds => _nodeCount > 0 ? _nodes[0].Bounds : DBounds.Empty;

    public void Build(IEnumerable<BvhTriangle> triangles, int maxLeafSize = 4)
    {
        _triangles = triangles.ToArray();
        _maxLeafSize = System.Math.Clamp(maxLeafSize, 1, 32);
        if (_triangles.Length == 0)
        {
            _nodes = Array.Empty<Node>();
            _nodeCount = 0;
            return;
        }
        _nodes = new Node[System.Math.Max(2, _triangles.Length * 2)];
        _nodeCount = 0;
        BuildNode(0, _triangles.Length);
    }

    public void BuildFromMeshes(IEnumerable<(int ObjectId, HalfEdgeMesh Mesh, Transform3D Transform)> meshes, int maxLeafSize = 4)
    {
        var list = new List<BvhTriangle>();
        foreach (var (objectId, mesh, transform) in meshes)
        {
            foreach (var t in mesh.GetRenderTriangles(transform))
                list.Add(new BvhTriangle(t.P0, t.P1, t.P2, objectId, t.FaceId, t.Material));
        }
        Build(list, maxLeafSize);
    }

    public void Clear()
    {
        _triangles = Array.Empty<BvhTriangle>();
        _nodes = Array.Empty<Node>();
        _nodeCount = 0;
    }

    private int BuildNode(int start, int count)
    {
        int nodeIndex = _nodeCount++;
        if (nodeIndex >= _nodes.Length) Array.Resize(ref _nodes, _nodes.Length * 2 + 1);
        var bounds = DBounds.Empty;
        var centroidBounds = DBounds.Empty;
        for (int i = start; i < start + count; i++)
        {
            bounds.Include(_triangles[i].Bounds);
            centroidBounds.Include(_triangles[i].Centroid);
        }
        _nodes[nodeIndex].Bounds = bounds;
        if (count <= _maxLeafSize)
        {
            _nodes[nodeIndex].Start = start;
            _nodes[nodeIndex].Count = count;
            _nodes[nodeIndex].Left = -1;
            _nodes[nodeIndex].Right = -1;
            return nodeIndex;
        }
        DVector3 size = centroidBounds.Size;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : (size.Y >= size.Z ? 1 : 2);
        Comparison<BvhTriangle> cmp = axis switch
        {
            0 => (a, b) => a.Centroid.X.CompareTo(b.Centroid.X),
            1 => (a, b) => a.Centroid.Y.CompareTo(b.Centroid.Y),
            _ => (a, b) => a.Centroid.Z.CompareTo(b.Centroid.Z),
        };
        Array.Sort(_triangles, start, count, Comparer<BvhTriangle>.Create(cmp));
        int mid = count / 2;
        int left = BuildNode(start, mid);
        int right = BuildNode(start + mid, count - mid);
        _nodes[nodeIndex].Left = left;
        _nodes[nodeIndex].Right = right;
        _nodes[nodeIndex].Start = 0;
        _nodes[nodeIndex].Count = 0;
        return nodeIndex;
    }

    private static bool RayIntersectsBounds(DBounds b, DVector3 origin, DVector3 invDir, double maxDist, out double tNear)
    {
        double tmin = 0, tmax = maxDist;
        for (int axis = 0; axis < 3; axis++)
        {
            double o = axis == 0 ? origin.X : (axis == 1 ? origin.Y : origin.Z);
            double d = axis == 0 ? invDir.X : (axis == 1 ? invDir.Y : invDir.Z);
            double min = axis == 0 ? b.Min.X : (axis == 1 ? b.Min.Y : b.Min.Z);
            double max = axis == 0 ? b.Max.X : (axis == 1 ? b.Max.Y : b.Max.Z);
            if (System.Math.Abs(d) < 1e-15)
            {
                if (o < min || o > max) { tNear = 0; return false; }
                continue;
            }
            double t1 = (min - o) * d, t2 = (max - o) * d;
            if (t1 > t2) (t1, t2) = (t2, t1);
            tmin = System.Math.Max(tmin, t1);
            tmax = System.Math.Min(tmax, t2);
            if (tmin > tmax) { tNear = 0; return false; }
        }
        tNear = tmin;
        return true;
    }

    private static bool RayTriangle(DVector3 origin, DVector3 dir, DVector3 a, DVector3 b, DVector3 c, out double t, out DVector3 normal, out double u, out double v)
    {
        DVector3 e1 = b - a, e2 = c - a;
        DVector3 pvec = DVector3.Cross(dir, e2);
        double det = DVector3.Dot(e1, pvec);
        if (System.Math.Abs(det) < 1e-12) { t = 0; normal = default; u = v = 0; return false; }
        double invDet = 1.0 / det;
        DVector3 tvec = origin - a;
        u = DVector3.Dot(tvec, pvec) * invDet;
        if (u < -1e-9 || u > 1 + 1e-9) { t = 0; normal = default; v = 0; return false; }
        DVector3 qvec = DVector3.Cross(tvec, e1);
        v = DVector3.Dot(dir, qvec) * invDet;
        if (v < -1e-9 || u + v > 1 + 1e-9) { t = 0; normal = default; return false; }
        t = DVector3.Dot(e2, qvec) * invDet;
        normal = DVector3.Cross(e1, e2).Normalized();
        return true;
    }

    /// <summary>Returns the nearest triangle hit along the ray, or null. Direction need not be normalized; Distance is in ray-parameter units.</summary>
    public BvhHit? Raycast(DVector3 origin, DVector3 direction, double maxDistance = double.PositiveInfinity, Func<int, bool>? triangleFilter = null)
    {
        if (_nodeCount == 0) return null;
        DVector3 dir = direction;
        double len = dir.Length;
        if (len < 1e-15) return null;
        dir /= len;
        double limit = double.IsPositiveInfinity(maxDistance) ? double.MaxValue : maxDistance * len;
        DVector3 invDir = new(
            System.Math.Abs(dir.X) > 1e-15 ? 1.0 / dir.X : double.PositiveInfinity * System.Math.Sign(dir.X == 0 ? 1 : dir.X),
            System.Math.Abs(dir.Y) > 1e-15 ? 1.0 / dir.Y : double.PositiveInfinity * System.Math.Sign(dir.Y == 0 ? 1 : dir.Y),
            System.Math.Abs(dir.Z) > 1e-15 ? 1.0 / dir.Z : double.PositiveInfinity * System.Math.Sign(dir.Z == 0 ? 1 : dir.Z));

        BvhHit? best = null;
        double bestT = limit;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int ni = stack[--sp];
            ref readonly Node n = ref _nodes[ni];
            if (!RayIntersectsBounds(n.Bounds, origin, invDir, bestT, out double tNear) || tNear > bestT) continue;
            if (n.Left < 0 && n.Right < 0)
            {
                for (int i = n.Start; i < n.Start + n.Count; i++)
                {
                    var tri = _triangles[i];
                    if (triangleFilter != null && !triangleFilter(tri.ObjectId)) continue;
                    if (!RayTriangle(origin, dir, tri.A, tri.B, tri.C, out double t, out DVector3 normal, out double u, out double v)) continue;
                    if (t < -1e-9 || t > bestT) continue;
                    if (t < 0) t = 0;
                    bestT = t;
                    best = new BvhHit(t / len, origin + dir * (t / len), normal, tri.ObjectId, tri.FaceId, i);
                }
            }
            else
            {
                // Push the farther child first so the nearer one is processed first (stack is LIFO).
                int l = n.Left, r = n.Right;
                bool lHit = RayIntersectsBounds(_nodes[l].Bounds, origin, invDir, bestT, out double tl);
                bool rHit = RayIntersectsBounds(_nodes[r].Bounds, origin, invDir, bestT, out double tr);
                if (lHit && rHit)
                {
                    if (tl < tr) { if (sp < stack.Length) stack[sp++] = r; if (sp < stack.Length) stack[sp++] = l; }
                    else { if (sp < stack.Length) stack[sp++] = l; if (sp < stack.Length) stack[sp++] = r; }
                }
                else if (lHit) { if (sp < stack.Length) stack[sp++] = l; }
                else if (rHit) { if (sp < stack.Length) stack[sp++] = r; }
            }
        }
        return best;
    }

    public List<int> QueryAabb(DBounds box)
    {
        var result = new List<int>();
        if (_nodeCount == 0) return result;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int ni = stack[--sp];
            ref readonly Node n = ref _nodes[ni];
            if (!n.Bounds.Intersects(box)) continue;
            if (n.Left < 0 && n.Right < 0)
            {
                for (int i = n.Start; i < n.Start + n.Count; i++)
                    if (_triangles[i].Bounds.Intersects(box)) result.Add(i);
            }
            else
            {
                if (sp < stack.Length) stack[sp++] = n.Left;
                if (sp < stack.Length) stack[sp++] = n.Right;
            }
        }
        return result;
    }

    /// <summary>Returns distinct object IDs whose bounds intersect the frustum.</summary>
    public HashSet<int> QueryFrustumObjects(Frustum frustum)
    {
        var result = new HashSet<int>();
        if (_nodeCount == 0) return result;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int ni = stack[--sp];
            ref readonly Node n = ref _nodes[ni];
            if (!frustum.Intersects(n.Bounds.ToBoundingBox())) continue;
            if (n.Left < 0 && n.Right < 0)
            {
                for (int i = n.Start; i < n.Start + n.Count; i++) result.Add(_triangles[i].ObjectId);
            }
            else
            {
                if (sp < stack.Length) stack[sp++] = n.Left;
                if (sp < stack.Length) stack[sp++] = n.Right;
            }
        }
        return result;
    }

    public List<int> QueryFrustumTriangles(Frustum frustum)
    {
        var result = new List<int>();
        if (_nodeCount == 0) return result;
        Span<int> stack = stackalloc int[128];
        int sp = 0;
        stack[sp++] = 0;
        while (sp > 0)
        {
            int ni = stack[--sp];
            ref readonly Node n = ref _nodes[ni];
            if (!frustum.Intersects(n.Bounds.ToBoundingBox())) continue;
            if (n.Left < 0 && n.Right < 0)
            {
                for (int i = n.Start; i < n.Start + n.Count; i++) result.Add(i);
            }
            else
            {
                if (sp < stack.Length) stack[sp++] = n.Left;
                if (sp < stack.Length) stack[sp++] = n.Right;
            }
        }
        return result;
    }
}
