using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Document;
using SboxForge.SboxExport.Materials;
using SboxForge.Source1.Vfs;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private MaterialAuditReport? _materialAudit;
    private MapDocument? _materialAuditDoc;
    private long _materialAuditVersion = long.MinValue;
    private VirtualFileSystem? _materialAuditVfs;
    private readonly Dictionary<string, (MaterialAuditState State, string Detail)> _materialStateCache = new(StringComparer.OrdinalIgnoreCase);
    private string _materialFilter = "";
    private bool _materialProblemsOnly;
    private string _materialMessage = "";

    private bool _materialPickerOpen, _materialPickerRequested;
    private string _materialPickerTarget = "";
    private string _materialPickerFilter = "";
    private VirtualFileSystem? _materialAvailableVfs;
    private readonly List<string> _materialAvailable = new();

    private bool _flatOpen, _flatRequested;
    private string _flatTarget = "";
    private int _flatR = 160, _flatG = 160, _flatB = 165;

    // ------------------------------------------------------------------ Material repair panel

    /// <summary>Docked panel listing every material of the map with repair actions (replace or flat colour).</summary>
    private void DrawMaterialRepairPanel()
    {
        BeginDockPanel("Materials");
        ImGui.SeparatorText("Material repair");
        if (ImGui.SmallButton("Refresh")) InvalidateMaterialAudit();
        ImGui.SameLine();
        ImGui.Checkbox("Problems only", ref _materialProblemsOnly);
        ImGui.SameLine();
        ImGui.TextDisabled(_state.Vfs == null ? "No content mounted" : "Content mounted");

        EnsureMaterialAudit();
        var report = _materialAudit!;
        ImGui.TextColored(_theme.Success, $"{report.OkCount} OK");
        ImGui.SameLine(); ImGui.TextDisabled("|");
        ImGui.SameLine();
        ImGui.TextColored(report.MissingCount > 0 ? _theme.Error : _theme.TextDisabled,
            $"{report.MissingVmtCount} missing VMT, {report.MissingTextureCount} missing texture");
        ImGui.SameLine(); ImGui.TextDisabled("|");
        ImGui.SameLine();
        ImGui.TextDisabled($"{report.BuiltInCount} built-in, {report.Entries.Count} total");

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##matfilter", "Filter materials...", ref _materialFilter, 128);

        if (report.MissingCount > 0)
            ImGui.TextWrapped("Missing materials export as generated stand-ins. Use 'Replace...' to point them at a material from mounted content, or 'Flat colour...' to give the faces a solid colour.");
        if (_materialMessage.Length > 0)
            ImGui.TextColored(_theme.Info, _materialMessage);

        if (ImGui.BeginChild("material_list", new Vector2(0f, 0f), ImGuiChildFlags.Borders))
        {
            string filter = _materialFilter.Trim();
            int shown = 0;
            foreach (var entry in report.Entries)
            {
                if (_materialProblemsOnly && entry.State is MaterialAuditState.Ok or MaterialAuditState.BuiltIn) continue;
                if (filter.Length > 0 && !entry.Material.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                shown++;
                DrawMaterialRow(entry);
            }
            if (report.Entries.Count == 0) ImGui.TextDisabled("The map uses no materials yet.");
            else if (shown == 0) ImGui.TextDisabled("No materials match the filter.");
        }
        ImGui.EndChild();

        DrawMaterialPickerPopup();
        DrawFlatColorPopup();
        ImGui.End();
    }

    private void EnsureMaterialAudit()
    {
        var doc = _state.Document;
        var vfs = _state.Vfs;
        if (!ReferenceEquals(_materialAuditVfs, vfs))
        {
            _materialStateCache.Clear();
            _materialAvailable.Clear();
            _materialAvailableVfs = null;
        }
        if (_materialAudit != null && ReferenceEquals(_materialAuditDoc, doc) && _materialAuditVersion == _state.Version && ReferenceEquals(_materialAuditVfs, vfs))
            return;
        _materialAudit = MaterialAudit.Audit(doc, vfs, _materialStateCache);
        _materialAuditDoc = doc;
        _materialAuditVersion = _state.Version;
        _materialAuditVfs = vfs;
    }

    private void InvalidateMaterialAudit()
    {
        _materialAudit = null;
        _materialAuditDoc = null;
        _materialMessage = "";
    }

    private static uint MaterialStateColor(MaterialAuditState state) => state switch
    {
        MaterialAuditState.MissingVmt => 0xFF5050FFu,
        MaterialAuditState.MissingTexture => 0xFF5CC2FFu,
        MaterialAuditState.Ok => 0xFF8CE073u,
        _ => 0xFFA0A0A0u,
    };

    private static string MaterialStateLabel(MaterialAuditState state) => state switch
    {
        MaterialAuditState.MissingVmt => "Missing VMT",
        MaterialAuditState.MissingTexture => "Missing texture",
        MaterialAuditState.Ok => "OK",
        _ => "Built-in",
    };

    private void DrawMaterialRow(MaterialAuditEntry entry)
    {
        ImGui.PushID(entry.Material);
        float baseX = ImGui.GetCursorPosX();
        Vector2 rowStart = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(rowStart + new Vector2(0f, 4f), rowStart + new Vector2(10f, 14f), MaterialStateColor(entry.State), 2f);
        float indent = 18f;
        if (entry.IsFlat && MaterialAudit.TryParseFlatColor(entry.Material, out byte fr, out byte fg, out byte fb))
        {
            Vector2 a = rowStart + new Vector2(14f, 3f), b = rowStart + new Vector2(28f, 15f);
            dl.AddRectFilled(a, b, HexCol(fr / 255f, fg / 255f, fb / 255f, 1f), 2f);
            dl.AddRect(a, b, HexCol(_theme.Border.X, _theme.Border.Y, _theme.Border.Z, 0.9f), 2f);
            indent = 34f;
        }
        ImGui.SetCursorPosX(baseX + indent);
        ImGui.TextUnformatted(entry.Material);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(MaterialStateLabel(entry.State) + ": " + entry.Detail);
        ImGui.SameLine();
        ImGui.TextDisabled($"{entry.FaceCount} faces, {entry.ObjectCount} objects");

        ImGui.NewLine();
        ImGui.SetCursorPosX(baseX + indent);
        if (ImGui.SmallButton("Select"))
        {
            int n = _state.SelectObjectsUsingMaterial(entry.Material);
            if (n > 0)
            {
                _materialMessage = $"Selected {n} object(s) that use '{entry.Material}'.";
                _state.Info(_materialMessage);
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Select every object that uses this material");
        ImGui.SameLine();
        if (ImGui.SmallButton("Replace..."))
        {
            _materialPickerTarget = entry.Material;
            _materialPickerFilter = "";
            _materialPickerOpen = true;
            _materialPickerRequested = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Use another material from the mounted content instead");
        ImGui.SameLine();
        if (ImGui.SmallButton("Flat colour..."))
        {
            _flatTarget = entry.Material;
            if (MaterialAudit.TryParseFlatColor(entry.Material, out byte r, out byte g, out byte b))
            {
                _flatR = r; _flatG = g; _flatB = b;
            }
            else
            {
                _flatR = 160; _flatG = 160; _flatB = 165;
            }
            _flatOpen = true;
            _flatRequested = true;
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Replace with a solid colour material (exported as a flat colour texture)");
        ImGui.SameLine();
        ImGui.TextDisabled(MaterialStateLabel(entry.State));
        ImGui.Spacing();
        ImGui.PopID();
    }

    private void ApplyMaterialRepair(string from, string to, string targetLabel)
    {
        int changed = _state.RepairMaterial(from, to);
        if (changed > 0)
        {
            InvalidateMaterialAudit();
            _materialMessage = $"Replaced '{from}' with {targetLabel} on {changed} object(s). Export the addon to write the new material.";
        }
    }

    // ------------------------------------------------------------------ Replace picker popup

    private void EnsureAvailableMaterials()
    {
        var vfs = _state.Vfs;
        if (ReferenceEquals(_materialAvailableVfs, vfs) && _materialAvailable.Count > 0) return;
        _materialAvailable.Clear();
        _materialAvailableVfs = vfs;
        if (vfs == null) return;
        _materialAvailable.AddRange(MaterialAudit.ListAvailableMaterials(vfs, "", 50000));
    }

    private void DrawMaterialPickerPopup()
    {
        if (_materialPickerRequested)
        {
            ImGui.OpenPopup("Replace material###materialpicker");
            _materialPickerRequested = false;
        }
        if (!_materialPickerOpen) return;
        if (!ImGui.BeginPopup("Replace material###materialpicker"))
        {
            _materialPickerOpen = false;
            return;
        }
        string target = _materialPickerTarget;
        ImGui.SeparatorText("Replace material");
        ImGui.TextWrapped($"Pick a replacement for '{target}' from the mounted content:");
        ImGui.SetNextItemWidth(340f);
        ImGui.InputTextWithHint("##matpickfilter", "Search materials...", ref _materialPickerFilter, 128);
        EnsureAvailableMaterials();
        string pickFilter = _materialPickerFilter.Trim();
        string? picked = null;
        bool narrowed = false;
        if (ImGui.BeginChild("mat_pick_list", new Vector2(360f, 240f), ImGuiChildFlags.Borders))
        {
            if (_state.Vfs == null) ImGui.TextDisabled("No content is mounted. Mount game content in the Asset Browser first.");
            else if (_materialAvailable.Count == 0) ImGui.TextDisabled("No VMT materials were found in the mounted content.");
            else
            {
                int shown = 0;
                const int maxShown = 120;
                foreach (string id in _materialAvailable)
                {
                    if (pickFilter.Length > 0 && !id.Contains(pickFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (shown >= maxShown) { narrowed = true; break; }
                    shown++;
                    if (ImGui.Selectable(id)) picked = id;
                }
                if (shown == 0) ImGui.TextDisabled("No materials match.");
            }
        }
        ImGui.EndChild();
        if (narrowed) ImGui.TextDisabled("Showing the first 120 matches. Type more of the name to narrow the list.");
        if (picked != null)
        {
            _materialPickerOpen = false;
            ImGui.CloseCurrentPopup();
            ApplyMaterialRepair(target, picked, "'" + picked + "'");
        }
        if (ImGui.Button("Cancel", new Vector2(90f, 0f)))
        {
            _materialPickerOpen = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    // ------------------------------------------------------------------ Flat colour popup

    private void DrawFlatColorPopup()
    {
        if (_flatRequested)
        {
            ImGui.OpenPopup("Flat colour###flatcolourpicker");
            _flatRequested = false;
        }
        if (!_flatOpen) return;
        if (!ImGui.BeginPopup("Flat colour###flatcolourpicker"))
        {
            _flatOpen = false;
            return;
        }
        ImGui.SeparatorText("Flat colour");
        ImGui.TextWrapped($"Give '{_flatTarget}' a solid colour. The exporter writes a solid colour material and texture.");
        Vector2 p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        Vector2 size = new(56f, 26f);
        dl.AddRectFilled(p, p + size, HexCol(_flatR / 255f, _flatG / 255f, _flatB / 255f, 1f), 3f);
        dl.AddRect(p, p + size, HexCol(_theme.Border.X, _theme.Border.Y, _theme.Border.Z, 1f), 3f);
        ImGui.Dummy(size);
        ImGui.SameLine();
        ImGui.TextDisabled($"#{_flatR:x2}{_flatG:x2}{_flatB:x2}");
        ImGui.SetNextItemWidth(180f);
        ImGui.DragInt("Red", ref _flatR, 1f, 0, 255, "%d", ImGuiSliderFlags.AlwaysClamp);
        ImGui.SetNextItemWidth(180f);
        ImGui.DragInt("Green", ref _flatG, 1f, 0, 255, "%d", ImGuiSliderFlags.AlwaysClamp);
        ImGui.SetNextItemWidth(180f);
        ImGui.DragInt("Blue", ref _flatB, 1f, 0, 255, "%d", ImGuiSliderFlags.AlwaysClamp);
        ImGui.Spacing();
        string target = _flatTarget;
        if (ImGui.Button("Apply", new Vector2(90f, 0f)))
        {
            string flatId = MaterialAudit.FlatColorId((byte)Math.Clamp(_flatR, 0, 255), (byte)Math.Clamp(_flatG, 0, 255), (byte)Math.Clamp(_flatB, 0, 255));
            _flatOpen = false;
            ImGui.CloseCurrentPopup();
            ApplyMaterialRepair(target, flatId, "flat colour #" + MaterialAudit.FlatColorHex(flatId));
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(90f, 0f)))
        {
            _flatOpen = false;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
