using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Tests;

internal static class CreationWorkflowTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Async("shared modern creation releases generation early and only hovers the exact seed when skipping", TestSuite.Flow, Creation);
        yield return TestCase.Async("shared practice installation checks focus and waits for an acknowledged install", TestSuite.Flow, Practice);
        yield return TestCase.Async("automation shutdown awaits cancellation cleanup and refuses new input", TestSuite.Flow, Shutdown);
    }

    private static async Task Practice(CancellationToken token)
    {
        var menu = new ScriptedMenu("", Change.None);
        var workflow = new ModernCreationWorkflow<TerrariaMenuSnapshot>(menu);
        int installs = 0;
        Task Install(CancellationToken ct)
        {
            Check.Equal(token, ct);
            Check.Equal(TerrariaMenuPage.Main, menu.CurrentPage);
            installs++;
            return Task.CompletedTask;
        }
        menu.Focused = false;
        await Check.ThrowsAsync<InvalidOperationException>(() => workflow.OpenPracticeAsync(Install, token));
        Check.Equal(0, installs);
        menu.Focused = true;
        await Check.ThrowsAsync<IOException>(() => workflow.OpenPracticeAsync(_ => throw new IOException("install"), token));
        Check.Equal(TerrariaMenuPage.Main, menu.CurrentPage);
        await workflow.OpenPracticeAsync(Install, token);
        Check.Equal(1, installs);
        Check.Equal(TerrariaMenuPage.PlayerSelect, menu.CurrentPage);
        Check.Equal(0, menu.Creates);
    }

    private static async Task Shutdown(CancellationToken token)
    {
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool released = false;
        using var runner = new AutomationRunner<int>("test", async (_, ct) =>
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            finally { await cleanup.Task.WaitAsync(token); }
            return AutomationResult.Success("unexpected");
        }, () => released = true);
        var run = runner.StartAsync(1, token);
        var stopping = runner.StopAsync();
        Check.False(stopping.IsCompleted);
        Check.False(released);
        Check.True((await runner.StartAsync(2, token)).Cancelled);
        cleanup.SetResult();
        await stopping;
        Check.True((await run).Cancelled);
        Check.False(runner.IsRunning);
    }

    private enum Change { None, Skip, SkipUnavailable, SeedDuringFilter, SeedAtPress, WrongWorld, AmbiguousPlayer, ChangedText, Installed, InstalledSkip, Enter }

    private static async Task Creation(CancellationToken token)
    {
        using var directory = new TestDirectory();
        foreach (Change change in Enum.GetValues<Change>())
        {
            bool skip = change is Change.Skip or Change.InstalledSkip;
            bool installed = change is Change.Installed or Change.InstalledSkip;
            bool enter = change is Change.Enter or Change.WrongWorld;
            var options = new AutoCreateWorldSettings
            {
                EnableSeedFiltering = !skip,
                EnablePyramidFilter = true,
                SkipAdvancedSeedMenu = skip || change == Change.SkipUnavailable,
                WorldSize = AutoCreateWorldSize.Small,
                WorldDifficulty = AutoCreateWorldDifficulty.Classic,
                WorldEvil = AutoCreateWorldEvil.Crimson
            };
            string path = directory.Combine(change + ".wld");
            string saved = change switch { Change.WrongWorld => "7", Change.Skip => "1", _ => "3" };
            WorldMetadataFixture.Write(path, new(saved, 1, 1, true, 0));
            var menu = new ScriptedMenu(path, change);
            int checks = 0;
            int afterCreate = 0;
            try
            {
                var result = await new ModernCreationWorkflow<TerrariaMenuSnapshot>(menu).RunAsync(options, null,
                    _ => Task.FromResult(installed ? path : null), (_, seed, _) =>
                    {
                        checks++;
                        if (change == Change.SeedDuringFilter) menu.Drift();
                        return Task.FromResult(seed == "2" ? WorldSeedFilterPrediction.Rejected("fixture", null)
                            : WorldSeedFilterPrediction.Accepted("fixture", null));
                    }, _ => { afterCreate++; return Task.CompletedTask; }, token, enterWorld: enter);
                Check.True(change is Change.None or Change.Skip or Change.SkipUnavailable or Change.Installed or Change.InstalledSkip or Change.Enter);
                Check.Equal(installed || skip || enter ? path : null, result.WorldPath);
                Check.Equal(skip ? path : null, menu.HoveredWorld);
                Check.Equal(installed || skip || enter ? TerrariaMenuPage.WorldSelect : TerrariaMenuPage.Generating, menu.CurrentPage);
                Check.Equal(installed || skip ? 0 : 2, checks);
                Check.Equal(installed ? 0 : 1, menu.Creates);
                Check.Equal(menu.Creates, afterCreate);
                Check.Equal(installed ? 1 : skip || enter ? 2 : 0, menu.WorldListReads);
            }
            catch (InvalidDataException)
            {
                Check.True(change is Change.SeedDuringFilter or Change.SeedAtPress or Change.WrongWorld or Change.AmbiguousPlayer or Change.ChangedText);
                Check.Equal(change == Change.WrongWorld ? 1 : 0, menu.Creates);
            }
        }
    }

    private sealed class ScriptedMenu(string path, Change change) : ICreationMenu<TerrariaMenuSnapshot>
    {
        private TerrariaMenuSnapshot state = TerrariaMenuSnapshot.Unknown("") with
        {
            Valid = true, Page = TerrariaMenuPage.Main, WorldWidth = 4200, GameMode = 0, Evil = 1, PlayerDifficulty = 0,
            CharacterCategory = 0, Text = "", Seed = "1", ActivePlayerPath = "player.plr"
        };
        private bool playerCreated;
        public int Creates { get; private set; }
        public int WorldListReads { get; private set; }
        public string? HoveredWorld { get; private set; }
        public Task HoverWorldSeedAsync(string worldPath, CancellationToken token)
        {
            HoveredWorld = worldPath;
            return Task.CompletedTask;
        }
        public void Drift() => state = state with { Seed = "17" };
        public bool Focused { get; set; } = true;
        public TerrariaMenuPage CurrentPage => state.Page;
        public void RequireFocus()
        {
            if (!Focused) throw new InvalidOperationException("focus lost");
        }
        public Task PasteAsync(PlayerAppearanceTemplate template, CancellationToken token) => throw new NotSupportedException();
        public (bool[] Options, string[] Secrets) ReadSeedOptions(TerrariaMenuSnapshot menu) =>
            ([true, false, false, false, false, false, false, false, false, false], []);

        public Task EnterTextAsync(string text, CancellationToken token)
        {
            state = state with { Text = change == Change.ChangedText ? "other" : text };
            return Task.CompletedTask;
        }

        public Task<TerrariaMenuSnapshot> WaitAsync(string step, Func<TerrariaMenuSnapshot, bool> predicate, CancellationToken token,
            TimeSpan? timeout = null, TimeSpan? interval = null)
        {
            if (state.Page == TerrariaMenuPage.Generating) state = state with { Page = TerrariaMenuPage.WorldSelect };
            Check.True(predicate(state));
            return Task.FromResult(state);
        }

        public Task<IReadOnlyList<string>> ReadFilesAsync(bool players, CancellationToken token)
        {
            if (!players) WorldListReads++;
            IReadOnlyList<string> result = players
                ? !playerCreated ? [] : change == Change.AmbiguousPlayer ? ["player.plr", "other.plr"] : ["player.plr"]
                : Creates > 0 || change is Change.Installed or Change.InstalledSkip ? [path] : [];
            return Task.FromResult(result);
        }

        public Task ClickCreationAsync(TerrariaMenuButton button, TerrariaMenuPage from, TerrariaMenuPage to,
            CancellationToken token, int index, string? filePath, Func<TerrariaMenuSnapshot, bool>? completed,
            Action<TerrariaMenuSnapshot>? beforePress)
        {
            Check.Equal(from, state.Page);
            if (button == TerrariaMenuButton.CreateWorld && change == Change.SeedAtPress) Drift();
            beforePress?.Invoke(state);
            if (button == TerrariaMenuButton.Submit) playerCreated = true;
            if (button == TerrariaMenuButton.CreateWorld) Creates++;
            if (button == TerrariaMenuButton.RandomSeed)
                state = state with { Seed = state.Seed == "1" ? "2" : "3" };
            state = state with { Page = to };
            Check.True(completed?.Invoke(state) ?? true);
            return Task.CompletedTask;
        }
    }
}
