using System.Collections.Concurrent;
using System.Threading.Channels;
using TerrariaSplit.Models;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Client;

internal interface IRaceProgressSession
{
    bool IsInRoom { get; }
    RaceServerConnectionStatus ConnectionStatus { get; }
    Task<RaceOperationResult<RaceRoomProgressState>> ResetProgressAsync(long packageRevision, string runId, CancellationToken cancellationToken);
    Task<RaceOperationResult<RaceRoomProgressState>> ReportStartAsync(RaceRunStartReport report, CancellationToken cancellationToken);
    Task<RaceOperationResult<RaceRoomProgressState>> ReportSplitAsync(RaceSplitReport report, CancellationToken cancellationToken);
    Task<RaceOperationResult<RaceRoomState>> ReportDeathAsync(RaceDeathReport report, CancellationToken cancellationToken);
}

/// <summary>One reset barrier per run. Progress is ordered; death notifications cannot hold up splits.</summary>
internal sealed class RaceProgressTransport : IDisposable, IAsyncDisposable
{
    private const int MaxDeathAttempts = 4;
    private readonly IRaceProgressSession session;
    private readonly Action<string> logDebug;
    private readonly Action<Exception, string> logError;
    private readonly TimeProvider clock;
    private readonly object sync = new();
    private Run? active;
    private Task pump = Task.CompletedTask;
    private bool disposed;

    public RaceProgressTransport(IRaceProgressSession session, Action<string> logDebug,
        Action<Exception, string> logError, TimeProvider? timeProvider = null)
    {
        this.session = session;
        this.logDebug = logDebug;
        this.logError = logError;
        clock = timeProvider ?? TimeProvider.System;
    }

    private sealed record Submission(string? Key, string Operation, Func<CancellationToken, Task<Reply>> Send);
    private enum SendOutcome { Acknowledged, Rejected }
    private readonly record struct Reply(bool Succeeded, string ErrorCode, string Message)
    {
        public static async Task<Reply> From<T>(Task<RaceOperationResult<T>> request)
        {
            var result = await request.ConfigureAwait(false);
            return new(result.Succeeded, result.ErrorCode, result.Message);
        }
    }

    private sealed class Run(RaceRoomState room, string nickname)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string RoomCode { get; } = room.RoomCode;
        public string InstanceId { get; } = room.InstanceId;
        public long Revision { get; } = room.PackageRevision;
        public string Nickname { get; } = nickname;
        public CancellationTokenSource Lifetime { get; } = new();
        public TaskCompletionSource Prepared { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Channel<Submission> Progress { get; } = Channel.CreateUnbounded<Submission>(new() { SingleReader = true });
        public Channel<Submission> Deaths { get; } = Channel.CreateUnbounded<Submission>(new() { SingleReader = true });
        public ConcurrentDictionary<string, byte> Scheduled { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Matches(string roomCode, string player) => RoomCode == roomCode &&
            string.Equals(Nickname, player, StringComparison.OrdinalIgnoreCase);

        public void Queue(Submission item)
        {
            if (item.Key is not null && !Scheduled.TryAdd(item.Key, 0)) return;
            if (!Progress.Writer.TryWrite(item) && item.Key is not null) Scheduled.TryRemove(item.Key, out _);
        }
    }

    public bool RequiresReset(RaceRoomState state)
    {
        lock (sync) return active is null || !state.MatchesPackage(active.RoomCode, active.InstanceId, active.Revision);
    }

    public Task Reset(RaceRoomState state, string nickname, Func<CancellationToken, Task<bool>>? prepare = null)
    {
        lock (sync)
        {
            if (disposed) return Task.CompletedTask;
            // Applying the host route and installing its world both reset the local timer.
            // Before the countdown they initialize one run, even if the first request is still pending.
            if (state.ScheduledStartUtc is null && active is { } current &&
                state.MatchesPackage(current.RoomCode, current.InstanceId, current.Revision) &&
                string.Equals(nickname, current.Nickname, StringComparison.OrdinalIgnoreCase))
                return current.Prepared.Task;
            ClearLocked();
            var next = new Run(state, nickname);
            active = next;
            Task previous = pump;
            pump = Task.Run(async () =>
            {
                try
                {
                    await previous.ConfigureAwait(false);
                    await PumpAsync(next, prepare).ConfigureAwait(false);
                }
                finally { next.Prepared.TrySetResult(); }
            });
            return next.Prepared.Task;
        }
    }

    public void Clear()
    {
        lock (sync) ClearLocked();
    }

    private void ClearLocked()
    {
        var old = active;
        active = null;
        if (old is null) return;
        old.Progress.Writer.TryComplete();
        old.Deaths.Writer.TryComplete();
        old.Lifetime.Cancel();
    }

    private Run? GetRun(string roomCode, string nickname)
    {
        lock (sync)
            return active is { Revision: > 0 } run && run.Matches(roomCode, nickname) && session.IsInRoom ? run : null;
    }

    public void QueueReports(string roomCode, string nickname, IReadOnlyList<SplitStatusSnapshot> statuses, bool runStarted)
    {
        var run = GetRun(roomCode, nickname);
        if (run is null) return;
        DateTimeOffset now = clock.GetUtcNow();
        if (runStarted)
        {
            var start = new RaceRunStartReport(roomCode, nickname, now) { PackageRevision = run.Revision, RunId = run.Id };
            run.Queue(new("start", "start", token => Reply.From(session.ReportStartAsync(start, token))));
        }
        foreach (var item in RaceSplitReportFactory.CreateProgressReports(roomCode, nickname, statuses, now))
        {
            var split = item with { PackageRevision = run.Revision, RunId = run.Id };
            run.Queue(new(RaceSplitReportFactory.CreateProgressKey(split), "split",
                token => Reply.From(session.ReportSplitAsync(split, token))));
        }
    }

    public void QueueDeath(string roomCode, string nickname, string deathMessage)
    {
        var run = GetRun(roomCode, nickname);
        if (run is null) return;
        var death = new RaceDeathReport(roomCode, nickname, clock.GetUtcNow(), deathMessage)
        {
            EventId = Guid.NewGuid(),
            PackageRevision = run.Revision,
            RunId = run.Id
        };
        run.Deaths.Writer.TryWrite(new(null, "death", token => Reply.From(session.ReportDeathAsync(death, token))));
    }

    private async Task PumpAsync(Run run, Func<CancellationToken, Task<bool>>? prepare)
    {
        CancellationToken token = run.Lifetime.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if (prepare is not null && !await prepare(token).ConfigureAwait(false)) return;
            run.Prepared.TrySetResult();
            var reset = new Submission(null, "reset", ct => Reply.From(session.ResetProgressAsync(run.Revision, run.Id, ct)));
            if (await SendAsync(reset, token).ConfigureAwait(false) != SendOutcome.Acknowledged) return;
            await Task.WhenAll(DrainAsync(run.Progress.Reader, token), DrainAsync(run.Deaths.Reader, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { logError(ex, "Race progress processing failed."); }
        finally
        {
            lock (sync)
            {
                if (ReferenceEquals(active, run)) active = null;
                run.Lifetime.Dispose();
            }
        }
    }

    private async Task DrainAsync(ChannelReader<Submission> queue, CancellationToken token)
    {
        await foreach (Submission item in queue.ReadAllAsync(token).ConfigureAwait(false))
        {
            // A future status snapshot includes already reported splits. Keep permanent rejections
            // in the same deduplication set as acknowledgements until this run ends.
            await SendAsync(item, token).ConfigureAwait(false);
        }
    }

    internal static bool Retryable(string code) =>
        code is RaceErrors.RaceNotStarted or RaceErrors.PlayersNotReady or RaceErrors.ServerCapacity;

    private async Task<SendOutcome> SendAsync(Submission item, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (!session.IsInRoom) return SendOutcome.Rejected;
            while (session.ConnectionStatus is RaceServerConnectionStatus.Reconnecting or RaceServerConnectionStatus.Connecting)
                await Task.Delay(TimeSpan.FromMilliseconds(250), clock, token).ConfigureAwait(false);
            if (!session.IsInRoom) return SendOutcome.Rejected;
            try
            {
                Reply reply = await item.Send(token).ConfigureAwait(false);
                if (reply.Succeeded) return SendOutcome.Acknowledged;
                if (!Retryable(reply.ErrorCode))
                {
                    logDebug($"Race {item.Operation} rejected: {reply.ErrorCode}; {reply.Message}");
                    return SendOutcome.Rejected;
                }
                if (item.Operation == "death" && attempt >= MaxDeathAttempts)
                {
                    logError(new InvalidOperationException(reply.Message), $"Race {item.Operation} was not accepted.");
                    return SendOutcome.Rejected;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                bool transient = ex is IOException or HttpRequestException or TimeoutException or
                    OperationCanceledException or InvalidOperationException;
                if (!transient || (item.Operation == "death" && attempt >= MaxDeathAttempts))
                {
                    logError(ex, $"Race {item.Operation} upload failed.");
                    return SendOutcome.Rejected;
                }
            }
            logDebug($"Retrying Race {item.Operation} upload after attempt {attempt}.");
            // No further snapshot is guaranteed after the last split. Preserve the
            // same report and run ID, in order, until acknowledgement or run end.
            await Task.Delay(TimeSpan.FromSeconds(1 << Math.Min(attempt - 1, 3)), clock, token).ConfigureAwait(false);
        }
    }

    public Task StopAsync()
    {
        lock (sync)
        {
            ClearLocked();
            return pump;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (sync)
        {
            disposed = true;
            ClearLocked();
            return new(pump);
        }
    }

    public void Dispose() => _ = DisposeAsync();
}
