using System.Diagnostics;
using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Project;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private Task? _appendTask;
    private AppendJob? _appendJob;
    private string _appendStage = "";

    private sealed class AppendJob
    {
        public string SourcePath = "";
        public VirtualFileSystem? Vfs;
        public BspImportResult? Result;
        public Exception? Error;
    }

    // ------------------------------------------------------------------ File menu items

    /// <summary>Adds the map merge items and the extra-window items to the File menu.</summary>
    private void DrawMergeMenuItems()
    {
        ImGui.Separator();
        bool busy = _appendTask != null;
        ImGui.BeginDisabled(busy);
        if (ImGui.MenuItem("Append BSP map...")) Schedule(RequestAppendBsp);
        if (ImGui.MenuItem("Append SboxForge project...")) Schedule(RequestAppendProject);
        ImGui.EndDisabled();
        if (busy) ImGui.MenuItem("  Appending: " + (_appendStage.Length > 0 ? _appendStage : "importing..."), "", false, false);
        ImGui.Separator();
        if (ImGui.MenuItem("New window")) Schedule(() => OpenInNewWindow(null));
        if (ImGui.MenuItem("Open BSP map in new window...")) Schedule(RequestOpenBspInNewWindow);
        if (ImGui.MenuItem("Open project in new window...")) Schedule(RequestOpenProjectInNewWindow);
    }

    private string DefaultAppendDir()
    {
        if (_state.ProjectPath is { Length: > 0 } project && Path.GetDirectoryName(project) is { Length: > 0 } projectDir && Directory.Exists(projectDir)) return projectDir;
        string? bsp = _state.LastBsp?.SourceName;
        if (!string.IsNullOrWhiteSpace(bsp) && File.Exists(bsp) && Path.GetDirectoryName(bsp) is { Length: > 0 } bspDir) return bspDir;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private void RequestAppendBsp()
    {
        _fileDialog.ShowOpen("Append a Source 1 BSP map", ".bsp", DefaultAppendDir(), path => Schedule(() => StartAppendBsp(path)));
    }

    private void RequestAppendProject()
    {
        _fileDialog.ShowOpen("Append SboxForge project", SboxForgeProject.Extension, DefaultAppendDir(), path => Schedule(() => StartAppendProject(path)));
    }

    private void RequestOpenBspInNewWindow()
    {
        _fileDialog.ShowOpen("Open BSP map in new window", ".bsp", DefaultAppendDir(), path => Schedule(() => OpenInNewWindow(path)));
    }

    private void RequestOpenProjectInNewWindow()
    {
        _fileDialog.ShowOpen("Open project in new window", SboxForgeProject.Extension, DefaultAppendDir(), path => Schedule(() => OpenInNewWindow(path)));
    }

    // ------------------------------------------------------------------ Append jobs

    private void StartAppendBsp(string path)
    {
        if (_appendTask != null)
        {
            _state.Warn("An append job is already running.");
            return;
        }
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _state.Error("Append failed: choose an existing .bsp file.");
            return;
        }
        _appendStage = "Starting import...";
        var settings = CloneImportSettings(_importSettings);
        var mappings = _state.Mappings;
        var vfsErrors = new List<string>();
        var vfs = EditorServices.CreateVfs(_state.EffectiveMounts(), null, vfsErrors);
        foreach (string e in vfsErrors.Take(4)) _state.Warn(e);
        var job = new AppendJob { SourcePath = path, Vfs = vfs };
        _appendJob = job;
        _state.Info("Appending BSP " + Path.GetFileName(path) + "...");
        _appendTask = Task.Run(() =>
        {
            try
            {
                var importer = new BspImporter(vfs, null, mappings);
                var progress = new SyncProgress<ImportProgress>(p =>
                {
                    _appendStage = string.IsNullOrEmpty(p.Message) ? p.Stage : $"{p.Stage}: {p.Message}";
                });
                job.Result = importer.ImportFile(path, settings, null, progress);
            }
            catch (Exception ex)
            {
                job.Error = ex;
            }
        });
    }

    private void StartAppendProject(string path)
    {
        try
        {
            var doc = SboxForgeProject.Load(path);
            var merge = _state.AppendDocument(doc, Vector3.Zero);
            string sidecar = path + ".pak";
            if (File.Exists(sidecar))
            {
                try { _state.AdoptPakfile(File.ReadAllBytes(sidecar), "Appended project pakfile"); }
                catch (Exception ex) { _state.Warn("Appended project pakfile could not be loaded: " + ex.Message); }
            }
            InvalidateAssetCaches();
            _assetListKey = "";
            _state.Success($"Appended project {Path.GetFileName(path)}: {merge.ObjectsAdded} object(s), {merge.EntitiesAdded} entity(ies).");
        }
        catch (Exception ex)
        {
            _state.Error("Append project failed: " + ex.Message);
        }
    }

    /// <summary>Completes a finished background BSP append on the main thread.</summary>
    private void PollAppendJob()
    {
        if (_appendTask is not { IsCompleted: true } || _appendJob == null) return;
        var job = _appendJob;
        _appendJob = null;
        _appendTask = null;
        _appendStage = "";
        try
        {
            if (job.Error != null || job.Result == null)
            {
                _state.Error("Append failed: " + (job.Error?.Message ?? "the import returned no result."));
                return;
            }
            var result = job.Result;
            var report = result.Report;
            if (!report.Succeeded)
            {
                _state.Error($"Append of {Path.GetFileName(job.SourcePath)} failed with {report.Errors.Count} error(s): {string.Join(" | ", report.Errors.Take(3))}");
                return;
            }
            byte[]? pakfile = result.Bsp?.PakfileBytes;
            if (pakfile is { Length: > 0 }) _state.AdoptPakfile(pakfile, "BSP Pakfile: " + Path.GetFileName(job.SourcePath));
            var merge = _state.AppendDocument(result.Document, Vector3.Zero);
            InvalidateAssetCaches();
            _assetListKey = "";
            _assetSelected = "";
            _state.Success($"Appended {Path.GetFileName(job.SourcePath)}: {merge.ObjectsAdded} object(s), {merge.EntitiesAdded} entity(ies), {report.ImportedTriangleCount} triangles, {report.MissingMaterials.Count} missing material(s).");
            if (report.MissingMaterials.Count > 0)
                _state.Warn($"{report.MissingMaterials.Count} material(s) of the appended map were not found: {string.Join(", ", report.MissingMaterials.Take(10))}{(report.MissingMaterials.Count > 10 ? ", ..." : "")}.");
            if (report.Warnings.Count > 0)
                _state.Warn($"Append notes: {report.Warnings.Count} warning(s), first: {report.Warnings[0]}");
        }
        catch (Exception ex)
        {
            _state.Error("Append failed: " + ex.Message);
        }
        finally
        {
            try { job.Vfs?.Dispose(); } catch { }
        }
    }

    // ------------------------------------------------------------------ Extra windows

    /// <summary>Starts another editor process. With a path, that BSP map or SboxForge project opens in the new window.</summary>
    private void OpenInNewWindow(string? path)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                _state.Warn("Could not find the SboxForge executable to start a new window.");
                return;
            }
            var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
                psi.ArgumentList.Add(typeof(EditorApplication).Assembly.Location);
            if (!string.IsNullOrWhiteSpace(path))
            {
                psi.ArgumentList.Add("--open");
                psi.ArgumentList.Add(path);
            }
            if (Process.Start(psi) == null)
            {
                _state.Warn("Could not start a new SboxForge window.");
                return;
            }
            _state.Info(path != null ? "Opened a new window for " + Path.GetFileName(path) + "." : "Opened a new SboxForge window.");
        }
        catch (Exception ex)
        {
            _state.Error("Could not start a new window: " + ex.Message);
        }
    }
}
