using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TerrariaSplit.Desktop.Management;

internal sealed class ManagementComboBox : ComboBox
{
    protected override Type StyleKeyOverride => typeof(ComboBox);

    protected override void OnPointerWheelChanged(Avalonia.Input.PointerWheelEventArgs e)
    {
        // A collapsed combo must let the containing page handle scrolling, even when focused.
        if (IsDropDownOpen) base.OnPointerWheelChanged(e);
    }
}

internal static class ManagementUi
{
    public static readonly IBrush Muted = ManagementTheme.Brush("TextSecondary");
    public static readonly IBrush Accent = ManagementTheme.Brush("Accent");
    public static readonly IBrush Warning = ManagementTheme.Brush("Warning");
    public static readonly IBrush Surface = ManagementTheme.Brush("Surface");
    public static readonly IBrush Divider = ManagementTheme.Brush("Border");
    public static readonly IBrush DisabledSelected = ManagementTheme.Brush("DisabledSelected");

    public static TextBlock Text(string value, double size = ManagementDesign.FontSizeBody, IBrush? brush = null) => new()
    {
        Text = value,
        FontSize = size,
        Foreground = brush ?? Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };

    public static TextBlock SliderReadout(string value) => new()
    {
        Text = value, VerticalAlignment = VerticalAlignment.Center, Classes = { "slider-readout" }
    };

    public static StackPanel Stack(params Control[] children)
    {
        var panel = new StackPanel { Spacing = ManagementDesign.SectionGap };
        foreach (Control child in children) panel.Children.Add(child);
        return panel;
    }

    public static StackPanel Actions(params Control[] children)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (Control child in children) panel.Children.Add(child);
        return panel;
    }

    public static Button Button(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    public static Grid Row(string label, Control control, string columns = "*,220")
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = 12,
            MinHeight = ManagementDesign.SettingRowHeight, Classes = { "setting" }
        };
        row.Children.Add(Text(label));
        control.VerticalAlignment = VerticalAlignment.Center;
        if (control is NumericUpDown number && double.IsNaN(number.Width))
            number.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    public static TextBlock Heading(string label) => new()
    {
        Text = label, Classes = { "section" }, TextWrapping = TextWrapping.Wrap
    };

    public static TextBlock Subheading(string label) => new()
    {
        Text = label, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 2)
    };

    public static Border Card(Control content)
    {
        if (content is StackPanel { Orientation: Orientation.Vertical } panel)
        {
            panel.Spacing = 0;
            foreach (var child in panel.Children)
            {
                if (child is not Grid row || !row.Classes.Contains("setting")) continue;
                if (child == panel.Children[^1]) continue;
                var separator = new Border
                {
                    Height = 1, Background = Divider, VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false
                };
                Grid.SetColumnSpan(separator, row.ColumnDefinitions.Count);
                row.Children.Add(separator);
            }
        }
        return new Border { Classes = { "card" }, Child = content };
    }

    public static ScrollViewer Scroll(Control content) => new()
    {
        Content = content,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
    };

    public static CheckBox Toggle(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value, Classes = { "switch" }, HorizontalAlignment = HorizontalAlignment.Right };
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    public static CheckBox Check(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value, HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 0 };
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    public static NumericUpDown Number(int value, int minimum, int maximum, Action<int> changed)
    {
        var box = new NumericUpDown
        {
            Value = value, Minimum = minimum, Maximum = maximum, Increment = 1, FormatString = "0",
            MinWidth = 104, ShowButtonSpinner = false, AllowSpin = false, FontFamily = new FontFamily("monospace"),
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        box.ValueChanged += (_, _) => changed((int)(box.Value ?? value));
        return box;
    }

    public static TextBox Input(string value, Action<string> changed)
    {
        var box = new TextBox { Text = value };
        box.TextChanged += (_, _) => changed(box.Text ?? string.Empty);
        return box;
    }

    public static ComboBox Choice(IEnumerable<string> choices, string selected, Action<string> changed, Func<string, string>? label = null)
    {
        ChoiceOption[] options = choices.Select(value => new ChoiceOption(value, label?.Invoke(value) ?? value)).ToArray();
        var box = new ManagementComboBox { ItemsSource = options, SelectedItem = options.FirstOrDefault(option => option.Value == selected), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ChoiceOption option) changed(option.Value); };
        return box;
    }

    private sealed record ChoiceOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}
