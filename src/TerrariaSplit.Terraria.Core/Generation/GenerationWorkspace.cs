using System.Diagnostics;

namespace TerrariaSplit.Terraria.Automation;

/// <summary>Exclusive server use and one job's private output, safe across asynchronous continuations.</summary>
internal sealed class GenerationWorkspace : IDisposable
{
    private FileStream? lease;
    public string DirectoryPath { get; }
    public bool RetainFiles { get; set; }

    private GenerationWorkspace(string root, FileStream lease)
    {
        this.lease = lease;
        DirectoryPath = Path.Combine(root, "generation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DirectoryPath);
    }

    public static async Task<GenerationWorkspace> AcquireAsync(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        root = Path.GetFullPath(root);
        GameSaveFiles.EnsureNoLink(root);
        Directory.CreateDirectory(root);
        string lockPath = Path.Combine(root, ".generation.lock");
        GameSaveFiles.EnsureNoLink(lockPath);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            FileStream lease;
            try
            {
                lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 11 &&
                Stopwatch.GetElapsedTime(started) < TimeSpan.FromMinutes(5))
            {
                await Task.Delay(150, token).ConfigureAwait(false);
                continue;
            }
            try { return new GenerationWorkspace(root, lease); }
            catch { lease.Dispose(); throw; }
        }
    }

    public void Dispose()
    {
        FileStream? handle = Interlocked.Exchange(ref lease, null);
        if (handle is null) return;
        try
        {
            if (!RetainFiles && Directory.Exists(DirectoryPath))
            {
                GameSaveFiles.EnsureNoLink(DirectoryPath);
                Directory.Delete(DirectoryPath, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Event(LogLevel.Warning, "Automation", "world-generation.scratch-cleanup.failed",
                new { DirectoryPath }, exception);
        }
        finally { handle.Dispose(); }
    }
}
