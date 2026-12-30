namespace PDFDesk.Core.Commands;

/// <summary>
/// Represents a reversible user action for the Undo/Redo stack.
/// </summary>
public interface ICommandAction
{
    string Description { get; }
    void Execute();
    void Undo();
}

/// <summary>
/// Simple delegate-backed <see cref="ICommandAction"/> for concise Undo/Redo commands.
/// </summary>
public sealed class DelegateCommandAction(string description, Action execute, Action undo) : ICommandAction
{
    public string Description { get; } = description;
    public void Execute() => execute();
    public void Undo() => undo();
}

/// <summary>
/// Manages an Undo/Redo stack of <see cref="ICommandAction"/> operations.
/// </summary>
public sealed class CommandHistory
{
    private readonly Stack<ICommandAction> _undoStack = new();
    private readonly Stack<ICommandAction> _redoStack = new();

    public event Action? HistoryChanged;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public string? NextUndoDescription => _undoStack.Count > 0 ? _undoStack.Peek().Description : null;
    public string? NextRedoDescription => _redoStack.Count > 0 ? _redoStack.Peek().Description : null;

    public void Execute(ICommandAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action.Execute();
        _undoStack.Push(action);
        _redoStack.Clear();
        HistoryChanged?.Invoke();
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0)
        {
            return false;
        }

        var action = _undoStack.Pop();
        action.Undo();
        _redoStack.Push(action);
        HistoryChanged?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0)
        {
            return false;
        }

        var action = _redoStack.Pop();
        action.Execute();
        _undoStack.Push(action);
        HistoryChanged?.Invoke();
        return true;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        HistoryChanged?.Invoke();
    }
}
