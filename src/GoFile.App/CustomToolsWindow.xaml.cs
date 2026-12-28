using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Windows;
using GoFile.Core.Actions;
using GoFile.Core.Services;
using Microsoft.Win32;

namespace GoFile.App;

public partial class CustomToolsWindow : Window
{
    private readonly ObservableCollection<CustomTool> _tools;

    public CustomToolsWindow(IReadOnlyList<CustomTool> tools)
    {
        InitializeComponent();
        _tools = new ObservableCollection<CustomTool>(tools);
        ToolsList.ItemsSource = _tools;
    }

    public IReadOnlyList<CustomTool> Tools => _tools.ToList();

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CustomToolEditor(null) { Owner = this };
        if (editor.ShowDialog() == true && editor.Tool is { } tool) _tools.Add(tool);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        var index = ToolsList.SelectedIndex;
        if (index < 0) return;
        var editor = new CustomToolEditor(_tools[index]) { Owner = this };
        if (editor.ShowDialog() == true && editor.Tool is { } tool) _tools[index] = tool;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (ToolsList.SelectedIndex >= 0) _tools.RemoveAt(ToolsList.SelectedIndex);
    }

    private void AddNotepad_Click(object sender, RoutedEventArgs e) =>
        _tools.Add(new(Guid.NewGuid().ToString("N"), "Open in Notepad",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe"),
            ["{path}"], true, false, false));

    private void AddExplorer_Click(object sender, RoutedEventArgs e) =>
        _tools.Add(new(Guid.NewGuid().ToString("N"), "Open folder in Explorer",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            ["{path}"], false, true, false));

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "GoFile tools (*.json)|*.json", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        IsEnabled = false;
        try
        {
            var imported = (await Task.Run(() => new SettingsStorage(picker.FileName).LoadAsync())).CustomTools;
            if (imported.Count == 0) throw new InvalidDataException("This file contains no custom tools.");
            var ids = _tools.Select(tool => tool.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (imported.Any(tool => ids.Contains(tool.Id)))
                throw new InvalidDataException("A tool in this file is already present. No tools were imported.");
            foreach (var tool in imported) _tools.Add(tool);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException)
        {
            MessageBox.Show(this, $"Could not import tools: {ex.Message}", "Custom tools", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_tools.Count == 0)
        {
            MessageBox.Show(this, "There are no custom tools to export.", "Custom tools", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var picker = new SaveFileDialog
        {
            Filter = "GoFile tools (*.json)|*.json", FileName = "gofile-tools.json", OverwritePrompt = true
        };
        if (picker.ShowDialog(this) != true) return;
        IsEnabled = false;
        try
        {
            var snapshot = new AppSettings([], true, _tools.ToList());
            await Task.Run(() => new SettingsStorage(picker.FileName).SaveAsync(snapshot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException)
        {
            MessageBox.Show(this, $"Could not export tools: {ex.Message}", "Custom tools", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsEnabled = true; }
    }

    private void Done_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
