using System.Diagnostics;
using GoFile.Core.Actions;

namespace GoFile.Windows.Services;

public static class CustomToolLauncher
{
    public static ProcessStartInfo CreateStartInfo(CustomTool tool, ActionContext context)
    {
        tool.Validate();
        if (!tool.CanRun(context)) throw new InvalidOperationException("The selected items are not supported by this tool.");
        var start = new ProcessStartInfo
        {
            FileName = tool.Executable,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(tool.Executable)!
        };
        foreach (var argument in tool.Arguments)
        {
            if (argument is "{path}" or "{paths}")
                foreach (var target in context.TargetItems) start.ArgumentList.Add(target.FullPath);
            else
                start.ArgumentList.Add(argument);
        }
        return start;
    }
}
