namespace TerrariaSplit.Terraria.Automation;

public sealed class PooledWorldLease : IDisposable
{
    private Func<PooledWorldLease, bool, OperationResult>? release;

    internal PooledWorldLease(Func<PooledWorldLease, bool, OperationResult> release, string signature, WorldPoolItem item, string worldPath)
    {
        this.release = release;
        Signature = signature;
        Item = item;
        WorldPath = worldPath;
    }

    public string Signature { get; }
    public string WorldPath { get; }
    public TerrariaWorldSeedMetadata Metadata => Item.Metadata;
    internal bool IsActive => Volatile.Read(ref release) is not null;
    internal WorldPoolItem Item { get; }

    // Call only after the save installer reports success. Disposing an uncommitted
    // lease leaves its world in the pool, including on cancellation or copy failure.
    public bool CompleteInstallation(out string diagnostic)
    {
        var complete = Interlocked.Exchange(ref release, null);
        if (complete is null) { diagnostic = "The pooled world lease has already been released."; return false; }
        OperationResult result = complete(this, true);
        diagnostic = result.Message;
        return result.Succeeded;
    }

    internal SaveOperationResult Install(GameSaveFiles files, CancellationToken cancellationToken)
    {
        if (!IsActive) return new(false, "The pooled world lease has already been released.");
        cancellationToken.ThrowIfCancellationRequested();
        if (!TerrariaWorldFileMetadataReader.TryRead(WorldPath, out TerrariaWorldSeedMetadata metadata, out string diagnostic))
            return new(false, "The pooled world is invalid: " + diagnostic);
        if (metadata != Metadata)
            return new(false, "The pooled world metadata does not match its leased pool entry.");
        SaveOperationResult result = files.Install(
            new PracticeWorldSlot { Name = "Pooled world", WorldFilePath = WorldPath }, cancellationToken);
        if (!result.Succeeded) return result;
        return CompleteInstallation(out diagnostic)
            ? result with { Diagnostic = "The pooled world was installed and consumed from its original pool." }
            : result with { Succeeded = false, Diagnostic = "The world was installed, but its pool entry could not be consumed: " + diagnostic };
    }

    public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke(this, false);
}
