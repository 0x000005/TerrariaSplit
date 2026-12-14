using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Filtering;
using TerrariaSplit.Localization;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Desktop.Race;

internal sealed class LinuxRaceWorldGenerationService : ITerrariaRaceWorldGenerationService
{
    private readonly LinuxWorldSeedFilter seedFilter = new();
    private readonly Dictionary<string, LinuxAcceptedWorldSeed> acceptedSeeds = new(StringComparer.Ordinal);
    private readonly object sync = new();
    private readonly CancellationTokenSource lifetime = new();
    private LinuxHeadlessWorldGenerator? generator;
    private int disposed;

    public async Task<TerrariaRaceWorldGenerationResult> GenerateAndInstallAsync(
        AutoCreateWorldSettings settings, string seedText, string worldName, string? appLanguage,
        CancellationToken cancellationToken, IProgress<int>? progress = null,
        int progressMaximum = 80, bool seedFilterAlreadyAccepted = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(seedText);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        LinuxTerrariaInstallation? server = ResolveServer();
        if (server is null)
            return TerrariaRaceWorldGenerationResult.Failure("An official native Linux TerrariaServer 1.4.6.x installation was not found.");

        AutoCreateWorldSettings snapshot = RaceGenerationOptions.Snapshot(settings);
        LinuxAcceptedWorldSeed? accepted = null;
        if (seedFilterAlreadyAccepted)
        {
            lock (sync) acceptedSeeds.TryGetValue(CreateCandidateKey(snapshot, server.Version!, seedText), out accepted);
            if (accepted is null)
                return TerrariaRaceWorldGenerationResult.Failure("The seed has no matching Linux resource-filter result for this server version and world configuration.");
        }
        else
        {
            snapshot = TerrariaWorldSeedOptions.ResolveRandomEvil(snapshot, () => Random.Shared.Next(1, 3));
            TerrariaCopiedSeed copied = CreateCopiedSeed(snapshot, seedText);
            var predictions = await seedFilter.EvaluateRaceBatchAsync(
                [new(snapshot, copied.Metadata)], server.Version!, cancellation.Token).ConfigureAwait(false);
            WorldSeedFilterPrediction filtered = predictions[0];
            if (!filtered.AcceptSeed)
                return TerrariaRaceWorldGenerationResult.Failure(filtered.Detail, retryable: !filtered.IsFatal);
            accepted = new(snapshot, copied, server.Version!);
        }

        LinuxHeadlessWorldGenerator activeGenerator;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            activeGenerator = generator ??= new LinuxHeadlessWorldGenerator(RaceWorldWorkspaceFiles.ScratchDirectory, seedFilter);
        }
        string outputDirectory = RaceWorldWorkspaceFiles.GenerationOutputDirectory;
        LinuxWorldGenerationResult result = await activeGenerator.GenerateAcceptedAsync(server.ServerPath!, accepted,
            outputDirectory, cancellation.Token, worldName,
            RaceGenerationOptions.MapProgress(progress, progressMaximum), appLanguage).ConfigureAwait(false);
        if (!result.Succeeded)
            return TerrariaRaceWorldGenerationResult.Failure(result.Diagnostic, result.Rejected);
        if (!RaceWorldWorkspaceFiles.IsGeneratedWorldPath(result.WorldPath) || !File.Exists(result.WorldPath))
            return TerrariaRaceWorldGenerationResult.Failure("The native Terraria server did not publish a world in the private race workspace.");

        string installedPath = RaceWorldWorkspaceFiles.CreateWorldPath(worldName);
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            File.Move(result.WorldPath, installedPath, overwrite: false);
        }
        catch
        {
            File.Delete(result.WorldPath);
            throw;
        }
        progress?.Report(Math.Clamp(progressMaximum, 0, 100));
        return TerrariaRaceWorldGenerationResult.Success(installedPath);
    }

    public async Task<TerrariaRaceSeedFilterBatchResult> FilterSeedBatchAsync(
        AutoCreateWorldSettings settings, IReadOnlyList<string> seedTexts,
        CancellationToken cancellationToken, int initialConsecutiveCandidateFailures = 0)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(seedTexts);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        cancellation.Token.ThrowIfCancellationRequested();
        lock (sync) acceptedSeeds.Clear();
        if (seedTexts.Count == 0)
            return TerrariaRaceSeedFilterBatchResult.Complete([], 0, "No seeds were supplied.", Math.Max(0, initialConsecutiveCandidateFailures));
        LinuxTerrariaInstallation? server = ResolveServer();
        if (server is null)
            return TerrariaRaceSeedFilterBatchResult.Fatal(seedTexts.Count, "An official native Linux TerrariaServer 1.4.6.x installation was not found.");

        var candidates = new LinuxWorldSeedCandidate[seedTexts.Count];
        var accepted = new LinuxAcceptedWorldSeed[seedTexts.Count];
        var keys = new string[seedTexts.Count];
        for (int index = 0; index < seedTexts.Count; index++)
        {
            AutoCreateWorldSettings snapshot = RaceGenerationOptions.Snapshot(settings);
            keys[index] = CreateCandidateKey(snapshot, server.Version!, seedTexts[index]);
            snapshot = TerrariaWorldSeedOptions.ResolveRandomEvil(snapshot, () => Random.Shared.Next(1, 3));
            TerrariaCopiedSeed copied = CreateCopiedSeed(snapshot, seedTexts[index]);
            candidates[index] = new(snapshot, copied.Metadata);
            accepted[index] = new(snapshot, copied, server.Version!);
        }
        var results = await seedFilter.EvaluateRaceBatchAsync(
            candidates, server.Version!, cancellation.Token).ConfigureAwait(false);
        var batch = TerrariaRaceSeedFilterBatchResult.Classify(seedTexts, results, initialConsecutiveCandidateFailures);
        if (!batch.HasFatalError)
        {
            lock (sync)
            {
                foreach (TerrariaRaceSeedFilterCandidate candidate in batch.AcceptedCandidates)
                    acceptedSeeds[keys[candidate.BatchIndex]] = accepted[candidate.BatchIndex];
            }
        }
        return batch;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        LinuxHeadlessWorldGenerator? activeGenerator;
        lock (sync)
        {
            activeGenerator = generator;
            acceptedSeeds.Clear();
        }
        if (activeGenerator is not null)
            activeGenerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static LinuxTerrariaInstallation? ResolveServer() => LinuxTerrariaLocator.Discover().Installations.FirstOrDefault(
        static installation => installation.ServerPath is not null &&
            Version.TryParse(installation.Version, out Version? version) && TerrariaBuilds.IsRaceVersion(version));

    private static TerrariaCopiedSeed CreateCopiedSeed(AutoCreateWorldSettings settings, string seedText) =>
        TerrariaCopiedSeedBuilder.Create(settings, seedText.Trim(),
            TerrariaWorldSeedOptions.EvilCode(settings.WorldEvil, () => Random.Shared.Next(1, 3)));

    private static string CreateCandidateKey(AutoCreateWorldSettings settings, string serverVersion, string seedText) =>
        WorldPoolSignature.From(settings, LanguageNames.English, serverVersion) + "|raceSeed=" +
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(seedText.Trim()));
}
