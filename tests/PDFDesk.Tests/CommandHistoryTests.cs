using PDFDesk.Core.Commands;

namespace PDFDesk.Tests;

public sealed class CommandHistoryTests
{
    private sealed class IncrementCommand(List<int> log, int value) : ICommandAction
    {
        public string Description => $"Add {value}";
        public void Execute() => log.Add(value);
        public void Undo() => log.RemoveAt(log.Count - 1);
    }

    [Fact]
    public void ExecuteUndoRedo_MaintainsConsistentState()
    {
        var log = new List<int>();
        var history = new CommandHistory();

        history.Execute(new IncrementCommand(log, 1));
        history.Execute(new IncrementCommand(log, 2));

        Assert.Equal([1, 2], log);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);

        Assert.True(history.Undo());
        Assert.Equal([1], log);
        Assert.True(history.CanRedo);

        Assert.True(history.Redo());
        Assert.Equal([1, 2], log);
        Assert.False(history.CanRedo);
    }
}
