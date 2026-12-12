using Microsoft.Extensions.Logging;

namespace TerrariaSplit.UI;

internal sealed class RaceSettingsCoordinator
{
    private readonly Func<RaceSettings> getCurrentSettings;
    private readonly Func<RaceSettings, bool> updateSettings;
    private readonly ILogger logger;

    public RaceSettingsCoordinator(
        Func<RaceSettings> getCurrentSettings,
        Func<RaceSettings, bool> updateSettings,
        ILogger logger)
    {
        this.getCurrentSettings = getCurrentSettings;
        this.updateSettings = updateSettings;
        this.logger = logger;
    }

    public RaceSettings CreateSnapshot()
    {
        return AppSettingsCloner.CloneRaceSettings(getCurrentSettings());
    }

    public bool Update(string operationName, Action<RaceSettings> apply)
    {
        try
        {
            RaceSettings next = CreateSnapshot();
            apply(next);
            return updateSettings(next);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, operationName + " failed.");
            return false;
        }
    }
}
