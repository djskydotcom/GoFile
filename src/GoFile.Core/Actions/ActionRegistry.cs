namespace GoFile.Core.Actions;

public sealed record ActionDefinition(
    string Id,
    string Label,
    string? Gesture,
    ActionSource Sources,
    int MinimumTargets,
    int? MaximumTargets,
    Func<ActionContext, Task> Execute,
    Func<ActionContext, bool>? IsAvailable = null)
{
    public bool IsVisible(ActionContext context) => (Sources & context.Source) != 0;

    public bool CanExecute(ActionContext context) =>
        IsVisible(context) &&
        context.TargetItems.Count >= MinimumTargets &&
        (MaximumTargets is null || context.TargetItems.Count <= MaximumTargets) &&
        (IsAvailable?.Invoke(context) ?? true);
}

public sealed class ActionRegistry
{
    private readonly List<ActionDefinition> _actions = [];
    private readonly Dictionary<string, ActionDefinition> _byId = new(StringComparer.Ordinal);

    public IReadOnlyList<ActionDefinition> Actions => _actions.AsReadOnly();

    public void Register(ActionDefinition action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (string.IsNullOrWhiteSpace(action.Id))
            throw new ArgumentException("An action needs an ID.", nameof(action));
        if (action.Sources == 0 || (action.Sources & ~(ActionSource.Browser | ActionSource.Stack | ActionSource.Background)) != 0)
            throw new ArgumentException("Invalid action sources.", nameof(action));
        ArgumentNullException.ThrowIfNull(action.Execute);
        if (action.MinimumTargets < 0 ||
            (action.MaximumTargets is not null && action.MaximumTargets < action.MinimumTargets))
            throw new ArgumentException("Invalid action target limits.", nameof(action));
        if (!_byId.TryAdd(action.Id, action))
            throw new ArgumentException($"Action '{action.Id}' is already registered.", nameof(action));
        _actions.Add(action);
    }

    public async Task ExecuteAsync(string id, ActionContext context)
    {
        if (!_byId.TryGetValue(id, out var action))
            throw new KeyNotFoundException($"Action '{id}' is not registered.");
        if (!action.CanExecute(context))
            throw new InvalidOperationException($"Action '{id}' is unavailable for this context.");
        await action.Execute(context);
    }

    public bool Unregister(string id)
    {
        if (!_byId.Remove(id, out var action)) return false;
        _actions.Remove(action);
        return true;
    }
}
