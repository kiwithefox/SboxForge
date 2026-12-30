using SboxForge.Core.Math;

namespace SboxForge.Core.Mesh;

/// <summary>Brush modes for <see cref="MeshSculpt"/>.</summary>
public enum SculptMode
{
    Raise,
    Lower,
    Smooth,
    Flatten,
}

/// <summary>
/// Vertex sculpting for any <see cref="HalfEdgeMesh"/> (terrain displacements included). Vertices that share a position
/// are welded into one group before they move, so meshes whose faces hold separate vertices (for example after
/// <see cref="HalfEdgeMesh.Clone"/>) stay watertight while they are sculpted.
/// </summary>
public static class MeshSculpt
{
    public const double DefaultWeldTolerance = 1e-3;

    /// <summary>Brush weight at <paramref name="distance"/> from the center: 1 at the center, 0 at the radius edge.</summary>
    public static double Falloff(double distance, double radius)
    {
        if (!(radius > 1e-9) || distance >= radius) return 0.0;
        if (distance <= 0.0) return 1.0;
        double t = 1.0 - distance / radius;
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// Applies one sculpt dab in mesh-local space and returns the number of vertices whose position changed.
    /// </summary>
    /// <param name="mesh">Mesh to sculpt; its normals and tangents are recalculated when anything moves.</param>
    /// <param name="center">Brush center in mesh-local space (usually the surface point under the mouse).</param>
    /// <param name="up">Direction in mesh-local space: the push axis for Raise/Lower and the plane normal for Flatten.</param>
    /// <param name="radius">Brush radius in mesh-local units.</param>
    /// <param name="amount">
    /// Raise / Lower: peak displacement at the brush center in mesh-local units.
    /// Smooth / Flatten: blend factor per dab, clamped to 0..1.
    /// </param>
    /// <param name="mode">Brush mode.</param>
    /// <param name="weldTolerance">Vertices closer than this distance share one welded position group.</param>
    public static int Apply(HalfEdgeMesh mesh, DVector3 center, DVector3 up, double radius, double amount, SculptMode mode,
        double weldTolerance = DefaultWeldTolerance)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Count == 0 || !(radius > 1e-9) || !center.IsFinite) return 0;
        DVector3 dir = up.Normalized();
        if (dir.LengthSquared < 0.5) dir = DVector3.UnitZ;
        if (mode is SculptMode.Smooth or SculptMode.Flatten) amount = DMath.Clamp(amount, 0.0, 1.0);
        if (amount == 0.0) return 0;

        int[] groupOf = BuildGroups(mesh, weldTolerance, out DVector3[] position, out int groupCount);
        var weight = new double[groupCount];
        bool any = false;
        for (int g = 0; g < groupCount; g++)
        {
            double w = Falloff((position[g] - center).Length, radius);
            weight[g] = w;
            if (w > 0.0) any = true;
        }
        if (!any) return 0;

        var delta = new DVector3[groupCount];
        if (mode == SculptMode.Smooth)
        {
            // Topological neighbours between welded position groups, so welding never invents adjacency.
            var neighbours = new List<int>[groupCount];
            for (int g = 0; g < groupCount; g++) neighbours[g] = new List<int>();
            var seen = new HashSet<long>();
            int heCount = mesh.HalfEdges.Count;
            for (int h = 0; h < heCount; h++)
            {
                var he = mesh.HalfEdges[h];
                if (he.Next < 0 || he.Next >= heCount) continue;
                int origin = he.Origin, dest = mesh.HalfEdges[he.Next].Origin;
                if (origin < 0 || origin >= mesh.Vertices.Count || dest < 0 || dest >= mesh.Vertices.Count) continue;
                int a = groupOf[origin], b = groupOf[dest];
                if (a == b) continue;
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (!seen.Add(key)) continue;
                neighbours[a].Add(b);
                neighbours[b].Add(a);
            }
            for (int g = 0; g < groupCount; g++)
            {
                if (weight[g] <= 0.0 || neighbours[g].Count == 0) continue;
                DVector3 sum = DVector3.Zero;
                foreach (int n in neighbours[g]) sum += position[n];
                DVector3 average = sum / neighbours[g].Count;
                delta[g] = (average - position[g]) * (amount * weight[g]);
            }
        }
        else if (mode == SculptMode.Flatten)
        {
            double plane = DVector3.Dot(center, dir);
            for (int g = 0; g < groupCount; g++)
            {
                if (weight[g] <= 0.0) continue;
                double signed = DVector3.Dot(position[g], dir) - plane;
                delta[g] = dir * (-signed * amount * weight[g]);
            }
        }
        else
        {
            double sign = mode == SculptMode.Lower ? -1.0 : 1.0;
            for (int g = 0; g < groupCount; g++)
            {
                if (weight[g] <= 0.0) continue;
                delta[g] = dir * (sign * amount * weight[g]);
            }
        }

        int moved = 0;
        for (int v = 0; v < mesh.Vertices.Count; v++)
        {
            int g = groupOf[v];
            if (weight[g] <= 0.0) continue;
            DVector3 d = delta[g];
            if (d.LengthSquared <= 1e-24) continue;
            mesh.Vertices[v].Position += d;
            moved++;
        }
        if (moved > 0) mesh.RecalculateNormalsAndTangents();
        return moved;
    }

    /// <summary>Groups vertices that share a position (within <paramref name="tolerance"/>) and returns the group index per vertex.</summary>
    private static int[] BuildGroups(HalfEdgeMesh mesh, double tolerance, out DVector3[] positions, out int count)
    {
        int n = mesh.Vertices.Count;
        var groupOf = new int[n];
        var reps = new List<DVector3>(n);
        double tol = System.Math.Max(0.0, tolerance);
        if (tol <= 0.0)
        {
            for (int i = 0; i < n; i++) { groupOf[i] = reps.Count; reps.Add(mesh.Vertices[i].Position); }
            positions = reps.ToArray();
            count = reps.Count;
            return groupOf;
        }
        double tolSq = tol * tol;
        var buckets = new Dictionary<(long, long, long), List<int>>();
        for (int i = 0; i < n; i++)
        {
            DVector3 p = mesh.Vertices[i].Position;
            int found = -1;
            if (p.IsFinite)
            {
                long cx = (long)System.Math.Floor(p.X / tol), cy = (long)System.Math.Floor(p.Y / tol), cz = (long)System.Math.Floor(p.Z / tol);
                for (long dx = -1; dx <= 1 && found < 0; dx++)
                for (long dy = -1; dy <= 1 && found < 0; dy++)
                for (long dz = -1; dz <= 1 && found < 0; dz++)
                {
                    if (!buckets.TryGetValue((cx + dx, cy + dy, cz + dz), out var list)) continue;
                    foreach (int g in list)
                    {
                        if ((reps[g] - p).LengthSquared <= tolSq) { found = g; break; }
                    }
                }
                if (found < 0)
                {
                    found = reps.Count;
                    reps.Add(p);
                    var key = (cx, cy, cz);
                    if (!buckets.TryGetValue(key, out var bucket)) { bucket = new List<int>(); buckets[key] = bucket; }
                    bucket.Add(found);
                }
            }
            else
            {
                found = reps.Count;
                reps.Add(p);
            }
            groupOf[i] = found;
        }
        positions = reps.ToArray();
        count = reps.Count;
        return groupOf;
    }
}
