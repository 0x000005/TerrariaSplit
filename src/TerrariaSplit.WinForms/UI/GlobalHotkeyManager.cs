using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TerrariaSplit.UI;

internal interface IHotkeyRegistrationManager : IDisposable
{
    IReadOnlyList<HotkeyRegistrationWarning> RegisterConfiguredHotkeys(IntPtr windowHandle, AppSettings settings);

    bool TryGetAction(Message message, out HotkeyAction action);
}

internal sealed class GlobalHotkeyManager : IHotkeyRegistrationManager
{
    public const int HotkeyMessage = 0x0312;

    private const int IdBase = 0x54530000;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private readonly Dictionary<int, HotkeyAction> actionsById = new();
    private readonly ILogger logger;
    private IntPtr handle;

    public GlobalHotkeyManager(ILogger? logger = null)
    {
        this.logger = logger ?? NullLogger.Instance;
    }

    public IReadOnlyList<HotkeyRegistrationWarning> RegisterConfiguredHotkeys(IntPtr windowHandle, AppSettings settings)
    {
        UnregisterAll();
        handle = windowHandle;

        var warnings = new List<HotkeyRegistrationWarning>();
        foreach (var binding in HotkeyBindings.Resolve(settings, AppSettingsHotkeys.Parse))
        {
            RegisterAction(binding, warnings);
        }
        return warnings;
    }

    public bool TryGetAction(Message message, out HotkeyAction action)
    {
        action = default;
        return message.Msg == HotkeyMessage &&
            actionsById.TryGetValue(message.WParam.ToInt32(), out action);
    }

    public void Dispose()
    {
        UnregisterAll();
    }

    private void RegisterAction(
        HotkeyBinding<Keys> binding,
        List<HotkeyRegistrationWarning> warnings)
    {
        HotkeyAction action = binding.Action;
        if (binding.Chord is not Keys keys)
        {
            logger.LogWarning($"Ignored invalid hotkey for {action}: {binding.Keys}.");
            warnings.Add(new HotkeyRegistrationWarning(
                action,
                binding.Keys,
                HotkeyRegistrationWarningKind.Invalid,
                "Invalid hotkey."));
            return;
        }

        if (binding.IsDuplicate)
        {
            logger.LogWarning($"Ignored duplicate hotkey for {action}: {keys}.");
            warnings.Add(new HotkeyRegistrationWarning(
                action,
                HotkeyKeyValidator.Format(keys),
                HotkeyRegistrationWarningKind.Duplicate,
                "Duplicate hotkey."));
            return;
        }

        int id = IdBase + (int)action;
        if (NativeMethods.RegisterHotKey(handle, id, ModNoRepeat | GetModifiers(keys), (uint)(keys & Keys.KeyCode)))
        {
            actionsById[id] = action;
            return;
        }

        int error = Marshal.GetLastWin32Error();
        string detail = new Win32Exception(error).Message;
        logger.LogError("Could not register hotkey. Action={Action}, Keys={Keys}, Win32Error={Error}", action, keys, error);
        warnings.Add(new HotkeyRegistrationWarning(
            action,
            HotkeyKeyValidator.Format(keys),
            HotkeyRegistrationWarningKind.SystemRegistrationFailed,
            detail));
    }

    private void UnregisterAll()
    {
        if (handle == IntPtr.Zero)
        {
            actionsById.Clear();
            return;
        }

        foreach (int id in actionsById.Keys.ToArray())
        {
            NativeMethods.UnregisterHotKey(handle, id);
        }

        actionsById.Clear();
        handle = IntPtr.Zero;
    }

    private static uint GetModifiers(Keys normalizedKeys)
    {
        uint modifiers = 0;
        if ((normalizedKeys & Keys.Alt) == Keys.Alt)
        {
            modifiers |= ModAlt;
        }

        if ((normalizedKeys & Keys.Control) == Keys.Control)
        {
            modifiers |= ModControl;
        }

        if ((normalizedKeys & Keys.Shift) == Keys.Shift)
        {
            modifiers |= ModShift;
        }

        return modifiers;
    }
}

internal enum HotkeyRegistrationWarningKind
{
    Invalid,
    Duplicate,
    SystemRegistrationFailed
}

internal readonly record struct HotkeyRegistrationWarning(
    HotkeyAction Action,
    string Keys,
    HotkeyRegistrationWarningKind Kind,
    string Detail);
