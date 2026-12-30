using System.Numerics;
using Hexa.NET.ImGui;

namespace SboxForge.App;

/// <summary>Modal file / folder chooser built with ImGui (open, save and folder pick modes).</summary>
public sealed class FileDialog
{
    private bool _isOpen;
    private bool _requestOpen;
    private bool _saveMode;
    private bool _folderMode;
    private string _title = "Open";
    private string _dir = "";
    private string _file = "";
    private string _ext = "";
    private string _error = "";
    private string _filterText = "";
    private string _newFolderName = "";
    private Action<string>? _accept;
    private Action? _onCancel;
    private readonly List<(string Name, bool IsDir)> _entries = new();
    private bool _listDirty = true;

    public bool IsOpen => _isOpen;

    public void ShowOpen(string title, string extension, string? startDir, Action<string> onAccept, Action? onCancel = null)
    {
        Begin(title, extension, startDir, "", onAccept, onCancel, save: false, folder: false);
    }

    public void ShowSave(string title, string extension, string? startDir, string defaultFile, Action<string> onAccept, Action? onCancel = null)
    {
        Begin(title, extension, startDir, defaultFile, onAccept, onCancel, save: true, folder: false);
    }

    public void ShowFolder(string title, string? startDir, Action<string> onAccept, Action? onCancel = null)
    {
        Begin(title, "", startDir, "", onAccept, onCancel, save: false, folder: true);
    }

    private void Begin(string title, string extension, string? startDir, string defaultFile, Action<string> onAccept, Action? onCancel, bool save, bool folder)
    {
        _title = title;
        _onCancel = onCancel;
        _ext = extension ?? "";
        _saveMode = save;
        _folderMode = folder;
        _accept = onAccept;
        _file = defaultFile ?? "";
        _error = "";
        _filterText = "";
        _newFolderName = "";
        _dir = ResolveStartDir(startDir);
        _listDirty = true;
        _isOpen = true;
        _requestOpen = true;
    }

    private static string ResolveStartDir(string? startDir)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(startDir))
            {
                string d = startDir!.Trim().Trim('"');
                if (File.Exists(d)) d = Path.GetDirectoryName(d) ?? d;
                if (Directory.Exists(d)) return Path.GetFullPath(d);
            }
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (Directory.Exists(docs)) return docs;
        }
        catch { }
        return Environment.CurrentDirectory;
    }

    private void Refresh()
    {
        _listDirty = false;
        _entries.Clear();
        try
        {
            if (!Directory.Exists(_dir)) { _error = "Folder does not exist: " + _dir; return; }
            foreach (string d in Directory.GetDirectories(_dir))
            {
                string name = Path.GetFileName(d);
                if (name.StartsWith('.')) continue;
                _entries.Add((name, true));
            }
            if (!_folderMode)
            {
                foreach (string f in Directory.GetFiles(_dir))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith('.')) continue;
                    if (_ext.Length > 0 && !name.EndsWith(_ext, StringComparison.OrdinalIgnoreCase)) continue;
                    _entries.Add((name, false));
                }
            }
            _entries.Sort((a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            _error = ex.Message;
        }
    }

    private void Navigate(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) { _error = "Folder does not exist: " + dir; return; }
            _dir = Path.GetFullPath(dir);
            _error = "";
            _listDirty = true;
        }
        catch (Exception ex) { _error = ex.Message; }
    }

    private void Accept()
    {
        if (_folderMode)
        {
            if (!Directory.Exists(_dir)) { _error = "Folder does not exist."; return; }
            string chosen = _dir;
            var accept = _accept;
            _accept = null;
            _onCancel = null;
            Close();
            accept?.Invoke(chosen);
            return;
        }
        string name = _file.Trim().Trim('"');
        if (name.Length == 0) { _error = "Enter a file name."; return; }
        string path;
        try
        {
            path = Path.IsPathRooted(name) ? name : Path.Combine(_dir, name);
            if (Path.GetDirectoryName(path) is { Length: > 0 } parent && !Directory.Exists(parent)) { _error = "Folder does not exist: " + parent; return; }
            if (_ext.Length > 0 && !path.EndsWith(_ext, StringComparison.OrdinalIgnoreCase)) path += _ext;
            path = Path.GetFullPath(path);
        }
        catch (Exception ex) { _error = ex.Message; return; }
        if (!_saveMode && !File.Exists(path)) { _error = "File not found: " + path; return; }
        var acceptFile = _accept;
        _accept = null;
        _onCancel = null;
        Close();
        acceptFile?.Invoke(path);
    }

    private void Cancel()
    {
        _isOpen = false;
        _accept = null;
        var cancel = _onCancel;
        _onCancel = null;
        if (ImGui.IsPopupOpen("###file_dialog")) ImGui.CloseCurrentPopup();
        cancel?.Invoke();
    }

    private void Close()
    {
        _isOpen = false;
        ImGui.CloseCurrentPopup();
    }

    public void Draw()
    {
        if (_requestOpen)
        {
            ImGui.OpenPopup("###file_dialog");
            _requestOpen = false;
        }
        if (!_isOpen) return;
        var vp = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(vp.WorkPos + vp.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(new Vector2(780, 520), ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(_title + "###file_dialog", ImGuiWindowFlags.NoSavedSettings))
        {
            if (_isOpen)
            {
                _isOpen = false;
                _accept = null;
                var cancel = _onCancel;
                _onCancel = null;
                cancel?.Invoke();
            }
            return;
        }

        // Quick locations.
        void QuickButton(string label, string path)
        {
            if (ImGui.SmallButton(label)) Navigate(path);
            ImGui.SameLine();
        }
        QuickButton("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        QuickButton("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        QuickButton("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        if (ImGui.SmallButton("Up"))
        {
            try { if (Path.GetDirectoryName(_dir) is { Length: > 0 } up) Navigate(up); } catch { }
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Refresh")) _listDirty = true;

        // Path bar.
        ImGui.SetNextItemWidth(-1f);
        string dirEdit = _dir;
        if (ImGui.InputText("##dir", ref dirEdit, 1024, ImGuiInputTextFlags.EnterReturnsTrue)) Navigate(dirEdit.Trim().Trim('"'));
        if (ImGui.IsItemDeactivatedAfterEdit() && dirEdit != _dir) Navigate(dirEdit.Trim().Trim('"'));

        // Toolbar: filter / new folder.
        if (!_folderMode)
        {
            ImGui.SetNextItemWidth(220f);
            ImGui.InputTextWithHint("##filter", "Filter by name...", ref _filterText, 128);
            ImGui.SameLine();
        }
        ImGui.SetNextItemWidth(180f);
        ImGui.InputTextWithHint("##newfolder", "New folder name", ref _newFolderName, 128);
        ImGui.SameLine();
        if (ImGui.Button("New folder") && _newFolderName.Trim().Length > 0)
        {
            try
            {
                string np = Path.Combine(_dir, _newFolderName.Trim());
                Directory.CreateDirectory(np);
                _newFolderName = "";
                _error = "";
                _listDirty = true;
            }
            catch (Exception ex) { _error = ex.Message; }
        }

        if (_listDirty) Refresh();

        float reserve = _folderMode ? 104f : 140f;
        if (ImGui.BeginChild("files", new Vector2(0, MathF.Max(80f, ImGui.GetContentRegionAvail().Y - reserve)), ImGuiChildFlags.Borders))
        {
            string needle = _filterText.Trim();
            string? enterDir = null;
            bool accepted = false;
            foreach (var e in _entries)
            {
                if (needle.Length > 0 && e.Name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                ImGui.PushID(e.Name);
                if (e.IsDir)
                {
                    if (ImGui.Selectable("[DIR]  " + e.Name, false, ImGuiSelectableFlags.AllowDoubleClick) && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        enterDir = Path.Combine(_dir, e.Name);
                    if (ImGui.IsItemClicked() && !ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    {
                        // Single click on a folder selects it as the target name too (used by folder mode's current dir only).
                    }
                }
                else
                {
                    if (ImGui.Selectable(e.Name, string.Equals(_file, e.Name, StringComparison.OrdinalIgnoreCase)))
                        _file = e.Name;
                    if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) accepted = true;
                }
                ImGui.PopID();
            }
            if (_entries.Count == 0) ImGui.TextDisabled(_folderMode ? "No sub-folders." : "No matching files in this folder.");
            if (enterDir != null) Navigate(enterDir);
            else if (accepted) Accept();
        }
        ImGui.EndChild();

        if (!_folderMode)
        {
            ImGui.SetNextItemWidth(-1f);
            ImGui.InputText("File name", ref _file, 512, ImGuiInputTextFlags.EnterReturnsTrue);
            if (ImGui.IsItemDeactivatedAfterEdit() && _file.Length > 0 && ImGui.IsKeyPressed(ImGuiKey.Enter)) Accept();
            if (_saveMode && _file.Trim().Length > 0)
            {
                try
                {
                    string check = Path.IsPathRooted(_file) ? _file : Path.Combine(_dir, _file);
                    if (!check.EndsWith(_ext, StringComparison.OrdinalIgnoreCase) && _ext.Length > 0) check += _ext;
                    if (File.Exists(check)) ImGui.TextColored(EditorThemes.Current.Warning, "The file exists and will be overwritten.");
                }
                catch { }
            }
        }
        else
        {
            ImGui.TextDisabled("Navigate to the folder you want, then press 'Select folder'.");
        }

        if (_error.Length > 0) ImGui.TextColored(EditorThemes.Current.Error, _error);

        string okLabel = _folderMode ? "Select folder" : _saveMode ? "Save" : "Open";
        if (ImGui.Button(okLabel, new Vector2(120, 0))) Accept();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(100, 0))) Cancel();
        ImGui.SameLine();
        ImGui.TextDisabled("Double-click a file to accept.");

        ImGui.EndPopup();
    }
}
