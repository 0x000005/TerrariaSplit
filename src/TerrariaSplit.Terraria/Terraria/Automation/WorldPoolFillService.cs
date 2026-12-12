using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Terraria.Automation;

public sealed class WorldPoolFillService : IDisposable, IAsyncDisposable
{
    private readonly Backend backend;
    private readonly WorldPoolCoordinator<TerrariaServerTarget, Candidate> pool;

    public WorldPoolFillService(IWorldPoolStore store, IRuntimeDataPaths? paths = null)
    {
        backend = new Backend(paths);
        pool = new(store, backend);
    }

    public void UpdateSettings(AppSettings settings) => pool.UpdateSettings(settings);

    internal PooledWorldLease? Acquire(string signature) =>
        pool.TryAcquireWorld(signature, out var lease, out _) ? lease : null;

    public async ValueTask DisposeAsync()
    {
        await pool.DisposeAsync().ConfigureAwait(false);
        backend.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed record Candidate(AutoCreateWorldSettings Settings, string? Seed);

    private sealed class Backend(IRuntimeDataPaths? paths) : IWorldPoolBackend<TerrariaServerTarget, Candidate>, IDisposable
    {
        private readonly HeadlessWorldGenerator generator = new(paths);
        private readonly WorldPoolSeedFilter filter = new(Environment.ProcessorCount);
        public string UnavailableMessage => "A verified TerrariaServer matching the running game is required for the world pool.";

        public PoolServer<TerrariaServerTarget>? Discover()
        {
            if (TerrariaServerLocator.TryResolveTarget() is not { } server ||
                !server.GenerationCapability.CanAttempt ||
                !TerrariaFeatureCatalog.TryParseVersion(server.FileVersion, out Version version)) return null;
            string? running = TerrariaMenuProfile.TryGetRunningTerrariaFileVersion();
            if (running is not null && (!TerrariaFeatureCatalog.TryParseVersion(running, out Version client) || client != version))
                return null;
            return new(server, version.ToString(), true);
        }

        public async Task<PoolBatch<Candidate>> ScreenAsync(TerrariaServerTarget server,
            AutoCreateWorldSettings settings, int priorFailures, CancellationToken token)
        {
            if (!WorldFilterRequest.IsEnabled(settings))
                return new(true, [new(settings, null)], "Resource filters are disabled.");
            if (!server.FilteringCapability.CanAttempt) return new(false, [], server.FilteringCapability.Diagnostic);
            if (priorFailures == 0) filter.Reset();
            var batch = await filter.FilterBatchAsync(settings, server.FilteringBuild.Version, token).ConfigureAwait(false);
            return new(batch.Failure is null,
                batch.AcceptedSeeds.Select(seed => new Candidate(seed.GenerationSettings(settings), seed.SeedText)).ToArray(),
                batch.Failure ?? string.Empty, filter.ConsecutiveCandidateFailures);
        }

        public async Task<PoolWorld> GenerateAsync(TerrariaServerTarget server, Candidate candidate, string language, CancellationToken token)
        {
            var result = await generator.GenerateAsync(server, language, candidate.Settings, candidate.Seed,
                worldNameOverride: null, token, skipSeedFilter: true).ConfigureAwait(false);
            return new(result.Keep ? result.WorldPath : null, result.Metadata, result.FailureDetail, result);
        }

        public void Dispose()
        {
            generator.Dispose();
            filter.Dispose();
        }
    }
}
