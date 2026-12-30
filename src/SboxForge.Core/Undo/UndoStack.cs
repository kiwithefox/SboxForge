namespace SboxForge.Core.Undo;

public interface ICommand
{
    string Name { get; }
    void Execute();
    void Undo();
}

public sealed class ActionCommand : ICommand
{
    private readonly Action _execute;
    private readonly Action _undo;
    public string Name { get; }

    public ActionCommand(string name, Action execute, Action undo)
    {
        Name = name;
        _execute = execute;
        _undo = undo;
    }

    public void Execute() => _execute();
    public void Undo() => _undo();
}

/// <summary>A command that swaps immutable state snapshots, used by the document editor for mesh and property edits.</summary>
public sealed class SnapshotCommand<T> : ICommand
{
    private readonly Action<T> _apply;
    private T _before;
    private T _after;
    public string Name { get; }

    public SnapshotCommand(string name, T before, T after, Action<T> apply)
    {
        Name = name;
        _before = before;
        _after = after;
        _apply = apply;
    }

    public void Execute() => _apply(_after);
    public void Undo() => _apply(_before);
}

/// <summary>Linear undo/redo history with a bounded capacity.</summary>
public sealed class UndoRedoStack
{
    private readonly List<ICommand> _undo = new();
    private readonly List<ICommand> _redo = new();
    public int Capacity { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public string? UndoName => CanUndo ? _undo[^1].Name : null;
    public string? RedoName => CanRedo ? _redo[^1].Name : null;
    /// <summary>Labels of the applied steps, oldest first (the last entry is the step <see cref="Undo"/> would revert).</summary>
    public IReadOnlyList<string> UndoLabels => _undo.Select(c => c.Name).ToList();
    /// <summary>Labels of the undone steps in the order <see cref="Redo"/> would re-apply them (next redo first).</summary>
    public IReadOnlyList<string> RedoLabels => _redo.Select(c => c.Name).Reverse().ToList();
    public event Action? Changed;

    public UndoRedoStack(int capacity = 256)
    {
        Capacity = System.Math.Max(1, capacity);
    }

    public void Execute(ICommand command)
    {
        command.Execute();
        Push(command);
    }

    /// <summary>Records a command that has already been applied to the document.</summary>
    public void Push(ICommand command)
    {
        _undo.Add(command);
        _redo.Clear();
        while (_undo.Count > Capacity) _undo.RemoveAt(0);
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (!CanUndo) return false;
        var cmd = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        cmd.Undo();
        _redo.Add(cmd);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo) return false;
        var cmd = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        cmd.Execute();
        _undo.Add(cmd);
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Moves the history to the state after <paramref name="targetUndoCount"/> applied steps: undoes or redoes as many
    /// steps as needed. The target is clamped to 0..(UndoCount + RedoCount). Returns false when nothing moved.
    /// </summary>
    public bool JumpTo(int targetUndoCount)
    {
        targetUndoCount = System.Math.Clamp(targetUndoCount, 0, _undo.Count + _redo.Count);
        if (targetUndoCount == _undo.Count) return false;
        while (_undo.Count > targetUndoCount)
        {
            var cmd = _undo[^1];
            _undo.RemoveAt(_undo.Count - 1);
            cmd.Undo();
            _redo.Add(cmd);
        }
        while (_undo.Count < targetUndoCount)
        {
            var cmd = _redo[^1];
            _redo.RemoveAt(_redo.Count - 1);
            cmd.Execute();
            _undo.Add(cmd);
        }
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }
}
