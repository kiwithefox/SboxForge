using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Document;
using SboxForge.Core.Project;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private bool _undoHistoryOpen, _undoHistoryRequested;
    private string? _lastPrefabPath;

    // ------------------------------------------------------------------ Edit menu items

    /// <summary>Adds the undo-history, prefab, align and distribute items to the Edit menu (call inside BeginMenu("Edit")).</summary>
    private void DrawEditToolsMenuItems()
    {
        ImGui.Separator();
        if (ImGui.MenuItem("Undo history...")) RequestUndoHistory();

        int objectCount = _state.SelectedObjects.Count;
        bool canSavePrefab = objectCount > 0 || _state.SelectedEntityId.HasValue;
        ImGui.Separator();
        if (ImGui.MenuItem("Save selection as prefab...", "", false, canSavePrefab)) RequestSavePrefab();
        if (ImGui.MenuItem("Place prefab...")) RequestPlacePrefab();
        bool canRepeatPrefab = !string.IsNullOrEmpty(_lastPrefabPath) && File.Exists(_lastPrefabPath);
        if (ImGui.MenuItem("Place last prefab", "", false, canRepeatPrefab)) PlacePrefabAtViewTarget(_lastPrefabPath!);

        ImGui.Separator();
        bool canAlign = objectCount >= 2;
        bool canDistribute = objectCount >= 3;
        string[] axisNames = AlignTools.AxisNames;
        if (ImGui.BeginMenu("Align"))
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (!ImGui.BeginMenu(axisNames[axis] + " axis")) continue;
                foreach (AlignMode mode in new[] { AlignMode.Min, AlignMode.Center, AlignMode.Max })
                {
                    AlignMode m = mode;
                    int a = axis;
                    if (ImGui.MenuItem(AlignTools.ModeName(mode), "", false, canAlign)) Schedule(() => _state.AlignSelection(m, a));
                }
                ImGui.EndMenu();
            }
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Distribute"))
        {
            if (!canDistribute) ImGui.TextDisabled("Select at least three objects.");
            for (int axis = 0; axis < 3; axis++)
            {
                int a = axis;
                if (ImGui.MenuItem(axisNames[axis] + " axis (equal gaps)", "", false, canDistribute)) Schedule(() => _state.DistributeSelection(a));
            }
            ImGui.EndMenu();
        }
    }

    // ------------------------------------------------------------------ Undo history dialog

    private void RequestUndoHistory()
    {
        _undoHistoryOpen = true;
        _undoHistoryRequested = true;
    }

    private void DrawUndoHistoryDialog()
    {
        if (_undoHistoryRequested) { ImGui.OpenPopup("Undo history###undohistorydialog"); _undoHistoryRequested = false; }
        if (!_undoHistoryOpen) return;
        CenterModal(480f, 0f);
        if (!ImGui.BeginPopupModal("Undo history###undohistorydialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _undoHistoryOpen = false;
            return;
        }

        ImGui.SeparatorText("Undo history");
        var undoLabels = _state.Undo.UndoLabels;      // oldest -> newest (applied steps)
        var redoLabels = _state.Undo.RedoLabels;      // next redo first
        var chronological = new List<string>(undoLabels.Count + redoLabels.Count);
        chronological.AddRange(undoLabels);
        for (int i = redoLabels.Count - 1; i >= 0; i--) chronological.Add(redoLabels[i]);
        int current = _state.Undo.UndoCount;
        int total = chronological.Count;
        ImGui.TextDisabled(total == 0 ? "No edits yet." : $"Step {current} of {total}. Click a step to jump to it.");
        bool live = _state.IsEditingLive;
        if (live) ImGui.TextColored(_theme.Warning, "Finish the current drag or field edit before you jump in the history.");

        if (ImGui.BeginChild("undo_history_list", new Vector2(0f, 280f), ImGuiChildFlags.Borders))
        {
            if (total == 0) ImGui.TextDisabled("Make an edit to start the history.");
            for (int k = total - 1; k >= 0; k--)
            {
                int target = k + 1;
                bool isCurrent = target == current;
                bool isFuture = target > current;
                if (isFuture) ImGui.PushStyleColor(ImGuiCol.Text, _theme.TextDisabled);
                string label = $"{(isCurrent ? "> " : "  ")}{target}. {chronological[k]}{(isFuture ? "  (redo)" : "")}###hist_{k}";
                if (ImGui.Selectable(label, isCurrent) && !isCurrent && !live)
                    Schedule(() => _state.JumpToHistory(target));
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip(isFuture ? "Redo up to this step" : "Undo back to this step");
                if (isFuture) ImGui.PopStyleColor();
            }
            string startLabel = $"{(current == 0 ? "> " : "  ")}Start (no steps applied)###hist_start";
            if (ImGui.Selectable(startLabel, current == 0) && current != 0 && !live)
                Schedule(() => _state.JumpToHistory(0));
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("Undo every step");
        }
        ImGui.EndChild();

        ImGui.Spacing();
        if (ImGui.Button("Close", new Vector2(100f, 0f))) { _undoHistoryOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    // ------------------------------------------------------------------ Prefabs

    private void RequestSavePrefab()
    {
        var selected = _state.SelectedObjects;
        if (selected.Count == 0 && !_state.SelectedEntityId.HasValue)
        {
            _state.Warn("Select objects or an entity first.");
            return;
        }
        string baseName = selected.Count == 1
            ? selected[0].Name
            : (string.IsNullOrWhiteSpace(_state.Document.MapName) ? "prefab" : _state.Document.MapName + "_prefab");
        baseName = SanitizeFileName(baseName);
        string? dir = !string.IsNullOrWhiteSpace(_state.ProjectPath) ? Path.GetDirectoryName(_state.ProjectPath)
            : (_lastPrefabPath != null ? Path.GetDirectoryName(_lastPrefabPath) : null);
        _fileDialog.ShowSave("Save selection as prefab", PrefabFile.Extension, dir, baseName + PrefabFile.Extension, path =>
        {
            Schedule(() =>
            {
                if (_state.SaveSelectionAsPrefab(path, Path.GetFileNameWithoutExtension(path))) _lastPrefabPath = path;
            });
        });
    }

    private void RequestPlacePrefab()
    {
        string? dir = !string.IsNullOrEmpty(_lastPrefabPath) ? Path.GetDirectoryName(_lastPrefabPath)
            : (!string.IsNullOrWhiteSpace(_state.ProjectPath) ? Path.GetDirectoryName(_state.ProjectPath) : null);
        _fileDialog.ShowOpen("Place prefab", PrefabFile.Extension, dir, path => Schedule(() => PlacePrefabAtViewTarget(path)));
    }

    private void PlacePrefabAtViewTarget(string path)
    {
        Vector3 target = _cameras[_activeViewport].Target;
        var spawn = new Vector3(MathF.Round(target.X / 16f) * 16f, MathF.Round(target.Y / 16f) * 16f, MathF.Round(target.Z / 16f) * 16f);
        var placed = _state.PlacePrefab(path, spawn);
        if (placed.Count > 0) _lastPrefabPath = path;
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(c => c == '/' || c == '\\' || Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        string result = new string(chars).Trim();
        return result.Length == 0 ? "prefab" : result;
    }
}
