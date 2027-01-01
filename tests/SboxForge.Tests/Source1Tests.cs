using System.Buffers.Binary;
using System.Text;
using SboxForge.Core.Math;
using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.KeyValues;
using SboxForge.Source1.Models;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Source1.Vtf;
using SboxForge.Tests.Fixtures;

namespace SboxForge.Tests;

public class Source1Tests
{
    [Fact]
    public void LzmaDecoder_ValveLump_DecompressesEntityText()
    {
        byte[] blob = SyntheticBspBuilder.CompressedEntityBlob;
        Assert.True(LzmaDecoder.IsValveLzmaLump(blob));
        byte[] decoded = LzmaDecoder.DecompressLump(blob);
        Assert.Equal(SyntheticBspBuilder.EntityText, Encoding.UTF8.GetString(decoded));
        Assert.True(LzmaDecoder.ValveActualSize(blob) == decoded.Length);

        byte[] plain = Encoding.UTF8.GetBytes("not compressed");
        Assert.False(LzmaDecoder.IsValveLzmaLump(plain));
        Assert.Equal(plain, LzmaDecoder.DecompressLump(plain));

        byte[] truncated = blob[..(blob.Length - 20)];
        Assert.Throws<InvalidDataException>(() => LzmaDecoder.DecompressLump(truncated));
        byte[] badSize = (byte[])blob.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(badSize.AsSpan(4, 4), 0x7FFFFFFF);
        Assert.Throws<InvalidDataException>(() => LzmaDecoder.DecompressLump(badSize, maxOutputSize: 1024 * 1024));
    }

    [Fact]
    public void KeyValues_ParsesEntityBlocksAndConnections()
    {
        var root = KeyValues1.Parse(SyntheticBspBuilder.EntityText);
        Assert.Equal(8, root.Children.Count);
        var world = root.Children[0];
        Assert.Equal("worldspawn", world.Get("classname"));
        Assert.Equal("sky_test", world.Get("skyname"));
        var trig = root.Children.First(c => c.Get("classname") == "trigger_multiple");
        Assert.Equal("*1", trig.Get("model"));
        Assert.Equal("relay1,Trigger,,0.25,-1", trig.Get("OnTrigger"));
        var conn = BspFile.ParseConnection("OnTrigger", "relay1,Trigger,param,0.25,3");
        Assert.Equal("relay1", conn.Target);
        Assert.Equal("Trigger", conn.Input);
        Assert.Equal("param", conn.Parameters);
        Assert.Equal(0.25f, conn.Delay, 3);
        Assert.Equal(3, conn.TimesToFire);
    }

    [Fact]
    public void Vfs_PakfileLayerReadsAndBeatsAddonDirectories()
    {
        var bsp = TestEnv.ParseBsp();
        Assert.NotNull(bsp.PakfileBytes);
        using var vfs = new VirtualFileSystem();
        vfs.AddPakfile(bsp.PakfileBytes!, "Pakfile", 1000);
        string tempDir = TestEnv.NewTempDir("vfs");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "materials", "wall"));
            File.WriteAllText(Path.Combine(tempDir, "materials", "wall", "wall.vmt"), "LooseOverride");
            Directory.CreateDirectory(Path.Combine(tempDir, "materials", "loose"));
            File.WriteAllText(Path.Combine(tempDir, "materials", "loose", "only.vmt"), "LooseOnly");
            vfs.AddLooseDirectory(tempDir, "Addon Dir", VfsLayerCategory.AddonDirectory, 100);

            string? wall = vfs.ReadFile("MATERIALS\\Wall\\Wall.VMT") is byte[] wb ? Encoding.UTF8.GetString(wb) : null;
            Assert.NotNull(wall);
            Assert.Contains("LightmappedGeneric", wall);
            Assert.DoesNotContain("LooseOverride", wall);
            Assert.True(vfs.Exists("materials/loose/only.vmt"));
            Assert.False(vfs.Exists("materials/does/not/exist.vmt"));
            Assert.Contains("materials/wall/wall.vmt", vfs.EnumerateAllFiles("materials/wall", ".vmt"));
            Assert.Equal(2, vfs.Layers.Count);
        }
        finally { TestEnv.TryDelete(tempDir); }
    }

    [Fact]
    public void Vtf_DecodesDxt1Bgr888AndRgba8888Textures()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        try
        {
            var dxt = VtfTexture.Parse(vfs.ReadFile("materials/wall/wall.vtf")!);
            Assert.Equal(7, dxt.Major);
            Assert.Equal(2, dxt.Minor);
            Assert.Equal(32, dxt.Width);
            Assert.Equal(32, dxt.Height);
            Assert.Equal(13, dxt.HighResFormat);
            Assert.Equal("DXT1", dxt.FormatName);
            Assert.True(VtfTexture.IsSupportedFormat(dxt.HighResFormat));
            var img = dxt.Decode();
            Assert.Equal(32, img.Width);
            var px = img.Get(16, 16);
            Assert.InRange(px.R, 142, 154);
            Assert.InRange(px.G, 84, 96);
            Assert.InRange(px.B, 62, 74);
            Assert.Equal(255, px.A);

            var normal = VtfTexture.Parse(vfs.ReadFile("materials/wall/wall_normal.vtf")!).Decode();
            Assert.Equal(3, VtfTexture.Parse(vfs.ReadFile("materials/wall/wall_normal.vtf")!).HighResFormat);
            var np = normal.Get(3, 4);
            Assert.Equal(128, np.R);
            Assert.Equal(128, np.G);
            Assert.Equal(255, np.B);

            var floor = VtfTexture.Parse(vfs.ReadFile("materials/floor/floor.vtf")!).Decode();
            Assert.InRange(floor.Get(8, 8).A, 235, 250);
            Assert.InRange(floor.Get(0, 0).A, 115, 125);
            var flipped = normal.FlipGreen();
            Assert.Equal(127, flipped.Get(0, 0).G);

            // UV88 (Du/Dv, format 22) is used by water normal maps: U/V become X/Y and Z is derived.
            Assert.True(VtfTexture.IsSupportedFormat(22));
            var uv = VtfTexture.Parse(SyntheticBspBuilder.CreateUv88Vtf(4, 4, (x, _) => x == 0 ? ((byte)255, (byte)128) : x == 1 ? ((byte)192, (byte)128) : ((byte)128, (byte)128)));
            Assert.Equal("UV88", uv.FormatName);
            var uvImg = uv.Decode();
            var side = uvImg.Get(0, 0);
            Assert.Equal(255, side.R);
            Assert.Equal(128, side.G);
            Assert.InRange(side.B, 0, 2); // X = 1 leaves no room for Z
            var tilted = uvImg.Get(1, 0);
            Assert.Equal(192, tilted.R);
            Assert.InRange(tilted.B, 215, 225);
            var flat = uvImg.Get(2, 2);
            Assert.InRange(flat.R, 127, 129);
            Assert.InRange(flat.G, 127, 129);
            Assert.InRange(flat.B, 250, 255);

            Assert.Throws<VtfFormatException>(() => VtfTexture.Parse(Encoding.ASCII.GetBytes("Not a VTF file at all, definitely not one of them...........................................................................")));
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void KeyValues_KeepsBackslashSequencesOtherThanQuotesAndBackslash()
    {
        // Source VMT/VMF strings only escape \" and \\; sequences such as \n are literal (e.g. "de_nuke\nukroofa").
        var root = KeyValues1.Parse("\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"de_nuke\\nukroofa\"\n\t\"quoted\" \"say \\\"hi\\\" \\\\ ok\"\n\t\"tabs\" \"a\\tb\"\n}\n");
        var block = root.Children[0];
        Assert.Equal("de_nuke\\nukroofa", block.Get("$basetexture"));
        Assert.Equal("say \"hi\" \\ ok", block.Get("quoted"));
        Assert.Equal("a\\tb", block.Get("tabs"));
    }

    [Fact]
    public void VmtLoader_ResolvesShaderPatchInheritanceAndTextures()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        try
        {
            var wall = VmtLoader.Load(vfs, "wall/wall");
            Assert.NotNull(wall);
            Assert.Equal("LightmappedGeneric", wall!.ShaderName);
            Assert.Equal("wall/wall", wall.Get("$basetexture"));
            Assert.Equal("brick", wall.Get("$surfaceprop"));
            Assert.False(wall.IsTool);

            var patch = VmtLoader.Load(vfs, "materials/patch/wall_patch.vmt");
            Assert.NotNull(patch);
            Assert.Equal("LightmappedGeneric", patch!.ShaderName);
            Assert.Equal("wall/wall", patch.Get("$basetexture"));
            Assert.Equal("wall/wall_normal", patch.Get("$bumpmap"));
            Assert.Equal("tile", patch.Get("$surfaceprop"));
            Assert.Equal("[1 0.5 0.2]", patch.Get("$color"));
            Assert.Contains("patch/wall_patch", patch.InheritanceChain);

            var sky = VmtLoader.Load(vfs, "skybox/sky_test");
            Assert.NotNull(sky);
            Assert.Equal("Sky", sky!.ShaderName);
            Assert.Null(VmtLoader.Load(vfs, "does/not/exist"));

            var tex = VmtLoader.TryLoadTexture(vfs, "wall/wall");
            Assert.NotNull(tex);
            Assert.Equal(32, tex!.Width);
            Assert.Equal("materials/wall/wall.vtf", VmtLoader.VtfPath("Wall/Wall.vtf"));
            Assert.Null(VmtLoader.TryLoadTexture(vfs, "missing/tex"));
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void VmtLoader_PatchWithMissingBase_KeepsPatchKeysAndReportsMissingInclude()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        try
        {
            // A Patch whose include base is not installed (common for map pakfile patches of Counter-Strike: Source
            // materials) must keep its own keys so the exporter can convert or report it properly.
            string text = "\"patch\"\n{\n\t\"include\" \"materials/not_installed/base.vmt\"\n\t\"replace\"\n\t{\n\t\t\"$basetexture\" \"maps/test/floor\"\n\t\t\"$envmap\" \"maps/test/c0_0_0\"\n\t}\n}\n";
            var mat = VmtLoader.LoadFromBytes(Encoding.UTF8.GetBytes(text), "maps/test/base_patch", vfs);
            Assert.NotNull(mat);
            Assert.True(mat!.MissingInclude);
            Assert.Equal("not_installed/base", mat.MissingIncludePath);
            Assert.Equal("LightmappedGeneric", mat.ShaderName);
            Assert.Equal("maps/test/floor", mat.Get("$basetexture"));
            Assert.Equal("maps/test/c0_0_0", mat.Get("$envmap"));
            Assert.Contains("maps/test/base_patch", mat.InheritanceChain);

            // A non-patch material is not marked as missing an include.
            var plain = VmtLoader.Load(vfs, "wall/wall");
            Assert.NotNull(plain);
            Assert.False(plain!.MissingInclude);
            Assert.Equal("", plain.MissingIncludePath);
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void SkyboxStitcher_BuildsEquirectangularSkyFromSixFaces()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        try
        {
            var result = SkyboxStitcher.Stitch(vfs, "sky_test", 64, 32);
            Assert.True(result.Success);
            Assert.Empty(result.MissingFaces);
            Assert.Equal(64, result.Image!.Width);
            Assert.Equal(32, result.Image.Height);
            var top = result.Image.Get(32, 2); // zenith: "up" face (80,120,200)
            Assert.InRange(top.B, 190, 210);
            Assert.InRange(top.R, 70, 90);
            var bottom = result.Image.Get(32, 30); // nadir: "dn" face (60,50,45)
            Assert.InRange(bottom.R, 55, 65);
            Assert.InRange(bottom.B, 40, 50);

            var partial = SkyboxStitcher.Stitch(vfs, "no_such_sky", 32, 16);
            Assert.False(partial.Success);
            Assert.Equal(6, partial.MissingFaces.Count);
        }
        finally { vfs.Dispose(); }
    }

    [Fact]
    public void BspFile_ParsesLumpsEntitiesModelsAndOwnership()
    {
        var bsp = TestEnv.ParseBsp();
        Assert.Equal(20, bsp.Version);
        Assert.Equal(BspHeaderLayout.Standard, bsp.Layout);
        Assert.Equal("VBSP", Encoding.ASCII.GetString(BitConverter.GetBytes(bsp.Ident)));
        Assert.Equal(8, bsp.Entities.Count);
        Assert.Equal("worldspawn", bsp.Entities[0].ClassName);
        Assert.Equal("trigger_multiple", bsp.Entities[3].ClassName);
        Assert.Single(bsp.Entities[3].Connections);
        Assert.Equal(0.25f, bsp.Entities[3].Connections[0].Delay, 3);
        Assert.Equal(42, bsp.Faces.Count);
        Assert.Equal(7, bsp.Brushes.Count);
        Assert.Equal(42, bsp.BrushSides.Count);
        Assert.Equal(2, bsp.Models.Count);
        Assert.Single(bsp.Nodes);
        Assert.Equal(3, bsp.Leafs.Count);
        Assert.Equal(7, bsp.LeafBrushes.Count);
        Assert.True(bsp.RawLumps[BspLumpIndex.Entities].IsCompressed);
        Assert.Equal(1, bsp.DisplacementCount);
        Assert.Equal(1, bsp.StaticPropCount);
        Assert.True(bsp.PakfileCount >= 8);
        Assert.Equal("floor/floor", bsp.GetFaceMaterialName(bsp.Faces[0]));
        Assert.Equal(0, bsp.Faces[0].DispInfo);
        Assert.Equal(0, bsp.DispInfos[0].MapFace);
        Assert.Equal("patch/wall_patch", bsp.GetFaceMaterialName(bsp.Faces.First(f => bsp.GetFaceMaterialName(f) == "patch/wall_patch")));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, bsp.GetModelBrushIndices(0));
        Assert.Equal(new[] { 6 }, bsp.GetModelBrushIndices(1));
        Assert.Equal((0, 36), bsp.GetModelFaceRange(0));
        Assert.Equal((36, 6), bsp.GetModelFaceRange(1));
        var corners = bsp.GetFaceVertexIndices(bsp.Faces[0], counterClockwise: false);
        Assert.Equal(4, corners.Count);
        Assert.Equal(new DVector3(-256, -256, 0), bsp.Vertices[corners[0]]);
        var ccw = bsp.GetFaceVertexIndices(bsp.Faces[0], counterClockwise: true);
        Assert.Equal(new DVector3(-256, -256, 0), bsp.Vertices[ccw[3]]);
        Assert.Contains("Half-Life 2", bsp.DetectGameProfile());
    }

    [Fact]
    public void BspFile_DetectsL4D2VersionFirstHeaderLayout()
    {
        byte[] standard = TestEnv.BspBytes();
        byte[] l4d2 = (byte[])standard.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(l4d2.AsSpan(4, 4), 21);
        for (int i = 0; i < 64; i++)
        {
            int o = 8 + i * 16;
            int ofs = BinaryPrimitives.ReadInt32LittleEndian(l4d2.AsSpan(o, 4));
            int len = BinaryPrimitives.ReadInt32LittleEndian(l4d2.AsSpan(o + 4, 4));
            int ver = BinaryPrimitives.ReadInt32LittleEndian(l4d2.AsSpan(o + 8, 4));
            int fourcc = BinaryPrimitives.ReadInt32LittleEndian(l4d2.AsSpan(o + 12, 4));
            // L4D2 layout: (version, fileofs, filelen, fourCC)
            BinaryPrimitives.WriteInt32LittleEndian(l4d2.AsSpan(o, 4), ver);
            BinaryPrimitives.WriteInt32LittleEndian(l4d2.AsSpan(o + 4, 4), ofs);
            BinaryPrimitives.WriteInt32LittleEndian(l4d2.AsSpan(o + 8, 4), len);
            BinaryPrimitives.WriteInt32LittleEndian(l4d2.AsSpan(o + 12, 4), fourcc);
        }
        var bsp = BspFile.Parse(l4d2, "l4d2_room.bsp");
        Assert.Equal(21, bsp.Version);
        Assert.Equal(BspHeaderLayout.VersionFirstL4D2, bsp.Layout);
        Assert.Equal(8, bsp.Entities.Count);
        Assert.Equal(42, bsp.Faces.Count);
        Assert.Equal(7, bsp.Brushes.Count);
        Assert.Equal("floor/floor", bsp.GetFaceMaterialName(bsp.Faces[0]));
    }

    [Fact]
    public void BspFile_RejectsUnsupportedAndTruncatedInputs()
    {
        var goldSrc = new byte[64];
        BinaryPrimitives.WriteInt32LittleEndian(goldSrc.AsSpan(0, 4), 30);
        var gex = Assert.Throws<BspParseException>(() => BspFile.Parse(goldSrc, "old.bsp"));
        Assert.Contains("GoldSrc", gex.Message);

        var ibsp = new byte[64];
        Encoding.ASCII.GetBytes("IBSP", ibsp);
        var iex = Assert.Throws<BspParseException>(() => BspFile.Parse(ibsp, "quake.bsp"));
        Assert.Contains("IBSP", iex.Message);

        byte[] standard = TestEnv.BspBytes();
        byte[] badVersion = (byte[])standard.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(badVersion.AsSpan(4, 4), 22);
        var vex = Assert.Throws<BspParseException>(() => BspFile.Parse(badVersion, "future.bsp"));
        Assert.Contains("Unsupported VBSP version 22", vex.Message);

        byte[] truncated = new byte[200];
        BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(0, 4), BspFile.VbspIdent);
        BinaryPrimitives.WriteInt32LittleEndian(truncated.AsSpan(4, 4), 20);
        var tex = Assert.Throws<BspParseException>(() => BspFile.Parse(truncated, "short.bsp"));
        Assert.Contains("truncated", tex.Message);
        Assert.Throws<BspParseException>(() => BspFile.Parse(new byte[4], "tiny.bsp"));
    }

    [Fact]
    public void BrushReconstructor_RebuildsClosedConvexBrushes()
    {
        var bsp = TestEnv.ParseBsp();
        string Mapper(string m) => "materials/" + m + ".vmat";
        for (int i = 0; i < 7; i++)
        {
            var mesh = BrushReconstructor.ReconstructBrush(bsp, i, Mapper);
            Assert.NotNull(mesh);
            Assert.False(mesh!.IsEmpty);
            Assert.Empty(mesh.ValidateTopology());
            Assert.DoesNotContain(mesh.HalfEdges, h => h.Twin < 0);
            Assert.True(mesh.GetRenderTriangles().Count >= 8, $"brush {i} triangles");
        }
        var floor = BrushReconstructor.ReconstructBrush(bsp, 0, Mapper)!;
        Assert.Equal(-272, floor.Bounds.Min.X, 2);
        Assert.Equal(-272, floor.Bounds.Min.Y, 2);
        Assert.Equal(-16, floor.Bounds.Min.Z, 2);
        // The floor brush is an inverted frustum: its top face is 512 wide, the bottom (z = -16) is 544 wide.
        Assert.Equal(272, floor.Bounds.Max.X, 2);
        Assert.Equal(272, floor.Bounds.Max.Y, 2);
        Assert.Equal(0, floor.Bounds.Max.Z, 2);
        Assert.Contains("materials/floor/floor.vmat", floor.Materials);

        var stripDisp = BrushReconstructor.ReconstructBrush(bsp, 0, Mapper, skipDisplacementSides: true)!;
        Assert.Equal(5, stripDisp.FaceCount);
        Assert.DoesNotContain("materials/floor/floor.vmat", stripDisp.Materials);

        var trigger = BrushReconstructor.ReconstructBrush(bsp, 6, Mapper, forcedSourceMaterial: "tools/toolstrigger")!;
        Assert.All(trigger.Materials, m => Assert.Equal("materials/tools/toolstrigger.vmat", m));
        Assert.Equal(64, trigger.Bounds.Min.X, 2);
        Assert.Equal(128, trigger.Bounds.Max.X, 2);
        Assert.Equal(-32, trigger.Bounds.Min.Y, 2);
        Assert.Equal(64, trigger.Bounds.Max.Z, 2);

        // Every side of the trigger brush is nodraw, so stripping nodraw leaves nothing to build.
        var stripped = BrushReconstructor.ReconstructBrush(bsp, 6, Mapper, stripNodraw: true);
        Assert.True(stripped == null || stripped.IsEmpty || stripped.FaceCount == 0);

        Assert.True(BrushReconstructor.IsTriggerContents(0x40000000 | 0x1));
        Assert.False(BrushReconstructor.IsTriggerContents(BspContents.Hitbox));
        Assert.True(BrushReconstructor.IsClipContents(BspContents.PlayerClip));
        Assert.False(BrushReconstructor.IsClipContents(BspContents.Solid));
    }

    [Fact]
    public void DisplacementBuilder_BuildsPowerTwoTerrain()
    {
        var bsp = TestEnv.ParseBsp();
        var built = DisplacementBuilder.Build(bsp, 0, m => "materials/" + m + ".vmat");
        Assert.Equal("", built.Error);
        Assert.NotNull(built.Mesh);
        Assert.Equal(2, built.Power);
        Assert.Equal(5, built.GridSize);
        Assert.Equal("floor/floor", built.SourceMaterial);
        var mesh = built.Mesh!;
        Assert.Equal(32, mesh.FaceCount);
        Assert.Equal(25, mesh.VertexCount);
        Assert.InRange(mesh.Bounds.Min.X, -256.01, -255.99);
        Assert.InRange(mesh.Bounds.Max.X, 255.99, 256.01);
        Assert.InRange(mesh.Bounds.Min.Z, -0.001, 0.001);
        Assert.InRange(mesh.Bounds.Max.Z, 13.99, 14.01);
        Assert.Contains("materials/floor/floor.vmat", mesh.Materials);
        int triangles = 0;
        for (int f = 0; f < mesh.FaceCount; f++)
        {
            triangles += mesh.TriangulateFace(f).Count;
            Assert.True(mesh.GetFaceNormal(f).Z > 0.2, $"displacement face {f} should face upward");
        }
        Assert.Equal(32, triangles);

        // Grid orientation: vertex (row, col) sits at c0 + u*(c1-c0) + v*(c3-c0) with u = row/4, v = col/4.
        // For row = 1, col = 3 the floor base is (x, y) = (128, -128) and the asymmetric height is 6.5625.
        double u1 = 1.0 / 4.0, v3 = 3.0 / 4.0;
        double expectedZ = 14.0 * System.Math.Sin(System.Math.PI * u1) * System.Math.Sin(System.Math.PI * v3) * (1.0 + 0.25 * (u1 - 0.5));
        Assert.InRange(expectedZ, 6.5, 6.6);
        int gridVertex = -1;
        for (int i = 0; i < mesh.VertexCount; i++)
        {
            var p = mesh.Vertices[i].Position;
            if (System.Math.Abs(p.X - 128.0) < 0.01 && System.Math.Abs(p.Y + 128.0) < 0.01 && System.Math.Abs(p.Z - expectedZ) < 0.01) { gridVertex = i; break; }
        }
        Assert.True(gridVertex >= 0, "displacement vertex (row 1, col 3) is missing at its grid position (transposed grid?)");

        // Vertex colours are white with the Source blend alpha (0.2 + 0.6*u = 0.35 here), never an opacity value.
        var corner = mesh.HalfEdges.First(h => h.Origin == gridVertex);
        Assert.Equal(1f, corner.Color.X, 4);
        Assert.Equal(1f, corner.Color.Y, 4);
        Assert.Equal(1f, corner.Color.Z, 4);
        Assert.InRange(corner.Color.W, 0.349f, 0.351f);
        foreach (var he in mesh.HalfEdges)
        {
            Assert.Equal(1f, he.Color.X, 4);
            Assert.Equal(1f, he.Color.Y, 4);
            Assert.Equal(1f, he.Color.Z, 4);
        }

        var missing = DisplacementBuilder.Build(bsp, 5);
        Assert.NotEqual("", missing.Error);
        Assert.Null(missing.Mesh);
        var badIndex = DisplacementBuilder.Build(bsp, 999);
        Assert.NotEqual("", badIndex.Error);
    }

    [Fact]
    public void FacePlane_MatchesFaceWinding_ForBothSideByteValues()
    {
        var bsp = TestEnv.ParseBsp();
        foreach (var face in bsp.Faces)
        {
            var raw = bsp.GetFaceVertexIndices(face, counterClockwise: false);
            if (raw.Count < 3) continue;
            // Raw Source winding has its right-hand normal on the front side: flip the Newell normal to get the front.
            var front = DPlane.FromPolygon(raw.Select(i => (DVector3)bsp.Vertices[i]).ToList()).Normal * -1.0;
            Assert.True(DVector3.Dot(bsp.GetFacePlane(face).Normal, front) > 0.99);
            // source stores planes in opposite pairs; the side byte is planenum & 1 and must not flip the plane.
            face.Side ^= 1;
            Assert.True(DVector3.Dot(bsp.GetFacePlane(face).Normal, front) > 0.99);
            face.Side ^= 1;
        }
    }

    [Fact]
    public void StaticPropsAndGameLump_AreParsed()
    {
        var bsp = TestEnv.ParseBsp();
        Assert.Single(bsp.GameLumps);
        Assert.Equal("prps", bsp.GameLumps[0].FourCC);
        Assert.Equal(10, bsp.GameLumps[0].Version);
        Assert.NotNull(bsp.StaticProps);
        var sp = bsp.StaticProps!;
        Assert.Equal(10, sp.Version);
        Assert.Single(sp.ModelNames);
        Assert.Equal("models/props_c17/oildrum001.mdl", sp.ModelNames[0]);
        Assert.Single(sp.Props);
        var prop = sp.Props[0];
        Assert.Equal(0, prop.PropType);
        Assert.Equal(0f, prop.Origin.X, 3);
        Assert.Equal(30f, prop.Angles.Yaw, 3);
        Assert.Equal(6, prop.Solid);
        Assert.Equal(1, prop.LeafCount);
    }

    [Fact]
    public void StaticPropGameLump_AcceptsLegacyByteSwappedId()
    {
        // Real Source maps store the id as MAKEID('s','p','r','p') = 0x73707270 (file bytes "prps"). A few old
        // third-party packers wrote the opposite byte order; both spellings must still import the static props.
        byte[] bytes = (byte[])TestEnv.BspBytes().Clone();
        var original = BspFile.Parse(bytes, "synthetic_room.bsp");
        var lump = Assert.Single(original.GameLumps);
        Assert.Equal(StaticPropParser.SprpFourCC, lump.Id);
        int gameStart = lump.FileOffset - 20; // 4 byte count + one 16 byte entry sit in front of the payload
        BitConverter.TryWriteBytes(bytes.AsSpan(gameStart + 4, 4), StaticPropParser.LegacySprpFourCC);

        var legacy = BspFile.Parse(bytes, "synthetic_room.bsp");
        var legacyLump = Assert.Single(legacy.GameLumps);
        Assert.Equal(StaticPropParser.LegacySprpFourCC, legacyLump.Id);
        Assert.Equal("sprp", legacyLump.FourCC);
        Assert.NotNull(legacy.StaticProps);
        Assert.Single(legacy.StaticProps!.Props);
        Assert.Equal("models/props_c17/oildrum001.mdl", legacy.StaticProps.ModelNames[0]);
    }

    [Fact]
    public void DependencyScanner_FindsMaterialsModelsAndSky()
    {
        var bsp = TestEnv.ParseBsp();
        var deps = BspDependencyScanner.Scan(bsp);
        Assert.Equal("sky_test", deps.SkyName);
        Assert.Contains("wall/wall", deps.Materials);
        Assert.Contains("floor/floor", deps.Materials);
        Assert.Contains("patch/wall_patch", deps.Materials);
        Assert.Contains("tools/toolsnodraw", deps.Materials);
        Assert.Contains("models/props_c17/oildrum001.mdl", deps.Models);
        Assert.True(deps.TotalDependencies >= 5);
        Assert.Empty(deps.Sounds);
    }

    [Fact]
    public void StudioModelExtractor_AppliesEveryVvdFixupRunInTableOrder()
    {
        // The VVD fixup table defines the final vertex array: each entry copies one run of raw vertices, in table
        // order. Entries are not grouped by LOD, so LOD 0 indexes can point at runs stored behind lod > 0 entries
        // (real multi-LOD models such as door01_left do this). Skipping non-zero lod entries loses most vertices
        // and leaves broken fragments.
        static void PutI(byte[] b, int o, int v) => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o, 4), v);
        static void PutV(byte[] b, int o, float x, float y, float z)
        {
            BitConverter.TryWriteBytes(b.AsSpan(o, 4), x);
            BitConverter.TryWriteBytes(b.AsSpan(o + 4, 4), y);
            BitConverter.TryWriteBytes(b.AsSpan(o + 8, 4), z);
        }

        const int checksum = 1234;
        // Minimal StudioMDL: one body part, one model, one mesh at vertex offset 0.
        var mdl = new byte[624];
        Encoding.ASCII.GetBytes("IDST").CopyTo(mdl, 0);
        PutI(mdl, 4, 49); PutI(mdl, 8, checksum);
        PutI(mdl, 204, 1); PutI(mdl, 208, 244);                    // one texture struct at 244, material name at 308
        PutI(mdl, 220, 1); PutI(mdl, 224, 1); PutI(mdl, 228, 320); // one skin family, one reference at 320
        PutI(mdl, 232, 1); PutI(mdl, 236, 324);                    // one body part at 324
        PutI(mdl, 244, 64); Encoding.ASCII.GetBytes("test/mat").CopyTo(mdl, 308);
        PutI(mdl, 324, 16); PutI(mdl, 328, 1); PutI(mdl, 336, 36); // part name "Body" at 340, model at 360
        Encoding.ASCII.GetBytes("Body").CopyTo(mdl, 340);
        Encoding.ASCII.GetBytes("mesh").CopyTo(mdl, 360);
        PutI(mdl, 360 + 72, 1); PutI(mdl, 360 + 76, 148);          // one mesh at 508
        PutI(mdl, 508 + 8, 4);                                     // four mesh vertices, vertex offset 0

        // VVD: four raw vertices; two fixup runs: raw[2..4) with lod 1 copied first, then raw[0..2) with lod 0.
        var vvd = new byte[280];
        Encoding.ASCII.GetBytes("IDSV").CopyTo(vvd, 0);
        PutI(vvd, 4, 4); PutI(vvd, 8, checksum);
        PutI(vvd, 12, 2); PutI(vvd, 16, 4); PutI(vvd, 20, 2);      // 2 LODs, LOD 0 uses all 4 reordered vertices
        PutI(vvd, 48, 2); PutI(vvd, 52, 64); PutI(vvd, 56, 88);
        PutI(vvd, 64, 1); PutI(vvd, 68, 2); PutI(vvd, 72, 2);      // fixup 0: lod 1, source vertex 2, count 2
        PutI(vvd, 76, 0); PutI(vvd, 80, 0); PutI(vvd, 84, 2);      // fixup 1: lod 0, source vertex 0, count 2
        (float X, float Y, float Z)[] raw = { (0, 0, 0), (0, 0, 10), (5, 0, 0), (0, 7, 0) };
        for (int i = 0; i < raw.Length; i++) PutV(vvd, 88 + i * 48 + 16, raw[i].X, raw[i].Y, raw[i].Z);
        // Final vertex order: raw2 (5,0,0), raw3 (0,7,0), raw0 (0,0,0), raw1 (0,0,10).

        // VTX: one triangle that uses mesh vertex ids 1, 2 and 3.
        var vtx = new byte[158];
        PutI(vtx, 0, 7); PutI(vtx, 16, checksum); PutI(vtx, 28, 1); PutI(vtx, 32, 36);
        PutI(vtx, 36, 1); PutI(vtx, 40, 8);                        // body part at 44: one model
        PutI(vtx, 44, 1); PutI(vtx, 48, 8);                        // model at 52: one LOD
        PutI(vtx, 52, 1); PutI(vtx, 56, 12);                       // LOD at 64: one mesh
        PutI(vtx, 64, 1); PutI(vtx, 68, 9);                        // mesh at 73: one strip group
        const int sg = 73;
        PutI(vtx, sg, 3); PutI(vtx, sg + 4, 25); PutI(vtx, sg + 8, 3); PutI(vtx, sg + 12, 79);
        PutI(vtx, sg + 16, 1); PutI(vtx, sg + 20, 52);
        for (int i = 0; i < 3; i++) BinaryPrimitives.WriteUInt16LittleEndian(vtx.AsSpan(sg + 25 + i * 9 + 4, 2), (ushort)(i + 1));
        PutI(vtx, sg + 52, 3); PutI(vtx, sg + 56, 0); vtx[sg + 52 + 18] = 1; // strip of 3 indices, triangle list
        BinaryPrimitives.WriteUInt16LittleEndian(vtx.AsSpan(sg + 79, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(vtx.AsSpan(sg + 81, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(vtx.AsSpan(sg + 83, 2), 2);

        string tempDir = TestEnv.NewTempDir("model");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "models", "test"));
            File.WriteAllBytes(Path.Combine(tempDir, "models", "test", "fixup_test.mdl"), mdl);
            File.WriteAllBytes(Path.Combine(tempDir, "models", "test", "fixup_test.vvd"), vvd);
            File.WriteAllBytes(Path.Combine(tempDir, "models", "test", "fixup_test.dx90.vtx"), vtx);
            using var vfs = new VirtualFileSystem();
            vfs.AddLooseDirectory(tempDir, "Model Dir", VfsLayerCategory.AddonDirectory, 100);

            var model = StudioModelExtractor.Extract(vfs, "models/test/fixup_test.mdl");
            var mesh = Assert.Single(Assert.Single(model.BodyParts).Meshes);
            Assert.Equal("test/mat", mesh.Material);
            Assert.Equal(new[] { 0, 1, 2 }, mesh.Indices);
            Assert.Equal(3, mesh.Vertices.Count);
            Assert.Equal(new System.Numerics.Vector3(0, 7, 0), mesh.Vertices[0].Position);
            Assert.Equal(new System.Numerics.Vector3(0, 0, 0), mesh.Vertices[1].Position);
            Assert.Equal(new System.Numerics.Vector3(0, 0, 10), mesh.Vertices[2].Position);
        }
        finally { TestEnv.TryDelete(tempDir); }
    }
}
