using System.ComponentModel;

namespace GoFile.Core.Models;

public sealed record FileSystemEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    long? SizeBytes,
    DateTime? Modified,
    DateTime? Created) : INotifyPropertyChanged
{
    private bool _isInStack;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Type =>
        IsDirectory
            ? "DIR"
            : Path.GetExtension(Name)
                .TrimStart('.')
                .ToUpperInvariant() is { Length: > 0 } extension
                    ? extension
                    : "FILE";


    public string KindGlyph =>
        IsDirectory
            ? "▸"
            : "·";


    public string DisplaySize =>
        IsDirectory || SizeBytes is null
            ? string.Empty
            : FormatBytes(SizeBytes.Value);


    public bool IsInStack
    {
        get => _isInStack;
        set
        {
            if (_isInStack == value) return;
            _isInStack = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInStack)));
        }
    }


    public static string FormatBytes(
        long bytes)
    {
        string[] units =
        [
            "B",
            "KB",
            "MB",
            "GB",
            "TB",
            "PB"
        ];


        double value =
            bytes;


        var unit =
            0;


        while (
            value >= 1024 &&
            unit < units.Length - 1)
        {
            value /= 1024;

            unit++;
        }


        return unit == 0
            ? $"{bytes:N0} {units[unit]}"
            : $"{value:0.#} {units[unit]}";
    }
}