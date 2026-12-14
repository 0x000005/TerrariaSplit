namespace TerrariaSplit.Terraria.Automation;

internal static class PooledWorldSelection
{
    public static bool TrySelect(IWorldPoolStore store, string signature, AutoCreateWorldSettings settings,
        out WorldPoolItem item, out string path, string? version = null)
    {
        while (store.TryPeekFirst(signature, out item))
        {
            if (item.Metadata.MatchesPoolRequest(settings, version) && store.TryGetWorldPath(item, out path) &&
                TerrariaWorldFileMetadataReader.TryRead(path, out TerrariaWorldSeedMetadata actual, out _) &&
                actual == item.Metadata)
                return true;

            store.RemoveFirst(signature, item);
            AppLog.Event(LogLevel.Debug, "Automation", "world-pool.invalid-entry.discarded", new { item.WorldFileName });
        }

        path = string.Empty;
        return false;
    }
}
