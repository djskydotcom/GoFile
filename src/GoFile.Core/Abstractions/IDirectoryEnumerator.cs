using GoFile.Core.Models;
namespace GoFile.Core.Abstractions;
public interface IDirectoryEnumerator
{
    IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string path, CancellationToken cancellationToken = default);
    IAsyncEnumerable<string> EnumerateChildDirectoriesAsync(string path, CancellationToken cancellationToken = default);
}
