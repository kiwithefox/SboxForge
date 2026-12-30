namespace SboxForge.App;

public sealed partial class EditorState
{
    /// <summary>Number of undo steps currently applied (0 = the oldest state in the history).</summary>
    public int HistoryPosition => Undo.UndoCount;

    /// <summary>Total number of steps in the history (applied plus redoable steps).</summary>
    public int HistoryLength => Undo.UndoCount + Undo.RedoCount;

    /// <summary>
    /// Moves the history to the state after <paramref name="targetUndoCount"/> applied steps: undoes or redoes as many
    /// steps as needed. The target is clamped to the available range.
    /// </summary>
    public bool JumpToHistory(int targetUndoCount)
    {
        if (IsEditingLive)
        {
            Warn("Finish the current drag or field edit before you jump in the history.");
            return false;
        }
        int before = Undo.UndoCount;
        if (targetUndoCount == before) return false;
        if (!Undo.JumpTo(targetUndoCount)) return false;
        int after = Undo.UndoCount;
        if (after == 0) Info($"History: moved back to the start ({before} step(s) undone).");
        else if (after > before) Info($"History: re-applied steps up to '{Undo.UndoName ?? "action"}'.");
        else Info($"History: undid {before - after} step(s); now at step {after} of {HistoryLength} ('{Undo.UndoName ?? "start"}').");
        return true;
    }
}
