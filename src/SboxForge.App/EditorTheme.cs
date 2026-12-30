using System.Numerics;
using System.Text.Json;
using Hexa.NET.ImGui;

namespace SboxForge.App;

/// <summary>One editor theme: ImGui colours, viewport background, selection colour and corner rounding.</summary>
public sealed class EditorTheme
{
    public required string Name { get; init; }
    public bool IsLight { get; init; }
    public float Rounding { get; init; }
    public Vector4 Text { get; init; }
    public Vector4 TextDisabled { get; init; }
    public Vector4 Accent { get; init; }
    public Vector4 AccentHovered { get; init; }
    public Vector4 AccentActive { get; init; }
    public Vector4 OnAccent { get; init; }
    public Vector4 Success { get; init; }
    public Vector4 Warning { get; init; }
    public Vector4 Error { get; init; }
    public Vector4 Info { get; init; }
    public Vector4 Border { get; init; }
    public Vector3 ViewTop { get; init; }
    public Vector3 ViewBottom { get; init; }
    public Vector4 Selection { get; init; }

    /// <summary>Colour per ImGuiCol; entries with a negative alpha keep the ImGui default.</summary>
    internal Vector4[] Colors { get; init; } = Array.Empty<Vector4>();

    /// <summary>Applies this theme's colours and style metrics to the current ImGui style.</summary>
    public void Apply()
    {
        var style = ImGui.GetStyle();
        float r = Rounding;
        style.WindowRounding = r + 1f;
        style.ChildRounding = r;
        style.FrameRounding = r;
        style.GrabRounding = r;
        style.TabRounding = r;
        style.ScrollbarRounding = MathF.Min(8f, r + 2f);
        style.PopupRounding = r + 1f;
        style.WindowBorderSize = 1f;
        style.FrameBorderSize = 0f;
        style.ItemSpacing = new Vector2(8f, 5f);
        style.FramePadding = new Vector2(7f, 4f);
        style.WindowPadding = new Vector2(10f, 8f);
        style.IndentSpacing = 16f;
        style.WindowMenuButtonPosition = ImGuiDir.None;
        style.TabBarBorderSize = 1f;
        style.SeparatorTextBorderSize = 1f;
        style.SeparatorTextPadding = new Vector2(18f, 4f);
        if (OperatingSystem.IsWindows()) style.DockingSeparatorSize = 3f;
        int count = Math.Min(Colors.Length, (int)ImGuiCol.Count);
        for (int i = 0; i < count; i++)
        {
            if (Colors[i].W >= 0f) style.Colors[i] = Colors[i];
        }
    }
}

/// <summary>The built-in themes and the currently active one.</summary>
public static class EditorThemes
{
    public static IReadOnlyList<EditorTheme> All { get; } = new[]
    {
        Create("Forge Dark", light: false, rounding: 4f,
            bg: 0x121419, bg2: 0x16181F, surface: 0x20242E, text: 0xE6EBF5, accent: 0xF2A83E, accent2: 0x6B9EF2,
            viewTop: new Vector3(0.16f, 0.19f, 0.26f), viewBottom: new Vector3(0.05f, 0.06f, 0.09f)),
        Create("Kiwi Green", light: false, rounding: 4f,
            bg: 0x0E1710, bg2: 0x132117, surface: 0x1D3123, text: 0xE4F2E4, accent: 0x8BE05A, accent2: 0x52C7C0,
            viewTop: new Vector3(0.13f, 0.22f, 0.16f), viewBottom: new Vector3(0.04f, 0.08f, 0.055f)),
        Create("Midnight Purple", light: false, rounding: 9f,
            bg: 0x140E22, bg2: 0x1C1432, surface: 0x2B204B, text: 0xEFE6FF, accent: 0xFF5FD2, accent2: 0x49D6FF,
            viewTop: new Vector3(0.24f, 0.15f, 0.38f), viewBottom: new Vector3(0.07f, 0.04f, 0.13f)),
        Create("Ocean Blue", light: false, rounding: 5f,
            bg: 0x0B1620, bg2: 0x0F1E2C, surface: 0x17304A, text: 0xE2F0FA, accent: 0x3BB7E8, accent2: 0x7FE0C3,
            viewTop: new Vector3(0.10f, 0.25f, 0.38f), viewBottom: new Vector3(0.03f, 0.07f, 0.11f)),
        Create("Ember Red", light: false, rounding: 3f,
            bg: 0x1A1010, bg2: 0x231515, surface: 0x35211F, text: 0xF7E8E2, accent: 0xF0603C, accent2: 0xF7B84B,
            viewTop: new Vector3(0.30f, 0.16f, 0.13f), viewBottom: new Vector3(0.09f, 0.05f, 0.045f)),
        Create("Daylight", light: true, rounding: 6f,
            bg: 0xF2F4F8, bg2: 0xFFFFFF, surface: 0xE3E8F0, text: 0x1B2230, accent: 0xD97706, accent2: 0x2563EB,
            viewTop: new Vector3(0.62f, 0.72f, 0.86f), viewBottom: new Vector3(0.86f, 0.90f, 0.95f)),
        Create("High Contrast", light: false, rounding: 0f,
            bg: 0x000000, bg2: 0x0A0A0A, surface: 0x1C1C1C, text: 0xFFFFFF, accent: 0xFFD400, accent2: 0x00E5FF,
            viewTop: new Vector3(0.02f, 0.02f, 0.05f), viewBottom: new Vector3(0.0f, 0.0f, 0.0f)),
    };

    public static EditorTheme Default => All[0];

    /// <summary>The theme that is currently applied. Used by UI helpers outside the main window class, such as the file dialog.</summary>
    public static EditorTheme Current { get; internal set; } = Default;

    public static EditorTheme Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Default;
        foreach (var theme in All)
            if (string.Equals(theme.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) return theme;
        return Default;
    }

    private static Vector4 Rgb(uint hex, float a = 1f)
        => new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, a);

    private static Vector4 WithA(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    private static Vector4 Mix(Vector4 a, Vector4 b, float t)
        => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t, 1f);

    private static Vector4 Shift(Vector4 c, float d)
        => new(Math.Clamp(c.X + d, 0f, 1f), Math.Clamp(c.Y + d, 0f, 1f), Math.Clamp(c.Z + d, 0f, 1f), 1f);

    private static EditorTheme Create(string name, bool light, float rounding,
        uint bg, uint bg2, uint surface, uint text, uint accent, uint accent2, Vector3 viewTop, Vector3 viewBottom)
    {
        Vector4 vBg = Rgb(bg), vBg2 = Rgb(bg2), vSurface = Rgb(surface), vText = Rgb(text), vAccent = Rgb(accent), vAccent2 = Rgb(accent2);
        // On a light theme, hover and pressed shades go darker; on a dark theme they go lighter.
        float dir = light ? -1f : 1f;
        Vector4 Hover(Vector4 c, float amount) => Shift(c, dir * amount);
        Vector4 accentHovered = Shift(vAccent, dir * 0.08f);
        Vector4 accentActive = Shift(vAccent, -dir * 0.10f);
        float luminance = 0.2126f * vAccent.X + 0.7152f * vAccent.Y + 0.0722f * vAccent.Z;
        Vector4 onAccent = luminance > 0.45f ? new Vector4(0.06f, 0.07f, 0.09f, 1f) : new Vector4(1f, 1f, 1f, 1f);
        Vector4 textDisabled = Mix(vBg, vText, 0.42f);
        Vector4 borderColor = WithA(Mix(vBg, vText, 0.20f), 0.85f);

        int count = (int)ImGuiCol.Count;
        var colors = new Vector4[count];
        for (int i = 0; i < count; i++) colors[i] = new Vector4(0f, 0f, 0f, -1f);
        void Set(ImGuiCol col, Vector4 v) => colors[(int)col] = v;

        Set(ImGuiCol.Text, vText);
        Set(ImGuiCol.TextDisabled, textDisabled);
        Set(ImGuiCol.WindowBg, vBg);
        Set(ImGuiCol.ChildBg, vBg2);
        Set(ImGuiCol.PopupBg, WithA(vBg2, 0.98f));
        Set(ImGuiCol.Border, borderColor);
        Set(ImGuiCol.FrameBg, vSurface);
        Set(ImGuiCol.FrameBgHovered, Hover(vSurface, 0.05f));
        Set(ImGuiCol.FrameBgActive, Hover(vSurface, 0.09f));
        Set(ImGuiCol.TitleBg, Mix(vBg, vSurface, 0.35f));
        Set(ImGuiCol.TitleBgActive, Mix(vBg, vAccent, 0.18f));
        Set(ImGuiCol.TitleBgCollapsed, WithA(Mix(vBg, vSurface, 0.35f), 0.9f));
        Set(ImGuiCol.MenuBarBg, Mix(vBg, vSurface, 0.55f));
        Set(ImGuiCol.ScrollbarBg, Mix(vBg, vSurface, 0.25f));
        Set(ImGuiCol.ScrollbarGrab, Hover(vSurface, 0.10f));
        Set(ImGuiCol.ScrollbarGrabHovered, Hover(vSurface, 0.18f));
        Set(ImGuiCol.ScrollbarGrabActive, Hover(vSurface, 0.26f));
        Set(ImGuiCol.CheckMark, vAccent);
        Set(ImGuiCol.SliderGrab, vAccent);
        Set(ImGuiCol.SliderGrabActive, vAccent2);
        Set(ImGuiCol.Button, vSurface);
        Set(ImGuiCol.ButtonHovered, Hover(vSurface, 0.06f));
        Set(ImGuiCol.ButtonActive, vAccent);
        Set(ImGuiCol.Header, Mix(vBg2, vAccent, 0.28f));
        Set(ImGuiCol.HeaderHovered, Mix(vBg2, vAccent, 0.42f));
        Set(ImGuiCol.HeaderActive, Mix(vBg2, vAccent, 0.56f));
        Set(ImGuiCol.Separator, WithA(Mix(vBg, vText, 0.20f), 0.70f));
        Set(ImGuiCol.Tab, Mix(vBg, vSurface, 0.45f));
        Set(ImGuiCol.TabHovered, Mix(vSurface, vAccent, 0.30f));
        Set(ImGuiCol.TabSelected, Mix(vBg2, vAccent, 0.22f));
        Set(ImGuiCol.TabDimmed, Mix(vBg, vSurface, 0.20f));
        Set(ImGuiCol.TabDimmedSelected, Mix(vSurface, vAccent, 0.12f));
        Set(ImGuiCol.DockingPreview, WithA(vAccent, 0.50f));
        Set(ImGuiCol.DockingEmptyBg, Mix(vBg, Rgb(0x000000), light ? 0.15f : 0.30f));
        Set(ImGuiCol.TableHeaderBg, Mix(vBg2, vSurface, 0.60f));
        Set(ImGuiCol.ResizeGrip, WithA(Mix(vSurface, vText, 0.25f), 0.40f));
        Set(ImGuiCol.ResizeGripHovered, WithA(vAccent, 0.70f));
        Set(ImGuiCol.TextSelectedBg, WithA(vAccent, light ? 0.28f : 0.38f));
        Set(ImGuiCol.PlotHistogram, vAccent);
        Set(ImGuiCol.PlotLines, vAccent2);
        Set(ImGuiCol.TabSelectedOverline, vAccent);
        Set(ImGuiCol.TabDimmedSelectedOverline, WithA(vAccent, 0.60f));
        Set(ImGuiCol.TextLink, vAccent2);
        Set(ImGuiCol.NavCursor, WithA(vAccent, 0.35f));

        return new EditorTheme
        {
            Name = name, IsLight = light, Rounding = rounding,
            Text = vText, TextDisabled = WithA(textDisabled, 1f),
            Accent = vAccent, AccentHovered = accentHovered, AccentActive = accentActive, OnAccent = onAccent,
            Success = light ? Rgb(0x177A3A) : Rgb(0x73E08C),
            Warning = light ? Rgb(0xA85B00) : Rgb(0xFFC25C),
            Error = light ? Rgb(0xB3261E) : Rgb(0xFF8080),
            Info = light ? Rgb(0x2A3446) : Rgb(0xD1DBEE),
            Border = borderColor,
            ViewTop = viewTop, ViewBottom = viewBottom, Selection = vAccent,
            Colors = colors,
        };
    }
}

/// <summary>User preferences that survive restarts (stored in %APPDATA%\SboxForge\settings.json).</summary>
public sealed class EditorPreferences
{
    public string Theme { get; set; } = EditorThemes.Default.Name;

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SboxForge", "settings.json");

    public static EditorPreferences Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<EditorPreferences>(File.ReadAllText(FilePath)) ?? new EditorPreferences();
        }
        catch { /* a broken or missing settings file falls back to the defaults */ }
        return new EditorPreferences();
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* preferences are optional; never fail a UI action because of them */ }
    }
}
