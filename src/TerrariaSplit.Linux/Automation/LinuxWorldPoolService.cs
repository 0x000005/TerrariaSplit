using TerrariaSplit.Application.Ports;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Automation;

public sealed class LinuxWorldPoolService : IAsyncDisposable
{
    private readonly WorldPoolCoordinator<LinuxTerrariaInstallation, LinuxAcceptedWorldSeed> pool;

    public LinuxWorldPoolService(IWorldPoolStore store, LinuxHeadlessWorldGenerator generator, string generatedDirectory,
        Func<LinuxTerrariaDiscovery>? discoverInstallation = null)
    {
        pool = new(store, new Backend(generator, Path.GetFullPath(generatedDirectory),
            discoverInstallation ?? (() => LinuxTerrariaLocator.Discover())));
    }

    public static int CalculateCandidateParallelism(int logicalProcessorCount) =>
        WorldFilterRequest.PoolConcurrency(logicalProcessorCount);

    private static PoolServer<LinuxTerrariaInstallation>? Resolve(LinuxTerrariaInstallation? installation)
    {
        if (installation is null) return null;
        string? version = TerrariaFeatureCatalog.TryParseVersion(installation.Version, out Version parsed) &&
            LinuxGameSupport.CanAttempt(TerrariaFeature.BackgroundWorldCreation, parsed.ToString()) ? parsed.ToString() : null;
        return new(installation, version, installation.ServerPath is not null);
    }

    public static bool TryGetSignature(AppSettings settings, LinuxTerrariaInstallation? installation, out string signature)
    {
        signature = Resolve(installation)?.Version is string version ? WorldPoolSignature.From(settings, version) : string.Empty;
        return signature.Length > 0;
    }

    public string? CurrentSignature => pool.CurrentSignature;
    public LinuxTerrariaInstallation? CurrentInstallation => pool.Server?.Installation;
    public void UpdateSettings(AppSettings settings) => pool.UpdateSettings(settings);
    public void UpdateSettings(AppSettings settings, LinuxTerrariaInstallation? installation) =>
        pool.UpdateSettings(settings, Resolve(installation), discover: false);
    public WorldPoolStatus GetStatus() => pool.GetStatus();
    public bool TryAcquireWorld(string expectedSignature, out PooledWorldLease? lease, out string diagnostic) =>
        pool.TryAcquireWorld(expectedSignature, out lease, out diagnostic);
    public ValueTask DisposeAsync() => pool.DisposeAsync();

    private sealed class Backend(LinuxHeadlessWorldGenerator generator, string output, Func<LinuxTerrariaDiscovery> discover)
        : IWorldPoolBackend<LinuxTerrariaInstallation, LinuxAcceptedWorldSeed>
    {
        public string UnavailableMessage => $"A verified native Terraria {LinuxGameSupport.Family} server is required for the world pool.";
        public PoolServer<LinuxTerrariaInstallation>? Discover() => Resolve(discover().PreferredInstallation);

        public Task<PoolBatch<LinuxAcceptedWorldSeed>> ScreenAsync(LinuxTerrariaInstallation server,
            AutoCreateWorldSettings settings, int priorFailures, CancellationToken token) =>
            generator.ScreenPoolCandidatesAsync(settings, server.Version!,
                WorldFilterRequest.IsEnabled(settings) ? CalculateCandidateParallelism(Environment.ProcessorCount) : 1, token, priorFailures);

        public async Task<PoolWorld> GenerateAsync(LinuxTerrariaInstallation server, LinuxAcceptedWorldSeed seed,
            string language, CancellationToken token)
        {
            var result = await generator.GenerateAcceptedAsync(server.ServerPath!, seed, output, token,
                appLanguage: language).ConfigureAwait(false);
            return new(result.Succeeded ? result.WorldPath : null, result.Metadata, result.Diagnostic);
        }
    }
}
