using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Mesh;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;

namespace SboxForge.SboxExport.Materials;

public enum MaterialAuditState
{
    /// <summary>The VMT and its colour texture were found (or the material has no colour texture by design).</summary>
    Ok,
    /// <summary>The VMT exists but the colour texture it points at is missing.</summary>
    MissingTexture,
    /// <summary>No VMT was found in the mounted content.</summary>
    MissingVmt,
    /// <summary>Built-in material: flat colour repair, tool material or generated SboxForge material.</summary>
    BuiltIn,
}

public sealed class MaterialAuditEntry
{
    /// <summary>Source material id, for example "wall/wall", "tools/toolstrigger" or "sboxforge/flat_ff8800".</summary>
    public string Material { get; set; } = "";
    public MaterialAuditState State { get; set; }
    public int FaceCount { get; set; }
    public int ObjectCount { get; set; }
    public string Detail { get; set; } = "";
    public bool IsFlat => MaterialAudit.IsFlatColorId(Material);
}

public sealed class MaterialAuditReport
{
    public List<MaterialAuditEntry> Entries { get; } = new();
    public int OkCount => Entries.Count(e => e.State == MaterialAuditState.Ok);
    public int MissingVmtCount => Entries.Count(e => e.State == MaterialAuditState.MissingVmt);
    public int MissingTextureCount => Entries.Count(e => e.State == MaterialAuditState.MissingTexture);
    public int BuiltInCount => Entries.Count(e => e.State == MaterialAuditState.BuiltIn);
    public int MissingCount => MissingVmtCount + MissingTextureCount;
}

/// <summary>
/// Audits the materials a map uses, lists candidate replacement materials from mounted content, and remaps one
/// material to another across the document. Flat colour repairs use the built-in id "sboxforge/flat_&lt;rrggbb&gt;".
/// </summary>
public static class MaterialAudit
{
    public const string FlatColorPrefix = "sboxforge/flat_";

    // ------------------------------------------------------------------ material ids

    /// <summary>Normalizes a mesh material path or a source material key to the source id used by the exporter.</summary>
    public static string ToSourceId(string? material)
    {
        if (string.IsNullOrWhiteSpace(material)) return "";
        string s = material.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("models/", StringComparison.Ordinal) || s.EndsWith(".mdl", StringComparison.Ordinal)) return "";
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vmat", StringComparison.Ordinal)) s = s[..^5];
        else if (s.EndsWith(".vmt", StringComparison.Ordinal)) s = s[..^4];
        s = s.Trim();
        if (s.Length == 0) return "";
        // The exporter writes tool materials as materials/sboxforge/tools_<name>.vmat.
        if (s.StartsWith("sboxforge/tools_", StringComparison.Ordinal)) return "tools/" + s["sboxforge/tools_".Length..];
        return s;
    }

    public static string FlatColorId(byte r, byte g, byte b) => $"{FlatColorPrefix}{r:x2}{g:x2}{b:x2}";

    /// <summary>Flat colour id from a colour whose components are 0..1 (for example a theme-independent Vector4).</summary>
    public static string FlatColorId(Vector4 color) => FlatColorId(UnitToByte(color.X), UnitToByte(color.Y), UnitToByte(color.Z));

    public static bool TryParseFlatColor(string? id, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (string.IsNullOrWhiteSpace(id)) return false;
        string s = id.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("materials/", StringComparison.Ordinal)) s = s["materials/".Length..];
        if (s.EndsWith(".vmat", StringComparison.Ordinal)) s = s[..^5];
        else if (s.EndsWith(".vmt", StringComparison.Ordinal)) s = s[..^4];
        if (!s.StartsWith(FlatColorPrefix, StringComparison.Ordinal)) return false;
        string hex = s[FlatColorPrefix.Length..];
        if (hex.Length != 6) return false;
        foreach (char c in hex)
            if (!Uri.IsHexDigit(c)) return false;
        r = Convert.ToByte(hex[..2], 16);
        g = Convert.ToByte(hex.Substring(2, 2), 16);
        b = Convert.ToByte(hex.Substring(4, 2), 16);
        return true;
    }

    public static bool IsFlatColorId(string? id) => TryParseFlatColor(id, out _, out _, out _);

    /// <summary>Returns the six hex digits of a flat colour id, or an empty string for any other id.</summary>
    public static string FlatColorHex(string? id) => TryParseFlatColor(id, out byte r, out byte g, out byte b) ? $"{r:x2}{g:x2}{b:x2}" : "";

    private static byte UnitToByte(float v) => (byte)System.Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    // ------------------------------------------------------------------ usage helpers

    /// <summary>True when any face or the source material key of the object uses the given material.</summary>
    public static bool ObjectUsesMaterial(MapObject o, string material)
    {
        string fromId = ToSourceId(material);
        if (fromId.Length == 0) return false;
        var mats = o.Mesh.Materials;
        var faces = o.Mesh.Faces;
        if (mats.Count > 0 && faces.Count > 0)
        {
            for (int f = 0; f < faces.Count; f++)
            {
                int mi = faces[f].Material;
                if ((uint)mi >= (uint)mats.Count) continue;
                if (EqualsId(mats[mi], fromId)) return true;
            }
        }
        return EqualsId(o.SourceMaterial, fromId);
    }

    private static bool EqualsId(string? material, string sourceId) =>
        string.Equals(ToSourceId(material), sourceId, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ audit

    /// <summary>
    /// Lists every material the document actually uses, with its state against the mounted content. A caller that
    /// audits the same VFS many times can pass a state cache keyed by material id to skip repeated VMT lookups;
    /// the cache must be dropped when the VFS changes.
    /// </summary>
    public static MaterialAuditReport Audit(MapDocument doc, VirtualFileSystem? vfs,
        Dictionary<string, (MaterialAuditState State, string Detail)>? stateCache = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var report = new MaterialAuditReport();
        var faceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var objectSets = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);

        foreach (var o in doc.Objects)
        {
            var mats = o.Mesh.Materials;
            var faces = o.Mesh.Faces;
            if (mats.Count > 0 && faces.Count > 0)
            {
                var perIndex = new int[mats.Count];
                for (int f = 0; f < faces.Count; f++)
                {
                    int mi = faces[f].Material;
                    if ((uint)mi < (uint)mats.Count) perIndex[mi]++;
                }
                for (int i = 0; i < mats.Count; i++)
                {
                    if (perIndex[i] == 0) continue;
                    string id = ToSourceId(mats[i]);
                    if (id.Length == 0) continue;
                    faceCounts[id] = faceCounts.GetValueOrDefault(id) + perIndex[i];
                    AddObject(objectSets, id, o.Id);
                    faceCounts.TryAdd(id, 0);
                }
            }
            string sourceId = ToSourceId(o.SourceMaterial);
            if (sourceId.Length > 0)
            {
                AddObject(objectSets, sourceId, o.Id);
                faceCounts.TryAdd(sourceId, 0);
            }
        }

        stateCache ??= new Dictionary<string, (MaterialAuditState State, string Detail)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in objectSets)
        {
            if (!stateCache.TryGetValue(kv.Key, out var info))
            {
                info = Classify(kv.Key, vfs);
                stateCache[kv.Key] = info;
            }
            report.Entries.Add(new MaterialAuditEntry
            {
                Material = kv.Key,
                State = info.State,
                Detail = info.Detail,
                FaceCount = faceCounts.GetValueOrDefault(kv.Key),
                ObjectCount = kv.Value.Count,
            });
        }
        report.Entries.Sort(CompareEntries);
        return report;
    }

    private static void AddObject(Dictionary<string, HashSet<Guid>> map, string id, Guid objectId)
    {
        if (!map.TryGetValue(id, out var set)) { set = new HashSet<Guid>(); map[id] = set; }
        set.Add(objectId);
    }

    private static int StateOrder(MaterialAuditState state) => state switch
    {
        MaterialAuditState.MissingVmt => 0,
        MaterialAuditState.MissingTexture => 1,
        MaterialAuditState.Ok => 2,
        _ => 3,
    };

    private static int CompareEntries(MaterialAuditEntry a, MaterialAuditEntry b)
    {
        int c = StateOrder(a.State).CompareTo(StateOrder(b.State));
        if (c != 0) return c;
        // Most-used missing materials first inside a state group, built-in materials alphabetically.
        int ua = a.FaceCount + a.ObjectCount, ub = b.FaceCount + b.ObjectCount;
        c = ub.CompareTo(ua);
        if (c != 0) return c;
        return string.Compare(a.Material, b.Material, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Decides the audit state of one material id against the mounted content.</summary>
    public static (MaterialAuditState State, string Detail) Classify(string material, VirtualFileSystem? vfs)
    {
        string id = ToSourceId(material);
        if (id.Length == 0) return (MaterialAuditState.BuiltIn, "Not a material");
        if (TryParseFlatColor(id, out byte r, out byte g, out byte b))
            return (MaterialAuditState.BuiltIn, $"Flat colour #{r:x2}{g:x2}{b:x2} (exported as a solid colour material)");
        if (id.StartsWith("tools/", StringComparison.Ordinal))
            return (MaterialAuditState.BuiltIn, "Tool material (generated)");
        if (id.StartsWith("sboxforge/", StringComparison.Ordinal))
            return (MaterialAuditState.BuiltIn, "Generated SboxForge material");
        if (vfs == null)
            return (MaterialAuditState.MissingVmt, "No content is mounted");

        VmtMaterial? vmt;
        try { vmt = VmtLoader.Load(vfs, id); }
        catch { vmt = null; }
        if (vmt == null)
            return (MaterialAuditState.MissingVmt, "VMT not found in mounted content");

        string shader = (vmt.ShaderName ?? "").Trim().ToLowerInvariant();
        string? baseRef = vmt.Get("$basetexture") ?? vmt.Get("$hdrbasetexture") ?? vmt.Get("$hdrcompressedtexture");
        if (string.IsNullOrWhiteSpace(baseRef))
        {
            if (shader == "water") return (MaterialAuditState.Ok, "Water material (no colour texture needed)");
            if (shader == "refract") return (MaterialAuditState.Ok, "Refract material (no colour texture needed)");
            return (MaterialAuditState.MissingTexture, "The VMT has no $basetexture");
        }
        if (baseRef.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase))
            return (MaterialAuditState.Ok, "Runtime render target (a stand-in is generated on export)");
        RgbaImage? image;
        try { image = VmtLoader.TryLoadTexture(vfs, baseRef!); }
        catch { image = null; }
        if (image == null)
            return (MaterialAuditState.MissingTexture, $"Texture '{baseRef}' not found");
        return (MaterialAuditState.Ok, "VMT and colour texture found");
    }

    // ------------------------------------------------------------------ replacement candidates

    /// <summary>Material ids (materials/&lt;id&gt;.vmt) available in the VFS, filtered by a substring and sorted by name.</summary>
    public static List<string> ListAvailableMaterials(VirtualFileSystem? vfs, string? filter = null, int max = 200)
    {
        var result = new List<string>();
        if (vfs == null || max <= 0) return result;
        string needle = (filter ?? "").Trim().ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in vfs.EnumerateAllFiles("materials/", ".vmt"))
            {
                if (file.Length <= "materials/.vmt".Length) continue;
                string id = file["materials/".Length..^4];
                if (id.Length == 0) continue;
                if (id.StartsWith("sboxforge/", StringComparison.OrdinalIgnoreCase) || id.StartsWith("skybox/", StringComparison.OrdinalIgnoreCase)) continue;
                if (needle.Length > 0 && !id.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(id)) result.Add(id);
            }
        }
        catch
        {
            // An unreadable layer should not break the picker; return whatever was found so far.
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        if (result.Count > max) result.RemoveRange(max, result.Count - max);
        return result;
    }

    // ------------------------------------------------------------------ repair

    /// <summary>
    /// Remaps one material to another in every object that uses it: face material entries in the mesh palette and
    /// the object's source material key. Affected meshes are replaced by fresh clones, so an undo snapshot taken
    /// before this call still holds the original meshes. Returns the number of objects and faces changed.
    /// </summary>
    public static (int Objects, int Faces) ApplyRepair(MapDocument doc, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(doc);
        string fromId = ToSourceId(from);
        string toId = ToSourceId(to);
        if (fromId.Length == 0 || toId.Length == 0 || string.Equals(fromId, toId, StringComparison.OrdinalIgnoreCase)) return (0, 0);

        bool isFlat = IsFlatColorId(toId);
        string meshTarget = HalfEdgeMesh.NormalizeMaterialName(toId);
        int objects = 0, faces = 0;

        foreach (var o in doc.Objects)
        {
            var mats = o.Mesh.Materials;
            var srcFaces = o.Mesh.Faces;
            bool meshUses = false;
            if (mats.Count > 0 && srcFaces.Count > 0)
            {
                for (int f = 0; f < srcFaces.Count; f++)
                {
                    int mi = srcFaces[f].Material;
                    if ((uint)mi >= (uint)mats.Count) continue;
                    if (EqualsId(mats[mi], fromId)) { meshUses = true; break; }
                }
            }
            bool sourceUses = EqualsId(o.SourceMaterial, fromId);
            if (!meshUses && !sourceUses) continue;

            int changedFaces = 0;
            if (meshUses)
            {
                // Clone before editing: snapshots share mesh references, so an in-place edit would corrupt undo.
                var mesh = o.Mesh.Clone();
                for (int i = 0; i < mesh.Materials.Count; i++)
                {
                    if (!EqualsId(mesh.Materials[i], fromId)) continue;
                    mesh.Materials[i] = meshTarget;
                    for (int f = 0; f < mesh.Faces.Count; f++)
                        if (mesh.Faces[f].Material == i) changedFaces++;
                }
                // The palette was edited after the clone built its lookup table; copy through ReplaceWith to rebuild it.
                var clean = new HalfEdgeMesh { Name = mesh.Name };
                clean.ReplaceWith(mesh);
                o.Mesh = clean;
            }

            if (sourceUses) o.SourceMaterial = toId;
            // The exporter collects materials from mesh paths and from the source material key. Mesh paths under
            // sboxforge/ are not turned back into source ids there, so a flat colour also goes into the source key.
            else if (isFlat && changedFaces > 0) o.SourceMaterial = toId;

            objects++;
            faces += changedFaces;
        }
        return (objects, faces);
    }
}
