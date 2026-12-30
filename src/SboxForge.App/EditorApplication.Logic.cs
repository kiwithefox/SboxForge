using System.Numerics;
using Hexa.NET.ImGui;
using SboxForge.Core.Document;
using SboxForge.SboxExport.Logic;

namespace SboxForge.App;

public sealed unsafe partial class EditorApplication
{
    private const int LogicPanelMaxRows = 400;

    private string _logicFilter = "";
    private bool _logicOnlyWithConnections;
    private LogicPortPlan? _logicPlan;
    private MapDocument? _logicPlanDoc;
    private long _logicPlanVersion = long.MinValue;

    /// <summary>Returns the cached logic port plan, rebuilding it when the document or its version changed.</summary>
    private LogicPortPlan EnsureLogicPlan()
    {
        var doc = _state.Document;
        if (_logicPlan == null || !ReferenceEquals(_logicPlanDoc, doc) || _logicPlanVersion != _state.Version)
        {
            _logicPlan = LogicPorter.BuildPlan(doc);
            _logicPlanDoc = doc;
            _logicPlanVersion = _state.Version;
        }
        return _logicPlan;
    }

    private void SelectLogicEntity(Guid entityId)
    {
        _state.ClearSelection();
        _state.SelectedEntityId = entityId;
    }

    /// <summary>Docked "Logic" panel: lists entities with connections and what the logic port helper does with them.</summary>
    private void DrawLogicPanel()
    {
        BeginDockPanel("Logic");
        var plan = EnsureLogicPlan();

        ImGui.TextColored(_theme.Accent, "Logic port helper");
        ImGui.TextWrapped($"Ported {plan.PortedCount} of {plan.Entries.Count} entities ({plan.OutputEntityCount} with connections, {plan.LinkCount} links, {plan.UnresolvedTargetCount} unresolved target(s), {plan.DroppedCount} dropped).");
        ImGui.TextDisabled("Ported entities get a SboxForge.* component with driver settings and resolved connections in the exported .scene. Game logic code is not ported.");

        ImGui.SetNextItemWidth(-1f);
        ImGui.InputTextWithHint("##logic_filter", "Filter by class, name, component, target or output...", ref _logicFilter, 128);
        ImGui.Checkbox("Only entities with connections", ref _logicOnlyWithConnections);
        string filter = _logicFilter.Trim();

        int total = 0;
        foreach (var entry in plan.Entries)
            if (IsLogicEntryShown(entry) && LogicEntryMatches(entry, filter)) total++;
        ImGui.SameLine();
        ImGui.TextDisabled($"{total} shown");

        if (plan.PortedCount == 0)
            ImGui.TextDisabled("No port-helper entities in this map. Supported: " + string.Join(", ", LogicPorter.SupportedClasses) + ".");

        if (ImGui.BeginChild("logic_scroll", new Vector2(0, 0), ImGuiChildFlags.Borders))
        {
            int shown = 0;
            foreach (var entry in plan.Entries)
            {
                if (!IsLogicEntryShown(entry) || !LogicEntryMatches(entry, filter)) continue;
                if (shown >= LogicPanelMaxRows)
                {
                    ImGui.TextDisabled($"... more entries hidden; type in the filter to narrow the list.");
                    break;
                }
                shown++;
                DrawLogicEntry(entry);
            }
        }
        ImGui.EndChild();
        ImGui.End();
    }

    private bool IsLogicEntryShown(LogicPortEntry entry)
    {
        if (entry.Status != LogicPortStatus.NotLogic) return true;
        if (entry.Links.Count > 0) return true;
        if (_logicOnlyWithConnections) return false;
        // Show other logic-ish entities (logic_*, trigger_*, func_door/button families, math_*) even without connections,
        // so the panel is useful for finding what is not ported yet.
        string cls = entry.ClassName;
        return cls.StartsWith("logic_", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("math_", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("filter_", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("func_", StringComparison.OrdinalIgnoreCase)
            || cls.StartsWith("game_", StringComparison.OrdinalIgnoreCase);
    }

    private bool LogicEntryMatches(LogicPortEntry entry, string filter)
    {
        if (_logicOnlyWithConnections && entry.Links.Count == 0) return false;
        if (filter.Length == 0) return true;
        if (Contains(entry.ClassName) || Contains(entry.EntityName) || Contains(entry.TargetName) || Contains(entry.MappedClass) || Contains(entry.ComponentType)) return true;
        foreach (var link in entry.Links)
            if (Contains(link.Output) || Contains(link.Target) || Contains(link.Input) || Contains(link.TargetEntityClass) || Contains(link.TargetComponentType)) return true;
        return false;

        bool Contains(string? text) => text != null && text.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void DrawLogicEntry(LogicPortEntry entry)
    {
        ImGui.PushID(entry.EntityId.ToString());
        string mapping = string.Equals(entry.MappedClass, entry.ClassName, StringComparison.OrdinalIgnoreCase) ? "" : $" -> {entry.MappedClass}";
        string label = $"{entry.EntityName}  [{entry.ClassName}{mapping}]";
        bool selected = _state.SelectedEntityId == entry.EntityId;
        if (ImGui.Selectable(label, selected)) SelectLogicEntity(entry.EntityId);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Click to select this entity in the map.");

        ImGui.SameLine();
        switch (entry.Status)
        {
            case LogicPortStatus.Ported:
                ImGui.TextColored(_theme.Success, "port: " + entry.ComponentType);
                break;
            case LogicPortStatus.Dropped:
                ImGui.TextColored(_theme.Warning, "dropped (not exported)");
                break;
            default:
                ImGui.TextDisabled("no port driver");
                break;
        }

        if (entry.Status == LogicPortStatus.Ported && entry.Driver.Count > 0)
            ImGui.TextDisabled("   driver: " + FormatLogicDriver(entry.Driver));
        foreach (var link in entry.Links)
        {
            Vector4 color = !link.Resolved ? _theme.Warning : link.SpecialTarget ? _theme.Info : _theme.Success;
            ImGui.PushStyleColor(ImGuiCol.Text, color);
            ImGui.TextWrapped("   " + FormatLogicLink(link));
            ImGui.PopStyleColor();
        }
        ImGui.PopID();
    }

    private static string FormatLogicDriver(Dictionary<string, string> driver)
    {
        var parts = new List<string>(driver.Count);
        foreach (var kv in driver)
        {
            if (kv.Value.Length == 0) continue;
            parts.Add($"{kv.Key}={kv.Value}");
        }
        return string.Join(", ", parts);
    }

    private static string FormatLogicLink(LogicPortLink link)
    {
        string text = $"{link.Output} -> {link.Target}:{link.Input}";
        if (link.Delay != 0f) text += $" after {link.Delay:0.###}s";
        if (link.TimesToFire >= 0) text += $" x{link.TimesToFire}";
        if (link.SpecialTarget)
        {
            text += "  [engine target]";
        }
        else if (link.Resolved)
        {
            string target = link.TargetEntityClass.Length > 0 ? link.TargetEntityClass : link.TargetEntityName;
            if (link.TargetComponentType.Length > 0) target += " -> " + link.TargetComponentType;
            if (link.TargetEntityCount > 1) target += $" x{link.TargetEntityCount}";
            text += $"  [{target}]";
        }
        else
        {
            text += "  [target not found in map]";
        }
        return text;
    }
}
