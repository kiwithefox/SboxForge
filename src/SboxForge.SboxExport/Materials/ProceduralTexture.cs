using SboxForge.Source1.Vtf;

namespace SboxForge.SboxExport.Materials;

/// <summary>
/// Builds a plausible stand-in texture from a material name (brick, concrete, planks, grass, metal, glass ...).
/// Used only when a material's source texture cannot be found in any mounted content, so the result never shows
/// a missing-texture checkerboard. Output is deterministic for a given name.
/// </summary>
public static class ProceduralTexture
{
    private enum Kind { Plaster, Brick, Concrete, Tile, Asphalt, Wood, Metal, Grass, Dirt, Sand, Snow, Rock, Glass, Roof, Fabric, Light }

    public static RgbaImage Create(string materialName, int size = 256)
    {
        size = System.Math.Clamp(size, 32, 1024);
        string name = (materialName ?? "").ToLowerInvariant();
        uint seed = Hash(name);
        Kind kind = Classify(name);
        float lr = 255f, lg = 236f, lb = 200f;
        if (name.Contains("red")) { lr = 255f; lg = 84f; lb = 72f; }
        else if (name.Contains("blue")) { lr = 90f; lg = 140f; lb = 255f; }
        else if (name.Contains("green")) { lr = 90f; lg = 220f; lb = 120f; }
        else if (name.Contains("yellow") || name.Contains("orange")) { lr = 255f; lg = 190f; lb = 80f; }

        var img = new RgbaImage(size, size);
        float inv = 1f / size;
        for (int y = 0; y < size; y++)
        {
            float v = (y + 0.5f) * inv;
            for (int x = 0; x < size; x++)
            {
                float u = (x + 0.5f) * inv;
                float cr, cg, cb, ca = 255f;
                switch (kind)
                {
                    case Kind.Brick: BrickPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Concrete: ConcretePixel(u, v, seed, 140f, 138f, 134f, out cr, out cg, out cb); break;
                    case Kind.Tile: TilePixel(u, v, seed, 142f, 138f, 130f, out cr, out cg, out cb); break;
                    case Kind.Asphalt: SpecklePixel(u, v, seed, 64f, 66f, 70f, 26f, out cr, out cg, out cb); break;
                    case Kind.Wood: WoodPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Metal: MetalPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Grass: OrganicPixel(u, v, seed, 70f, 104f, 52f, 34f, 18f, out cr, out cg, out cb); break;
                    case Kind.Dirt: OrganicPixel(u, v, seed, 112f, 86f, 60f, 30f, 16f, out cr, out cg, out cb); break;
                    case Kind.Sand: SpecklePixel(u, v, seed, 196f, 176f, 132f, 22f, out cr, out cg, out cb); break;
                    case Kind.Snow: SpecklePixel(u, v, seed, 226f, 232f, 240f, 12f, out cr, out cg, out cb); break;
                    case Kind.Rock: RockPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Glass: GlassPixel(u, v, seed, out cr, out cg, out cb, out ca); break;
                    case Kind.Roof: RoofPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Fabric: FabricPixel(u, v, seed, out cr, out cg, out cb); break;
                    case Kind.Light: LightPixel(u, v, lr, lg, lb, out cr, out cg, out cb); break;
                    default: ConcretePixel(u, v, seed, 134f, 132f, 128f, out cr, out cg, out cb); break;
                }
                int o = (y * size + x) * 4;
                img.Pixels[o] = B(cr);
                img.Pixels[o + 1] = B(cg);
                img.Pixels[o + 2] = B(cb);
                img.Pixels[o + 3] = B(ca);
            }
        }
        return img;
    }

    private static Kind Classify(string n)
    {
        bool Has(params string[] tokens) => tokens.Any(n.Contains);
        if (Has("glass", "window", "transparent")) return Kind.Glass;
        if (Has("light", "lamp", "neon", "glow", "bulb")) return Kind.Light;
        if (Has("roof", "shingle")) return Kind.Roof;
        if (Has("brick")) return Kind.Brick;
        if (Has("wood", "plank", "timber", "board", "oak", "log")) return Kind.Wood;
        if (Has("grass", "moss", "foliage", "leaf", "leaves", "hedge", "bush", "ivy")) return Kind.Grass;
        if (Has("sand", "beach")) return Kind.Sand;
        if (Has("snow", "ice", "frost")) return Kind.Snow;
        if (Has("dirt", "soil", "ground", "earth", "mud", "gravel")) return Kind.Dirt;
        if (Has("cliff", "rock", "stone", "granite", "marble", "cobble")) return Kind.Rock;
        if (Has("asphalt", "road", "tarmac", "rubber")) return Kind.Asphalt;
        if (Has("tile", "pavement", "sidewalk", "paving", "floor", "terrazzo", "ceramic")) return Kind.Tile;
        if (Has("metal", "steel", "iron", "rust", "grate", "vent", "truss", "pipe", "corrugated", "aluminum", "tin")) return Kind.Metal;
        if (Has("carpet", "cloth", "fabric", "curtain", "rug")) return Kind.Fabric;
        if (Has("concrete", "cement", "plaster", "stucco", "drywall", "gypsum")) return Kind.Concrete;
        return Kind.Plaster;
    }

    // ------------------------------------------------------------------ patterns

    private static void BrickPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        const float Rows = 8f, Cols = 4f;
        float row = v * Rows;
        int ri = (int)row;
        float fy = row - ri;
        float x = u * Cols + ((ri & 1) == 0 ? 0f : 0.5f);
        float fx = x - MathF.Floor(x);
        float mortar = MathF.Min(MathF.Min(fy, 1f - fy) / Rows, MathF.Min(fx, 1f - fx) / Cols);
        if (mortar < 0.008f)
        {
            float m = 172f + 26f * Rand(ri * 7 + (int)(u * 200f), 3, seed);
            r = m; g = m * 0.96f; b = m * 0.9f;
            return;
        }
        int ci = Mod((int)MathF.Floor(x), 4);
        float tone = Rand(ri * 31 + ci, 17, seed);
        float grain = Fbm(u, v, 24, seed + 5, 3);
        float baseR = 148f + tone * 34f, baseG = 70f + tone * 22f, baseB = 56f + tone * 16f;
        if ((seed & 3) == 1) { baseR = 132f + tone * 30f; baseG = 92f + tone * 24f; baseB = 74f + tone * 20f; }
        float shade = (0.82f + 0.36f * grain) * (0.9f + 0.18f * fy);
        r = baseR * shade; g = baseG * shade; b = baseB * shade;
    }

    private static void ConcretePixel(float u, float v, uint seed, float br, float bg, float bb, out float r, out float g, out float b)
    {
        float big = Fbm(u, v, 4, seed, 5);
        float fine = Fbm(u, v, 32, seed + 31, 3);
        float k = (0.78f + 0.34f * big) * (0.9f + 0.2f * fine);
        r = br * k; g = bg * k; b = bb * k;
    }

    private static void TilePixel(float u, float v, uint seed, float br, float bg, float bb, out float r, out float g, out float b)
    {
        const float N = 4f;
        float x = u * N, y = v * N;
        int ix = (int)x, iy = (int)y;
        float fx = x - ix, fy = y - iy;
        float edge = MathF.Min(MathF.Min(fx, 1f - fx), MathF.Min(fy, 1f - fy)) / N;
        float fine = Fbm(u, v, 24, seed + 3, 3);
        if (edge < 0.008f)
        {
            float m = 82f + 20f * fine;
            r = m; g = m; b = m * 0.97f;
            return;
        }
        float k = (0.86f + 0.28f * Rand(ix, iy, seed)) * (0.88f + 0.24f * fine);
        if (edge < 0.02f) k *= 1.08f;
        r = br * k; g = bg * k; b = bb * k;
    }

    private static void SpecklePixel(float u, float v, uint seed, float br, float bg, float bb, float variation, out float r, out float g, out float b)
    {
        float n = Fbm(u, v, 8, seed, 4);
        float sp = Rand((int)(u * 256f), (int)(v * 256f), seed + 9);
        float k = 1f + ((n - 0.5f) * variation + (sp - 0.5f) * variation * 0.8f) / 128f;
        r = br * k; g = bg * k; b = bb * k;
    }

    private static void OrganicPixel(float u, float v, uint seed, float br, float bg, float bb, float blotchVar, float grainVar, out float r, out float g, out float b)
    {
        float big = Fbm(u, v, 4, seed, 4);
        float fine = Fbm(u, v, 48, seed + 11, 3);
        float k = 1f + (big - 0.5f) * blotchVar / 100f + (fine - 0.5f) * grainVar / 100f;
        float hue = (Noise(u * 6f, v * 6f, 6, 6, seed + 77) - 0.5f) * 0.18f;
        r = br * k * (1f + hue); g = bg * k * (1f + hue * 0.4f); b = bb * k * (1f - hue * 0.6f);
    }

    private static void RockPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        float big = Fbm(u, v, 3, seed, 5);
        float ridge = MathF.Abs(Fbm(u, v, 6, seed + 19, 3) - 0.5f) * 2f;
        float fine = Fbm(u, v, 40, seed + 3, 3);
        float k = (0.55f + 0.75f * big) * (0.82f + 0.3f * ridge) * (0.9f + 0.2f * fine);
        r = 122f * k; g = 118f * k; b = 110f * k;
    }

    private static void WoodPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        const float Planks = 5f;
        float row = v * Planks;
        int ri = (int)row;
        float fy = row - ri;
        float edge = MathF.Min(fy, 1f - fy) / Planks;
        float grain = FbmAt(u, v, 3, 40, seed + (uint)ri * 7u, 4);
        float rings = 0.5f + 0.5f * MathF.Sin((v * 46f + grain * 7f + ri * 1.7f) * MathF.PI);
        float tone = 0.82f + 0.3f * Rand(ri, 5, seed);
        float k = tone * (0.74f + 0.3f * grain) * (0.86f + 0.14f * rings);
        if (edge < 0.012f) k *= 0.45f;
        else if (edge < 0.03f) k *= 0.82f;
        r = 132f * k; g = 92f * k; b = 56f * k;
    }

    private static void MetalPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        float brushed = FbmAt(u, v, 2, 64, seed + 3, 3);
        float seam = MathF.Abs(v - 0.5f) < 0.008f || MathF.Abs(u - 0.5f) < 0.008f ? 0.6f : 1f;
        float rivet = 1f;
        for (int sx = 0; sx < 2; sx++)
        {
            for (int sy = 0; sy < 2; sy++)
            {
                float dx = u - (0.08f + sx * 0.84f), dy = v - (0.08f + sy * 0.84f);
                float d2 = dx * dx + dy * dy;
                if (d2 < 0.00025f) rivet = 0.72f;
                else if (d2 < 0.0005f) rivet = 1.12f;
            }
        }
        float k = (0.74f + 0.44f * brushed) * seam * rivet;
        bool rust = (seed & 7) == 3;
        r = (rust ? 140f : 124f) * k; g = (rust ? 98f : 130f) * k; b = (rust ? 70f : 138f) * k;
    }

    private static void RoofPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        const float Rows = 8f, Tabs = 4f;
        float row = v * Rows;
        int ri = (int)row;
        float fy = row - ri;
        float x = u * Tabs + ((ri & 1) == 0 ? 0f : 0.5f);
        float fx = x - MathF.Floor(x);
        float edge = MathF.Min(MathF.Min(fy, 1f - fy) / Rows, MathF.Min(fx, 1f - fx) / Tabs);
        float tone = 0.84f + 0.3f * Rand(ri * 13 + Mod((int)MathF.Floor(x), 4), 7, seed);
        float grain = Fbm(u, v, 32, seed + 2, 3);
        float k = tone * (0.86f + 0.28f * grain) * (0.86f + 0.22f * (1f - fy));
        if (edge < 0.01f) k *= 0.5f;
        bool brown = (seed & 1) == 0;
        r = (brown ? 108f : 86f) * k; g = (brown ? 82f : 90f) * k; b = (brown ? 64f : 98f) * k;
    }

    private static void FabricPixel(float u, float v, uint seed, out float r, out float g, out float b)
    {
        float weave = 0.5f + 0.25f * MathF.Sin(u * 160f) * MathF.Sin(v * 160f) + 0.25f * MathF.Sin((u + v) * 90f);
        float n = Fbm(u, v, 10, seed, 3);
        float k = 0.72f + 0.28f * weave + 0.16f * (n - 0.5f);
        r = 118f * k; g = 84f * k; b = 72f * k;
    }

    private static void GlassPixel(float u, float v, uint seed, out float r, out float g, out float b, out float a)
    {
        float band = 0.5f + 0.5f * MathF.Sin((u + v) * 18f);
        float streak = MathF.Pow(band, 6f);
        r = 150f + 70f * streak; g = 188f + 55f * streak; b = 205f + 45f * streak;
        a = 120f + 60f * streak;
    }

    private static void LightPixel(float u, float v, float lr, float lg, float lb, out float r, out float g, out float b)
    {
        float dx = u - 0.5f, dy = v - 0.5f;
        float radial = 1f - Math.Clamp(MathF.Sqrt(dx * dx + dy * dy) * 1.6f, 0f, 1f);
        float k = 0.72f + 0.28f * radial;
        r = lr * k; g = lg * k; b = lb * k;
    }

    // ------------------------------------------------------------------ helpers

    private static float Noise(float x, float y, int px, int py, uint seed)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        float a = Rand(Mod(xi, px), Mod(yi, py), seed);
        float b = Rand(Mod(xi + 1, px), Mod(yi, py), seed);
        float c = Rand(Mod(xi, px), Mod(yi + 1, py), seed);
        float d = Rand(Mod(xi + 1, px), Mod(yi + 1, py), seed);
        return (a + (b - a) * fx) * (1f - fy) + (c + (d - c) * fx) * fy;
    }

    private static float Fbm(float u, float v, int freq, uint seed, int octaves)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        int f = freq;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * Noise(u * f, v * f, f, f, seed + (uint)o * 131u);
            norm += amp;
            amp *= 0.5f;
            f *= 2;
        }
        return sum / norm;
    }

    private static float FbmAt(float u, float v, int freqX, int freqY, uint seed, int octaves)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        int fx = freqX, fy = freqY;
        for (int o = 0; o < octaves; o++)
        {
            sum += amp * Noise(u * fx, v * fy, fx, fy, seed + (uint)o * 131u);
            norm += amp;
            amp *= 0.5f;
            fx *= 2;
            fy *= 2;
        }
        return sum / norm;
    }

    private static int Mod(int a, int m)
    {
        int r = a % m;
        return r < 0 ? r + m : r;
    }

    private static uint Hash(string s)
    {
        uint h = 2166136261u;
        foreach (char c in s) { h ^= c; h *= 16777619u; }
        return h;
    }

    private static uint Hash2(int x, int y, uint seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263) ^ (seed * 2654435761u);
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }
    }

    private static float Rand(int x, int y, uint seed) => (Hash2(x, y, seed) & 0xFFFFFFu) / 16777216f;

    private static byte B(float v) => (byte)System.Math.Clamp((int)System.Math.Round(v), 0, 255);
}
