using System.Diagnostics;
using System.Text;

namespace SboxForge.SboxExport;

/// <summary>Optional bridge to s&amp;box's resourcecompiler.exe for turning .vmap files into compiled map resources.</summary>
public static class ResourceCompilerBridge
{
    public static string? FindCompiler(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath)) return Path.GetFullPath(explicitPath);
        string[] names = { "resourcecompiler.exe", "resourcecompiler" };
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string name in names)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), name);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* malformed PATH entry */ }
            }
        }
        var roots = new List<string>();
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        roots.Add(Path.Combine(pf86, "Steam", "steamapps", "common"));
        roots.Add(Path.Combine(pf, "Steam", "steamapps", "common"));
        roots.Add(Path.Combine(home, ".steam", "steam", "steamapps", "common"));
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(root, "sbox*"))
                {
                    foreach (string candidate in new[]
                             {
                                 Path.Combine(dir, "bin", "win64", "resourcecompiler.exe"),
                                 Path.Combine(dir, "game", "bin", "win64", "resourcecompiler.exe"),
                                 Path.Combine(dir, "bin", "linuxsteamrt64", "resourcecompiler"),
                             })
                    {
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { /* unreadable steam library */ }
        }
        return null;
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
