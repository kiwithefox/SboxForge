using SboxForge.Source1.Bsp;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;

namespace SboxForge.Tests.Fixtures;

/// <summary>Shared helpers for tests that need the synthetic BSP or temporary output directories.</summary>
public static class TestEnv
{
    private static byte[]? _bspBytes;

    public static byte[] BspBytes() => _bspBytes ??= SyntheticBspBuilder.Build();

    public static BspFile ParseBsp() => BspFile.Parse(BspBytes(), "synthetic_room.bsp");

    public static (VirtualFileSystem Vfs, BspFile Bsp, BspImporter Importer) LoadImporter()
    {
        var bsp = ParseBsp();
        var vfs = new VirtualFileSystem();
        if (bsp.PakfileBytes != null) vfs.AddPakfile(bsp.PakfileBytes, "Synthetic Pakfile", 1000);
        var importer = new BspImporter(vfs);
        return (vfs, bsp, importer);
    }

    public static string NewTempDir(string label)
    {
        string root = Path.Combine(Path.GetTempPath(), "sboxforge_tests");
        Directory.CreateDirectory(root);
        string dir = Path.Combine(root, label + "_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* temp cleanup */ }
    }
}
