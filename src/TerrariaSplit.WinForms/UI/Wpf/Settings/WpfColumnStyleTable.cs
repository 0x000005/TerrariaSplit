using System.Windows;
using System.Windows.Controls;

namespace TerrariaSplit.UI.Wpf.Settings;

internal static class WpfColumnStyleTable
{
    internal const double NumColWidth = 68;
    internal const double AlignColWidth = 98;
    internal const double FontColWidth = 148;
    private static readonly GridLength Flag = new(44);
    private static readonly GridLength Number = new(NumColWidth);

    public static Grid CreateSplitDisplayColumnGrid() => CreateStyleGrid(false);
    public static Grid CreateTimerColumnGrid() => CreateStyleGrid(true);

    private static Grid CreateStyleGrid(bool timer)
    {
        GridLength[] sizing = timer ? [] : [Number, new GridLength(AlignColWidth)];
        return WpfSettingsUi.CreateColumnGrid([
            new GridLength(1, GridUnitType.Star), Flag, .. sizing,
            new GridLength(FontColWidth), Number, Flag, Flag, Number, Number, Number
        ]);
    }

    public static Border CreateStyleHeader(Func<string, string> localize, bool timer = false)
    {
        var grid = CreateStyleGrid(timer);
        var labels = ColumnStyleTable.Headers(localize, timer);
        for (int i = 0; i < labels.Length; i++)
        {
            var header = WpfSettingsUi.CreateTableHeaderText(labels[i], i == 0 ? TextAlignment.Left : TextAlignment.Center);
            header.Margin = i == 0 ? new Thickness(0) : new Thickness(3, 0, 3, 0);
            Grid.SetColumn(header, i);
            grid.Children.Add(header);
        }
        return WpfSettingsUi.CreateTableHeaderContainer(grid);
    }
}
