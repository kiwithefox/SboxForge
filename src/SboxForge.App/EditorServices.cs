using System.Globalization;
using System.Text;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Core.Project;
using SboxForge.SboxExport;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;

namespace SboxForge.App;

/// <summary>Helpers shared by the UI and the headless command line modes.</summary>
public static class EditorServices
{
    public static VirtualFileSystem CreateVfs(IEnumerable<GameMountSetting>? mounts, byte[]? pakfile = null, List<string>? errors = null)
    {
        var vfs = new VirtualFileSystem();
        if (mounts != null)
        {
            foreach (var m in mounts.Where(m => m.Enabled && !string.IsNullOrWhiteSpace(m.Path)).OrderByDescending(m => m.Priority))
                Mount(vfs, m, errors);
        }
        if (pakfile is { Length: > 0 })
        {
            try { vfs.AddPakfile(pakfile, "BSP Pakfile", 1000); }
            catch (Exception ex) { errors?.Add("BSP pakfile layer failed: " + ex.Message); }
        }
        return vfs;
    }

    /// <summary>Mounts one content source into a VFS: a game folder with VPKs, a GMA archive, an addon folder or a loose folder.</summary>
    public static bool Mount(VirtualFileSystem vfs, GameMountSetting m, List<string>? errors = null)
    {
        string label = string.IsNullOrWhiteSpace(m.Name) ? Path.GetFileName(m.Path.TrimEnd('/', '\\')) : m.Name;
        try
        {
            switch (m.Kind)
            {
                case GameMountKind.VpkDirectory:
                    if (!Directory.Exists(m.Path)) { errors?.Add($"Mount '{m.Path}' not found."); return false; }
                    vfs.AddVpkDirectory(m.Path, label, m.Priority);
                    return true;
                case GameMountKind.GmaArchive:
                    if (!File.Exists(m.Path)) { errors?.Add($"GMA archive '{m.Path}' not found."); return false; }
                    vfs.AddGma(m.Path, m.Name, m.Priority);
                    return true;
                case GameMountKind.AddonDirectory:
                    if (!Directory.Exists(m.Path)) { errors?.Add($"Addon folder '{m.Path}' not found."); return false; }
                    vfs.AddLooseDirectory(m.Path, label, VfsLayerCategory.AddonDirectory, m.Priority);
                    return true;
                default:
                    if (!Directory.Exists(m.Path)) { errors?.Add($"Mount '{m.Path}' not found."); return false; }
                    vfs.AddLooseDirectory(m.Path, label, VfsLayerCategory.LooseDirectory, m.Priority);
                    return true;
            }
        }
        catch (Exception ex)
        {
            errors?.Add($"Mount '{m.Path}' failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Loads the base colour texture for a material path from the VFS (VMT -> $basetexture -> VTF).</summary>
    public static (int Width, int Height, byte[] Rgba)? LoadMaterialRgba(VirtualFileSystem? vfs, string materialRef)
        => MaterialPreviewResolver.TryLoadRgba(vfs, materialRef);

    public static (int Width, int Height, byte[] Rgba)? LoadVtfRgba(VirtualFileSystem vfs, string vtfPath)
    {
        byte[]? bytes = vfs.ReadFile(vtfPath);
        if (bytes == null) return null;
        try
        {
            var img = VtfTexture.Parse(bytes).Decode();
            return (img.Width, img.Height, img.Pixels);
        }
        catch { return null; }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return (bytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
    }

    public static string UniqueName(string baseName, IEnumerable<string> existing)
    {
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(baseName)) return baseName;
        for (int i = 2; i < 10000; i++)
        {
            string candidate = baseName + "_" + i;
            if (!set.Contains(candidate)) return candidate;
        }
        return baseName + "_" + Guid.NewGuid().ToString("N")[..6];
    }
}

/// <summary>Headless operations: --import batch conversion and --smoke pipeline self-check.</summary>
public static class HeadlessJobs
{
    public static int Run(string[] args) => BatchJobs.Run(args);

    public static int RunSmoke()
    {
        string temp = Path.Combine(Path.GetTempPath(), "sboxforge_smoke_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(temp);
            var state = new EditorState();
            state.CreateSampleScene();
            var doc = state.Document;
            Console.WriteLine($"[smoke] sample document: {doc.Objects.Count} objects, {doc.Entities.Count} entities, {doc.WorldBounds.Size.X:0}x{doc.WorldBounds.Size.Y:0}x{doc.WorldBounds.Size.Z:0} bounds");

            // Validate every generated mesh.
            foreach (var o in doc.Objects.Where(o => o.Kind != MapObjectKind.StaticProp))
            {
                var errors = o.Mesh.ValidateTopology();
                if (errors.Count > 0) throw new InvalidOperationException($"Mesh '{o.Name}' topology: {string.Join("; ", errors.Take(3))}");
                if (o.Mesh.GetRenderTriangles().Count == 0) throw new InvalidOperationException($"Mesh '{o.Name}' has no render triangles.");
            }
            Console.WriteLine("[smoke] mesh topology validation OK");

            // .sforge roundtrip.
            string sforge = Path.Combine(temp, "smoke.sforge");
            state.SaveProject(sforge);
            if (!File.Exists(sforge)) throw new InvalidOperationException(".sforge file was not written.");
            var loaded = SboxForgeProject.Load(sforge);
            if (loaded.Objects.Count != doc.Objects.Count || loaded.Entities.Count != doc.Entities.Count) throw new InvalidOperationException(".sforge roundtrip lost data.");
            Console.WriteLine($"[smoke] .sforge roundtrip OK ({new FileInfo(sforge).Length} bytes)");

            // Export roundtrip.
            string outDir = Path.Combine(temp, "addon");
            using var vfs = new VirtualFileSystem();
            var export = new SboxExporter().Export(loaded, vfs, new ExportOptions { OutputDirectory = outDir, AddonIdent = "sboxforge_smoke" });
            if (!export.Succeeded) throw new InvalidOperationException("Export failed: " + string.Join("; ", export.Errors));
            foreach (string required in new[] { export.VmapPath, export.ScenePath, export.SbprojPath, export.ReportPath })
                if (string.IsNullOrEmpty(required) || !File.Exists(required)) throw new InvalidOperationException("Missing export artifact: " + required);
            string assetsRoot = Path.Combine(export.AddonRoot, "Assets") + Path.DirectorySeparatorChar;
            foreach (string assetFile in new[] { export.VmapPath, export.ScenePath })
                if (!assetFile.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Asset is not under Assets/: " + assetFile);
            byte[] vmapBytes = File.ReadAllBytes(export.VmapPath);
            string header = System.Text.Encoding.UTF8.GetString(vmapBytes, 0, System.Math.Min(64, vmapBytes.Length));
            if (!header.StartsWith(SboxForge.SboxExport.Dmx.VmapWriter.HeaderText + "\n\0", StringComparison.Ordinal))
                throw new InvalidOperationException("vmap is not binary DMX 9 (format vmap 29).");
            string vmapAscii = System.Text.Encoding.UTF8.GetString(vmapBytes);
            foreach (string token in new[] { "CMapRootElement", "CMapWorld", "CMapMesh", "CDmePolygonMesh", "CMapEntity" })
                if (!vmapAscii.Contains(token, StringComparison.Ordinal)) throw new InvalidOperationException("vmap is missing " + token + ".");
            using (var sceneJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(export.ScenePath)))
            {
                string scene = File.ReadAllText(export.ScenePath);
                if (!scene.Contains("\"GameObjects\"", StringComparison.Ordinal)) throw new InvalidOperationException("scene has no GameObjects.");
                if (!scene.Contains("\"Sandbox.MapInstance\"", StringComparison.Ordinal)) throw new InvalidOperationException("scene has no Sandbox.MapInstance component.");
                if (sceneJson.RootElement.TryGetProperty("ResourceVersion", out var rv) && rv.GetInt32() != 3) throw new InvalidOperationException("scene ResourceVersion is not 3.");
            }
            using (var sbprojJson = System.Text.Json.JsonDocument.Parse(File.ReadAllText(export.SbprojPath)))
            {
                var rootEl = sbprojJson.RootElement;
                if (rootEl.TryGetProperty("Resources", out var res) && res.ValueKind != System.Text.Json.JsonValueKind.Null)
                    throw new InvalidOperationException("sbproj Resources must be null or a string.");
                if (rootEl.TryGetProperty("Type", out var type) && type.GetString() != "addon") throw new InvalidOperationException("sbproj Type must be addon.");
            }
            if (export.Files.Count < 5) throw new InvalidOperationException("Export produced too few files.");
            Console.WriteLine($"[smoke] export OK: {export.Files.Count} files, {export.Materials.Count} materials, {export.ConvertedModels.Count} models, {export.Warnings.Count} warnings");
            Console.WriteLine("[smoke] PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[smoke] FAIL: " + ex.Message);
            return 1;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    private static string? Arg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }
}

/// <summary>Synchronous IProgress adapter (Console apps have no synchronization context).</summary>
public sealed class SyncProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public SyncProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}
