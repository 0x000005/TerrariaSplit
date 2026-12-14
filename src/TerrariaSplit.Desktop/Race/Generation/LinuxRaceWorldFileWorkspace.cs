using Microsoft.Extensions.Logging;
using TerrariaSplit.Desktop.Race;

namespace TerrariaSplit.UI;

internal sealed class LinuxRaceWorldFileWorkspace(ILogger logger, TimeProvider? timeProvider = null)
    : RaceWorldFileWorkspace(logger, timeProvider)
{
    public override StringComparison PathComparison => StringComparison.Ordinal;

    protected override ValueTask<string> CreateWorldPathAsync(string stem, CancellationToken token) =>
        ValueTask.FromResult(RaceWorldWorkspaceFiles.CreateWorldPath(stem));

    protected override ValueTask<string> PrepareValidWorldForUploadAsync(string sourcePath, DateTimeOffset timestamp, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        sourcePath = Path.GetFullPath(sourcePath);
        if (RaceWorldWorkspaceFiles.IsManagedWorldPath(sourcePath)) return ValueTask.FromResult(sourcePath);

        string targetPath = RaceWorldWorkspaceFiles.CreateWorldPath(CreateWorldStem(timestamp));
        var copiedPaths = new List<string>();
        try
        {
            CopyNewFile(sourcePath, targetPath, copiedPaths);
            if (File.Exists(sourcePath + ".bak"))
                CopyNewFile(sourcePath + ".bak", targetPath + ".bak", copiedPaths);
            return ValueTask.FromResult(targetPath);
        }
        catch
        {
            foreach (string path in copiedPaths)
            {
                try
                {
                    RaceWorldWorkspaceFiles.EnsureNoLinks(path);
                    File.Delete(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.LogWarning(ex, "Race upload copy cleanup failed. WorldPath={WorldPath}", path);
                }
            }
            throw;
        }
    }

    public override void Delete(string worldPath)
    {
        try
        {
            if (!RaceWorldWorkspaceFiles.IsManagedWorldPath(worldPath))
            {
                Logger.LogWarning("Race world cleanup refused a path outside its private workspace. WorldPath={WorldPath}", worldPath);
                return;
            }
            foreach (string path in EnumerateWorldFiles(Path.GetFullPath(worldPath)))
            {
                RaceWorldWorkspaceFiles.EnsureNoLinks(path);
                if (File.Exists(path)) File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogWarning(ex, "Race generated world cleanup failed.");
        }
    }

    public override bool Exists(string? worldPath) =>
        RaceWorldWorkspaceFiles.IsManagedWorldPath(worldPath) && File.Exists(worldPath);

    protected override string SanitizeFileStem(string stem) => RaceWorldWorkspaceFiles.SanitizeFileStem(stem);

    private static IEnumerable<string> EnumerateWorldFiles(string worldPath)
    {
        yield return worldPath;
        yield return worldPath + ".bak";
        string twldPath = Path.ChangeExtension(worldPath, ".twld");
        yield return twldPath;
        yield return twldPath + ".bak";
    }

    private static void CopyNewFile(string source, string target, List<string> copiedPaths)
    {
        RaceWorldWorkspaceFiles.EnsureNoLinks(target);
        using FileStream input = File.OpenRead(source);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        copiedPaths.Add(target);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }
}
