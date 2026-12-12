using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace TerrariaSplit.Desktop.Management;

/// <summary>Equal-width, labelled stops. A drag selects the stop under the pointer.</summary>
internal sealed class DiscretePillSelector : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);

    private readonly bool fillFromStart;
    private Border? range;

    public DiscretePillSelector(string[] labels, int index, Action<int> selected, bool fillFromStart = false)
    {
        this.fillFromStart = fillFromStart;
        Classes.Add("pill");
        ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Rows = 1, Columns = labels.Length });
        ItemsSource = labels;
        SelectionMode = SelectionMode.AlwaysSelected;
        SelectedIndex = index;
        Height = ManagementDesign.ControlHeight;
        VerticalAlignment = VerticalAlignment.Center;
        SelectionChanged += (_, _) =>
        {
            UpdateRange();
            if (SelectedIndex >= 0) selected(SelectedIndex);
        };
        SizeChanged += (_, _) => UpdateRange();
        AddHandler(PointerPressedEvent, BeginSelection, RoutingStrategies.Tunnel);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        range = e.NameScope.Find<Border>("AcceptedRange");
        UpdateRange();
    }

    private void UpdateRange()
    {
        if (range is null || ItemCount == 0 || SelectedIndex < 0) return;
        int count = fillFromStart ? SelectedIndex + 1 : ItemCount - SelectedIndex;
        range.HorizontalAlignment = fillFromStart ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        range.Width = Bounds.Width * count / ItemCount;
        for (int i = 0; i < ItemCount; ++i)
            ContainerFromIndex(i)?.Classes.Set("accepted", fillFromStart ? i <= SelectedIndex : i >= SelectedIndex);
    }

    protected override void PrepareContainerForItemOverride(Control element, object? item, int index)
    {
        base.PrepareContainerForItemOverride(element, item, index);
        element.Classes.Set("accepted", fillFromStart ? index <= SelectedIndex : index >= SelectedIndex);
    }

    private void BeginSelection(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus(NavigationMethod.Pointer);
        e.Pointer.Capture(this);
        SelectAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured != this) { base.OnPointerMoved(e); return; }
        SelectAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this) { base.OnPointerReleased(e); return; }
        SelectAt(e.GetPosition(this));
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void SelectAt(Point point)
    {
        if (Bounds.Width <= 0) return;
        SelectedIndex = Math.Clamp((int)Math.Floor(point.X * ItemCount / Bounds.Width), 0, ItemCount - 1);
    }
}
