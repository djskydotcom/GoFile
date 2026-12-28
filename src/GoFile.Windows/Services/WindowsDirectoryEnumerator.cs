using System.Runtime.CompilerServices;
using System.Threading.Channels;

using GoFile.Core.Abstractions;
using GoFile.Core.Models;

namespace GoFile.Windows.Services;

public sealed class WindowsDirectoryEnumerator : IDirectoryEnumerator
{
    private const int DefaultBatchSize = 64;


    // =========================================================
    // BATCHED ENUMERATION
    //
    // This is the method GoFile's UI should use.
    //
    // All synchronous filesystem work happens inside Task.Run,
    // away from WPF's UI thread.
    // =========================================================

    public async IAsyncEnumerable<IReadOnlyList<FileSystemEntry>>
        EnumerateBatchesAsync(
            string path,
            int batchSize = DefaultBatchSize,
            [EnumeratorCancellation]
            CancellationToken cancellationToken = default)
    {
        if (batchSize < 1)
        {
            batchSize = DefaultBatchSize;
        }


        // A small bounded channel prevents the filesystem worker
        // from producing an unlimited number of objects while the
        // UI is still processing earlier batches.

        var channel =
            Channel.CreateBounded<IReadOnlyList<FileSystemEntry>>(
                new BoundedChannelOptions(4)
                {
                    SingleReader = true,
                    SingleWriter = true,

                    FullMode =
                        BoundedChannelFullMode.Wait
                });


        // Do not pass the cancellation token directly to Task.Run.
        //
        // We always want the producer delegate to start so it can
        // complete the channel cleanly, even if cancellation arrives
        // immediately.

        _ = Task.Run(
            async () =>
            {
                try
                {
                    await ProduceBatchesAsync(
                        path,
                        batchSize,
                        channel.Writer,
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // Cancellation is expected during navigation.
                    //
                    // Complete without reporting an error through
                    // the channel.
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);

                    return;
                }


                channel.Writer.TryComplete();
            });


        await foreach (
            var batch in
            channel.Reader.ReadAllAsync(
                cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return batch;
        }
    }


    // =========================================================
    // BACKWARD-COMPATIBLE SINGLE-ENTRY ENUMERATION
    //
    // This preserves the existing IDirectoryEnumerator contract.
    // New GoFile UI code should use EnumerateBatchesAsync instead.
    // =========================================================

    public async IAsyncEnumerable<FileSystemEntry>
        EnumerateAsync(
            string path,
            [EnumeratorCancellation]
            CancellationToken cancellationToken = default)
    {
        await foreach (
            var batch in
            EnumerateBatchesAsync(
                path,
                DefaultBatchSize,
                cancellationToken))
        {
            foreach (var item in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();

                yield return item;
            }
        }
    }


    // =========================================================
    // CHILD DIRECTORIES
    //
    // This will later be used by breadcrumb sibling navigation.
    //
    // It is also moved off the caller's thread.
    // =========================================================

    public async IAsyncEnumerable<string>
        EnumerateChildDirectoriesAsync(
            string path,
            [EnumeratorCancellation]
            CancellationToken cancellationToken = default)
    {
        var channel =
            Channel.CreateBounded<string>(
                new BoundedChannelOptions(32)
                {
                    SingleReader = true,
                    SingleWriter = true,

                    FullMode =
                        BoundedChannelFullMode.Wait
                });


        _ = Task.Run(
            async () =>
            {
                try
                {
                    foreach (
                        var directory in
                        Directory.EnumerateDirectories(path))
                    {
                        cancellationToken
                            .ThrowIfCancellationRequested();


                        await channel.Writer.WriteAsync(
                            directory,
                            cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Expected during navigation.
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);

                    return;
                }


                channel.Writer.TryComplete();
            });


        await foreach (
            var directory in
            channel.Reader.ReadAllAsync(
                cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return directory;
        }
    }


    // =========================================================
    // WORKER
    //
    // Every call touching the filesystem occurs here on the
    // background worker:
    //
    // - directory enumeration
    // - attributes
    // - file length
    // - modified time
    // - created time
    //
    // None of those calls should execute on WPF's UI thread.
    // =========================================================

    private static async Task ProduceBatchesAsync(
        string path,
        int batchSize,
        ChannelWriter<IReadOnlyList<FileSystemEntry>> writer,
        CancellationToken cancellationToken)
    {
        var batch =
            new List<FileSystemEntry>(
                batchSize);


        foreach (
            var entryPath in
            Directory.EnumerateFileSystemEntries(path))
        {
            cancellationToken
                .ThrowIfCancellationRequested();


            var item =
                TryCreateEntry(entryPath);


            if (item is null)
            {
                continue;
            }


            batch.Add(item);


            if (batch.Count < batchSize)
            {
                continue;
            }


            await writer.WriteAsync(
                batch,
                cancellationToken);


            batch =
                new List<FileSystemEntry>(
                    batchSize);
        }


        // Publish the final partial batch.

        if (batch.Count > 0)
        {
            await writer.WriteAsync(
                batch,
                cancellationToken);
        }
    }


    // =========================================================
    // METADATA
    // =========================================================

    private static FileSystemEntry? TryCreateEntry(
    string entryPath)
{
    try
    {
        var attributes =
            File.GetAttributes(entryPath);

        var isDirectory =
            attributes.HasFlag(
                FileAttributes.Directory);


        // Hide protected compatibility junctions such as:
        //
        // C:\Documents and Settings
        //
        // These are legacy Windows reparse points that Explorer
        // normally hides. We do not skip every reparse point,
        // because ordinary symlinks and useful junctions may still
        // be legitimate filesystem entries.
        var isProtectedLegacyJunction =
            isDirectory &&
            attributes.HasFlag(FileAttributes.ReparsePoint) &&
            (
                attributes.HasFlag(FileAttributes.Hidden) ||
                attributes.HasFlag(FileAttributes.System)
            );

        if (isProtectedLegacyJunction)
        {
            return null;
        }


        FileSystemInfo info =
            isDirectory
                ? new DirectoryInfo(entryPath)
                : new FileInfo(entryPath);


        long? sizeBytes =
            isDirectory
                ? null
                : ((FileInfo)info).Length;


        return new FileSystemEntry(
            Name: info.Name,
            FullPath: info.FullName,
            IsDirectory: isDirectory,
            SizeBytes: sizeBytes,
            Modified: info.LastWriteTime,
            Created: info.CreationTime);
    }
    catch (IOException)
    {
        return null;
    }
    catch (UnauthorizedAccessException)
    {
        return null;
    }
    catch (System.Security.SecurityException)
    {
        return null;
    }
}
}