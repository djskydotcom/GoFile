using System.ComponentModel;
using System.Security;
using GoFile.Core.Models;
using GoFile.Core.Services;

namespace GoFile.Windows.Services;

public enum RenamePreviewStatus { Ready, Unchanged, Skipped, Invalid }

public sealed record BatchRenamePreview(
    FileSystemEntry Item, string? Destination, RenamePreviewStatus Status, string Message, FileIdentity? Identity);

public sealed record BatchRenameResult(
    BatchRenamePreview Preview, bool Succeeded, string? Error, MoveUndoToken? UndoToken, string? UndoWarning);

public sealed record BatchUndoResult(MoveUndoToken Token, bool Succeeded, string? Error);

public sealed class BatchRenameService(FileOperationService operations)
{
    public IReadOnlyList<BatchRenamePreview> Preview(
        IReadOnlyList<FileSystemEntry> items, IReadOnlyList<RenameRule> rules,
        IEnumerable<string> stackPaths, CancellationToken cancellationToken = default)
    {
        var stack = stackPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var previews = new List<BatchRenamePreview>();
        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            var result = BatchRenameRules.Apply(item, rules, index);
            if (result.Skipped) { previews.Add(new(item, null, RenamePreviewStatus.Skipped, "Does not match", null)); continue; }
            if (result.Error is not null) { previews.Add(new(item, null, RenamePreviewStatus.Invalid, result.Error, null)); continue; }
            try
            {
                if (!sources.Add(item.FullPath)) throw new IOException("The same source appears more than once.");
                var parent = Path.GetDirectoryName(item.FullPath) ?? throw new IOException("The source has no parent folder.");
                var destination = Path.Combine(parent, result.Name!);
                var attributes = File.GetAttributes(item.FullPath);
                if ((attributes & FileAttributes.Directory) != 0) throw new IOException("Folders are not supported.");
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked or reparse-point files are not supported.");
                var identity = operations.GetFileIdentity(item.FullPath);
                if (string.Equals(item.FullPath, destination, StringComparison.Ordinal))
                    previews.Add(new(item, destination, RenamePreviewStatus.Unchanged, "Unchanged", identity));
                else if (!string.Equals(item.FullPath, destination, StringComparison.OrdinalIgnoreCase) &&
                         (stack.Contains(destination) || Exists(destination)))
                    previews.Add(new(item, destination, RenamePreviewStatus.Invalid, "Destination already exists or is in the Stack.", identity));
                else
                    previews.Add(new(item, destination, RenamePreviewStatus.Ready, "Ready", identity));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or ArgumentException or NotSupportedException)
            {
                previews.Add(new(item, null, RenamePreviewStatus.Invalid, ex.Message, null));
            }
        }

        var duplicates = previews.Where(entry => entry.Destination is not null && entry.Status == RenamePreviewStatus.Ready)
            .GroupBy(entry => entry.Destination!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < previews.Count; i++)
            if (previews[i].Destination is { } destination && duplicates.Contains(destination))
                previews[i] = previews[i] with { Status = RenamePreviewStatus.Invalid, Message = "Multiple items have the same destination." };
        return previews;
    }

    public IReadOnlyList<BatchRenameResult> Execute(IReadOnlyList<BatchRenamePreview> preview)
    {
        if (preview.Any(item => item.Status == RenamePreviewStatus.Invalid))
            throw new InvalidOperationException("Resolve all preview errors before renaming.");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in preview.Where(item => item.Status == RenamePreviewStatus.Ready))
        {
            if (item.Destination is null ||
                !string.Equals(Path.GetDirectoryName(item.Item.FullPath), Path.GetDirectoryName(item.Destination), StringComparison.OrdinalIgnoreCase) ||
                !targets.Add(item.Destination))
                throw new InvalidOperationException("The rename preview contains invalid or duplicate destinations.");
        }
        var results = new List<BatchRenameResult>();
        foreach (var item in preview.Where(item => item.Status == RenamePreviewStatus.Ready))
        {
            try
            {
                var destination = item.Destination ?? throw new IOException("The destination is missing.");
                var attributes = File.GetAttributes(item.Item.FullPath);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new IOException("The source is no longer a regular file.");
                if (item.Identity is null || operations.GetFileIdentity(item.Item.FullPath) != item.Identity)
                    throw new IOException("The source changed since the preview.");
                if (!string.Equals(item.Item.FullPath, destination, StringComparison.OrdinalIgnoreCase) && Exists(destination))
                    throw new IOException("The destination appeared since the preview.");
                var moved = operations.MoveWithUndo(item.Item.FullPath, destination, isDirectory: false);
                if (moved.UndoToken is { } token && token.Identity != item.Identity)
                {
                    try
                    {
                        operations.UndoMove(token);
                        results.Add(new(item, false, "The source changed during the operation; the move was reversed.", null, null));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
                    {
                        results.Add(new(item, true, null, token,
                            $"The source changed during the operation; automatic reversal failed: {ex.Message}"));
                    }
                    continue;
                }
                results.Add(new(item, true, null, moved.UndoToken, moved.UndoWarning));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or ArgumentException or NotSupportedException)
            {
                results.Add(new(item, false, ex.Message, null, null));
            }
        }
        return results;
    }

    public IReadOnlyList<BatchUndoResult> Undo(IReadOnlyList<MoveUndoToken> tokens, IEnumerable<string> stackPaths)
    {
        var stack = stackPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<BatchUndoResult>();
        foreach (var token in tokens.Reverse())
        {
            try
            {
                if (!string.Equals(token.Original, token.Destination, StringComparison.OrdinalIgnoreCase) &&
                    stack.Contains(token.Destination) && stack.Contains(token.Original))
                    throw new IOException("The original path is already represented in the Stack.");
                operations.UndoMove(token);
                if (stack.Remove(token.Destination)) stack.Add(token.Original);
                results.Add(new(token, true, null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
            {
                results.Add(new(token, false, ex.Message));
            }
        }
        return results;
    }

    private static bool Exists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
