using System.Collections.Concurrent;
using System.Text.Json;
using TerrariaSplit.Application;
using TerrariaSplit.Application.Ports;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Protocol;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.Memory;
using TerrariaSplit.Terraria.Processes;

namespace TerrariaSplit.Tests;

internal static class MemorySessionTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("memory session keeps one live target and isolates metadata across PID reuse", TestSuite.Core, IdentityJourney);
        yield return TestCase.Async("memory session reuses a known layout version when file metadata is unavailable", TestSuite.Core, VersionJourney);
        yield return TestCase.Async("memory session preserves healthy metadata during failed optional refreshes", TestSuite.Core, RefreshJourney);
        yield return TestCase.Async("memory session cancels old initialization without cancelling another consumer", TestSuite.Core, CancellationJourney);
        yield return TestCase.Async("memory session rebuilds cancelled cache entries when the same process session is recreated", TestSuite.Core, RecreatedSessionJourney);
        yield return TestCase.Async("memory session race startup bounds version and engine waits within one twenty-second budget", TestSuite.Core, RaceStartupBudgetJourney);
        yield return TestCase.Async("memory session race startup recovers after session exit while preserving caller cancellation", TestSuite.Core, RaceStartupCancellationJourney);
        yield return TestCase.Async("memory session scale scheduler rejects stale completions and reused PIDs", TestSuite.Core, ScaleJourney);
        yield return TestCase.Sync("memory session bridge protocol rejects stale components and wrong targets", TestSuite.Core, ProtocolJourney);
    }

    private static void IdentityJourney()
    {
        var first = new TerrariaProcessIdentity(42, 100);
        var next = new TerrariaProcessIdentity(42, 101);
        var alive = new HashSet<TerrariaProcessIdentity> { first };
        TerrariaProcessIdentity candidate = first;
        int discoveries = 0, metadataReads = 0;
        using var sessions = new TerrariaSessionManager(() => { discoveries++; return candidate; }, alive.Contains,
            _ => { metadataReads++; return new(null, null, "File metadata is unreadable."); });
        TerrariaGameSession original = sessions.GetCurrent()!;
        candidate = next;
        alive.Add(next);
        Check.Equal(first, sessions.GetCurrent()!.Identity);
        Check.Equal(1, discoveries);
        sessions.UpdateVersion(first, "1.4.6.2");
        Check.Equal("1.4.6.2", sessions.GetCurrent()!.Metadata.Version);
        Check.Equal(1, metadataReads);
        sessions.Invalidate(next);
        Check.False(original.Lifetime.IsCancellationRequested);
        alive.Remove(first);
        TerrariaGameSession replacement = sessions.GetCurrent()!;
        Check.True(original.Lifetime.IsCancellationRequested);
        Check.Equal(next, replacement.Identity);
        Check.True(replacement.Metadata.Version is null);
        sessions.UpdateVersion(first, "1.4.5.8");
        Check.True(sessions.GetCurrent()!.Metadata.Version is null);
        sessions.Dispose();
        Check.True(replacement.Lifetime.IsCancellationRequested);
    }

    private static async Task VersionJourney(CancellationToken token)
    {
        var identity = new TerrariaProcessIdentity(42, 100);
        var session = new TerrariaGameSession(identity, new(null, null, "Access denied reading module version."), token);
        using var cache = new TerrariaRuntimeLayoutCache((_, _) => Task.FromResult(Layout(1000)));
        _ = await cache.GetAsync(identity, null, token);
        Check.Equal("1.4.6.2", TerrariaMenuProfile.GetSessionVersion(session, cache));
        Check.Equal(TerrariaMenuProfileKind.StateDriven,
            TerrariaMenuProfile.FromVersion(TerrariaMenuProfile.GetSessionVersion(session, cache)).Kind);
        using var ended = new CancellationTokenSource();
        var invalid = session with { Lifetime = ended.Token };
        ended.Cancel();
        Check.Throws<OperationCanceledException>(() => invalid.OpenProcess());
    }

    private static async Task RefreshJourney(CancellationToken token)
    {
        var identity = new TerrariaProcessIdentity(42, 100);
        var refresh = new TaskCompletionSource<TerrariaRuntimeMemoryLayout>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        TerrariaRuntimeMemoryLayout initial = Layout(1000);
        using var cache = new TerrariaRuntimeLayoutCache((_, _) => ++calls == 1 ? Task.FromResult(initial) : refresh.Task);
        _ = await cache.GetAsync(identity, null, token);
        Task<TerrariaRuntimeMemoryLayout> pending = cache.GetAsync(identity, initial, token);
        Check.True(cache.TryGet(identity, out var retained));
        Check.True(ReferenceEquals(initial, retained));
        refresh.SetException(new InvalidOperationException("Optional world-list discovery failed."));
        await Check.ThrowsAsync<InvalidOperationException>(async () => { _ = await pending; });
        Check.True(cache.TryGet(identity, out retained));
        Check.True(ReferenceEquals(initial, retained));
        Check.True(ReferenceEquals(initial, await cache.GetAsync(identity, null, token)));
        Check.Equal(2, calls);
        cache.InvalidateCore(identity, initial);
        Check.False(cache.TryGet(identity, out _));
    }

    private static async Task CancellationJourney(CancellationToken token)
    {
        var first = new TerrariaProcessIdentity(42, 100);
        var next = new TerrariaProcessIdentity(42, 101);
        using var lifetime = new CancellationTokenSource();
        CancellationToken probeToken = default;
        int calls = 0;
        using var cache = new TerrariaRuntimeLayoutCache((_, ct) =>
        {
            calls++;
            probeToken = ct;
            return Task.FromResult(Layout(1000) with { Startup = new(1, 2, false) });
        }, async (_, _, ct) => await Task.Delay(Timeout.Infinite, ct), _ => lifetime.Token);
        using var consumer = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<TerrariaRuntimeMemoryLayout> one = cache.GetAsync(first, null, consumer.Token);
        Task<TerrariaRuntimeMemoryLayout> two = cache.GetAsync(first, null, token);
        consumer.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async () => { _ = await one; });
        Check.False(probeToken.IsCancellationRequested);
        Check.Equal(1, calls);
        lifetime.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(async () => { _ = await two; });
        Check.True(probeToken.IsCancellationRequested);
        Check.False(cache.TryGet(first, out _));

        var old = new TaskCompletionSource<TerrariaRuntimeMemoryLayout>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var switching = new TerrariaRuntimeLayoutCache((id, _) => id == first ? old.Task : Task.FromResult(Layout(2000)));
        Task<TerrariaRuntimeMemoryLayout> abandoned = switching.GetAsync(first, null, token);
        _ = await switching.GetAsync(next, null, token);
        await Check.ThrowsAsync<OperationCanceledException>(async () => { _ = await abandoned; });
        old.SetException(new InvalidOperationException("Late old probe failure."));
        Check.True(switching.TryGet(next, out _));

        TerrariaProcessIdentity selected = first;
        using var owned = new TerrariaRuntimeLayoutCache((_, _) => Task.FromResult(Layout(1000)),
            sessionLifetime: id => id == selected ? CancellationToken.None : new CancellationToken(canceled: true));
        _ = await owned.GetAsync(first, null, token);
        selected = next;
        _ = await owned.GetAsync(next, null, token);
        await Check.ThrowsAsync<OperationCanceledException>(async () => { _ = await owned.GetAsync(first, null, token); });
        Check.True(owned.TryGet(next, out _));
        Check.Equal(2, owned.ProbeCount);
    }

    private static async Task RecreatedSessionJourney(CancellationToken token)
    {
        var identity = new TerrariaProcessIdentity(42, 100);
        using var sessions = new TerrariaSessionManager(() => identity, _ => true, _ => new(null, "1.4.6.2"));
        TerrariaGameSession original = sessions.GetCurrent()!;
        int calls = 0;
        using var cache = new TerrariaRuntimeLayoutCache((_, _) => Task.FromResult(Layout(1000 * ++calls)),
            sessionLifetime: sessions.GetLifetime);
        TerrariaRuntimeMemoryLayout first = await cache.GetAsync(identity, null, token);
        sessions.Invalidate(identity);
        TerrariaGameSession replacement = sessions.GetCurrent()!;
        Check.True(original.Lifetime.IsCancellationRequested);
        Check.False(replacement.Lifetime.IsCancellationRequested);
        Check.Equal(original.Identity, replacement.Identity);
        TerrariaRuntimeMemoryLayout renewed = await cache.GetAsync(identity, null, token);
        Check.False(ReferenceEquals(first, renewed));
        Check.Equal(new IntPtr(2000), renewed.Core.GameMenuStaticFieldAddress);
        Check.True(ReferenceEquals(renewed, await cache.GetAsync(identity, null, token)));
        Check.Equal(2, calls);
    }

    private static async Task RaceStartupBudgetJourney(CancellationToken token)
    {
        var identity = new TerrariaProcessIdentity(42, 100);
        var session = new TerrariaGameSession(identity, new(null, null), CancellationToken.None);
        var version = new TaskCompletionSource<TerrariaMenuProfile>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layoutStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new StartupClock();
        int layoutCalls = 0;
        Task<TerrariaRaceWorldLockResult> pending = TerrariaRaceWorldLockService.WaitForTerrariaStartupAsync(
            session, [TerrariaFeature.RaceInGameUi], token,
            (_, ct) => version.Task.WaitAsync(ct),
            async (_, ct) =>
            {
                layoutCalls++;
                layoutStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return Layout(1000);
            }, clock);
        clock.Advance(TimeSpan.FromSeconds(12));
        version.SetResult(TerrariaMenuProfile.FromVersion("1.4.6.2"));
        await layoutStarted.Task.WaitAsync(token);
        clock.Advance(TimeSpan.FromSeconds(7));
        Check.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        TerrariaRaceWorldLockResult timeout = await pending;
        Check.False(timeout.Succeeded);
        Check.Equal(TerrariaRaceWorldLockService.StartupPendingMessage, timeout.Message);
        Check.Equal(1, layoutCalls);

        var versionClock = new StartupClock();
        pending = TerrariaRaceWorldLockService.WaitForTerrariaStartupAsync(
            session, [TerrariaFeature.RacePreparation], token,
            async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return TerrariaMenuProfile.FromVersion("1.4.6.2");
            }, (_, _) => { layoutCalls++; return Task.FromResult(Layout(1000)); }, versionClock);
        versionClock.Advance(TimeSpan.FromSeconds(19));
        Check.False(pending.IsCompleted);
        versionClock.Advance(TimeSpan.FromSeconds(1));
        Check.Equal(TerrariaRaceWorldLockService.StartupPendingMessage, (await pending).Message);
        Check.Equal(1, layoutCalls);
    }

    private static async Task RaceStartupCancellationJourney(CancellationToken token)
    {
        var identity = new TerrariaProcessIdentity(42, 100);
        foreach (bool waitForVersion in new[] { true, false })
        {
            using var sessionLifetime = new CancellationTokenSource();
            var session = new TerrariaGameSession(identity, new(null, null), sessionLifetime.Token);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<TerrariaRaceWorldLockResult> pending = TerrariaRaceWorldLockService.WaitForTerrariaStartupAsync(
                session, [TerrariaFeature.RacePreparation], token,
                async (_, ct) =>
                {
                    if (waitForVersion) { entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); }
                    return TerrariaMenuProfile.FromVersion("1.4.6.2");
                }, async (_, ct) =>
                {
                    entered.SetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                    return Layout(1000);
                });
            await entered.Task.WaitAsync(token);
            sessionLifetime.Cancel();
            TerrariaRaceWorldLockResult ended = await pending;
            Check.False(ended.Succeeded);
            Check.Equal(TerrariaRaceWorldLockService.SessionEndedMessage, ended.Message);

            using var caller = CancellationTokenSource.CreateLinkedTokenSource(token);
            pending = TerrariaRaceWorldLockService.WaitForTerrariaStartupAsync(
                session with { Lifetime = CancellationToken.None }, [TerrariaFeature.RacePreparation], caller.Token,
                async (_, ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return TerrariaMenuProfile.FromVersion("1.4.6.2");
                });
            caller.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async () => { _ = await pending; });
        }

        TerrariaRaceWorldLockResult recovered = await TerrariaRaceWorldLockService.WaitForTerrariaStartupAsync(
            new(identity, new(null, "1.4.6.2"), CancellationToken.None), [TerrariaFeature.RacePreparation], token,
            (_, _) => Task.FromResult(TerrariaMenuProfile.FromVersion("1.4.6.2")),
            (_, _) => Task.FromResult(Layout(1000)));
        Check.True(recovered.Succeeded);
    }

    private static async Task ScaleJourney(CancellationToken token)
    {
        var callbacks = new ConcurrentQueue<Action>();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        int calls = 0, completions = 0;
        var applier = new ScaleApplier(ct =>
        {
            int call = Interlocked.Increment(ref calls);
            started.Set();
            release.Wait(token); // Deliberately return a late result even after reset.
            return TerrariaUiScalePatchResult.Applied(42, "Applied") with { ProcessStartTimeUtcTicks = 99 + call };
        });
        var scheduler = new UiScalePatchScheduler(applier, callbacks.Enqueue, () => DateTime.UtcNow, _ => { }, TimeSpan.Zero);
        scheduler.Completed += _ => completions++;
        var snapshot = new TerrariaWatchSnapshot(true, 42, true, true, TerrariaGameFacts.Unknown,
            TerrariaWorldGenerationState.Unknown, false, "ready", 100);
        try
        {
            scheduler.Schedule(true, snapshot);
            await Task.Run(() => started.Wait(token), token);
            scheduler.Reset();
            release.Set();
            await CompleteCallback();
            Check.Equal(0, completions);
            scheduler.Schedule(true, snapshot with { ProcessStartTimeUtcTicks = 101 });
            await CompleteCallback();
            Check.Equal(1, completions);
            scheduler.Schedule(true, snapshot with { ProcessStartTimeUtcTicks = 101 });
            Check.Equal(2, calls);
            scheduler.Schedule(true, snapshot with { ProcessStartTimeUtcTicks = 102 });
            await CompleteCallback();
            Check.Equal(3, calls);
        }
        finally { release.Set(); scheduler.Dispose(); }

        async Task CompleteCallback()
        {
            Action? callback;
            while (!callbacks.TryDequeue(out callback)) await Task.Delay(1, token);
            callback();
        }
    }

    private static void ProtocolJourney()
    {
        RuntimeLayoutResponse old = JsonSerializer.Deserialize<RuntimeLayoutResponse>("{\"Success\":true,\"Error\":null,\"Layout\":null}")!;
        Check.True(old.ProtocolError(42) is not null);
        var current = new RuntimeLayoutResponse(true, null, null, MemoryBridgeProtocol.Version, TargetProcessId: 42);
        Check.True(current.ProtocolError(42) is null);
        Check.True((current with { TargetProcessId = 43 }).ProtocolError(42) is not null);
        Check.True((current with { ProtocolVersion = 999 }).ProtocolError(42) is not null);

        using var directory = new TestDirectory();
        var client = new MemoryBridgeClient();
        Check.True(client.FindExecutable(directory.Path) is null);
        string buildDirectory = directory.Combine("TerrariaSplit.MemoryBridge");
        Directory.CreateDirectory(buildDirectory);
        string buildPath = System.IO.Path.Combine(buildDirectory, "TerrariaSplit.MemoryBridge.exe");
        File.WriteAllBytes(buildPath, []);
        Check.Equal(buildPath, client.FindExecutable(directory.Path));
        string publishedPath = directory.Combine("TerrariaSplit.MemoryBridge.exe");
        File.WriteAllBytes(publishedPath, []);
        Check.Equal(publishedPath, client.FindExecutable(directory.Path));
    }

    private static TerrariaRuntimeMemoryLayout Layout(int address) => new("1.4.6.2", new(new IntPtr(address), IntPtr.Zero, IntPtr.Zero),
        new(new Dictionary<string, IntPtr>()), null, null, null, null,
        new(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, -1, -1, -1, -1, -1, -1, -1, -1), 1, Startup: new(1, 2, true));

    private sealed class ScaleApplier(Func<CancellationToken, TerrariaUiScalePatchResult> apply) : ITerrariaUiScalePatchApplier
    {
        public TerrariaUiScalePatchResult TryApply(CancellationToken cancellationToken) => apply(cancellationToken);
    }

    private sealed class StartupClock : TimeProvider
    {
        private readonly List<StartupTimer> timers = [];
        private TimeSpan elapsed;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new StartupTimer(this, callback, state);
            timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan duration)
        {
            elapsed += duration;
            foreach (StartupTimer timer in timers.ToArray()) timer.FireIfDue();
        }

        private sealed class StartupTimer(StartupClock clock, TimerCallback callback, object? state) : ITimer
        {
            private TimeSpan due = TimeSpan.MaxValue;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (period != Timeout.InfiniteTimeSpan) throw new ArgumentException("Only one-shot startup timers are expected.");
                due = dueTime == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : clock.elapsed + dueTime;
                return true;
            }
            public void FireIfDue()
            {
                if (clock.elapsed < due) return;
                due = TimeSpan.MaxValue;
                callback(state);
            }
            public void Dispose() => due = TimeSpan.MaxValue;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
