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
    {
        if (vfs == null || string.IsNullOrWhiteSpace(materialRef)) return null;
        string raw = materialRef.Replace('\\', '/').Trim();
        if (raw.Length == 0) return null;
        if (raw.StartsWith("models/", StringComparison.OrdinalIgnoreCase) || raw.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) return null;
        string id = VmtLoader.NormalizeMaterialId(raw);
        if (id.Length == 0 || id.StartsWith("sboxforge/", StringComparison.OrdinalIgnoreCase)) return null;
        var vmt = VmtLoader.Load(vfs, id);
        string? texRef = vmt?.Get("$basetexture");
        if (string.IsNullOrWhiteSpace(texRef))
        {
            string texId = VmtLoader.NormalizeTextureId(raw);
            if (!vfs.Exists("materials/" + texId + ".vtf")) return null;
            texRef = raw;
        }
        var img = VmtLoader.TryLoadTexture(vfs, texRef!, flipGreen: false);
        return img == null ? null : (img.Width, img.Height, img.Pixels);
    }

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
    public static int Run(string[] args)
    {
        string bspPath = Arg(args, "--import") ?? "";
        string outDir = Arg(args, "--out") ?? "";
        string ident = Arg(args, "--ident") ?? "";
        string vpk = Arg(args, "--vpk") ?? "";
        double scale = 1.0;
        if (Arg(args, "--scale") is { Length: > 0 } scaleText) double.TryParse(scaleText, NumberStyles.Float, CultureInfo.InvariantCulture, out scale);
        bool merged = args.Contains("--merged", StringComparer.OrdinalIgnoreCase);
        bool autoSteam = !args.Contains("--no-steam", StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(bspPath) || !File.Exists(bspPath))
        {
            Console.Error.WriteLine("Usage: SboxForge.App --import <map.bsp> --out <addonDir> [--ident <addon_ident>] [--scale <n>] [--merged] [--vpk <gameDir>] [--no-steam]");
            return 2;
        }
        var settings = new ImportSettings
        {
            GeometryMode = merged ? GeometryImportMode.MergedRenderMeshes : GeometryImportMode.EditableConvexSolids,
            WorldScale = scale > 0 ? scale : 1.0,
            ImportPlayerClips = args.Contains("--clips", StringComparer.OrdinalIgnoreCase),
            ImportStaticProps = !args.Contains("--no-props", StringComparer.OrdinalIgnoreCase),
            ImportDisplacements = !args.Contains("--no-displacements", StringComparer.OrdinalIgnoreCase),
            ImportBrushEntities = !args.Contains("--no-brush-entities", StringComparer.OrdinalIgnoreCase),
            ImportLightsAndEnvironment = !args.Contains("--no-lights", StringComparer.OrdinalIgnoreCase),
        };
        var vfs = new VirtualFileSystem();
        try
        {
            if (autoSteam)
            {
                // Mount everything Source 1 installed on this machine (games, GMod addons, workshop items).
                var auto = ContentAutoMount.Discover();
                var mountErrors = new List<string>();
                int mounted = auto.Mounts.Count(m => EditorServices.Mount(vfs, m, mountErrors));
                Console.WriteLine($"[import] auto-mounted {mounted} content source(s): {auto.GameFolderCount} game VPK folders, {auto.LooseCount} loose addon folders, {auto.GmaCount} GMA archives, {auto.WorkshopCount} workshop items");
                foreach (string e in mountErrors) Console.WriteLine("[import][warn] " + e);
            }
            if (!string.IsNullOrWhiteSpace(vpk) && Directory.Exists(vpk))
            {
                foreach (var v in VirtualFileSystem.DiscoverVpkFiles(vpk)) vfs.AddVpkDirectory(v, Path.GetFileName(v), 0);
            }
            var importer = new BspImporter(vfs);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? lastStage = null;
            var result = importer.ImportFile(bspPath, settings, null, new SyncProgress<ImportProgress>(p =>
            {
                if (p.Stage != lastStage) { lastStage = p.Stage; Console.WriteLine($"[import] {p.Stage}"); }
            }));
            var report = result.Report;
            Console.WriteLine($"[import] {Path.GetFileName(bspPath)}: BSP v{report.BspVersion}, {report.BrushCount} brushes, {report.FaceCount} faces, {report.EntityCount} entities");
            Console.WriteLine($"[import] {report.ImportedObjectCount} objects, {report.ImportedTriangleCount} triangles, {report.DisplacementCount} displacements, {report.StaticPropCount} props");
            Console.WriteLine($"[import] sky '{result.SkyName}', {report.ConvertedMaterials.Count} materials, {report.RepairedMaterials.Count} repaired names, {report.MissingMaterials.Count} missing materials, {report.MissingModels.Count} missing models");
            foreach (var kv in report.RepairedMaterials) Console.WriteLine($"[import] repaired: '{kv.Key}' -> '{kv.Value}'");
            foreach (string m in report.MissingMaterials) Console.WriteLine("[import][missing] " + m);
            foreach (string m in report.MissingModels) Console.WriteLine("[import][missing] model " + m);
            foreach (string w in report.Warnings.Take(20)) Console.WriteLine("[import][warn] " + w);
            foreach (string e in report.Errors) Console.Error.WriteLine("[import][error] " + e);
            Console.WriteLine($"[import] done in {sw.Elapsed.TotalSeconds:0.00}s");
            if (!report.Succeeded) return 1;
            if (string.IsNullOrWhiteSpace(outDir)) return 0;

            var options = new ExportOptions
            {
                OutputDirectory = outDir,
                AddonIdent = string.IsNullOrWhiteSpace(ident) ? "" : ident,
                FlipNormalMapY = settings.FlipNormalMapY,
            };
            var export = new SboxExporter().Export(result.Document, importer.Vfs, options, report, importer.Mappings, new SyncProgress<ExportProgress>(p =>
            {
                if (p.Stage != lastStage) { lastStage = p.Stage; Console.WriteLine($"[export] {p.Stage}"); }
            }));
            Console.WriteLine($"[export] {export.Files.Count} files, {export.ConvertedMaterialCount} converted materials ({export.GeneratedMaterialCount} generated stand-ins), {export.FallbackMaterialCount} fallback, {export.ConvertedModels.Count} models");
            Console.WriteLine($"[export] addon: {export.AddonRoot}");
            if (!string.IsNullOrEmpty(export.VmapPath)) Console.WriteLine($"[export] vmap: {export.VmapPath}");
            if (!string.IsNullOrEmpty(export.ScenePath)) Console.WriteLine($"[export] scene: {export.ScenePath}");
            foreach (string w in export.Warnings.Take(20)) Console.WriteLine("[export][warn] " + w);
            foreach (string e in export.Errors) Console.Error.WriteLine("[export][error] " + e);
            return export.Succeeded ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[error] " + ex.Message);
            return 1;
        }
        finally
        {
            vfs.Dispose();
        }
    }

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
            string vmap = File.ReadAllText(export.VmapPath);
            if (!vmap.Contains("<cdme_polygonmesh", StringComparison.Ordinal)) throw new InvalidOperationException("vmap has no polygon meshes.");
            if (!vmap.Contains("<cdme_game_entity", StringComparison.Ordinal)) throw new InvalidOperationException("vmap has no entities.");
            string scene = File.ReadAllText(export.ScenePath);
            if (!scene.Contains("\"GameObjects\"", StringComparison.Ordinal)) throw new InvalidOperationException("scene has no GameObjects.");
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
