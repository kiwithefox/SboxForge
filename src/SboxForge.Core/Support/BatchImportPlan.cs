using System.Text.Encodings.Web;
using System.Text.Json;

namespace SboxForge.Core.Support;

/// <summary>
/// Parsed and expanded command line for the batch <c>--import</c> mode. <c>--import</c> takes one or more maps:
/// <c>.bsp</c> files, folders with <c>.bsp</c> files, and <c>@list.txt</c> files with one path per line.
/// </summary>
public sealed class BatchImportPlan
{
    public const string SummaryFileName = "sboxforge_batch_summary.json";

    /// <summary>Resolved map files in input order, without duplicates.</summary>
    public List<string> Maps { get; } = new();
    /// <summary>The raw input values that followed <c>--import</c>.</summary>
    public List<string> RawInputs { get; } = new();
    public List<string> VpkDirectories { get; } = new();
    public List<string> Errors { get; } = new();
    public string OutputDirectory { get; set; } = "";
    public string Ident { get; set; } = "";
    public string SummaryPath { get; set; } = "";
    public bool SummaryPathExplicit { get; set; }
    public bool Recursive { get; set; }
    public bool Merged { get; set; }
    public bool AutoSteam { get; set; } = true;
    /// <summary>Auto polish: smooth mesh normals and derive new normal-map textures (on unless --no-polish).</summary>
    public bool Polish { get; set; } = true;
    public bool Clips { get; set; }
    public bool ImportProps { get; set; } = true;
    public bool ImportDisplacements { get; set; } = true;
    public bool ImportBrushEntities { get; set; } = true;
    public bool ImportLights { get; set; } = true;
    public double Scale { get; set; } = 1.0;

    public bool Succeeded => Errors.Count == 0 && Maps.Count > 0;
    public bool IsBatch => Maps.Count > 1;

    /// <summary>Where the run writes its JSON summary, or an empty string when no summary is requested.</summary>
    public string ResolveSummaryPath()
    {
        if (SummaryPathExplicit) return SummaryPath ?? "";
        if (IsBatch && !string.IsNullOrWhiteSpace(OutputDirectory)) return Path.Combine(OutputDirectory, SummaryFileName);
        return "";
    }

    /// <summary>
    /// Parses the command line. The filesystem functions are injectable so the parser can be tested without touching disk.
    /// </summary>
    public static BatchImportPlan Parse(string[] args,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        Func<string, bool, IEnumerable<string>>? enumerateBsps = null,
        Func<string, IEnumerable<string>>? readListLines = null,
        Func<string, string>? getFullPath = null)
    {
        args ??= Array.Empty<string>();
        fileExists ??= File.Exists;
        directoryExists ??= Directory.Exists;
        enumerateBsps ??= (dir, recursive) => Directory.EnumerateFiles(dir, "*.bsp", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
        readListLines ??= path => File.ReadLines(path);
        getFullPath ??= Path.GetFullPath;

        var plan = new BatchImportPlan();
        var inputs = new List<string>();
        bool collecting = false;

        for (int i = 0; i < args.Length; i++)
        {
            string token = args[i] ?? "";
            string lower = token.ToLowerInvariant();

            if (lower is "--import" or "-import" or "import")
            {
                collecting = true;
                continue;
            }

            if (token.StartsWith("--", StringComparison.Ordinal))
            {
                collecting = false;
                switch (lower)
                {
                    case "--out":
                        if (TryTakeValue(args, ref i, token, plan, out string outDir)) plan.OutputDirectory = outDir;
                        break;
                    case "--ident":
                        if (TryTakeValue(args, ref i, token, plan, out string ident)) plan.Ident = ident;
                        break;
                    case "--summary":
                        if (TryTakeValue(args, ref i, token, plan, out string summary))
                        {
                            plan.SummaryPath = summary;
                            plan.SummaryPathExplicit = true;
                        }
                        break;
                    case "--vpk":
                        if (TryTakeValue(args, ref i, token, plan, out string vpk)) plan.VpkDirectories.Add(vpk);
                        break;
                    case "--scale":
                        if (TryTakeValue(args, ref i, token, plan, out string scaleText)
                            && double.TryParse(scaleText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double scale)
                            && scale > 0 && !double.IsInfinity(scale) && !double.IsNaN(scale))
                            plan.Scale = scale;
                        break;
                    case "--merged": plan.Merged = true; break;
                    case "--clips": plan.Clips = true; break;
                    case "--no-props": plan.ImportProps = false; break;
                    case "--no-displacements": plan.ImportDisplacements = false; break;
                    case "--no-brush-entities": plan.ImportBrushEntities = false; break;
                    case "--no-lights": plan.ImportLights = false; break;
                    case "--no-steam": plan.AutoSteam = false; break;
                    case "--polish": plan.Polish = true; break;
                    case "--no-polish": plan.Polish = false; break;
                    case "--recursive": plan.Recursive = true; break;
                    default:
                        plan.Errors.Add($"Unknown option '{token}'.");
                        break;
                }
                continue;
            }

            if (collecting)
            {
                inputs.Add(token);
                continue;
            }

            plan.Errors.Add($"Unexpected argument '{token}'. Put the input maps after --import.");
        }

        if (inputs.Count == 0)
        {
            plan.Errors.Add("Missing --import <map.bsp | folder | @list.txt>.");
            return plan;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string input in inputs)
        {
            plan.RawInputs.Add(input);
            Expand(plan, input, 0, fileExists, directoryExists, enumerateBsps, readListLines, getFullPath, seen);
        }
        return plan;
    }

    private static bool TryTakeValue(string[] args, ref int index, string option, BatchImportPlan plan, out string value)
    {
        value = "";
        if (index + 1 >= args.Length || (args[index + 1] ?? "").StartsWith("--", StringComparison.Ordinal))
        {
            plan.Errors.Add($"Option '{option}' needs a value.");
            return false;
        }
        index++;
        value = args[index] ?? "";
        return true;
    }

    private static void Expand(BatchImportPlan plan, string item, int depth,
        Func<string, bool> fileExists, Func<string, bool> directoryExists, Func<string, bool, IEnumerable<string>> enumerateBsps,
        Func<string, IEnumerable<string>> readListLines, Func<string, string> getFullPath, HashSet<string> seen)
    {
        item = (item ?? "").Trim();
        if (item.Length == 0) return;

        if (item.StartsWith('@'))
        {
            if (depth >= 4)
            {
                plan.Errors.Add("Import list nesting is too deep: " + item);
                return;
            }
            string listPath = item[1..].Trim().Trim('"');
            if (listPath.Length == 0 || !fileExists(listPath))
            {
                plan.Errors.Add($"Import list not found: '{listPath}'.");
                return;
            }
            IEnumerable<string> lines;
            try { lines = readListLines(listPath).ToList(); }
            catch (Exception ex)
            {
                plan.Errors.Add($"Import list '{listPath}' could not be read: {ex.Message}");
                return;
            }
            foreach (string raw in lines)
            {
                string line = (raw ?? "").Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                Expand(plan, line, depth + 1, fileExists, directoryExists, enumerateBsps, readListLines, getFullPath, seen);
            }
            return;
        }

        if (directoryExists(item))
        {
            List<string> files;
            try
            {
                files = enumerateBsps(item, plan.Recursive)
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Select(f => NormalizePath(f, getFullPath))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex)
            {
                plan.Errors.Add($"Folder '{item}' could not be read: {ex.Message}");
                return;
            }
            if (files.Count == 0)
            {
                plan.Errors.Add($"No .bsp files found in folder '{item}'" + (plan.Recursive ? " (recursive)." : "."));
                return;
            }
            foreach (string file in files) AddMap(plan, file, seen);
            return;
        }

        if (fileExists(item))
        {
            AddMap(plan, NormalizePath(item, getFullPath), seen);
            return;
        }

        plan.Errors.Add($"Import path not found: '{item}'.");
    }

    private static string NormalizePath(string path, Func<string, string> getFullPath)
    {
        try { return getFullPath(path); }
        catch { return path; }
    }

    private static void AddMap(BatchImportPlan plan, string path, HashSet<string> seen)
    {
        if (seen.Add(path)) plan.Maps.Add(path);
    }
}

/// <summary>Result of one map in a batch run.</summary>
public sealed class BatchMapSummary
{
    public string Source { get; set; } = "";
    public string Map { get; set; } = "";
    public string Status { get; set; } = "failed";
    public string AddonRoot { get; set; } = "";
    public string Ident { get; set; } = "";
    public bool Exported { get; set; }
    public int Objects { get; set; }
    public int Triangles { get; set; }
    public int ConvertedMaterials { get; set; }
    public int GeneratedMaterials { get; set; }
    public int FallbackMaterials { get; set; }
    public List<string> MissingMaterials { get; set; } = new();
    public List<string> MissingModels { get; set; } = new();
    public int Warnings { get; set; }
    public List<string> Errors { get; set; } = new();
    public double ElapsedSeconds { get; set; }
}

/// <summary>JSON summary of a batch import/export run: one entry per map plus totals.</summary>
public sealed class BatchSummary
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public string OutputDirectory { get; set; } = "";
    public int Total { get; set; }
    public int Succeeded { get; set; }
    public int Failed { get; set; }
    public int TotalObjects { get; set; }
    public int TotalTriangles { get; set; }
    public int TotalWarnings { get; set; }
    public double ElapsedSeconds { get; set; }
    public List<BatchMapSummary> Maps { get; set; } = new();

    public static BatchSummary From(IEnumerable<BatchMapSummary> maps, double elapsedSeconds, string outputDirectory, DateTime? generatedUtc = null)
    {
        var list = maps?.ToList() ?? new List<BatchMapSummary>();
        return new BatchSummary
        {
            GeneratedUtc = generatedUtc ?? DateTime.UtcNow,
            OutputDirectory = outputDirectory ?? "",
            Total = list.Count,
            Succeeded = list.Count(m => string.Equals(m.Status, "ok", StringComparison.OrdinalIgnoreCase)),
            Failed = list.Count(m => !string.Equals(m.Status, "ok", StringComparison.OrdinalIgnoreCase)),
            TotalObjects = list.Sum(m => m.Objects),
            TotalTriangles = list.Sum(m => m.Triangles),
            TotalWarnings = list.Sum(m => m.Warnings),
            ElapsedSeconds = elapsedSeconds,
            Maps = list,
        };
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static BatchSummary FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Batch summary is empty or invalid.");
        try
        {
            return JsonSerializer.Deserialize<BatchSummary>(json, JsonOptions) ?? throw new InvalidDataException("Batch summary is empty or invalid.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Batch summary is empty or invalid.", ex);
        }
    }
}
