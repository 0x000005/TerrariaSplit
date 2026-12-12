using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using TerrariaSplit.UI.Settings;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using Point = System.Windows.Point;
using DragDropEffects = System.Windows.DragDropEffects;

namespace TerrariaSplit.UI.Wpf.Settings;

internal static class WpfRouteListReorder
{
    public static void Attach(ListBox list, Func<bool> prepare, Action<int, int> move)
    {
        Point start = default;
        object? item = null;
        int source = -1;
        InsertionMarker? marker = null;
        AdornerLayer? layer = null;

        IEnumerable<(int, double, double)> Rows(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is ListBoxItem row)
                    yield return (list.ItemContainerGenerator.IndexFromContainer(row), row.TranslatePoint(default, list).Y, row.ActualHeight);
                else
                    foreach (var entry in Rows(child)) yield return entry;
            }
        }

        RouteInsertion? Locate(Point point) =>
            source >= 0 && list.SelectedIndex == source && ReferenceEquals(item, list.SelectedItem)
                ? RouteInsertion.At(point.X, point.Y, list.ActualWidth, list.ActualHeight, Rows(list))
                : null;

        void Clear()
        {
            if (marker is not null) layer?.Remove(marker);
            marker = null;
        }

        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(list);
            item = null;
            if (e.OriginalSource is DependencyObject origin &&
                System.Windows.Controls.ItemsControl.ContainerFromElement(list, origin) is ListBoxItem row)
                item = list.ItemContainerGenerator.ItemFromContainer(row);
        };
        list.PreviewMouseLeftButtonUp += (_, _) => item = null;
        list.PreviewMouseMove += (_, e) =>
        {
            if (item is null || source >= 0 || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(list) - start;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (!ReferenceEquals(list.SelectedItem, item) || !prepare()) { item = null; return; }
            source = list.SelectedIndex;
            layer = AdornerLayer.GetAdornerLayer(list);
            try
            {
                DragDrop.DoDragDrop(list, new System.Windows.DataObject("TerrariaSplit.RouteIndex", source), DragDropEffects.Move);
            }
            finally
            {
                Clear();
                source = -1;
                item = null;
            }
        };
        list.DragOver += (_, e) =>
        {
            var insertion = Locate(e.GetPosition(list));
            if (insertion is { } target && layer is not null)
            {
                if (marker is null) layer.Add(marker = new InsertionMarker(list) { IsHitTestVisible = false });
                marker.Top = target.LineTop;
                marker.InvalidateVisual();
            }
            else Clear();
            e.Effects = insertion.HasValue ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        list.DragLeave += (_, _) => Clear();
        list.Drop += (_, e) =>
        {
            Clear();
            if (Locate(e.GetPosition(list)) is { } target && target.ChangesOrder(source))
                move(source, target.Index);
            e.Handled = true;
        };
    }

    private sealed class InsertionMarker(ListBox list) : Adorner(list)
    {
        public double Top { get; set; }

        protected override void OnRender(DrawingContext context)
        {
            var accent = list.TryFindResource("AccentBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DeepSkyBlue;
            context.DrawRectangle(accent, null, new Rect(2, Top, Math.Max(0, list.ActualWidth - 4), RouteInsertion.LineHeight));
        }
    }
}
