using System.IO;
using GoFile.Core.Actions;
using GoFile.Core.Services;

namespace GoFile.Windows.Tests;

public sealed class SettingsStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gofile-settings-tests-{Guid.NewGuid():N}");

    public SettingsStorageTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task SettingsRoundTripAndMergeNewActionsWithoutLosingUnknownOnes()
    {
        var storage = new SettingsStorage(Path.Combine(_root, "settings.json"));
        MenuActionSetting[] saved = [new("future-action", false, "Later"), new("copy", false, "Edit")];
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Editor", @"C:\Tools\editor.exe",
            ["--open", "{path}"], true, false, false);
        await storage.SaveAsync(new(saved, false, [tool]));
        var restored = await storage.LoadAsync();
        ActionDefinition[] actions =
        [
            new("copy", "Copy", null, ActionSource.Browser, 1, null, _ => Task.CompletedTask),
            new("new-folder", "New folder", null, ActionSource.Background, 0, null, _ => Task.CompletedTask)
        ];

        var merged = ContextMenuSettings.Merge(actions, restored.ContextMenu);
        Assert.Equal(saved, merged.Take(2));
        Assert.False(restored.ShowMenuIcons);
        Assert.Equal(tool.Id, Assert.Single(restored.CustomTools).Id);
        Assert.Equal(tool.Name, restored.CustomTools[0].Name);
        Assert.Equal(tool.Executable, restored.CustomTools[0].Executable);
        Assert.Equal(tool.Arguments, restored.CustomTools[0].Arguments);
        Assert.True(restored.CustomTools[0].SupportsFiles);
        Assert.False(restored.CustomTools[0].SupportsFolders);
        Assert.False(restored.CustomTools[0].SupportsMultiple);
        Assert.Equal(new MenuActionSetting("new-folder", true, ""), merged[2]);
        var background = ActionContext.Resolve(ActionSource.Background, null, [], @"C:\test");
        Assert.Equal("new-folder", Assert.Single(ContextMenuSettings.VisibleActions(actions, merged, background)).Action.Id);
        var browser = ActionContext.Resolve(ActionSource.Browser, null, [], @"C:\test");
        Assert.Empty(ContextMenuSettings.VisibleActions(actions, merged, browser));
    }

    [Theory]
    [InlineData("{\"Version\":2,\"ContextMenu\":[]}")]
    [InlineData("{\"Version\":3,\"ContextMenu\":[]}")]
    [InlineData("{\"Version\":1,\"ContextMenu\":[{\"Id\":\"copy\",\"Group\":\"\"}]}")]
    [InlineData("{\"Version\":1,\"ContextMenu\":[{\"Id\":\"x\",\"Enabled\":true,\"Group\":\"\"},{\"Id\":\"x\",\"Enabled\":false,\"Group\":\"\"}]}")]
    public async Task InvalidSettingsAreRejectedWithoutChangingFile(string contents)
    {
        var path = Path.Combine(_root, "settings.json");
        await File.WriteAllTextAsync(path, contents);
        await Assert.ThrowsAsync<InvalidDataException>(() => new SettingsStorage(path).LoadAsync());
        Assert.Equal(contents, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task CancelledSavePreservesPreviousSettings()
    {
        var storage = new SettingsStorage(Path.Combine(_root, "settings.json"));
        await storage.SaveAsync(new([new("copy", false, "Edit")], true, []));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.SaveAsync(AppSettings.Default, cts.Token));
        Assert.Equal(new MenuActionSetting("copy", false, "Edit"), Assert.Single((await storage.LoadAsync()).ContextMenu));
    }

    [Fact]
    public async Task FailedSavePreservesPreviousSettings()
    {
        var path = Path.Combine(_root, "settings.json");
        var storage = new SettingsStorage(path);
        await storage.SaveAsync(new([new("copy", false, "Edit")], true, []));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = await Record.ExceptionAsync(() => storage.SaveAsync(new([new("copy", true, "")], true, [])));
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal(new MenuActionSetting("copy", false, "Edit"), Assert.Single((await storage.LoadAsync()).ContextMenu));
        Assert.Single(Directory.EnumerateFiles(_root));
    }

    [Fact]
    public async Task VersionOneMigratesWithoutLosingMenuSettings()
    {
        var path = Path.Combine(_root, "settings.json");
        const string old = "{\"Version\":1,\"ContextMenu\":[{\"Id\":\"copy\",\"Enabled\":false,\"Group\":\"Edit\"}]}";
        await File.WriteAllTextAsync(path, old);
        var settings = await new SettingsStorage(path).LoadAsync();
        Assert.Equal(new MenuActionSetting("copy", false, "Edit"), Assert.Single(settings.ContextMenu));
        Assert.True(settings.ShowMenuIcons);
        Assert.Empty(settings.CustomTools);
        Assert.Equal(old, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task DuplicateToolIdsCannotBeSaved()
    {
        var path = Path.Combine(_root, "settings.json");
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Editor", @"C:\Tools\editor.exe",
            ["{path}"], true, false, false);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SettingsStorage(path).SaveAsync(new([], true, [tool, tool])));
        Assert.False(File.Exists(path));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
