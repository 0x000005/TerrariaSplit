using System.Windows.Forms;

namespace TerrariaSplit.UI.Input;

internal static class AppSettingsHotkeys
{
    private static readonly HotkeySettings Defaults = new();

    public static Keys GetEditorKeys(this AppSettings settings, HotkeyField field)
    {
        string value = field.Read(settings.Hotkeys);
        if (value is null || HotkeyGesture.IsUnassigned(value)) return Keys.None;
        return Parse(value) ?? Parse(field.Read(Defaults)) ?? Keys.None;
    }

    public static Keys? Parse(string value)
    {
        // Keys is a flags enum: some virtual keys serialize as several comma-separated names.
        if (HotkeyGesture.Parse(value) is { } gesture) value = gesture.ToSettingsValue();
        if (!Enum.TryParse(value, ignoreCase: true, out Keys key)) return null;
        return HotkeyKeyValidator.TryNormalize(key, out Keys normalized) ? normalized : null;
    }
}
