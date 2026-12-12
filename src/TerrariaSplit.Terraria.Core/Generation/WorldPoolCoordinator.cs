namespace TerrariaSplit.Terraria.Automation;

public sealed record WorldPoolStatus(bool Running, int Count, int Target, string Diagnostic, string? Signature);

internal sealed record PoolServer<T>(T Installation, string? Version, bool CanGenerate);
internal sealed record PoolBatch<T>(bool Available, IReadOnlyList<T> Accepted, string Diagnostic,
    int ConsecutiveCandidateFailures = 0);

internal sealed record PoolWorld(string? WorldPath, TerrariaWorldSeedMetadata Metadata, string Diagnostic,
    IDisposable? Workspace = null) : IDisposable
{
    public void Dispose()
    {
        if (Workspace is not null) Workspace.Dispose();
        else if (WorldPath is not null)
        {
            try { File.Delete(WorldPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Event(LogLevel.Warning, "Automation", "world-pool.generated-file-cleanup.failed", exception: ex);
            }
        }
    }
}

internal interface IWorldPoolBackend<TServer, TSeed>
{
    PoolServer<TServer>? Discover();
    string UnavailableMessage { get; }
    Task<PoolBatch<TSeed>> ScreenAsync(TServer server, AutoCreateWorldSettings settings,
        int priorFailures, CancellationToken token);
    Task<PoolWorld> GenerateAsync(TServer server, TSeed seed, string language, CancellationToken token);
}

internal sealed class WorldPoolCoordinator<TServer, TSeed>(
    IWorldPoolStore store, IWorldPoolBackend<TServer, TSeed> backend) : IAsyncDisposable
{
    private readonly object sync = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly Queue<TSeed> accepted = new();
    private CancellationTokenSource configuration = new();
    private AppSettings? settings;
    private PoolServer<TServer>? server;
    private string? signature;
    private string? appliedSignature;
    private string diagnostic = string.Empty;
    private PooledWorldLease? activeLease;
    private IDisposable? installationLock;
    private Task? loop;
    private bool running;
    private bool disposed;
    private bool autoDiscover;
    private long? lastDiscovery;
    private int failures;

    public string? CurrentSignature { get { lock (sync) return signature; } }
    public PoolServer<TServer>? Server { get { lock (sync) return server; } }

    public void UpdateSettings(AppSettings value, PoolServer<TServer>? selected = null, bool discover = true)
    {
        var snapshot = AppSettingsCloner.Clone(value);
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            autoDiscover = discover;
            // Only a newly verified discovery may invalidate a persisted pool.
            if (discover && settings?.Automation.AutoCreate.EnableWorldPool != true)
                lastDiscovery = null;
            ApplySettings(snapshot, discover ? server : selected);
            loop ??= Task.Run(() => RunAsync(lifetime.Token));
            Signal();
        }
    }

    private void ApplySettings(AppSettings snapshot, PoolServer<TServer>? selected)
    {
        string? next = selected?.Version is { Length: > 0 } version
            ? WorldPoolSignature.From(snapshot, version) : null;
        if (signature != next || server != selected ||
            settings?.Automation.AutoCreate.EnableWorldPool != snapshot.Automation.AutoCreate.EnableWorldPool)
        {
            configuration.Cancel();
            configuration.Dispose();
            configuration = new();
            accepted.Clear();
            failures = 0;
        }
        settings = snapshot;
        server = selected;
        signature = next;
        diagnostic = next is null ? backend.UnavailableMessage : string.Empty;
        if (!autoDiscover || lastDiscovery.HasValue) ApplySignature();
    }

    private void ApplySignature()
    {
        if (disposed || activeLease is not null || signature is null || signature == appliedSignature ||
            settings?.Automation.AutoCreate.EnableWorldPool != true) return;
        if (store.EnsureSignature(signature)) appliedSignature = signature;
    }

    private void Signal()
    {
        if (!disposed && wake.CurrentCount == 0) wake.Release();
    }

    private void RefreshInstallation()
    {
        lock (sync)
        {
            if (disposed || !autoDiscover || settings?.Automation.AutoCreate.EnableWorldPool != true ||
                lastDiscovery is long last && System.Diagnostics.Stopwatch.GetElapsedTime(last) < WorldPoolFillPolicy.IdleInterval)
                return;
            lastDiscovery = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        var found = backend.Discover();
        lock (sync)
        {
            if (!disposed && autoDiscover && settings?.Automation.AutoCreate.EnableWorldPool == true)
                ApplySettings(settings, found);
        }
    }

    public WorldPoolStatus GetStatus()
    {
        lock (sync)
            return new(running, signature is not null && signature == appliedSignature ? store.Count(signature) : 0,
                WorldPoolFillPolicy.Target(settings?.Automation.AutoCreate), diagnostic, signature);
    }

    public bool TryAcquireWorld(string expectedSignature, out PooledWorldLease? lease, out string reason)
    {
        lock (sync)
        {
            lease = null;
            if (disposed || settings?.Automation.AutoCreate.EnableWorldPool != true)
            { reason = "The world pool is not active."; return false; }
            if (string.IsNullOrWhiteSpace(expectedSignature) || expectedSignature != signature || signature != appliedSignature)
            { reason = "The requested world-pool signature is not the current known signature."; return false; }
            if (activeLease is not null) { reason = "Another pooled world installation is in progress."; return false; }
            installationLock = store.TryReserveInstallation();
            if (installationLock is null) { reason = "Another instance is installing a pooled world."; return false; }
            try
            {
                if (!PooledWorldSelection.TrySelect(store, expectedSignature, settings.Automation.AutoCreate,
                        out WorldPoolItem item, out string path))
                {
                    reason = "No matching pooled world is available.";
                    return false;
                }
                activeLease = lease = new PooledWorldLease(ReleaseWorld, expectedSignature, item, path);
                reason = string.Empty;
                return true;
            }
            finally
            {
                if (activeLease is null) ReleaseInstallationLock();
            }
        }
    }

    private OperationResult ReleaseWorld(PooledWorldLease lease, bool installed)
    {
        lock (sync)
        {
            if (!ReferenceEquals(activeLease, lease)) return OperationResult.Failure("The pooled world lease is no longer active.");
            try
            {
                if (installed)
                {
                    if (!store.TryPeekFirst(lease.Signature, out WorldPoolItem first) || first != lease.Item)
                        return OperationResult.Failure("The leased world was removed before the installation committed.");
                    store.RemoveFirst(lease.Signature, lease.Item);
                }
                return OperationResult.Success();
            }
            catch (Exception ex) { return OperationResult.Failure(ex.Message, ex); }
            finally
            {
                activeLease = null;
                ReleaseInstallationLock();
                try { ApplySignature(); }
                catch (Exception exception)
                {
                    diagnostic = exception.Message;
                    AppLog.Event(LogLevel.Warning, "Automation", "world-pool.signature.deferred", exception: exception);
                }
                Signal();
            }
        }
    }

    private void ReleaseInstallationLock()
    {
        installationLock?.Dispose();
        installationLock = null;
    }

    private enum FillOutcome { Idle, Screened, Banked, Failed }

    private async Task<FillOutcome> FillAsync()
    {
        RefreshInstallation();
        string expected;
        TServer target;
        AppSettings snapshot;
        CancellationToken token;
        int priorFailures;
        bool needsBatch;
        lock (sync)
        {
            ApplySignature();
            if (disposed || settings?.Automation.AutoCreate.EnableWorldPool != true ||
                signature is null || server is null || signature != appliedSignature ||
                !WorldPoolFillPolicy.NeedsWorld(store, signature, settings.Automation.AutoCreate))
                return FillOutcome.Idle;
            if (!server.CanGenerate)
            {
                diagnostic = backend.UnavailableMessage;
                return FillOutcome.Idle;
            }
            running = true;
            snapshot = settings;
            target = server.Installation;
            expected = signature;
            token = configuration.Token;
            priorFailures = failures;
            needsBatch = accepted.Count == 0;
        }
        if (needsBatch)
        {
            var batch = await backend.ScreenAsync(target, snapshot.Automation.AutoCreate, priorFailures, token)
                .ConfigureAwait(false);
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                diagnostic = batch.Diagnostic;
                failures = batch.ConsecutiveCandidateFailures;
                if (!batch.Available) return FillOutcome.Failed;
                foreach (TSeed candidate in batch.Accepted) accepted.Enqueue(candidate);
            }
        }

        TSeed seed;
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            if (accepted.Count == 0) return FillOutcome.Screened;
            seed = accepted.Dequeue();
        }
        using PoolWorld result = await backend.GenerateAsync(target, seed, snapshot.General.Language, token)
            .ConfigureAwait(false);
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            diagnostic = result.Diagnostic;
            if (result.WorldPath is null) return FillOutcome.Failed;
            if (WorldPoolFillPolicy.TryBank(store, expected, settings!.Automation.AutoCreate,
                result.WorldPath, result.Metadata, out WorldPoolItem item))
            {
                AppLog.Event(LogLevel.Information, "Automation", "world-pool.banked", new { item.WorldFileName });
                return FillOutcome.Banked;
            }
            if (!WorldPoolFillPolicy.NeedsWorld(store, expected, settings.Automation.AutoCreate)) return FillOutcome.Idle;
            diagnostic = "The generated world could not be added to the world pool.";
            return FillOutcome.Failed;
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var outcome = FillOutcome.Idle;
            try
            {
                outcome = await FillAsync().ConfigureAwait(false);
                if (outcome == FillOutcome.Failed)
                    AppLog.Failure("Automation", "world-pool.fill.failed", "Background world generation failed.", diagnostic);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception)
            {
                lock (sync) diagnostic = exception.Message;
                AppLog.Failure("Automation", "world-pool.fill.failed", "Background world generation failed.", exception.Message, exception);
            }
            finally { lock (sync) running = false; }
            TimeSpan wait = outcome is FillOutcome.Screened or FillOutcome.Banked
                ? TimeSpan.FromMilliseconds(10) : WorldPoolFillPolicy.IdleInterval;
            try { await wake.WaitAsync(wait, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pending;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            configuration.Cancel();
            lifetime.Cancel();
            pending = loop;
        }
        if (pending is not null) await pending.ConfigureAwait(false);
        configuration.Dispose();
        lifetime.Dispose();
        wake.Dispose();
    }
}
