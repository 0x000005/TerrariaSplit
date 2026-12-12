using System.Drawing;

namespace TerrariaSplit.Terraria.Automation;

/// <summary>Bottom-row triangular sweep in game-client coordinates.</summary>
internal sealed class ZenithCursorPath(double speedMultiplier)
{
    internal static readonly TimeSpan CursorStepInterval = TimeSpan.FromMilliseconds(5);
    internal static readonly TimeSpan WatcherPollInterval = TimeSpan.FromMilliseconds(30);
    internal static readonly TimeSpan AttachGracePeriod = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(5);

    public static bool IsEnabledFor(AutoCreateWorldSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.EnableZenithStarCatch && AutoCreateSpecialWorldSeed.ParseList(settings.SpecialSeeds)
            .Contains(AutoCreateSpecialWorldSeed.Zenith, StringComparer.OrdinalIgnoreCase);
    }

    private readonly double horizontalHalfSweepSeconds = Math.Max(0.001d, 0.16d / Math.Max(0.001d, speedMultiplier));
    private double elapsedSeconds;

    public Point Advance(Size clientSize, TimeSpan elapsed)
    {
        if (clientSize.Width <= 0 || clientSize.Height <= 0) return Point.Empty;
        elapsedSeconds += elapsed.TotalSeconds;
        double phase = elapsedSeconds / horizontalHalfSweepSeconds % 2d;
        if (phase < 0d) phase += 2d;
        double progress = phase <= 1d ? phase : 2d - phase;
        double xFraction = 0.04d + 0.92d * progress;
        return new Point(
            Math.Clamp((int)Math.Round((clientSize.Width - 1) * xFraction), 0, clientSize.Width - 1),
            Math.Clamp((int)Math.Round((clientSize.Height - 1) * 0.90d), 0, clientSize.Height - 1));
    }
}
