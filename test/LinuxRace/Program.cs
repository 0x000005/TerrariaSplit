using System.Diagnostics;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.Determinism;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Configuration;

if (args is ["--panel"] or ["--panel", "--render"])
{
    RacePanelSmoke.Run(args.Length == 2);
    return;
}

if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE") != "Native" ||
    LinuxTerrariaProcessDiscovery.Discover().Count != 0)
    throw new InvalidOperationException("Run the native Race smoke on an isolated Linux display without a running game.");

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
using var race = new TerrariaRaceWorldLockService();
string privateGame = LinuxRacePaths.GameRoot;
Console.WriteLine("Private native Race launch: " + privateGame);
try
{
    if (args is ["--room", string server, string worldFixture])
    {
        Environment.ExitCode = NativeRoomSmoke.Run(server, worldFixture);
        return;
    }
    await LinuxRaceRuntime.EnsureStartedAsync(timeout.Token);
    var opened = await race.OpenRaceMenuAsync(new RaceInGameSnapshot(1, true, RaceInGamePageKind.Home,
        "Race", "Local test", "Close", []), timeout.Token);
    if (!opened.Succeeded) throw new InvalidOperationException(opened.Message);
    Console.WriteLine("PASS: native menu, isolated saves and runtime handshake");
    // Back-to-back menu, heartbeat and preparation calls must not lose a connection
    // while the previous peer disconnects. Use the actual Mono payload, not a mock.
    const int exchanges = 500;
    for (int i = 0; i < exchanges; i++)
    {
        var exchange = await race.ExchangeRaceMenuAsync(1, null, timeout.Token);
        if (!exchange.Succeeded) throw new InvalidOperationException($"Menu exchange {i + 1}/{exchanges}: {exchange.Message}");
    }
    Console.WriteLine($"PASS: {exchanges} consecutive native menu exchanges");
    if (args is [string fixture])
    {
        string world = Path.Combine(LinuxRacePaths.SaveRoot, "Worlds", "Race.wld");
        File.Copy(fixture, world);
        if (!RaceWorldFileValidator.TryReadWorldIdentity(world, out var identity, out var detail) || identity is null)
            throw new InvalidOperationException(detail);
        var rules = new RaceDeterminismPackage(RaceDeterminismProtocol.CurrentVersion, Guid.NewGuid().ToString("N"),
            Convert.ToBase64String(new byte[RaceDeterminismProtocol.EntropySeedLength]), RaceDeterminismProtocol.TerrariaCompatibilityId,
            (RaceDeterminismCapability)RaceDeterminismProtocol.KnownCapabilities, RaceDeterminismProtocol.CurrentChancePolicyVersion);
        var plan = new TerrariaPlanteraBulbPlanner().Create(world, identity.WorldId, identity.UniqueId,
            rules.GetEntropySeed(), rules.ProtocolVersion);
        var target = new TerrariaRaceWorldLockTarget(world, identity.WorldId, identity.UniqueId,
            new(rules.ProtocolVersion, rules.EpochId, rules.EntropySeedBase64, rules.TerrariaCompatibilityId,
                (int)rules.EnabledCapabilities, rules.ChancePolicyVersion, rules.CreateDigest()),
            plan, true, true, RaceBossPenalty.NormalizeEnabledKinds(0), RaceBossPenalty.DefaultSchedule.Encode());
        var player = new TerrariaRaceInitialPlayerConfiguration("RaceFixture", "", AutoCreatePlayerDifficulty.Softcore);
        var locked = await race.LockAsync(target, player,
            "Use the assigned race world.", timeout.Token, stage => Console.WriteLine("Preparation: " + stage));
        if (!locked.Succeeded || !race.IsLocked || locked.Message != rules.CreateDigest())
            throw new InvalidOperationException("Native Race configuration failed: " + locked.Message);
        Console.WriteLine("PASS: player provisioning, world lock and full rule package");
        if (Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_RECOVER") == "1")
        {
            var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Exited() => exit.TrySetResult();
            LinuxRaceRuntime.ClientExited += Exited;
            try
            {
                if (locked.ProcessId is not int pid ||
                    File.ResolveLinkTarget($"/proc/{pid}/exe", true)?.FullName != LinuxRaceRuntime.Executable)
                    throw new InvalidOperationException("The simulated exit requires the exact private fixture process.");
                using var testGame = Process.GetProcessById(pid);
                testGame.Kill();
                await testGame.WaitForExitAsync(timeout.Token);
                await exit.Task.WaitAsync(TimeSpan.FromSeconds(10), timeout.Token);
                var released = await race.UnlockAsync(timeout.Token);
                if (!released.Succeeded) throw new InvalidOperationException(released.Message);
                await LinuxRaceRuntime.EnsureStartedAsync(timeout.Token);
                locked = await race.LockAsync(target, player, "Use the assigned race world.", timeout.Token);
                if (!locked.Succeeded || !race.IsLocked || locked.ProcessId == pid || locked.Message != rules.CreateDigest())
                    throw new InvalidOperationException("Could not recover the same world and rule package: " + locked.Message);
                Console.WriteLine("PASS: private client exit, fresh process, same world and rules reattached");
            }
            finally { LinuxRaceRuntime.ClientExited -= Exited; }
        }
        using var watcher = new LinuxTerrariaWorldWatcher();
        watcher.SelectRaceClient(LinuxRaceRuntime.Executable);
        var menu = watcher.Poll();
        if (menu.ProcessId != locked.ProcessId) throw new InvalidOperationException("The observer did not bind to the Race game.");
        var start = await race.StartRaceAsync(TimeSpan.FromSeconds(1), "{0}", timeout.Token);
        if (!start.Succeeded) throw new InvalidOperationException(start.Message);
        while (watcher.Poll().IsGameMenu != false) await Task.Delay(100, timeout.Token);
        Console.WriteLine("PASS: entered Race world");
        var reset = await race.PrepareRestartAsync(timeout.Token);
        if (!reset.Succeeded) throw new InvalidOperationException(reset.Message);
        while (watcher.Poll().IsGameMenu != true) await Task.Delay(100, timeout.Token);
        var secondLock = await race.LockAsync(target, player, "Use the assigned race world.", timeout.Token);
        if (!secondLock.Succeeded) throw new InvalidOperationException(secondLock.Message);
        var secondStart = await race.StartRaceAsync(TimeSpan.FromSeconds(1), "{0}", timeout.Token);
        if (!secondStart.Succeeded) throw new InvalidOperationException(secondStart.Message);
        while (watcher.Poll().IsGameMenu != false) await Task.Delay(100, timeout.Token);
        Console.WriteLine("PASS: entered Race world a second time");
        var secondReset = await race.PrepareRestartAsync(timeout.Token);
        if (!secondReset.Succeeded) throw new InvalidOperationException(secondReset.Message);
        while (watcher.Poll().IsGameMenu != true) await Task.Delay(100, timeout.Token);
        var unlock = await race.UnlockAsync(timeout.Token);
        if (!unlock.Succeeded) throw new InvalidOperationException(unlock.Message);
        Console.WriteLine("PASS: restart, return to menu and unlock");
    }
    var closed = await race.CloseRaceMenuAsync(timeout.Token);
    if (!closed.Succeeded) throw new InvalidOperationException(closed.Message);
    Console.WriteLine("PASS: native menu exchange and release");
    LinuxRaceRuntime.EndSession();
    using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    while (LinuxRaceRuntime.IsRunning) await Task.Delay(100, shutdown.Token);
    Console.WriteLine("PASS: private client exited normally");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
finally
{
    foreach (var process in Process.GetProcesses())
    {
        using (process)
        {
            try
            {
                if (File.ResolveLinkTarget($"/proc/{process.Id}/exe", true)?.FullName !=
                    Path.Combine(privateGame, "TerrariaSplit.RaceHost.bin.x86_64")) continue;
                process.Kill();
                // The Avalonia dispatcher has already stopped on a failed --room run.
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
        }
    }
    LinuxRaceRuntime.Close();
}
