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
/// Manages an Undo/Redo stack of <see cref="ICommandAction"/> operations.
/// </summary>
public sealed class CommandHistory
{
    private readonly Stack<ICommandAction> _undoStack = new();
    private readonly Stack<ICommandAction> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public void Execute(ICommandAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        action.Execute();
        _undoStack.Push(action);
        _redoStack.Clear();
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
        return true;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }
}
