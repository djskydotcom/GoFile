using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoFile.Core.Actions;
using GoFile.Core.Services;

namespace GoFile.App;

public partial class SettingsWindow : Window
{
    private readonly IReadOnlyList<ActionDefinition> _actions;
    private readonly ObservableCollection<EditableAction> _items;
    private List<CustomTool> _tools;

    public SettingsWindow(IReadOnlyList<ActionDefinition> actions, AppSettings settings)
    {
        InitializeComponent();
        _actions = actions;
        _tools = settings.CustomTools.ToList();
        ShowIconsBox.IsChecked = settings.ShowMenuIcons;
        var labels = actions.ToDictionary(action => action.Id, action => action.Label, StringComparer.Ordinal);
        _items = new ObservableCollection<EditableAction>(ContextMenuSettings.Merge(actions, settings.ContextMenu).Select(setting =>
            new EditableAction(setting.Id, labels.TryGetValue(setting.Id, out var label) ? label : $"Unavailable: {setting.Id}",
                setting.Enabled, setting.Group)));
        ActionsList.ItemsSource = _items;
    }

    public AppSettings Settings => new(
        _items.Select(item => new MenuActionSetting(item.Id, item.Enabled, item.Group.Trim())).ToList(),
        ShowIconsBox.IsChecked == true, _tools.ToList());

    private void ManageTools_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CustomToolsWindow(_tools) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        UpdateTools(dialog.Tools);
    }

    private void UpdateTools(IReadOnlyList<CustomTool> tools)
    {
        var oldIds = _tools.Select(tool => tool.ActionId).ToHashSet(StringComparer.Ordinal);
        var newTools = tools.ToDictionary(tool => tool.ActionId, StringComparer.Ordinal);
        var previous = _items.ToList();
        _items.Clear();
        foreach (var item in previous)
        {
            if (newTools.TryGetValue(item.Id, out var tool))
                _items.Add(new(item.Id, tool.Name, item.Enabled, item.Group));
            else if (!oldIds.Contains(item.Id))
                _items.Add(item);
        }
        var existing = _items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var tool in tools)
            if (existing.Add(tool.ActionId)) _items.Add(new(tool.ActionId, tool.Name, true, "Tools"));
        _tools = tools.ToList();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void ActionsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ActionsList, source) is ListBoxItem item)
            item.IsSelected = true;
    }

    private void MoveSelected(int direction)
    {
        var index = ActionsList.SelectedIndex;
        var target = index + direction;
        if (index < 0 || target < 0 || target >= _items.Count) return;
        _items.Move(index, target);
        ActionsList.SelectedIndex = target;
        ActionsList.ScrollIntoView(ActionsList.SelectedItem);
    }

    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        var builtIns = _actions.Where(action => !action.Id.StartsWith("tool:", StringComparison.Ordinal)).ToList();
        var ids = builtIns.Select(action => action.Id).Concat(_tools.Select(tool => tool.ActionId)).ToHashSet(StringComparer.Ordinal);
        var unavailable = _items.Where(item => !ids.Contains(item.Id)).ToList();
        _items.Clear();
        foreach (var action in builtIns) _items.Add(new(action.Id, action.Label, true, ""));
        foreach (var tool in _tools) _items.Add(new(tool.ActionId, tool.Name, true, "Tools"));
        foreach (var item in unavailable) _items.Add(item);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private sealed class EditableAction(string id, string label, bool enabled, string group)
    {
        public string Id { get; } = id;
        public string Label { get; } = label;
        public string GroupLabel => $"Group for {Label}";
        public bool Enabled { get; set; } = enabled;
        public string Group { get; set; } = group;
    }
}
