using System.Diagnostics;
using System.Globalization;
using System.Text;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.WorldGeneration;
using Process = System.Diagnostics.Process;

namespace TerrariaSplit.Terraria.Automation;

// Generates a single world headlessly with TerrariaServer.exe (no game window, no
// foreground), then reads metadata from the world header. Background candidates are
// filtered before this step; no post-generation resource scan is performed.
// The dedicated server writes the world to a private scratch folder, so the user's Worlds
// folder is never touched.
internal sealed class HeadlessWorldGenerator : IDisposable
{
    private const string WorldFileStem = "tspool";
    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan StableFileDuration = TimeSpan.FromMilliseconds(500);
    private readonly WorldSeedFilterEvaluator seedFilterEvaluator;
    private readonly object currentProcessSync = new();
    private readonly string scratchRoot;
    private readonly string serverPidPath;
    private Process? currentProcess;
    private bool disposed;

    public HeadlessWorldGenerator(IRuntimeDataPaths? paths = null, bool parallelCandidates = false)
    {
        paths ??= AppContextRuntimeDataPaths.Default;
        scratchRoot = paths.WorldPoolScratchDirectory;
        serverPidPath = Path.Combine(scratchRoot, "server.pid");
        seedFilterEvaluator = new WorldSeedFilterEvaluator(parallelCandidates: parallelCandidates);
    }

    public async Task<HeadlessWorldGenResult> GenerateAsync(
        TerrariaServerTarget serverTarget,
        string? appLanguage,
        AutoCreateWorldSettings settings,
        CancellationToken cancellationToken,
        IProgress<int>? progress = null)
    {
        return await GenerateAsync(
            serverTarget,
            appLanguage,
            settings,
            seedOverride: null,
            worldNameOverride: null,
            cancellationToken,
            progress);
    }

    internal async Task<HeadlessWorldGenResult> GenerateAsync(
        TerrariaServerTarget serverTarget,
        string? appLanguage,
        AutoCreateWorldSettings settings,
        string? seedOverride,
        string? worldNameOverride,
        CancellationToken cancellationToken,
        IProgress<int>? progress = null,
        bool skipSeedFilter = false)
    {
        if (!serverTarget.GenerationCapability.CanAttempt)
            return HeadlessWorldGenResult.Unavailable(serverTarget.GenerationCapability.Diagnostic);
        if (!skipSeedFilter && WorldSeedFilterEvaluator.IsEnabledFor(settings) && !serverTarget.FilteringCapability.CanAttempt)
            return HeadlessWorldGenResult.Unavailable(serverTarget.FilteringCapability.Diagnostic);
        settings = TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => TerrariaSeedRandom.NextShared(2) + 1);
        GenerationWorkspace workspace = await GenerationWorkspace.AcquireAsync(scratchRoot, cancellationToken).ConfigureAwait(false);
        bool transferred = false;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            HeadlessWorldGenResult result = await GenerateCoreAsync(workspace.DirectoryPath, serverTarget,
                appLanguage, settings, seedOverride, worldNameOverride, cancellationToken, progress, skipSeedFilter).ConfigureAwait(false);
            if (!result.Keep) return result;
            transferred = true;
            return result with { Workspace = workspace };
        }
        finally { if (!transferred) workspace.Dispose(); }
    }

    private async Task<HeadlessWorldGenResult> GenerateCoreAsync(
        string scratchDirectory, TerrariaServerTarget serverTarget, string? appLanguage, AutoCreateWorldSettings settings,
        string? seedOverride, string? worldNameOverride, CancellationToken cancellationToken,
        IProgress<int>? progress, bool skipSeedFilter)
    {
        StopRecordedServer(serverTarget.ExePath);

        if (!TryBuildGenerationRequest(
                scratchDirectory,
                serverTarget,
                appLanguage,
                settings,
                seedOverride,
                worldNameOverride,
                out HeadlessWorldGenerationRequest request,
                out string requestDetail))
        {
            AppLog.ForSource().LogInformation($"World pool headless generation skipped: {requestDetail}");
            return HeadlessWorldGenResult.Unavailable(requestDetail);
        }

        if (!skipSeedFilter && WorldSeedFilterEvaluator.IsEnabledFor(settings))
        {
            WorldSeedFilterPrediction prediction =
                await seedFilterEvaluator.EvaluateAsync(
                    settings,
                    request.ExpectedMetadata.SeedText,
                    serverTarget.FilteringBuild.Version,
                    cancellationToken);
            if (!prediction.CanUsePrediction)
            {
                AppLog.ForSource().LogDebug(
                    $"World pool seed filter failed closed for seed " +
                    $"{request.ExpectedMetadata.SeedText}: {prediction.Detail}");
                return HeadlessWorldGenResult.Unavailable(prediction.Detail);
            }
            if (prediction.CanUsePrediction && !prediction.AcceptSeed)
            {
                AppLog.ForSource().LogDebug(
                    $"World pool seed filter rejected seed " +
                    $"{request.ExpectedMetadata.SeedText}: {prediction.Detail}");
                return HeadlessWorldGenResult.Rejected(prediction.Detail);
            }

            AppLog.ForSource().LogInformation($"World pool seed filter accepted seed {request.ExpectedMetadata.SeedText}: {prediction.Detail}");
        }

        List<string> serverArguments = new(request.ServerArguments);
        if (!string.IsNullOrEmpty(request.ServerConfig))
        {
            string configPath = Path.Combine(scratchDirectory, "server-config.txt");
            File.WriteAllText(configPath, request.ServerConfig, new UTF8Encoding(false));
            serverArguments.Add("-config");
            serverArguments.Add(configPath);
        }

        string? worldPath;
        IProgress<int>? serverProgress = CreateMonotonicProgress(progress);
        using (StartTrackedServer(serverTarget.ExePath, serverArguments, request.StandardInputLines, serverProgress))
        {
            worldPath = await WaitForStableWorldFileAsync(scratchDirectory, cancellationToken).ConfigureAwait(false);
        }

        if (worldPath is null)
        {
            return HeadlessWorldGenResult.Miss;
        }

        bool keep = false;
        TerrariaWorldSeedMetadata metadata = default;
        string metadataDetail = "<unread>";
        if (TerrariaWorldFileMetadataReader.TryRead(worldPath, out metadata, out string detail))
        {
            metadataDetail = metadata.FormatWorldOptions();
            keep = MetadataMatchesRequest(request, metadata, settings);
        }
        else
        {
            AppLog.ForSource().LogError($"World pool could not read generated world metadata: {detail}");
        }

        AppLog.ForSource().LogInformation(
            $"World pool headless generation world='{Path.GetFileName(worldPath)}': " +
            $"metadata={metadataDetail}, expected={request.ExpectedDetail}, " +
            $"mode={request.ModeDetail}, keep={keep}.");
        if (!keep)
        {
            return HeadlessWorldGenResult.Miss;
        }

        return new HeadlessWorldGenResult(true, worldPath, metadata, Generated: true);
    }

    private static bool TryBuildGenerationRequest(
        string scratchDirectory,
        TerrariaServerTarget serverTarget,
        string? appLanguage,
        AutoCreateWorldSettings settings,
        string? seedOverride,
        string? worldNameOverride,
        out HeadlessWorldGenerationRequest request,
        out string detail)
    {
        switch (serverTarget.GenerationCapability.Implementation)
        {
            case TerrariaImplementation.LegacyServer:
                return TryBuildLegacy1449GenerationRequest(scratchDirectory, appLanguage, settings, seedOverride, worldNameOverride, out request, out detail);
            case TerrariaImplementation.ModernServer:
                return TryBuildModernGenerationRequest(scratchDirectory, appLanguage, settings, seedOverride, worldNameOverride, out request, out detail);
            default:
                request = default;
                detail = serverTarget.GenerationCapability.Diagnostic;
                return false;
        }
    }

    private static bool TryBuildModernGenerationRequest(
        string scratchDirectory,
        string? appLanguage,
        AutoCreateWorldSettings settings,
        string? seedOverride,
        string? worldNameOverride,
        out HeadlessWorldGenerationRequest request,
        out string detail)
    {
        TerrariaCopiedSeed copiedSeed = TerrariaCopiedSeedBuilder.Create(settings, seedOverride);

        request = new HeadlessWorldGenerationRequest(
            TerrariaServerGeneration.BuildConfig(Path.Combine(scratchDirectory, WorldFileStem + ".wld"),
                settings, copiedSeed.Text, worldNameOverride, appLanguage, Random.Shared.Next(7801, 7999), copiedSeed.Metadata),
            Array.Empty<string>(),
            copiedSeed.Metadata,
            Array.Empty<string>(),
            copiedSeed.Metadata.FormatWorldOptions(),
            HeadlessWorldGenerationMetadataPolicy.Exact,
            $"copiedSeed={copiedSeed.Text}");
        detail = string.Empty;
        return true;
    }

    private static bool TryBuildLegacy1449GenerationRequest(
        string scratchDirectory,
        string? appLanguage,
        AutoCreateWorldSettings settings,
        string? seedOverride,
        string? worldNameOverride,
        out HeadlessWorldGenerationRequest request,
        out string detail)
    {
        request = default;
        if (!TerrariaLegacy1449SeedText.TryBuild(settings, out string seedText, out detail))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(seedOverride))
        {
            seedText = string.IsNullOrWhiteSpace(seedText)
                ? seedOverride.Trim()
                : seedText + "|" + seedOverride.Trim();
            detail = $"1.4.4.9 world seed field text: {seedText}";
        }

        if (string.IsNullOrWhiteSpace(seedText))
        {
            seedText = TerrariaSeedRandom.NextShared().ToString(CultureInfo.InvariantCulture);
            detail = $"1.4.4.9 world seed field text: {seedText}";
        }

        int sizeCode = TerrariaWorldSeedOptions.SizeCode(settings.WorldSize);
        int difficultyCode = TerrariaWorldSeedOptions.CopiedDifficultyCode(settings.WorldDifficulty);
        int specialSeedMask = TerrariaWorldSeedOptions.SpecialSeedMask(settings.SpecialSeeds);

        request = new HeadlessWorldGenerationRequest(
            TerrariaServerGeneration.BuildConfig(Path.Combine(scratchDirectory, WorldFileStem + ".wld"),
                settings, seedText, worldNameOverride, appLanguage, Random.Shared.Next(7801, 7999)),
            Array.Empty<string>(),
            new TerrariaWorldSeedMetadata(
                seedText,
                sizeCode,
                difficultyCode,
                HasCrimson: false,
                specialSeedMask),
            Array.Empty<string>(),
            $"{TerrariaWorldSeedMetadata.FormatExpectedWorldOptions(settings)}, seedText={seedText}",
            HeadlessWorldGenerationMetadataPolicy.MatchWorldOptionsAndSeedText,
            detail);
        return true;
    }

    private static bool MetadataMatchesRequest(
        HeadlessWorldGenerationRequest request,
        TerrariaWorldSeedMetadata metadata,
        AutoCreateWorldSettings settings)
    {
        return request.MetadataPolicy switch
        {
            HeadlessWorldGenerationMetadataPolicy.MatchWorldOptionsAndSeedText =>
                string.Equals(metadata.SeedText, request.ExpectedMetadata.SeedText, StringComparison.Ordinal) &&
                metadata.MatchesWorldOptions(settings, legacy: true),
            _ => metadata.Equals(request.ExpectedMetadata)
        };
    }

    private Process StartServer(
        string serverExePath,
        IReadOnlyList<string> serverArguments,
        IReadOnlyList<string> standardInputLines,
        IProgress<int>? progress)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = serverExePath,
            WorkingDirectory = Path.GetDirectoryName(serverExePath) ?? scratchRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };
        foreach (string argument in serverArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => ReportServerProgress(e.Data, progress);
        process.ErrorDataReceived += (_, e) => ReportServerProgress(e.Data, progress);
        process.Start();

        // Drain the console pipes so a chatty server cannot block on a full buffer.
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        WriteStandardInput(process, standardInputLines);
        return process;
    }

    private static void WriteStandardInput(Process process, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        try
        {
            foreach (string line in lines)
            {
                process.StandardInput.WriteLine(line);
            }

            process.StandardInput.Flush();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ObjectDisposedException)
        {
            AppLog.ForSource().LogError(ex, "World pool failed to write scripted TerrariaServer input.");
        }
    }

    private ProcessLifecycleGuard StartTrackedServer(
        string serverExePath,
        IReadOnlyList<string> serverArguments,
        IReadOnlyList<string> standardInputLines,
        IProgress<int>? progress)
    {
        Process process = StartServer(serverExePath, serverArguments, standardInputLines, progress);
        return new ProcessLifecycleGuard(
            process,
            trackedProcess => TrackCurrentProcess(trackedProcess, serverExePath),
            ClearCurrentProcess,
            "World pool failed to stop headless Terraria server.");
    }

    private static void ReportServerProgress(string? line, IProgress<int>? progress)
    {
        if (progress is null || string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        if (TerrariaServerGeneration.TryParseServerProgressPercent(line, out int percent))
        {
            progress.Report(percent);
        }
    }

    private static IProgress<int>? CreateMonotonicProgress(IProgress<int>? progress)
    {
        if (progress is null)
        {
            return null;
        }

        object sync = new();
        int lastPercent = -1;
        return new Progress<int>(percent =>
        {
            int clamped = Math.Clamp(percent, 0, 100);
            lock (sync)
            {
                if (clamped < lastPercent)
                {
                    return;
                }

                lastPercent = clamped;
            }

            progress.Report(clamped);
        });
    }

    private void TrackCurrentProcess(Process process, string serverExePath)
    {
        lock (currentProcessSync)
        {
            currentProcess = process;
        }

        JsonFileStore.Write(
            serverPidPath,
            new ServerProcessMarker
            {
                ProcessId = process.Id,
                StartTimeUtcTicks = ProcessLifecycleGuard.TryGetProcessStartTimeUtcTicks(process, out long ticks) ? ticks : 0,
                ServerExePath = Path.GetFullPath(serverExePath)
            },
            "world pool server marker");
    }

    private void ClearCurrentProcess(int? processId)
    {
        lock (currentProcessSync)
        {
            if (currentProcess is not null && ProcessLifecycleGuard.ProcessIdMatches(currentProcess, processId))
            {
                currentProcess = null;
            }
        }

        DeleteServerMarker();
    }

    private void StopRecordedServer(string serverExePath)
    {
        ServerProcessMarker? marker = JsonFileStore.Read<ServerProcessMarker>(serverPidPath, "world pool server marker");
        if (marker is null || marker.ProcessId <= 0)
        {
            return;
        }

        try
        {
            Process process = Process.GetProcessById(marker.ProcessId);
            if (IsMarkedServerProcess(process, marker, serverExePath))
            {
                AppLog.ForSource().LogInformation($"Stopping stale world pool TerrariaServer.exe process {marker.ProcessId}.");
                ProcessLifecycleGuard.TryKill(process, "World pool failed to stop headless Terraria server.");
            }
            else
            {
                process.Dispose();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            DeleteServerMarker();
        }
    }

    private static bool IsMarkedServerProcess(Process process, ServerProcessMarker marker, string serverExePath)
    {
        return marker.StartTimeUtcTicks > 0 &&
            ProcessLifecycleGuard.TryGetProcessStartTimeUtcTicks(process, out long currentTicks) &&
            currentTicks == marker.StartTimeUtcTicks && SamePath(marker.ServerExePath, serverExePath) &&
            ProcessLifecycleGuard.TryGetProcessPath(process, out string? processPath) && SamePath(processPath, serverExePath);
    }

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<string?> WaitForStableWorldFileAsync(string scratchDirectory, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + GenerationTimeout;
        string? stablePath = null;
        long stableLength = -1;
        DateTime stableWriteTime = DateTime.MinValue;
        DateTime stableSince = DateTime.MinValue;

        while (DateTime.UtcNow <= deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryFindNewestWorldFile(scratchDirectory, out string? candidatePath, out long length, out DateTime writeTime) &&
                candidatePath is not null)
            {
                if (string.Equals(stablePath, candidatePath, StringComparison.OrdinalIgnoreCase) &&
                    stableLength == length &&
                    stableWriteTime == writeTime &&
                    FileAccessProbe.CanOpenForRead(candidatePath))
                {
                    if (stableSince == DateTime.MinValue)
                    {
                        stableSince = DateTime.UtcNow;
                    }
                    else if (DateTime.UtcNow - stableSince >= StableFileDuration &&
                        TerrariaWorldFileMetadataReader.TryRead(candidatePath, out _, out _))
                    {
                        return candidatePath;
                    }
                }
                else
                {
                    stablePath = candidatePath;
                    stableLength = length;
                    stableWriteTime = writeTime;
                    stableSince = DateTime.MinValue;
                }
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static bool TryFindNewestWorldFile(string scratchDirectory, out string? path, out long length, out DateTime writeTimeUtc)
    {
        path = null;
        length = -1;
        writeTimeUtc = DateTime.MinValue;
        if (!Directory.Exists(scratchDirectory))
        {
            return false;
        }

        foreach (string worldFile in Directory.EnumerateFiles(scratchDirectory, "*.wld", SearchOption.AllDirectories))
        {
            FileInfo info;
            try
            {
                info = new FileInfo(worldFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (info.LastWriteTimeUtc < writeTimeUtc)
            {
                continue;
            }

            path = info.FullName;
            length = info.Length;
            writeTimeUtc = info.LastWriteTimeUtc;
        }

        return path is not null;
    }

    private void DeleteServerMarker()
    {
        try { File.Delete(serverPidPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.ForSource().LogWarning(ex, "Could not remove the world generation process marker.");
        }
    }

    public void Dispose()
    {
        Process? processToKill = null;
        lock (currentProcessSync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            processToKill = currentProcess;
            currentProcess = null;
        }

        ProcessLifecycleGuard.TryKill(processToKill, "World pool failed to stop headless Terraria server.");
        seedFilterEvaluator.Dispose();
    }

    private sealed class ServerProcessMarker
    {
        public int ProcessId { get; set; }

        public long StartTimeUtcTicks { get; set; }

        public string? ServerExePath { get; set; }
    }

}

internal enum HeadlessWorldGenerationMetadataPolicy
{
    Exact,
    MatchWorldOptionsAndSeedText
}

internal readonly record struct HeadlessWorldGenerationRequest(
    string ServerConfig,
    IReadOnlyList<string> ServerArguments,
    TerrariaWorldSeedMetadata ExpectedMetadata,
    IReadOnlyList<string> StandardInputLines,
    string ExpectedDetail,
    HeadlessWorldGenerationMetadataPolicy MetadataPolicy,
    string ModeDetail);

internal readonly record struct HeadlessWorldGenResult(
    bool Keep,
    string WorldPath,
    TerrariaWorldSeedMetadata Metadata,
    bool Generated,
    bool Retryable = false,
    string FailureDetail = "") : IDisposable
{
    internal GenerationWorkspace? Workspace { get; init; }
    public void Dispose() => Workspace?.Dispose();
    public static HeadlessWorldGenResult Miss =>
        new(
            false,
            string.Empty,
            default,
            Generated: true,
            Retryable: true,
            FailureDetail: "TerrariaServer.exe did not produce a matching world file.");

    public static HeadlessWorldGenResult Rejected(string detail) =>
        new(false, string.Empty, default, Generated: true, Retryable: true, detail);

    public static HeadlessWorldGenResult Unavailable(string detail) =>
        new(false, string.Empty, default, Generated: false, Retryable: false, detail);
}
