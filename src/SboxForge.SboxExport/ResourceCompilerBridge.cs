using System.Diagnostics;
using System.Text;
using SboxForge.Source1.Vfs;

namespace SboxForge.SboxExport;

/// <summary>Optional bridge to s&amp;box's resourcecompiler.exe for turning .vmap files into compiled map resources.</summary>
public static class ResourceCompilerBridge
{
    private static readonly string[] CompilerNames = { "resourcecompiler.exe", "resourcecompiler" };

    /// <summary>Compiler locations relative to an s&amp;box install folder, in the order they are tried.</summary>
    private static readonly string[] RelativeCompilerPaths =
    {
        Path.Combine("bin", "win64", "resourcecompiler.exe"),
        Path.Combine("game", "bin", "win64", "resourcecompiler.exe"),
        Path.Combine("bin", "linuxsteamrt64", "resourcecompiler"),
        Path.Combine("game", "bin", "linuxsteamrt64", "resourcecompiler"),
    };

    /// <summary>
    /// Finds resourcecompiler. An explicit path is checked alone: when it does not exist the result is null (the
    /// caller asked for that specific install). Without an explicit path, PATH is searched first, then every Steam
    /// library (plus the default Steam folders) for an s&amp;box install.
    /// </summary>
    public static string? FindCompiler(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in CompilerNames)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), name);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch { /* malformed PATH entry */ }
            }
        }
        return FindCompilerInCommonRoots(SteamCommonRoots());
    }

    /// <summary>The "steamapps/common" folders of every Steam library, plus the default Steam locations.</summary>
    public static List<string> SteamCommonRoots()
    {
        var roots = new List<string>();
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string full = Path.GetFullPath(path);
                if (Directory.Exists(full) && !roots.Contains(full, StringComparer.OrdinalIgnoreCase)) roots.Add(full);
            }
            catch { /* malformed path */ }
        }
        try
        {
            foreach (string library in SteamLibraryDetector.GetLibraryFolders())
            {
                Add(Path.Combine(library, "steamapps", "common"));
                Add(Path.Combine(library, "SteamApps", "common"));
            }
        }
        catch { /* Steam library scan failed */ }
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.Combine(pf86, "Steam", "steamapps", "common"));
        Add(Path.Combine(pf, "Steam", "steamapps", "common"));
        Add(Path.Combine(home, ".steam", "steam", "steamapps", "common"));
        Add(Path.Combine(home, ".local", "share", "Steam", "steamapps", "common"));
        return roots;
    }

    /// <summary>
    /// Searches Steam "common" folders for an s&amp;box install (a folder whose name starts with "sbox") that contains
    /// resourcecompiler. A root that is itself an s&amp;box folder is checked too.
    /// </summary>
    public static string? FindCompilerInCommonRoots(IEnumerable<string>? commonRoots)
    {
        if (commonRoots == null) return null;
        foreach (string root in commonRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            foreach (string installDir in CandidateInstallDirs(root))
            {
                foreach (string relative in RelativeCompilerPaths)
                {
                    try
                    {
                        string candidate = Path.Combine(installDir, relative);
                        if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                    }
                    catch { /* malformed path */ }
                }
            }
        }
        return null;
    }

    private static IEnumerable<string> CandidateInstallDirs(string root)
    {
        string trimmed = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string ownName = Path.GetFileName(trimmed);
        if (ownName.StartsWith("sbox", StringComparison.OrdinalIgnoreCase)) yield return trimmed;
        List<string> dirs;
        try { dirs = Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList(); }
        catch { yield break; }
        foreach (string dir in dirs)
        {
            if (Path.GetFileName(dir).StartsWith("sbox", StringComparison.OrdinalIgnoreCase)) yield return dir;
        }
    }

    public static string[] BuildArguments(string addonRoot, string inputPath) =>
        new[] { "-i", inputPath, "-game", addonRoot, "-quiet" };

    public static bool Run(string compilerPath, string addonRoot, string inputPath, out string log, int timeoutMilliseconds = 180_000)
    {
        var sb = new StringBuilder();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = compilerPath,
                WorkingDirectory = addonRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in BuildArguments(addonRoot, inputPath)) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) { log = "resourcecompiler could not be started."; return false; }
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMilliseconds))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
                log = "resourcecompiler timed out.";
                return false;
            }
            sb.Append(stdout.GetAwaiter().GetResult());
            sb.Append(stderr.GetAwaiter().GetResult());
            log = sb.ToString();
            return proc.ExitCode == 0;
        }
        catch (Exception ex)
        {
            log = "resourcecompiler failed: " + ex.Message;
            return false;
        }
    }
}
