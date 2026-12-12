using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using TerrariaSplit.Configuration;
using TerrariaSplit.Client;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.Models;
using TerrariaSplit.Statistics;
using TerrariaSplit.Storage;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Management;

public sealed class StatisticsWindow : Window
{
    private readonly AppSettings source;
    private readonly SplitTimeSetRepository repository;
    private readonly ManagementComboBox runSelector = new() { Name = "StatisticsRuns", MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ManagementComboBox referenceSelector = new() { Name = "StatisticsReferences", MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox compare = new() { Name = "StatisticsCompare", Classes = { "switch" } };
    private readonly Grid summaries = new() { Name = "StatisticsSummaries", ColumnDefinitions = new ColumnDefinitions("*,*,*,*"), ColumnSpacing = 12 };
    private readonly StackPanel rowsPanel = new() { Name = "StatisticsRows", Spacing = 0 };
    private readonly ContentControl tableHeader = new() { Name = "StatisticsHeader" };
    private readonly ScrollViewer rowsScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly OverlayIconCache icons = new();
    private Dictionary<string, SplitDefinition> definitions = new(StringComparer.OrdinalIgnoreCase);
    private double[] timeColumnWidths = new double[7];
    private readonly StatisticsSelection selection;
    private readonly TextBlock status = ManagementUi.Text(string.Empty, 13, ManagementUi.Warning);
    private AppSettings context => selection.Settings;
    private RunStats lastRun = new();
    private bool updating;

    public StatisticsWindow(AppSettings settings, SplitTimeSetRepository timeSets)
        : this(settings, timeSets, StatisticsHistoryIndex.Load(settings, timeSets)) { }

    internal StatisticsWindow(AppSettings settings, SplitTimeSetRepository timeSets, StatisticsHistoryIndex index)
    {
        source = settings;
        selection = new StatisticsSelection(source);
        repository = timeSets;
        Title = T("Statistics");
        Width = 1020;
        Height = 590;
        MinWidth = 920;
        MinHeight = 420;
        Classes.Add("management");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        compare.Content = new TextBlock { Text = T("Show comparison"), Margin = new Thickness(8, 0, 0, 0) };
        compare.IsCheckedChanged += (_, _) => RefreshTable();
        status.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBlock.TextProperty) status.IsVisible = !string.IsNullOrEmpty(status.Text);
        };
        status.IsVisible = false;
        runSelector.SelectionChanged += (_, _) => SelectRun();
        referenceSelector.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            if (referenceSelector.SelectedItem is string name) selection.SelectReference(name);
            RefreshTable();
        };
        var selectors = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };
        selectors.Children.Add(ManagementUi.Stack(ManagementUi.Text(T("Selected run"), 13, ManagementUi.Muted), runSelector));
        var reference = new DockPanel();
        DockPanel.SetDock(compare, Dock.Right);
        compare.Margin = new Thickness(16, 0, 0, 0);
        reference.Children.Add(compare);
        reference.Children.Add(ManagementUi.Stack(ManagementUi.Text(T("Reference run"), 13, ManagementUi.Muted), referenceSelector));
        Grid.SetColumn(reference, 1);
        selectors.Children.Add(reference);
        compare.VerticalAlignment = VerticalAlignment.Bottom;
        var header = ManagementUi.Stack(selectors, summaries, status);
        header.Margin = new Thickness(14, 10, 14, 10);
        DockPanel.SetDock(header, Dock.Top);
        var root = new DockPanel { Background = ManagementTheme.Brush("WindowBg") };
        root.Children.Add(header);
        rowsScroll.Content = rowsPanel;
        rowsScroll.ScrollChanged += (_, _) => SynchronizeHeaderWidth();
        rowsScroll.SizeChanged += (_, _) => SynchronizeHeaderWidth();
        var table = new DockPanel();
        DockPanel.SetDock(tableHeader, Dock.Top);
        table.Children.Add(tableHeader);
        table.Children.Add(rowsScroll);
        var container = ManagementUi.Card(table);
        container.Padding = new Thickness(0);
        container.Margin = new Thickness(14, 0, 14, 14);
        container.ClipToBounds = true;
        root.Children.Add(container);
        Closed += (_, _) => icons.Dispose();
        Content = root;
        Populate(index);
    }

    private string T(string key) => Localizer.Get(key, source);

    private void Populate(StatisticsHistoryIndex index)
    {
        try
        {
            updating = true;
            lastRun = index.Fallback;
            var runs = index.Runs;
            runSelector.ItemsSource = runs;
            runSelector.SelectedIndex = runs.Count > 0 ? 0 : -1;
            updating = false;
            SelectRun();
            status.Text = runs.Count == 0 && lastRun.LastRunSplits.Count == 0
                ? T("No recorded runs.") : string.Empty;
        }
        catch (Exception exception)
        {
            updating = false;
            status.Text = exception.Message;
        }
    }

    private void SelectRun()
    {
        if (updating) return;
        try
        {
            selection.SelectRun(runSelector.SelectedItem as HistoricalRun, id => new RouteDataRepository(repository).Load(id));
            icons.Clear();
            definitions = SplitCatalog.Build(context).ToDictionary(definition => definition.Id, StringComparer.OrdinalIgnoreCase);
            icons.Prepare(definitions.Values.Select(definition => new SplitStatusSnapshot(definition, null, false, [])).ToArray(), context);
            updating = true;
            referenceSelector.ItemsSource = selection.References.Select(set => set.Name).ToArray();
            referenceSelector.SelectedItem = selection.ReferenceName;
            referenceSelector.IsEnabled = selection.CanSelectReference;
            updating = false;
            RefreshTable();
        }
        catch (Exception exception)
        {
            updating = false;
            status.Text = exception.Message;
        }
    }

    private void RefreshTable()
    {
        if (updating || selection.References.Count == 0) return;
        StatisticsReport report = selection.BuildReport(lastRun);
        IReadOnlyList<StatisticsTableRow> rows = report.Rows;
        bool showComparison = compare.IsChecked == true;
        bool showPb = report.ShowPersonalBest;
        bool showBestSegment = report.ShowBestSegment;
        RefreshSummaries(report, showComparison);

        rowsPanel.Children.Clear();
        string columns = $"*,110,110,{(showPb ? "120" : "0")},110,110,{(showBestSegment ? "120" : "0")}";
        timeColumnWidths = MeasureTimeColumnWidths(rows, showComparison);
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), MinHeight = ManagementDesign.TableHeaderHeight, Background = ManagementTheme.Brush("SurfaceRaised") };
        string[] titles = [T("Split"), T("Selected run time column"), T("Reference time column"), T("Personal best time column"), T("Selected run segment time column"), T("Reference segment time column"), T("Personal best segment time column")];
        for (int column = 0; column < titles.Length; column++)
        {
            TextBlock label = ManagementUi.Text(titles[column], 12, ManagementUi.Muted);
            label.Margin = new Thickness(5, 4);
            label.FontWeight = FontWeight.SemiBold;
            label.TextAlignment = column == 0 ? TextAlignment.Left : TextAlignment.Center;
            label.IsVisible = column != 3 || showPb;
            if (column == 6) label.IsVisible = showBestSegment;
            Grid.SetColumn(label, column);
            header.Children.Add(label);
        }
        tableHeader.Content = header;
        SynchronizeHeaderWidth();
        if (rows.Count == 0)
        {
            rowsPanel.Children.Add(ManagementUi.Text(T("No splits"), 14, ManagementUi.Muted));
            return;
        }

        foreach (StatisticsRowGroup group in report.Groups)
            AddGroup(group.Rows, group.Main, columns, showPb, showBestSegment, showComparison);
    }

    private void AddGroup(IReadOnlyList<StatisticsTableRow> rows, StatisticsTableRow? main, string columns, bool showPb, bool showBestSegment, bool showComparison)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), Background = Brushes.Transparent };
        grid.PointerEntered += (_, _) => grid.Background = ManagementTheme.Brush("SurfaceRaised");
        grid.PointerExited += (_, _) => grid.Background = Brushes.Transparent;
        foreach (StatisticsTableRow _ in rows) grid.RowDefinitions.Add(new RowDefinition(new GridLength(ManagementDesign.TableRowHeight)));
        for (int index = 0; index < rows.Count; index++)
        {
            StatisticsTableRow row = rows[index];
            if (index > 0)
            {
                var separator = new Border { Background = ManagementUi.Divider, Height = 1, VerticalAlignment = VerticalAlignment.Top };
                Grid.SetRow(separator, index);
                Grid.SetColumnSpan(separator, 4);
                grid.Children.Add(separator);
            }
            AddNameCell(grid, row, index);
            IBrush foreground = showComparison && row.Delta is { } delta ? ComparisonBrush(delta) : Brushes.White;
            AddCell(grid, row.PersonalTimeText, 1, index, 1, foreground, width: timeColumnWidths[1]);
            AddCell(grid, row.ReferenceTimeText, 2, index, 1, ManagementUi.Muted, width: timeColumnWidths[2]);
            if (showPb) AddCell(grid, row.PersonalBestText, 3, index, 1, ManagementUi.Muted, width: timeColumnWidths[3]);
        }
        var vertical = new Border { Background = ManagementUi.Divider, Width = 1, HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(vertical, 4);
        Grid.SetRowSpan(vertical, rows.Count);
        grid.Children.Add(vertical);
        bool gold = showComparison && main?.IsBestSegment == true;
        IBrush segmentBrush = gold ? ManagementUi.Warning : main is null ? ManagementUi.Muted : Brushes.White;
        AddCell(grid, main?.PersonalSegmentText ?? "--", 4, 0, rows.Count, segmentBrush, bold: gold, width: timeColumnWidths[4]);
        AddCell(grid, main?.ReferenceSegmentText ?? "--", 5, 0, rows.Count, ManagementUi.Muted, width: timeColumnWidths[5]);
        if (showBestSegment) AddCell(grid, main?.PersonalBestSegmentText ?? "--", 6, 0, rows.Count, ManagementUi.Muted, width: timeColumnWidths[6]);
        rowsPanel.Children.Add(new Border { BorderBrush = ManagementUi.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid });
    }

    private void AddNameCell(Grid grid, StatisticsTableRow row, int index)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*"), ColumnSpacing = 6, Margin = new Thickness(10, 4) };
        if (definitions.TryGetValue(row.ConditionRow.SplitId, out SplitDefinition? definition) && definition.IconFileNames.Count > 0)
        {
            int iconIndex = Math.Max(0, row.ConditionRow.ConditionIndex);
            if (iconIndex >= definition.IconFileNames.Count) iconIndex = 0;
            content.Children.Add(new Image { Source = icons.Get(definition, iconIndex, lit: true, current: false), Width = 22, Height = 22, Stretch = Stretch.Uniform });
        }
        TextBlock label = ManagementUi.Text(row.DisplayName, 13, ManagementUi.Muted);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        Grid.SetRow(content, index);
        grid.Children.Add(content);
    }

    private static void AddCell(Grid grid, string value, int column, int row, int rowSpan, IBrush brush,
        bool alignLeft = false, bool bold = false, double width = double.NaN)
    {
        TextBlock cell = ManagementUi.Text(value, 13, brush);
        cell.Margin = new Thickness(alignLeft ? 10 : 3, 4);
        cell.TextAlignment = alignLeft ? TextAlignment.Left : value == "--" ? TextAlignment.Center : TextAlignment.Right;
        cell.HorizontalAlignment = alignLeft ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        cell.TextWrapping = TextWrapping.NoWrap;
        cell.Width = width;
        cell.TextTrimming = TextTrimming.CharacterEllipsis;
        cell.FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal;
        if (!alignLeft) cell.FontFamily = new FontFamily("monospace");
        Grid.SetColumn(cell, column);
        Grid.SetRow(cell, row);
        Grid.SetRowSpan(cell, rowSpan);
        grid.Children.Add(cell);
    }

    private void SynchronizeHeaderWidth()
    {
        double scrollbar = Math.Max(0, rowsScroll.Bounds.Width - rowsScroll.Viewport.Width);
        tableHeader.Margin = new Thickness(0, 0, scrollbar, 0);
    }

    private static double[] MeasureTimeColumnWidths(IReadOnlyList<StatisticsTableRow> rows, bool showComparison)
    {
        var widths = new double[7];
        for (int column = 1; column <= 6; column++)
        {
            double maximum = 0;
            foreach (StatisticsTableRow row in rows)
            {
                string text = column switch
                {
                    1 => row.PersonalTimeText,
                    2 => row.ReferenceTimeText,
                    3 => row.PersonalBestText,
                    4 => row.PersonalSegmentText,
                    5 => row.ReferenceSegmentText,
                    _ => row.PersonalBestSegmentText
                };
                if (string.IsNullOrWhiteSpace(text) || text == "--") continue;
                bool bold = column == 4 && showComparison && row.IsBestSegment;
                var typeface = new Typeface(new FontFamily("monospace"), FontStyle.Normal,
                    bold ? FontWeight.SemiBold : FontWeight.Normal);
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, 13, Brushes.White);
                maximum = Math.Max(maximum, formatted.WidthIncludingTrailingWhitespace);
            }
            double limit = column is 3 or 6 ? 114 : 104;
            widths[column] = maximum > 0 ? Math.Min(limit, Math.Ceiling(maximum) + 2) : double.NaN;
        }
        return widths;
    }

    private void RefreshSummaries(StatisticsReport report, bool showComparison)
    {
        summaries.Children.Clear();
        TimeSpan? selected = report.RunTotal;
        bool showPb = report.ShowPersonalBest;
        TimeSpan? sumBest = report.SumOfBest;
        int selectedSpan = showPb && sumBest is not null ? 1 : 2;
        AddSummary("RunSummary", T("Run"), selected, null, 0, selectedSpan);
        int referenceSpan = !showPb && sumBest is null ? 2 : 1;
        AddSummary("ReferenceSummary", T("Reference"), report.ReferenceTotal, showComparison ? selected : null, selectedSpan, referenceSpan);
        int nextColumn = selectedSpan + referenceSpan;
        if (showPb) AddSummary("PersonalBestSummary", T("PB"), report.PersonalBestTotal, showComparison ? selected : null, nextColumn++, 1);
        if (sumBest is not null) AddSummary("SumBestSummary", "Sum of Best", sumBest, showComparison ? selected : null, nextColumn, 1);
    }

    private void AddSummary(string id, string label, TimeSpan? total, TimeSpan? selected, int column, int span)
    {
        TextBlock value = ManagementUi.Text(total is { } time ? TimeText.FormatRecord(time) : "--", ManagementDesign.FontSizeKpi);
        value.FontFamily = new FontFamily("monospace");
        value.FontWeight = FontWeight.SemiBold;
        value.Name = id + "Value";
        var line = new WrapPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(value);
        if (total is { } reference && selected is { } actual)
        {
            TimeSpan delta = actual - reference;
            TextBlock difference = ManagementUi.Text(StatisticsReport.FormatDelta(delta), 13, ComparisonBrush(delta));
            difference.Name = id + "Delta";
            difference.Margin = new Thickness(8, 0, 0, 0);
            difference.FontFamily = value.FontFamily;
            line.Children.Add(difference);
        }
        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(ManagementUi.Text(label, ManagementDesign.FontSizeSub, ManagementUi.Muted));
        stack.Children.Add(line);
        Border card = ManagementUi.Card(stack);
        card.Name = id;
        card.MinWidth = 140;
        Grid.SetColumn(card, column);
        Grid.SetColumnSpan(card, span);
        summaries.Children.Add(card);
    }

    private IBrush ComparisonBrush(TimeSpan delta)
    {
        Color neutral = ParseColor(context.Overlay.Colors.DeltaEqualText, Colors.White);
        if (delta == TimeSpan.Zero || !context.Overlay.EnableDeltaGradientColor &&
            TimeText.IsDeltaDisplayedAsZero(delta, context.Overlay.EnableDynamicDeltaTimeUnits))
            return new SolidColorBrush(neutral);
        Color target = ParseColor(delta < TimeSpan.Zero ? context.Overlay.Colors.DeltaAheadText : context.Overlay.Colors.DeltaBehindText, delta < TimeSpan.Zero ? Colors.LightGreen : Colors.LightCoral);
        if (!context.Overlay.EnableDeltaGradientColor) return new SolidColorBrush(target);
        float magnitude = Math.Min(1f, (float)(Math.Abs(delta.TotalSeconds) / Math.Max(1, context.Overlay.DeltaGradientThresholdSeconds)));
        float blend = DeltaGradientCurveMath.Evaluate(context.Overlay.DeltaGradientCurve, magnitude);
        return new SolidColorBrush(Color.FromArgb(255,
            (byte)Math.Round(neutral.R + (target.R - neutral.R) * blend),
            (byte)Math.Round(neutral.G + (target.G - neutral.G) * blend),
            (byte)Math.Round(neutral.B + (target.B - neutral.B) * blend)));
    }

    private static Color ParseColor(string text, Color fallback) => Color.TryParse(text, out Color color) ? color : fallback;

}
