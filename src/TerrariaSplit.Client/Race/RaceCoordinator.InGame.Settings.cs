using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.UI;

internal abstract partial class RaceCoordinator
{
    private RaceWorldSettings BuildInGameWorldSettings(RaceWorldSetupSettings setup)
    {
        bool advancedFiltersEligible = AutoCreateAdvancedFilterEligibility.IsEligible(setup);
        bool hasCrimson = setup.WorldEvil switch
        {
            AutoCreateWorldEvil.Corruption => false,
            AutoCreateWorldEvil.Random => Random.Shared.Next(2) == 0,
            _ => true
        };
        RaceCheatSettings cheats = new(
            advancedFiltersEligible,
            advancedFiltersEligible && setup.PyramidEnabled,
            setup.PyramidItemMask,
            advancedFiltersEligible && AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(setup.WorldEvil) && setup.CrimsonEnabled,
            setup.CrimsonDistance,
            advancedFiltersEligible ? setup.ResourceItemMask : 0,
            advancedFiltersEligible
                ? setup.LifeCrystalMinimum
                : 0,
            advancedFiltersEligible ? setup.SpelunkerPotionMinimum : 0,
            advancedFiltersEligible ? setup.FeatherfallPotionMinimum : 0,
            advancedFiltersEligible
                ? setup.JungleRouteDepth
                : AutoCreateJungleRouteDepth.None,
            setup.PyramidCoinPileMinimum,
            advancedFiltersEligible && setup.PyramidEnabled ? setup.PyramidMaximumDepth : 0,
            advancedFiltersEligible ? setup.StarfuryMaximumDistance : 0,
            advancedFiltersEligible ? setup.FinchStaffMaximumDistance : 0,
            advancedFiltersEligible ? setup.DungeonEntranceMask : 0,
            advancedFiltersEligible ? setup.TreeScoreMinimum : 0,
            advancedFiltersEligible ? setup.HookGemMask : 0);
        int worldDifficultyCode =
            TerrariaWorldSeedOptions.CopiedDifficultyCode(setup.WorldDifficulty);
        var settings = new RaceWorldSettings(
            getTerrariaVersion() ?? string.Empty,
            TerrariaWorldSeedOptions.SizeCode(setup.WorldSize),
            worldDifficultyCode,
            hasCrimson,
            TerrariaWorldSeedOptions.SpecialSeedMask(setup.SpecialSeeds),
            cheats,
            SecretSeeds: setup.SecretSeeds,
            PlayerDifficultyCode:
                RacePlayerDifficultyCodes.ForWorldDifficulty(worldDifficultyCode),
            RngControlEnabled: setup.RngControlEnabled,
            BossFailurePenaltyEnabled: setup.BossFailurePenaltyEnabled,
            BossPenaltySchedule: RaceBossPenaltyConfiguration.Encode(
                getSettings().Race?.BossPenalty),
            BossPenaltyEnabledKinds: RaceBossPenalty.NormalizeEnabledKinds(
                setup.BossPenaltyEnabledKinds));
        return setup.Source == RacePreferredWorldSource.CustomSeed
            ? RaceWorldSettingsFactory.ResolveFixedSeed(settings, setup.SeedText)
            : settings;
    }

    private void PersistInGameWorldSetup()
    {
        RaceWorldSetupSettings normalized = NormalizeWorldSetup(EnsureInGameWorldSetup());
        var draft = draftState with
        {
            SeedText = normalized.SeedText,
            WorldSource = string.Equals(
                normalized.Source,
                RacePreferredWorldSource.CustomSeed,
                StringComparison.OrdinalIgnoreCase)
                    ? RacePanelWorldSource.CustomSeed
                    : RacePanelWorldSource.Random
        };
        // Menu controls edit the in-memory setup in place. On failure reload the
        // last accepted setup, so it cannot be mistaken for a persisted change.
        if (!SaveDraftState(draft, new RacePanelEdits(World: normalized))) inGameWorldSetup = null;
    }

    private void ToggleSpecialSeed(string seed)
    {
        RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
        List<string> selected = AutoCreateSpecialWorldSeed.ParseList(setup.SpecialSeeds).ToList();
        int removed = selected.RemoveAll(item =>
            string.Equals(item, seed, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            selected.Add(seed);
        }

        setup.SpecialSeeds = string.Join("|", selected);
        PersistInGameWorldSetup();
    }

    private void ToggleMask(
        int bit,
        Func<RaceWorldSetupSettings, int> get,
        Action<RaceWorldSetupSettings, int> set)
    {
        RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
        set(setup, get(setup) ^ bit);
        PersistInGameWorldSetup();
    }

    private RaceWorldSetupSettings EnsureInGameWorldSetup()
    {
        return inGameWorldSetup ??= NormalizeWorldSetup(getSettings().Race?.WorldSetup);
    }

    private static RaceWorldSetupSettings NormalizeWorldSetup(RaceWorldSetupSettings? source)
    {
        var setup = AppSettingsCloner.CloneRaceWorldSetup(source);
        SettingsSectionNormalizer.NormalizeRaceWorldSetup(setup);
        setup.CheatsEnabled = true;
        return setup;
    }

    private bool TryBeginInGameOperation(
        string status,
        out long operationId,
        out CancellationToken cancellationToken,
        bool dedicatedProgress = false)
    {
        operationId = 0;
        cancellationToken = default;
        if (Interlocked.CompareExchange(ref inGameMenuBusy, 1, 0) != 0)
        {
            return false;
        }

        operationId = Interlocked.Increment(ref inGameOperationId);
        CancellationTokenSource cancellation = new();
        CancellationTokenSource? previous = Interlocked.Exchange(
            ref inGameOperationCancellation,
            cancellation);
        previous?.Cancel();
        previous?.Dispose();
        cancellationToken = cancellation.Token;
        Interlocked.Exchange(
            ref inGameMenuDedicatedProgress,
            dedicatedProgress ? 1 : 0);
        inGameMenuStatus = status;
        Volatile.Write(ref inGameMenuProgress, 0);
        MarkInGameMenuDirty();
        return true;
    }

    private void EndInGameOperation(long operationId)
    {
        if (operationId != Volatile.Read(ref inGameOperationId))
        {
            return;
        }

        Interlocked.Exchange(ref inGameMenuBusy, 0);
        Interlocked.Exchange(ref inGameMenuDedicatedProgress, 0);
        CancellationTokenSource? cancellation = Interlocked.Exchange(
            ref inGameOperationCancellation,
            null);
        cancellation?.Dispose();
        MarkInGameMenuDirty();
    }

    private void CancelInGameOperation()
    {
        Interlocked.Increment(ref inGameOperationId);
        CancellationTokenSource? cancellation = Interlocked.Exchange(
            ref inGameOperationCancellation,
            null);
        cancellation?.Cancel();
        cancellation?.Dispose();
        Interlocked.Exchange(ref inGameMenuBusy, 0);
        Interlocked.Exchange(ref inGameMenuDedicatedProgress, 0);
        inGameMenuStatus = Localize("Canceled.");
        MarkInGameMenuDirty();
    }

    private void SetInGameOperationState(long operationId, string status, int progress)
    {
        if (operationId != Volatile.Read(ref inGameOperationId))
        {
            return;
        }

        inGameMenuStatus = status;
        Volatile.Write(ref inGameMenuProgress, Math.Clamp(progress, 0, 100));
        MarkInGameMenuDirty();
    }

    private void SetInGameOperationFailure(long operationId, string message)
    {
        SetInGameOperationState(
            operationId,
            string.IsNullOrWhiteSpace(message) ? Localize("Operation failed.") : message,
            0);
    }

    private Task menuClose = Task.CompletedTask;

    private void StopInGameMenu()
    {
        Interlocked.Exchange(ref inGameMenuAttachedOnce, 0);
        CancellationTokenSource? operation = Interlocked.Exchange(
            ref inGameOperationCancellation,
            null);
        operation?.Cancel();
        operation?.Dispose();
        Interlocked.Exchange(ref inGameMenuBusy, 0);
        Interlocked.Exchange(ref inGameMenuDedicatedProgress, 0);
        Interlocked.Increment(ref inGameOperationId);
        ResetInGameActionSnapshots();

        CancellationTokenSource? cancellation = Interlocked.Exchange(
            ref inGameMenuCancellation,
            null);
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        cancellation.Dispose();
        menuClose = CloseInGameMenuBestEffortAsync();
    }

    private async Task CloseInGameMenuBestEffortAsync()
    {
        try
        {
            await worldLock.CloseRaceMenuAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            logger.LogInformation("Race menu close failed: " + ex.Message);
        }
    }

    private void MarkInGameMenuDirty()
    {
        if (Volatile.Read(ref inGameMenuCancellation) is not null)
        {
            Interlocked.Exchange(ref inGameMenuDirty, 1);
        }
    }

    private long NextInGameMenuRevision()
    {
        return Interlocked.Increment(ref inGameMenuRevision);
    }

    private void HandleInGameMenuFailure(string message)
    {
        if (Interlocked.Exchange(ref inGameMenuFailureReported, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cancellation = Volatile.Read(ref inGameMenuCancellation);
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _ = CloseInGameMenuBestEffortAsync();
        string detail = string.IsNullOrWhiteSpace(message)
            ? "Unable to open the Terraria race page."
            : message;
        AppLog.Failure("Race", "race.menu.failed", "Could not open the in-game race page.", detail);
        _ = PostOwnerThread(() => ReportInGameMenuFailureOnOwnerThread(detail));
    }

}
