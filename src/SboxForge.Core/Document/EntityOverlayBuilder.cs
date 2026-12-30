using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Document;

/// <summary>One world-space line of the viewport helper overlay (lights, sun, triggers, clips).</summary>
public readonly record struct OverlayLine(Vector3 A, Vector3 B, Vector4 Color);

/// <summary>
/// Builds viewport helper lines from a map document: wire range spheres for lights, a cone for spot lights, a sun
/// direction arrow for light_environment / env_sun, and wire boxes with diagonals for triggers and player clips.
/// The result is plain geometry so the renderer and tests do not need a GL context.
/// </summary>
public static class EntityOverlayBuilder
{
    public const int DefaultMaxLines = 30000;
    private const int MaxLightEntities = 400;
    private const int MaxVolumeBoxes = 1500;
    private const float DefaultLightRange = 256f;
    private const float DefaultSpotConeDegrees = 45f;
    private const float SunArrowLength = 384f;
    private const float MinRange = 16f;
    private const float MaxRange = 8192f;
    private const int SphereSegments = 24;
    private const int ConeSegments = 24;
    private const int DiscSegments = 16;

    private static readonly Vector4 SunColor = new(1.0f, 0.85f, 0.42f, 0.9f);
    private static readonly Vector4 TriggerColor = new(0.25f, 0.85f, 0.95f, 0.8f);
    private static readonly Vector4 ClipColor = new(0.55f, 0.60f, 0.80f, 0.8f);
    private static readonly Vector4 DefaultLightColor = new(1.0f, 0.9f, 0.55f, 1f);

    /// <summary>Returns the overlay lines for a document. Results are capped at <paramref name="maxLines"/>.</summary>
    public static List<OverlayLine> Build(MapDocument? document, bool includeLights = true, int maxLines = DefaultMaxLines)
    {
        var lines = new List<OverlayLine>();
        if (document == null || maxLines <= 0) return lines;
        var sink = new LineSink(lines, maxLines);

        if (includeLights)
        {
            int lightCount = 0;
            foreach (var e in document.Entities)
            {
                if (sink.Full || lightCount >= MaxLightEntities) break;
                string cls = (e.ClassName ?? "").Trim();
                bool isSun = cls.Equals("light_environment", StringComparison.OrdinalIgnoreCase) || cls.Equals("env_sun", StringComparison.OrdinalIgnoreCase);
                if (isSun)
                {
                    AddSunArrow(sink, e);
                    lightCount++;
                    continue;
                }
                if (!cls.StartsWith("light", StringComparison.OrdinalIgnoreCase)) continue;
                if (cls.StartsWith("light_spot", StringComparison.OrdinalIgnoreCase)) AddSpotCone(sink, e);
                else AddLightRange(sink, e);
                lightCount++;
            }
        }

        // Triggers and player clips: wire boxes with diagonals so the volume stays visible through other geometry.
        var coveredEntities = new HashSet<Guid>();
        int boxes = 0;
        foreach (var o in document.Objects)
        {
            if (sink.Full || boxes >= MaxVolumeBoxes) break;
            bool trigger = o.Kind == MapObjectKind.Trigger;
            bool clip = o.Kind == MapObjectKind.Clip;
            if (!trigger && !clip) continue;
            if (trigger && o.EntityId.HasValue) coveredEntities.Add(o.EntityId.Value);
            var b = o.WorldBounds;
            if (!b.IsValid) continue;
            AddWireBox(sink, b, trigger ? TriggerColor : ClipColor);
            boxes++;
        }
        if (!sink.Full && boxes < MaxVolumeBoxes)
        {
            // Brush-less trigger entities (or triggers whose model was not imported): box around their linked objects or origin.
            var boundsByEntity = new Dictionary<Guid, DBounds>();
            foreach (var o in document.Objects)
            {
                if (!o.EntityId.HasValue) continue;
                if (!boundsByEntity.TryGetValue(o.EntityId.Value, out var b)) { b = DBounds.Empty; boundsByEntity[o.EntityId.Value] = b; }
                b.Include(o.WorldBounds);
                boundsByEntity[o.EntityId.Value] = b;
            }
            foreach (var e in document.Entities)
            {
                if (sink.Full || boxes >= MaxVolumeBoxes) break;
                if (!(e.ClassName ?? "").StartsWith("trigger_", StringComparison.OrdinalIgnoreCase)) continue;
                if (coveredEntities.Contains(e.Id)) continue;
                if (!boundsByEntity.TryGetValue(e.Id, out var b) || !b.IsValid)
                {
                    Vector3 p = e.Origin;
                    b = new DBounds(new DVector3(p.X - 16, p.Y - 16, p.Z - 16), new DVector3(p.X + 16, p.Y + 16, p.Z + 16));
                }
                AddWireBox(sink, b, TriggerColor);
                boxes++;
            }
        }
        return lines;
    }

    // ------------------------------------------------------------------ Lights

    private static void AddLightRange(LineSink sink, MapEntity e)
    {
        float range = e.GetFloat("_distance", 0f);
        if (!(range > 0f)) range = DefaultLightRange;
        range = System.Math.Clamp(range, MinRange, MaxRange);
        AddWireSphere(sink, e.Origin, range, LightColor(e, 0.45f), SphereSegments);
    }

    private static void AddSpotCone(LineSink sink, MapEntity e)
    {
        float range = e.GetFloat("_distance", 0f);
        if (!(range > 0f)) range = DefaultLightRange;
        range = System.Math.Clamp(range, MinRange, MaxRange);
        float cone = e.GetFloat("_cone", 0f);
        if (!(cone > 0f)) cone = DefaultSpotConeDegrees;
        cone = System.Math.Clamp(cone, 1f, 89f);

        Vector3 origin = e.Origin;
        Vector3 dir = DirectionOf(e);
        Perpendicular(dir, out Vector3 u, out Vector3 v);
        float half = cone * (float)DMath.DegToRad;
        float radius = MathF.Tan(half) * range;
        Vector3 center = origin + dir * range;
        Vector4 color = LightColor(e, 0.75f);

        Vector3 prev = center + u * radius;
        for (int i = 1; i <= ConeSegments; i++)
        {
            float a = 2f * MathF.PI * i / ConeSegments;
            Vector3 cur = center + (u * MathF.Cos(a) + v * MathF.Sin(a)) * radius;
            sink.Add(prev, cur, color);
            prev = cur;
        }
        // Spokes from the light origin to the rim, plus the apex so the cone reads as a volume.
        for (int k = 0; k < 4; k++)
        {
            float a = k * MathF.PI * 0.5f;
            Vector3 rim = center + (u * MathF.Cos(a) + v * MathF.Sin(a)) * radius;
            sink.Add(origin, rim, color);
        }
    }

    private static void AddSunArrow(LineSink sink, MapEntity e)
    {
        Vector3 origin = e.Origin;
        Vector3 dir = DirectionOf(e);
        bool environment = string.Equals(e.ClassName, "light_environment", StringComparison.OrdinalIgnoreCase);
        Vector4 color = environment ? LightColor(e, 0.9f) : SunColor;
        Vector3 tip = origin + dir * SunArrowLength;
        sink.Add(origin, tip, color);

        Perpendicular(dir, out Vector3 u, out Vector3 v);
        const float headLength = 48f;
        float spread = 24f * (float)DMath.DegToRad;
        Vector3 back = tip - dir * (headLength * MathF.Cos(spread));
        float side = headLength * MathF.Sin(spread);
        sink.Add(tip, back + u * side, color);
        sink.Add(tip, back - u * side, color);
        sink.Add(tip, back + v * side, color);
        sink.Add(tip, back - v * side, color);

        // Small sun disc at the entity origin, perpendicular to the light direction.
        const float discRadius = 28f;
        Vector3 prev = origin + u * discRadius;
        for (int i = 1; i <= DiscSegments; i++)
        {
            float a = 2f * MathF.PI * i / DiscSegments;
            Vector3 cur = origin + (u * MathF.Cos(a) + v * MathF.Sin(a)) * discRadius;
            sink.Add(prev, cur, color);
            prev = cur;
        }
    }

    private static Vector4 LightColor(MapEntity e, float alpha)
    {
        Vector4 rgb = DefaultLightColor;
        string? raw = e.Get("_light");
        if (!string.IsNullOrWhiteSpace(raw))
        {
            float[] f = MapEntity.ParseFloats(raw);
            if (f.Length >= 3)
            {
                float r = System.Math.Clamp(f[0] / 255f, 0f, 1f);
                float g = System.Math.Clamp(f[1] / 255f, 0f, 1f);
                float b = System.Math.Clamp(f[2] / 255f, 0f, 1f);
                float max = MathF.Max(r, MathF.Max(g, b));
                if (max <= 1e-4f) { r = DefaultLightColor.X; g = DefaultLightColor.Y; b = DefaultLightColor.Z; }
                else if (max < 0.35f)
                {
                    // Very dark colours are hard to see on the dark viewport background: lift them to a readable brightness.
                    float k = 0.55f / max;
                    r *= k; g *= k; b *= k;
                }
                rgb = new Vector4(r, g, b, alpha);
            }
        }
        return new Vector4(rgb.X, rgb.Y, rgb.Z, alpha);
    }

    /// <summary>Forward (+X) direction converted from Source angles; falls back to the pitch key when angles are absent.</summary>
    private static Vector3 DirectionOf(MapEntity e)
    {
        SourceAngles angles = e.Has("angles")
            ? e.Angles
            : new SourceAngles(e.GetFloat("pitch", -45f), e.GetFloat("yaw", 0f), 0f);
        Vector3 dir = Vector3.Transform(Vector3.UnitX, SourceAngles.ToQuaternion(angles));
        return dir.LengthSquared() < 1e-8f ? Vector3.UnitX : Vector3.Normalize(dir);
    }

    private static void Perpendicular(Vector3 dir, out Vector3 u, out Vector3 v)
    {
        Vector3 reference = MathF.Abs(dir.Z) < 0.95f ? Vector3.UnitZ : Vector3.UnitX;
        u = Vector3.Cross(dir, reference);
        if (u.LengthSquared() < 1e-10f) u = Vector3.Cross(dir, Vector3.UnitY);
        u = Vector3.Normalize(u);
        v = Vector3.Normalize(Vector3.Cross(dir, u));
    }

    // ------------------------------------------------------------------ Wire helpers

    private static void AddWireSphere(LineSink sink, Vector3 center, float radius, Vector4 color, int segments)
    {
        segments = System.Math.Clamp(segments, 6, 96);
        Vector3 prevXy = center + new Vector3(radius, 0, 0);
        Vector3 prevXz = center + new Vector3(radius, 0, 0);
        Vector3 prevYz = center + new Vector3(0, radius, 0);
        for (int i = 1; i <= segments; i++)
        {
            float a = 2f * MathF.PI * i / segments;
            float c = MathF.Cos(a), s = MathF.Sin(a);
            Vector3 xy = center + new Vector3(c * radius, s * radius, 0f);
            Vector3 xz = center + new Vector3(c * radius, 0f, s * radius);
            Vector3 yz = center + new Vector3(0f, c * radius, s * radius);
            sink.Add(prevXy, xy, color);
            sink.Add(prevXz, xz, color);
            sink.Add(prevYz, yz, color);
            prevXy = xy; prevXz = xz; prevYz = yz;
        }
    }

    private static void AddWireBox(LineSink sink, DBounds bounds, Vector4 color)
    {
        if (!bounds.IsValid) return;
        double x0 = bounds.Min.X, y0 = bounds.Min.Y, z0 = bounds.Min.Z;
        double x1 = bounds.Max.X, y1 = bounds.Max.Y, z1 = bounds.Max.Z;
        Vector3 c000 = new((float)x0, (float)y0, (float)z0);
        Vector3 c100 = new((float)x1, (float)y0, (float)z0);
        Vector3 c110 = new((float)x1, (float)y1, (float)z0);
        Vector3 c010 = new((float)x0, (float)y1, (float)z0);
        Vector3 c001 = new((float)x0, (float)y0, (float)z1);
        Vector3 c101 = new((float)x1, (float)y0, (float)z1);
        Vector3 c111 = new((float)x1, (float)y1, (float)z1);
        Vector3 c011 = new((float)x0, (float)y1, (float)z1);
        // 12 edges.
        sink.Add(c000, c100, color); sink.Add(c100, c110, color); sink.Add(c110, c010, color); sink.Add(c010, c000, color);
        sink.Add(c001, c101, color); sink.Add(c101, c111, color); sink.Add(c111, c011, color); sink.Add(c011, c001, color);
        sink.Add(c000, c001, color); sink.Add(c100, c101, color); sink.Add(c110, c111, color); sink.Add(c010, c011, color);
        // 4 space diagonals so the box volume reads through the edges.
        sink.Add(c000, c111, color); sink.Add(c100, c011, color); sink.Add(c010, c101, color); sink.Add(c110, c001, color);
    }

    private sealed class LineSink
    {
        private readonly List<OverlayLine> _lines;
        private readonly int _max;

        public LineSink(List<OverlayLine> lines, int max) { _lines = lines; _max = max; }
        public bool Full => _lines.Count >= _max;

        public void Add(Vector3 a, Vector3 b, Vector4 color)
        {
            if (_lines.Count >= _max) return;
            if (!IsFinite(a) || !IsFinite(b)) return;
            _lines.Add(new OverlayLine(a, b, color));
        }

        private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
