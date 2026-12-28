using System.Text.Json;
using GoFile.Core.Actions;

namespace GoFile.Core.Services;

public sealed record AppSettings(
    IReadOnlyList<MenuActionSetting> ContextMenu,
    bool ShowMenuIcons,
    IReadOnlyList<CustomTool> CustomTools)
{
    public static AppSettings Default => new([], true, []);
}

public sealed class SettingsStorage(string path)
{
    private const int CurrentVersion = 2;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException) { return AppSettings.Default; }
        catch (DirectoryNotFoundException) { return AppSettings.Default; }
        await using var owned = stream;
        var document = await JsonSerializer.DeserializeAsync<SettingsDocument>(owned, Options, cancellationToken)
            ?? throw new InvalidDataException("Settings file is empty.");
        if (document.Version is not (1 or CurrentVersion) || document.ContextMenu is null ||
            (document.Version == CurrentVersion && (document.ShowMenuIcons is null || document.CustomTools is null)))
            throw new InvalidDataException("Settings file has an unsupported version or missing context menu.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<MenuActionSetting>();
        foreach (var entry in document.ContextMenu)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || entry.Enabled is null ||
                entry.Group is null || !seen.Add(entry.Id))
                throw new InvalidDataException("Settings file contains an invalid or duplicate action.");
            result.Add(new(entry.Id, entry.Enabled.Value, entry.Group));
        }
        var tools = new List<CustomTool>();
        var toolIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stored in document.CustomTools ?? [])
        {
            if (stored is null || stored.Id is null || stored.Name is null || stored.Executable is null ||
                stored.Arguments is null || stored.Arguments.Any(argument => argument is null) ||
                stored.SupportsFiles is null || stored.SupportsFolders is null || stored.SupportsMultiple is null ||
                !toolIds.Add(stored.Id))
                throw new InvalidDataException("Settings file contains an invalid or duplicate custom tool.");
            var tool = new CustomTool(stored.Id, stored.Name, stored.Executable, stored.Arguments!,
                stored.SupportsFiles.Value, stored.SupportsFolders.Value, stored.SupportsMultiple.Value);
            try { tool.Validate(); }
            catch (ArgumentException ex) { throw new InvalidDataException($"Invalid custom tool '{stored.Name}': {ex.Message}", ex); }
            tools.Add(tool);
        }
        return new(result, document.ShowMenuIcons ?? true, tools);
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (settings.ContextMenu.Any(item => string.IsNullOrWhiteSpace(item.Id) || item.Group is null || !seen.Add(item.Id)))
            throw new InvalidDataException("Settings contain an invalid or duplicate action.");
        var toolIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in settings.CustomTools)
        {
            tool.Validate();
            if (!toolIds.Add(tool.Id)) throw new InvalidDataException("Settings contain duplicate custom tools.");
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new IOException("Settings file has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            var document = new SettingsDocument(CurrentVersion,
                settings.ContextMenu.Select(item => (StoredAction?)new StoredAction(item.Id, item.Enabled, item.Group)).ToList(),
                settings.ShowMenuIcons, settings.CustomTools.Select(tool => (StoredTool?)new StoredTool(
                    tool.Id, tool.Name, tool.Executable, tool.Arguments.ToList(), tool.SupportsFiles,
                    tool.SupportsFolders, tool.SupportsMultiple)).ToList());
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

    private sealed record SettingsDocument(int Version, List<StoredAction?>? ContextMenu, bool? ShowMenuIcons, List<StoredTool?>? CustomTools);
    private sealed record StoredAction(string? Id, bool? Enabled, string? Group);
    private sealed record StoredTool(string? Id, string? Name, string? Executable, List<string>? Arguments,
        bool? SupportsFiles, bool? SupportsFolders, bool? SupportsMultiple);
}
