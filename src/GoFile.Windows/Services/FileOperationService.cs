using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GoFile.Windows.Services;

public enum FileOperationStatus
{
    Succeeded,
    Skipped,
    Failed
}

public sealed record FileOperationResult(
    string Source, string? Destination, FileOperationStatus Status, string? Error,
    MoveUndoToken? UndoToken = null, string? UndoWarning = null);

public sealed record FileIdentity(uint Volume, ulong Index);
public sealed record MoveUndoToken(string Original, string Destination, bool IsDirectory, FileIdentity Identity);
public sealed record MoveWithUndoResult(MoveUndoToken? UndoToken, string? UndoWarning);

public sealed class FileOperationService
{
    private const int ErrorNotSameDevice = 17;

    public string CreateFolder(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.EndsWith(' ') || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Enter a valid single folder name.", nameof(name));
        var path = Path.Combine(parent, name);
        if (!CreateDirectoryNative(path, IntPtr.Zero))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            throw new IOException($"Could not create folder '{path}': {error.Message}", error);
        }
        return path;
    }

    public IReadOnlyList<FileOperationResult> Transfer(
        IEnumerable<string> sources, string destination, bool move, bool renameCollisions, bool captureUndo = false)
    {
        var results = new List<FileOperationResult>();
        foreach (var source in sources)
        {
            string? target = null;
            try
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
                if (string.IsNullOrEmpty(name))
                    throw new IOException($"Cannot determine a name for '{source}'.");

                var attributes = File.GetAttributes(source);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                target = Path.Combine(destination, name);
                if (PathsEqual(source, target) && (move || !renameCollisions))
                {
                    results.Add(new(source, target, FileOperationStatus.Skipped, "Source is already in the destination."));
                    continue;
                }

                if (renameCollisions)
                    target = GetAvailableTarget(target, isDirectory);
                else if (File.Exists(target) || Directory.Exists(target))
                    throw new IOException($"Destination already contains '{name}'.");

                MoveWithUndoResult? undo = null;
                if (move && captureUndo) undo = MoveWithUndo(source, target, isDirectory);
                else if (move) Move(source, target, isDirectory);
                else Copy(source, target, isDirectory);
                results.Add(new(source, target, FileOperationStatus.Succeeded, null, undo?.UndoToken, undo?.UndoWarning));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                SecurityException or Win32Exception or ArgumentException or NotSupportedException)
            {
                results.Add(new(source, target, FileOperationStatus.Failed, ex.Message));
            }
        }
        return results;
    }

    public void Move(string source, string target, bool isDirectory)
    {
        if (isDirectory)
        {
            EnsureSafeDirectoryTarget(source, target);
            try { Directory.Move(source, target); }
            catch (IOException ex) when (IsCrossDevice(ex))
            {
                throw new IOException("Cannot move a folder across volumes. Copy it, verify the copy, and then delete the source manually.", ex);
            }
            return;
        }

        try { File.Move(source, target); }
        catch (IOException ex) when (IsCrossDevice(ex))
        {
            throw new IOException("Cannot move this file across volumes. Copy it, verify the copy, and then delete the source manually.", ex);
        }
    }

    public MoveWithUndoResult MoveWithUndo(string source, string target, bool isDirectory)
    {
        FileIdentity? before = null;
        string? warning = null;
        try { before = GetIdentity(source); }
        catch (Win32Exception ex) { warning = ex.Message; }

        Move(source, target, isDirectory);
        if (before is not null)
        {
            try
            {
                if (before == GetIdentity(target))
                    return new(new(source, target, isDirectory, before), null);
                warning = "The moved item could not be verified for undo.";
            }
            catch (Win32Exception ex) { warning = ex.Message; }
        }
        return new(null, warning);
    }

    public void UndoMove(MoveUndoToken token)
    {
        if (!string.Equals(token.Original, token.Destination, StringComparison.OrdinalIgnoreCase) &&
            (File.Exists(token.Original) || Directory.Exists(token.Original)))
            throw new IOException("The original name is already in use.");
        if (GetIdentity(token.Destination) != token.Identity)
            throw new IOException("The moved item has changed; undo was not performed.");
        if (token.IsDirectory) Directory.Move(token.Destination, token.Original);
        else File.Move(token.Destination, token.Original);
    }

    private static FileIdentity GetIdentity(string path)
    {
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot identify '{path}'.");
        var index = ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow;
        if (index == 0 || information.VolumeSerialNumber == 0)
            throw new Win32Exception($"The filesystem does not provide an identity for '{path}'.");
        return new(information.VolumeSerialNumber, index);
    }

    public FileIdentity GetFileIdentity(string path) => GetIdentity(path);

    private static bool IsCrossDevice(IOException ex) => (ex.HResult & 0xffff) == ErrorNotSameDevice;

    private static void Copy(string source, string target, bool isDirectory)
    {
        if (isDirectory)
        {
            EnsureSafeDirectoryTarget(source, target);
            CopyDirectory(source, target);
        }
        else
            File.Copy(source, target, overwrite: false);
    }

    private static string GetAvailableTarget(string target, bool isDirectory)
    {
        if (!File.Exists(target) && !Directory.Exists(target)) return target;
        var directory = Path.GetDirectoryName(target) ?? string.Empty;
        var fileName = Path.GetFileName(target);
        var extension = isDirectory ? string.Empty : Path.GetExtension(fileName);
        var stem = isDirectory ? fileName : Path.GetFileNameWithoutExtension(fileName);
        for (var number = 1; ; number++)
        {
            var candidate = Path.Combine(directory, $"{stem}-{number}{extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string source, string target)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot copy linked folder '{source}'.");
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }

    private static void EnsureSafeDirectoryTarget(string source, string target)
    {
        var sourcePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var targetPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        EnsureNoLinkedAncestors(sourcePath);
        var targetParent = Path.GetDirectoryName(targetPath)
            ?? throw new IOException("The destination folder has no parent.");
        EnsureNoLinkedAncestors(targetParent);

        var resolvedSource = GetFinalDirectoryPath(sourcePath);
        var resolvedParent = GetFinalDirectoryPath(targetParent);
        var resolvedTarget = Path.Combine(resolvedParent, Path.GetFileName(targetPath));
        var relative = Path.GetRelativePath(resolvedSource, resolvedTarget);
        if (relative == "." ||
            (!Path.IsPathRooted(relative) && relative != ".." &&
             !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
             !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal)))
            throw new IOException("Cannot copy or move a folder into itself or one of its subfolders.");
    }

    private static string GetFinalDirectoryPath(string path)
    {
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot resolve folder '{path}'.");
        var length = GetFinalPathNameByHandle(handle, null, 0, 0);
        if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot resolve folder '{path}'.");
        var buffer = new StringBuilder(checked((int)length + 1));
        var written = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (written == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Cannot resolve folder '{path}'.");
        if (written >= buffer.Capacity) throw new IOException($"Folder path changed while resolving '{path}'.");
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, FileShare shareMode,
        IntPtr securityAttributes, FileMode creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateDirectoryW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectoryNative(string path, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder? path, uint pathLength, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    private static void EnsureNoLinkedAncestors(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Cannot copy or move folders through linked folder '{directory.FullName}'.");
        }
    }
}
