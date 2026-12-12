using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TerrariaSplit.Presentation.Theme;
using TerrariaSplit.UI.Wpf.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfSlider = System.Windows.Controls.Slider;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace TerrariaSplit.UI.Wpf.Settings;

internal sealed class WpfAutomationSettingsPage : WpfSettingsPageBase
{
    private WpfTextBox autoCreatePlayerNameBox = null!;
    private WpfTextBox autoCreatePlayerTemplateCodeBox = null!;
    private WpfComboBox autoCreatePlayerDifficultyBox = null!;
    private WpfCheckBox autoCreatePreserveExistingSavesBox = null!;
    private WpfComboBox autoCreateWorldSizeBox = null!;
    private WpfComboBox autoCreateWorldDifficultyBox = null!;
    private WpfComboBox autoCreateWorldEvilBox = null!;
    private WpfTextBox autoCreateSecretSeedsBox = null!;
    private WpfTextBox autoCreateFixedSeedBox = null!;
    private WpfCheckBox autoCreateSkipAdvancedSeedMenuBox = null!;
    private WpfCheckBox autoCreateZenithStarCatchBox = null!;
    private DiscretePillSlider autoCreateZenithStarCatchStageSlider = null!;
    private WpfSlider autoCreateZenithStarCatchSpeedBar = null!;
    private TextBlock autoCreateZenithStarCatchSpeedValueLabel = null!;
    private WpfCheckBox autoCreateSeedFilteringBox = null!;

    private readonly Dictionary<string, ToggleButton> autoCreateSpecialSeedBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(SeedFilterRow Field, Grid Row, FrameworkElement? Options)> filterRows = [];
    internal StackPanel SeedFilterRows { get; } = new() { Name = "SeedFilterRows" };

    private WpfCheckBox autoCreateWorldPoolBox = null!;
    private WpfTextBox autoCreateWorldPoolTargetBox = null!;
    private WpfTextBox autoCreateShortActionDelayBox = null!;
    private WpfTextBox autoCreateMenuActionDelayBox = null!;
    private WpfTextBox autoCreateWindowActivationDelayBox = null!;
    private WpfTextBox autoCreateClickFocusDelayBox = null!;
    private WpfTextBox autoCreateInputPressDurationBox = null!;

    private readonly List<PracticeSlotControls> practiceSlotControls = new();

    public override SettingsPageId Id => SettingsPageId.Automation;

    internal IReadOnlyList<PracticeSlotControls> PracticeSlots => practiceSlotControls;
    internal IReadOnlyDictionary<string, ToggleButton> AutoCreateSpecialSeedBoxes => autoCreateSpecialSeedBoxes;
    internal WpfCheckBox AutoCreatePreserveExistingSavesBox => autoCreatePreserveExistingSavesBox;
    internal WpfCheckBox AutoCreateZenithStarCatchBox => autoCreateZenithStarCatchBox;
    internal WpfCheckBox AutoCreateSkipAdvancedSeedMenuBox => autoCreateSkipAdvancedSeedMenuBox;
    internal DiscretePillSlider AutoCreateZenithStarCatchStageSlider => autoCreateZenithStarCatchStageSlider;
    internal WpfSlider AutoCreateZenithStarCatchSpeedBar => autoCreateZenithStarCatchSpeedBar;
    internal WpfCheckBox AutoCreateSeedFilteringBox => autoCreateSeedFilteringBox;
    internal WpfCheckBox AutoCreateWorldPoolBox => autoCreateWorldPoolBox;
    internal WpfTextBox AutoCreateWorldPoolTargetBox => autoCreateWorldPoolTargetBox;
    internal WpfTextBox AutoCreateSecretSeedsBox => autoCreateSecretSeedsBox;
    internal WpfTextBox AutoCreatePlayerTemplateCodeBox => autoCreatePlayerTemplateCodeBox;
    internal WpfTextBox AutoCreateFixedSeedBox => autoCreateFixedSeedBox;
    internal WpfComboBox AutoCreateWorldSizeBox => autoCreateWorldSizeBox;

    protected override FrameworkElement BuildPage(WpfSettingsPageContext context)
    {
        return WpfSettingsUi.CreateScrollPage(BuildSections);
    }

    public override void Apply(AppSettings settings)
    {
        settings.Automation.AutoCreate.PlayerName = autoCreatePlayerNameBox.Text.Trim();
        settings.Automation.AutoCreate.PlayerTemplateCode = autoCreatePlayerTemplateCodeBox.Text.Trim();
        settings.Automation.AutoCreate.PlayerDifficulty = AutoCreatePlayerDifficulty.Normalize(
            GetSelectedOption(autoCreatePlayerDifficultyBox, AutoCreatePlayerDifficulty.Softcore));
        settings.Automation.AutoCreate.PreserveExistingSaves = autoCreatePreserveExistingSavesBox.IsChecked == true;
        settings.Automation.AutoCreate.WorldSize = AutoCreateWorldSize.Normalize(
            GetSelectedOption(autoCreateWorldSizeBox, AutoCreateWorldSize.Medium));
        settings.Automation.AutoCreate.WorldDifficulty = AutoCreateWorldDifficulty.Normalize(
            GetSelectedOption(autoCreateWorldDifficultyBox, AutoCreateWorldDifficulty.Classic));
        settings.Automation.AutoCreate.WorldEvil = AutoCreateWorldEvil.Normalize(
            GetSelectedOption(autoCreateWorldEvilBox, AutoCreateWorldEvil.Random));

        string selectedSpecialSeeds = string.Join(
            "|",
            AutoCreateSpecialWorldSeed.All.Where(seed =>
                autoCreateSpecialSeedBoxes.TryGetValue(seed, out ToggleButton? box) && box.IsChecked == true));
        settings.Automation.AutoCreate.SpecialSeeds = string.Join("|", AutoCreateSpecialWorldSeed.ParseList(selectedSpecialSeeds));
        settings.Automation.AutoCreate.SecretSeeds = autoCreateSecretSeedsBox.Text.Trim();
        settings.Automation.AutoCreate.FixedSeed = autoCreateFixedSeedBox.Text.Trim();
        settings.Automation.AutoCreate.SkipAdvancedSeedMenu = autoCreateSkipAdvancedSeedMenuBox.IsChecked == true;
        settings.Automation.AutoCreate.EnableZenithStarCatch = autoCreateZenithStarCatchBox.IsChecked == true;
        settings.Automation.AutoCreate.ZenithStarCatchStopStage = GetSelectedZenithStarCatchStopStage();
        settings.Automation.AutoCreate.ZenithStarCatchSpeedSliderValue = AutoCreateZenithStarCatchSpeed.NormalizeSliderValue(
            (int)Math.Round(autoCreateZenithStarCatchSpeedBar.Value));
        settings.Automation.AutoCreate.EnableSeedFiltering = autoCreateSeedFilteringBox.IsChecked == true;
        foreach (var (field, _, _) in filterRows) field.ApplyTo(settings.Automation.AutoCreate);
        settings.Automation.AutoCreate.EnableWorldPool = autoCreateWorldPoolBox.IsChecked == true;
        settings.Automation.AutoCreate.WorldPoolTargetCount = WpfSettingsValueParser.ParseIntBox(
            autoCreateWorldPoolTargetBox,
            AppSettingsDefaults.AutoCreate.WorldPoolTargetCount,
            WorldPoolCapacity.Minimum,
            WorldPoolCapacity.Maximum);
        settings.Automation.AutoCreate.ShortActionDelayMilliseconds = WpfSettingsValueParser.ParseIntBox(
            autoCreateShortActionDelayBox,
            AppSettingsDefaults.AutoCreate.ShortActionDelayMilliseconds,
            0,
            5000);
        settings.Automation.AutoCreate.MenuActionDelayMilliseconds = WpfSettingsValueParser.ParseIntBox(
            autoCreateMenuActionDelayBox,
            AppSettingsDefaults.AutoCreate.MenuActionDelayMilliseconds,
            0,
            5000);
        settings.Automation.AutoCreate.WindowActivationDelayMilliseconds = WpfSettingsValueParser.ParseIntBox(
            autoCreateWindowActivationDelayBox,
            AppSettingsDefaults.AutoCreate.WindowActivationDelayMilliseconds,
            0,
            5000);
        settings.Automation.AutoCreate.ClickFocusDelayMilliseconds = WpfSettingsValueParser.ParseIntBox(
            autoCreateClickFocusDelayBox,
            AppSettingsDefaults.AutoCreate.ClickFocusDelayMilliseconds,
            0,
            5000);
        settings.Automation.AutoCreate.InputPressDurationMilliseconds = WpfSettingsValueParser.ParseIntBox(
            autoCreateInputPressDurationBox,
            AppSettingsDefaults.AutoCreate.InputPressDurationMilliseconds,
            1,
            5000);
        SettingsSectionNormalizer.NormalizeAutoCreate(settings.Automation.AutoCreate);

        settings.PracticeWorlds.Slots.Clear();
        foreach (PracticeSlotControls controls in practiceSlotControls)
        {
            settings.PracticeWorlds.Slots.Add(new PracticeWorldSlot
            {
                Name = controls.NameBox.Text.Trim(),
                PlayerFilePath = controls.PlayerFilePathBox.Text.Trim(),
                WorldFilePath = controls.WorldFilePathBox.Text.Trim()
            });
        }
    }

    private void BuildSections(StackPanel parent)
    {
        BuildCreateWorldCard(parent);
        BuildLoadWorldCard(parent);
        BuildDelaysCard(parent);
    }

    private void BuildCreateWorldCard(StackPanel parent)
    {
        AutoCreateWorldSettings ac = Draft.Automation.AutoCreate;
        var card = WpfSettingsUi.CreateCard(
            Localize("Create World"),
            out StackPanel body,
            subtitle: Localize("Create World creates a world automatically by simulating mouse and keyboard input."));

        // Info & backup notices
        WpfButton openSaveBtn = WpfSettingsUi.CreateButton(Localize("Open save folder"), minWidth: 118);
        WpfButton openBackupBtn = WpfSettingsUi.CreateButton(Localize("Open backup folder"), minWidth: 118);
        async Task OpenFolderAsync(bool backup)
        {
            openSaveBtn.IsEnabled = openBackupBtn.IsEnabled = false;
            try { await Dialogs.OpenSaveFolderAsync(backup); }
            finally { openSaveBtn.IsEnabled = openBackupBtn.IsEnabled = true; }
        }
        openSaveBtn.Click += async (_, _) => await OpenFolderAsync(false);
        openBackupBtn.Click += async (_, _) => await OpenFolderAsync(true);

        body.Children.Add(WpfSettingsUi.CreateNoticeGroup(
            (
                Localize("By default, Create World moves non-favorite players and worlds to the backup folder before creating."),
                true,
                openSaveBtn
            ),
            (
                Localize("When existing saves are not preserved, the most recent 50 cleanup batches are kept in the backup folder."),
                true,
                openBackupBtn
            )));

        // Player options
        autoCreatePlayerNameBox = WpfSettingsUi.CreateTextBox(ac.PlayerName, placeholder: Localize("Empty = 1"), width: WpfSettingsUi.StandardFieldWidth);
        autoCreatePlayerDifficultyBox = CreateOptionBox(AutoCreatePlayerDifficulty.All, ac.PlayerDifficulty, width: WpfSettingsUi.StandardFieldWidth);
        autoCreatePlayerTemplateCodeBox = WpfSettingsUi.CreateMultilineTextBox(
            ac.PlayerTemplateCode,
            placeholder: Localize("Empty = default character"),
            height: 90);

        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("Player options")));
        WpfSettingsUi.AddSettingRow(body, Localize("Player name"), autoCreatePlayerNameBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Player difficulty"), autoCreatePlayerDifficultyBox);
        TextBlock playerCodeLabel = WpfSettingsUi.CreateRowLabel(Localize("Player code"));
        playerCodeLabel.Margin = new Thickness(0, 8, 0, 2);
        body.Children.Add(playerCodeLabel);
        body.Children.Add(autoCreatePlayerTemplateCodeBox);

        // World options
        autoCreateWorldSizeBox = CreateOptionBox(AutoCreateWorldSize.All, ac.WorldSize, width: 220);
        autoCreateWorldSizeBox.SelectionChanged += (_, _) => UpdateFilterAvailability();
        autoCreateWorldDifficultyBox = CreateOptionBox(AutoCreateWorldDifficulty.All, ac.WorldDifficulty, width: 220);
        autoCreateWorldEvilBox = CreateOptionBox(AutoCreateWorldEvil.All, ac.WorldEvil, width: 220);
        autoCreateWorldEvilBox.SelectionChanged += (_, _) => UpdateFilterAvailability();
        autoCreateSecretSeedsBox = WpfSettingsUi.CreateTextBox(ac.SecretSeeds, placeholder: Localize("Empty = none"), width: 220);
        autoCreateSecretSeedsBox.TextChanged += (_, _) => UpdateFilterAvailability();
        autoCreateFixedSeedBox = WpfSettingsUi.CreateTextBox(ac.FixedSeed, placeholder: Localize("Empty = random visible seed"), width: 220);
        autoCreateFixedSeedBox.TextChanged += (_, _) => UpdateFilterAvailability();

        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("World options")));
        WpfSettingsUi.AddSettingRow(body, Localize("World size"), autoCreateWorldSizeBox);
        WpfSettingsUi.AddSettingRow(body, Localize("World difficulty"), autoCreateWorldDifficultyBox);
        WpfSettingsUi.AddSettingRow(body, Localize("World evil"), autoCreateWorldEvilBox);
        TextBlock specialSeedsLabel = WpfSettingsUi.CreateRowLabel(Localize("Special seeds"));
        specialSeedsLabel.Margin = new Thickness(0, 8, 0, 5);
        body.Children.Add(specialSeedsLabel);
        body.Children.Add(BuildSpecialSeedSelector());
        WpfSettingsUi.AddSettingRow(body, Localize("Secret seeds"), autoCreateSecretSeedsBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Fixed seed"), autoCreateFixedSeedBox);

        autoCreateSkipAdvancedSeedMenuBox = WpfSettingsUi.CreateToggleSwitch(ac.SkipAdvancedSeedMenu);
        WpfSettingsUi.AddSettingRow(body, Localize("Skip advanced seed menu"), autoCreateSkipAdvancedSeedMenuBox);

        // Zenith star catch
        autoCreateZenithStarCatchBox = WpfSettingsUi.CreateToggleSwitch(ac.EnableZenithStarCatch);
        autoCreateZenithStarCatchBox.Checked += (_, _) => UpdateZenithStarCatchAvailability();
        autoCreateZenithStarCatchBox.Unchecked += (_, _) => UpdateZenithStarCatchAvailability();

        autoCreateZenithStarCatchSpeedBar = new WpfSlider
        {
            Minimum = AutoCreateZenithStarCatchSpeed.MinimumSliderValue,
            Maximum = AutoCreateZenithStarCatchSpeed.MaximumSliderValue,
            Value = AutoCreateZenithStarCatchSpeed.NormalizeSliderValue(ac.ZenithStarCatchSpeedSliderValue),
            Width = 164,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        autoCreateZenithStarCatchSpeedValueLabel = new TextBlock
        {
            Width = 48,
            TextAlignment = TextAlignment.Right,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        autoCreateZenithStarCatchSpeedValueLabel.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFontFamily");
        autoCreateZenithStarCatchSpeedValueLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        autoCreateZenithStarCatchSpeedBar.ValueChanged += (_, _) => UpdateZenithStarCatchSpeedLabel();
        UpdateZenithStarCatchSpeedLabel();

        var speedRow = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        speedRow.Children.Add(autoCreateZenithStarCatchSpeedBar);
        speedRow.Children.Add(autoCreateZenithStarCatchSpeedValueLabel);

        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("Zenith star catch")));
        WpfSettingsUi.AddSettingRow(body, Localize("Enabled"), autoCreateZenithStarCatchBox);
        TextBlock stopAfterStageLabel = WpfSettingsUi.CreateRowLabel(Localize("Stop after stage"));
        stopAfterStageLabel.Margin = new Thickness(0, 8, 0, 5);
        body.Children.Add(stopAfterStageLabel);
        body.Children.Add(BuildZenithStarCatchStageSelector());
        WpfSettingsUi.AddSettingRow(body, Localize("Catch speed"), speedRow);

        // Seed Filtering
        autoCreateSeedFilteringBox = WpfSettingsUi.CreateToggleSwitch(ac.EnableSeedFiltering);
        autoCreateSeedFilteringBox.Checked += (_, _) => UpdateFilterAvailability();
        autoCreateSeedFilteringBox.Unchecked += (_, _) => UpdateFilterAvailability();

        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("Seed Filtering")));
        WpfSettingsUi.AddSettingRow(body, Localize("Enabled"), autoCreateSeedFilteringBox);
        foreach (var field in SeedFilterRow.Create(ac)) SeedFilterRows.Children.Add(BuildSeedFilterRow(field));
        body.Children.Add(SeedFilterRows);

        // Background world pool
        autoCreateWorldPoolBox = WpfSettingsUi.CreateToggleSwitch(ac.EnableWorldPool);
        autoCreateWorldPoolBox.Checked += (_, _) => UpdateWorldPoolAvailability();
        autoCreateWorldPoolBox.Unchecked += (_, _) => UpdateWorldPoolAvailability();
        autoCreateWorldPoolTargetBox = WpfSettingsUi.CreateNumberBox(ac.WorldPoolTargetCount,
            WorldPoolCapacity.Minimum, WorldPoolCapacity.Maximum);

        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("Background world generation")));
        WpfSettingsUi.AddSettingRow(body, Localize("Background world pool"), autoCreateWorldPoolBox);
        WpfSettingsUi.AddSettingRow(body, Localize("World pool size"), autoCreateWorldPoolTargetBox);

        // Force keep all files
        autoCreatePreserveExistingSavesBox = WpfSettingsUi.CreateToggleSwitch(ac.PreserveExistingSaves);
        body.Children.Add(WpfSettingsUi.CreateSubHeader(Localize("Force keep all files")));
        WpfSettingsUi.AddSettingRow(
            body,
            Localize("Enabled"),
            autoCreatePreserveExistingSavesBox,
            isLast: true,
            description: Localize("When enabled, world creation will not delete any files. This can leave many worlds and players to clean up manually."));

        UpdateSpecialSeedAvailability();
        UpdateWorldPoolAvailability();
        UpdateFilterAvailability();
        parent.Children.Add(card);
    }

    private FrameworkElement BuildSpecialSeedSelector()
    {
        HashSet<string> selected = AutoCreateSpecialWorldSeed.ParseList(Draft.Automation.AutoCreate.SpecialSeeds)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        autoCreateSpecialSeedBoxes.Clear();

        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 6) };
        foreach (string seed in AutoCreateSpecialWorldSeed.All)
        {
            ToggleButton chip = WpfSettingsUi.CreateChipToggle(Localize(seed), selected.Contains(seed));
            chip.Margin = new Thickness(0, 0, 5, 5);
            void OnToggle(object s, RoutedEventArgs e)
            {
                if (string.Equals(seed, AutoCreateSpecialWorldSeed.Zenith, StringComparison.OrdinalIgnoreCase))
                {
                    UpdateSpecialSeedAvailability();
                }
                else
                {
                    UpdateFilterAvailability();
                }
            }

            chip.Checked += OnToggle;
            chip.Unchecked += OnToggle;
            autoCreateSpecialSeedBoxes[seed] = chip;
            grid.Children.Add(chip);
        }

        return grid;
    }

    private FrameworkElement BuildZenithStarCatchStageSelector()
    {
        string selectedStopStage = AutoCreateZenithStarCatchStage.Normalize(Draft.Automation.AutoCreate.ZenithStarCatchStopStage);
        autoCreateZenithStarCatchStageSlider = new DiscretePillSlider
        {
            Labels = AutoCreateZenithStarCatchStage.All.Select(Localize).ToArray(),
            FillFromStart = true,
            Margin = new Thickness(0, 0, 0, 4)
        };
        autoCreateZenithStarCatchStageSlider.SetSelectedIndexSilently(Array.IndexOf(AutoCreateZenithStarCatchStage.All, selectedStopStage));
        return autoCreateZenithStarCatchStageSlider;
    }

    private Grid BuildSeedFilterRow(SeedFilterRow field)
    {
        Grid row = WpfSettingsUi.CreateColumnGrid(
            new GridLength(ManagementDesign.FilterToggleWidth),
            new GridLength(ManagementDesign.FilterGap),
            new GridLength(1, GridUnitType.Star));
        row.Name = "FilterRow" + field.Id;
        row.Margin = new Thickness(0, 4, 0, 2);

        ToggleButton toggle = WpfSettingsUi.CreateChipToggle(Localize(field.Label), field.Selected);
        toggle.Name = "Filter" + field.Id;
        toggle.Checked += (_, _) => Select(true);
        toggle.Unchecked += (_, _) => Select(false);
        row.Children.Add(toggle);

        FrameworkElement? options = null;
        if (field.Levels.Count > 0)
        {
            var slider = new DiscretePillSlider
            {
                Name = "FilterLevel" + field.Id,
                Labels = field.Levels.Select(Localize).ToArray(),
                VerticalAlignment = VerticalAlignment.Center
            };
            slider.SetSelectedIndexSilently(field.LevelIndex);
            slider.SelectedIndexChanged += index =>
            {
                field.LevelIndex = index;
                UpdateFilterAvailability();
            };
            options = slider;
        }
        else if (field.Options.Count > 0)
        {
            var buttons = new UniformGrid { Columns = field.Options.Count };
            foreach (var (bit, label) in field.Options)
            {
                var chip = WpfSettingsUi.CreateChipToggle(Localize(label), (field.Mask & bit) != 0);
                chip.Name = "FilterOption" + field.Id + bit;
                chip.Tag = bit;
                if (buttons.Children.Count < field.Options.Count - 1) chip.Margin = new Thickness(0, 0, 5, 0);
                chip.Checked += (_, _) => SetOption(bit, true);
                chip.Unchecked += (_, _) => SetOption(bit, false);
                buttons.Children.Add(chip);
            }
            options = buttons;
        }
        if (options is not null)
        {
            Grid.SetColumn(options, 2);
            row.Children.Add(options);
        }
        filterRows.Add((field, row, options));
        return row;

        void Select(bool selected)
        {
            field.Selected = selected;
            UpdateFilterAvailability();
        }

        void SetOption(int bit, bool enabled)
        {
            field.SetOption(bit, enabled);
            UpdateFilterAvailability();
        }
    }

    private void BuildLoadWorldCard(StackPanel parent)
    {
        practiceSlotControls.Clear();
        var card = WpfSettingsUi.CreateCard(
            Localize("Load World"),
            out StackPanel body,
            subtitle: Localize("Load World copies the selected player and/or world files to Terraria's save folder, then opens Single Player."));

        body.Children.Add(WpfSettingsUi.CreateNoticeBanner(
            Localize("Do not choose players or worlds in the default save location."),
            isWarning: true));

        Grid headerGrid = CreatePracticeSlotGrid();
        TextBlock hName = WpfSettingsUi.CreateTableHeaderText(Localize("Name"), TextAlignment.Center);
        hName.Margin = new Thickness(0, 0, 6, 0);
        TextBlock hPlayer = WpfSettingsUi.CreateTableHeaderText(Localize("Player file"), TextAlignment.Center);
        hPlayer.Margin = new Thickness(0, 0, 8, 0);
        TextBlock hWorld = WpfSettingsUi.CreateTableHeaderText(Localize("World file"), TextAlignment.Center);
        Grid.SetColumn(hName, 1);
        Grid.SetColumn(hPlayer, 2);
        Grid.SetColumnSpan(hPlayer, 2);
        Grid.SetColumn(hWorld, 4);
        Grid.SetColumnSpan(hWorld, 2);
        headerGrid.Children.Add(hName);
        headerGrid.Children.Add(hPlayer);
        headerGrid.Children.Add(hWorld);
        body.Children.Add(WpfSettingsUi.CreateTableHeaderContainer(headerGrid));

        IReadOnlyList<PracticeWorldSlot> slots = Draft.PracticeWorlds.Slots;
        for (int i = 0; i < PracticeWorldSettings.SlotCount; i++)
        {
            PracticeWorldSlot slot = i < slots.Count ? slots[i] : new PracticeWorldSlot();
            body.Children.Add(CreatePracticeSlotRow(i, slot, isLast: i == PracticeWorldSettings.SlotCount - 1));
        }

        parent.Children.Add(card);
    }

    private static Grid CreatePracticeSlotGrid()
    {
        return WpfSettingsUi.CreateColumnGrid(
            new GridLength(30),
            new GridLength(136),
            new GridLength(1, GridUnitType.Star),
            GridLength.Auto,
            new GridLength(1, GridUnitType.Star),
            GridLength.Auto);
    }

    private Border CreatePracticeSlotRow(int index, PracticeWorldSlot slot, bool isLast)
    {
        Grid grid = CreatePracticeSlotGrid();

        var keycap = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = WpfHorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        keycap.SetResourceReference(Border.BackgroundProperty, "SurfaceRaisedBrush");
        keycap.SetResourceReference(Border.BorderBrushProperty, "ControlElevationBorderBrush");
        var keyText = new TextBlock
        {
            Text = index == 9 ? "0" : (index + 1).ToString(CultureInfo.InvariantCulture),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        keyText.SetResourceReference(TextBlock.FontFamilyProperty, "MonoFontFamily");
        keyText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        keycap.Child = keyText;

        WpfTextBox nameBox = WpfSettingsUi.CreateTextBox(slot.Name);
        nameBox.Margin = new Thickness(0, 0, 6, 0);

        WpfTextBox playerBox = WpfSettingsUi.CreateTextBox(slot.PlayerFilePath);
        playerBox.Margin = new Thickness(0, 0, 5, 0);

        WpfButton playerBrowse = WpfSettingsUi.CreateButton(Localize("Browse"), minWidth: 58);
        playerBrowse.Margin = new Thickness(0, 0, 8, 0);
        playerBrowse.Click += (_, _) => Dialogs.PickFile(playerBox, "Choose player file", "Terraria player|*.plr|All files|*.*");

        WpfTextBox worldBox = WpfSettingsUi.CreateTextBox(slot.WorldFilePath);
        worldBox.Margin = new Thickness(0, 0, 5, 0);

        WpfButton worldBrowse = WpfSettingsUi.CreateButton(Localize("Browse"), minWidth: 58);
        worldBrowse.Click += (_, _) => Dialogs.PickFile(worldBox, "Choose world file", "Terraria world|*.wld|All files|*.*");

        Grid.SetColumn(keycap, 0);
        Grid.SetColumn(nameBox, 1);
        Grid.SetColumn(playerBox, 2);
        Grid.SetColumn(playerBrowse, 3);
        Grid.SetColumn(worldBox, 4);
        Grid.SetColumn(worldBrowse, 5);
        grid.Children.Add(keycap);
        grid.Children.Add(nameBox);
        grid.Children.Add(playerBox);
        grid.Children.Add(playerBrowse);
        grid.Children.Add(worldBox);
        grid.Children.Add(worldBrowse);

        practiceSlotControls.Add(new PracticeSlotControls(nameBox, playerBox, worldBox));
        return WpfSettingsUi.CreateTableRowContainer(grid, showBottomBorder: !isLast);
    }

    private void BuildDelaysCard(StackPanel parent)
    {
        AutoCreateWorldSettings ac = Draft.Automation.AutoCreate;
        autoCreateWindowActivationDelayBox = WpfSettingsUi.CreateNumberBox(ac.WindowActivationDelayMilliseconds, 0, 5000);
        autoCreateClickFocusDelayBox = WpfSettingsUi.CreateNumberBox(ac.ClickFocusDelayMilliseconds, 0, 5000);
        autoCreateInputPressDurationBox = WpfSettingsUi.CreateNumberBox(ac.InputPressDurationMilliseconds, 1, 5000);
        autoCreateShortActionDelayBox = WpfSettingsUi.CreateNumberBox(ac.ShortActionDelayMilliseconds, 0, 5000);
        autoCreateMenuActionDelayBox = WpfSettingsUi.CreateNumberBox(ac.MenuActionDelayMilliseconds, 0, 5000);

        var card = WpfSettingsUi.CreateCard(Localize("Delays (for Terraria 1.4.4)"), out StackPanel body);
        WpfSettingsUi.AddSettingRow(body, Localize("Initial wait ms"), autoCreateWindowActivationDelayBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Pre-click wait ms"), autoCreateClickFocusDelayBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Mouse / key duration ms"), autoCreateInputPressDurationBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Adjacent operation delay ms"), autoCreateShortActionDelayBox);
        WpfSettingsUi.AddSettingRow(body, Localize("Cross-menu operation delay ms"), autoCreateMenuActionDelayBox, isLast: true);
        parent.Children.Add(card);
    }

    private void UpdateSpecialSeedAvailability()
    {
        bool zenithSelected = autoCreateSpecialSeedBoxes.TryGetValue(AutoCreateSpecialWorldSeed.Zenith, out ToggleButton? zenithBox) &&
            zenithBox.IsChecked == true;

        foreach ((string seed, ToggleButton button) in autoCreateSpecialSeedBoxes)
        {
            if (AutoCreateSpecialWorldSeed.IsZenithDependency(seed))
            {
                if (zenithSelected)
                {
                    button.IsChecked = false;
                }

                button.IsEnabled = !zenithSelected;
            }
        }

        UpdateZenithStarCatchAvailability();
        UpdateFilterAvailability();
    }

    private void UpdateFilterAvailability()
    {
        var settings = new AutoCreateWorldSettings
        {
            SpecialSeeds = string.Join("|", autoCreateSpecialSeedBoxes.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key)),
            SecretSeeds = autoCreateSecretSeedsBox.Text,
            FixedSeed = autoCreateFixedSeedBox.Text,
            WorldSize = GetSelectedOption(autoCreateWorldSizeBox, AutoCreateWorldSize.Small),
            WorldEvil = GetSelectedOption(autoCreateWorldEvilBox, AutoCreateWorldEvil.Crimson),
            EnableSeedFiltering = autoCreateSeedFilteringBox.IsChecked == true
        };
        foreach (var (field, _, _) in filterRows) field.ApplyTo(settings);
        foreach (var (field, row, options) in filterRows)
        {
            row.IsEnabled = field.Available(settings);
            if (options is not null) options.IsEnabled = field.Selected;
        }
        autoCreateSkipAdvancedSeedMenuBox.IsEnabled = AutoCreateSeedMenuPolicy.CanSkip(settings);
    }

    private string GetSelectedZenithStarCatchStopStage() =>
        AutoCreateZenithStarCatchStage.All[autoCreateZenithStarCatchStageSlider.SelectedIndex];

    private void UpdateZenithStarCatchAvailability()
    {
        bool zenithSelected = autoCreateSpecialSeedBoxes.TryGetValue(AutoCreateSpecialWorldSeed.Zenith, out ToggleButton? zenithBox) &&
            zenithBox.IsChecked == true;

        autoCreateZenithStarCatchBox.IsEnabled = zenithSelected;
        bool enabled = zenithSelected && autoCreateZenithStarCatchBox.IsChecked == true;
        autoCreateZenithStarCatchStageSlider.IsEnabled = enabled;

        WpfSettingsUi.SetSliderEnabled(autoCreateZenithStarCatchSpeedBar, autoCreateZenithStarCatchSpeedValueLabel, enabled);
    }

    private void UpdateWorldPoolAvailability()
    {
        autoCreateWorldPoolTargetBox.IsEnabled = autoCreateWorldPoolBox.IsChecked == true;
    }

    private void UpdateZenithStarCatchSpeedLabel()
    {
        autoCreateZenithStarCatchSpeedValueLabel.Text = AutoCreateZenithStarCatchSpeed.FormatMultiplier(
            (int)Math.Round(autoCreateZenithStarCatchSpeedBar.Value));
    }

    private WpfComboBox CreateOptionBox(IEnumerable<string> options, string selected, double width)
    {
        WpfComboBox comboBox = WpfSettingsUi.CreateComboBox(width);
        foreach (string option in options)
        {
            comboBox.Items.Add(new LocalizedOption(option, Localize(option)));
        }

        comboBox.SelectedItem = comboBox.Items
            .Cast<LocalizedOption>()
            .FirstOrDefault(o => string.Equals(o.Value, selected, StringComparison.OrdinalIgnoreCase));
        if (comboBox.SelectedIndex < 0 && comboBox.Items.Count > 0)
        {
            comboBox.SelectedIndex = 0;
        }

        return comboBox;
    }

    private static string GetSelectedOption(WpfComboBox comboBox, string fallback)
    {
        return comboBox.SelectedItem switch
        {
            LocalizedOption option => option.Value,
            string value => value,
            _ => fallback
        };
    }

    internal sealed record PracticeSlotControls(
        WpfTextBox NameBox,
        WpfTextBox PlayerFilePathBox,
        WpfTextBox WorldFilePathBox);

    private sealed record LocalizedOption(string Value, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }
}
