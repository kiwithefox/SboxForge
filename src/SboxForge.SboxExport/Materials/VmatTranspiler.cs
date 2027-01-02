using System.Globalization;
using System.Text;
using SboxForge.Source1.Vmt;

namespace SboxForge.SboxExport.Materials;

public sealed class VmatTranspileOptions
{
    /// <summary>Pre-blended color texture path for WorldVertexTransition materials.</summary>
    public string? BlendColorPath { get; set; }
}

public sealed class VmatTranspileResult
{
    public string Shader { get; set; } = "";
    public bool IsSky { get; set; }
    public bool IsWater { get; set; }
    public bool IsUnlit { get; set; }
    public bool Translucent { get; set; }
    public bool AlphaTest { get; set; }
    public bool TwoSided { get; set; }
    public bool SelfIllum { get; set; }
    public string Text { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// Translates a Source 1 VMT into an s&amp;box .vmat. Only variables and features that the target shaders really
/// declare are written (complex.shader, standard.shader_c for unlit surfaces, sky.shader for skies); unknown keys
/// make the s&amp;box material compiler reject the material.
/// </summary>
public static class VmatTranspiler
{
    public const string ComplexShader = "shaders/complex.shader";
    public const string StandardShader = "shaders/standard.shader_c";
    public const string SkyShader = "shaders/sky.shader";

    public static string F(float value) => value.ToString("0.000000", CultureInfo.InvariantCulture);

    /// <summary>Surface traits that drive both the VMAT output and the auto-polish normal-map decision.</summary>
    public readonly record struct SurfaceTraits(bool IsWater, bool IsRefract, bool IsUnlit, bool Translucent, bool AlphaTest, bool TwoSided, bool SelfIllum, bool IsDecal);

    public static SurfaceTraits DescribeSurface(VmtMaterial vmt, string materialId)
    {
        string shader = (vmt.ShaderName ?? "").Trim().ToLowerInvariant();
        string keywords = vmt.Get("%keywords", "") + " " + vmt.Get("keywords", "");
        bool isWater = shader == "water";
        bool isRefract = shader == "refract";
        bool isUnlit = shader.StartsWith("unlitgeneric", StringComparison.Ordinal) || shader.StartsWith("unlittwotexture", StringComparison.Ordinal)
                       || keywords.Contains("unlit", StringComparison.OrdinalIgnoreCase);
        bool translucent = isWater || vmt.GetBool("$translucent") || shader == "decalmodulate";
        bool alphaTest = !translucent && (vmt.GetBool("$alphatest") || vmt.Get("$alphatestreference") != null || keywords.Contains("alphatest", StringComparison.OrdinalIgnoreCase));
        bool twoSided = isWater || vmt.GetBool("$nocull") || keywords.Contains("nocull", StringComparison.OrdinalIgnoreCase) || materialId.Contains("glass", StringComparison.OrdinalIgnoreCase);
        bool selfIllum = vmt.GetBool("$selfillum") || vmt.Get("$selfillummask") != null || keywords.Contains("selfillum", StringComparison.OrdinalIgnoreCase)
                         || shader is "vertexlitgeneric" && vmt.Get("%compileflags", "").Contains("selfillum", StringComparison.OrdinalIgnoreCase);
        bool isDecal = vmt.GetBool("$decal") || shader.Contains("decal", StringComparison.Ordinal) || keywords.Contains("decal", StringComparison.OrdinalIgnoreCase);
        return new SurfaceTraits(isWater, isRefract, isUnlit, translucent, alphaTest, twoSided, selfIllum, isDecal);
    }

    /// <summary>
    /// Auto polish derives a normal map only for solid, opaque, single-sided surfaces. Water, refract, unlit, glass and
    /// other two-sided, translucent, cut-out, foliage and decal materials keep their colour picture only, because
    /// relief on them makes the picture look wrong.
    /// </summary>
    public static bool WantsDerivedNormal(VmtMaterial vmt, string materialId)
    {
        var t = DescribeSurface(vmt, materialId);
        string shader = (vmt.ShaderName ?? "").Trim().ToLowerInvariant();
        string keywords = vmt.Get("%keywords", "") + " " + vmt.Get("keywords", "");
        bool foliage = shader.Contains("foliage", StringComparison.Ordinal) || keywords.Contains("foliage", StringComparison.OrdinalIgnoreCase);
        return !t.IsWater && !t.IsRefract && !t.IsUnlit && !t.Translucent && !t.AlphaTest && !t.TwoSided && !t.IsDecal && !foliage;
    }

    public static VmatTranspileResult Transpile(VmtMaterial vmt, string materialId, Func<string, string, string?> texturePath, VmatTranspileOptions? options = null)
    {
        options ??= new VmatTranspileOptions();
        string shader = (vmt.ShaderName ?? "").Trim().ToLowerInvariant();
        var result = new VmatTranspileResult { Shader = shader };

        if (shader == "sky")
        {
            string? skyTexture = texturePath("$basetexture", "sky") ?? texturePath("$hdrbasetexture", "sky");
            if (!string.IsNullOrEmpty(skyTexture))
            {
                result.IsSky = true;
                result.Text = BuildSkyVmat(skyTexture, materialId, vmt);
                return result;
            }
            result.Warnings.Add("Sky VMT has no resolvable skybox textures; falling back to the complex shader.");
        }

        var surface = DescribeSurface(vmt, materialId);
        bool isWater = surface.IsWater;
        bool isUnlit = surface.IsUnlit;
        bool translucent = surface.Translucent;
        bool alphaTest = surface.AlphaTest;
        bool twoSided = surface.TwoSided;
        bool selfIllum = surface.SelfIllum;

        string? colorPath = options.BlendColorPath ?? texturePath("$basetexture", "color") ?? texturePath("$hdrbasetexture", "color") ?? texturePath("$hdrcompressedtexture", "color");
        string? normalPath = texturePath("$bumpmap", "normal") ?? texturePath("$normalmap", "normal");
        string? roughnessPath = texturePath("$envmapmask", "roughness");
        if (roughnessPath == null && vmt.GetBool("$normalmapalphaenvmapmask")) roughnessPath = texturePath("$bumpmap", "roughness");
        // s&box reads opacity from the TextureTranslucency texture's alpha channel, never from TextureColor's alpha.
        // Cut-out and translucent materials therefore need TextureTranslucency: the translucent map when the converter
        // wrote one, else the colour texture itself (its alpha channel is the Source opacity).
        string? translucencyPath = translucent
            ? (texturePath("$basetexture", "translucency") ?? colorPath)
            : (alphaTest ? colorPath : null);
        string? emissionPath = selfIllum ? (texturePath("$selfillummask", "emission") ?? texturePath("$basetexture", "emission")) : null;
        string? metalnessPath = texturePath("$metalness", "metalness");

        var tint = vmt.GetColor("$color", (1f, 1f, 1f, 1f));
        if (tint.R == 1f && tint.G == 1f && tint.B == 1f && vmt.Get("$color") == null)
            tint = vmt.GetColor("$color2", tint);
        if (isWater)
        {
            var wc = vmt.GetColor("$color2", vmt.GetColor("$color", (1f, 1f, 1f, 1f)));
            tint = wc;
        }

        result.IsWater = isWater;
        result.IsUnlit = isUnlit;
        result.Translucent = translucent;
        result.AlphaTest = alphaTest;
        result.TwoSided = twoSided;
        result.SelfIllum = selfIllum;
        float alpha = System.Math.Clamp(vmt.GetFloat("$alpha", 1f), 0f, 1f);

        if (isUnlit)
        {
            result.Shader = "unlit";
            result.Text = BuildUnlitVmat(materialId, colorPath, tint, translucent, alphaTest, twoSided, translucencyPath, AlphaTestReference(vmt));
            return result;
        }

        // The complex shader has no unlit switch, so unlit materials take the standard shader path above.
        result.Text = BuildComplexVmat(vmt, materialId, colorPath, normalPath, roughnessPath, metalnessPath, translucencyPath, emissionPath, tint,
            translucent, alphaTest, twoSided, selfIllum, false, alpha);
        return result;
    }

    /// <summary>Explicit Source $alphatestreference mapped to the s&box cut-out threshold, or null when the VMT has none.</summary>
    private static float? AlphaTestReference(VmtMaterial? vmt)
    {
        if (vmt?.Get("$alphatestreference") == null) return null;
        return System.Math.Clamp(vmt.GetFloat("$alphatestreference", 0.5f), 0.01f, 0.99f);
    }

    public static string BuildComplexVmat(VmtMaterial? vmt, string materialId, string? colorPath, string? normalPath, string? roughnessPath,
        string? metalnessPath, string? translucencyPath, string? emissionPath, (float R, float G, float B, float A) tint,
        bool translucent, bool alphaTest, bool twoSided, bool selfIllum, bool unlit, float alpha = 1f)
    {
        if (unlit) return BuildUnlitVmat(materialId, colorPath, tint, translucent, alphaTest, twoSided, translucencyPath, AlphaTestReference(vmt));
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge from materials/{materialId}.vmt" + (vmt != null ? $" ({vmt.ShaderName})" : ""));
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine($"\tshader \"{ComplexShader}\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        if (!string.IsNullOrEmpty(colorPath)) sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        if (!string.IsNullOrEmpty(normalPath))
        {
            sb.AppendLine($"\tTextureNormal \"{normalPath}\"");
            sb.AppendLine("\tg_flNormalMapScaleFactor \"1.000\"");
        }
        if (!string.IsNullOrEmpty(roughnessPath)) sb.AppendLine($"\tTextureRoughness \"{roughnessPath}\"");
        sb.AppendLine("\tg_flRoughnessScaleFactor \"1.000\"");
        if (!string.IsNullOrEmpty(metalnessPath))
        {
            sb.AppendLine("\t//---- Metalness ----");
            sb.AppendLine("\tF_METALNESS_TEXTURE 1");
            sb.AppendLine($"\tTextureMetalness \"{metalnessPath}\"");
        }
        else
        {
            sb.AppendLine("\tg_flMetalness \"0.000\"");
        }
        if (selfIllum)
        {
            sb.AppendLine("\t//---- Self Illum ----");
            sb.AppendLine("\tF_SELF_ILLUM 1");
            if (!string.IsNullOrEmpty(emissionPath)) sb.AppendLine($"\tTextureSelfIllumMask \"{emissionPath}\"");
            sb.AppendLine("\tg_flSelfIllumScale \"1.000\"");
        }
        if (translucent)
        {
            sb.AppendLine("\t//---- Translucent ----");
            sb.AppendLine("\tF_TRANSLUCENT 1");
            if (!string.IsNullOrEmpty(translucencyPath)) sb.AppendLine($"\tTextureTranslucency \"{translucencyPath}\"");
            sb.AppendLine($"\tg_flOpacityScale \"{F(System.Math.Clamp(alpha, 0f, 1f))}\"");
        }
        if (alphaTest || twoSided)
        {
            sb.AppendLine("\t//---- Rendering ----");
            if (alphaTest)
            {
                sb.AppendLine("\tF_ALPHA_TEST 1");
                if (!string.IsNullOrEmpty(translucencyPath)) sb.AppendLine($"\tTextureTranslucency \"{translucencyPath}\"");
                float? sourceRef = AlphaTestReference(vmt);
                if (sourceRef.HasValue) sb.AppendLine($"\tg_flAlphaTestReference \"{F(sourceRef.Value)}\"");
            }
            if (twoSided) sb.AppendLine("\tF_RENDER_BACKFACES 1");
        }
        sb.AppendLine();
        sb.AppendLine("\t//---- Fog ----");
        sb.AppendLine("\tg_bFogEnabled \"1\"");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>Unlit materials use the standard shader with F_UNLIT (complex.shader has no unlit feature).</summary>
    public static string BuildUnlitVmat(string materialId, string? colorPath, (float R, float G, float B, float A) tint, bool translucent, bool alphaTest, bool twoSided, string? translucencyPath = null, float? alphaTestReference = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge from {materialId} (UnlitGeneric)");
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine($"\tshader \"{StandardShader}\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tF_UNLIT 1");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        if (!string.IsNullOrEmpty(colorPath)) sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        if (!string.IsNullOrEmpty(translucencyPath)) sb.AppendLine($"\tTextureTranslucency \"{translucencyPath}\"");
        sb.AppendLine("\tTextureRoughness \"[1.000000 1.000000 1.000000 0.000000]\"");
        sb.AppendLine("\tTextureNormal \"[0.501961 0.501961 1.000000 0.000000]\"");
        if (translucent) sb.AppendLine("\tF_TRANSLUCENT 1");
        if (alphaTest && !translucent)
        {
            sb.AppendLine("\tF_ALPHA_TEST 1");
            if (alphaTestReference.HasValue) sb.AppendLine($"\tg_flAlphaTestReference \"{F(alphaTestReference.Value)}\"");
        }
        if (twoSided) sb.AppendLine("\tF_RENDER_BACKFACES 1");
        sb.AppendLine();
        sb.AppendLine("\t//---- Fog ----");
        sb.AppendLine("\tg_bFogEnabled \"1\"");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Sky material. SkyTexture is a 2:1 equirectangular PNG, so F_TEXTURE_FORMAT2 is 1 (8-bit RGB) rather than the
    /// BC6H value used for .exr cubemaps.
    /// </summary>
    public static string BuildSkyVmat(string skyTexturePath, string materialId, VmtMaterial? vmt = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge sky material from materials/{materialId}.vmt");
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine($"\tshader \"{SkyShader}\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Format ----");
        sb.AppendLine("\tF_TEXTURE_FORMAT2 1 // 8-bit RGB (PNG equirectangular sky)");
        sb.AppendLine();
        sb.AppendLine("\t//---- Texture ----");
        sb.AppendLine($"\tSkyTexture \"{skyTexturePath}\"");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>VMAT for a flat colour repair material (sboxforge/flat_&lt;rrggbb&gt;): one solid colour texture, lit, opaque.</summary>
    public static string BuildFlatVmat(string materialId, string colorPath, (float R, float G, float B, float A) tint)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge flat colour material: {materialId}");
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine($"\tshader \"{ComplexShader}\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        sb.AppendLine("\tg_flRoughnessScaleFactor \"1.000\"");
        sb.AppendLine("\tg_flMetalness \"0.000\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Fog ----");
        sb.AppendLine("\tg_bFogEnabled \"1\"");
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>VMAT for procedurally generated tool textures (nodraw, clips, triggers, skybox helper).</summary>
    public static string BuildToolVmat(string toolName, string colorPath, (float R, float G, float B, float A) tint, bool translucent = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge tool material: {toolName}");
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine($"\tshader \"{StandardShader}\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tF_UNLIT 1");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        sb.AppendLine("\tTextureRoughness \"[1.000000 1.000000 1.000000 0.000000]\"");
        sb.AppendLine("\tTextureNormal \"[0.501961 0.501961 1.000000 0.000000]\"");
        if (translucent) sb.AppendLine("\tF_TRANSLUCENT 1");
        sb.AppendLine("\tF_RENDER_BACKFACES 1");
        sb.AppendLine();
        sb.AppendLine("\t//---- Fog ----");
        sb.AppendLine("\tg_bFogEnabled \"1\"");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
