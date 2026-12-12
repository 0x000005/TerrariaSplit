using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Localization;

namespace TerrariaSplit.Desktop.Management;

public sealed partial class SettingsWindow
{
    private Control BuildEffectsPage()
    {
        OverlaySettings overlay = draft.Overlay;
        RouteGroup[] groups = SplitRouteGroups.Build(draft).ToArray();
        var outlinePreview = new AppearancePreview(draft, AppearancePreviewKind.Outline) { Name = "CompletionOutlinePreview" };
        var bestSegmentPreview = new AppearancePreview(draft, AppearancePreviewKind.BestSegment) { Name = "BestSegmentHighlightPreview" };
        void SelectPreviewGroup(string key)
        {
            outlinePreview.OutlineStyle = overlay.SplitCompletionOutlineSplitStyles.GetValueOrDefault(key, SplitCompletionOutlineStyles.Rainbow);
            bestSegmentPreview.BestSegmentStyle = overlay.SegmentBestDeltaHighlightStyles.GetValueOrDefault(key, SegmentBestDeltaHighlightStyles.Aurora);
            outlinePreview.InvalidateVisual();
            bestSegmentPreview.InvalidateVisual();
        }
        if (groups.Length > 0) SelectPreviewGroup(groups[0].Key);
        var availability = new List<(Control Control, Func<bool> Enabled)>();
        void RefreshAvailability()
        {
            foreach ((Control control, Func<bool> enabled) in availability) control.IsEnabled = enabled();
        }
        Control Dependent(Control control, Func<bool> enabled)
        {
            availability.Add((control, enabled));
            return control;
        }
        Control Feature(string label, bool value, Action<bool> changed) => Bool(label, value, enabled =>
        {
            changed(enabled);
            RefreshAvailability();
        });
        bool AnyGradient() => overlay.EnableDeltaGradientColor ||
            overlay.EnableCurrentDeltaGradientColor || overlay.EnableTimerGradientColor;
        ComboBox gradientCurve = ManagementUi.Choice(
            DeltaGradientCurves.Ids, overlay.DeltaGradientCurve,
            value => overlay.DeltaGradientCurve = value,
            value => Localizer.Get(DeltaGradientCurves.GetDisplayName(value), draft));
        ComboBox animationPosition = ManagementUi.Choice(
            [SplitCompletionAnimationHorizontalPositions.MainTimer, SplitCompletionAnimationHorizontalPositions.SplitTimer],
            overlay.SplitCompletionAnimationHorizontalPosition,
            value => overlay.SplitCompletionAnimationHorizontalPosition = value,
            value => value == SplitCompletionAnimationHorizontalPositions.SplitTimer
                ? T("Align with split timer") : T("Align with main timer"));
        var styles = new SettingsTable("*,1.6*,58,58,82,82,82", T("Section"), T("Font family"),
            T("Bold"), T("Italic"), T("Opacity %"), T("Shadow %"), T("Outline %"));
        var comparisons = new SettingsTable("*,230,230", T("Group"), T("Compare cumulative time"), T("Compare segment time"));
        var outlines = new SettingsTable("*,230,230", T("Group"), T("Cumulative outline"), T("Segment outline"));
        var highlights = new SettingsTable("*,230", T("Group"), T("Segment Best Highlight"));
        var page = ManagementUi.Stack(
            ManagementUi.Card(ManagementUi.Stack(
                ManagementUi.Heading(T("Light icons when current stage completed")),
                Feature(T("Enabled"), overlay.EnableDefeatedBossIconLighting, value => overlay.EnableDefeatedBossIconLighting = value),
                Dependent(Percent(T("Unlit grayscale %"), overlay.UndefeatedIconGrayscalePercent,
                    value => overlay.UndefeatedIconGrayscalePercent = value), () => overlay.EnableDefeatedBossIconLighting),
                Dependent(Percent(T("Unlit brightness %"), overlay.UndefeatedIconBrightnessPercent,
                    value => overlay.UndefeatedIconBrightnessPercent = value), () => overlay.EnableDefeatedBossIconLighting),
                Dependent(Percent(T("Current stage icon grayscale weaken %"), overlay.CurrentBossIconGrayscaleWeakenPercent,
                    value => overlay.CurrentBossIconGrayscaleWeakenPercent = value), () => overlay.EnableDefeatedBossIconLighting),
                Dependent(Percent(T("Current stage icon brightness boost %"), overlay.CurrentBossIconBrightnessBoostPercent,
                    value => overlay.CurrentBossIconBrightnessBoostPercent = value), () => overlay.EnableDefeatedBossIconLighting))),
            ManagementUi.Card(ManagementUi.Stack(
                ManagementUi.Heading(T("Highlight current stage")),
                Feature(T("Enabled"), overlay.ShowCurrentSplitHighlight, value => overlay.ShowCurrentSplitHighlight = value),
                Dependent(ManagementUi.Row(T("Scale %"),
                    ManagementUi.Number(overlay.CurrentSplitHighlightScalePercent, 100, 140,
                        value => overlay.CurrentSplitHighlightScalePercent = value)), () => overlay.ShowCurrentSplitHighlight),
                Dependent(Percent(T("Depth strength %"), overlay.CurrentSplitDepthStrengthPercent,
                    value => overlay.CurrentSplitDepthStrengthPercent = value), () => overlay.ShowCurrentSplitHighlight))),
            ManagementUi.Card(ManagementUi.Stack(
                ManagementUi.Heading(T("Delta time gradient")),
                Feature(T("Enabled (Historical delta)"), overlay.EnableDeltaGradientColor, value => overlay.EnableDeltaGradientColor = value),
                Feature(T("Enabled (Current delta)"), overlay.EnableCurrentDeltaGradientColor, value => overlay.EnableCurrentDeltaGradientColor = value),
                Feature(T("Enabled (Main timer)"), overlay.EnableTimerGradientColor, value => overlay.EnableTimerGradientColor = value),
                Dependent(ManagementUi.Row(T("Threshold time"),
                    ManagementUi.Number(overlay.DeltaGradientThresholdSeconds, 1, 3600,
                        value => overlay.DeltaGradientThresholdSeconds = value)), AnyGradient),
                Dependent(ManagementUi.Row(T("Gradient mode"), gradientCurve), AnyGradient),
                new AppearancePreview(draft, AppearancePreviewKind.Gradient) { Name = "DeltaGradientPreview" })),
            ManagementUi.Card(ManagementUi.Stack(
                ManagementUi.Heading(T("Main stage completion animation")),
                Feature(T("Enabled"), overlay.ShowSplitCompletionAnimation, value => overlay.ShowSplitCompletionAnimation = value),
                Dependent(ManagementUi.Row(T("Animation duration seconds"),
                    DecimalNumber((decimal)overlay.SplitCompletionAnimationDurationSeconds, 2, 20, 0.1m,
                        value => overlay.SplitCompletionAnimationDurationSeconds = (float)value)), () => overlay.ShowSplitCompletionAnimation),
                Dependent(ManagementUi.Row(T("Animation horizontal position"), animationPosition), () => overlay.ShowSplitCompletionAnimation),
                Dependent(styles, () => overlay.ShowSplitCompletionAnimation),
                ManagementUi.Heading(T("Show comparison with reference time")),
                Dependent(comparisons, () => overlay.ShowSplitCompletionAnimation),
                ManagementUi.Heading(T("Outline when faster than reference")),
                Dependent(outlines, () => overlay.ShowSplitCompletionAnimation), outlinePreview)),
            ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Highlight best segment")),
                Feature(T("Enabled"), overlay.ShowSegmentBestDeltaHighlight, value => overlay.ShowSegmentBestDeltaHighlight = value),
                Dependent(highlights, () => overlay.ShowSegmentBestDeltaHighlight), bestSegmentPreview)));

        (string Name, SplitCompletionTextStyle Style)[] textStyles =
        [
            (T("Time"), overlay.SplitCompletionText.Time),
            (T("Hint text"), overlay.SplitCompletionText.Hint),
            (T("Delta"), overlay.SplitCompletionText.Delta)
        ];
        foreach ((string name, SplitCompletionTextStyle style) in textStyles)
        {
            styles.AddRow(ManagementUi.Text(name), FontInput(style.FontFamily, value => style.FontFamily = value),
                ManagementUi.Check(style.Bold, value => style.Bold = value),
                ManagementUi.Check(style.Italic, value => style.Italic = value),
                ManagementUi.Number(style.OpacityPercent, 0, 100, value => style.OpacityPercent = value),
                ManagementUi.Number(style.ShadowPercent, 0, 100, value => style.ShadowPercent = value),
                ManagementUi.Number(style.OutlineThicknessPercent, 0, 100, value => style.OutlineThicknessPercent = value));
        }
        foreach (RouteGroup group in groups)
        {
            string key = group.Key;
            ComboBox cumulativeOutline = ManagementUi.Choice(
                SplitCompletionOutlineStyles.Ids,
                overlay.SplitCompletionOutlineSplitStyles.GetValueOrDefault(key, SplitCompletionOutlineStyles.Rainbow),
                value =>
                {
                    overlay.SplitCompletionOutlineSplitStyles[key] = value;
                    SelectPreviewGroup(key);
                },
                value => Localizer.Get(SplitCompletionOutlineStyles.GetDisplayName(value), draft));
            ComboBox segmentOutline = ManagementUi.Choice(
                SplitCompletionOutlineStyles.Ids,
                overlay.SplitCompletionOutlineSegmentStyles.GetValueOrDefault(key, SplitCompletionOutlineStyles.Rainbow),
                value =>
                {
                    overlay.SplitCompletionOutlineSegmentStyles[key] = value;
                    SelectPreviewGroup(key);
                    outlinePreview.OutlineStyle = value;
                },
                value => Localizer.Get(SplitCompletionOutlineStyles.GetDisplayName(value), draft));
            ComboBox bestHighlight = ManagementUi.Choice(
                SegmentBestDeltaHighlightStyles.Ids,
                overlay.SegmentBestDeltaHighlightStyles.GetValueOrDefault(key, SegmentBestDeltaHighlightStyles.Aurora),
                value =>
                {
                    overlay.SegmentBestDeltaHighlightStyles[key] = value;
                    SelectPreviewGroup(key);
                },
                value => Localizer.Get(SegmentBestDeltaHighlightStyles.GetDisplayName(value), draft));
            string label = group.DisplayName;
            comparisons.AddRow(ManagementUi.Text(label),
                ManagementUi.Check(overlay.SplitCompletionSplitComparisons.GetValueOrDefault(key, true),
                    value => { overlay.SplitCompletionSplitComparisons[key] = value; SelectPreviewGroup(key); }),
                ManagementUi.Check(overlay.SplitCompletionSegmentComparisons.GetValueOrDefault(key, true),
                    value => { overlay.SplitCompletionSegmentComparisons[key] = value; SelectPreviewGroup(key); }));
            outlines.AddRow(ManagementUi.Text(label), cumulativeOutline, segmentOutline);
            highlights.AddRow(ManagementUi.Text(label), bestHighlight);
        }
        RefreshAvailability();
        return ManagementUi.Scroll(page);
    }

    private Control BuildAutomationPage()
    {
        var scroll = ManagementUi.Scroll(new AutomationSettingsEditor(draft, PathInput, OpenSaveDirectory));
        // Let the seed buttons wrap instead of measuring the entire page at their combined width.
        scroll.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        return scroll;
    }

    private async Task OpenSaveDirectory(bool backup)
    {
        try
        {
            string folder = await Task.Run(() => prepareSaveFolder(backup));
            if (IsVisible) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            string message = backup ? "Could not open backup folder." : "Could not open save folder.";
            AppLog.Failure("SaveFiles", "saves.open.failed", message, ex.Message, ex);
            if (IsVisible) SetError(T(message));
        }
    }

    private Control BuildSoundsPage()
    {
        UiSoundSettings sounds = draft.Overlay.Sounds;
        RouteGroup? finalGroup = SplitRouteGroups.Build(draft).LastOrDefault();
        string finalName = finalGroup is null ? T("Final group") : finalGroup.DisplayName;
        var fields = TerrariaSplit.UI.Settings.SettingsDescriptors.Sounds;
        var body = new StackPanel();
        body.Children.Add(ManagementUi.Heading(T("Sounds")));
        for (int index = 0; index < fields.Count; index++)
        {
            var field = fields[index];
            string label = field.PrefixWithFinalGroupName ? finalName + T(": ") + T(field.Label) : T(field.Label);
            Control path = PathInput(field.GetValue(sounds), value => field.SetValue(sounds, value.Trim()),
                TerrariaSplit.UI.Settings.SoundFileTypes.Patterns);
            path.Name = "SoundPath" + index;
            body.Children.Add(ManagementUi.Row(label, path, "1.15*,1.2*"));
        }
        return ManagementUi.Scroll(ManagementUi.Stack(ManagementUi.Card(body)));
    }

    private Control BuildAboutPage()
    {
        Assembly assembly = typeof(SettingsWindow).Assembly;
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString() ?? string.Empty;
        var title = ManagementUi.Text("TerrariaSplit", 30);
        title.FontWeight = FontWeight.SemiBold;
        var versionLabel = ManagementUi.Text("v" + version, 15, ManagementUi.Muted);
        versionLabel.FontFamily = new FontFamily("monospace");
        versionLabel.VerticalAlignment = VerticalAlignment.Bottom;
        versionLabel.Margin = new Thickness(3, 0, 0, 4);
        versionLabel.FontWeight = FontWeight.SemiBold;
        var identity = ManagementUi.Actions(title, versionLabel);
        identity.HorizontalAlignment = HorizontalAlignment.Center;
        identity.Margin = new Thickness(0, 22);
        var page = ManagementUi.Stack(ManagementUi.Card(identity));
        if (requestShutdown is not null) page.Children.Add(BuildUpdateSection(requestShutdown));
        return ManagementUi.Scroll(page);
    }

    private Control Bool(string label, bool value, Action<bool> changed) => ManagementUi.Row(label, ManagementUi.Toggle(value, changed));
    private Control Percent(string label, int value, Action<int> changed) => ManagementUi.Row(label, ManagementUi.Number(value, 0, 100, changed));

    private static NumericUpDown DecimalNumber(decimal value, decimal minimum, decimal maximum, decimal increment, Action<decimal> changed)
    {
        var input = new NumericUpDown { Value = value, Minimum = minimum, Maximum = maximum, Increment = increment,
            FormatString = "0.#", ShowButtonSpinner = false, AllowSpin = false, MinWidth = 104,
            FontFamily = new FontFamily("monospace"), HorizontalContentAlignment = HorizontalAlignment.Center };
        input.ValueChanged += (_, _) => changed(input.Value ?? value);
        return input;
    }

    private ComboBox IntChoice(IEnumerable<int> values, int selected, Action<int> changed, Func<int, string>? label = null)
    {
        IntegerChoice[] choices = values.Select(value => new IntegerChoice(value, label?.Invoke(value) ?? value.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var box = new ManagementComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(choice => choice.Value == selected), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is IntegerChoice choice) changed(choice.Value); };
        return box;
    }

    private TextBox HotkeyInput(HotkeyField field)
    {
        void Change(string value)
        {
            bool firstBinding = HotkeyGesture.IsUnassigned(field.Read(draft.Hotkeys)) && !HotkeyGesture.IsUnassigned(value);
            field.Write(draft.Hotkeys, value);
            if (field.Action != HotkeyAction.CreateWorld || !firstBinding || !IsVisible) return;
            var warning = string.Format(T(HotkeyBindings.CreationWarning), HotkeyGesture.Parse(value)?.Format() ?? value);
            _ = DesktopDialogs.Message(T("Hotkey warning"), warning, T("OK")).ShowDialog(this);
        }
        var input = new HotkeyCaptureInput(field.Read(draft.Hotkeys), Change, T("None"));
        ToolTip.SetTip(input, T(HotkeyBindings.Instructions));
        return input;
    }

    private Control PathInput(string value, Action<string> changed, string[] patterns)
    {
        TextBox input = ManagementUi.Input(value, changed);
        input.MinWidth = 150;
        Button browse = ManagementUi.Button(T("Browse"), async () =>
        {
            try
            {
                IReadOnlyList<IStorageFile> selected = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType(T("Supported files")) { Patterns = patterns }, FilePickerFileTypes.All]
                });
                if (selected.FirstOrDefault()?.TryGetLocalPath() is string path) input.Text = path;
            }
            catch (Exception exception) { SetError(exception.Message); }
        });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        row.Children.Add(input);
        Grid.SetColumn(browse, 1);
        row.Children.Add(browse);
        return row;
    }

    private Control ColorInput(string propertyName, string initial, Action<string> changed)
    {
        var input = new ColorPickerInput(initial, changed, T)
        {
            Name = propertyName + "ColorInput"
        };
        return input;
    }

    private async Task ExportDiagnosticsAsync()
    {
        try
        {
            await DesktopDialogs.ExportDiagnosticsAsync(this);
        }
        catch (Exception exception) { SetError(exception.Message); }
    }

    private void OpenLink(string address)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Exception exception) { SetError(exception.Message); }
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception exception) { SetError(exception.Message); }
    }

    private sealed record IntegerChoice(int Value, string Label)
    {
        public override string ToString() => Label;
    }
}
