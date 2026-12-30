using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Document;

public enum AlignMode
{
    /// <summary>Aligns the lowest edge on the axis (left / bottom / front).</summary>
    Min,
    /// <summary>Aligns the centre on the axis.</summary>
    Center,
    /// <summary>Aligns the highest edge on the axis (right / top / back).</summary>
    Max,
}

/// <summary>Computes world-space move offsets for aligning and distributing objects by their world bounds.</summary>
public static class AlignTools
{
    public static readonly string[] AxisNames = { "X", "Y", "Z" };

    public static string ModeName(AlignMode mode) => mode switch
    {
        AlignMode.Min => "Min",
        AlignMode.Center => "Center",
        _ => "Max",
    };

    /// <summary>World bounds of an object; empty-mesh objects fall back to a point box at their position.</summary>
    public static DBounds WorldBoundsOf(MapObject o)
    {
        var b = o.WorldBounds;
        if (b.IsValid) return b;
        var p = DVector3.From(o.Transform.Position);
        return new DBounds(p, p);
    }

    private static double AxisMin(DBounds b, int axis) => axis == 0 ? b.Min.X : axis == 1 ? b.Min.Y : b.Min.Z;
    private static double AxisMax(DBounds b, int axis) => axis == 0 ? b.Max.X : axis == 1 ? b.Max.Y : b.Max.Z;
    private static double AxisCenter(DBounds b, int axis) => (AxisMin(b, axis) + AxisMax(b, axis)) * 0.5;

    private static double Edge(DBounds b, AlignMode mode, int axis) =>
        mode == AlignMode.Min ? AxisMin(b, axis) : mode == AlignMode.Center ? AxisCenter(b, axis) : AxisMax(b, axis);

    private static Vector3 OffsetAlong(int axis, double delta)
    {
        float d = (float)delta;
        return axis == 0 ? new Vector3(d, 0f, 0f) : axis == 1 ? new Vector3(0f, d, 0f) : new Vector3(0f, 0f, d);
    }

    /// <summary>
    /// Aligns every object's min, centre or max edge on <paramref name="axis"/> (0 = X, 1 = Y, 2 = Z) to the same edge
    /// of the combined bounds of all objects. Returns the move offset for each object (zero when already aligned).
    /// </summary>
    public static Dictionary<Guid, Vector3> ComputeAlign(IReadOnlyList<MapObject> objects, AlignMode mode, int axis)
    {
        var result = new Dictionary<Guid, Vector3>();
        if (objects == null || objects.Count < 2) return result;
        if (axis < 0 || axis > 2) throw new ArgumentOutOfRangeException(nameof(axis));
        var entries = new List<(MapObject Object, DBounds Bounds)>(objects.Count);
        var combined = DBounds.Empty;
        foreach (var o in objects)
        {
            var b = WorldBoundsOf(o);
            entries.Add((o, b));
            combined.Include(b);
        }
        double target = Edge(combined, mode, axis);
        foreach (var (o, b) in entries)
        {
            double delta = target - Edge(b, mode, axis);
            result[o.Id] = OffsetAlong(axis, delta);
        }
        return result;
    }

    /// <summary>
    /// Spaces the objects evenly along <paramref name="axis"/>: the lowest and highest object stay in place and the
    /// gaps between neighbouring bounds all get the same size. Needs at least three objects. The result holds only the
    /// offsets of the objects that move.
    /// </summary>
    public static Dictionary<Guid, Vector3> ComputeDistribute(IReadOnlyList<MapObject> objects, int axis)
    {
        var result = new Dictionary<Guid, Vector3>();
        if (objects == null || objects.Count < 3) return result;
        if (axis < 0 || axis > 2) throw new ArgumentOutOfRangeException(nameof(axis));
        var ordered = objects
            .Select(o => (Object: o, Bounds: WorldBoundsOf(o)))
            .OrderBy(t => AxisCenter(t.Bounds, axis))
            .ThenBy(t => AxisMin(t.Bounds, axis))
            .ThenBy(t => t.Object.Id)
            .ToList();
        double firstMin = AxisMin(ordered[0].Bounds, axis);
        double lastMax = AxisMax(ordered[^1].Bounds, axis);
        double totalWidth = 0;
        foreach (var t in ordered) totalWidth += AxisMax(t.Bounds, axis) - AxisMin(t.Bounds, axis);
        double gap = ((lastMax - firstMin) - totalWidth) / (ordered.Count - 1);
        double cursor = AxisMax(ordered[0].Bounds, axis) + gap;
        for (int i = 1; i < ordered.Count - 1; i++)
        {
            var (o, b) = ordered[i];
            double min = AxisMin(b, axis);
            double width = AxisMax(b, axis) - min;
            double delta = cursor - min;
            if (System.Math.Abs(delta) > 1e-9) result[o.Id] = OffsetAlong(axis, delta);
            cursor += width + gap;
        }
        return result;
    }
}
