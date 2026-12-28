using GoFile.Windows.Services;
using System.IO;

namespace GoFile.Windows.Tests;

public sealed class FileOperationServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gofile-tests-{Guid.NewGuid():N}");
    private readonly FileOperationService _service = new();

    public FileOperationServiceTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void CreateFolderCreatesOneFolderAndRejectsCollisions()
    {
        var path = _service.CreateFolder(_root, "New folder");
        Assert.True(Directory.Exists(path));
        File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");
        Assert.Throws<IOException>(() => _service.CreateFolder(_root, "New folder"));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
        File.WriteAllText(Path.Combine(_root, "existing"), "file");
        Assert.Throws<IOException>(() => _service.CreateFolder(_root, "existing"));
        Assert.Equal("file", File.ReadAllText(Path.Combine(_root, "existing")));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\outside")]
    [InlineData(@"nested\folder")]
    [InlineData("name.")]
    [InlineData("name ")]
    public void CreateFolderRejectsInvalidOrNestedNames(string name)
    {
        Assert.Throws<ArgumentException>(() => _service.CreateFolder(_root, name));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void CreateFolderDoesNotCreateAMissingParent()
    {
        Assert.Throws<IOException>(() => _service.CreateFolder(Path.Combine(_root, "missing"), "child"));
        Assert.False(Directory.Exists(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void RepeatedCopyInSameFolderUsesNumericSuffixes()
    {
        var source = CreateFile("report.txt", "original");

        var first = _service.Transfer([source], _root, move: false, renameCollisions: true);
        var second = _service.Transfer([source], _root, move: false, renameCollisions: true);

        Assert.Equal(FileOperationStatus.Succeeded, Assert.Single(first).Status);
        Assert.Equal(FileOperationStatus.Succeeded, Assert.Single(second).Status);
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "report-1.txt")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(_root, "report-2.txt")));
        Assert.Equal("original", File.ReadAllText(source));
    }

    [Fact]
    public void MovePreservesSourceWhenDestinationCollides()
    {
        var source = CreateFile(@"source\report.txt", "source");
        var destination = CreateDirectory("destination");
        File.WriteAllText(Path.Combine(destination, "report.txt"), "existing");

        var result = Assert.Single(_service.Transfer([source], destination, move: true, renameCollisions: false));

        Assert.Equal(FileOperationStatus.Failed, result.Status);
        Assert.Equal("source", File.ReadAllText(source));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(destination, "report.txt")));
    }

    [Fact]
    public void MoveToSameFolderIsSkippedAndMoveElsewhereSucceeds()
    {
        var source = CreateFile("report.txt", "content");
        var destination = CreateDirectory("destination");

        var skipped = Assert.Single(_service.Transfer([source], _root, move: true, renameCollisions: true));
        var moved = Assert.Single(_service.Transfer([source], destination, move: true, renameCollisions: true));

        Assert.Equal(FileOperationStatus.Skipped, skipped.Status);
        Assert.Equal(FileOperationStatus.Succeeded, moved.Status);
        Assert.False(File.Exists(source));
        Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "report.txt")));
    }

    [Fact]
    public void FailedItemDoesNotHideSuccessfulItemInBatch()
    {
        var locked = CreateFile("locked.txt", "locked");
        var available = CreateFile("available.txt", "available");
        var destination = CreateDirectory("destination");
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var results = _service.Transfer([locked, available], destination, move: false, renameCollisions: true);

        Assert.Equal(FileOperationStatus.Failed, results[0].Status);
        Assert.False(string.IsNullOrEmpty(results[0].Error));
        Assert.Equal(FileOperationStatus.Succeeded, results[1].Status);
        Assert.Equal("available", File.ReadAllText(Path.Combine(destination, "available.txt")));
    }

    [Fact]
    public void LockedMoveLeavesTheOriginalInPlace()
    {
        var source = CreateFile("locked.txt", "content");
        var destination = CreateDirectory("destination");
        using var handle = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = Assert.Single(_service.Transfer([source], destination, move: true, renameCollisions: true));

        Assert.Equal(FileOperationStatus.Failed, result.Status);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(destination, "locked.txt")));
    }

    [Fact]
    public void CopyFolderIntoDescendantIsRejectedWithoutCreatingDestination()
    {
        var source = CreateDirectory("source");
        var child = CreateDirectory(@"source\child");

        var result = Assert.Single(_service.Transfer([source], child, move: false, renameCollisions: true));

        Assert.Equal(FileOperationStatus.Failed, result.Status);
        Assert.False(Directory.Exists(Path.Combine(child, "source")));
    }

    [Fact]
    public void FolderCollisionKeepsTheWholeFolderName()
    {
        var source = CreateDirectory(@"source\folder.v1");
        var destination = CreateDirectory("destination");
        File.WriteAllText(Path.Combine(destination, "folder.v1"), "existing");

        var result = Assert.Single(_service.Transfer([source], destination, move: false, renameCollisions: true));

        Assert.Equal(FileOperationStatus.Succeeded, result.Status);
        Assert.True(Directory.Exists(Path.Combine(destination, "folder.v1-1")));
    }

    [Fact]
    public void RenameCanBeUndoneWithoutOverwritingAnotherItem()
    {
        var source = CreateFile("original.txt", "content");
        var renamed = Path.Combine(_root, "renamed.txt");
        var result = _service.MoveWithUndo(source, renamed, isDirectory: false);
        Assert.NotNull(result.UndoToken);

        File.WriteAllText(source, "new file");
        Assert.Throws<IOException>(() => _service.UndoMove(result.UndoToken));
        Assert.Equal("new file", File.ReadAllText(source));
        Assert.Equal("content", File.ReadAllText(renamed));

        File.Delete(source);
        _service.UndoMove(result.UndoToken);
        Assert.Equal("content", File.ReadAllText(source));
        Assert.False(File.Exists(renamed));
    }

    [Fact]
    public void RenameUndoRejectsReplacementFile()
    {
        var source = CreateFile("original.txt", "content");
        var replacement = CreateFile("replacement.txt", "replacement");
        var renamed = Path.Combine(_root, "renamed.txt");
        var result = _service.MoveWithUndo(source, renamed, isDirectory: false);
        Assert.NotNull(result.UndoToken);
        File.Delete(renamed);
        File.Move(replacement, renamed);

        Assert.Throws<IOException>(() => _service.UndoMove(result.UndoToken));
        Assert.Equal("replacement", File.ReadAllText(renamed));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void SingleMoveCanBeUndone()
    {
        var source = CreateFile("original.txt", "content");
        var destination = CreateDirectory("destination");
        var result = Assert.Single(_service.Transfer([source], destination, move: true,
            renameCollisions: true, captureUndo: true));
        Assert.Equal(FileOperationStatus.Succeeded, result.Status);
        Assert.NotNull(result.UndoToken);

        _service.UndoMove(result.UndoToken);

        Assert.Equal("content", File.ReadAllText(source));
        Assert.False(File.Exists(Path.Combine(destination, "original.txt")));
    }

    private string CreateDirectory(string relative) =>
        Directory.CreateDirectory(Path.Combine(_root, relative)).FullName;

    private string CreateFile(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
