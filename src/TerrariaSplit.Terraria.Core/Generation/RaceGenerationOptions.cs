namespace TerrariaSplit.Terraria.Automation;

internal static class RaceGenerationOptions
{
    public static AutoCreateWorldSettings Snapshot(AutoCreateWorldSettings settings)
    {
        var result = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
        result.FixedSeed = string.Empty;
        result.PreserveExistingSaves = true;
        return result;
    }

    public static IProgress<int>? MapProgress(IProgress<int>? progress, int progressMaximum)
    {
        int maximum = Math.Clamp(progressMaximum, 0, 100);
        return progress is null ? null : new Progress<int>(percent =>
            progress.Report((int)Math.Round(Math.Clamp(percent, 0, 100) * maximum / 100d)));
    }
}
