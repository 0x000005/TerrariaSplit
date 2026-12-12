using System.Drawing;
using System.Windows.Forms;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Automation;

internal sealed record MenuExpectation(TerrariaMenuPage Before, TerrariaMenuPage After,
    Func<TerrariaMenuSnapshot, bool>? Completed = null, string Detail = "",
    bool SkipIfSatisfied = false, Func<TerrariaMenuSnapshot, bool>? SourceCondition = null,
    Func<TerrariaMenuSnapshot, TerrariaMenuSnapshot, bool>? Changed = null)
{
    public bool Matches(TerrariaMenuSnapshot s, TerrariaMenuSnapshot? before = null) => s.Valid && s.Page == After &&
        (Completed?.Invoke(s) ?? true) && (Changed is null || before is not null && Changed(before, s));
    public static MenuExpectation Page(TerrariaMenuPage before, TerrariaMenuPage after) => new(before, after);
    public static MenuExpectation Ensure(TerrariaMenuPage page, Func<TerrariaMenuSnapshot, bool> completed,
        string detail, Func<TerrariaMenuSnapshot, bool>? observable = null) => new(page, page, completed, detail, true, observable);
    public static MenuExpectation RandomSeed() => new(TerrariaMenuPage.Advanced, TerrariaMenuPage.Advanced,
        Detail: "random seed changed", SourceCondition: s => s.Seed is not null,
        Changed: (before, after) => ModernCreationPlan.SeedChanged(before.Seed, after.Seed));
}

internal interface IModernMenuInput
{
    bool IsForeground { get; }
    bool Position(Point point, out string detail, bool requireForeground = false);
    bool Mouse(bool down);
    bool Scroll(int direction);
    void Key(Keys key, bool down);
    void UnicodeText(string text);
}

internal sealed class ModernMenuAutomation : ObservedMenuSession<TerrariaMenuSnapshot>, ICreationMenu<TerrariaMenuSnapshot>, IDisposable
{
    internal static readonly TimeSpan StepTimeout = AutomationRetryPolicy.StepTimeout;
    internal static readonly TimeSpan ListTimeout = AutomationRetryPolicy.ListTimeout;
    private static readonly Keys[] Modifiers = [Keys.ControlKey, Keys.LControlKey, Keys.RControlKey,
        Keys.ShiftKey, Keys.LShiftKey, Keys.RShiftKey, Keys.Menu, Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin];
    private readonly ITerrariaMenuObserver observer;
    private readonly IModernMenuInput input;

    public ModernMenuAutomation(ITerrariaMenuObserver observer, IModernMenuInput input,
        Func<TimeSpan, CancellationToken, Task> delay) : base(delay)
    { this.observer = observer; this.input = input; }

    protected override TerrariaMenuSnapshot Read() => observer.Read();
    protected override string Detail(TerrariaMenuSnapshot sample) => sample.Detail;
    protected override bool Mouse(bool down) => input.Mouse(down);
    protected override void RequireForeground()
    {
        if (!input.IsForeground) throw new InvalidOperationException("Terraria lost foreground focus.");
    }

    public Task InitializeAsync(CancellationToken token) => observer.InitializeAsync(token);

    public void RequireFocus() => RequireForeground();

    public async Task<IReadOnlyList<string>> ReadFilesAsync(bool players, CancellationToken token)
    {
        var page = players ? TerrariaMenuPage.PlayerSelect : TerrariaMenuPage.WorldSelect;
        var ready = await WaitAsync("list ready", s => s.Ready && s.Page == page, token, ListTimeout);
        // Empty lists can be read before a first list-item type exists. Only reprobe when necessary.
        if (observer.ReadFiles(ready, players) is { } paths) return paths;
        await observer.PrepareSaveListAsync(players, token);
        IReadOnlyList<string>? result = null;
        await WaitAsync("read " + page, s => s.Page == page && s.Ready &&
            (result = observer.ReadFiles(s, players)) is not null, token, ListTimeout);
        return result!;
    }

    public (bool[] Options, string[] Secrets) ReadSeedOptions(TerrariaMenuSnapshot menu)
    {
        if (menu.SpecialSeedLayoutError is not null) throw new InvalidDataException(menu.SpecialSeedLayoutError);
        if (menu.SpecialSeeds is not { Length: 10 } options || menu.SecretSeeds is not { } secrets)
            throw new InvalidDataException("The live seed options are unavailable.");
        return (options, secrets.ToArray());
    }

    public Task ClickCreationAsync(TerrariaMenuButton button, TerrariaMenuPage from, TerrariaMenuPage to,
        CancellationToken token, int index, string? path, Func<TerrariaMenuSnapshot, bool>? completed,
        Action<TerrariaMenuSnapshot>? beforePress)
    {
        Func<TerrariaMenuSnapshot, bool>? observable = button switch
        {
            TerrariaMenuButton.CharacterInfo or TerrariaMenuButton.CharacterClothing => s => s.CharacterCategory.HasValue,
            TerrariaMenuButton.PlayerDifficulty => s => s.PlayerDifficulty.HasValue,
            TerrariaMenuButton.RandomSeed => s => s.Seed is not null,
            TerrariaMenuButton.SpecialSeed => SpecialSeedsReadable,
            _ => null
        };
        return ClickAsync("click " + button, new(button, index, path),
            new(from, to, completed, SkipIfSatisfied: from == to, SourceCondition: observable), token,
            validateSnapshot: beforePress);
    }

    public async Task PasteAsync(PlayerAppearanceTemplate template, CancellationToken token)
    {
        await using var clipboard = await ClipboardBackupScope.SetTextAsync(template.Code, Task.Delay, token);
        await ClickAsync("paste player template", new(TerrariaMenuButton.PasteTemplate),
            MenuExpectation.Ensure(TerrariaMenuPage.Character, s => template.Matches(s.PlayerValues),
                "player template", s => s.PlayerValues.Count == 11), token, clipboard.EnsureTextAsync);
    }

    private bool MatchesButton(TerrariaMenuSnapshot menu, TerrariaMenuButtonPosition button) =>
        menu.Pointer.Matches(button.Point, button.Element, () => observer.IsHoveredChild(menu, button.Element));

    public async Task HoverWorldSeedAsync(string? worldPath, CancellationToken token)
    {
        TerrariaMenuSnapshot ready = await WaitAsync("world generation complete and world list ready", s =>
        {
            // GenerateWorld clears generatingWorld before SaveNewWorld and the menuMode=6 -> 888 list transition.
            // These normal saving/loading frames have no recognized menu page yet.
            if (s.Valid && s.Page is not (TerrariaMenuPage.Unknown or TerrariaMenuPage.Generating or TerrariaMenuPage.WorldSelect))
                throw new InvalidOperationException("Seed button hover stopped because Terraria left the world generation or selection page. " + s.Detail);
            return s.Ready && s.Page == TerrariaMenuPage.WorldSelect;
        }, token, AutomationRetryPolicy.GenerationTimeout, AutomationRetryPolicy.GenerationPollInterval);
        worldPath ??= ready.ActiveWorldPath;
        if (string.IsNullOrWhiteSpace(worldPath)) throw new InvalidOperationException("Created world file path is unavailable.");
        var target = new TerrariaMenuTarget(TerrariaMenuButton.DisplayWorldSeed, FilePath: worldPath);
        TerrariaMenuButtonPosition located = await RevealFileAsync(target, token);
        token.ThrowIfCancellationRequested();
        if (!input.IsForeground) throw new InvalidOperationException("Seed button hover stopped because Terraria lost foreground focus.");
        if (!input.Position(located.Point, out string detail, requireForeground: true)) throw new InvalidOperationException("Seed button hover failed: " + detail);
        await WaitAsync("world seed button hover acknowledged", s => s.Ready && s.Page == TerrariaMenuPage.WorldSelect &&
            located.Element != IntPtr.Zero && MatchesButton(s, located) &&
            observer.TryReadButton(s, target, out TerrariaMenuButtonPosition current, out _) &&
            current.Element == located.Element && current.Point == located.Point, token);
        AppLog.ForSource().LogInformation("Create world automation hovered the world seed button; worldPath={WorldPath}; {Detail}", worldPath, located.Detail);
    }

    private async Task<TerrariaMenuButtonPosition> RevealFileAsync(TerrariaMenuTarget target, CancellationToken token)
    {
        bool player = target.Button == TerrariaMenuButton.PlayPlayer;
        var page = player ? TerrariaMenuPage.PlayerSelect : TerrariaMenuPage.WorldSelect;
        await WaitAsync("save list ready", s => s.Ready && s.Page == page, token, ListTimeout);
        await observer.PrepareSaveListAsync(player, token);
        TerrariaMenuButtonPosition located = default;
        IntPtr state = default;
        await RevealSaveAsync(target.Button.ToString(), s =>
        {
            if (!s.Ready || s.Page != page) return null;
            state = s.State;
            if (observer.TryReadButton(s, target, out located, out _)) return located.Scroll;
            return located.Scroll.Direction == 0 ? null : located.Scroll;
        }, _ =>
        {
            if (!input.Position(located.Point, out string detail, requireForeground: true)) throw new PositionException(detail);
            return Task.CompletedTask;
        }, s => s.Ready && s.Page == page && s.State == state && s.CursorAt(located.Point),
        direction =>
        {
            if (!input.Scroll(direction)) throw new InvalidOperationException("Could not scroll the Terraria save list.");
        }, token);
        return located;
    }

    public async Task ClickAsync(string step, TerrariaMenuTarget target,
        MenuExpectation expected, CancellationToken token, Func<CancellationToken, Task>? beforePress = null,
        Action<TerrariaMenuSnapshot>? validateSnapshot = null)
    {
        TimeSpan budget = expected.After is TerrariaMenuPage.PlayerSelect or TerrariaMenuPage.WorldSelect ? ListTimeout : StepTimeout;
        TerrariaMenuSnapshot? baseline = null;
        TerrariaMenuButtonPosition button = default;
        bool completedBeforePress = false;
        bool HasResult(TerrariaMenuSnapshot s) => s.Valid && s.Page == expected.After &&
            (s.Page == TerrariaMenuPage.Generating ? !s.MouseDown : s.Ready) &&
            (!expected.SkipIfSatisfied || expected.SourceCondition?.Invoke(s) != false) && expected.Matches(s, baseline);
        bool SourceReady(TerrariaMenuSnapshot s)
        {
            if (!s.Ready || s.Page != expected.Before || s.Page == TerrariaMenuPage.Main && !s.MouseReleased ||
                s.Page == TerrariaMenuPage.Keyboard && !s.CanSubmit || expected.SourceCondition?.Invoke(s) == false) return false;
            baseline ??= s;
            return true;
        }
        bool Locate(TerrariaMenuSnapshot s) => observer.TryReadButton(s, target, out button, out _);
        Task Position(TerrariaMenuSnapshot s)
        {
            AppLog.Debug("automation.button-target", new { step, target, button.Point, button.Detail });
            if (!input.Position(button.Point, out string detail, requireForeground: true)) throw new PositionException(step + ": " + detail);
            return Task.CompletedTask;
        }
        bool Hover(TerrariaMenuSnapshot s)
        {
            if (!MatchesButton(s, button) || !observer.TryReadButton(s, target, out var current, out _)) return false;
            if (current.Point != button.Point || current.Element != button.Element)
                throw new PositionException(step + ": target changed after positioning.");
            completedBeforePress = expected.Matches(s, baseline);
            return true;
        }
        async Task Validate(TerrariaMenuSnapshot before)
        {
            validateSnapshot?.Invoke(before);
            if (beforePress is null) return;
            await beforePress(token);
            token.ThrowIfCancellationRequested();
            RequireForeground();
            TerrariaMenuSnapshot current = observer.Read();
            if (!SourceReady(current) || !Hover(current) || expected.SkipIfSatisfied && HasResult(current))
                throw new PositionException(step + ": menu input changed while verifying the paste source.");
        }
        bool Acknowledged(TerrariaMenuSnapshot s) => s.Valid &&
            (!completedBeforePress && (!expected.SkipIfSatisfied || expected.SourceCondition?.Invoke(s) != false) &&
                expected.Matches(s, baseline) ||
             s.Page == expected.Before && s.MouseDown &&
             (!s.UsesMenuUi || s.UiMouseDown && s.LastDown != IntPtr.Zero && s.LastDown == s.Hover) &&
             MatchesButton(s, button));
        if (target.Button == TerrariaMenuButton.PlayPlayer && target.FilePath is not null)
            await RevealFileAsync(target, token);
        await ClickObservedAsync(step + " " + expected.Detail, budget, token, SourceReady, HasResult, Locate, Position,
            Hover, Acknowledged, expected.SkipIfSatisfied || expected.Changed is not null,
            expected.SkipIfSatisfied || expected.Changed is not null, Validate);
    }

    protected override MenuKeyboard Keyboard(TerrariaMenuSnapshot s) =>
        s.Valid && s.Page == TerrariaMenuPage.Keyboard
            ? new(s.Ready && Modifiers.All(key => !s.KeyDown((int)key)), s.Text, s.TextMaximumLength)
            : default;

    protected override Task SendBatchAsync(string batch, string expected, CancellationToken token)
    {
        input.UnicodeText(batch);
        return Task.CompletedTask;
    }

    protected override Task ClearTextAsync(CancellationToken token) =>
        ChordAsync(Keys.Z, s => s.Page == TerrariaMenuPage.Keyboard && s.Text == "", token);

    private async Task ChordAsync(Keys key, Func<TerrariaMenuSnapshot, bool> completed, CancellationToken token)
    {
        try
        {
            input.Key(Keys.ControlKey, true); input.Key(key, true);
            await WaitAsync("keyboard " + key, s => s.Valid && completed(s), token);
        }
        finally
        {
            try { input.Key(key, false); }
            finally { input.Key(Keys.ControlKey, false); }
        }
        await WaitAsync("keyboard release " + key, s => s.Valid && !s.KeyDown((int)key), token);
    }

    internal static bool SpecialSeedsReadable(TerrariaMenuSnapshot snapshot)
    {
        if (snapshot.SpecialSeedLayoutError is { } error) throw new InvalidDataException(error);
        return snapshot.SpecialSeeds is not null;
    }

    public void Dispose() => observer.Dispose();
}
