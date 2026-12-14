using TerrariaSplit.UI.Rendering;
using TerrariaSplit.Localization;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.UI.Wpf.Settings;
using TerrariaSplit.UI.Wpf.Windows;
using Pill = TerrariaSplit.UI.Wpf.Controls.DiscretePillSlider;
using Chip = System.Windows.Controls.Primitives.ToggleButton;

namespace TerrariaSplit.Tests;

internal static class WindowsFlowTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("route insert marker and drop share clipped variable-height rows", TestSuite.Windows, RouteInsertionJourney);
        yield return TestCase.Sync("save install restores both families on session change", TestSuite.Windows, SaveRollback);
        yield return TestCase.Sync("save binding pins the directory only for the lifetime of the transaction", TestSuite.Windows, PinDirectory);
        yield return TestCase.Sync("Windows sound readers decode the Linux audio fixtures", TestSuite.Audio, () =>
        {
            string sounds = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SOUND_DIRECTORY") ??
                throw new InvalidOperationException("Run the cross-platform Audio suite to generate sound fixtures.");
            foreach (string pattern in TerrariaSplit.UI.Settings.SoundFileTypes.Patterns)
            {
                string file = Directory.EnumerateFiles(sounds, pattern)
                    .Single(p => Path.GetFileName(p).StartsWith("声音 with spaces.", StringComparison.Ordinal));
                using var stream = TerrariaSplit.UI.SoundPlayerService.OpenSound(file);
                var buffer = new byte[4096];
                int count = stream.Read(buffer, 0, buffer.Length);
                Check.True(count > 0 && buffer.AsSpan(0, count).ContainsAnyExcept((byte)0));
            }
        });
        yield return TestCase.Async("settings window exposes About last, displays the executable version and owns update cancellation", TestSuite.Windows, AboutPageJourney);
        yield return TestCase.Async("invalid player template is localized and editable even when the automation page was never opened", TestSuite.Windows, TemplateValidationJourney);
        yield return TestCase.Async("settings window opens every page and produces a normalized draft without mutating the source", TestSuite.Windows, SettingsDraftJourney);
        yield return TestCase.Async("Zenith stop stages share the six-step pill slider and preserve selection across disabling and reload", TestSuite.Windows, ZenithStageSliderJourney);
        yield return TestCase.Async("seed filter rows follow the requested sixteen-row order", TestSuite.Windows, FilterRowOrderJourney);
        yield return TestCase.Async("seed filter levels survive disabling, applying and reopening", TestSuite.Windows, FilterLevelJourney);
        yield return TestCase.Async("all-icons mode exposes per-target optional files and preserves them across mode changes", TestSuite.Windows, AllIconFilesJourney);
        yield return TestCase.Async("split editor preserves advanced validation and conversion warnings without a status strip", TestSuite.Windows, SplitEditorValidationJourney);
        yield return TestCase.Sync("overlay restores a visible multi-monitor position and keeps dense layouts inside composite bounds", TestSuite.Windows, OverlayLayoutJourney);
        yield return TestCase.Sync("timer reserves stable proportional-font slots for milliseconds and indicators", TestSuite.Windows, TimerProportionalFontLayoutJourney);
        yield return TestCase.Sync("rendering color effects and icons use deterministic render resources", TestSuite.Windows, RenderingResourceJourney);
        yield return TestCase.Sync("timer record colors follow the final enabled main split and the selected reference", TestSuite.Windows, TimerRecordEndpointJourney);
        yield return TestCase.Async("completion animation text settings persist with shared styles and live previews", TestSuite.Windows, CompletionTextJourney);
        yield return TestCase.Sync("expanded current condition follows early delta timing after a prior condition completes", TestSuite.Windows, ExpandedConditionEarlyDeltaJourney);
        yield return TestCase.Sync("cheat filter indicator uses yellow orange and red priority", TestSuite.Core, CheatFilterIndicatorPriority);
        yield return TestCase.Async("automation failures preserve diagnostics and expose copyable details", TestSuite.Windows, AutomationFailureDetailsJourney);
        yield return TestCase.Async("automation step exceptions remain available to the owning workflow", TestSuite.Windows, AutomationStepExceptionJourney);
        yield return TestCase.Sync("hotkey settings normalize modifiers and fall back when keys are unsafe", TestSuite.Windows, HotkeyJourney);
        yield return TestCase.Async("hotkey restore returns to the main window thread after an external lifecycle event", TestSuite.Windows, HotkeyThreadAffinityJourney);
    }

    private static void RouteInsertionJourney()
    {
        (int, double, double)[] rows = [(4, -10, 25), (5, 15, 30), (6, 45, 24)];
        TerrariaSplit.UI.Settings.RouteInsertion? At(double y) => TerrariaSplit.UI.Settings.RouteInsertion.At(12, y, 100, 80, rows);
        Check.Equal(4, At(0)!.Value.Index);
        Check.Equal(0d, At(0)!.Value.LineTop);
        Check.Equal(5, At(29)!.Value.Index);
        Check.Equal(6, At(30)!.Value.Index);
        Check.False(At(30)!.Value.ChangesOrder(5));
        Check.Equal(44d, At(30)!.Value.LineTop);
        Check.Equal(7, At(75)!.Value.Index);
        Check.True(At(80) is null);
    }

    private static void PinDirectory()
    {
        using var directory = new TestDirectory();
        string saves = directory.Combine("Players"), renamed = directory.Combine("renamed");
        Directory.CreateDirectory(saves);
        using (WindowsSaveSession.PinDirectory(saves))
        {
            File.WriteAllText(Path.Combine(saves, "player.plr"), "player");
            try { Directory.Move(saves, renamed); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check.True(Directory.Exists(saves));
        }
        Directory.Move(saves, renamed);
        Check.Equal("player", File.ReadAllText(Path.Combine(renamed, "player.plr")));
    }

    private static void SaveRollback()
    {
        using var directory = new TestDirectory();
        string root = directory.Combine("game");
        var slot = new PracticeWorldSlot { Name = "Rollback", PlayerFilePath = directory.Combine("p.plr"), WorldFilePath = directory.Combine("w.wld") };
        string player = Path.Combine(root, "Players", "p.plr"), world = Path.Combine(root, "Worlds", "w.wld");
        Directory.CreateDirectory(Path.GetDirectoryName(player)!);
        Directory.CreateDirectory(Path.GetDirectoryName(world)!);
        File.WriteAllText(player, "old player");
        File.WriteAllText(world, "old world");
        File.WriteAllText(slot.PlayerFilePath, "new player");
        Directory.CreateDirectory(directory.Combine("p"));
        File.WriteAllText(Path.Combine(directory.Combine("p"), "map.map"), "map");
        File.WriteAllText(player + ".bak", "old backup");
        File.WriteAllText(slot.PlayerFilePath + ".bak", "new backup");
        File.WriteAllText(slot.WorldFilePath, "new world");
        bool changed = false;
        var files = new GameSaveFiles(root, () =>
        {
            if (!File.Exists(world) || File.ReadAllText(world) != "new world") return;
            changed = true;
            throw new IOException("Simulated session change");
        });
        Check.False(files.Install(slot, default).Succeeded);
        Check.True(changed);
        Check.Equal("old player", File.ReadAllText(player));
        Check.Equal("old backup", File.ReadAllText(player + ".bak"));
        Check.False(Directory.Exists(Path.Combine(root, "Players", "p")));
        Check.Equal("old world", File.ReadAllText(world));
        Check.True(new GameSaveFiles(root, () => { }).Install(slot, default).Succeeded);
        Check.Equal("new player", File.ReadAllText(player));
        Check.Equal("new world", File.ReadAllText(world));
    }

    private static Task TemplateValidationJourney(CancellationToken token) => StaTestHost.RunAsync(() =>
    {
        foreach (string language in new[] { LanguageNames.English, LanguageNames.Chinese })
        {
            var settings = AppSettingsDefaults.Create();
            settings.General.Language = language;
            settings.Automation.AutoCreate.PlayerTemplateCode = "hijijij";
            using var window = new SettingsWindow(settings);
            Check.False(window.TryApplyForTests(out string warning));
            Check.True(warning.Contains(language == LanguageNames.Chinese ? "人物外观代码无效" : "Invalid player appearance code"));
            var page = window.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
            Check.Equal("hijijij", page.AutoCreatePlayerTemplateCodeBox.Text);
            page.AutoCreatePlayerTemplateCodeBox.Text = "";
            Check.True(window.TryApplyForTests(out _));
            Check.Equal("", window.Result.Automation.AutoCreate.PlayerTemplateCode);
            Check.Equal("hijijij", settings.Automation.AutoCreate.PlayerTemplateCode);
        }
    }, token);

    private static Task ZenithStageSliderJourney(CancellationToken token) => StaTestHost.RunAsync(() =>
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.General.Language = "English";
        settings.Automation.AutoCreate.SpecialSeeds = AutoCreateSpecialWorldSeed.Zenith;
        settings.Automation.AutoCreate.EnableZenithStarCatch = true;
        settings.Automation.AutoCreate.ZenithStarCatchStopStage = AutoCreateZenithStarCatchStage.All[4];
        using var window = new SettingsWindow(settings);
        var page = window.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        var slider = page.AutoCreateZenithStarCatchStageSlider;
        Check.Equal(6, slider.Labels.Count);
        Check.Sequence(AutoCreateZenithStarCatchStage.All, slider.Labels);
        Check.True(slider.FillFromStart);
        Check.True(slider.IsEnabled);
        Check.Equal(4, slider.SelectedIndex);
        for (int index = 0; index < 6; index++)
        {
            slider.SelectedIndex = index;
            Check.Equal(AutoCreateZenithStarCatchStage.All[index],
                window.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.ZenithStarCatchStopStage);
        }
        page.AutoCreateZenithStarCatchBox.IsChecked = false;
        Check.False(slider.IsEnabled);
        Check.Equal(5, slider.SelectedIndex);
        page.AutoCreateZenithStarCatchBox.IsChecked = true;
        Check.True(slider.IsEnabled);
        AppSettings saved = window.PageHost.CreateAppliedSnapshot();
        using var restored = new SettingsWindow(saved);
        var restoredPage = restored.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        Check.Equal(5, restoredPage.AutoCreateZenithStarCatchStageSlider.SelectedIndex);
        Check.False(new TerrariaSplit.UI.Wpf.Controls.DiscretePillSlider().FillFromStart);
    }, token);

    private static Chip Filter(WpfAutomationSettingsPage page, string id) => Check.Is<Chip>(
        System.Windows.LogicalTreeHelper.FindLogicalNode(page.SeedFilterRows, "Filter" + id));

    private static Pill Level(WpfAutomationSettingsPage page, string id) => Check.Is<Pill>(
        System.Windows.LogicalTreeHelper.FindLogicalNode(page.SeedFilterRows, "FilterLevel" + id));

    private static Task FilterLevelJourney(CancellationToken token) => StaTestHost.RunAsync(() =>
    {
        AppSettings settings = AppSettingsDefaults.Create();
        var create = settings.Automation.AutoCreate;
        create.ResourceFilterLifeCrystalMinimum = 6;
        create.PyramidMaximumDepth = 10;
        create.StarfuryMaximumDistance = 100;
        create.JungleRouteDepth = AutoCreateJungleRouteDepth.ExtremelyDeep;
        using var window = new SettingsWindow(settings);
        var page = window.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        string[] ids = ["LifeCrystals", "PyramidDepth", "Starfury", "JungleDepth"];
        foreach (string id in ids) Filter(page, id).IsChecked = false;
        var saved = window.PageHost.CreateAppliedSnapshot();
        var disabled = saved.Automation.AutoCreate;
        Check.Equal(0, disabled.ResourceFilterLifeCrystalMinimum);
        Check.Equal(0, disabled.PyramidMaximumDepth);
        Check.Equal(0, disabled.StarfuryMaximumDistance);
        Check.Equal(AutoCreateJungleRouteDepth.None, disabled.JungleRouteDepth);
        using var reopened = new SettingsWindow(saved);
        page = reopened.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        foreach (string id in ids)
        {
            Check.False(Level(page, id).IsEnabled);
            Filter(page, id).IsChecked = true;
            Check.True(Level(page, id).IsEnabled);
        }
        var restored = reopened.PageHost.CreateAppliedSnapshot().Automation.AutoCreate;
        Check.Equal(6, restored.ResourceFilterLifeCrystalMinimum);
        Check.Equal(10, restored.PyramidMaximumDepth);
        Check.Equal(100, restored.StarfuryMaximumDistance);
        Check.Equal(AutoCreateJungleRouteDepth.ExtremelyDeep, restored.JungleRouteDepth);
    }, token);

    private static Task FilterRowOrderJourney(CancellationToken token) => StaTestHost.RunAsync(() =>
    {
        using var window = new SettingsWindow(AppSettingsDefaults.Create());
        var page = window.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        string[] expected =
        [
            "Pyramid", "PyramidDepth", "PyramidCoins", "JungleDepth", "HookGems", "Crimson",
            "SpawnTrees", "DungeonType", "LifeCrystals", "SpelunkerPotions", "FeatherfallPotions",
            "ResourceItem" + AutoCreateResourceFilterItem.Mask(AutoCreateResourceFilterItem.FeralClaws),
            "ResourceItem" + AutoCreateResourceFilterItem.Mask(AutoCreateResourceFilterItem.Boomstick),
            "ResourceItem" + AutoCreateResourceFilterItem.Mask(AutoCreateResourceFilterItem.AnkletOfTheWind),
            "Starfury", "FinchStaff"
        ];
        Check.Sequence(expected.Select(id => "FilterRow" + id),
            page.SeedFilterRows.Children.Cast<System.Windows.Controls.Grid>().Select(row => row.Name));
        Check.Equal(4, Level(page, "JungleDepth").Labels.Count);
    }, token);

    private static void CheatFilterIndicatorPriority()
    {
        var settings = new AutoCreateWorldSettings
        {
            EnableSeedFiltering = true,
            EnablePyramidFilter = false,
            RequireCrimsonBetweenDungeonAndSpawn = false,
            JungleRouteDepth = AutoCreateJungleRouteDepth.None, HookGemMask = 0,
            PyramidFilterCoinPileMinimum = 0,
            PyramidMaximumDepth = 0
        };
        Check.Equal(
            Color.FromArgb(217, 166, 46).ToArgb(),
            CheatFilterIndicator.GetColor(
                CheatFilterIndicator.Resolve(settings)).ToArgb());

        settings.EnablePyramidFilter = true;
        Check.Equal(
            Color.FromArgb(217, 166, 46).ToArgb(),
            CheatFilterIndicator.GetColor(
                CheatFilterIndicator.Resolve(settings)).ToArgb());
        settings.PyramidFilterCoinPileMinimum = 1;
        Check.Equal(
            Color.FromArgb(240, 138, 50).ToArgb(),
            CheatFilterIndicator.GetColor(
                CheatFilterIndicator.Resolve(settings)).ToArgb());
        settings.PyramidFilterCoinPileMinimum = 0;
        settings.HookGemMask = 63;
        Check.Equal(CheatFilterIndicatorLevel.Terrain, CheatFilterIndicator.Resolve(settings));
        settings.ResourceFilterLifeCrystalMinimum = 1;
        Check.Equal(CheatFilterIndicatorLevel.Resource, CheatFilterIndicator.Resolve(settings));
        settings.ResourceFilterLifeCrystalMinimum = 0;
        settings.HookGemMask = 0;

        static CheatFilterIndicatorLevel RaceIndicator(RaceCheatSettings values) =>
            CheatFilterIndicator.Resolve(Race.Client.RaceWorldSettingsFactory.EffectiveFilters(values, true));

        RaceCheatSettings raceSettings = RaceCheatSettings.Disabled with
        {
            Enabled = true,
            PyramidEnabled = true,
            PyramidMaximumDepth = 0
        };
        Check.Equal(
            Color.FromArgb(217, 166, 46).ToArgb(),
            CheatFilterIndicator.GetColor(
                RaceIndicator(raceSettings)).ToArgb());
        raceSettings = raceSettings with { PyramidCoinPileMinimum = 1 };
        Check.Equal(CheatFilterIndicatorLevel.Terrain,
            RaceIndicator(raceSettings with { PyramidCoinPileMinimum = 0, HookGemMask = 63 }));
        Check.Equal(CheatFilterIndicatorLevel.Resource,
            RaceIndicator(raceSettings with { HookGemMask = 63, LifeCrystalMinimum = 1 }));
        Check.Equal(
            Color.FromArgb(240, 138, 50).ToArgb(),
            CheatFilterIndicator.GetColor(
                RaceIndicator(raceSettings)).ToArgb());

        settings.RequireCrimsonBetweenDungeonAndSpawn = true;
        Check.Equal(
            Color.FromArgb(240, 138, 50).ToArgb(),
            CheatFilterIndicator.GetColor(
                CheatFilterIndicator.Resolve(settings)).ToArgb());

        settings.StarfuryMaximumDistance = 100;
        Check.Equal(CheatFilterIndicatorLevel.Resource, CheatFilterIndicator.Resolve(settings));
        settings.StarfuryMaximumDistance = 0;
        settings.FinchStaffMaximumDistance = 800;
        Check.Equal(CheatFilterIndicatorLevel.Resource, CheatFilterIndicator.Resolve(settings));
        settings.FinchStaffMaximumDistance = 0;
        Check.Equal(CheatFilterIndicatorLevel.Resource, RaceIndicator(raceSettings with { StarfuryMaximumDistance = 300 }));
        Check.Equal(CheatFilterIndicatorLevel.Resource, RaceIndicator(raceSettings with { FinchStaffMaximumDistance = 300 }));

        settings.ResourceFilterItemMask =
            AutoCreateResourceFilterItem.BoomstickMask;
        Check.Equal(
            Color.FromArgb(213, 72, 72).ToArgb(),
            CheatFilterIndicator.GetColor(
                CheatFilterIndicator.Resolve(settings)).ToArgb());
    }

    private static Task AboutPageJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        using var service = new FakeUpdateService(new Version(9, 8, 7, 6));
        AppSettings settings = AppSettingsDefaults.Create();
        settings.General.Language = "English";
        using var window = new SettingsWindow(settings, applicationUpdateService: service);
        Check.Equal(SettingsPageId.About, window.PageHost.Pages.Last().Id);
        WpfAboutSettingsPage page = window.PageHost.GetOrCreatePage<WpfAboutSettingsPage>(SettingsPageId.About);
        Check.Equal("v9.8.7.6", page.DisplayedVersion);
        var root = (System.Windows.Controls.ScrollViewer)window.PageHost.Pages.Single(entry => entry.Id == SettingsPageId.About).PageElement!;
        var cards = (System.Windows.Controls.StackPanel)root.Content;
        var updates = cards.Children.OfType<TerrariaSplit.UI.Wpf.Controls.SettingCard>().Last();
        var body = (System.Windows.Controls.StackPanel)updates.Content;
        var button = body.Children.OfType<System.Windows.Controls.Button>().Single();
        var status = body.Children.OfType<System.Windows.Controls.TextBlock>().Single();
        Check.True(body.Children.IndexOf(status) > body.Children.IndexOf(button));
        Check.Equal(System.Windows.Visibility.Collapsed, status.Visibility);
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check.Equal("TerrariaSplit is up to date.", status.Text);
        Check.Equal(System.Windows.Visibility.Visible, status.Visibility);
        Check.True(string.IsNullOrEmpty(updates.Subtitle));
        window.Dispose();
        Check.True(service.Disposed);
    }, cancellationToken);

    private static Task AllIconFilesJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.General.Language = "English";
        settings.Route.SplitRoute =
        [
            new SplitRouteEntry
            {
                Id = "split:icon-test",
                DisplayName = "Icon test",
                Enabled = true,
                Condition = SplitCondition.All(
                [
                    SplitCatalog.CreateBossFactCondition(SplitCatalog.Destroyer),
                    SplitCatalog.CreateBossFactCondition(SplitCatalog.Twins)
                ]),
                IconTargetIds = [SplitCatalog.Destroyer, SplitCatalog.Twins]
            }
        ];

        using var window = new SettingsWindow(
            settings,
            applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        window.PageHost.Select(SettingsPageId.Splits);
        WpfSplitSettingsPage page = window.PageHost.GetOrCreatePage<WpfSplitSettingsPage>(SettingsPageId.Splits);

        Check.True(page.AllIconFilesSectionVisibleForTests);
        Check.Equal(2, page.AllIconFileBoxesForTests.Count);
        Check.True(page.IconOverrideBoxForTests.Items
            .Cast<object>()
            .Skip(1)
            .All(item => item.ToString()?.StartsWith("Single icon: ", StringComparison.Ordinal) == true));
        const string customPath = @"C:\icons\destroyer-custom.png";
        page.AllIconFileBoxesForTests[SplitCatalog.Destroyer].Text = customPath;

        page.IconOverrideBoxForTests.SelectedIndex = 1;
        Check.False(page.AllIconFilesSectionVisibleForTests);
        page.IconOverrideBoxForTests.SelectedIndex = 0;
        Check.True(page.AllIconFilesSectionVisibleForTests);
        Check.Equal(customPath, page.AllIconFileBoxesForTests[SplitCatalog.Destroyer].Text);

        AppSettings draft = window.PageHost.CreateAppliedSnapshot();
        SplitIconOverride iconOverride = draft.Route.SplitRoute.Single().IconOverride;
        Check.Equal(SplitIconOverrideSource.All, iconOverride.Source);
        Check.Equal(customPath, iconOverride.AllIconFilePaths[SplitCatalog.Destroyer]);
        Check.False(iconOverride.AllIconFilePaths.ContainsKey(SplitCatalog.Twins));

        SplitDefinition definition = SplitCatalog.Build(draft).Single();
        Check.Sequence([customPath, "twins.png"], definition.IconFileNames);
        Check.Sequence([SplitCatalog.Destroyer, SplitCatalog.Twins], definition.IconKeys);
    }, cancellationToken);

    private static Task SplitEditorValidationJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.General.Language = "English";
        List<SplitCondition> facts = settings.Route.SplitRoute.Take(3)
            .Select(entry => entry.Condition.ToFlatGroup().GetFactConditions().First().Clone()).ToList();
        SplitCondition nested = SplitCondition.All([facts[0], SplitCondition.AtLeast([facts[1], facts[2]], 1)]);
        Check.False(SplitConditionEditorMode.CanUseBasicEditor(nested));
        settings.Route.SplitRoute =
        [
            new SplitRouteEntry
            {
                Id = "split:advanced-test", DisplayName = "Advanced", Enabled = true,
                Condition = nested, UseAdvancedConditionEditor = true
            }
        ];
        var warnings = new List<string>();
        using var window = new SettingsWindow(settings,
            messageBoxPresenter: (_, message, _, _, _) =>
            {
                warnings.Add(message);
                return DialogResult.OK;
            },
            applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        window.PageHost.Select(SettingsPageId.Splits);
        WpfSplitSettingsPage page = window.PageHost.GetOrCreatePage<WpfSplitSettingsPage>(SettingsPageId.Splits);
        Check.True(page.AdvancedConditionModeForTests);
        page.AdvancedConditionButtonForTests.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check.True(page.AdvancedConditionModeForTests);
        Check.Equal(1, warnings.Count);
        Check.Equal("Advanced condition cannot be converted to basic editor without losing structure.", warnings[0]);

        page.AdvancedConditionBoxForTests.Text = "ALL(";
        Check.False(window.TryApplyForTests(out string error));
        Check.False(string.IsNullOrWhiteSpace(error));
        page.AdvancedConditionBoxForTests.Text = SplitConditionText.Format(nested, settings.General.Language);
        Check.True(window.TryApplyForTests(out _));
        Check.True(window.Result.Route.SplitRoute.Single().UseAdvancedConditionEditor);
        Check.Equal(SplitConditionText.Format(nested, settings.General.Language),
            SplitConditionText.Format(window.Result.Route.SplitRoute.Single().Condition, settings.General.Language));

        page.AdvancedConditionBoxForTests.Text = SplitConditionText.Format(SplitCondition.All(facts), settings.General.Language);
        page.AdvancedConditionButtonForTests.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check.False(page.AdvancedConditionModeForTests);
        Check.Equal(1, warnings.Count);
        Check.True(window.TryApplyForTests(out _));
        Check.False(window.Result.Route.SplitRoute.Single().UseAdvancedConditionEditor);
    }, cancellationToken);

    private static Task SettingsDraftJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        AppSettings source = AppSettingsDefaults.Create();
        source.General.Language = "English";
        source.Automation.AutoCreate.WorldSize = AutoCreateWorldSize.Large;
        using var form = new SettingsWindow(source, applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        foreach (SettingsPageId pageId in form.PageHost.Pages.Select(page => page.Id))
        {
            form.PageHost.Select(pageId);
            Check.True(form.PageHost.IsCreated(pageId));
        }
        WpfUiSettingsPage ui = form.PageHost.GetOrCreatePage<WpfUiSettingsPage>(SettingsPageId.Ui);
        foreach ((UiColumnDescriptor primary, UiColumnDescriptor attached) in UiColumnDescriptors.SharedWidthPairs)
        {
            System.Windows.Controls.TextBox primaryWidth = ui.GetColumnWidthBoxForTests(primary.Key);
            System.Windows.Controls.TextBox attachedWidth = ui.GetColumnWidthBoxForTests(attached.Key);
            Check.True(ReferenceEquals(primaryWidth, attachedWidth));
            primaryWidth.Text = "333";
            System.Windows.Controls.ComboBox primaryAlignment = ui.GetColumnAlignmentBoxForTests(primary.Key);
            System.Windows.Controls.ComboBox attachedAlignment = ui.GetColumnAlignmentBoxForTests(attached.Key);
            Check.True(ReferenceEquals(primaryAlignment, attachedAlignment));
            primaryAlignment.SelectedIndex = 1;
        }
        ui.IconNameGapBoxForTests.Text = "7";
        ui.NameTimeGapBoxForTests.Text = "8";
        ui.TimeDeltaGapBoxForTests.Text = "9";

        System.Windows.Controls.CheckBox nameShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.Name.Key);
        System.Windows.Controls.CheckBox attachedNameShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.AttachedName.Key);
        Check.False(nameShow.IsChecked == true);
        Check.False(attachedNameShow.IsChecked == true);
        nameShow.IsChecked = true;
        attachedNameShow.IsChecked = true;
        nameShow.IsChecked = false;
        Check.False(ui.GetColumnFontSizeBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.GetColumnWidthBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.GetColumnAlignmentBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.IconNameGapBoxForTests.IsEnabled);
        Check.True(ui.NameTimeGapBoxForTests.IsEnabled);

        attachedNameShow.IsChecked = false;
        Check.False(ui.GetColumnFontSizeBoxForTests(UiColumnDescriptors.AttachedName.Key).IsEnabled);
        Check.False(ui.GetColumnWidthBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.False(ui.GetColumnAlignmentBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.IconNameGapBoxForTests.IsEnabled);
        Check.False(ui.NameTimeGapBoxForTests.IsEnabled);

        nameShow.IsChecked = true;
        attachedNameShow.IsChecked = true;
        Check.True(ui.GetColumnFontSizeBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.GetColumnWidthBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.GetColumnAlignmentBoxForTests(UiColumnDescriptors.Name.Key).IsEnabled);
        Check.True(ui.IconNameGapBoxForTests.IsEnabled);
        Check.True(ui.NameTimeGapBoxForTests.IsEnabled);

        System.Windows.Controls.CheckBox iconShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.Icon.Key);
        System.Windows.Controls.CheckBox attachedIconShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.AttachedIcon.Key);
        iconShow.IsChecked = false;
        attachedIconShow.IsChecked = false;
        Check.False(ui.IconNameGapBoxForTests.IsEnabled);
        iconShow.IsChecked = true;
        attachedIconShow.IsChecked = true;
        Check.True(ui.IconNameGapBoxForTests.IsEnabled);

        System.Windows.Controls.CheckBox timeShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.Time.Key);
        System.Windows.Controls.CheckBox attachedTimeShow = ui.GetColumnShowBoxForTests(UiColumnDescriptors.AttachedTime.Key);
        timeShow.IsChecked = false;
        attachedTimeShow.IsChecked = false;
        Check.False(ui.TimeDeltaGapBoxForTests.IsEnabled);
        timeShow.IsChecked = true;
        attachedTimeShow.IsChecked = true;
        Check.True(ui.TimeDeltaGapBoxForTests.IsEnabled);

        foreach (UiColumnDescriptor descriptor in UiColumnDescriptors.All.Where(static descriptor => descriptor.ShowItalic))
        {
            System.Windows.Controls.CheckBox italicBox = Check.Is<System.Windows.Controls.CheckBox>(ui.GetItalicBoxForTests(descriptor.Key));
            italicBox.IsChecked = true;
        }
        WpfColorSettingsPage colors = form.PageHost.GetOrCreatePage<WpfColorSettingsPage>(SettingsPageId.Colors);
        Check.True(colors.ColorTextBoxes.ContainsKey(nameof(UiColorSettings.NameText)));
        Check.True(colors.ColorTextBoxes.ContainsKey(nameof(UiColorSettings.ActiveNameText)));
        Check.True(colors.ColorTextBoxes.ContainsKey(nameof(UiColorSettings.CompletedNameText)));
        Check.True(colors.ColorTextBoxes.ContainsKey(nameof(UiColorSettings.DeltaEqualText)));
        Check.True(colors.ColorTextBoxes.ContainsKey(nameof(UiColorSettings.TimerEqualText)));
        colors.ColorTextBoxes[nameof(UiColorSettings.NameText)].Text = "#123456";
        colors.ColorTextBoxes[nameof(UiColorSettings.ActiveNameText)].Text = "#345678";
        colors.ColorTextBoxes[nameof(UiColorSettings.CompletedNameText)].Text = "#654321";
        colors.ColorTextBoxes[nameof(UiColorSettings.DeltaEqualText)].Text = "#456789";
        colors.ColorTextBoxes[nameof(UiColorSettings.TimerEqualText)].Text = "#ABCDEF";
        WpfAdvancedSettingsPage advanced = form.PageHost.GetOrCreatePage<WpfAdvancedSettingsPage>(SettingsPageId.Advanced);
        Check.Sequence(new[] { "DEBUG", "INFO", "WARN", "ERROR", "No logging" }, advanced.MinimumLogLevelBox.Items.Cast<string>());
        Check.Equal(3, advanced.MinimumLogLevelBox.SelectedIndex);
        advanced.MinimumLogLevelBox.SelectedIndex = 4;
        Check.Equal("NONE", form.PageHost.CreateAppliedSnapshot().Advanced.MinimumLogLevel);
        advanced.MinimumLogLevelBox.SelectedIndex = 0;
        Check.False(advanced.EnableManualSplitBox.IsChecked == true);
        Check.False(advanced.ManualSplitKeyBox.IsEnabled);
        advanced.EnableManualSplitBox.IsChecked = true;
        advanced.ManualSplitKeyBox.Hotkey = System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.F7;
        Check.True(advanced.ManualSplitKeyBox.IsEnabled);
        AppSettings draft = form.PageHost.CreateAppliedSnapshot();
        Check.False(ReferenceEquals(source, draft));
        Check.Equal("English", draft.General.Language);
        Check.True(draft.Route.SplitRoute.Count > 0);
        foreach (UiColumnDescriptor descriptor in UiColumnDescriptors.All.Where(static descriptor => descriptor.ShowItalic))
        {
            Check.True(descriptor.GetValue(draft.Overlay.Columns)?.Italic == true);
            Check.False(descriptor.GetValue(source.Overlay.Columns)?.Italic == true);
        }
        foreach ((UiColumnDescriptor primary, UiColumnDescriptor attached) in UiColumnDescriptors.SharedWidthPairs)
        {
            Check.Equal(333, primary.GetValue(draft.Overlay.Columns)?.Width ?? 0);
            Check.Equal(333, attached.GetValue(draft.Overlay.Columns)?.Width ?? 0);
            Check.Equal(UiColumnAlignment.Center, UiColumnDescriptors.GetSharedAlignment(draft.Overlay.Columns, primary));
            Check.Equal(UiColumnAlignment.Center, UiColumnDescriptors.GetSharedAlignment(draft.Overlay.Columns, attached));
        }
        Check.Equal(7, draft.Overlay.Columns.IconNameGap);
        Check.Equal(8, draft.Overlay.Columns.NameTimeGap);
        Check.Equal(9, draft.Overlay.Columns.TimeDeltaGap);
        Check.Equal("#123456", draft.Overlay.Colors.NameText);
        Check.Equal("#345678", draft.Overlay.Colors.ActiveNameText);
        Check.Equal("#654321", draft.Overlay.Colors.CompletedNameText);
        Check.Equal("#456789", draft.Overlay.Colors.DeltaEqualText);
        Check.Equal("#ABCDEF", draft.Overlay.Colors.TimerEqualText);
        Check.True(draft.Advanced.EnableManualSplit);
        Check.Equal("DEBUG", draft.Advanced.MinimumLogLevel);
        Check.Equal("ERROR", source.Advanced.MinimumLogLevel);
        Check.Equal(
            (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.F7).ToString(),
            draft.Hotkeys.ManualSplitKey);
        Check.False(string.Equals(source.Overlay.Colors.NameText, draft.Overlay.Colors.NameText, StringComparison.Ordinal));
        Check.Equal("English", source.General.Language);
        WpfAutomationSettingsPage automation = form.PageHost.GetOrCreatePage<WpfAutomationSettingsPage>(SettingsPageId.Automation);
        Check.Sequence(new[] { "1", "2", "3", "4", "5", "6+" }, Level(automation, "LifeCrystals").Labels);
        Check.Sequence(new[] { "1", "2", "3", "4+" }, Level(automation, "PyramidCoins").Labels);
        Check.Equal(4, Level(automation, "PyramidDepth").Labels.Count);
        Check.True(Filter(automation, "Pyramid").IsEnabled);
        Check.True(Filter(automation, "Crimson").IsEnabled);
        Check.True(Filter(automation, "Crimson").IsChecked == true);
        Check.True(Filter(automation, "JungleDepth").IsEnabled);
        automation.AutoCreateSeedFilteringBox.IsChecked = true;
        automation.AutoCreateWorldSizeBox.SelectedIndex = Array.IndexOf(AutoCreateWorldSize.All, AutoCreateWorldSize.Small);
        Filter(automation, "Pyramid").IsChecked = true;
        Check.True(Filter(automation, "PyramidCoins").IsEnabled);
        Check.True(Filter(automation, "PyramidCoins").IsChecked == true);
        Level(automation, "PyramidCoins").SelectedIndex = 2;
        Check.True(Filter(automation, "Crimson").IsEnabled);
        Filter(automation, "Crimson").IsChecked = true;
        Check.True(Level(automation, "Crimson").IsEnabled);
        Check.True(Filter(automation, "JungleDepth").IsEnabled);
        Filter(automation, "JungleDepth").IsChecked = true;
        Check.True(Filter(automation, "JungleDepth").IsChecked == true);
        Check.True(Level(automation, "JungleDepth").IsEnabled);
        Check.True(AutoCreateResourceFilterItem.All.All(item => Filter(automation, "ResourceItem" + AutoCreateResourceFilterItem.Mask(item)).IsEnabled));
        Check.True(Filter(automation, "LifeCrystals").IsEnabled);
        Check.True(Filter(automation, "SpelunkerPotions").IsEnabled);
        Check.True(Filter(automation, "FeatherfallPotions").IsEnabled);
        automation.AutoCreateSpecialSeedBoxes[AutoCreateSpecialWorldSeed.NotTheBees].IsChecked = true;
        Check.True(Filter(automation, "Pyramid").IsEnabled);
        Check.True(Filter(automation, "Crimson").IsEnabled);
        Check.True(Filter(automation, "Crimson").IsChecked == true);
        Check.True(Filter(automation, "JungleDepth").IsEnabled);
        Check.True(Filter(automation, "JungleDepth").IsChecked == true);
        automation.AutoCreateSpecialSeedBoxes[AutoCreateSpecialWorldSeed.NotTheBees].IsChecked = false;
        Check.True(Filter(automation, "Crimson").IsEnabled);
        automation.AutoCreateSecretSeedsBox.Text = "secret";
        Check.True(Filter(automation, "Crimson").IsEnabled);
        Check.True(Filter(automation, "Pyramid").IsEnabled);
        automation.AutoCreateSecretSeedsBox.Text = string.Empty;
        Filter(automation, "Crimson").IsChecked = true;
        Filter(automation, "JungleDepth").IsChecked = true;
        automation.AutoCreateFixedSeedBox.Text = " 8675309 ";
        Check.False(Filter(automation, "Pyramid").IsEnabled);
        Check.True(Filter(automation, "Pyramid").IsChecked == true);
        Check.False(Filter(automation, "Crimson").IsEnabled);
        Check.True(Filter(automation, "Crimson").IsChecked == true);
        Check.False(Filter(automation, "JungleDepth").IsEnabled);
        AppSettings fixedSeedDraft = form.PageHost.CreateAppliedSnapshot();
        Check.Equal("8675309", fixedSeedDraft.Automation.AutoCreate.FixedSeed);
        Check.True(fixedSeedDraft.Automation.AutoCreate.EnablePyramidFilter);
        Check.True(fixedSeedDraft.Automation.AutoCreate.RequireCrimsonBetweenDungeonAndSpawn);
        Check.True(fixedSeedDraft.Automation.AutoCreate.JungleRouteDepth != AutoCreateJungleRouteDepth.None);
        automation.AutoCreateFixedSeedBox.Text = string.Empty;
        Check.True(Filter(automation, "Pyramid").IsEnabled);
        Check.True(Filter(automation, "Starfury").IsEnabled);
        Check.False(Level(automation, "Starfury").IsEnabled);
        Filter(automation, "Starfury").IsChecked = true;
        Level(automation, "Starfury").SelectedIndex = 1;
        Check.Equal(200, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.StarfuryMaximumDistance);
        Check.Equal(1, Level(automation, "Starfury").SelectedIndex);
        Filter(automation, "FinchStaff").IsChecked = true;
        Level(automation, "FinchStaff").SelectedIndex = 1;
        Check.Equal(500, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.FinchStaffMaximumDistance);
        Filter(automation, "DungeonType").IsChecked = true;
        Filter(automation, "OptionDungeonType1").IsChecked = false;
        Filter(automation, "SpawnTrees").IsChecked = true;
        Level(automation, "SpawnTrees").SelectedIndex = 1;
        Filter(automation, "HookGems").IsChecked = true;
        Level(automation, "HookGems").SelectedIndex = 3;
        var abi8Settings = form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate;
        Check.Equal(6, abi8Settings.DungeonEntranceMask);
        Check.Equal(150, abi8Settings.TreeScoreMinimum);
        Check.Equal(56, abi8Settings.HookGemMask);
        automation.AutoCreateSeedFilteringBox.IsChecked = false;
        Check.False(Filter(automation, "SpawnTrees").IsEnabled);
        Check.False(Filter(automation, "HookGems").IsEnabled);
        Check.False(Filter(automation, "DungeonType").IsEnabled);
        Check.False(Filter(automation, "Starfury").IsEnabled);
        Check.False(Filter(automation, "FinchStaff").IsEnabled);
        Check.Equal(200, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.StarfuryMaximumDistance);
        Check.Equal(500, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.FinchStaffMaximumDistance);
        automation.AutoCreateSeedFilteringBox.IsChecked = true;
        Filter(automation, "Starfury").IsChecked = false;
        Check.Equal(0, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.StarfuryMaximumDistance);
        Check.False(Level(automation, "Starfury").IsEnabled);
        Level(automation, "PyramidDepth").SelectedIndex = 1;
        Check.Equal(20, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.PyramidMaximumDepth);
        automation.AutoCreateSeedFilteringBox.IsChecked = false;
        Check.False(Filter(automation, "PyramidDepth").IsEnabled);
        Check.Equal(20, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.PyramidMaximumDepth);
        automation.AutoCreateSeedFilteringBox.IsChecked = true;
        Check.True(Level(automation, "PyramidDepth").IsEnabled);
        Filter(automation, "Pyramid").IsChecked = false;
        Check.False(Filter(automation, "PyramidDepth").IsEnabled);
        Check.False(Level(automation, "PyramidDepth").IsEnabled);
        Check.Equal(20, form.PageHost.CreateAppliedSnapshot().Automation.AutoCreate.PyramidMaximumDepth);
        Filter(automation, "Pyramid").IsChecked = true;
        Check.True(Level(automation, "PyramidDepth").IsEnabled);
        Filter(automation, "Crimson").IsChecked = true;
        Filter(automation, "JungleDepth").IsChecked = true;
        AppSettings resourceDraft = form.PageHost.CreateAppliedSnapshot();
        Check.True(resourceDraft.Automation.AutoCreate.EnableSeedFiltering);
        Check.Equal(3, resourceDraft.Automation.AutoCreate.PyramidFilterCoinPileMinimum);
        Check.Equal(AutoCreateJungleRouteDepth.Medium, resourceDraft.Automation.AutoCreate.JungleRouteDepth);
        Check.Equal(0, resourceDraft.Automation.AutoCreate.ResourceFilterItemMask);
        Check.Equal(0, resourceDraft.Automation.AutoCreate.ResourceFilterLifeCrystalMinimum);
        Check.Equal(0, resourceDraft.Automation.AutoCreate.ResourceFilterSpelunkerPotionMinimum);
        Check.Equal(0, resourceDraft.Automation.AutoCreate.ResourceFilterFeatherfallPotionMinimum);
        Check.True(source.Automation.AutoCreate.RequireCrimsonBetweenDungeonAndSpawn);
        using var contextMenu = new System.Windows.Forms.ContextMenuStrip();
        bool cheatsToggleRequested = false;
        new MainFormContextMenuBuilder().Rebuild(
            contextMenu,
            resourceDraft,
            canOpenSettings: true,
            canSwitchSettingsFile: true,
            canSwitchRoute: true,
            canUseStandardAutomation: true,
            static () => { },
            static () => { },
            static () => { },
            () => cheatsToggleRequested = true,
            static _ => { },
            static _ => { },
            static () => { });
        var cheatsItem = Check.Is<System.Windows.Forms.ToolStripMenuItem>(
            contextMenu.Items[MainFormContextMenuBuilder.CheatsToggleItemName]);
        Check.Equal("Seed Filtering", cheatsItem.Text);
        Check.True(cheatsItem.Checked);
        cheatsItem.PerformClick();
        Check.True(cheatsToggleRequested);

        var settingsFileMenu = Check.Is<System.Windows.Forms.ToolStripMenuItem>(
            contextMenu.Items[MainFormContextMenuBuilder.SettingsFileMenuItemName]);
        Check.True(settingsFileMenu.Enabled);
        new MainFormContextMenuBuilder().Rebuild(
            contextMenu,
            resourceDraft,
            canOpenSettings: false,
            canSwitchSettingsFile: false,
            canSwitchRoute: false,
            canUseStandardAutomation: false,
            static () => { },
            static () => { },
            static () => { },
            static () => { },
            static _ => { },
            static _ => { },
            static () => { });
        settingsFileMenu = Check.Is<System.Windows.Forms.ToolStripMenuItem>(
            contextMenu.Items[MainFormContextMenuBuilder.SettingsFileMenuItemName]);
        var settingsItem = Check.Is<System.Windows.Forms.ToolStripMenuItem>(
            contextMenu.Items[MainFormContextMenuBuilder.SettingsItemName]);
        Check.False(settingsFileMenu.Enabled);
        Check.False(settingsItem.Enabled);
        cheatsItem = Check.Is<System.Windows.Forms.ToolStripMenuItem>(
            contextMenu.Items[MainFormContextMenuBuilder.CheatsToggleItemName]);
        Check.False(cheatsItem.Enabled);

        Check.False(HotkeyCommandMapper.TryMap(
            HotkeyAction.PauseResume,
            DateTime.UtcNow,
            createWorldRunning: false,
            enterWorldRunning: false,
            isRaceModeEnabled: true,
            isInRaceRoom: false,
            out _));
        Check.False(HotkeyCommandMapper.TryMap(
            HotkeyAction.CreateWorld,
            DateTime.UtcNow,
            createWorldRunning: false,
            enterWorldRunning: false,
            isRaceModeEnabled: true,
            isInRaceRoom: false,
            out _));
        Check.False(HotkeyCommandMapper.TryMap(
            HotkeyAction.ManualSplit,
            DateTime.UtcNow,
            createWorldRunning: false,
            enterWorldRunning: false,
            isRaceModeEnabled: true,
            isInRaceRoom: false,
            out _));
        Check.True(HotkeyCommandMapper.TryMap(
            HotkeyAction.ManualSplit,
            DateTime.UtcNow,
            createWorldRunning: false,
            enterWorldRunning: false,
            isRaceModeEnabled: false,
            isInRaceRoom: false,
            out AppCommand manualSplit));
        Check.Is<CompleteNextSplitManuallyCommand>(manualSplit);
        Check.True(HotkeyCommandMapper.TryMap(
            HotkeyAction.CreateWorld,
            DateTime.UtcNow,
            createWorldRunning: true,
            enterWorldRunning: false,
            isRaceModeEnabled: true,
            isInRaceRoom: false,
            out AppCommand cancelCreate));
        Check.Is<CancelCreateWorldCommand>(cancelCreate);
        Check.True(HotkeyCommandMapper.TryMap(
            HotkeyAction.MouseClickThrough,
            DateTime.UtcNow,
            createWorldRunning: true,
            enterWorldRunning: false,
            isRaceModeEnabled: false,
            isInRaceRoom: false,
            out AppCommand toggleMouseClickThrough));
        Check.Is<ToggleMouseClickThroughCommand>(toggleMouseClickThrough);
    }, cancellationToken);

    private static Task HotkeyThreadAffinityJourney(
        CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        using var owner = new System.Windows.Forms.Form();
        _ = owner.Handle;
        int ownerThreadId = Environment.CurrentManagedThreadId;
        var manager = new RecordingHotkeyManager();
        using var shell = new HotkeyShell(
            owner,
            manager,
            AppSettingsDefaults.Create,
            () => owner.Handle,
            () => owner.IsHandleCreated,
            registerGlobalHotkeys: true,
            _ => { });

        Task.Run(shell.Register).GetAwaiter().GetResult();
        System.Windows.Forms.Application.DoEvents();
        Check.Equal(ownerThreadId, manager.LastRegisterThreadId);

        Task.Run(shell.Unregister).GetAwaiter().GetResult();
        System.Windows.Forms.Application.DoEvents();
        Check.Equal(ownerThreadId, manager.LastDisposeThreadId);
    }, cancellationToken);

    private static void OverlayLayoutJourney()
    {
        var settings = AppSettingsDefaults.Create();
        Check.False(settings.Overlay.Columns.Name.Show);
        Check.False(settings.Overlay.Columns.AttachedName.Show);
        Check.Equal(260, settings.Overlay.Columns.Name.Width);
        Check.Equal(16f, settings.Overlay.Columns.Name.FontSize);
        Check.Equal(UiColumnAlignment.Center, settings.Overlay.Columns.NameAlignment);
        int initialHeight = OverlayCompositeLayoutCalculator.GetFittingHeight(900, 700, settings, 12, 5, 9);
        var initial = new System.Drawing.Rectangle(100, 200, 900, initialHeight);
        Check.True(OverlayCompositeLayoutCalculator.TryCreate(initial, settings, 12, 5, 9, out OverlayCompositeLayout layout));
        Check.True(new System.Drawing.Rectangle(System.Drawing.Point.Empty, initial.Size).Contains(layout.StatusLocalBounds));
        Check.True(new System.Drawing.Rectangle(System.Drawing.Point.Empty, initial.Size).Contains(layout.TimerLocalBounds));
        Check.True(layout.TimerLocalBounds.Contains(layout.Layout.TimerRect));

        settings.Overlay.Columns.Name.Show = true;
        settings.Overlay.Columns.AttachedName.Show = true;
        ColumnRects primaryColumns = SplitListRenderer.GetColumnRects(settings, new System.Drawing.Rectangle(0, 0, 1000, 60));
        if (primaryColumns.Icon is not System.Drawing.Rectangle primaryIcon ||
            primaryColumns.Name is not System.Drawing.Rectangle primaryName ||
            primaryColumns.Time is not System.Drawing.Rectangle primaryTime ||
            primaryColumns.Delta is not System.Drawing.Rectangle primaryDelta)
        {
            throw new InvalidOperationException("All primary split columns should be visible by default.");
        }

        Check.True(primaryIcon.Right <= primaryName.Left);
        Check.True(primaryName.Right <= primaryTime.Left);
        Check.True(primaryTime.Right <= primaryDelta.Left);
        Check.Equal(settings.Overlay.Columns.IconNameGap, primaryName.Left - 4 - primaryIcon.Right);
        Check.Equal(settings.Overlay.Columns.NameTimeGap, primaryTime.Left - 4 - (primaryName.Right + 4));
        Check.Equal(settings.Overlay.Columns.TimeDeltaGap, primaryDelta.Left - 4 - (primaryTime.Right + 4));

        settings.Overlay.Columns.Name.Show = false;
        ColumnRects reservedName = SplitListRenderer.GetColumnRects(settings, new System.Drawing.Rectangle(0, 0, 1000, 60));
        if (reservedName.Name is not System.Drawing.Rectangle reservedNameRect ||
            reservedName.Time is not System.Drawing.Rectangle reservedTimeRect)
        {
            throw new InvalidOperationException("A column enabled for attached rows should remain reserved in primary rows.");
        }

        Check.Equal(primaryName, reservedNameRect);
        Check.Equal(primaryTime, reservedTimeRect);

        settings.Overlay.Columns.AttachedName.Show = false;
        ColumnRects withoutName = SplitListRenderer.GetColumnRects(settings, new System.Drawing.Rectangle(0, 0, 1000, 60));
        if (withoutName.Icon is not System.Drawing.Rectangle iconWithoutName ||
            withoutName.Time is not System.Drawing.Rectangle timeWithoutName)
        {
            throw new InvalidOperationException("Icon and time columns should remain visible when name is hidden.");
        }

        Check.False(withoutName.Name.HasValue);
        Check.Equal(settings.Overlay.Columns.NameTimeGap, timeWithoutName.Left - 4 - iconWithoutName.Right);
        settings.Overlay.Columns.Name.Show = true;
        settings.Overlay.Columns.AttachedName.Show = true;

        ColumnRects attachedColumns = SplitListRenderer.GetColumnRects(settings, new System.Drawing.Rectangle(0, 0, 1000, 60), attached: true);
        if (attachedColumns.Icon is not System.Drawing.Rectangle attachedIcon ||
            attachedColumns.Name is not System.Drawing.Rectangle attachedName ||
            attachedColumns.Time is not System.Drawing.Rectangle attachedTime)
        {
            throw new InvalidOperationException("Attached icon, name, and time columns should be visible by default.");
        }

        Check.True(attachedIcon.Right <= attachedName.Left);
        Check.True(attachedName.Right <= attachedTime.Left);
        Check.Equal(primaryColumns, attachedColumns);

        int fittingHeight = OverlayCompositeLayoutCalculator.GetFittingHeight(900, 300, settings, 15, 15, 9);
        Check.True(fittingHeight >= 300);
        Check.True(OverlayCompositeLayoutCalculator.TryCreate(new System.Drawing.Rectangle(0, 0, 900, fittingHeight), settings, 15, 15, 9, out _));
        Check.False(OverlayCompositeLayoutCalculator.TryCreate(new System.Drawing.Rectangle(0, 0, 0, 700), settings, 5, 5, 9, out _));

        var primaryWorkingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var secondaryWorkingArea = new System.Drawing.Rectangle(-1280, 0, 1280, 1024);
        var overlaySize = new System.Drawing.Size(800, 600);
        Check.Equal(
            new System.Drawing.Point(-1200, 120),
            OverlayWindowPlacement.Resolve(
                overlaySize,
                -1200,
                120,
                primaryWorkingArea,
                [primaryWorkingArea, secondaryWorkingArea]));
        Check.Equal(
            new System.Drawing.Point(560, 240),
            OverlayWindowPlacement.Resolve(
                overlaySize,
                5000,
                5000,
                primaryWorkingArea,
                [primaryWorkingArea, secondaryWorkingArea]));

        var controller = new OverlayBoundsController(
            9,
            settings,
            statusCount: 12,
            visibleStatusCount: 12);
        controller.Initialize(new System.Drawing.Rectangle(100, 100, 900, 700));
        System.Drawing.Point timerLocation = controller.CurrentLayout.TimerScreenBounds.Location;
        controller.ApplyCompositeBounds(new System.Drawing.Rectangle(100, 100, 1000, 800));
        Check.Equal(timerLocation, controller.CurrentLayout.TimerScreenBounds.Location);

        controller.MoveBy(new System.Drawing.Point(-100, -timerLocation.Y));
        System.Drawing.Point topEdgeTimerLocation = controller.CurrentLayout.TimerScreenBounds.Location;
        Check.Equal(0, topEdgeTimerLocation.Y);
        controller.UpdateContext(settings, statusCount: 7, visibleStatusCount: 7);
        Check.Equal(topEdgeTimerLocation, controller.CurrentLayout.TimerScreenBounds.Location);
    }

    private static void HotkeyJourney()
    {
        var settings = new AppSettings();
        settings.Hotkeys.PauseResumeKey = "Control, Shift, F10";
        settings.Hotkeys.ResetKey = "ControlKey";
        settings.Hotkeys.CreateWorldKey = "None";
        settings.Hotkeys.ManualSplitKey = "Control, F7";
        System.Windows.Forms.Keys Read(HotkeyAction action) =>
            TerrariaSplit.UI.Input.AppSettingsHotkeys.GetEditorKeys(settings,
                HotkeyBindings.General.Append(HotkeyBindings.ManualSplit).Single(field => field.Action == action));
        Check.Equal(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift | System.Windows.Forms.Keys.F10,
            Read(HotkeyAction.PauseResume));
        Check.Equal(System.Windows.Forms.Keys.F6, Read(HotkeyAction.Reset));
        Check.Equal(System.Windows.Forms.Keys.None, Read(HotkeyAction.CreateWorld));
        Check.Equal(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.F7,
            Read(HotkeyAction.ManualSplit));
        Check.Equal("Ctrl + Shift + F10", TerrariaSplit.UI.Input.HotkeyKeyValidator.Format(
            Read(HotkeyAction.PauseResume)));
        Check.Equal("F10, Control, Shift", TerrariaSplit.UI.Input.HotkeyKeyValidator.ToSettingsValue(Read(HotkeyAction.PauseResume)));
    }

    private static Task AutomationFailureDetailsJourney(
        CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        var exception = new InvalidOperationException(
            "outer failure",
            new ArgumentOutOfRangeException("seed", "inner failure"));
        AutomationResult result = AutomationResult.Failure(
            "Could not choose an accepted world seed.",
            "Seed 1320621295 could not be predicted: prediction status Error.",
            exception, failureCode: "filter.failed");
        string report = AutomationFailureReport.Build(result);

        Check.True(report.Contains(result.UserMessage, StringComparison.Ordinal));
        Check.True(report.Contains(result.DiagnosticMessage, StringComparison.Ordinal));
        Check.True(report.Contains("filter.failed", StringComparison.Ordinal));
        Check.True(report.Contains("System.InvalidOperationException", StringComparison.Ordinal));
        Check.True(report.Contains("inner failure", StringComparison.Ordinal));
        Check.False(report.Contains("Occurred at", StringComparison.Ordinal));
        Check.False(report.Contains("TerrariaSplit version", StringComparison.Ordinal));
        Check.False(report.Contains("Log file", StringComparison.Ordinal));

        AutomationResult ordinaryFailure = AutomationResult.Failure(
            "Could not create or select the Terraria player.",
            "Create world automation failed before world selection.");
        string ordinarySummary = AutomationFailureReport.Build(ordinaryFailure);
        Check.True(ordinarySummary.Contains("automation.failed", StringComparison.Ordinal));
        Check.True(ordinarySummary.Contains(ordinaryFailure.UserMessage, StringComparison.Ordinal));
        Check.True(ordinarySummary.Contains(ordinaryFailure.DiagnosticMessage, StringComparison.Ordinal));

        AutomationResult filterFailure = AutomationResult.Failure(
            "Could not choose an accepted world seed.",
            "status=CandidateFailuresExceeded; attempts=18; detail=native generation failed",
            failureCode: "filter.failed");
        string filterReport = AutomationFailureReport.Build(filterFailure);
        Check.True(filterReport.Contains("filter.failed", StringComparison.Ordinal));
        Check.True(filterReport.Contains("CandidateFailuresExceeded", StringComparison.Ordinal));

        AutomationResult unrelatedException = AutomationResult.Failure(
            "Create world automation failed unexpectedly.",
            "Unhandled create world automation error.",
            new InvalidOperationException("outside advanced seed pre-screen"));
        Check.True(AutomationFailureReport.Build(unrelatedException).Contains("System.InvalidOperationException", StringComparison.Ordinal));

        string longReport = report + Environment.NewLine +
            string.Join(
                Environment.NewLine,
                Enumerable.Repeat("Long diagnostic detail line.", 200));
        using var dialog = new SettingsMessageDialog(
            "Create World",
            longReport,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning,
            static value => value,
            selectableMessage: true);
        Check.Equal(longReport, dialog.DisplayedMessage);
        Check.True(dialog.HasSelectableMessage);
        Check.True(dialog.HasCopyDetailsButton);
        Rectangle workingArea = Screen.PrimaryScreen!.WorkingArea;
        Check.True(dialog.Width <= Math.Max(480, workingArea.Width - 96));
        Check.True(dialog.Height <= Math.Max(360, workingArea.Height - 96));
    }, cancellationToken);

    private static async Task AutomationStepExceptionJourney(CancellationToken cancellationToken)
    {
        var context = new TerrariaAutomationContext("Test");
        InvalidOperationException exception = await Check.ThrowsAsync<InvalidOperationException>(() =>
            context.RunStepAsync(
                "throwing step",
                _ => Task.FromException<bool>(new InvalidOperationException("internal failure")),
                cancellationToken));
        Check.Equal("internal failure", exception.Message);
    }

    private static void TimerProportionalFontLayoutJourney()
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.Overlay.Columns.Timer.FontFamily = "Segoe Script";
        settings.Overlay.Columns.TimerMilliseconds.FontFamily = "Segoe Script";
        settings.Overlay.Columns.Timer.Italic = true;
        settings.Overlay.Columns.TimerMilliseconds.Italic = true;
        settings.General.ShowMouseClickThroughIndicator = true;

        using var bitmap = new System.Drawing.Bitmap(1000, 300);
        using System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap);
        using var resources = new OverlayRenderResources();
        Check.True(resources.Fonts.GetColumnFont(settings.Overlay.Columns.Timer, 1f).Italic);
        Check.True(resources.Fonts.GetColumnFont(settings.Overlay.Columns.TimerMilliseconds, 1f).Italic);
        var layout = new SplitLayout(
            new System.Drawing.Rectangle(0, 0, 900, 60),
            new System.Drawing.Rectangle(0, 80, 900, 180),
            0);
        var context = new OverlayRenderContext(
            settings,
            UiPalette.From(settings.Overlay.Colors),
            default,
            [],
            0,
            SplitTimerPhase.Running,
            TimeSpan.FromMinutes(11) + TimeSpan.FromSeconds(11.11),
            layout,
            0,
            MouseClickThrough: false,
            SplitCompletionAnimation: null,
            SegmentBestDeltaHighlights: new Dictionary<int, SegmentBestDeltaHighlight>(),
            NowUtc: DateTime.UtcNow);

        TimerPaintFrame narrowDigits = TimerRenderer.GetTimerPaintFrame(graphics, context, resources);
        TimerPaintFrame wideDigits = TimerRenderer.GetTimerPaintFrame(
            graphics,
            context with { TimerElapsed = TimeSpan.FromMinutes(58) + TimeSpan.FromSeconds(58.88) },
            resources);

        Check.Equal(narrowDigits.Milliseconds.Bounds.X, wideDigits.Milliseconds.Bounds.X);
        Check.Equal(narrowDigits.Indicator.Bounds.X, wideDigits.Indicator.Bounds.X);

        settings.Overlay.Columns.Timer.Show = false;
        context = context with { CheatFilterIndicator = CheatFilterIndicatorLevel.Resource };
        var fraction = TimerRenderer.GetTimerPaintFrame(graphics, context, resources);
        settings.Overlay.Columns.Timer.FontSize = 140;
        var hiddenMain = TimerRenderer.GetTimerPaintFrame(graphics, context, resources);
        Check.Equal(fraction.Milliseconds.Bounds, hiddenMain.Milliseconds.Bounds);
        Check.Equal(fraction.Indicator.Bounds, hiddenMain.Indicator.Bounds);
        // Paint bounds include a device-pixel guard and may overlap even when the dots do not.
        Check.True(fraction.Indicator.Bounds.X < fraction.PyramidFilterIndicator.Bounds.X);
        Check.Equal(fraction.Indicator.Bounds.Y, fraction.PyramidFilterIndicator.Bounds.Y);
        var filterOnly = TimerRenderer.GetTimerPaintFrame(graphics, context with { MouseClickThrough = true }, resources);
        Check.Equal(fraction.Indicator.Bounds, filterOnly.PyramidFilterIndicator.Bounds);

        settings.Overlay.Columns.Timer.Show = true;
        settings.Overlay.Columns.Timer.FontSize = 30;
        settings.Overlay.Columns.TimerMilliseconds.Show = false;
        var main = TimerRenderer.GetTimerPaintFrame(graphics, context, resources);
        settings.Overlay.Columns.TimerMilliseconds.FontSize = 140;
        var hiddenFraction = TimerRenderer.GetTimerPaintFrame(graphics, context, resources);
        Check.Equal(main.Main.Bounds, hiddenFraction.Main.Bounds);
        Check.Equal(main.Indicator.Bounds, hiddenFraction.Indicator.Bounds);
    }

    private static Task CompletionTextJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        AppSettings source = AppSettingsDefaults.Create();
        using var form = new SettingsWindow(source, applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        form.PageHost.Select(SettingsPageId.Effects);
        var page = form.PageHost.GetOrCreatePage<WpfAnimationSettingsPage>(SettingsPageId.Effects);
        Check.Equal(SplitCompletionAnimationHorizontalPositions.MainTimer, source.Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.Equal(0, page.CompletionAnimationHorizontalPositionBox.SelectedIndex);
        Check.Equal(2, page.CompletionAnimationHorizontalPositionBox.Items.Count);
        Check.Equal(Localizer.Get("Align with main timer", source), page.CompletionAnimationHorizontalPositionBox.Items[0].ToString());
        Check.Equal(Localizer.Get("Align with split timer", source), page.CompletionAnimationHorizontalPositionBox.Items[1].ToString());
        page.CompletionAnimationHorizontalPositionBox.SelectedIndex = 1;
        Check.Equal(3, page.CompletionTextOptions.Count);
        Check.Equal(25, source.Overlay.SplitCompletionText.Time.OutlineThicknessPercent);
        Check.Equal(25, source.Overlay.SplitCompletionText.Hint.OutlineThicknessPercent);
        Check.Equal(25, source.Overlay.SplitCompletionText.Delta.OutlineThicknessPercent);
        Check.Equal(0, source.Overlay.SplitCompletionText.Time.ShadowPercent);
        Check.Equal(0, source.Overlay.SplitCompletionText.Hint.ShadowPercent);
        Check.Equal(0, source.Overlay.SplitCompletionText.Delta.ShadowPercent);
        int percent = 21;
        foreach (var controls in page.CompletionTextOptions.Values)
        {
            controls.Font.SetSelectedFontFamily("Arial");
            controls.Bold.IsChecked = false;
            controls.Italic.IsChecked = true;
            controls.Opacity.Text = percent++.ToString();
            controls.Shadow.Text = "35";
            controls.Outline.Text = "12";
        }
        form.PageHost.Select(SettingsPageId.Colors);
        var colors = form.PageHost.GetOrCreatePage<WpfColorSettingsPage>(SettingsPageId.Colors);
        foreach (TextColorDescriptor descriptor in SettingsDescriptors.AnimationColors)
        {
            colors.ColorTextBoxes[descriptor.TextKey].Text = "#123456";
            colors.ColorTextBoxes[descriptor.OutlineKey].Text = "#345678";
            colors.ColorTextBoxes[descriptor.ShadowKey].Text = "#56789A";
        }
        AppSettings applied = form.PageHost.CreateAppliedSnapshot();
        Check.Equal(SplitCompletionAnimationHorizontalPositions.MainTimer, source.Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.Equal(SplitCompletionAnimationHorizontalPositions.SplitTimer, applied.Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.False(SettingsChangePolicy.RequiresRunReset(source, applied));
        Check.Equal(WorldPoolSignature.From(source), WorldPoolSignature.From(applied));
        Check.Equal(100, source.Overlay.SplitCompletionText.Time.OpacityPercent);
        Check.Equal(21, applied.Overlay.SplitCompletionText.Time.OpacityPercent);
        Check.Equal(22, applied.Overlay.SplitCompletionText.Hint.OpacityPercent);
        Check.Equal(23, applied.Overlay.SplitCompletionText.Delta.OpacityPercent);
        Check.False(applied.Overlay.SplitCompletionText.Delta.Bold);
        Check.True(applied.Overlay.SplitCompletionText.Delta.Italic);
        Check.Equal(35, applied.Overlay.SplitCompletionText.Delta.ShadowPercent);
        Check.Equal(12, applied.Overlay.SplitCompletionText.Delta.OutlineThicknessPercent);
        Check.False(applied.Overlay.SplitCompletionText.Time.Bold);
        Check.True(applied.Overlay.SplitCompletionText.Hint.Italic);
        Check.Equal(35, applied.Overlay.SplitCompletionText.Time.ShadowPercent);
        Check.Equal(12, applied.Overlay.SplitCompletionText.Hint.OutlineThicknessPercent);
        using var directory = new TestDirectory();
        var repository = new AppSettingsRepository(new AppContextRuntimeDataPaths(directory.Path));
        Check.True(repository.Save(applied).Succeeded);
        var loaded = repository.Load();
        Check.Equal(SplitCompletionAnimationHorizontalPositions.SplitTimer, loaded.Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.Equal(SplitCompletionAnimationHorizontalPositions.SplitTimer, AppSettingsCloner.Clone(loaded).Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.Equal(applied.Overlay.SplitCompletionText.Time, loaded.Overlay.SplitCompletionText.Time);
        Check.Equal(applied.Overlay.SplitCompletionText.Delta, loaded.Overlay.SplitCompletionText.Delta);
        foreach (TextColorDescriptor descriptor in SettingsDescriptors.AnimationColors)
        {
            Check.Equal("#345678", descriptor.GetOutline(loaded.Overlay.Colors));
            Check.Equal("#56789A", descriptor.GetShadow(loaded.Overlay.Colors));
        }
        using var reopened = new SettingsWindow(loaded, applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        reopened.PageHost.Select(SettingsPageId.Effects);
        Check.Equal(1, reopened.PageHost.GetOrCreatePage<WpfAnimationSettingsPage>(SettingsPageId.Effects).CompletionAnimationHorizontalPositionBox.SelectedIndex);
        AppSettings legacy = SettingsSerializer.ReadSettingsWithEmbeddedDefaults(
            "{\"Settings\":{\"Overlay\":{\"ShowSplitCompletionAnimation\":true}}}", true, "legacy completion position", out _)!;
        Check.Equal(SplitCompletionAnimationHorizontalPositions.MainTimer, legacy.Overlay.SplitCompletionAnimationHorizontalPosition);
        legacy.Overlay.SplitCompletionAnimationHorizontalPosition = "invalid";
        SettingsNormalizer.Normalize(legacy);
        Check.Equal(SplitCompletionAnimationHorizontalPositions.MainTimer, legacy.Overlay.SplitCompletionAnimationHorizontalPosition);
        Check.Equal("22", reopened.PageHost.GetOrCreatePage<WpfAnimationSettingsPage>(SettingsPageId.Effects).CompletionTextOptions["Hint"].Opacity.Text);

        var definition = new SplitDefinition("split:text-test", "Text", SplitCondition.All([]), [], [], []);
        var animation = new SplitCompletionAnimation(definition, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(24),
            default, default, false, SplitCompletionOutlineStyles.None, false, SplitCompletionOutlineStyles.None,
            SegmentBestDeltaHighlightStyles.None, DateTime.UtcNow);
        var text = loaded.Overlay.SplitCompletionText;
        SplitCompletionTextStyle[] styles = [text.Time, text.Hint];
        using var bitmap = new Bitmap(600, 400);
        using var graphics = Graphics.FromImage(bitmap);
        using var resources = new OverlayRenderResources();
        var context = new OverlayRenderContext(loaded, UiPalette.From(loaded.Overlay.Colors), default,
            [SplitStatusSnapshot.FromDefinition(definition)], 0, SplitTimerPhase.Running, TimeSpan.Zero,
            new SplitLayout(new Rectangle(0, 60, 600, 40), new Rectangle(0, 0, 600, 60), 0), 7, false, animation,
            new Dictionary<int, SegmentBestDeltaHighlight>(), animation.StartedAtUtc.AddSeconds(1));
        using (var mainFont = new Font("Arial", 36, FontStyle.Bold))
        using (var deltaFont = new Font("Segoe UI", 18, FontStyle.Italic))
        using (var format = new StringFormat(StringFormat.GenericTypographic))
        {
            foreach (string delta in new[] { "+0:01.23", "-0:01.23" })
            {
                float alignedY = TextEffectGeometry.AlignTextPathCenter(graphics, "0:12.34", mainFont, 10, 20,
                    delta, deltaFont, 200, 20, format);
                using var mainPath = TextEffectGeometry.CreateTextPath(graphics, "0:12.34", mainFont, 10, 20, format);
                using var deltaPath = TextEffectGeometry.CreateTextPath(graphics, delta, deltaFont, 200, alignedY, format);
                RectangleF mainBounds = mainPath.GetBounds(), deltaBounds = deltaPath.GetBounds();
                Check.True(Math.Abs(mainBounds.Top + mainBounds.Height / 2f - deltaBounds.Top - deltaBounds.Height / 2f) < 0.01f);
            }
        }
        var key = new SplitCompletionAnimationTextCacheKey(animation, new Rectangle(0, 0, 600, 400), 300, 1,
            text, "English", true, 96, 96);
        text.Time.Italic = !text.Time.Italic;
        var changedKey = new SplitCompletionAnimationTextCacheKey(animation, new Rectangle(0, 0, 600, 400), 300, 1,
            text, "English", true, 96, 96);
        Check.False(key == changedKey);
        foreach (var style in styles) style.OpacityPercent = 0;
        graphics.Clear(Color.Transparent);
        SplitCompletionAnimationRenderer.Render(graphics, context, resources, animation, TimeSpan.FromSeconds(1), 1);
        Check.Equal(0, CountPaintedPixels(bitmap));
        foreach (var style in styles)
        {
            style.OpacityPercent = 100;
            graphics.Clear(Color.Transparent);
            SplitCompletionAnimationRenderer.Render(graphics, context, resources, animation, TimeSpan.FromSeconds(1), 1);
            Check.True(CountPaintedPixels(bitmap) > 0);
            style.OpacityPercent = 0;
        }

        // Delta is independently visible and cannot receive the time's colored outline.
        var deltaAnimation = animation with
        {
            ReferenceSplitComparison = new SplitComparison(TimeSpan.FromSeconds(-1), ShowDelta: true),
            PersonalBestSegmentComparison = new SplitComparison(TimeSpan.FromSeconds(-1), ShowDelta: true),
            ShowSplitComparison = true, ShowSegmentComparison = true
        };
        text.Delta.OpacityPercent = 0;
        graphics.Clear(Color.Transparent);
        SplitCompletionAnimationRenderer.Render(graphics, context, resources, deltaAnimation, TimeSpan.FromSeconds(1), 1);
        Check.Equal(0, CountPaintedPixels(bitmap));
        text.Delta.OpacityPercent = 100;
        graphics.Clear(Color.Transparent);
        SplitCompletionAnimationRenderer.Render(graphics, context, resources, deltaAnimation, TimeSpan.FromSeconds(1), 1);
        Check.True(CountPaintedPixels(bitmap) > 0);
        using var ordinaryDelta = (Bitmap)bitmap.Clone();
        graphics.Clear(Color.Transparent);
        SplitCompletionAnimationRenderer.Render(graphics, context, resources,
            deltaAnimation with { SplitTimeOutlineStyle = SplitCompletionOutlineStyles.Rainbow, SegmentTimeOutlineStyle = SplitCompletionOutlineStyles.Rainbow },
            TimeSpan.FromSeconds(1), 1);
        int changedPixels = 0;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            if (bitmap.GetPixel(x, y) != ordinaryDelta.GetPixel(x, y)) changedPixels++;
        Check.Equal(0, changedPixels);

        // Preview consumes unsaved time settings, including zero opacity and zero outline.
        page.CompletionTextOptions["Time"].Opacity.Text = "0";
        page.PaintOutlineStylePreview(graphics, new Rectangle(0, 0, 600, 400));
        Check.Equal(0, CountPreviewInk(bitmap));
        page.CompletionTextOptions["Time"].Opacity.Text = "100";
        page.CompletionTextOptions["Time"].Outline.Text = "0";
        page.PaintOutlineStylePreview(graphics, new Rectangle(0, 0, 600, 400));
        Check.True(CountPreviewInk(bitmap) > 0);

        // Switching from Interface publishes primary Delta settings to the effect preview.
        form.PageHost.Select(SettingsPageId.Ui);
        var ui = form.PageHost.GetOrCreatePage<WpfUiSettingsPage>(SettingsPageId.Ui);
        ui.DeltaOpacityBox.Text = "0";
        ui.GetFontFamilySelectorForTests(UiColumnDescriptors.Delta.Key).SetSelectedFontFamily("Arial");
        ui.GetItalicBoxForTests(UiColumnDescriptors.Delta.Key)!.IsChecked = true;
        form.PageHost.Select(SettingsPageId.Effects);
        page.PaintSegmentBestDeltaHighlightPreview(graphics, new Rectangle(0, 0, 600, 400));
        Check.Equal(0, CountPreviewInk(bitmap));
        form.PageHost.Select(SettingsPageId.Ui);
        ui.DeltaOpacityBox.Text = "100";
        ui.DeltaOutlineThicknessBox.Text = "25";
        ui.DeltaShadowBox.Text = "35";
        form.PageHost.Select(SettingsPageId.Effects);
        page.PaintSegmentBestDeltaHighlightPreview(graphics, new Rectangle(0, 0, 600, 400));
        Check.True(CountPreviewInk(bitmap) > 0);
        Check.Equal(100, form.PageHost.CreateAppliedSnapshot().Overlay.TextEffects.DeltaOpacityPercent);
    }, cancellationToken);

    private static int CountPreviewInk(Bitmap bitmap)
    {
        int count = 0;
        int backgroundArgb = WpfAnimationSettingsPage.PreviewBackgroundColor.ToArgb();
        for (int y = 2; y < bitmap.Height - 2; y++)
        for (int x = 2; x < bitmap.Width - 2; x++)
            if (bitmap.GetPixel(x, y).ToArgb() != backgroundArgb) count++;
        return count;
    }

    private static int CountPaintedPixels(Bitmap bitmap)
    {
        int count = 0;
        for (int y = 0; y < bitmap.Height; y++)
        for (int x = 0; x < bitmap.Width; x++)
            if (bitmap.GetPixel(x, y).A > 0) count++;
        return count;
    }

    private static void TimerRecordEndpointJourney()
    {
        foreach (bool moonLordFirst in new[] { false, true })
        {
            AppSettings settings = ApplicationFlowTests.CreateFinalMainRouteSettings(moonLordFirst);
            settings.Overlay.EnableTimerGradientColor = false;
            settings.Comparison.UsePersonalBestAsReferenceTime = false;
            ReferenceSplitSet reference = ReferenceSplitSetService.GetActiveReferenceSet(settings);
            foreach (SplitConditionDataRow row in SplitConditionDataRows.Build(settings))
                reference.Splits[row.Key] = TimeText.FormatRecord(TimeSpan.FromSeconds(row.SplitId == "pb-first" ? 10 : 30));
            UiPalette palette = UiPalette.From(settings.Overlay.Colors);
            (int First, int Finish, bool Record)[] cases = [(8, 35, false), (12, 25, true), (8, 30, false)];
            foreach (var sample in cases)
            {
                SplitStatusSnapshot[] statuses = ApplicationFlowTests.CreateFinalMainStatuses(settings, sample.First, sample.Finish);
                foreach (bool milliseconds in new[] { false, true })
                {
                    TextRenderStyle style = OverlayTextStyles.GetTimerTextStyle(settings, statuses, statuses.Length,
                        SplitTimerPhase.Paused, TimeSpan.FromSeconds(sample.Finish), palette, milliseconds);
                    Check.Equal((sample.Record ? palette.TimerRecordText : palette.TimerNoRecordText).ToArgb(), style.Fill.ToArgb());
                    Check.Equal((sample.Record ? palette.TimerRecordTextOutline : palette.TimerNoRecordTextOutline).ToArgb(), style.Outline.ToArgb());
                    Check.Equal((sample.Record ? palette.TimerRecordTextShadow : palette.TimerNoRecordTextShadow).ToArgb(), style.Shadow.ToArgb());
                }
            }

            SplitStatusSnapshot[] ongoing = ApplicationFlowTests.CreateFinalMainStatuses(settings, 8, finishSeconds: null);
            int attachedIndex = Array.FindIndex(ongoing, status => status.Definition.IsAttached);
            ongoing[attachedIndex] = ongoing[attachedIndex] with { Time = TimeSpan.FromSeconds(5) };
            int finishIndex = Array.FindIndex(ongoing, status => status.Definition.Id == "pb-finish");
            TextRenderStyle running = OverlayTextStyles.GetTimerTextStyle(settings, ongoing, finishIndex,
                SplitTimerPhase.Running, TimeSpan.FromSeconds(12), palette, milliseconds: false);
            Check.Equal(palette.TimerAheadText.ToArgb(), running.Fill.ToArgb());
            Check.Equal(palette.TimerPausedText.ToArgb(), OverlayTextStyles.GetTimerTextStyle(settings, ongoing, finishIndex,
                SplitTimerPhase.Paused, TimeSpan.FromSeconds(12), palette, false).Fill.ToArgb());
            Check.Equal(palette.TimerText.ToArgb(), OverlayTextStyles.GetTimerTextStyle(settings, ongoing, finishIndex,
                SplitTimerPhase.NotStarted, TimeSpan.Zero, palette, false).Fill.ToArgb());

            settings.Comparison.UsePersonalBestAsReferenceTime = true;
            foreach (SplitConditionDataRow row in SplitConditionDataRows.ForSplit(settings, "pb-finish"))
                settings.Comparison.PersonalBestTimes[row.Key] = TimeText.FormatRecord(TimeSpan.FromSeconds(40));
            SplitStatusSnapshot[] completed = ApplicationFlowTests.CreateFinalMainStatuses(settings, 8, 35);
            Check.Equal(palette.TimerRecordText.ToArgb(), OverlayTextStyles.GetTimerTextStyle(settings, completed, completed.Length,
                SplitTimerPhase.Paused, TimeSpan.FromSeconds(35), palette, false).Fill.ToArgb());
        }
    }

    private static void RenderingResourceJourney()
    {
        AppSettings colorSettings = AppSettingsDefaults.Create();
        colorSettings.Overlay.Colors.DeltaEqualText = "#123456";
        colorSettings.Overlay.Colors.DeltaEqualTextOutline = "#234567";
        colorSettings.Overlay.Colors.DeltaEqualTextShadow = "#345678";
        colorSettings.Overlay.Colors.TimerText = "#654321";
        colorSettings.Overlay.Colors.TimerEqualText = "#ABCDEF";
        colorSettings.Overlay.Colors.TimerEqualTextOutline = "#BCDEF0";
        colorSettings.Overlay.Colors.TimerEqualTextShadow = "#CDEF01";
        UiPalette palette = UiPalette.From(colorSettings.Overlay.Colors);

        TextRenderStyle equalDeltaStyle = OverlayTextStyles.GetDeltaTextStyle(
            colorSettings,
            new SplitComparison(TimeSpan.Zero, ShowDelta: true),
            palette);
        Check.Equal(Color.FromArgb(0x12, 0x34, 0x56).ToArgb(), equalDeltaStyle.Fill.ToArgb());
        Check.Equal(Color.FromArgb(0x23, 0x45, 0x67).ToArgb(), equalDeltaStyle.Outline.ToArgb());
        Check.Equal(Color.FromArgb(0x34, 0x56, 0x78).ToArgb(), equalDeltaStyle.Shadow.ToArgb());
        Check.Equal(
            palette.DeltaEqualText.ToArgb(),
            OverlayColorMath.GetDeltaComparisonColor(
                colorSettings,
                new SplitComparison(TimeSpan.Zero, ShowDelta: true),
                palette,
                enableGradient: true).ToArgb());
        Check.Equal(
            palette.TimerEqualText.ToArgb(),
            OverlayColorMath.GetGradientDeltaColor(
                colorSettings,
                TimeSpan.Zero,
                palette.TimerAheadText,
                palette.TimerEqualText,
                palette.TimerBehindText).ToArgb());
        Check.True(palette.TimerText.ToArgb() != palette.TimerEqualText.ToArgb());

        SplitDefinition timerDefinition = SplitCatalog.Build(colorSettings)[0];
        ReferenceSplitSet timerReferenceSet = ReferenceSplitSetService.GetActiveReferenceSet(colorSettings);
        foreach (string key in timerReferenceSet.Splits.Keys.ToArray())
        {
            timerReferenceSet.Splits[key] = "00:10";
        }
        TextRenderStyle equalTimerStyle = OverlayTextStyles.GetTimerTextStyle(
            colorSettings,
            [SplitStatusSnapshot.FromDefinition(timerDefinition)],
            currentSplitIndex: 0,
            SplitTimerPhase.Running,
            TimeSpan.FromSeconds(10),
            palette,
            milliseconds: false);
        Check.Equal(palette.TimerEqualText.ToArgb(), equalTimerStyle.Fill.ToArgb());
        Check.Equal(palette.TimerEqualTextOutline.ToArgb(), equalTimerStyle.Outline.ToArgb());
        Check.Equal(palette.TimerEqualTextShadow.ToArgb(), equalTimerStyle.Shadow.ToArgb());

        Color baseColor = Color.FromArgb(40, 80, 120);
        Check.Equal(
            baseColor.ToArgb(),
            SegmentBestDeltaHighlightColorMath.Apply(
                baseColor,
                SegmentBestDeltaHighlightStyles.None,
                seconds: 12.5).ToArgb());
        Check.True(
            SegmentBestDeltaHighlightColorMath.Apply(
                baseColor,
                SegmentBestDeltaHighlightStyles.Rainbow,
                seconds: 1.25).ToArgb() != baseColor.ToArgb());
        Check.True(
            SplitCompletionOutlineColorPalette.GetColors(
                    SplitCompletionOutlineStyles.Aurora,
                    seconds: 2.5)
                .All(color => color.A > 0));

        byte[] iconData;
        using (var source = new Bitmap(3, 2))
        using (var stream = new MemoryStream())
        {
            source.SetPixel(1, 1, Color.CornflowerBlue);
            source.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            iconData = stream.ToArray();
        }

        var definition = new SplitDefinition(
            "split:memory-icon",
            "Memory icon",
            SplitCondition.All([]),
            ["not-on-disk.png"],
            ["memory-icon"],
            ["memory-icon"]);
        var assets = new BossIconAssetRegistry();
        assets.RegisterOverride(definition, 0, "memory:test-icon", iconData);
        using var cache = new BossIconCache(assets);
        IconPair icon = cache.Load(definition, 0, AppSettingsDefaults.Create());
        Check.Equal(3, icon.Lit.Width);
        Check.Equal(2, icon.Lit.Height);
    }

    private static void ExpandedConditionEarlyDeltaJourney()
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.Overlay.ShowEarlyDeltaTime = true;
        settings.Overlay.EarlyDeltaTimeSeconds = 10;
        var nextCondition = new SplitExpandedConditionRow(
            ConditionIndex: 1,
            SplitCondition.Fact("boss:next"),
            ReferenceTime: TimeSpan.FromSeconds(60),
            CompletionTime: null);

        SplitComparison hidden = OverlayFrameBuilder.GetExpandedComparison(
            settings,
            SplitTimerPhase.Running,
            TimeSpan.FromSeconds(49),
            nextCondition,
            isCurrent: true);
        Check.False(hidden.ShowDelta);

        SplitComparison visible = OverlayFrameBuilder.GetExpandedComparison(
            settings,
            SplitTimerPhase.Running,
            TimeSpan.FromSeconds(50),
            nextCondition,
            isCurrent: true);
        Check.True(visible.ShowDelta);
        Check.Equal(TimeSpan.FromSeconds(-10), visible.Delta);

        SplitComparison completed = OverlayFrameBuilder.GetExpandedComparison(
            settings,
            SplitTimerPhase.Running,
            TimeSpan.FromSeconds(70),
            nextCondition with { CompletionTime = TimeSpan.FromSeconds(58) },
            isCurrent: true);
        Check.True(completed.ShowDelta);
        Check.Equal(TimeSpan.FromSeconds(-2), completed.Delta);
    }

    private sealed class RecordingHotkeyManager :
        IHotkeyRegistrationManager
    {
        public int LastRegisterThreadId { get; private set; }

        public int LastDisposeThreadId { get; private set; }

        public IReadOnlyList<HotkeyRegistrationWarning>
            RegisterConfiguredHotkeys(
                IntPtr windowHandle,
                AppSettings settings)
        {
            LastRegisterThreadId = Environment.CurrentManagedThreadId;
            return [];
        }

        public bool TryGetAction(
            System.Windows.Forms.Message message,
            out HotkeyAction action)
        {
            action = default;
            return false;
        }

        public void Dispose()
        {
            LastDisposeThreadId = Environment.CurrentManagedThreadId;
        }
    }

    private sealed class FakeUpdateService(Version version) : IApplicationUpdateService
    {
        public Version CurrentVersion { get; } = version;
        public bool Disposed { get; private set; }
        public Task<ApplicationUpdateCheckResult> CheckAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ApplicationUpdateCheckResult(ApplicationUpdateCheckKind.UpToDate, CurrentVersion, null));
        public Task<PreparedApplicationUpdate> PrepareAsync(ApplicationUpdateRelease release, IProgress<ApplicationUpdateProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() => Disposed = true;
    }
}
