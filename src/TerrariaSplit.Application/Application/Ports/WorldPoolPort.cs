namespace TerrariaSplit.Application.Ports;

public interface IWorldPoolStore
{
    int Count(string signature);

    bool HasCapacity(string signature, int targetCount);

    bool EnsureSignature(string signature);

    IDisposable? TryReserveInstallation();

    bool TryAdd(
        string signature,
        string sourceWorldPath,
        TerrariaWorldSeedMetadata metadata,
        out WorldPoolItem item,
        int targetCount = WorldPoolCapacity.Maximum);

    bool TryPeekFirst(string signature, out WorldPoolItem item);

    void RemoveFirst(string signature, WorldPoolItem item);

    bool TryGetWorldPath(WorldPoolItem item, out string worldPath);
}

public readonly record struct WorldPoolItem(
    string WorldFileName,
    TerrariaWorldSeedMetadata Metadata);
