using System.Globalization;
using SboxForge.Source1.KeyValues;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vtf;

namespace SboxForge.Source1.Vmt;

/// <summary>Resolved Source 1 VMT material (including Patch include/insert/replace inheritance).</summary>
public sealed class VmtMaterial
{
    public string SourcePath { get; set; } = "";
    public string ShaderName { get; set; } = "";
    public Dictionary<string, string> KeyValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> InheritanceChain { get; set; } = new();
    /// <summary>True when this material is a Patch VMT whose include base material is not in the VFS. The keys the patch itself defines are still kept.</summary>
    public bool MissingInclude { get; set; }
    /// <summary>Normalized id of the missing Patch include base material (empty otherwise).</summary>
    public string MissingIncludePath { get; set; } = "";
    public bool IsTool => ShaderName.Equals("Patch", StringComparison.OrdinalIgnoreCase) || SourcePath.StartsWith("tools/", StringComparison.OrdinalIgnoreCase);

    public string? Get(string key) => KeyValues.TryGetValue(key, out string? v) ? v : null;
    public string Get(string key, string fallback) => Get(key) ?? fallback;

    public bool GetBool(string key, bool fallback = false)
    {
        string? v = Get(key);
        if (v == null) return fallback;
        v = v.Trim();
        if (v.Equals("1", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
        if (v.Equals("0", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("no", StringComparison.OrdinalIgnoreCase)) return false;
        return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f != 0 : fallback;
    }

    public float GetFloat(string key, float fallback = 0)
    {
        string? v = Get(key);
        return v != null && float.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : fallback;
    }

    public (float R, float G, float B, float A) GetColor(string key, (float R, float G, float B, float A) fallback)
    {
        string? v = Get(key);
        if (string.IsNullOrWhiteSpace(v)) return fallback;
        // VMT colors are commonly wrapped in braces ("{220 100 30}") or brackets ("[0.5 0.8 0.9]").
        string trimmed = v.TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '[')) v = v.Replace("{", "").Replace("}", "").Replace("[", "").Replace("]", "");
        string[] parts = v.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
        var nums = new List<float>(4);
        foreach (var p in parts)
            if (float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) nums.Add(f);
        if (nums.Count == 0) return fallback;
        // Source allows either [r g b] in 0..1 or [r g b hue saturation] (0..255). Normalize large values.
        float r = nums[0], g = nums.Count > 1 ? nums[1] : nums[0], b = nums.Count > 2 ? nums[2] : nums[0];
        if (r > 1f || g > 1f || b > 1f) { r /= 255f; g /= 255f; b /= 255f; }
        return (r, g, b, nums.Count > 3 ? nums[3] : fallback.A);
    }

    public VmtMaterial Clone() => new()
    {
        SourcePath = SourcePath, ShaderName = ShaderName,
        KeyValues = new Dictionary<string, string>(KeyValues, StringComparer.OrdinalIgnoreCase),
        InheritanceChain = new List<string>(InheritanceChain),
        MissingInclude = MissingInclude, MissingIncludePath = MissingIncludePath,
    };
}

public static class VmtLoader
{
    public static string NormalizeMaterialId(string path)
    {
        string s = path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vmt", StringComparison.Ordinal)) s = s[..^4];
        return s.Trim();
    }

    public static string NormalizeTextureId(string path)
    {
        string s = path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vtf", StringComparison.Ordinal)) s = s[..^4];
        if (s.EndsWith(".png", StringComparison.Ordinal) || s.EndsWith(".tga", StringComparison.Ordinal)) s = s[..^4];
        return s;
    }

    /// <summary>Returns candidate VTF paths (materials/...vtf) for a VMT texture reference.</summary>
    public static string VtfPath(string materialOrTexturePath) => "materials/" + NormalizeTextureId(materialOrTexturePath) + ".vtf";

    public static VmtMaterial? Load(VirtualFileSystem vfs, string materialPath, int depth = 0, HashSet<string>? visiting = null)
    {
        if (depth > 16) return null;
        string id = NormalizeMaterialId(materialPath);
        if (id.Length == 0) return null;
        byte[]? data = vfs.ReadFile("materials/" + id + ".vmt");
        if (data == null)
        {
            // Some maps store broken or shortened names; match against the VFS before giving up.
            string? repaired = VfsNameRepair.For(vfs).RepairVmt(id);
            if (repaired == null || repaired.Equals(id, StringComparison.OrdinalIgnoreCase)) return null;
            id = repaired;
            data = vfs.ReadFile("materials/" + id + ".vmt");
            if (data == null) return null;
        }
        return Parse(data, id, vfs, depth, visiting);
    }

    public static VmtMaterial? LoadFromBytes(byte[] data, string sourceId, VirtualFileSystem? vfsForIncludes = null, int depth = 0)
    {
        return Parse(data, NormalizeMaterialId(sourceId), vfsForIncludes, depth, null);
    }

    private static VmtMaterial? Parse(byte[] data, string id, VirtualFileSystem? vfs, int depth, HashSet<string>? visiting)
    {
        visiting ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!visiting.Add(id)) return null;
        try
        {
            string text = System.Text.Encoding.UTF8.GetString(data).TrimEnd('\0');
            var root = KeyValues1.Parse(text);
            var block = root.Children.FirstOrDefault() ?? (root.Pairs.Count > 0 ? root : null);
            if (block == null) return null;
            string shader = block.Name;
            if (shader.Equals("Patch", StringComparison.OrdinalIgnoreCase))
            {
                string? include = block.Get("include");
                if (string.IsNullOrWhiteSpace(include)) return null;
                var baseMat = vfs != null ? Load(vfs, include, depth + 1, visiting) : null;
                // A missing include base (usually content from a Source game that is not installed) must not throw away
                // the patch's own keys: many patches replace $basetexture or $envmap and still convert. Keep the keys and
                // remember which base was missing so the exporter can report it.
                var result = baseMat != null
                    ? baseMat.Clone()
                    : new VmtMaterial { SourcePath = id, ShaderName = "LightmappedGeneric", MissingInclude = true, MissingIncludePath = NormalizeMaterialId(include) };
                result.InheritanceChain.Insert(0, id);
                // "insert" only adds missing keys; "replace" overwrites.
                foreach (var child in block.Children)
                {
                    if (child.Name.Equals("insert", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var kv in child.Pairs)
                            if (!result.KeyValues.ContainsKey(kv.Key)) result.KeyValues[kv.Key] = kv.Value;
                    }
                    else if (child.Name.Equals("replace", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var kv in child.Pairs) result.KeyValues[kv.Key] = kv.Value;
                    }
                    else if (child.Name.Equals("delete", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var kv in child.Pairs) result.KeyValues.Remove(kv.Key);
                    }
                }
                // Source patch materials may also contain direct key pairs; they behave like replace.
                foreach (var kv in block.Pairs)
                    if (!kv.Key.Equals("include", StringComparison.OrdinalIgnoreCase)) result.KeyValues[kv.Key] = kv.Value;
                return result;
            }
            var mat = new VmtMaterial { SourcePath = id, ShaderName = shader };
            foreach (var kv in block.Pairs) mat.KeyValues[kv.Key] = kv.Value;
            return mat;
        }
        catch
        {
            return null;
        }
        finally
        {
            visiting.Remove(id);
        }
    }

    public static RgbaImage? TryLoadTexture(VirtualFileSystem vfs, string textureReference, bool flipGreen = false)
    {
        if (string.IsNullOrWhiteSpace(textureReference)) return null;
        string raw = textureReference.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        var candidates = new List<string>();
        if (raw.EndsWith(".vtf", StringComparison.Ordinal)) candidates.Add(raw.StartsWith("materials/", StringComparison.Ordinal) ? raw : "materials/" + raw);
        else
        {
            string id = NormalizeTextureId(raw);
            candidates.Add("materials/" + id + ".vtf");
            candidates.Add("materials/" + raw);
        }
        foreach (string path in candidates)
        {
            byte[]? bytes = vfs.ReadFile(path);
            if (bytes == null) continue;
            try
            {
                var vtf = VtfTexture.Parse(bytes);
                var img = vtf.Decode();
                return flipGreen ? img.FlipGreen() : img;
            }
            catch
            {
                return null;
            }
        }
        // Repair shortened texture references (e.g. "roof07" -> "buildings/roof07") and retry once.
        string? repaired = VfsNameRepair.For(vfs).RepairVtf(NormalizeTextureId(raw));
        if (repaired != null)
        {
            byte[]? bytes = vfs.ReadFile("materials/" + repaired + ".vtf");
            if (bytes != null)
            {
                try
                {
                    var vtf = VtfTexture.Parse(bytes);
                    var img = vtf.Decode();
                    return flipGreen ? img.FlipGreen() : img;
                }
                catch
                {
                    return null;
                }
            }
        }
        return null;
    }
}

public sealed class SkyboxStitchResult
{
    public string SkyName { get; set; } = "";
    public RgbaImage? Image { get; set; }
    public List<string> MissingFaces { get; set; } = new();
    public bool Success => Image != null;
}

/// <summary>Stitches six Source skybox faces (up, dn, lf, rt, ft, bk) into one equirectangular sky texture.</summary>
public static class SkyboxStitcher
{
    private static readonly (string Suffix, string Direction)[] FaceOrder =
    {
        ("up", "up"), ("dn", "down"), ("lf", "left"), ("rt", "right"), ("ft", "front"), ("bk", "back"),
    };

    public static SkyboxStitchResult Stitch(VirtualFileSystem vfs, string skyName, int equirectWidth = 1024, int equirectHeight = 512)
    {
        var result = new SkyboxStitchResult { SkyName = skyName.ToLowerInvariant() };
        if (string.IsNullOrWhiteSpace(skyName)) return result;
        var faces = new RgbaImage?[6];
        for (int i = 0; i < 6; i++)
        {
            string suffix = FaceOrder[i].Suffix;
            string baseName = "skybox/" + skyName.ToLowerInvariant() + suffix;
            RgbaImage? img = VmtLoader.TryLoadTexture(vfs, "materials/" + baseName + ".vtf");
            if (img == null)
            {
                var vmt = VmtLoader.Load(vfs, baseName);
                if (vmt != null)
                {
                    string? tex = vmt.Get("$basetexture") ?? vmt.Get("$hdrbasetexture") ?? vmt.Get("$hdrcompressedtexture");
                    if (tex != null) img = VmtLoader.TryLoadTexture(vfs, tex);
                }
            }
            faces[i] = img;
            if (img == null) result.MissingFaces.Add(suffix);
        }
        if (faces.All(f => f == null)) return result;
        int W = System.Math.Max(64, equirectWidth), H = System.Math.Max(32, equirectHeight);
        var output = new RgbaImage(W, H);
        byte[] px = output.Pixels;
        for (int y = 0; y < H; y++)
        {
            double v = (y + 0.5) / H;
            double theta = v * System.Math.PI;
            double st = System.Math.Sin(theta), ct = System.Math.Cos(theta);
            for (int x = 0; x < W; x++)
            {
                double u = (x + 0.5) / W;
                double phi = (u - 0.5) * 2 * System.Math.PI;
                double dx = System.Math.Cos(phi) * st, dy = System.Math.Sin(phi) * st, dz = ct;
                SampleCubemap(faces, dx, dy, dz, out byte r, out byte g, out byte b);
                int o = (y * W + x) * 4;
                px[o] = r; px[o + 1] = g; px[o + 2] = b; px[o + 3] = 255;
            }
        }
        result.Image = output;
        return result;
    }

    private static void SampleCubemap(RgbaImage?[] faces, double dx, double dy, double dz, out byte r, out byte g, out byte b)
    {
        double ax = System.Math.Abs(dx), ay = System.Math.Abs(dy), az = System.Math.Abs(dz);
        int face; double uc, vc;
        if (az >= ax && az >= ay)
        {
            if (dz >= 0) { face = 0; uc = dx / az; vc = -dy / az; } // up (+Z), top of image points +Y-ish
            else { face = 1; uc = dx / az; vc = dy / az; } // down (-Z)
        }
        else if (ax >= ay)
        {
            if (dx >= 0) { face = 3; uc = -dy / ax; vc = -dz / ax; } // right (+X)
            else { face = 2; uc = dy / ax; vc = -dz / ax; } // left (-X)
        }
        else
        {
            if (dy >= 0) { face = 5; uc = dx / ay; vc = -dz / ay; } // back (+Y)
            else { face = 4; uc = -dx / ay; vc = -dz / ay; } // front (-Y)
        }
        var img = faces[face];
        if (img == null)
        {
            r = g = 96; b = 112;
            return;
        }
        double fx = (uc * 0.5 + 0.5) * img.Width - 0.5;
        double fy = (vc * 0.5 + 0.5) * img.Height - 0.5;
        int x0 = (int)System.Math.Floor(fx), y0 = (int)System.Math.Floor(fy);
        double tx = fx - x0, ty = fy - y0;
        var p00 = img.Get(x0, y0); var p10 = img.Get(x0 + 1, y0); var p01 = img.Get(x0, y0 + 1); var p11 = img.Get(x0 + 1, y0 + 1);
        r = (byte)System.Math.Clamp((int)System.Math.Round((p00.R * (1 - tx) + p10.R * tx) * (1 - ty) + (p01.R * (1 - tx) + p11.R * tx) * ty), 0, 255);
        g = (byte)System.Math.Clamp((int)System.Math.Round((p00.G * (1 - tx) + p10.G * tx) * (1 - ty) + (p01.G * (1 - tx) + p11.G * tx) * ty), 0, 255);
        b = (byte)System.Math.Clamp((int)System.Math.Round((p00.B * (1 - tx) + p10.B * tx) * (1 - ty) + (p01.B * (1 - tx) + p11.B * tx) * ty), 0, 255);
    }
}
