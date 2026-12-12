namespace TerrariaSplit.Desktop.Race;

internal static class LinuxRacePaths
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static readonly Lazy<string> DirectoryRoot = new(CreateRoot);
    private const string LeaseName = ".terrariasplit-private-session";
    private static FileStream? workspaceLease;
    private static int cleanupStarted;
    internal static string SaveRoot => Path.Combine(DirectoryRoot.Value, "saves");
    internal static string WorkRoot => Path.Combine(DirectoryRoot.Value, "generation");
    internal static string GameRoot => Path.Combine(DirectoryRoot.Value, "game");

    private static string CreateRoot()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var root = Directory.CreateTempSubdirectory("terrariasplit-race-");
        if (root.LinkTarget != null || root.UnixFileMode != Private)
            throw new IOException("A private Linux race workspace is required.");
        workspaceLease = new FileStream(Path.Combine(root.FullName, LeaseName), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None);
        workspaceLease.Write(System.Text.Encoding.UTF8.GetBytes(root.Name));
        workspaceLease.Flush();
        foreach (string directory in new[] { "game", "saves", "saves/Worlds", "saves/Players", "generation" })
            Directory.CreateDirectory(Path.Combine(root.FullName, directory), Private);
        return root.FullName;
    }

    internal static void Cleanup()
    {
        if (!DirectoryRoot.IsValueCreated || !OperatingSystem.IsLinux() ||
            Interlocked.Exchange(ref cleanupStarted, 1) != 0) return;
        using var lease = Interlocked.Exchange(ref workspaceLease, null);
        DeleteWorkspace(new DirectoryInfo(DirectoryRoot.Value));
    }

    // Called only after discovery has ruled out a running Terraria client. A live
    // timer keeps its lease open even while the player is restarting a crashed game.
    internal static void CleanupAbandoned()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            foreach (var root in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories("terrariasplit-race-*"))
            {
                try
                {
                    if (root.LinkTarget != null || root.UnixFileMode != Private ||
                        (DirectoryRoot.IsValueCreated && root.FullName == DirectoryRoot.Value)) continue;
                    var marker = new FileInfo(Path.Combine(root.FullName, LeaseName));
                    if (!marker.Exists || marker.LinkTarget != null || marker.Length != root.Name.Length) continue;
                    using var lease = new FileStream(marker.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    using var reader = new StreamReader(lease);
                    if (reader.ReadToEnd() == root.Name) DeleteWorkspace(root);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Another timer owns this directory or it has already been removed.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Event(LogLevel.Warning, "Race", "race.workspace.discovery.failed", exception: ex);
        }
    }

    private static void DeleteWorkspace(DirectoryInfo root)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (!root.Exists || root.LinkTarget != null || root.UnixFileMode != Private ||
                !root.Name.StartsWith("terrariasplit-race-", StringComparison.Ordinal) ||
                root.Parent?.FullName != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))) return;
            // Never recurse into game assets linked from the Steam installation.
            var game = new DirectoryInfo(Path.Combine(root.FullName, "game"));
            if (game.LinkTarget != null) return;
            foreach (string child in new[] { "Content", "lib64" })
            {
                var link = new DirectoryInfo(Path.Combine(game.FullName, child));
                if (link.LinkTarget != null) link.Delete();
            }
            root.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Event(LogLevel.Warning, "Race", "race.workspace.cleanup.failed", exception: ex);
        }
    }
}
