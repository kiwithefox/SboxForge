using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Document;
using SboxForge.Core.Project;
using SboxForge.SboxExport;
using SboxForge.Source1.Conversion;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private readonly FileDialog _fileDialog = new();
    private readonly List<Action> _scheduledActions = new();

    private bool _importDialogOpen, _importDialogRequested;
    private string _importPath = "";
    private readonly ImportSettings _importSettings = new();
    private Task? _importTask;
    private ImportJob? _importJob;
    private volatile string _importStage = "";
    private float _importFraction;
    private string _importError = "";
    private bool _importSucceeded;
    private string _importSummary = "";

    private bool _exportDialogOpen, _exportDialogRequested;
    private readonly ExportOptions _exportOptions = new();
    private Task? _exportTask;
    private ExportJob? _exportJob;
    private volatile string _exportStage = "";
    private float _exportFraction;
    private string _exportError = "";
    private ExportResult? _exportResult;

    private bool _confirmOpen, _confirmRequested;
    private string _confirmTitle = "Confirm";
    private string _confirmMessage = "";
    private Action? _confirmAction;

    private bool _aboutOpen, _aboutRequested;
    private bool _creditsOpen, _creditsRequested;

    private sealed class ImportJob
    {
        public VirtualFileSystem? Vfs;
        public BspImportResult? Result;
        public byte[]? Pakfile;
        public Exception? Error;
    }

    private sealed class ExportJob
    {
        public VirtualFileSystem? Vfs;
        public ExportResult? Result;
        public Exception? Error;
    }

    // ------------------------------------------------------------------ Menu bar

    private void DrawMainMenuBar()
    {
        if (ImGui.BeginMainMenuBar())
        {
            if (ImGui.BeginMenu("File"))
            {
                if (ImGui.MenuItem("New empty map", "Ctrl+N")) Schedule(() => ConfirmDiscard("New empty map", () => _state.NewEmpty()));
                if (ImGui.MenuItem("Sample scene")) Schedule(() => ConfirmDiscard("Sample scene", () => _state.CreateSampleScene()));
                ImGui.Separator();
                if (ImGui.MenuItem("Open project...", "Ctrl+O")) RequestOpenProject();
                if (ImGui.MenuItem("Save project", "Ctrl+S")) RequestSave();
                if (ImGui.MenuItem("Save project as...", "Ctrl+Shift+S")) RequestSaveAs();
                ImGui.Separator();
                if (ImGui.MenuItem("Import BSP map...")) RequestImportDialog();
                if (ImGui.MenuItem("Export addon...", "Ctrl+E")) RequestExportDialog();
                DrawExportMenuItems();
                DrawMergeMenuItems();
                ImGui.Separator();
                if (ImGui.MenuItem("Exit", "Alt+F4")) Schedule(() => ConfirmDiscard("Exit", () => { _autoSaveDiscardConfirmed = true; _quit = true; }));
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Edit"))
            {
                if (ImGui.MenuItem("Undo", "Ctrl+Z", false, _state.Undo.CanUndo)) _state.UndoStep();
                if (ImGui.MenuItem("Redo", "Ctrl+Y", false, _state.Undo.CanRedo)) _state.RedoStep();
                ImGui.Separator();
                if (ImGui.MenuItem("Duplicate", "Ctrl+D")) _state.DuplicateSelection();
                if (ImGui.MenuItem("Delete", "Del")) _state.DeleteSelection();
                if (ImGui.MenuItem("Select all", "Ctrl+A")) _state.SelectAll();
                if (ImGui.MenuItem("Clear selection", "Esc")) _state.ClearSelection();
                DrawEditToolsMenuItems();
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("View"))
            {
                if (ImGui.MenuItem("Frame all")) FrameAll();
                if (ImGui.MenuItem("Frame selection", "F")) FrameSelection();
                ImGui.Separator();
                bool showGrid = _renderSettings.ShowGrid;
                if (ImGui.MenuItem("Grid", "", ref showGrid)) _renderSettings.ShowGrid = showGrid;
                bool wireframe = _renderSettings.Wireframe;
                if (ImGui.MenuItem("Wireframe", "F5", ref wireframe)) _renderSettings.Wireframe = wireframe;
                bool overlays = _renderSettings.ShowEntityOverlays;
                if (ImGui.MenuItem("Entity overlays (lights, sun, triggers, clips)", "", ref overlays)) _renderSettings.ShowEntityOverlays = overlays;
                ImGui.Separator();
                if (ImGui.BeginMenu("Theme"))
                {
                    foreach (var theme in EditorThemes.All)
                    {
                        if (ImGui.MenuItem(theme.Name, "", ReferenceEquals(_theme, theme))) ApplyTheme(theme, persist: true);
                    }
                    ImGui.EndMenu();
                }
                ImGui.Separator();
                if (ImGui.MenuItem("Reset layout")) Schedule(() => _needsDefaultLayout = true);
                if (ImGui.BeginMenu("Gizmo"))
                {
                    if (ImGui.MenuItem("Move", "W", _gizmoOp == 0)) _gizmoOp = 0;
                    if (ImGui.MenuItem("Rotate", "E", _gizmoOp == 1)) _gizmoOp = 1;
                    if (ImGui.MenuItem("Scale", "R", _gizmoOp == 2)) _gizmoOp = 2;
                    ImGui.Separator();
                    ImGui.MenuItem("World space", "X", ref _gizmoWorldSpace);
                    ImGui.EndMenu();
                }
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Create"))
            {
                foreach (PrimitiveKind kind in Enum.GetValues<PrimitiveKind>())
                {
                    PrimitiveKind k = kind;
                    if (ImGui.MenuItem(kind.ToString())) Schedule(() => CreatePrimitiveAtTarget(k));
                }
                ImGui.EndMenu();
            }
            if (ImGui.BeginMenu("Help"))
            {
                if (ImGui.MenuItem("Controls & shortcuts")) { _aboutOpen = true; _aboutRequested = true; }
                if (ImGui.MenuItem("About SboxForge")) { _aboutOpen = true; _aboutRequested = true; }
                DrawHelpMenuItems();
                ImGui.EndMenu();
            }
            if (ImGui.MenuItem("Made By Kiwi The Pscychedelic Fox"))
            {
                _creditsOpen = true;
                _creditsRequested = true;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Credits");
            // Quick toolbar inside the menu-bar row.
            ImGui.Separator();
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Button, _theme.Accent);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, _theme.AccentHovered);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, _theme.AccentActive);
            ImGui.PushStyleColor(ImGuiCol.Text, _theme.OnAccent);
            if (ImGui.Button("Import BSP")) RequestImportDialog();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Import a Source 1 .bsp map with textures, props and entities");
            ImGui.PopStyleColor(4);
            ImGui.SameLine();
            if (ImGui.Button("Export addon")) RequestExportDialog();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Export a ready-to-mount s&box addon (.vmap, .scene, materials, models)");
            ImGui.SameLine();
            ToolButton("Undo", false, () => _state.UndoStep(), "Undo (Ctrl+Z)", enabled: _state.Undo.CanUndo);
            ImGui.SameLine();
            ToolButton("Redo", false, () => _state.RedoStep(), "Redo (Ctrl+Y)", enabled: _state.Undo.CanRedo);
            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();
            ToolButton("Move", _gizmoOp == 0, () => _gizmoOp = 0, "Move gizmo (W)");
            ImGui.SameLine();
            ToolButton("Rotate", _gizmoOp == 1, () => _gizmoOp = 1, "Rotate gizmo (E)");
            ImGui.SameLine();
            ToolButton("Scale", _gizmoOp == 2, () => _gizmoOp = 2, "Scale gizmo (R)");
            ImGui.SameLine();
            ToolButton(_gizmoWorldSpace ? "World" : "Local", _gizmoWorldSpace, () => _gizmoWorldSpace = !_gizmoWorldSpace, "Toggle world / local gizmo space (X)");
            ImGui.SameLine();
            ToolButton("Grid", _renderSettings.ShowGrid, () => _renderSettings.ShowGrid = !_renderSettings.ShowGrid, "Show grid");
            ImGui.SameLine();
            ToolButton("Wireframe", _renderSettings.Wireframe, () => _renderSettings.Wireframe = !_renderSettings.Wireframe, "Wireframe (F5)");

            // Right-aligned status: texture health | FPS | document state.
            string status = _importTask != null ? "Importing..." : _exportTask != null ? "Exporting..." : _state.Dirty ? "Unsaved changes" : "Saved";
            string fps = $"{ImGui.GetIO().Framerate:0} FPS";
            string tex;
            Vector4 texCol;
            var rep = _state.LastReport;
            if (rep == null) { tex = "Textures: -"; texCol = _theme.TextDisabled; }
            else if (rep.MissingMaterials.Count == 0) { tex = $"Textures OK ({rep.ConvertedMaterials.Count})"; texCol = _theme.Success; }
            else { tex = $"Missing {rep.MissingMaterials.Count} materials"; texCol = _theme.Warning; }
            float wStatus = ImGui.CalcTextSize(status).X, wFps = ImGui.CalcTextSize(fps).X, wTex = ImGui.CalcTextSize(tex).X;
            float right = ImGui.GetWindowWidth() - 14f;
            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX() + 8f, right - (wStatus + wFps + wTex + 48f)));
            ImGui.TextColored(texCol, tex);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(rep == null ? "No Source 1 map imported" : rep.MissingMaterials.Count == 0 ? "Every material of the imported map was found in the mounted content" : "Not found on this machine; the exporter writes procedural stand-in textures for these");
            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();
            ImGui.TextDisabled(fps);
            ImGui.SameLine();
            ImGui.TextDisabled("|");
            ImGui.SameLine();
            ImGui.TextColored(_state.Dirty ? _theme.Warning : _theme.Success, status);
            ImGui.EndMainMenuBar();
        }
        _dockId = ImGui.DockSpaceOverViewport(0, ImGui.GetMainViewport(), ImGuiDockNodeFlags.None);
    }

    private void ToolButton(string label, bool active, Action onClick, string tooltip, bool enabled = true)
    {
        ImGui.BeginDisabled(!enabled);
        if (active)
        {
            ImGui.PushStyleColor(ImGuiCol.Button, _theme.Accent);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, _theme.AccentHovered);
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, _theme.AccentActive);
            ImGui.PushStyleColor(ImGuiCol.Text, _theme.OnAccent);
        }
        if (ImGui.Button(label)) onClick();
        if (active) ImGui.PopStyleColor(4);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(tooltip);
        ImGui.EndDisabled();
    }

    private void CreatePrimitiveAtTarget(PrimitiveKind kind)
    {
        Vector3 target = _cameras[_activeViewport].Target;
        var spawn = new Vector3(MathF.Round(target.X / 16f) * 16f, MathF.Round(target.Y / 16f) * 16f, MathF.Max(0, MathF.Round(target.Z / 16f) * 16f));
        _state.AddPrimitive(kind, spawn);
    }

    private void Schedule(Action action) => _scheduledActions.Add(action);

    private void PollScheduledActions()
    {
        if (_scheduledActions.Count == 0) return;
        var actions = _scheduledActions.ToList();
        _scheduledActions.Clear();
        foreach (var a in actions)
        {
            try { a(); }
            catch (Exception ex) { _state.Error("Action failed: " + ex.Message); }
        }
    }

    // ------------------------------------------------------------------ Requests

    private void ConfirmDiscard(string what, Action action)
    {
        if (!_state.Dirty) { Schedule(action); return; }
        _confirmTitle = what;
        _confirmMessage = "The current map has unsaved changes. Continue and discard them?";
        _confirmAction = action;
        _confirmOpen = true;
        _confirmRequested = true;
    }

    private void RequestOpenProject()
    {
        Schedule(() => ConfirmDiscard("Open project", () =>
        {
            string? dir = _state.ProjectPath != null ? Path.GetDirectoryName(_state.ProjectPath) : null;
            _fileDialog.ShowOpen("Open SboxForge project", SboxForgeProject.Extension, dir, path =>
            {
                Schedule(() => _state.OpenProject(path));
            });
        }));
    }

    private void RequestSave()
    {
        if (_state.ProjectPath is { Length: > 0 } path) _state.SaveProject(path);
        else RequestSaveAs();
    }

    private void RequestSaveAs()
    {
        string? dir = _state.ProjectPath != null ? Path.GetDirectoryName(_state.ProjectPath) : null;
        string defaultName = (string.IsNullOrWhiteSpace(_state.Document.MapName) ? "map" : _state.Document.MapName) + SboxForgeProject.Extension;
        _fileDialog.ShowSave("Save SboxForge project", SboxForgeProject.Extension, dir, defaultName, path => _state.SaveProject(path));
    }

    private void RequestImportDialog()
    {
        _importDialogOpen = true;
        _importDialogRequested = true;
        _importError = "";
    }

    private void RequestExportDialog()
    {
        ApplyRememberedExportSettings();
        if (string.IsNullOrWhiteSpace(_exportOptions.OutputDirectory))
            _exportOptions.OutputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SboxForgeExports");
        string ident = _state.Document.Settings.AddonIdent;
        if (string.IsNullOrWhiteSpace(ident) || ident == "sboxforge_map")
        {
            string map = string.IsNullOrWhiteSpace(_state.Document.MapName) ? _state.Document.Name : _state.Document.MapName;
            _exportOptions.AddonIdent = BspImporter.SanitizeMapName(map);
        }
        _exportDialogOpen = true;
        _exportDialogRequested = true;
        _exportError = "";
    }

    // ------------------------------------------------------------------ Background jobs

    private static ImportSettings CloneImportSettings(ImportSettings s) => new()
    {
        GeometryMode = s.GeometryMode, ImportDisplacements = s.ImportDisplacements, ImportStaticProps = s.ImportStaticProps,
        ImportBrushEntities = s.ImportBrushEntities, ImportLightsAndEnvironment = s.ImportLightsAndEnvironment,
        ImportTriggersAndClips = s.ImportTriggersAndClips, ImportPlayerClips = s.ImportPlayerClips, Bake3DSkybox = s.Bake3DSkybox,
        StripNodrawFaces = s.StripNodrawFaces, WorldScale = s.WorldScale, LightBrightnessScale = s.LightBrightnessScale,
        FlipNormalMapY = s.FlipNormalMapY, LightIntensityMultiplier = s.LightIntensityMultiplier, ConvertSkybox = s.ConvertSkybox,
        ExportVmap = s.ExportVmap, ExportScene = s.ExportScene, MergeCoplanarFaces = s.MergeCoplanarFaces,
        OutputDirectory = s.OutputDirectory, AddonIdent = s.AddonIdent,
    };

    private static ExportOptions CloneExportOptions(ExportOptions o) => new()
    {
        OutputDirectory = o.OutputDirectory, AddonIdent = o.AddonIdent, CreateAddonSubfolder = o.CreateAddonSubfolder,
        FlipNormalMapY = o.FlipNormalMapY, WriteVmap = o.WriteVmap, WriteScene = o.WriteScene, WriteSbproj = o.WriteSbproj,
        CopyEntityMappings = o.CopyEntityMappings, RunResourceCompiler = o.RunResourceCompiler, ResourceCompilerPath = o.ResourceCompilerPath,
        SkyName = o.SkyName, SkyWidth = o.SkyWidth, SkyHeight = o.SkyHeight, MaxTextureSize = o.MaxTextureSize, AutoPolish = o.AutoPolish,
    };

    /// <summary>Creates a fresh VFS from every enabled content mount: game VPK folders, GMod addon folders, GMA archives and loose folders.</summary>
    private VirtualFileSystem CreateImportVfs()
    {
        var errors = new List<string>();
        var vfs = EditorServices.CreateVfs(_state.EffectiveMounts(), null, errors);
        foreach (string e in errors.Take(6)) _state.Warn(e);
        return vfs;
    }

    private void StartImport()
    {
        if (_importTask != null) return;
        string path = _importPath.Trim().Trim('"');
        if (path.Length == 0 || !File.Exists(path))
        {
            _importError = "Choose an existing .bsp file first.";
            return;
        }
        _importError = "";
        _importSucceeded = false;
        _importSummary = "";
        _importStage = "Starting import...";
        _importFraction = 0f;

        var settings = CloneImportSettings(_importSettings);
        var vfs = CreateImportVfs();
        var job = new ImportJob { Vfs = vfs };
        _importJob = job;
        var mappings = _state.Mappings;
        _importTask = Task.Run(() =>
        {
            try
            {
                var importer = new BspImporter(vfs, null, mappings);
                var progress = new SyncProgress<ImportProgress>(p =>
                {
                    _importStage = string.IsNullOrEmpty(p.Message) ? p.Stage : $"{p.Stage}: {p.Message}";
                    _importFraction = (float)p.Fraction;
                });
                var result = importer.ImportFile(path, settings, null, progress);
                job.Result = result;
                job.Pakfile = result.Bsp?.PakfileBytes;
            }
            catch (Exception ex)
            {
                job.Error = ex;
            }
        });
    }

    private void StartExport()
    {
        if (_exportTask != null) return;
        string outDir = _exportOptions.OutputDirectory.Trim().Trim('"');
        if (outDir.Length == 0) { _exportError = "Choose an output folder first."; return; }
        try { Directory.CreateDirectory(outDir); }
        catch (Exception ex) { _exportError = "Cannot create output folder: " + ex.Message; return; }

        _exportError = "";
        _exportResult = null;
        _exportStage = "Starting export...";
        _exportFraction = 0f;

        var options = CloneExportOptions(_exportOptions);
        options.OutputDirectory = outDir;
        var vfsErrors = new List<string>();
        var vfs = EditorServices.CreateVfs(_state.EffectiveMounts(), _state.PakfileBytes, vfsErrors);
        string json = SboxForgeProject.SaveToJson(_state.Document);
        var report = _state.LastReport;
        var mappings = _state.Mappings;
        var job = new ExportJob { Vfs = vfs };
        _exportJob = job;
        _exportTask = Task.Run(() =>
        {
            try
            {
                var doc = SboxForgeProject.LoadFromJson(json);
                var exporter = new SboxExporter();
                var progress = new SyncProgress<ExportProgress>(p =>
                {
                    _exportStage = string.IsNullOrEmpty(p.Message) ? p.Stage : $"{p.Stage}: {p.Message}";
                    _exportFraction = (float)p.Fraction;
                });
                job.Result = exporter.Export(doc, vfs, options, report, mappings, progress);
            }
            catch (Exception ex)
            {
                job.Error = ex;
            }
        });
    }

    private void PollBackgroundJobs()
    {
        if (_importTask is { IsCompleted: true } && _importJob != null)
        {
            var job = _importJob;
            _importJob = null;
            _importTask = null;
            _importStage = "";
            if (job.Error != null || job.Result == null)
            {
                _importError = job.Error?.Message ?? "Import failed.";
                _state.Error("BSP import failed: " + _importError);
                job.Vfs?.Dispose();
            }
            else
            {
                var report = job.Result.Report;
                string vfsInfo = $" | {job.Vfs?.Count ?? 0} VFS layers";
                try
                {
                    _state.ApplyImportResult(job.Result, job.Vfs!, job.Pakfile);
                    InvalidateAssetCaches();
                    _assetListKey = "";
                    _assetSelected = "";
                }
                catch (Exception ex)
                {
                    _importError = "Import result could not be applied: " + ex.Message;
                    _state.Error(_importError);
                    return;
                }
                _importSucceeded = report.Succeeded;
                _importSummary = $"{Path.GetFileName(_importPath)}: BSP v{report.BspVersion}, {report.BrushCount} brushes, {report.FaceCount} faces, {report.EntityCount} entities\n" +
                                 $"{report.ImportedObjectCount} objects, {report.ImportedTriangleCount} triangles, {report.DisplacementCount} displacements, {report.StaticPropCount} props\n" +
                                 $"Sky '{job.Result.SkyName}', {report.ConvertedMaterials.Count} materials, {report.RepairedMaterials.Count} repaired names, {report.MissingMaterials.Count} missing materials, {report.MissingModels.Count} missing models\n" +
                                 $"Warnings: {report.Warnings.Count}, errors: {report.Errors.Count}{vfsInfo}";
                if (report.Succeeded)
                {
                    _state.Success($"Imported {_importSummary.Replace("\n", " | ")}");
                    if (report.MissingMaterials.Count > 0)
                        _state.Warn($"{report.MissingMaterials.Count} material(s) were not found on this machine: {string.Join(", ", report.MissingMaterials.Take(12))}{(report.MissingMaterials.Count > 12 ? ", ..." : "")}. The exporter writes generated stand-in textures for them.");
                    if (report.Warnings.Count > 0)
                        _state.Warn($"Import notes: {report.Warnings.Count} warning(s) - see the Import report tab for details (first: {report.Warnings[0]}).");
                }
                else
                {
                    _importError = report.Errors.Count > 0 ? string.Join(" | ", report.Errors.Take(4)) : "Import reported errors.";
                    _state.Error("BSP import finished with errors: " + _importError);
                }
            }
        }
        if (_exportTask is { IsCompleted: true } && _exportJob != null)
        {
            var job = _exportJob;
            _exportJob = null;
            _exportTask = null;
            _exportStage = "";
            try { job.Vfs?.Dispose(); } catch { }
            if (job.Error != null || job.Result == null)
            {
                _exportError = job.Error?.Message ?? "Export failed.";
                _state.Error("Export failed: " + _exportError);
            }
            else
            {
                _exportResult = job.Result;
                foreach (string w in job.Result.Warnings.Take(6)) _state.Warn("Export: " + w);
                if (job.Result.Succeeded)
                {
                    _exportError = "";
                    _state.Success($"Export complete: {job.Result.Files.Count} files, {job.Result.ConvertedMaterialCount} materials, {job.Result.ConvertedModels.Count} models -> {job.Result.AddonRoot}");
                    RememberExportSettings();
                }
                else
                {
                    _exportError = string.Join(" | ", job.Result.Errors.Take(5));
                    _state.Error("Export finished with errors: " + _exportError);
                }
            }
        }
    }

    // ------------------------------------------------------------------ Menus for dialogs

    private static void DragDouble(string label, double value, float speed, float min, float max, string format, Action<double> set)
    {
        float v = (float)value;
        if (ImGui.DragFloat(label, ref v, speed, min, max, format, ImGuiSliderFlags.AlwaysClamp)) set(v);
    }

    private static void DragSingle(string label, float value, float speed, float min, float max, string format, Action<float> set)
    {
        float v = value;
        if (ImGui.DragFloat(label, ref v, speed, min, max, format, ImGuiSliderFlags.AlwaysClamp)) set(v);
    }

    private static void CheckBox(string label, bool value, Action<bool> set)
    {
        bool v = value;
        if (ImGui.Checkbox(label, ref v)) set(v);
    }

    private static void DragInteger(string label, int value, int speed, int min, int max, Action<int> set)
    {
        int v = value;
        if (ImGui.DragInt(label, ref v, speed, min, max, "%d", ImGuiSliderFlags.AlwaysClamp)) set(v);
    }

    private static void CenterModal(float width, float height)
    {
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        if (width > 0f) ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Appearing);
    }

    private void DrawDialogs()
    {
        _fileDialog.Draw();
        DrawImportDialog();
        DrawExportDialog();
        DrawConfirmDialog();
        DrawAboutDialog();
        DrawCreditsDialog();
        DrawUndoHistoryDialog();
        DrawUpdateDialog();
        DrawAutoSaveDialog();
    }

    private void DrawImportDialog()
    {
        if (_importDialogRequested) { ImGui.OpenPopup("Import BSP map###importdialog"); _importDialogRequested = false; }
        if (!_importDialogOpen) return;
        CenterModal(700f, 0f);
        if (!ImGui.BeginPopupModal("Import BSP map###importdialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _importDialogOpen = false;
            return;
        }
        bool running = _importTask != null;

        ImGui.SeparatorText("Source 1 BSP map");
        ImGui.SetNextItemWidth(-150f);
        string path = _importPath;
        ImGui.BeginDisabled(running);
        if (ImGui.InputTextWithHint("##bsppath", @"C:\...\maps\de_dust2.bsp", ref path, 1024)) _importPath = path;
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Browse...", new Vector2(110, 0)) && !running)
        {
            _importDialogOpen = false;
            ImGui.CloseCurrentPopup();
            string? dir = _importPath.Length > 0 && File.Exists(_importPath) ? Path.GetDirectoryName(_importPath) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            _fileDialog.ShowOpen("Choose a Source 1 BSP map", ".bsp", dir, p =>
            {
                _importPath = p;
                _importDialogOpen = true;
                _importDialogRequested = true;
                _importError = "";
                _importSucceeded = false;
            }, () =>
            {
                _importDialogOpen = true;
                _importDialogRequested = true;
            });
        }
        ImGui.TextDisabled("Embedded pakfile textures/materials, displacements, static props, entities and skybox are imported.");

        ImGui.BeginDisabled(running);
        ImGui.SeparatorText("Geometry");
        if (ImGui.BeginCombo("Import mode", _importSettings.GeometryMode == GeometryImportMode.EditableConvexSolids ? "Editable convex solids (brush meshes)" : "Merged render meshes (per material)"))
        {
            if (ImGui.Selectable("Editable convex solids (brush meshes)", _importSettings.GeometryMode == GeometryImportMode.EditableConvexSolids))
                _importSettings.GeometryMode = GeometryImportMode.EditableConvexSolids;
            if (ImGui.Selectable("Merged render meshes (per material)", _importSettings.GeometryMode == GeometryImportMode.MergedRenderMeshes))
                _importSettings.GeometryMode = GeometryImportMode.MergedRenderMeshes;
            ImGui.EndCombo();
        }
        ImGui.SetNextItemWidth(140f);
        DragDouble("World scale", _importSettings.WorldScale, 0.01f, 0.1f, 100f, "%.3f", v => _importSettings.WorldScale = v);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(140f);
        DragSingle("Light brightness", _importSettings.LightBrightnessScale, 0.01f, 0.1f, 5f, "%.2f", v => _importSettings.LightBrightnessScale = v);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(140f);
        DragSingle("Light intensity", _importSettings.LightIntensityMultiplier, 0.01f, 0.1f, 10f, "%.2f", v => _importSettings.LightIntensityMultiplier = v);
        CheckBox("Import displacements", _importSettings.ImportDisplacements, v => _importSettings.ImportDisplacements = v);
        ImGui.SameLine();
        CheckBox("Import static props", _importSettings.ImportStaticProps, v => _importSettings.ImportStaticProps = v);
        CheckBox("Import brush entities", _importSettings.ImportBrushEntities, v => _importSettings.ImportBrushEntities = v);
        ImGui.SameLine();
        CheckBox("Import lights & environment", _importSettings.ImportLightsAndEnvironment, v => _importSettings.ImportLightsAndEnvironment = v);
        CheckBox("Import triggers & clips", _importSettings.ImportTriggersAndClips, v => _importSettings.ImportTriggersAndClips = v);
        ImGui.SameLine();
        CheckBox("Import player clips", _importSettings.ImportPlayerClips, v => _importSettings.ImportPlayerClips = v);
        CheckBox("Strip nodraw faces", _importSettings.StripNodrawFaces, v => _importSettings.StripNodrawFaces = v);
        ImGui.SameLine();
        CheckBox("Merge coplanar faces", _importSettings.MergeCoplanarFaces, v => _importSettings.MergeCoplanarFaces = v);
        CheckBox("Convert skybox / 3D sky", _importSettings.ConvertSkybox, v => _importSettings.ConvertSkybox = v);
        ImGui.EndDisabled();

        if (running)
        {
            ImGui.Separator();
            ImGui.ProgressBar(_importFraction, new Vector2(-1, 0), _importStage.Length > 0 ? _importStage : "Importing...");
        }
        if (_importError.Length > 0) ImGui.TextColored(_theme.Error, _importError);
        if (_importSucceeded && _importSummary.Length > 0)
            ImGui.TextColored(_theme.Success, "Import complete.\n" + _importSummary);

        ImGui.Separator();
        ImGui.BeginDisabled(running);
        if (ImGui.Button("Import", new Vector2(130, 0))) StartImport();
        ImGui.SameLine();
        if (ImGui.Button("Close", new Vector2(100, 0))) { _importDialogOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (running) ImGui.TextDisabled("Import runs in the background. The viewports stay usable.");
        ImGui.EndPopup();
    }

    private void DrawExportDialog()
    {
        if (_exportDialogRequested) { ImGui.OpenPopup("Export s&box addon###exportdialog"); _exportDialogRequested = false; }
        if (!_exportDialogOpen) return;
        CenterModal(720f, 0f);
        if (!ImGui.BeginPopupModal("Export s&box addon###exportdialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _exportDialogOpen = false;
            return;
        }
        bool running = _exportTask != null;
        ImGui.BeginDisabled(running);

        ImGui.SeparatorText("Output");
        ImGui.SetNextItemWidth(-150f);
        string outDir = _exportOptions.OutputDirectory;
        if (ImGui.InputTextWithHint("##outdir", @"C:\Users\me\Documents\SboxForgeExports", ref outDir, 1024)) _exportOptions.OutputDirectory = outDir;
        ImGui.SameLine();
        if (ImGui.Button("Browse...", new Vector2(110, 0)))
        {
            _exportDialogOpen = false;
            ImGui.CloseCurrentPopup();
            _fileDialog.ShowFolder("Choose export output folder", _exportOptions.OutputDirectory, p =>
            {
                _exportOptions.OutputDirectory = p;
                _exportDialogOpen = true;
                _exportDialogRequested = true;
            }, () =>
            {
                _exportDialogOpen = true;
                _exportDialogRequested = true;
            });
        }
        ImGui.SetNextItemWidth(260f);
        string identEdit = _exportOptions.AddonIdent;
        if (ImGui.InputText("Addon ident", ref identEdit, 96)) _exportOptions.AddonIdent = identEdit;
        ImGui.SameLine();
        CheckBox("Create subfolder <ident>", _exportOptions.CreateAddonSubfolder, v => _exportOptions.CreateAddonSubfolder = v);

        ImGui.SeparatorText("Content");
        CheckBox("Write .vmap (KeyValues2 CDmePolygonMesh)", _exportOptions.WriteVmap, v => _exportOptions.WriteVmap = v);
        ImGui.SameLine();
        CheckBox("Write .scene", _exportOptions.WriteScene, v => _exportOptions.WriteScene = v);
        ImGui.SameLine();
        CheckBox("Write .sbproj", _exportOptions.WriteSbproj, v => _exportOptions.WriteSbproj = v);
        CheckBox("Copy entity mappings", _exportOptions.CopyEntityMappings, v => _exportOptions.CopyEntityMappings = v);
        ImGui.SameLine();
        CheckBox("Flip normal map green channel", _exportOptions.FlipNormalMapY, v => _exportOptions.FlipNormalMapY = v);
        ImGui.SameLine();
        CheckBox("Auto polish (smooth geometry + new textures)", _exportOptions.AutoPolish, v => _exportOptions.AutoPolish = v);
        CheckBox("Run resource compiler (optional)", _exportOptions.RunResourceCompiler, v => _exportOptions.RunResourceCompiler = v);
        if (_exportOptions.RunResourceCompiler)
        {
            ImGui.SetNextItemWidth(-1f);
            string rc = _exportOptions.ResourceCompilerPath ?? "";
            if (ImGui.InputTextWithHint("##rcpath", "Path to resourcecompiler.exe", ref rc, 1024)) _exportOptions.ResourceCompilerPath = rc;
        }
        DrawExportDialogExtras();
        ImGui.SetNextItemWidth(150f);
        DragInteger("Max texture size (0 = source)", _exportOptions.MaxTextureSize, 16, 0, 4096, v => _exportOptions.MaxTextureSize = v);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        DragInteger("Sky width", _exportOptions.SkyWidth, 16, 64, 4096, v => _exportOptions.SkyWidth = v);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(110f);
        DragInteger("Sky height", _exportOptions.SkyHeight, 16, 64, 4096, v => _exportOptions.SkyHeight = v);
        ImGui.TextWrapped($"Exports {_state.Document.Objects.Count} objects and {_state.Document.Entities.Count} entities with converted materials, models, skybox and an export report.");
        ImGui.EndDisabled();

        if (running)
        {
            ImGui.Separator();
            ImGui.ProgressBar(_exportFraction, new Vector2(-1, 0), _exportStage.Length > 0 ? _exportStage : "Exporting...");
        }
        if (_exportError.Length > 0) ImGui.TextColored(_theme.Error, _exportError);
        if (_exportResult is { } r && !running)
        {
            if (r.Succeeded)
            {
                ImGui.SeparatorText("Export complete");
                ImGui.TextColored(_theme.Success, $"{r.Files.Count} files, {r.ConvertedMaterialCount} converted materials ({r.GeneratedMaterialCount} generated stand-ins), {r.FallbackMaterialCount} fallback, {r.ConvertedModels.Count} GLB models, {r.Warnings.Count} warnings ({r.ElapsedSeconds:0.00}s)");
            }
            ImGui.TextWrapped("Addon root: " + r.AddonRoot);
            if (r.VmapPath.Length > 0) ImGui.TextWrapped("vmap: " + r.VmapPath);
            if (r.ScenePath.Length > 0) ImGui.TextWrapped("scene: " + r.ScenePath);
            if (r.ReportPath.Length > 0) ImGui.TextWrapped("report: " + r.ReportPath);
            foreach (string w in r.Warnings.Take(4)) ImGui.TextColored(_theme.Warning, "Warning: " + w);
            if (r.Errors.Count > 0) foreach (string e in r.Errors.Take(4)) ImGui.TextColored(_theme.Error, "Error: " + e);
            if (Directory.Exists(r.AddonRoot) && ImGui.Button("Open addon folder"))
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + r.AddonRoot + "\"") { UseShellExecute = true }); }
                catch (Exception ex) { _state.Warn("Could not open folder: " + ex.Message); }
            }
        }

        ImGui.Separator();
        ImGui.BeginDisabled(running);
        if (ImGui.Button("Export addon", new Vector2(130, 0))) StartExport();
        ImGui.SameLine();
        if (ImGui.Button("Close", new Vector2(100, 0))) { _exportDialogOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (running) ImGui.TextDisabled("Export runs in the background.");
        ImGui.EndPopup();
    }

    private void DrawConfirmDialog()
    {
        if (_confirmRequested) { ImGui.OpenPopup("Confirm###confirmdialog"); _confirmRequested = false; }
        if (!_confirmOpen) return;
        CenterModal(480f, 0f);
        if (!ImGui.BeginPopupModal("Confirm###confirmdialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _confirmOpen = false;
            return;
        }
        ImGui.SeparatorText(_confirmTitle);
        ImGui.TextWrapped(_confirmMessage);
        ImGui.Spacing();
        if (ImGui.Button("Continue", new Vector2(120, 0)))
        {
            var action = _confirmAction;
            _confirmAction = null;
            _confirmOpen = false;
            ImGui.CloseCurrentPopup();
            if (action != null) Schedule(action);
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(100, 0)))
        {
            _confirmAction = null;
            _confirmOpen = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void DrawAboutDialog()
    {
        if (_aboutRequested) { ImGui.OpenPopup("SboxForge###aboutdialog"); _aboutRequested = false; }
        if (!_aboutOpen) return;
        CenterModal(560f, 0f);
        if (!ImGui.BeginPopupModal("SboxForge###aboutdialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _aboutOpen = false;
            return;
        }
        ImGui.SeparatorText("SboxForge - s&box / Source 1 map editor");
        ImGui.TextColored(_theme.Accent, "Made By Kiwi The Pscychedelic Fox");
        ImGui.TextWrapped("A desktop 3D level-design tool for s&box (Source 2). Imports Source 1 .bsp maps (VBSP v19-21) with editable convex brushes, displacements, static props and entities; edits half-edge meshes and UVs; exports a ready-to-mount s&box addon with .vmap, .scene, .sbproj, materials, models and a report.");
        ImGui.SeparatorText("Viewport controls");
        ImGui.BulletText("Left click: pick object / sub-object (Ctrl or Shift adds)");
        ImGui.BulletText("Right drag: orbit (perspective) or pan (ortho); Shift + right drag: pan");
        ImGui.BulletText("Middle drag: pan; mouse wheel: zoom");
        ImGui.BulletText("W / E / R: move / rotate / scale gizmo; X: toggle local/world");
        ImGui.BulletText("F: frame selection; F5: wireframe; Esc: clear selection");
        ImGui.SeparatorText("Editing");
        ImGui.BulletText("Ctrl+Z / Ctrl+Y: undo / redo; Ctrl+D: duplicate; Delete: delete selection");
        ImGui.BulletText("Face / Edge / Vertex modes: click a selected object's faces, edges or vertices, then use the Tools panel");
        ImGui.BulletText("CSG: select the target first, then the operand (Ctrl+click)");
        ImGui.SeparatorText("Files");
        ImGui.BulletText("Ctrl+S: save .sforge project; Ctrl+O: open project; Ctrl+E: export addon");
        ImGui.BulletText("Command line: SboxForge.App --smoke | --import map.bsp --out addonDir [--ident name] [--scale n] [--merged] [--vpk gameDir]");
        ImGui.BulletText("Themes: View > Theme (Forge Dark, Kiwi Green, Midnight Purple, Ocean Blue, Ember Red, Daylight, High Contrast) or --theme <name>");
        ImGui.Spacing();
        if (ImGui.Button("Close", new Vector2(100, 0))) { _aboutOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private void DrawCreditsDialog()
    {
        if (_creditsRequested) { ImGui.OpenPopup("Made By Kiwi The Pscychedelic Fox###creditsdialog"); _creditsRequested = false; }
        if (!_creditsOpen) return;
        CenterModal(520f, 0f);
        if (!ImGui.BeginPopupModal("Made By Kiwi The Pscychedelic Fox###creditsdialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _creditsOpen = false;
            return;
        }
        ImGui.SeparatorText("Credits");
        ImGui.TextColored(_theme.Accent, "Made By Kiwi The Pscychedelic Fox");
        ImGui.Spacing();
        ImGui.TextWrapped("SboxForge - a desktop 3D map editor for s&box (Source 2) with Source 1 .bsp import and addon export.");
        ImGui.BulletText("Creator, design and code: Kiwi The Pscychedelic Fox");
        ImGui.BulletText("Built with .NET 9, Silk.NET (SDL2 + OpenGL) and Hexa.NET.ImGui / ImGuizmo");
        ImGui.BulletText("Thanks to everyone who makes and shares Source maps and s&box addons");
        ImGui.SeparatorText("Themes");
        ImGui.TextWrapped(string.Join(", ", EditorThemes.All.Select(t => t.Name)) + ". Pick one in View > Theme.");
        ImGui.Spacing();
        if (ImGui.Button("Close", new Vector2(100, 0))) { _creditsOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
}
