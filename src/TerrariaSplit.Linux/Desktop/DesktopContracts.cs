using TerrariaSplit.Application;

namespace TerrariaSplit.Linux.Desktop;

public enum DesktopHotkeyWarningKind
{
    Invalid,
    Duplicate,
    SystemRegistrationFailed,
    Unavailable
}

public sealed record DesktopHotkeyRegistrationWarning(
    HotkeyAction Action,
    string Keys,
    DesktopHotkeyWarningKind Kind,
    string Detail);

public sealed record DesktopHotkeyBinding(
    HotkeyAction Action,
    string ConfiguredKeys,
    string TriggerDescription);

public sealed record DesktopCapability(bool IsSupported, string? UnavailableReason = null)
{
    internal static DesktopCapability Supported { get; } = new(true);

    internal static DesktopCapability Unavailable(string reason) => new(false, reason);
}

public enum DesktopHotkeyScope
{
    None,
    Desktop,
    X11Applications
}

public sealed record LinuxDesktopCapabilities(
    string Backend,
    DesktopCapability GlobalHotkeys,
    DesktopCapability AlwaysOnTop,
    DesktopCapability MouseClickThrough,
    DesktopCapability Transparency)
{
    public DesktopHotkeyScope HotkeyScope { get; init; }
}

public readonly record struct DesktopOperationResult(bool Succeeded, string? Detail = null)
{
    internal static DesktopOperationResult Unavailable(DesktopCapability capability) =>
        new(false, capability.UnavailableReason);
}

public readonly record struct DesktopWindowApplyResult(
    DesktopOperationResult Topmost,
    DesktopOperationResult ClickThrough);
