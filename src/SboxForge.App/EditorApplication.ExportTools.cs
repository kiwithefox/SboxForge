using Hexa.NET.ImGui;
using SboxForge.SboxExport;
using SboxForge.Source1.Conversion;

namespace SboxForge.App;

/// <summary>
/// Export conveniences: remembered export settings per project, "Export again", resourcecompiler auto-detection and
/// an "Export and compile" shortcut. The export dialog itself lives in EditorApplication.Dialogs.cs.
/// </summary>
public sealed unsafe partial class EditorApplication
{
    private ExportSettingsStore? _exportStore;
    private string _exportCompilerStatus = "";
    private bool _compilerAutoDetectTried;

    private ExportSettingsStore ExportStore => _exportStore ??= ExportSettingsStore.Load();

    private bool CompilerPathValid => !string.IsNullOrWhiteSpace(_exportOptions.ResourceCompilerPath) && File.Exists(_exportOptions.ResourceCompilerPath);

    /// <summary>Finds resourcecompiler automatically when the current path is empty or does not exist.</summary>
    private bool EnsureResourceCompilerPath(bool force = false)
    {
        if (!force && CompilerPathValid) return true;
        string? found = ResourceCompilerBridge.FindCompiler();
        if (found != null)
        {
            _exportOptions.ResourceCompilerPath = found;
            _exportCompilerStatus = "resourcecompiler: " + found;
            return true;
        }
        _exportCompilerStatus = "resourcecompiler was not found automatically. Set its path by hand (for example <Steam>\\steamapps\\common\\sbox\\bin\\win64\\resourcecompiler.exe).";
        return false;
    }

    /// <summary>
    /// Fills <see cref="_exportOptions"/> from the saved preset of this project, or from the last used export settings
    /// when the project has none yet. Call this first in RequestExportDialog.
    /// </summary>
    private void ApplyRememberedExportSettings()
    {
        var store = ExportStore;
        var doc = _state.Document;
        var projectPreset = store.FindPreset(doc, _state.ProjectPath);
        var preset = projectPreset ?? store.Last;
        string docIdent = (doc.Settings.AddonIdent ?? "").Trim();
        bool docHasCustomIdent = docIdent.Length > 0 && docIdent != "sboxforge_map";

        if (preset != null) preset.ApplyTo(_exportOptions, applyIdent: projectPreset != null && !string.IsNullOrWhiteSpace(projectPreset.AddonIdent));

        if (projectPreset != null && !string.IsNullOrWhiteSpace(projectPreset.AddonIdent))
        {
            doc.Settings.AddonIdent = projectPreset.AddonIdent;
        }
        else if (docHasCustomIdent)
        {
            _exportOptions.AddonIdent = docIdent;
        }
        else
        {
            // Default ident: RequestExportDialog fills the map name itself.
            _exportOptions.AddonIdent = "";
        }

        _exportCompilerStatus = "";
        _compilerAutoDetectTried = false;
        if (_exportOptions.RunResourceCompiler) EnsureResourceCompilerPath();
    }

    /// <summary>Saves the current export options for this project and as the last used values. Call after a successful export.</summary>
    private void RememberExportSettings()
    {
        var doc = _state.Document;
        string ident = (_exportOptions.AddonIdent ?? "").Trim();
        if (ident.Length > 0) doc.Settings.AddonIdent = ident;
        string outDir = (_exportOptions.OutputDirectory ?? "").Trim().Trim('"');
        if (outDir.Length > 0) doc.Settings.OutputDirectory = outDir;
        ExportStore.StorePreset(doc, _state.ProjectPath, _exportOptions);
    }

    private ExportSettingsStore.ExportPreset? RememberedPresetForAgain()
    {
        var store = ExportStore;
        var preset = store.FindPreset(_state.Document, _state.ProjectPath) ?? store.Last;
        return preset != null && !string.IsNullOrWhiteSpace(preset.OutputDirectory) ? preset : null;
    }

    /// <summary>Repeats the last export with the remembered settings, without asking for the options again.</summary>
    private void RequestExportAgain()
    {
        var preset = RememberedPresetForAgain();
        if (preset == null) { RequestExportDialog(); return; }
        preset.ApplyTo(_exportOptions, applyIdent: true);
        string ident = (_exportOptions.AddonIdent ?? "").Trim();
        if (ident.Length == 0)
        {
            string docIdent = (_state.Document.Settings.AddonIdent ?? "").Trim();
            ident = docIdent.Length > 0 && docIdent != "sboxforge_map"
                ? docIdent
                : BspImporter.SanitizeMapName(string.IsNullOrWhiteSpace(_state.Document.MapName) ? _state.Document.Name : _state.Document.MapName);
            _exportOptions.AddonIdent = ident;
        }
        _state.Document.Settings.AddonIdent = ident;
        _exportError = "";
        _exportResult = null;
        _exportDialogOpen = true;
        _exportDialogRequested = true;
        StartExport();
    }

    /// <summary>Opens the export dialog with the resource compiler enabled, then starts the export when a compiler is available.</summary>
    private void RequestExportAndCompile()
    {
        RequestExportDialog();
        _exportOptions.RunResourceCompiler = true;
        EnsureResourceCompilerPath();
        if (CompilerPathValid) StartExport();
    }

    /// <summary>File menu entries of the export tools. Call inside the File menu, before its EndMenu.</summary>
    private void DrawExportMenuItems()
    {
        ImGui.Separator();
        bool canAgain = RememberedPresetForAgain() != null;
        if (ImGui.MenuItem("Export again", "", false, canAgain)) Schedule(RequestExportAgain);
        if (!canAgain && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Repeats the last export with the remembered settings (export once to enable it)");
        if (ImGui.MenuItem("Export and compile addon")) Schedule(RequestExportAndCompile);
    }

    private void ResetExportSettingsFromStore()
    {
        var store = ExportStore;
        if (store.FindPreset(_state.Document, _state.ProjectPath) == null && store.Last == null)
        {
            _exportCompilerStatus = "No saved export settings yet. Export once to remember them.";
            return;
        }
        ApplyRememberedExportSettings();
        _exportCompilerStatus = "Loaded the saved export settings.";
    }

    /// <summary>
    /// Extra export dialog controls: resourcecompiler auto-detect, restoring the saved settings, and a hint that
    /// settings are remembered. Call inside DrawExportDialog after the resource compiler path input.
    /// </summary>
    private void DrawExportDialogExtras()
    {
        if (_exportOptions.RunResourceCompiler)
        {
            if (!CompilerPathValid && !_compilerAutoDetectTried)
            {
                _compilerAutoDetectTried = true;
                EnsureResourceCompilerPath();
            }
            if (ImGui.Button("Auto-detect compiler")) { _compilerAutoDetectTried = true; EnsureResourceCompilerPath(force: true); }
            ImGui.SameLine();
        }
        if (ImGui.Button("Reset to saved settings")) ResetExportSettingsFromStore();
        if (_exportCompilerStatus.Length > 0) ImGui.TextWrapped(_exportCompilerStatus);
        ImGui.TextDisabled("Export settings are remembered per project and reused by File > Export again.");
    }
}
