using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SboxForge.Source1.Models;

namespace SboxForge.SboxExport.Models;

public sealed record GlbMaterialInfo(string MaterialId, byte[]? ColorPng = null, byte[]? NormalPng = null, float Metallic = 0f, float Roughness = 0.85f, bool DoubleSided = true, string? AlphaMode = null);

/// <summary>Writes binary glTF 2.0 (.glb) files from extracted StudioMDL models, converting Source Z-up to glTF Y-up.</summary>
public static class GlbExporter
{
    public const int Magic = 0x46546C67;

    /// <summary>Converts a Source (Z-up) vector to glTF (Y-up): (x, y, z) → (x, z, -y).</summary>
    public static Vector3 ToGltf(Vector3 v) => new(v.X, v.Z, -v.Y);

    public static byte[] Export(StudioModel model, Func<string, GlbMaterialInfo>? materialResolver = null)
    {
        var builder = new Builder();
        foreach (var part in model.BodyParts)
        {
            foreach (var mesh in part.Meshes)
            {
                if (mesh.Vertices.Count == 0 || mesh.Indices.Count < 3) continue;
                int vertexCount = mesh.Vertices.Count;
                var positions = new float[vertexCount * 3];
                var normals = new float[vertexCount * 3];
                var uvs = new float[vertexCount * 2];
                for (int i = 0; i < vertexCount; i++)
                {
                    var v = mesh.Vertices[i];
                    var p = ToGltf(v.Position);
                    var n = ToGltf(v.Normal);
                    if (n.LengthSquared() < 1e-12f) n = Vector3.UnitY;
                    n = Vector3.Normalize(n);
                    positions[i * 3] = p.X; positions[i * 3 + 1] = p.Y; positions[i * 3 + 2] = p.Z;
                    normals[i * 3] = n.X; normals[i * 3 + 1] = n.Y; normals[i * 3 + 2] = n.Z;
                    uvs[i * 2] = v.Uv.X;
                    uvs[i * 2 + 1] = v.Uv.Y;
                }
                // Source triangles are clockwise; glTF requires counter-clockwise. The (x,z,-y) map is a proper rotation, so swap two indices.
                var indices = new uint[mesh.Indices.Count];
                for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
                {
                    uint a = (uint)mesh.Indices[i], b = (uint)mesh.Indices[i + 1], c = (uint)mesh.Indices[i + 2];
                    indices[i] = a; indices[i + 1] = c; indices[i + 2] = b;
                }
                var info = materialResolver?.Invoke(mesh.Material) ?? new GlbMaterialInfo(string.IsNullOrEmpty(mesh.Material) ? "sboxforge/fallback" : mesh.Material);
                int materialIndex = builder.GetMaterial(info);
                builder.AddPrimitive(positions, normals, uvs, indices, materialIndex);
            }
        }
        if (builder.PrimitiveCount == 0)
        {
            // Keep the model loadable even when the StudioMDL had no strip geometry.
            return CreatePlaceholder(model.Name);
        }
        return builder.Build(string.IsNullOrWhiteSpace(model.Name) ? "model" : model.Name);
    }

    public static byte[] CreatePlaceholder(string label = "missing_model")
    {
        var builder = new Builder();
        const float h = 12f, z0 = 0f, z1 = 24f;
        var corners = new (Vector3 P, Vector3 N, Vector2 Uv)[]
        {
            // +X
            (new(h,0,z0), new(1,0,0), new(0,1)), (new(h,0,z1), new(1,0,0), new(0,0)), (new(h,h,z1), new(1,0,0), new(1,0)), (new(h,h,z0), new(1,0,0), new(1,1)),
            // -X
            (new(-h,0,z1), new(-1,0,0), new(0,1)), (new(-h,0,z0), new(-1,0,0), new(0,0)), (new(-h,h,z0), new(-1,0,0), new(1,0)), (new(-h,h,z1), new(-1,0,0), new(1,1)),
            // +Y
            (new(h,h,z1), new(0,1,0), new(0,1)), (new(-h,h,z1), new(0,1,0), new(0,0)), (new(-h,h,z0), new(0,1,0), new(1,0)), (new(h,h,z0), new(0,1,0), new(1,1)),
            // -Y
            (new(-h,0,z1), new(0,-1,0), new(0,1)), (new(h,0,z1), new(0,-1,0), new(0,0)), (new(h,0,z0), new(0,-1,0), new(1,0)), (new(-h,0,z0), new(0,-1,0), new(1,1)),
            // +Z
            (new(-h,0,z1), new(0,0,1), new(0,1)), (new(h,0,z1), new(0,0,1), new(0,0)), (new(h,h,z1), new(0,0,1), new(1,0)), (new(-h,h,z1), new(0,0,1), new(1,1)),
            // -Z
            (new(-h,h,z0), new(0,0,-1), new(0,1)), (new(h,h,z0), new(0,0,-1), new(0,0)), (new(h,0,z0), new(0,0,-1), new(1,0)), (new(-h,0,z0), new(0,0,-1), new(1,1)),
        };
        var positions = new float[24 * 3];
        var normals = new float[24 * 3];
        var uvs = new float[24 * 2];
        for (int i = 0; i < 24; i++)
        {
            var p = ToGltf(corners[i].P); var n = ToGltf(corners[i].N);
            positions[i * 3] = p.X; positions[i * 3 + 1] = p.Y; positions[i * 3 + 2] = p.Z;
            normals[i * 3] = n.X; normals[i * 3 + 1] = n.Y; normals[i * 3 + 2] = n.Z;
            uvs[i * 2] = corners[i].Uv.X; uvs[i * 2 + 1] = corners[i].Uv.Y;
        }
        var indices = new uint[36];
        for (int f = 0; f < 6; f++)
        {
            uint o = (uint)(f * 4);
            int k = f * 6;
            indices[k] = o; indices[k + 1] = o + 1; indices[k + 2] = o + 2;
            indices[k + 3] = o; indices[k + 4] = o + 2; indices[k + 5] = o + 3;
        }
        int mat = builder.GetMaterial(new GlbMaterialInfo("sboxforge/fallback"));
        builder.AddPrimitive(positions, normals, uvs, indices, mat);
        var bytes = builder.Build(label);
        return bytes;
    }

    private sealed class Builder
    {
        private readonly List<byte> _bin = new();
        private readonly List<Dictionary<string, object?>> _views = new();
        private readonly List<Dictionary<string, object?>> _accessors = new();
        private readonly List<Dictionary<string, object?>> _materials = new();
        private readonly List<Dictionary<string, object?>> _images = new();
        private readonly List<Dictionary<string, object?>> _textures = new();
        private readonly List<Dictionary<string, object?>> _primitives = new();
        private readonly Dictionary<string, int> _materialLookup = new(StringComparer.OrdinalIgnoreCase);
        private static readonly JsonSerializerOptions JsonOptions = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        public int PrimitiveCount => _primitives.Count;

        public int GetMaterial(GlbMaterialInfo info)
        {
            if (_materialLookup.TryGetValue(info.MaterialId ?? "", out int existing)) return existing;
            var pbr = new Dictionary<string, object?>
            {
                ["baseColorFactor"] = new[] { 1f, 1f, 1f, 1f },
                ["metallicFactor"] = info.Metallic,
                ["roughnessFactor"] = info.Roughness,
            };
            if (info.ColorPng is { Length: > 0 })
            {
                int img = AddImage(info.MaterialId + "_color", info.ColorPng);
                pbr["baseColorTexture"] = new Dictionary<string, object?> { ["index"] = img };
            }
            var mat = new Dictionary<string, object?>
            {
                ["name"] = info.MaterialId,
                ["pbrMetallicRoughness"] = pbr,
                ["doubleSided"] = info.DoubleSided,
            };
            if (info.NormalPng is { Length: > 0 })
            {
                int nimg = AddImage(info.MaterialId + "_normal", info.NormalPng);
                mat["normalTexture"] = new Dictionary<string, object?> { ["index"] = nimg };
            }
            if (!string.IsNullOrEmpty(info.AlphaMode)) mat["alphaMode"] = info.AlphaMode;
            int index = _materials.Count;
            _materials.Add(mat);
            _materialLookup[info.MaterialId ?? ""] = index;
            return index;
        }

        private int AddImage(string name, byte[] png)
        {
            int view = AddView(png, null);
            _images.Add(new Dictionary<string, object?> { ["bufferView"] = view, ["mimeType"] = "image/png", ["name"] = name });
            _textures.Add(new Dictionary<string, object?> { ["source"] = _images.Count - 1, ["sampler"] = 0 });
            return _textures.Count - 1;
        }

        private int AddView(byte[] data, int? target)
        {
            Align(4);
            int offset = _bin.Count;
            _bin.AddRange(data);
            var view = new Dictionary<string, object?> { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = data.Length };
            if (target.HasValue) view["target"] = target.Value;
            _views.Add(view);
            return _views.Count - 1;
        }

        private void Align(int alignment)
        {
            while (_bin.Count % alignment != 0) _bin.Add(0);
        }

        public void AddPrimitive(float[] positions, float[] normals, float[] uvs, uint[] indices, int materialIndex)
        {
            int vertexCount = positions.Length / 3;
            var posBytes = new byte[positions.Length * 4];
            Buffer.BlockCopy(positions, 0, posBytes, 0, posBytes.Length);
            var nrmBytes = new byte[normals.Length * 4];
            Buffer.BlockCopy(normals, 0, nrmBytes, 0, nrmBytes.Length);
            var uvBytes = new byte[uvs.Length * 4];
            Buffer.BlockCopy(uvs, 0, uvBytes, 0, uvBytes.Length);
            var idxBytes = new byte[indices.Length * 4];
            for (int i = 0; i < indices.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(idxBytes.AsSpan(i * 4, 4), indices[i]);

            var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
            var max = new[] { float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < vertexCount; i++)
            {
                for (int c = 0; c < 3; c++)
                {
                    float v = positions[i * 3 + c];
                    if (v < min[c]) min[c] = v;
                    if (v > max[c]) max[c] = v;
                }
            }
            int posAccessor = AddAccessor(AddView(posBytes, 34962), 5126, vertexCount, "VEC3", min, max);
            int nrmAccessor = AddAccessor(AddView(nrmBytes, 34962), 5126, vertexCount, "VEC3", null, null);
            int uvAccessor = AddAccessor(AddView(uvBytes, 34962), 5126, vertexCount, "VEC2", null, null);
            int idxAccessor = AddAccessor(AddView(idxBytes, 34963), 5125, indices.Length, "SCALAR", null, null);
            _primitives.Add(new Dictionary<string, object?>
            {
                ["attributes"] = new Dictionary<string, object?> { ["POSITION"] = posAccessor, ["NORMAL"] = nrmAccessor, ["TEXCOORD_0"] = uvAccessor },
                ["indices"] = idxAccessor,
                ["material"] = materialIndex,
                ["mode"] = 4,
            });
        }

        private int AddAccessor(int view, int componentType, int count, string type, float[]? min, float[]? max)
        {
            var accessor = new Dictionary<string, object?>
            {
                ["bufferView"] = view, ["componentType"] = componentType, ["count"] = count, ["type"] = type,
            };
            if (min != null) accessor["min"] = min;
            if (max != null) accessor["max"] = max;
            _accessors.Add(accessor);
            return _accessors.Count - 1;
        }

        public byte[] Build(string name)
        {
            Align(4);
            int binLength = _bin.Count;
            var root = new Dictionary<string, object?>
            {
                ["asset"] = new Dictionary<string, object?> { ["version"] = "2.0", ["generator"] = "SboxForge 1.0" },
                ["scene"] = 0,
                ["scenes"] = new[] { new Dictionary<string, object?> { ["name"] = name, ["nodes"] = new[] { 0 } } },
                ["nodes"] = new[] { new Dictionary<string, object?> { ["name"] = name, ["mesh"] = 0 } },
                ["meshes"] = new[] { new Dictionary<string, object?> { ["name"] = name, ["primitives"] = _primitives } },
                ["materials"] = _materials,
                ["textures"] = _textures,
                ["images"] = _images,
                ["samplers"] = new[] { new Dictionary<string, object?> { ["magFilter"] = 9729, ["minFilter"] = 9987, ["wrapS"] = 10497, ["wrapT"] = 10497 } },
                ["accessors"] = _accessors,
                ["bufferViews"] = _views,
                ["buffers"] = new[] { new Dictionary<string, object?> { ["byteLength"] = binLength } },
            };
            // Drop empty top-level arrays (images/textures/samplers) when no textures exist.
            if (_images.Count == 0) { root.Remove("images"); root.Remove("textures"); root.Remove("samplers"); }
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions);
            int jsonPad = (4 - json.Length % 4) % 4;
            int jsonLength = json.Length + jsonPad;
            int binPad = (4 - binLength % 4) % 4;
            int binPadded = binLength + binPad;
            int total = 12 + 8 + jsonLength + (binLength > 0 ? 8 + binPadded : 0);
            var output = new byte[total];
            int p = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), Magic); p += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), 2); p += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), (uint)total); p += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), (uint)jsonLength); p += 4;
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), 0x4E4F534A); p += 4;
            Buffer.BlockCopy(json, 0, output, p, json.Length);
            for (int i = 0; i < jsonPad; i++) output[p + json.Length + i] = 0x20;
            p += jsonLength;
            if (binLength > 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), (uint)binPadded); p += 4;
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p, 4), 0x004E4942); p += 4;
                _bin.CopyTo(output, p);
            }
            return output;
        }
    }
}

/// <summary>Writes a lightweight text .vmdl descriptor that references the exported .glb render mesh.</summary>
public static class VmdlWriter
{
    public static string Write(StudioModel? model, string modelId, string glbRelativePath, IEnumerable<string> materials, IEnumerable<string> collisionSummary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- kv3 encoding:text:version{e21c7f3c-8a33-41c5-9977-a76d3a32aa0d} format:modeldoc30:version{181820fc-afe5-44fc-993e-2bcf03570b3a} -->");
        sb.AppendLine("{");
        sb.AppendLine("\trootNode = \"Model\"");
        sb.AppendLine("\tclass = \"CSDKModelDoc\"");
        sb.AppendLine($"\tmodelName = \"{Escape(model?.Name ?? modelId)}\"");
        sb.AppendLine($"\tsourceModel = \"{Escape(model?.SourcePath ?? ("models/" + modelId + ".mdl"))}\"");
        sb.AppendLine("\t_compiler = \"SboxForge GlbModelBridge\"");
        sb.AppendLine($"\tmeshFile = \"{Escape(glbRelativePath)}\"");
        sb.AppendLine("\tmeshList =");
        sb.AppendLine("\t[");
        sb.AppendLine("\t\t{");
        sb.AppendLine($"\t\t\tmesh = \"{Escape(glbRelativePath)}\"");
        sb.AppendLine("\t\t\timportScale = 1.0");
        sb.AppendLine("\t\t\tmaterials =");
        sb.AppendLine("\t\t\t[");
        int mi = 0;
        foreach (string mat in materials.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"\t\t\t\t{{ material = \"{Escape(mat)}\", meshIndex = {mi++} }},");
        }
        sb.AppendLine("\t\t\t]");
        sb.AppendLine("\t\t},");
        sb.AppendLine("\t]");
        sb.AppendLine("\tcollisionGroup =");
        sb.AppendLine("\t{");
        sb.AppendLine($"\t\tmass = {F(model?.Mass ?? 0f)}");
        int ci = 0;
        foreach (string col in collisionSummary)
        {
            sb.AppendLine($"\t\t// {Escape(col)}");
            ci++;
        }
        sb.AppendLine($"\t\tsolidCount = {ci}");
        sb.AppendLine("\t\trenderMesh = false");
        sb.AppendLine("\t}");
        sb.AppendLine("\tstats =");
        sb.AppendLine("\t{");
        sb.AppendLine($"\t\tvertexCount = {model?.VertexCount ?? 0}");
        sb.AppendLine($"\t\ttriangleCount = {model?.TriangleCount ?? 0}");
        sb.AppendLine($"\t\tmeshCount = {model?.MeshCount ?? 0}");
        sb.AppendLine("\t}");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string F(float v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
