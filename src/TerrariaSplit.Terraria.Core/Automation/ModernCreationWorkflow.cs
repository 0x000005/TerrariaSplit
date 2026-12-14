namespace TerrariaSplit.Terraria.Automation;

internal enum TerrariaMenuPage { Unknown, Main, PlayerSelect, Character, Keyboard, WorldSelect, World, Advanced, Generating, InWorld }
internal enum TerrariaMenuButton
{
    SinglePlayer, NewPlayer, CharacterInfo, CharacterClothing, PasteTemplate, PlayerDifficulty,
    CreatePlayer, Submit, PlayPlayer, NewWorld, WorldSize, WorldDifficulty, WorldEvil,
    WorldSeed, AdvancedMenu, RandomSeed, AdvancedSeed, SpecialSeed, ApplySeed, CreateWorld, DisplayWorldSeed
}

internal interface ICreationSnapshot
{
    TerrariaMenuPage Page { get; }
    bool Ready { get; }
    string? Text { get; }
    string? Seed { get; }
    bool SeedTextIsSpecial { get; }
    int Width { get; }
    int Mode { get; }
    int Evil { get; }
    int? PlayerDifficulty { get; }
    int? CharacterCategory { get; }
    string? ActivePlayerPath { get; }
}

internal interface ICreationMenu<T> where T : class, ICreationSnapshot
{
    Task<T> WaitAsync(string step, Func<T, bool> completed, CancellationToken token,
        TimeSpan? timeout = null, TimeSpan? interval = null);
    Task EnterTextAsync(string text, CancellationToken token);
    Task ClickCreationAsync(TerrariaMenuButton button, TerrariaMenuPage from, TerrariaMenuPage to,
        CancellationToken token, int index = 0, string? path = null, Func<T, bool>? completed = null,
        Action<T>? beforePress = null);
    Task PasteAsync(PlayerAppearanceTemplate template, CancellationToken token);
    Task HoverWorldSeedAsync(string worldPath, CancellationToken token);
    Task<IReadOnlyList<string>> ReadFilesAsync(bool players, CancellationToken token);
    (bool[] Options, string[] Secrets) ReadSeedOptions(T menu);
    void RequireFocus();
}

// A null world path means Terraria acknowledged generation and no further input was requested.
internal sealed record CreatedGameFiles(string PlayerPath, string? WorldPath);

/// <summary>All modern clients follow this sequence. The platform supplies only live observations and input.</summary>
internal sealed class ModernCreationWorkflow<T>(ICreationMenu<T> menu) where T : class, ICreationSnapshot
{
    private static readonly StringComparer FileComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public async Task<CreatedGameFiles> RunAsync(AutoCreateWorldSettings settings, PlayerAppearanceTemplate? template,
        Func<CancellationToken, Task<string?>> prepare,
        Func<AutoCreateWorldSettings, string, CancellationToken, Task<WorldSeedFilterPrediction>> evaluate,
        Func<CancellationToken, Task> afterCreate, CancellationToken token, bool enterWorld = false)
    {
        token.ThrowIfCancellationRequested();
        bool filter = WorldFilterRequest.IsEnabled(settings);
        foreach (string seed in AutoCreateSeedList.Parse(settings.SpecialSeeds))
            if (!AutoCreateSpecialWorldSeed.TryNormalize(seed, out _)) throw new InvalidDataException("Unknown special seed: " + seed);
        string? installed = await OpenPlayerListAsync(prepare, token);
        string player = await CreatePlayerAsync(settings, template, token);
        bool hoverSeed = !enterWorld && AutoCreateSeedMenuPolicy.ShouldSkip(settings);
        bool waitForSave = hoverSeed || enterWorld;
        var worlds = installed is not null || waitForSave ? await menu.ReadFilesAsync(false, token) : [];
        if (installed is not null)
        {
            if (!worlds.Contains(installed, FileComparer))
                throw new InvalidDataException("The installed world is absent from the live world list.");
            if (hoverSeed) await TryHoverWorldSeedAsync(installed, token);
            return new(player, installed);
        }

        if (filter) settings = TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => TerrariaSeedRandom.NextShared(2) + 1);
        var plan = new ModernCreationPlan(settings);
        await menu.ClickCreationAsync(TerrariaMenuButton.NewWorld, TerrariaMenuPage.WorldSelect, TerrariaMenuPage.World, token);
        string? accepted = null;
        foreach (var step in plan.Steps())
        {
            switch (step.Action)
            {
                case WorldMenuAction.Bootstrap:
                case WorldMenuAction.FixedSeed:
                    await EnterSeedAsync(step.Text, step.Action == WorldMenuAction.Bootstrap, token);
                    break;
                case WorldMenuAction.Size:
                    await SetWorldOptionAsync(TerrariaMenuButton.WorldSize, step.Index, s => s.Width == plan.Width, token);
                    break;
                case WorldMenuAction.Difficulty:
                    await SetWorldOptionAsync(TerrariaMenuButton.WorldDifficulty, step.Index, s => s.Mode == step.Index, token);
                    break;
                case WorldMenuAction.Evil:
                    await SetWorldOptionAsync(TerrariaMenuButton.WorldEvil, step.Index, s => s.Evil == step.Index, token);
                    break;
                case WorldMenuAction.Advanced:
                    await menu.ClickCreationAsync(TerrariaMenuButton.AdvancedMenu, TerrariaMenuPage.World, TerrariaMenuPage.Advanced, token);
                    break;
                case WorldMenuAction.Special:
                    await menu.ClickCreationAsync(TerrariaMenuButton.SpecialSeed, TerrariaMenuPage.Advanced, TerrariaMenuPage.Advanced,
                        token, step.Index, completed: s => menu.ReadSeedOptions(s).Options[step.Index]);
                    break;
                case WorldMenuAction.RandomSeed:
                    accepted = await RandomizeAsync(settings, plan, filter, evaluate, token);
                    break;
                case WorldMenuAction.ApplySeed:
                    await menu.ClickCreationAsync(TerrariaMenuButton.ApplySeed, TerrariaMenuPage.Advanced, TerrariaMenuPage.World, token,
                        beforePress: s => RequireCandidate(s, settings, plan, accepted));
                    break;
                default:
                    throw new InvalidOperationException("Unknown world menu action: " + step.Action);
            }
        }

        T final = await menu.WaitAsync("final world options", s => s.Page == TerrariaMenuPage.World && s.Ready && s.Seed is not null, token);
        RequireCandidate(final, settings, plan, accepted);
        var expected = WorldCreationExpectation.Capture(final, menu.ReadSeedOptions(final));
        await menu.ClickCreationAsync(TerrariaMenuButton.CreateWorld, TerrariaMenuPage.World, TerrariaMenuPage.Generating,
            token, beforePress: current =>
            {
                if (!expected.MatchesMenu(current, menu.ReadSeedOptions(current)))
                    throw new InvalidDataException("The accepted seed or world options changed before the final create press.");
            });
        await afterCreate(token);
        if (!waitForSave) return new(player, null);
        await menu.WaitAsync("world generation and save", s => s.Page == TerrariaMenuPage.WorldSelect && s.Ready,
            token, AutomationRetryPolicy.GenerationTimeout, AutomationRetryPolicy.GenerationPollInterval);
        string world = UniqueNewFile(worlds, await menu.ReadFilesAsync(false, token), "world");
        if (!TerrariaWorldFileMetadataReader.TryRead(world, out var metadata, out string error))
            throw new InvalidDataException("The game-created world is not a verified complete save: " + error);
        if (!expected.MatchesSaved(metadata))
            throw new InvalidDataException("The saved seed or options differ from the acknowledged creation options.");
        if (hoverSeed) await TryHoverWorldSeedAsync(world, token);
        return new(player, world);
    }

    private async Task TryHoverWorldSeedAsync(string worldPath, CancellationToken token)
    {
        try { await menu.HoverWorldSeedAsync(worldPath, token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "Automation", "world-seed.hover-unavailable",
                new { worldPath, diagnostic = ex.Message });
        }
    }

    public Task OpenPracticeAsync(Func<CancellationToken, Task> install, CancellationToken token) =>
        OpenPlayerListAsync(async ct =>
        {
            await install(ct);
            return null;
        }, token);

    private async Task<string?> OpenPlayerListAsync(Func<CancellationToken, Task<string?>> prepare, CancellationToken token)
    {
        await menu.WaitAsync("main menu", s => s.Page == TerrariaMenuPage.Main && s.Ready, token);
        menu.RequireFocus();
        string? installed;
        try { installed = await prepare(token); }
        catch (Exception ex)
        {
            ex.Data["AutomationStage"] ??= "prepare saves";
            throw;
        }
        await menu.WaitAsync("main menu after save preparation", s => s.Page == TerrariaMenuPage.Main && s.Ready, token);
        await menu.ClickCreationAsync(TerrariaMenuButton.SinglePlayer, TerrariaMenuPage.Main, TerrariaMenuPage.PlayerSelect, token);
        return installed;
    }

    private Task SetWorldOptionAsync(TerrariaMenuButton button, int index, Func<T, bool> completed, CancellationToken token) =>
        menu.ClickCreationAsync(button, TerrariaMenuPage.World, TerrariaMenuPage.World, token, index, completed: completed);

    private async Task<string> CreatePlayerAsync(AutoCreateWorldSettings settings, PlayerAppearanceTemplate? template, CancellationToken token)
    {
        var players = await menu.ReadFilesAsync(true, token);
        await menu.ClickCreationAsync(TerrariaMenuButton.NewPlayer, TerrariaMenuPage.PlayerSelect, TerrariaMenuPage.Character, token);
        if (template is not null)
        {
            await menu.ClickCreationAsync(TerrariaMenuButton.CharacterClothing, TerrariaMenuPage.Character, TerrariaMenuPage.Character,
                token, completed: s => s.CharacterCategory == 1);
            await menu.PasteAsync(template, token);
        }
        await menu.ClickCreationAsync(TerrariaMenuButton.CharacterInfo, TerrariaMenuPage.Character, TerrariaMenuPage.Character,
            token, completed: s => s.CharacterCategory == 0);
        int difficulty = ModernCreationPlan.PlayerDifficulty(settings.PlayerDifficulty);
        await menu.ClickCreationAsync(TerrariaMenuButton.PlayerDifficulty, TerrariaMenuPage.Character, TerrariaMenuPage.Character,
            token, difficulty, completed: s => s.PlayerDifficulty == difficulty);
        await menu.ClickCreationAsync(TerrariaMenuButton.CreatePlayer, TerrariaMenuPage.Character, TerrariaMenuPage.Keyboard, token);
        string name = ModernCreationPlan.PlayerName(settings.PlayerName);
        await menu.EnterTextAsync(name, token);
        await menu.ClickCreationAsync(TerrariaMenuButton.Submit, TerrariaMenuPage.Keyboard, TerrariaMenuPage.PlayerSelect,
            token, beforePress: s => RequireText(s, name));
        string path = UniqueNewFile(players, await menu.ReadFilesAsync(true, token), "player");
        await menu.ClickCreationAsync(TerrariaMenuButton.PlayPlayer, TerrariaMenuPage.PlayerSelect, TerrariaMenuPage.WorldSelect,
            token, path: path, completed: s => FileComparer.Equals(s.ActivePlayerPath, path));
        return path;
    }

    private static string UniqueNewFile(IReadOnlyList<string> before, IReadOnlyList<string> after, string kind)
    {
        string[] added = after.Except(before, FileComparer).ToArray();
        if (added.Length != 1 || string.IsNullOrWhiteSpace(added[0]))
            throw new InvalidDataException($"Expected one new {kind} in the live save list, found {added.Length}.");
        return added[0];
    }

    private static void RequireText(T snapshot, string expected)
    {
        if (snapshot.Text != expected) throw new InvalidDataException("The acknowledged keyboard text changed before submission.");
    }

    private async Task EnterSeedAsync(string seed, bool bootstrap, CancellationToken token)
    {
        var page = bootstrap ? TerrariaMenuPage.World : TerrariaMenuPage.Advanced;
        await menu.ClickCreationAsync(bootstrap ? TerrariaMenuButton.WorldSeed : TerrariaMenuButton.AdvancedSeed,
            page, TerrariaMenuPage.Keyboard, token);
        await menu.EnterTextAsync(seed, token);
        await menu.ClickCreationAsync(TerrariaMenuButton.Submit, TerrariaMenuPage.Keyboard, page, token,
            completed: s => MatchesInput(s, seed), beforePress: s => RequireText(s, seed));
    }

    private bool MatchesInput(T current, string seed)
    {
        var (options, secrets) = menu.ReadSeedOptions(current);
        return ModernCreationPlan.SeedSubmissionMatches(seed, current.Seed, current.Width, current.Mode, current.Evil, options, secrets);
    }

    private void RequireCandidate(T current, AutoCreateWorldSettings settings, ModernCreationPlan plan, string? accepted)
    {
        if (plan.FixedSeed.Length > 0)
        {
            if (!MatchesInput(current, plan.FixedSeed)) throw new InvalidDataException("The submitted fixed seed changed before creation.");
            return;
        }
        if ((accepted is not null && current.Seed != accepted) || current.Width != plan.Width ||
            current.Mode != plan.Mode || current.Evil != plan.Evil)
            throw new InvalidDataException("The accepted random seed or world options changed before creation.");
        var (options, secrets) = menu.ReadSeedOptions(current);
        if (!options.SequenceEqual(plan.ExpectedSpecialSeeds) ||
            !secrets.SequenceEqual(AutoCreateSeedList.Parse(settings.SecretSeeds), StringComparer.Ordinal))
            throw new InvalidDataException("The special or secret seed options differ from the requested settings.");
    }

    private async Task<string> RandomizeAsync(AutoCreateWorldSettings settings, ModernCreationPlan plan, bool filter,
        Func<AutoCreateWorldSettings, string, CancellationToken, Task<WorldSeedFilterPrediction>> evaluate,
        CancellationToken token)
    {
        int failures = 0;
        int attempts = 0;
        const TerrariaMenuPage page = TerrariaMenuPage.Advanced;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            T before = await menu.WaitAsync("random seed source", s => s.Page == page && s.Ready && s.Seed is not null, token);
            bool Changed(T s) => ModernCreationPlan.SeedChanged(before.Seed, s.Seed);
            await menu.ClickCreationAsync(TerrariaMenuButton.RandomSeed, page, page, token, completed: Changed);
            T current = await menu.WaitAsync("changed visible seed", s => s.Page == page && s.Ready && Changed(s), token);
            string seed = current.Seed!;
            RequireCandidate(current, settings, plan, seed);
            if (!filter) return seed;
            attempts++;
            using var evaluation = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<WorldSeedFilterPrediction> pending = evaluate(settings, seed, evaluation.Token);
            WorldSeedFilterPrediction result;
            try
            {
                while (!pending.IsCompleted)
                {
                    token.ThrowIfCancellationRequested();
                    menu.RequireFocus();
                    await Task.WhenAny(pending, Task.Delay(25, token));
                }
                result = await pending;
            }
            catch
            {
                await evaluation.CancelAsync();
                _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }

            failures = WorldSeedFilterFailurePolicy.Advance(failures, result);
            if (result.IsFatal || WorldSeedFilterFailurePolicy.ShouldStop(failures))
            {
                string reason = result.IsFatal ? result.Detail : WorldSeedFilterFailurePolicy.FormatLimitReached(failures, result);
                var exception = new InvalidOperationException($"Seed filtering stopped after {attempts} attempts: {reason}");
                exception.Data["AutomationStage"] = "Seed filtering";
                throw exception;
            }
            T checkedMenu = await menu.WaitAsync("filtered seed unchanged", s => s.Page == page && s.Ready, token);
            RequireCandidate(checkedMenu, settings, plan, seed);
            if (result.AcceptSeed)
            {
                AppLog.Event(LogLevel.Information, "Filter", "filter.accepted", new { attempts, seed });
                return seed;
            }
            AppLog.Debug("filter.candidate.rejected", new { attempts, result.Kind });
        }
    }
}
