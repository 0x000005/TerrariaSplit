using System.Globalization;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.UI;

/// <summary>Serializes game-side changes to one world, including restarts and final release.</summary>
internal sealed class RaceWorldLockSession(ITerrariaRaceWorldLockService worldLock, ILogger logger)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? planteraBulbPlanCacheKey;
    private TerrariaPlanteraBulbPlan? planteraBulbPlanCache;

    public bool IsLocked => worldLock.IsLocked;

    public Task<TerrariaRaceWorldLockResult> ResetAsync(CancellationToken token) =>
        ExclusiveAsync(worldLock.ResetDeterminismAsync, token);

    public Task<TerrariaRaceWorldLockResult> PrepareRestartAsync(CancellationToken token) =>
        ExclusiveAsync(worldLock.PrepareRestartAsync, token);

    public Task<TerrariaRaceWorldLockResult> ReturnToMenuAsync(CancellationToken token) =>
        ExclusiveAsync(worldLock.ReturnToMainMenuAsync, token);

    public Task<TerrariaRaceWorldLockResult> StartAsync(Func<TimeSpan> remaining, string format, CancellationToken token) =>
        ExclusiveAsync(ct => worldLock.StartRaceAsync(remaining(), format, ct), token);

    private async Task<TerrariaRaceWorldLockResult> ExclusiveAsync(
        Func<CancellationToken, Task<TerrariaRaceWorldLockResult>> action, CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            return await action(token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task UnlockAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        try
        {
            var result = await ExclusiveAsync(worldLock.UnlockAsync, timeout.Token).ConfigureAwait(false);
            if (!result.Succeeded)
                logger.LogError("Race world unlock failed: {Detail}", result.Message);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            logger.LogError("Race world unlock timed out; local room cleanup will continue.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or TimeoutException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Race world unlock failed.");
        }
    }

    public Task<TerrariaRaceWorldLockResult> LockAsync(
        string worldPath, RaceDeterminismPackage? determinism, RaceWorldSettings? settings,
        string nickname, string playerTemplate, Func<bool> entryAllowed, Func<string, string> localize,
        Action<RaceLocalPreparationStage> report, CancellationToken token)
    {
        return ExclusiveAsync(async cancellationToken =>
        {
            if (determinism is null)
            {
                return TerrariaRaceWorldLockResult.Failure("The Race determinism package is missing.");
            }

            if (!determinism.TryValidate(out string determinismError))
            {
                return TerrariaRaceWorldLockResult.Failure(
                    string.IsNullOrWhiteSpace(determinismError)
                        ? "The Race determinism package is invalid."
                        : determinismError);
            }

            if (!PlayerAppearanceTemplate.TryParse(playerTemplate, out var template))
                return TerrariaRaceWorldLockResult.Failure(localize(PlayerAppearanceTemplate.InvalidMessage));
            report(RaceLocalPreparationStage.ValidateWorld);
            if (!RaceWorldFileValidator.TryReadWorldIdentity(
                    worldPath,
                    out RaceWorldIdentity? identity,
                    out string detail) ||
                identity is null)
            {
                string error = string.IsNullOrWhiteSpace(detail)
                    ? "The Race world identity could not be read."
                    : detail;
                return TerrariaRaceWorldLockResult.Failure(error);
            }

            report(RaceLocalPreparationStage.AnalyzeWorld);
            TerrariaPlanteraBulbPlan planteraBulbPlan = await GetPlanteraBulbPlanAsync(
                worldPath, identity, determinism, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return await worldLock.LockAsync(
                new TerrariaRaceWorldLockTarget(
                    Path.GetFullPath(worldPath),
                    identity.WorldId,
                    identity.UniqueId,
                    new TerrariaRaceDeterminismConfiguration(
                        determinism.ProtocolVersion,
                        determinism.EpochId,
                        determinism.EntropySeedBase64,
                        determinism.TerrariaCompatibilityId,
                        (int)determinism.EnabledCapabilities,
                        determinism.ChancePolicyVersion,
                        determinism.CreateDigest()),
                    planteraBulbPlan,
                    entryAllowed(),
                    settings?.BossFailurePenaltyEnabled != false,
                    RaceBossPenalty.NormalizeEnabledKinds(
                        settings?.BossPenaltyEnabledKinds ?? 0),
                    RaceBossPenaltyConfiguration.NormalizeOrDefault(
                        settings?.BossPenaltySchedule)),
                new TerrariaRaceInitialPlayerConfiguration(
                    nickname,
                    template?.Code ?? string.Empty,
                    settings is not null
                        ? RaceWorldSettingsFactory.ToPlayerDifficultyForWorld(settings)
                        : AutoCreatePlayerDifficulty.Softcore),
                localize("Only the assigned Race world and player can be used until the run is completed."),
                cancellationToken,
                stage => report(MapLocalPreparationStage(stage))).ConfigureAwait(false);
        }, token);
    }

    private static RaceLocalPreparationStage MapLocalPreparationStage(
        TerrariaRaceWorldLockPreparationStage stage)
    {
        return stage switch
        {
            TerrariaRaceWorldLockPreparationStage.WaitForGame => RaceLocalPreparationStage.WaitForGame,
            TerrariaRaceWorldLockPreparationStage.PrepareMemoryControl => RaceLocalPreparationStage.PrepareMemoryControl,
            TerrariaRaceWorldLockPreparationStage.CreateRacePlayer => RaceLocalPreparationStage.CreateRacePlayer,
            TerrariaRaceWorldLockPreparationStage.AlmostReady => RaceLocalPreparationStage.AlmostReady,
            _ => RaceLocalPreparationStage.AlmostReady
        };
    }

    private async Task<TerrariaPlanteraBulbPlan> GetPlanteraBulbPlanAsync(
        string worldPath,
        RaceWorldIdentity identity,
        RaceDeterminismPackage determinism,
        CancellationToken cancellationToken)
    {
        if ((determinism.EnabledCapabilities & RaceDeterminismCapability.WorldTransitions) == 0)
        {
            return TerrariaPlanteraBulbPlan.Empty;
        }

        string fullPath = Path.GetFullPath(worldPath);
        var file = new FileInfo(fullPath);
        string cacheKey = string.Join(
            "|",
            fullPath,
            file.Length.ToString(CultureInfo.InvariantCulture),
            file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture),
            determinism.CreateDigest());
        if (string.Equals(planteraBulbPlanCacheKey, cacheKey, StringComparison.Ordinal) &&
            planteraBulbPlanCache is not null)
        {
            return planteraBulbPlanCache;
        }

        byte[] entropySeed = determinism.GetEntropySeed();
        Task<TerrariaPlanteraBulbPlan> planning = Task.Run(
            () => new TerrariaPlanteraBulbPlanner().Create(
                fullPath,
                identity.WorldId,
                identity.UniqueId,
                entropySeed,
                determinism.ProtocolVersion));
        TerrariaPlanteraBulbPlan plan;
        try
        {
            plan = await planning.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _ = planning.ContinueWith(
                static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
        planteraBulbPlanCacheKey = cacheKey;
        planteraBulbPlanCache = plan;
        return plan;
    }
}
