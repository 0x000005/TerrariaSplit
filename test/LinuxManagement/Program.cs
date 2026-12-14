using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Domain.Formatting;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Localization;
using TerrariaSplit.Models;
using TerrariaSplit.Storage;

internal static partial class Program
{
    private static int assertions;
    private static string workspace = string.Empty;
    private static bool render;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--instance-probe", var name]) return ClientLifetimeJourney.Probe(name);
        workspace = FindWorkspace();
        render = args.Contains("--render", StringComparer.OrdinalIgnoreCase);
        AppBuilder.Configure<SmokeApp>().UsePlatformDetect().SetupWithoutStarting();
        if (args.Contains("--route-x11"))
        {
            TestPointerReordering();
            return 0;
        }
        if (args.Contains("--practice-x11"))
        {
            PracticeInputChecks.Run();
            return 0;
        }
        if (args.Contains("--exit-x11"))
        {
            ExitChecks.Run(Path.Combine(workspace, "test", "Temp", "LinuxManagement", Guid.NewGuid().ToString("N")));
            return 0;
        }
        if (args.Contains("--route-only", StringComparer.OrdinalIgnoreCase))
        {
            foreach (string language in new[] { LanguageNames.English, LanguageNames.Chinese }) TestRouteEditor(language);
            Console.WriteLine($"PASS: {assertions} route editor assertions; English and Chinese.");
            return 0;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        ClientLifetimeJourney.Run(timeout.Token).GetAwaiter().GetResult();
        foreach (string language in new[] { LanguageNames.English, LanguageNames.Chinese })
        {
            string root = Path.Combine(workspace, "test", "Temp", "LinuxManagement", Guid.NewGuid().ToString("N"));
            var paths = new AppContextRuntimeDataPaths(root);
            AppLog.Initialize(new AppLogOptions { FilePath = paths.LogPath });
            var repository = new AppSettingsRepository(paths);
            AppSettings settings = CreateSettings(repository, language);
            TestRouteEditor(language);
            TestRouteReorderAndLanguage(settings);
            TestSettings(repository, settings, language);
            TestStatistics(paths, repository.Load(), language);
        }
        Console.WriteLine($"PASS: {assertions} management assertions; English and Chinese; real settings/route/history persistence.");
        return 0;
    }

    private static AppSettings CreateSettings(AppSettingsRepository repository, string language)
    {
        AppSettings settings = repository.Load();
        settings.General.Language = language;
        List<SplitRouteEntry> entries = settings.Route.SplitRoute.Take(2).ToList();
        foreach (SplitRouteEntry entry in entries)
        {
            entry.Condition = entry.Condition.GetFactConditions().First().Clone();
            entry.Enabled = true;
            entry.IsAttached = false;
        }
        settings.Route.SplitRoute = entries;
        RouteComparisonService.Capture(settings);
        SeedTimes(settings, 60);
        RouteComparisonService.Capture(settings);
        string routeA = settings.Route.ActiveRouteName;
        Assert(RoutePresetService.Add(settings.Route, "Route B"), "add independent route fixture");
        RouteComparisonService.Select(settings);
        settings.Route.SplitRoute = AppSettingsCloner.CloneRouteEntries(entries);
        foreach (SplitRouteEntry entry in settings.Route.SplitRoute) entry.Id = "B-" + entry.Id;
        SettingsNormalizer.Normalize(settings);
        SeedTimes(settings, 90);
        RouteComparisonService.Capture(settings);
        Assert(RoutePresetService.Select(settings.Route, routeA), "restore first route fixture");
        RouteComparisonService.Select(settings);
        Assert(repository.Save(settings).Succeeded, "persist route fixtures");
        return repository.Load();
    }

    private static void SeedTimes(AppSettings settings, int seconds)
    {
        SettingsNormalizer.Normalize(settings);
        ReferenceSplitSet reference = ReferenceSplitSetService.GetActiveReferenceSet(settings);
        int index = 0;
        foreach (string key in SplitConditionDataRows.BuildKeys(settings))
        {
            index++;
            reference.Splits[key] = TimeText.FormatRecord(TimeSpan.FromSeconds(seconds * index));
            settings.Comparison.PersonalBestTimes[key] = TimeText.FormatRecord(TimeSpan.FromSeconds((seconds - 10) * index));
        }
        foreach (RouteGroup group in SplitRouteGroups.Build(settings))
            settings.Comparison.PersonalBestSegmentTimes[group.Key] = TimeText.FormatRecord(TimeSpan.FromSeconds(seconds - 10));
        settings.Comparison.ReferenceSplitSets.Add(new ReferenceSplitSet
        {
            Name = "Alternate",
            Splits = reference.Splits.ToDictionary(pair => pair.Key, _ => "4:00.00", StringComparer.OrdinalIgnoreCase)
        });
        PersonalBestSetService.SyncActivePersonalBestTimeSetFromDictionary(settings);
        PersonalBestSetService.SyncActivePersonalBestSegmentSetFromDictionary(settings);
    }

    private static void TestRouteReorderAndLanguage(AppSettings source)
    {
        AppSettings? saved = null;
        var window = new SettingsWindow(source, snapshot => { saved = snapshot; return OperationResult.Success(); });
        ListBox navigation = Find<ListBox>(window, "SettingsNavigation");
        navigation.SelectedIndex = 2;
        Find<TextBox>(window, "ComparisonTime0").Text = "2:30.00";
        navigation.SelectedIndex = 1;
        Assert(navigation.SelectedIndex == 1, "temporary inversion allows switching pages");
        Click(window, "ApplySettings");
        Assert(saved is null, "invalid times block Apply from another page");
        navigation.SelectedIndex = 2;
        Assert(Find<TextBox>(window, "ComparisonTime0").Text == "2:30.00", "retain invalid draft");
        Find<TextBox>(window, "ComparisonTime0").Text = "0:57.00";
        navigation.SelectedIndex = 1;
        Find<TextBox>(window, "SplitName").Text = "Edited first";
        Controls(window).OfType<RouteSettingsEditor>().Single().MoveEntryTo(0, 2);
        Click(window, "ApplySettings");
        Assert(saved is not null && saved.Route.SplitRoute[1].DisplayName == "Edited first", "reordering accepts existing reference data");
        var keys = SplitConditionDataRows.BuildKeys(saved!);
        var times = ReferenceSplitSetService.GetActiveReferenceSet(saved!).Splits;
        Assert(times[keys[0]] == "2:00.00" && string.IsNullOrEmpty(times.GetValueOrDefault(keys[1])),
            "only the inverted cumulative value is removed");

        Find<TextBox>(window, "SplitName").Text = "Unapplied edit";
        Find<TextBox>(window, "NewRouteName").Text = "Pending route";
        navigation.SelectedIndex = 0;
        string? originalTitle = window.Title;
        string? originalLabel = navigation.SelectedItem?.ToString();
        bool chinese = LanguageNames.IsChinese(source.General.Language);
        Find<ComboBox>(window, "SettingsLanguage").SelectedIndex = chinese ? 0 : 1;
        Assert(window.Title == originalTitle && navigation.SelectedItem?.ToString() == originalLabel,
            "language selection waits for Apply");
        navigation.SelectedIndex = 1;
        Assert(Find<TextBox>(window, "SplitName").Text == "Unapplied edit" &&
            Find<TextBox>(window, "NewRouteName").Text == "Pending route", "language switch preserves selected route draft");
        Click(window, "ApplySettings");
        Assert(LanguageNames.IsChinese(saved!.General.Language) != chinese && saved.Route.SplitRoute[1].DisplayName == "Unapplied edit",
            "language and pending route edits apply together");
        window.Close();
    }

    private static void TestSettings(AppSettingsRepository repository, AppSettings source, string language)
    {
        int calls = 0;
        AppSettings? authorized = null;
        AppSettings? applied = null;
        var window = new SettingsWindow(source, snapshot =>
        {
            calls++;
            applied = snapshot;
            return repository.Save(snapshot);
        }, snapshot => { authorized = snapshot; return Task.CompletedTask; },
            () => throw new InvalidOperationException("Settings navigation must never launch an update."));
        ListBox navigation = Find<ListBox>(window, "SettingsNavigation");
        navigation.SelectedIndex = 0;
        CheckHotkeyDisplay(window, "general-" + language, 5);
        TextBox hotkey = Controls(window).OfType<TextBox>().First(box => box.IsReadOnly);
        var oldHotkey = source.Hotkeys.PauseResumeKey;
        hotkey.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.K, KeyModifiers = KeyModifiers.Control });
        Click(window, "AuthorizeHotkeys");
        Assert(authorized?.Hotkeys.PauseResumeKey == "K, Control" && source.Hotkeys.PauseResumeKey == oldHotkey,
            "shortcut authorization uses the unapplied draft and leaves the active binding unchanged");
        hotkey.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Tab });
        Assert(authorized!.Hotkeys.PauseResumeKey == "K, Control", "pending authorization keeps its own snapshot");
        Assert(navigation.ItemCount == 10, "ten settings pages");
        for (int page = 0; page < 10; page++)
        {
            navigation.SelectedIndex = page;
            Layout(window, window.Width, window.Height);
            if (render && page is 1 or 2 or 3 or 4 or 6 or 7 or 9) Render(window, $"page-{page}-{language}");
            bool chinese = LanguageNames.IsChinese(language);
            if (page == 0)
                Assert(Controls(window).OfType<TextBlock>().Any(text => text.Text?.EndsWith(chinese
                    ? "设置窗口打开时快捷键不生效。" : "Hotkeys are inactive while the settings window is open.", StringComparison.Ordinal) == true),
                    "General explains when timer shortcuts are inactive");
            if (page == 8)
            {
                CheckHotkeyDisplay(window, "advanced-" + language, 1);
                var advanced = Find<ContentControl>(window, "Page");
                Assert(Controls(advanced).OfType<Button>().Last().Content?.ToString() ==
                    (chinese ? "打开数据文件夹" : "Open data folder"), "Advanced ends with the data folder action");
            }
            Assert(navigation.SelectedIndex == page, "page layout " + page);
        }
        Assert(calls == 0, "browsing settings never applies changes");
        var about = Controls(window).OfType<ContentControl>().Single(c => c.Name == "Page");
        Assert(Controls(about).OfType<Button>().Count() == 1, "About has only Check for updates");
        navigation.SelectedIndex = 5;
        string[] filterIds = ["Pyramid", "PyramidDepth", "PyramidCoins", "JungleDepth", "HookGems",
            "Crimson", "SpawnTrees", "DungeonType", "LifeCrystals", "SpelunkerPotions", "FeatherfallPotions",
            "ResourceItem2", "ResourceItem1", "ResourceItem8", "Starfury", "FinchStaff"];
        Assert(Find<StackPanel>(window, "SeedFilterRows").Children.Select(row => row.Name)
            .SequenceEqual(filterIds.Select(id => "FilterRow" + id)), "sixteen filter rows match Windows order");
        Assert(Find<StackPanel>(window, "PracticeSlots").Children.OfType<Grid>().Count() == 11, "ten practice rows plus header");
        Assert(!Controls(window).Any(control => control.Name == "LegacyMenuDelays"), "Linux omits legacy 1.4.4 menu delays");

        Find<TextBox>(window, "FixedSeed").Text = "123";
        Dispatcher.UIThread.RunJobs();
        Assert(!Find<StackPanel>(window, "SeedFilterRows").IsEnabled, "fixed seed disables random filtering");
        Render(window, "automation-disabled-" + language, "SeedFilterRows");
        Layout(window, window.Width, window.Height);
        var disabledPyramid = Find<ToggleButton>(window, "FilterPyramid");
        var disabledSegment = Find<ListBox>(window, "FilterLevelPyramidDepth").GetVisualDescendants()
            .OfType<Border>().Single(b => b.Name == "Segment" && b.FindAncestorOfType<ListBoxItem>()?.IsSelected == true);
        var disabledButton = disabledPyramid.GetVisualDescendants().OfType<ContentPresenter>().First();
        Assert(disabledButton.Background?.ToString() == "#ff404040" &&
            disabledButton.Background?.ToString() == disabledSegment.Background?.ToString(), "disabled filter matches the selected pill color");
        Assert(disabledButton.Foreground?.ToString() == "#ff777777", "disabled filter label is neutral");
        foreach (var id in filterIds)
        {
            var button = Find<ToggleButton>(window, "Filter" + id);
            var text = new TextBlock
            {
                Text = button.Content?.ToString(),
                FontFamily = button.FontFamily,
                FontSize = button.FontSize,
                FontWeight = button.FontWeight
            };
            text.Measure(Size.Infinity);
            Assert(text.DesiredSize.Width <= button.Bounds.Width - button.Padding.Left - button.Padding.Right,
                "filter label fits: " + id);
        }
        Find<TextBox>(window, "FixedSeed").Text = string.Empty;
        Dispatcher.UIThread.RunJobs();
        Assert(Find<StackPanel>(window, "SeedFilterRows").IsEnabled, "clearing fixed seed restores filters");
        Find<ToggleButton>(window, "FilterPyramid").IsChecked = false;
        Assert(!Find<Grid>(window, "FilterRowPyramidDepth").IsEnabled, "pyramid depth depends on pyramid");
        Assert(!Find<Grid>(window, "FilterRowPyramidCoins").IsEnabled, "pyramid coins depend on pyramid");
        Find<ToggleButton>(window, "FilterPyramid").IsChecked = true;
        Find<ListBox>(window, "FilterLevelPyramidDepth").SelectedIndex = 3;
        Find<ComboBox>(window, "WorldEvil").SelectedIndex = 1;
        Assert(!Find<Grid>(window, "FilterRowCrimson").IsEnabled, "corruption disables Crimson-only filter");
        Find<ComboBox>(window, "WorldEvil").SelectedIndex = 2;
        Assert(Find<Grid>(window, "FilterRowCrimson").IsEnabled, "Crimson restores dormant preference");
        Find<ToggleButton>(window, "FilterJungleDepth").IsChecked = false;
        Assert(!Find<ListBox>(window, "FilterLevelJungleDepth").IsEffectivelyEnabled, "disabled level cannot be edited");
        Find<ToggleButton>(window, "FilterJungleDepth").IsChecked = true;
        Find<ToggleButton>(window, "FilterHookGems").IsChecked = true;
        Find<ListBox>(window, "FilterLevelHookGems").SelectedIndex = 4;
        Find<ToggleButton>(window, "FilterDungeonType").IsChecked = true;
        ToggleButton[] dungeonOptions = Controls(Find<Grid>(window, "FilterRowDungeonType")).OfType<ToggleButton>()
            .Where(button => button.Tag is int).ToArray();
        foreach (ToggleButton option in dungeonOptions) option.IsChecked = (int)option.Tag! == 2;
        foreach (string id in new[] { "LifeCrystals", "SpelunkerPotions", "FeatherfallPotions", "Starfury", "FinchStaff" })
        {
            Find<ToggleButton>(window, "Filter" + id).IsChecked = true;
            Find<ListBox>(window, "FilterLevel" + id).SelectedIndex = id == "LifeCrystals" ? 5 : 2;
        }
        var crystals = Find<ListBox>(window, "FilterLevelLifeCrystals");
        Find<ToggleButton>(window, "FilterLifeCrystals").IsChecked = false;
        Find<ToggleButton>(window, "FilterLifeCrystals").IsChecked = true;
        Assert(crystals.SelectedIndex == 5, "enabling a filter restores its previous minimum");
        foreach (int bit in new[] { 1, 2, 8 }) Find<ToggleButton>(window, "FilterResourceItem" + bit).IsChecked = true;
        Find<CheckBox>(window, "EnableSeedFiltering").IsChecked = false;
        Assert(Find<CheckBox>(window, "SkipAdvancedSeedMenu").IsEnabled, "inactive filters allow menu skip");
        Find<CheckBox>(window, "EnableSeedFiltering").IsChecked = true;
        Assert(!Find<CheckBox>(window, "SkipAdvancedSeedMenu").IsEnabled, "active filters prevent menu skip");

        Find<ToggleButton>(window, "SpecialSeed8").IsChecked = true;
        for (int seed = 1; seed <= 7; seed++)
            Assert(!Find<ToggleButton>(window, "SpecialSeed" + seed).IsEnabled, "Zenith disables dependency " + seed);
        Assert(Find<ToggleButton>(window, "SpecialSeed9").IsEnabled, "Skyblock can coexist with Zenith");
        Find<CheckBox>(window, "EnableZenithStarCatch").IsChecked = true;
        Assert(Find<ListBox>(window, "ZenithStarCatchStage").ItemCount == 6, "six star-catch stop stages");
        Find<ListBox>(window, "ZenithStarCatchStage").SelectedIndex = 5;
        Find<Slider>(window, "ZenithStarCatchSpeed").Value = 1000;

        TextBox[] slot = Controls(Find<Grid>(window, "PracticeSlot9")).OfType<TextBox>().ToArray();
        slot[0].Text = "第十槽 / slot ten";
        slot[1].Text = "/tmp/Player saves/人物.plr";
        slot[2].Text = "/tmp/World saves/世界.wld";
        Render(window, "automation-" + language);
        Render(window, "automation-filters-" + language, "SeedFilterRows");
        Render(window, "automation-practice-" + language, "PracticeSlots");
        var template = Find<TextBox>(window, "PlayerTemplate");
        template.Text = "hijijij";
        Click(window, "ApplySettings");
        Assert(calls == 0 && template.Text == "hijijij", "invalid template blocks apply and keeps the draft");
        if (window.IsVisible) window.OwnedWindows.Single().Close();
        template.Text = "{\"hairStyle\":4}";
        navigation.SelectedIndex = 6;
        Controls(Find<Control>(window, "SoundPath0")).OfType<TextBox>().Single().Text = "Assets/Audio/pause sound.ogg";
        navigation.SelectedIndex = 1;
        Assert(!Controls(window).Any(c => c.Name is "CustomIconPath" or "RouteDown" or "ConditionDown"), "no redundant path or reorder buttons");
        TextBox condition = Find<TextBox>(window, "SplitCondition");
        Click(window, "ConditionMode");
        string validCondition = condition.Text!;
        condition.Text = "ALL(";
        Click(window, "ApplySettings");
        Assert(calls == 0, "invalid condition blocks apply");
        if (window.IsVisible) window.OwnedWindows.Single().Close();
        condition.Text = validCondition;
        navigation.SelectedIndex = 2;
        TextBox firstTime = Find<TextBox>(window, "ComparisonTime0");
        firstTime.Text = "invalid";
        Click(window, "ApplySettings");
        Assert(calls == 0, "invalid time blocks apply");
        if (window.IsVisible) window.OwnedWindows.Single().Close();
        firstTime.Text = "0:59.00";
        Click(window, "ApplySettings");
        Assert(calls == 1 && applied is not null, "valid settings save");
        Assert(!ReferenceEquals(applied, source), "save uses isolated settings snapshot");
        Assert(applied!.Automation.AutoCreate.PlayerTemplateCode == template.Text, "corrected player template saves");
        Assert(applied!.Automation.AutoCreate.PyramidMaximumDepth == AutoCreatePyramidFilterDepth.OpenAir, "open-air option persists exact key");
        Assert(applied.Automation.AutoCreate.HookGemMask == AutoCreateHookGem.AtOrAbove(16), "gem rank persists inclusive mask");
        Assert(applied.Automation.AutoCreate.DungeonEntranceMask == 2, "dungeon choices persist OR mask");
        Assert(applied.Automation.AutoCreate.ResourceFilterItemMask == AutoCreateResourceFilterItem.AllMask, "all three resource item bits persist");
        Assert(applied.Automation.AutoCreate.ResourceFilterLifeCrystalMinimum == 6 &&
            applied.Automation.AutoCreate.ResourceFilterSpelunkerPotionMinimum == 3 &&
            applied.Automation.AutoCreate.ResourceFilterFeatherfallPotionMinimum == 3, "resource minimum sliders persist");
        Assert(applied.Automation.AutoCreate.StarfuryMaximumDistance == 100 &&
            applied.Automation.AutoCreate.FinchStaffMaximumDistance == 300, "distance sliders persist nearest thresholds");
        Assert(applied.Automation.AutoCreate.ZenithStarCatchStopStage == AutoCreateZenithStarCatchStage.Traps, "sixth star stage persists");
        Assert(applied.Automation.AutoCreate.ZenithStarCatchSpeedSliderValue == 1000, "star catch speed persists");
        Assert(applied.PracticeWorlds.Slots[9].WorldFilePath == slot[2].Text, "tenth slot preserves Unicode and spaces");
        Assert(applied.Overlay.Sounds.Pause == "Assets/Audio/pause sound.ogg", "sound path persists");
        Assert(!Controls(window).Any(c => c.Name is "NewPersonalBestSetName" or "NewSegmentBestSetName"), "only references have an Add field");
        Assert(source.Overlay.Sounds.Pause != applied.Overlay.Sounds.Pause, "editing leaves source snapshot untouched");

        Find<TextBox>(window, "ComparisonTime0").Text = "0:58.00";
        Click(window, "ApplySettings");
        string firstKey = SplitConditionDataRows.BuildKeys(applied)[0];
        Assert(ReferenceSplitSetService.GetActiveReferenceSet(applied).Splits[firstKey] == "0:58.00", "second apply retains current data binding");
        Assert(Find<TextBox>(window, "SegmentBestTime0").IsVisible, "segment best editor shares the reference and PB page");
        var usePb = Find<CheckBox>(window, "UsePersonalBestReference");
        usePb.IsChecked = true;
        Find<TextBox>(window, "PersonalBestTime0").Text = "0:49.00";
        Dispatcher.UIThread.RunJobs();
        Assert(Find<TextBox>(window, "ComparisonTime0").Text == "0:49.00", "PB edits update read-only reference");
        usePb.IsChecked = false;
        Assert(Find<TextBox>(window, "ComparisonTime0").Text == "0:58.00", "restore reference");
        string routeA = source.Route.ActiveRouteName;
        navigation.SelectedIndex = 1;
        Find<ComboBox>(window, "Routes").SelectedItem = "Route B";
        navigation.SelectedIndex = 2;
        Assert(Find<TextBox>(window, "PersonalBestTime0").Text == "1:20.00", "switching routes loads its own PB");
        Find<TextBox>(window, "PersonalBestTime0").Text = "0:45.00";
        navigation.SelectedIndex = 1;
        Find<ComboBox>(window, "Routes").SelectedItem = routeA;
        navigation.SelectedIndex = 2;
        Assert(Find<TextBox>(window, "PersonalBestTime0").Text == "0:49.00", "route round trip retains edited PB");
        Click(window, "ApplySettings");
        Assert(!window.OwnedWindows.Any(), "successful Apply is silent");
        AppSettings reloaded = repository.Load();
        Assert(reloaded.Comparison.PersonalBestTimes[firstKey] == "0:49.00", "active route PB is on disk");
        RoutePreset routeB = reloaded.Route.Presets.Single(route => route.Name == "Route B");
        string secondKey = SplitConditionDataRows.BuildKeys(routeB.SplitRoute)[0];
        Assert(routeB.Data!.Comparison.PersonalBestTimes[secondKey] == "0:45.00", "inactive route PB is on disk");
        window.Close();

        int failedCalls = 0;
        bool closed = false;
        var failure = new SettingsWindow(reloaded, _ => { failedCalls++; return OperationResult.Failure("save-denied"); });
        failure.Closed += (_, _) => closed = true;
        failure.Show();
        Click(failure, "SaveSettings");
        Assert(failedCalls == 1 && !closed, "failed save does not close the window");
        var warning = failure.OwnedWindows.OfType<Window>().Single();
        Assert(Controls(warning).OfType<SelectableTextBlock>().Any(t => t.Text == "save-denied"), "save failure is visible");
        warning.Close();
        Click(failure, "CancelSettings");
        Assert(failedCalls == 1 && closed, "cancel never applies changes");
        TestFilterLevels(repository);
    }

    private static void TestFilterLevels(AppSettingsRepository repository)
    {
        var ids = new[] { "PyramidDepth", "PyramidCoins", "JungleDepth", "HookGems", "SpawnTrees",
            "LifeCrystals", "SpelunkerPotions", "FeatherfallPotions", "Starfury", "FinchStaff" };
        SettingsWindow Open()
        {
            var settings = new SettingsWindow(repository.Load(), snapshot => repository.Save(snapshot));
            Find<ListBox>(settings, "SettingsNavigation").SelectedIndex = 5;
            return settings;
        }
        var window = Open();
        foreach (var id in ids)
        {
            var toggle = Find<ToggleButton>(window, "Filter" + id);
            var slider = Find<ListBox>(window, "FilterLevel" + id);
            toggle.IsChecked = true;
            slider.SelectedIndex = slider.ItemCount - 1;
            toggle.IsChecked = false;
            Assert(slider.SelectedIndex == slider.ItemCount - 1 && !slider.IsEffectivelyEnabled,
                "disabled slider retains its level: " + id);
        }
        Click(window, "SaveSettings");
        var off = repository.Load().Automation.AutoCreate;
        Assert(off.PyramidMaximumDepth == 0 && off.PyramidFilterCoinPileMinimum == 0 &&
            off.JungleRouteDepth == AutoCreateJungleRouteDepth.None && off.HookGemMask == 0 && off.TreeScoreMinimum == 0 &&
            off.ResourceFilterLifeCrystalMinimum == 0 && off.ResourceFilterSpelunkerPotionMinimum == 0 &&
            off.ResourceFilterFeatherfallPotionMinimum == 0 && off.StarfuryMaximumDistance == 0 && off.FinchStaffMaximumDistance == 0,
            "remembered levels do not enable filters");
        string signature = WorldPoolSignature.From(off);
        off.FilterLevels = new();
        Assert(WorldPoolSignature.From(off) == signature, "dormant levels do not invalidate the pool");
        window = Open();
        foreach (var id in ids)
        {
            var toggle = Find<ToggleButton>(window, "Filter" + id);
            var slider = Find<ListBox>(window, "FilterLevel" + id);
            Assert(toggle.IsChecked == false && slider.SelectedIndex == slider.ItemCount - 1, "remembered on disk: " + id);
            toggle.IsChecked = true;
            Assert(slider.SelectedIndex == slider.ItemCount - 1 && slider.IsEffectivelyEnabled, "restored: " + id);
        }
        Click(window, "SaveSettings");
        var on = repository.Load().Automation.AutoCreate;
        Assert(on.PyramidMaximumDepth == AutoCreatePyramidFilterDepth.OpenAir && on.PyramidFilterCoinPileMinimum == 4 &&
            on.JungleRouteDepth == AutoCreateJungleRouteDepth.ExtremelyDeep && on.HookGemMask == 32 && on.TreeScoreMinimum == 200 &&
            on.ResourceFilterLifeCrystalMinimum == 6 && on.ResourceFilterSpelunkerPotionMinimum == 3 &&
            on.ResourceFilterFeatherfallPotionMinimum == 3 && on.StarfuryMaximumDistance == 100 && on.FinchStaffMaximumDistance == 300,
            "restored levels drive effective filters");
    }

    private static void TestRouteEditor(string language)
    {
        AppSettings settings = AppSettingsDefaults.Create();
        settings.General.Language = language;
        SplitTargetDefinition item = SplitCatalog.Targets.First(target => target.Kind == SplitTargetKind.Item);
        SplitTargetDefinition[] bosses = SplitCatalog.Targets.Where(target => target.Kind == SplitTargetKind.Boss).Take(2).ToArray();
        SplitCondition Parse(string text)
        {
            if (!SplitConditionText.TryParse(text, language, out SplitCondition parsed, out string error)) throw new InvalidOperationException(error);
            return parsed;
        }
        string itemToken = SplitTargetTokenFormatter.Format(item);
        string bossToken = SplitTargetTokenFormatter.Format(bosses[0]);
        string secondBossToken = SplitTargetTokenFormatter.Format(bosses[1]);
        settings.Route.ActiveRouteId = string.Empty;
        settings.Route.ActiveRouteName = "Route A";
        settings.Route.Presets = [];
        settings.Route.SplitRoute =
        [
            new SplitRouteEntry { Id = "first", DisplayName = "First", IconOverride = new SplitIconOverride { Source = SplitIconOverrideSource.CustomFile, FilePath = "Assets/Icons/草稿 icon.png" }, Condition = Parse($"ALL({itemToken} >= 3, {bossToken})"), IconTargetIds = [item.Id, bosses[0].Id] },
            new SplitRouteEntry { Id = "second", DisplayName = "Second", Condition = Parse(secondBossToken), IconTargetIds = [bosses[1].Id] }
        ];
        RoutePresetService.CaptureActive(settings.Route);
        Assert(RoutePresetService.Add(settings.Route, "Route B"), "create route editor second route");
        Assert(RoutePresetService.Select(settings.Route, "Route A"), "restore route editor first route");
        int calls = 0;
        AppSettings? applied = null;
        var window = new SettingsWindow(settings, snapshot => { calls++; applied = snapshot; return OperationResult.Success(); });
        Find<ListBox>(window, "SettingsNavigation").SelectedIndex = 1;
        Layout(window, 1060, 740);
        ListBox entries = Find<ListBox>(window, "RouteEntries");
        ListBox conditions = Find<ListBox>(window, "ConditionList");
        Control basicEditor = Find<Control>(window, "BasicConditionEditor");
        ComboBox match = Find<ComboBox>(window, "ConditionMatchMode");
        TextBox quantity = Find<TextBox>(window, "ItemQuantity");
        TextBox advanced = Find<TextBox>(window, "SplitCondition");
        TextBox splitName = Find<TextBox>(window, "SplitName");
        Assert(basicEditor.IsVisible && !advanced.IsVisible && conditions.ItemCount == 2, "flat route opens in visual condition editor");
        Assert(match.ItemCount == 2 && match.SelectedIndex == 0 && quantity.Text == "3", "visual editor loads all-match and item quantity");
        var icons = Find<ComboBox>(window, "IconSource");
        Assert(icons.ItemCount == 4, "all icons, two targets and custom image share one selector");

        match.SelectedIndex = 1;
        quantity.Text = "5";
        Dispatcher.UIThread.RunJobs();
        var routeEditor = Controls(window).OfType<RouteSettingsEditor>().Single();
        routeEditor.MoveConditionTo(0, 2);
        Assert(conditions.SelectedIndex == 1 && Find<TextBox>(window, "ItemQuantity").IsEnabled, "condition down preserves selected item quantity editor");
        routeEditor.MoveConditionTo(1, 0);
        Assert(conditions.SelectedIndex == 0 && quantity.Text == "5", "condition up preserves item threshold");
        routeEditor.MoveEntryTo(0, 2);
        Assert(entries.SelectedIndex == 1, "route down moves selected group");
        routeEditor.MoveEntryTo(1, 0);
        Assert(entries.SelectedIndex == 0, "route up restores selected group");
        Click(window, "ApplySettings");
        Assert(calls == 1 && applied!.Route.SplitRoute[0].Condition.Value == 1, "visual at-least match persists");
        Assert(applied!.Route.SplitRoute[0].Condition.GetFactConditions().First().Value == 5 && !applied.Route.SplitRoute[0].UseAdvancedConditionEditor,
            "visual item quantity and editor preference persist");

        conditions.SelectedIndex = 1;
        Click(window, "RemoveCondition");
        Assert(conditions.ItemCount == 1 && icons.ItemCount == 3, "single condition retains all icons, one target and custom image");
        Find<ListBox>(window, "RouteCandidates").SelectedIndex = 0;
        Click(window, "AddCondition");
        Assert(conditions.ItemCount == 2 && icons.ItemCount == 4, "adding target updates visual list and icon choices");
        Assert(match.SelectedIndex == 0, "all-match follows visual condition additions");

        icons.SelectedIndex = 2;
        Click(window, "ApplySettings");
        Assert(calls == 2 && applied!.Route.SplitRoute[0].IconOverride.TargetId == bosses[0].Id, "selected condition icon persists");
        routeEditor.ApplyCustomIcon("Assets/Icons/草稿 icon.png");
        Assert(!Controls(window).Any(c => c.Name == "CustomIconPath"), "custom image uses picker");
        Click(window, "ConditionMode");
        Assert(advanced.IsVisible && !basicEditor.IsVisible, "advanced switch displays text editor");
        splitName.Text = "Uncommitted name";
        advanced.Text = "ALL(";
        Dispatcher.UIThread.RunJobs();
        entries.SelectedIndex = 1;
        Assert(entries.SelectedIndex == 0 && advanced.Text == "ALL(" && splitName.Text == "Uncommitted name", "invalid split switch preserves text and metadata draft");
        Find<ComboBox>(window, "Routes").SelectedItem = "Route B";
        Assert(Find<ComboBox>(window, "Routes").SelectedItem as string == "Route A" && advanced.Text == "ALL(", "invalid route switch preserves editor draft");
        Click(window, "ApplySettings");
        Assert(calls == 2 && advanced.Text == "ALL(", "invalid advanced apply preserves draft and blocks apply");

        string nested = $"ALL({bossToken}, ATLEAST(1, {itemToken} >= 7, {secondBossToken}))";
        advanced.Text = nested;
        Dispatcher.UIThread.RunJobs();
        Click(window, "ConditionMode");
        Assert(advanced.IsVisible && advanced.Text == nested, "nested advanced structure blocks lossy basic conversion");
        Click(window, "ApplySettings");
        Assert(calls == 3 && applied!.Route.SplitRoute[0].Condition.Children[1].Children.Count == 2 && applied.Route.SplitRoute[0].UseAdvancedConditionEditor,
            "nested structure and advanced preference persist");
        Assert(applied!.Route.SplitRoute[0].DisplayName == "Uncommitted name" && applied.Route.SplitRoute[0].IconOverride.FilePath == "Assets/Icons/草稿 icon.png",
            "failed selection retains name and custom icon draft through save");

        advanced.Text = $"ALL({itemToken} >= 7, {bossToken})";
        Dispatcher.UIThread.RunJobs();
        Click(window, "ConditionMode");
        Assert(basicEditor.IsVisible && !advanced.IsVisible && quantity.Text == "7", "flat advanced condition converts to visual editor");
        quantity.Text = "0";
        Dispatcher.UIThread.RunJobs();
        entries.SelectedIndex = 1;
        Assert(entries.SelectedIndex == 0 && quantity.Text == "0", "invalid item quantity blocks split switching without reload");
        quantity.Text = "8";
        Dispatcher.UIThread.RunJobs();
        entries.SelectedIndex = 1;
        Assert(entries.SelectedIndex == 1, "corrected item quantity permits split switching");
        entries.SelectedIndex = 0;
        Assert(quantity.Text == "8" && !advanced.IsVisible, "split round trip retains visual quantity and mode");
        Click(window, "ApplySettings");
        Assert(calls == 4 && applied!.Route.SplitRoute[0].Condition.GetFactConditions().First().Value == 8, "corrected visual draft saves");
        Render(window, "route-editor-" + language);
        Assert(settings.Route.SplitRoute[0].DisplayName == "First" && settings.Route.SplitRoute[0].Condition.GetFactConditions().First().Value == 3,
            "route editor leaves input settings isolated");
        window.Close();
    }

    private static void TestStatistics(AppContextRuntimeDataPaths paths, AppSettings settings, string language)
    {
        var repository = new SplitTimeSetRepository(paths);
        foreach (RoutePreset route in settings.Route.Presets)
        {
            AppSettings selected = AppSettingsCloner.Clone(settings);
            RoutePresetService.Select(selected.Route, route.Name);
            RouteComparisonService.Select(selected);
            var values = SplitConditionDataRows.BuildKeys(selected).Select((key, index) => (key, time: index == 0 ? "1:00.00" : "2:00.00"))
                .ToDictionary(pair => pair.key, pair => pair.time, StringComparer.OrdinalIgnoreCase);
            repository.ForRoute(route.Id).SaveLastRun(values, route.Name, TimeSpan.FromMinutes(2), RunHistorySnapshot.Capture(selected));
        }
        string removedId = Guid.NewGuid().ToString("N");
        var archived = RunHistorySnapshot.Capture(settings) with { Id = removedId, Name = "Removed route" };
        Dictionary<string, string> archivedValues = SplitConditionDataRows.BuildKeys(settings)
            .ToDictionary(key => key, _ => "3:00.00", StringComparer.OrdinalIgnoreCase);
        repository.ForRoute(removedId).SaveLastRun(archivedValues, "Archived", TimeSpan.FromMinutes(3), archived);
        var race = archived with { Id = "race", Name = "Race" };
        repository.ForRoute("race").SaveLastRun(archivedValues, "Race", TimeSpan.FromMinutes(3), race);
        string activeId = settings.Route.ActiveRouteId;
        string activeReference = settings.Comparison.ActiveReferenceSplitSet;
        var window = new StatisticsWindow(settings, repository);
        ComboBox runs = Find<ComboBox>(window, "StatisticsRuns");
        Assert(runs.ItemCount == 3, "loads ordinary cross-route histories and archived route");
        Assert(Find<CheckBox>(window, "StatisticsCompare").IsChecked != true, "comparison defaults off");
        Assert(!Controls(window).Any(control => control.Name == "ReferenceSummaryDelta"), "comparison off hides total deltas");
        Find<CheckBox>(window, "StatisticsCompare").IsChecked = true;
        for (int index = 0; index < runs.ItemCount; index++)
        {
            runs.SelectedIndex = index;
            Layout(window, 1180, 730);
            Assert(Find<StackPanel>(window, "StatisticsRows").Children.Count > 1, "route table renders " + index);
            Assert(Controls(window).Any(control => control.Name == "ReferenceSummaryDelta"), "comparison total visible " + index);
            Render(window, "statistics-" + language + "-" + index);
        }
        SelectRun(runs, settings.Route.ActiveRouteName);
        Find<ComboBox>(window, "StatisticsReferences").SelectedItem = "Alternate";
        SelectRun(runs, "Route B");
        Assert(Find<ComboBox>(window, "StatisticsReferences").SelectedItem as string == "WR", "another route keeps its own reference default");
        SelectRun(runs, settings.Route.ActiveRouteName);
        Assert(Find<ComboBox>(window, "StatisticsReferences").SelectedItem as string == "Alternate", "window remembers reference per route");
        Assert(settings.Route.ActiveRouteId == activeId && settings.Comparison.ActiveReferenceSplitSet == activeReference, "statistics leaves active route and reference unchanged");
        window.Close();

        AppSettings pbReference = AppSettingsCloner.Clone(settings);
        pbReference.Comparison.UsePersonalBestAsReferenceTime = true;
        var pbWindow = new StatisticsWindow(pbReference, repository);
        SelectRun(Find<ComboBox>(pbWindow, "StatisticsRuns"), settings.Route.ActiveRouteName);
        Assert(!Find<ComboBox>(pbWindow, "StatisticsReferences").IsEnabled, "PB reference locks reference selector");
        Assert(!Controls(pbWindow).Any(control => control.Name == "PersonalBestSummary"), "PB reference hides duplicate PB summary");
        Assert(Grid.GetColumnSpan(Find<Border>(pbWindow, "RunSummary")) == 2, "PB reference expands selected summary");
        Assert(Controls(pbWindow).Any(control => control.Name == "SumBestSummary"), "complete best segments display sum of best");
        pbWindow.Close();

        AppSettings partial = AppSettingsCloner.Clone(settings);
        partial.Comparison.PersonalBestSegmentTimes.Remove(SplitRouteGroups.Build(partial)[0].Key);
        var partialWindow = new StatisticsWindow(partial, repository);
        SelectRun(Find<ComboBox>(partialWindow, "StatisticsRuns"), settings.Route.ActiveRouteName);
        Assert(!Controls(partialWindow).Any(control => control.Name == "SumBestSummary"), "incomplete best segments hide sum of best");
        partialWindow.Close();
    }

    private static void SelectRun(ComboBox selector, string route) => selector.SelectedItem = selector.ItemsSource!.Cast<object>()
        .Single(item => item.ToString()!.StartsWith(route + " — ", StringComparison.Ordinal));

    private static IEnumerable<Control> Controls(Control root) => root.GetLogicalDescendants().OfType<Control>();
    private static T Find<T>(Control root, string name) where T : Control => Controls(root).OfType<T>().Single(control => control.Name == name);
    private static void Click(Control root, string name)
    {
        Dispatcher.UIThread.RunJobs();
        Find<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    private static void Layout(Window window, double width, double height)
    {
        window.Measure(new Size(width, height));
        window.Arrange(new Rect(0, 0, width, height));
    }
    private static void CheckHotkeyDisplay(Window window, string name, int count)
    {
        Render(window, name);
        var inputs = Controls(window).OfType<TextBox>().Where(box => box.IsReadOnly).ToArray();
        Assert(inputs.Length == count && inputs.All(box => box.Bounds.Height > 0 &&
            box.GetVisualDescendants().OfType<TextPresenter>().Any(text => text.IsEffectivelyVisible &&
                text.Bounds.Width > 0 && text.Bounds.Height > 0 && text.Text == box.Text)),
            $"all {count} hotkey fields render visible text: {name}");
    }
    private static void Render(Window window, string name, string? section = null)
    {
        // Selection and disabled styles exist only after Avalonia has materialized the template.
        // --render controls screenshot files, not whether the controls under test get laid out.
        if (window.Content is not Control content) return;
        if (!window.IsVisible) window.Show();
        Dispatcher.UIThread.RunJobs();
        Layout(window, window.Width, window.Height);
        if (section is not null)
        {
            Find<Control>(window, section).BringIntoView();
            Dispatcher.UIThread.RunJobs();
        }
        if (!render) return;
        string directory = Path.Combine(workspace, "test", "Results", "LinuxManagement");
        Directory.CreateDirectory(directory);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height));
        bitmap.Render(content);
        bitmap.Save(Path.Combine(directory, name + ".png"));
    }
    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory = new(Environment.CurrentDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TerrariaSplit.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Run the management suite from the repository or a subdirectory.");
    }
    private static void Assert(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("FAIL: " + label);
        assertions++;
        Console.WriteLine("PASS: " + label);
    }
}

internal sealed class SmokeApp : Avalonia.Application
{
    public override void Initialize()
    {
        TerrariaSplit.Desktop.Theme.ManagementTheme.Install(this);
    }
}
