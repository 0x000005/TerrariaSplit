using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Management;

namespace TerrariaSplit.Desktop;

public sealed class PracticeWorldWindow : Window
{
    private readonly AppSettings settings;
    private readonly PracticeWorldSlot[] slots;
    private readonly Button[] slotButtons = new Button[PracticeWorldSettings.SlotCount];
    private int selectedIndex = -1;
    private bool closed;

    public PracticeWorldSlot? SelectedSlot { get; private set; }

    public PracticeWorldWindow(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = AppSettingsCloner.Clone(settings);
        slots = Enumerable.Range(0, PracticeWorldSettings.SlotCount)
            .Select(index => index < this.settings.PracticeWorlds.Slots.Count
                ? this.settings.PracticeWorlds.Slots[index]
                : new PracticeWorldSlot())
            .ToArray();
        Title = Localizer.Get("Save Selector", settings);
        Topmost = true;
        Classes.Add("management");
        Width = 400;
        SizeToContent = SizeToContent.Height;
        Focusable = true;
        ShowInTaskbar = false;
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(14, 9) };
        header.Children.Add(ManagementUi.Heading(Title));
        DockPanel.SetDock(header, Dock.Top);

        var list = new StackPanel { Spacing = 2 };
        for (int index = 0; index < slots.Length; index++)
        {
            Button button = CreateSlotButton(index);
            slotButtons[index] = button;
            list.Children.Add(button);
        }

        var hint = ManagementUi.Text(T("Press ESC to exit"), ManagementDesign.FontSizeSub, ManagementUi.Muted);
        Grid.SetColumn(hint, 1);
        header.Children.Add(hint);
        var scroll = new ScrollViewer
        {
            Content = list,
            Margin = new Thickness(8, 4),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        var root = new DockPanel();
        root.Children.Add(header);
        root.Children.Add(scroll);
        Content = new Border { BorderBrush = ManagementTheme.Brush("BorderStrong"), BorderThickness = new Thickness(1), Child = root };

        AddHandler(KeyDownEvent, OnPaletteKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (closed) return;
            Activate();
            FocusSlot(Array.FindIndex(slots, static slot => slot.IsConfigured));
        });
        Closed += (_, _) => closed = true;
    }

    internal void CenterOnGame(System.Drawing.Rectangle bounds)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var center = new PixelPoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var screen = Screens.ScreenFromPoint(center) ?? Screens.Primary;
        if (screen is null) { WindowStartupLocation = WindowStartupLocation.CenterOwner; return; }
        var work = screen.WorkingArea;
        Width = Math.Min(Width, work.Width / screen.Scaling);
        MaxHeight = work.Height / screen.Scaling;
        void Center()
        {
            int w = (int)Math.Round(Width * screen.Scaling);
            int h = (int)Math.Round(Bounds.Height * screen.Scaling);
            Position = new PixelPoint(
                Math.Clamp(center.X - w / 2, work.X, Math.Max(work.X, work.Right - w)),
                Math.Clamp(center.Y - h / 2, work.Y, Math.Max(work.Y, work.Bottom - h)));
        }
        Opened += (_, _) => Center();
    }

    private string T(string key) => Localizer.Get(key, settings);

    private Button CreateSlotButton(int index)
    {
        PracticeWorldSlot slot = slots[index];
        string key = index == 9 ? "0" : (index + 1).ToString(CultureInfo.InvariantCulture);
        string name = !slot.IsConfigured ? Localizer.Get("Not configured", settings)
            : !string.IsNullOrWhiteSpace(slot.Name) ? slot.Name
            : !string.IsNullOrWhiteSpace(slot.WorldFilePath) ? Path.GetFileNameWithoutExtension(slot.WorldFilePath)
            : string.Format(T("Practice world {0}"), key);
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("32,*"), ColumnSpacing = 10 };
        content.Children.Add(new Border
        {
            Background = ManagementTheme.Brush("SurfaceRaised"), CornerRadius = new CornerRadius(4), Width = 24, Height = 24,
            Child = new TextBlock { Text = key, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        var details = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        details.Children.Add(new TextBlock { Text = name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        string metadata = string.Join(" · ", new[] { slot.PlayerFilePath, slot.WorldFilePath }
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFileNameWithoutExtension));
        if (slot.IsConfigured && metadata.Length > 0)
            details.Children.Add(new TextBlock
            {
                Text = metadata,
                FontSize = 11,
                Foreground = ManagementUi.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        Grid.SetColumn(details, 1);
        content.Children.Add(details);
        var button = new Button
        {
            Name = $"PracticeSlot{index + 1}",
            Content = content,
            IsEnabled = slot.IsConfigured,
            Height = 42,
            Padding = new Thickness(6, 2),
            Classes = { "slot" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(button, $"{key} {name}");
        if (slot.IsConfigured)
            ToolTip.SetTip(button, string.Join(Environment.NewLine, new[] { slot.PlayerFilePath, slot.WorldFilePath }
                .Where(static path => !string.IsNullOrWhiteSpace(path))));
        button.GotFocus += (_, _) => selectedIndex = index;
        button.Click += (_, _) => AcceptSlot(index);
        return button;
    }

    private void OnPaletteKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            Close();
            return;
        }

        int index = KeyToSlotIndex(args.Key);
        if (index >= 0)
        {
            args.Handled = true;
            AcceptSlot(index);
        }
        else if (args.Key == Key.Enter && selectedIndex >= 0)
        {
            args.Handled = true;
            AcceptSlot(selectedIndex);
        }
        else if (args.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            args.Handled = true;
            MoveFocus(args.Key);
        }
    }

    private void MoveFocus(Key key)
    {
        int[] configured = Enumerable.Range(0, slots.Length).Where(index => slots[index].IsConfigured).ToArray();
        if (configured.Length == 0) return;
        int position = Array.IndexOf(configured, selectedIndex);
        int next = key switch
        {
            Key.Home => 0,
            Key.End => configured.Length - 1,
            Key.Up => Math.Max(0, position - 1),
            _ => Math.Min(position + 1, configured.Length - 1)
        };
        FocusSlot(configured[next]);
    }

    private void FocusSlot(int index)
    {
        if (index < 0)
        {
            Focus();
            return;
        }

        selectedIndex = index;
        slotButtons[index].Focus();
        slotButtons[index].BringIntoView();
    }

    private void AcceptSlot(int index)
    {
        if (closed) return;
        if (index >= 0 && index < slots.Length && slots[index].IsConfigured) SelectedSlot = slots[index];
        Close();
    }

    private static int KeyToSlotIndex(Key key) => key switch
    {
        Key.D1 or Key.NumPad1 => 0,
        Key.D2 or Key.NumPad2 => 1,
        Key.D3 or Key.NumPad3 => 2,
        Key.D4 or Key.NumPad4 => 3,
        Key.D5 or Key.NumPad5 => 4,
        Key.D6 or Key.NumPad6 => 5,
        Key.D7 or Key.NumPad7 => 6,
        Key.D8 or Key.NumPad8 => 7,
        Key.D9 or Key.NumPad9 => 8,
        Key.D0 or Key.NumPad0 => 9,
        _ => -1
    };
}
