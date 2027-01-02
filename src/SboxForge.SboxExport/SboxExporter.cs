using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.SboxExport.Dmx;
using SboxForge.SboxExport.Materials;
using SboxForge.SboxExport.Models;
using SboxForge.SboxExport.Scenes;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Models;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;

namespace SboxForge.SboxExport;

public sealed class ExportOptions
{
    public string OutputDirectory { get; set; } = "";
    public string AddonIdent { get; set; } = "";
    /// <summary>When true, files are written to OutputDirectory/&lt;AddonIdent&gt;. When false, OutputDirectory is the project root.</summary>
    public bool CreateAddonSubfolder { get; set; } = true;
    public bool FlipNormalMapY { get; set; } = true;
    public bool WriteVmap { get; set; } = true;
    public bool WriteScene { get; set; } = true;
    public bool WriteSbproj { get; set; } = true;
    public bool CopyEntityMappings { get; set; } = true;
    /// <summary>Retained for compatibility. s&amp;box compiles .vmap files itself when the project opens; SboxForge no longer runs resourcecompiler.</summary>
    public bool RunResourceCompiler { get; set; }
    public string? ResourceCompilerPath { get; set; }
    public string? SkyName { get; set; }
    public int SkyWidth { get; set; } = 1024;
    public int SkyHeight { get; set; } = 512;
    public int MaxTextureSize { get; set; }
    /// <summary>
    /// Auto polish (default on): smooths mesh normals across shallow creases so curved brushwork and terrain shade
    /// smoothly, and derives new normal-map textures from the colour texture for materials that have none.
    /// </summary>
    public bool AutoPolish { get; set; } = true;
}

public sealed class ExportProgress
{
    public string Stage { get; set; } = "";
    public int Current { get; set; }
    public int Total { get; set; }
    public string Message { get; set; } = "";
    public double Fraction => Total > 0 ? System.Math.Clamp((double)Current / Total, 0, 1) : 0;
}

public sealed class ExportResult
{
    /// <summary>Project root: contains &lt;ident&gt;.sbproj, Assets/, Config/ and the export report.</summary>
    public string AddonRoot { get; set; } = "";
    public string VmapPath { get; set; } = "";
    public string ScenePath { get; set; } = "";
    public string SbprojPath { get; set; } = "";
    public string ReportPath { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public List<MaterialConversionResult> Materials { get; set; } = new();
    public List<string> ConvertedModels { get; set; } = new();
    public List<string> MissingModels { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public bool ResourceCompilerRan { get; set; }
    public bool ResourceCompilerSucceeded { get; set; }
    public double ElapsedSeconds { get; set; }
    public bool Succeeded => Errors.Count == 0;
    public int ConvertedMaterialCount => Materials.Count(m => m.Converted);
    public int FallbackMaterialCount => Materials.Count(m => m.Fallback);
    public int GeneratedMaterialCount => Materials.Count(m => m.Generated);
    /// <summary>Materials that received a new, derived normal-map texture from auto polish.</summary>
    public int DerivedNormalCount => Materials.Count(m => m.DerivedNormal);
    /// <summary>True when the export ran with auto polish enabled.</summary>
    public bool AutoPolishEnabled { get; set; }
}

/// <summary>
/// Exports a MapDocument as an s&amp;box project: a valid .sbproj, everything under Assets/ (maps/*.vmap in binary
/// DMX, scenes/*.scene, materials/*.vmat, models/*.vmdl compiled from OBJ) and an export report.
/// </summary>
public sealed class SboxExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class ModelUsage
    {
        public MapObject? Object;
        public MapEntity? Entity;
        public int Skin;
    }

    public ExportResult Export(MapDocument document, VirtualFileSystem vfs, ExportOptions options, ImportReport? importReport = null,
        EntityMappingDatabase? mappings = null, IProgress<ExportProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(vfs);
        options ??= new ExportOptions();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new ExportResult { AutoPolishEnabled = options.AutoPolish };
        if (string.IsNullOrWhiteSpace(options.OutputDirectory))
        {
            result.Errors.Add("No output directory was selected.");
            return result;
        }
        string mapName = BspImporter.SanitizeMapName(string.IsNullOrWhiteSpace(document.MapName) ? document.Name : document.MapName);
        string settingsIdent = document.Settings.AddonIdent ?? "";
        if (string.Equals(settingsIdent.Trim(), "sboxforge_map", StringComparison.OrdinalIgnoreCase)) settingsIdent = "";
        string addonIdent = SanitizeAddonIdent(string.IsNullOrWhiteSpace(options.AddonIdent) ? settingsIdent : options.AddonIdent, mapName);
        document.Settings.AddonIdent = addonIdent;
        document.MapName = mapName;
        string addonRoot = options.CreateAddonSubfolder
            ? Path.Combine(Path.GetFullPath(options.OutputDirectory), addonIdent)
            : Path.GetFullPath(options.OutputDirectory);
        addonRoot = Path.GetFullPath(addonRoot);
        result.AddonRoot = addonRoot;
        // s&box only mounts files that live under <project>/Assets.
        string assetsRoot = Path.Combine(addonRoot, "Assets");
        Directory.CreateDirectory(addonRoot);
        Directory.CreateDirectory(assetsRoot);
        foreach (string sub in new[] { "materials", "models", "maps", "scenes", "Config" })
            Directory.CreateDirectory(Path.Combine(sub == "Config" ? addonRoot : assetsRoot, sub));

        // ------------------------------------------------------------ Entity mappings
        mappings ??= EntityMappingDatabase.LoadDefault();
        int entityCount = 0;
        foreach (var ent in document.Entities)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(ent.MappedClass) || string.Equals(ent.MappedClass, ent.ClassName, StringComparison.OrdinalIgnoreCase))
            {
                if (ent.Tags.ContainsKey("source_class")) continue; // already processed by the importer
                var mapped = mappings.Map(ent);
                ent.MappedClass = mapped.TargetClass;
                ent.Tags.TryAdd("source_class", ent.ClassName);
                if (mapped.HasRule) ent.Tags.TryAdd("mapped_by", mapped.MatchedRule);
            }
            entityCount++;
        }
        try
        {
            if (options.CopyEntityMappings)
            {
                string cfgPath = Path.Combine(addonRoot, "Config", "entity_mappings.json");
                if (!string.IsNullOrEmpty(mappings.SourcePath) && File.Exists(mappings.SourcePath)) File.Copy(mappings.SourcePath, cfgPath, overwrite: true);
                else File.WriteAllText(cfgPath, mappings.ToJson());
            }
        }
        catch (Exception ex) { result.Warnings.Add("Entity mapping config could not be written: " + ex.Message); }

        // ------------------------------------------------------------ Skybox name
        string skyName = (options.SkyName ?? FindSkyName(document)).Trim().ToLowerInvariant();

        // ------------------------------------------------------------ Materials (written under Assets/materials)
        Report(progress, "Converting materials", 0, 1, "");
        var materialOptions = new MaterialConvertOptions
        {
            AddonRoot = assetsRoot, FlipNormalMapY = options.FlipNormalMapY, SkyWidth = options.SkyWidth, SkyHeight = options.SkyHeight, MaxTextureSize = options.MaxTextureSize,
            AutoPolish = options.AutoPolish, WvtBlendWeights = MeasureBlendWeights(document),
        };
        var converter = new MaterialConverter(vfs, materialOptions);
        converter.EnsureFallback();
        var sourceMaterials = CollectSourceMaterials(document);
        int matDone = 0, matTotal = System.Math.Max(1, sourceMaterials.Count);
        foreach (string source in sourceMaterials)
        {
            ct.ThrowIfCancellationRequested();
            matDone++;
            MaterialConversionResult conv;
            try { conv = converter.Convert(source, skyName); }
            catch (Exception ex)
            {
                conv = new MaterialConversionResult { SourceMaterial = source, VmatPath = DefaultAssetResolver.FallbackMaterialPath, Fallback = true, Message = ex.Message };
                conv.Warnings.Add(ex.Message);
            }
            result.Materials.Add(conv);
            foreach (string w in conv.Warnings)
            {
                string msg = $"Material '{source}': {w}";
                if (!result.Warnings.Contains(msg)) result.Warnings.Add(msg);
            }
            Report(progress, "Converting materials", matDone, matTotal, source.Length == 0 ? "skybox" : source);
        }
        MaterialConversionResult? skyConv = null;
        if (skyName.Length > 0)
        {
            try { skyConv = converter.Convert("", skyName); }
            catch (Exception ex) { result.Warnings.Add("Skybox conversion failed: " + ex.Message); }
            if (skyConv != null)
            {
                if (!result.Materials.Any(m => string.Equals(m.VmatPath, skyConv.VmatPath, StringComparison.OrdinalIgnoreCase))) result.Materials.Add(skyConv);
                foreach (string w in skyConv.Warnings) result.Warnings.Add("Skybox: " + w);
            }
        }
        string skyMaterialPath = skyConv?.VmatPath ?? "";

        // ------------------------------------------------------------ Models (OBJ + MTL + modeldoc30 VMDL)
        Report(progress, "Converting models", 0, 1, "");
        var modelSources = CollectModelSources(document);
        // Source model key -> exported VMDL. Applied by VmapWriter while writing, never written into the document.
        var modelMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool placeholderWritten = false;
        int modelDone = 0, modelTotal = System.Math.Max(1, modelSources.Count);

        void WritePlaceholder()
        {
            if (placeholderWritten) return;
            placeholderWritten = true;
            const string vmdlRel = DefaultAssetResolver.MissingModelPath; // models/sboxforge/missing_model.vmdl
            string stem = vmdlRel[..^".vmdl".Length];
            // The OBJ's mtllib line must name the MTL file that is actually written next to it, or ModelDoc fails to compile it.
            var placeholder = ObjModelExporter.CreatePlaceholder(_ => DefaultAssetResolver.FallbackMaterialPath, "missing_model_materials.mtl");
            WriteText(assetsRoot, stem + ".obj", placeholder.ObjText);
            WriteText(assetsRoot, stem + "_materials.mtl", placeholder.MtlText);
            WriteText(assetsRoot, vmdlRel, ObjModelExporter.WriteVmdl(placeholder, stem["models/".Length..], stem + ".obj", "missing_model"));
        }

        // Record source model -> exported VMDL. The document keeps its Source model references (object AssetPath,
        // entity "model" keys), so a second export converts the same models and writes the same props again.
        void MapModel(string source, string vmdlRel) => modelMap[VmapWriter.ModelSourceKey(source)] = vmdlRel;

        foreach (var kv in modelSources)
        {
            ct.ThrowIfCancellationRequested();
            modelDone++;
            string source = kv.Key;
            var usages = kv.Value;
            string normalized = NormalizeModelSource(source);
            string modelId = ModelId(normalized);
            string vmdlRel = $"models/{modelId}.vmdl";
            string objRel = $"models/{modelId}.obj";
            string mtlRel = $"models/{modelId}_materials.mtl";
            string leaf = modelId.Contains('/') ? modelId[(modelId.LastIndexOf('/') + 1)..] : modelId;
            Report(progress, "Converting models", modelDone, modelTotal, normalized);
            if (!vfs.Exists(normalized) && !vfs.Exists("models/" + normalized))
            {
                result.MissingModels.Add(normalized);
                result.Warnings.Add($"Model '{normalized}' was not found in the VFS; using the placeholder model.");
                WritePlaceholder();
                MapModel(source, DefaultAssetResolver.MissingModelPath);
                continue;
            }
            try
            {
                var model = StudioModelExtractor.Extract(vfs, normalized, usages[0].Skin, includeCollision: true);
                string ResolveMaterial(string matId)
                {
                    string id = ResolveModelMaterialId(vfs, normalized, matId);
                    if (id.Length == 0) id = "sboxforge/fallback";
                    var mc = converter.Convert(id, "");
                    if (!result.Materials.Any(x => string.Equals(x.SourceMaterial, mc.SourceMaterial, StringComparison.OrdinalIgnoreCase) && string.Equals(x.VmatPath, mc.VmatPath, StringComparison.OrdinalIgnoreCase)))
                        result.Materials.Add(mc);
                    return mc.VmatPath;
                }
                var objExport = ObjModelExporter.Export(model, ResolveMaterial, leaf + "_materials.mtl");
                if (objExport.TriangleCount == 0)
                {
                    // The StudioMDL has no drawable strips: keep the prop visible with the placeholder box instead.
                    result.MissingModels.Add(normalized);
                    result.Warnings.Add($"Model '{normalized}' has no renderable triangles; using the placeholder model.");
                    WritePlaceholder();
                    MapModel(source, DefaultAssetResolver.MissingModelPath);
                    continue;
                }
                WriteText(assetsRoot, objRel, objExport.ObjText);
                WriteText(assetsRoot, mtlRel, objExport.MtlText);
                WriteText(assetsRoot, vmdlRel, ObjModelExporter.WriteVmdl(objExport, modelId, objRel, leaf));
                result.ConvertedModels.Add(normalized);
                foreach (string w in model.Warnings) result.Warnings.Add($"Model '{normalized}': {w}");
                MapModel(source, vmdlRel);
            }
            catch (Exception ex)
            {
                result.MissingModels.Add(normalized);
                result.Warnings.Add($"Model '{normalized}' could not be converted: {ex.Message}");
                WritePlaceholder();
                MapModel(source, DefaultAssetResolver.MissingModelPath);
            }
        }

        // ------------------------------------------------------------ Material remap table
        // Source material id -> VMAT that was actually written. Generated stand-ins, repaired names and tool materials
        // do not live at materials/<source id>.vmat, and a dangling reference would be a missing material in s&box.
        // VmapWriter applies this table while writing; the mesh materials in the document stay unchanged.
        var sourceMaterialsOut = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in result.Materials)
        {
            if (m.VmatPath.Length > 0) sourceMaterialsOut[m.SourceMaterial] = m.VmatPath;
        }

        // ------------------------------------------------------------ .vmap + .scene + .sbproj
        Report(progress, "Writing map files", 0, 3, "");
        if (options.WriteVmap)
        {
            result.VmapPath = Path.Combine(assetsRoot, "maps", mapName + ".vmap");
            var vmapWarnings = new List<string>();
            VmapWriter.Save(document, result.VmapPath, skyName, skyMaterialPath, vmapWarnings, sourceMaterialsOut, modelMap, options.AutoPolish);
            result.Warnings.AddRange(vmapWarnings);
            Report(progress, "Writing map files", 1, 3, "vmap");
        }
        if (options.WriteScene)
        {
            result.ScenePath = Path.Combine(assetsRoot, "scenes", mapName + ".scene");
            var spawn = FindPlayerSpawn(document);
            if (!spawn.Found)
                result.Warnings.Add("Scene: the map has no player spawn entity (info_player_*); the PlayerController was placed at the map origin.");
            SceneWriter.Save(result.ScenePath, mapName, spawn.Position, spawn.Yaw);
            Report(progress, "Writing map files", 2, 3, "scene");
        }
        string startupSceneRel = $"scenes/{mapName}.scene";
        string primaryAssetRel = $"maps/{mapName}.vmap";
        if (options.WriteSbproj)
        {
            result.SbprojPath = Path.Combine(addonRoot, addonIdent + ".sbproj");
            Report(progress, "Writing map files", 3, 3, "sbproj");
        }

        // Files written so far (excluding generated text files like .sbproj/report).
        foreach (string f in Directory.EnumerateFiles(addonRoot, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(addonRoot, f).Replace('\\', '/');
            if (rel.EndsWith(".sbproj", StringComparison.OrdinalIgnoreCase) || rel == "sboxforge_export_report.json") continue;
            result.Files.Add(rel);
        }
        if (options.WriteSbproj)
            WriteText(addonRoot, addonIdent + ".sbproj", BuildSbproj(addonIdent, document.Name, startupSceneRel, primaryAssetRel));

        // ------------------------------------------------------------ Import report linkage + export report
        if (importReport != null)
        {
            importReport.ConvertedMaterials = result.Materials.Where(m => m.Converted).Select(m => m.SourceMaterial).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var fallbackSources = result.Materials.Where(m => m.Fallback).Select(m => m.SourceMaterial).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string f in fallbackSources) if (!importReport.FallbackMaterials.Contains(f, StringComparer.OrdinalIgnoreCase)) importReport.FallbackMaterials.Add(f);
            foreach (string m in result.ConvertedModels) if (!importReport.ConvertedModels.Contains(m, StringComparer.OrdinalIgnoreCase)) importReport.ConvertedModels.Add(m);
            foreach (string m in result.MissingModels) if (!importReport.MissingModels.Contains(m, StringComparer.OrdinalIgnoreCase)) importReport.MissingModels.Add(m);
            foreach (string w in result.Warnings) if (!importReport.Warnings.Contains(w)) importReport.Warnings.Add(w);
        }

        result.ElapsedSeconds = sw.Elapsed.TotalSeconds;
        result.ReportPath = Path.Combine(addonRoot, "sboxforge_export_report.json");
        WriteText(addonRoot, "sboxforge_export_report.json", BuildReport(document, result, addonIdent, mapName, skyName, entityCount));

        // ------------------------------------------------------------ Resource compiler note
        // s&box compiles .vmap sources into compiled map data when the project is opened in the editor.
        if (options.RunResourceCompiler && options.WriteVmap)
        {
            result.Warnings.Add("SboxForge no longer runs resourcecompiler; the s&box editor compiles the exported .vmap when the project is opened.");
        }

        result.ElapsedSeconds = sw.Elapsed.TotalSeconds;
        Report(progress, "Done", 1, 1, "");
        return result;
    }

    private static void Report(IProgress<ExportProgress>? progress, string stage, int current, int total, string message)
        => progress?.Report(new ExportProgress { Stage = stage, Current = current, Total = total, Message = message });

    public static string SanitizeAddonIdent(string? ident, string mapName)
    {
        string s = (ident ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) s = "sboxforge_" + mapName;
        var sb = new System.Text.StringBuilder();
        foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        string clean = sb.ToString().Trim('_');
        if (clean.Length == 0) clean = "sboxforge_" + mapName;
        if (char.IsDigit(clean[0])) clean = "addon_" + clean;
        return clean;
    }

    public static string FindSkyName(MapDocument doc)
    {
        var world = doc.Entities.FirstOrDefault(e => e.ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase));
        string sky = (world?.Get("skyname") ?? "").Trim().ToLowerInvariant();
        if (sky.Length > 0) return sky;
        foreach (var o in doc.Objects)
        {
            foreach (string m in o.Mesh.Materials)
            {
                const string prefix = "materials/skybox/";
                if (m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && m.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase))
                    return m[prefix.Length..^5].ToLowerInvariant();
            }
        }
        return "";
    }

    /// <summary>
    /// Resolves a model material name to the VMT id to convert. Source models often store short material names
    /// without their folder (for example "gas_pump" on models/props_equipment/gas_pump.mdl); the VMT then lives
    /// next to the model as materials/models/props_equipment/gas_pump.vmt. Try that before a name search elsewhere.
    /// </summary>
    public static string ResolveModelMaterialId(VirtualFileSystem vfs, string modelPath, string? materialId)
    {
        string id = VmtLoader.NormalizeMaterialId(materialId ?? "");
        if (id.Length == 0 || vfs.Exists("materials/" + id + ".vmt")) return id;
        string rawModel = (modelPath ?? "").Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        string model = rawModel.StartsWith("models/", StringComparison.Ordinal) ? rawModel["models/".Length..] : rawModel;
        int slash = model.LastIndexOf('/');
        if (slash > 0)
        {
            string besideModel = "models/" + model[..(slash + 1)] + id;
            if (vfs.Exists("materials/" + besideModel + ".vmt")) return besideModel;
        }
        // Short names such as "gazebo" or "light_orange" have their VMT under another game folder in materials/
        // (models/cs_havana/gazebo.vmt). Search the VFS for the name, preferring the file whose folders match the
        // model path.
        string? repaired = VfsNameRepair.For(vfs).RepairVmt(id, rawModel);
        return repaired ?? id;
    }

    /// <summary>
    /// Measures how much of each WorldVertexTransition material really shows its second texture: the mean alpha of
    /// the displacement vertices. Source paints the blend weight into that alpha, so the share tells the converter how
    /// to mix the two textures (0 = base only, 1 = second texture only).
    /// </summary>
    private static Dictionary<string, float> MeasureBlendWeights(MapDocument doc)
    {
        var sums = new Dictionary<string, (double Sum, long Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in doc.Objects)
        {
            if (o.Kind != MapObjectKind.Displacement || o.Mesh.IsEmpty) continue;
            string id = VmtLoader.NormalizeMaterialId(o.SourceMaterial ?? "");
            if (id.Length == 0) continue;
            double sum = 0;
            long n = 0;
            foreach (var he in o.Mesh.HalfEdges)
            {
                if (he.Face < 0) continue;
                float a = he.Color.W;
                if (!float.IsFinite(a)) continue;
                sum += System.Math.Clamp(a, 0f, 1f);
                n++;
            }
            if (n == 0) continue;
            sums.TryGetValue(id, out var cur);
            sums[id] = (cur.Sum + sum, cur.Count + n);
        }
        var result = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in sums)
        {
            if (kv.Value.Count > 0) result[kv.Key] = (float)(kv.Value.Sum / kv.Value.Count);
        }
        return result;
    }

    private static HashSet<string> CollectSourceMaterials(MapDocument doc)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in doc.Objects)
        {
            if (o.Kind == MapObjectKind.StaticProp) continue;
            bool added = false;
            if (!string.IsNullOrWhiteSpace(o.SourceMaterial) && !o.SourceMaterial.StartsWith("models/", StringComparison.OrdinalIgnoreCase) && !o.SourceMaterial.StartsWith("materials/", StringComparison.OrdinalIgnoreCase))
            {
                set.Add(o.SourceMaterial.Trim());
                added = true;
            }
            else if (!string.IsNullOrWhiteSpace(o.SourceMaterial) && o.SourceMaterial.StartsWith("materials/", StringComparison.OrdinalIgnoreCase))
            {
                string id = SourceIdFromMappedPath(o.SourceMaterial);
                if (id.Length > 0) { set.Add(id); added = true; }
            }
            foreach (string m in o.Mesh.Materials)
            {
                string id = SourceIdFromMappedPath(m);
                if (id.Length > 0) { set.Add(id); added = true; }
            }
            if (!added && !o.Mesh.IsEmpty) set.Add("");
            if (!added && o.Mesh.IsEmpty && o.Kind is MapObjectKind.WorldGeometry or MapObjectKind.Trigger or MapObjectKind.Clip or MapObjectKind.Skybox or MapObjectKind.BrushEntity)
                set.Add(o.SourceMaterial);
        }
        return set;
    }

    private static string SourceIdFromMappedPath(string mapped)
    {
        string s = mapped.Replace('\\', '/').Trim();
        if (s.Length == 0) return "";
        if (!s.StartsWith("materials/", StringComparison.OrdinalIgnoreCase)) return "";
        s = s["materials/".Length..];
        if (s.EndsWith(".vmat", StringComparison.OrdinalIgnoreCase)) s = s[..^5];
        if (s.StartsWith("sboxforge/tools_", StringComparison.OrdinalIgnoreCase)) return "tools/" + s["sboxforge/tools_".Length..];
        if (s.StartsWith("sboxforge/", StringComparison.OrdinalIgnoreCase)) return "";
        return s;
    }

    private static Dictionary<string, List<ModelUsage>> CollectModelSources(MapDocument doc)
    {
        var dict = new Dictionary<string, List<ModelUsage>>(StringComparer.OrdinalIgnoreCase);
        void Add(string source, ModelUsage usage)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            source = source.Trim();
            if (!dict.TryGetValue(source, out var list)) { list = new List<ModelUsage>(); dict[source] = list; }
            list.Add(usage);
        }

        foreach (var o in doc.Objects)
        {
            string source = "";
            if (o.Tags.TryGetValue("model", out string? tagModel) && tagModel.Length > 0) source = tagModel;
            else if (!string.IsNullOrWhiteSpace(o.AssetPath) && !o.AssetPath.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase) && !o.AssetPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) source = o.AssetPath;
            else if (!string.IsNullOrWhiteSpace(o.SourceMaterial) && (o.SourceMaterial.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || o.SourceMaterial.StartsWith("models/", StringComparison.OrdinalIgnoreCase))) source = o.SourceMaterial;
            if (string.IsNullOrWhiteSpace(source)) continue;
            if (o.Kind != MapObjectKind.StaticProp && !source.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && !source.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) continue;
            int skin = int.TryParse(o.Tags.GetValueOrDefault("skin", "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
            Add(source, new ModelUsage { Object = o, Skin = skin });
        }

        // Point/brush prop entities (prop_dynamic, prop_physics, ...) carry a model key too.
        foreach (var e in doc.Entities)
        {
            string cls = (e.ClassName ?? "").ToLowerInvariant();
            if (!cls.StartsWith("prop_", StringComparison.Ordinal) || e.IsBrushEntity) continue;
            string model = (e.Get("model") ?? e.Get("Model") ?? "").Trim();
            if (model.Length == 0 || model.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase)) continue;
            int skin = (int)e.GetFloat("skin", 0f);
            if (skin == 0) skin = (int)e.GetFloat("Skin", 0f);
            Add(model, new ModelUsage { Entity = e, Skin = skin });
        }
        return dict;
    }

    private static string NormalizeModelSource(string source)
    {
        string s = source.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("models/", StringComparison.Ordinal)) return s;
        if (!s.EndsWith(".mdl", StringComparison.Ordinal)) s += ".mdl";
        return "models/" + s;
    }

    private static string ModelId(string normalizedMdl)
    {
        string s = normalizedMdl;
        if (s.StartsWith("models/", StringComparison.Ordinal)) s = s["models/".Length..];
        if (s.EndsWith(".mdl", StringComparison.Ordinal)) s = s[..^4];
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SafeFilePart);
        return string.Join('/', parts);
    }

    private static string SafeFilePart(string part)
    {
        var chars = part.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.').ToArray();
        string s = new string(chars).Trim('.');
        return s.Length == 0 ? "_" : s;
    }

    private static void WriteText(string root, string relativePath, string text)
    {
        string full = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>Builds a valid .sbproj (ProjectConfig layout: Resources must be null or a string, never an array).</summary>
    private static string BuildSbproj(string ident, string title, string startupSceneRel, string primaryAssetRel)
    {
        var dto = new Dictionary<string, object?>
        {
            ["Title"] = title,
            ["Type"] = "addon",
            ["Org"] = "local",
            ["OrgTitle"] = "",
            ["Ident"] = ident,
            ["Schema"] = 1,
            ["IncludeSourceFiles"] = false,
            ["Resources"] = null,
            ["PackageReferences"] = Array.Empty<string>(),
            ["EditorReferences"] = null,
            ["IsWhitelistDisabled"] = false,
            ["PublishUsedAssetsOnly"] = false,
            ["Metadata"] = new Dictionary<string, object?>
            {
                ["Compiler"] = "SboxForge 1.0",
                ["GeneratedBy"] = "SboxForge",
                ["StartupScene"] = startupSceneRel,
                ["PrimaryAsset"] = primaryAssetRel,
            },
            ["AI"] = new Dictionary<string, object?> { ["EnableMcpCommunication"] = true },
        };
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    /// <summary>
    /// First player spawn of the map (info_player_start, then info_player_any, then any other info_player_*).
    /// The scene's PlayerController rig and Main Camera are placed here so Play starts inside the map.
    /// </summary>
    private static (System.Numerics.Vector3 Position, float Yaw, bool Found) FindPlayerSpawn(MapDocument document)
    {
        MapEntity? best = null;
        int bestRank = int.MaxValue;
        foreach (var e in document.Entities)
        {
            string cls = (e.ClassName ?? "").ToLowerInvariant();
            int rank = cls switch
            {
                "info_player_start" => 0,
                "info_player_any" => 1,
                _ when cls.StartsWith("info_player_", StringComparison.Ordinal) => 2,
                _ => -1,
            };
            if (rank < 0 || rank >= bestRank) continue;
            best = e;
            bestRank = rank;
            if (rank == 0) break;
        }
        if (best == null) return (new System.Numerics.Vector3(0f, 0f, 80f), 0f, false);
        var origin = best.Origin;
        float yaw = 0f;
        var f = MapEntity.ParseFloats(best.Get("angles") ?? best.Get("Angles") ?? "");
        if (f.Length >= 2 && float.IsFinite(f[1])) yaw = f[1];
        return (new System.Numerics.Vector3(origin.X, origin.Y, origin.Z), yaw, true);
    }

    private static string BuildReport(MapDocument doc, ExportResult result, string ident, string mapName, string skyName, int entityCount)
    {
        var dto = new Dictionary<string, object?>
        {
            ["generator"] = "SboxForge 1.0",
            ["addon_ident"] = ident,
            ["map_name"] = mapName,
            ["source_file"] = doc.LastReport?.SourceFile ?? "",
            ["skybox"] = skyName,
            ["elapsed_seconds"] = System.Math.Round(result.ElapsedSeconds, 3),
            ["succeeded"] = result.Succeeded,
            ["entity_count"] = entityCount,
            ["object_count"] = doc.Objects.Count,
            ["materials"] = result.Materials.Select(m => new Dictionary<string, object?>
            {
                ["source"] = m.SourceMaterial, ["vmat"] = m.VmatPath, ["converted"] = m.Converted, ["fallback"] = m.Fallback, ["shader"] = m.Shader,
                ["generated"] = m.Generated, ["derived_normal"] = m.DerivedNormal,
                ["textures"] = m.Textures, ["message"] = m.Message, ["warnings"] = m.Warnings,
            }).ToList(),
            ["auto_polish"] = result.AutoPolishEnabled,
            ["derived_normal_materials"] = result.DerivedNormalCount,
            ["converted_models"] = result.ConvertedModels,
            ["missing_models"] = result.MissingModels,
            ["stand_in_materials"] = result.Materials.Where(m => m.MissingContent).Select(m => m.SourceMaterial)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            ["warnings"] = result.Warnings,
            ["errors"] = result.Errors,
            ["files"] = result.Files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
            ["project_file"] = result.SbprojPath.Length > 0 ? Path.GetRelativePath(result.AddonRoot, result.SbprojPath).Replace('\\', '/') : "",
            ["vmap"] = result.VmapPath.Length > 0 ? Path.GetRelativePath(result.AddonRoot, result.VmapPath).Replace('\\', '/') : "",
            ["scene"] = result.ScenePath.Length > 0 ? Path.GetRelativePath(result.AddonRoot, result.ScenePath).Replace('\\', '/') : "",
            ["resourcecompiler"] = new Dictionary<string, object?> { ["ran"] = result.ResourceCompilerRan, ["succeeded"] = result.ResourceCompilerSucceeded },
        };
        return JsonSerializer.Serialize(dto, JsonOptions);
    }
}
