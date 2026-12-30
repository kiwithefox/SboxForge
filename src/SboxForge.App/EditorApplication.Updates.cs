using System.Diagnostics;
using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Support;

namespace SboxForge.App;

/// <summary>Help &gt; Check for updates: asks the GitHub Releases feed for the newest release and shows the result.</summary>
public sealed unsafe partial class EditorApplication
{
    private bool _updateDialogOpen, _updateDialogRequested;
    private Task<UpdateCheckResult>? _updateTask;
    private UpdateCheckResult? _updateResult;
    private string _updateError = "";

    private static string CurrentAppVersion()
    {
        Version? v = typeof(EditorApplication).Assembly.GetName().Version;
        if (v == null) return "1.0.0";
        return v.Build < 0 ? $"{v.Major}.{v.Minor}" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private void RequestUpdateCheck()
    {
        _updateError = "";
        _updateResult = null;
        _updateDialogOpen = true;
        _updateDialogRequested = true;
        if (_updateTask != null && !_updateTask.IsCompleted) return;
        string current = CurrentAppVersion();
        _updateTask = Task.Run(() => UpdateChecker.CheckAsync(current));
    }

    /// <summary>Help menu entry. Call inside the Help menu, before its EndMenu.</summary>
    private void DrawHelpMenuItems()
    {
        if (ImGui.MenuItem("Check for updates...")) Schedule(RequestUpdateCheck);
    }

    private void OpenExternalUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { _state.Warn("Could not open the link: " + ex.Message); }
    }

    /// <summary>Draws the update check modal. Call once per frame from DrawDialogs.</summary>
    private void DrawUpdateDialog()
    {
        if (_updateDialogRequested) { ImGui.OpenPopup("Check for updates###updatedialog"); _updateDialogRequested = false; }
        if (!_updateDialogOpen) return;
        CenterModal(600f, 0f);
        if (!ImGui.BeginPopupModal("Check for updates###updatedialog", ImGuiWindowFlags.NoSavedSettings))
        {
            _updateDialogOpen = false;
            return;
        }
        ImGui.SeparatorText("Check for updates");
        if (_updateTask == null || !_updateTask.IsCompleted)
        {
            ImGui.TextDisabled("Checking GitHub for the latest SboxForge release...");
        }
        else
        {
            if (_updateResult == null)
            {
                try { _updateResult = _updateTask.GetAwaiter().GetResult(); }
                catch (Exception ex) { _updateError = "The update check failed: " + ex.Message; }
                _updateTask = null;
            }
            UpdateCheckResult? r = _updateResult;
            if (_updateError.Length > 0)
            {
                ImGui.TextColored(_theme.Error, _updateError);
            }
            else if (r == null)
            {
                ImGui.TextDisabled("No update check has run yet.");
            }
            else if (r.Error.Length > 0)
            {
                ImGui.TextColored(_theme.Warning, r.Error);
            }
            else if (!r.HasUpdate)
            {
                ImGui.TextColored(_theme.Success, $"SboxForge {r.CurrentVersion} is up to date.");
                if (r.LatestVersion.Length > 0)
                    ImGui.TextDisabled($"Latest release on GitHub: {r.LatestVersion}" + (r.PublishedAt.Length >= 10 ? $" ({r.PublishedAt[..10]})" : ""));
                ImGui.Spacing();
                if (ImGui.Button("Open releases page", new Vector2(170, 0))) OpenExternalUrl(UpdateChecker.ReleasesPageUrl);
            }
            else
            {
                ImGui.TextColored(_theme.Accent, $"SboxForge {r.LatestVersion} is available. You have {r.CurrentVersion}.");
                if (r.ReleaseName.Length > 0) ImGui.TextWrapped(r.ReleaseName);
                if (r.PublishedAt.Length >= 10) ImGui.TextDisabled("Published " + r.PublishedAt[..10]);
                if (r.Notes.Length > 0)
                {
                    ImGui.Spacing();
                    if (ImGui.BeginChild("##releasenotes", new Vector2(0, 180), ImGuiChildFlags.Borders))
                        ImGui.TextWrapped(r.Notes);
                    ImGui.EndChild();
                }
                ImGui.Spacing();
                if (r.DownloadUrl.Length > 0)
                {
                    if (ImGui.Button("Download installer", new Vector2(170, 0))) OpenExternalUrl(r.DownloadUrl);
                    ImGui.SameLine();
                }
                if (ImGui.Button("Open release page", new Vector2(170, 0)))
                    OpenExternalUrl(r.ReleaseUrl.Length > 0 ? r.ReleaseUrl : UpdateChecker.ReleasesPageUrl);
            }
        }
        ImGui.Spacing();
        if (ImGui.Button("Close", new Vector2(100, 0))) { _updateDialogOpen = false; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
}
