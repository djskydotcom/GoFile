using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using Microsoft.VisualBasic;
using VBFileSystem = Microsoft.VisualBasic.FileIO.FileSystem;
using UIOption = Microsoft.VisualBasic.FileIO.UIOption;
using RecycleOption = Microsoft.VisualBasic.FileIO.RecycleOption;

using GoFile.Core.Models;
using GoFile.Core.Actions;
using GoFile.Core.Services;
using GoFile.Windows.Services;

namespace GoFile.App;

public partial class MainWindow : Window
{
    private const int DirectoryBatchSize = 64;
    private const string PrototypeNumber = "0005";
    private const int RevisionNumber = 35;
    private const string StartLocation = "gofile://start";

    private readonly WindowsDirectoryEnumerator _enumerator = new();
    private readonly FileOperationService _fileOperations = new();
    private readonly BatchRenameService _batchRenames;
    private readonly FileStackService _stack = new();
    private readonly ActionRegistry _actions = new();
    private readonly StackStorage _stackStorage = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoFile", "stack.json"));
    private readonly SettingsStorage _settingsStorage = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GoFile", "settings.json"));
    private AppSettings _settings = AppSettings.Default;
    private readonly List<string> _registeredToolIds = [];
    private readonly ObservableCollection<FileSystemEntry> _items = new();
    private readonly ObservableCollection<DriveEntry> _drives = new();
    private readonly ICollectionView _fileView;
    private readonly ICollectionView _driveView;
    private readonly ObservableCollection<StackViewEntry> _stackViewItems = new();
    private readonly ICollectionView _stackView;
    private readonly Dictionary<string, StackViewEntry> _stackViewByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FileSystemEntry> _visibleItemsByPath = new(StringComparer.OrdinalIgnoreCase);
    private long _nextStackSequence = 1;
    private string _stackSortProperty = nameof(StackViewEntry.Sequence);
    private ListSortDirection _stackSortDirection = ListSortDirection.Ascending;
    private readonly ObservableCollection<BreadcrumbSegment> _breadcrumbSegments = new();
    private readonly Stack<string> _backHistory = new();
    private readonly Stack<string> _forwardHistory = new();

    private CancellationTokenSource? _navigationCts;
    private CancellationTokenSource? _breadcrumbMenuCts;
    private string? _currentPath;
    private long _navigationGeneration;
    private Task _stackSaveTask = Task.CompletedTask;
    private Task _settingsSaveTask = Task.CompletedTask;
    private bool _settingsLoading = true;
    private bool _stackPersistenceEnabled = true;
    private bool _stackReady;
    private bool _isClosed;
    private bool _closeAfterStackSave;
    private bool _waitingForStackSave;
    private MoveUndoToken? _lastUndoMove;
    private IReadOnlyList<MoveUndoToken>? _lastBatchUndo;
    private bool _undoInProgress;
    private bool _batchRenameInProgress;
    private long _fileOperationGeneration;
    private Point _dragStart;
    private bool _dragStartedOnFile;
    private string _sortProperty = nameof(FileSystemEntry.Name);
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    public MainWindow()
    {
        InitializeComponent();
        _batchRenames = new BatchRenameService(_fileOperations);
        Title = $"GoFile // PROTOTYPE {PrototypeNumber} // rev.{RevisionNumber}";

        _fileView =
    CollectionViewSource.GetDefaultView(
        _items);


// Apply the current-folder filename filter before sorting.

_fileView.Filter =
    FilterFileItem;


ApplyFileSort();


FileList.ItemsSource =
    _fileView;

_driveView = CollectionViewSource.GetDefaultView(_drives);
_driveView.Filter = FilterDriveItem;
StartList.ItemsSource = _driveView;


// Attach this after _fileView exists. Attaching TextChanged in
// XAML could fire while InitializeComponent is still running.

FilterBox.TextChanged +=
    FilterBox_TextChanged;
        BreadcrumbItems.ItemsSource = _breadcrumbSegments;
        _stackView = CollectionViewSource.GetDefaultView(_stackViewItems);
        StackList.ItemsSource = _stackView;
        ApplyStackSort();
        StackButton.IsEnabled = false;
        SettingsButton.IsEnabled = false;
        StackList.IsEnabled = false;
        StackList.MouseDoubleClick += StackList_MouseDoubleClick;
        StackList.ToolTip = "Double-click or press Enter to go to the selected item";
        StackList.AllowDrop = true;
        StackList.DragOver += Stack_DragOver;
        StackList.Drop += Stack_Drop;
        StackButton.AllowDrop = true;
        StackButton.DragOver += Stack_DragOver;
        StackButton.Drop += Stack_Drop;
        FileList.PreviewMouseLeftButtonDown += FileList_PreviewMouseLeftButtonDown;
        FileList.PreviewMouseMove += FileList_PreviewMouseMove;
        RegisterActions();
        FileList.PreviewMouseRightButtonDown += List_PreviewMouseRightButtonDown;
        StackList.PreviewMouseRightButtonDown += List_PreviewMouseRightButtonDown;
        StackList.ContextMenu = new ContextMenu
        {
            Background = FileList.ContextMenu.Background,
            Foreground = FileList.ContextMenu.Foreground,
            BorderBrush = FileList.ContextMenu.BorderBrush,
            BorderThickness = FileList.ContextMenu.BorderThickness,
            Padding = FileList.ContextMenu.Padding,
            Template = FileList.ContextMenu.Template
        };
        StackList.ContextMenu.Resources.MergedDictionaries.Add(FileList.ContextMenu.Resources);
        StackList.ContextMenuOpening += (_, e) => e.Handled = true;
        FileList.ContextMenuOpening += (_, e) => e.Handled = true;

        UpdateStackStatus();
        UpdateSortHeaders();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        WindowThemeService.ApplyGoFileTheme(new WindowInteropHelper(this).Handle);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var navigation = NavigateAsync(PathBox.Text, addToHistory: false);
        await RestoreSettingsAsync();
        if (_isClosed) return;
        await RestoreStackAsync();
        if (_isClosed) return;
        _stackReady = true;
        StackButton.IsEnabled = true;
        StackList.IsEnabled = true;
        await navigation;
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_undoInProgress || _batchRenameInProgress)
        {
            e.Cancel = true;
            StatusText.Text = "Wait for the rename or undo to finish before closing.";
            return;
        }
        if (_closeAfterStackSave || (_stackSaveTask.IsCompleted && _settingsSaveTask.IsCompleted)) return;
        e.Cancel = true;
        if (_waitingForStackSave) return;
        _waitingForStackSave = true;
        Task pendingStack;
        Task pendingSettings;
        do
        {
            pendingStack = _stackSaveTask;
            pendingSettings = _settingsSaveTask;
            await Task.WhenAll(pendingStack, pendingSettings);
        } while (!ReferenceEquals(pendingStack, _stackSaveTask) || !ReferenceEquals(pendingSettings, _settingsSaveTask));
        _closeAfterStackSave = true;
        Close();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _navigationCts?.Cancel();
        _navigationCts?.Dispose();
        _breadcrumbMenuCts?.Cancel();
        _breadcrumbMenuCts?.Dispose();
    }

    private async Task RestoreSettingsAsync()
    {
        try
        {
            ApplySettings(await Task.Run(() => _settingsStorage.LoadAsync()));
            if (!_isClosed) SettingsButton.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            if (!_isClosed)
                MessageBox.Show(this, $"Could not load settings. The saved file was not changed; settings are disabled for this session.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                    "GoFile", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _settingsLoading = false;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(_actions.Actions, _settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        SettingsButton.IsEnabled = false;
        _settingsSaveTask = SaveSettingsAsync(dialog.Settings);
    }

    private async Task SaveSettingsAsync(AppSettings settings)
    {
        try
        {
            await Task.Run(() => _settingsStorage.SaveAsync(settings));
            ApplySettings(settings);
            if (!_isClosed) StatusText.Text = "Settings saved";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException or ArgumentException)
        {
            if (!_isClosed)
                MessageBox.Show(this, $"Could not save settings. The previous menu settings remain in use.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                    "GoFile", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (!_isClosed) SettingsButton.IsEnabled = true;
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        foreach (var id in _registeredToolIds) _actions.Unregister(id);
        _registeredToolIds.Clear();
        foreach (var tool in settings.CustomTools)
        {
            _actions.Register(new(tool.ActionId, tool.Name, null, ActionSource.Browser | ActionSource.Stack,
                1, tool.SupportsMultiple ? null : 1, context => RunCustomToolAsync(tool, context), tool.CanRun));
            _registeredToolIds.Add(tool.ActionId);
        }
        _settings = settings;
    }

    private async Task RestoreStackAsync()
    {
        try
        {
            var snapshot = await Task.Run(() => _stackStorage.LoadAsync());
            foreach (var entry in snapshot.Entries)
            {
                _stack.Add(entry.Item);
                var viewEntry = new StackViewEntry(entry.Sequence, entry.Item);
                _stackViewByPath.Add(entry.Item.FullPath, viewEntry);
                _stackViewItems.Add(viewEntry);
                SetVisibleStackMarker(entry.Item.FullPath, true);
            }
            _nextStackSequence = snapshot.NextSequence;
            UpdateStackStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            _stackPersistenceEnabled = false;
            if (!_isClosed)
                MessageBox.Show(this, $"Could not restore the saved Stack. The saved file was not changed; Stack saving is disabled for this session.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                    "GoFile", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void QueueStackSave()
    {
        if (!_stackPersistenceEnabled) return;
        var snapshot = new StackSnapshot(_nextStackSequence,
            _stackViewItems.Select(entry => new StackSnapshotEntry(entry.Sequence, entry.Item)).ToList());
        _stackSaveTask = SaveStackAfterAsync(_stackSaveTask, snapshot);
    }

    private async Task SaveStackAfterAsync(Task previous, StackSnapshot snapshot)
    {
        await previous;
        try
        {
            await Task.Run(() => _stackStorage.SaveAsync(snapshot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            StatusText.Text = $"Could not save Stack: {ex.Message}";
            MessageBox.Show(this, $"Could not save the Stack. Changes may be lost when GoFile closes.{Environment.NewLine}{Environment.NewLine}{ex.Message}",
                "GoFile", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task NavigateAsync(string path, bool addToHistory = true)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        if (IsStartPath(path))
        {
            await NavigateStartAsync(addToHistory);
            return;
        }

        path = NormalizeEnteredPath(path);
        if (string.IsNullOrWhiteSpace(path)) return;

        var generation = Interlocked.Increment(ref _navigationGeneration);
        var previousCts = _navigationCts;
        _navigationCts = new CancellationTokenSource();
        previousCts?.Cancel();
        previousCts?.Dispose();
        var token = _navigationCts.Token;

        if (addToHistory && !string.IsNullOrWhiteSpace(_currentPath) && !PathsEqual(_currentPath, path))
        {
            _backHistory.Push(_currentPath);
            _forwardHistory.Clear();
        }

        _currentPath = path;
        PathBox.Text = path;
        ExitPathEditMode();
        BuildBreadcrumbs(path);
        StartList.Visibility = Visibility.Collapsed;
        FileList.Visibility = Visibility.Visible;
        _items.Clear();
        _visibleItemsByPath.Clear();
        UpdateNavigationButtons();
        UpdateSelectionStatus();
        StatusText.Text = $"Loading {path}";

        try
        {
            await foreach (var batch in _enumerator.EnumerateBatchesAsync(path, DirectoryBatchSize, token))
            {
                if (!IsCurrentGeneration(generation)) return;
                token.ThrowIfCancellationRequested();

                // Important: never mutate ObservableCollection while the view is
                // inside DeferRefresh. That caused progressive loading to stop.
                foreach (var item in batch)
                {
                    item.IsInStack = _stack.Contains(item.FullPath);
                    _visibleItemsByPath[item.FullPath] = item;
                    _items.Add(item);
                }

                StatusText.Text = $"Loading {path} · {_items.Count:N0} items";
                await Dispatcher.Yield(DispatcherPriority.Background);
            }

            if (IsCurrentGeneration(generation))
                StatusText.Text = $"{_items.Count:N0} items";
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = "Cancelled";
        }
        catch (UnauthorizedAccessException)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = $"Access denied: {path}";
        }
        catch (DirectoryNotFoundException)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = $"Folder not found: {path}";
        }
        catch (IOException ex)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = ex.Message;
        }
    }

    private async Task NavigateStartAsync(bool addToHistory)
    {
        var generation = Interlocked.Increment(ref _navigationGeneration);
        var previousCts = _navigationCts;
        _navigationCts = new CancellationTokenSource();
        previousCts?.Cancel();
        previousCts?.Dispose();
        var token = _navigationCts.Token;

        if (addToHistory && !string.IsNullOrWhiteSpace(_currentPath) && !IsStartPath(_currentPath))
        {
            _backHistory.Push(_currentPath);
            _forwardHistory.Clear();
        }

        _currentPath = StartLocation;
        if (!string.IsNullOrEmpty(FilterBox.Text)) FilterBox.Clear();
        PathBox.Text = "Start";
        ExitPathEditMode();
        _breadcrumbSegments.Clear();
        _breadcrumbSegments.Add(new BreadcrumbSegment("Start", StartLocation, true));
        FileList.Visibility = Visibility.Collapsed;
        StartList.Visibility = Visibility.Visible;
        _visibleItemsByPath.Clear();
        _drives.Clear();
        UpdateNavigationButtons();
        UpdateSelectionStatus();
        StatusText.Text = "Loading Start";

        try
        {
            var drives = await Task.Run(() => ReadDrives(token), token);
            if (!IsCurrentGeneration(generation)) return;
            foreach (var drive in drives) _drives.Add(drive);
            _driveView.Refresh();
            UpdateItemStatus(false);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = "Cancelled";
        }
        catch (Exception ex)
        {
            if (IsCurrentGeneration(generation)) StatusText.Text = ex.Message;
        }
    }

    private static IReadOnlyList<DriveEntry> ReadDrives(CancellationToken token)
    {
        var entries = new List<DriveEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                entries.Add(new DriveEntry(drive.Name, drive.DriveType.ToString(), drive.IsReady ? drive.TotalSize : null, drive.IsReady ? drive.AvailableFreeSpace : null));
            }
            catch
            {
                entries.Add(new DriveEntry(drive.Name, drive.DriveType.ToString(), null, null));
            }
        }
        entries.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
        return entries;
    }

    private static bool IsStartPath(string? path) =>
        string.Equals(path?.Trim(), StartLocation, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(path?.Trim(), "Start", StringComparison.OrdinalIgnoreCase);

    private bool FilterDriveItem(object item)
    {
        if (item is not DriveEntry entry) return false;
        var filter = FilterBox.Text?.Trim();
        return string.IsNullOrWhiteSpace(filter) ||
               entry.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
               entry.Type.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    private bool FilterFileItem(object item)
    {
        if (item is not FileSystemEntry entry) return false;
        var filter = FilterBox.Text?.Trim();
        return string.IsNullOrWhiteSpace(filter) ||
               entry.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsStartPath(_currentPath)) _driveView.Refresh(); else _fileView.Refresh();
        UpdateItemStatus(isLoading: false);
    }

    private void UpdateItemStatus(bool isLoading)
    {
        var atStart = IsStartPath(_currentPath);
        var total = atStart ? _drives.Count : _items.Count;
        var shown = atStart ? _driveView.Cast<object>().Count() : _fileView.Cast<object>().Count();
        StatusText.Text = shown == total
            ? (isLoading ? $"Loading · {total:N0} items" : $"{total:N0} items")
            : (isLoading ? $"Loading · {shown:N0} shown · {total:N0} items" : $"{shown:N0} shown · {total:N0} items");
    }

    private async void StartList_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var row = FindVisualParent<ListViewItem>(source);
        if (row?.DataContext is not DriveEntry drive) return;
        e.Handled = true;
        await NavigateAsync(drive.FullPath);
    }

    private void FileHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not GridViewColumnHeader header || header.Tag is not string propertyName) return;

        if (_sortProperty == propertyName)
            _sortDirection = _sortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        else
        {
            _sortProperty = propertyName;
            _sortDirection = ListSortDirection.Ascending;
        }

        ApplyFileSort();
        UpdateSortHeaders();
    }

    private void ApplyFileSort()
    {
        if (_fileView is not ListCollectionView listView) return;
        listView.CustomSort = new FileSystemEntryComparer(_sortProperty, _sortDirection);
        listView.Refresh();
    }

    private void UpdateSortHeaders()
    {
        NameHeader.Content = "Name";
        SizeHeader.Content = "Size";
        TypeHeader.Content = "Type";
        ModifiedHeader.Content = "Modified";
        CreatedHeader.Content = "Created";

        var indicator = _sortDirection == ListSortDirection.Ascending ? "▲" : "▼";
        switch (_sortProperty)
        {
            case nameof(FileSystemEntry.Name): NameHeader.Content = $"Name {indicator}"; break;
            case nameof(FileSystemEntry.SizeBytes): SizeHeader.Content = $"Size {indicator}"; break;
            case nameof(FileSystemEntry.Type): TypeHeader.Content = $"Type {indicator}"; break;
            case nameof(FileSystemEntry.Modified): ModifiedHeader.Content = $"Modified {indicator}"; break;
            case nameof(FileSystemEntry.Created): CreatedHeader.Content = $"Created {indicator}"; break;
        }
    }

    private void BuildBreadcrumbs(string path)
    {
        _breadcrumbSegments.Clear();
        _breadcrumbSegments.Add(new BreadcrumbSegment("Start", StartLocation, true));
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrWhiteSpace(root))
        {
            _breadcrumbSegments.Add(new BreadcrumbSegment(path, path, true));
            ScrollBreadcrumbToEnd();
            return;
        }

        _breadcrumbSegments.Add(new BreadcrumbSegment(GetRootDisplayName(root), root, false));
        var remainder = path[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = root;
        foreach (var component in remainder.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            _breadcrumbSegments.Add(new BreadcrumbSegment(component, current, false));
        }
        ScrollBreadcrumbToEnd();
    }

    private static string GetRootDisplayName(string root) => root.Length >= 2 && root[1] == ':' ? root[..2] : root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    private void ScrollBreadcrumbToEnd() => Dispatcher.BeginInvoke(() => BreadcrumbScrollViewer.ScrollToRightEnd(), DispatcherPriority.Loaded);

    private async void BreadcrumbButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && (string.IsNullOrWhiteSpace(_currentPath) || !PathsEqual(path, _currentPath)))
            await NavigateAsync(path);
    }

    private void PathArea_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || PathBox.Visibility == Visibility.Visible) return;
        if (e.OriginalSource is DependencyObject source && FindVisualParent<Button>(source) is not null) return;
        e.Handled = true;
        EnterPathEditMode();
    }

    private void EnterPathEditMode()
    {
        BreadcrumbScrollViewer.Visibility = Visibility.Collapsed;
        PathBox.Visibility = Visibility.Visible;
        PathBox.Text = _currentPath ?? PathBox.Text;
        Dispatcher.BeginInvoke(() =>
        {
            PathBox.Focus();
            Keyboard.Focus(PathBox);
            PathBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void ExitPathEditMode()
    {
        PathBox.Visibility = Visibility.Collapsed;
        BreadcrumbScrollViewer.Visibility = Visibility.Visible;
    }

    private async void PathBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await NavigateAsync(PathBox.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PathBox.Text = _currentPath ?? string.Empty;
            ExitPathEditMode();
            FileList.Focus();
        }
    }

    private void PathBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (PathBox.Visibility != Visibility.Visible) return;
        PathBox.Text = _currentPath ?? PathBox.Text;
        ExitPathEditMode();
    }

    private async void BreadcrumbButton_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string segmentPath) return;
        e.Handled = true;
        var parentPath = GetParentPath(segmentPath);
        if (string.IsNullOrWhiteSpace(parentPath)) return;

        _breadcrumbMenuCts?.Cancel();
        _breadcrumbMenuCts?.Dispose();
        _breadcrumbMenuCts = new CancellationTokenSource();
        var menuCts = _breadcrumbMenuCts;
        var token = menuCts.Token;
        var menu = new ContextMenu();
        menu.Closed += (_, _) =>
        {
            if (!token.IsCancellationRequested) menuCts.Cancel();
        };
        menu.Items.Add(new MenuItem { Header = "Loading folders…", IsEnabled = false });
        button.ContextMenu = menu;
        menu.IsOpen = true;

        try
        {
            var siblings = new List<string>();
            await foreach (var sibling in _enumerator.EnumerateChildDirectoriesAsync(parentPath, token)) siblings.Add(sibling);
            token.ThrowIfCancellationRequested();
            await Task.Run(() => siblings.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(GetLeafName(a), GetLeafName(b))), token);
            token.ThrowIfCancellationRequested();
            menu.Items.Clear();

            if (siblings.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No sibling folders", IsEnabled = false });
                return;
            }

            for (var index = 0; index < siblings.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                var sibling = siblings[index];
                var item = new MenuItem { Header = GetLeafName(sibling), Tag = sibling, IsCheckable = true, IsChecked = PathsEqual(sibling, segmentPath) };
                item.Click += BreadcrumbSibling_Click;
                menu.Items.Add(item);
                if ((index + 1) % DirectoryBatchSize == 0)
                    await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            menu.Items.Clear();
            menu.Items.Add(new MenuItem { Header = ex.Message, IsEnabled = false });
        }
    }

    private async void BreadcrumbSibling_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string path }) await NavigateAsync(path);
    }

    private async void FileList_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var row = FindVisualParent<ListViewItem>(source);
        if (row?.DataContext is not FileSystemEntry item) return;

        e.Handled = true;

        if (item.IsDirectory)
        {
            await NavigateAsync(item.FullPath);
            return;
        }

        OpenWithWindows(item.FullPath);
    }

    private async void Back_Click(object sender, RoutedEventArgs e) => await GoBackAsync();
    private async void Forward_Click(object sender, RoutedEventArgs e) => await GoForwardAsync();
    private async void Up_Click(object sender, RoutedEventArgs e) => await GoUpAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task GoBackAsync()
    {
        if (_backHistory.Count == 0 || string.IsNullOrWhiteSpace(_currentPath)) return;
        var target = _backHistory.Pop();
        _forwardHistory.Push(_currentPath);
        await NavigateAsync(target, false);
    }

    private async Task GoForwardAsync()
    {
        if (_forwardHistory.Count == 0 || string.IsNullOrWhiteSpace(_currentPath)) return;
        var target = _forwardHistory.Pop();
        _backHistory.Push(_currentPath);
        await NavigateAsync(target, false);
    }

    private async Task GoUpAsync()
    {
        if (IsStartPath(_currentPath)) return;
        var parent = GetParentPath(_currentPath);
        await NavigateAsync(string.IsNullOrWhiteSpace(parent) ? StartLocation : parent);
    }

    private async Task RefreshAsync()
    {
        if (!string.IsNullOrWhiteSpace(_currentPath)) await NavigateAsync(_currentPath, false);
    }

    // =========================================================
    // BASIC FILE OPERATIONS
    // =========================================================

    private bool CanOperateOnCurrentFolder =>
        !_undoInProgress &&
        !IsStartPath(_currentPath) &&
        !string.IsNullOrWhiteSpace(_currentPath);

    private void RegisterActions()
    {
        static Func<ActionContext, Task> Sync(Action<ActionContext> action) => context =>
        {
            action(context);
            return Task.CompletedTask;
        };
        bool FolderAvailable(ActionContext context) => !_undoInProgress &&
            !string.IsNullOrWhiteSpace(context.CurrentDirectory) && !IsStartPath(context.CurrentDirectory);
        const ActionSource items = ActionSource.Browser | ActionSource.Stack;
        const ActionSource folders = ActionSource.Browser | ActionSource.Background;
        _actions.Register(new("open", "Open", "Enter", ActionSource.Browser, 1, 1, async context =>
        {
            var item = context.TargetItems[0];
            if (item.IsDirectory) await NavigateAsync(item.FullPath);
            else OpenWithWindows(item.FullPath);
        }));
        _actions.Register(new("go-to", "Go to item", "Enter", ActionSource.Stack, 1, 1,
            context => NavigateToStackPathAsync(context.TargetItems[0].FullPath)));
        _actions.Register(new("copy", "Copy", "Ctrl+C", items, 1, null, Sync(context => CopyOrCutSelection(context.TargetItems, false))));
        _actions.Register(new("cut", "Cut", "Ctrl+X", items, 1, null, Sync(context => CopyOrCutSelection(context.TargetItems, true))));
        _actions.Register(new("paste", "Paste here", "Ctrl+V", folders, 0, null,
            context => PasteHereAsync(context.CurrentDirectory!), FolderAvailable));
        _actions.Register(new("new-folder", "New folder...", null, folders, 0, null,
            context => CreateFolderAsync(context.CurrentDirectory!), FolderAvailable));
        _actions.Register(new("rename", "Rename", "F2", ActionSource.Browser, 1, 1,
            context => RenameSelectionAsync(context.TargetItems[0]), FolderAvailable));
        _actions.Register(new("batch-rename", "Batch rename...", null, items, 1, null,
            context => ShowBatchRenameAsync(context.Source == ActionSource.Stack
                    ? context.TargetItems.OrderBy(item =>
                        _stackViewByPath.TryGetValue(item.FullPath, out var entry) ? entry.Sequence : long.MaxValue).ToArray()
                    : context.TargetItems,
                context.Source == ActionSource.Stack ? "Selected Stack entries" : "Selected files"),
            _ => _stackReady && !_undoInProgress));
        _actions.Register(new("delete", "Delete", "Del", ActionSource.Browser, 1, null,
            context => DeleteSelectionAsync(context.TargetItems, context.CurrentDirectory!), FolderAvailable));
        _actions.Register(new("stack-add", "Add to Stack", "Space", ActionSource.Browser, 1, null,
            Sync(context => AddItemsToStack(context.TargetItems)), _ => _stackReady && !_undoInProgress));
        _actions.Register(new("stack-remove", "Remove from Stack", null, items, 1, null,
            Sync(context => RemoveItemsFromStack(context.TargetItems)), _ => _stackReady && !_undoInProgress));
        _actions.Register(new("paths", "Copy full path", "Ctrl+Shift+C", items, 1, null,
            Sync(context => CopySelectedPaths(context.TargetItems))));
        _actions.Register(new("undo", "Undo last rename or move", "Ctrl+Z", folders | ActionSource.Stack, 0, null,
            _ => UndoMoveAsync(), _ => (_lastUndoMove is not null || _lastBatchUndo is { Count: > 0 }) && !_undoInProgress));
        _actions.Register(new("terminal", "Open PowerShell here", null, folders, 0, null,
            Sync(context => OpenTerminal(context.CurrentDirectory!)), FolderAvailable));
    }

    private ActionContext CreateActionContext(ListView list, FileSystemEntry? clicked, bool background)
    {
        var isStack = ReferenceEquals(list, StackList);
        var selected = isStack
            ? StackList.SelectedItems.OfType<StackViewEntry>().Select(entry => entry.Item)
            : FileList.SelectedItems.OfType<FileSystemEntry>();
        return ActionContext.Resolve(background ? ActionSource.Background : isStack ? ActionSource.Stack : ActionSource.Browser,
            clicked, selected, _currentPath);
    }

    private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListView list || e.OriginalSource is not DependencyObject source) return;
        var row = FindVisualParent<ListViewItem>(source);
        var clicked = row?.DataContext switch
        {
            FileSystemEntry item when ReferenceEquals(list, FileList) => item,
            StackViewEntry entry when ReferenceEquals(list, StackList) => entry.Item,
            _ => null
        };
        e.Handled = true;
        ShowActionMenu(list, CreateActionContext(list, clicked, clicked is null), false);
    }

    private void ShowActionMenu(ListView list, ActionContext context, bool keyboard)
    {
        if (_settingsLoading)
        {
            StatusText.Text = "Loading settings...";
            return;
        }
        var menu = list.ContextMenu;
        menu.Items.Clear();
        string? previousGroup = null;
        foreach (var (action, group) in ContextMenuSettings.VisibleActions(_actions.Actions, _settings.ContextMenu, context))
        {
            if (previousGroup is not null && !string.Equals(previousGroup, group, StringComparison.OrdinalIgnoreCase))
                menu.Items.Add(new Separator());
            var item = new MenuItem { Header = action.Label, InputGestureText = action.Gesture ?? "", IsEnabled = action.CanExecute(context) };
            if (_settings.ShowMenuIcons)
                item.Icon = new TextBlock { Text = MenuIcon(action.Id), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13 };
            item.Click += async (_, _) =>
            {
                if (!action.CanExecute(context))
                {
                    StatusText.Text = $"{action.Label} is no longer available.";
                    return;
                }
                await _actions.ExecuteAsync(action.Id, context);
            };
            menu.Items.Add(item);
            previousGroup = group;
        }
        menu.PlacementTarget = list;
        menu.Placement = keyboard ? System.Windows.Controls.Primitives.PlacementMode.Center : System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static string MenuIcon(string id) => id switch
    {
        "open" => "\uE8E5",
        "go-to" => "\uE8A7",
        "copy" or "paths" => "\uE8C8",
        "cut" => "\uE8C6",
        "paste" => "\uE77F",
        "new-folder" => "\uE8F4",
        "rename" or "batch-rename" => "\uE8AC",
        "delete" => "\uE74D",
        "stack-add" => "\uE710",
        "stack-remove" => "\uE738",
        "undo" => "\uE7A7",
        "terminal" => "\uE756",
        _ => "\uE90F"
    };

    private async Task RunCustomToolAsync(CustomTool tool, ActionContext context)
    {
        try
        {
            var start = CustomToolLauncher.CreateStartInfo(tool, context);
            var description = $"{tool.Executable}{Environment.NewLine}Argument template: {string.Join(" | ", tool.Arguments)}";
            if (!ConfirmPaths($"Run {tool.Name}", context.TargetItems.Select(item => item.FullPath).ToList(),
                    description, "Executable")) return;
            using var process = await Task.Run(() => Process.Start(start));
            if (process is null) throw new InvalidOperationException("The program did not start.");
            StatusText.Text = $"Started {tool.Name}";
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or
                                   SecurityException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = $"Could not run {tool.Name}: {ex.Message}";
            MessageBox.Show(this, StatusText.Text, "Custom tool", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task ExecuteSelectionActionAsync(string id, ListView list)
    {
        var context = CreateActionContext(list, null, ReferenceEquals(list, FileList) && FileList.SelectedItems.Count == 0);
        var action = _actions.Actions.Single(action => action.Id == id);
        if (action.CanExecute(context)) await _actions.ExecuteAsync(id, context);
    }

    private async Task CreateFolderAsync(string directory)
    {
        var name = Interaction.InputBox($"Create a folder in:{Environment.NewLine}{directory}{Environment.NewLine}{Environment.NewLine}Folder name:",
            "New folder", "New folder");
        if (string.IsNullOrEmpty(name)) return;
        try
        {
            var path = await Task.Run(() => _fileOperations.CreateFolder(directory, name));
            if (_currentPath is not null && PathsEqual(_currentPath, directory)) await RefreshAsync();
            StatusText.Text = $"Created folder: {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            StatusText.Text = $"Could not create folder: {ex.Message}";
            MessageBox.Show(this, StatusText.Text, "New folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool ConfirmPaths(string action, IReadOnlyList<string> paths, string? destination = null, string detailLabel = "Destination")
    {
        var dialog = new Window
        {
            Owner = this, Title = "GoFile - Confirm", Width = 650, Height = 400,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        var panel = new DockPanel { Margin = new Thickness(12) };
        var message = new TextBlock
        {
            Text = $"{action}: {paths.Count:N0} item(s)",
            Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap
        };
        DockPanel.SetDock(message, Dock.Top);
        panel.Children.Add(message);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var accept = new Button { Content = action, IsDefault = true, MinWidth = 100, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 4, 8, 4) };
        accept.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(accept);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 4, 8, 4) });
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBox
        {
            Text = (destination is null ? "" : $"{detailLabel}: {destination}{Environment.NewLine}{Environment.NewLine}Targets:{Environment.NewLine}") +
                   string.Join(Environment.NewLine, paths),
            IsReadOnly = true, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        dialog.Content = panel;
        return dialog.ShowDialog() == true;
    }

    private void OpenWithWindows(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            StatusText.Text = $"Could not open {path}: {ex.Message}";
        }
    }

    private async void CopyStackHere_Click(object sender, RoutedEventArgs e) => await CopyStackHereAsync();

    private void CopyOrCutSelection(IReadOnlyList<FileSystemEntry> selected, bool cut)
    {
        if (selected.Count == 0) return;
        try
        {
            var files = new StringCollection();
            files.AddRange(selected.Select(item => item.FullPath).ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            var effect = new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5));
            data.SetData("Preferred DropEffect", effect);
            Clipboard.SetDataObject(data, true);
            StatusText.Text = selected.Count == 1 ? (cut ? "Cut 1 item" : "Copied 1 item") : (cut ? $"Cut {selected.Count:N0} items" : $"Copied {selected.Count:N0} items");
        }
        catch (Exception ex) { StatusText.Text = $"Clipboard error: {ex.Message}"; }
    }

    private async Task PasteHereAsync(string destination)
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return;
            var sourcePaths = Clipboard.GetFileDropList().Cast<string>().ToList();
            var move = ClipboardRequestsMove();
            if (sourcePaths.Count == 0) return;
            if (move && !ConfirmPaths("Move", sourcePaths, destination)) return;
            ClearUndoHistory();
            var generation = ++_fileOperationGeneration;
            StatusText.Text = move ? "Moving…" : "Copying…";
            var results = await Task.Run(() => _fileOperations.Transfer(sourcePaths, destination, move,
                renameCollisions: true, captureUndo: move && sourcePaths.Count == 1));
            if (generation == _fileOperationGeneration && results.Count == 1)
                _lastUndoMove = results[0].UndoToken;
            await ShowTransferResultsAsync(results, destination, move ? "Move" : "Copy");
            if (results.Count == 1 && results[0].UndoWarning is { } warning)
                StatusText.Text += $"; undo unavailable: {warning}";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private static bool ClipboardRequestsMove()
    {
        var data = Clipboard.GetData("Preferred DropEffect");
        if (data is null) return false;
        var buffer = new byte[4];
        if (data is MemoryStream stream)
        {
            stream.Position = 0;
            if (stream.Read(buffer, 0, buffer.Length) != buffer.Length)
                throw new IOException("Clipboard drop effect is incomplete.");
        }
        else if (data is byte[] bytes && bytes.Length >= buffer.Length)
            Array.Copy(bytes, buffer, buffer.Length);
        else
            throw new IOException("Clipboard drop effect is invalid.");

        return (BitConverter.ToInt32(buffer, 0) & 2) != 0;
    }

    private async Task RenameSelectionAsync(FileSystemEntry item)
    {
        var newName = Interaction.InputBox($"Rename 1 item:{Environment.NewLine}{item.FullPath}{Environment.NewLine}{Environment.NewLine}New name:", "Rename", item.Name).Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, item.Name, StringComparison.Ordinal)) return;
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            StatusText.Text = "The new name contains invalid characters";
            return;
        }

        var parent = Path.GetDirectoryName(item.FullPath);
        if (string.IsNullOrWhiteSpace(parent)) return;
        var target = Path.Combine(parent, newName);

        try
        {
            ClearUndoHistory();
            var generation = ++_fileOperationGeneration;
            var result = await Task.Run(() =>
            {
                EnsureTargetDoesNotExist(target);
                return _fileOperations.MoveWithUndo(item.FullPath, target, item.IsDirectory);
            });
            if (generation == _fileOperationGeneration) _lastUndoMove = result.UndoToken;
            if (_currentPath is not null && PathsEqual(parent, _currentPath)) await RefreshAsync();
            StatusText.Text = result.UndoWarning is null
                ? $"Renamed to {newName}"
                : $"Renamed to {newName}; undo unavailable: {result.UndoWarning}";
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async Task DeleteSelectionAsync(IReadOnlyList<FileSystemEntry> selected, string destination)
    {
        if (selected.Count == 0) return;
        if (!ConfirmPaths("Move to Recycle Bin", selected.Select(item => item.FullPath).ToList())) return;

        try
        {
            ClearUndoHistory();
            _fileOperationGeneration++;
            var results = await Task.Run(() =>
            {
                var outcomes = new List<FileOperationResult>();
                var cancelled = false;
                foreach (var item in selected)
                {
                    if (cancelled)
                    {
                        outcomes.Add(new(item.FullPath, null, FileOperationStatus.Skipped, "Cancelled."));
                        continue;
                    }
                    try
                    {
                        if (item.IsDirectory)
                            VBFileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        else
                            VBFileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        outcomes.Add(new(item.FullPath, null, FileOperationStatus.Succeeded, null));
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                        outcomes.Add(new(item.FullPath, null, FileOperationStatus.Skipped, "Cancelled."));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
                    {
                        outcomes.Add(new(item.FullPath, null, FileOperationStatus.Failed, ex.Message));
                    }
                }
                return outcomes;
            });
            await ShowTransferResultsAsync(results, destination, "Recycle Bin",
                "Some items may already have been moved to the Recycle Bin.");
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async Task CopyStackHereAsync()
    {
        if (!CanOperateOnCurrentFolder || _stack.Count == 0) return;
        var entries = _stack.Items.ToList();
        var destination = _currentPath!;
        ClearUndoHistory();
        _fileOperationGeneration++;
        StatusText.Text = $"Copying Stack · {entries.Count:N0} item(s)…";

        try
        {
            var results = await Task.Run(() => _fileOperations.Transfer(
                entries.Select(entry => entry.FullPath), destination, move: false, renameCollisions: false));
            await ShowTransferResultsAsync(results, destination, "Copy Stack");
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private static void EnsureTargetDoesNotExist(string target)
    {
        if (File.Exists(target) || Directory.Exists(target))
            throw new IOException($"Destination already contains '{GetLeafName(target)}'.");
    }

    private void ClearUndoHistory()
    {
        _lastUndoMove = null;
        _lastBatchUndo = null;
    }

    private IReadOnlyList<FileSystemEntry> StackRenameTargets()
    {
        var selected = StackList.SelectedItems.OfType<StackViewEntry>().OrderBy(entry => entry.Sequence).ToList();
        return (selected.Count > 0 ? selected : _stackViewItems.OrderBy(entry => entry.Sequence).ToList())
            .Select(entry => entry.Item).ToList();
    }

    private async void StackBatchRename_Click(object sender, RoutedEventArgs e)
    {
        var targets = StackRenameTargets();
        if (targets.Count == 0) { StatusText.Text = "Stack is empty."; return; }
        await ShowBatchRenameAsync(targets, StackList.SelectedItems.Count > 0 ? "Selected Stack entries" : "Entire Stack");
    }

    private async Task ShowBatchRenameAsync(IReadOnlyList<FileSystemEntry> targets, string scope)
    {
        if (!_stackReady || _undoInProgress || _batchRenameInProgress || targets.Count == 0) return;
        _batchRenameInProgress = true;
        var generation = _fileOperationGeneration;
        var dialog = new BatchRenameWindow(targets, _stack.Items.Select(item => item.FullPath).ToArray(), _batchRenames, scope)
        {
            Owner = this
        };
        dialog.OperationStarting += (_, _) =>
        {
            ClearUndoHistory();
            generation = ++_fileOperationGeneration;
        };
        bool? result;
        try { result = dialog.ShowDialog(); }
        finally { _batchRenameInProgress = false; }
        if (result != true) return;
        var successes = dialog.Results.Where(item => item.Succeeded).ToList();
        var failures = dialog.Results.Where(item => !item.Succeeded).ToList();
        var stackChanged = false;
        foreach (var item in successes)
            stackChanged |= ReplaceStackPath(item.Preview.Item.FullPath, item.Preview.Destination!);
        if (stackChanged) { UpdateStackStatus(); QueueStackSave(); }
        if (generation == _fileOperationGeneration)
            _lastBatchUndo = successes.Where(item => item.UndoToken is not null).Select(item => item.UndoToken!).ToList();
        if (_currentPath is not null && successes.Any(item =>
                string.Equals(Path.GetDirectoryName(item.Preview.Item.FullPath), _currentPath, StringComparison.OrdinalIgnoreCase)))
            await RefreshAsync();
        var warnings = successes.Where(item => item.UndoWarning is not null).ToList();
        var summary = $"Batch rename: {successes.Count:N0} succeeded, {failures.Count:N0} failed, {warnings.Count:N0} undo warning(s)";
        StatusText.Text = summary;
        if (failures.Count > 0 || warnings.Count > 0)
        {
            var details = failures.Select(item => $"{item.Preview.Item.FullPath}: {item.Error}")
                .Concat(warnings.Select(item => $"{item.Preview.Destination}: {item.UndoWarning}"));
            MessageBox.Show(this, $"{summary}{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, details)}",
                "Batch rename", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool ReplaceStackPath(string oldPath, string newPath)
    {
        if (!_stackViewByPath.TryGetValue(oldPath, out var previous)) return false;
        var item = previous.Item;
        var replacement = new FileSystemEntry(Path.GetFileName(newPath), newPath, item.IsDirectory,
            item.SizeBytes, item.Modified, item.Created);
        if (!_stack.Replace(oldPath, replacement)) return false;
        var selected = StackList.SelectedItems.Contains(previous);
        var index = _stackViewItems.IndexOf(previous);
        var updated = new StackViewEntry(previous.Sequence, replacement);
        _stackViewByPath.Remove(oldPath);
        _stackViewByPath.Add(newPath, updated);
        _stackViewItems[index] = updated;
        if (selected) StackList.SelectedItems.Add(updated);
        SetVisibleStackMarker(oldPath, false);
        SetVisibleStackMarker(newPath, true);
        return true;
    }

    private async Task UndoMoveAsync()
    {
        if (_lastBatchUndo is { Count: > 0 } batch)
        {
            await UndoBatchAsync(batch);
            return;
        }
        var token = _lastUndoMove;
        if (token is null || _undoInProgress) return;
        if (!ConfirmPaths("Undo move", [token.Destination], token.Original)) return;
        _undoInProgress = true;
        try
        {
            await Task.Run(() => _fileOperations.UndoMove(token));
            _lastUndoMove = null;
            var parent = Path.GetDirectoryName(token.Original);
            if (parent is not null && _currentPath is not null && PathsEqual(parent, _currentPath))
                await RefreshAsync();
            StatusText.Text = $"Restored {GetLeafName(token.Original)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            StatusText.Text = $"Could not undo: {ex.Message}";
        }
        finally
        {
            _undoInProgress = false;
        }
    }

    private async Task UndoBatchAsync(IReadOnlyList<MoveUndoToken> tokens)
    {
        if (_undoInProgress || !ConfirmPaths("Undo batch rename",
                tokens.Select(token => $"{token.Destination}{Environment.NewLine}  -> {token.Original}").ToList())) return;
        _undoInProgress = true;
        var wasStackEnabled = StackButton.IsEnabled;
        var wasPanelEnabled = StackPanelBorder.IsEnabled;
        StackButton.IsEnabled = false;
        StackPanelBorder.IsEnabled = false;
        var stackChanged = false;
        try
        {
            var stackPaths = _stack.Items.Select(item => item.FullPath).ToArray();
            var results = await Task.Run(() => _batchRenames.Undo(tokens, stackPaths));
            var failures = results.Where(item => !item.Succeeded).ToList();
            var successes = results.Where(item => item.Succeeded).ToList();
            foreach (var item in successes)
                stackChanged |= ReplaceStackPath(item.Token.Destination, item.Token.Original);
            _lastBatchUndo = failures.AsEnumerable().Reverse().Select(item => item.Token).ToList();
            if (stackChanged) { UpdateStackStatus(); QueueStackSave(); }
            if (_currentPath is not null && tokens.Any(token =>
                    string.Equals(Path.GetDirectoryName(token.Original), _currentPath, StringComparison.OrdinalIgnoreCase)))
                await RefreshAsync();
            StatusText.Text = $"Undo batch: {successes.Count:N0} restored, {failures.Count:N0} failed";
            if (failures.Count > 0)
                MessageBox.Show(this, $"{StatusText.Text}{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, failures.Select(item => $"{item.Token.Destination}: {item.Error}"))}",
                    "Undo batch rename", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            StackButton.IsEnabled = wasStackEnabled;
            StackPanelBorder.IsEnabled = wasPanelEnabled;
            _undoInProgress = false;
        }
    }

    private async Task ShowTransferResultsAsync(IReadOnlyList<FileOperationResult> results, string destination, string action,
        string failureNote = "Failed operations may leave partial destination files or folders.")
    {
        var succeeded = results.Count(result => result.Status == FileOperationStatus.Succeeded);
        var skipped = results.Count(result => result.Status == FileOperationStatus.Skipped);
        var failures = results.Where(result => result.Status == FileOperationStatus.Failed).ToList();
        if (!string.IsNullOrEmpty(_currentPath) && PathsEqual(_currentPath, destination))
            await RefreshAsync();
        var summary = $"{action}: {succeeded:N0} succeeded, {skipped:N0} skipped, {failures.Count:N0} failed";
        StatusText.Text = summary;
        if (failures.Count > 0)
        {
            var details = string.Join(Environment.NewLine, failures.Take(10).Select(result =>
                $"{result.Source}: {result.Error}"));
            if (failures.Count > 10) details += $"{Environment.NewLine}... and {failures.Count - 10:N0} more.";
            MessageBox.Show(this, $"{summary}{Environment.NewLine}{Environment.NewLine}{details}{Environment.NewLine}{Environment.NewLine}{failureNote}",
                "GoFile", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private IReadOnlyList<FileSystemEntry> GetSelectedFileItems() => FileList.SelectedItems.OfType<FileSystemEntry>().ToList();

    private void AddItemsToStack(IReadOnlyList<FileSystemEntry> selected)
    {
        if (!_stackReady)
        {
            StatusText.Text = "Stack is still loading.";
            return;
        }
        if (selected.Count == 0) return;
        var added = selected.Count(AddToStack);
        UpdateStackStatus();
        if (added > 0) QueueStackSave();
        StatusText.Text = added switch { 0 => "Selected items are already in Stack", 1 => "Added 1 item to Stack", _ => $"Added {added:N0} items to Stack" };
    }

    private void RemoveItemsFromStack(IReadOnlyList<FileSystemEntry> selected)
    {
        if (!_stackReady)
        {
            StatusText.Text = "Stack is still loading.";
            return;
        }
        if (selected.Count == 0) return;
        var removed = selected.Count(item => RemoveFromStack(item.FullPath));
        UpdateStackStatus();
        if (removed > 0) QueueStackSave();
        StatusText.Text = removed switch { 0 => "Selected items are not in Stack", 1 => "Removed 1 item from Stack", _ => $"Removed {removed:N0} items from Stack" };
    }

    private bool AddToStack(FileSystemEntry item)
    {
        if (!_stack.Add(item)) return false;
        var entry = new StackViewEntry(_nextStackSequence++, item);
        _stackViewByPath.Add(item.FullPath, entry);
        _stackViewItems.Add(entry);
        SetVisibleStackMarker(item.FullPath, true);
        return true;
    }

    private bool RemoveFromStack(string path)
    {
        if (!_stack.Remove(path)) return false;
        if (_stackViewByPath.Remove(path, out var entry)) _stackViewItems.Remove(entry);
        SetVisibleStackMarker(path, false);
        return true;
    }

    private void SetVisibleStackMarker(string path, bool isInStack)
    {
        if (_visibleItemsByPath.TryGetValue(path, out var item)) item.IsInStack = isInStack;
    }

    private void StackHeader_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not GridViewColumnHeader header || header.Tag is not string propertyName) return;
        if (_stackSortProperty == propertyName)
            _stackSortDirection = _stackSortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        else
        {
            _stackSortProperty = propertyName;
            _stackSortDirection = ListSortDirection.Ascending;
        }
        ApplyStackSort();
        UpdateStackSortHeaders();
    }

    private void ApplyStackSort()
    {
        if (_stackView is not ListCollectionView view) return;
        view.CustomSort = new StackViewEntryComparer(_stackSortProperty, _stackSortDirection);
        view.Refresh();
        UpdateStackSortHeaders();
    }

    private void UpdateStackSortHeaders()
    {
        if (StackSequenceHeader is null) return;
        StackSequenceHeader.Content = "#";
        StackNameHeader.Content = "Name";
        StackSizeHeader.Content = "Size";
        StackTypeHeader.Content = "Type";
        StackLocationHeader.Content = "Location";
        var mark = _stackSortDirection == ListSortDirection.Ascending ? "▲" : "▼";
        switch (_stackSortProperty)
        {
            case nameof(StackViewEntry.Sequence): StackSequenceHeader.Content = $"# {mark}"; break;
            case nameof(StackViewEntry.Name): StackNameHeader.Content = $"Name {mark}"; break;
            case nameof(StackViewEntry.SizeBytes): StackSizeHeader.Content = $"Size {mark}"; break;
            case nameof(StackViewEntry.Type): StackTypeHeader.Content = $"Type {mark}"; break;
            case nameof(StackViewEntry.FullPath): StackLocationHeader.Content = $"Location {mark}"; break;
        }
    }

    private void UpdateStackStatus()
    {
        var size = FileSystemEntry.FormatBytes(_stack.TotalKnownBytes);
        StackButton.Content = _stack.Count == 0 ? "Stack: 0" : $"Stack: {_stack.Count:N0} · {size}";
        StackHeadingText.Text = _stack.Count == 0 ? "Stack" : $"Stack · {_stack.Count:N0} items · {size}";
    }

    private void UpdateSelectionStatus()
    {
        var count = FileList.SelectedItems.Count;
        SelectionStatusText.Text = count == 1 ? "1 selected" : $"{count:N0} selected";
    }

    private void StackButton_Click(object sender, RoutedEventArgs e) => StackPanelBorder.Visibility = StackPanelBorder.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void CloseStack_Click(object sender, RoutedEventArgs e)
    {
        StackPanelBorder.Visibility = Visibility.Collapsed;
        FileList.Focus();
    }

    private async void StackList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualParent<ListViewItem>(source)?.DataContext is not StackViewEntry entry) return;
        e.Handled = true;
        await NavigateToStackEntryAsync(entry);
    }

    private Task NavigateToStackEntryAsync(StackViewEntry entry) => NavigateToStackPathAsync(entry.FullPath);

    private async Task NavigateToStackPathAsync(string path)
    {
        var parent = GetParentPath(path);
        if (string.IsNullOrWhiteSpace(parent))
        {
            StatusText.Text = $"Cannot locate the parent of {path}";
            return;
        }
        if (!string.IsNullOrEmpty(FilterBox.Text)) FilterBox.Clear();
        var navigation = NavigateAsync(parent);
        var generation = _navigationGeneration;
        await navigation;
        if (!IsCurrentGeneration(generation)) return;
        if (_visibleItemsByPath.TryGetValue(path, out var item))
        {
            FileList.SelectedItem = item;
            FileList.ScrollIntoView(item);
            FileList.Focus();
        }
        else
            StatusText.Text = $"Stack item not found or inaccessible: {path}";
    }

    private void OpenTerminal(string directory)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
                UseShellExecute = true
            };
            start.ArgumentList.Add("-NoExit");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add($"Set-Location -LiteralPath '{directory.Replace("'", "''")}'");
            Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            StatusText.Text = $"Could not open PowerShell: {ex.Message}";
        }
    }

    private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(FileList);
        _dragStartedOnFile = e.OriginalSource is DependencyObject source &&
            FindVisualParent<ListViewItem>(source)?.DataContext is FileSystemEntry;
    }

    private void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragStartedOnFile || e.LeftButton != MouseButtonState.Pressed) return;
        var position = e.GetPosition(FileList);
        if (Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStartedOnFile = false;
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;
        var files = new StringCollection();
        files.AddRange(selected.Select(item => item.FullPath).ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);
        DragDrop.DoDragDrop(FileList, data, DragDropEffects.Copy);
    }

    private static void Stack_DragOver(object sender, DragEventArgs e)
    {
        try { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; }
        catch (ExternalException) { e.Effects = DragDropEffects.None; }
        e.Handled = true;
    }

    private async void Stack_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        string[] paths;
        try
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;
            paths = dropped;
        }
        catch (ExternalException ex)
        {
            StatusText.Text = $"Could not read dropped items: {ex.Message}";
            return;
        }
        StatusText.Text = $"Reading {paths.Length:N0} dropped item(s)…";
        var results = await Task.Run(() => paths.Select(ReadDroppedStackItem).ToList());
        if (_batchRenameInProgress || _undoInProgress)
        {
            StatusText.Text = "Drop was not added because a rename or undo is in progress.";
            return;
        }
        var added = 0;
        foreach (var result in results)
            if (result.Item is not null && AddToStack(result.Item)) added++;
        if (added > 0) QueueStackSave();
        UpdateStackStatus();
        var failures = results.Where(result => result.Error is not null).ToList();
        StatusText.Text = $"Stack: {added:N0} added, {results.Count - added - failures.Count:N0} already present, {failures.Count:N0} failed";
        if (failures.Count > 0)
        {
            var details = string.Join(Environment.NewLine, failures.Take(10).Select(result => result.Error));
            if (failures.Count > 10) details += $"{Environment.NewLine}... and {failures.Count - 10:N0} more.";
            MessageBox.Show(this, details, "Could not add all items", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static (FileSystemEntry? Item, string? Error) ReadDroppedStackItem(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var attributes = File.GetAttributes(fullPath);
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            FileSystemInfo info = isDirectory ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
            var size = isDirectory ? (long?)null : ((FileInfo)info).Length;
            return (new FileSystemEntry(info.Name, fullPath, isDirectory, size, info.LastWriteTime, info.CreationTime), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return (null, $"{path}: {ex.Message}");
        }
    }

    private async void RemoveSelectedStackItems_Click(object sender, RoutedEventArgs e) =>
        await ExecuteSelectionActionAsync("stack-remove", StackList);

    private void ClearStack_Click(object sender, RoutedEventArgs e)
    {
        if (_stack.Count == 0) return;
        if (!ConfirmPaths("Clear Stack", _stack.Items.Select(item => item.FullPath).ToList())) return;
        var count = _stack.Count;
        foreach (var item in _stack.Items) SetVisibleStackMarker(item.FullPath, false);
        _stack.Clear();
        _stackViewByPath.Clear();
        _stackViewItems.Clear();
        _nextStackSequence = 1;
        _stackSortProperty = nameof(StackViewEntry.Sequence);
        _stackSortDirection = ListSortDirection.Ascending;
        ApplyStackSort();
        UpdateStackStatus();
        QueueStackSave();
        StatusText.Text = count == 1 ? "Cleared 1 item from Stack" : $"Cleared {count:N0} items from Stack";
    }

    private void CopyStackPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_stack.Count == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, _stack.Items.Select(item => item.FullPath)));
        StatusText.Text = _stack.Count == 1 ? "Copied 1 Stack path" : $"Copied {_stack.Count:N0} Stack paths";
    }

    private void CopySelectedPaths(IReadOnlyList<FileSystemEntry> selected)
    {
        if (selected.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, selected.Select(item => item.FullPath)));
            StatusText.Text = selected.Count == 1 ? "Copied 1 path" : $"Copied {selected.Count:N0} paths";
        }
        catch (ExternalException ex) { StatusText.Text = $"Clipboard error: {ex.Message}"; }
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionStatus();

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var textEntryActive = PathBox.Visibility == Visibility.Visible || FilterBox.IsKeyboardFocusWithin;
        var focusedList = StackList.IsKeyboardFocusWithin ? StackList : FileList;
        if (!textEntryActive && (FileList.IsKeyboardFocusWithin || StackList.IsKeyboardFocusWithin) &&
            (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)))
        {
            e.Handled = true;
            ShowActionMenu(focusedList, CreateActionContext(focusedList, null,
                ReferenceEquals(focusedList, FileList) && FileList.SelectedItems.Count == 0), true);
            return;
        }
        if (!textEntryActive)
        {
            string? action = (e.Key, Keyboard.Modifiers) switch
            {
                (Key.C, ModifierKeys.Control | ModifierKeys.Shift) => "paths",
                (Key.C, ModifierKeys.Control) => "copy",
                (Key.X, ModifierKeys.Control) => "cut",
                (Key.V, ModifierKeys.Control) => "paste",
                (Key.Z, ModifierKeys.Control) => "undo",
                (Key.F2, ModifierKeys.None) => "rename",
                (Key.Delete, ModifierKeys.None) => ReferenceEquals(focusedList, StackList) ? "stack-remove" : "delete",
                (Key.Space, ModifierKeys.None) when FileList.IsKeyboardFocusWithin => "stack-add",
                (Key.Enter, ModifierKeys.None) when FileList.IsKeyboardFocusWithin || StackList.IsKeyboardFocusWithin =>
                    ReferenceEquals(focusedList, StackList) ? "go-to" : "open",
                _ => null
            };
            if (action is not null)
            {
                e.Handled = true;
                await ExecuteSelectionActionAsync(action, focusedList);
                return;
            }
        }
        if (e.Key == Key.L && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true; EnterPathEditMode(); return;
        }
        if (e.Key == Key.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true; await GoBackAsync(); return;
        }
        if (e.Key == Key.Right && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true; await GoForwardAsync(); return;
        }
        if (e.Key == Key.Up && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true; await GoUpAsync(); return;
        }
        if (e.Key == Key.F5)
        {
            e.Handled = true; await RefreshAsync();
        }
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        DependencyObject? current = child;
        while (current is not null)
        {
            if (current is T found) return found;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private bool IsCurrentGeneration(long generation) => generation == Volatile.Read(ref _navigationGeneration);

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _backHistory.Count > 0;
        ForwardButton.IsEnabled = _forwardHistory.Count > 0;
        UpButton.IsEnabled = !IsStartPath(_currentPath);
    }

    private static string? GetParentPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsStartPath(path)) return null;
        path = NormalizeEnteredPath(path);
        try
        {
            var root = Path.GetPathRoot(path);
            if (!string.IsNullOrWhiteSpace(root) && PathsEqual(path, root)) return null;
            return Directory.GetParent(path)?.FullName;
        }
        catch { return null; }
    }

    private static string GetLeafName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? path : name;
    }

    private static string NormalizeEnteredPath(string path)
    {
        path = path.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path); }
        catch { return path; }
    }

    private static bool PathsEqual(string left, string right) => string.Equals(NormalizeComparablePath(left), NormalizeComparablePath(right), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeComparablePath(string path)
    {
        path = path.Trim().Trim('"');
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrWhiteSpace(root) && string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) return path;
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private sealed class StackViewEntry
    {
        public StackViewEntry(long sequence, FileSystemEntry item)
        {
            Sequence = sequence;
            Item = item;
        }
        public long Sequence { get; }
        public FileSystemEntry Item { get; }
        public string Name => Item.Name;
        public long? SizeBytes => Item.SizeBytes;
        public string DisplaySize => Item.DisplaySize;
        public string Type => Item.Type;
        public string FullPath => Item.FullPath;
    }

    private sealed class StackViewEntryComparer : System.Collections.IComparer
    {
        private readonly string _propertyName;
        private readonly int _direction;
        public StackViewEntryComparer(string propertyName, ListSortDirection direction)
        {
            _propertyName = propertyName;
            _direction = direction == ListSortDirection.Ascending ? 1 : -1;
        }
        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is not StackViewEntry left) return -1;
            if (y is not StackViewEntry right) return 1;
            var result = _propertyName switch
            {
                nameof(StackViewEntry.Sequence) => left.Sequence.CompareTo(right.Sequence),
                nameof(StackViewEntry.SizeBytes) => Nullable.Compare(left.SizeBytes, right.SizeBytes),
                nameof(StackViewEntry.Type) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Type, right.Type),
                nameof(StackViewEntry.FullPath) => StringComparer.CurrentCultureIgnoreCase.Compare(left.FullPath, right.FullPath),
                _ => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name)
            };
            result *= _direction;
            return result != 0 ? result : left.Sequence.CompareTo(right.Sequence);
        }
    }

    private sealed class FileSystemEntryComparer : System.Collections.IComparer
    {
        private readonly string _propertyName;
        private readonly int _direction;

        public FileSystemEntryComparer(string propertyName, ListSortDirection direction)
        {
            _propertyName = propertyName;
            _direction = direction == ListSortDirection.Ascending ? 1 : -1;
        }

        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is not FileSystemEntry left) return -1;
            if (y is not FileSystemEntry right) return 1;
            if (left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;

            var result = _propertyName switch
            {
                nameof(FileSystemEntry.SizeBytes) => Nullable.Compare(left.SizeBytes, right.SizeBytes),
                nameof(FileSystemEntry.Type) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Type, right.Type),
                nameof(FileSystemEntry.Modified) => Nullable.Compare(left.Modified, right.Modified),
                nameof(FileSystemEntry.Created) => Nullable.Compare(left.Created, right.Created),
                _ => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name)
            };

            result *= _direction;
            return result != 0 ? result : StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
        }
    }

    private sealed class DriveEntry
    {
        public DriveEntry(string fullPath, string type, long? totalSize, long? availableSpace)
        {
            FullPath = fullPath;
            Name = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Type = type;
            DisplayTotalSize = totalSize.HasValue ? FileSystemEntry.FormatBytes(totalSize.Value) : "—";
            DisplayAvailableSpace = availableSpace.HasValue ? FileSystemEntry.FormatBytes(availableSpace.Value) : "—";
        }
        public string Name { get; }
        public string FullPath { get; }
        public string Type { get; }
        public string DisplayTotalSize { get; }
        public string DisplayAvailableSpace { get; }
    }

    private sealed class BreadcrumbSegment
    {
        public BreadcrumbSegment(string displayName, string fullPath, bool isFirst)
        {
            DisplayName = displayName;
            FullPath = fullPath;
            SeparatorVisibility = isFirst ? Visibility.Collapsed : Visibility.Visible;
        }

        public string DisplayName { get; }
        public string FullPath { get; }
        public Visibility SeparatorVisibility { get; }
    }
}
