using System.Collections.Concurrent;
using TerrariaSplit.Application.Ports;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Storage;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Localization;

static class WorldPoolChecks
{
    public static async Task RunAsync(SmokeChecks checks)
    {
        foreach ((int processors, int expected) in new[] { (0, 1), (1, 1), (5, 1), (6, 2), (32, 7), (int.MaxValue, 429496730) })
            checks.Check(LinuxWorldPoolService.CalculateCandidateParallelism(processors) == expected, $"candidate-parallelism-{processors}-processors");
        string root = Path.Combine(checks.Root, "pool-protection");
        var settings = new AppSettings();
        settings.Automation.AutoCreate.EnableWorldPool = false;
        var installation = new LinuxTerrariaInstallation(root, null, "/fixture/TerrariaServer.bin.x86_64", "1.4.6.2");
        checks.Check(LinuxWorldPoolService.TryGetSignature(settings, installation, out string signature), "known-version-selects-pool-signature");
        checks.Check(!LinuxWorldPoolService.TryGetSignature(settings, installation with { Version = null }, out _) &&
            !LinuxWorldPoolService.TryGetSignature(settings, installation with { Version = "1.4.5.8" }, out _) &&
            !LinuxWorldPoolService.TryGetSignature(settings, installation with { Version = "1.4.4.9" }, out _), "unknown-and-older-versions-have-no-pool-signature");
        foreach (string newerVersion in new[] { "1.4.6.99", "1.4.7.0", "1.5.0" })
            checks.Check(LinuxWorldPoolService.TryGetSignature(settings, installation with { Version = newerVersion }, out string next)
                && next != signature, $"unregistered-{newerVersion}-selects-version-specific-pool");
        var store = new CountingStore(new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(root, "pool"))));
        store.EnsureSignature(signature);
        string fixture = Path.Combine(root, "source.wld");
        var metadata = new TerrariaWorldSeedMetadata("123", 1, 1, true, 0);
        WorldMetadataFixture.Write(fixture, metadata);
        CheckServerGeneration(checks, fixture, settings.Automation.AutoCreate);
        string truncatedPath = Path.Combine(root, "truncated.wld");
        File.Copy(fixture, truncatedPath);
        using (var stream = new FileStream(truncatedPath, FileMode.Open, FileAccess.Write)) stream.SetLength(stream.Length - 1);
        checks.Check(!TerrariaWorldFileMetadataReader.TryRead(truncatedPath, out _, out _) &&
            TerrariaWorldFileMetadataReader.TryRead(truncatedPath, out var header, out _, requireComplete: false) && header == metadata,
            "diagnostic-header-is-not-a-complete-generated-world");
        checks.Check(store.TryAdd(signature, fixture, metadata, out _), "fixture-populates-persisted-pool");
        var reducedCapacity = AppSettingsCloner.CloneAutoCreateWorldSettings(settings.Automation.AutoCreate);
        reducedCapacity.EnableWorldPool = true;
        reducedCapacity.WorldPoolTargetCount = 1;
        checks.Check(!WorldPoolFillPolicy.TryBank(store, signature, reducedCapacity, fixture, metadata, out _) && store.Count(signature) == 1,
            "generation-completion-rechecks-reduced-pool-capacity");
        await using var generator = new LinuxHeadlessWorldGenerator(Path.Combine(root, "scratch"));
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(root, "generated"));
        int ensureCalls = store.EnsureCalls;
        pool.UpdateSettings(settings, installation with { Version = "1.4.6.3" });
        checks.Check(store.EnsureCalls == ensureCalls && store.Count(signature) == 1, "disabled-pool-never-invalidates-files");
        settings.Automation.AutoCreate.EnableWorldPool = true;
        var generationServer = installation;
        installation = installation with { ServerPath = null };
        pool.UpdateSettings(settings, null);
        checks.Check(store.EnsureCalls == ensureCalls && store.Count(signature) == 1 && pool.CurrentSignature is null, "unknown-discovery-preserves-known-persisted-pool");
        pool.UpdateSettings(settings, installation);
        checks.Check(pool.GetStatus().Count == 1 && pool.CurrentSignature == signature, "known-discovery-selects-existing-pool");
        checks.Check(!pool.TryAcquireWorld("wrong-signature", out _, out _), "different-signature-cannot-acquire-world");
        checks.Check(pool.TryAcquireWorld(signature, out PooledWorldLease? lease, out _), "current-signature-acquires-world");
        checks.Check(!pool.TryAcquireWorld(signature, out _, out _), "only-one-installation-lease-can-be-active");
        var installer = new LinuxSaveService(Path.Combine(root, "saves"));
        SmokeChecks.Write(lease!.WorldPath, "corrupted-after-acquisition");
        checks.Check(!(await installer.InstallPooledWorldAsync(lease)).Succeeded && store.Count(signature) == 1 &&
            !Directory.Exists(installer.WorldsDirectory), "pooled-world-corrupted-after-acquisition-is-not-installed-or-consumed");
        File.Copy(fixture, lease.WorldPath, overwrite: true);
        lease!.Dispose();
        checks.Check(store.Count(signature) == 1 && store.RemoveCalls == 0, "abandoned-lease-keeps-world");
        checks.Check(!(await installer.InstallPooledWorldAsync(lease)).Succeeded, "released-lease-cannot-install-world");
        checks.Check(pool.TryAcquireWorld(signature, out lease, out _) && lease!.CompleteInstallation(out _), "successful-consumption-commits-one-lease");
        checks.Check(store.Count(signature) == 0 && store.RemoveCalls == 1 && !lease!.CompleteInstallation(out _), "consumption-is-exactly-once");
        string corrupt = Path.Combine(root, "corrupted.wld");
        SmokeChecks.Write(corrupt, "not-a-Terraria-world");
        store.TryAdd(signature, corrupt, metadata, out _);
        store.TryAdd(signature, fixture, metadata, out _);
        checks.Check(pool.TryAcquireWorld(signature, out lease, out _) && store.Count(signature) == 1 && store.RemoveCalls == 2,
            "pool-discards-corrupted-first-entry-and-acquires-next-valid-world");
        string leasedPath = lease!.WorldPath;
        ensureCalls = store.EnsureCalls;
        var changed = AppSettingsCloner.Clone(settings);
        changed.Automation.AutoCreate.WorldSize = AutoCreateWorldSize.Large;
        pool.UpdateSettings(changed, installation);
        checks.Check(store.EnsureCalls == ensureCalls && File.Exists(leasedPath) && pool.GetStatus().Count == 0, "signature-change-retains-active-installation-source-and-hides-old-count");
        lease.Dispose();
        checks.Check(store.EnsureCalls == ensureCalls + 1 && !File.Exists(leasedPath), "lease-release-applies-pending-signature");
        string changedSignature = pool.CurrentSignature!;
        store.TryAdd(changedSignature, fixture, metadata, out _);
        ensureCalls = store.EnsureCalls;
        pool.UpdateSettings(changed, installation with { Version = null });
        checks.Check(store.EnsureCalls == ensureCalls && store.Count(changedSignature) == 1, "temporary-unknown-version-preserves-current-pool");
        pool.UpdateSettings(changed, installation);
        checks.Check(store.EnsureCalls == ensureCalls && pool.GetStatus().Count == 1, "restored-known-version-reuses-persisted-pool");
        pool.UpdateSettings(changed, installation with { Version = "1.4.5.8" });
        checks.Check(store.EnsureCalls == ensureCalls && store.Count(changedSignature) == 1 &&
            pool.GetStatus().Diagnostic.Contains("1.4.6+", StringComparison.Ordinal), "unsupported-version-preserves-known-pool-and-explains-required-version");
        await CheckCandidateFailurePolicyAsync(checks, root, generationServer);
    }

    private static void CheckServerGeneration(SmokeChecks checks, string path, AutoCreateWorldSettings settings)
    {
        string[] chinese = TerrariaServerGeneration.BuildConfig(path, settings, "123", null, LanguageNames.Chinese, 32123)
            .Split(Environment.NewLine);
        string name = chinese.Single(line => line.StartsWith("worldname=", StringComparison.Ordinal))["worldname=".Length..];
        checks.Check(chinese.Contains("language=zh-Hans") && name.Length is > 0 and <= 27 &&
            !name.StartsWith("TerrariaSplit_", StringComparison.Ordinal), "chinese-pool-uses-localized-world-names-and-server-language");
        string[] race = TerrariaServerGeneration.BuildConfig(path, settings, "123", "Race World", LanguageNames.English, 32123)
            .Split(Environment.NewLine);
        checks.Check(race.Contains("language=en-US") && race.Contains("worldname=Race World") &&
            race.Contains("seed=123") && race.Contains("world=" + path), "race-world-name-and-private-output-preserved");
        checks.Check(TerrariaServerGeneration.TryParseServerProgressPercent("12.5% - World - 42%", out int percent) &&
            percent == 13, "server-progress-rounds-half-up");
        try
        {
            TerrariaServerGeneration.BuildConfig(path, settings, "123\nport=1", null, LanguageNames.English, 32123);
            checks.Check(false, "reject-multiline-config");
        }
        catch (InvalidDataException exception) when (exception.Message.Contains("line breaks", StringComparison.Ordinal))
        {
            checks.Check(true, "reject-multiline-config");
        }
    }

    public static async Task RunNativeAsync(SmokeChecks checks, string serverPath)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("The official server suite requires Linux.");
        if (!File.Exists(serverPath)) throw new FileNotFoundException("The official native Terraria server is required.", serverPath);
        string root = Path.Combine(checks.Root, "official-server");
        var server = new LinuxTerrariaInstallation(Path.GetDirectoryName(serverPath)!, null, serverPath, LinuxTerrariaLocator.ReadServerVersion(serverPath));
        checks.Check(server.Version is not null, "official-server-version-is-known");
        var filter = new RecordingFilter();
        string scratch = Path.Combine(root, "scratch");
        await using var generator = new LinuxHeadlessWorldGenerator(scratch, filter);
        var store = new CountingStore(new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(root, "pool"))));
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(root, "generated"));
        var settings = new AppSettings();
        settings.Automation.AutoCreate.EnableWorldPool = true;
        settings.Automation.AutoCreate.WorldPoolTargetCount = 2;
        settings.Automation.AutoCreate.WorldSize = AutoCreateWorldSize.Small;
        settings.Automation.AutoCreate.WorldDifficulty = AutoCreateWorldDifficulty.Expert;
        settings.Automation.AutoCreate.WorldEvil = AutoCreateWorldEvil.Random;
        pool.UpdateSettings(settings, server);
        int maximumConcurrentGenerationSessions = 0;
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
        {
            while (pool.GetStatus().Count < 2)
            {
                if (Directory.Exists(scratch)) maximumConcurrentGenerationSessions = Math.Max(maximumConcurrentGenerationSessions,
                    Directory.EnumerateDirectories(scratch, "generation-*").Count());
                await Task.Delay(100, timeout.Token);
            }
        }
        settings.Automation.AutoCreate.EnableWorldPool = false;
        pool.UpdateSettings(settings, server);
        checks.Check(pool.GetStatus().Count == 2, "official-server-fills-two-world-pool");
        settings.Automation.AutoCreate.EnableWorldPool = true;
        pool.UpdateSettings(settings, server with { ServerPath = null });
        int parallelism = LinuxWorldPoolService.CalculateCandidateParallelism(Environment.ProcessorCount);
        checks.Check(filter.BatchSizes.Count > 0 && filter.BatchSizes.All(size => size == parallelism), "pool-screens-ceiling-logical-cpu-over-five-candidate-batches");
        checks.Check(filter.SingleCalls == 0 && store.AddedMetadata.Count == 2 && store.AddedMetadata.All(filter.Candidates.Contains), "official-server-generates-exact-prescreened-seeds-without-rescreening");
        checks.Check(!Directory.EnumerateDirectories(scratch, "generation-*").Any(), "serial-official-generation-cleans-up-private-scratch");
        checks.Check(maximumConcurrentGenerationSessions == 1, "official-pool-generation-uses-only-one-server-session-at-a-time");
        string signature = pool.CurrentSignature!;
        checks.Check(pool.TryAcquireWorld(signature, out PooledWorldLease? lease, out _), "generated-official-world-can-be-leased");
        var installer = new LinuxSaveService(Path.Combine(root, "isolated-saves"));
        string destination = Path.Combine(installer.WorldsDirectory, Path.GetFileName(lease!.WorldPath));
        Directory.CreateDirectory(destination);
        checks.Check(!(await installer.InstallPooledWorldAsync(lease)).Succeeded, "failed-safe-install-does-not-commit-lease");
        lease.Dispose();
        checks.Check(pool.GetStatus().Count == 2, "failed-official-world-install-retains-pool-entry");
        Directory.Delete(destination);
        pool.TryAcquireWorld(signature, out lease, out _);
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { await installer.InstallPooledWorldAsync(lease!, cancellation.Token); throw new InvalidDataException("Cancellation was ignored."); }
            catch (OperationCanceledException) { checks.Check(pool.GetStatus().Count == 2, "cancelled-official-world-install-retains-pool-entry"); }
        }
        byte[] source = await File.ReadAllBytesAsync(lease!.WorldPath);
        var installed = await installer.InstallPooledWorldAsync(lease);
        byte[] installedBytes = installed.Succeeded ? await File.ReadAllBytesAsync(installed.InstalledWorldPath!) : [];
        checks.Check(installed.Succeeded && new FileInfo(installed.InstalledWorldPath!).Length > 100000 &&
            source.SequenceEqual(installedBytes), "safe-install-copies-complete-official-world-with-identical-bytes");
        checks.Check(pool.GetStatus().Count == 1 && store.RemoveCalls == 1 && !lease.CompleteInstallation(out _), "safe-install-consumes-exactly-one-official-pool-entry");
        int ensureCalls = store.EnsureCalls;
        pool.UpdateSettings(settings, server with { Version = null });
        checks.Check(store.EnsureCalls == ensureCalls && store.Count(signature) == 1, "unknown-discovery-preserves-remaining-official-world");

        var fixedSettings = AppSettingsCloner.CloneAutoCreateWorldSettings(settings.Automation.AutoCreate);
        fixedSettings.EnableSeedFiltering = false;
        fixedSettings.FixedSeed = "75435";
        fixedSettings.WorldEvil = AutoCreateWorldEvil.Crimson;
        await using var direct = new LinuxHeadlessWorldGenerator(Path.Combine(root, "direct-scratch"));
        LinuxWorldGenerationResult generated = await direct.GenerateAsync(serverPath, fixedSettings, Path.Combine(root, "direct-generated"));
        checks.Check(generated.Succeeded && generated.Metadata == new TerrariaWorldSeedMetadata("75435", 1, 2, true, 0), "official-fixed-seed-generation-matches-request");
        var invalidStore = new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(root, "invalid-pool")));
        await using (var invalidPool = new LinuxWorldPoolService(invalidStore, generator, Path.Combine(root, "invalid-generated")))
        {
            invalidPool.UpdateSettings(settings, server);
            string invalidSignature = invalidPool.CurrentSignature!;
            invalidStore.TryAdd(invalidSignature, generated.WorldPath, generated.Metadata with { SeedText = "wrong-seed" }, out _);
            checks.Check(!invalidPool.TryAcquireWorld(invalidSignature, out _, out _) && invalidStore.Count(invalidSignature) == 0,
                "mismatched-official-world-metadata-is-discarded-before-acquisition");
            string truncated = Path.Combine(root, "truncated.wld");
            File.Copy(generated.WorldPath, truncated);
            using (var stream = new FileStream(truncated, FileMode.Open, FileAccess.Write)) stream.SetLength(stream.Length - 1);
            invalidStore.TryAdd(invalidSignature, truncated, generated.Metadata, out _);
            checks.Check(!invalidPool.TryAcquireWorld(invalidSignature, out _, out _) && invalidStore.Count(invalidSignature) == 0,
                "truncated-official-world-footer-is-discarded-before-acquisition");
        }
        string unverifiedServer = Path.Combine(root, "unverified", "TerrariaServer");
        Directory.CreateDirectory(Path.GetDirectoryName(unverifiedServer)!);
        File.Copy("/bin/sleep", unverifiedServer);
        File.SetUnixFileMode(unverifiedServer, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        LinuxWorldGenerationResult unverified = await direct.GenerateAsync(unverifiedServer, fixedSettings,
            Path.Combine(root, "unverified-output"), serverVersion: "1.4.6.99");
        checks.Check(!unverified.Succeeded && unverified.Diagnostic.Contains("could not be verified", StringComparison.Ordinal) &&
            !Directory.Exists(Path.Combine(root, "unverified-output")), "unverified-server-cannot-trust-caller-version-or-create-worlds");
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            try { await direct.GenerateAsync(serverPath, fixedSettings, Path.Combine(root, "direct-generated"), cancellation.Token); throw new InvalidDataException("Cancellation was ignored."); }
            catch (OperationCanceledException) { checks.Check(true, "in-flight-official-server-generation-cancellation"); }
        }
        checks.Check(!Directory.EnumerateDirectories(Path.Combine(root, "direct-scratch"), "generation-*").Any(), "cancelled-official-generation-stops-server-and-cleans-scratch");
    }

    private static async Task CheckCandidateFailurePolicyAsync(SmokeChecks checks, string root, LinuxTerrariaInstallation installation)
    {
        var filter = new ScriptedCandidateFailureFilter();
        string scratch = Path.Combine(root, "failure-policy-scratch");
        await using var generator = new LinuxHeadlessWorldGenerator(scratch, filter);
        var store = new WorldPoolStore(new AppContextRuntimeDataPaths(Path.Combine(root, "failure-policy-pool")));
        await using var pool = new LinuxWorldPoolService(store, generator, Path.Combine(root, "failure-policy-generated"));
        var settings = new AppSettings();
        settings.Automation.AutoCreate.EnableWorldPool = true;
        pool.UpdateSettings(settings, installation);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!pool.GetStatus().Diagnostic.Contains("3 consecutive candidate generation failures", StringComparison.Ordinal))
            await Task.Delay(10, timeout.Token);
        checks.Check(pool.GetStatus().Diagnostic.Contains("candidate-failure-4", StringComparison.Ordinal) && !Directory.Exists(scratch),
            "candidate-rejection-resets-failure-count-and-three-consecutive-failures-stop-before-server-start");
    }

}

sealed class ScriptedCandidateFailureFilter : ILinuxWorldSeedBatchFilter
{
    private int candidateIndex;
    public Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata,
        string serverVersion, CancellationToken cancellationToken) => throw new InvalidOperationException("Only batches should be evaluated.");

    public Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(IReadOnlyList<LinuxWorldSeedCandidate> candidates,
        string serverVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<LinuxSeedFilterResult>>(candidates.Select(_ =>
        {
            int index = candidateIndex++;
            return index == 1 ? new LinuxSeedFilterResult(true, false, "ordinary-candidate-rejection")
                : new LinuxSeedFilterResult(true, false, $"candidate-failure-{index}", CandidateFailure: true);
        }).ToArray());
    }
}

sealed class RecordingFilter : ILinuxWorldSeedBatchFilter
{
    public int SingleCalls;
    public ConcurrentBag<int> BatchSizes { get; } = [];
    public ConcurrentBag<TerrariaWorldSeedMetadata> Candidates { get; } = [];
    public Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata, string serverVersion, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref SingleCalls);
        throw new InvalidOperationException("A prescreened pool candidate must not be screened again.");
    }
    public Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(IReadOnlyList<LinuxWorldSeedCandidate> candidates, string serverVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BatchSizes.Add(candidates.Count);
        foreach (LinuxWorldSeedCandidate candidate in candidates) Candidates.Add(candidate.Metadata);
        return Task.FromResult<IReadOnlyList<LinuxSeedFilterResult>>(candidates.Select(_ => new LinuxSeedFilterResult(true, true, "Accepted test candidate.")).ToArray());
    }
}

sealed class CountingStore(IWorldPoolStore inner) : IWorldPoolStore
{
    public int EnsureCalls;
    public int RemoveCalls;
    public ConcurrentBag<TerrariaWorldSeedMetadata> AddedMetadata { get; } = [];
    public int Count(string signature) => inner.Count(signature);
    public bool HasCapacity(string signature, int targetCount) => inner.HasCapacity(signature, targetCount);
    public bool EnsureSignature(string signature) { Interlocked.Increment(ref EnsureCalls); return inner.EnsureSignature(signature); }
    public IDisposable? TryReserveInstallation() => inner.TryReserveInstallation();
    public bool TryAdd(string signature, string sourceWorldPath, TerrariaWorldSeedMetadata metadata, out WorldPoolItem item, int targetCount = WorldPoolCapacity.Maximum)
    {
        bool added = inner.TryAdd(signature, sourceWorldPath, metadata, out item, targetCount);
        if (added) AddedMetadata.Add(metadata);
        return added;
    }
    public bool TryPeekFirst(string signature, out WorldPoolItem item) => inner.TryPeekFirst(signature, out item);
    public void RemoveFirst(string signature, WorldPoolItem item) { Interlocked.Increment(ref RemoveCalls); inner.RemoveFirst(signature, item); }
    public bool TryGetWorldPath(WorldPoolItem item, out string worldPath) => inner.TryGetWorldPath(item, out worldPath);
}
