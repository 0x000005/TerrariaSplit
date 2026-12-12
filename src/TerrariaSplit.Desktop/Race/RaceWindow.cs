using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.UI;

namespace TerrariaSplit.Desktop.Race;

internal sealed partial class RaceWindow : Window
{
    private readonly IRacePanelShell shell;
    private readonly RaceSettings draft;
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Control> identityControls = [];
    private readonly TextBox server;
    private readonly TextBox nickname;
    private readonly TextBox player;
    private readonly Button raceModeButton;
    private readonly Button recoveryButton;
    private Control penaltyControls = null!;
    private bool busy;
    private bool closed;

    private sealed class RacePage(string name, string icon, Control view) : NavigationEntry(name, icon)
    {
        public Control View { get; } = view;
    }

    internal RaceWindow(IRacePanelShell shell)
    {
        this.shell = shell;
        draft = AppSettingsCloner.CloneRaceSettings(new RaceSettings
        {
            BossPenalty = shell.BossPenaltySettings, Leaderboard = shell.LeaderboardSettings, Voice = shell.VoiceSettings
        });
        Title = T("Race");
        Classes.Add("management");
        Width = ManagementDesign.SettingsWidth;
        Height = ManagementDesign.RaceHeight;
        MinWidth = 1020;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var initial = shell.DraftState;
        server = new TextBox { Name = "RaceServer", Text = initial.ServerUrl };
        nickname = new TextBox { Name = "RaceNickname", Text = initial.Nickname, MaxLength = RacePlayerNameRules.MaximumLength };
        player = new TextBox { Name = "RacePlayerTemplate", Text = initial.PlayerTemplateCode,
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 96 };
        identityControls.AddRange([server, nickname, player]);
        raceModeButton = ManagementUi.Button(T("Enter Race mode"), async () => await ChangeModeAsync(false));
        raceModeButton.Name = "RaceModeToggle";
        raceModeButton.MinWidth = 136;
        recoveryButton = ManagementUi.Button(T("Restart Race client"), async () => await ChangeModeAsync(true));
        recoveryButton.Name = "RecoverRaceClient";
        var connection = ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Connection")),
            ManagementUi.Row(T("Race mode"), ManagementUi.Actions(recoveryButton, raceModeButton), "*,Auto"),
            ManagementUi.Row(T("Server"), server, "*,260"),
            ManagementUi.Row(T("Username"), nickname, "*,260"),
            ManagementUi.Text(T("Player code")), player));

        var layout = new ManagementShell();
        layout.Menu.Name = "RaceNavigation";
        layout.Menu.ItemsSource = new RacePage[]
        {
            new(T("Connection"), NavigationIcons.IconConnection, Page(connection)),
            new(T("Penalty"), NavigationIcons.IconPenalty, BuildPenaltyPage()),
            new(T("UI"), NavigationIcons.IconUi, BuildLeaderboardPage()),
            new(T("Colors"), NavigationIcons.IconColors, BuildColorsPage()),
            new(T("Voice"), NavigationIcons.IconVoice, BuildVoicePage())
        };
        layout.Menu.SelectionChanged += (_, _) => layout.CurrentPage = (layout.Menu.SelectedItem as RacePage)?.View;
        layout.Menu.SelectedIndex = 0;
        Content = layout;
        Activated += (_, _) => UpdateRaceState(shell.State);
        Closing += (_, args) =>
        {
            if (!busy && !PersistConnection()) args.Cancel = true;
        };
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            if (!busy) lifetime.Dispose();
        };
        UpdateRaceState(shell.State);
    }

    private bool PersistConnection()
    {
        var current = shell.DraftState;
        var edited = current with
        {
            ServerUrl = server.Text ?? string.Empty, Nickname = nickname.Text ?? string.Empty,
            PlayerTemplateCode = player.Text ?? string.Empty
        };
        if (edited == current || shell.SaveDraftState(edited)) return true;
        _ = DesktopDialogs.Message(T("Race"), T("Some Race preferences could not be saved. Your pending edits were kept; retry saving."), T("OK")).ShowDialog(this);
        return false;
    }

    private static bool InRoom(RaceRoomState? state) => state is { Status: not RaceRoomStatus.Closed };

    public void UpdateRaceState(RaceRoomState? state)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => UpdateRaceState(state));
            return;
        }
        if (closed) return;
        bool enabled = shell.IsRaceEnabled;
        foreach (Control field in identityControls) field.IsEnabled = !busy && !enabled && !InRoom(state);
        raceModeButton.Content = T(enabled ? "Exit Race mode" : "Enter Race mode");
        raceModeButton.Classes.Set("primary", !enabled);
        raceModeButton.IsEnabled = recoveryButton.IsEnabled = !busy;
        recoveryButton.IsVisible = enabled && shell is RaceShell && !LinuxRaceRuntime.IsRunning;
        penaltyControls.IsEnabled = !InRoom(state);
    }

    private async Task ChangeModeAsync(bool recover)
    {
        if (busy || closed) return;
        busy = true;
        UpdateRaceState(shell.State);
        try
        {
            if (recover && shell is RaceShell race)
            {
                await race.RecoverPrivateClientAsync(lifetime.Token);
                return;
            }
            if (!PersistConnection()) return;
            if (shell.IsRaceEnabled)
            {
                if (InRoom(shell.State))
                    await (shell.IsHostInCurrentRoom ? shell.CloseRoomAsync() : shell.LeaveAsync());
                if (!InRoom(shell.State)) shell.SaveRaceEnabled(false);
                return;
            }
            await LinuxRaceRuntime.EnsureStartedAsync(lifetime.Token);
            if (closed)
            {
                LinuxRaceRuntime.EndSession();
                return;
            }
            shell.SaveRaceEnabled(true);
            if (shell.IsRaceEnabled) shell.OpenInGameMenu();
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception exception)
        {
            AppLog.Failure("RaceDesktop", "race.linux.operation.failed", "Linux race panel operation failed.", exception.Message, exception);
            if (!closed) await DesktopDialogs.Message(T("Race"), exception.Message, T("OK")).ShowDialog(this);
        }
        finally
        {
            busy = false;
            if (closed) lifetime.Dispose();
            else UpdateRaceState(shell.State);
        }
    }

    private static NumericUpDown DecimalNumber(float value, int minimum, int maximum, Action<float> changed)
    {
        var input = new NumericUpDown { Value = (decimal)value, Minimum = minimum, Maximum = maximum,
            Increment = 0.5m, FormatString = "0.#", AllowSpin = false };
        input.ValueChanged += (_, _) => changed((float)(input.Value ?? (decimal)value));
        return input;
    }

    private Control BuildVoicePage()
    {
        var voice = draft.Voice;
        var voices = new ManagementComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var system = new VoiceChoice(T("System default"), string.Empty);
        voices.ItemsSource = new[] { system };
        voices.SelectedItem = system;
        voices.SelectionChanged += (_, _) =>
        {
            if (voices.SelectedItem is VoiceChoice selected) voice.VoiceName = selected.Name;
        };
        bool loaded = false;
        voices.AttachedToVisualTree += async (_, _) =>
        {
            if (loaded || closed) return;
            loaded = true;
            try
            {
                var installed = await Task.Run(() => shell.InstalledVoices);
                if (closed) return;
                var options = installed.Select(v => new VoiceChoice(v.DisplayName, v.Name)).Prepend(system).ToList();
                var preferred = options.FirstOrDefault(v => v.Name == voice.VoiceName);
                if (preferred is null && !string.IsNullOrEmpty(voice.VoiceName))
                {
                    preferred = new VoiceChoice(voice.VoiceName, voice.VoiceName);
                    options.Add(preferred);
                }
                voices.ItemsSource = options;
                voices.SelectedItem = preferred ?? system;
            }
            catch (Exception ex)
            {
                loaded = false;
                AppLog.Event(LogLevel.Warning, "RaceDesktop", "race.voices.unavailable", ex.Message);
            }
        };
        var speed = SliderRow(voice.SpeedPercent, 50, 200, v => voice.SpeedPercent = v, v => $"{v / 100d:0.00}×");
        var volume = SliderRow(voice.Volume, 0, 100, v => voice.Volume = v, v => $"{v}%");
        var preview = ManagementUi.Button(T("Preview"), () => shell.PreviewVoice(voice));
        void Enable(bool enabled)
        {
            voice.Enabled = enabled;
            voices.IsEnabled = speed.IsEnabled = volume.IsEnabled = preview.IsEnabled = enabled;
        }
        Enable(voice.Enabled);
        var actions = ManagementUi.Actions(ManagementUi.Button(T("Apply voice settings"), () => shell.SaveVoiceSettings(voice)), preview);
        actions.Margin = new Thickness(0, 10);
        return Page(ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Voice announcements")),
            ManagementUi.Row(T("Enabled"), ManagementUi.Toggle(voice.Enabled, Enable)),
            ManagementUi.Row(T("Installed voice"), voices, "*,240"),
            ManagementUi.Row(T("Speech speed"), speed, "*,240"),
            ManagementUi.Row(T("Volume"), volume, "*,240"), actions)));
    }

    private static Control SliderRow(int initial, int min, int max, Action<int> changed, Func<int, string> format)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = initial, Width = 180,
            TickFrequency = 1, IsSnapToTickEnabled = true };
        var label = ManagementUi.SliderReadout(format(initial));
        label.Width = 52;
        label.TextAlignment = TextAlignment.Right;
        slider.ValueChanged += (_, _) =>
        {
            int value = (int)Math.Round(slider.Value);
            changed(value);
            label.Text = format(value);
        };
        return ManagementUi.Actions(slider, label);
    }

    private Button ApplyButton(string key, Action save)
    {
        var button = ManagementUi.Button(T(key), save);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 10);
        return button;
    }

    private void ApplyLeaderboard()
    {
        var current = shell.LeaderboardSettings;
        draft.Leaderboard.WindowPositionX = current.WindowPositionX;
        draft.Leaderboard.WindowPositionY = current.WindowPositionY;
        shell.SaveLeaderboardSettings(draft.Leaderboard);
    }

    private static (int Base, int Proportional) ReadPenalty(RaceBossPenaltyBossSettings settings, string difficulty) => difficulty switch
    {
        AutoCreateWorldDifficulty.Journey => (settings.JourneyBaseSeconds, settings.JourneyProportionalSeconds),
        AutoCreateWorldDifficulty.Expert => (settings.ExpertBaseSeconds, settings.ExpertProportionalSeconds),
        AutoCreateWorldDifficulty.Master => (settings.MasterBaseSeconds, settings.MasterProportionalSeconds),
        _ => (settings.ClassicBaseSeconds, settings.ClassicProportionalSeconds)
    };

    private static void WritePenalty(RaceBossPenaltyBossSettings settings, string difficulty, int value, bool proportional)
    {
        switch (difficulty)
        {
            case AutoCreateWorldDifficulty.Journey:
                if (proportional) settings.JourneyProportionalSeconds = value;
                else settings.JourneyBaseSeconds = value;
                break;
            case AutoCreateWorldDifficulty.Expert:
                if (proportional) settings.ExpertProportionalSeconds = value;
                else settings.ExpertBaseSeconds = value;
                break;
            case AutoCreateWorldDifficulty.Master:
                if (proportional) settings.MasterProportionalSeconds = value;
                else settings.MasterBaseSeconds = value;
                break;
            default:
                if (proportional) settings.ClassicProportionalSeconds = value;
                else settings.ClassicBaseSeconds = value;
                break;
        }
    }


    private static Control Page(params Control[] controls)
    {
        StackPanel body = ManagementUi.Stack(controls);
        body.MinWidth = 560;
        return ManagementUi.Scroll(body);
    }

    private string T(string key) => shell.Localize(key);
    private sealed record VoiceChoice(string Label, string Name) { public override string ToString() => Label; }
}
