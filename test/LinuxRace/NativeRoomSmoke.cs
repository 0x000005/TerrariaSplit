using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using TerrariaSplit.Application;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Desktop.Runtime;
using TerrariaSplit.Domain;
using TerrariaSplit.Models;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;
using TerrariaSplit.UI;

internal sealed class NativeRoomSmoke : Avalonia.Application
{
    private static string url = "", fixture = "";
    public static int Run(string server, string world)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Host != "127.0.0.1" || uri.Scheme != "http" ||
            Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1")
            throw new InvalidOperationException("This test requires an isolated display and a loopback Race server.");
        url = server;
        fixture = Path.GetFullPath(world);
        try
        {
            return AppBuilder.Configure<NativeRoomSmoke>().UsePlatformDetect()
                .StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        }
        finally { AppLog.Provider.Dispose(); }
    }

    public override void Initialize() => TerrariaSplit.Desktop.Theme.ManagementTheme.Install(this);
    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = (IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
        var owner = new Window { Width = 200, Height = 100, Title = "Isolated Race test" };
        desktop.MainWindow = owner;
        owner.Opened += async (_, _) =>
        {
            int result = 1;
            try { await ExerciseAsync(owner); result = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { desktop.Shutdown(result); }
        };
        base.OnFrameworkInitializationCompleted();
    }

    private static async Task ExerciseAsync(Window owner)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        var directory = Path.GetFullPath(Path.Combine("test", "Temp", "LinuxRace", Guid.NewGuid().ToString("N")));
        var paths = new AppContextRuntimeDataPaths(directory);
        AppLog.Initialize(new AppLogOptions { FilePath = paths.LogPath, MinimumLevel = Microsoft.Extensions.Logging.LogLevel.Information });
        Console.WriteLine("Race log: " + paths.LogPath);
        using var watcher = new LinuxTerrariaWorldWatcher();
        using var timer = new DesktopRunSession(a => Dispatcher.UIThread.Post(a), paths: paths, watcher: watcher);
        AppLog.SetMinimumLevel("INFO");
        var worldLock = new TerrariaRaceWorldLockService();
        using var shell = new RaceShell(new SettingsSnapshotFactory(), AppLog.ForSource(),
            () => timer.CurrentSettings, () => timer.BaseSettings, () => timer.ViewState, () => "1.4.6.2",
            p => timer.ExecuteCommand(AppCommand.ApplyRouteOverride(p)), () => timer.ExecuteCommand(AppCommand.ClearRouteOverride()),
            settings => timer.ExecuteCommand(AppCommand.UpdateRaceSettings(settings)).Succeeded, e => timer.Dispatch(e),
            (_, _) => Task.FromResult(false), owner, () => { }, () => timer.ExecuteCommand(AppCommand.ResetRun(false, false, true)),
            worldLock, (_, _) => { }, Path.Combine(paths.DataDirectory, "RaceIcons"));
        timer.PresentationEffectRequested += effect =>
        {
            if (effect is QueueRaceProgressReportsEffect progress)
                shell.QueueProgressReports(progress.RunStarted, progress.RunCompleted);
            if (effect is ResetRaceProgressReportsEffect) shell.ResetReportedProgress();
        };
        timer.RaceDisplayInvalidated += shell.RefreshDisplay;
        await using var peer = new RaceClientSession(TerrariaRacePlatform.WindowsX86);
        async Task WaitAsync(Func<bool> condition, string step)
        {
            var watch = Stopwatch.StartNew();
            string? lastState = null;
            while (!condition())
            {
                string state = $"room={shell.State?.Status} locked={worldLock.IsLocked} pid={watcher.CurrentProcess?.ProcessId} " +
                    $"menu={timer.WatchSnapshot.IsGameMenu} phase={timer.RuntimeSnapshot.TimerPhase} " +
                    string.Join(", ", shell.State?.Players.Select(p =>
                        $"{p.Nickname} {p.PlayerFileStatus}/{p.WorldFileStatus}/{p.RngControlStatus}") ?? []);
                if (state != lastState)
                {
                    Console.WriteLine($"[{watch.Elapsed.TotalSeconds:F1}s] {step}: {state}");
                    lastState = state;
                }
                if (watch.Elapsed.TotalSeconds > 64)
                    throw new TimeoutException(step + ": " + state + "; " + timer.WatchSnapshot.Status);
                timer.Tick();
                await Task.Delay(50, token);
            }
            Console.WriteLine("PASS: " + step);
        }
        await LinuxRaceRuntime.EnsureStartedAsync(token);
        watcher.SelectRaceClient(LinuxRaceRuntime.Executable);
        shell.SaveDraftState(shell.DraftState with { ServerUrl = url, Nickname = "LinuxHost" });
        shell.SaveRaceEnabled(true);
        shell.OpenInGameMenu();
        shell.OpenPanel();
        await WaitAsync(() => timer.WatchSnapshot.IsReady && timer.WatchSnapshot.IsGameMenu == true, "native Race main menu");
        var imported = RaceWorldImport.Read(fixture, shell.BuildWorldSettings(shell.WorldSetupSettings));
        var upload = await shell.UploadWorldAsync(url, "LinuxHost", fixture, imported.WorldSettings, imported.SeedText, cancellationToken: token);
        if (upload.Value is not { } room || !upload.Succeeded) throw new InvalidOperationException(upload.Message);
        var join = await peer.JoinRoomAsync(url, new RaceRoomJoinRequest(room.RoomCode, "Peer", RaceTerrariaCompatibility.WindowsId), token);
        if (!join.Succeeded) throw new InvalidOperationException(join.Message);
        bool HostReady() => shell.State is { } state && state.RoomCode == room.RoomCode &&
            state.Players.Any(p => p.IsHost && p.PlayerFileStatus == RacePlayerFileStatus.Ready && p.WorldReady) && worldLock.IsLocked;
        await WaitAsync(HostReady, "server received actual private-game preparation");
        var game = watcher.CurrentProcess ?? throw new InvalidOperationException("Game not observed.");
        if (game.ExecutablePath != LinuxRaceRuntime.Executable || !LinuxTerrariaProcessDiscovery.IsCurrent(game))
            throw new InvalidOperationException("Unexpected game identity.");
        using (var child = Process.GetProcessById(game.ProcessId))
        {
            child.Kill();
            await child.WaitForExitAsync(token);
        }
        await WaitAsync(() => !worldLock.IsLocked && peer.State?.Players.Any(p => p.IsHost &&
            p.PlayerFileStatus == RacePlayerFileStatus.Waiting) == true, "peer observed waiting after private process exit");
        await shell.RecoverPrivateClientAsync(token);
        await WaitAsync(HostReady, "same room and world reattached via desktop recovery");
        var rng = room.WorldSettings?.RngControlEnabled == false ? RaceRngControlStatus.NotEnabled : RaceRngControlStatus.Enabled;
        var preparation = await peer.UpdatePreparationStatusAsync(RacePlayerFileStatus.Ready, RaceWorldFileStatus.Ready,
            rng, cancellationToken: token);
        if (!preparation.Succeeded) throw new InvalidOperationException(preparation.Message);
        var ready = await peer.SetReadyAsync(true, token);
        if (!ready.Succeeded) throw new InvalidOperationException(ready.Message);
        await WaitAsync(() => shell.State?.Status == RaceRoomStatus.Ready, "room ready after recovery");
        var start = await shell.StartAsync();
        if (!start.Succeeded) throw new InvalidOperationException(start.Message);
        await WaitAsync(() => timer.WatchSnapshot.IsGameMenu == false && timer.RuntimeSnapshot.TimerPhase == SplitTimerPhase.Running,
            "live synchronized start entered the assigned world and started the timer");
        var reset = await worldLock.PrepareRestartAsync(token);
        if (!reset.Succeeded) throw new InvalidOperationException(reset.Message);
        await WaitAsync(() => timer.WatchSnapshot.IsGameMenu == true, "returned to native menu");
        await shell.CloseRoomAsync();
        await WaitAsync(() => !shell.IsInRoom && !worldLock.IsLocked, "room closed and local world unlocked");
        shell.SaveRaceEnabled(false);
        LinuxRaceRuntime.EndSession();
        await WaitAsync(() => !LinuxRaceRuntime.IsRunning, "private game closed normally");
        if (timer.CurrentRouteTimeSets.LoadRunHistories().Count != 0)
            throw new InvalidOperationException("Race generated ordinary history.");
        Console.WriteLine("PASS: no ordinary route history produced by the Race run");
    }
}
