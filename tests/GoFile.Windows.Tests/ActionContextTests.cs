using GoFile.Core.Actions;
using GoFile.Core.Models;

namespace GoFile.Windows.Tests;

public sealed class ActionContextTests
{
    private static FileSystemEntry Item(string name) => new(name, $@"C:\test\{name}", false, 1, null, null);

    [Fact]
    public void ClickingSelectedItemTargetsTheEntireSelection()
    {
        var a = Item("a.txt");
        var b = Item("b.txt");
        var context = ActionContext.Resolve(ActionSource.Browser, b, [a, b], @"C:\test");

        Assert.Equal([a.FullPath, b.FullPath], context.TargetItems.Select(item => item.FullPath));
        Assert.Equal(b.FullPath, context.ClickedItem!.FullPath);
    }

    [Fact]
    public void ClickingOutsideSelectionTargetsOnlyClickedItemWithoutChangingSnapshot()
    {
        var a = Item("a.txt");
        var b = Item("b.txt");
        var c = Item("c.txt");
        var selection = new List<FileSystemEntry> { a, b };
        var context = ActionContext.Resolve(ActionSource.Browser, c, selection, @"C:\test");
        selection.Clear();
        c.IsInStack = true;

        Assert.Equal([a.FullPath, b.FullPath], context.SelectedItems.Select(item => item.FullPath));
        Assert.Equal(c.FullPath, Assert.Single(context.TargetItems).FullPath);
        Assert.False(context.TargetItems[0].IsInStack);
    }

    [Theory]
    [InlineData(ActionSource.Browser)]
    [InlineData(ActionSource.Stack)]
    public void KeyboardContextUsesSelection(ActionSource source)
    {
        var selection = new[] { Item("a"), Item("b") };
        var context = ActionContext.Resolve(source, null, selection, @"C:\test");

        Assert.Null(context.ClickedItem);
        Assert.Equal(selection.Select(item => item.FullPath), context.TargetItems.Select(item => item.FullPath));
    }

    [Fact]
    public void BackgroundTargetsNoFilesEvenWhenSelectionExists()
    {
        var context = ActionContext.Resolve(ActionSource.Background, null, [Item("a"), Item("b")], @"C:\test");

        Assert.Empty(context.TargetItems);
        Assert.Equal(2, context.SelectedItems.Count);
    }

    [Fact]
    public async Task BuiltInAndCustomActionsReceiveTheSameFrozenTargets()
    {
        var a = Item("a");
        var b = Item("b");
        var c = Item("c");
        var context = ActionContext.Resolve(ActionSource.Stack, c, [a, b], @"C:\test");
        var registry = new ActionRegistry();
        var received = new List<IReadOnlyList<string>>();
        Task Capture(ActionContext ctx)
        {
            received.Add(ctx.TargetItems.Select(item => item.FullPath).ToArray());
            return Task.CompletedTask;
        }
        registry.Register(new("copy", "Copy", null, ActionSource.Browser | ActionSource.Stack, 1, null, Capture));
        registry.Register(new("custom", "Custom", null, ActionSource.Browser | ActionSource.Stack, 1, 1, Capture));
        registry.Register(new("rename", "Rename", null, ActionSource.Browser | ActionSource.Stack, 1, 1, Capture));

        await registry.ExecuteAsync("copy", context);
        await registry.ExecuteAsync("custom", context);
        Assert.Equal([c.FullPath], received[0]);
        Assert.Equal(received[0], received[1]);
        Assert.Equal(ActionSource.Stack, context.Source);

        var multiple = ActionContext.Resolve(ActionSource.Stack, b, [a, b], @"C:\test");
        Assert.False(registry.Actions.Single(action => action.Id == "rename").CanExecute(multiple));
        Assert.False(registry.Actions.Single(action => action.Id == "custom").CanExecute(multiple));
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.ExecuteAsync("rename", multiple));
    }

    [Fact]
    public void RegistryRejectsDuplicateIdsAndInvalidSources()
    {
        var registry = new ActionRegistry();
        var action = new ActionDefinition("test", "Test", null, ActionSource.Browser, 1, 1, _ => Task.CompletedTask);
        registry.Register(action);
        Assert.Throws<ArgumentException>(() => registry.Register(action));
        Assert.Throws<ArgumentException>(() => registry.Register(action with { Id = "bad", Sources = (ActionSource)8 }));
    }
}
