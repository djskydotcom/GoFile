using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GoFile.Core.Models;
using GoFile.Core.Services;
using GoFile.Windows.Services;

namespace GoFile.App;

public partial class BatchRenameWindow : Window
{
    private readonly IReadOnlyList<FileSystemEntry> _items;
    private readonly IReadOnlyList<string> _stackPaths;
    private readonly BatchRenameService _service;
    private readonly ObservableCollection<RuleView> _rules = [];
    private CancellationTokenSource? _previewCancellation;
    private IReadOnlyList<BatchRenamePreview> _preview = [];
    private bool _updating;
    private bool _ready;
    private bool _applying;

    public event EventHandler? OperationStarting;
    public IReadOnlyList<BatchRenameResult> Results { get; private set; } = [];

    public BatchRenameWindow(IReadOnlyList<FileSystemEntry> items, IReadOnlyList<string> stackPaths,
        BatchRenameService service, string scope)
    {
        InitializeComponent();
        _items = items.Select(item => new FileSystemEntry(item.Name, item.FullPath, item.IsDirectory,
            item.SizeBytes, item.Modified, item.Created)).ToArray();
        _stackPaths = stackPaths.ToArray();
        _service = service;
        ScopeText.Text = $"{scope}: {_items.Count:N0} item(s) · filenames only · preview does not change files";
        OperationBox.ItemsSource = Enum.GetValues<RenameOperation>().Select(operation => new OperationOption(operation, Label(operation))).ToArray();
        RulesList.ItemsSource = _rules;
        _rules.Add(new(new(RenameOperation.Prefix, "", "", 1, 1, 3)));
        _ready = true;
        RulesList.SelectedIndex = 0;
        Closing += OnClosing;
        Closed += (_, _) => _previewCancellation?.Cancel();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_applying) e.Cancel = true;
    }

    private void RulesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _updating || RulesList.SelectedItem is not RuleView selected) return;
        _updating = true;
        OperationBox.SelectedValue = selected.Rule.Operation;
        ValueBox.Text = selected.Rule.Value;
        ReplacementBox.Text = selected.Rule.Replacement;
        StartBox.Text = selected.Rule.Start.ToString(CultureInfo.InvariantCulture);
        StepBox.Text = selected.Rule.Step.ToString(CultureInfo.InvariantCulture);
        DigitsBox.Text = selected.Rule.Digits.ToString(CultureInfo.InvariantCulture);
        HelpText.Text = Describe(selected.Rule.Operation);
        SetEditorAvailability(selected.Rule.Operation);
        _updating = false;
        SchedulePreview();
    }

    private void EditorChanged(object sender, SelectionChangedEventArgs e) => UpdateRule();
    private void EditorTextChanged(object sender, TextChangedEventArgs e) => UpdateRule();

    private void UpdateRule()
    {
        if (!_ready || _updating || RulesList.SelectedIndex < 0 || OperationBox.SelectedValue is not RenameOperation operation) return;
        HelpText.Text = Describe(operation);
        var (usesStart, usesStep, usesDigits) = SetEditorAvailability(operation);
        var startValid = long.TryParse(StartBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start);
        var stepValid = long.TryParse(StepBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var step);
        var digitsValid = int.TryParse(DigitsBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var digits);
        if ((usesStart && !startValid) || (usesStep && !stepValid) || (usesDigits && !digitsValid))
        {
            _previewCancellation?.Cancel();
            _preview = [];
            PreviewList.ItemsSource = null;
            ApplyButton.IsEnabled = false;
            PreviewStatus.Text = "Start, increment and digits must be whole numbers.";
            return;
        }
        if (!startValid) start = 1;
        if (!stepValid) step = 1;
        if (!digitsValid) digits = 3;
        var index = RulesList.SelectedIndex;
        _updating = true;
        _rules[index] = new(new(operation, ValueBox.Text, ReplacementBox.Text, start, step, digits));
        RulesList.SelectedIndex = index;
        _updating = false;
        SchedulePreview();
    }

    private (bool Start, bool Step, bool Digits) SetEditorAvailability(RenameOperation operation)
    {
        var usesStart = operation is RenameOperation.Number or RenameOperation.ReplaceNumber or RenameOperation.Insert or
            RenameOperation.Wildcard or RenameOperation.AddToNumber or RenameOperation.Template;
        var usesStep = operation is RenameOperation.Number or RenameOperation.Letters or RenameOperation.ReplaceNumber or
            RenameOperation.Wildcard or RenameOperation.Template;
        var usesDigits = operation is RenameOperation.Number or RenameOperation.ReplaceNumber or RenameOperation.Template;
        ValueBox.IsEnabled = operation is not (RenameOperation.Number or RenameOperation.ReplaceNumber or RenameOperation.Uppercase or
            RenameOperation.Lowercase or RenameOperation.TitleCase or RenameOperation.AddToNumber);
        ReplacementBox.IsEnabled = operation is RenameOperation.FindReplace or RenameOperation.Number or RenameOperation.Letters or
            RenameOperation.RegexReplace or RenameOperation.DatePrefix or RenameOperation.Wildcard;
        StartBox.IsEnabled = usesStart;
        StepBox.IsEnabled = usesStep;
        DigitsBox.IsEnabled = usesDigits;
        return (usesStart, usesStep, usesDigits);
    }

    private async void SchedulePreview()
    {
        _previewCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        var rules = _rules.Select(item => item.Rule).ToArray();
        _preview = [];
        ApplyButton.IsEnabled = false;
        PreviewStatus.Text = "Checking preview...";
        try
        {
            await Task.Delay(250, cancellation.Token);
            var preview = await Task.Run(() => _service.Preview(_items, rules, _stackPaths, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested || !ReferenceEquals(_previewCancellation, cancellation)) return;
            _preview = preview;
            PreviewList.ItemsSource = preview;
            var errors = preview.Count(item => item.Status == RenamePreviewStatus.Invalid);
            var ready = preview.Count(item => item.Status == RenamePreviewStatus.Ready);
            PreviewStatus.Text = $"{ready:N0} ready · {errors:N0} errors · {preview.Count - ready - errors:N0} unchanged or skipped";
            ApplyButton.IsEnabled = errors == 0 && ready > 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null;
            cancellation.Dispose();
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        _rules.Add(new(new(RenameOperation.Prefix, "", "", 1, 1, 3)));
        RulesList.SelectedIndex = _rules.Count - 1;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var index = RulesList.SelectedIndex;
        if (index < 0) return;
        _rules.RemoveAt(index);
        if (_rules.Count > 0) RulesList.SelectedIndex = Math.Min(index, _rules.Count - 1);
        else SchedulePreview();
    }

    private void Up_Click(object sender, RoutedEventArgs e) => MoveRule(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => MoveRule(1);

    private void MoveRule(int direction)
    {
        var index = RulesList.SelectedIndex;
        var target = index + direction;
        if (index < 0 || target < 0 || target >= _rules.Count) return;
        _rules.Move(index, target);
        RulesList.SelectedIndex = target;
        SchedulePreview();
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var preview = _preview;
        var ready = preview.Where(item => item.Status == RenamePreviewStatus.Ready).ToList();
        if (ready.Count == 0 || preview.Any(item => item.Status == RenamePreviewStatus.Invalid)) return;
        var confirm = CreateConfirmation(ready);
        if (confirm.ShowDialog() != true) return;
        _applying = true;
        IsEnabled = false;
        OperationStarting?.Invoke(this, EventArgs.Empty);
        try
        {
            Results = await Task.Run(() => _service.Execute(preview));
            _applying = false;
            DialogResult = true;
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "Batch rename", MessageBoxButton.OK, MessageBoxImage.Warning);
            SchedulePreview();
        }
        finally
        {
            _applying = false;
            IsEnabled = true;
        }
    }

    private Window CreateConfirmation(IReadOnlyList<BatchRenamePreview> ready)
    {
        var confirm = new Window
        {
            Owner = this, Title = "Confirm batch rename", Width = 700, Height = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        confirm.Resources.MergedDictionaries.Add(Resources);
        confirm.SetResourceReference(BackgroundProperty, "WindowBackground");
        confirm.SetResourceReference(ForegroundProperty, "TextPrimary");
        var panel = new DockPanel { Margin = new Thickness(12) };
        var heading = new TextBlock { Text = $"Rename {ready.Count:N0} file(s)?", Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var apply = new Button { Content = "Rename", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 4, 8, 4) };
        apply.Click += (_, _) => confirm.DialogResult = true;
        buttons.Children.Add(apply);
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Padding = new Thickness(8, 4, 8, 4) });
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        panel.Children.Add(new TextBox
        {
            Text = string.Join(Environment.NewLine + Environment.NewLine, ready.Select(item => $"{item.Item.FullPath}{Environment.NewLine}  -> {item.Destination}")),
            IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        confirm.Content = panel;
        return confirm;
    }

    private static string Describe(RenameOperation operation) => operation switch
    {
        RenameOperation.FindReplace => "Replace literal text, ignoring case. The extension stays unchanged.",
        RenameOperation.Prefix or RenameOperation.Suffix => "Value is the text to add before or after the name.",
        RenameOperation.Number => "Append a number. Replacement is the separator; set start, increment and digits.",
        RenameOperation.Letters => "Value is the first letter (A, Z, AA); replacement is the separator and increment controls the step.",
        RenameOperation.ReplaceNumber => "Replace the last number in the name with the configured sequence.",
        RenameOperation.RemoveText => "Remove all occurrences of Value, ignoring case.",
        RenameOperation.Insert => "Insert Value at the zero-based position in Start.",
        RenameOperation.ReplaceSpaces => "Replace spaces with Value (leave empty to remove them).",
        RenameOperation.Trim => "Trim characters in Value from both ends; leave empty to trim whitespace.",
        RenameOperation.RegexReplace => "Value is a .NET regular expression; replacement supports capture groups such as $1.",
        RenameOperation.DatePrefix => "Value is a creation-date format (default yyyy-MM-dd); replacement is the separator.",
        RenameOperation.Extension => "Value is the new extension without a dot; leave empty to remove it.",
        RenameOperation.Wildcard => "Value matches the full filename using * and ?; replacement can use ### for a padded counter.",
        RenameOperation.OnlyContains or RenameOperation.OnlyEndsWith => "Only matching names continue through the remaining operations.",
        RenameOperation.AddToNumber => "Add the Start offset to the last number, keeping its original padding.",
        RenameOperation.Template => "Tokens: {name}, {ext}, {counter}, {created:yyyyMMdd}, {parent}. Put {ext} at the end.",
        _ => "Change the name's letter case without changing the extension."
    };

    private static string Label(RenameOperation operation) => operation switch
    {
        RenameOperation.FindReplace => "Find & replace",
        RenameOperation.Prefix => "Add prefix",
        RenameOperation.Suffix => "Add suffix",
        RenameOperation.Number => "Sequential numbers",
        RenameOperation.Letters => "Sequential letters",
        RenameOperation.ReplaceNumber => "Replace last number",
        RenameOperation.RemoveText => "Remove text",
        RenameOperation.Insert => "Insert at position",
        RenameOperation.Uppercase => "Uppercase",
        RenameOperation.Lowercase => "Lowercase",
        RenameOperation.TitleCase => "Title case",
        RenameOperation.ReplaceSpaces => "Replace spaces",
        RenameOperation.Trim => "Trim characters",
        RenameOperation.RegexReplace => "Regex replace",
        RenameOperation.DatePrefix => "Add creation date",
        RenameOperation.Extension => "Change extension",
        RenameOperation.Wildcard => "Wildcard pattern",
        RenameOperation.OnlyContains => "Only if name contains",
        RenameOperation.OnlyEndsWith => "Only if name ends with",
        RenameOperation.AddToNumber => "Add to last number",
        RenameOperation.Template => "Name template",
        _ => operation.ToString()
    };

    private sealed record OperationOption(RenameOperation Operation, string Label);
    private sealed record RuleView(RenameRule Rule)
    {
        public string Display => Label(Rule.Operation) +
            (string.IsNullOrEmpty(Rule.Value) ? "" : $": {Rule.Value}");
    }
}
