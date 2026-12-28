using GoFile.Core.Actions;
using GoFile.Core.Models;
using GoFile.Windows.Services;
using System.Diagnostics;
using System.IO;

namespace GoFile.Windows.Tests;

public sealed class CustomToolTests
{
    private static FileSystemEntry FileItem(string path) => new("item", path, false, 1, null, null);
    private static FileSystemEntry FolderItem(string path) => new("folder", path, true, null, null, null);

    [Fact]
    public void ArgumentsArePassedSeparatelyAndUseTheCapturedTargets()
    {
        var a = FileItem(@"C:\test\name with spaces.txt");
        var b = FileItem(@"C:\test\other & special.txt");
        var c = FileItem(@"C:\test\outside.txt");
        var context = ActionContext.Resolve(ActionSource.Stack, c, [a, b], @"C:\test");
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Tool", @"C:\Tools\app.exe",
            ["--fixed=value with spaces", "{paths}", "--end"], true, false, true);

        var start = CustomToolLauncher.CreateStartInfo(tool, context);

        Assert.False(start.UseShellExecute);
        Assert.Equal(new[] { "--fixed=value with spaces", c.FullPath, "--end" }, start.ArgumentList);
        var selectedContext = ActionContext.Resolve(ActionSource.Stack, b, [a, b], @"C:\test");
        Assert.Equal(new[] { "--fixed=value with spaces", a.FullPath, b.FullPath, "--end" },
            CustomToolLauncher.CreateStartInfo(tool, selectedContext).ArgumentList);
    }

    [Fact]
    public void ToolEnforcesTypeAndCardinalityForBrowserAndStack()
    {
        var file = FileItem(@"C:\test\file.txt");
        var folder = FolderItem(@"C:\test\folder");
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Editor", @"C:\Tools\editor.exe",
            ["{path}"], true, false, false);
        Assert.True(tool.CanRun(ActionContext.Resolve(ActionSource.Browser, file, [file], @"C:\test")));
        Assert.True(tool.CanRun(ActionContext.Resolve(ActionSource.Stack, file, [file], @"C:\test")));
        Assert.False(tool.CanRun(ActionContext.Resolve(ActionSource.Stack, folder, [folder], @"C:\test")));
        Assert.False(tool.CanRun(ActionContext.Resolve(ActionSource.Browser, file, [file, folder], @"C:\test")));
        Assert.False(tool.CanRun(ActionContext.Resolve(ActionSource.Background, null, [file], @"C:\test")));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe", "{path}", false)]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "{path}", false)]
    [InlineData(@"C:\Tools\script.cmd", "{path}", false)]
    [InlineData(@"relative.exe", "{path}", false)]
    [InlineData(@"C:\Tools\app.exe", "--file={path}", false)]
    [InlineData(@"C:\Tools\app.exe", "{path}", true)]
    [InlineData(@"C:\Tools\app.exe", "{paths}", false)]
    public void InvalidOrShellBasedToolsAreRejected(string executable, string argument, bool multiple)
    {
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Tool", executable, [argument], true, false, multiple);
        Assert.Throws<ArgumentException>(() => tool.Validate());
    }

    [Fact]
    public void RepeatedTargetPlaceholdersAreRejected()
    {
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Tool", @"C:\Tools\app.exe",
            ["{paths}", "{paths}"], true, false, true);
        Assert.Throws<ArgumentException>(() => tool.Validate());
    }

    [Fact]
    public void ControlCharactersInImportedArgumentsAreRejected()
    {
        var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Tool", @"C:\Tools\app.exe",
            ["{path}", "misleading\r\nargument"], true, false, false);
        Assert.Throws<ArgumentException>(() => tool.Validate());
    }

    [Fact]
    public async Task PreparedToolLaunchesWithAnExactPathArgument()
    {
        var root = Path.Combine(Path.GetTempPath(), $"gofile tool & {Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "file with spaces & symbol.txt");
            await File.WriteAllTextAsync(path, "test");
            var item = FolderItem(root);
            var context = ActionContext.Resolve(ActionSource.Browser, item, [item], root);
            var tool = new CustomTool(Guid.NewGuid().ToString("N"), "Where",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "where.exe"),
                ["/R", "{path}", "file with spaces & symbol.txt"], false, true, false);
            var start = CustomToolLauncher.CreateStartInfo(tool, context);
            start.RedirectStandardOutput = true;
            start.CreateNoWindow = true;
            using var process = Process.Start(start);
            Assert.NotNull(process);
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(path, output.Trim());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
