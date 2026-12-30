using System.Numerics;
using SboxForge.Core.Document;
using SboxForge.Core.Math;
using SboxForge.Core.Mesh;
using SboxForge.Source1.Vfs;
using SboxForge.Source1.Vmt;
using SboxForge.Tests.Fixtures;

namespace SboxForge.Tests;

public class OverlayTests
{
    private static MapEntity AddEntity(MapDocument doc, string cls, Vector3 origin, params (string Key, string Value)[] kv)
    {
        var e = new MapEntity { ClassName = cls };
        e.Set("classname", cls);
        e.Origin = origin;
        foreach (var (k, v) in kv) e.Set(k, v);
        doc.AddEntity(e);
        return e;
    }

    [Fact]
    public void LightRangeSphere_UsesDistanceAndColour()
    {
        var doc = new MapDocument();
        AddEntity(doc, "light", new Vector3(10, 20, 30), ("_distance", "300"), ("_light", "255 0 0 200"));
        var lines = EntityOverlayBuilder.Build(doc);
        var center = new Vector3(10, 20, 30);
        Assert.Equal(3 * 24, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.InRange(Vector3.Distance(l.A, center), 299.5f, 300.5f);
            Assert.InRange(Vector3.Distance(l.B, center), 299.5f, 300.5f);
            Assert.True(l.Color.X > 0.9f && l.Color.Y < 0.05f && l.Color.Z < 0.05f, "red light colour expected");
            Assert.InRange(l.Color.W, 0.4f, 0.5f);
        });
    }

    [Fact]
    public void LightRangeSphere_FallsBackToDefaultRangeAndColour()
    {
        var doc = new MapDocument();
        AddEntity(doc, "light_dynamic", new Vector3(0, 0, 0));
        var lines = EntityOverlayBuilder.Build(doc);
        Assert.Equal(72, lines.Count);
        Assert.All(lines, l => Assert.InRange(Vector3.Distance(l.A, Vector3.Zero), 255.5f, 256.5f));
        Assert.All(lines, l => Assert.True(l.Color.X >= l.Color.Y && l.Color.Y >= l.Color.Z));
    }

    [Fact]
    public void LightEnvironment_DrawsSunArrowAlongAngles()
    {
        var doc = new MapDocument();
        var origin = new Vector3(0, 0, 256);
        AddEntity(doc, "light_environment", origin, ("angles", "0 0 0"), ("_light", "255 244 224 500"));
        var lines = EntityOverlayBuilder.Build(doc);
        Assert.NotEmpty(lines);
        // The shaft is the longest line: from the entity origin along +X for yaw 0 / pitch 0.
        var shaft = lines.OrderByDescending(l => Vector3.Distance(l.A, l.B)).First();
        Assert.Equal(origin, shaft.A);
        Vector3 dir = Vector3.Normalize(shaft.B - shaft.A);
        Assert.True(dir.X > 0.9999f && MathF.Abs(dir.Y) < 1e-4f && MathF.Abs(dir.Z) < 1e-4f, $"sun direction {dir}");
        Assert.True(shaft.B.X > 300f);
        // Arrow head and sun disc stay near the origin / tip.
        Assert.Contains(lines, l => Vector3.Distance(l.A, origin) < 30f && Vector3.Distance(l.A, l.B) < 25f);
        Assert.Contains(lines, l => Vector3.Distance(l.A, shaft.B) < 0.01f);

        // Yaw 90 turns the arrow towards +Y.
        var turned = new MapDocument();
        AddEntity(turned, "light_environment", Vector3.Zero, ("angles", "0 90 0"));
        var shaft2 = EntityOverlayBuilder.Build(turned).OrderByDescending(l => Vector3.Distance(l.A, l.B)).First();
        Vector3 dir2 = Vector3.Normalize(shaft2.B - shaft2.A);
        Assert.True(dir2.Y > 0.999f, $"yaw 90 direction {dir2}");
    }

    [Fact]
    public void SpotLight_DrawsConeFromOrigin()
    {
        var doc = new MapDocument();
        AddEntity(doc, "light_spot", Vector3.Zero, ("_distance", "200"), ("_cone", "45"), ("angles", "0 0 0"));
        var lines = EntityOverlayBuilder.Build(doc);
        Assert.NotEmpty(lines);
        // Rim at range 200 along +X with radius tan(45) * 200 = 200, so nothing reaches past the range.
        Assert.All(lines, l => Assert.InRange(l.A.X, -0.01f, 200.01f));
        Assert.Contains(lines, l => MathF.Abs(l.A.X - 200f) < 0.01f && (MathF.Abs(l.A.Y) > 1f || MathF.Abs(l.A.Z) > 1f));
        // Four spokes and the rim ring: exactly four lines start at the light origin.
        Assert.Equal(4, lines.Count(l => l.A == Vector3.Zero));
        Assert.True(lines.Count >= 4 + 24);
    }

    [Fact]
    public void TriggersAndClips_DrawWireBoxesWithDiagonals()
    {
        var doc = new MapDocument();
        doc.AddObject(new MapObject { Kind = MapObjectKind.Trigger, Mesh = MeshPrimitives.Box(64, 64, 64) });
        doc.AddObject(new MapObject
        {
            Kind = MapObjectKind.Clip, Mesh = MeshPrimitives.Box(32, 64, 128),
            Transform = new Transform3D(new Vector3(200, 0, 0), Quaternion.Identity, Vector3.One),
        });
        var lines = EntityOverlayBuilder.Build(doc);
        Assert.Equal(32, lines.Count); // 12 edges + 4 diagonals per box

        var trigLines = lines.Where(l => l.A.X <= 32.01f && l.B.X <= 32.01f).ToList();
        var clipLines = lines.Where(l => l.A.X >= 183.99f && l.B.X >= 183.99f).ToList();
        Assert.Equal(16, trigLines.Count);
        Assert.Equal(16, clipLines.Count);

        // A space diagonal connects opposite corners of the trigger box (-32,-32,0) -> (32,32,64).
        Assert.Contains(trigLines, l =>
            Vector3.Distance(l.A, new Vector3(-32, -32, 0)) < 0.01f && Vector3.Distance(l.B, new Vector3(32, 32, 64)) < 0.01f);
        // Trigger boxes are cyan, clip boxes blue-grey.
        Assert.All(trigLines, l => Assert.True(l.Color.Y > l.Color.X && l.Color.Z > l.Color.X));
        Assert.All(clipLines, l => Assert.True(l.Color.Z > l.Color.X && l.Color.Z > l.Color.Y));
    }

    [Fact]
    public void Build_RespectsIncludeLightsAndLineCap()
    {
        var doc = new MapDocument();
        AddEntity(doc, "light", new Vector3(0, 0, 512), ("_distance", "128"));
        doc.AddObject(new MapObject { Kind = MapObjectKind.Clip, Mesh = MeshPrimitives.Box(64, 64, 64) });

        var withoutLights = EntityOverlayBuilder.Build(doc, includeLights: false);
        Assert.Equal(16, withoutLights.Count);
        Assert.All(withoutLights, l => Assert.True(l.A.Z <= 64.01f && l.B.Z <= 64.01f, "only the clip box should remain"));

        Assert.Equal(5, EntityOverlayBuilder.Build(doc, true, maxLines: 5).Count);
        Assert.Empty(EntityOverlayBuilder.Build(doc, true, maxLines: 0));
        Assert.Empty(EntityOverlayBuilder.Build(null));
    }

    [Fact]
    public void BrushlessTriggerEntity_GetsOriginBox()
    {
        var doc = new MapDocument();
        AddEntity(doc, "trigger_once", new Vector3(48, 0, 16));
        var lines = EntityOverlayBuilder.Build(doc);
        Assert.Equal(16, lines.Count);
        Assert.All(lines, l => Assert.InRange(l.A.X, 31.99f, 64.01f));
    }
}

public class MaterialPreviewResolverTests
{
    private static (byte R, byte G, byte B, byte A) PixelAt((int Width, int Height, byte[] Rgba) image, int x, int y)
    {
        int o = (y * image.Width + x) * 4;
        return (image.Rgba[o], image.Rgba[o + 1], image.Rgba[o + 2], image.Rgba[o + 3]);
    }

    [Fact]
    public void WaterVmtWithoutTexture_GetsDeterministicBluePreview()
    {
        string dir = TestEnv.NewTempDir("waterpreview");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "materials", "water"));
            File.WriteAllText(Path.Combine(dir, "materials", "water", "test_water.vmt"),
                "\"Water\"\n{\n\t\"$bottommaterial\" \"water/missing_bottom\"\n\t\"$color2\" \"[0.3 0.55 0.85]\"\n}\n");
            using var vfs = new VirtualFileSystem();
            vfs.AddLooseDirectory(dir, "Test water");

            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "water/test_water"));
            var look = MaterialPreviewResolver.Resolve(vfs, "water/test_water");
            Assert.True(look.Known);
            Assert.True(look.Translucent);
            Assert.True(look.Procedural);
            Assert.Null(look.TextureRef);
            Assert.InRange(look.Tint.X, 0.29f, 0.31f);
            Assert.InRange(look.Tint.Z, 0.84f, 0.86f);
            Assert.InRange(look.Alpha, 0.65f, 0.75f);

            var rgba = MaterialPreviewResolver.TryLoadRgba(vfs, "water/test_water");
            Assert.NotNull(rgba);
            Assert.Equal(64, rgba!.Value.Width);
            Assert.Equal(64, rgba.Value.Height);
            // Every pixel is opaque and clearly blue-tinted by $color2.
            for (int y = 0; y < 64; y += 8)
            {
                for (int x = 0; x < 64; x += 8)
                {
                    var px = PixelAt(rgba.Value, x, y);
                    Assert.Equal(255, px.A);
                    Assert.True(px.B > px.R + 30, $"blue water tint expected at {x},{y}: {px}");
                }
            }
            var again = MaterialPreviewResolver.TryLoadRgba(vfs, "water/test_water");
            Assert.NotNull(again);
            Assert.Equal(rgba.Value.Rgba, again!.Value.Rgba);
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void WaterVmt_BlendsTheBottomMaterialWhenPresent()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        string dir = TestEnv.NewTempDir("waterbottom");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "materials", "water"));
            File.WriteAllText(Path.Combine(dir, "materials", "water", "test_bottom.vmt"),
                "\"LightmappedGeneric\"\n{\n\t\"$basetexture\" \"wall/wall\"\n}\n");
            File.WriteAllText(Path.Combine(dir, "materials", "water", "canal.vmt"),
                "\"Water\"\n{\n\t\"$bottommaterial\" \"water/test_bottom\"\n\t\"$color2\" \"[0.35 0.6 0.8]\"\n}\n");
            vfs.AddLooseDirectory(dir, "Test water");

            var look = MaterialPreviewResolver.Resolve(vfs, "water/canal");
            Assert.True(look.Procedural);
            Assert.True(look.Translucent);
            var rgba = MaterialPreviewResolver.TryLoadRgba(vfs, "water/canal");
            Assert.NotNull(rgba);
            Assert.Equal(64, rgba!.Value.Width);
            // The brick-red bottom wall (142, 90, 68) mixed with blue water gives a pixel where blue still beats red noticeably less than red beats blue in the wall.
            var px = PixelAt(rgba.Value, 10, 10);
            Assert.Equal(255, px.A);
            Assert.True(px.B > px.G, $"water tint over the bottom texture expected: {px}");
        }
        finally
        {
            TestEnv.TryDelete(dir);
            vfs.Dispose();
        }
    }

    [Fact]
    public void RefractVmtWithoutTexture_GetsPartialAlphaGlassPreview()
    {
        string dir = TestEnv.NewTempDir("refractpreview");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "materials", "glass"));
            File.WriteAllText(Path.Combine(dir, "materials", "glass", "refract_test.vmt"),
                "\"Refract\"\n{\n\t\"$refracttint\" \"[0.8 0.9 0.95]\"\n}\n");
            using var vfs = new VirtualFileSystem();
            vfs.AddLooseDirectory(dir, "Test glass");

            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "glass/refract_test"));
            var look = MaterialPreviewResolver.Resolve(vfs, "glass/refract_test");
            Assert.True(look.Translucent);
            Assert.True(look.Procedural);
            Assert.InRange(look.Alpha, 0.40f, 0.50f);
            Assert.InRange(look.Tint.X, 0.79f, 0.81f);

            var rgba = MaterialPreviewResolver.TryLoadRgba(vfs, "glass/refract_test");
            Assert.NotNull(rgba);
            var px = PixelAt(rgba.Value, 32, 32);
            Assert.InRange(px.A, 100, 180);
            Assert.True(px.B >= px.R, "cool glass tint expected");
        }
        finally { TestEnv.TryDelete(dir); }
    }

    [Fact]
    public void OpaqueAndTranslucentVmtFlags_KeepLegacyTextureLoading()
    {
        var (vfs, _, _) = TestEnv.LoadImporter();
        try
        {
            // The synthetic pakfile has a plain wall material and a $translucent floor material.
            Assert.False(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "wall/wall"));
            var wall = MaterialPreviewResolver.TryLoadRgba(vfs, "wall/wall");
            Assert.NotNull(wall);
            Assert.Equal(32, wall!.Value.Width);
            Assert.Equal(32 * 32 * 4, wall.Value.Rgba.Length);

            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "floor/floor"));
            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "materials/floor/floor.vmt"));
            var floorLook = MaterialPreviewResolver.Resolve(vfs, "floor/floor");
            Assert.True(floorLook.Translucent);
            Assert.False(floorLook.Procedural);
            Assert.Equal(Vector4.One, floorLook.Tint);
            var floor = MaterialPreviewResolver.TryLoadRgba(vfs, "floor/floor");
            Assert.NotNull(floor);
            Assert.Equal(16, floor!.Value.Width);
            Assert.Equal(16 * 16 * 4, floor.Value.Rgba.Length);

            // Missing materials, model references and generated sboxforge materials have no preview.
            Assert.Null(MaterialPreviewResolver.TryLoadRgba(vfs, "does/not/exist"));
            Assert.Null(MaterialPreviewResolver.TryLoadRgba(vfs, "models/props/crate.mdl"));
            Assert.Null(MaterialPreviewResolver.TryLoadRgba(vfs, "sboxforge/tools_trigger"));
            Assert.Null(MaterialPreviewResolver.TryLoadRgba(null, "water/anything"));
            Assert.False(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "does/not/exist"));

            // Name-based fallback still marks glass/water/window materials as see-through when no VMT exists.
            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(null, "glass/glasswindow001a"));
            Assert.True(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "water/missing"));
            Assert.False(MaterialPreviewResolver.IsTranslucentMaterial(vfs, "brick/brick_red"));
        }
        finally { vfs.Dispose(); }
    }
}
