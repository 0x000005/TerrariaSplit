using System.Diagnostics;
using System.Globalization;
using System.Text;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Compatibility;
using TerrariaSplit.Linux.Observation;

namespace TerrariaSplit.Desktop.Race;

/// <summary>A private, explicitly started game, never the ordinary Terraria process.</summary>
internal static class LinuxRaceRuntime
{
    private const string ResponsePrefix = "TerrariaSplit.Race.Ready=";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Process? game;
    private static TaskCompletionSource<int>? pending;
    private static string? failure;
    private static string? channel;
    private static volatile bool closing;
    private static volatile bool ending;
    internal static event Action? ClientExited;
    internal static bool IsRunning => game is { HasExited: false };
    internal static string Executable => Path.Combine(LinuxRacePaths.GameRoot, LinuxTerrariaProcessInfo.RaceExecutable);

    internal static async Task EnsureStartedAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw new ObjectDisposedException(nameof(LinuxRaceRuntime));
            if (IsRunning && ending)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                try { await game!.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Return to the main menu to finish closing the previous Race session.");
                }
            }
            if (IsRunning) return;
            game?.Dispose();
            game = null;
            var launch = await Task.Run(PrepareLaunch, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (closing) throw new ObjectDisposedException(nameof(LinuxRaceRuntime));
            ending = false;
            failure = null;
            channel = "TerrariaSplit.Race." + Guid.NewGuid().ToString("N");
            var process = new Process { StartInfo = launch, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, line) =>
            {
                if (ReferenceEquals(game, process) && line.Data is { } data && data.StartsWith(ResponsePrefix, StringComparison.Ordinal) &&
                    int.TryParse(data.AsSpan(ResponsePrefix.Length), out int result))
                    Volatile.Read(ref pending)?.TrySetResult(result);
            };
            process.ErrorDataReceived += (_, line) =>
            {
                if (ReferenceEquals(game, process) && line.Data is { Length: > 0 } error)
                {
                    if (error.StartsWith("TerrariaSplit Race", StringComparison.Ordinal)) failure = error;
                    else if (failure is { Length: < 6000 } message) failure = message + Environment.NewLine + error;
                    AppLog.Debug("race.native.stderr", new { error });
                }
            };
            process.Exited += (_, _) =>
            {
                if (!ReferenceEquals(game, process)) return;
                Volatile.Read(ref pending)?.TrySetException(new InvalidOperationException(
                    failure ?? "The private Terraria client exited before Race was ready."));
                if (closing) LinuxRacePaths.Cleanup();
                else if (!ending) ClientExited?.Invoke();
            };
            if (!process.Start()) throw new InvalidOperationException("Could not launch the private Terraria client.");
            game = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            AppLog.Event(LogLevel.Information, "Race", "race.native.started", new { process.Id });
        }
        finally { Gate.Release(); }
    }

    internal static async Task<(int Pid, long Started, string Channel)> ConnectAsync(CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var process = game;
            if (ending || closing || process is null || process.HasExited || channel is null)
                throw new InvalidOperationException(failure ?? "Enable Race to start a private Terraria client.");
            if (!LinuxTerrariaProcessDiscovery.TryReadStartTime(Environment.ProcessId, out ulong started))
                throw new InvalidOperationException("Could not verify the timer session.");
            var request = string.Join('\n', "start-linux", Convert.ToBase64String(Encoding.UTF8.GetBytes(channel)),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture), started.ToString(CultureInfo.InvariantCulture),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(LinuxRacePaths.SaveRoot)));
            var response = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref pending, response);
            if (process.HasExited) throw new InvalidOperationException(failure ?? "The private Terraria client exited.");
            await process.StandardInput.WriteLineAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(request))).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
            int status = await response.Task.WaitAsync(TimeSpan.FromSeconds(125), token).ConfigureAwait(false);
            if (status != 0) throw new InvalidOperationException($"Native Terraria Race initialization failed (code {status}).");
            return (process.Id, process.StartTime.ToUniversalTime().Ticks, channel);
        }
        finally
        {
            Volatile.Write(ref pending, null);
            Gate.Release();
        }
    }

    private static ProcessStartInfo PrepareLaunch()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (LinuxTerrariaProcessDiscovery.Discover().Count > 0)
            throw new InvalidOperationException("Close the regular Terraria client before starting Race.");
        LinuxRacePaths.CleanupAbandoned();
        var installation = LinuxTerrariaLocator.Discover().Installations.FirstOrDefault(i =>
            Path.GetFileName(i.GamePath) == "Terraria.bin.x86_64" && File.Exists(Path.Combine(i.Directory, "Terraria.exe")))
            ?? throw new FileNotFoundException("Native Steam Terraria was not found.");
        var source = installation.Directory;
        var report = LinuxTerrariaCompatibilityInspector.Inspect(Path.Combine(source, "Terraria.exe"));
        if (!report.Race.StaticContractSatisfied || report.Requires32Bit ||
            !report.AssemblyReferences.Any(name => name.StartsWith("FNA, ", StringComparison.Ordinal)))
            throw new InvalidOperationException($"Terraria {report.Version} does not satisfy the native 1.4.6.x Race rules.");
        string directory = LinuxRacePaths.GameRoot;
        string host = Path.Combine(AppContext.BaseDirectory, "Runtime", "Race");
        foreach (string file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name is "Terraria.exe" or "monoconfig" or "monomachineconfig" or "steam_appid.txt" or "Terraria.png" ||
                name.EndsWith(".dll", StringComparison.Ordinal) || name.EndsWith(".dll.config", StringComparison.Ordinal))
                File.Copy(file, Path.Combine(directory, name), overwrite: true);
        }
        foreach (string name in new[] { "TerrariaSplit.RaceHost.exe", "TerrariaSplit.MemoryBridge.Payload.dll", "0Harmony.dll",
            "TerrariaSplit.Compatibility.dll", "TerrariaSplit.Race.Determinism.dll", "TerrariaSplit.Race.InGame.dll" })
            File.Copy(Path.Combine(host, name), Path.Combine(directory, name), overwrite: true);
        foreach (string name in new[] { "Content", "lib64" })
        {
            string target = Path.Combine(directory, name);
            if (!Directory.Exists(target)) Directory.CreateSymbolicLink(target, Path.Combine(source, name));
        }
        string executable = Executable;
        File.Copy(installation.GamePath!, executable, overwrite: true);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var start = NativeGameLauncher.CreateStartInfo(executable, directory);
        start.ArgumentList.Add("-savedirectory");
        start.ArgumentList.Add(LinuxRacePaths.SaveRoot);
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardInputEncoding = new UTF8Encoding(false);
        return start;
    }

    internal static void EndSession()
    {
        if (ending || !IsRunning) return;
        ending = true;
        try { game!.StandardInput.Close(); }
        catch (IOException) { /* The game is already shutting down. */ }
    }

    internal static void Close()
    {
        closing = true;
        EndSession();
        if (game is null || game.HasExited || game.WaitForExit(2500)) LinuxRacePaths.Cleanup();
    }
}
