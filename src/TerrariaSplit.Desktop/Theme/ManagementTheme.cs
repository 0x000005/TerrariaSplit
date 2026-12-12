using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using TerrariaSplit.Presentation.Theme;

namespace TerrariaSplit.Desktop.Theme;

public static class ManagementTheme
{
    private static readonly IReadOnlyDictionary<string, IBrush> Brushes = ManagementDesign.Palette
        .ToDictionary(pair => pair.Name, pair => (IBrush)new ImmutableSolidColorBrush(Color.Parse(pair.Argb)));

    internal static IBrush Brush(string name) => Brushes[name];

    public static void Install(Avalonia.Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Dark;
        app.Styles.Add(new FluentTheme { DensityStyle = DensityStyle.Compact });
        foreach (var (name, value) in ManagementDesign.CompactMetrics) app.Resources[name] = value;
        foreach (var (name, brush) in Brushes) app.Resources[name + "Brush"] = brush;
        app.Resources["CheckBoxCheckBackgroundFillCheckedDisabled"] = Brush("DisabledSelected");
        app.Resources["CheckBoxCheckBackgroundFillUncheckedDisabled"] = Brush("DisabledTrack");
        app.Resources["CheckBoxCheckBackgroundStrokeCheckedDisabled"] = Brush("DisabledFill");
        app.Resources["CheckBoxCheckBackgroundStrokeUncheckedDisabled"] = Brush("DisabledFill");
        app.Resources["CheckBoxCheckGlyphForegroundCheckedDisabled"] = Brush("DisabledText");
        app.Resources["CheckBoxCheckGlyphForegroundIndeterminateDisabled"] = Brush("DisabledText");
        app.Resources["ComboBoxForegroundDisabled"] = Brush("DisabledText");
        app.Resources["ComboBoxDropDownGlyphForegroundDisabled"] = Brush("DisabledText");
        app.Resources["TextControlForegroundDisabled"] = Brush("DisabledText");
        app.Resources["SliderTrackFillDisabled"] = Brush("DisabledFill");
        app.Resources["SliderTrackValueFillDisabled"] = Brush("DisabledSelected");
        app.Resources["SliderThumbBackgroundDisabled"] = Brush("DisabledText");
        app.Resources["ControlCornerRadius"] = new CornerRadius(ManagementDesign.ControlCornerRadius);
        app.Resources["CardCornerRadius"] = new CornerRadius(ManagementDesign.CardCornerRadius);
        app.Resources["CardPadding"] = new Thickness(ManagementDesign.CardPaddingX, ManagementDesign.CardPaddingY);
        app.Resources["SystemAccentColor"] = Color.Parse(ManagementDesign.Palette.Single(x => x.Name == "Accent").Argb);
        var source = new Uri("avares://TerrariaSplit.Desktop/Theme/Management.axaml");
        app.Styles.Add(new StyleInclude(source) { Source = source });
    }
}
