using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Memory;

if (args is ["elf-layout", string nativePath])
{
    var elf = new Elf64Image(nativePath);
    Check(elf.Symbol("loaded_assemblies") > 0 && elf.Symbol("mono_root_domain") > 0, "embedded Mono data symbols");
    Console.WriteLine($"ELF: assemblies=0x{elf.Symbol("loaded_assemblies"):x}; rootDomain=0x{elf.Symbol("mono_root_domain"):x}");
    return;
}

foreach (var feature in Enum.GetValues<TerrariaFeature>())
{
    foreach (string version in new[] { "1.4.6", "1.4.6.2", "1.4.6.9999", "v1.4.7.0", "1.5.0" })
    {
        bool expected = feature != TerrariaFeature.UiScale && TerrariaFeatureCatalog.Resolve(feature, version).CanAttempt;
        Check(LinuxGameSupport.CanAttempt(feature, version) == expected, $"Linux feature policy: {feature} on {version}");
    }
    Check(!LinuxGameSupport.CanAttempt(feature, "1.4.5.8") &&
        !LinuxGameSupport.CanAttempt(feature, "unknown") &&
        !LinuxGameSupport.CanAttempt(feature, null), $"Linux rejects older and unknown versions for {feature}");
}
Check(LinuxGameSupport.CanAttempt(TerrariaFeature.GameStateDetection, "1.4.7.0") &&
    !LinuxGameSupport.CanAttempt(TerrariaFeature.RacePreparation, "1.4.7.0"), "future releases allow detection but not race");

CheckSharedFacts();
CheckClientSelection();

if (!OperatingSystem.IsLinux())
{
    Check(LinuxTerrariaProcessDiscovery.Discover().Count == 0, "non-Linux discovery remains empty");
    using var watcher = new LinuxTerrariaWorldWatcher();
    Check(!watcher.Poll().IsReady && !watcher.Poll().IsAttached, "non-Linux watcher remains unavailable");
    Console.WriteLine("PASS: non-Linux behavior (native memory tests require Linux)");
    return;
}

if (args is ["client-native", string clientPath, string savePath, string duration])
{
    await NativeClientSmoke.RunAsync(clientPath, savePath, int.Parse(duration, CultureInfo.InvariantCulture));
    return;
}

if (args is ["server-layout", string serverPath])
{
    var start = new ProcessStartInfo(serverPath)
    {
        WorkingDirectory = Path.GetDirectoryName(serverPath)!,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
    };
    start.ArgumentList.Add("-savedirectory");
    start.ArgumentList.Add(Path.Combine(start.WorkingDirectory, "ObservationSmokeSaves"));
    using Process server = Process.Start(start) ?? throw new InvalidOperationException("Server did not start.");
    Task<string> stdout = server.StandardOutput.ReadToEndAsync();
    Task<string> stderr = server.StandardError.ReadToEndAsync();
    try
    {
        Check(LinuxTerrariaProcessDiscovery.TryReadStartTime(server.Id, out ulong startTime), "server identity");
        LinuxTerrariaProcessInfo info = TestProcess(server.Id, startTime) with
        {
            ManagedAssemblyPath = Path.Combine(start.WorkingDirectory, "TerrariaServer.exe"),
            Runtime = "embedded Mono"
        };
        var memory = new LinuxProcessMemoryReader(info);
        MonoRuntimeLayout? layout = null;
        string error = string.Empty;
        for (int attempt = 0; attempt < 80 && !server.HasExited; attempt++)
        {
            try
            {
                layout = MonoRuntimeLayout.Resolve(info, memory, ["Terraria.UI.UserInterface", "Terraria.UI.UIElement"]);
                if (layout.Field("NPC", "downedSlimeKing") is { StaticAddress: > 0 }) break;
            }
            catch (InvalidDataException exception) { error = exception.Message; }
            await Task.Delay(250);
        }
        Check(layout is not null, $"official server Mono layout: {error}");
        Check(LinuxTerrariaProcessDiscovery.TryInspect(server.Id) is null, "dedicated server is excluded from client discovery");
        MonoRuntimeField gameMenu = layout!.Field("Main", "gameMenu")!;
        Check(memory.ReadBoolean(gameMenu.StaticAddress).HasValue, "official server Main.gameMenu is a real readable bool");
        Check(layout.Field("NPC", "downedSlimeKing") is { StaticAddress: > 0 } slimeKing &&
            memory.ReadBoolean(slimeKing.StaticAddress).HasValue, "official server NPC static initialization completed");
        Parallel.For(0, 4, _ =>
        {
            var otherReader = new LinuxProcessMemoryReader(info with { });
            var additional = MonoRuntimeLayout.Resolve(info, otherReader, ["Terraria.WorldGen"]);
            Check(additional.Field("Main", "gameMenu") == gameMenu && layout.Latest(otherReader) is not null,
                "concurrent type supplements retain the same verified runtime binding");
        });
        Check(layout.Latest(new LinuxProcessMemoryReader(info with { StartTimeClockTicks = startTime + 1 })) is null &&
            layout.Latest(new LinuxProcessMemoryReader(info with { ManagedAssemblyPath = "different.exe" })) is null,
            "layouts reject another process lifetime or assembly");
        string[] keys = ["boss:king-slime:defeated", "boss:wall-of-flesh:defeated", "item:1:owned-count", "npc:22:present", "biome:forest:active"];
        var facts = new MonoGameFactReader().Read(memory, layout, keys);
        Console.WriteLine($"Official server-only evidence: fields={layout.FieldCount}; gameMenu={memory.ReadBoolean(gameMenu.StaticAddress)}; address=0x{gameMenu.StaticAddress:x}");
        foreach ((string key, var value) in facts.Values)
            Console.WriteLine($"{key}: {value.Kind}, bool={value.AsBoolean()}, int={value.AsInteger()}");
        MonoRuntimeField? menuUi = layout.Field("Main", "MenuUI");
        if (menuUi is { StaticAddress: > 0 } && memory.TryReadPointer(menuUi.StaticAddress, out ulong ui) && ui != 0)
        {
            Check(layout.ObjectType(memory, ui) == "Terraria.UI.UserInterface", "real Mono UI object type");
            Check(layout.Field("Terraria.UI.UserInterface", "_currentState") is not null, "exact full-name UI field lookup");
            Console.WriteLine("UI evidence: real Main.MenuUI object type and _currentState field resolved.");
        }
        MonoRuntimeField? worldList = layout.Field("Main", "WorldList");
        if (worldList is { StaticAddress: > 0 } && memory.TryReadPointer(worldList.StaticAddress, out ulong list) && list != 0)
        {
            MonoRuntimeField? itemsField = layout.ObjectField(memory, list, "_items");
            MonoRuntimeField? sizeField = layout.ObjectField(memory, list, "_size");
            Check(itemsField is not null && sizeField is not null, "real Mono List<T> field layout");
            Check(memory.TryReadInt32(list + (ulong)sizeField!.Offset, out int size) && size >= 0,
                "real Mono List<T> size");
            Console.WriteLine($"List evidence: Main.WorldList count={size}; _items offset={itemsField!.Offset}; _size offset={sizeField.Offset}.");
        }
        var latest = layout.Latest(memory)!;
        latest.Invalidate();
        Check(layout.Latest(memory) is null, "all observers discard an invalidated binding");
        var refreshed = MonoRuntimeLayout.Resolve(info, memory);
        Check(refreshed.Field("Main", "gameMenu") == gameMenu && layout.Latest(memory) is null,
            "a fresh probe does not revive an expired binding");
        Console.WriteLine("PASS: official server read-only Mono field resolution (not client/gameplay validation)");
    }
    finally
    {
        if (!server.HasExited) server.Kill(entireProcessTree: true);
        await server.WaitForExitAsync();
        Console.WriteLine($"Server output: {(await stdout)[..Math.Min((await stdout).Length, 600)]}");
        string errors = await stderr;
        if (errors.Length > 0) Console.WriteLine($"Server stderr: {errors[..Math.Min(errors.Length, 1000)]}");
    }
    return;
}

if (args is ["memory-child"])
{
    IntPtr allocation = Marshal.AllocHGlobal(sizeof(int));
    try
    {
        Marshal.WriteInt32(allocation, 0x12345678);
        Check(LinuxTerrariaProcessDiscovery.TryReadStartTime(Environment.ProcessId, out ulong startTime), "child identity");
        Console.WriteLine($"{Environment.ProcessId} {startTime} {allocation.ToInt64()}");
        while (Console.ReadLine() is { } command)
        {
            if (command == "change")
            {
                Marshal.WriteInt32(allocation, 0x23456789);
                Console.WriteLine("changed");
            }
            else if (command == "exit")
            {
                return;
            }
        }
    }
    finally
    {
        Marshal.FreeHGlobal(allocation);
    }

    return;
}

if (args is ["read-peer", string peerPid, string peerStartTime, string peerAddress])
{
    var peer = TestProcess(int.Parse(peerPid, CultureInfo.InvariantCulture), ulong.Parse(peerStartTime, CultureInfo.InvariantCulture));
    var memory = new LinuxProcessMemoryReader(peer);
    byte[] data = new byte[4];
    bool read = memory.TryRead(ulong.Parse(peerAddress, CultureInfo.InvariantCulture), data);
    Console.WriteLine(read ? "readable" : $"unavailable:{memory.LastError}");
    return;
}

Check(LinuxTerrariaProcessDiscovery.TryInspect(-1) is null, "invalid process rejected");
Check(LinuxTerrariaProcessDiscovery.TryInspect(Environment.ProcessId) is null, "ordinary .NET process is not Terraria");

using Process child = StartSelf("memory-child");
(LinuxTerrariaProcessInfo childInfo, ulong address) = await ReadChildIdentity(child);
var reader = new LinuxProcessMemoryReader(childInfo);
byte[] buffer = new byte[4];
Check(reader.TryRead(address, buffer), $"parent can read its same-user child (errno {reader.LastError})");
Check(BinaryPrimitives.ReadInt32LittleEndian(buffer) == 0x12345678, "real child memory value");
Check(reader.ProbeExecutableReadAccess(), "real executable ELF header can be read");
bool unverifiedLayoutRejected = false;
try { MonoRuntimeLayout.Resolve(childInfo, reader); }
catch (InvalidDataException) { unverifiedLayoutRejected = true; }
Check(unverifiedLayoutRejected, "an unverified native runtime cannot supply game fields");

await child.StandardInput.WriteLineAsync("change");
Check(await child.StandardOutput.ReadLineAsync() == "changed", "child updated its own memory");
Check(reader.TryRead(address, buffer) && BinaryPrimitives.ReadInt32LittleEndian(buffer) == 0x23456789,
    "changed live value is read, not a cached value");
Check(!reader.TryRead(1, buffer), "invalid address fails safely");
Check(buffer.All(value => value == 0), "failed read clears output");
Check(!new LinuxProcessMemoryReader(childInfo with { StartTimeClockTicks = childInfo.StartTimeClockTicks + 1 })
    .TryRead(address, buffer), "PID start-time mismatch is rejected");

using (Process peer = StartSelf("read-peer", childInfo.ProcessId.ToString(CultureInfo.InvariantCulture),
    childInfo.StartTimeClockTicks.ToString(CultureInfo.InvariantCulture), address.ToString(CultureInfo.InvariantCulture)))
{
    string result = await peer.StandardOutput.ReadToEndAsync();
    await peer.WaitForExitAsync();
    Check(peer.ExitCode == 0, "same-user sibling permission probe completed");
    string policy = File.Exists("/proc/sys/kernel/yama/ptrace_scope")
        ? File.ReadAllText("/proc/sys/kernel/yama/ptrace_scope").Trim()
        : "unavailable";
    if (policy == "1")
    {
        Check(result.Trim() is "unavailable:1" or "unavailable:13", "Yama denied sibling read without policy changes");
    }

    Console.WriteLine($"Permission probe: ptrace_scope={policy}; sibling={result.Trim()}");
}

await child.StandardInput.WriteLineAsync("exit");
await child.WaitForExitAsync();
Check(!LinuxTerrariaProcessDiscovery.IsCurrent(childInfo), "exited child identity is invalidated");
Check(!reader.TryRead(address, buffer), "exited process reads fail safely");

using Process replacement = StartSelf("memory-child");
(LinuxTerrariaProcessInfo replacementInfo, ulong replacementAddress) = await ReadChildIdentity(replacement);
Check(!reader.TryRead(address, buffer), "old reader stays invalid after restart");
Check(new LinuxProcessMemoryReader(replacementInfo).TryRead(replacementAddress, buffer) &&
    BinaryPrimitives.ReadInt32LittleEndian(buffer) == 0x12345678, "new process uses a fresh identity");
await replacement.StandardInput.WriteLineAsync("exit");
await replacement.WaitForExitAsync();

using (var watcher = new LinuxTerrariaWorldWatcher())
{
    var snapshot = watcher.Poll();
    Check(!snapshot.IsReady && snapshot.IsGameMenu is null && !snapshot.EnteredWorld && snapshot.Facts.Values.Count == 0,
        "unresolved game fields remain Unknown and cannot start the timer");
    Console.WriteLine($"Watcher: {snapshot.Status}");
}

foreach (LinuxTerrariaProcessInfo discovered in LinuxTerrariaProcessDiscovery.Discover())
{
    Check(LinuxTerrariaProcessDiscovery.IsCurrent(discovered), "discovered native process has a current identity");
    Console.WriteLine($"Native client: pid={discovered.ProcessId}; version={discovered.GameVersion}; " +
        $"arch={discovered.Architecture}; runtime={discovered.Runtime}; executable={discovered.ExecutablePath}");
}

Console.WriteLine("PASS: Linux 1.4.6 family, live read, changed value, invalid address, identity mismatch, unverified runtime rejection, kernel denial, exit, restart, Unknown behavior");

static void CheckSharedFacts()
{
    string owned = SplitCatalog.CreateItemFactKey(1);
    string ever = SplitCatalog.CreateItemEverOwnedFactKey(1);
    const string jungle = "biome:jungle:active";
    var plan = TerrariaFactReadPlan.FromObservedFactKeys(
        [owned, ever, " BOSS:KING-SLIME:DEFEATED ", jungle, "biome:snow:active", "invalid"]);
    Check(plan.Bosses.Count == 1 && plan.SelectedItemIds.SequenceEqual([1]) && !plan.ReadsNpcFacts &&
        plan.ZoneFieldNames.Count == 2, "subscription deduplicates item aliases and shared biome bytes");
    var stabilizer = new ItemFactStabilizer();
    var counts = new Dictionary<int, int> { [1] = 1 };
    var baseline = stabilizer.Publish(counts, plan);
    counts[1] = 2;
    Check(ReferenceEquals(stabilizer.Publish(counts, plan), baseline), "one-frame increase is not published");
    var confirmed = stabilizer.Publish(counts, plan);
    Check(confirmed.Get(owned).AsInteger() == 2 && confirmed.Get(ever).AsInteger() == 2,
        "both aliases publish the confirmed item count");
    counts.Clear();
    Check(stabilizer.Publish(counts, plan).Get(owned).AsInteger() == 0, "loss is published immediately");
    var zones = new Dictionary<string, byte?> { ["zone1"] = 0, ["zone3"] = null };
    var matcher = new BiomeFactMatcher();
    Check(matcher.Match(zones, plan).Get(jungle).AsBoolean() == false,
        "a known negative overrides a missing zone byte");
    zones["zone1"] = 16;
    Check(matcher.Match(zones, plan).Get(jungle).AsBoolean() is null,
        "a required missing bit remains unknown");
    zones["zone3"] = 2;
    Check(matcher.Match(zones, plan).Get(jungle).AsBoolean() == true, "surface jungle is confirmed");
}

static void CheckClientSelection()
{
    var old = new LinuxTerrariaProcessInfo(11, 10, null, "/game/Terraria.bin.x86_64",
        "/game/Terraria.exe", "1.4.5.8", "x64", true, "Mono");
    var first = old with { ProcessId = 12, StartTimeClockTicks = 20, GameVersion = "1.4.6.1" };
    var second = first with { ProcessId = 13, StartTimeClockTicks = 30, GameVersion = "1.4.7.0" };
    var other = first with { ProcessId = 14, StartTimeClockTicks = 40, Architecture = "x86", Is64Bit = false };
    var race = first with { ProcessId = 15, StartTimeClockTicks = 50, ExecutablePath = "/race/" + LinuxTerrariaProcessInfo.RaceExecutable };
    LinuxTerrariaProcessInfo[] clients = [old, first, second, other, race];
    static bool ShouldNotProbe(LinuxTerrariaProcessInfo _) => throw new InvalidOperationException("Unexpected extra probe");
    Check(LinuxTerrariaWorldWatcher.SelectClient(clients, null, old, 0, ShouldNotProbe) == second,
        "unsupported client yields to newest supported ordinary x64 game");
    Check(LinuxTerrariaWorldWatcher.SelectClient(clients, null, first, 2, ShouldNotProbe) == first,
        "stable binding survives transient read failures and newer games");
    Check(LinuxTerrariaWorldWatcher.SelectClient(clients, null, first, 3, _ => false) == first,
        "another unreadable game never causes a switch");
    Check(LinuxTerrariaWorldWatcher.SelectClient(clients, null, first, 3, item => item == second) == second,
        "repeated failed probes reselect a verified readable game");
    Check(LinuxTerrariaWorldWatcher.SelectClient(clients, race.ExecutablePath, first, 0, ShouldNotProbe) == race &&
        LinuxTerrariaWorldWatcher.SelectClient(clients, "/other/" + LinuxTerrariaProcessInfo.RaceExecutable, race, 0, ShouldNotProbe) is null,
        "race observation accepts only the selected private executable");
}

static Process StartSelf(params string[] arguments)
{
    var start = new ProcessStartInfo(Environment.ProcessPath!)
    {
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        UseShellExecute = false
    };
    if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.Ordinal))
    {
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
    }

    foreach (string argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    return Process.Start(start) ?? throw new InvalidOperationException("Could not start the smoke child.");
}

static async Task<(LinuxTerrariaProcessInfo Process, ulong Address)> ReadChildIdentity(Process child)
{
    string line = await child.StandardOutput.ReadLineAsync() ?? throw new InvalidDataException("Missing child identity.");
    string[] fields = line.Split(' ');
    return (TestProcess(int.Parse(fields[0], CultureInfo.InvariantCulture), ulong.Parse(fields[1], CultureInfo.InvariantCulture)),
        ulong.Parse(fields[2], CultureInfo.InvariantCulture));
}

static LinuxTerrariaProcessInfo TestProcess(int processId, ulong startTime)
{
    string executable = File.ResolveLinkTarget($"/proc/{processId}/exe", true)!.FullName;
    return new LinuxTerrariaProcessInfo(processId, startTime, null, executable,
        typeof(Program).Assembly.Location, "test", "x64", true, ".NET test child");
}

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {message}");
    }
}
