using GoFile.Windows.Services;
using System.IO;

namespace GoFile.Windows.Tests;

public sealed class WindowsDirectoryEnumeratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gofile-enumeration-tests-{Guid.NewGuid():N}");

    public WindowsDirectoryEnumeratorTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task YieldsBatchesAndStopsAfterCancellation()
    {
        for (var index = 0; index < 130; index++)
            await File.WriteAllTextAsync(Path.Combine(_root, $"{index:D3}.txt"), "x");
        using var cts = new CancellationTokenSource();
        var enumerator = new WindowsDirectoryEnumerator();
        var batches = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in enumerator.EnumerateBatchesAsync(_root, 32, cts.Token))
            {
                Assert.InRange(batch.Count, 1, 32);
                batches++;
                cts.Cancel();
            }
        });

        Assert.Equal(1, batches);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
