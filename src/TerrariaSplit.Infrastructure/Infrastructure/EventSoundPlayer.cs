using Microsoft.Extensions.Logging;

namespace TerrariaSplit.Infrastructure;

/// <summary>Event sounds may overlap. A stop cancels only sounds queued before it.</summary>
public abstract class EventSoundPlayer(string? baseDirectory = null, Action<Exception>? reportFailure = null) : IDisposable
{
    private readonly string root = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
    private readonly object gate = new();
    private CancellationTokenSource? generation = new();

    public void Play(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path)) _ = PlayAndReportAsync(path);
    }

    public async Task PlayAsync(string? path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path)) return;
        CancellationTokenSource playback;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(generation is null, this);
            playback = CancellationTokenSource.CreateLinkedTokenSource(generation.Token, cancellationToken);
        }

        using (playback)
            await Task.Run(() =>
            {
                string file = Path.GetFullPath(path, root);
                if (File.Exists(file)) return PlayFileAsync(file, playback.Token);
                AppLog.Event(LogLevel.Warning, "Audio", "audio.sound.file-missing", new { path = file });
                return Task.CompletedTask;
            }, playback.Token).ConfigureAwait(false);
    }

    protected abstract Task PlayFileAsync(string file, CancellationToken cancellationToken);
    protected virtual void DisposeBackend() { }

    private async Task PlayAndReportAsync(string path)
    {
        try { await PlayAsync(path).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (Volatile.Read(ref generation) is null) { }
        catch (Exception error)
        {
            if (reportFailure is not null) reportFailure(error);
            else AppLog.Failure("Audio", "audio.sound.playback-failed", "Failed to play an event sound.",
                $"Path: {path}", error);
        }
    }

    public void StopAll() => CancelPlayback(disposing: false);
    public void Dispose() => CancelPlayback(disposing: true);

    private void CancelPlayback(bool disposing)
    {
        CancellationTokenSource previous;
        lock (gate)
        {
            if (generation is null) return;
            previous = generation;
            generation = disposing ? null : new CancellationTokenSource();
        }
        using (previous) previous.Cancel();
        if (disposing) DisposeBackend();
    }
}
