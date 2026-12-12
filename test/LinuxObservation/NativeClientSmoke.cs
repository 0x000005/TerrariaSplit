using System.Diagnostics;
using System.Text;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Domain;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Models;

internal static class NativeClientSmoke
{
    internal static bool LiveWslg => OperatingSystem.IsLinux() && File.Exists("/mnt/wslg/versions.txt") &&
        Environment.GetEnvironmentVariable("DISPLAY") == ":0" &&
        Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE") == "Native" &&
        Environment.GetEnvironmentVariable("TERRARIA_SPLIT_WSLG_INPUT_TEST") == "I_ACCEPT_VISIBLE_GAME_INPUT";

    public static async Task RunAsync(string clientPath, string savePath, int durationSeconds)
    {
        if (!LiveWslg && Environment.GetEnvironmentVariable("DISPLAY") != ":149")
            throw new InvalidOperationException("The native client smoke requires its private Xvfb :149 display.");
        Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
        Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
        if (durationSeconds is < 10 or > 1800)
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        string tempRoot = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "test", "Temp", "LinuxObservation"));
        savePath = Path.GetFullPath(savePath);
        if (!savePath.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Native smoke saves must be inside test/Temp/LinuxObservation.");
        if (LinuxTerrariaProcessDiscovery.Discover().Count != 0)
            throw new InvalidOperationException("A native Terraria client is already running; the smoke will not share it.");
        long planBefore = Stopwatch.GetTimestamp();
        IReadOnlyList<SplitDefinition> defaultDefinitions = SplitCatalog.Build(AppSettingsDefaults.Create());
        IReadOnlySet<string> defaultKeys = RuntimeObservedFactKeys.FromDefinitions(defaultDefinitions);
        Console.WriteLine($"DEFAULT_ROUTE_PLAN_STARTUP costMs={Stopwatch.GetElapsedTime(planBefore).TotalMilliseconds:F3}; splits={defaultDefinitions.Count}; keys={defaultKeys.Count}");
        bool fullscreen = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_FULLSCREEN") == "1";
        if (LiveWslg)
        {
            if (fullscreen || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_HOTKEY") != "1" ||
                Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_INSTALLED") == "1")
                throw new InvalidOperationException("The visible WSLg test requires a fresh windowed F7 run.");
            savePath = Path.Combine(tempRoot, "wslg-" + Guid.NewGuid().ToString("N"));
        }
        else if (fullscreen)
        {
            if (savePath != Path.Combine(tempRoot, "client-saves"))
                throw new InvalidOperationException("Fullscreen mode uses only a fresh isolated test profile.");
            savePath = Path.Combine(tempRoot, "fullscreen-" + Guid.NewGuid().ToString("N"));
        }
        Directory.CreateDirectory(savePath);
        string logPath = Path.Combine(tempRoot, $"native-{Guid.NewGuid():N}.log");
        AppLog.Initialize(new AppLogOptions { FilePath = logPath, FallbackDirectory = tempRoot,
            MinimumLevel = Microsoft.Extensions.Logging.LogLevel.Information });
        string config = Path.Combine(savePath, "config.json");
        if (!File.Exists(config))
            await File.WriteAllTextAsync(config, LiveWslg ? """
                {"Language":"zh-Hans","Fullscreen":false,"DisplayWidth":800,"DisplayHeight":624,"MusicVolume":0.0,"SoundVolume":0.0,"AmbientVolume":0.0}
                """ : fullscreen ? """
                {"Language":"en-US","Fullscreen":true,"WindowBorderless":false,"DisplayWidth":800,"DisplayHeight":600,"UIScale":1.0,"MusicVolume":0.0,"SoundVolume":0.0,"AmbientVolume":0.0}
                """ : """
                {"Language":"en-US","Fullscreen":false,"DisplayWidth":1024,"DisplayHeight":768,"MusicVolume":0.0,"SoundVolume":0.0,"AmbientVolume":0.0}
                """, new UTF8Encoding(false));
        var start = new ProcessStartInfo(clientPath)
        {
            WorkingDirectory = Path.GetDirectoryName(clientPath)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("-savedirectory");
        start.ArgumentList.Add(savePath);
        start.Environment["MONO_IOMAP"] = "all";
        start.Environment["SDL_VIDEODRIVER"] = "x11";
        start.Environment["SDL_AUDIODRIVER"] = "dummy";
        start.Environment["FNA3D_FORCE_DRIVER"] = "OpenGL";
        start.Environment["LIBGL_ALWAYS_SOFTWARE"] = "1";
        start.Environment["LD_LIBRARY_PATH"] = Path.Combine(start.WorkingDirectory, "lib64") + ":" +
            Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        start.Environment.Remove("WAYLAND_DISPLAY");
        start.Environment["XDG_SESSION_TYPE"] = "x11";
        using Process client = Process.Start(start) ?? throw new InvalidOperationException("Native client did not start.");
        Task<string> stdout = client.StandardOutput.ReadToEndAsync();
        Task<string> stderr = client.StandardError.ReadToEndAsync();
        Console.WriteLine($"CLIENT_STARTED pid={client.Id}; display={Environment.GetEnvironmentVariable("DISPLAY")}; saves={savePath}");
        using var watcher = new LinuxTerrariaWorldWatcher();
        string[] keys = ["boss:king-slime:defeated", "boss:wall-of-flesh:defeated", "item:3507:owned-count", "item:3509:owned-count", "item:3506:owned-count", "npc:22:present", "biome:forest:active", "biome:desert:active"];
        watcher.SetObservedFactKeys(keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var costs = new List<double>();
        var worldCosts = new List<double>();
        bool sawMenu = false, sawWorld = false, sawEntry = false;
        Task? automation = null;
        DateTime? worldReadyUtc = null;
        string? previous = null;
        var clock = Stopwatch.StartNew();
        try
        {
            while (!client.HasExited && clock.Elapsed < TimeSpan.FromSeconds(durationSeconds))
            {
                long before = Stopwatch.GetTimestamp();
                TerrariaWatchSnapshot snapshot = watcher.Poll();
                double milliseconds = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                if (snapshot.IsReady) costs.Add(milliseconds);
                if (snapshot.IsReady && snapshot.IsGameMenu == false) worldCosts.Add(milliseconds);
                sawMenu |= snapshot.IsReady && snapshot.IsGameMenu == true;
                sawWorld |= snapshot.IsReady && snapshot.IsGameMenu == false;
                sawEntry |= snapshot.EnteredWorld;
                if (snapshot.IsReady && snapshot.IsGameMenu == true && automation is null)
                {
                    if (watcher.CurrentProcess?.ProcessId != client.Id)
                        throw new InvalidOperationException("The test will only operate its own client.");
                    Console.WriteLine($"CLIENT_IDENTITY {watcher.CurrentProcess}");
                    if (fullscreen)
                    {
                        using var input = new X11ForegroundInput(watcher.CurrentProcess!);
                        if (!input.TryGetForeground(out var clientWindow, out string detail) || clientWindow is null)
                            throw new InvalidOperationException(detail);
                        Console.WriteLine($"AUTOMATION: fullscreen requested 800x600, X11 client={clientWindow.ClientSize}, screen={clientWindow.ScreenSize}");
                    }
                    automation = NativeAutomationScenario.RunAutomationAsync(watcher.CurrentProcess!, savePath);
                }
                if (automation?.IsCompleted == true) await automation;
                string state = $"ready={snapshot.IsReady}; menu={snapshot.IsGameMenu}; stage={watcher.GetDiagnostics().Stage}; " +
                    string.Join("; ", snapshot.Facts.Values.Select(pair => $"{pair.Key}={FormatFact(pair.Value)}"));
                if (state != previous || snapshot.EnteredWorld)
                {
                    Console.WriteLine($"SAMPLE {clock.Elapsed.TotalSeconds:F2}s entry={snapshot.EnteredWorld}; costMs={milliseconds:F3}; {state}");
                    Console.WriteLine($"LAYOUT {watcher.GetDiagnostics().LayoutProbe.LastError}");
                    previous = state;
                }
                if (automation?.IsCompletedSuccessfully == true && snapshot.IsGameMenu == false)
                {
                    worldReadyUtc ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - worldReadyUtc >= TimeSpan.FromSeconds(3))
                    {
                        CheckWorldFacts(watcher.CurrentProcess!, keys);
                        if (Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_INVENTORY") == "1")
                            await VerifyInventoryTransitionAsync(watcher);
                        await BenchmarkDefaultRouteAsync(watcher.CurrentProcess!, defaultDefinitions, defaultKeys);
                        break;
                    }
                }
                await Task.Delay(20);
            }
            Console.WriteLine($"CLIENT_RESULT menu={sawMenu}; world={sawWorld}; entry={sawEntry}; samples={costs.Count}");
            if (costs.Count > 0)
            {
                costs.Sort();
                Console.WriteLine($"POLL_COST meanMs={costs.Average():F3}; p50Ms={costs[costs.Count / 2]:F3}; p95Ms={costs[(int)((costs.Count - 1) * .95)]:F3}; maxMs={costs[^1]:F3}");
            }
            if (worldCosts.Count > 0)
            {
                worldCosts.Sort();
                Console.WriteLine($"WORLD_POLL_COST samples={worldCosts.Count}; meanMs={worldCosts.Average():F3}; p50Ms={worldCosts[worldCosts.Count / 2]:F3}; p95Ms={worldCosts[(int)((worldCosts.Count - 1) * .95)]:F3}; maxMs={worldCosts[^1]:F3}");
            }
            if (!sawMenu) throw new InvalidOperationException("The real native client never published a ready menu snapshot.");
            if (!sawWorld || !sawEntry || automation?.IsCompletedSuccessfully != true)
                throw new InvalidOperationException("The real native client did not complete automatic creation and menu-to-world entry.");
            if (Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_ZENITH") is string stage)
            {
                await AppLog.Provider.FlushAsync(TimeSpan.FromSeconds(5));
                string? stop = File.ReadLines(logPath).FirstOrDefault(line => line.Contains("star-catch.stop-pass", StringComparison.Ordinal));
                if (stop is null || !stop.Contains(stage, StringComparison.Ordinal) || !stop.Contains("\"moved\":true", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"No confirmed pointer sweep and stop at {stage}. See {logPath}.");
                Console.WriteLine("PASS: verified live generation sweep: " + stop);
            }
        }
        finally
        {
            if (!client.HasExited) client.Kill(entireProcessTree: true);
            await client.WaitForExitAsync();
            await File.WriteAllTextAsync(Path.Combine(savePath, "client.stdout.log"), await stdout, new UTF8Encoding(false));
            await File.WriteAllTextAsync(Path.Combine(savePath, "client.stderr.log"), await stderr, new UTF8Encoding(false));
            Console.WriteLine($"CLIENT_STOPPED exit={client.ExitCode}");
            AppLog.Provider.Dispose();
        }
    }

    private static async Task VerifyInventoryTransitionAsync(LinuxTerrariaWorldWatcher watcher)
    {
        // Only the new test character on :149. Use ordinary game input; never
        // change inventory, world state or process memory via the observer.
        using var input = new X11ForegroundInput(watcher.CurrentProcess!);
        if (!input.TryGetForeground(out var window, out string error) || window is null ||
            !input.TryPositionClient(new(window.ClientSize.Width / 2 + 100, window.ClientSize.Height / 2),
                window.ClientSize, out error)) throw new InvalidOperationException(error);
        int CountTools(TerrariaWatchSnapshot snapshot) => snapshot.Facts.Values
            .Where(pair => pair.Key.StartsWith("item:", StringComparison.Ordinal) && pair.Key.EndsWith(":owned-count", StringComparison.Ordinal))
            .Sum(pair => (int)pair.Value.AsInteger()!);
        async Task PressAsync(char key, int duration)
        {
            if (!input.TrySetKey(key, true, out string detail)) throw new InvalidOperationException(detail);
            try { await Task.Delay(duration); }
            finally { if (!input.TrySetKey(key, false, out detail)) throw new InvalidOperationException(detail); }
        }
        async Task WaitForCount(int expected)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(4))
            {
                var sample = watcher.Poll();
                if (sample.IsReady && sample.IsGameMenu == false && CountTools(sample) == expected) return;
                await Task.Delay(20);
            }
            throw new InvalidOperationException($"Expected {expected} starting tools in the live inventory.");
        }
        await WaitForCount(3);
        await PressAsync('1', 100);
        await PressAsync('t', 90);
        await WaitForCount(2);
        await Task.Delay(1100);
        await PressAsync('d', 390);
        await WaitForCount(3);
        Console.WriteLine("PASS: live inventory transitions after dropping and recovering a starting tool (3 -> 2 -> 3).");
    }

    private static void CheckWorldFacts(LinuxTerrariaProcessInfo process, string[] keys)
    {
        using var lateWatcher = new LinuxTerrariaWorldWatcher();
        lateWatcher.SetObservedFactKeys(keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
        TerrariaWatchSnapshot late = lateWatcher.Poll();
        if (!late.IsReady || late.IsGameMenu != false || late.EnteredWorld)
            throw new InvalidOperationException("Attaching inside a real world must not produce a menu-to-world entry event.");
        var memory = new LinuxProcessMemoryReader(process);
        MonoRuntimeLayout layout = MonoRuntimeLayout.Resolve(process, memory);
        var reader = new MonoGameFactReader();
        long before = Stopwatch.GetTimestamp();
        TerrariaGameFacts all = reader.Read(memory, layout, null);
        double fullCost = Stopwatch.GetElapsedTime(before).TotalMilliseconds;
        if (all.Values.Any(pair => pair.Value.Kind == FactValueKind.Unknown))
            throw new InvalidOperationException("A real initialized world returned Unknown Boss/item/NPC/biome facts.");
        int items = all.Values.Count(pair => SplitCatalog.TryParseItemFactKey(pair.Key, out _) && pair.Value.AsInteger() > 0);
        int npcs = all.Values.Count(pair => SplitCatalog.TryParseNpcPresentFactKey(pair.Key, out _) && pair.Value.AsBoolean() == true);
        int biomes = all.Values.Count(pair => SplitCatalog.TryParseBiomeActiveFactKey(pair.Key, out _) && pair.Value.AsBoolean() == true);
        if (items < 3 || npcs < 1 || biomes < 1)
            throw new InvalidOperationException($"The real initial player/world facts are incomplete: items={items}; NPCs={npcs}; biomes={biomes}.");
        Console.WriteLine($"ALL_FACTS count={all.Values.Count}; fields={layout.FieldCount}; costMs={fullCost:F3}; items={items}; NPCs={npcs}; biomes={biomes}");
        foreach (var pair in all.Values.Where(pair => pair.Value.AsBoolean() == true || pair.Value.AsInteger() > 0))
            Console.WriteLine($"KNOWN_ACTIVE {pair.Key}={FormatFact(pair.Value)}");
        Console.WriteLine("PASS: real menu entry, no entry on late attach, and known Boss/item/NPC/biome facts.");
    }

    private static string FormatFact(FactValue fact) => fact.Kind switch
    {
        FactValueKind.Boolean => fact.BooleanValue.ToString(),
        FactValueKind.Integer => fact.IntegerValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "Unknown"
    };

    private static async Task BenchmarkDefaultRouteAsync(LinuxTerrariaProcessInfo process,
        IReadOnlyList<SplitDefinition> definitions, IReadOnlySet<string> keys)
    {
        if (keys.Count == 0) throw new InvalidOperationException("The real default route has no observed keys.");
        using var watcher = new LinuxTerrariaWorldWatcher();
        watcher.SetObservedFactKeys(keys);
        for (int index = 0; index < 10; index++)
        {
            TerrariaWatchSnapshot warm = watcher.Poll();
            if (!warm.IsReady || warm.IsGameMenu != false || warm.EnteredWorld || warm.ProcessId != process.ProcessId)
                throw new InvalidOperationException("The default-route benchmark lost its bound in-world client.");
            await Task.Delay(5);
        }
        var costs = new List<double>(500);
        for (int index = 0; index < 500; index++)
        {
            long before = Stopwatch.GetTimestamp();
            TerrariaWatchSnapshot snapshot = watcher.Poll();
            costs.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
            if (!snapshot.IsReady || snapshot.IsGameMenu != false || snapshot.Facts.Values.Any(pair => pair.Value.Kind == FactValueKind.Unknown))
                throw new InvalidOperationException("The real default route returned unavailable or Unknown facts.");
            await Task.Delay(5);
        }
        costs.Sort();
        Console.WriteLine($"DEFAULT_ROUTE_KEYS splits={definitions.Count}; keys={keys.Count}; {string.Join(',', keys.Order(StringComparer.Ordinal))}");
        Console.WriteLine($"DEFAULT_ROUTE_POLL_COST samples={costs.Count}; meanMs={costs.Average():F3}; p50Ms={costs[costs.Count / 2]:F3}; p95Ms={costs[(int)((costs.Count - 1) * .95)]:F3}; maxMs={costs[^1]:F3}; intervalMs=5");
    }
}
