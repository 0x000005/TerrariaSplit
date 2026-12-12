namespace TerrariaSplit.Terraria.Automation;

internal sealed record GameSavePaths(string SaveRoot, string PlayerPath, string WorldPath)
{
    internal static string BackupFolder(string root) => Path.Combine(root, "TerrariaSplitDeleted");

    internal static string PrepareFolder(string root, bool backup)
    {
        root = NormalizePath(root);
        if (root == Path.GetPathRoot(root))
            throw new InvalidDataException("The filesystem root cannot be a Terraria save directory.");
        string folder = backup ? BackupFolder(root) : root;
        GameSaveFiles.EnsureNoLink(folder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    public GameSavePaths Normalize()
    {
        var paths = new GameSavePaths(NormalizePath(SaveRoot), NormalizePath(PlayerPath), NormalizePath(WorldPath));
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (paths.SaveRoot == Path.GetPathRoot(paths.SaveRoot) ||
            !paths.PlayerPath.Equals(Path.Combine(paths.SaveRoot, "Players"), comparison) ||
            !paths.WorldPath.Equals(Path.Combine(paths.SaveRoot, "Worlds"), comparison))
            throw new InvalidDataException("Main.SavePath, Main.PlayerPath and Main.WorldPath do not identify one supported save root.");
        return paths;
    }

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("A live Terraria save path is unavailable or is not absolute.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
