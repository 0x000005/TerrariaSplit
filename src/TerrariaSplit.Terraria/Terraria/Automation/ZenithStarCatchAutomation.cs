using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using static TerrariaSplit.Terraria.Automation.ZenithCursorPath;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class ZenithStarCatchAutomation
{
    private static readonly TimeSpan BoundsRefreshInterval = TimeSpan.FromMilliseconds(500);

    private readonly TerrariaAutomationContext automation;
    private readonly Func<ITerrariaWorldWatcher> watcherFactory;

    public ZenithStarCatchAutomation(
        TerrariaAutomationContext automation,
        Func<ITerrariaWorldWatcher>? watcherFactory = null)
    {
        this.automation = automation;
        this.watcherFactory = watcherFactory ?? (() => new TerrariaWorldWatcher(observeWorldGeneration: true));
    }

    public static bool IsEnabledFor(AutoCreateWorldSettings settings) => ZenithCursorPath.IsEnabledFor(settings);

    public async Task RunAsync(AutoCreateWorldSettings settings, CancellationToken cancellationToken)
    {
        if (!IsEnabledFor(settings))
        {
            return;
        }

        string stopStage = AutoCreateZenithStarCatchStage.Normalize(settings.ZenithStarCatchStopStage);
        double speedMultiplier = AutoCreateZenithStarCatchSpeed.GetMultiplier(settings.ZenithStarCatchSpeedSliderValue);
        AppLog.ForSource().LogInformation($"Create world automation will catch Zenith stars through {stopStage} at speed {speedMultiplier:0.0}.");

        using ITerrariaWorldWatcher watcher = watcherFactory();
        var path = new ZenithCursorPath(speedMultiplier);
        Rectangle clientBounds = Rectangle.Empty;
        DateTime nextBoundsRefreshUtc = DateTime.MinValue;
        DateTime nextWatcherPollUtc = DateTime.MinValue;
        bool observedTrackedPass = false;
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            while (stopwatch.Elapsed < MaxDuration)
            {
                automation.ThrowIfCancellationRequested(cancellationToken);

                DateTime nowUtc = DateTime.UtcNow;
                if (nowUtc >= nextBoundsRefreshUtc)
                {
                    if (!automation.Window.TryGetClientScreenBounds(out clientBounds) ||
                        clientBounds.Width <= 0 ||
                        clientBounds.Height <= 0)
                    {
                        if (stopwatch.Elapsed > AttachGracePeriod)
                        {
                            AppLog.ForSource().LogInformation("Create world automation could not resolve Terraria client bounds for Zenith star catch.");
                            return;
                        }
                    }
                    else
                    {
                        nextBoundsRefreshUtc = nowUtc + BoundsRefreshInterval;
                    }
                }

                if (nowUtc >= nextWatcherPollUtc)
                {
                    nextWatcherPollUtc = nowUtc + WatcherPollInterval;
                    TerrariaWatchSnapshot snapshot = watcher.Poll();
                    if (!snapshot.IsAttached)
                    {
                        if (stopwatch.Elapsed > AttachGracePeriod)
                        {
                            AppLog.ForSource().LogInformation("Create world automation could not attach watcher during Zenith star catch.");
                            return;
                        }
                    }
                    else
                    {
                        if (snapshot.IsReady && snapshot.IsGameMenu == false)
                        {
                            AppLog.ForSource().LogInformation("Create world automation stopped Zenith star catch after leaving the menu generation screen.");
                            return;
                        }

                        string? currentPassName = snapshot.WorldGeneration.CurrentPassName;
                        if (AutoCreateZenithStarCatchStage.TryGetTrackedPassIndex(currentPassName, out _))
                        {
                            observedTrackedPass = true;
                        }

                        if (observedTrackedPass && AutoCreateZenithStarCatchStage.ShouldStopAtPass(stopStage, currentPassName))
                        {
                            AppLog.ForSource().LogInformation($"Create world automation stopped Zenith star catch at world generation pass '{currentPassName}'.");
                            return;
                        }
                    }
                }

                if (clientBounds.Width > 0 && clientBounds.Height > 0)
                {
                    Point clientPoint = path.Advance(clientBounds.Size, CursorStepInterval);
                    _ = automation.Window.TryMoveScreenCursor(
                        clientBounds.Left + clientPoint.X,
                        clientBounds.Top + clientPoint.Y);
                }

                await automation.DelayAsync(CursorStepInterval, cancellationToken);
            }

            AppLog.ForSource().LogInformation("Create world automation stopped Zenith star catch after reaching the safety timeout.");
        }
        finally
        {
            MoveCursorToSafeRestPosition(clientBounds);
        }
    }

    private void MoveCursorToSafeRestPosition(Rectangle clientBounds)
    {
        if (clientBounds.Width <= 0 || clientBounds.Height <= 0)
        {
            return;
        }

        Rectangle virtualScreen = SystemInformation.VirtualScreen;
        const int padding = 72;
        Point[] candidates =
        [
            new(clientBounds.Left + clientBounds.Width / 2, clientBounds.Top - padding),
            new(clientBounds.Left - padding, clientBounds.Top + clientBounds.Height / 2),
            new(clientBounds.Right + padding, clientBounds.Top + clientBounds.Height / 2),
            new(clientBounds.Left + clientBounds.Width / 2, clientBounds.Bottom + padding)
        ];

        foreach (Point candidate in candidates)
        {
            if (virtualScreen.Contains(candidate) && !clientBounds.Contains(candidate))
            {
                _ = automation.Window.TryMoveScreenCursor(candidate.X, candidate.Y);
                return;
            }
        }

        Point fallback = new(
            Math.Clamp(clientBounds.Left + 8, virtualScreen.Left, virtualScreen.Right - 1),
            Math.Clamp(clientBounds.Top + 8, virtualScreen.Top, virtualScreen.Bottom - 1));
        _ = automation.Window.TryMoveScreenCursor(fallback.X, fallback.Y);
    }
}
