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

    public static async Task<string> PrepareFolderAsync(bool backup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var game = TerrariaSessionManager.Shared.GetCurrent();
        if (game is null) return GameSavePaths.PrepareFolder(SaveRoot(), backup);

        var layout = await TerrariaRuntimeLayoutCache.Shared.GetAsync(game.Identity, null, token).ConfigureAwait(false);
        using var process = game.OpenProcess();
        var memory = new ProcessMemoryReader(process);
        var paths = WindowsSaveSession.ReadBoundPaths(memory, layout.Core);
        if (paths != WindowsSaveSession.ReadBoundPaths(memory, layout.Core) || process.HasExited)
            throw new IOException("The bound Terraria save paths changed.");
        token.ThrowIfCancellationRequested();
        game.Lifetime.ThrowIfCancellationRequested();
        return GameSavePaths.PrepareFolder(paths.SaveRoot, backup);
    }
}
