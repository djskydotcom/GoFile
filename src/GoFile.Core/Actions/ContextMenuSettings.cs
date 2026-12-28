namespace GoFile.Core.Actions;

public sealed record MenuActionSetting(string Id, bool Enabled, string Group);

public static class ContextMenuSettings
{
    public static IReadOnlyList<MenuActionSetting> Merge(
        IEnumerable<ActionDefinition> actions, IReadOnlyList<MenuActionSetting> saved)
    {
        var result = saved.ToList();
        var known = result.Select(setting => setting.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var action in actions)
            if (known.Add(action.Id)) result.Add(new(action.Id, true, ""));
        return result;
    }

    public static IEnumerable<(ActionDefinition Action, string Group)> VisibleActions(
        IEnumerable<ActionDefinition> actions, IReadOnlyList<MenuActionSetting> settings, ActionContext context)
    {
        var definitions = actions.ToDictionary(action => action.Id, StringComparer.Ordinal);
        foreach (var setting in Merge(definitions.Values, settings))
            if (setting.Enabled && definitions.TryGetValue(setting.Id, out var action) && action.IsVisible(context))
                yield return (action, setting.Group);
    }
}
