using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

// Reordering is local to one list. Native X11 drag/drop can miss the target when
// the only motion event is the one that starts the drag.
internal static class RouteConditionListReorder
{
    public static Panel Wrap(ListBox list, Action<int, int> move)
    {
        var marker = new Border
        {
            Height = RouteInsertion.LineHeight, Background = ManagementUi.Accent, VerticalAlignment = VerticalAlignment.Top,
            IsVisible = false, IsHitTestVisible = false, Margin = new Thickness(2, 0)
        };
        var panel = new Panel { Children = { list, marker } };
        IPointer? pointer = null;
        int source = -1;
        object? item = null;
        Point start = default;
        bool dragging = false;

        void Cancel()
        {
            var captured = pointer;
            pointer = null;
            item = null;
            marker.IsVisible = false;
            if (!dragging) return;
            dragging = false;
            list.ClearValue(InputElement.CursorProperty);
            if (captured?.Captured == list) captured.Capture(null);
        }

        IEnumerable<(int, double, double)> Rows()
        {
            foreach (var row in list.GetRealizedContainers())
                if (row.TranslatePoint(default, list) is { } top)
                    yield return (list.IndexFromContainer(row), top.Y, row.Bounds.Height);
        }

        RouteInsertion? InsertionAt(Point position)
        {
            var insertion = RouteInsertion.At(position.X, position.Y, list.Bounds.Width, list.Bounds.Height, Rows());
            marker.IsVisible = insertion.HasValue;
            if (insertion is { } target)
                marker.RenderTransform = new TranslateTransform(0, target.LineTop);
            return insertion;
        }

        list.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(list).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                e.Source is not Visual visual ||
                visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { } row) return;
            Cancel();
            source = list.IndexFromContainer(row);
            if (source < 0) return;
            item = list.Items[source];
            start = e.GetPosition(list);
            pointer = e.Pointer;
        }, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (pointer != e.Pointer) return;
            if (!e.GetCurrentPoint(list).Properties.IsLeftButtonPressed || list.SelectedIndex != source)
            {
                Cancel();
                return;
            }
            Point position = e.GetPosition(list);
            if (!dragging)
            {
                if (Math.Abs(position.X - start.X) < 6 && Math.Abs(position.Y - start.Y) < 6) return;
                dragging = true;
                e.Pointer.Capture(list);
                list.Cursor = new Cursor(StandardCursorType.DragMove);
            }
            InsertionAt(position);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            bool valid = dragging && list.SelectedIndex == source && ReferenceEquals(list.SelectedItem, item);
            var insertion = valid ? InsertionAt(e.GetPosition(list)) : null;
            if (dragging) e.Handled = true;
            Cancel();
            if (insertion is { } target && target.ChangesOrder(source))
                move(source, target.Index);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !dragging) return;
            Cancel();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        list.PointerCaptureLost += (_, e) => { if (e.Source == list && e.Pointer == pointer) Cancel(); };
        list.DetachedFromVisualTree += (_, _) => Cancel();
        return panel;
    }
}
