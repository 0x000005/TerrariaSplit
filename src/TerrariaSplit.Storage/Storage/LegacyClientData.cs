namespace TerrariaSplit.Storage;

public static class LegacyClientData
{
    public static void ImportIfNeeded(string installation, IRuntimeDataPaths paths)
    {
        string root = Path.GetDirectoryName(paths.SettingsDirectory)!;
        string pending = Path.Combine(root, ".pending-import");
        string[] targets = [paths.DataDirectory, paths.WorldPoolDirectory, paths.SettingsDirectory];
        if (!Directory.Exists(pending) && (targets.Any(Directory.Exists) ||
            !targets.Any(target => Directory.Exists(Path.Combine(installation, Path.GetFileName(target))))))
            return;

        Directory.CreateDirectory(root);
        using var importLock = new FileStream(Path.Combine(root, ".import.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (!Directory.Exists(pending))
        {
            if (targets.Any(Directory.Exists)) return;
            string staging = Path.Combine(root, ".import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                foreach (string target in targets)
                {
                    string name = Path.GetFileName(target);
                    string source = Path.Combine(installation, name);
                    if (!Directory.Exists(source)) continue;
                    string relative = Path.GetRelativePath(source, root);
                    if (!Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..")
                        throw new IOException("User data cannot be imported into its own source directory.");
                    CopyDirectory(source, Path.Combine(staging, name),
                        target == paths.WorldPoolDirectory ? Path.GetFileName(paths.WorldPoolScratchDirectory) : null);
                }
                Directory.Move(staging, pending);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }

        // An interrupted import resumes here. Never merge profiles from different installations.
        foreach (string target in targets)
        {
            string staged = Path.Combine(pending, Path.GetFileName(target));
            if (Directory.Exists(staged)) Directory.Move(staged, target);
        }
        Directory.Delete(pending);
    }

    private static void CopyDirectory(string source, string destination, string? skip = null)
    {
        if (new DirectoryInfo(source).LinkTarget is not null)
            throw new IOException($"Cannot import a linked data directory: {source}");
        Directory.CreateDirectory(destination);
        foreach (FileSystemInfo entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if (string.Equals(skip, entry.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.LinkTarget is not null)
                throw new IOException($"Cannot import a linked data entry: {entry.FullName}");
            string copy = Path.Combine(destination, entry.Name);
            if (entry is DirectoryInfo) CopyDirectory(entry.FullName, copy);
            else File.Copy(entry.FullName, copy);
        }
    }
}
