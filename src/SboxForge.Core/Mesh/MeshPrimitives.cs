using System.Numerics;
using SboxForge.Core.Math;

namespace SboxForge.Core.Mesh;

/// <summary>Deterministic mesh generators for the blockout tools and test fixtures.</summary>
public static class MeshPrimitives
{
    private static MeshPolygon Face(IEnumerable<DVector3> points, string material, int smoothingGroup = 0, double texSize = 64, Vector4? color = null)
    {
        var pts = points.ToList();
        var normal = DPlane.FromPolygon(pts).Normal;
        var plane = new DPlane(normal, DVector3.Dot(normal, pts[0]));
        var corners = new List<MeshCorner>(pts.Count);
        foreach (var p in pts)
        {
            Vector2 uv = UvMath.Planar(p, plane, texSize, texSize);
            corners.Add(new MeshCorner(p, uv, color ?? Vector4.One));
        }
        return new MeshPolygon(corners, material, smoothingGroup);
    }

    public static HalfEdgeMesh CreateBoxFromBounds(DBounds bounds, string material = HalfEdgeMesh.DefaultMaterial, double texSize = 64)
    {
        double x0 = bounds.Min.X, y0 = bounds.Min.Y, z0 = bounds.Min.Z;
        double x1 = bounds.Max.X, y1 = bounds.Max.Y, z1 = bounds.Max.Z;
        DVector3 P(double x, double y, double z) => new(x, y, z);
        var polys = new List<MeshPolygon>
        {
            Face(new[] { P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1), P(x1, y0, z1) }, material, 0, texSize), // +X
            Face(new[] { P(x0, y1, z0), P(x0, y0, z0), P(x0, y0, z1), P(x0, y1, z1) }, material, 0, texSize), // -X
            Face(new[] { P(x1, y1, z0), P(x0, y1, z0), P(x0, y1, z1), P(x1, y1, z1) }, material, 0, texSize), // +Y
            Face(new[] { P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1) }, material, 0, texSize), // -Y
            Face(new[] { P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1) }, material, 0, texSize), // +Z
            Face(new[] { P(x0, y1, z0), P(x1, y1, z0), P(x1, y0, z0), P(x0, y0, z0) }, material, 0, texSize), // -Z
        };
        return HalfEdgeMesh.FromPolygons("box", polys, 1e-6);
    }

    /// <summary>Axis aligned box. Width is X, depth is Y, height is Z. The bottom face rests on Z = 0.</summary>
    public static HalfEdgeMesh Box(double width, double depth, double height, string material = HalfEdgeMesh.DefaultMaterial)
    {
        double hw = width * 0.5, hd = depth * 0.5;
        return CreateBoxFromBounds(new DBounds(new DVector3(-hw, -hd, 0), new DVector3(hw, hd, height)), material);
    }

    public static HalfEdgeMesh Wedge(double width, double depth, double height, string material = HalfEdgeMesh.DefaultMaterial)
    {
        double hw = width * 0.5, hd = depth * 0.5;
        DVector3 A = new(-hw, -hd, 0), B = new(hw, -hd, 0), C = new(hw, hd, 0), D = new(-hw, hd, 0), E = new(hw, hd, height), F = new(-hw, hd, height);
        var polys = new List<MeshPolygon>
        {
            Face(new[] { A, D, C, B }, material),
            Face(new[] { C, D, F, E }, material),
            Face(new[] { A, B, E, F }, material),
            Face(new[] { A, F, D }, material),
            Face(new[] { B, C, E }, material),
        };
        return HalfEdgeMesh.FromPolygons("wedge", polys, 1e-6);
    }

    public static HalfEdgeMesh Cylinder(int sides, double radius, double height, string material = HalfEdgeMesh.DefaultMaterial)
    {
        sides = System.Math.Clamp(sides, 3, 256);
        var polys = new List<MeshPolygon>();
        var bottom = new List<DVector3>();
        var top = new List<DVector3>();
        double circumference = 2 * System.Math.PI * radius;
        double tilesU = System.Math.Max(1, System.Math.Round(circumference / 64.0));
        for (int i = 0; i < sides; i++)
        {
            double a = 2 * System.Math.PI * i / sides;
            double x = radius * System.Math.Cos(a), y = radius * System.Math.Sin(a);
            bottom.Add(new DVector3(x, y, 0));
            top.Add(new DVector3(x, y, height));
        }
        for (int i = 0; i < sides; i++)
        {
            int j = (i + 1) % sides;
            float u0 = (float)i / sides * (float)tilesU;
            float u1 = (float)(i + 1) / sides * (float)tilesU;
            var corners = new List<MeshCorner>
            {
                new(bottom[i], new Vector2(u0, 0)),
                new(bottom[j], new Vector2(u1, 0)),
                new(top[j], new Vector2(u1, (float)(height / 64.0))),
                new(top[i], new Vector2(u0, (float)(height / 64.0))),
            };
            polys.Add(new MeshPolygon(corners, material, 1));
        }
        polys.Add(Face(top, material));
        polys.Add(Face(Enumerable.Reverse(bottom), material));
        return HalfEdgeMesh.FromPolygons("cylinder", polys, 1e-5);
    }

    /// <summary>Curved wall segment (arch) with wall thickness, arc angle and start angle.</summary>
    public static HalfEdgeMesh Arch(double radius, double wallThickness, double height, double arcDegrees = 180, double startAngleDegrees = 0, int segments = 16, string material = HalfEdgeMesh.DefaultMaterial)
    {
        wallThickness = System.Math.Clamp(wallThickness, 1e-3, radius * 1.8);
        arcDegrees = System.Math.Clamp(arcDegrees, 1, 360);
        segments = System.Math.Clamp(segments, 2, 256);
        double inner = System.Math.Max(1e-4, radius - wallThickness * 0.5);
        double outer = radius + wallThickness * 0.5;
        double start = startAngleDegrees * DMath.DegToRad;
        double sweep = arcDegrees * DMath.DegToRad;
        var polys = new List<MeshPolygon>();
        DVector3 P(double r, double a, double z) => new(r * System.Math.Cos(a), r * System.Math.Sin(a), z);
        for (int i = 0; i < segments; i++)
        {
            double a0 = start + sweep * i / segments;
            double a1 = start + sweep * (i + 1) / segments;
            // Outer wall (CCW from outside).
            polys.Add(Face(new[] { P(outer, a0, 0), P(outer, a1, 0), P(outer, a1, height), P(outer, a0, height) }, material, 1));
            // Inner wall faces the center.
            polys.Add(Face(new[] { P(inner, a1, 0), P(inner, a0, 0), P(inner, a0, height), P(inner, a1, height) }, material, 1));
            // Top.
            polys.Add(Face(new[] { P(inner, a0, height), P(outer, a0, height), P(outer, a1, height), P(inner, a1, height) }, material, 0));
            // Bottom.
            polys.Add(Face(new[] { P(outer, a0, 0), P(inner, a0, 0), P(inner, a1, 0), P(outer, a1, 0) }, material, 0));
        }
        // End caps.
        polys.Add(Face(new[] { P(inner, start, 0), P(outer, start, 0), P(outer, start, height), P(inner, start, height) }, material, 0));
        polys.Add(Face(new[] { P(outer, start + sweep, 0), P(inner, start + sweep, 0), P(inner, start + sweep, height), P(outer, start + sweep, height) }, material, 0));
        return HalfEdgeMesh.FromPolygons("arch", polys, 1e-5);
    }

    /// <summary>Solid staircase rising along +Y from the origin. Each step has a tread and a riser.</summary>
    public static HalfEdgeMesh Stairs(int steps, double stepDepth, double stepRise, double width, string material = HalfEdgeMesh.DefaultMaterial)
    {
        steps = System.Math.Clamp(steps, 1, 512);
        double hw = width * 0.5;
        var profile = new List<(double y, double z)> { (0, 0) };
        double totalD = steps * stepDepth, totalH = steps * stepRise;
        profile.Add((totalD, 0));
        profile.Add((totalD, totalH));
        for (int i = steps - 1; i >= 0; i--)
        {
            profile.Add((i * stepDepth, (i + 1) * stepRise));
            profile.Add((i * stepDepth, i * stepRise));
        }
        // Last point duplicates profile[0]; drop it.
        if (profile.Count > 1 && System.Math.Abs(profile[^1].y) < 1e-12 && System.Math.Abs(profile[^1].z) < 1e-12) profile.RemoveAt(profile.Count - 1);
        return ExtrudeProfileYZ(profile, hw, material, "stairs");
    }

    private static HalfEdgeMesh ExtrudeProfileYZ(List<(double y, double z)> profile, double halfWidth, string material, string name)
    {
        var polys = new List<MeshPolygon>();
        DVector3 R(double y, double z) => new(halfWidth, y, z);
        DVector3 L(double y, double z) => new(-halfWidth, y, z);
        // +X cap in profile order; -X cap reversed.
        polys.Add(Face(profile.Select(p => R(p.y, p.z)), material));
        polys.Add(Face(Enumerable.Reverse(profile).Select(p => L(p.y, p.z)), material));
        int n = profile.Count;
        for (int i = 0; i < n; i++)
        {
            var a = profile[i];
            var b = profile[(i + 1) % n];
            polys.Add(Face(new[] { L(a.y, a.z), L(b.y, b.z), R(b.y, b.z), R(a.y, a.z) }, material));
        }
        return HalfEdgeMesh.FromPolygons(name, polys, 1e-6);
    }

    public static HalfEdgeMesh Sphere(double radius, int segments = 24, int rings = 16, string material = HalfEdgeMesh.DefaultMaterial)
    {
        segments = System.Math.Clamp(segments, 3, 256);
        rings = System.Math.Clamp(rings, 2, 128);
        var polys = new List<MeshPolygon>();
        DVector3 P(int s, int r)
        {
            double theta = 2 * System.Math.PI * s / segments;
            double phi = -System.Math.PI * 0.5 + System.Math.PI * r / rings;
            double cp = System.Math.Cos(phi);
            return new DVector3(radius * cp * System.Math.Cos(theta), radius * cp * System.Math.Sin(theta), radius + radius * System.Math.Sin(phi));
        }
        for (int r = 0; r < rings; r++)
        {
            for (int s = 0; s < segments; s++)
            {
                int s1 = (s + 1) % segments;
                DVector3 p00 = P(s, r), p10 = P(s1, r), p11 = P(s1, r + 1), p01 = P(s, r + 1);
                float u0 = (float)s / segments, u1 = (float)(s + 1) / segments;
                float v0 = 1f - (float)r / rings, v1 = 1f - (float)(r + 1) / rings;
                if (r == 0)
                {
                    polys.Add(new MeshPolygon(new[]
                    {
                        new MeshCorner(p00, new Vector2((u0 + u1) * 0.5f, v0)),
                        new MeshCorner(p11, new Vector2(u1, v1)),
                        new MeshCorner(p01, new Vector2(u0, v1)),
                    }, material, 1));
                }
                else if (r == rings - 1)
                {
                    polys.Add(new MeshPolygon(new[]
                    {
                        new MeshCorner(p00, new Vector2(u0, v0)),
                        new MeshCorner(p10, new Vector2(u1, v0)),
                        new MeshCorner(p11, new Vector2((u0 + u1) * 0.5f, v1)),
                    }, material, 1));
                }
                else
                {
                    polys.Add(new MeshPolygon(new[]
                    {
                        new MeshCorner(p00, new Vector2(u0, v0)),
                        new MeshCorner(p10, new Vector2(u1, v0)),
                        new MeshCorner(p11, new Vector2(u1, v1)),
                        new MeshCorner(p01, new Vector2(u0, v1)),
                    }, material, 1));
                }
            }
        }
        return HalfEdgeMesh.FromPolygons("sphere", polys, 1e-5);
    }

    public static HalfEdgeMesh Torus(double majorRadius, double minorRadius, int majorSegments = 32, int minorSegments = 16, string material = HalfEdgeMesh.DefaultMaterial)
    {
        majorSegments = System.Math.Clamp(majorSegments, 3, 256);
        minorSegments = System.Math.Clamp(minorSegments, 3, 128);
        var polys = new List<MeshPolygon>();
        DVector3 P(int i, int j)
        {
            double u = 2 * System.Math.PI * i / majorSegments;
            double v = 2 * System.Math.PI * j / minorSegments;
            double rr = majorRadius + minorRadius * System.Math.Cos(v);
            return new DVector3(rr * System.Math.Cos(u), rr * System.Math.Sin(u), minorRadius * System.Math.Sin(v));
        }
        for (int i = 0; i < majorSegments; i++)
        {
            for (int j = 0; j < minorSegments; j++)
            {
                int i1 = (i + 1) % majorSegments, j1 = (j + 1) % minorSegments;
                float u0 = (float)i / majorSegments, u1 = (float)(i + 1) / majorSegments;
                float v0 = (float)j / minorSegments, v1 = (float)(j + 1) / minorSegments;
                polys.Add(new MeshPolygon(new[]
                {
                    new MeshCorner(P(i, j), new Vector2(u0, v0)),
                    new MeshCorner(P(i1, j), new Vector2(u1, v0)),
                    new MeshCorner(P(i1, j1), new Vector2(u1, v1)),
                    new MeshCorner(P(i, j1), new Vector2(u0, v1)),
                }, material, 1));
            }
        }
        return HalfEdgeMesh.FromPolygons("torus", polys, 1e-5);
    }

    /// <summary>Subdivided terrain patch with optional height function, centered on XY, base at Z = 0.</summary>
    public static HalfEdgeMesh TerrainPatch(double width, double depth, int quads = 16, Func<double, double, double>? height = null, string material = HalfEdgeMesh.DefaultMaterial)
    {
        quads = System.Math.Clamp(quads, 1, 128);
        int n = quads + 1;
        var polys = new List<MeshPolygon>();
        DVector3 P(int ix, int iy)
        {
            double u = (double)ix / quads, v = (double)iy / quads;
            double x = (u - 0.5) * width, y = (v - 0.5) * depth;
            double z = height?.Invoke(x, y) ?? 0;
            return new DVector3(x, y, z);
        }
        for (int iy = 0; iy < quads; iy++)
        {
            for (int ix = 0; ix < quads; ix++)
            {
                DVector3 p00 = P(ix, iy), p10 = P(ix + 1, iy), p11 = P(ix + 1, iy + 1), p01 = P(ix, iy + 1);
                var corners = new List<MeshCorner>
                {
                    new(p00, new Vector2((float)(p00.X / 64.0), (float)(p00.Y / 64.0))),
                    new(p10, new Vector2((float)(p10.X / 64.0), (float)(p10.Y / 64.0))),
                    new(p11, new Vector2((float)(p11.X / 64.0), (float)(p11.Y / 64.0))),
                    new(p01, new Vector2((float)(p01.X / 64.0), (float)(p01.Y / 64.0))),
                };
                polys.Add(new MeshPolygon(corners, material, 1));
            }
        }
        return HalfEdgeMesh.FromPolygons("terrain", polys, 1e-5);
    }

    public static double FractalNoise(double x, double y, int octaves = 4)
    {
        double total = 0, amp = 1, freq = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            total += ValueNoise(x * freq, y * freq) * amp;
            norm += amp;
            amp *= 0.5;
            freq *= 2.03;
        }
        return norm > 0 ? total / norm : 0;
    }

    public static double ValueNoise(double x, double y)
    {
        int xi = (int)System.Math.Floor(x), yi = (int)System.Math.Floor(y);
        double fx = x - xi, fy = y - yi;
        double u = fx * fx * (3 - 2 * fx), v = fy * fy * (3 - 2 * fy);
        double H(int ix, int iy)
        {
            uint h = unchecked((uint)(ix * 374761393 + iy * 668265263) ^ 0x9E3779B9u);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (double)0xFFFFFF;
        }
        double a = H(xi, yi), b = H(xi + 1, yi), c = H(xi, yi + 1), d = H(xi + 1, yi + 1);
        return DMath.Lerp(DMath.Lerp(a, b, u), DMath.Lerp(c, d, u), v);
    }
}
