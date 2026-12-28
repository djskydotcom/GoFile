using GoFile.Core.Models;

namespace GoFile.Core.Actions;

[Flags]
public enum ActionSource
{
    Browser = 1,
    Stack = 2,
    Background = 4
}

public sealed class ActionContext
{
    private ActionContext(ActionSource source, FileSystemEntry? clickedItem,
        IReadOnlyList<FileSystemEntry> selectedItems, IReadOnlyList<FileSystemEntry> targetItems,
        string? currentDirectory)
    {
        Source = source;
        ClickedItem = clickedItem;
        SelectedItems = selectedItems;
        TargetItems = targetItems;
        CurrentDirectory = currentDirectory;
    }

    public ActionSource Source { get; }
    public FileSystemEntry? ClickedItem { get; }
    public IReadOnlyList<FileSystemEntry> SelectedItems { get; }
    public IReadOnlyList<FileSystemEntry> TargetItems { get; }
    public string? CurrentDirectory { get; }

    public static ActionContext Resolve(ActionSource source, FileSystemEntry? clickedItem,
        IEnumerable<FileSystemEntry> selectedItems, string? currentDirectory)
    {
        if (source is not (ActionSource.Browser or ActionSource.Stack or ActionSource.Background))
            throw new ArgumentOutOfRangeException(nameof(source));
        if (source == ActionSource.Background && clickedItem is not null)
            throw new ArgumentException("Background actions cannot have a clicked item.", nameof(clickedItem));

        var selected = Array.AsReadOnly(selectedItems.Select(Snapshot).ToArray());
        var clicked = clickedItem is null ? null : Snapshot(clickedItem);
        IReadOnlyList<FileSystemEntry> targets;
        if (source == ActionSource.Background)
            targets = Array.AsReadOnly(Array.Empty<FileSystemEntry>());
        else if (clicked is null || selected.Any(item =>
                     string.Equals(item.FullPath, clicked.FullPath, StringComparison.OrdinalIgnoreCase)))
            targets = selected;
        else
            targets = Array.AsReadOnly(new[] { clicked });
        return new(source, clicked, selected, targets, currentDirectory);
    }

    private static FileSystemEntry Snapshot(FileSystemEntry item) =>
        new(item.Name, item.FullPath, item.IsDirectory, item.SizeBytes, item.Modified, item.Created)
        {
            IsInStack = item.IsInStack
        };
}
