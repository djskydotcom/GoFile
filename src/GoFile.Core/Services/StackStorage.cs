using System.Text.Json;
using GoFile.Core.Models;

namespace GoFile.Core.Services;

public sealed record StackSnapshotEntry(long Sequence, FileSystemEntry Item);
public sealed record StackSnapshot(long NextSequence, IReadOnlyList<StackSnapshotEntry> Entries);

public sealed class StackStorage(string path)
{
    private const int CurrentVersion = 1;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public async Task<StackSnapshot> LoadAsync(CancellationToken cancellationToken = default)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException) { return new(1, []); }
        catch (DirectoryNotFoundException) { return new(1, []); }
        await using var ownedStream = stream;
        var document = await JsonSerializer.DeserializeAsync<StackDocument>(ownedStream, Options, cancellationToken)
            ?? throw new InvalidDataException("Stack file is empty.");
        if (document.Version != CurrentVersion || document.Entries is null || document.NextSequence <= 0)
            throw new InvalidDataException("Stack file has an unsupported version or missing entries.");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sequences = new HashSet<long>();
        var result = new List<StackSnapshotEntry>(document.Entries.Count);
        foreach (var entry in document.Entries)
        {
            if (entry is null || entry.Sequence <= 0 || entry.Sequence >= document.NextSequence ||
                string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(entry.FullPath) ||
                !paths.Add(entry.FullPath) || !sequences.Add(entry.Sequence))
                throw new InvalidDataException("Stack file contains an invalid or duplicate entry.");
            result.Add(new(entry.Sequence, new FileSystemEntry(entry.Name, entry.FullPath, entry.IsDirectory,
                entry.SizeBytes, entry.Modified, entry.Created)));
        }
        return new(document.NextSequence, result);
    }

    public async Task SaveAsync(StackSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new IOException("Stack file has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".stack-{Guid.NewGuid():N}.tmp");
        try
        {
            var document = new StackDocument(CurrentVersion, snapshot.NextSequence, snapshot.Entries.Select(entry => new StoredEntry(
                entry.Sequence, entry.Item.Name, entry.Item.FullPath, entry.Item.IsDirectory,
                entry.Item.SizeBytes, entry.Item.Modified, entry.Item.Created)).ToList());
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, document, Options, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private sealed record StackDocument(int Version, long NextSequence, List<StoredEntry>? Entries);
    private sealed record StoredEntry(long Sequence, string Name, string FullPath, bool IsDirectory,
        long? SizeBytes, DateTime? Modified, DateTime? Created);
}
