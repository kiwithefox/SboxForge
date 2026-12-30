using SboxForge.Source1.Bsp;
using SboxForge.Source1.Vfs;

namespace SboxForge.Source1.Conversion;

/// <summary>Result of mapping one Source asset reference (material/model) to its s&amp;box target path.</summary>
public sealed record AssetResolution(string TargetPath, bool ExistsInVfs, bool UsesFallback, string Message)
{
    /// <summary>Set when the source name was matched to a different VFS material id (name repair).</summary>
    public string RepairedId { get; init; } = "";
    public AssetResolution WithFallback(string fallbackPath, string reason) => new(fallbackPath, false, true, reason);
}

/// <summary>Maps Source material and model names to exported s&amp;box asset paths. SboxExport provides the concrete converter.</summary>
public interface IAssetResolver
{
    AssetResolution ResolveMaterial(string sourceMaterial, string skyName);
    AssetResolution ResolveModel(string sourceModel, int skin);
}

/// <summary>Path-only resolver: maps every material to materials/&lt;id&gt;.vmat and every model to models/&lt;id&gt;.vmdl, checking the VFS.</summary>
public sealed class DefaultAssetResolver : IAssetResolver
{
    public const string FallbackMaterialPath = "materials/sboxforge/fallback.vmat";
    public const string MissingModelPath = "models/sboxforge/missing_model.vmdl";
    public const string FallbackSkyPath = "materials/sboxforge/sky_missing.vmat";

    private readonly VirtualFileSystem? _vfs;

    public DefaultAssetResolver(VirtualFileSystem? vfs = null) => _vfs = vfs;

    public string SkyName { get; set; } = "";

    public AssetResolution ResolveMaterial(string sourceMaterial, string skyName)
    {
        string id = Vmt.VmtLoader.NormalizeMaterialId(sourceMaterial ?? "");
        if (id.Length == 0)
        {
            if (!string.IsNullOrWhiteSpace(skyName))
            {
                string skyId = "skybox/" + skyName.Trim().ToLowerInvariant();
                bool skyExists = _vfs == null || _vfs.Exists("materials/" + skyId + "up.vtf") || _vfs.Exists("materials/" + skyId + "ft.vtf");
                return new AssetResolution("materials/" + skyId + ".vmat", skyExists, !skyExists, skyExists ? "Skybox material" : "Skybox textures missing from VFS");
            }
            return new AssetResolution(FallbackMaterialPath, false, true, "Material name was empty");
        }
        if (id.StartsWith("tools/", StringComparison.Ordinal))
        {
            // Tool textures are generated procedurally by the exporter, so they never need a VMT in the VFS.
            string toolName = id["tools/".Length..].Replace('/', '_');
            if (toolName.Length == 0) toolName = "toolsnodraw";
            return new AssetResolution("materials/sboxforge/tools_" + toolName + ".vmat", true, false, "Generated tool material");
        }
        string vmat = "materials/" + id + ".vmat";
        if (_vfs == null) return new AssetResolution(vmat, true, false, "Path mapping only (no VFS)");
        bool vmt = _vfs.Exists("materials/" + id + ".vmt");
        if (!vmt)
        {
            // BSPs sometimes store truncated material names (e.g. "roof07" for "buildings/roof07");
            // try to match the name against the VFS before giving up.
            string repaired = VfsNameRepair.For(_vfs).RepairVmt(id) ?? "";
            if (repaired.Length > 0)
                return new AssetResolution("materials/" + repaired + ".vmat", true, false, $"VMT found via name repair ('{id}' -> '{repaired}')") { RepairedId = repaired };
            return new AssetResolution(vmat, false, true, "VMT not found in VFS");
        }
        return new AssetResolution(vmat, true, false, "VMT found");
    }

    public AssetResolution ResolveModel(string sourceModel, int skin)
    {
        string id = BspFile.NormalizeMaterialName(sourceModel ?? "");
        if (id.StartsWith("models/", StringComparison.Ordinal)) id = id["models/".Length..];
        if (id.EndsWith(".mdl", StringComparison.Ordinal)) id = id[..^4];
        if (id.Length == 0) return new AssetResolution(MissingModelPath, false, true, "Model name was empty");
        string target = "models/" + id + ".vmdl";
        if (_vfs == null) return new AssetResolution(target, true, false, "Path mapping only (no VFS)");
        bool exists = _vfs.Exists("models/" + id + ".mdl");
        return exists
            ? new AssetResolution(target, true, false, "Model found")
            : new AssetResolution(MissingModelPath, false, true, "MDL not found in VFS");
    }
}
