using System.Globalization;
using System.Numerics;
using System.Text;
using SboxForge.Source1.Models;

namespace SboxForge.SboxExport.Models;

public sealed class ObjModelExport
{
    /// <summary>OBJ material slot names (mat_0, mat_1, ...) in slot order.</summary>
    public List<string> Slots { get; } = new();
    /// <summary>VMAT asset path used by each slot.</summary>
    public List<string> Materials { get; } = new();
    public string ObjText { get; set; } = "";
    public string MtlText { get; set; } = "";
    public int TriangleCount { get; set; }
}

/// <summary>
/// Writes Wavefront OBJ + MTL and a modeldoc30 .vmdl. s&amp;box's ModelDoc compiler does not read GLB; it imports
/// .obj render meshes with per-face material slots remapped to VMAT files. The importer maps OBJ (x, y, z) to engine
/// (z, x, y), so the OBJ writer stores Source (x, y, z) as (y, z, x). That cyclic permutation has determinant +1, which
/// keeps face winding. After the importer's mapping the compiled model is in Source model space (Z up, X forward).
/// </summary>
public static class ObjModelExporter
{
    public const string ModelDocHeader = "<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc30:version{8c2d7a91-9c42-4bf0-883a-5a3b1762d4f1} -->";

    public static string SlotName(int index) => "mat_" + index.ToString(CultureInfo.InvariantCulture);

    private struct Tri
    {
        public Vector3 P0, P1, P2;
        public Vector3 N0, N1, N2;
        public Vector2 U0, U1, U2;
    }

    public static ObjModelExport Export(StudioModel model, Func<string, string> materialResolver, string mtlFileName = "materials.mtl")
    {
        var slotIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var materials = new List<string>();
        var slotTris = new List<List<Tri>>();

        int ResolveSlot(string material)
        {
            string vmat = (materialResolver(material ?? "") ?? "").Trim().Replace('\\', '/').ToLowerInvariant();
            if (vmat.Length == 0) vmat = "materials/sboxforge/fallback.vmat";
            if (!slotIndex.TryGetValue(vmat, out int idx))
            {
                idx = materials.Count;
                slotIndex[vmat] = idx;
                materials.Add(vmat);
                slotTris.Add(new List<Tri>());
            }
            return idx;
        }

        foreach (var part in model.BodyParts)
        {
            foreach (var mesh in part.Meshes)
            {
                if (mesh.Vertices.Count == 0 || mesh.Indices.Count < 3) continue;
                var verts = mesh.Vertices;
                var indices = mesh.Indices;
                int slot = ResolveSlot(mesh.Material);
                var tris = slotTris[slot];
                for (int i = 0; i + 2 < indices.Count; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    if (a < 0 || b < 0 || c < 0 || a >= verts.Count || b >= verts.Count || c >= verts.Count) continue;
                    if (a == b || b == c || a == c) continue;
                    // Source triangles wind clockwise; OBJ faces wind counter-clockwise, so swap the last two corners.
                    var v0 = verts[a];
                    var v1 = verts[c];
                    var v2 = verts[b];
                    Vector3 faceNormal = Vector3.Cross(v1.Position - v0.Position, v2.Position - v0.Position);
                    if (faceNormal.LengthSquared() > 1e-20f) faceNormal = Vector3.Normalize(faceNormal);
                    else faceNormal = Vector3.UnitZ;
                    tris.Add(new Tri
                    {
                        P0 = v0.Position, P1 = v1.Position, P2 = v2.Position,
                        N0 = SafeNormal(v0.Normal, faceNormal), N1 = SafeNormal(v1.Normal, faceNormal), N2 = SafeNormal(v2.Normal, faceNormal),
                        U0 = v0.Uv, U1 = v1.Uv, U2 = v2.Uv,
                    });
                }
            }
        }

        return Build(slotTris, materials, "Exported by SboxForge from " + (model.SourcePath ?? model.Name ?? "model"), mtlFileName);
    }

    public static ObjModelExport CreatePlaceholder(Func<string, string>? materialResolver = null, string mtlFileName = "materials.mtl")
    {
        const float h = 16f;
        string vmat = (materialResolver?.Invoke("sboxforge/fallback") ?? "").Trim();
        if (vmat.Length == 0) vmat = "materials/sboxforge/fallback.vmat";
        var materials = new List<string> { vmat };
        var tris = new List<Tri>();
        // Six outward-facing quads (counter-clockwise seen from outside), Z-up.
        (Vector3 P, Vector3 N)[] corners =
        {
            // +X
            (new(h,-h,-h), new(1,0,0)), (new(h,h,-h), new(1,0,0)), (new(h,h,h), new(1,0,0)), (new(h,-h,h), new(1,0,0)),
            // -X
            (new(-h,h,-h), new(-1,0,0)), (new(-h,-h,-h), new(-1,0,0)), (new(-h,-h,h), new(-1,0,0)), (new(-h,h,h), new(-1,0,0)),
            // +Y
            (new(h,h,-h), new(0,1,0)), (new(-h,h,-h), new(0,1,0)), (new(-h,h,h), new(0,1,0)), (new(h,h,h), new(0,1,0)),
            // -Y
            (new(-h,-h,-h), new(0,-1,0)), (new(h,-h,-h), new(0,-1,0)), (new(h,-h,h), new(0,-1,0)), (new(-h,-h,h), new(0,-1,0)),
            // +Z
            (new(-h,-h,h), new(0,0,1)), (new(h,-h,h), new(0,0,1)), (new(h,h,h), new(0,0,1)), (new(-h,h,h), new(0,0,1)),
            // -Z
            (new(-h,h,-h), new(0,0,-1)), (new(h,h,-h), new(0,0,-1)), (new(h,-h,-h), new(0,0,-1)), (new(-h,-h,-h), new(0,0,-1)),
        };
        Vector2[] uvs = { new(0, 1), new(1, 1), new(1, 0), new(0, 0) };
        for (int f = 0; f < 6; f++)
        {
            var q = corners[(f * 4)..(f * 4 + 4)];
            for (int t = 0; t < 2; t++)
            {
                int i0 = 0, i1 = t == 0 ? 1 : 2, i2 = t == 0 ? 2 : 3;
                tris.Add(new Tri
                {
                    P0 = q[i0].P, P1 = q[i1].P, P2 = q[i2].P,
                    N0 = q[i0].N, N1 = q[i1].N, N2 = q[i2].N,
                    U0 = uvs[i0], U1 = uvs[i1], U2 = uvs[i2],
                });
            }
        }
        var slotTris = new List<List<Tri>> { tris };
        return Build(slotTris, materials, "SboxForge placeholder model", mtlFileName);
    }

    private static Vector3 SafeNormal(Vector3 n, Vector3 fallback)
    {
        if (!float.IsFinite(n.X) || !float.IsFinite(n.Y) || !float.IsFinite(n.Z)) return fallback;
        return n.LengthSquared() < 1e-12f ? fallback : Vector3.Normalize(n);
    }

    private static ObjModelExport Build(List<List<Tri>> slotTris, List<string> materials, string comment, string mtlFileName)
    {
        var export = new ObjModelExport { ObjText = "", MtlText = "" };
        var obj = new StringBuilder(1 << 16);
        var mtl = new StringBuilder(1024);
        obj.Append("# ").Append(comment.Replace('\r', ' ').Replace('\n', ' ')).Append('\n');
        obj.Append("mtllib ").Append(mtlFileName).Append('\n');
        mtl.Append("# SboxForge materials\n");
        int nextIndex = 1;
        for (int slot = 0; slot < materials.Count; slot++)
        {
            string name = SlotName(slot);
            export.Slots.Add(name);
            export.Materials.Add(materials[slot]);
            mtl.Append("newmtl ").Append(name).Append('\n');
            mtl.Append("Kd 1 1 1\n");
            var tris = slotTris[slot];
            if (tris.Count == 0) continue;
            obj.Append("o ").Append(name).Append('\n');
            obj.Append("usemtl ").Append(name).Append('\n');
            foreach (var tri in tris)
            {
                AppendCorner(obj, "v ", ToObjAxis(tri.P0));
                AppendCorner(obj, "v ", ToObjAxis(tri.P1));
                AppendCorner(obj, "v ", ToObjAxis(tri.P2));
                AppendCorner(obj, "vt ", tri.U0);
                AppendCorner(obj, "vt ", tri.U1);
                AppendCorner(obj, "vt ", tri.U2);
                AppendCorner(obj, "vn ", ToObjAxis(tri.N0));
                AppendCorner(obj, "vn ", ToObjAxis(tri.N1));
                AppendCorner(obj, "vn ", ToObjAxis(tri.N2));
                obj.Append("f ")
                   .Append(nextIndex).Append('/').Append(nextIndex).Append('/').Append(nextIndex).Append(' ')
                   .Append(nextIndex + 1).Append('/').Append(nextIndex + 1).Append('/').Append(nextIndex + 1).Append(' ')
                   .Append(nextIndex + 2).Append('/').Append(nextIndex + 2).Append('/').Append(nextIndex + 2).Append('\n');
                nextIndex += 3;
            }
            export.TriangleCount += tris.Count;
        }
        export.ObjText = obj.ToString();
        export.MtlText = mtl.ToString();
        return export;
    }

    private static string F(float v) => float.IsFinite(v) ? v.ToString("0.######", CultureInfo.InvariantCulture) : "0";

    /// <summary>Source model-space vector to the axis order s&amp;box's OBJ importer expects (see class remarks).</summary>
    private static Vector3 ToObjAxis(Vector3 v) => new(v.Y, v.Z, v.X);

    private static void AppendCorner(StringBuilder sb, string prefix, Vector3 v)
    {
        sb.Append(prefix).Append(F(v.X)).Append(' ').Append(F(v.Y)).Append(' ').Append(F(v.Z)).Append('\n');
    }

    private static void AppendCorner(StringBuilder sb, string prefix, Vector2 v)
    {
        sb.Append(prefix).Append(F(v.X)).Append(' ').Append(F(v.Y)).Append('\n');
    }

    private static string K(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", " ");

    /// <summary>Builds the modeldoc30 .vmdl text for an OBJ export.</summary>
    public static string WriteVmdl(ObjModelExport export, string modelId, string objAssetPath, string? displayName = null, float mass = 0f)
    {
        string name = displayName ?? "";
        if (name.Length == 0)
        {
            string leaf = modelId;
            int slash = leaf.LastIndexOf('/');
            if (slash >= 0) leaf = leaf[(slash + 1)..];
            name = leaf.Length > 0 ? leaf : "model";
        }
        var sb = new StringBuilder(2048);
        sb.AppendLine(ModelDocHeader);
        sb.AppendLine("{");
        sb.AppendLine("\trootNode = {");
        sb.AppendLine("\t\t_class = \"RootNode\"");
        sb.AppendLine("\t\tchildren = [");
        sb.AppendLine("\t\t\t{ _class = \"MaterialGroupList\" children = [");
        sb.Append("\t\t\t\t{ _class = \"DefaultMaterialGroup\" remaps = [");
        if (export.Slots.Count == 0)
        {
            sb.AppendLine(" ] use_global_default = true global_default_material = \"materials/sboxforge/fallback.vmat\" },");
        }
        else
        {
            sb.AppendLine();
            for (int i = 0; i < export.Slots.Count; i++)
                sb.AppendLine($"\t\t\t\t\t{{ from = \"{K(export.Slots[i])}\" to = \"{K(export.Materials[i])}\" }},");
            sb.AppendLine("\t\t\t\t] use_global_default = false global_default_material = \"\" },");
        }
        sb.AppendLine("\t\t\t] },");
        sb.AppendLine("\t\t\t{ _class = \"RenderMeshList\" children = [");
        sb.AppendLine($"\t\t\t\t{{ _class = \"RenderMeshFile\" name = \"{K(name)}\" filename = \"{K(objAssetPath)}\"");
        sb.AppendLine("\t\t\t\t  import_translation = [ 0, 0, 0 ] import_rotation = [ 0, 0, 0 ] import_scale = 1.0");
        sb.AppendLine("\t\t\t\t  align_origin_x_type = \"None\" align_origin_y_type = \"None\" align_origin_z_type = \"None\"");
        sb.AppendLine("\t\t\t\t  parent_bone = \"\" import_filter = { exclude_by_default = false exception_list = [] } },");
        sb.AppendLine("\t\t\t] },");
        sb.AppendLine("\t\t\t{ _class = \"PhysicsShapeList\" children = [");
        sb.AppendLine("\t\t\t\t{ _class = \"PhysicsHullFromRender\" parent_bone = \"\" surface_prop = \"default\" collision_tags = \"solid\"");
        sb.AppendLine("\t\t\t\t  faceMergeAngle = 25.0 maxHullVertices = 0 hull_mode = \"HullPerMesh\" },");
        sb.AppendLine("\t\t\t] },");
        sb.AppendLine("\t\t\t{ _class = \"PhysicsBodyMarkupList\" children = [");
        sb.AppendLine($"\t\t\t\t{{ _class = \"PhysicsBodyMarkup\" target_body = \"\" mass_override = {F(mass)} inertia_scale = 1.0");
        sb.AppendLine("\t\t\t\t  linear_damping = 0.0 angular_damping = 0.0 use_mass_center_override = false mass_center_override = [ 0, 0, 0 ] gravity_scale = 1.0 },");
        sb.AppendLine("\t\t\t] },");
        sb.AppendLine("\t\t]");
        sb.AppendLine("\t\tmodel_archetype = \"\" primary_associated_entity = \"\" anim_graph_name = \"\" base_model_name = \"\"");
        sb.AppendLine("\t}");
        sb.AppendLine("}");
        return sb.ToString();
    }
}
