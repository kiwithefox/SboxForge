using System.Numerics;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;

namespace SboxForge.Tests;

public class SculptTests
{
    /// <summary>Builds an n x n vertex grid in the XY plane; each cell is split into two triangles.</summary>
    private static HalfEdgeMesh Grid(int n, double spacing, Func<int, int, double>? height = null)
    {
        var polygons = new List<MeshPolygon>();
        DVector3 P(int x, int y) => new(x * spacing, y * spacing, height?.Invoke(x, y) ?? 0.0);
        for (int y = 0; y < n - 1; y++)
        {
            for (int x = 0; x < n - 1; x++)
            {
                DVector3 a = P(x, y), b = P(x + 1, y), c = P(x + 1, y + 1), d = P(x, y + 1);
                MeshCorner Corner(DVector3 p) => new(p, new Vector2((float)p.X / 64f, (float)p.Y / 64f));
                polygons.Add(new MeshPolygon(new[] { Corner(a), Corner(b), Corner(c) }, "materials/test/terrain.vmat", 1));
                polygons.Add(new MeshPolygon(new[] { Corner(a), Corner(c), Corner(d) }, "materials/test/terrain.vmat", 1));
            }
        }
        return HalfEdgeMesh.FromPolygons("test_grid", polygons, 1e-4);
    }

    private static DVector3 HighestAt(HalfEdgeMesh mesh, double x, double y)
    {
        DVector3 best = default;
        double bestDist = double.MaxValue;
        foreach (var v in mesh.Vertices)
        {
            double d = (v.Position.X - x) * (v.Position.X - x) + (v.Position.Y - y) * (v.Position.Y - y);
            if (d < bestDist) { bestDist = d; best = v.Position; }
        }
        return best;
    }

    [Fact]
    public void Falloff_IsOneAtCenterZeroAtEdgeAndMonotonic()
    {
        Assert.Equal(1.0, MeshSculpt.Falloff(0, 10));
        Assert.Equal(0.0, MeshSculpt.Falloff(10, 10));
        Assert.Equal(0.0, MeshSculpt.Falloff(14, 10));
        Assert.Equal(0.5, MeshSculpt.Falloff(5, 10), 6);
        Assert.True(MeshSculpt.Falloff(2, 10) > MeshSculpt.Falloff(5, 10));
        Assert.True(MeshSculpt.Falloff(5, 10) > MeshSculpt.Falloff(8, 10));
    }

    [Fact]
    public void Raise_MovesCenterUpWithSmoothFalloff_AndLeavesFarVerticesAlone()
    {
        var mesh = Grid(9, 16); // 0..128 in X and Y
        var center = new DVector3(64, 64, 0);
        int moved = MeshSculpt.Apply(mesh, center, DVector3.UnitZ, 48, 8, SculptMode.Raise);

        Assert.True(moved > 0);
        DVector3 c = HighestAt(mesh, 64, 64);
        Assert.Equal(8.0, c.Z, 6);
        DVector3 near = HighestAt(mesh, 80, 64); // 16 away
        DVector3 far = HighestAt(mesh, 64, 112); // 48 away = radius edge
        Assert.True(near.Z > 0 && near.Z < 8);
        Assert.Equal(0.0, far.Z, 9);
        Assert.Equal(0.0, HighestAt(mesh, 0, 0).Z, 9); // untouched corner
    }

    [Fact]
    public void Lower_MovesSurfaceDown()
    {
        var mesh = Grid(9, 16);
        MeshSculpt.Apply(mesh, new DVector3(64, 64, 0), DVector3.UnitZ, 48, 6, SculptMode.Lower);
        Assert.Equal(-6.0, HighestAt(mesh, 64, 64).Z, 6);
        Assert.Equal(0.0, HighestAt(mesh, 16, 16).Z, 9);
    }

    [Fact]
    public void Apply_OutsideRadiusOrZeroRadius_ReturnsZero()
    {
        var mesh = Grid(5, 16);
        Assert.Equal(0, MeshSculpt.Apply(mesh, new DVector3(-500, -500, 0), DVector3.UnitZ, 32, 5, SculptMode.Raise));
        Assert.Equal(0, MeshSculpt.Apply(mesh, new DVector3(32, 32, 0), DVector3.UnitZ, 0, 5, SculptMode.Raise));
        Assert.Equal(0, MeshSculpt.Apply(mesh, new DVector3(32, 32, 0), DVector3.UnitZ, 32, 0, SculptMode.Raise));
        Assert.Equal(0.0, HighestAt(mesh, 32, 32).Z, 9);
    }

    [Fact]
    public void Apply_OnClonedMesh_KeepsWeldedSeamsTogether()
    {
        var grid = Grid(9, 16);
        var mesh = grid.Clone(); // Clone unwelds: every triangle corner is its own vertex
        Assert.True(mesh.Vertices.Count > grid.Vertices.Count);

        var before = mesh.Vertices.Select(v => v.Position).ToArray();
        var center = new DVector3(64, 64, 0);
        int moved = MeshSculpt.Apply(mesh, center, DVector3.UnitZ, 48, 8, SculptMode.Raise);
        Assert.True(moved > grid.Vertices.Count / 4);

        // Vertices that started at the same position must still be at the same position (no cracks at seams).
        var groups = new Dictionary<(long, long, long), List<int>>();
        for (int i = 0; i < before.Length; i++)
        {
            var key = ((long)System.Math.Round(before[i].X * 1000), (long)System.Math.Round(before[i].Y * 1000), (long)System.Math.Round(before[i].Z * 1000));
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<int>();
            list.Add(i);
        }
        Assert.Contains(groups.Values, g => g.Count > 1); // the unwelded clone really has seams
        foreach (var group in groups.Values)
        {
            DVector3 first = mesh.Vertices[group[0]].Position;
            foreach (int i in group)
            {
                DVector3 p = mesh.Vertices[i].Position;
                Assert.True((p - first).Length < 1e-6, $"seam split: {first} vs {p}");
            }
        }
        // The cloned grid sculpts to the same peak as the welded grid.
        Assert.Equal(8.0, HighestAt(mesh, 64, 64).Z, 4);
    }

    [Fact]
    public void Smooth_LowersASpikeTowardItsNeighbours()
    {
        var mesh = Grid(9, 16, (x, y) => x == 4 && y == 4 ? 32.0 : 0.0);
        Assert.Equal(32.0, HighestAt(mesh, 64, 64).Z, 6);

        int moved = MeshSculpt.Apply(mesh, new DVector3(64, 64, 32), DVector3.UnitZ, 48, 0.5, SculptMode.Smooth);
        Assert.True(moved > 0);
        double peak = HighestAt(mesh, 64, 64).Z;
        Assert.True(peak < 32.0 && peak > 0.0, $"peak after smoothing was {peak}");
        // Neighbours of the spike rise slightly while the spike falls.
        Assert.True(HighestAt(mesh, 80, 64).Z > 0.0);
        Assert.Equal(0.0, HighestAt(mesh, 0, 0).Z, 9);
        // Smooth never overshoots the neighbour average: one dab moves the spike halfway at weight 1.
        Assert.Equal(16.0, peak, 4);
    }

    [Fact]
    public void Flatten_PullsSurfaceTowardTheBrushPlane()
    {
        var mesh = Grid(9, 16, (x, y) => (x == 4 && y == 4) ? 40.0 : ((x + y) % 2 == 0 ? 6.0 : -2.0));
        var brushCenter = new DVector3(64, 64, 10);
        int moved = MeshSculpt.Apply(mesh, brushCenter, DVector3.UnitZ, 48, 0.5, SculptMode.Flatten);
        Assert.True(moved > 0);
        // Falloff uses the 3D distance to the brush center (64,64,10): the spike at (64,64,40) is 30 away,
        // so it gets weight falloff(30,48) = 0.31640625 and moves 30 * 0.5 * 0.31640625 = 4.74609375 down.
        Assert.Equal(35.2539, HighestAt(mesh, 64, 64).Z, 3);
        // A low vertex at (80,64,-2) is 20 away: weight falloff(20,48) = 0.6238426, so it rises 12 * 0.5 * 0.6238426.
        Assert.Equal(1.7431, HighestAt(mesh, 80, 64).Z, 3);
        // Outside the radius nothing changes.
        Assert.Equal(6.0, HighestAt(mesh, 0, 0).Z, 6);
    }

    [Fact]
    public void Apply_RecalculatesNormalsOfMovedSurface()
    {
        var mesh = Grid(9, 16);
        MeshSculpt.Apply(mesh, new DVector3(64, 64, 0), DVector3.UnitZ, 48, 16, SculptMode.Raise);
        // A raised bump is no longer flat: some corner normal must tilt away from straight up.
        Assert.Contains(mesh.HalfEdges, h => MathF.Abs(h.Normal.Z - 1f) > 1e-3f || MathF.Abs(h.Normal.X) > 1e-3f || MathF.Abs(h.Normal.Y) > 1e-3f);
        Assert.Contains(mesh.HalfEdges, h => h.Normal.Length() > 0.9f);
    }

    [Fact]
    public void Apply_RespectsCustomUpDirection()
    {
        var mesh = Grid(9, 16);
        // Push along +X: the displacement must be horizontal, not vertical.
        MeshSculpt.Apply(mesh, new DVector3(64, 64, 0), DVector3.UnitX, 48, 8, SculptMode.Raise);
        DVector3 c = HighestAt(mesh, 64, 64);
        Assert.Equal(0.0, c.Z, 9);
        DVector3 right = HighestAt(mesh, 80, 64); // started at x = 80
        Assert.True(right.X > 80.0);
    }
}
