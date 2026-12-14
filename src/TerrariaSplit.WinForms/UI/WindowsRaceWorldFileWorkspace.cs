using TerrariaSplit.Terraria;

namespace TerrariaSplit.UI;

internal sealed class WindowsRaceWorldFileWorkspace(ILogger logger, TimeProvider? timeProvider = null)
    : RaceWorldFileWorkspace(logger, timeProvider)
{
    public override StringComparison PathComparison => StringComparison.OrdinalIgnoreCase;

    protected override async ValueTask<string> CreateWorldPathAsync(string stem, CancellationToken token) =>
        GetUniqueWorldPath(await TerrariaSavePaths.GetRaceWorldDirectoryAsync(token).ConfigureAwait(false), SanitizeFileStem(stem));

    protected override async ValueTask<string> PrepareValidWorldForUploadAsync(string sourcePath, DateTimeOffset timestamp, CancellationToken token)
    {
        string directory = await TerrariaSavePaths.GetRaceWorldDirectoryAsync(token).ConfigureAwait(false);
        sourcePath = Path.GetFullPath(sourcePath);
        string sourceStem = Path.GetFileNameWithoutExtension(sourcePath);
        if (IsRaceWorldStem(sourceStem) && string.Equals(Path.GetDirectoryName(sourcePath), directory, PathComparison))
        {
            return sourcePath;
        }

        string stem = CreateWorldStem(timestamp);
        string targetPath = GetUniqueWorldPath(directory, stem);
        File.Copy(sourcePath, targetPath, overwrite: false);
        CopyFileIfPresent(sourcePath + ".bak", targetPath + ".bak");
        return targetPath;
    }

    public override void Delete(string worldPath)
    {
        foreach (string path in EnumerateWorldFiles(worldPath))
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.LogError(ex, "Race generated world cleanup failed.");
            }
        }
    }

    public override bool Exists(string? worldPath)
    {
        return !string.IsNullOrWhiteSpace(worldPath) && File.Exists(worldPath);
    }

    private string GetUniqueWorldPath(string directory, string stem)
    {
        string candidate = Path.Combine(directory, stem + ".wld");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (int index = 1; index < 10_000; index++)
        {
            candidate = Path.Combine(directory, $"{stem}-{index}.wld");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{stem}-{Clock.GetUtcNow():yyyyMMddHHmmssfff}.wld");
    }

    private static IEnumerable<string> EnumerateWorldFiles(string worldPath)
    {
        yield return worldPath;
        yield return worldPath + ".bak";

        string? directory = Path.GetDirectoryName(worldPath);
        string stem = Path.GetFileNameWithoutExtension(worldPath);
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(stem))
        {
            yield break;
        }

        string twldPath = Path.Combine(directory, stem + ".twld");
        yield return twldPath;
        yield return twldPath + ".bak";
    }

    private static bool IsRaceWorldStem(string? stem)
    {
        return !string.IsNullOrWhiteSpace(stem) &&
            stem.Trim().StartsWith("TerrariaRace-", StringComparison.OrdinalIgnoreCase);
    }

    protected override string SanitizeFileStem(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string stem = new(value
            .Trim()
            .Select(ch => invalid.Contains(ch) ? '_' : ch)
            .ToArray());
        return string.IsNullOrWhiteSpace(stem) ? "TerrariaRace" : stem;
    }

    private static void CopyFileIfPresent(string sourcePath, string targetPath)
    {
        if (File.Exists(sourcePath))
        {
            File.Copy(sourcePath, targetPath, overwrite: false);
        }
    }
}
