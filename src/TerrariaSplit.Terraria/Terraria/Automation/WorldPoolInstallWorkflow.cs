namespace TerrariaSplit.Terraria.Automation;

internal sealed class WorldPoolInstallWorkflow
{
    private readonly WorldPoolFillService? worldPool;

    public WorldPoolInstallWorkflow(WorldPoolFillService? worldPool)
    {
        this.worldPool = worldPool;
    }

    public WorldPoolInstallResult TryInstall(AutoCreateWorldSettings settings, string signature, GameSaveFiles files, CancellationToken token)
    {
        if (worldPool is null ||
            !settings.EnableWorldPool)
        {
            return WorldPoolInstallResult.NotInstalled();
        }

        using var lease = worldPool.Acquire(signature);
        if (lease is not null)
        {
            WorldPoolItem item = lease.Item;
            SaveOperationResult result = lease.Install(files, token);
            string message = result.Diagnostic;
            if (result.Succeeded && result.InstalledWorldPath is string installedPath)
            {
                AppLog.ForSource().LogInformation(
                    $"Create world automation installed pooled world {item.WorldFileName} " +
                    $"to '{Path.GetFileName(installedPath)}' ({item.Metadata.FormatWorldOptions()}).");
                return WorldPoolInstallResult.Installed(item, installedPath);
            }

            AppLog.ForSource().LogInformation($"Create world automation could not install pooled world {item.WorldFileName}: {message}");
            return WorldPoolInstallResult.Failed(
                "Could not install a pooled Terraria world.",
                $"Create world automation could not install pooled world {item.WorldFileName}: {message}");
        }

        return WorldPoolInstallResult.NotInstalled();
    }

}

internal readonly record struct WorldPoolInstallResult(
    bool Succeeded,
    WorldPoolItem? InstalledWorld,
    string UserMessage,
    string DiagnosticMessage,
    string? InstalledPath = null)
{
    public static WorldPoolInstallResult NotInstalled()
    {
        return new WorldPoolInstallResult(true, null, string.Empty, string.Empty);
    }

    public static WorldPoolInstallResult Installed(WorldPoolItem installedWorld, string installedPath)
    {
        return new WorldPoolInstallResult(true, installedWorld, string.Empty, string.Empty, installedPath);
    }

    public static WorldPoolInstallResult Failed(string userMessage, string diagnosticMessage)
    {
        return new WorldPoolInstallResult(false, null, userMessage, diagnosticMessage);
    }
}
