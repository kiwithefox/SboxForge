using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Mesh;

/// <summary>Double precision BSP-based constructive solid geometry for general closed meshes.</summary>
public static class CsgSolver
{
    private const double Eps = 1e-5;

    public static HalfEdgeMesh Union(HalfEdgeMesh a, HalfEdgeMesh b, string name = "csg_union") => Solve(a, b, name, CsgOperation.Union);
    public static HalfEdgeMesh Subtract(HalfEdgeMesh a, HalfEdgeMesh b, string name = "csg_subtract") => Solve(a, b, name, CsgOperation.Subtract);
    public static HalfEdgeMesh Intersect(HalfEdgeMesh a, HalfEdgeMesh b, string name = "csg_intersect") => Solve(a, b, name, CsgOperation.Intersect);

    private enum CsgOperation { Union, Subtract, Intersect }

    private static HalfEdgeMesh Solve(HalfEdgeMesh a, HalfEdgeMesh b, string name, CsgOperation op)
    {
        if (a.IsEmpty && b.IsEmpty) return new HalfEdgeMesh { Name = name };
        if (b.IsEmpty)
        {
            if (op == CsgOperation.Intersect) return new HalfEdgeMesh { Name = name };
            return a.Clone();
        }
        if (a.IsEmpty)
        {
            if (op == CsgOperation.Union) return b.Clone();
            return new HalfEdgeMesh { Name = name };
        }
        var nodeA = new BspNode(ToCsg(a));
        var nodeB = new BspNode(ToCsg(b));
        List<CsgPolygon> result = op switch
        {
            CsgOperation.Union => UnionPolygons(nodeA, nodeB),
            CsgOperation.Subtract => SubtractPolygons(nodeA, nodeB),
            _ => IntersectPolygons(nodeA, nodeB),
        };
        return FromCsg(result, name);
    }

    private static List<CsgPolygon> UnionPolygons(BspNode a, BspNode b)
    {
        a.ClipTo(b);
        b.ClipTo(a);
        b.Invert();
        b.ClipTo(a);
        b.Invert();
        a.Build(b.AllPolygons());
        return a.AllPolygons();
    }

    private static List<CsgPolygon> SubtractPolygons(BspNode a, BspNode b)
    {
        a.Invert();
        a.ClipTo(b);
        b.ClipTo(a);
        b.Invert();
        b.ClipTo(a);
        b.Invert();
        a.Build(b.AllPolygons());
        a.Invert();
        return a.AllPolygons();
    }

    private static List<CsgPolygon> IntersectPolygons(BspNode a, BspNode b)
    {
        a.Invert();
        b.ClipTo(a);
        b.Invert();
        a.ClipTo(b);
        b.ClipTo(a);
        a.Build(b.AllPolygons());
        a.Invert();
        return a.AllPolygons();
    }

    private static List<CsgPolygon> ToCsg(HalfEdgeMesh mesh)
    {
        var result = new List<CsgPolygon>();
        foreach (var face in mesh.Faces)
        {
            string mat = mesh.Materials[face.Material];
            foreach (var (ha, hb, hc) in mesh.TriangulateFace(face.Id))
            {
                var a = mesh.HalfEdges[ha];
                var b = mesh.HalfEdges[hb];
                var c = mesh.HalfEdges[hc];
                DVector3 pa = mesh.Vertices[a.Origin].Position;
                DVector3 pb = mesh.Vertices[b.Origin].Position;
                DVector3 pc = mesh.Vertices[c.Origin].Position;
                var plane = DPlane.FromPoints(pa, pb, pc);
                if (!plane.IsValid) continue;
                var poly = new CsgPolygon(plane, mat, face.SmoothingGroup)
                {
                    Vertices =
                    {
                        new CsgVertex(pa, a.Uv, a.Color),
                        new CsgVertex(pb, b.Uv, b.Color),
                        new CsgVertex(pc, c.Uv, c.Color),
                    }
                };
                result.Add(poly);
            }
        }
        return result;
    }

    private static HalfEdgeMesh FromCsg(List<CsgPolygon> polygons, string name)
    {
        var meshPolys = new List<MeshPolygon>(polygons.Count);
        foreach (var p in polygons)
        {
            if (p.Vertices.Count < 3) continue;
            var corners = new List<MeshCorner>(p.Vertices.Count);
            foreach (var v in p.Vertices) corners.Add(new MeshCorner(v.Position, v.Uv, v.Color));
            meshPolys.Add(new MeshPolygon(corners, p.Material));
        }
        return HalfEdgeMesh.FromPolygons(name, meshPolys, 1e-3);
    }

    private struct CsgVertex
    {
        public DVector3 Position;
        public Vector2 Uv;
        public Vector4 Color;

        public CsgVertex(DVector3 position, Vector2 uv, Vector4 color)
        {
            Position = position;
            Uv = uv;
            Color = color;
        }

        public static CsgVertex Lerp(CsgVertex a, CsgVertex b, double t) => new(
            DVector3.Lerp(a.Position, b.Position, t),
            Vector2.Lerp(a.Uv, b.Uv, (float)t),
            Vector4.Lerp(a.Color, b.Color, (float)t));
    }

    private sealed class CsgPolygon
    {
        public List<CsgVertex> Vertices = new();
        public DPlane Plane;
        public string Material;
        public int SmoothingGroup;

        public CsgPolygon(DPlane plane, string material, int smoothingGroup)
        {
            Plane = plane;
            Material = material;
            SmoothingGroup = smoothingGroup;
        }

        public CsgPolygon Clone()
        {
            var p = new CsgPolygon(Plane, Material, SmoothingGroup);
            p.Vertices.AddRange(Vertices);
            return p;
        }

        public void Flip()
        {
            Vertices.Reverse();
            Plane = Plane.Flipped();
        }
    }

    private static void SplitPolygon(DPlane plane, CsgPolygon poly, List<CsgPolygon> coplanarFront, List<CsgPolygon> coplanarBack, List<CsgPolygon> front, List<CsgPolygon> back)
    {
        const int Coplanar = 0, Front = 1, Back = 2, Spanning = 3;
        int polygonType = 0;
        var types = new int[poly.Vertices.Count];
        for (int i = 0; i < poly.Vertices.Count; i++)
        {
            double d = plane.SignedDistance(poly.Vertices[i].Position);
            int t = d < -Eps ? Back : (d > Eps ? Front : Coplanar);
            polygonType |= t;
            types[i] = t;
        }
        switch (polygonType)
        {
            case Coplanar:
                if (DVector3.Dot(plane.Normal, poly.Plane.Normal) > 0) coplanarFront.Add(poly);
                else coplanarBack.Add(poly);
                break;
            case Front:
                front.Add(poly);
                break;
            case Back:
                back.Add(poly);
                break;
            default:
            {
                var f = new List<CsgVertex>();
                var b = new List<CsgVertex>();
                int n = poly.Vertices.Count;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    int ti = types[i], tj = types[j];
                    CsgVertex vi = poly.Vertices[i], vj = poly.Vertices[j];
                    if (ti != Back) f.Add(vi);
                    if (ti != Front) b.Add(vi);
                    if ((ti | tj) == Spanning)
                    {
                        double denom = DVector3.Dot(plane.Normal, vj.Position - vi.Position);
                        double t = System.Math.Abs(denom) > 1e-15 ? (plane.Dist - DVector3.Dot(plane.Normal, vi.Position)) / denom : 0.5;
                        t = DMath.Clamp01(t);
                        CsgVertex v = CsgVertex.Lerp(vi, vj, t);
                        f.Add(v);
                        b.Add(v);
                    }
                }
                if (f.Count >= 3)
                {
                    var fp = new CsgPolygon(poly.Plane, poly.Material, poly.SmoothingGroup);
                    fp.Vertices = f;
                    // Recompute the plane for robustness after multiple splits.
                    var pl = DPlane.FromPolygon(f.Select(v => v.Position).ToList());
                    if (pl.IsValid && DVector3.Dot(pl.Normal, poly.Plane.Normal) > 0) fp.Plane = pl;
                    front.Add(fp);
                }
                if (b.Count >= 3)
                {
                    var bp = new CsgPolygon(poly.Plane, poly.Material, poly.SmoothingGroup);
                    bp.Vertices = b;
                    var pl = DPlane.FromPolygon(b.Select(v => v.Position).ToList());
                    if (pl.IsValid && DVector3.Dot(pl.Normal, poly.Plane.Normal) > 0) bp.Plane = pl;
                    back.Add(bp);
                }
                break;
            }
        }
    }

    private sealed class BspNode
    {
        public DPlane? Plane;
        public BspNode? Front;
        public BspNode? Back;
        public List<CsgPolygon> Polygons = new();

        public BspNode() { }
        public BspNode(List<CsgPolygon> polygons) => Build(polygons);

        public void Invert()
        {
            for (int i = 0; i < Polygons.Count; i++) Polygons[i].Flip();
            if (Plane.HasValue) Plane = Plane.Value.Flipped();
            Front?.Invert();
            Back?.Invert();
            (Front, Back) = (Back, Front);
        }

        public List<CsgPolygon> ClipPolygons(List<CsgPolygon> polygons)
        {
            if (!Plane.HasValue)
            {
                var copy = new List<CsgPolygon>(polygons.Count);
                foreach (var p in polygons) copy.Add(p.Clone());
                return copy;
            }
            var front = new List<CsgPolygon>();
            var back = new List<CsgPolygon>();
            foreach (var p in polygons)
                SplitPolygon(Plane.Value, p, front, back, front, back);
            if (Front != null) front = Front.ClipPolygons(front);
            if (Back != null) back = Back.ClipPolygons(back);
            else back.Clear();
            front.AddRange(back);
            return front;
        }

        public void ClipTo(BspNode other)
        {
            Polygons = other.ClipPolygons(Polygons);
            Front?.ClipTo(other);
            Back?.ClipTo(other);
        }

        public List<CsgPolygon> AllPolygons()
        {
            var result = new List<CsgPolygon>(Polygons);
            if (Front != null) result.AddRange(Front.AllPolygons());
            if (Back != null) result.AddRange(Back.AllPolygons());
            return result;
        }

        public void Build(List<CsgPolygon> polygons)
        {
            if (polygons.Count == 0) return;
            if (!Plane.HasValue)
            {
                // Pick a stable split plane near the middle of the list to keep the tree balanced for box-like data.
                Plane = polygons[polygons.Count / 2].Plane;
            }
            var front = new List<CsgPolygon>();
            var back = new List<CsgPolygon>();
            foreach (var p in polygons)
                SplitPolygon(Plane.Value, p, Polygons, Polygons, front, back);
            if (front.Count > 0)
            {
                Front ??= new BspNode();
                Front.Build(front);
            }
            if (back.Count > 0)
            {
                Back ??= new BspNode();
                Back.Build(back);
            }
        }
    }
}
