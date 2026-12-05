using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Protocol;

namespace TerrariaSplit.Terraria.Memory;

internal readonly record struct TerrariaProcessIdentity(int ProcessId, long StartTimeUtcTicks)
{
    public static TerrariaProcessIdentity FromProcess(Process process) => new(process.Id, process.StartTime.ToUniversalTime().Ticks);
}

// Shares immutable metadata and one probe, while retaining valid metadata during optional refreshes.
internal sealed class TerrariaRuntimeLayoutCache(
    Func<TerrariaProcessIdentity, CancellationToken, Task<TerrariaRuntimeMemoryLayout>> probe,
    Func<TerrariaProcessIdentity, RuntimeStartupLayoutDto, CancellationToken, Task>? waitForStartup = null,
    Func<TerrariaProcessIdentity, CancellationToken>? sessionLifetime = null) : IDisposable
{
    public static TerrariaRuntimeLayoutCache Shared { get; } = new(ProbeAsync, TerrariaStartup.WaitAsync,
        TerrariaSessionManager.Shared.GetLifetime);
    private readonly object gate = new();
    private Entry? current;
    private int probeCount;
    public int ProbeCount { get { lock (gate) return probeCount; } }

    private sealed class Entry : IDisposable
    {
        private readonly CancellationTokenSource cancellation;
        public Entry(TerrariaProcessIdentity identity, CancellationToken lifetime)
        {
            Identity = identity;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            Token = cancellation.Token;
        }
        public TerrariaProcessIdentity Identity { get; }
        public CancellationToken Token { get; }
        public TerrariaRuntimeMemoryLayout? Layout;
        public Task<TerrariaRuntimeMemoryLayout>? Pending;
        public void Dispose() { cancellation.Cancel(); MemoryTaskLifetime.Observe(Pending); cancellation.Dispose(); }
    }

    public bool TryGet(TerrariaProcessIdentity identity, out TerrariaRuntimeMemoryLayout? layout,
        TerrariaFeature requiredFeature = TerrariaFeature.GameStateDetection)
    {
        lock (gate)
        {
            layout = current?.Identity == identity && !current.Token.IsCancellationRequested ? current.Layout : null;
            if (layout?.CacheValidationError() is not null) { current!.Layout = null; layout = null; }
            if (layout?.ValidationError(requiredFeature) is not null) layout = null;
            return layout is not null;
        }
    }

    public void InvalidateCore(TerrariaProcessIdentity identity, TerrariaRuntimeMemoryLayout? stale)
    {
        lock (gate)
        {
            if (current?.Identity == identity && ReferenceEquals(current.Layout, stale)) current.Layout = null;
        }
    }

    public async Task<TerrariaRuntimeMemoryLayout> GetAsync(TerrariaProcessIdentity identity,
        TerrariaRuntimeMemoryLayout? refreshLayout, CancellationToken token,
        TerrariaFeature requiredFeature = TerrariaFeature.GameStateDetection)
    {
        token.ThrowIfCancellationRequested();
        CancellationToken ownerLifetime = sessionLifetime?.Invoke(identity) ?? CancellationToken.None;
        ownerLifetime.ThrowIfCancellationRequested();
        Task<TerrariaRuntimeMemoryLayout> pending;
        CancellationToken lifetime;
        lock (gate)
        {
            if (current is null || current.Identity != identity || current.Token.IsCancellationRequested)
            {
                current?.Dispose();
                current = new Entry(identity, ownerLifetime);
            }
            lifetime = current.Token;
            lifetime.ThrowIfCancellationRequested();
            if (current.Layout is { } cached && !ReferenceEquals(cached, refreshLayout) && cached.ValidationError(requiredFeature) is null)
                return cached;
            if (current.Pending is null || current.Pending.IsCompleted)
            {
                current.Pending = ProbeAndStoreAsync(current, requiredFeature);
                MemoryTaskLifetime.Observe(current.Pending);
            }
            pending = current.Pending;
        }
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime);
        TerrariaRuntimeMemoryLayout resolved = await pending.WaitAsync(waiting.Token).ConfigureAwait(false);
        if (resolved.ValidationError(requiredFeature) is { } failure) throw new InvalidOperationException(failure);
        return resolved;
    }

    private async Task<TerrariaRuntimeMemoryLayout> ProbeAndStoreAsync(Entry entry, TerrariaFeature requiredFeature)
    {
        async Task<TerrariaRuntimeMemoryLayout> ResolveOnce()
        {
            entry.Token.ThrowIfCancellationRequested();
            lock (gate) probeCount++;
            return await probe(entry.Identity, entry.Token).ConfigureAwait(false);
        }
        TerrariaRuntimeMemoryLayout layout = await ResolveOnce().ConfigureAwait(false);
        if (layout.Startup is { ReadyAtProbe: false } startup)
        {
            if (waitForStartup is null) throw new InvalidOperationException("Terraria has not completed startup.");
            await waitForStartup(entry.Identity, startup, entry.Token).ConfigureAwait(false);
            layout = await ResolveOnce().ConfigureAwait(false);
        }
        entry.Token.ThrowIfCancellationRequested();
        if (layout.CacheValidationError() is { } error) throw new InvalidOperationException(error);
        lock (gate)
        {
            if (ReferenceEquals(current, entry) && !entry.Token.IsCancellationRequested &&
                (entry.Layout is null || layout.ValidationError(requiredFeature) is null)) entry.Layout = layout;
        }
        return layout;
    }

    public void Dispose() { lock (gate) { current?.Dispose(); current = null; } }

    private static async Task<TerrariaRuntimeMemoryLayout> ProbeAsync(TerrariaProcessIdentity identity, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        AppLog.ForSource().LogInformation($"MemoryBridge shared runtime-layout probe starting; pid={identity.ProcessId}.");
        MemoryBridgeCommandResult result = await new MemoryBridgeClient().ExecuteAsync(
            MemoryBridgeCommands.RuntimeLayout, TimeSpan.FromSeconds(15), token,
            identity.ProcessId.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        RuntimeLayoutResponse? response;
        try { response = JsonSerializer.Deserialize<RuntimeLayoutResponse>(result.StandardOutput); }
        catch (JsonException ex) { throw new InvalidOperationException(result.FailureDetail("Invalid runtime-layout response."), ex); }
        if (response is null) throw new InvalidOperationException(result.FailureDetail("Missing MemoryBridge response."));
        if (response.ProtocolError(identity.ProcessId) is { } protocolError) throw new InvalidOperationException(protocolError);
        if (!result.Succeeded || response.Success != true || response.Layout is null)
            throw new InvalidOperationException($"MemoryBridge layout failed; stage={response.ErrorStage}; pid={identity.ProcessId}; nativeError={response.NativeErrorCode}; error={response.Error ?? result.FailureDetail("Runtime layout discovery failed.")}");
        if (response.Layout.ProcessStartTimeUtcTicks != identity.StartTimeUtcTicks)
            throw new InvalidOperationException("Runtime layout target changed during discovery.");
        TerrariaRuntimeMemoryLayout layout = response.Layout.ToRuntimeMemoryLayout();
        TerrariaSessionManager.Shared.UpdateVersion(identity, layout.TerrariaVersion);
        if (layout.CacheValidationError() is null)
        {
            using Process process = Process.GetProcessById(identity.ProcessId);
            if (TerrariaProcessIdentity.FromProcess(process) != identity) throw new InvalidOperationException("Runtime layout target changed before validation.");
            var memory = new ProcessMemoryReader(process);
            if (!memory.TryReadBool(layout.Core.GameMenuStaticFieldAddress, out _))
                throw new InvalidOperationException("Resolved runtime layout failed its live memory-read validation.");
            if (layout.ValidationError(TerrariaFeature.ForegroundWorldCreation) is null && layout.MenuAutomation is { } menu &&
                (!memory.TryReadInt32(new IntPtr(menu.Statics["menuMode"]), out _) || !memory.TryReadBool(new IntPtr(menu.Statics["generatingWorld"]), out _)))
                layout = layout with { MenuAutomation = null };
        }
        AppLog.ForSource().LogInformation($"MemoryBridge shared runtime-layout probe completed; pid={identity.ProcessId}; elapsedMs={clock.Elapsed.TotalMilliseconds:F0}; fields={layout.ResolvedFieldCount}; menuTypes={layout.MenuAutomation?.Types.Count ?? 0}.");
        AppLog.Debug("memory.layout.readiness", new { identity.ProcessId, identity.StartTimeUtcTicks, layout.TerrariaVersion, layout.Readiness });
        return layout;
    }
}
