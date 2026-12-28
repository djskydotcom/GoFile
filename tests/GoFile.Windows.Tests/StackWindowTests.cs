using System.Collections;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GoFile.App;
using GoFile.Core.Actions;
using GoFile.Core.Models;
using GoFile.Core.Services;
using GoFile.Windows.Services;

namespace GoFile.Windows.Tests;

public sealed class StackWindowTests
{
    [Fact]
    public async Task RestoredItemCanNavigateToItsContainingFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"gofile-window-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "example.txt");
            File.WriteAllText(file, "test");
            var secondFile = Path.Combine(root, "second.txt");
            File.WriteAllText(secondFile, "second");
            var thirdFile = Path.Combine(root, "third.txt");
            File.WriteAllText(thirdFile, "third");
            var storage = new StackStorage(Path.Combine(root, "stack.json"));
            await storage.SaveAsync(new StackSnapshot(2,
                [new StackSnapshotEntry(1, new FileSystemEntry("example.txt", file, false, 4, null, null))]));

            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                    var app = new GoFile.App.App();
                    app.InitializeComponent();
                    var window = new MainWindow();
                    var type = typeof(MainWindow);
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                    type.GetField("_stackStorage", flags)!.SetValue(window, storage);
                    var settingsStorage = new SettingsStorage(Path.Combine(root, "settings.json"));
                    type.GetField("_settingsStorage", flags)!.SetValue(window, settingsStorage);
                    RunOnDispatcher((Task)type.GetMethod("RestoreSettingsAsync", flags)!.Invoke(window, null)!);
                    RunOnDispatcher((Task)type.GetMethod("NavigateAsync", flags)!.Invoke(window, [root, false])!);
                    var visible = (Dictionary<string, FileSystemEntry>)type.GetField("_visibleItemsByPath", flags)!.GetValue(window)!;
                    Assert.False(visible[file].IsInStack);
                    RunOnDispatcher((Task)type.GetMethod("RestoreStackAsync", flags)!.Invoke(window, null)!);
                    Assert.True(visible[file].IsInStack);
                    type.GetField("_stackReady", flags)!.SetValue(window, true);

                    var stackItems = (IList)type.GetField("_stackViewItems", flags)!.GetValue(window)!;
                    Assert.Single(stackItems);
                    var filter = (TextBox)type.GetField("FilterBox", flags)!.GetValue(window)!;
                    filter.Text = "not-a-match";
                    RunOnDispatcher((Task)type.GetMethod("NavigateToStackEntryAsync", flags)!
                        .Invoke(window, [stackItems[0]])!);

                    var fileList = (ListView)type.GetField("FileList", flags)!.GetValue(window)!;
                    Assert.Equal(file, Assert.IsType<FileSystemEntry>(fileList.SelectedItem).FullPath);
                    Assert.Empty(filter.Text);
                    var stackList = (ListView)type.GetField("StackList", flags)!.GetValue(window)!;
                    var stackButton = (Button)type.GetField("StackButton", flags)!.GetValue(window)!;
                    var settingsButton = (Button)type.GetField("SettingsButton", flags)!.GetValue(window)!;
                    Assert.Equal("\uE713", settingsButton.Content);
                    Assert.Equal("Settings", System.Windows.Automation.AutomationProperties.GetName(settingsButton));
                    Assert.True(stackList.AllowDrop);
                    Assert.True(stackButton.AllowDrop);
                    var entries = fileList.Items.OfType<FileSystemEntry>().ToDictionary(item => item.FullPath);
                    fileList.SelectedItems.Clear();
                    fileList.SelectedItems.Add(entries[file]);
                    fileList.SelectedItems.Add(entries[secondFile]);
                    var registry = (ActionRegistry)type.GetField("_actions", flags)!.GetValue(window)!;
                    ActionContext? received = null;
                    registry.Register(new("test-custom", "Test custom", null, ActionSource.Browser | ActionSource.Stack,
                        1, null, context => { received = context; return Task.CompletedTask; }));
                    void RightClick(ListView list, object? item)
                    {
                        list.ContextMenu.IsOpen = false;
                        var row = new ListViewItem { DataContext = item };
                        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right)
                        {
                            RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent,
                            Source = row
                        };
                        type.GetMethod("List_PreviewMouseRightButtonDown", flags)!.Invoke(window, [list, args]);
                        Assert.True(args.Handled);
                    }
                    void ExecuteCustom(ListView list)
                    {
                        var item = list.ContextMenu.Items.OfType<MenuItem>().Single(menu => (string)menu.Header == "Test custom");
                        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    }
                    RightClick(fileList, entries[secondFile]);
                    Assert.False(fileList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Rename").IsEnabled);
                    var copyItem = fileList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Copy");
                    Assert.NotNull(copyItem.Icon);
                    copyItem.ApplyTemplate();
                    Assert.Equal(new GridLength(18), ((ColumnDefinition)copyItem.Template.FindName("IconColumn", copyItem)).Width);
                    Assert.Same(copyItem.Icon, FindChild<ContentPresenter>(copyItem).Content);
                    ExecuteCustom(fileList);
                    Assert.Equal(new[] { file, secondFile }.Order(), received!.TargetItems.Select(item => item.FullPath).Order());
                    RightClick(fileList, entries[thirdFile]);
                    ExecuteCustom(fileList);
                    Assert.Equal(thirdFile, Assert.Single(received!.TargetItems).FullPath);
                    fileList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Add to Stack")
                        .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.Contains(stackItems.Cast<object>(), entry =>
                        (string)entry.GetType().GetProperty("FullPath")!.GetValue(entry)! == thirdFile);
                    Assert.Equal(new[] { file, secondFile }.Order(), fileList.SelectedItems.OfType<FileSystemEntry>().Select(item => item.FullPath).Order());
                    fileList.ContextMenu.IsOpen = false;
                    var keyboardContext = (ActionContext)type.GetMethod("CreateActionContext", flags)!.Invoke(window, [fileList, null, false])!;
                    type.GetMethod("ShowActionMenu", flags)!.Invoke(window, [fileList, keyboardContext, true]);
                    ExecuteCustom(fileList);
                    Assert.Equal(new[] { file, secondFile }.Order(), received!.TargetItems.Select(item => item.FullPath).Order());
                    RightClick(fileList, null);
                    Assert.DoesNotContain(fileList.ContextMenu.Items.OfType<MenuItem>(), item => (string)item.Header == "Copy");
                    Assert.Contains(fileList.ContextMenu.Items.OfType<MenuItem>(), item => (string)item.Header == "Open PowerShell here");
                    Assert.Contains(fileList.ContextMenu.Items.OfType<MenuItem>(), item => (string)item.Header == "New folder...");
                    var customTool = new CustomTool(Guid.NewGuid().ToString("N"), "Test tool",
                        @"C:\Tools\app.exe", ["{path}"], true, false, false);
                    var settings = new AppSettings(
                    [
                        new("terminal", true, "Tools"), new("new-folder", true, "Create"),
                        new("paste", false, "Create"), new("stack-add", false, "")
                    ], false, [customTool]);
                    RunOnDispatcher((Task)type.GetMethod("SaveSettingsAsync", flags)!.Invoke(window, [settings])!);
                    type.GetField("_settings", flags)!.SetValue(window, AppSettings.Default);
                    RunOnDispatcher((Task)type.GetMethod("RestoreSettingsAsync", flags)!.Invoke(window, null)!);
                    RightClick(fileList, null);
                    var menuItems = fileList.ContextMenu.Items.Cast<object>().ToList();
                    Assert.Equal("Open PowerShell here", ((MenuItem)menuItems[0]).Header);
                    Assert.IsType<Separator>(menuItems[1]);
                    Assert.Equal("New folder...", ((MenuItem)menuItems[2]).Header);
                    Assert.DoesNotContain(menuItems.OfType<MenuItem>(), item => (string)item.Header == "Paste here");
                    Assert.All(menuItems.OfType<MenuItem>(), item => Assert.Null(item.Icon));
                    var iconless = menuItems.OfType<MenuItem>().First();
                    iconless.ApplyTemplate();
                    Assert.Equal(new GridLength(0), ((ColumnDefinition)iconless.Template.FindName("IconColumn", iconless)).Width);
                    RightClick(fileList, entries[secondFile]);
                    Assert.False(fileList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Test tool").IsEnabled);
                    RightClick(fileList, entries[thirdFile]);
                    Assert.True(fileList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Test tool").IsEnabled);
                    var settingsWindow = new SettingsWindow(registry.Actions, settings);
                    var list = (ListBox)typeof(SettingsWindow).GetField("ActionsList", flags)!.GetValue(settingsWindow)!;
                    list.Measure(new Size(450, 450));
                    list.Arrange(new Rect(0, 0, 450, 450));
                    list.UpdateLayout();
                    var firstRow = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                    var check = FindChild<CheckBox>(firstRow);
                    var group = FindChild<TextBox>(firstRow);
                    Assert.True(check.IsChecked);
                    Assert.Equal("Tools", group.Text);
                    check.IsChecked = false;
                    group.Text = "Changed";
                    Assert.False(settingsWindow.Settings.ContextMenu[0].Enabled);
                    Assert.Equal("Changed", settingsWindow.Settings.ContextMenu[0].Group);
                    list.SelectedIndex = 0;
                    typeof(SettingsWindow).GetMethod("MoveSelected", flags)!.Invoke(settingsWindow, [1]);
                    Assert.Equal("new-folder", settingsWindow.Settings.ContextMenu[0].Id);
                    Assert.Equal("terminal", settingsWindow.Settings.ContextMenu[1].Id);
                    Assert.False(settingsWindow.Settings.ShowMenuIcons);
                    var revisedTool = customTool with { Name = "Updated tool" };
                    typeof(SettingsWindow).GetMethod("UpdateTools", flags)!.Invoke(settingsWindow, [new[] { revisedTool }]);
                    Assert.Equal("Updated tool", Assert.Single(settingsWindow.Settings.CustomTools).Name);
                    Assert.Contains(settingsWindow.Settings.ContextMenu, item => item.Id == customTool.ActionId);
                    typeof(SettingsWindow).GetMethod("UpdateTools", flags)!.Invoke(settingsWindow, [Array.Empty<CustomTool>()]);
                    Assert.DoesNotContain(settingsWindow.Settings.ContextMenu, item => item.Id == customTool.ActionId);
                    var toolsWindow = new CustomToolsWindow([]);
                    typeof(CustomToolsWindow).GetMethod("AddNotepad_Click", flags)!.Invoke(toolsWindow, [null, new RoutedEventArgs()]);
                    typeof(CustomToolsWindow).GetMethod("AddExplorer_Click", flags)!.Invoke(toolsWindow, [null, new RoutedEventArgs()]);
                    Assert.Equal(2, toolsWindow.Tools.Count);
                    Assert.All(toolsWindow.Tools, tool => tool.Validate());
                    Assert.True(toolsWindow.Tools[0].SupportsFiles);
                    Assert.True(toolsWindow.Tools[1].SupportsFolders);
                    toolsWindow.Close();
                    settingsWindow.Close();
                    stackList.SelectedItem = stackItems[0];
                    RightClick(stackList, stackItems[0]);
                    ExecuteCustom(stackList);
                    Assert.Equal(ActionSource.Stack, received!.Source);
                    Assert.Equal(file, Assert.Single(received.TargetItems).FullPath);
                    Assert.True(stackList.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == "Test tool").IsEnabled);
                    stackList.ContextMenu.IsOpen = false;
                    fileList.ContextMenu.IsOpen = false;
                    var dropped = ((FileSystemEntry? Item, string? Error))type.GetMethod("ReadDroppedStackItem",
                        BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [file])!;
                    Assert.Equal(file, dropped.Item?.FullPath);
                    Assert.Null(dropped.Error);
                    var missing = ((FileSystemEntry? Item, string? Error))type.GetMethod("ReadDroppedStackItem",
                        BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [Path.Combine(root, "missing.txt")])!;
                    Assert.Null(missing.Item);
                    Assert.NotNull(missing.Error);
                    fileList.SelectedItem = fileList.Items.OfType<FileSystemEntry>()
                        .Single(item => item.FullPath == secondFile);
                    RunOnDispatcher((Task)type.GetMethod("ExecuteSelectionActionAsync", flags)!.Invoke(window, ["stack-add", fileList])!);
                    stackList.SelectedItems.Clear();
                    var allTargets = (IReadOnlyList<FileSystemEntry>)type.GetMethod("StackRenameTargets", flags)!.Invoke(window, null)!;
                    Assert.Equal(new[] { file, thirdFile, secondFile }, allTargets.Select(item => item.FullPath));
                    stackList.SelectedItem = stackItems[1];
                    var selectedTargets = (IReadOnlyList<FileSystemEntry>)type.GetMethod("StackRenameTargets", flags)!.Invoke(window, null)!;
                    Assert.Equal(thirdFile, Assert.Single(selectedTargets).FullPath);
                    var batchService = (BatchRenameService)type.GetField("_batchRenames", flags)!.GetValue(window)!;
                    var renameWindow = new BatchRenameWindow(selectedTargets, allTargets.Select(item => item.FullPath).ToArray(),
                        batchService, "Selected Stack entries");
                    var valueBox = (TextBox)typeof(BatchRenameWindow).GetField("ValueBox", flags)!.GetValue(renameWindow)!;
                    valueBox.ApplyTemplate();
                    Assert.Equal(app.FindResource("PathBackground"), valueBox.Background);
                    Assert.Equal(app.FindResource("TextPrimary"), valueBox.Foreground);
                    var themedOperationBox = (ComboBox)typeof(BatchRenameWindow).GetField("OperationBox", flags)!.GetValue(renameWindow)!;
                    themedOperationBox.ApplyTemplate();
                    Assert.Equal(app.FindResource("Surface"), themedOperationBox.Background);
                    Assert.NotNull(themedOperationBox.Template.FindName("PART_Popup", themedOperationBox));
                    valueBox.Text = "renamed_";
                    RunOnDispatcher(Task.Delay(1000));
                    var previewList = (ListView)typeof(BatchRenameWindow).GetField("PreviewList", flags)!.GetValue(renameWindow)!;
                    var livePreview = Assert.Single(previewList.Items.Cast<BatchRenamePreview>());
                    Assert.Equal(Path.Combine(root, "renamed_third.txt"), livePreview.Destination);
                    Assert.Equal(RenamePreviewStatus.Ready, livePreview.Status);
                    Assert.True(File.Exists(thirdFile));
                    new System.Windows.Interop.WindowInteropHelper(renameWindow).EnsureHandle();
                    var confirmation = (Window)typeof(BatchRenameWindow).GetMethod("CreateConfirmation", flags)!
                        .Invoke(renameWindow, [new[] { livePreview }])!;
                    var confirmPanel = Assert.IsType<DockPanel>(confirmation.Content);
                    var confirmPaths = confirmPanel.Children.OfType<TextBox>().Single();
                    confirmPaths.ApplyTemplate();
                    Assert.Equal(app.FindResource("WindowBackground"), confirmation.Background);
                    Assert.Equal(app.FindResource("TextPrimary"), confirmation.Foreground);
                    Assert.Equal(app.FindResource("PathBackground"), confirmPaths.Background);
                    var confirmButton = confirmPanel.Children.OfType<StackPanel>().Single().Children.OfType<Button>().First();
                    confirmButton.ApplyTemplate();
                    Assert.Equal(app.FindResource("Surface"), confirmButton.Background);
                    confirmation.Close();
                    valueBox.Text = "again_";
                    RunOnDispatcher(Task.Delay(1000));
                    Assert.EndsWith("again_third.txt", Assert.Single(previewList.Items.Cast<BatchRenamePreview>()).Destination);
                    typeof(BatchRenameWindow).GetMethod("Add_Click", flags)!.Invoke(renameWindow, [null, new RoutedEventArgs()]);
                    var operationBox = (ComboBox)typeof(BatchRenameWindow).GetField("OperationBox", flags)!.GetValue(renameWindow)!;
                    operationBox.SelectedValue = RenameOperation.Number;
                    var separatorBox = (TextBox)typeof(BatchRenameWindow).GetField("ReplacementBox", flags)!.GetValue(renameWindow)!;
                    separatorBox.Text = "_";
                    RunOnDispatcher(Task.Delay(1000));
                    Assert.EndsWith("again_third_001.txt", Assert.Single(previewList.Items.Cast<BatchRenamePreview>()).Destination);
                    renameWindow.Close();
                    var batchPreview = batchService.Preview(selectedTargets,
                        [new RenameRule(RenameOperation.Prefix, "renamed_", "", 1, 1, 3)], allTargets.Select(item => item.FullPath));
                    var batchResult = Assert.Single(batchService.Execute(batchPreview));
                    Assert.True(batchResult.Succeeded);
                    Assert.True((bool)type.GetMethod("ReplaceStackPath", flags)!.Invoke(window, [thirdFile, batchResult.Preview.Destination!])!);
                    var renamedTargets = (IReadOnlyList<FileSystemEntry>)type.GetMethod("StackRenameTargets", flags)!.Invoke(window, null)!;
                    Assert.Contains(renamedTargets, item => item.FullPath == batchResult.Preview.Destination);
                    type.GetMethod("QueueStackSave", flags)!.Invoke(window, null);
                    RunOnDispatcher((Task)type.GetField("_stackSaveTask", flags)!.GetValue(window)!);
                    var renamedLoad = storage.LoadAsync();
                    RunOnDispatcher(renamedLoad);
                    Assert.Contains(renamedLoad.Result.Entries, entry =>
                        entry.Item.FullPath == batchResult.Preview.Destination && entry.Sequence == 2);
                    new FileOperationService().UndoMove(batchResult.UndoToken!);
                    Assert.True((bool)type.GetMethod("ReplaceStackPath", flags)!.Invoke(window, [batchResult.Preview.Destination!, thirdFile])!);
                    type.GetMethod("QueueStackSave", flags)!.Invoke(window, null);
                    RunOnDispatcher((Task)type.GetField("_stackSaveTask", flags)!.GetValue(window)!);
                    window.Close();
                    app.Shutdown();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF test timed out.");
            Assert.Null(failure);
            var saved = await storage.LoadAsync();
            Assert.Equal(4, saved.NextSequence);
            Assert.Contains(saved.Entries, entry => entry.Item.FullPath == thirdFile && entry.Sequence == 2);
            Assert.Contains(saved.Entries, entry => entry.Item.FullPath == secondFile && entry.Sequence == 3);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void RunOnDispatcher(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static T FindChild<T>(DependencyObject parent) where T : DependencyObject =>
        FindChildOrNull<T>(parent) ?? throw new InvalidOperationException($"Could not find {typeof(T).Name}.");

    private static T? FindChildOrNull<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            var nested = FindChildOrNull<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}
