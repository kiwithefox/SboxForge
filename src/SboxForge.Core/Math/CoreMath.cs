using System.Numerics;
using System.Text.Json.Serialization;

namespace SboxForge.Core.Math;

/// <summary>Source/Source 2 Euler angles in degrees: pitch (X), yaw (Y), roll (Z), Z-up right handed.</summary>
public readonly record struct SourceAngles(float Pitch, float Yaw, float Roll)
{
    public static readonly SourceAngles Zero = new(0, 0, 0);

    /// <summary>Converts Source QAngle to a quaternion. Applies roll, then pitch, then yaw.</summary>
    public static Quaternion ToQuaternion(SourceAngles a)
    {
        float p = a.Pitch * (float)DMath.DegToRad;
        float y = a.Yaw * (float)DMath.DegToRad;
        float r = a.Roll * (float)DMath.DegToRad;
        Quaternion qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, y);
        Quaternion qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, p);
        Quaternion qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, r);
        return Quaternion.Normalize(qz * qy * qx);
    }

    /// <summary>Extracts Source pitch/yaw/roll from a quaternion.</summary>
    public static SourceAngles FromQuaternion(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        Matrix4x4 m = Matrix4x4.CreateFromQuaternion(q);
        // Forward is +X. Source: pitch rotates around Y (positive = down), yaw around Z, roll around X.
        Vector3 forward = Vector3.Transform(Vector3.UnitX, m);
        float pitch = MathF.Asin(System.Math.Clamp(-forward.Z, -1f, 1f)) * (float)DMath.RadToDeg;
        float yaw = MathF.Atan2(forward.Y, forward.X) * (float)DMath.RadToDeg;
        Vector3 up = Vector3.Transform(Vector3.UnitZ, m);
        // Remove yaw and pitch from up to obtain roll around forward.
        Quaternion qYawPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, yaw * (float)DMath.DegToRad) *
                               Quaternion.CreateFromAxisAngle(Vector3.UnitY, pitch * (float)DMath.DegToRad);
        Quaternion qInv = Quaternion.Conjugate(qYawPitch);
        Vector3 localUp = Vector3.Transform(up, qInv);
        // qx(roll) turns +Z into (0, -sin roll, cos roll), so the roll angle is -atan2(Y, Z).
        float roll = MathF.Atan2(-localUp.Y, localUp.Z) * (float)DMath.RadToDeg;
        return new SourceAngles(pitch, yaw, roll);
    }

    public override string ToString() => FormattableString.Invariant($"{Pitch:0.##} {Yaw:0.##} {Roll:0.##}");
}

/// <summary>3D transform in Z-up right handed space. Rotation is stored as a quaternion.</summary>
public struct Transform3D
{
    public Vector3 Position;
    public Quaternion Rotation;
    public Vector3 Scale;

    public Transform3D()
    {
        Position = Vector3.Zero;
        Rotation = Quaternion.Identity;
        Scale = Vector3.One;
    }

    public Transform3D(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        Position = position;
        Rotation = rotation;
        Scale = scale;
    }

    public static Transform3D Identity => new();

    [JsonIgnore]
    public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Position);

    public DVector3 Apply(DVector3 p)
    {
        Vector3 s = new((float)(p.X * Scale.X), (float)(p.Y * Scale.Y), (float)(p.Z * Scale.Z));
        Vector3 r = Vector3.Transform(s, Rotation);
        return new DVector3(r.X + Position.X, r.Y + Position.Y, r.Z + Position.Z);
    }

    public DVector3 InverseApply(DVector3 p)
    {
        Vector3 v = new((float)(p.X - Position.X), (float)(p.Y - Position.Y), (float)(p.Z - Position.Z));
        Vector3 r = Vector3.Transform(v, Quaternion.Conjugate(Rotation));
        return new DVector3(
            Scale.X != 0 ? r.X / Scale.X : 0,
            Scale.Y != 0 ? r.Y / Scale.Y : 0,
            Scale.Z != 0 ? r.Z / Scale.Z : 0);
    }

    public Transform3D WithPosition(Vector3 p) { var t = this; t.Position = p; return t; }
    public static Transform3D FromAngles(Vector3 position, SourceAngles angles, Vector3? scale = null) =>
        new(position, SourceAngles.ToQuaternion(angles), scale ?? Vector3.One);
}

/// <summary>UV axes and projection helpers shared by the BSP importer, editors and exporters.</summary>
public static class UvMath
{
    /// <summary>Exact Source texinfo projection: u = (P . S + Sw) / W, v = (P . T + Tw) / H.</summary>
    public static Vector2 ProjectSource(DVector3 p, float[] s, float[] t, int width, int height)
    {
        double u = (p.X * s[0] + p.Y * s[1] + p.Z * s[2] + s[3]) / System.Math.Max(1, width);
        double v = (p.X * t[0] + p.Y * t[1] + p.Z * t[2] + t[3]) / System.Math.Max(1, height);
        return new Vector2((float)u, (float)v);
    }

    public static Vector2 ApplyUvTransform(Vector2 uv, float scaleX, float scaleY, float shiftX, float shiftY, float rotationDegrees)
    {
        float sx = uv.X * scaleX;
        float sy = uv.Y * scaleY;
        float r = rotationDegrees * (float)DMath.DegToRad;
        float c = MathF.Cos(r);
        float s = MathF.Sin(r);
        return new Vector2(sx * c - sy * s + shiftX, sx * s + sy * c + shiftY);
    }

    /// <summary>Quake/Hammer style texture axes from a face normal.</summary>
    public static (DVector3 U, DVector3 V) TextureAxesFromNormal(DVector3 n)
    {
        if (System.Math.Abs(n.Z) > 0.999)
            return (DVector3.UnitX, n.Z > 0 ? -DVector3.UnitY : DVector3.UnitY);
        DVector3 u = DVector3.Cross(n, DVector3.UnitZ).Normalized();
        DVector3 v = DVector3.Cross(u, n).Normalized();
        return (u, v);
    }

    public static Vector2 Planar(DVector3 p, DPlane plane, double texWidth, double texHeight, float uScale = 1, float vScale = 1, float uShift = 0, float vShift = 0, float rotationDeg = 0)
    {
        var (uAxis, vAxis) = TextureAxesFromNormal(plane.Normal);
        double x = DVector3.Dot(p, uAxis) / System.Math.Max(1, texWidth) * uScale;
        // Source texture V grows downward; V axis points toward the top of the face in world space.
        double y = -DVector3.Dot(p, vAxis) / System.Math.Max(1, texHeight) * vScale;
        return ApplyUvTransform(new Vector2((float)x, (float)y), 1, 1, uShift, vShift, rotationDeg);
    }
}

/// <summary>Six-plane view frustum extracted from a row-vector System.Numerics view-projection matrix.</summary>
public sealed class Frustum
{
    private readonly Plane[] _planes = new Plane[6];

    public static Frustum FromViewProjection(Matrix4x4 m)
    {
        var f = new Frustum();
        // clip = v * M (row vector). Inside: -w <= x <= w etc.
        f._planes[0] = Plane.Normalize(new Plane(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41)); // left
        f._planes[1] = Plane.Normalize(new Plane(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41)); // right
        f._planes[2] = Plane.Normalize(new Plane(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42)); // bottom
        f._planes[3] = Plane.Normalize(new Plane(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42)); // top
        f._planes[4] = Plane.Normalize(new Plane(m.M14 + m.M13, m.M24 + m.M23, m.M34 + m.M33, m.M44 + m.M43)); // near (GL: z >= -w)
        f._planes[5] = Plane.Normalize(new Plane(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43)); // far
        return f;
    }

    public bool Intersects(BoundingBox box)
    {
        Vector3 min = box.Min;
        Vector3 max = box.Max;
        foreach (Plane p in _planes)
        {
            Vector3 positive = new(
                p.Normal.X >= 0 ? max.X : min.X,
                p.Normal.Y >= 0 ? max.Y : min.Y,
                p.Normal.Z >= 0 ? max.Z : min.Z);
            if (Plane.DotCoordinate(p, positive) < 0)
                return false;
        }
        return true;
    }

    public bool Contains(Vector3 point)
    {
        foreach (Plane p in _planes)
            if (Plane.DotCoordinate(p, point) < 0) return false;
        return true;
    }
}
