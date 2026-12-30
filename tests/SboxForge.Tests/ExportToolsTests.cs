using SboxForge.Core.Support;
using SboxForge.SboxExport;

namespace SboxForge.Tests;

public class ExportToolsTests
{
    private const string ReleaseJson = """
    {
      "tag_name": "v1.2.0",
      "name": "SboxForge 1.2.0",
      "html_url": "https://github.com/kiwithefox/SboxForge/releases/tag/v1.2.0",
      "published_at": "2026-12-01T10:00:00Z",
      "body": "  New features.\n  ",
      "assets": [
        { "name": "SboxForge-Setup-1.2.0.exe", "browser_download_url": "https://github.com/kiwithefox/SboxForge/releases/download/v1.2.0/SboxForge-Setup-1.2.0.exe" },
        { "name": "source.zip", "browser_download_url": "https://example.invalid/source.zip" }
      ]
    }
    """;

    // ------------------------------------------------------------------ UpdateChecker

    [Fact]
    public void ParseRelease_NewerTag_ReportsUpdateWithInstallerAsset()
    {
        var r = UpdateChecker.ParseRelease(ReleaseJson, "1.0.0");
        Assert.True(r.Succeeded);
        Assert.True(r.HasUpdate);
        Assert.Equal("1.0.0", r.CurrentVersion);
        Assert.Equal("1.2.0", r.LatestVersion);
        Assert.Equal("SboxForge 1.2.0", r.ReleaseName);
        Assert.Equal("New features.", r.Notes);
        Assert.Equal("2026-12-01T10:00:00Z", r.PublishedAt);
        Assert.Equal("https://github.com/kiwithefox/SboxForge/releases/tag/v1.2.0", r.ReleaseUrl);
        Assert.Equal("https://github.com/kiwithefox/SboxForge/releases/download/v1.2.0/SboxForge-Setup-1.2.0.exe", r.DownloadUrl);
    }

    [Fact]
    public void ParseRelease_SameOrOlderTag_ReportsNoUpdate()
    {
        var same = UpdateChecker.ParseRelease(ReleaseJson, "1.2.0");
        Assert.False(same.HasUpdate);
        Assert.True(same.Succeeded);
        Assert.False(UpdateChecker.ParseRelease(ReleaseJson, "v1.2.0.0").HasUpdate);
        Assert.False(UpdateChecker.ParseRelease(ReleaseJson, "1.3.0").HasUpdate);
        Assert.False(UpdateChecker.ParseRelease(ReleaseJson, "2.0").HasUpdate);
    }

    [Fact]
    public void ParseRelease_WithoutSetupAsset_UsesFallbackExecutableOrEmpty()
    {
        const string onlyZip = """{ "tag_name": "v1.2.0", "assets": [ { "name": "source.zip", "browser_download_url": "https://example.invalid/source.zip" } ] }""";
        var zipOnly = UpdateChecker.ParseRelease(onlyZip, "1.0.0");
        Assert.True(zipOnly.HasUpdate);
        Assert.Equal("", zipOnly.DownloadUrl);
        Assert.Equal(UpdateChecker.ReleasesPageUrl, zipOnly.ReleaseUrl);

        const string otherExe = """{ "tag_name": "v1.2.0", "assets": [ { "name": "Helper.exe", "browser_download_url": "https://example.invalid/Helper.exe" } ] }""";
        Assert.Equal("https://example.invalid/Helper.exe", UpdateChecker.ParseRelease(otherExe, "1.0.0").DownloadUrl);
    }

    [Fact]
    public void ParseRelease_TrimsLongNotes()
    {
        // The raw string literal holds the JSON escape \n as two characters; replace that exact text.
        string json = ReleaseJson.Replace("  New features.\\n  ", new string('x', UpdateChecker.MaxNotesLength + 500));
        var r = UpdateChecker.ParseRelease(json, "1.0.0");
        Assert.True(r.Notes.Length <= UpdateChecker.MaxNotesLength + 5);
        Assert.EndsWith("...", r.Notes);
        Assert.True(r.HasUpdate);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{ \"tag_name\": 12 }")]
    [InlineData("{ \"tag_name\": \"  \" }")]
    public void ParseRelease_MalformedJson_ReportsError(string json)
    {
        var r = UpdateChecker.ParseRelease(json, "1.0.0");
        Assert.False(r.HasUpdate);
        Assert.False(r.Succeeded);
        Assert.NotEqual("", r.Error);
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData("v1.0.0", "1.0.0.0", 0)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("1.0.1", "1.0.0", 1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("v2.0.0", "1.99.99", 1)]
    [InlineData("1.2.0-beta", "1.2.0", 0)]
    [InlineData("1.2.0+build5", "1.2.0", 0)]
    [InlineData("  v1.3.0  ", "1.2.9", 1)]
    public void CompareVersions_ComparesDottedNumbers(string a, string b, int expected)
    {
        Assert.Equal(expected, UpdateChecker.CompareVersions(a, b));
        Assert.Equal(-expected, UpdateChecker.CompareVersions(b, a));
    }

    [Theory]
    [InlineData(" v1.2.3 ", "1.2.3")]
    [InlineData("V2.0", "2.0")]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeVersion_StripsWhitespaceAndLeadingV(string? input, string expected)
    {
        Assert.Equal(expected, UpdateChecker.NormalizeVersion(input));
    }

    // ------------------------------------------------------------------ ResourceCompilerBridge

    private static string MakeTempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "sboxforge_" + tag + "_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void FindCompilerInCommonRoots_FindsSteamSboxInstall()
    {
        string temp = MakeTempDir("rc");
        try
        {
            string common = Path.Combine(temp, "steamapps", "common");
            string exe = Path.Combine(common, "sbox", "bin", "win64", "resourcecompiler.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllBytes(exe, Array.Empty<byte>());

            // An unrelated game folder must not hide the s&box install.
            Directory.CreateDirectory(Path.Combine(common, "SomeOtherGame", "bin", "win64"));

            string? found = ResourceCompilerBridge.FindCompilerInCommonRoots(new[] { common });
            Assert.NotNull(found);
            Assert.Equal(Path.GetFullPath(exe), found!, ignoreCase: true);
        }
        finally { TryDelete(temp); }
    }

    [Fact]
    public void FindCompilerInCommonRoots_FindsGameBinLayoutAndRootThatIsSbox()
    {
        string temp = MakeTempDir("rc2");
        try
        {
            string common = Path.Combine(temp, "common");
            string exe = Path.Combine(common, "Sbox", "game", "bin", "win64", "resourcecompiler.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
            File.WriteAllBytes(exe, Array.Empty<byte>());
            string? found = ResourceCompilerBridge.FindCompilerInCommonRoots(new[] { common });
            Assert.NotNull(found);
            Assert.Equal(Path.GetFullPath(exe), found!, ignoreCase: true);

            // A root that is itself an s&box folder (portable layout) is checked directly.
            string portable = Path.Combine(temp, "sbox-portable");
            string portableExe = Path.Combine(portable, "bin", "win64", "resourcecompiler.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(portableExe)!);
            File.WriteAllBytes(portableExe, Array.Empty<byte>());
            string? portableFound = ResourceCompilerBridge.FindCompilerInCommonRoots(new[] { portable });
            Assert.NotNull(portableFound);
            Assert.Equal(Path.GetFullPath(portableExe), portableFound!, ignoreCase: true);
        }
        finally { TryDelete(temp); }
    }

    [Fact]
    public void FindCompilerInCommonRoots_MissingRootsOrNoSboxInstall_ReturnsNull()
    {
        string temp = MakeTempDir("rc3");
        try
        {
            string common = Path.Combine(temp, "common");
            string otherExe = Path.Combine(common, "SomeOtherGame", "bin", "win64", "resourcecompiler.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(otherExe)!);
            File.WriteAllBytes(otherExe, Array.Empty<byte>());

            Assert.Null(ResourceCompilerBridge.FindCompilerInCommonRoots(new[] { common }));
            Assert.Null(ResourceCompilerBridge.FindCompilerInCommonRoots(new[] { Path.Combine(temp, "does-not-exist") }));
            Assert.Null(ResourceCompilerBridge.FindCompilerInCommonRoots(Array.Empty<string>()));
            Assert.Null(ResourceCompilerBridge.FindCompilerInCommonRoots(null));
        }
        finally { TryDelete(temp); }
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* best effort cleanup */ }
    }
}
