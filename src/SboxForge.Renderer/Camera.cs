using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Renderer;

public enum ViewportKind
{
    Perspective,
    Top,
    Front,
    Side,
}

/// <summary>Orbit / orthographic editor camera in Z-up right-handed world space.</summary>
public sealed class Camera
{
    public ViewportKind Kind { get; set; } = ViewportKind.Perspective;
    public Vector3 Target { get; set; } = new(0, 0, 64);
    public float Distance { get; set; } = 720f;
    /// <summary>Direction the camera looks toward, in degrees: 0 = +X, 90 = +Y.</summary>
    public float YawDeg { get; set; } = -50f;
    public float PitchDeg { get; set; } = -28f;
    public float FovDeg { get; set; } = 70f;
    /// <summary>Visible world height for orthographic views.</summary>
    public float OrthoSize { get; set; } = 640f;
    public float NearPlane { get; set; } = 1f;
    public float FarPlane { get; set; } = 40000f;

    public Vector3 Position { get; private set; }
    public Vector3 Forward { get; private set; } = new(1, 0, 0);
    public Vector3 Up { get; private set; } = new(0, 0, 1);
    public Vector3 Right { get; private set; } = new(0, 1, 0);

    public bool IsOrthographic => Kind != ViewportKind.Perspective;

    public void Update()
    {
        const float deg = MathF.PI / 180f;
        Vector3 upHint;
        switch (Kind)
        {
            case ViewportKind.Top:
                Forward = new Vector3(0, 0, -1);
                upHint = new Vector3(0, 1, 0);
                break;
            case ViewportKind.Front:
                Forward = new Vector3(0, 1, 0);
                upHint = new Vector3(0, 0, 1);
                break;
            case ViewportKind.Side:
                Forward = new Vector3(-1, 0, 0);
                upHint = new Vector3(0, 0, 1);
                break;
            default:
            {
                float yaw = YawDeg * deg, pitch = PitchDeg * deg;
                float cp = MathF.Cos(pitch);
                Forward = Vector3.Normalize(new Vector3(cp * MathF.Cos(yaw), cp * MathF.Sin(yaw), MathF.Sin(pitch)));
                upHint = Vector3.UnitZ;
                break;
            }
        }
        float back = Kind == ViewportKind.Perspective ? Distance : 4000f;
        Position = Target - Forward * back;
        Right = Vector3.Cross(Forward, upHint);
        if (Right.LengthSquared() < 1e-8f) Right = Vector3.UnitX;
        Right = Vector3.Normalize(Right);
        Up = Vector3.Normalize(Vector3.Cross(Right, Forward));
    }

    public Matrix4x4 GetView()
    {
        Update();
        return Matrix4x4.CreateLookAt(Position, Target, Up);
    }

    public Matrix4x4 GetProjection(float aspect)
    {
        aspect = MathF.Max(aspect, 0.01f);
        if (Kind == ViewportKind.Perspective)
            return Matrix4x4.CreatePerspectiveFieldOfView(FovDeg * (MathF.PI / 180f), aspect, NearPlane, FarPlane);
        float h = MathF.Max(8f, OrthoSize), w = h * aspect;
        return Matrix4x4.CreateOrthographic(w, h, NearPlane, FarPlane);
    }

    /// <summary>Builds a world-space ray from normalized device coordinates (x right, y up in -1..1).</summary>
    public (Vector3 Origin, Vector3 Direction) ScreenRay(Vector2 ndc, float aspect)
    {
        Update();
        Matrix4x4 viewProj = GetView() * GetProjection(aspect);
        if (!Matrix4x4.Invert(viewProj, out Matrix4x4 inv)) return (Position, Forward);
        Vector3 near = Unproject(inv, new Vector3(ndc.X, ndc.Y, 0f));
        Vector3 far = Unproject(inv, new Vector3(ndc.X, ndc.Y, 1f));
        Vector3 dir = far - near;
        if (dir.LengthSquared() < 1e-12f) return (near, Forward);
        return IsOrthographic ? (near, Vector3.Normalize(dir)) : (near, Vector3.Normalize(dir));
    }

    private static Vector3 Unproject(Matrix4x4 inv, Vector3 p)
    {
        Vector4 v = Vector4.Transform(new Vector4(p, 1f), inv);
        return MathF.Abs(v.W) > 1e-9f ? new Vector3(v.X / v.W, v.Y / v.W, v.Z / v.W) : new Vector3(v.X, v.Y, v.Z);
    }

    public void Orbit(float dx, float dy)
    {
        if (Kind != ViewportKind.Perspective) return;
        YawDeg -= dx * 0.35f;
        PitchDeg = System.Math.Clamp(PitchDeg + dy * 0.35f, -88f, 88f);
    }

    /// <summary>Pans the camera target by a pixel delta.</summary>
    public void Pan(float dx, float dy, float viewportHeight)
    {
        Update();
        float worldPerPixel = (IsOrthographic ? OrthoSize : 2f * Distance * MathF.Tan(FovDeg * (MathF.PI / 360f))) / MathF.Max(1f, viewportHeight);
        Target += -Right * (dx * worldPerPixel) + Up * (dy * worldPerPixel);
    }

    public void Zoom(float wheelSteps)
    {
        float factor = MathF.Pow(0.88f, wheelSteps);
        if (Kind == ViewportKind.Perspective) Distance = System.Math.Clamp(Distance * factor, 8f, 60000f);
        else OrthoSize = System.Math.Clamp(OrthoSize * factor, 16f, 30000f);
    }

    public void Frame(DBounds bounds)
    {
        if (!bounds.IsValid) return;
        Target = bounds.Center.ToVector3();
        Vector3 ext = bounds.Size.ToVector3();
        float radius = MathF.Max(32f, 0.5f * ext.Length());
        Distance = System.Math.Clamp(radius / MathF.Tan(FovDeg * (MathF.PI / 360f)) * 1.15f, 32f, 50000f);
        OrthoSize = System.Math.Clamp(radius * 2.2f, 64f, 30000f);
    }

    public Camera Snapshot() => new()
    {
        Kind = Kind, Target = Target, Distance = Distance, YawDeg = YawDeg, PitchDeg = PitchDeg, FovDeg = FovDeg, OrthoSize = OrthoSize,
    };

    public void CopyFrom(Camera other)
    {
        Kind = other.Kind; Target = other.Target; Distance = other.Distance; YawDeg = other.YawDeg; PitchDeg = other.PitchDeg; FovDeg = other.FovDeg; OrthoSize = other.OrthoSize;
    }
}
