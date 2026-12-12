using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using TerrariaSplit.Application;

namespace TerrariaSplit.Linux.Desktop;

// Settings store the Windows Keys enum's names and comma-separated modifiers.
// Keep that format usable without taking a dependency on Windows Forms.
internal readonly record struct DesktopHotkeyChord(uint KeySym, bool Control, bool Alt, bool Shift)
{
    public string ToPortalTrigger()
    {
        var buffer = new byte[128];
        int length = xkb_keysym_get_name(KeySym, buffer, (nuint)buffer.Length);
        if (length <= 0 || length >= buffer.Length)
        {
            throw new InvalidOperationException("The key has no XKB shortcut name.");
        }

        return (Control ? "CTRL+" : "") + (Alt ? "ALT+" : "") + (Shift ? "SHIFT+" : "") +
            Encoding.UTF8.GetString(buffer, 0, length);
    }

    [DllImport("libxkbcommon.so.0", CallingConvention = CallingConvention.Cdecl)]
    private static extern int xkb_keysym_get_name(uint keySym, [Out] byte[] buffer, nuint size);

    public static DesktopHotkeyChord? Parse(string value) =>
        HotkeyGesture.Parse(value) is { } gesture ? FromGesture(gesture) : null;

    public static DesktopHotkeyChord? FromGesture(HotkeyGesture gesture) =>
        TryGetKeySym(gesture.Key.ToUpperInvariant(), out uint keySym)
            ? new DesktopHotkeyChord(keySym, gesture.Control, gesture.Alt, gesture.Shift)
            : null;

    public static bool TryGetChord(HotkeyBinding<DesktopHotkeyChord> binding,
        List<DesktopHotkeyRegistrationWarning> warnings, out DesktopHotkeyChord chord)
    {
        chord = binding.Chord.GetValueOrDefault();
        if (binding.Chord is null)
        {
            warnings.Add(new(binding.Action, binding.Keys, DesktopHotkeyWarningKind.Invalid, "Invalid or unsupported hotkey."));
            return false;
        }
        if (binding.IsDuplicate)
        {
            warnings.Add(new(binding.Action, binding.Keys, DesktopHotkeyWarningKind.Duplicate,
                "Duplicate hotkey; only the first action using this key is active."));
            return false;
        }
        return true;
    }

    private static bool TryGetKeySym(string token, out uint keySym)
    {
        if (token.Length == 1 && token[0] is >= 'A' and <= 'Z')
        {
            keySym = (uint)char.ToLowerInvariant(token[0]);
            return true;
        }

        if (token.Length == 2 && token[0] == 'D' && char.IsAsciiDigit(token[1]))
        {
            keySym = token[1];
            return true;
        }

        if (token.StartsWith('F') &&
            int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int functionNumber) &&
            functionNumber is >= 1 and <= 24)
        {
            keySym = (uint)(0xffbd + functionNumber);
            return true;
        }

        if (token.Length == 7 && token.StartsWith("NUMPAD", StringComparison.Ordinal) && char.IsAsciiDigit(token[6]))
        {
            keySym = (uint)(0xffb0 + token[6] - '0');
            return true;
        }

        keySym = token switch
        {
            "BACK" => 0xff08,
            "TAB" => 0xff09,
            "CLEAR" => 0xff0b,
            "RETURN" or "ENTER" => 0xff0d,
            "PAUSE" => 0xff13,
            "ESCAPE" => 0xff1b,
            "SPACE" => 0x20,
            "PRIOR" or "PAGEUP" => 0xff55,
            "NEXT" or "PAGEDOWN" => 0xff56,
            "END" => 0xff57,
            "HOME" => 0xff50,
            "LEFT" => 0xff51,
            "UP" => 0xff52,
            "RIGHT" => 0xff53,
            "DOWN" => 0xff54,
            "SELECT" => 0xff60,
            "PRINT" or "SNAPSHOT" or "PRINTSCREEN" => 0xff61,
            "EXECUTE" => 0xff62,
            "INSERT" => 0xff63,
            "DELETE" => 0xffff,
            "HELP" => 0xff6a,
            "APPS" => 0xff67,
            "MULTIPLY" => 0xffaa,
            "ADD" => 0xffab,
            "SEPARATOR" => 0xffac,
            "SUBTRACT" => 0xffad,
            "DECIMAL" => 0xffae,
            "DIVIDE" => 0xffaf,
            "OEM1" or "OEMSEMICOLON" => ';',
            "OEMPLUS" => '=',
            "OEMCOMMA" => ',',
            "OEMMINUS" => '-',
            "OEMPERIOD" => '.',
            "OEM2" or "OEMQUESTION" => '/',
            "OEM3" or "OEMTILDE" => '`',
            "OEM4" or "OEMOPENBRACKETS" => '[',
            "OEM5" or "OEMPIPE" or "OEM102" or "OEMBACKSLASH" => '\\',
            "OEM6" or "OEMCLOSEBRACKETS" => ']',
            "OEM7" or "OEMQUOTES" => '\'',
            "BROWSERBACK" => 0x1008ff26,
            "BROWSERFORWARD" => 0x1008ff27,
            "BROWSERREFRESH" => 0x1008ff29,
            "BROWSERSTOP" => 0x1008ff28,
            "BROWSERSEARCH" => 0x1008ff1b,
            "BROWSERFAVORITES" => 0x1008ff30,
            "BROWSERHOME" => 0x1008ff18,
            "VOLUMEMUTE" => 0x1008ff12,
            "VOLUMEDOWN" => 0x1008ff11,
            "VOLUMEUP" => 0x1008ff13,
            "MEDIANEXTTRACK" => 0x1008ff17,
            "MEDIAPREVIOUSTRACK" => 0x1008ff16,
            "MEDIASTOP" => 0x1008ff15,
            "MEDIAPLAYPAUSE" => 0x1008ff14,
            "LAUNCHMAIL" => 0x1008ff19,
            "SELECTMEDIA" => 0x1008ff32,
            "LAUNCHAPPLICATION1" => 0x1008ff41,
            "LAUNCHAPPLICATION2" => 0x1008ff1d,
            "SLEEP" => 0x1008ff2f,
            _ => 0
        };
        return keySym != 0;
    }
}
