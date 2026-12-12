using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Automation;

public sealed class LinuxHeadlessWorldGenerator : IAsyncDisposable
{
    private readonly string scratchRoot;
    private readonly ILinuxWorldSeedFilter? seedFilter;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private int disposed;

    public LinuxHeadlessWorldGenerator(string scratchDirectory, ILinuxWorldSeedFilter? seedFilter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchDirectory);
        scratchRoot = Path.GetFullPath(scratchDirectory);
        this.seedFilter = seedFilter;
    }

    public Task<LinuxWorldGenerationResult> GenerateAsync(
        string serverPath,
        AutoCreateWorldSettings settings,
        string outputDirectory,
        CancellationToken cancellationToken = default,
        IProgress<int>? progress = null,
        string? serverVersion = null)
        => GenerateRequestAsync(serverPath, settings, outputDirectory, cancellationToken, progress, serverVersion,
            acceptedSeed: null, worldName: null, appLanguage: null);

    internal Task<LinuxWorldGenerationResult> GenerateAcceptedAsync(
        string serverPath,
        LinuxAcceptedWorldSeed acceptedSeed,
        string outputDirectory,
        CancellationToken cancellationToken,
        string? worldName = null,
        IProgress<int>? progress = null,
        string? appLanguage = null)
        => GenerateRequestAsync(serverPath, acceptedSeed.Settings, outputDirectory, cancellationToken,
            progress, acceptedSeed.ServerVersion, acceptedSeed, worldName, appLanguage);

    private async Task<LinuxWorldGenerationResult> GenerateRequestAsync(
        string serverPath, AutoCreateWorldSettings settings, string outputDirectory,
        CancellationToken cancellationToken, IProgress<int>? progress, string? serverVersion,
        LinuxAcceptedWorldSeed? acceptedSeed, string? worldName, string? appLanguage)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(settings);
        if (!OperatingSystem.IsLinux()) return LinuxWorldGenerationResult.Failure("Native world generation requires Linux.");
        AutoCreateWorldSettings snapshot = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await gate.WaitAsync(cancellation.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            return await GenerateCoreAsync(serverPath, snapshot, outputDirectory, serverVersion, progress, acceptedSeed,
                worldName, appLanguage, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "LinuxAutomation", "world-generation.cancelled");
            throw;
        }
        catch (Exception exception)
        {
            AppLog.Failure("LinuxAutomation", "world-generation.failed", "Native Terraria server generation failed.", exception.Message, exception);
            return LinuxWorldGenerationResult.Failure(exception.Message);
        }
        finally { gate.Release(); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private async Task<LinuxWorldGenerationResult> GenerateCoreAsync(
        string serverPath, AutoCreateWorldSettings settings, string outputDirectory,
        string? serverVersion, IProgress<int>? progress, LinuxAcceptedWorldSeed? acceptedSeed,
        string? requestedWorldName, string? appLanguage, CancellationToken cancellationToken)
    {
        serverPath = Path.GetFullPath(serverPath);
        if (!File.Exists(serverPath) || Path.GetExtension(serverPath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return LinuxWorldGenerationResult.Failure("Select the official native Linux TerrariaServer launcher or x86_64 binary.");
        UnixFileMode mode = File.GetUnixFileMode(serverPath);
        if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            return LinuxWorldGenerationResult.Failure($"The Terraria server is not executable: {serverPath}");
        string? detectedVersion = LinuxTerrariaLocator.ReadServerVersion(serverPath);
        if (detectedVersion is null)
            return LinuxWorldGenerationResult.Failure("The selected native Terraria server version could not be verified.");
        if (serverVersion is not null && detectedVersion != serverVersion)
            return LinuxWorldGenerationResult.Failure($"The selected server version is {detectedVersion}, not {serverVersion}.");
        serverVersion = detectedVersion;
        if (!LinuxGameSupport.CanAttempt(TerrariaFeature.BackgroundWorldCreation, serverVersion))
            return LinuxWorldGenerationResult.Failure($"The official native Terraria server must be version {LinuxGameSupport.Family}.");

        EnsurePrivateDirectory(scratchRoot);
        outputDirectory = Path.GetFullPath(outputDirectory);
        EnsurePrivateDirectory(outputDirectory);
        using GenerationWorkspace workspace = await GenerationWorkspace.AcquireAsync(scratchRoot, cancellationToken).ConfigureAwait(false);
        await RecoverStaleServersAsync(cancellationToken).ConfigureAwait(false);
        settings = acceptedSeed is null
            ? TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => TerrariaSeedRandom.NextShared(2) + 1)
            : settings;
        TerrariaCopiedSeed copiedSeed = acceptedSeed?.CopiedSeed ?? TerrariaCopiedSeedBuilder.Create(settings);
        if (acceptedSeed is null && HasActiveFilters(settings) && seedFilter is not null)
        {
            LinuxSeedFilterResult filtered = await seedFilter.EvaluateAsync(settings, copiedSeed.Metadata, serverVersion!, cancellationToken).ConfigureAwait(false);
            if (!filtered.Available) return LinuxWorldGenerationResult.Failure(filtered.Diagnostic);
            if (!filtered.Accepted) return new(false, true, string.Empty, default, filtered.Diagnostic);
        }
        else if (acceptedSeed is null && HasActiveFilters(settings))
            return LinuxWorldGenerationResult.Failure("Native seed filtering is required by the current settings but no Linux filter is available.");

        string seedText = copiedSeed.Text;
        string session = workspace.DirectoryPath;
        Process? process = null;
        string? publishedPath = null;
        bool succeeded = false;
        var consoleLines = new Queue<string>();
        object consoleSync = new();
        int lastPercent = -1;
        string configPath = Path.Combine(session, "server-config.txt");
        string worldPath = Path.Combine(session, "world.wld");
        try
        {
            string config = TerrariaServerGeneration.BuildConfig(worldPath, settings, seedText, requestedWorldName,
                appLanguage, Random.Shared.Next(20000, 60000));
            await File.WriteAllTextAsync(configPath, config, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var startInfo = new ProcessStartInfo
            {
                FileName = serverPath,
                WorkingDirectory = Path.GetDirectoryName(serverPath)!,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("-config");
            startInfo.ArgumentList.Add(configPath);
            startInfo.ArgumentList.Add("-savedirectory");
            startInfo.ArgumentList.Add(Path.Combine(session, "saves"));
            startInfo.ArgumentList.Add("-ip");
            startInfo.ArgumentList.Add("127.0.0.1");
            startInfo.Environment["XDG_DATA_HOME"] = Path.Combine(session, "xdg");
            startInfo.Environment["MONO_IOMAP"] = "all";
            process = new Process { StartInfo = startInfo };
            void OnOutput(object sender, DataReceivedEventArgs args)
            {
                if (string.IsNullOrWhiteSpace(args.Data)) return;
                lock (consoleSync)
                {
                    consoleLines.Enqueue(args.Data.Length > 2048 ? args.Data[..2048] : args.Data);
                    while (consoleLines.Count > 24) consoleLines.Dequeue();
                    if (TerrariaServerGeneration.TryParseServerProgressPercent(args.Data, out int percent) && percent > lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }
            process.OutputDataReceived += OnOutput;
            process.ErrorDataReceived += OnOutput;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var marker = new ServerMarker(process.Id, process.StartTime.ToUniversalTime().Ticks, configPath);
            await File.WriteAllTextAsync(Path.Combine(session, "server.json"), JsonSerializer.Serialize(marker), cancellationToken).ConfigureAwait(false);
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "LinuxAutomation", "world-generation.started", new { processId = process.Id, serverPath, serverVersion });
            TerrariaWorldSeedMetadata metadata = await WaitForWorldAsync(process, worldPath, cancellationToken).ConfigureAwait(false);
            if (!await StopServerAsync(process).ConfigureAwait(false))
                throw new IOException("The generated world cannot be published because its server process did not stop.");
            // Validate again after shutdown; no server can still be modifying the result.
            if (!TerrariaWorldFileMetadataReader.TryRead(worldPath, out metadata, out string diagnostic))
                throw new InvalidDataException(diagnostic);
            if (metadata != copiedSeed.Metadata)
                return new(false, true, string.Empty, metadata,
                    $"Generated world metadata did not match the request: {metadata.FormatWorldOptions()}, seed={metadata.SeedText}.");
            Directory.CreateDirectory(outputDirectory);
            publishedPath = Path.Combine(outputDirectory, "TerrariaSplit_" + Guid.NewGuid().ToString("N") + ".wld");
            await using (FileStream input = File.OpenRead(worldPath))
            await using (var output = new FileStream(publishedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            succeeded = true;
            progress?.Report(100);
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "LinuxAutomation", "world-generation.completed", new { publishedPath, serverVersion, metadata });
            return new(true, false, publishedPath, metadata, "The official Linux server generated and saved the requested world.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            string output;
            lock (consoleSync) output = string.Join(Environment.NewLine, consoleLines);
            throw new IOException(exception.Message + (output.Length == 0 ? string.Empty : Environment.NewLine + output), exception);
        }
        finally
        {
            bool stopped = process is null || await StopServerAsync(process).ConfigureAwait(false);
            process?.Dispose();
            workspace.RetainFiles = !stopped;
            try
            {
                if (!succeeded && publishedPath is not null) File.Delete(publishedPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "LinuxAutomation", "world-generation.scratch-cleanup.failed", new { session }, exception);
            }
        }
    }

    internal static bool HasActiveFilters(AutoCreateWorldSettings settings) => WorldFilterRequest.IsEnabled(settings);

    internal async Task<PoolBatch<LinuxAcceptedWorldSeed>> ScreenPoolCandidatesAsync(
        AutoCreateWorldSettings settings, string serverVersion, int candidateCount, CancellationToken cancellationToken,
        int consecutiveCandidateFailures = 0)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = new LinuxWorldSeedCandidate[Math.Max(1, candidateCount)];
        var acceptedSeeds = new LinuxAcceptedWorldSeed[candidates.Length];
        for (int index = 0; index < candidates.Length; index++)
        {
            AutoCreateWorldSettings candidateSettings = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
            candidateSettings = TerrariaWorldSeedOptions.ResolveRandomEvil(candidateSettings, () => TerrariaSeedRandom.NextShared(2) + 1);
            TerrariaCopiedSeed copied = TerrariaCopiedSeedBuilder.Create(candidateSettings);
            candidates[index] = new(candidateSettings, copied.Metadata);
            acceptedSeeds[index] = new(candidateSettings, copied, serverVersion);
        }
        if (!HasActiveFilters(settings)) return new(true, acceptedSeeds, "Resource filters are disabled.");
        if (seedFilter is not ILinuxWorldSeedBatchFilter batchFilter)
            return new(false, [], "The configured Linux resource filter does not support parallel candidate batches.");
        IReadOnlyList<LinuxSeedFilterResult> results = await batchFilter.EvaluateBatchAsync(candidates, serverVersion, cancellationToken).ConfigureAwait(false);
        if (results.Count != candidates.Length) return new(false, [], "The Linux resource filter returned an invalid candidate batch length.");
        var accepted = new List<LinuxAcceptedWorldSeed>();
        for (int index = 0; index < results.Count; index++)
        {
            LinuxSeedFilterResult result = results[index];
            if (!result.Available) return new(false, [], result.Diagnostic);
            consecutiveCandidateFailures = WorldSeedFilterFailurePolicy.Advance(consecutiveCandidateFailures, result.CandidateFailure);
            if (WorldSeedFilterFailurePolicy.ShouldStop(consecutiveCandidateFailures))
                return new(false, [], WorldSeedFilterFailurePolicy.FormatLimitReached(consecutiveCandidateFailures, result.Diagnostic));
            if (result.Accepted) accepted.Add(acceptedSeeds[index]);
        }
        return new(true, accepted, $"Accepted {accepted.Count} of {candidates.Length} resource-filter candidates.", consecutiveCandidateFailures);
    }

    private static async Task<TerrariaWorldSeedMetadata> WaitForWorldAsync(Process process, string worldPath, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        (long Length, DateTime LastWrite)? previous = null;
        TimeSpan unchangedSince = TimeSpan.Zero;
        while (clock.Elapsed < TimeSpan.FromMinutes(5))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(worldPath))
            {
                var info = new FileInfo(worldPath);
                var current = (info.Length, info.LastWriteTimeUtc);
                if (current != previous) { previous = current; unchangedSince = clock.Elapsed; }
                else if (clock.Elapsed - unchangedSince >= TimeSpan.FromMilliseconds(750) &&
                    TerrariaWorldFileMetadataReader.TryRead(worldPath, out TerrariaWorldSeedMetadata metadata, out _)) return metadata;
            }
            if (process.HasExited)
            {
                if (TerrariaWorldFileMetadataReader.TryRead(worldPath, out TerrariaWorldSeedMetadata metadata, out _)) return metadata;
                throw new IOException($"TerrariaServer exited with code {process.ExitCode} before producing a complete world.");
            }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }
        throw new TimeoutException("TerrariaServer did not save a complete world within five minutes.");
    }

    private static async Task<bool> StopServerAsync(Process process)
    {
        try
        {
            if (process.HasExited) return true;
            try { await process.StandardInput.WriteLineAsync("exit-nosave").ConfigureAwait(false); await process.StandardInput.FlushAsync().ConfigureAwait(false); }
            catch (Exception exception) when (exception is IOException or InvalidOperationException) { }
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                using var killWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(killWait.Token).ConfigureAwait(false);
            }
            return process.HasExited;
        }
        catch (InvalidOperationException) { return true; }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "LinuxAutomation", "world-generation.server-stop.failed", exception: exception);
            return false;
        }
    }

    private async Task RecoverStaleServersAsync(CancellationToken cancellationToken)
    {
        foreach (string session in Directory.EnumerateDirectories(scratchRoot, "generation-*"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((File.GetAttributes(session) & FileAttributes.ReparsePoint) != 0) continue;
            string markerPath = Path.Combine(session, "server.json");
            if (!File.Exists(markerPath)) continue;
            try
            {
                ServerMarker? marker = JsonSerializer.Deserialize<ServerMarker>(await File.ReadAllTextAsync(markerPath, cancellationToken).ConfigureAwait(false));
                string expectedConfig = Path.Combine(session, "server-config.txt");
                if (marker is null || marker.ConfigPath != expectedConfig || marker.StartTimeUtcTicks <= 0) continue;
                using Process process = Process.GetProcessById(marker.ProcessId);
                if (process.StartTime.ToUniversalTime().Ticks != marker.StartTimeUtcTicks) continue;
                string[] arguments = (await File.ReadAllTextAsync($"/proc/{process.Id}/cmdline", cancellationToken).ConfigureAwait(false)).Split('\0');
                if (!arguments.Contains(expectedConfig, StringComparer.Ordinal)) continue;
                process.Kill(entireProcessTree: true);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "LinuxAutomation", "world-generation.stale-server-stopped", new { marker.ProcessId });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "LinuxAutomation", "world-generation.stale-server-check.failed", exception: exception);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException("A stale Terraria server did not stop within five seconds.");
            }
        }
    }

    private static void EnsurePrivateDirectory(string path)
    {
        path = Path.GetFullPath(path);
        if (path == Path.GetPathRoot(path) || path == Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
            throw new InvalidDataException("World generation requires a private application data directory.");
        foreach (string saveRoot in LinuxTerrariaLocator.Discover().SaveRoots)
        {
            if (path == saveRoot || path.StartsWith(saveRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("Background world generation cannot write to the user's Terraria save directory.");
        }
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The private world generation directory cannot contain a symbolic link.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await lifetime.CancelAsync().ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        gate.Release();
        lifetime.Dispose();
    }

    private sealed record ServerMarker(int ProcessId, long StartTimeUtcTicks, string ConfigPath);
}

internal sealed record LinuxAcceptedWorldSeed(
    AutoCreateWorldSettings Settings,
    TerrariaCopiedSeed CopiedSeed,
    string ServerVersion);
