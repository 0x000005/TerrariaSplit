using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria;

public static class TerrariaSavePaths
{
    public static string SaveRoot()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "My Games",
            "Terraria");
    }

    public static async Task<string> GetRaceWorldDirectoryAsync(CancellationToken token)
    {
        var game = TerrariaSessionManager.Shared.GetCurrent()
            ?? throw new InvalidOperationException("Start Terraria before preparing a Race world.");
        GameSavePaths paths = await ReadLivePathsAsync(game, token).ConfigureAwait(false);
        GameSaveFiles.EnsureNoLink(paths.SaveRoot);
        GameSaveFiles.EnsureNoLink(paths.WorldPath);
        Directory.CreateDirectory(paths.WorldPath);
        GameSaveFiles.EnsureNoLink(paths.WorldPath);
        return paths.WorldPath;
    }

    public static async Task<string> PrepareFolderAsync(bool backup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var game = TerrariaSessionManager.Shared.GetCurrent();
        if (game is null) return GameSavePaths.PrepareFolder(SaveRoot(), backup);
        var paths = await ReadLivePathsAsync(game, token).ConfigureAwait(false);
        return GameSavePaths.PrepareFolder(paths.SaveRoot, backup);
    }

    private static async Task<GameSavePaths> ReadLivePathsAsync(TerrariaGameSession game, CancellationToken token)
    {
        var layout = await TerrariaRuntimeLayoutCache.Shared.GetAsync(game.Identity, null, token).ConfigureAwait(false);
        using var process = game.OpenProcess();
        var memory = new ProcessMemoryReader(process);
        var paths = WindowsSaveSession.ReadBoundPaths(memory, layout.Core);
        if (paths != WindowsSaveSession.ReadBoundPaths(memory, layout.Core) || process.HasExited)
            throw new IOException("The bound Terraria save paths changed.");
        token.ThrowIfCancellationRequested();
        game.Lifetime.ThrowIfCancellationRequested();
        return paths;
    }
}
