using System.Diagnostics;
using System.Drawing;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;
using static TerrariaSplit.Terraria.Automation.ZenithCursorPath;

namespace TerrariaSplit.Linux.Zenith;

/// <summary>Moves the system pointer only inside the same verified foreground X11 game window.</summary>
public static class LinuxZenithStarCatchAutomation
{
    public static bool IsEnabledFor(AutoCreateWorldSettings settings) => ZenithCursorPath.IsEnabledFor(settings);

    /// <summary>Call after the client has acknowledged its world-generation screen, before waiting for the completed save.</summary>
    public static async Task RunAsync(LinuxTerrariaProcessInfo process, AutoCreateWorldSettings settings,
        X11ForegroundInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(input);
        if (!IsEnabledFor(settings)) return;
        cancellationToken.ThrowIfCancellationRequested();
        if (!LinuxGameSupport.CanAttempt(TerrariaFeature.ForegroundWorldCreation, process.GameVersion))
            throw new InvalidOperationException($"Native Linux Zenith star catch requires Terraria {LinuxGameSupport.Family}.");
        await RunCoreAsync(settings, new NativeSession(process, input), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task RunCoreAsync(AutoCreateWorldSettings settings, ILinuxZenithStarCatchSession session, CancellationToken token)
    {
        if (!IsEnabledFor(settings)) return;
        string stopStage = AutoCreateZenithStarCatchStage.Normalize(settings.ZenithStarCatchStopStage);
        double speed = AutoCreateZenithStarCatchSpeed.GetMultiplier(settings.ZenithStarCatchSpeedSliderValue);
        var path = new ZenithCursorPath(speed);
        LinuxZenithGenerationSnapshot? observed = null;
        TimeSpan nextRead = TimeSpan.Zero;
        TimeSpan? unresolvedSince = null;
        bool moved = false;
        AppLog.Event(LogLevel.Information, "LinuxZenith", "star-catch.started", new { stopStage, speed });
        try
        {
            while (session.Elapsed < MaxDuration)
            {
                token.ThrowIfCancellationRequested();
                session.RequireForeground();
                if (session.Elapsed >= nextRead)
                {
                    nextRead = session.Elapsed + WatcherPollInterval;
                    LinuxZenithGenerationSnapshot current;
                    try
                    {
                        current = session.Read();
                        unresolvedSince = null;
                    }
                    catch (InvalidDataException)
                    {
                        // Pass changes can race the read. Discard the old authorization to
                        // move and retry briefly; never keep sweeping from a stale snapshot.
                        observed = null;
                        unresolvedSince ??= session.Elapsed;
                        if (session.Elapsed - unresolvedSince.Value >= AttachGracePeriod) throw;
                        await session.DelayAsync(CursorStepInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    if (!current.IsGameMenu || !current.IsGenerating)
                    {
                        AppLog.Event(LogLevel.Information, "LinuxZenith", "star-catch.generation-ended");
                        return;
                    }
                    if (current.CurrentPassName is null)
                    {
                        // Wait for the first pass without moving, including on slow
                        // machines. A released controller ends an active sweep.
                        if (moved) return;
                        await session.DelayAsync(WatcherPollInterval, token).ConfigureAwait(false);
                        continue;
                    }
                    if (current.Screen.Width <= 0 || current.Screen.Height <= 0 || string.IsNullOrWhiteSpace(current.CurrentPassName))
                        throw new InvalidDataException("Live generation pass and viewport are required for Zenith star catch.");
                    observed = current;
                    // A first sample already beyond the selected stage must not start a sweep.
                    if (AutoCreateZenithStarCatchStage.ShouldStopAtPass(stopStage, current.CurrentPassName))
                    {
                        AppLog.Event(LogLevel.Information, "LinuxZenith", "star-catch.stop-pass", new { current.CurrentPassName, stopStage, moved });
                        return;
                    }
                }
                if (observed is { } generation)
                {
                    session.Move(path.Advance(generation.Screen, CursorStepInterval), generation.Screen);
                    moved = true;
                }
                await session.DelayAsync(CursorStepInterval, token).ConfigureAwait(false);
            }
            AppLog.Event(LogLevel.Information, "LinuxZenith", "star-catch.safety-timeout");
        }
        finally
        {
            if (moved) RestPointer(session);
        }
    }

    private static void RestPointer(ILinuxZenithStarCatchSession session)
    {
        try
        {
            session.RequireForeground();
            LinuxZenithGenerationSnapshot current = session.Read();
            // Unlike a desktop-wide rest point, this stays within the input session's verified target.
            if (current.IsGameMenu && current.IsGenerating && current.CurrentPassName is not null &&
                current.Screen.Width > 0 && current.Screen.Height > 0)
                session.Move(new Point(Math.Min(8, current.Screen.Width - 1), Math.Min(8, current.Screen.Height - 1)), current.Screen);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            AppLog.Event(LogLevel.Warning, "LinuxZenith", "star-catch.rest-unavailable", new { detail = exception.Message });
        }
    }

    private sealed class NativeSession(LinuxTerrariaProcessInfo process, X11ForegroundInput input) : ILinuxZenithStarCatchSession
    {
        private readonly LinuxZenithGenerationObserver observer = new(process);
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        public TimeSpan Elapsed => stopwatch.Elapsed;
        public void RequireForeground()
        {
            if (!input.TryGetForeground(out _, out string detail)) throw new InvalidOperationException(detail);
        }
        public LinuxZenithGenerationSnapshot Read() => observer.Read();
        public void Move(Point point, Size screen)
        {
            if (!input.TryPositionClient(point, screen, out string detail)) throw new InvalidOperationException(detail);
        }
        public Task DelayAsync(TimeSpan delay, CancellationToken token) => Task.Delay(delay, token);
    }
}

internal interface ILinuxZenithStarCatchSession
{
    TimeSpan Elapsed { get; }
    void RequireForeground();
    LinuxZenithGenerationSnapshot Read();
    void Move(Point point, Size screen);
    Task DelayAsync(TimeSpan delay, CancellationToken token);
}
