using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

public sealed partial class SettingsWindow
{
    private Control BuildDisplayPage()
    {
        var layout = draft.Overlay.Columns;
        var effects = draft.Overlay.TextEffects;
        var updates = new List<Action>();
        void Refresh() { foreach (var update in updates) update(); }

        void AddColumn(SettingsTable table, UiColumnDescriptor descriptor)
        {
            UiColumnSettings column = descriptor.GetValue(layout)!;
            var effect = descriptor.TextEffect;
            var show = ManagementUi.Check(column.Show, value => { column.Show = value; Refresh(); });
            var cells = new List<Control?> { ManagementUi.Text(T(descriptor.Label)), show };
            if (descriptor.ShowWidth) cells.AddRange([null, null]);
            int firstOption = cells.Count;
            cells.Add(descriptor.ShowFontFamily ? FontInput(column.FontFamily, value => column.FontFamily = value) : null);
            cells.Add(DecimalNumber((decimal)column.FontSize, 6, 96, 0.5m, value => column.FontSize = (float)value));
            cells.Add(descriptor.ShowBold ? ManagementUi.Check(column.Bold, value => column.Bold = value) : null);
            cells.Add(descriptor.ShowItalic ? ManagementUi.Check(column.Italic, value => column.Italic = value) : null);
            cells.Add(ManagementUi.Number(effect.GetOpacity(effects), 0, 100, value => effect.SetOpacity(effects, value)));
            cells.Add(effect.GetShadow is null ? null : ManagementUi.Number(effect.GetShadow(effects), 0, 100,
                value => effect.SetShadow!(effects, value)));
            cells.Add(effect.GetOutline is null ? null : ManagementUi.Number(effect.GetOutline(effects), 0, 100,
                value => effect.SetOutline!(effects, value)));
            table.AddRow(cells.ToArray());
            if (!descriptor.ShowWidth) return;
            updates.Add(() =>
            {
                foreach (var cell in cells.Skip(firstOption))
                    if (cell is not null) cell.IsEnabled = column.Show;
            });
        }

        var splits = SettingsTable.CreateStyles(T);
        foreach ((var primary, var attached) in UiColumnDescriptors.SharedWidthPairs)
        {
            int row = splits.RowDefinitions.Count;
            AddColumn(splits, primary);
            AddColumn(splits, attached);
            var width = ManagementUi.Number(UiColumnDescriptors.GetSharedWidth(layout, primary), 1, 1000,
                value => primary.GetValue(layout)!.Width = attached.GetValue(layout)!.Width = value);
            var alignment = ManagementUi.Choice(UiColumnAlignment.All, UiColumnDescriptors.GetSharedAlignment(layout, primary),
                value => UiColumnDescriptors.SetSharedAlignment(layout, primary, value), value => T(UiColumnAlignment.GetDisplayName(value)));
            splits.Place(width, row, 2, 2);
            splits.Place(alignment, row, 3, 2);
            NumericUpDown? gap = primary == UiColumnDescriptors.Icon
                ? ManagementUi.Number(layout.IconNameGap, 0, 1000, value => layout.IconNameGap = value)
                : primary == UiColumnDescriptors.Name
                    ? ManagementUi.Number(layout.NameTimeGap, 0, 1000, value => layout.NameTimeGap = value)
                    : primary == UiColumnDescriptors.Time
                        ? ManagementUi.Number(layout.TimeDeltaGap, 0, 1000, value => layout.TimeDeltaGap = value)
                        : null;
            if (gap is not null) splits.AddRow(ManagementUi.Text(T("Spacing"), ManagementDesign.FontSizeSub, ManagementUi.Muted), null, gap);
            updates.Add(() =>
            {
                bool visible = primary.GetValue(layout)!.Show || attached.GetValue(layout)!.Show;
                alignment.IsEnabled = width.IsEnabled = visible;
                if (gap is not null) gap.IsEnabled = visible;
            });
        }

        var timer = SettingsTable.CreateStyles(T, timer: true);
        foreach (var column in UiColumnDescriptors.TimerDisplay) AddColumn(timer, column);
        Refresh();
        var overlay = draft.Overlay;
        var early = ManagementUi.Number(overlay.EarlyDeltaTimeSeconds, 0, 3600, value => overlay.EarlyDeltaTimeSeconds = value);
        early.IsEnabled = overlay.ShowEarlyDeltaTime;
        var page = ManagementUi.Stack(
            ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Split display")), splits)),
            ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Main timer")), timer,
                ManagementUi.Row(T("Offset X"), ManagementUi.Number(layout.TimerOffsetX, -2000, 2000, value => layout.TimerOffsetX = value)),
                ManagementUi.Row(T("Offset Y"), ManagementUi.Number(layout.TimerOffsetY, -2000, 2000, value => layout.TimerOffsetY = value)))),
            BuildGroupDisplaySettings(),
            ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Delta time")),
                Bool(T("Early delta time"), overlay.ShowEarlyDeltaTime, value => early.IsEnabled = overlay.ShowEarlyDeltaTime = value),
                ManagementUi.Row(T("Show when within seconds"), early),
                Bool(T("Dynamic delta time units"), overlay.EnableDynamicDeltaTimeUnits, value => overlay.EnableDynamicDeltaTimeUnits = value))));
        return ManagementUi.Scroll(page);
    }

    private static readonly Lazy<string[]> InstalledFonts = new(() =>
        FontManager.Current.SystemFonts.Select(font => font.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray());

    internal static ComboBox FontInput(string current, Action<string> set)
    {
        var fonts = InstalledFonts.Value;
        string selected = fonts.FirstOrDefault(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase)) ?? current;
        var field = new ManagementComboBox
        {
            ItemsSource = fonts.Contains(selected) ? fonts : fonts.Prepend(selected).ToArray(),
            SelectedItem = selected, HorizontalAlignment = HorizontalAlignment.Stretch,
            MinWidth = 0
        };
        field.SelectionChanged += (_, _) => { if (field.SelectedItem is string family) set(family); };
        return field;
    }

    private Control BuildColorsPage()
    {
        var colors = draft.Overlay.Colors;
        Control TextTable(string key, IReadOnlyList<TextColorDescriptor> descriptors)
        {
            var table = new SettingsTable("*,154,154,154", T("Text type"), T("Text"), T("Outline"), T("Shadow"));
            foreach (var d in descriptors)
                table.AddRow(ManagementUi.Text(T(d.Label)),
                    ColorInput(d.TextKey, d.GetText(colors), v => d.SetText(colors, v)),
                    ColorInput(d.OutlineKey, d.GetOutline(colors), v => d.SetOutline(colors, v)),
                    ColorInput(d.ShadowKey, d.GetShadow(colors), v => d.SetShadow(colors, v)));
            return ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T(key)), table));
        }
        Control IconColor(string property)
        {
            var d = SettingsDescriptors.IconColors.Single(x => x.Key == property);
            return ColorInput(d.Key, d.GetValue(colors), v => d.SetValue(colors, v));
        }
        var icons = new SettingsTable("*,154,154", T("Icon type"), T("Outline"), T("Shadow"));
        icons.AddRow(ManagementUi.Text(T("Icon")), IconColor(nameof(UiColorSettings.IconOutline)), IconColor(nameof(UiColorSettings.IconShadow)));
        return ManagementUi.Scroll(ManagementUi.Stack(TextTable("UI Colors", SettingsDescriptors.TextColors),
            ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Icon Colors")), icons)),
            TextTable("Animation Colors", SettingsDescriptors.AnimationColors)));
    }
}
