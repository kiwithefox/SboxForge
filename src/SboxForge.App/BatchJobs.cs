using System.Diagnostics;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Support;
using SboxForge.SboxExport;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

/// <summary>
/// Headless batch conversion: imports one or more Source 1 BSP maps and exports each as a ready-to-mount s&amp;box addon.
/// Used by the <c>--import</c> command line mode. A single map keeps the original output layout; a batch writes one
/// addon per map and a JSON summary.
/// </summary>
public static class BatchJobs
{
    public static int Run(string[] args)
    {
        var plan = BatchImportPlan.Parse(args);
        if (!plan.Succeeded)
        {
            if (plan.Errors.Count == 0) plan.Errors.Add("No input maps were given.");
            foreach (string e in plan.Errors) Console.Error.WriteLine("[import][error] " + e);
            PrintUsage();
            return 2;
        }

        var runWatch = Stopwatch.StartNew();
        try
        {
            var autoMounts = new List<GameMountSetting>();
            if (plan.AutoSteam)
            {
                try
                {
                    var auto = ContentAutoMount.Discover();
                    autoMounts.AddRange(auto.Mounts);
                    Console.WriteLine($"[import] auto-mounted {auto.Mounts.Count} content source(s): {auto.GameFolderCount} game VPK folders, {auto.LooseCount} loose addon folders, {auto.GmaCount} GMA archives, {auto.WorkshopCount} workshop items");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[import][warn] Steam content scan failed: " + ex.Message);
                }
            }

            var settings = new ImportSettings
            {
                GeometryMode = plan.Merged ? GeometryImportMode.MergedRenderMeshes : GeometryImportMode.EditableConvexSolids,
                WorldScale = plan.Scale > 0 ? plan.Scale : 1.0,
                ImportPlayerClips = plan.Clips,
                ImportStaticProps = plan.ImportProps,
                ImportDisplacements = plan.ImportDisplacements,
                ImportBrushEntities = plan.ImportBrushEntities,
                ImportLightsAndEnvironment = plan.ImportLights,
            };
            var mappings = EntityMappingDatabase.LoadDefault();
            var usedIdents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var summaries = new List<BatchMapSummary>();
            bool batch = plan.IsBatch;

            for (int i = 0; i < plan.Maps.Count; i++)
            {
                string mapPath = plan.Maps[i];
                if (batch) Console.WriteLine($"[batch] ({i + 1}/{plan.Maps.Count}) {mapPath}");
                summaries.Add(ProcessMap(plan, mapPath, autoMounts, settings, mappings, usedIdents, batch, announceMounts: i == 0));
            }

            var total = BatchSummary.From(summaries, runWatch.Elapsed.TotalSeconds, plan.OutputDirectory);
            bool summaryOk = true;
            string summaryPath = plan.ResolveSummaryPath();
            if (summaryPath.Length > 0)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(Path.GetFullPath(summaryPath));
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(summaryPath, total.ToJson());
                    Console.WriteLine("[batch] summary: " + summaryPath);
                }
                catch (Exception ex)
                {
                    summaryOk = false;
                    Console.Error.WriteLine("[error] Batch summary could not be written: " + ex.Message);
                }
            }
            if (batch)
                Console.WriteLine($"[batch] {total.Succeeded}/{total.Total} map(s) succeeded in {runWatch.Elapsed.TotalSeconds:0.00}s");
            return total.Failed == 0 && summaryOk ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("[error] " + ex.Message);
            return 1;
        }
    }

    /// <summary>Imports one BSP and, when an output folder is set, exports it as an addon. Never throws for map-level failures.</summary>
    private static BatchMapSummary ProcessMap(BatchImportPlan plan, string mapPath, IReadOnlyList<GameMountSetting> autoMounts, ImportSettings settings,
        EntityMappingDatabase mappings, HashSet<string> usedIdents, bool batch, bool announceMounts)
    {
        var map = new BatchMapSummary { Source = mapPath, Map = BspImporter.SanitizeMapName(Path.GetFileNameWithoutExtension(mapPath)) };
        var watch = Stopwatch.StartNew();
        var vfs = new VirtualFileSystem();
        try
        {
            var mountErrors = new List<string>();
            foreach (var m in autoMounts) EditorServices.Mount(vfs, m, mountErrors);
            foreach (string vpkDir in plan.VpkDirectories)
            {
                if (!Directory.Exists(vpkDir))
                {
                    mountErrors.Add($"--vpk folder not found: {vpkDir}");
                    continue;
                }
                try
                {
                    foreach (var v in VirtualFileSystem.DiscoverVpkFiles(vpkDir)) vfs.AddVpkDirectory(v, Path.GetFileName(v), 0);
                }
                catch (Exception ex)
                {
                    mountErrors.Add($"--vpk '{vpkDir}' failed: {ex.Message}");
                }
            }
            if (announceMounts)
                foreach (string e in mountErrors) Console.WriteLine("[import][warn] " + e);

            var importer = new BspImporter(vfs, null, mappings);
            var importWatch = Stopwatch.StartNew();
            string? lastStage = null;
            var result = importer.ImportFile(mapPath, settings, null, new SyncProgress<ImportProgress>(p =>
            {
                if (p.Stage != lastStage) { lastStage = p.Stage; Console.WriteLine("[import] " + p.Stage); }
            }));
            var report = result.Report;
            Console.WriteLine($"[import] {Path.GetFileName(mapPath)}: BSP v{report.BspVersion}, {report.BrushCount} brushes, {report.FaceCount} faces, {report.EntityCount} entities");
            Console.WriteLine($"[import] {report.ImportedObjectCount} objects, {report.ImportedTriangleCount} triangles, {report.DisplacementCount} displacements, {report.StaticPropCount} props");
            Console.WriteLine($"[import] sky '{result.SkyName}', {report.ConvertedMaterials.Count} materials, {report.RepairedMaterials.Count} repaired names, {report.MissingMaterials.Count} missing materials, {report.MissingModels.Count} missing models");
            foreach (var kv in report.RepairedMaterials) Console.WriteLine($"[import] repaired: '{kv.Key}' -> '{kv.Value}'");
            foreach (string m in report.MissingMaterials) Console.WriteLine("[import][missing] " + m);
            foreach (string m in report.MissingModels) Console.WriteLine("[import][missing] model " + m);
            foreach (string w in report.Warnings.Take(20)) Console.WriteLine("[import][warn] " + w);
            foreach (string e in report.Errors) Console.Error.WriteLine("[import][error] " + e);
            Console.WriteLine($"[import] done in {importWatch.Elapsed.TotalSeconds:0.00}s");

            map.Objects = report.ImportedObjectCount;
            map.Triangles = report.ImportedTriangleCount;
            map.ConvertedMaterials = report.ConvertedMaterials.Count;
            map.MissingMaterials = report.MissingMaterials.ToList();
            map.MissingModels = report.MissingModels.ToList();
            map.Warnings = report.Warnings.Count;
            map.Errors = report.Errors.ToList();
            if (!report.Succeeded)
            {
                map.Status = "failed";
                return Finish(map, watch);
            }
            if (string.IsNullOrWhiteSpace(plan.OutputDirectory))
            {
                map.Status = "ok";
                return Finish(map, watch);
            }

            string ident = ChooseIdent(plan, mapPath, usedIdents, batch);
            var options = new ExportOptions
            {
                OutputDirectory = plan.OutputDirectory,
                AddonIdent = ident,
                FlipNormalMapY = settings.FlipNormalMapY,
                AutoPolish = plan.Polish,
            };
            lastStage = null;
            var export = new SboxExporter().Export(result.Document, importer.Vfs, options, report, importer.Mappings, new SyncProgress<ExportProgress>(p =>
            {
                if (p.Stage != lastStage) { lastStage = p.Stage; Console.WriteLine("[export] " + p.Stage); }
            }));
            Console.WriteLine($"[export] {export.Files.Count} files, {export.ConvertedMaterialCount} converted materials ({export.GeneratedMaterialCount} generated stand-ins), {export.FallbackMaterialCount} fallback, {export.ConvertedModels.Count} models");
            Console.WriteLine($"[export] auto polish {(plan.Polish ? "on" : "off")}: smoothed mesh normals, {export.DerivedNormalCount} new normal-map texture(s)");
            int missingContentMaterials = export.Materials.Count(m => m.MissingContent);
            if (missingContentMaterials > 0 || export.MissingModels.Count > 0)
                Console.WriteLine($"[export] missing content: {missingContentMaterials} material(s) and {export.MissingModels.Count} model(s) use stand-ins or placeholders because their Source files are not installed. To get the original look, install the game that owns them (for example Counter-Strike: Source or Half-Life 2) or pass its folder with --vpk <gameDir>, then export again. See sboxforge_export_report.json.");
            Console.WriteLine($"[export] addon: {export.AddonRoot}");
            if (!string.IsNullOrEmpty(export.VmapPath)) Console.WriteLine($"[export] vmap: {export.VmapPath}");
            if (!string.IsNullOrEmpty(export.ScenePath)) Console.WriteLine($"[export] scene: {export.ScenePath}");
            foreach (string w in export.Warnings.Take(20)) Console.WriteLine("[export][warn] " + w);
            foreach (string e in export.Errors) Console.Error.WriteLine("[export][error] " + e);

            map.AddonRoot = export.AddonRoot;
            map.Ident = Path.GetFileName(export.AddonRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            map.Exported = true;
            map.ConvertedMaterials = export.ConvertedMaterialCount;
            map.GeneratedMaterials = export.GeneratedMaterialCount;
            map.FallbackMaterials = export.FallbackMaterialCount;
            map.Warnings += export.Warnings.Count;
            map.Errors.AddRange(export.Errors);
            map.Status = export.Succeeded ? "ok" : "failed";
            return Finish(map, watch);
        }
        catch (Exception ex)
        {
            map.Status = "failed";
            map.Errors.Add(ex.Message);
            Console.Error.WriteLine("[error] " + ex.Message);
            return Finish(map, watch);
        }
        finally
        {
            vfs.Dispose();
        }
    }

    /// <summary>
    /// Addon ident for one map. A single map uses <c>--ident</c> as-is (the exporter falls back to the map name).
    /// A batch gives every map its own ident so the addons never overwrite each other; <c>--ident</c> becomes a prefix.
    /// </summary>
    private static string ChooseIdent(BatchImportPlan plan, string mapPath, HashSet<string> usedIdents, bool batch)
    {
        if (!batch) return plan.Ident;
        string mapName = BspImporter.SanitizeMapName(Path.GetFileNameWithoutExtension(mapPath));
        string root = string.IsNullOrWhiteSpace(plan.Ident) ? mapName : BspImporter.SanitizeMapName(plan.Ident) + "_" + mapName;
        string candidate = root;
        for (int n = 2; !usedIdents.Add(candidate); n++) candidate = root + "_" + n;
        return candidate;
    }

    private static BatchMapSummary Finish(BatchMapSummary map, Stopwatch watch)
    {
        map.ElapsedSeconds = System.Math.Round(watch.Elapsed.TotalSeconds, 3);
        return map;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage: SboxForge.App --import <path...> [--out <addonDir>] [options]");
        Console.Error.WriteLine("  <path> may be a .bsp file, a folder (all .bsp files inside) or @list.txt (one path per line).");
        Console.Error.WriteLine("  --out <dir>         Output folder for the exported addons");
        Console.Error.WriteLine("  --ident <name>      Addon ident (batch: prefix for every map ident)");
        Console.Error.WriteLine("  --summary <file>    Write a JSON summary of the run");
        Console.Error.WriteLine("  --recursive         Include .bsp files in subfolders of a folder input");
        Console.Error.WriteLine("  --scale <n>         World scale (default 1.0)");
        Console.Error.WriteLine("  --merged            Merge render meshes per material instead of convex solids");
        Console.Error.WriteLine("  --vpk <gameDir>     Game / mod folder to discover VPK archives from (repeatable)");
        Console.Error.WriteLine("  --clips / --no-props / --no-displacements / --no-brush-entities / --no-lights");
        Console.Error.WriteLine("  --no-steam          Skip installed Steam content");
        Console.Error.WriteLine("  --no-polish         Turn off auto polish (smooth mesh normals and new normal-map textures)");
        Console.Error.WriteLine($"  With more than one map and --out, a summary is also written to <out>\\{BatchImportPlan.SummaryFileName}.");
    }
}
