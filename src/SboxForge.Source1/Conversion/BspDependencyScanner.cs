using System.Text.RegularExpressions;
using SboxForge.Source1.Bsp;

namespace SboxForge.Source1.Conversion;

public sealed class BspDependencyReport
{
    public string SkyName { get; set; } = "";
    public List<string> Materials { get; set; } = new();
    public List<string> Models { get; set; } = new();
    public List<string> Sounds { get; set; } = new();
    public List<string> Sprites { get; set; } = new();
    public Dictionary<string, int> MaterialFaceCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int TotalDependencies => Materials.Count + Models.Count + Sounds.Count + Sprites.Count;
}

/// <summary>Collects every external asset a BSP references: materials, static/dynamic models, sprites, sounds and the skybox.</summary>
public static class BspDependencyScanner
{
    private static readonly Regex SoundLike = new(@"^[a-z0-9_\-/]+(/[a-z0-9_\-/]+)+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static BspDependencyReport Scan(BspFile bsp, bool includeEntities = true)
    {
        var report = new BspDependencyReport();
        var world = bsp.Entities.FirstOrDefault(e => e.ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase));
        report.SkyName = (world?.Get("skyname") ?? "").Trim().ToLowerInvariant();

        foreach (var td in bsp.TexDatas)
        {
            string name = (td.MaterialName ?? "").Trim();
            if (name.Length == 0) continue;
            report.MaterialFaceCounts.TryGetValue(name, out int c);
            report.MaterialFaceCounts[name] = c + 1;
            if (!report.Materials.Contains(name, StringComparer.OrdinalIgnoreCase)) report.Materials.Add(name);
        }
        // Materials only referenced by brush sides (not rendered faces) still matter in editable mode.
        foreach (var side in bsp.BrushSides)
        {
            if (side.TexInfo < 0 || side.TexInfo >= bsp.TexInfos.Count) continue;
            int tdi = bsp.TexInfos[side.TexInfo].TexDataIndex;
            if (tdi < 0 || tdi >= bsp.TexDatas.Count) continue;
            string name = bsp.TexDatas[tdi].MaterialName;
            if (string.IsNullOrEmpty(name)) continue;
            if (!report.Materials.Contains(name, StringComparer.OrdinalIgnoreCase)) report.Materials.Add(name);
        }
        report.MaterialFaceCounts.TryGetValue("__never__", out _);

        if (bsp.StaticProps != null)
        {
            foreach (string m in bsp.StaticProps.ModelNames)
            {
                if (!string.IsNullOrWhiteSpace(m) && !report.Models.Contains(m, StringComparer.OrdinalIgnoreCase)) report.Models.Add(m);
            }
        }
        if (!includeEntities) return report;
        foreach (var ent in bsp.Entities)
        {
            string cls = ent.ClassName.ToLowerInvariant();
            string? model = ent.Get("model");
            if (!string.IsNullOrWhiteSpace(model))
            {
                string norm = model.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
                if (norm.StartsWith("*") || norm.StartsWith("maps/")) { /* brush model / map reference */ }
                else if (norm.EndsWith(".mdl", StringComparison.Ordinal))
                {
                    if (!report.Models.Contains(norm, StringComparer.OrdinalIgnoreCase)) report.Models.Add(norm);
                }
                else if (norm.EndsWith(".spr", StringComparison.Ordinal) || cls is "env_sprite" or "env_sprite_oriented" or "env_glow")
                {
                    if (!report.Sprites.Contains(norm, StringComparer.OrdinalIgnoreCase)) report.Sprites.Add(norm);
                }
            }
            if (cls is "ambient_generic" or "env_soundscape" or "env_soundscape_proxy" or "env_soundscape_triggerable")
            {
                string? message = ent.Get("message");
                if (!string.IsNullOrWhiteSpace(message))
                {
                    string s = message.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
                    if (SoundLike.IsMatch(s))
                    {
                        if (!s.StartsWith("sound/", StringComparison.Ordinal)) s = "sound/" + s;
                        if (!s.EndsWith(".wav", StringComparison.Ordinal) && !s.EndsWith(".mp3", StringComparison.Ordinal) && !s.EndsWith(".ogg", StringComparison.Ordinal)) s += ".wav";
                        if (!report.Sounds.Contains(s, StringComparer.OrdinalIgnoreCase)) report.Sounds.Add(s);
                    }
                }
            }
        }
        return report;
    }
}
