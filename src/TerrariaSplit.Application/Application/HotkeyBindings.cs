using TerrariaSplit.Configuration;

namespace TerrariaSplit.Application;

public readonly record struct HotkeyGesture(string Key, bool Control, bool Alt, bool Shift)
{
    public static bool IsUnassigned(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() == "0" ||
        value.Trim().Equals("None", StringComparison.OrdinalIgnoreCase);

    public static HotkeyGesture? Parse(string value)
    {
        string? key = null;
        bool control = false, alt = false, shift = false;
        foreach (string token in value.Split([',', '+'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (token.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL": control = true; break;
                case "ALT": alt = true; break;
                case "SHIFT": shift = true; break;
                default:
                    if (key is not null) return null;
                    key = token.ToUpperInvariant() switch
                    {
                        "BACKSPACE" => "Back",
                        "ESC" => "Escape",
                        "INS" => "Insert",
                        "DEL" => "Delete",
                        "LAUNCHMEDIASELECT" => "SelectMedia",
                        _ => token
                    };
                    break;
            }
        }

        return key is null ? null : new HotkeyGesture(key, control, alt, shift);
    }

    public string ToSettingsValue() =>
        Key + (Control ? ", Control" : "") + (Alt ? ", Alt" : "") + (Shift ? ", Shift" : "");

    public string Format() =>
        (Control ? "Ctrl + " : "") + (Alt ? "Alt + " : "") + (Shift ? "Shift + " : "") + Key;
}

public readonly record struct HotkeyBinding<T>(HotkeyAction Action, string Keys, T? Chord, bool IsDuplicate)
    where T : struct;

public sealed record HotkeyField(HotkeyAction Action, string Label,
    Func<HotkeySettings, string> Read, Action<HotkeySettings, string> Write);

public static class HotkeyBindings
{
    public const string Instructions =
        "Hotkeys support a single key, or a Ctrl / Alt / Shift chord. Press Esc in a hotkey box to disable that shortcut. Hotkeys are inactive while the settings window is open.";
    public const string CreationWarning =
        "Create World hotkey {0} is now active. Please read the Create World notes in the Automation settings tab first. Enabling this blindly may move save files to the backup folder unless existing saves are kept.";

    public static IReadOnlyList<HotkeyField> General { get; } =
    [
        new(HotkeyAction.PauseResume, "Pause / Resume", s => s.PauseResumeKey, (s, v) => s.PauseResumeKey = v),
        new(HotkeyAction.Reset, "Reset (Disabled in world)", s => s.ResetKey, (s, v) => s.ResetKey = v),
        new(HotkeyAction.MouseClickThrough, "Mouse passthrough", s => s.MouseClickThroughKey, (s, v) => s.MouseClickThroughKey = v),
        new(HotkeyAction.CreateWorld, "Create world (Disabled in world)", s => s.CreateWorldKey, (s, v) => s.CreateWorldKey = v),
        new(HotkeyAction.PracticeWorld, "Load world (Disabled in world)", s => s.PracticeWorldKey, (s, v) => s.PracticeWorldKey = v)
    ];

    public static HotkeyField ManualSplit { get; } = new(HotkeyAction.ManualSplit, "Complete next split",
        s => s.ManualSplitKey, (s, v) => s.ManualSplitKey = v);

    private static readonly HotkeyField[] Definitions = [.. General, ManualSplit];

    public static string GetLabel(HotkeyAction action) =>
        Definitions.FirstOrDefault(item => item.Action == action)?.Label ?? action.ToString();

    public static HotkeyBinding<T>[] Resolve<T>(AppSettings settings, Func<string, T?> parse) where T : struct
    {
        var bindings = new List<HotkeyBinding<T>>();
        var seen = new HashSet<T>();
        foreach (var field in Definitions)
        {
            if (field == ManualSplit && !settings.Advanced.EnableManualSplit) continue;
            string? keys = field.Read(settings.Hotkeys);
            if (keys is null || HotkeyGesture.IsUnassigned(keys)) continue;

            // Compare native values so aliases that name the same key also collide.
            T? chord = parse(keys);
            bindings.Add(new(field.Action, keys, chord, chord.HasValue && !seen.Add(chord.Value)));
        }

        return bindings.ToArray();
    }
}
