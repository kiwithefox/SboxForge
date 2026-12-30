using System.Numerics;
using SboxForge.Core.Document;

namespace SboxForge.App;

public sealed partial class EditorState
{
    /// <summary>Aligns the selected unlocked objects to the selection bounds on one axis (0 = X, 1 = Y, 2 = Z).</summary>
    public bool AlignSelection(AlignMode mode, int axis)
    {
        if (axis < 0 || axis > 2) return false;
        var targets = SelectedObjects.Where(o => !IsObjectLocked(o)).ToList();
        if (targets.Count < 2)
        {
            Warn("Select at least two unlocked objects to align.");
            return false;
        }
        var deltas = AlignTools.ComputeAlign(targets, mode, axis);
        if (deltas.Count == 0) return false;
        string label = $"Align {AlignTools.ModeName(mode)} on {AlignTools.AxisNames[axis]}";
        int moved = 0;
        Edit(label, () =>
        {
            foreach (var o in targets)
            {
                if (!deltas.TryGetValue(o.Id, out Vector3 delta) || delta.LengthSquared() < 1e-12f) continue;
                o.Transform = o.Transform.WithPosition(o.Transform.Position + delta);
                moved++;
            }
        }, meshChanged: false);
        if (moved > 0) Info($"{label}: moved {moved} object(s).");
        return moved > 0;
    }

    /// <summary>Spaces the selected unlocked objects evenly on one axis (0 = X, 1 = Y, 2 = Z). Needs three objects.</summary>
    public bool DistributeSelection(int axis)
    {
        if (axis < 0 || axis > 2) return false;
        var targets = SelectedObjects.Where(o => !IsObjectLocked(o)).ToList();
        if (targets.Count < 3)
        {
            Warn("Select at least three unlocked objects to distribute.");
            return false;
        }
        var deltas = AlignTools.ComputeDistribute(targets, axis);
        string label = $"Distribute on {AlignTools.AxisNames[axis]}";
        int moved = 0;
        Edit(label, () =>
        {
            foreach (var o in targets)
            {
                if (!deltas.TryGetValue(o.Id, out Vector3 delta) || delta.LengthSquared() < 1e-12f) continue;
                o.Transform = o.Transform.WithPosition(o.Transform.Position + delta);
                moved++;
            }
        }, meshChanged: false);
        if (moved > 0) Info($"{label}: spaced {moved} object(s) evenly.");
        else Info($"{label}: the objects are already evenly spaced.");
        return moved > 0;
    }
}
