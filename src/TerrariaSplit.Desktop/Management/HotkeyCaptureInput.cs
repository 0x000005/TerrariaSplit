using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TerrariaSplit.Application;
using TerrariaSplit.Linux.Desktop;

namespace TerrariaSplit.Desktop.Management;

internal sealed class HotkeyCaptureInput : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);

    public HotkeyCaptureInput(string value, Action<string> changed, string none)
    {
        IsReadOnly = true;
        Text = HotkeyGesture.IsUnassigned(value) ? none : HotkeyGesture.Parse(value)?.Format() ?? value;
        AddHandler(KeyDownEvent, (_, args) =>
        {
            // Capture before TextBox handles navigation, clipboard shortcuts, or Escape.
            args.Handled = true;
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                Text = none;
                changed("None");
                return;
            }
            if (args.KeyModifiers.HasFlag(KeyModifiers.Meta)) return;

            if (HotkeyGesture.Parse(args.Key.ToString()) is not { } key) return;
            var gesture = key with
            {
                Control = args.KeyModifiers.HasFlag(KeyModifiers.Control),
                Alt = args.KeyModifiers.HasFlag(KeyModifiers.Alt),
                Shift = args.KeyModifiers.HasFlag(KeyModifiers.Shift)
            };
            if (DesktopHotkeyChord.FromGesture(gesture) is null) return;
            Text = gesture.Format();
            changed(gesture.ToSettingsValue());
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
}
