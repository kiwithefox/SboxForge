using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Project;

namespace SboxForge.App;

/// <summary>Autosave of unsaved work into the recovery folder, and the recovery offer shown after an unclean exit.</summary>
public sealed unsafe partial class EditorApplication
{
    private const double AutoSaveIntervalSeconds = 120.0;

    private readonly List<RecoveryEntry> _autoSaveEntries = new();
    private readonly HashSet<string> _autoSaveSessionSlots = new(StringComparer.Ordinal);
    private bool _autoSaveDialogOpen, _autoSaveDialogRequested;
    private bool _autoSaveDiscardConfirmed;
    private Task? _autoSaveTask;
    private string _autoSaveTaskSlot = "";
    private long _autoSaveTaskVersion = -1;
    private long _autoSaveLastVersion = long.MinValue;
    private double _autoSaveNextDue;
    private string _autoSaveCurrentSlot = "";

    private static double AutoSaveNowSeconds() => Environment.TickCount64 / 1000.0;

    /// <summary>Reads leftover recovery copies (from an earlier crash) and opens the recovery dialog when there are any.</summary>
    private void InitAutoSave()
    {
        _autoSaveNextDue = AutoSaveNowSeconds() + AutoSaveIntervalSeconds;
        try
        {
            var found = AutoSaveStore.ListRecoveries(AutoSaveStore.DefaultDirectory);
            if (found.Count == 0) return;
            _autoSaveEntries.AddRange(found);
            _autoSaveDialogOpen = true;
            _autoSaveDialogRequested = true;
            _state.Warn($"Autosave found {found.Count} recovery cop{(found.Count == 1 ? "y" : "ies")} from a session that did not close normally.");
        }
        catch (Exception ex)
        {
            _state.Warn("Recovery scan failed: " + ex.Message);
        }
    }

    /// <summary>Called every frame: collects a finished background save and writes a new recovery copy when the document changed.</summary>
    private void TickAutoSave()
    {
        // Pick up a save that finished on the worker thread.
        if (_autoSaveTask != null && _autoSaveTask.IsCompleted)
        {
            var task = _autoSaveTask;
            _autoSaveTask = null;
            try
            {
                task.GetAwaiter().GetResult();
                _autoSaveLastVersion = _autoSaveTaskVersion;
                _autoSaveCurrentSlot = _autoSaveTaskSlot;
                _autoSaveSessionSlots.Add(_autoSaveTaskSlot);
                _state.Info("Autosaved a recovery copy of '" + _state.Document.Name + "'.");
            }
            catch (Exception ex)
            {
                _state.Warn("Autosave failed: " + ex.Message);
            }
            _autoSaveNextDue = AutoSaveNowSeconds() + AutoSaveIntervalSeconds;
        }

        if (!_state.Dirty)
        {
            _autoSaveLastVersion = long.MinValue;
            // The document is saved (or freshly loaded): its recovery copy is no longer needed.
            if (_autoSaveTask == null && _autoSaveCurrentSlot.Length > 0)
            {
                string slot = _autoSaveCurrentSlot;
                _autoSaveCurrentSlot = "";
                _autoSaveSessionSlots.Remove(slot);
                try { AutoSaveStore.DeleteRecovery(AutoSaveStore.DefaultDirectory, slot); } catch { /* best effort */ }
            }
            return;
        }
        if (_autoSaveTask != null) return;

        double now = AutoSaveNowSeconds();
        if (now < _autoSaveNextDue) return;
        _autoSaveNextDue = now + AutoSaveIntervalSeconds;
        if (_autoSaveLastVersion == _state.Version) return;

        // Snapshot on the UI thread so the worker only does file IO on an immutable string.
        string slotKey;
        string json;
        long version = _state.Version;
        string name = _state.Document.Name;
        string mapName = _state.Document.MapName;
        string originalPath = _state.ProjectPath ?? "";
        byte[]? pakfile = _state.PakfileBytes;
        int objectCount = _state.Document.Objects.Count;
        int entityCount = _state.Document.Entities.Count;
        try
        {
            slotKey = AutoSaveStore.SlotKeyFor(_state.ProjectPath, mapName);
            json = SboxForgeProject.SaveToJson(_state.Document);
        }
        catch (Exception ex)
        {
            _state.Warn("Autosave snapshot failed: " + ex.Message);
            return;
        }

        _autoSaveTaskSlot = slotKey;
        _autoSaveTaskVersion = version;
        _autoSaveTask = Task.Run(() =>
            AutoSaveStore.SaveRecoveryJson(AutoSaveStore.DefaultDirectory, slotKey, json, name, mapName, originalPath, pakfile, objectCount, entityCount, DateTime.UtcNow));
    }

    /// <summary>Called on a clean exit: waits briefly for a pending save and removes the recovery copies written this session.</summary>
    private void ShutdownAutoSave()
    {
        try
        {
            if (_autoSaveTask != null)
            {
                try { _autoSaveTask.Wait(2000); } catch { /* reported next start if the file is usable */ }
                if (_autoSaveTask.IsCompletedSuccessfully) _autoSaveSessionSlots.Add(_autoSaveTaskSlot);
                _autoSaveTask = null;
            }
            // Recovery copies from earlier sessions that the user did not open stay on disk. This session's copies go
            // when the document is clean or saved; a dirty document keeps its copy (unless the user confirmed discarding
            // the changes at Exit), so closing the window with unsaved work still offers recovery on the next start.
            string keepSlot = _state.Dirty && !_autoSaveDiscardConfirmed ? _autoSaveCurrentSlot : "";
            foreach (string slot in _autoSaveSessionSlots)
            {
                if (slot.Length > 0 && string.Equals(slot, keepSlot, StringComparison.Ordinal)) continue;
                try { AutoSaveStore.DeleteRecovery(AutoSaveStore.DefaultDirectory, slot); } catch { /* best effort */ }
            }
            _autoSaveSessionSlots.Clear();
            _autoSaveCurrentSlot = "";
        }
        catch { /* best effort teardown */ }
    }

    private void DiscardRecoveryEntry(RecoveryEntry entry)
    {
        try { AutoSaveStore.DeleteRecovery(AutoSaveStore.DefaultDirectory, entry.SlotKey); }
        catch (Exception ex) { _state.Warn("Recovery copy could not be deleted: " + ex.Message); }
        _autoSaveEntries.RemoveAll(e => string.Equals(e.SlotKey, entry.SlotKey, StringComparison.Ordinal));
        if (string.Equals(_autoSaveCurrentSlot, entry.SlotKey, StringComparison.Ordinal)) _autoSaveCurrentSlot = "";
        _autoSaveSessionSlots.Remove(entry.SlotKey);
    }

    private void OpenRecoveryEntry(RecoveryEntry entry)
    {
        try
        {
            if (!File.Exists(entry.FilePath))
            {
                _state.Warn("Recovery file is missing: " + entry.FilePath);
                _autoSaveEntries.RemoveAll(e => string.Equals(e.SlotKey, entry.SlotKey, StringComparison.Ordinal));
                return;
            }
            if (!_state.OpenProject(entry.FilePath)) return;
            // The recovery copy holds unsaved work: point the document back at its real project and mark it dirty,
            // so Ctrl+S writes the original file and the autosave keeps protecting the recovered data.
            _state.ProjectPath = string.IsNullOrWhiteSpace(entry.OriginalProjectPath) ? null : entry.OriginalProjectPath;
            _state.ApplyLiveChange(meshChanged: false);
            _autoSaveCurrentSlot = entry.SlotKey;
            _autoSaveSessionSlots.Add(entry.SlotKey);
            _autoSaveLastVersion = long.MinValue;
            _autoSaveNextDue = AutoSaveNowSeconds() + AutoSaveIntervalSeconds;
            _state.Success("Recovered unsaved work: " + (string.IsNullOrWhiteSpace(entry.Name) ? entry.MapName : entry.Name));
        }
        catch (Exception ex)
        {
            _state.Error("Recovery failed: " + ex.Message);
        }
    }

    private void DrawAutoSaveDialog()
    {
        if (_autoSaveDialogRequested) { ImGui.OpenPopup("Recover unsaved work###autosavedialog"); _autoSaveDialogRequested = false; }
        if (!_autoSaveDialogOpen) return;
        CenterModal(640f, 0f);
        if (!ImGui.BeginPopupModal("Recover unsaved work###autosavedialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _autoSaveDialogOpen = false;
            return;
        }

        ImGui.SeparatorText("Recover unsaved work?");
        ImGui.TextWrapped("SboxForge found recovery copies from a session that did not close normally. Open one to restore its unsaved edits, or discard it.");
        ImGui.Spacing();

        RecoveryEntry? toOpen = null, toDiscard = null;
        if (_autoSaveEntries.Count == 0)
            ImGui.TextDisabled("There are no recovery copies left.");
        foreach (var entry in _autoSaveEntries)
        {
            ImGui.PushID(entry.SlotKey);
            ImGui.TextColored(_theme.Accent, string.IsNullOrWhiteSpace(entry.Name) ? "(untitled map)" : entry.Name);
            ImGui.SameLine();
            ImGui.TextDisabled(entry.SavedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            string origin = string.IsNullOrWhiteSpace(entry.OriginalProjectPath) ? "Not saved to a project file yet" : entry.OriginalProjectPath;
            ImGui.TextWrapped($"{entry.ObjectCount} objects, {entry.EntityCount} entities - {origin}");
            if (ImGui.Button("Open recovery", new Vector2(130, 0))) toOpen = entry;
            ImGui.SameLine();
            if (ImGui.Button("Discard", new Vector2(90, 0))) toDiscard = entry;
            ImGui.PopID();
            ImGui.Separator();
        }

        if (toDiscard != null) DiscardRecoveryEntry(toDiscard);
        if (toOpen != null || _autoSaveEntries.Count == 0)
        {
            _autoSaveDialogOpen = false;
            ImGui.CloseCurrentPopup();
        }
        else if (ImGui.Button("Later", new Vector2(100, 0)))
        {
            _autoSaveDialogOpen = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        ImGui.TextDisabled("Recovery copies stay on disk until you open or discard them.");
        ImGui.EndPopup();

        if (toOpen != null)
        {
            var entry = toOpen;
            Schedule(() => OpenRecoveryEntry(entry));
        }
    }
}
