namespace TerrariaSplit.Infrastructure;

public sealed class AppContextRuntimeDataPaths : IRuntimeDataPaths
{
    public static AppContextRuntimeDataPaths Default { get; } = new();

    private readonly string baseDirectory;

    public AppContextRuntimeDataPaths(string? baseDirectory = null)
    {
        this.baseDirectory = baseDirectory ?? GetUserDirectory();
    }

    private static string GetUserDirectory()
    {
        // LocalApplicationData resolves to XDG_DATA_HOME (or ~/.local/share) on Linux.
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(root))
            throw new InvalidOperationException("Could not determine the user data directory.");
        return Path.Combine(root, "TerrariaSplit");
    }

    public string DataDirectory => Path.Combine(baseDirectory, "Data");

    public string SettingsDirectory => Path.Combine(baseDirectory, "Settings");

    public string RoutesDirectory => Path.Combine(DataDirectory, "routes");

    public string ReferenceTimesDirectory => Path.Combine(DataDirectory, "reference-times");

    public string LastRunTimesDirectory => Path.Combine(DataDirectory, "last-times");

    public string PersonalBestTimesDirectory => Path.Combine(DataDirectory, "personal-best-times");

    public string PersonalBestSegmentsDirectory => Path.Combine(DataDirectory, "personal-best-segments");

    public string WorldPoolDirectory => Path.Combine(baseDirectory, "Worlds");

    public string WorldPoolScratchDirectory => Path.Combine(WorldPoolDirectory, "scratch");

    public string LogPath => Path.Combine(baseDirectory, "terrariasplit.log");
}
