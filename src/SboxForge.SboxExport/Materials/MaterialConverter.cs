using System.Globalization;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;

namespace SboxForge.SboxExport.Materials;

public sealed class MaterialConvertOptions
{
    public string AddonRoot { get; set; } = "";
    public bool FlipNormalMapY { get; set; } = true;
    public int SkyWidth { get; set; } = 1024;
    public int SkyHeight { get; set; } = 512;
    public int MaxTextureSize { get; set; } = 0;
    /// <summary>Auto polish: derive a new normal-map texture from the colour texture for materials that have none.</summary>
    public bool AutoPolish { get; set; }
    /// <summary>Measured Source vertex alpha (0..1) per WorldVertexTransition material: the share of the surface that
    /// shows the second texture. Materials that are not listed use 0 (base texture only).</summary>
    public Dictionary<string, float> WvtBlendWeights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class MaterialConversionResult
{
    public string SourceMaterial { get; set; } = "";
    public string VmatPath { get; set; } = "";
    public bool Converted { get; set; }
    public bool Fallback { get; set; }
    /// <summary>True when the material uses a procedurally generated stand-in texture because its source art was not found.</summary>
    public bool Generated { get; set; }
    /// <summary>True when the stand-in exists because Source files (a VMT, a Patch base or a base texture) are missing. Water/refract stand-ins that have no colour texture by design are not counted.</summary>
    public bool MissingContent { get; set; }
    public string Shader { get; set; } = "";
    public bool Translucent { get; set; }
    public bool AlphaTest { get; set; }
    public bool TwoSided { get; set; }
    public string Message { get; set; } = "";
    /// <summary>True when auto polish generated the material's normal map from its colour texture.</summary>
    public bool DerivedNormal { get; set; }
    public List<string> Textures { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    /// <summary>Generated texture PNG bytes keyed by semantic (color, normal, roughness, translucency, emission, metalness).</summary>
    public Dictionary<string, byte[]> Images { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Converts Source materials into s&amp;box materials: VMT → VMAT, VTF → PNG (color/normal/roughness/translucency/emission), skybox stitching and generated tool/fallback materials.</summary>
public sealed class MaterialConverter
{
    public const string FallbackId = "sboxforge/fallback";
    public const string FallbackColorPath = "materials/sboxforge/fallback_color.png";

    private readonly VirtualFileSystem _vfs;
    private readonly MaterialConvertOptions _options;
    private readonly Dictionary<string, MaterialConversionResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    // Content-keyed PNG cache: materials that resolve to the same image share one PNG file instead of writing copies.
    private readonly Dictionary<string, string> _writtenPngs = new(StringComparer.Ordinal);
    private bool _fallbackWritten;

    public string AddonRoot => _options.AddonRoot;
    public IReadOnlyDictionary<string, MaterialConversionResult> Cache => _cache;

    public MaterialConverter(VirtualFileSystem vfs, MaterialConvertOptions options)
    {
        _vfs = vfs ?? throw new ArgumentNullException(nameof(vfs));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.AddonRoot = Path.GetFullPath(_options.AddonRoot);
    }

    public static string ToolMaterialPath(string toolName)
    {
        string n = (toolName ?? "").Trim().ToLowerInvariant();
        if (n.StartsWith("tools/", StringComparison.Ordinal)) n = n["tools/".Length..];
        n = new string(n.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (n.Length == 0) n = "toolsnodraw";
        return "materials/sboxforge/tools_" + n + ".vmat";
    }

    public string WritePng(string relativePath, RgbaImage image)
    {
        if (_options.MaxTextureSize > 0 && (image.Width > _options.MaxTextureSize || image.Height > _options.MaxTextureSize))
            image = image.Downscale(_options.MaxTextureSize);
        // Many source materials (for example per-position map materials) resolve to the same picture. Write the
        // picture once and let every material point at that one PNG: fewer files, fewer texture compiles.
        string key = ContentHash(image);
        if (_writtenPngs.TryGetValue(key, out string? shared)) return shared;
        string full = Path.Combine(_options.AddonRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        image.SavePng(full);
        _writtenPngs[key] = relativePath;
        return relativePath;
    }

    private static string ContentHash(RgbaImage image)
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA1);
        Span<byte> head = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(head, image.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(head[4..], image.Height);
        sha.AppendData(head);
        sha.AppendData(image.Pixels);
        return System.Convert.ToHexString(sha.GetHashAndReset());
    }

    // ---------------------------------------------------------------------------------------------
    // Generated materials: fallback + tools
    // ---------------------------------------------------------------------------------------------

    public static RgbaImage CreateFallbackImage(int size = 128)
    {
        var img = new RgbaImage(size, size);
        int cell = System.Math.Max(4, size / 8);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool checker = ((x / cell) + (y / cell)) % 2 == 0;
            byte r = checker ? (byte)255 : (byte)40;
            byte g = checker ? (byte)0 : (byte)40;
            byte b = checker ? (byte)220 : (byte)40;
            int o = (y * size + x) * 4;
            img.Pixels[o] = r; img.Pixels[o + 1] = g; img.Pixels[o + 2] = b; img.Pixels[o + 3] = 255;
        }
        return img;
    }

    public static (byte R, byte G, byte B) ToolColor(string toolName)
    {
        string n = (toolName ?? "").ToLowerInvariant();
        if (n.Contains("clip")) return (255, 90, 170);
        if (n.Contains("trigger")) return (255, 170, 40);
        if (n.Contains("skybox")) return (70, 130, 255);
        if (n.Contains("invisible")) return (160, 160, 200);
        if (n.Contains("black")) return (16, 16, 16);
        if (n.Contains("areaportal")) return (120, 255, 120);
        if (n.Contains("occluder")) return (255, 120, 120);
        if (n.Contains("hint")) return (220, 220, 100);
        return (190, 190, 200);
    }

    public static RgbaImage CreateToolImage(string toolName, int size = 128)
    {
        var (r, g, b) = ToolColor(toolName);
        var img = new RgbaImage(size, size);
        int stripe = System.Math.Max(4, size / 16);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool line = ((x + y) / stripe) % 4 == 0;
            int border = System.Math.Min(System.Math.Min(x, y), System.Math.Min(size - 1 - x, size - 1 - y));
            float shade = line ? 0.72f : 1.0f;
            if (border < 2) shade = 0.55f;
            int o = (y * size + x) * 4;
            img.Pixels[o] = (byte)System.Math.Clamp((int)(r * shade), 0, 255);
            img.Pixels[o + 1] = (byte)System.Math.Clamp((int)(g * shade), 0, 255);
            img.Pixels[o + 2] = (byte)System.Math.Clamp((int)(b * shade), 0, 255);
            img.Pixels[o + 3] = 255;
        }
        return img;
    }

    public void EnsureFallback()
    {
        if (_fallbackWritten) return;
        _fallbackWritten = true;
        string colorRel = WritePng(FallbackColorPath, CreateFallbackImage());
        string vmatRel = "materials/sboxforge/fallback.vmat";
        string text = VmatTranspiler.BuildComplexVmat(null, FallbackId, colorRel, null, null, null, null, null, (1f, 1f, 1f, 1f), false, false, false, false, false, 1f);
        WriteText(vmatRel, text);
    }

    private MaterialConversionResult ConvertTool(string id)
    {
        string toolName = id["tools/".Length..];
        if (toolName.Length == 0) toolName = "toolsnodraw";
        string safe = new string(toolName.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (safe.Length == 0) safe = "toolsnodraw";
        string colorRel = WritePng($"materials/sboxforge/tools_{safe}_color.png", CreateToolImage(toolName));
        var (r, g, b) = ToolColor(toolName);
        string vmatRel = ToolMaterialPath(toolName);
        bool translucent = toolName.Contains("clip") || toolName.Contains("trigger") || toolName.Contains("invisible") || toolName.Contains("areaportal");
        WriteText(vmatRel, VmatTranspiler.BuildToolVmat(toolName, colorRel, (r / 255f, g / 255f, b / 255f, 1f), translucent));
        var res = new MaterialConversionResult
        {
            SourceMaterial = id, VmatPath = vmatRel, Converted = true, Fallback = false, Shader = "tool", Message = "Generated tool material",
        };
        res.Textures.Add(colorRel);
        res.Images["color"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, colorRel));
        _cache[id] = res;
        return res;
    }

    /// <summary>Writes a flat colour repair material (sboxforge/flat_&lt;rrggbb&gt;): a tiny solid colour texture and an unlit-free complex VMAT.</summary>
    private MaterialConversionResult ConvertFlat(string id)
    {
        MaterialAudit.TryParseFlatColor(id, out byte r, out byte g, out byte b);
        string hex = MaterialAudit.FlatColorHex(id);
        string colorRel = WritePng($"materials/sboxforge/flat_{hex}_color.png", RgbaImage.Solid(16, 16, r, g, b));
        string vmatRel = $"materials/{id}.vmat";
        WriteText(vmatRel, VmatTranspiler.BuildFlatVmat(id, colorRel, (r / 255f, g / 255f, b / 255f, 1f)));
        var res = new MaterialConversionResult
        {
            SourceMaterial = id, VmatPath = vmatRel, Converted = true, Fallback = false, Generated = false, Shader = "flat",
            Message = $"Flat colour #{hex}",
        };
        res.Textures.Add(colorRel);
        res.Images["color"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, colorRel));
        _cache[id] = res;
        return res;
    }

    // ---------------------------------------------------------------------------------------------
    // Material conversion
    // ---------------------------------------------------------------------------------------------

    public MaterialConversionResult Convert(string sourceMaterial, string skyName = "")
    {
        string id = VmtLoader.NormalizeMaterialId(sourceMaterial ?? "");
        string recordKey = id;
        if (id.Length == 0 && !string.IsNullOrWhiteSpace(skyName))
        {
            id = "skybox/" + skyName.Trim().ToLowerInvariant();
            recordKey = id;
        }
        if (recordKey.Length == 0) recordKey = "<empty>";
        if (_cache.TryGetValue(recordKey, out var cached)) return cached;
        if (id.Length == 0) return GeneratedStandIn(recordKey, "Material name was empty; generated a stand-in material");
        if (id.StartsWith("tools/", StringComparison.Ordinal)) return ConvertTool(id);
        if (MaterialAudit.IsFlatColorId(id)) return ConvertFlat(id);

        // Some maps store broken or shortened material names (e.g. "roof07" for "buildings/roof07"). Resolve them
        // here so the VMAT output path and the mesh remapping agree on the real material id.
        if (!id.StartsWith("skybox/", StringComparison.OrdinalIgnoreCase) && !_vfs.Exists("materials/" + id + ".vmt"))
        {
            string? repaired = VfsNameRepair.For(_vfs).RepairVmt(id);
            if (repaired != null && !repaired.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                id = repaired;
                if (_cache.TryGetValue(id, out var cachedRepaired))
                {
                    _cache[recordKey] = cachedRepaired;
                    return cachedRepaired;
                }
            }
        }

        VmtMaterial? vmt = VmtLoader.Load(_vfs, id);
        bool isSkyName = id.StartsWith("skybox/", StringComparison.OrdinalIgnoreCase);
        if (vmt == null && !isSkyName) return GeneratedStandIn(id, "VMT not found in VFS; generated a stand-in material");

        MaterialConversionResult result;
        // Skybox names rarely have a materials/skybox/<name>.vmt; the six face textures are stitched directly.
        // TryConvertSky always returns a sky.shader material (with a generated stand-in sky if no faces exist).
        if (isSkyName && (vmt == null || vmt.ShaderName.Equals("Sky", StringComparison.OrdinalIgnoreCase)))
        {
            var sky = TryConvertSky(id, vmt ?? new VmtMaterial { SourcePath = id + ".vmt", ShaderName = "Sky" });
            _cache[recordKey] = sky;
            return sky;
        }
        if (vmt == null) return GeneratedStandIn(id, "VMT not found in VFS; generated a stand-in material");
        try
        {
            result = ConvertComplex(id, vmt);
        }
        catch (Exception ex)
        {
            result = GeneratedStandIn(id, "Material conversion failed (" + ex.Message + "); generated a stand-in material");
        }
        _cache[recordKey] = result;
        return result;
    }

    /// <summary>Writes a procedural stand-in material named after the source material so nothing renders as a missing-texture checker.</summary>
    private MaterialConversionResult GeneratedStandIn(string id, string message)
    {
        string slug = Slug(id);
        var standInImage = ProceduralTexture.Create(id, 256);
        string colorRel = WritePng($"materials/sboxforge/generated/{slug}_color.png", standInImage);
        // A stand-in is already a placeholder pattern; a derived normal map would only add fake relief and files.
        string vmatRel = $"materials/sboxforge/generated/{slug}.vmat";
        string text = VmatTranspiler.BuildComplexVmat(null, "sboxforge/generated/" + slug, colorRel, null, null, null, null, null, (1f, 1f, 1f, 1f), false, false, false, false, false, 1f);
        WriteText(vmatRel, text);
        var res = new MaterialConversionResult
        {
            SourceMaterial = id, VmatPath = vmatRel, Converted = true, Fallback = false, Generated = true, MissingContent = true, Shader = "generated", Message = message,
        };
        res.Warnings.Add(message);
        res.Textures.Add(colorRel);
        res.Images["color"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, colorRel));
        _cache[id] = res;
        return res;
    }

    private static string Slug(string id)
    {
        string lower = (id ?? "").ToLowerInvariant();
        var sb = new System.Text.StringBuilder(64);
        foreach (char c in lower)
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        string s = sb.ToString().Trim('_');
        if (s.Length > 64) s = s[..64];
        if (s.Length == 0) s = "material";
        uint hash = 2166136261u;
        foreach (char c in lower) { hash ^= c; hash *= 16777619u; }
        return s + "_" + (hash & 0xFFFF).ToString("x4");
    }

    private MaterialConversionResult Fallback(string id, string message)
    {
        EnsureFallback();
        var res = new MaterialConversionResult
        {
            SourceMaterial = id, VmatPath = DefaultAssetResolver.FallbackMaterialPath, Converted = false, Fallback = true, MissingContent = true, Shader = "fallback", Message = message,
        };
        res.Warnings.Add(message);
        _cache[id] = res;
        return res;
    }

    private void WriteText(string relativePath, string text)
    {
        string full = Path.Combine(_options.AddonRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>Vertical sky gradient used when the Source skybox face textures are missing.</summary>
    public static RgbaImage CreateFallbackSky(int width, int height)
    {
        var img = new RgbaImage(width, height);
        for (int y = 0; y < height; y++)
        {
            float t = height > 1 ? (float)y / (height - 1) : 0f;
            byte r, g, b;
            if (t < 0.5f)
            {
                float k = t / 0.5f;
                r = (byte)System.Math.Round(70 + (190 - 70) * k); g = (byte)System.Math.Round(110 + (215 - 110) * k); b = (byte)System.Math.Round(180 + (240 - 180) * k);
            }
            else
            {
                float k = (t - 0.5f) / 0.5f;
                r = (byte)System.Math.Round(190 + (60 - 190) * k); g = (byte)System.Math.Round(215 + (70 - 215) * k); b = (byte)System.Math.Round(240 + (85 - 240) * k);
            }
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4;
                img.Pixels[o] = r; img.Pixels[o + 1] = g; img.Pixels[o + 2] = b; img.Pixels[o + 3] = 255;
            }
        }
        return img;
    }

    private MaterialConversionResult TryConvertSky(string id, VmtMaterial vmt)
    {
        string skyName = id.StartsWith("skybox/", StringComparison.OrdinalIgnoreCase) ? id["skybox/".Length..] : Path.GetFileName(id);
        string safe = new string(skyName.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());
        if (safe.Length == 0) safe = "sky";
        var stitched = SkyboxStitcher.Stitch(_vfs, skyName, _options.SkyWidth, _options.SkyHeight);
        bool synthesised = !stitched.Success || stitched.Image == null;
        var image = synthesised ? CreateFallbackSky(System.Math.Max(64, _options.SkyWidth), System.Math.Max(32, _options.SkyHeight)) : stitched.Image!;
        string pngRel = WritePng($"materials/skybox/{safe}.png", image);
        string vmatRel = $"materials/skybox/{safe}.vmat";
        var result = new MaterialConversionResult
        {
            SourceMaterial = skyName, VmatPath = vmatRel, Converted = true, Fallback = false, Shader = "sky",
            Message = synthesised ? "Skybox textures not found; generated a stand-in sky"
                : stitched.MissingFaces.Count > 0 ? "Skybox converted; missing faces: " + string.Join(", ", stitched.MissingFaces) : "Skybox converted",
        };
        result.Textures.Add(pngRel);
        result.Images["sky"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, pngRel));
        if (synthesised) result.Warnings.Add("Skybox textures were not found; generated a stand-in sky texture.");
        else if (stitched.MissingFaces.Count > 0) result.Warnings.Add("Skybox faces missing: " + string.Join(", ", stitched.MissingFaces));
        string text = VmatTranspiler.BuildSkyVmat(pngRel, id, vmt);
        WriteText(vmatRel, text);
        _cache[id] = result;
        if (!_cache.ContainsKey("skybox/" + skyName)) _cache["skybox/" + skyName] = result;
        return result;
    }

    private MaterialConversionResult ConvertComplex(string id, VmtMaterial vmt)
    {
        var result = new MaterialConversionResult { SourceMaterial = id, VmatPath = $"materials/{id}.vmat", Converted = true, Fallback = false, Shader = vmt.ShaderName };
        string shader = (vmt.ShaderName ?? "").ToLowerInvariant();
        bool isWater = shader == "water";
        bool isRefract = shader == "refract";
        bool isUnlit = shader.StartsWith("unlitgeneric", StringComparison.Ordinal) || shader.StartsWith("unlittwotexture", StringComparison.Ordinal);
        bool translucent = isWater || isRefract || vmt.GetBool("$translucent");
        bool selfIllum = vmt.GetBool("$selfillum") || vmt.Get("$selfillummask") != null;

        RgbaImage? baseImage = null;
        string? baseRef = vmt.Get("$basetexture") ?? vmt.Get("$hdrbasetexture") ?? vmt.Get("$hdrcompressedtexture");
        if (string.IsNullOrWhiteSpace(baseRef)) baseRef = null;
        if (baseRef == null && isWater)
        {
            // Water has no color texture of its own; it shows the material below through refraction. Use that material's base texture.
            string? bottom = vmt.Get("$bottommaterial");
            if (!string.IsNullOrWhiteSpace(bottom))
            {
                var bottomVmt = VmtLoader.Load(_vfs, bottom!);
                string? bottomRef = bottomVmt?.Get("$basetexture") ?? bottomVmt?.Get("$hdrbasetexture");
                if (!string.IsNullOrWhiteSpace(bottomRef))
                {
                    var belowImage = VmtLoader.TryLoadTexture(_vfs, bottomRef!);
                    if (belowImage != null) { baseImage = belowImage; baseRef = bottomRef; }
                }
            }
        }
        if (baseImage == null && baseRef != null) baseImage = VmtLoader.TryLoadTexture(_vfs, baseRef);
        string? colorPath = null;
        byte[] colorBytes;
        // Colour image that auto polish may turn into a derived normal map when the material has no bump map.
        RgbaImage? detailSource = null;
        // True when the colour texture is a generated stand-in (the source art was not found).
        bool generatedStandIn = false;
        if (baseImage != null)
        {
            string blendRef = vmt.Get("$basetexture2") ?? "";
            RgbaImage finalColor = baseImage;
            if (shader == "worldvertextransition" && !string.IsNullOrWhiteSpace(blendRef))
            {
                var image2 = VmtLoader.TryLoadTexture(_vfs, blendRef);
                if (image2 != null)
                {
                    // The Source material blends two tiled textures with the mesh vertex alpha, which the s&box
                    // standard shader cannot read. Mix both pictures into one texture with a seamless mask, covering
                    // the share of the second texture that the map's vertex alpha really uses.
                    float weight = _options.WvtBlendWeights.TryGetValue(id, out float measured) ? measured : 0f;
                    finalColor = BlendImages(baseImage, image2, weight, id);
                }
                else result.Warnings.Add($"Blend texture '{blendRef}' was not found; using the base texture only.");
            }
            detailSource = finalColor;
            colorPath = WritePng($"materials/{id}_color.png", finalColor);
            colorBytes = File.ReadAllBytes(Path.Combine(_options.AddonRoot, colorPath));
            result.Textures.Add(colorPath);
            result.Images["color"] = colorBytes;
        }
        else
        {
            // The VMT exists but its base texture is missing everywhere: build a stand-in from the texture name.
            // For a Patch whose include base is missing, the base material name is the best description of the surface.
            string standInName = !string.IsNullOrWhiteSpace(baseRef) ? baseRef! : (vmt.MissingInclude && vmt.MissingIncludePath.Length > 0 ? vmt.MissingIncludePath : id);
            var standIn = ProceduralTexture.Create(standInName, 256);
            detailSource = standIn;
            generatedStandIn = true;
            colorPath = WritePng($"materials/{id}_color.png", standIn);
            colorBytes = File.ReadAllBytes(Path.Combine(_options.AddonRoot, colorPath));
            result.Textures.Add(colorPath);
            result.Images["color"] = colorBytes;
            result.Generated = true;
            // Water/refract materials often have no color texture at all, and "_rt_*" names are runtime render targets:
            // a generated stand-in is expected there, so do not report it as a missing texture.
            bool expectedStandIn = baseRef == null || baseRef.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase);
            if (vmt.MissingInclude && vmt.MissingIncludePath.Length > 0)
            {
                result.Warnings.Add($"Base material '{vmt.MissingIncludePath}' was not found; using a generated stand-in texture.");
                result.MissingContent = true;
            }
            else if (!expectedStandIn)
            {
                result.Warnings.Add($"Base texture '{baseRef}' was not found; using a generated stand-in texture.");
                result.MissingContent = true;
            }
        }

        // Normal map + roughness from bumpmap alpha (specular mask).
        string? normalPath = null;
        RgbaImage? normalImage = null;
        string? bumpRef = vmt.Get("$bumpmap") ?? vmt.Get("$normalmap");
        if (string.IsNullOrWhiteSpace(bumpRef) && (isWater || isRefract)) bumpRef = vmt.Get("$dudvmap");
        if (!string.IsNullOrWhiteSpace(bumpRef))
        {
            normalImage = VmtLoader.TryLoadTexture(_vfs, bumpRef!, _options.FlipNormalMapY);
            if (normalImage != null)
            {
                normalPath = WritePng($"materials/{id}_normal.png", normalImage);
                result.Textures.Add(normalPath);
                result.Images["normal"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, normalPath));
            }
            else result.Warnings.Add($"Normal map '{bumpRef}' was not found.");
        }
        // Auto polish: the material has a colour texture but no normal map, so derive a soft one from its luminance.
        // Only solid, opaque, single-sided surfaces get one (the same traits the VMAT uses); stand-ins keep their colour.
        if (normalPath == null && _options.AutoPolish && detailSource != null && !generatedStandIn && VmatTranspiler.WantsDerivedNormal(vmt, id))
        {
            var derived = DeriveNormalMap(detailSource);
            if (derived != null)
            {
                normalPath = WritePng($"materials/{id}_normal.png", derived);
                result.Textures.Add(normalPath);
                result.Images["normal"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, normalPath));
                result.DerivedNormal = true;
            }
        }

        string? roughnessPath = null;
        string? envMaskRef = vmt.Get("$envmapmask");
        if (!string.IsNullOrWhiteSpace(envMaskRef))
        {
            var maskImg = VmtLoader.TryLoadTexture(_vfs, envMaskRef!);
            if (maskImg != null)
            {
                roughnessPath = WritePng($"materials/{id}_roughness.png", maskImg.LuminanceMask().RoughnessFromSpecular());
                result.Textures.Add(roughnessPath);
                result.Images["roughness"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, roughnessPath));
            }
        }
        if (roughnessPath == null && normalImage != null && HasAlphaVariation(normalImage))
        {
            roughnessPath = WritePng($"materials/{id}_roughness.png", normalImage.AlphaAsSpecularMask().RoughnessFromSpecular());
            result.Textures.Add(roughnessPath);
            result.Images["roughness"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, roughnessPath));
        }

        // Translucency map from base alpha. The s&box complex/standard shaders take opacity from the alpha channel of
        // TextureTranslucency, so the opacity goes into alpha (white RGB keeps the map bright for alpha-weighted mips).
        string? translucencyPath = null;
        if (translucent && baseImage != null && HasAlphaVariation(baseImage))
        {
            var t = new RgbaImage(baseImage.Width, baseImage.Height);
            for (int i = 0; i < t.Pixels.Length; i += 4)
            {
                t.Pixels[i] = 255; t.Pixels[i + 1] = 255; t.Pixels[i + 2] = 255; t.Pixels[i + 3] = baseImage.Pixels[i + 3];
            }
            translucencyPath = WritePng($"materials/{id}_translucency.png", t);
            result.Textures.Add(translucencyPath);
            result.Images["translucency"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, translucencyPath));
        }

        // Emission / self-illumination mask.
        string? emissionPath = null;
        if (selfIllum)
        {
            string? emRef = vmt.Get("$selfillummask");
            RgbaImage? em = !string.IsNullOrWhiteSpace(emRef) ? VmtLoader.TryLoadTexture(_vfs, emRef!) : null;
            byte[] emBytes;
            if (em != null) emBytes = em.LuminanceMask().ToPngBytes();
            else emBytes = colorBytes;
            emissionPath = WritePng($"materials/{id}_emission.png", DecodePng(emBytes));
            result.Textures.Add(emissionPath);
            result.Images["emission"] = File.ReadAllBytes(Path.Combine(_options.AddonRoot, emissionPath));
        }

        // Explicit metalness scalar texture (when the VMT asks for metalness).
        string? metalnessPath = null;
        float metal = vmt.GetFloat("$metalness", -1f);
        if (metal >= 0f)
        {
            var m = RgbaImage.Solid(8, 8, (byte)System.Math.Clamp((int)(metal * 255f), 0, 255), (byte)System.Math.Clamp((int)(metal * 255f), 0, 255), (byte)System.Math.Clamp((int)(metal * 255f), 0, 255));
            metalnessPath = WritePng($"materials/{id}_metalness.png", m);
            result.Textures.Add(metalnessPath);
            result.Images["metalness"] = m.ToPngBytes();
        }

        string? TexturePath(string key, string semantic) => semantic switch
        {
            "color" => key == "$basetexture" || key == "$hdrbasetexture" || key == "$hdrcompressedtexture" ? colorPath : null,
            "normal" => normalPath,
            "roughness" => roughnessPath,
            "translucency" => translucencyPath,
            "emission" => emissionPath,
            "metalness" => metalnessPath,
            _ => null,
        };

        var transpiled = VmatTranspiler.Transpile(vmt, id, TexturePath);
        result.Shader = transpiled.Shader;
        result.Translucent = transpiled.Translucent;
        result.AlphaTest = transpiled.AlphaTest;
        result.TwoSided = transpiled.TwoSided;
        result.Warnings.AddRange(transpiled.Warnings);
        result.Textures = result.Textures.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        result.Message = result.Warnings.Count == 0 ? "Converted" : string.Join(" ", result.Warnings);
        WriteText(result.VmatPath, transpiled.Text);
        _cache[id] = result;
        return result;
    }

    public const int DerivedNormalMaxSize = 256;
    private const float DerivedNormalStrength = 1.5f;

    /// <summary>
    /// Auto polish detail texture: derives a tangent-space normal map from the luminance of a colour texture (Sobel
    /// gradient of a lightly blurred height field). The map uses the same green-up convention as the flipped Source
    /// bump maps, so it plugs into the exported complex shader as TextureNormal.
    /// </summary>
    public static RgbaImage? DeriveNormalMap(RgbaImage? color, int maxSize = DerivedNormalMaxSize, float strength = DerivedNormalStrength)
    {
        if (color == null || color.Width < 2 || color.Height < 2) return null;
        var src = maxSize > 0 && System.Math.Max(color.Width, color.Height) > maxSize ? color.Downscale(maxSize) : color;
        int w = src.Width, h = src.Height;
        var height = new float[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = src.Get(x, y);
            height[y * w + x] = (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255f;
        }
        // Light 3x3 box blur keeps single-pixel noise from turning into a grainy normal map.
        var blurred = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            int y0 = y > 0 ? y - 1 : 0, y1 = y + 1 < h ? y + 1 : h - 1;
            for (int x = 0; x < w; x++)
            {
                int x0 = x > 0 ? x - 1 : 0, x1 = x + 1 < w ? x + 1 : w - 1;
                float sum = 0f;
                for (int yy = y0; yy <= y1; yy++)
                for (int xx = x0; xx <= x1; xx++) sum += height[yy * w + xx];
                blurred[y * w + x] = sum / ((y1 - y0 + 1) * (x1 - x0 + 1));
            }
        }
        var img = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        {
            int ym = y > 0 ? y - 1 : 0, yp = y + 1 < h ? y + 1 : h - 1;
            for (int x = 0; x < w; x++)
            {
                int xm = x > 0 ? x - 1 : 0, xp = x + 1 < w ? x + 1 : w - 1;
                float tl = blurred[ym * w + xm], tc = blurred[ym * w + x], tr = blurred[ym * w + xp];
                float ml = blurred[y * w + xm], mr = blurred[y * w + xp];
                float bl = blurred[yp * w + xm], bc = blurred[yp * w + x], br = blurred[yp * w + xp];
                float gx = ((tr + 2f * mr + br) - (tl + 2f * ml + bl)) * 0.125f; // d(height)/dx
                float gy = ((bl + 2f * bc + br) - (tl + 2f * tc + tr)) * 0.125f; // d(height)/d(row), rows run down
                // Green-up tangent space: nx = -dh/dx, ny = +dh/d(row), nz = 1.
                float nx = -gx * strength, ny = gy * strength;
                float inv = 1f / MathF.Sqrt(nx * nx + ny * ny + 1f);
                nx *= inv; ny *= inv;
                int o = (y * w + x) * 4;
                img.Pixels[o] = NormalByte(nx * 0.5f + 0.5f);
                img.Pixels[o + 1] = NormalByte(ny * 0.5f + 0.5f);
                img.Pixels[o + 2] = NormalByte(inv * 0.5f + 0.5f);
                img.Pixels[o + 3] = 255;
            }
        }
        return img;
    }

    private static byte NormalByte(float v) => (byte)System.Math.Clamp((int)System.Math.Round(v * 255f), 0, 255);

    private static bool HasAlphaVariation(RgbaImage image)
    {
        byte min = 255, max = 0;
        for (int i = 3; i < image.Pixels.Length; i += 4)
        {
            byte a = image.Pixels[i];
            if (a < min) min = a;
            if (a > max) max = a;
            if (max - min > 8) return true;
        }
        return false;
    }

    /// <summary>
    /// Terrain blend for WorldVertexTransition materials. Source blends two tiled textures per vertex with a painted
    /// alpha mask that the s&amp;box standard shader cannot read, so the two pictures are mixed into one texture with a
    /// seamless organic mask. <paramref name="weight"/> is the measured share of the second texture (0 = base
    /// texture only, 1 = second texture only). The mask repeats at the texture edges, so the result tiles without the
    /// horizontal bands a top-to-bottom fade produces.
    /// </summary>
    public static RgbaImage BlendImages(RgbaImage a, RgbaImage b, float weight = 0f, string seed = "")
    {
        weight = System.Math.Clamp(float.IsFinite(weight) ? weight : 0f, 0f, 1f);
        if (weight <= 0.005f) return a;
        if (weight >= 0.995f) return b;
        int w = System.Math.Max(a.Width, b.Width), h = System.Math.Max(a.Height, b.Height);
        // Seamless cloud mask: four octaves of value noise on lattices that wrap at the image edge.
        var mask = new float[w * h];
        uint state = 2166136261u;
        foreach (char ch in seed ?? "") { state ^= char.ToLowerInvariant(ch); state *= 16777619u; }
        if (state == 0) state = 1;
        float amplitude = 1f;
        for (int octave = 0, cells = 4; octave < 4; octave++, cells *= 2, amplitude *= 0.55f)
        {
            int g = cells;
            var lattice = new float[g * g];
            for (int i = 0; i < lattice.Length; i++)
            {
                state ^= state << 13; state ^= state >> 17; state ^= state << 5;
                lattice[i] = (state & 0xFFFF) / 65535f;
            }
            for (int y = 0; y < h; y++)
            {
                float fy = (float)y / h * g;
                int y0 = (int)fy;
                float ty = fy - y0;
                ty = ty * ty * (3f - 2f * ty);
                int y1 = (y0 + 1) % g;
                y0 %= g;
                for (int x = 0; x < w; x++)
                {
                    float fx = (float)x / w * g;
                    int x0 = (int)fx;
                    float tx = fx - x0;
                    tx = tx * tx * (3f - 2f * tx);
                    int x1 = (x0 + 1) % g;
                    x0 %= g;
                    float v00 = lattice[y0 * g + x0], v10 = lattice[y0 * g + x1], v01 = lattice[y1 * g + x0], v11 = lattice[y1 * g + x1];
                    float top = v00 + (v10 - v00) * tx, bottom = v01 + (v11 - v01) * tx;
                    mask[y * w + x] += amplitude * (top + (bottom - top) * ty);
                }
            }
        }
        // Cut the cloud field at the quantile that leaves roughly <paramref name="weight"/> of the picture blended,
        // with a soft edge so the patches do not look cut out.
        var sorted = (float[])mask.Clone();
        Array.Sort(sorted);
        int q = System.Math.Clamp((int)System.Math.Round((1f - weight) * (sorted.Length - 1)), 0, sorted.Length - 1);
        float cut = sorted[q];
        double mean = 0;
        for (int i = 0; i < sorted.Length; i++) mean += sorted[i];
        mean /= sorted.Length;
        double variance = 0;
        for (int i = 0; i < sorted.Length; i++) variance += (sorted[i] - mean) * (sorted[i] - mean);
        variance /= sorted.Length;
        float soft = System.MathF.Max(0.02f, (float)System.Math.Sqrt(variance) * 0.45f);
        var result = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c1 = a.Get(x * a.Width / w, y * a.Height / h);
            var c2 = b.Get(x * b.Width / w, y * b.Height / h);
            float t = System.Math.Clamp((mask[y * w + x] - (cut - soft)) / (2f * soft), 0f, 1f);
            float k = t * t * (3f - 2f * t);
            int o = (y * w + x) * 4;
            result.Pixels[o] = (byte)System.Math.Clamp((int)System.Math.Round(c1.R * (1 - k) + c2.R * k), 0, 255);
            result.Pixels[o + 1] = (byte)System.Math.Clamp((int)System.Math.Round(c1.G * (1 - k) + c2.G * k), 0, 255);
            result.Pixels[o + 2] = (byte)System.Math.Clamp((int)System.Math.Round(c1.B * (1 - k) + c2.B * k), 0, 255);
            result.Pixels[o + 3] = 255;
        }
        return result;
    }

    private static RgbaImage DecodePng(byte[] png)
    {
        using var image = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(png);
        var pixels = new byte[image.Width * image.Height * 4];
        image.CopyPixelDataTo(pixels);
        return new RgbaImage(image.Width, image.Height, pixels);
    }
}
