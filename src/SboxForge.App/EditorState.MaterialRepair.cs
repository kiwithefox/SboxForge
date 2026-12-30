using SboxForge.SboxExport.Materials;

namespace SboxForge.App;

public sealed partial class EditorState
{
    /// <summary>
    /// Remaps one material to another in every object that uses it (face materials and the source material key).
    /// The change is one undo step. Returns the number of objects changed.
    /// </summary>
    public int RepairMaterial(string from, string to)
    {
        string fromId = MaterialAudit.ToSourceId(from);
        string toId = MaterialAudit.ToSourceId(to);
        if (fromId.Length == 0) { Warn("Choose a material to replace first."); return 0; }
        if (toId.Length == 0) { Warn("Choose a valid replacement material."); return 0; }
        if (string.Equals(fromId, toId, StringComparison.OrdinalIgnoreCase)) return 0;

        (int Objects, int Faces) counts = (0, 0);
        Edit("Repair material: " + fromId + " -> " + toId, () => counts = MaterialAudit.ApplyRepair(Document, fromId, toId));
        if (counts.Objects == 0)
        {
            Warn($"No object uses material '{fromId}'.");
            return 0;
        }
        string target = MaterialAudit.IsFlatColorId(toId) ? "flat colour #" + MaterialAudit.FlatColorHex(toId) : "'" + toId + "'";
        Success($"Repaired material '{fromId}' -> {target}: {counts.Faces} face(s) on {counts.Objects} object(s).");
        return counts.Objects;
    }

    /// <summary>Selects every object that uses the given material. Returns the number of objects added to the selection.</summary>
    public int SelectObjectsUsingMaterial(string material, bool additive = false)
    {
        string id = MaterialAudit.ToSourceId(material);
        if (id.Length == 0) return 0;
        if (!additive)
        {
            Selection.Clear();
            SelectedEntityId = null;
            SelectedFaces.Clear();
            SelectedEdges.Clear();
            SelectedVertices.Clear();
        }
        int added = 0;
        foreach (var o in Document.Objects)
        {
            if (!MaterialAudit.ObjectUsesMaterial(o, id)) continue;
            if (Selection.Contains(o.Id)) continue;
            Selection.Add(o.Id);
            added++;
        }
        if (Selection.Count != 1)
        {
            SelectedFaces.Clear();
            SelectedEdges.Clear();
            SelectedVertices.Clear();
        }
        return added;
    }
}
