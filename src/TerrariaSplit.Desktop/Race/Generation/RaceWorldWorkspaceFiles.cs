namespace TerrariaSplit.Desktop.Race;

internal static class RaceWorldWorkspaceFiles
{
    private const UnixFileMode PrivateDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static string WorldsDirectory => GetDirectory(LinuxRacePaths.SaveRoot, "Worlds");

    public static string ScratchDirectory => GetDirectory(LinuxRacePaths.WorkRoot, "Scratch");

    public static string GenerationOutputDirectory => GetDirectory(LinuxRacePaths.WorkRoot, "Worlds");

    public static string CreateWorldPath(string stem)
    {
        string directory = WorldsDirectory;
        string sanitized = SanitizeFileStem(stem);
        string candidate = Path.Combine(directory, sanitized + ".wld");
        for (int index = 0; index < 10_000; index++)
        {
            EnsureNoLinks(candidate);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
            candidate = Path.Combine(directory, $"{sanitized}-{index + 1}.wld");
        }

        candidate = Path.Combine(directory, $"{sanitized}-{Guid.NewGuid():N}.wld");
        EnsureNoLinks(candidate);
        return candidate;
    }

    public static bool IsManagedWorldPath(string? path)
    {
        string directory = Path.Combine(Path.GetFullPath(LinuxRacePaths.SaveRoot), "Worlds");
        return IsWorldPathInDirectory(path, directory);
    }

    public static bool IsGeneratedWorldPath(string? path)
    {
        string directory = Path.Combine(Path.GetFullPath(LinuxRacePaths.WorkRoot), "Worlds");
        return IsWorldPathInDirectory(path, directory);
    }

    private static bool IsWorldPathInDirectory(string? path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string fullPath = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(fullPath), directory, StringComparison.Ordinal) ||
            !Path.GetExtension(fullPath).Equals(".wld", StringComparison.OrdinalIgnoreCase))
            return false;
        EnsureNoLinks(fullPath);
        return true;
    }

    public static string SanitizeFileStem(string? value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string stem = new((value?.Trim() ?? string.Empty).Select(ch => invalid.Contains(ch) || ch is '\\' or '/' ? '_' : ch).ToArray());
        return string.IsNullOrWhiteSpace(stem) || stem is "." or ".." ? "TerrariaRace" : stem;
    }

    public static void EnsureNoLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"The private race workspace cannot contain symbolic links: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static string GetDirectory(string root, string name)
    {
        string directory = Path.Combine(root, name);
        EnsureNoLinks(directory);
        if (OperatingSystem.IsLinux())
        {
            Directory.CreateDirectory(directory, PrivateDirectoryMode);
            if (File.GetUnixFileMode(directory) != PrivateDirectoryMode)
                throw new IOException($"The private race workspace directory must have mode 0700: {directory}");
        }
        else
        {
            Directory.CreateDirectory(directory);
        }
        EnsureNoLinks(directory);
        return directory;
    }
}
