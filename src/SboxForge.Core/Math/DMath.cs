using System.Numerics;

namespace SboxForge.Core.Math;

/// <summary>Double precision 3D vector used for plane solving, CSG and brush reconstruction.</summary>
public readonly record struct DVector3(double X, double Y, double Z)
{
    public static readonly DVector3 Zero = new(0, 0, 0);
    public static readonly DVector3 UnitX = new(1, 0, 0);
    public static readonly DVector3 UnitY = new(0, 1, 0);
    public static readonly DVector3 UnitZ = new(0, 0, 1);

    public double LengthSquared => X * X + Y * Y + Z * Z;
    public double Length => System.Math.Sqrt(LengthSquared);
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public DVector3 Normalized()
    {
        double len = Length;
        return len > 1e-15 ? this / len : Zero;
    }

    public static DVector3 operator +(DVector3 a, DVector3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static DVector3 operator -(DVector3 a, DVector3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static DVector3 operator -(DVector3 a) => new(-a.X, -a.Y, -a.Z);
    public static DVector3 operator *(DVector3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static DVector3 operator *(double s, DVector3 a) => a * s;
    public static DVector3 operator /(DVector3 a, double s) => new(a.X / s, a.Y / s, a.Z / s);

    public static double Dot(DVector3 a, DVector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public static DVector3 Cross(DVector3 a, DVector3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);

    public static DVector3 Lerp(DVector3 a, DVector3 b, double t) => a + (b - a) * t;
    public static double Distance(DVector3 a, DVector3 b) => (a - b).Length;

    public static DVector3 Min(DVector3 a, DVector3 b) => new(System.Math.Min(a.X, b.X), System.Math.Min(a.Y, b.Y), System.Math.Min(a.Z, b.Z));
    public static DVector3 Max(DVector3 a, DVector3 b) => new(System.Math.Max(a.X, b.X), System.Math.Max(a.Y, b.Y), System.Math.Max(a.Z, b.Z));

    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);
    public static DVector3 From(Vector3 v) => new(v.X, v.Y, v.Z);
    public override string ToString() => FormattableString.Invariant($"({X:0.###}, {Y:0.###}, {Z:0.###})");
}

/// <summary>Double precision oriented plane: Normal dot P = Dist.</summary>
public readonly record struct DPlane(DVector3 Normal, double Dist)
{
    public static DPlane FromPoints(DVector3 a, DVector3 b, DVector3 c)
    {
        DVector3 n = DVector3.Cross(b - a, c - a);
        double len = n.Length;
        if (len < 1e-12) return new DPlane(DVector3.Zero, 0);
        n /= len;
        return new DPlane(n, DVector3.Dot(n, a));
    }

    /// <summary>Newell's method, robust for polygons with collinear or non-convex corners.</summary>
    public static DPlane FromPolygon(IReadOnlyList<DVector3> points)
    {
        double nx = 0, ny = 0, nz = 0;
        DVector3 centroid = DVector3.Zero;
        for (int i = 0; i < points.Count; i++)
        {
            DVector3 a = points[i];
            DVector3 b = points[(i + 1) % points.Count];
            nx += (a.Y - b.Y) * (a.Z + b.Z);
            ny += (a.Z - b.Z) * (a.X + b.X);
            nz += (a.X - b.X) * (a.Y + b.Y);
            centroid += a;
        }
        var n = new DVector3(nx, ny, nz);
        double len = n.Length;
        if (len < 1e-12) return new DPlane(DVector3.Zero, 0);
        n /= len;
        centroid /= points.Count;
        return new DPlane(n, DVector3.Dot(n, centroid));
    }

    public DPlane Flipped() => new(-Normal, -Dist);
    public double SignedDistance(DVector3 p) => DVector3.Dot(Normal, p) - Dist;
    public DVector3 Project(DVector3 p) => p - Normal * SignedDistance(p);
    public bool IsValid => Normal.LengthSquared > 0.5 && double.IsFinite(Dist);

    /// <summary>
    /// Double precision intersection of three planes. Returns false for parallel or nearly parallel triplets.
    /// p = (d1 (n2 x n3) + d2 (n3 x n1) + d3 (n1 x n2)) / (n1 . (n2 x n3))
    /// </summary>
    public static bool Intersect3(DPlane a, DPlane b, DPlane c, out DVector3 point, double determinantEpsilon = 1e-7)
    {
        DVector3 bc = DVector3.Cross(b.Normal, c.Normal);
        double det = DVector3.Dot(a.Normal, bc);
        if (System.Math.Abs(det) < determinantEpsilon)
        {
            point = DVector3.Zero;
            return false;
        }
        DVector3 ca = DVector3.Cross(c.Normal, a.Normal);
        DVector3 ab = DVector3.Cross(a.Normal, b.Normal);
        point = (bc * a.Dist + ca * b.Dist + ab * c.Dist) / det;
        return point.IsFinite;
    }

    public static DVector3 Intersect2D(double a1, double b1, double c1, double a2, double b2, double c2)
    {
        double det = a1 * b2 - a2 * b1;
        if (System.Math.Abs(det) < 1e-12) return DVector3.Zero;
        return new DVector3((c1 * b2 - c2 * b1) / det, (a1 * c2 - a2 * c1) / det, 0);
    }
}

/// <summary>Double precision axis-aligned bounding box.</summary>
public struct DBounds
{
    public DVector3 Min;
    public DVector3 Max;

    public DBounds(DVector3 min, DVector3 max)
    {
        Min = min;
        Max = max;
    }

    public static DBounds Empty => new(new DVector3(double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity),
        new DVector3(double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity));

    public bool IsValid => Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;
    public DVector3 Center => (Min + Max) * 0.5;
    public DVector3 Size => Max - Min;

    public void Include(DVector3 p)
    {
        Min = DVector3.Min(Min, p);
        Max = DVector3.Max(Max, p);
    }

    public void Include(DBounds b)
    {
        if (!b.IsValid) return;
        Include(b.Min);
        Include(b.Max);
    }

    public DBounds Expanded(double amount) => new(Min - new DVector3(amount, amount, amount), Max + new DVector3(amount, amount, amount));

    public bool Intersects(DBounds other) =>
        Min.X <= other.Max.X && Max.X >= other.Min.X &&
        Min.Y <= other.Max.Y && Max.Y >= other.Min.Y &&
        Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

    public bool Contains(DVector3 p) =>
        p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

    public BoundingBox ToBoundingBox() => new(Min.ToVector3(), Max.ToVector3());
}

/// <summary>Single precision axis-aligned box used by the view frustum tests.</summary>
public readonly record struct BoundingBox(Vector3 Min, Vector3 Max);

public static class DMath
{
    public const double Epsilon = 1e-6;
    public const double DegToRad = System.Math.PI / 180.0;
    public const double RadToDeg = 180.0 / System.Math.PI;

    public static double Clamp(double v, double min, double max) => v < min ? min : (v > max ? max : v);
    public static double Clamp01(double v) => Clamp(v, 0, 1);
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;
    public static double Snap(double value, double step) => step > 1e-12 ? System.Math.Round(value / step) * step : value;
    public static bool NearlyEqual(double a, double b, double eps = 1e-6) => System.Math.Abs(a - b) <= eps;
    public static double NormalizeAngle(double degrees)
    {
        degrees %= 360.0;
        if (degrees < 0) degrees += 360.0;
        return degrees;
    }
}
