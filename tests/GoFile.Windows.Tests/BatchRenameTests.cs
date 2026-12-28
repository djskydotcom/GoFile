using System.IO;
using GoFile.Core.Models;
using GoFile.Core.Services;
using GoFile.Windows.Services;

namespace GoFile.Windows.Tests;

public sealed class BatchRenameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"gofile-rename-{Guid.NewGuid():N}");
    private readonly FileOperationService _files = new();
    private readonly BatchRenameService _service;

    public BatchRenameTests()
    {
        Directory.CreateDirectory(_root);
        _service = new(_files);
    }

    private static RenameRule Rule(RenameOperation operation, string value = "", string replacement = "",
        long start = 1, long step = 1, int digits = 3) => new(operation, value, replacement, start, step, digits);

    private FileSystemEntry CreateFile(string name, string content = "content")
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return new(name, path, false, content.Length, null, new DateTime(2026, 12, 27));
    }

    [Fact]
    public void ComposableOperationsKeepTheExtensionAndUseConfiguredNumbers()
    {
        var item = CreateFile("IMG_4821.jpg");
        var rules = new[] { Rule(RenameOperation.FindReplace, "IMG_", "Photo_"), Rule(RenameOperation.ReplaceNumber) };
        Assert.Equal("Photo_001.jpg", BatchRenameRules.Apply(item, rules, 0).Name);
        Assert.Equal("Photo_005.jpg", BatchRenameRules.Apply(item, [rules[0], Rule(RenameOperation.ReplaceNumber, start: 5)], 0).Name);
    }

    [Theory]
    [InlineData(RenameOperation.Prefix, "New_", "", "New_Summer Trip_009.jpg")]
    [InlineData(RenameOperation.Suffix, "_Final", "", "Summer Trip_009_Final.jpg")]
    [InlineData(RenameOperation.RemoveText, "Trip_", "", "Summer 009.jpg")]
    [InlineData(RenameOperation.Insert, "_NEW_", "", "Sum_NEW_mer Trip_009.jpg")]
    [InlineData(RenameOperation.Uppercase, "", "", "SUMMER TRIP_009.jpg")]
    [InlineData(RenameOperation.Lowercase, "", "", "summer trip_009.jpg")]
    [InlineData(RenameOperation.TitleCase, "", "", "Summer Trip_009.jpg")]
    [InlineData(RenameOperation.ReplaceSpaces, "_", "", "Summer_Trip_009.jpg")]
    [InlineData(RenameOperation.RegexReplace, @"_[0-9]+$", "", "Summer Trip.jpg")]
    [InlineData(RenameOperation.Extension, "png", "", "Summer Trip_009.png")]
    [InlineData(RenameOperation.AddToNumber, "", "", "Summer Trip_012.jpg")]
    public void IndividualOperationsProduceExpectedNames(RenameOperation operation, string value, string replacement, string expected)
    {
        var item = CreateFile("Summer Trip_009.jpg");
        Assert.Equal(expected, BatchRenameRules.Apply(item, [Rule(operation, value, replacement, start: 3)], 0).Name);
    }

    [Fact]
    public void SequencesWildcardsTokensAndConditionsWork()
    {
        var item = CreateFile("IMG_9823.jpg");
        Assert.Equal("IMG_9823_Z.jpg", BatchRenameRules.Apply(item, [Rule(RenameOperation.Letters, "Z", "_")], 0).Name);
        Assert.Equal("IMG_9823_AA.jpg", BatchRenameRules.Apply(item, [Rule(RenameOperation.Letters, "Z", "_")], 1).Name);
        Assert.Equal("Holiday_002.jpg", BatchRenameRules.Apply(item, [Rule(RenameOperation.Wildcard, "IMG_*.jpg", "Holiday_###.jpg")], 1).Name);
        Assert.Equal("20261227_IMG_9823_001.jpg", BatchRenameRules.Apply(item,
            [Rule(RenameOperation.Template, "{created:yyyyMMdd}_{name}_{counter}{ext}")], 0).Name);
        Assert.True(BatchRenameRules.Apply(item, [Rule(RenameOperation.OnlyContains, "draft")], 0).Skipped);
        Assert.Equal("2026-12-27_IMG_9823.jpg", BatchRenameRules.Apply(item,
            [Rule(RenameOperation.DatePrefix, "yyyy-MM-dd", "_")], 0).Name);
    }

    [Fact]
    public void InvalidNamesAndFolderEntriesAreReported()
    {
        var item = CreateFile("file.txt");
        Assert.NotNull(BatchRenameRules.Apply(item, [Rule(RenameOperation.Prefix, @"bad\")], 0).Error);
        Assert.NotNull(BatchRenameRules.Apply(item, [Rule(RenameOperation.RegexReplace, "[", "")], 0).Error);
        var folder = new FileSystemEntry("folder", Path.Combine(_root, "folder"), true, null, null, null);
        Assert.NotNull(BatchRenameRules.Apply(folder, [Rule(RenameOperation.Suffix, "_new")], 0).Error);
    }

    [Fact]
    public void RegexCaptureTrimAndDotfileNamesAreHandled()
    {
        var photo = CreateFile("2026-12-25_Photo.jpg");
        Assert.Equal("Photo_2026-12-25.jpg", BatchRenameRules.Apply(photo,
            [Rule(RenameOperation.RegexReplace, @"^([0-9-]+)_(.+)$", "$2_$1")], 0).Name);
        var trimmed = CreateFile("___Photo___.jpg");
        Assert.Equal("Photo.jpg", BatchRenameRules.Apply(trimmed, [Rule(RenameOperation.Trim, "_")], 0).Name);
        var dotfile = CreateFile(".gitignore");
        Assert.Equal("new_.gitignore", BatchRenameRules.Apply(dotfile, [Rule(RenameOperation.Prefix, "new_")], 0).Name);
    }

    [Fact]
    public void PreviewRejectsCollisionsAndNeverChangesFiles()
    {
        var first = CreateFile("a.txt", "a");
        var second = CreateFile("b.txt", "b");
        var results = _service.Preview([first, second], [Rule(RenameOperation.Template, "same")], []);
        Assert.All(results, result => Assert.Equal(RenamePreviewStatus.Invalid, result.Status));
        Assert.Equal("a", File.ReadAllText(first.FullPath));
        Assert.Equal("b", File.ReadAllText(second.FullPath));
        Assert.False(File.Exists(Path.Combine(_root, "same.txt")));
        Assert.Throws<InvalidOperationException>(() => _service.Execute(results));
    }

    [Fact]
    public void RenameAndUndoIncludingCaseOnlyPreserveContents()
    {
        var item = CreateFile("file.txt", "data");
        var preview = _service.Preview([item], [Rule(RenameOperation.Uppercase)], []);
        var result = Assert.Single(_service.Execute(preview));
        Assert.True(result.Succeeded);
        Assert.NotNull(result.UndoToken);
        Assert.Equal("FILE.txt", Path.GetFileName(Directory.EnumerateFiles(_root).Single()));
        _files.UndoMove(result.UndoToken);
        Assert.Equal("file.txt", Path.GetFileName(Directory.EnumerateFiles(_root).Single()));
        Assert.Equal("data", File.ReadAllText(item.FullPath));
    }

    [Fact]
    public void ChangedSourceOrNewDestinationFailsSafely()
    {
        var first = CreateFile("a.txt", "a");
        var second = CreateFile("b.txt", "b");
        var preview = _service.Preview([first, second], [Rule(RenameOperation.Prefix, "new_")], []);
        var replacement = CreateFile("replacement.tmp", "replacement");
        File.Delete(first.FullPath);
        File.Move(replacement.FullPath, first.FullPath);
        File.WriteAllText(Path.Combine(_root, "new_b.txt"), "existing");
        var results = _service.Execute(preview);
        Assert.All(results, result => Assert.False(result.Succeeded));
        Assert.Equal("replacement", File.ReadAllText(first.FullPath));
        Assert.Equal("b", File.ReadAllText(second.FullPath));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(_root, "new_b.txt")));
    }

    [Fact]
    public void PartialFailureKeepsSuccessfulChangesUndoable()
    {
        var first = CreateFile("a.txt", "a");
        var second = CreateFile("b.txt", "b");
        var preview = _service.Preview([first, second], [Rule(RenameOperation.Prefix, "new_")], []);
        using (new FileStream(second.FullPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var results = _service.Execute(preview);
            Assert.True(results[0].Succeeded);
            Assert.False(results[1].Succeeded);
            Assert.NotNull(results[0].UndoToken);
            Assert.True(File.Exists(second.FullPath));
            _files.UndoMove(results[0].UndoToken!);
        }
        Assert.Equal("a", File.ReadAllText(first.FullPath));
        Assert.Equal("b", File.ReadAllText(second.FullPath));
    }

    [Fact]
    public void MissingSourcesAndStaleStackDestinationsAreBlocked()
    {
        var item = CreateFile("a.txt");
        var missing = new FileSystemEntry("offline.txt", Path.Combine(_root, "offline.txt"), false, null, null, null);
        var preview = _service.Preview([item, missing], [Rule(RenameOperation.Prefix, "new_")],
            [Path.Combine(_root, "new_a.txt")]);
        Assert.All(preview, result => Assert.Equal(RenamePreviewStatus.Invalid, result.Status));
        Assert.Throws<InvalidOperationException>(() => _service.Execute(preview));
        Assert.True(File.Exists(item.FullPath));
    }

    [Fact]
    public void BatchUndoRestoresWhatItCanWithoutOverwritingAndCanBeRetried()
    {
        var first = CreateFile("a.txt", "a");
        var second = CreateFile("b.txt", "b");
        var preview = _service.Preview([first, second], [Rule(RenameOperation.Prefix, "new_")], []);
        var renamed = _service.Execute(preview);
        Assert.All(renamed, result => Assert.True(result.Succeeded));
        var tokens = renamed.Select(result => result.UndoToken!).ToArray();
        File.WriteAllText(first.FullPath, "occupied");

        var undone = _service.Undo(tokens, tokens.Select(token => token.Destination));

        Assert.True(undone[0].Succeeded);
        Assert.False(undone[1].Succeeded);
        Assert.Equal("occupied", File.ReadAllText(first.FullPath));
        Assert.Equal("a", File.ReadAllText(tokens[0].Destination));
        Assert.Equal("b", File.ReadAllText(second.FullPath));
        File.Delete(first.FullPath);
        Assert.True(Assert.Single(_service.Undo([undone[1].Token], [undone[1].Token.Destination])).Succeeded);
        Assert.Equal("a", File.ReadAllText(first.FullPath));
    }

    [Fact]
    public void BatchUndoRejectsReplacementFiles()
    {
        var source = CreateFile("a.txt", "original");
        var replacement = CreateFile("replacement.tmp", "replacement");
        var renamed = Assert.Single(_service.Execute(_service.Preview([source], [Rule(RenameOperation.Prefix, "new_")], [])));
        File.Delete(renamed.Preview.Destination!);
        File.Move(replacement.FullPath, renamed.Preview.Destination!);
        var result = Assert.Single(_service.Undo([renamed.UndoToken!], []));
        Assert.False(result.Succeeded);
        Assert.False(File.Exists(source.FullPath));
        Assert.Equal("replacement", File.ReadAllText(renamed.Preview.Destination!));
    }

    [Fact]
    public void BatchUndoRejectsConflictingStackEntryWithoutMovingFile()
    {
        var source = CreateFile("a.txt", "original");
        var renamed = Assert.Single(_service.Execute(_service.Preview([source], [Rule(RenameOperation.Prefix, "new_")], [])));
        var token = renamed.UndoToken!;

        var result = Assert.Single(_service.Undo([token], [token.Original, token.Destination]));

        Assert.False(result.Succeeded);
        Assert.Contains("Stack", result.Error);
        Assert.False(File.Exists(source.FullPath));
        Assert.Equal("original", File.ReadAllText(token.Destination));
        Assert.True(Assert.Single(_service.Undo([token], [token.Destination])).Succeeded);
        Assert.Equal("original", File.ReadAllText(source.FullPath));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
