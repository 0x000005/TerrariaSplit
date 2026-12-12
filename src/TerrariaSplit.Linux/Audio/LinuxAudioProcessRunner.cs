using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TerrariaSplit.Linux.Audio;

internal sealed record LinuxAudioProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal sealed class LinuxAudioProcessRunner : IDisposable
{
    private const int MaximumCapturedCharacters = 64 * 1024;
    private readonly object sync = new();
    private readonly Dictionary<Process, CancellationTokenSource> active = new();
    private readonly CancellationTokenSource lifetime = new();
    private bool disposed;

    public async Task<LinuxAudioProcessResult> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        string? input,
        CancellationToken cancellationToken)
    {
        CancellationTokenSource cancellation;
        var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardInput = input is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            }
        };
        foreach (string argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (input is not null)
        {
            process.StartInfo.StandardInputEncoding = new UTF8Encoding(false);
        }

        lock (sync)
        {
            if (disposed)
            {
                process.Dispose();
                throw new ObjectDisposedException(nameof(LinuxAudioProcessRunner));
            }

            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!process.Start())
                {
                    throw new InvalidOperationException($"Could not start audio backend: {executable}.");
                }

                active.Add(process, cancellation);
            }
            catch
            {
                cancellation.Dispose();
                process.Dispose();
                throw;
            }
        }

        using (cancellation)
        using (cancellation.Token.Register(() => Stop(process)))
        {
            Task<string> output = ReadOutputAsync(process.StandardOutput);
            Task<string> error = ReadOutputAsync(process.StandardError);
            try
            {
                if (input is not null)
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), cancellation.Token).ConfigureAwait(false);
                    process.StandardInput.Close();
                }

                await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
                cancellation.Token.ThrowIfCancellationRequested();
                return new LinuxAudioProcessResult(
                    process.ExitCode,
                    await output.ConfigureAwait(false),
                    await error.ConfigureAwait(false));
            }
            catch (Exception exception) when (cancellation.IsCancellationRequested &&
                exception is OperationCanceledException or IOException or ObjectDisposedException)
            {
                throw new OperationCanceledException(cancellation.Token);
            }
            finally
            {
                Stop(process);
                try
                {
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is TimeoutException or IOException or ObjectDisposedException)
                {
                    // Disposal closes pipes even when a faulty backend does not exit promptly.
                }

                lock (sync)
                {
                    active.Remove(process);
                    process.Dispose();
                }
            }
        }
    }

    public void StopAll()
    {
        lock (sync)
        {
            foreach (CancellationTokenSource cancellation in active.Values)
            {
                cancellation.Cancel();
            }
        }
    }

    public void Dispose()
    {
        Process[] stopping;
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            stopping = active.Keys.ToArray();
        }

        lifetime.Cancel();
        StopAll();
        var shutdown = Stopwatch.StartNew();
        foreach (Process process in stopping)
        {
            int remainingMilliseconds = Math.Max(0, 1000 - (int)shutdown.ElapsedMilliseconds);
            try
            {
                process.WaitForExit(remainingMilliseconds);
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // The completion task may already have disposed the exited process.
            }
        }

        lifetime.Dispose();
    }

    private void Stop(Process process)
    {
        lock (sync)
        {
            if (active.ContainsKey(process))
            {
                Kill(process);
            }
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // The process may have exited between checking HasExited and sending the signal.
        }
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader)
    {
        var content = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            int retained = Math.Min(count, MaximumCapturedCharacters - content.Length);
            if (retained > 0)
            {
                content.Append(buffer, 0, retained);
            }
        }

        return content.ToString();
    }
}
