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

/// <summary>Translates a Source 1 VMT into an s&amp;box .vmat using the complex/sky shader conventions.</summary>
public static class VmatTranspiler
{
    public static string F(float value) => value.ToString("0.000000", CultureInfo.InvariantCulture);

    public static VmatTranspileResult Transpile(VmtMaterial vmt, string materialId, Func<string, string, string?> texturePath, VmatTranspileOptions? options = null)
    {
        options ??= new VmatTranspileOptions();
        string shader = (vmt.ShaderName ?? "").Trim().ToLowerInvariant();
        var result = new VmatTranspileResult { Shader = shader };

        if (shader == "sky" || materialId.StartsWith("skybox/", StringComparison.OrdinalIgnoreCase) && shader == "sky")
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

        bool isWater = shader == "water";
        bool isUnlit = shader.StartsWith("unlitgeneric", StringComparison.Ordinal) || shader.StartsWith("unlittwotexture", StringComparison.Ordinal);
        string keywords = vmt.Get("%keywords", "") + " " + vmt.Get("keywords", "");
        if (keywords.Contains("unlit", StringComparison.OrdinalIgnoreCase)) isUnlit = true;
        bool translucent = isWater || vmt.GetBool("$translucent") || shader == "decalmodulate";
        bool alphaTest = !translucent && (vmt.GetBool("$alphatest") || vmt.Get("$alphatestreference") != null || keywords.Contains("alphatest", StringComparison.OrdinalIgnoreCase));
        bool twoSided = isWater || vmt.GetBool("$nocull") || keywords.Contains("nocull", StringComparison.OrdinalIgnoreCase) || materialId.Contains("glass", StringComparison.OrdinalIgnoreCase);
        bool selfIllum = vmt.GetBool("$selfillum") || vmt.Get("$selfillummask") != null || keywords.Contains("selfillum", StringComparison.OrdinalIgnoreCase)
                         || shader is "vertexlitgeneric" && vmt.Get("%compileflags", "").Contains("selfillum", StringComparison.OrdinalIgnoreCase);

        string? colorPath = options.BlendColorPath ?? texturePath("$basetexture", "color") ?? texturePath("$hdrbasetexture", "color") ?? texturePath("$hdrcompressedtexture", "color");
        string? normalPath = texturePath("$bumpmap", "normal") ?? texturePath("$normalmap", "normal");
        string? roughnessPath = texturePath("$envmapmask", "roughness");
        if (roughnessPath == null && vmt.GetBool("$normalmapalphaenvmapmask")) roughnessPath = texturePath("$bumpmap", "roughness");
        string? translucencyPath = translucent ? texturePath("$basetexture", "translucency") : null;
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
        result.Text = BuildComplexVmat(vmt, materialId, colorPath, normalPath, roughnessPath, metalnessPath, translucencyPath, emissionPath, tint,
            translucent, alphaTest, twoSided, selfIllum, isUnlit, vmt.GetFloat("$alpha", 1f));
        return result;
    }

    public static string BuildComplexVmat(VmtMaterial? vmt, string materialId, string? colorPath, string? normalPath, string? roughnessPath,
        string? metalnessPath, string? translucencyPath, string? emissionPath, (float R, float G, float B, float A) tint,
        bool translucent, bool alphaTest, bool twoSided, bool selfIllum, bool unlit, float alpha = 1f)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge from materials/{materialId}.vmt" + (vmt != null ? $" ({vmt.ShaderName})" : ""));
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine("\tshader \"shaders/complex.shader\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        if (!string.IsNullOrEmpty(colorPath)) sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        if (!string.IsNullOrEmpty(normalPath)) sb.AppendLine($"\tTextureNormal \"{normalPath}\"");
        if (!string.IsNullOrEmpty(roughnessPath)) sb.AppendLine($"\tTextureRoughness \"{roughnessPath}\"");
        if (!string.IsNullOrEmpty(metalnessPath)) sb.AppendLine($"\tTextureMetalness \"{metalnessPath}\"");
        if (!string.IsNullOrEmpty(translucencyPath)) sb.AppendLine($"\tTextureTranslucency \"{translucencyPath}\"");
        if (!string.IsNullOrEmpty(emissionPath)) sb.AppendLine($"\tTextureSelfIllumMask \"{emissionPath}\"");
        sb.AppendLine("\tg_flRoughnessScale \"1.000\"");
        sb.AppendLine("\tg_flMetalnessScale \"1.000\"");
        sb.AppendLine("\tg_flSelfIllumScale \"1.000\"");
        sb.AppendLine($"\tg_flOpacity \"{F(System.Math.Clamp(alpha, 0f, 1f))}\"");
        sb.AppendLine($"\tF_TRANSLUCENT {(translucent ? 1 : 0)}");
        sb.AppendLine($"\tF_ALPHA_TEST {(alphaTest ? 1 : 0)}");
        sb.AppendLine($"\tF_RENDER_BACKFACES {(twoSided ? 1 : 0)}");
        sb.AppendLine($"\tF_SELF_ILLUM {(selfIllum ? 1 : 0)}");
        sb.AppendLine($"\tF_METALNESS_TEXTURE {(!string.IsNullOrEmpty(metalnessPath) ? 1 : 0)}");
        sb.AppendLine($"\tF_UNLIT {(unlit ? 1 : 0)}");
        sb.AppendLine("\tF_TEXTURE_FORMAT2 0");
        sb.AppendLine();
        sb.AppendLine("\t//---- Fog ----");
        sb.AppendLine("\tF_ADDITIVE_BLEND 0");
        sb.AppendLine("\tg_flFogStrength \"1.000\"");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string BuildSkyVmat(string skyTexturePath, string materialId, VmtMaterial? vmt = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Generated by SboxForge sky material from materials/{materialId}.vmt");
        sb.AppendLine("Layer0");
        sb.AppendLine("{");
        sb.AppendLine("\tshader \"shaders/sky.shader\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tg_vColorTint \"[1.000000 1.000000 1.000000 0.000000]\"");
        sb.AppendLine("\tF_TEXTURE_FORMAT2 1");
        sb.AppendLine($"\tSkyTexture \"{skyTexturePath}\"");
        sb.AppendLine("\tg_flBrightnessExposureBias \"0.000\"");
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
        sb.AppendLine("\tshader \"shaders/complex.shader\"");
        sb.AppendLine();
        sb.AppendLine("\t//---- Color ----");
        sb.AppendLine("\tg_flModelTintAmount \"1.000\"");
        sb.AppendLine($"\tg_vColorTint \"[{F(tint.R)} {F(tint.G)} {F(tint.B)} 0.000000]\"");
        sb.AppendLine($"\tTextureColor \"{colorPath}\"");
        sb.AppendLine("\tg_flOpacity \"1.000\"");
        sb.AppendLine($"\tF_TRANSLUCENT {(translucent ? 1 : 0)}");
        sb.AppendLine("\tF_ALPHA_TEST 0");
        sb.AppendLine("\tF_RENDER_BACKFACES 1");
        sb.AppendLine("\tF_SELF_ILLUM 0");
        sb.AppendLine("\tF_METALNESS_TEXTURE 0");
        sb.AppendLine("\tF_UNLIT 1");
        sb.AppendLine("\tF_TEXTURE_FORMAT2 0");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
