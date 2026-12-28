using System.Windows;
using GoFile.Core.Actions;
using Microsoft.Win32;

namespace GoFile.App;

public partial class CustomToolEditor : Window
{
    private readonly string _id;
    public CustomTool? Tool { get; private set; }

    public CustomToolEditor(CustomTool? tool)
    {
        InitializeComponent();
        _id = tool?.Id ?? Guid.NewGuid().ToString("N");
        NameBox.Text = tool?.Name ?? "";
        ExecutableBox.Text = tool?.Executable ?? "";
        ArgumentsBox.Text = tool is null ? "{path}" : string.Join(Environment.NewLine, tool.Arguments);
        FilesBox.IsChecked = tool?.SupportsFiles ?? true;
        FoldersBox.IsChecked = tool?.SupportsFolders ?? false;
        MultipleBox.IsChecked = tool?.SupportsMultiple ?? false;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) ExecutableBox.Text = picker.FileName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var arguments = ArgumentsBox.Text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        var tool = new CustomTool(_id, NameBox.Text.Trim(), ExecutableBox.Text.Trim(), arguments,
            FilesBox.IsChecked == true, FoldersBox.IsChecked == true, MultipleBox.IsChecked == true);
        try { tool.Validate(); }
        catch (ArgumentException ex)
        {
            MessageBox.Show(this, ex.Message, "Custom tool", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        Tool = tool;
        DialogResult = true;
    }
}
