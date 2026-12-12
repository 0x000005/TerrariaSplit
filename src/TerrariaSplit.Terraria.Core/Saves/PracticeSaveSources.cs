namespace TerrariaSplit.Terraria.Automation;

internal readonly record struct PracticeSaveSources(string Player, string World)
{
    public static OperationResult Resolve(PracticeWorldSlot slot, out PracticeSaveSources sources)
    {
        sources = default;
        if (string.IsNullOrWhiteSpace(slot.Name))
            return OperationResult.Failure("Load world slot name is missing.");

        string player = IsValidSaveFile(slot.PlayerFilePath, ".plr") ? slot.PlayerFilePath : string.Empty;
        string world = IsValidSaveFile(slot.WorldFilePath, ".wld") ? slot.WorldFilePath : string.Empty;
        if (player.Length == 0 && world.Length == 0)
            return OperationResult.Failure($"Load world slot has no valid player or world file: {slot.Name}");

        sources = new(player, world);
        return OperationResult.Success();
    }

    public static IEnumerable<string> Family(string primary)
    {
        if (string.IsNullOrWhiteSpace(primary)) yield break;
        yield return primary;
        if (File.Exists(primary + ".bak")) yield return primary + ".bak";
        if (!Path.GetExtension(primary).Equals(".plr", StringComparison.OrdinalIgnoreCase)) yield break;
        string maps = Path.Combine(Path.GetDirectoryName(primary)!, Path.GetFileNameWithoutExtension(primary));
        if (Directory.Exists(maps)) yield return maps;
    }

    private static bool IsValidSaveFile(string path, string extension) =>
        !string.IsNullOrWhiteSpace(path) && Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(path) && new FileInfo(path).Length > 0;
}
