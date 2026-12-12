using System.Collections.ObjectModel;

using GoFile.Core.Models;

namespace GoFile.Core.Services;

public sealed class FileStackService
{
    private readonly Dictionary<string, FileSystemEntry> _itemsByPath =
        new(StringComparer.OrdinalIgnoreCase);


    private readonly ObservableCollection<FileSystemEntry> _items =
        new();


    public ReadOnlyObservableCollection<FileSystemEntry> Items { get; }


    public FileStackService()
    {
        Items =
            new ReadOnlyObservableCollection<FileSystemEntry>(
                _items);
    }


    public int Count =>
        _items.Count;


    public long TotalKnownBytes =>
        _items
            .Where(item => !item.IsDirectory)
            .Sum(item => item.SizeBytes ?? 0);


    public bool Contains(
        string path)
    {
        return
            _itemsByPath.ContainsKey(path);
    }


    public bool Add(
        FileSystemEntry item)
    {
        if (_itemsByPath.ContainsKey(item.FullPath))
        {
            return false;
        }


        item.IsInStack =
            true;


        _itemsByPath.Add(
            item.FullPath,
            item);


        _items.Add(
            item);


        return true;
    }


    public bool Remove(
        string path)
    {
        if (
            !_itemsByPath.Remove(
                path,
                out var item))
        {
            return false;
        }


        item.IsInStack =
            false;


        _items.Remove(
            item);


        return true;
    }


    public void Clear()
    {
        foreach (var item in _items)
        {
            item.IsInStack =
                false;
        }


        _itemsByPath.Clear();

        _items.Clear();
    }
}