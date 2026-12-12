using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Foreground;

public sealed record LinuxForegroundWorldCreationResult(bool Succeeded, bool EnteredWorld,
    string? PlayerPath, string? WorldPath, string Diagnostic)
{
    public AppFault? Fault { get; init; }
}

/// <summary>
/// Ordinary native-client creation through observed menus and real X11 input.
/// The caller supplies the selected process; no game launch, injection, or headless fallback occurs here.
/// </summary>
public sealed class LinuxForegroundWorldCreator(ILinuxWorldSeedFilter? seedFilter = null)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public Task<LinuxForegroundWorldCreationResult> CreateAsync(LinuxTerrariaProcessInfo process,
        AutoCreateWorldSettings settings, bool enterWorld, CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? beforeCreateAtMainMenu = null) =>
        CreateCoreAsync(process, settings, enterWorld, cancellationToken, installing: false, async token =>
        {
            if (beforeCreateAtMainMenu is not null) await beforeCreateAtMainMenu(token).ConfigureAwait(false);
            return null;
        });

    public Task<LinuxForegroundWorldCreationResult> PrepareInstalledWorldAsync(LinuxTerrariaProcessInfo process,
        AutoCreateWorldSettings settings, Func<CancellationToken, Task<string>> installAtMainMenu, bool enterWorld,
        CancellationToken cancellationToken = default) =>
        CreateCoreAsync(process, settings, enterWorld, cancellationToken, installing: true, async token =>
        {
            string path = await installAtMainMenu(token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("World installation did not return an exact save path.");
            return path;
        });

    private async Task<LinuxForegroundWorldCreationResult> CreateCoreAsync(LinuxTerrariaProcessInfo process,
        AutoCreateWorldSettings settings, bool enterWorld, CancellationToken token, bool installing,
        Func<CancellationToken, Task<string?>> prepare)
    {
        var snapshot = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!PlayerAppearanceTemplate.TryParse(snapshot.PlayerTemplateCode, out var template))
                return new(false, false, null, null, PlayerAppearanceTemplate.InvalidMessage);
            if (!LinuxGameSupport.CanAttempt(TerrariaFeature.ForegroundWorldCreation, process.GameVersion))
                throw new InvalidOperationException($"Native foreground automation requires Terraria {LinuxGameSupport.Family}.");
            if (!installing && WorldFilterRequest.IsEnabled(snapshot) && seedFilter is null)
                throw new InvalidOperationException("The requested native seed filter is unavailable.");
            await LinuxForegroundWindowActivation.ActivateAsync(process, token).ConfigureAwait(false);
            using var input = new X11ForegroundInput(process);
            var session = new CreationMenu(input, new LinuxMenuObserver(process));
            var workflow = new ModernCreationWorkflow<LinuxMenuSnapshot>(session);
            var files = await workflow.RunAsync(snapshot, template, prepare,
                (options, seed, ct) => EvaluateAsync(process, options, seed, ct),
                ct => TerrariaSplit.Linux.Zenith.LinuxZenithStarCatchAutomation.RunAsync(process, snapshot, input, ct), token)
                .ConfigureAwait(false);
            if (enterWorld)
                await session.ClickAsync("PlayWorld", TerrariaMenuPage.WorldSelect, s => s.Page == TerrariaMenuPage.InWorld &&
                    s.ActivePlayerPath == files.PlayerPath && s.ActiveWorldPath == files.WorldPath,
                    token, filePath: files.WorldPath, timeout: TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            else await TryHoverWorldSeedAsync(session, files.WorldPath, token).ConfigureAwait(false);
            return new(true, enterWorld, files.PlayerPath, files.WorldPath, "World creation completed.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            return new(false, false, null, null, exception.Message)
                { Fault = AutomationResult.WorldFailure(exception).RecordFailure().Fault };
        }
        finally { gate.Release(); }
    }

    private async Task<WorldSeedFilterPrediction> EvaluateAsync(LinuxTerrariaProcessInfo process,
        AutoCreateWorldSettings settings, string seed, CancellationToken token)
    {
        var plan = new ModernCreationPlan(settings);
        var metadata = new TerrariaWorldSeedMetadata(string.Join("|", AutoCreateSeedList.Parse(settings.SecretSeeds).Append(seed)),
            plan.Size, plan.Mode + 1, plan.Evil == 1, TerrariaWorldSeedOptions.SpecialSeedMask(settings.SpecialSeeds));
        var result = await seedFilter!.EvaluateAsync(settings, metadata, process.GameVersion, token).ConfigureAwait(false);
        if (!result.Available) return WorldSeedFilterPrediction.Unavailable(result.Diagnostic);
        if (result.CandidateFailure) return WorldSeedFilterPrediction.CandidateFailure(result.Diagnostic, null);
        return result.Accepted
            ? WorldSeedFilterPrediction.Accepted(result.Diagnostic, null)
            : WorldSeedFilterPrediction.Rejected(result.Diagnostic, null);
    }

    private sealed class CreationMenu(X11ForegroundInput input, LinuxMenuObserver reader) :
        MenuSession(input, reader), ICreationMenu<LinuxMenuSnapshot>
    {
        public void RequireFocus() => RequireForeground();

        public Task ClickCreationAsync(TerrariaMenuButton button, TerrariaMenuPage from, TerrariaMenuPage to,
            CancellationToken token, int index, string? path, Func<LinuxMenuSnapshot, bool>? completed,
            Action<LinuxMenuSnapshot>? beforePress) =>
            ClickAsync(button.ToString(), from, s => s.Page == to && (to == TerrariaMenuPage.Generating || s.Ready)
                && (completed?.Invoke(s) ?? true), token, index, path, idempotent: from == to,
                beforePressValidation: beforePress,
                submittingPlayerName: button == TerrariaMenuButton.Submit && to == TerrariaMenuPage.PlayerSelect);

        public async Task PasteAsync(PlayerAppearanceTemplate template, CancellationToken token)
        {
            using var clipboard = new X11ClipboardTextScope(template.Code);
            await ClickAsync("PasteTemplate", TerrariaMenuPage.Character, s => s.Page == TerrariaMenuPage.Character &&
                s.Ready && template.Matches(reader.ReadPlayerValues(s)), token, idempotent: true,
                beforePressValidation: _ => clipboard.EnsureOwned()).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<string>> ReadFilesAsync(bool players, CancellationToken token)
        {
            var page = players ? TerrariaMenuPage.PlayerSelect : TerrariaMenuPage.WorldSelect;
            IReadOnlyList<string>? paths = null;
            await WaitAsync("read " + page, s => s.Page == page && s.Ready &&
                (paths = reader.ReadFilePaths(s, players)) is not null, token, AutomationRetryPolicy.ListTimeout).ConfigureAwait(false);
            return paths!;
        }

        public (bool[] Options, string[] Secrets) ReadSeedOptions(LinuxMenuSnapshot menu) => reader.ReadSeedOptions(menu);
    }

    public async Task<LinuxForegroundWorldCreationResult> OpenPracticeMenuAsync(LinuxTerrariaProcessInfo process,
        Func<CancellationToken, Task> installAtMainMenu, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(installAtMainMenu);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!LinuxGameSupport.CanAttempt(TerrariaFeature.ForegroundWorldCreation, process.GameVersion))
                throw new InvalidOperationException($"Native foreground automation requires Terraria {LinuxGameSupport.Family}.");
            await LinuxForegroundWindowActivation.ActivateAsync(process, cancellationToken).ConfigureAwait(false);
            using var input = new X11ForegroundInput(process);
            var session = new CreationMenu(input, new LinuxMenuObserver(process));
            var workflow = new ModernCreationWorkflow<LinuxMenuSnapshot>(session);
            await workflow.OpenPracticeAsync(installAtMainMenu, cancellationToken).ConfigureAwait(false);
            return new(true, false, null, null, "Practice saves installed; the player selection menu is ready.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException or TimeoutException or PlatformNotSupportedException or
            DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException or BadImageFormatException)
        {
            return new(false, false, null, null, exception.Message)
                { Fault = AutomationResult.PracticeFailure(exception).RecordFailure().Fault };
        }
        finally { gate.Release(); }
    }

    /// <summary>Uses exact live save paths. A null player keeps the already selected player; a null world stops at the world list.</summary>
    public Task<LinuxForegroundWorldCreationResult> EnterWorldAsync(LinuxTerrariaProcessInfo process, string? playerPath,
        string? worldPath, CancellationToken cancellationToken = default) =>
        NavigateAsync(process, playerPath, worldPath, cancellationToken);

    private async Task<LinuxForegroundWorldCreationResult> NavigateAsync(LinuxTerrariaProcessInfo process, string? playerPath,
        string? worldPath, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(process);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!LinuxGameSupport.CanAttempt(TerrariaFeature.ForegroundWorldCreation, process.GameVersion))
                throw new InvalidOperationException($"Native foreground automation requires Terraria {LinuxGameSupport.Family}.");
            await LinuxForegroundWindowActivation.ActivateAsync(process, token).ConfigureAwait(false);
            using var input = new X11ForegroundInput(process);
            var observer = new LinuxMenuObserver(process);
            var session = new MenuSession(input, observer);
            if (playerPath is not null)
            {
                LinuxMenuSnapshot before = await session.WaitAsync("player selection entry", s => s.Ready && s.Page is TerrariaMenuPage.Main or TerrariaMenuPage.PlayerSelect or TerrariaMenuPage.WorldSelect, token, AutomationRetryPolicy.ListTimeout).ConfigureAwait(false);
                if (before.Page == TerrariaMenuPage.WorldSelect)
                {
                    if (before.ActivePlayerPath != playerPath) throw new InvalidOperationException("A different player is already selected; return to the main menu before selecting another player.");
                }
                else
                {
                    if (before.Page == TerrariaMenuPage.Main)
                        await session.ClickAsync("SinglePlayer", TerrariaMenuPage.Main, s => s.Page == TerrariaMenuPage.PlayerSelect && s.Ready, token).ConfigureAwait(false);
                    await session.ClickAsync("PlayPlayer", TerrariaMenuPage.PlayerSelect,
                        s => s.Page == TerrariaMenuPage.WorldSelect && s.Ready && s.ActivePlayerPath == playerPath, token, filePath: playerPath).ConfigureAwait(false);
                }
            }
            else
            {
                LinuxMenuSnapshot before = await session.WaitAsync("existing player selection entry", s => s.Ready && s.Page is TerrariaMenuPage.Main or TerrariaMenuPage.PlayerSelect or TerrariaMenuPage.WorldSelect, token, AutomationRetryPolicy.ListTimeout).ConfigureAwait(false);
                if (before.Page == TerrariaMenuPage.Main)
                    await session.ClickAsync("SinglePlayer", TerrariaMenuPage.Main, s => s.Page == TerrariaMenuPage.PlayerSelect && s.Ready, token).ConfigureAwait(false);
                if (before.Page != TerrariaMenuPage.WorldSelect)
                    return new(false, false, null, worldPath, "Select a player in Terraria, then retry entering the requested world.");
            }
            LinuxMenuSnapshot worlds = await session.WaitAsync("selected player's world list", s => s.Page == TerrariaMenuPage.WorldSelect && s.Ready, token, AutomationRetryPolicy.ListTimeout).ConfigureAwait(false);
            playerPath ??= worlds.ActivePlayerPath;
            if (string.IsNullOrWhiteSpace(playerPath)) throw new InvalidDataException("The live selected player's exact save path is unavailable.");
            if (worldPath is not null)
            {
                if (!observer.ReadFilePaths(worlds, false).Contains(worldPath, StringComparer.Ordinal))
                    throw new InvalidDataException("The requested world path is absent from the live world list.");
                await session.ClickAsync("PlayWorld", TerrariaMenuPage.WorldSelect,
                    s => s.Page == TerrariaMenuPage.InWorld && s.ActivePlayerPath == playerPath && s.ActiveWorldPath == worldPath,
                    token, filePath: worldPath, timeout: TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }
            return new(true, worldPath is not null, playerPath, worldPath, "Native X11 save-path selection completed.");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException or TimeoutException or PlatformNotSupportedException or
            DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException or BadImageFormatException or JsonException or FormatException or OverflowException)
        {
            var fault = AppLog.Failure("Automation", "save-selection.failed", "Could not select the requested save.", exception.Message, exception);
            return new(false, false, playerPath, worldPath, exception.Message) { Fault = fault };
        }
        finally { gate.Release(); }
    }

    private static async Task TryHoverWorldSeedAsync(MenuSession session, string worldPath, CancellationToken token)
    {
        try { await session.HoverWorldSeedAsync(worldPath, token).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException or TimeoutException)
        {
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "LinuxForeground", "world-seed.hover-unavailable",
                new { worldPath, diagnostic = exception.Message });
        }
    }

    internal class MenuSession(X11ForegroundInput input, ILinuxMenuReader observer)
        : ObservedMenuSession<LinuxMenuSnapshot>(Task.Delay)
    {
        protected override LinuxMenuSnapshot Read() => observer.Read();
        protected override string Detail(LinuxMenuSnapshot sample) => sample.Detail;
        protected override bool RetryTornRead => true;
        private bool MatchesButton(LinuxMenuSnapshot menu, LinuxMenuButton button) =>
            menu.Pointer.Matches(button.Point, button.Element, () => observer.HoverMatches(menu, button.Element));

        protected override void RequireForeground()
        {
            if (!input.TryGetForeground(out _, out string error)) throw new InvalidOperationException(error);
        }

        protected override bool Mouse(bool down)
        {
            if (!input.TrySetLeftMouse(down, out string error)) throw new InvalidOperationException(error);
            return true;
        }

        public async Task ClickAsync(string target, TerrariaMenuPage source, Func<LinuxMenuSnapshot, bool> completed,
            CancellationToken token, int index = 0, string? filePath = null, bool idempotent = false, TimeSpan? timeout = null,
            Action<LinuxMenuSnapshot>? beforePressValidation = null, bool submittingPlayerName = false)
        {
            bool opensList = target is "SinglePlayer" or "PlayPlayer" || submittingPlayerName;
            TimeSpan budget = opensList ? AutomationRetryPolicy.ListTimeout : AutomationRetryPolicy.StepTimeout;
            if (filePath is not null) await EnsureFileVisibleAsync(target, filePath, token).ConfigureAwait(false);
            LinuxMenuButton button = default;
            LinuxMenuSnapshot? layout = null;
            int changes = 0;
            bool HasResult(LinuxMenuSnapshot s) => completed(s) && (s.Page != TerrariaMenuPage.Generating || !s.MouseDown);
            bool SourceReady(LinuxMenuSnapshot s) => s.Ready && s.Page == source &&
                (source != TerrariaMenuPage.Keyboard || s.CanSubmit);
            bool Locate(LinuxMenuSnapshot s)
            {
                button = observer.Locate(s, target, index, filePath);
                layout = s;
                return true;
            }
            Task Position(LinuxMenuSnapshot s) => input.PositionMenuPointerAsync(button.Point, s.Screen, target, token);
            bool Hover(LinuxMenuSnapshot s)
            {
                string change;
                if (!layout!.SameLayoutAs(s)) change = layout.DescribeLayoutChange(s);
                else
                {
                    if (!MatchesButton(s, button)) return false;
                    LinuxMenuButton current = observer.Locate(s, target, index, filePath);
                    if (current.Point == button.Point && current.Element == button.Element) return true;
                    change = $"point={button.Point}->{current.Point}; elementChanged={current.Element != button.Element}";
                }
                throw new PositionException($"{target}: target changed after positioning on attempt {++changes}. {change}");
            }
            Task Validate(LinuxMenuSnapshot s)
            {
                beforePressValidation?.Invoke(s);
                return Task.CompletedTask;
            }
            bool Acknowledged(LinuxMenuSnapshot s) => completed(s with { Ready = true }) ||
                s.MouseDown && s.Page == source &&
                (source == TerrariaMenuPage.Main || s.UiMouseDown && s.LastMouseDown != 0 && s.LastMouseDown == s.Hover) &&
                MatchesButton(s, button);
            try
            {
                await ClickObservedAsync(target, budget, token, SourceReady, HasResult, Locate, Position,
                    Hover, Acknowledged, idempotent, idempotent, Validate, timeout).ConfigureAwait(false);
            }
            catch (PositionException ex)
            {
                var error = new InvalidDataException(ex.Message, ex);
                error.Data["AutomationStage"] = ex.Data["AutomationStage"];
                throw error;
            }
        }

        protected override MenuKeyboard Keyboard(LinuxMenuSnapshot s) =>
            s.Page == TerrariaMenuPage.Keyboard
                ? new(s.Ready, s.Text, s.TextLimit ?? throw new InvalidDataException("The game input limit is unavailable."))
                : default;

        protected override Task ClearTextAsync(CancellationToken token) => ChordAsync('z', "", token);
        protected override int TextBatchLimit(string text) =>
            text.Any(c => c > 127) ? text.Length : base.TextBatchLimit(text);

        protected override async Task SendBatchAsync(string batch, string expected, CancellationToken token)
        {
            if (batch.All(c => c <= 127))
            {
                await input.TypeTextAsync(batch, token).ConfigureAwait(false);
                return;
            }
            // Clipboard paste bypasses the character queue. Use a single edge-triggered Ctrl+V.
            using var clipboard = new X11ClipboardTextScope(batch);
            clipboard.EnsureOwned();
            await ChordAsync('v', expected, token).ConfigureAwait(false);
            clipboard.EnsureOwned();
        }

        private async Task ChordAsync(char key, string expected, CancellationToken token)
        {
            const uint control = 0xFFE3;
            token.ThrowIfCancellationRequested();
            try
            {
                if (!input.TrySetKey(control, true, out string error)) throw new InvalidOperationException(error);
                token.ThrowIfCancellationRequested();
                if (!input.TrySetKey(key, true, out error)) throw new InvalidOperationException(error);
                await WaitAsync("keyboard chord acknowledgement", s => s.Page == TerrariaMenuPage.Keyboard && s.Text == expected, token).ConfigureAwait(false);
            }
            finally
            {
                try { if (!input.TrySetKey(key, false, out string error)) throw new InvalidOperationException(error); }
                finally { if (!input.TrySetKey(control, false, out string error)) throw new InvalidOperationException(error); }
            }
        }

        public async Task HoverWorldSeedAsync(string worldPath, CancellationToken token)
        {
            await EnsureFileVisibleAsync("DisplayWorldSeed", worldPath, token).ConfigureAwait(false);
            LinuxMenuSnapshot menu = await WaitAsync("world seed hover source", s => s.Page == TerrariaMenuPage.WorldSelect && s.Ready, token, AutomationRetryPolicy.ListTimeout).ConfigureAwait(false);
            LinuxMenuButton button = observer.Locate(menu, "DisplayWorldSeed", filePath: worldPath);
            await input.PositionMenuPointerAsync(button.Point, menu.Screen, "DisplayWorldSeed", token).ConfigureAwait(false);
            await WaitAsync("world seed hover acknowledgement", s => s.Page == TerrariaMenuPage.WorldSelect && s.Ready && button.Element != 0 && MatchesButton(s, button) &&
                observer.Locate(s, "DisplayWorldSeed", filePath: worldPath) == button, token).ConfigureAwait(false);
        }

        private Task EnsureFileVisibleAsync(string target, string filePath, CancellationToken token)
        {
            LinuxMenuButton list = default;
            TerrariaMenuPage page = target == "PlayPlayer" ? TerrariaMenuPage.PlayerSelect : TerrariaMenuPage.WorldSelect;
            SaveListScroll? Locate(LinuxMenuSnapshot menu)
            {
                if (!menu.Ready || menu.Page != page) return null;
                try
                {
                    _ = observer.Locate(menu, target, filePath: filePath);
                    return new(0, 0);
                }
                catch (LinuxMenuScrollRequiredException required)
                {
                    list = observer.Locate(menu, "SaveList");
                    return required.Scroll;
                }
            }
            return RevealSaveAsync(target, Locate,
                menu => input.PositionMenuPointerAsync(list.Point, menu.Screen, "SaveList", token),
                s => s.Page == page && s.Ready && s.Pointer.CursorAt(list.Point) && observer.Locate(s, "SaveList") == list,
                direction =>
                {
                    if (!input.TryScroll(direction, out string error)) throw new InvalidOperationException(error);
                }, token);
        }
    }
}
