using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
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
using GoFile.Core.Services;
using GoFile.Windows.Services;

namespace GoFile.App;

public partial class MainWindow : Window
{
    private const int DirectoryBatchSize = 64;
    private const string PrototypeNumber = "0005";
    private const int RevisionNumber = 30;
    private const string StartLocation = "gofile://start";

    private readonly WindowsDirectoryEnumerator _enumerator = new();
    private readonly FileStackService _stack = new();
    private readonly ObservableCollection<FileSystemEntry> _items = new();
    private readonly ObservableCollection<DriveEntry> _drives = new();
    private readonly ICollectionView _fileView;
    private readonly ICollectionView _driveView;
    private readonly ObservableCollection<StackViewEntry> _stackViewItems = new();
    private readonly ICollectionView _stackView;
    private readonly Dictionary<string, long> _stackSequenceByPath = new(StringComparer.OrdinalIgnoreCase);
    private long _nextStackSequence = 1;
    private string _stackSortProperty = nameof(StackViewEntry.Sequence);
    private ListSortDirection _stackSortDirection = ListSortDirection.Ascending;
    private readonly ObservableCollection<BreadcrumbSegment> _breadcrumbSegments = new();
    private readonly Stack<string> _backHistory = new();
    private readonly Stack<string> _forwardHistory = new();

    private CancellationTokenSource? _navigationCts;
    private CancellationTokenSource? _breadcrumbMenuCts;
    private string? _currentPath;
    private FileSystemEntry? _contextTargetItem;
    private List<string> _pendingFileOperationPaths = new();
    private bool _pendingFileOperationIsCut;
    private long _navigationGeneration;
    private string _sortProperty = nameof(FileSystemEntry.Name);
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    public MainWindow()
    {
        InitializeComponent();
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

        UpdateStackStatus();
        UpdateSortHeaders();

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        WindowThemeService.ApplyGoFileTheme(new WindowInteropHelper(this).Handle);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await NavigateAsync(PathBox.Text, addToHistory: false);
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _navigationCts?.Cancel();
        _navigationCts?.Dispose();
        _breadcrumbMenuCts?.Cancel();
        _breadcrumbMenuCts?.Dispose();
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
                    _items.Add(item);
                }

                _fileView.Refresh();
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
        var token = _breadcrumbMenuCts.Token;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Loading folders…", IsEnabled = false });
        button.ContextMenu = menu;
        menu.IsOpen = true;

        try
        {
            var siblings = new List<string>();
            await foreach (var sibling in _enumerator.EnumerateChildDirectoriesAsync(parentPath, token)) siblings.Add(sibling);
            token.ThrowIfCancellationRequested();
            siblings.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(GetLeafName(a), GetLeafName(b)));
            menu.Items.Clear();

            if (siblings.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = "No sibling folders", IsEnabled = false });
                return;
            }

            foreach (var sibling in siblings)
            {
                var item = new MenuItem { Header = GetLeafName(sibling), Tag = sibling, IsCheckable = true, IsChecked = PathsEqual(sibling, segmentPath) };
                item.Click += BreadcrumbSibling_Click;
                menu.Items.Add(item);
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
        !IsStartPath(_currentPath) &&
        !string.IsNullOrWhiteSpace(_currentPath) &&
        Directory.Exists(_currentPath);

    private static void OpenWithWindows(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // The caller reports operation failures through StatusText where relevant.
        }
    }

    private void OpenSelection_Click(object sender, RoutedEventArgs e)
    {
        if (IsStartPath(_currentPath)) return;
        if (FileList.SelectedItem is not FileSystemEntry item) return;
        if (item.IsDirectory) _ = NavigateAsync(item.FullPath);
        else OpenWithWindows(item.FullPath);
    }

    private void CopySelection_Click(object sender, RoutedEventArgs e) => CopyOrCutSelection(cut: false);
    private void CutSelection_Click(object sender, RoutedEventArgs e) => CopyOrCutSelection(cut: true);
    private async void PasteHere_Click(object sender, RoutedEventArgs e) => await PasteHereAsync();
    private async void RenameSelection_Click(object sender, RoutedEventArgs e) => await RenameSelectionAsync();
    private async void DeleteSelection_Click(object sender, RoutedEventArgs e) => await DeleteSelectionAsync();
    private async void CopyStackHere_Click(object sender, RoutedEventArgs e) => await CopyStackHereAsync();

    private void CopyOrCutSelection(bool cut)
    {
        if (IsStartPath(_currentPath)) return;
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;
        _pendingFileOperationPaths = selected.Select(item => item.FullPath).ToList();
        _pendingFileOperationIsCut = cut;
        try
        {
            var files = new StringCollection();
            files.AddRange(_pendingFileOperationPaths.ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            var effect = new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5));
            data.SetData("Preferred DropEffect", effect);
            Clipboard.SetDataObject(data, true);
        }
        catch { }
        StatusText.Text = selected.Count == 1 ? (cut ? "Cut 1 item" : "Copied 1 item") : (cut ? $"Cut {selected.Count:N0} items" : $"Copied {selected.Count:N0} items");
    }

    private async Task PasteHereAsync()
    {
        if (!CanOperateOnCurrentFolder) return;
        List<string> sourcePaths;
        bool move;
        if (_pendingFileOperationPaths.Count > 0)
        {
            sourcePaths = _pendingFileOperationPaths.Where(PathExists).ToList();
            move = _pendingFileOperationIsCut;
        }
        else
        {
            if (!Clipboard.ContainsFileDropList()) return;
            sourcePaths = Clipboard.GetFileDropList().Cast<string>().Where(PathExists).ToList();
            move = ClipboardRequestsMove();
        }
        if (sourcePaths.Count == 0) return;
        var destination = _currentPath!;
        StatusText.Text = move ? "Moving…" : "Copying…";
        try
        {
            await Task.Run(() =>
            {
                foreach (var source in sourcePaths)
                {
                    var desiredTarget = Path.Combine(destination, GetLeafName(source));
                    if (move && PathsEqual(source, desiredTarget)) continue;
                    var target = GetAvailablePasteTarget(desiredTarget);
                    if (move) MovePath(source, target); else CopyPath(source, target);
                }
            });
            if (move)
            {
                _pendingFileOperationPaths.Clear();
                _pendingFileOperationIsCut = false;
            }
            StatusText.Text = move ? $"Moved {sourcePaths.Count:N0} item(s)" : $"Pasted {sourcePaths.Count:N0} item(s)";
            await RefreshAsync();
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string GetAvailablePasteTarget(string desiredTarget)
    {
        if (!File.Exists(desiredTarget) && !Directory.Exists(desiredTarget)) return desiredTarget;
        var directory = Path.GetDirectoryName(desiredTarget) ?? string.Empty;
        var isDirectory = Directory.Exists(desiredTarget);
        var fileName = Path.GetFileName(desiredTarget);
        var extension = isDirectory ? string.Empty : Path.GetExtension(fileName);
        var stem = isDirectory ? fileName : Path.GetFileNameWithoutExtension(fileName);
        for (var number = 1; ; number++)
        {
            var candidate = Path.Combine(directory, $"{stem}-{number}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    private static bool ClipboardRequestsMove()
    {
        try
        {
            if (Clipboard.GetData("Preferred DropEffect") is MemoryStream stream)
            {
                stream.Position = 0;
                var buffer = new byte[4];
                if (stream.Read(buffer, 0, buffer.Length) == 4)
                    return BitConverter.ToInt32(buffer, 0) == 2;
            }
        }
        catch { }
        return false;
    }

    private async Task RenameSelectionAsync()
    {
        if (!CanOperateOnCurrentFolder) return;
        var selected = GetSelectedFileItems();
        if (selected.Count != 1) return;

        var item = selected[0];
        var newName = Interaction.InputBox("New name:", "Rename", item.Name).Trim();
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
            EnsureTargetDoesNotExist(target);
            await Task.Run(() => MovePath(item.FullPath, target));
            StatusText.Text = $"Renamed to {newName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private async Task DeleteSelectionAsync()
    {
        if (!CanOperateOnCurrentFolder) return;
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;

        var result = MessageBox.Show(
            this,
            selected.Count == 1
                ? $"Move '{selected[0].Name}' to the Recycle Bin?"
                : $"Move {selected.Count:N0} selected items to the Recycle Bin?",
            "GoFile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            await Task.Run(() =>
            {
                foreach (var item in selected)
                {
                    if (item.IsDirectory)
                        VBFileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    else
                        VBFileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
            });

            StatusText.Text = selected.Count == 1 ? "Moved 1 item to Recycle Bin" : $"Moved {selected.Count:N0} items to Recycle Bin";
            await RefreshAsync();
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
        StatusText.Text = $"Copying Stack · {entries.Count:N0} item(s)…";

        try
        {
            await Task.Run(() =>
            {
                foreach (var entry in entries)
                {
                    var target = Path.Combine(destination, GetLeafName(entry.FullPath));
                    if (PathsEqual(entry.FullPath, target)) continue;
                    EnsureTargetDoesNotExist(target);
                    CopyPath(entry.FullPath, target);
                }
            });

            StatusText.Text = $"Copied Stack · {entries.Count:N0} item(s)";
            await RefreshAsync();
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

    private static void CopyPath(string source, string target)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, target);
            return;
        }
        File.Copy(source, target, overwrite: false);
    }

    private static void MovePath(string source, string target)
    {
        if (Directory.Exists(source))
        {
            try { Directory.Move(source, target); }
            catch (IOException)
            {
                CopyDirectory(source, target);
                Directory.Delete(source, recursive: true);
            }
            return;
        }

        try { File.Move(source, target); }
        catch (IOException)
        {
            File.Copy(source, target, overwrite: false);
            File.Delete(source);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }

    private IReadOnlyList<FileSystemEntry> GetSelectedFileItems() => FileList.SelectedItems.OfType<FileSystemEntry>().ToList();

    private void AddSelectedItemsToStack()
    {
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;
        var added = selected.Count(item => _stack.Add(item));
        FileList.Items.Refresh();
        UpdateStackStatus();
        FileList.UnselectAll();
        UpdateSelectionStatus();
        FileList.Focus();
        StatusText.Text = added switch { 0 => "Selected items are already in Stack", 1 => "Added 1 item to Stack", _ => $"Added {added:N0} items to Stack" };
    }

    private void RemoveSelectedItemsFromStack()
    {
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;
        var removed = selected.Count(item => _stack.Remove(item.FullPath));
        FileList.Items.Refresh();
        UpdateStackStatus();
        FileList.UnselectAll();
        UpdateSelectionStatus();
        FileList.Focus();
        StatusText.Text = removed switch { 0 => "Selected items are not in Stack", 1 => "Removed 1 item from Stack", _ => $"Removed {removed:N0} items from Stack" };
    }

    private void SyncStackView()
    {
        var livePaths = new HashSet<string>(_stack.Items.Select(item => item.FullPath), StringComparer.OrdinalIgnoreCase);
        foreach (var stalePath in _stackSequenceByPath.Keys.Where(path => !livePaths.Contains(path)).ToList())
            _stackSequenceByPath.Remove(stalePath);

        _stackViewItems.Clear();
        foreach (var item in _stack.Items)
        {
            if (!_stackSequenceByPath.TryGetValue(item.FullPath, out var sequence))
            {
                sequence = _nextStackSequence++;
                _stackSequenceByPath[item.FullPath] = sequence;
            }
            _stackViewItems.Add(new StackViewEntry(sequence, item));
        }
        ApplyStackSort();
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
        SyncStackView();
        var size = FileSystemEntry.FormatBytes(_stack.TotalKnownBytes);
        StackButton.Content = _stack.Count == 0 ? "Stack: 0" : $"Stack: {_stack.Count:N0} · {size}";
        StackHeadingText.Text = _stack.Count == 0 ? "Stack" : $"Stack · {_stack.Count:N0} items · {size}";
    }

    private void UpdateSelectionStatus()
    {
        var count = FileList.SelectedItems.Count;
        SelectionStatusText.Text = count == 1 ? "1 selected" : $"{count:N0} selected";
    }

    private void AddSelectionToStack_Click(object sender, RoutedEventArgs e)
    {
        if (_contextTargetItem is not null)
        {
            var added = _stack.Add(_contextTargetItem);
            FileList.Items.Refresh();
            UpdateStackStatus();
            StatusText.Text = added ? "Added 1 item to Stack" : "Selected item is already in Stack";
            _contextTargetItem = null;
            FileList.UnselectAll();
            UpdateSelectionStatus();
            FileList.Focus();
            return;
        }

        AddSelectedItemsToStack();
    }

    private void RemoveSelectionFromStack_Click(object sender, RoutedEventArgs e)
    {
        if (_contextTargetItem is not null)
        {
            var removed = _stack.Remove(_contextTargetItem.FullPath);
            FileList.Items.Refresh();
            UpdateStackStatus();
            StatusText.Text = removed ? "Removed 1 item from Stack" : "Selected item is not in Stack";
            _contextTargetItem = null;
            FileList.UnselectAll();
            UpdateSelectionStatus();
            FileList.Focus();
            return;
        }

        RemoveSelectedItemsFromStack();
    }
    private void StackButton_Click(object sender, RoutedEventArgs e) => StackPanelBorder.Visibility = StackPanelBorder.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void CloseStack_Click(object sender, RoutedEventArgs e)
    {
        StackPanelBorder.Visibility = Visibility.Collapsed;
        FileList.Focus();
    }

    private void RemoveSelectedStackItems_Click(object sender, RoutedEventArgs e)
    {
        var selected = StackList.SelectedItems.OfType<StackViewEntry>().ToList();
        if (selected.Count == 0) return;
        foreach (var item in selected) _stack.Remove(item.FullPath);
        FileList.Items.Refresh();
        UpdateStackStatus();
        StatusText.Text = selected.Count == 1 ? "Removed 1 item from Stack" : $"Removed {selected.Count:N0} items from Stack";
    }

    private void ClearStack_Click(object sender, RoutedEventArgs e)
    {
        if (_stack.Count == 0) return;
        var count = _stack.Count;
        _stack.Clear();
        _stackSequenceByPath.Clear();
        _nextStackSequence = 1;
        _stackSortProperty = nameof(StackViewEntry.Sequence);
        _stackSortDirection = ListSortDirection.Ascending;
        FileList.Items.Refresh();
        UpdateStackStatus();
        StatusText.Text = count == 1 ? "Cleared 1 item from Stack" : $"Cleared {count:N0} items from Stack";
    }

    private void CopyStackPaths_Click(object sender, RoutedEventArgs e)
    {
        if (_stack.Count == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, _stack.Items.Select(item => item.FullPath)));
        StatusText.Text = _stack.Count == 1 ? "Copied 1 Stack path" : $"Copied {_stack.Count:N0} Stack paths";
    }

    private void CopySelectedPaths_Click(object sender, RoutedEventArgs e) => CopySelectedPaths();

    private void CopySelectedPaths()
    {
        var selected = GetSelectedFileItems();
        if (selected.Count == 0) return;
        Clipboard.SetText(string.Join(Environment.NewLine, selected.Select(item => item.FullPath)));
        StatusText.Text = selected.Count == 1 ? "Copied 1 path" : $"Copied {selected.Count:N0} paths";
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionStatus();

    private void FileList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;

        var row = FindVisualParent<ListViewItem>(source);
        if (row?.DataContext is not FileSystemEntry item) return;

        // Store the exact row that opened the browser context menu. Context-menu
        // Stack actions use this item directly instead of SelectedItems, so Stack
        // membership can never accidentally widen the action scope.
        _contextTargetItem = item;

        FileList.UnselectAll();
        row.IsSelected = true;
    }


    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var textEntryActive = PathBox.Visibility == Visibility.Visible || FilterBox.IsKeyboardFocusWithin;

        if (!textEntryActive && !IsStartPath(_currentPath))
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true; CopyOrCutSelection(cut: false); return;
            }
            if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true; CopyOrCutSelection(cut: true); return;
            }
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true; await PasteHereAsync(); return;
            }
            if (e.Key == Key.F2)
            {
                e.Handled = true; await RenameSelectionAsync(); return;
            }
            if (e.Key == Key.Delete)
            {
                e.Handled = true; await DeleteSelectionAsync(); return;
            }
        }

        if (e.Key == Key.Space && PathBox.Visibility != Visibility.Visible && FileList.IsKeyboardFocusWithin)
        {
            e.Handled = true; AddSelectedItemsToStack(); return;
        }
        if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && PathBox.Visibility != Visibility.Visible)
        {
            e.Handled = true; CopySelectedPaths(); return;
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
