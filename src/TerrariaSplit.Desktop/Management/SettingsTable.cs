using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TerrariaSplit.Desktop.Management;

internal sealed class SettingsTable : Grid
{
    internal static SettingsTable CreateStyles(Func<string, string> localize, bool timer = false) =>
        new(timer ? "1.25*,43,1.6*,60,40,40,65,65,65" : "1.25*,43,55,135,1.4*,54,40,40,67,67,67",
            UI.Settings.ColumnStyleTable.Headers(localize, timer));

    public SettingsTable(string columns, params string[] headers)
    {
        ColumnDefinitions = new ColumnDefinitions(columns);
        ColumnSpacing = 7;
        AddRow(headers.Select((text, index) => (Control)new TextBlock
        {
            Text = text, FontSize = ManagementDesign.FontSizeSub, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, TextAlignment = index == 0 ? TextAlignment.Left : TextAlignment.Center,
            Foreground = ManagementUi.Muted
        }).ToArray());
    }

    public void AddRow(params Control?[] cells)
    {
        int row = RowDefinitions.Count;
        RowDefinitions.Add(new RowDefinition(GridLength.Auto)
        {
            MinHeight = row == 0 ? ManagementDesign.TableHeaderHeight : ManagementDesign.SettingRowHeight
        });
        for (int i = 0; i < cells.Length; i++)
            if (cells[i] is { } cell) Place(cell, row, i);
        var line = new Border
        {
            Height = 1, Background = ManagementUi.Divider,
            VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false
        };
        SetRow(line, row);
        SetColumnSpan(line, ColumnDefinitions.Count);
        Children.Add(line);
    }

    public void Place(Control cell, int row, int column, int span = 1)
    {
        SetRow(cell, row);
        SetRowSpan(cell, span);
        SetColumn(cell, column);
        cell.VerticalAlignment = VerticalAlignment.Center;
        if (cell is NumericUpDown input)
        {
            input.MinWidth = 0;
            input.ShowButtonSpinner = false;
            input.HorizontalContentAlignment = HorizontalAlignment.Center;
            input.Padding = new Thickness(2, 0);
        }
        if (cell is CheckBox) cell.HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(cell);
    }
}
