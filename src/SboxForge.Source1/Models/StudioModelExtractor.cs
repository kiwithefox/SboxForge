using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SboxForge.Source1.Vfs;

namespace SboxForge.Source1.Models;

public sealed class StudioVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 Uv;
}

public sealed class StudioMesh
{
    public string Name { get; set; } = "";
    public string Material { get; set; } = "";
    public List<StudioVertex> Vertices { get; set; } = new();
    public List<int> Indices { get; set; } = new();
}

public sealed class StudioBodyPart
{
    public string Name { get; set; } = "";
    public List<StudioMesh> Meshes { get; set; } = new();
}

public sealed class StudioModel
{
    public string SourcePath { get; set; } = "";
    public string Name { get; set; } = "";
    public int Version { get; set; }
    public int Checksum { get; set; }
    public float Mass { get; set; }
    public List<string> Materials { get; set; } = new();
    public List<int[]> SkinFamilies { get; set; } = new();
    public List<StudioBodyPart> BodyParts { get; set; } = new();
    public List<CollisionSolid> CollisionSolids { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public int VertexCount => BodyParts.Sum(bp => bp.Meshes.Sum(m => m.Vertices.Count));
    public int TriangleCount => BodyParts.Sum(bp => bp.Meshes.Sum(m => m.Indices.Count / 3));
    public int MeshCount => BodyParts.Sum(bp => bp.Meshes.Count);

    public string MaterialForSkin(int skin, int textureIndex)
    {
        if (textureIndex < 0 || textureIndex >= Materials.Count) return "";
        if (skin >= 0 && skin < SkinFamilies.Count)
        {
            var family = SkinFamilies[skin];
            if (textureIndex < family.Length)
            {
                int mapped = family[textureIndex];
                if (mapped >= 0 && mapped < Materials.Count) return Materials[mapped];
            }
        }
        return Materials[textureIndex];
    }
}

public sealed class ModelExtractionException : Exception
{
    public ModelExtractionException(string message) : base(message) { }
}

/// <summary>Reads StudioMDL .mdl headers plus .vvd, .dx90.vtx/.vtx and .phy into a renderable model.</summary>
public static class StudioModelExtractor
{
    private const int VtxVertexSize = 9;
    private const int VtxStripSize = 27;
    private const int VtxStripGroupSize = 25;

    public static StudioModel Extract(VirtualFileSystem vfs, string modelPath, int skin = 0, bool includeCollision = true)
    {
        string path = NormalizeModelPath(modelPath);
        byte[]? mdl = vfs.ReadFile(path);
        if (mdl == null && !path.StartsWith("models/", StringComparison.Ordinal))
        {
            string alt = "models/" + path;
            mdl = vfs.ReadFile(alt);
            if (mdl != null) path = alt;
        }
        if (mdl == null) throw new ModelExtractionException($"Missing model file: {path}");
        string basePath = path[..^4];
        byte[]? vvd = vfs.ReadFile(basePath + ".vvd");
        if (vvd == null) throw new ModelExtractionException($"Missing vertex file: {basePath}.vvd");
        byte[]? vtx = vfs.ReadFile(basePath + ".dx90.vtx") ?? vfs.ReadFile(basePath + ".vtx");
        if (vtx == null) throw new ModelExtractionException($"Missing strip file: {basePath}.dx90.vtx");

        var model = new StudioModel { SourcePath = path };
        var header = ParseMdlHeader(mdl, model);
        var vertices = ParseVvd(vvd, header.Checksum, model.Warnings);
        var vtxFile = ParseVtx(vtx, header.Checksum, model.Warnings);
        var bodyParts = ParseMdlBodyParts(mdl, header);
        int family = model.SkinFamilies.Count > 0 ? System.Math.Clamp(skin, 0, model.SkinFamilies.Count - 1) : 0;

        for (int bp = 0; bp < bodyParts.Count; bp++)
        {
            var pb = bodyParts[bp];
            if (pb.Models.Count == 0) continue;
            var outPart = new StudioBodyPart { Name = pb.Name };
            // Model 0 is the default bodygroup selection.
            var md = pb.Models[0];
            var vtxMeshes = bp < vtxFile.Count && vtxFile[bp].Count > 0 ? vtxFile[bp][0] : null;
            int meshCount = System.Math.Min(md.Meshes.Count, vtxMeshes?.Count ?? 0);
            for (int m = 0; m < meshCount; m++)
            {
                var mm = md.Meshes[m];
                var triIndices = vtxMeshes![m];
                if (triIndices.Count < 3) continue;
                var sm = new StudioMesh { Name = $"{pb.Name}_{md.Name}_{m}" };
                int texIndex = mm.Material >= 0 && mm.Material < header.SkinRefCount ? mm.Material : 0;
                sm.Material = NormalizeModelMaterial(model.MaterialForSkin(family, texIndex));
                var remap = new Dictionary<int, int>();
                for (int i = 0; i + 2 < triIndices.Count; i += 3)
                {
                    int a = triIndices[i], b = triIndices[i + 1], c = triIndices[i + 2];
                    int ga = mm.VertexOffset + a, gb = mm.VertexOffset + b, gc = mm.VertexOffset + c;
                    if (ga < 0 || gb < 0 || gc < 0 || ga >= vertices.Count || gb >= vertices.Count || gc >= vertices.Count) continue;
                    if (ga == gb || gb == gc || ga == gc) continue;
                    int la = AddVertex(sm, vertices, remap, ga, mm.VertexOffset, a);
                    int lb = AddVertex(sm, vertices, remap, gb, mm.VertexOffset, b);
                    int lc = AddVertex(sm, vertices, remap, gc, mm.VertexOffset, c);
                    sm.Indices.Add(la); sm.Indices.Add(lb); sm.Indices.Add(lc);
                }
                if (sm.Indices.Count >= 3) outPart.Meshes.Add(sm);
            }
            if (outPart.Meshes.Count > 0) model.BodyParts.Add(outPart);
        }

        if (includeCollision)
        {
            byte[]? phy = vfs.ReadFile(basePath + ".phy");
            if (phy != null) model.CollisionSolids = PhyParser.Parse(phy, model.Warnings);
        }
        if (model.BodyParts.Count == 0) model.Warnings.Add("Model contains no renderable geometry.");
        return model;
    }

    public static string NormalizeModelPath(string path)
    {
        path = path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (!path.EndsWith(".mdl", StringComparison.Ordinal)) path += ".mdl";
        return path;
    }

    public static string NormalizeModelMaterial(string material)
    {
        string m = material.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();
        if (m.StartsWith("materials/", StringComparison.Ordinal)) m = m["materials/".Length..];
        if (m.EndsWith(".vmt", StringComparison.Ordinal)) m = m[..^4];
        return m;
    }

    // ---------------------------------------------------------------------------------------------
    // MDL (IDST) parsing
    // ---------------------------------------------------------------------------------------------

    private sealed class MdlHeader
    {
        public int Version;
        public int Checksum;
        public int SkinRefCount;
        public int SkinFamilyCount;
        public List<MdlModel> BodyParts { get; } = new();
    }

    private sealed class MdlBodyPart
    {
        public string Name = "";
        public List<MdlModel> Models = new();
    }

    private sealed class MdlModel
    {
        public string Name = "";
        public List<MdlMesh> Meshes = new();
    }

    private sealed class MdlMesh
    {
        public int Material;
        public int NumVertices;
        public int VertexOffset;
    }

    private static MdlHeader ParseMdlHeader(byte[] mdl, StudioModel model)
    {
        if (mdl.Length < 244) throw new ModelExtractionException("MDL header is truncated.");
        if (BinaryPrimitives.ReadInt32LittleEndian(mdl.AsSpan(0, 4)) != 0x54534449) // "IDST"
            throw new ModelExtractionException("Invalid MDL signature (expected IDST).");
        int version = I32(mdl, 4);
        if (version < 44 || version > 49) throw new ModelExtractionException($"Unsupported StudioMDL version {version}. Supported versions are 44-49.");
        model.Version = version;
        model.Checksum = I32(mdl, 8);
        model.Name = CString(mdl, 12, 64);
        int numTextures = I32(mdl, 204), textureIndex = I32(mdl, 208);
        int numSkinRef = I32(mdl, 220), numSkinFamilies = I32(mdl, 224), skinIndex = I32(mdl, 228);
        for (int i = 0; i < numTextures && numTextures < 100000; i++)
        {
            int t = textureIndex + i * 64;
            if (t < 0 || t + 64 > mdl.Length) break;
            int nameOfs = I32(mdl, t);
            string name = NormalizeModelMaterial(CString(mdl, t + nameOfs, 256));
            model.Materials.Add(name);
        }
        if (numSkinRef > 0 && numSkinFamilies > 0 && numSkinRef <= 4096 && numSkinFamilies <= 512)
        {
            for (int fam = 0; fam < numSkinFamilies; fam++)
            {
                var family = new int[numSkinRef];
                for (int r = 0; r < numSkinRef; r++)
                {
                    int pos = skinIndex + (fam * numSkinRef + r) * 2;
                    family[r] = pos + 2 <= mdl.Length ? BinaryPrimitives.ReadUInt16LittleEndian(mdl.AsSpan(pos, 2)) : 0;
                }
                model.SkinFamilies.Add(family);
            }
        }
        return new MdlHeader { Version = version, Checksum = model.Checksum, SkinRefCount = numSkinRef, SkinFamilyCount = numSkinFamilies };
    }

    private static List<MdlBodyPart> ParseMdlBodyParts(byte[] mdl, MdlHeader header)
    {
        var result = new List<MdlBodyPart>();
        int numBodyParts = I32(mdl, 232), bodyPartIndex = I32(mdl, 236);
        if (numBodyParts < 0 || numBodyParts > 4096) return result;
        for (int bp = 0; bp < numBodyParts; bp++)
        {
            int bpOfs = bodyPartIndex + bp * 16;
            if (bpOfs < 0 || bpOfs + 16 > mdl.Length) break;
            var part = new MdlBodyPart
            {
                Name = CString(mdl, bpOfs + I32(mdl, bpOfs), 128),
            };
            int numModels = I32(mdl, bpOfs + 4);
            int modelIndex = I32(mdl, bpOfs + 12);
            if (numModels < 0 || numModels > 256) { result.Add(part); continue; }
            for (int mi = 0; mi < numModels; mi++)
            {
                int mo = bpOfs + modelIndex + mi * 148;
                if (mo < 0 || mo + 148 > mdl.Length) break;
                var md = new MdlModel { Name = CString(mdl, mo, 64) };
                int numMeshes = I32(mdl, mo + 72), meshIndex = I32(mdl, mo + 76);
                if (numMeshes < 0 || numMeshes > 4096) { part.Models.Add(md); continue; }
                for (int k = 0; k < numMeshes; k++)
                {
                    int me = mo + meshIndex + k * 116;
                    if (me < 0 || me + 16 > mdl.Length) break;
                    md.Meshes.Add(new MdlMesh { Material = I32(mdl, me), NumVertices = I32(mdl, me + 8), VertexOffset = I32(mdl, me + 12) });
                }
                part.Models.Add(md);
            }
            result.Add(part);
        }
        return result;
    }

    // ---------------------------------------------------------------------------------------------
    // VVD parsing
    // ---------------------------------------------------------------------------------------------

    private static List<StudioVertex> ParseVvd(byte[] vvd, int expectedChecksum, List<string> warnings)
    {
        if (vvd.Length < 64) throw new ModelExtractionException("VVD header is truncated.");
        if (BinaryPrimitives.ReadInt32LittleEndian(vvd.AsSpan(0, 4)) != 0x56534449) // "IDSV"
            throw new ModelExtractionException("Invalid VVD signature (expected IDSV).");
        int version = I32(vvd, 4);
        if (version != 4 && version != 5) warnings.Add($"Unexpected VVD version {version}; trying vertex layout v4.");
        int checksum = I32(vvd, 8);
        if (checksum != expectedChecksum) warnings.Add("VVD checksum does not match MDL checksum.");
        int numLods = I32(vvd, 12);
        int lod0Count = I32(vvd, 16);
        int numFixups = I32(vvd, 48), fixupStart = I32(vvd, 52), vertexStart = I32(vvd, 56);
        if (vertexStart < 0 || vertexStart > vvd.Length) throw new ModelExtractionException("VVD vertex data offset is out of bounds.");
        int rawCount = System.Math.Min((vvd.Length - vertexStart) / 48, 2_000_000);
        var raw = new StudioVertex[rawCount];
        for (int i = 0; i < rawCount; i++)
        {
            int o = vertexStart + i * 48;
            raw[i] = new StudioVertex
            {
                Position = new Vector3(F32(vvd, o + 16), F32(vvd, o + 20), F32(vvd, o + 24)),
                Normal = new Vector3(F32(vvd, o + 28), F32(vvd, o + 32), F32(vvd, o + 36)),
                Uv = new Vector2(F32(vvd, o + 40), F32(vvd, o + 44)),
            };
        }
        var result = new List<StudioVertex>();
        if (numFixups > 0 && fixupStart > 0 && fixupStart + numFixups * 12 <= vvd.Length && lod0Count >= 0 && lod0Count <= 2_000_000)
        {
            // The fixup table defines the order of the final vertex array: every entry is one contiguous run copied
            // from the raw data, in table order. Entries are not grouped by LOD (a LOD 0 mesh can span several runs,
            // and lower-LOD runs can come first), so every entry must be copied, not only the ones with lod == 0.
            for (int i = 0; i < numFixups; i++)
            {
                int f = fixupStart + i * 12;
                int sourceVertex = I32(vvd, f + 4), count = I32(vvd, f + 8);
                if (count <= 0) continue;
                if (sourceVertex < 0 || sourceVertex + count > rawCount)
                {
                    warnings.Add("VVD fixup entry lies outside raw vertex data.");
                    continue;
                }
                for (int k = 0; k < count && (lod0Count == 0 || result.Count < lod0Count); k++) result.Add(raw[sourceVertex + k]);
            }
        }
        if (result.Count == 0)
        {
            int take = lod0Count > 0 ? System.Math.Min(lod0Count, rawCount) : rawCount;
            for (int i = 0; i < take; i++) result.Add(raw[i]);
        }
        return result;
    }

    private static int AddVertex(StudioMesh mesh, List<StudioVertex> vvd, Dictionary<int, int> remap, int globalIndex, int baseOffset, int origIndex)
    {
        if (remap.TryGetValue(origIndex, out int local)) return local;
        var v = vvd[globalIndex];
        local = mesh.Vertices.Count;
        mesh.Vertices.Add(new StudioVertex { Position = v.Position, Normal = v.Normal, Uv = v.Uv });
        remap[origIndex] = local;
        return local;
    }

    // ---------------------------------------------------------------------------------------------
    // VTX (optimized strip file) parsing
    // ---------------------------------------------------------------------------------------------

    private static List<List<List<List<int>>>> ParseVtx(byte[] vtx, int expectedChecksum, List<string> warnings)
    {
        // Result: [bodyPart][model (LOD 0 meshes)][mesh][triangle index list of origMeshVertIDs]
        var result = new List<List<List<List<int>>>>();
        if (vtx.Length < 36) throw new ModelExtractionException("VTX header is truncated.");
        int version = I32(vtx, 0);
        if (version != 7 && version != 6) warnings.Add($"Unexpected VTX version {version}; trying layout v7.");
        int checksum = I32(vtx, 16);
        if (checksum != expectedChecksum) warnings.Add("VTX checksum does not match MDL checksum.");
        int numBodyParts = I32(vtx, 28), bodyPartOffset = I32(vtx, 32);
        if (numBodyParts < 0 || numBodyParts > 4096) return result;

        for (int bp = 0; bp < numBodyParts; bp++)
        {
            var part = new List<List<List<int>>>();
            result.Add(part);
            int bpOfs = bodyPartOffset + bp * 8;
            if (bpOfs < 0 || bpOfs + 8 > vtx.Length) continue;
            int numModels = I32(vtx, bpOfs), modelOffset = I32(vtx, bpOfs + 4);
            for (int mi = 0; mi < numModels; mi++)
            {
                var modelMeshes = new List<List<int>>();
                part.Add(modelMeshes);
                int mo = bpOfs + modelOffset + mi * 8;
                if (mo < 0 || mo + 8 > vtx.Length) continue;
                int numLods = I32(vtx, mo), lodOffset = I32(vtx, mo + 4);
                if (numLods <= 0) continue;
                int lod = mo + lodOffset; // LOD 0
                if (lod < 0 || lod + 12 > vtx.Length) continue;
                int numMeshes = I32(vtx, lod), meshOffset = I32(vtx, lod + 4);
                for (int k = 0; k < numMeshes; k++)
                {
                    var indices = new List<int>();
                    modelMeshes.Add(indices);
                    int meshOfs = lod + meshOffset + k * 9;
                    if (meshOfs < 0 || meshOfs + 9 > vtx.Length) continue;
                    int numStripGroups = I32(vtx, meshOfs), stripGroupOffset = I32(vtx, meshOfs + 4);
                    for (int sgi = 0; sgi < numStripGroups; sgi++)
                    {
                        int sg = meshOfs + stripGroupOffset + sgi * VtxStripGroupSize;
                        if (sg < 0 || sg + VtxStripGroupSize > vtx.Length) continue;
                        int numVerts = I32(vtx, sg), vertOffset = I32(vtx, sg + 4);
                        int numIndices = I32(vtx, sg + 8), indexOffset = I32(vtx, sg + 12);
                        int numStrips = I32(vtx, sg + 16), stripOffset = I32(vtx, sg + 20);
                        if (numVerts < 0 || numIndices < 0 || vertOffset < 0 || indexOffset < 0) continue;
                        // Map strip-group vertex indices to original mesh vertex IDs.
                        var origVerts = new int[numVerts];
                        for (int vi = 0; vi < numVerts; vi++)
                        {
                            int vo = sg + vertOffset + vi * VtxVertexSize;
                            origVerts[vi] = vo + 6 <= vtx.Length ? BinaryPrimitives.ReadUInt16LittleEndian(vtx.AsSpan(vo + 4, 2)) : -1;
                        }
                        for (int si = 0; si < numStrips; si++)
                        {
                            int sh = sg + stripOffset + si * VtxStripSize;
                            if (sh < 0 || sh + VtxStripSize > vtx.Length) continue;
                            int stripNumIndices = I32(vtx, sh), stripIndexOffset = I32(vtx, sh + 4);
                            byte flags = vtx[sh + 18];
                            if (stripNumIndices <= 0 || stripIndexOffset < 0) continue;
                            var local = new List<int>(stripNumIndices);
                            for (int ii = 0; ii < stripNumIndices; ii++)
                            {
                                int io = sg + indexOffset + (stripIndexOffset + ii) * 2;
                                if (io < 0 || io + 2 > vtx.Length) break;
                                int idx = BinaryPrimitives.ReadUInt16LittleEndian(vtx.AsSpan(io, 2));
                                if (idx >= 0 && idx < numVerts) local.Add(origVerts[idx]);
                            }
                            bool isTriStrip = (flags & 0x02) != 0 && (flags & 0x01) == 0;
                            if (isTriStrip)
                            {
                                for (int i = 0; i + 2 < local.Count; i++)
                                {
                                    if (i % 2 == 0) { indices.Add(local[i]); indices.Add(local[i + 1]); indices.Add(local[i + 2]); }
                                    else { indices.Add(local[i + 1]); indices.Add(local[i]); indices.Add(local[i + 2]); }
                                }
                            }
                            else
                            {
                                for (int i = 0; i + 2 < local.Count; i += 3)
                                {
                                    indices.Add(local[i]); indices.Add(local[i + 1]); indices.Add(local[i + 2]);
                                }
                            }
                        }
                    }
                }
            }
        }
        return result;
    }

    private static string CString(byte[] d, int offset, int maxLength)
    {
        if (offset < 0 || offset >= d.Length) return "";
        int end = System.Math.Min(d.Length, offset + maxLength);
        int p = offset;
        while (p < end && d[p] != 0) p++;
        return Encoding.UTF8.GetString(d, offset, p - offset);
    }

    private static int I32(byte[] d, int o) => o + 4 <= d.Length ? BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4)) : 0;
    private static float F32(byte[] d, int o) => o + 4 <= d.Length ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4))) : 0f;
}
