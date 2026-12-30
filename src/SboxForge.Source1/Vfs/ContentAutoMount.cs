using SboxForge.Core.Document;

namespace SboxForge.Source1.Vfs;

/// <summary>
/// Finds Source 1 content installed on this machine so imported maps resolve their materials and models without
/// manual setup: every Steam library's Source game folders (VPK archives), Garry's Mod addons (folders and .gma
/// archives) and Garry's Mod Workshop items (GMA archives and loose content folders).
/// </summary>
public static class ContentAutoMount
{
    public sealed class AutoMountResult
    {
        public List<GameMountSetting> Mounts { get; } = new();
        public List<string> Games { get; } = new();
        public int GameFolderCount { get; set; }
        public int LooseCount { get; set; }
        public int GmaCount { get; set; }
        public int WorkshopCount { get; set; }
    }

    private static readonly HashSet<string> SourceBaseDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "hl2", "ep2", "episodic", "hl2mp", "lostcoast", "hl2_complete", "cstrike", "tf", "portal", "portal2",
        "left4dead", "left4dead2", "dod", "swarm", "sdk", "source2007", "source2013",
    };

    private static readonly HashSet<string> SkipSubDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "platform", "steamapps", "addons", "workshop", "download", "cache", ".git", "lua", "cfg", "resource", "scripts",
    };

    private static readonly string[] ContentMarkers = { "materials", "models", "sound", "sprites" };

    public static AutoMountResult Discover(string? steamPath = null)
    {
        var result = new AutoMountResult();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gmodDirs = new List<string>();

        foreach (string library in SteamLibraryDetector.GetLibraryFolders(steamPath))
        {
            string? common = FindCommonDir(library);
            if (common != null)
            {
                foreach (string install in SafeSubdirs(common))
                {
                    string installName = Path.GetFileName(install);
                    foreach (string gameDir in EnumerateGameDirs(install))
                    {
                        if (!SafeFiles(gameDir, "*_dir.vpk").Any()) continue;
                        string dirName = Path.GetFileName(gameDir);
                        bool isGmod = dirName.Equals("garrysmod", StringComparison.OrdinalIgnoreCase);
                        string label = GameLabel(installName, dirName, isGmod);
                        int priority = isGmod ? 50 : SourceBaseDirs.Contains(dirName) ? 20 : 10;
                        if (AddMount(result, seen, new GameMountSetting
                            {
                                Name = "VPK: " + label, Path = gameDir, Game = label, Kind = GameMountKind.VpkDirectory, Enabled = true, Priority = priority,
                            }))
                        {
                            result.GameFolderCount++;
                            if (!result.Games.Contains(label)) result.Games.Add(label);
                            if (isGmod) gmodDirs.Add(gameDir);
                        }
                    }
                }
            }
            string workshop = Path.Combine(library, "steamapps", "workshop", "content", "4000");
            if (Directory.Exists(workshop)) DiscoverWorkshop(result, seen, workshop);
        }

        foreach (string gmodDir in gmodDirs) DiscoverGmodExtras(result, seen, gmodDir);
        return result;
    }

    private static void DiscoverGmodExtras(AutoMountResult result, HashSet<string> seen, string gmodDir)
    {
        // Loose files placed directly in the game folder override the VPKs (same rule the game uses).
        if (AddMount(result, seen, new GameMountSetting
            {
                Name = "Loose: garrysmod folder", Path = gmodDir, Game = "Garry's Mod", Kind = GameMountKind.LooseDirectory, Enabled = true, Priority = 60,
            })) result.LooseCount++;

        string addons = Path.Combine(gmodDir, "addons");
        if (!Directory.Exists(addons)) return;
        foreach (string dir in SafeSubdirs(addons))
        {
            if (AddMount(result, seen, new GameMountSetting
                {
                    Name = "Addon: " + Path.GetFileName(dir), Path = dir, Game = "Garry's Mod addons", Kind = GameMountKind.AddonDirectory, Enabled = true, Priority = 160,
                })) result.LooseCount++;
        }
        foreach (string gma in SafeFiles(addons, "*.gma"))
        {
            if (!GmaLayer.HasGmaSignature(gma)) continue;
            if (AddMount(result, seen, new GameMountSetting
                {
                    Name = "Addon GMA: " + Path.GetFileName(gma), Path = gma, Game = "Garry's Mod addons", Kind = GameMountKind.GmaArchive, Enabled = true, Priority = 150,
                })) result.GmaCount++;
        }
    }

    private static void DiscoverWorkshop(AutoMountResult result, HashSet<string> seen, string workshopDir)
    {
        foreach (string item in SafeSubdirs(workshopDir))
        {
            bool added = false;
            var gmaFiles = new List<string>(SafeFiles(item, "*.gma"));
            foreach (string sub in SafeSubdirs(item)) gmaFiles.AddRange(SafeFiles(sub, "*.gma"));
            foreach (string gma in gmaFiles)
            {
                if (!GmaLayer.HasGmaSignature(gma)) continue;
                if (AddMount(result, seen, new GameMountSetting
                    {
                        Name = "Workshop GMA: " + Path.GetFileName(Path.GetDirectoryName(gma)) + "/" + Path.GetFileName(gma), Path = gma,
                        Game = "Garry's Mod Workshop", Kind = GameMountKind.GmaArchive, Enabled = true, Priority = 140,
                    })) { result.GmaCount++; added = true; }
            }
            string? contentRoot = FindContentRoot(item, 2);
            if (contentRoot != null)
            {
                if (AddMount(result, seen, new GameMountSetting
                    {
                        Name = "Workshop: " + Path.GetFileName(item), Path = contentRoot, Game = "Garry's Mod Workshop",
                        Kind = GameMountKind.AddonDirectory, Enabled = true, Priority = 140,
                    })) { result.LooseCount++; added = true; }
            }
            if (added) result.WorkshopCount++;
        }
    }

    private static bool AddMount(AutoMountResult result, HashSet<string> seen, GameMountSetting mount)
    {
        if (string.IsNullOrWhiteSpace(mount.Path)) return false;
        string full;
        try { full = Path.GetFullPath(mount.Path); } catch { return false; }
        if (!seen.Add(mount.Kind + "|" + full)) return false;
        mount.Path = full;
        result.Mounts.Add(mount);
        return true;
    }

    /// <summary>The install folder itself plus its direct subfolders (game dirs such as hl2, ep2, cstrike, garrysmod).</summary>
    private static IEnumerable<string> EnumerateGameDirs(string installDir)
    {
        yield return installDir;
        foreach (string sub in SafeSubdirs(installDir))
        {
            if (SkipSubDirs.Contains(Path.GetFileName(sub))) continue;
            yield return sub;
        }
    }

    private static string GameLabel(string installName, string dirName, bool isGmod)
    {
        if (isGmod) return "Garry's Mod";
        string pretty = installName.Replace('_', ' ');
        return string.Equals(pretty, dirName, StringComparison.OrdinalIgnoreCase) ? pretty : $"{pretty} ({dirName})";
    }

    private static string? FindCommonDir(string library)
    {
        foreach (string candidate in new[] { Path.Combine(library, "steamapps", "common"), Path.Combine(library, "SteamApps", "common") })
            if (Directory.Exists(candidate)) return candidate;
        return null;
    }

    private static string? FindContentRoot(string dir, int depth)
    {
        try
        {
            foreach (string marker in ContentMarkers)
                if (Directory.Exists(Path.Combine(dir, marker))) return dir;
            if (depth <= 0) return null;
            foreach (string sub in SafeSubdirs(dir))
            {
                string? found = FindContentRoot(sub, depth - 1);
                if (found != null) return found;
            }
        }
        catch { /* unreadable folder */ }
        return null;
    }

    private static IEnumerable<string> SafeSubdirs(string dir)
    {
        try
        {
            return Directory.EnumerateDirectories(dir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(dir, pattern, SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
