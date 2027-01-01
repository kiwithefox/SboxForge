using System.Text.Json;
using SboxForge.Core.Document;
using SboxForge.SboxExport;

namespace SboxForge.App;

/// <summary>
/// Remembered export options: one preset per project (keyed by the project path, or "untitled:&lt;map&gt;" for a map
/// that was never saved) plus the last used values. Stored in %APPDATA%\SboxForge\export.json. Saving never fails a
/// UI action: a broken or missing file falls back to defaults.
/// </summary>
public sealed class ExportSettingsStore
{
    public sealed class ExportPreset
    {
        public string OutputDirectory { get; set; } = "";
        public string AddonIdent { get; set; } = "";
        public bool CreateAddonSubfolder { get; set; } = true;
        public bool FlipNormalMapY { get; set; } = true;
        public bool WriteVmap { get; set; } = true;
        public bool WriteScene { get; set; } = true;
        public bool WriteSbproj { get; set; } = true;
        public bool CopyEntityMappings { get; set; } = true;
        public bool RunResourceCompiler { get; set; }
        public string ResourceCompilerPath { get; set; } = "";
        public int SkyWidth { get; set; } = 1024;
        public int SkyHeight { get; set; } = 512;
        public int MaxTextureSize { get; set; }
        public bool AutoPolish { get; set; } = true;

        public static ExportPreset FromOptions(ExportOptions o) => new()
        {
            OutputDirectory = o.OutputDirectory ?? "",
            AddonIdent = o.AddonIdent ?? "",
            CreateAddonSubfolder = o.CreateAddonSubfolder,
            FlipNormalMapY = o.FlipNormalMapY,
            WriteVmap = o.WriteVmap,
            WriteScene = o.WriteScene,
            WriteSbproj = o.WriteSbproj,
            CopyEntityMappings = o.CopyEntityMappings,
            RunResourceCompiler = o.RunResourceCompiler,
            ResourceCompilerPath = o.ResourceCompilerPath ?? "",
            SkyWidth = o.SkyWidth,
            SkyHeight = o.SkyHeight,
            MaxTextureSize = o.MaxTextureSize,
            AutoPolish = o.AutoPolish,
        };

        /// <summary>Copies the preset into live export options. The addon ident is optional (new maps keep their own name).</summary>
        public void ApplyTo(ExportOptions o, bool applyIdent = true)
        {
            o.OutputDirectory = OutputDirectory ?? "";
            if (applyIdent && !string.IsNullOrWhiteSpace(AddonIdent)) o.AddonIdent = AddonIdent;
            o.CreateAddonSubfolder = CreateAddonSubfolder;
            o.FlipNormalMapY = FlipNormalMapY;
            o.WriteVmap = WriteVmap;
            o.WriteScene = WriteScene;
            o.WriteSbproj = WriteSbproj;
            o.CopyEntityMappings = CopyEntityMappings;
            o.RunResourceCompiler = RunResourceCompiler;
            o.ResourceCompilerPath = ResourceCompilerPath ?? "";
            o.SkyWidth = SkyWidth > 0 ? SkyWidth : 1024;
            o.SkyHeight = SkyHeight > 0 ? SkyHeight : 512;
            o.MaxTextureSize = Math.Max(0, MaxTextureSize);
            o.AutoPolish = AutoPolish;
        }
    }

    public ExportPreset? Last { get; set; }
    public Dictionary<string, ExportPreset> Projects { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SboxForge", "export.json");

    public static ExportSettingsStore Load(string? path = null)
    {
        string file = path ?? FilePath;
        try
        {
            if (!File.Exists(file)) return new ExportSettingsStore();
            var store = JsonSerializer.Deserialize<ExportSettingsStore>(File.ReadAllText(file), JsonOptions);
            if (store == null) return new ExportSettingsStore();
            var projects = new Dictionary<string, ExportPreset>(StringComparer.OrdinalIgnoreCase);
            if (store.Projects != null)
                foreach (var kv in store.Projects)
                    if (kv.Value != null) projects[kv.Key] = kv.Value;
            store.Projects = projects;
            return store;
        }
        catch { /* a broken or missing file falls back to the defaults */ }
        return new ExportSettingsStore();
    }

    public void Save(string? path = null)
    {
        try
        {
            string file = path ?? FilePath;
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(file, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch { /* export presets are optional; never fail an export because of them */ }
    }

    /// <summary>Normalized lookup key for a document: the project path, or "untitled:&lt;map name&gt;" for unsaved maps.</summary>
    public static string ProjectKey(MapDocument doc, string? projectPath)
    {
        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            try { return "project:" + Path.GetFullPath(projectPath).Replace('\\', '/').ToLowerInvariant(); }
            catch { return "project:" + projectPath.Trim().Replace('\\', '/').ToLowerInvariant(); }
        }
        string map = string.IsNullOrWhiteSpace(doc.MapName) ? doc.Name : doc.MapName;
        return "untitled:" + (map ?? "").Trim().ToLowerInvariant();
    }

    /// <summary>The saved preset of this project, or null when the project has none yet.</summary>
    public ExportPreset? FindPreset(MapDocument doc, string? projectPath)
    {
        if (Projects == null || Projects.Count == 0) return null;
        return Projects.TryGetValue(ProjectKey(doc, projectPath), out ExportPreset? preset) ? preset : null;
    }

    /// <summary>Stores the options as the preset of this project and as the last used values, then writes the file.</summary>
    public void StorePreset(MapDocument doc, string? projectPath, ExportOptions options)
    {
        var preset = ExportPreset.FromOptions(options);
        Projects ??= new Dictionary<string, ExportPreset>(StringComparer.OrdinalIgnoreCase);
        Projects[ProjectKey(doc, projectPath)] = preset;
        Last = preset;
        Save();
    }
}
