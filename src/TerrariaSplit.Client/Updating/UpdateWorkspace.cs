using Microsoft.Extensions.Logging;

namespace TerrariaSplit.Client.Updating;

internal static class UpdateWorkspace
{
    private static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static string Root => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "TerrariaSplit", "updates"));

    public static string Create()
    {
        var path = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Validate(path);
        Directory.CreateDirectory(path);
        return path;
    }

    public static void Validate(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!string.Equals(Path.GetDirectoryName(full), Root, Comparison) ||
            !Guid.TryParseExact(Path.GetFileName(full), "N", out _))
            throw new InvalidDataException("Invalid update work directory.");
        EnsureNoLinks(full);
    }

    public static void EnsureSeparate(string first, string second)
    {
        var a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(first));
        var b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(second));
        if (Path.GetDirectoryName(a) is null || Path.GetDirectoryName(b) is null ||
            a.Equals(b, Comparison) || a.StartsWith(b + Path.DirectorySeparatorChar, Comparison) ||
            b.StartsWith(a + Path.DirectorySeparatorChar, Comparison))
            throw new InvalidDataException("Update directories overlap or point to a volume root.");
        EnsureNoLinks(a);
        EnsureNoLinks(b);
    }

    public static void EnsureNoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidDataException("Update paths cannot contain symbolic links or reparse points.");
        }
    }

    public static void ValidateTree(string directory)
    {
        EnsureNoLinks(directory);
        CheckChildren(new DirectoryInfo(directory));

        static void CheckChildren(DirectoryInfo root)
        {
            foreach (var entry in root.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("The update directory contains a link.");
                if (entry is DirectoryInfo child) CheckChildren(child);
            }
        }
    }

    public static void Delete(string directory)
    {
        try
        {
            Validate(directory);
            DeleteCreatedDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            AppLog.Event(LogLevel.Warning, "Update", "update.work.cleanup-failed", exception: ex);
        }
    }

    // Used only for a freshly created staging/backup directory or a validated temporary workspace.
    internal static void DeleteCreatedDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            ValidateTree(path);
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Event(LogLevel.Warning, "Update", "update.directory.cleanup-failed", new { path }, ex);
        }
    }
}
