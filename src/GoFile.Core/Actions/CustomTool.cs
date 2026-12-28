namespace GoFile.Core.Actions;

public sealed record CustomTool(
    string Id,
    string Name,
    string Executable,
    IReadOnlyList<string> Arguments,
    bool SupportsFiles,
    bool SupportsFolders,
    bool SupportsMultiple)
{
    public string ActionId => $"tool:{Id}";

    public void Validate()
    {
        if (!Guid.TryParseExact(Id, "N", out _) || string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsControl))
            throw new ArgumentException("A tool needs a valid ID and a name.");
        if (string.IsNullOrWhiteSpace(Executable) || Executable.Any(char.IsControl) || !Path.IsPathFullyQualified(Executable) ||
            !string.Equals(Path.GetExtension(Executable), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a full path to an .exe file.");
        string[] interpreters =
        [
            "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe",
            "bash.exe", "sh.exe", "python.exe", "pythonw.exe", "node.exe", "dotnet.exe"
        ];
        if (interpreters.Contains(Path.GetFileName(Executable), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Shells and script interpreters are not supported as custom tools.");
        if (!SupportsFiles && !SupportsFolders)
            throw new ArgumentException("Choose files, folders, or both.");
        if (Arguments is null || Arguments.Any(argument => argument is null || argument.Any(char.IsControl)))
            throw new ArgumentException("Tool arguments are invalid.");
        var placeholder = SupportsMultiple ? "{paths}" : "{path}";
        if (Arguments.Count(argument => string.Equals(argument, placeholder, StringComparison.Ordinal)) != 1 ||
            Arguments.Any(argument =>
                (argument.Contains("{path}", StringComparison.Ordinal) && argument != "{path}") ||
                (argument.Contains("{paths}", StringComparison.Ordinal) && argument != "{paths}") ||
                (SupportsMultiple && argument == "{path}") || (!SupportsMultiple && argument == "{paths}")))
            throw new ArgumentException($"Put {placeholder} on exactly one argument line; use the placeholder for the selected target mode.");
    }

    public bool CanRun(ActionContext context) =>
        context.Source is ActionSource.Browser or ActionSource.Stack &&
        context.TargetItems.Count > 0 &&
        (SupportsMultiple || context.TargetItems.Count == 1) &&
        context.TargetItems.All(item => item.IsDirectory ? SupportsFolders : SupportsFiles);
}
