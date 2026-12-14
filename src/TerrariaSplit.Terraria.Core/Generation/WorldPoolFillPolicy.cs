namespace TerrariaSplit.Terraria.Automation;

internal static class WorldPoolFillPolicy
{
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(8);

    public static int Target(AutoCreateWorldSettings? settings) =>
        WorldPoolCapacity.Normalize(settings?.WorldPoolTargetCount ?? WorldPoolCapacity.Default);

    public static bool NeedsWorld(IWorldPoolStore store, string signature, AutoCreateWorldSettings settings) =>
        settings.EnableWorldPool && store.HasCapacity(signature, Target(settings));

    // Capacity is not part of the signature: it can change while the server is running.
    public static bool TryBank(IWorldPoolStore store, string signature, AutoCreateWorldSettings settings,
        string path, TerrariaWorldSeedMetadata metadata, out WorldPoolItem item, string? version = null)
    {
        item = default;
        return settings.EnableWorldPool && metadata.MatchesPoolRequest(settings, version) &&
            store.TryAdd(signature, path, metadata, out item, Target(settings));
    }
}
