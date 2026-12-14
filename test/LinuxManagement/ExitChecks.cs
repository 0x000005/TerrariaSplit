using System.Diagnostics;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Storage;

internal static class ExitChecks
{
    public static void Run(string root)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1")
            throw new InvalidOperationException("Run the desktop exit test only on an isolated Xvfb display.");
        var paths = new AppContextRuntimeDataPaths(root);
        AppLog.Initialize(new AppLogOptions { FilePath = paths.LogPath });
        var repository = new AppSettingsRepository(paths);
        var settings = repository.Load();
        settings.Advanced.EnableManualSplit = true;
        settings.Hotkeys.ManualSplitKey = "F12";
        settings.Automation.AutoCreate.EnableWorldPool = false;
        settings.Comparison.AutoUpdatePersonalBestData = true;
        settings.Comparison.AskBeforeUpdatingPersonalBestData = false;
        var entry = settings.Route.SplitRoute.First(group => group.Enabled && !group.IsAttached);
        entry.Condition = entry.Condition.GetFactConditions().First().Clone();
        settings.Route.SplitRoute = [entry];
        RouteComparisonService.Capture(settings);
        var save = repository.Save(settings);
        if (save.Failed) throw new IOException(save.Message);

        var data = new SplitTimeSetRepository(paths).ForRoute(settings.Route.ActiveRouteId);
        var window = new OverlayWindow(paths);
        var frame = new DispatcherFrame();
        bool closed = false, closing = false;
        window.Closed += (_, _) => { closed = true; frame.Continue = false; };
        window.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        var watch = Stopwatch.StartNew();
        int sent = 0;
        timer.Tick += (_, _) =>
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) { frame.Continue = false; return; }
            if (sent < 2)
            {
                using var command = Process.Start(new ProcessStartInfo("xdotool", "key F12") { UseShellExecute = false })!;
                if (!command.WaitForExit(1500) || command.ExitCode != 0) throw new InvalidOperationException("Input failed.");
                sent++;
            }
            else if (!closing && data.LoadRunHistories().Count > 0)
            {
                closing = true;
                window.Close();
            }
        };
        timer.Start();
        try { Dispatcher.UIThread.PushFrame(frame); }
        finally { timer.Stop(); }
        if (!closed) throw new TimeoutException($"Desktop did not complete the run and close; sent={sent}, closing={closing}.");
        var persisted = new AppSettingsRepository(paths).Load();
        var history = data.LoadRunHistories().Single();
        if (!SplitConditionDataRows.TryGetSplitTime(persisted, persisted.Comparison.PersonalBestTimes, entry.Id, out var total) ||
            !SplitConditionDataRows.TryGetSplitTime(persisted, history.Splits, entry.Id, out var recorded) ||
            recorded != total || total <= TimeSpan.Zero ||
            !persisted.Comparison.PersonalBestSegmentTimes.ContainsKey(entry.Id))
            throw new InvalidOperationException("The archived time and PB did not survive desktop exit.");
        Console.WriteLine("PASS: real overlay hotkeys, completion, PB persistence and shutdown.");
    }
}
