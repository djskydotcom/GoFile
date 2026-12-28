using System.Text.Json;
using System.IO;
using GoFile.Core.Models;
using GoFile.Core.Services;

namespace GoFile.Windows.Tests;

public sealed class StackStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gofile-stack-tests-{Guid.NewGuid():N}");

    public StackStorageTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task RoundTripKeepsSequenceAndOfflinePathsWithoutAccessingThem()
    {
        var storage = new StackStorage(Path.Combine(_root, "stack.json"));
        var item = new FileSystemEntry("missing.txt", @"\\offline-server\share\missing.txt", false, 42, null, null);

        await storage.SaveAsync(new StackSnapshot(9, [new StackSnapshotEntry(3, item)]));
        var loaded = await storage.LoadAsync();

        Assert.Equal(9, loaded.NextSequence);
        var entry = Assert.Single(loaded.Entries);
        Assert.Equal(3, entry.Sequence);
        Assert.Equal(item.FullPath, entry.Item.FullPath);
        Assert.Equal(42, entry.Item.SizeBytes);
    }

    [Fact]
    public async Task EmptyStackRetainsNextSequence()
    {
        var storage = new StackStorage(Path.Combine(_root, "stack.json"));
        await storage.SaveAsync(new StackSnapshot(7, []));

        var loaded = await storage.LoadAsync();

        Assert.Empty(loaded.Entries);
        Assert.Equal(7, loaded.NextSequence);
    }

    [Fact]
    public async Task DuplicatePathsAreRejectedWithoutChangingTheFile()
    {
        var path = Path.Combine(_root, "stack.json");
        var entry = new { Sequence = 1, Name = "x", FullPath = @"C:\x", IsDirectory = false };
        var duplicate = new { Sequence = 2, Name = "x", FullPath = @"c:\X", IsDirectory = false };
        var contents = JsonSerializer.Serialize(new { Version = 1, NextSequence = 3, Entries = new[] { entry, duplicate } });
        await File.WriteAllTextAsync(path, contents);

        await Assert.ThrowsAsync<InvalidDataException>(() => new StackStorage(path).LoadAsync());

        Assert.Equal(contents, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task CancelledSaveLeavesPreviousSnapshotIntact()
    {
        var path = Path.Combine(_root, "stack.json");
        var storage = new StackStorage(path);
        await storage.SaveAsync(new StackSnapshot(5, []));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => storage.SaveAsync(new StackSnapshot(10, []), cts.Token));

        Assert.Equal(5, (await storage.LoadAsync()).NextSequence);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
