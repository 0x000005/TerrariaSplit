using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace TerrariaSplit.Desktop.Management;

internal class NavigationEntry(string label, string geometry)
{
    public string Label { get; } = label;
    public Geometry Icon { get; } = StreamGeometry.Parse(geometry);
    public override string ToString() => Label;
}

internal sealed partial class ManagementShell : UserControl
{
    public ManagementShell()
    {
        InitializeComponent();
        Page.Padding = new Thickness(ManagementDesign.PagePadding);
    }

    internal ListBox Menu => Navigation;
    internal Control? CurrentPage { set => Page.Content = value; }

    internal void SetFooter(params Button[] buttons)
    {
        Footer.IsVisible = true;
        foreach (Button action in buttons)
        {
            action.MinWidth = 76;
            Actions.Children.Add(action);
        }
        buttons[^1].Classes.Add("primary");
    }
}
