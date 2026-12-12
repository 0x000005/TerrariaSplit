using System.Drawing;
using System.Windows.Forms;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Automation;

// Terraria 1.4.4 has no observable modern menu state. All timing settings belong to this driver.
internal sealed class LegacyWorldCreationMenu(TerrariaSavePreparation savePreparation, TerrariaAutomationContext automation)
{
    private static readonly TimeSpan PlayerCreateTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SavePollInterval = TimeSpan.FromMilliseconds(50);
    private TimeSpan shortActionDelay;
    private TimeSpan menuActionDelay;
    private AutomationResult? lastFailure;

    public void ConfigureTiming(AutoCreateWorldSettings settings)
    {
        shortActionDelay = TimeSpan.FromMilliseconds(settings.ShortActionDelayMilliseconds);
        menuActionDelay = TimeSpan.FromMilliseconds(settings.MenuActionDelayMilliseconds);
    }

    public void ClearFailure()
    {
        lastFailure = null;
    }

    public AutomationResult BuildFailure(string userMessage, string diagnostic)
    {
        AutomationResult? failure = lastFailure;
        lastFailure = null;
        if (!string.IsNullOrWhiteSpace(automation.LastFailureDiagnostic))
            diagnostic += Environment.NewLine + automation.LastFailureDiagnostic;
        return failure is { Failed: true }
            ? failure with { Stage = failure.Stage ?? automation.LastFailureStage }
            : AutomationResult.Failure(userMessage, diagnostic, failureCode: "automation.step.failed", stage: automation.LastFailureStage);
    }

    public async Task<bool> CreatePlayerAndOpenWorldSelectAsync(
        AutoCreateWorldSettings settings,
        PlayerAppearanceTemplate? template,
        TerrariaMenuGeometry geometry,
        TerrariaSaveCleanupResult cleanup,
        CancellationToken cancellationToken)
    {
        string normalizedPlayerName = ModernCreationPlan.PlayerName(settings.PlayerName);
        if (!await automation.ClickAsync("Single Player", geometry, static current => current.MainMenuSinglePlayer(), menuActionDelay, cancellationToken))
        {
            return false;
        }

        Dictionary<string, DateTime> playersBefore = savePreparation.SnapshotSaveFiles("Players", "*.plr");
        if (!await automation.ClickAsync("new player", geometry, static current => current.SelectMenuNewButton(), menuActionDelay, cancellationToken))
        {
            return false;
        }

        if (template is not null && !await ApplyPlayerTemplateAsync(template, geometry, cancellationToken))
        {
            return false;
        }

        if (!await ApplyPlayerDifficultyAsync(settings.PlayerDifficulty, geometry, cancellationToken))
        {
            return false;
        }

        if (!await automation.ClickAsync("create player", geometry, static current => current.CreatePlayerButton(), menuActionDelay, cancellationToken))
        {
            return false;
        }

        if (!await EnterTextAsync("player name", normalizedPlayerName, geometry, cancellationToken))
        {
            return false;
        }

        if (!await WaitForNewOrChangedSaveFileAsync("player file", playersBefore, "Players", "*.plr", PlayerCreateTimeout, cancellationToken))
        {
            return false;
        }

        Dictionary<string, DateTime> playersAfter = savePreparation.SnapshotSaveFiles("Players", "*.plr");
        string? createdPlayerFileName = TerrariaSavePreparation.FindNewOrChangedSaveFile(playersBefore, playersAfter);
        int playerListIndex = ResolveCreatedPlayerListIndex(
            geometry,
            cleanup.FavoritePlayers,
            createdPlayerFileName,
            normalizedPlayerName);
        if (!await automation.ClickOnceAsync("created player play button", geometry,
                current => current.PlayerPlayButton(playerListIndex), menuActionDelay, cancellationToken))
        {
            return false;
        }

        await automation.DelayAsync(menuActionDelay, cancellationToken);
        return true;
    }

    public async Task<bool> CreateWorldAsync(AutoCreateWorldSettings settings, TerrariaMenuGeometry geometry,
        CancellationToken token)
    {
        if (!TerrariaLegacy1449SeedText.TryBuild(settings, out string seed, out string detail))
        {
            RecordFailure(AutomationResult.Failure("Terraria 1.4.4.9 cannot use one of the selected seed options.",
                "Could not build the 1.4.4.9 world seed: " + detail));
            return false;
        }

        if (WorldSeedFilterEvaluator.IsEnabledFor(settings))
            settings = TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => TerrariaSeedRandom.NextShared(2) + 1);

        if (!await automation.ClickAsync("new world", geometry, g => g.SelectMenuNewButton(), menuActionDelay, token) ||
            !await automation.ClickAsync("world size", geometry, g => g.WorldSizeButton(settings.WorldSize), menuActionDelay, token) ||
            !await automation.ClickAsync("world difficulty", geometry, g => g.WorldDifficultyButton(settings.WorldDifficulty), menuActionDelay, token) ||
            !await automation.ClickAsync("world evil", geometry, g => g.WorldEvilButton(settings.WorldEvil), shortActionDelay, token) ||
            !await FilterLegacySeedAsync(settings, geometry, token)) return false;

        if (!string.IsNullOrWhiteSpace(seed))
        {
            if (!await automation.ClickAsync("world seed field", geometry, g => g.WorldSeedFieldButton(), menuActionDelay, token) ||
                !await EnterTextAsync("world seed", seed, geometry, token)) return false;
        }
        return await automation.ClickAsync("create world", geometry, g => g.CreateWorldButton(), shortActionDelay, token);
    }

    private async Task<bool> ApplyPlayerTemplateAsync(PlayerAppearanceTemplate template, TerrariaMenuGeometry geometry,
        CancellationToken token)
    {
        if (!await automation.ClickAsync("character gender tab", geometry,
                g => g.CharacterTemplateCategoryButton(), shortActionDelay, token)) return false;
        await using var clipboard = await ClipboardBackupScope.SetTextAsync(template.Code, automation.DelayAsync, token);
        return await automation.ClickAsync("paste player template", geometry, g => g.CharacterTemplatePasteButton(),
            menuActionDelay, token, beforePress: clipboard.EnsureTextAsync);
    }

    private async Task<bool> ApplyPlayerDifficultyAsync(string playerDifficulty, TerrariaMenuGeometry geometry,
        CancellationToken token)
    {
        string difficulty = AutoCreatePlayerDifficulty.Normalize(playerDifficulty);
        if (difficulty == AutoCreatePlayerDifficulty.Softcore) return true;
        return await automation.ClickAsync("character info tab", geometry, g => g.PlayerDifficultyMenuButton(), shortActionDelay, token) &&
            await automation.ClickAsync($"player difficulty {difficulty}", geometry, g => g.PlayerDifficultyButton(difficulty),
                shortActionDelay, token);
    }

    private int ResolveCreatedPlayerListIndex(
        TerrariaMenuGeometry geometry,
        int fallbackIndex,
        string? createdPlayerFileName,
        string normalizedPlayerName)
    {
        IReadOnlyList<TerrariaPlayerSelectionEntry> players = savePreparation.ReadPlayerSelectionEntries(
            createdPlayerFileName,
            normalizedPlayerName);
        int resolvedIndex = TerrariaPlayerSelectionIndexResolver.ResolveCreatedPlayerIndex(
            players,
            createdPlayerFileName,
            fallbackIndex);
        AppLog.ForSource().LogInformation(
            $"Create world automation selected player index {resolvedIndex}; " +
            $"profile={geometry.Profile.Kind}, createdFile={createdPlayerFileName ?? "<unknown>"}, " +
            $"playerCount={players.Count}, fallbackIndex={fallbackIndex}.");
        return resolvedIndex;
    }

    private async Task<bool> EnterTextAsync(string label, string text, TerrariaMenuGeometry geometry,
        CancellationToken token)
    {
        automation.ThrowIfCancellationRequested(token);
        await using var clipboard = await ClipboardBackupScope.SetTextAsync(text.Trim(), automation.DelayAsync, token);
        automation.Window.PressModifiedKey(Keys.ControlKey, Keys.A);
        await automation.DelayAsync(shortActionDelay, token);
        await clipboard.EnsureTextAsync(token);
        automation.ThrowIfCancellationRequested(token);
        automation.Window.PressModifiedKey(Keys.ControlKey, Keys.V);
        await automation.DelayAsync(shortActionDelay, token);
        return await automation.ClickAsync("submit " + label, geometry, g => g.VirtualKeyboardSubmitButton(), menuActionDelay, token);
    }

    private async Task<bool> FilterLegacySeedAsync(AutoCreateWorldSettings settings, TerrariaMenuGeometry geometry,
        CancellationToken token)
    {
        if (!WorldSeedFilterEvaluator.IsEnabledFor(settings)) return true;
        try
        {
            var session = automation.Session ?? throw new InvalidOperationException("No game session is bound.");
            var runtime = await TerrariaRuntimeLayoutCache.Shared.GetAsync(session.Identity, null, token);
            using var process = session.OpenProcess();
            var reader = new TerrariaVisibleSeedReader(new ProcessMemoryReader(process),
                runtime.SeedUi ?? throw new InvalidDataException("No seed field is available for the current game."),
                automation.DelayAsync);
            using var evaluator = new WorldSeedFilterEvaluator();
            var loop = new VisibleSeedLoop(evaluator, message => AppLog.ForSource().LogDebug(message));
            var result = await loop.RunAsync(settings, geometry.Profile,
                new TerrariaLegacy1449SeedRandomizer(automation, geometry), reader, token);
            AppLog.Event(LogLevel.Information, "Filter", "filter.end", new { result.Status, result.Attempts });
            if (result.Accepted) return true;
            RecordFailure(AutomationResult.Failure("Could not choose an accepted world seed.",
                BuildLoopFailureDetail(result.Status.ToString(), result.Attempts.ToString(), result.Detail, settings,
                    geometry, geometry.WorldAdvancedSeedButton()), failureCode: "filter.failed", stage: "Seed filtering"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordFailure(AutomationResult.Failure("Could not choose an accepted world seed.",
                "Legacy world seed filtering failed.", ex, failureCode: "filter.failed", stage: "Seed filtering"));
        }
        return false;
    }

    private string BuildLoopFailureDetail(
        string status,
        string attempts,
        string detail,
        AutoCreateWorldSettings settings,
        TerrariaMenuGeometry geometry,
        Point randomizeTarget)
    {
        int clientWidth = (int)Math.Round(geometry.LogicalWidth * geometry.Scale);
        int clientHeight = (int)Math.Round(geometry.LogicalHeight * geometry.Scale);
        string diagnostic =
            $"status={status}; attempts={attempts}; menuProfile={geometry.Profile.Name}; " +
            $"clientSize={clientWidth}x{clientHeight}; uiScale={geometry.Scale:0.###}; " +
            $"randomizeTarget=({randomizeTarget.X}, {randomizeTarget.Y}); " +
            $"world={settings.WorldSize}/{settings.WorldDifficulty}/{settings.WorldEvil}; " +
            $"pyramidFilter={settings.EnablePyramidFilter}; pyramidItemMask={settings.PyramidFilterItemMask}; " +
            $"crimsonFilter={settings.RequireCrimsonBetweenDungeonAndSpawn}; crimsonDistance={settings.CrimsonDistance}; " +
            $"jungleDepth={settings.JungleRouteDepth}; resourceItemMask={settings.ResourceFilterItemMask}; " +
            $"lifeCrystalMinimum={settings.ResourceFilterLifeCrystalMinimum}; " +
            $"spelunkerMinimum={settings.ResourceFilterSpelunkerPotionMinimum}; " +
            $"featherfallMinimum={settings.ResourceFilterFeatherfallPotionMinimum}; detail={detail}";
        return string.IsNullOrWhiteSpace(automation.LastFailureDiagnostic)
            ? diagnostic
            : diagnostic + "; lastFailedStep=" + automation.LastFailureDiagnostic;
    }

    private sealed class TerrariaLegacy1449SeedRandomizer : IVisibleSeedRandomizer
    {
        private readonly TerrariaAutomationContext automation;
        private readonly TerrariaMenuGeometry geometry;

        public TerrariaLegacy1449SeedRandomizer(
            TerrariaAutomationContext automation,
            TerrariaMenuGeometry geometry)
        {
            this.automation = automation;
            this.geometry = geometry;
        }

        public Task<bool> RandomizeVisibleSeedAsync(int attempt, CancellationToken cancellationToken)
        {
            return automation.ClickAsync(
                $"randomize 1.4.4.9 visible seed pre-screen attempt {attempt}",
                geometry,
                static current => current.WorldAdvancedSeedButton(),
                TimeSpan.Zero,
                cancellationToken,
                skipPreClickDelay: attempt > 1);
        }
    }

    private void RecordFailure(AutomationResult result)
    {
        if (result.Failed)
        {
            lastFailure = result;
        }
    }

    private async Task<bool> WaitForNewOrChangedSaveFileAsync(
        string step,
        Dictionary<string, DateTime> before,
        string directoryName,
        string pattern,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        return await automation.RunStepAsync(
            $"wait for {step}",
            ct => WaitForNewOrChangedSaveFileOnceAsync(step, before, directoryName, pattern, timeout, ct),
            cancellationToken);
    }

    private async Task<bool> WaitForNewOrChangedSaveFileOnceAsync(
        string step,
        Dictionary<string, DateTime> before,
        string directoryName,
        string pattern,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow <= deadline)
        {
            automation.ThrowIfCancellationRequested(cancellationToken);
            Dictionary<string, DateTime> after = savePreparation.SnapshotSaveFiles(directoryName, pattern);
            if (TerrariaSavePreparation.FindNewOrChangedSaveFile(before, after) is not null)
            {
                return true;
            }

            await automation.DelayAsync(SavePollInterval, cancellationToken);
        }

        automation.RecordFailure(step, $"No new or changed save file was observed within {timeout.TotalMilliseconds:F0} ms.");
        return false;
    }
}
