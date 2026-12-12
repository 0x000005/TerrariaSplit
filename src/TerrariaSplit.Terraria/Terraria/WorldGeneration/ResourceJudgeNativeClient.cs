namespace TerrariaSplit.Terraria.WorldGeneration;

internal sealed class ResourceJudgeNativeClient : WorldFilterNativeClient
{
    public ResourceJudgeNativeClient(string libraryPath, TimeSpan? requestTimeout = null, bool backgroundPool = false)
        : base(libraryPath, ProcessCpuTopology.AvailablePhysicalCoreCount(), requestTimeout, backgroundPool) { }

    internal ResourceJudgeNativeClient(
        Func<string, ResourceJudgeGameMode, string, ResourceJudgeRequirements, int, ResourceJudgeResult> analyze,
        TimeSpan requestTimeout, SemaphoreSlim nativeCallGate, int maximumLeaseThreads = 1)
        : base(analyze, requestTimeout, nativeCallGate, maximumLeaseThreads) { }
}

internal static class ResourceJudgeNativeLibraryLocator
{
    public const string LibraryFileName = "TerrariaSplit.WorldFilter.dll";

    public static string ResolvePath()
    {
        string? configured = Environment.GetEnvironmentVariable(
            "TERRARIA_WORLD_FILTER");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string fullPath = Path.GetFullPath(configured);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }

            throw new FileNotFoundException(
                "Configured Terraria World Filter library was not found.",
                fullPath);
        }

        foreach (string candidate in EnumerateCandidatePaths())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            $"Could not locate {LibraryFileName} next to TerrariaSplit.");
    }

    private static IEnumerable<string> EnumerateCandidatePaths()
    {
        yield return Path.Combine(AppContext.BaseDirectory, LibraryFileName);

        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        for (int depth = 0; directory is not null && depth < 8; depth++)
        {
            yield return Path.Combine(
                directory.FullName,
                "TerrariaResourceJudge",
                "out",
                "resourcejudge-release",
                "abi8-current",
                LibraryFileName);
            directory = directory.Parent;
        }
    }
}
