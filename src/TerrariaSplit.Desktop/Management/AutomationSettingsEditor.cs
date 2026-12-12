using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using TerrariaSplit.Configuration;
using TerrariaSplit.Localization;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

internal sealed class AutomationSettingsEditor : StackPanel
{
    private readonly AppSettings draft;
    private readonly AutoCreateWorldSettings create;
    private readonly StackPanel filters = new() { Name = "SeedFilterRows", Spacing = 2 };
    private readonly List<(Control Row, Func<bool> Available)> dependentRows = [];
    private readonly CheckBox skip;
    private readonly Dictionary<string, ToggleButton> seedButtons = new(StringComparer.OrdinalIgnoreCase);
    private CheckBox zenithToggle = null!;
    private StackPanel zenithDetails = null!;
    private bool updatingSeeds;

    public AutomationSettingsEditor(AppSettings draft, Func<string, Action<string>, string[], Control> pathInput,
        Func<bool, Task> openSaveDirectory)
    {
        this.draft = draft;
        create = draft.Automation.AutoCreate;
        Spacing = 10;
        skip = ManagementUi.Toggle(create.SkipAdvancedSeedMenu, value => create.SkipAdvancedSeedMenu = value);
        skip.Name = "SkipAdvancedSeedMenu";
        var template = ManagementUi.Input(create.PlayerTemplateCode, value => create.PlayerTemplateCode = value);
        template.Name = "PlayerTemplate";
        template.AcceptsReturn = true;
        template.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        template.VerticalContentAlignment = VerticalAlignment.Top;
        template.Height = 90;
        template.Watermark = T("Empty = default character");
        var name = ManagementUi.Input(create.PlayerName, value => create.PlayerName = value);
        name.Watermark = T("Empty = 1");
        var openSave = new Button { Content = T("Open save folder") };
        var openBackup = new Button { Content = T("Open backup folder") };
        async Task OpenFolderAsync(bool backup)
        {
            openSave.IsEnabled = openBackup.IsEnabled = false;
            try { await openSaveDirectory(backup); }
            finally { openSave.IsEnabled = openBackup.IsEnabled = true; }
        }
        openSave.Click += async (_, _) => await OpenFolderAsync(false);
        openBackup.Click += async (_, _) => await OpenFolderAsync(true);
        var body = ManagementUi.Stack(
            ManagementUi.Heading(T("Create World")),
            ManagementUi.Text(T("Create World creates a world automatically by simulating mouse and keyboard input."), 12, ManagementUi.Muted),
            ManagementUi.Row(T("By default, Create World moves non-favorite players and worlds to the backup folder before creating."),
                openSave, "*,Auto"),
            ManagementUi.Row(T("When existing saves are not preserved, the most recent 50 cleanup batches are kept in the backup folder."),
                openBackup, "*,Auto"),
            ManagementUi.Subheading(T("Player options")),
            Row("PlayerName", T("Player name"), name),
            Row("PlayerDifficulty", T("Player difficulty"), Choice(AutoCreatePlayerDifficulty.All, create.PlayerDifficulty, value => create.PlayerDifficulty = value)),
            ManagementUi.Text(T("Player code")), template,
            ManagementUi.Subheading(T("World options")),
            Row("WorldSize", T("World size"), Choice(AutoCreateWorldSize.All, create.WorldSize, value => Change(() => create.WorldSize = value))),
            Row("WorldDifficulty", T("World difficulty"), Choice(AutoCreateWorldDifficulty.All, create.WorldDifficulty, value => create.WorldDifficulty = value)),
            Row("WorldEvil", T("World evil"), Choice(AutoCreateWorldEvil.All, create.WorldEvil, value => Change(() => create.WorldEvil = value))),
            ManagementUi.Text(T("Special seeds")));

        var seeds = new WrapPanel { Orientation = Orientation.Horizontal };
        HashSet<string> selectedSeeds = AutoCreateSpecialWorldSeed.ParseList(create.SpecialSeeds).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string seed in AutoCreateSpecialWorldSeed.All)
        {
            var button = new ToggleButton
            {
                Name = "SpecialSeed" + AutoCreateSpecialWorldSeed.MenuIndex(seed),
                Classes = { "filter" },
                Content = Localizer.Get(seed, draft),
                IsChecked = selectedSeeds.Contains(seed),
                Margin = new Thickness(0, 0, 6, 6)
            };
            button.IsCheckedChanged += (_, _) => ChangeSeed(seed, button.IsChecked == true);
            seedButtons.Add(seed, button);
            seeds.Children.Add(button);
        }
        body.Children.Add(seeds);
        var secret = ManagementUi.Input(create.SecretSeeds, value => Change(() => create.SecretSeeds = value));
        secret.Watermark = T("Empty = none");
        var fixedSeed = ManagementUi.Input(create.FixedSeed, value => Change(() => create.FixedSeed = value));
        fixedSeed.Watermark = T("Empty = random visible seed");
        body.Children.Add(Row("SecretSeeds", T("Secret seeds"), secret));
        body.Children.Add(Row("FixedSeed", T("Fixed seed"), fixedSeed));
        body.Children.Add(ManagementUi.Row(T("Skip advanced seed menu"), skip));
        AddZenithPreferences(body);

        foreach (var field in SeedFilterRow.Create(create)) AddFilterRow(field);

        CheckBox enabled = ManagementUi.Toggle(create.EnableSeedFiltering, value => Change(() => create.EnableSeedFiltering = value));
        enabled.Name = "EnableSeedFiltering";
        body.Children.Add(ManagementUi.Subheading(T("Seed Filtering")));
        body.Children.Add(ManagementUi.Row(T("Enabled"), enabled));
        body.Children.Add(filters);
        var poolCapacity = ManagementUi.Number(create.WorldPoolTargetCount, WorldPoolCapacity.Minimum,
            WorldPoolCapacity.Maximum, value => create.WorldPoolTargetCount = value);
        poolCapacity.IsEnabled = create.EnableWorldPool;
        CheckBox pool = ManagementUi.Toggle(create.EnableWorldPool, value => { create.EnableWorldPool = value; poolCapacity.IsEnabled = value; });
        pool.Name = "EnableWorldPool";
        body.Children.Add(ManagementUi.Subheading(T("Background world generation")));
        body.Children.Add(ManagementUi.Row(T("Background world pool"), pool));
        body.Children.Add(Row("WorldPoolCapacity", T("World pool size"), poolCapacity));
        body.Children.Add(ManagementUi.Subheading(T("Force keep all files")));
        body.Children.Add(Row("PreserveSaves", T("Enabled"), ManagementUi.Toggle(create.PreserveExistingSaves, value => create.PreserveExistingSaves = value)));
        body.Children.Add(ManagementUi.Text(T("When enabled, world creation will not delete any files. This can leave many worlds and players to clean up manually."),
            ManagementDesign.FontSizeSub, ManagementUi.Muted));
        Children.Add(ManagementUi.Card(body));
        AddPracticeSlots(pathInput);
        RefreshAvailability();
    }

    private string T(string key) => Localizer.Get(key, draft);
    private ComboBox Choice(IEnumerable<string> values, string selected, Action<string> changed) =>
        ManagementUi.Choice(values, selected, changed, value => Localizer.Get(value, draft));

    private static Control Row(string name, string label, Control control)
    {
        control.Name = name;
        return ManagementUi.Row(label, control);
    }

    private void Change(Action change)
    {
        change();
        RefreshAvailability();
    }

    private void ChangeSeed(string seed, bool selected)
    {
        if (updatingSeeds) return;
        var seeds = AutoCreateSpecialWorldSeed.ParseList(create.SpecialSeeds).ToList();
        if (selected) seeds.Add(seed); else seeds.Remove(seed);
        create.SpecialSeeds = string.Join("|", AutoCreateSpecialWorldSeed.ParseList(string.Join("|", seeds)));
        RefreshAvailability();
    }

    private void RefreshAvailability()
    {
        updatingSeeds = true;
        var selected = AutoCreateSpecialWorldSeed.ParseList(create.SpecialSeeds).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool zenith = selected.Contains(AutoCreateSpecialWorldSeed.Zenith);
        foreach ((string seed, ToggleButton button) in seedButtons)
        {
            button.IsChecked = selected.Contains(seed);
            button.IsEnabled = !zenith || !AutoCreateSpecialWorldSeed.IsZenithDependency(seed);
        }
        updatingSeeds = false;
        zenithToggle.IsEnabled = zenith;
        zenithDetails.IsEnabled = zenith && create.EnableZenithStarCatch;
        filters.IsEnabled = create.EnableSeedFiltering && AutoCreateAdvancedFilterEligibility.IsEligible(create);
        foreach ((Control row, Func<bool> available) in dependentRows) row.IsEnabled = available();
        skip.IsEnabled = AutoCreateSeedMenuPolicy.CanSkip(create);
    }

    private void AddFilterRow(SeedFilterRow field)
    {
        var toggle = new ToggleButton
        {
            Name = "Filter" + field.Id,
            Content = T(field.Label),
            IsChecked = field.Selected,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Classes = { "filter" },
            Height = ManagementDesign.ControlHeight
        };
        var row = new Grid
        {
            Name = "FilterRow" + field.Id,
            ColumnDefinitions = new ColumnDefinitions
            {
                new ColumnDefinition(ManagementDesign.FilterToggleWidth, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star)
            },
            ColumnSpacing = ManagementDesign.FilterGap,
            Height = ManagementDesign.ControlHeight + 4
        };
        row.Children.Add(toggle);

        Control? options = null;
        if (field.Levels.Count > 0)
        {
            options = new DiscretePillSelector(field.Levels.Select(T).ToArray(), field.LevelIndex, index =>
            {
                field.LevelIndex = index;
                Update();
            }) { Name = "FilterLevel" + field.Id };
        }
        else if (field.Options.Count > 0)
        {
            var buttons = new UniformGrid { Rows = 1, VerticalAlignment = VerticalAlignment.Center };
            foreach ((int bit, string label) in field.Options)
            {
                var button = new ToggleButton
                {
                    Name = "FilterOption" + field.Id + bit,
                    Content = T(label),
                    Tag = bit,
                    IsChecked = (field.Mask & bit) != 0,
                    Classes = { "filter" },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Height = ManagementDesign.ControlHeight
                };
                if (buttons.Children.Count < field.Options.Count - 1) button.Margin = new Thickness(0, 0, 5, 0);
                button.IsCheckedChanged += (_, _) =>
                {
                    field.SetOption(bit, button.IsChecked == true);
                    Update();
                };
                buttons.Children.Add(button);
            }
            options = buttons;
        }
        if (options is not null)
        {
            options.IsEnabled = field.Selected;
            Grid.SetColumn(options, 1);
            row.Children.Add(options);
        }
        toggle.IsCheckedChanged += (_, _) =>
        {
            field.Selected = toggle.IsChecked == true;
            if (options is not null) options.IsEnabled = field.Selected;
            Update();
        };
        filters.Children.Add(row);
        dependentRows.Add((row, () => field.Available(create)));

        void Update()
        {
            field.ApplyTo(create);
            RefreshAvailability();
        }
    }

    private void AddPracticeSlots(Func<string, Action<string>, string[], Control> pathInput)
    {
        var table = new StackPanel { Name = "PracticeSlots", Spacing = 6 };
        table.Children.Add(ManagementUi.Heading(T("Load World")));
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("24,130,*,*"), ColumnSpacing = 8 };
        string[] labels = [string.Empty, T("Name"), T("Player file"), T("World file")];
        for (int column = 0; column < labels.Length; column++)
        {
            var label = ManagementUi.Text(labels[column], 12, ManagementUi.Muted);
            Grid.SetColumn(label, column);
            header.Children.Add(label);
        }
        table.Children.Add(header);
        for (int index = 0; index < PracticeWorldSettings.SlotCount; index++)
        {
            PracticeWorldSlot slot = draft.PracticeWorlds.Slots[index];
            var row = new Grid
            {
                Name = "PracticeSlot" + index,
                ColumnDefinitions = new ColumnDefinitions("24,130,*,*"),
                ColumnSpacing = 8,
                MinWidth = 680
            };
            Control[] cells =
            [
                ManagementUi.Text(index == 9 ? "0" : (index + 1).ToString(CultureInfo.InvariantCulture), 12, ManagementUi.Muted),
                ManagementUi.Input(slot.Name, value => slot.Name = value),
                pathInput(slot.PlayerFilePath, value => slot.PlayerFilePath = value, ["*.plr"]),
                pathInput(slot.WorldFilePath, value => slot.WorldFilePath = value, ["*.wld"])
            ];
            for (int column = 0; column < cells.Length; column++)
            {
                Grid.SetColumn(cells[column], column);
                row.Children.Add(cells[column]);
            }
            table.Children.Add(row);
        }
        Children.Add(ManagementUi.Card(table));
    }

    private void AddZenithPreferences(StackPanel body)
    {
        var speedLabel = ManagementUi.SliderReadout(AutoCreateZenithStarCatchSpeed.FormatMultiplier(create.ZenithStarCatchSpeedSliderValue) + "×");
        var speed = new Slider
        {
            Name = "ZenithStarCatchSpeed",
            Minimum = AutoCreateZenithStarCatchSpeed.MinimumSliderValue,
            Maximum = AutoCreateZenithStarCatchSpeed.MaximumSliderValue,
            Value = create.ZenithStarCatchSpeedSliderValue,
            TickFrequency = 1,
            IsSnapToTickEnabled = true
        };
        speed.ValueChanged += (_, _) =>
        {
            create.ZenithStarCatchSpeedSliderValue = AutoCreateZenithStarCatchSpeed.NormalizeSliderValue((int)Math.Round(speed.Value));
            speedLabel.Text = AutoCreateZenithStarCatchSpeed.FormatMultiplier(create.ZenithStarCatchSpeedSliderValue) + "×";
        };
        zenithToggle = ManagementUi.Toggle(create.EnableZenithStarCatch, value => Change(() => create.EnableZenithStarCatch = value));
        zenithToggle.Name = "EnableZenithStarCatch";
        var stages = AutoCreateZenithStarCatchStage.All.ToArray();
        var stopStage = new DiscretePillSelector(stages.Select(T).ToArray(),
            Math.Max(0, Array.IndexOf(stages, create.ZenithStarCatchStopStage)),
            index => create.ZenithStarCatchStopStage = stages[index], fillFromStart: true) { Name = "ZenithStarCatchStage" };
        var speedRow = new DockPanel();
        DockPanel.SetDock(speedLabel, Dock.Right);
        speedLabel.Margin = new Thickness(10, 0);
        speedRow.Children.Add(speedLabel);
        speedRow.Children.Add(speed);
        body.Children.Add(ManagementUi.Subheading(T("Zenith star catch")));
        body.Children.Add(ManagementUi.Row(T("Enabled"), zenithToggle));
        zenithDetails = ManagementUi.Stack(ManagementUi.Text(T("Stop after stage")), stopStage,
            ManagementUi.Row(T("Catch speed"), speedRow, "*,220"));
        zenithDetails.Spacing = 0;
        body.Children.Add(zenithDetails);
    }
}
