using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Models;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;
using TerrariaSplit.UI;

internal static class RacePanelSmoke
{
    public static void Run(bool render)
    {
        AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
        TerrariaSplit.Desktop.Theme.ManagementTheme.Install(Application.Current!);
        string directory = Path.GetFullPath(Path.Combine("test", "Temp", "LinuxRace", Guid.NewGuid().ToString("N")));
        AppLog.Initialize(new AppLogOptions { FilePath = Path.Combine(directory, "panel.log") });
        var settings = new AppSettings { Race = new RaceSettings { Nickname = "PanelFixture" } };
        var owner = new Window();
        int saves = 0;
        bool rejectSave = false;
        using var shell = new RaceShell(new SettingsSnapshotFactory(), AppLog.ForSource(),
            () => settings, () => settings, () => throw new InvalidOperationException(), () => "1.4.6.2",
            _ => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            race =>
            {
                saves++;
                if (rejectSave) return false;
                settings.Race = race;
                return true;
            }, _ => throw new InvalidOperationException(), (_, _, _) => Task.FromResult(false),
            owner, () => { }, () => { }, new TerrariaRaceWorldLockService(), (_, _) => { }, directory);
        var originalDraft = shell.DraftState;
        var changed = originalDraft with { Nickname = "RetryFixture" };
        var edits = new RacePanelEdits(World: new RaceWorldSetupSettings { SeedText = "12345" },
            Voice: new RaceVoiceSettings { Volume = 37 });
        rejectSave = true;
        Check(!shell.SaveDraftState(changed, edits) && shell.DraftState == originalDraft &&
            settings.Race.WorldSetup.SeedText != "12345", "failed save retained the committed state");
        rejectSave = false;
        Check(shell.SaveDraftState(changed, edits) && saves == 2 && settings.Race.Nickname == changed.Nickname &&
            settings.Race.WorldSetup.SeedText == "12345" && settings.Race.Voice.Volume == 37,
            "identity, voice and world committed in one retry");
        shell.SaveDraftState(originalDraft);
        var world = shell.WorldSetupSettings;
        world.PyramidMaximumDepth = AutoCreatePyramidFilterDepth.OpenAir;
        world.PyramidCoinPileMinimum = 4;
        world.TreeScoreMinimum = 200;
        world.JungleRouteDepth = AutoCreateJungleRouteDepth.ExtremelyDeep;
        world.HookGemMask = AutoCreateHookGem.AtOrAbove(16);
        world.LifeCrystalMinimum = 6;
        world.SpelunkerPotionMinimum = 3;
        world.FeatherfallPotionMinimum = 2;
        world.StarfuryMaximumDistance = 100;
        world.FinchStaffMaximumDistance = 500;
        Check(shell.SaveDraftState(originalDraft, new RacePanelEdits(World: world)), "save selected race levels");
        world = shell.WorldSetupSettings;
        world.PyramidMaximumDepth = world.PyramidCoinPileMinimum = world.TreeScoreMinimum = world.HookGemMask = 0;
        world.LifeCrystalMinimum = world.SpelunkerPotionMinimum = world.FeatherfallPotionMinimum = 0;
        world.StarfuryMaximumDistance = world.FinchStaffMaximumDistance = 0;
        world.JungleRouteDepth = AutoCreateJungleRouteDepth.None;
        Check(shell.SaveDraftState(originalDraft, new RacePanelEdits(World: world)), "disable race levels");
        var inactive = shell.WorldSetupSettings;
        Check(inactive.FilterLevels is { PyramidDepth: AutoCreatePyramidFilterDepth.OpenAir, PyramidCoins: 4,
            TreeScore: 200, HookGemRank: 16, LifeCrystals: 6, Spelunker: 3, Featherfall: 2, Starfury: 100,
            FinchStaff: 500, JungleDepth: AutoCreateJungleRouteDepth.ExtremelyDeep }, "retain disabled race levels");
        var effective = shell.BuildWorldSettings(inactive).Cheats;
        Check(effective.LifeCrystalMinimum == 0 && effective.PyramidMaximumDepth == 0 && effective.HookGemMask == 0,
            "disabled preferences do not enter race requirements");
        var panel = new RaceWindow(shell);
        try
        {
            var nav = panel.GetLogicalDescendants().OfType<ListBox>().Single(box => box.Name == "RaceNavigation");
            Control Page(string key)
            {
                nav.SelectedItem = nav.Items.Single(item => item?.ToString() == shell.Localize(key));
                return (Control)panel.GetLogicalDescendants().OfType<ContentControl>()
                    .Single(host => host.Name == "Page").Content!;
            }
            Check(nav.ItemCount == 5, "same five pages as the Windows Race panel");
            if (render)
            {
                var output = Directory.CreateDirectory(Path.Combine("test", "Results", "LinuxRace"));
                panel.Show();
                foreach (string page in new[] { "Connection", "Penalty", "UI", "Colors", "Voice" })
                {
                    Page(page);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    var content = (Control)panel.Content!;
                    var size = new Size(panel.Width, panel.Height);
                    content.Measure(size);
                    content.Arrange(new Rect(size));
                    using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height));
                    bitmap.Render(content);
                    bitmap.Save(Path.Combine(output.FullName, page + ".png"));
                }
            }
            var connection = Page("Connection");
            Check(!connection.GetLogicalDescendants().OfType<Expander>().Any(), "room and world actions stay in the game");
            Check(connection.GetLogicalDescendants().OfType<Button>().Count(b => b.IsVisible) == 1,
                "connection has only the mode button in normal state");
            var penalty = Page("Penalty");
            var numbers = penalty.GetLogicalDescendants().OfType<NumericUpDown>().ToArray();
            Check(numbers.Length == 64 && !penalty.GetLogicalDescendants().OfType<CheckBox>().Any(),
                "eight time fields per boss, no world toggles");
            var voice = Page("Voice");
            var sliders = voice.GetLogicalDescendants().OfType<Slider>().ToArray();
            var toggle = voice.GetLogicalDescendants().OfType<CheckBox>().Single();
            var preview = voice.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, shell.Localize("Preview")));
            toggle.IsChecked = false;
            Check(sliders.Length == 2 && sliders.All(s => !s.IsEffectivelyEnabled) && !preview.IsEnabled, "disabled voice controls");
            toggle.IsChecked = true;
            sliders[1].Value = 61;
            var boss = RaceBossPenaltyConfiguration.Bosses.First();
            int previous = boss.GetSettings(settings.Race.BossPenalty).JourneyBaseSeconds;
            numbers[0].Value = previous + 1;
            void Apply(string key, string button)
            {
                Page(key).GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, shell.Localize(button)))
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            Apply("Penalty", "Apply penalty settings");
            Check(boss.GetSettings(settings.Race.BossPenalty).JourneyBaseSeconds == previous + 1 && settings.Race.Voice.Volume == 37,
                "applying penalty does not save voice");
            Apply("Voice", "Apply voice settings");
            Check(settings.Race.Voice.Volume == 61, "voice applies independently");

            var player = new RacePlayerState("Peer", RacePlayerStatus.Joined, false, false, 0, -1, -1,
                null, null, null, null, null, null, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
            var room = new RaceRoomState("1234", RaceRoomStatus.Lobby, "Host", null, null, null, null, null,
                [player], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
            panel.UpdateRaceState(room);
            Check(!numbers[0].IsEffectivelyEnabled && !connection.GetLogicalDescendants().OfType<TextBox>().First().IsEnabled,
                "penalty and connection are locked while in a room");
            panel.UpdateRaceState(null);
            Check(numbers[0].IsEffectivelyEnabled, "leaving unlocks penalty");
            Console.WriteLine("PASS: Race panel page structure, scoped preferences, voice and room locks");
        }
        finally
        {
            panel.Close();
            owner.Close();
        }
    }

    private static void Check(bool passed, string step)
    {
        if (!passed) throw new InvalidOperationException("Race panel check failed: " + step);
    }
}
