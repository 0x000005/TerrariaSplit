using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TerrariaSplit.Application.Ports;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Filtering;
using TerrariaSplit.Storage;
using TerrariaSplit.Terraria.Automation;

bool native = args.Length == 2;
if (args.Length != 0 && !native)
    throw new ArgumentException("Usage: TerrariaSplit.Linux.PoolPipeline.Smoke [ABI8-library.so official-native-server-path]");
if (native && (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE") != "Native"))
    throw new InvalidOperationException("The native pipeline requires Linux and TERRARIA_SPLIT_TEST_SUITE=Native.");
string repository = Path.GetFullPath(Directory.GetCurrentDirectory());
if (!File.Exists(Path.Combine(repository, "TerrariaSplit.slnx")))
    throw new InvalidOperationException("Run from the TerrariaSplit repository root.");
string root = Path.Combine(repository, "test", "Temp", "LinuxPoolPipeline", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
AppLog.Initialize(new AppLogOptions { FilePath = Path.Combine(root, "smoke.log"), FallbackDirectory = root });
var checks = new PipelineChecks(root);
await checks.CheckDiscoveryAsync();
if (native) await checks.CheckNativeAsync(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
string report = Path.Combine(repository, "test", "Results", "LinuxPoolPipeline", native ? "native-linux.json" : "managed.json");
Directory.CreateDirectory(Path.GetDirectoryName(report)!);
await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
{
    native,
    logicalProcessors = Environment.ProcessorCount,
    candidateParallelism = LinuxWorldPoolService.CalculateCandidateParallelism(Environment.ProcessorCount),
    artifacts = root,
    checks.NativeEvidence,
    passed = checks.Passed.Count,
    checks = checks.Passed
}, new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
Console.WriteLine($"PASS: {checks.Passed.Count} Linux world-pool pipeline checks. Report: {report}");

sealed class PipelineChecks(string root)
{
    public List<string> Passed { get; } = [];
    public object? NativeEvidence { get; private set; }

    private void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidDataException(name);
        Passed.Add(name);
        Console.WriteLine("PASS " + name);
    }

    public async Task CheckDiscoveryAsync()
    {
        string fixtureRoot = Path.Combine(root, "discovery");
        int discoveries = 0;
        LinuxTerrariaInstallation? available = null;
        var filter = new UnavailableFilter();
        await using var generator = new LinuxHeadlessWorldGenerator(Path.Combine(fixtureRoot, "scratch"), filter);
        var store = new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(fixtureRoot, "pool")));
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(fixtureRoot, "generated"), () =>
        {
            Interlocked.Increment(ref discoveries);
            LinuxTerrariaInstallation? snapshot = Volatile.Read(ref available);
            return new(fixtureRoot, snapshot is null ? [] : [snapshot], [fixtureRoot], []);
        });
        AppSettings settings = Settings();
        settings.Automation.AutoCreate.EnableWorldPool = false;
        pool.UpdateSettings(settings);
        await Task.Delay(150);
        Check(discoveries == 0, "disabled-pool-does-not-discover-installations");
        settings.Automation.AutoCreate.EnableWorldPool = true;
        pool.UpdateSettings(settings);
        await UntilAsync(() => Volatile.Read(ref discoveries) > 0, "initial discovery");
        Check(pool.CurrentInstallation is null && pool.CurrentSignature is null, "missing-startup-server-has-no-pool-signature");
        Volatile.Write(ref available, new(fixtureRoot, null, Path.Combine(fixtureRoot, "TerrariaServer"), "1.4.6.2"));
        await UntilAsync(() => pool.CurrentInstallation?.Version == "1.4.6.2" && Volatile.Read(ref filter.BatchCalls) > 0,
            "server installed after startup", TimeSpan.FromSeconds(12));
        string originalSignature = pool.CurrentSignature!;
        Check(originalSignature.Length > 0 && filter.BatchCalls > 0, "late-installation-is-discovered-and-filtering-starts-without-settings-update");
        int afterInstall = Volatile.Read(ref discoveries);
        await Task.Delay(150);
        Check(Volatile.Read(ref discoveries) == afterInstall, "enabled-discovery-is-throttled-between-fill-attempts");
        Volatile.Write(ref available, available! with { Version = "1.4.6.3" });
        await UntilAsync(() => pool.CurrentInstallation?.Version == "1.4.6.3", "server version changed", TimeSpan.FromSeconds(12));
        Check(pool.CurrentSignature is not null && pool.CurrentSignature != originalSignature, "server-update-reselects-version-specific-pool-without-restart");
        settings.Automation.AutoCreate.EnableWorldPool = false;
        pool.UpdateSettings(settings);
        await UntilAsync(() => !pool.GetStatus().Running, "disabled pool settles");
        int disabledDiscoveries = Volatile.Read(ref discoveries);
        await Task.Delay(TimeSpan.FromSeconds(8.3));
        Check(Volatile.Read(ref discoveries) == disabledDiscoveries, "disabled-pool-does-not-continue-periodic-discovery");
        settings.Automation.AutoCreate.EnableWorldPool = true;
        pool.UpdateSettings(settings, available);
        await Task.Delay(100);
        Check(Volatile.Read(ref discoveries) == disabledDiscoveries && pool.CurrentInstallation == available,
            "explicit-installation-input-does-not-invoke-automatic-discovery");
    }

    public async Task CheckNativeAsync(string library, string serverSource)
    {
        if (!File.Exists(library)) throw new FileNotFoundException("A real Linux ABI8 library is required.", library);
        if (!File.Exists(serverSource)) throw new FileNotFoundException("The official native Terraria server is required.", serverSource);
        string nativeRoot = Path.Combine(root, "native");
        string installationDirectory = Path.Combine(nativeRoot, "installation");
        string isolatedHome = Path.Combine(nativeRoot, "home");
        string isolatedSaves = Path.Combine(nativeRoot, "saves");
        Directory.CreateDirectory(installationDirectory);
        var filter = new RecordingNativeFilter(new LinuxWorldSeedFilter(library));
        string scratch = Path.Combine(nativeRoot, "scratch");
        await using var generator = new LinuxHeadlessWorldGenerator(scratch, filter);
        var store = new RecordingStore(new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(nativeRoot, "pool"))));
        int discoveries = 0;
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(nativeRoot, "generated"), () =>
        {
            Interlocked.Increment(ref discoveries);
            return LinuxTerrariaLocator.Discover(installationDirectory, isolatedSaves, isolatedHome);
        });
        AppSettings settings = Settings();
        pool.UpdateSettings(settings);
        await UntilAsync(() => Volatile.Read(ref discoveries) > 0, "native startup discovery");
        Check(pool.CurrentInstallation is null, "native-pool-starts-before-server-is-installed");
        string stagingDirectory = Path.Combine(nativeRoot, "installation-staging");
        Directory.CreateDirectory(stagingDirectory);
        CopyServerRuntime(Path.GetDirectoryName(serverSource)!, stagingDirectory);
        // Publish the complete fixture atomically so discovery cannot start a server
        // whose runtime dependencies are still being copied.
        Directory.Delete(installationDirectory);
        Directory.Move(stagingDirectory, installationDirectory);
        string server = Path.Combine(installationDirectory, Path.GetFileName(serverSource));
        string? version = LinuxTerrariaLocator.ReadServerVersion(server);
        Check(version is not null, "isolated-official-server-copy-has-readable-version");
        int maximumSessions = 0;
        async Task ObserveUntilAsync(Func<bool> complete, string description)
        {
            await UntilAsync(() =>
            {
                maximumSessions = Math.Max(maximumSessions, SessionCount(scratch));
                return complete();
            }, description, TimeSpan.FromMinutes(6));
        }
        await ObserveUntilAsync(() => pool.GetStatus().Count == 2 && !pool.GetStatus().Running, "native pool fill");
        Check(pool.CurrentInstallation?.ServerPath == server && pool.CurrentInstallation.Version == version,
            "pool-refresh-selects-late-installed-official-server-copy");
        int parallelism = LinuxWorldPoolService.CalculateCandidateParallelism(Environment.ProcessorCount);
        Check(filter.BatchSizes.Count > 0 && filter.BatchSizes.All(size => size == parallelism), "real-native-filter-receives-configured-concurrent-candidate-batches");
        Check(filter.Accepted.Count >= 2 && filter.SingleCalls == 0 && store.Added.All(filter.Accepted.Contains),
            "real-native-accepted-seeds-produce-exact-official-world-metadata-without-rescreening");
        Check(maximumSessions == 1 && SessionCount(scratch) == 0, "pool-official-server-sessions-are-serial-and-cleaned-after-fill");
        string signature = pool.CurrentSignature!;
        Check(pool.TryAcquireWorld(signature, out PooledWorldLease? lease, out _) && lease is not null, "real-generated-world-can-be-acquired");
        Check(!pool.TryAcquireWorld(signature, out _, out _), "concurrent-pool-acquisition-is-rejected");
        var installer = new LinuxSaveService(isolatedSaves);
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                await installer.InstallPooledWorldAsync(lease!, cancelled.Token);
                throw new InvalidDataException("A cancelled pooled-world installation completed.");
            }
            catch (OperationCanceledException)
            {
                Check(pool.GetStatus().Count == 2 && store.Removes == 0, "cancelled-real-world-installation-retains-both-pool-entries");
            }
        }
        string sourceHash = Hash(lease!.WorldPath);
        string destination = Path.Combine(installer.WorldsDirectory, Path.GetFileName(lease.WorldPath));
        Directory.CreateDirectory(destination);
        var failed = await installer.InstallPooledWorldAsync(lease);
        Check(!failed.Succeeded && pool.GetStatus().Count == 2 && store.Removes == 0, "failed-real-world-installation-does-not-consume-a-pool-entry");
        Directory.Delete(destination);
        var installed = await installer.InstallPooledWorldAsync(lease);
        Check(installed.Succeeded && Hash(installed.InstalledWorldPath!) == sourceHash && store.Removes == 1,
            "successful-real-world-installation-preserves-bytes-and-consumes-exactly-once");
        Check(!lease.CompleteInstallation(out _), "consumed-real-world-lease-cannot-be-committed-twice");
        lease.Dispose();
        await ObserveUntilAsync(() => pool.GetStatus().Count == 2 && store.Added.Count == 3 && !pool.GetStatus().Running, "native pool replenishment");
        Check(pool.CurrentSignature == signature && store.Removes == 1 && store.Added.Count == 3,
            "pool-replenishes-one-consumed-world-without-settings-update");
        settings.Automation.AutoCreate.EnableWorldPool = false;
        pool.UpdateSettings(settings);
        int completedAdds = store.Added.Count;
        int completedDiscoveries = Volatile.Read(ref discoveries);
        await Task.Delay(150);
        Check(!pool.GetStatus().Running && store.Added.Count == completedAdds && Volatile.Read(ref discoveries) == completedDiscoveries,
            "disabling-filled-pool-stops-fill-and-discovery");
        Check(ProcessesUsing(scratch).Length == 0 && SessionCount(scratch) == 0,
            "completed-pipeline-leaves-no-owned-server-process-or-generation-session");
        await CheckPoolCancellationAsync(nativeRoot, server, version!, library);
        await CheckConcurrentGenerationAsync(nativeRoot, server);
        NativeEvidence = new
        {
            library,
            librarySha256 = Hash(library),
            originalServer = serverSource,
            isolatedServer = server,
            serverVersion = version,
            acceptedCandidates = filter.Accepted.Count,
            nativeBatchSizes = filter.BatchSizes.ToArray(),
            generatedWorlds = store.Added.ToArray(),
            installedWorld = installed.InstalledWorldPath,
            installedWorldSha256 = sourceHash,
            maximumConcurrentPoolSessions = maximumSessions
        };
    }

    private async Task CheckPoolCancellationAsync(string nativeRoot, string server, string version, string library)
    {
        string scratch = Path.Combine(nativeRoot, "cancellation-scratch");
        var filter = new RecordingNativeFilter(new LinuxWorldSeedFilter(library));
        await using var generator = new LinuxHeadlessWorldGenerator(scratch, filter);
        var store = new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(nativeRoot, "cancellation-pool")));
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(nativeRoot, "cancellation-generated"));
        AppSettings settings = Settings();
        settings.Automation.AutoCreate.WorldPoolTargetCount = 1;
        var installation = new LinuxTerrariaInstallation(Path.GetDirectoryName(server)!, null, server, version);
        pool.UpdateSettings(settings, installation);
        await UntilAsync(() => ProcessesUsing(scratch).Length > 0, "in-flight official pool server", TimeSpan.FromMinutes(3));
        Check(filter.Accepted.Count > 0, "cancelled-pool-server-started-only-after-real-native-filter-accepted");
        settings.Automation.AutoCreate.EnableWorldPool = false;
        pool.UpdateSettings(settings, installation);
        await UntilAsync(() => !pool.GetStatus().Running && SessionCount(scratch) == 0 && ProcessesUsing(scratch).Length == 0,
            "disabled in-flight generation cleanup", TimeSpan.FromSeconds(15));
        string output = Path.Combine(nativeRoot, "cancellation-generated");
        Check(pool.GetStatus().Count == 0 && (!Directory.Exists(output) || !Directory.EnumerateFiles(output, "*.wld").Any()),
            "disabling-in-flight-pool-cancels-owned-server-and-publishes-no-world");
    }

    private async Task CheckConcurrentGenerationAsync(string nativeRoot, string server)
    {
        string scratch = Path.Combine(nativeRoot, "concurrent-scratch");
        await using var generator = new LinuxHeadlessWorldGenerator(scratch);
        AutoCreateWorldSettings options = Settings().Automation.AutoCreate;
        options.EnableSeedFiltering = false;
        options.FixedSeed = "0";
        string output = Path.Combine(nativeRoot, "concurrent-generated");
        Task<LinuxWorldGenerationResult> first = generator.GenerateAsync(server, options, output);
        Task<LinuxWorldGenerationResult> second = generator.GenerateAsync(server, options, output);
        Task<LinuxWorldGenerationResult[]> both = Task.WhenAll(first, second);
        int maximumSessions = 0;
        await UntilAsync(() =>
        {
            maximumSessions = Math.Max(maximumSessions, SessionCount(scratch));
            return both.IsCompleted;
        }, "concurrent generation serialization", TimeSpan.FromMinutes(6));
        LinuxWorldGenerationResult[] results = await both;
        Check(results.All(result => result.Succeeded) && results.Select(result => result.WorldPath).Distinct().Count() == 2 && maximumSessions == 1,
            "simultaneous-generation-requests-serialize-official-server-and-publish-two-distinct-worlds");
        Check(SessionCount(scratch) == 0 && ProcessesUsing(scratch).Length == 0,
            "concurrent-generation-cleans-owned-processes-and-scratch");
    }

    private static AppSettings Settings()
    {
        var settings = new AppSettings();
        settings.Automation.AutoCreate = new AutoCreateWorldSettings
        {
            EnableWorldPool = true,
            WorldPoolTargetCount = 2,
            EnableSeedFiltering = true,
            EnablePyramidFilter = false,
            RequireCrimsonBetweenDungeonAndSpawn = false,
            JungleRouteDepth = AutoCreateJungleRouteDepth.None,
            HookGemMask = 0,
            ResourceFilterLifeCrystalMinimum = 1,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson
        };
        return settings;
    }

    private static async Task UntilAsync(Func<bool> completed, string description, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew();
        while (!completed())
        {
            if (clock.Elapsed > (timeout ?? TimeSpan.FromSeconds(5))) throw new TimeoutException(description);
            await Task.Delay(20);
        }
    }

    private static string Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static int SessionCount(string scratch) => Directory.Exists(scratch) ? Directory.EnumerateDirectories(scratch, "generation-*").Count() : 0;

    private static int[] ProcessesUsing(string scratch)
    {
        if (!OperatingSystem.IsLinux()) return [];
        var owned = new List<int>();
        foreach (string directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out int processId)) continue;
            try
            {
                if (File.ReadAllText(Path.Combine(directory, "cmdline")).Split('\0').Any(argument => argument.StartsWith(scratch + "/generation-", StringComparison.Ordinal)))
                    owned.Add(processId);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return owned.ToArray();
    }

    private static void CopyServerRuntime(string source, string destination)
    {
        // Dedicated generation uses the Mono runtime and lib64, not the
        // client's textures, songs, audio samples or fonts.
        string native = Path.Combine(source, "lib64");
        var files = Directory.EnumerateFiles(source);
        if (Directory.Exists(native))
            files = files.Concat(Directory.EnumerateFiles(native, "*", SearchOption.AllDirectories));
        foreach (string file in files)
        {
            string copy = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
            if (OperatingSystem.IsLinux()) File.SetUnixFileMode(copy, File.GetUnixFileMode(file));
        }
    }
}

sealed class UnavailableFilter : ILinuxWorldSeedBatchFilter
{
    public int BatchCalls;
    public Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata,
        string serverVersion, CancellationToken cancellationToken) => throw new InvalidOperationException("The pool must use batch filtering.");
    public Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(IReadOnlyList<LinuxWorldSeedCandidate> candidates,
        string serverVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref BatchCalls);
        return Task.FromResult<IReadOnlyList<LinuxSeedFilterResult>>(candidates.Select(_ => new LinuxSeedFilterResult(false, false, "The fixture filter is intentionally unavailable.")).ToArray());
    }
}

sealed class RecordingNativeFilter(LinuxWorldSeedFilter inner) : ILinuxWorldSeedBatchFilter
{
    public int SingleCalls;
    public ConcurrentBag<int> BatchSizes { get; } = [];
    public ConcurrentBag<TerrariaWorldSeedMetadata> Accepted { get; } = [];
    public Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata,
        string serverVersion, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref SingleCalls);
        return inner.EvaluateAsync(settings, metadata, serverVersion, cancellationToken);
    }
    public async Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(IReadOnlyList<LinuxWorldSeedCandidate> candidates,
        string serverVersion, CancellationToken cancellationToken)
    {
        BatchSizes.Add(candidates.Count);
        IReadOnlyList<LinuxSeedFilterResult> results = await inner.EvaluateBatchAsync(candidates, serverVersion, cancellationToken);
        for (int index = 0; index < results.Count; index++)
            if (results[index].Available && results[index].Accepted) Accepted.Add(candidates[index].Metadata);
        return results;
    }
}

sealed class RecordingStore(IWorldPoolStore inner) : IWorldPoolStore
{
    public int Removes;
    public ConcurrentBag<TerrariaWorldSeedMetadata> Added { get; } = [];
    public int Count(string signature) => inner.Count(signature);
    public bool HasCapacity(string signature, int targetCount) => inner.HasCapacity(signature, targetCount);
    public bool EnsureSignature(string signature) => inner.EnsureSignature(signature);
    public IDisposable? TryReserveInstallation() => inner.TryReserveInstallation();
    public bool TryAdd(string signature, string sourceWorldPath, TerrariaWorldSeedMetadata metadata, out WorldPoolItem item, int targetCount = WorldPoolCapacity.Maximum)
    {
        bool added = inner.TryAdd(signature, sourceWorldPath, metadata, out item, targetCount);
        if (added) Added.Add(metadata);
        return added;
    }
    public bool TryPeekFirst(string signature, out WorldPoolItem item) => inner.TryPeekFirst(signature, out item);
    public void RemoveFirst(string signature, WorldPoolItem item) { inner.RemoveFirst(signature, item); Interlocked.Increment(ref Removes); }
    public bool TryGetWorldPath(WorldPoolItem item, out string worldPath) => inner.TryGetWorldPath(item, out worldPath);
}
