using System.Drawing;
using System.Globalization;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Localization;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.UI;

internal abstract partial class RaceCoordinator : IRacePanelShell, IDisposable, IAsyncDisposable
{
    private Task? shutdown;
    private readonly RaceRoomSession roomSession;
    protected static readonly TimeSpan CloseWindowTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HostWorldPreparationTimeout = TimeSpan.FromSeconds(45);
    private readonly RaceClientSession session;
    private readonly RaceRouteOverrideController routeOverride;
    private readonly RaceWorldGenerator generator;
    private readonly RaceHostOperation hostOperation = new();
    private readonly ITerrariaRaceWorldLockService worldLock;
    private readonly RaceSpeechCoordinator speechCoordinator;
    private readonly RacePresentation presentation;
    private readonly RaceWorldLockSession worldSession;
    private readonly SemaphoreSlim restartLifecycleGate = new(1, 1);
    private readonly RacePreparation preparation;
    private readonly RacePreparation retry;
    private readonly RacePreparation countdown;
    protected readonly ILogger logger;
    private readonly RaceWorldFileWorkspace worldFiles;
    private StringComparison WorldPathComparison => worldFiles.PathComparison;
    protected readonly Func<AppSettings> getSettings;
    private readonly Func<AppSettings> getBaseSettings;
    private readonly Func<ApplicationViewState> getViewState;
    private readonly Func<string?> getTerrariaVersion;
    private readonly Action<SettingsRouteOverridePackage> applyRouteOverride;
    private readonly Action clearRouteOverride;
    private readonly RaceSettingsCoordinator settingsCoordinator;
    private readonly Action raceTimerColorChanged;
    private readonly Action resetRaceTimer;
    private readonly Action<SystemEvent> publishSystemEvent;
    private readonly Func<TimeSpan, Task<bool>, CancellationToken, Task<bool>> applyRacePenalty;
    private readonly RaceProgressSession progress;
    private readonly object progressViewUpdateLock = new();
    private CancellationTokenSource? restartCancellation;
    private string? localWorldPath;
    private string? activeWorldRoomCode;
    private string? activeWorldFileName;
    private string? activeWorldRevisionKey;
    private RacePanelDraftState draftState;
    private RacePanelPersistentPreferences lastPersistedPreferences;
    private RaceProgressChanged? pendingProgressViewUpdate;
    private int progressViewUpdatePending;
    protected bool MouseClickThrough { get; private set; }
    private bool closingWindows;
    private int raceEnabled;
    private int localPreparationStage;
    private int restartActive;
    private long handledStartPackageRevision;
    private long handledStartSequence;
    private volatile bool disposed;

    protected RaceCoordinator(
        ISettingsSnapshotFactory settingsSnapshots,
        ILogger logger,
        Func<AppSettings> getSettings,
        Func<AppSettings> getBaseSettings,
        Func<ApplicationViewState> getViewState,
        Func<string?> getTerrariaVersion,
        Action<SettingsRouteOverridePackage> applyRouteOverride,
        Action clearRouteOverride,
        Func<RaceSettings, bool> updateRaceSettings,
        Action<SystemEvent> publishSystemEvent,
        Func<TimeSpan, Task<bool>, CancellationToken, Task<bool>> applyRacePenalty,
        RaceClientSession raceSession,
        IRaceSpeechEngine speechEngine,
        Action raceTimerColorChanged,
        Action resetRaceTimer,
        ITerrariaRaceWorldLockService worldLock,
        ITerrariaRaceWorldGenerationService worldGeneration,
        RaceWorldFileWorkspace worldFiles,
        string iconCacheDirectory)
    {
        routeOverride = new RaceRouteOverrideController(settingsSnapshots, iconCacheDirectory);
        this.logger = logger;
        preparation = new(logger, "world preparation");
        retry = new(logger, "world lock retry");
        countdown = new(logger, "start countdown");
        generator = new(worldGeneration, worldFiles, logger);
        this.worldFiles = worldFiles;
        this.getSettings = getSettings;
        this.getBaseSettings = getBaseSettings;
        this.getViewState = getViewState;
        this.getTerrariaVersion = getTerrariaVersion;
        this.applyRouteOverride = applyRouteOverride;
        this.clearRouteOverride = clearRouteOverride;
        settingsCoordinator = new RaceSettingsCoordinator(
            () => getBaseSettings().Race ?? new RaceSettings(),
            updateRaceSettings,
            logger);
        this.publishSystemEvent = publishSystemEvent;
        this.applyRacePenalty = applyRacePenalty;
        session = raceSession;
        bossPenalties = new BossPenaltySettlements(() => session.ServerUtcNow);
        roomSession = new RaceRoomSession(session, logger, StopRoomWorkAsync, UnlockRaceWorldBestEffortAsync,
            () => InvokeOwnerThreadAsync(() =>
            {
                if (!disposed && !IsOwnerUnavailable) ClearLocalRoomStateAfterLeave();
            }));
        this.raceTimerColorChanged = raceTimerColorChanged;
        this.resetRaceTimer = resetRaceTimer;
        this.worldLock = worldLock;
        worldSession = new RaceWorldLockSession(worldLock, logger);
        progress = new RaceProgressSession(session, worldSession, logger,
            (path, state, token) => LockRaceWorldAsync(path, state.Determinism, token, preparationState: state),
            UnlockRaceWorldBestEffortAsync, MarkPackageUnavailable);
        speechCoordinator = new RaceSpeechCoordinator(
            speechEngine,
            ex => logger.LogError(ex, "Race voice announcement failed."));
        speechCoordinator.ApplySettings(getSettings().Race?.Voice ?? new RaceVoiceSettings());
        presentation = new(session, speechCoordinator, worldLock, logger,
            () => IsRaceEnabled && !disposed && !roomSession.Exiting,
            () => LanguageNames.IsChinese(getSettings().General.Language));
        this.worldLock.HealthFailed += HandleWorldLockHealthFailed;
        draftState = RacePanelDraftState.FromSettings(getSettings());
        lastPersistedPreferences = RacePanelPersistentPreferences.FromDraft(draftState);
        session.PackageChanged += HandlePackageChanged;
        session.ProgressChanged += HandleProgressChanged;
        session.GroupCompleted += presentation.GroupCompleted;
        session.PlayerDied += presentation.PlayerDied;
        session.PlayerProgressReset += presentation.PlayerReset;
        session.RosterChanged += HandleRosterChanged;
        session.ConnectionStatusChanged += HandleConnectionStatusChanged;
        session.RoomResumeFailed += HandleRoomResumeFailed;
    }

    public RaceRoomState? State => session.State;

    public bool IsRaceEnabled => Volatile.Read(ref raceEnabled) != 0;

    public RaceServerConnectionStatus ServerConnectionStatus => session.ConnectionStatus;

    public string? LocalNickname => session.Nickname;

    public bool IsHostInCurrentRoom => session.State is RaceRoomState state && IsCurrentUserHost(state);

    public bool IsCheatsActive =>
        session.State is RaceRoomState { Status: not RaceRoomStatus.Closed, WorldSettings: RaceWorldSettings worldSettings } &&
        worldSettings.EffectiveCheats.Enabled;

    public CheatFilterIndicatorLevel CheatFilterIndicatorLevel =>
        session.State is RaceRoomState
        {
            Status: not RaceRoomStatus.Closed,
            WorldSettings: RaceWorldSettings worldSettings
        }
            ? CheatFilterIndicator.Resolve(RaceWorldSettingsFactory.EffectiveFilters(
                worldSettings.EffectiveCheats, worldSettings.HasCrimson))
            : CheatFilterIndicatorLevel.None;

    public string? LocalWorldPath => localWorldPath;

    private RaceLocalPreparationStage LocalPreparationStage =>
        (RaceLocalPreparationStage)Volatile.Read(ref localPreparationStage);

    public RacePanelDraftState DraftState => CreateCurrentDraftState();

    public bool IsInRoom => session.IsInRoom;

    public RaceLeaderboardSettings LeaderboardSettings =>
        AppSettingsCloner.CloneLeaderboardSettings(getSettings().Race?.Leaderboard ?? new RaceLeaderboardSettings());

    public RaceBossPenaltySettings BossPenaltySettings =>
        AppSettingsCloner.CloneRaceBossPenaltySettings(
            getSettings().Race?.BossPenalty ?? new RaceBossPenaltySettings());

    public RaceWorldSetupSettings WorldSetupSettings =>
        NormalizeWorldSetup(EnsureInGameWorldSetup());

    public RaceWorldSettings BuildWorldSettings(RaceWorldSetupSettings settings)
    {
        return BuildInGameWorldSettings(NormalizeWorldSetup(settings));
    }

    public RaceVoiceSettings VoiceSettings => SettingsSectionNormalizer.NormalizedVoice(getSettings().Race?.Voice);

    public IReadOnlyList<RaceVoiceOption> InstalledVoices => speechCoordinator.InstalledVoices;

    public string Localize(string key)
    {
        return Localizer.Get(key, getSettings());
    }

    public bool SaveDraftState(RacePanelDraftState nextDraftState, RacePanelEdits? edits = null)
    {
        var draft = nextDraftState.Normalize();
        var preferences = RacePanelPersistentPreferences.FromDraft(draft);
        var world = edits?.World is { } setup ? NormalizeWorldSetup(setup) : null;
        bool identityChanged = preferences != lastPersistedPreferences;
        if (identityChanged || edits?.HasChanges == true)
        {
            if (!settingsCoordinator.Update("Race preferences update", next =>
            {
                if (identityChanged) ApplyPreferencesToSettings(next, preferences);
                if (world is not null) next.WorldSetup = AppSettingsCloner.CloneRaceWorldSetup(world);
                if (edits?.Penalty is { } penalty) next.BossPenalty = AppSettingsCloner.CloneRaceBossPenaltySettings(penalty);
                if (edits?.Leaderboard is { } leaderboard) next.Leaderboard = AppSettingsCloner.CloneLeaderboardSettings(leaderboard);
                if (edits?.Voice is { } voice) next.Voice = SettingsSectionNormalizer.NormalizedVoice(voice);
            })) return false;
            lastPersistedPreferences = preferences;
        }

        draftState = draft;
        if (world is not null)
        {
            inGameWorldSetup = world;
            MarkInGameMenuDirty();
        }
        if (edits?.Leaderboard is not null)
        {
            ApplyLeaderboardSettings();
            raceTimerColorChanged();
        }
        if (edits?.Voice is not null) speechCoordinator.ApplySettings(VoiceSettings);
        return true;
    }

    public void SaveRaceEnabled(bool enabled)
    {
        if (!enabled && IsInRoom)
        {
            return;
        }

        try
        {
            bool changed = Interlocked.Exchange(ref raceEnabled, enabled ? 1 : 0) != (enabled ? 1 : 0);
            if (!enabled)
            {
                CancelWorldGeneration();
                StopInGameMenu();
            }

            if (changed)
            {
                publishSystemEvent(new RaceModeSystemEvent(enabled));
            }

            UpdateRacePanel(session.State);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Race enabled setting save failed.");
        }
    }

    public void SaveLeaderboardSettings(RaceLeaderboardSettings leaderboardSettings)
    {
        if (settingsCoordinator.Update(
                "Race leaderboard settings update",
                next => next.Leaderboard = AppSettingsCloner.CloneLeaderboardSettings(leaderboardSettings)))
        {
            ApplyLeaderboardSettings();
            raceTimerColorChanged();
        }
    }

    protected void SaveLeaderboardPosition(Point location)
    {
        RaceLeaderboardSettings current =
            settingsCoordinator.CreateSnapshot().Leaderboard ?? new RaceLeaderboardSettings();
        if (current.WindowPositionX == location.X && current.WindowPositionY == location.Y)
        {
            return;
        }

        settingsCoordinator.Update(
            "Race leaderboard position update",
            next =>
            {
                next.Leaderboard ??= new RaceLeaderboardSettings();
                next.Leaderboard.WindowPositionX = location.X;
                next.Leaderboard.WindowPositionY = location.Y;
            });
    }

    public void SaveVoiceSettings(RaceVoiceSettings voiceSettings)
    {
        RaceVoiceSettings nextVoice = SettingsSectionNormalizer.NormalizedVoice(voiceSettings);
        if (settingsCoordinator.Update(
                "Race voice settings update",
                next => next.Voice = SettingsSectionNormalizer.NormalizedVoice(nextVoice)))
        {
            speechCoordinator.ApplySettings(nextVoice);
        }
    }

    public void SaveBossPenaltySettings(RaceBossPenaltySettings bossPenaltySettings)
    {
        RaceBossPenaltySettings nextPenalty =
            AppSettingsCloner.CloneRaceBossPenaltySettings(bossPenaltySettings);
        settingsCoordinator.Update(
            "Race boss penalty settings update",
            next => next.BossPenalty =
                AppSettingsCloner.CloneRaceBossPenaltySettings(nextPenalty));
    }

    public void PreviewVoice(RaceVoiceSettings voiceSettings)
    {
        RaceVoiceSettings preview = SettingsSectionNormalizer.NormalizedVoice(voiceSettings);
        speechCoordinator.Preview(preview, LanguageNames.IsChinese(getSettings().General.Language));
    }

    public void RefreshWindowSettings()
    {
        RefreshDisplay(DisplayRefreshLevel.DisplaySettings);
    }

    public Task CreateRoomAsync(string serverUrl, string nickname)
    {
        SaveDraftState(draftState with
        {
            ServerUrl = serverUrl,
            Nickname = nickname,
            Role = RacePanelRole.Host
        });

        logger.LogInformation("Race room creation is deferred until a world is uploaded.");
        return Task.CompletedTask;
    }

    public async Task<RaceOperationResult<RaceRoomState>> JoinRoomAsync(string serverUrl, string roomCode, string nickname)
    {
        if (disposed || roomSession.Exiting)
            return RaceOperationResult<RaceRoomState>.Failure("busy", "A room transition is already in progress.");
        if (!PlayerAppearanceTemplate.TryParse(draftState.PlayerTemplateCode, out _))
            return RaceOperationResult<RaceRoomState>.Failure(PlayerAppearanceTemplate.FailureCode, Localize(PlayerAppearanceTemplate.InvalidMessage));
        roomCode = roomCode.Trim();
        SaveDraftState(draftState with
        {
            ServerUrl = serverUrl,
            Nickname = nickname,
            RoomCode = roomCode,
            Role = RacePanelRole.Member
        });

        if (!RaceRoomCodeRules.IsValid(roomCode))
        {
            return RaceOperationResult<RaceRoomState>.Failure(
                "invalid_request",
                Localize("Room code must be four digits."));
        }

        try
        {
            RaceOperationResult<RaceRoomState> result = await roomSession.JoinAsync(
                serverUrl,
                new RaceRoomJoinRequest(roomCode, nickname, RaceTerrariaCompatibility.Id));
            LogRaceOperationFailure(result, "join room");
            return result;
        }
        catch (Exception ex) when (IsRaceConnectionExitException(ex))
        {
            RaceOperationResult<RaceRoomState> result = RaceOperationResult<RaceRoomState>.Failure(
                "connection_failed",
                ex.Message);
            LogRaceOperationFailure(result, "join room");
            return result;
        }
    }

    public Task CloseRoomAsync() => roomSession.ExitAsync(RoomExitReason.Close);

    public async Task KickPlayerAsync(string nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
        {
            return;
        }

        RaceOperationResult<RaceRoomState> result = await session.KickPlayerAsync(nickname);
        ApplyOperationState(result);
        LogRaceOperationFailure(result, "kick player");
    }

    public Task<RacePanelWorldGenerationResult> GenerateRandomWorldAsync(
        RaceWorldSettings worldSettings, IProgress<int>? progress = null) =>
        GenerateWorldAsync(worldSettings, null, progress);

    public Task<RacePanelWorldGenerationResult> GenerateCustomSeedWorldAsync(
        RaceWorldSettings worldSettings, string seedText, IProgress<int>? progress = null) =>
        string.IsNullOrWhiteSpace(seedText)
            ? Task.FromResult(RacePanelWorldGenerationResult.Failure(Localize("A seed is required.")))
            : GenerateWorldAsync(worldSettings, seedText.Trim(), progress);

    private Task<RacePanelWorldGenerationResult> GenerateWorldAsync(
        RaceWorldSettings options, string? seed, IProgress<int>? progress)
    {
        var busy = RacePanelWorldGenerationResult.Failure(Localize("Another operation is in progress."));
        if (disposed || roomSession.Exiting) return Task.FromResult(busy);
        return hostOperation.RunAsync(async token =>
        {
            localWorldPath = null;
            SaveDraftState(draftState with { Role = RacePanelRole.Host, SeedText = seed ?? draftState.SeedText });
            try
            {
                var world = await generator.GenerateAsync(
                    options, seed, getSettings().General.Language, CreateClampedProgress(progress), token);
                token.ThrowIfCancellationRequested();
                if (world.Succeeded)
                {
                    localWorldPath = world.WorldPath;
                    SaveDraftState(draftState with { SeedText = world.Seed!.SeedText, LocalWorldPath = world.WorldPath });
                    return world;
                }

                AppLog.Failure("Race", "race.world.generation.failed", "Race world generation failed.", world.Message);
                return RacePanelWorldGenerationResult.Failure(world.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                logger.LogInformation("Race world generation was cancelled.");
                return RacePanelWorldGenerationResult.Failure(Localize("World generation cancelled."));
            }
            catch (Exception ex)
            {
                AppLog.Failure("Race", "race.world.generation.failed", "Race world generation failed.", ex.Message, ex);
                return RacePanelWorldGenerationResult.Failure(ex.Message);
            }
        }, busy);
    }

    public Task<RaceOperationResult<RaceRoomState>> UploadWorldAsync(
        string serverUrl,
        string nickname,
        string worldPath,
        RaceWorldSettings worldSettings,
        string seedText,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default) =>
        UploadAssignedWorldAsync(serverUrl, nickname, worldPath, worldSettings,
            string.IsNullOrWhiteSpace(seedText) ? null : new RaceSeedAssignment(seedText.Trim(), RaceSeedSource.Fixed),
            progress, cancellationToken);

    private Task<RaceOperationResult<RaceRoomState>> UploadAssignedWorldAsync(
        string serverUrl, string nickname, string worldPath, RaceWorldSettings worldSettings,
        RaceSeedAssignment? seed, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var busy = RaceOperationResult<RaceRoomState>.Failure("race_busy", Localize("Another operation is in progress."));
        if (disposed || roomSession.Exiting) return Task.FromResult(busy);
        return hostOperation.RunAsync(token => UploadCoreAsync(serverUrl, nickname, worldPath,
            worldSettings, seed, progress, token), busy, cancellationToken);
    }

    private async Task<RaceOperationResult<RaceRoomState>> UploadCoreAsync(
        string serverUrl,
        string nickname,
        string worldPath,
        RaceWorldSettings worldSettings,
        RaceSeedAssignment? seed,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress = CreateClampedProgress(progress);
        string normalizedWorldPath = worldPath.Trim();
        if (!PlayerAppearanceTemplate.TryParse(draftState.PlayerTemplateCode, out _))
            return RaceOperationResult<RaceRoomState>.Failure(PlayerAppearanceTemplate.FailureCode, Localize(PlayerAppearanceTemplate.InvalidMessage));
        if (!RaceWorldFileValidator.IsValidWorldFilePath(normalizedWorldPath))
        {
            progress?.Report(0);
            return RaceOperationResult<RaceRoomState>.Failure(
                "world_upload_required",
                "A valid world file is required.");
        }

        SaveDraftState(draftState with
        {
            ServerUrl = serverUrl,
            Nickname = nickname,
            Role = RacePanelRole.Host,
            LocalWorldPath = normalizedWorldPath,
            SeedText = seed?.SeedText ?? string.Empty
        });

        RaceRoutePayload route = RaceRoutePayloadFactory.Create(getBaseSettings());
        RaceOperationResult<RaceRoomState> result;
        string uploadWorldPath = normalizedWorldPath;
        bool createdRoomDuringUpload = false;
        bool hasOpenRoom = session.IsInRoom && session.State?.Status != RaceRoomStatus.Closed;
        try
        {
            if (!hasOpenRoom)
            {
                result = await session.CreateRoomAsync(
                    serverUrl,
                    new RaceRoomCreateRequest(nickname, RaceTerrariaCompatibility.Id),
                    cancellationToken);
                if (!result.Succeeded || result.Value is not RaceRoomState)
                {
                    ApplyOperationState(result);
                    LogRaceOperationFailure(result, "create room");
                    return result;
                }

                createdRoomDuringUpload = true;
            }

            uploadWorldPath = await worldFiles.PrepareForUploadAsync(
                normalizedWorldPath,
                DateTimeOffset.Now, cancellationToken);
            RaceWorldSettings uploadWorldSettings = worldSettings with
            {
                WorldName = Path.GetFileNameWithoutExtension(uploadWorldPath)
            };
            result = await session.UploadWorldFileAsync(
                uploadWorldPath,
                route,
                uploadWorldSettings,
                seed,
                progress,
                cancellationToken);
            if (!result.Succeeded && createdRoomDuringUpload)
                await CloseCreatedRoomAfterFailedUploadAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            if (createdRoomDuringUpload)
            {
                await CloseCreatedRoomAfterFailedUploadAsync();
            }

            logger.LogDebug(ex, "Race world upload stopped.");
            result = RaceOperationResult<RaceRoomState>.Failure(
                "world_upload_failed",
                string.IsNullOrWhiteSpace(ex.Message) ? "Upload failed." : ex.Message);
        }

        if (result.Succeeded)
        {
            localWorldPath = uploadWorldPath;
            SaveDraftState(draftState with
            {
                RoomCode = result.Value?.RoomCode ?? draftState.RoomCode,
                LocalWorldPath = uploadWorldPath,
                SeedText = seed?.SeedText ?? string.Empty
            });
            if (result.Value is RaceRoomState state)
            {
                RememberObtainedWorldFile(state, state.WorldFile, resetTimer: true);
                StartLocalWorldPreparation(state, uploadWorldPath);
            }
        }
        else if (!string.Equals(uploadWorldPath, normalizedWorldPath, WorldPathComparison))
        {
            worldFiles.Delete(uploadWorldPath);
        }

        ApplyOperationState(result);
        LogRaceOperationFailure(result, "upload world");
        return result;
    }

    private async Task CloseCreatedRoomAfterFailedUploadAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _ = await session.CloseRoomAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            logger.LogWarning(ex, "Race room cleanup after upload failure failed.");
        }
    }

    public Task CancelWorldGenerationAsync() => hostOperation.StopAsync();

    private void CancelWorldGeneration() => _ = hostOperation.StopAsync();

    public Task DiscardLocalWorldAsync(string worldPath)
    {
        if (string.IsNullOrWhiteSpace(worldPath))
        {
            return Task.CompletedTask;
        }

        worldFiles.Delete(worldPath);
        if (string.Equals(localWorldPath, worldPath, WorldPathComparison))
        {
            localWorldPath = null;
            activeWorldRoomCode = null;
            activeWorldFileName = null;
            activeWorldRevisionKey = null;
        }

        SaveDraftState(draftState with { LocalWorldPath = string.Empty });
        return Task.CompletedTask;
    }

    public async Task<RaceOperationResult<RaceRoomState>> SetReadyAsync(bool ready)
    {
        RaceOperationResult<RaceRoomState> result = await session.SetReadyAsync(ready);
        ApplyOperationState(result);
        LogRaceOperationFailure(result, ready ? "become ready" : "cancel ready");
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> StartAsync()
    {
        if (!IsHostInCurrentRoom)
        {
            return RaceOperationResult<RaceRoomState>.Failure("host_only", "Only the room host can start the Race.");
        }

        RaceOperationResult<RaceRoomState> result = await session.StartRaceAsync();
        if (result.Succeeded && result.Value is RaceRoomState startingState)
        {
            // The host must not depend on the SignalR roster notification being
            // dispatched before the request result. Start directly from the
            // authoritative response and let the sequence guard deduplicate the
            // matching broadcast.
            ApplyScheduledRaceStart(new RaceRosterChanged(
                RaceRoomStateUpdateKind.RaceStarting,
                startingState,
                session.Nickname ?? string.Empty));
        }

        ApplyOperationState(result);
        LogRaceOperationFailure(result, "start Race");
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> RestartAsync()
    {
        if (!IsHostInCurrentRoom)
        {
            return RaceOperationResult<RaceRoomState>.Failure("host_only", "Only the room host can restart the Race.");
        }

        RaceOperationResult<RaceRoomState> result = await session.RestartRaceAsync();
        ApplyOperationState(result);
        LogRaceOperationFailure(result, "restart Race");
        return result;
    }

    private async Task RestartLocalAndReportAsync(RaceRoomState state)
    {
        var operation = Volatile.Read(ref inGameOperationId);
        var result = await RebuildLocalRacePackageAsync(state).ConfigureAwait(false);
        if (result.Succeeded || result.ErrorCode == "restart_canceled" || !IsCurrentPackage(state)) return;
        PostOwnerThread(() =>
        {
            if (!IsCurrentPackage(state)) return;
            if (result.ErrorCode == "world_lock_failed" && IsTerrariaProcessUnavailable(result.Message))
            {
                SetLocalPreparationStage(RaceLocalPreparationStage.WaitForGame);
                return;
            }
            SetLocalPreparationStage(RaceLocalPreparationStage.None);
            SetInGameOperationFailure(operation, result.Message);
        });
    }

    private async Task<RaceOperationResult<RaceRoomState>> RebuildLocalRacePackageAsync(RaceRoomState? restartState)
    {
        await restartLifecycleGate.WaitAsync().ConfigureAwait(false);
        using var cancellation = new CancellationTokenSource();
        Volatile.Write(ref restartCancellation, cancellation);
        Interlocked.Exchange(ref restartActive, 1);
        CancellationToken cancellationToken = cancellation.Token;

        try
        {
            if (!session.IsInRoom || restartState is null || !IsCurrentPackage(restartState))
            {
                return RaceOperationResult<RaceRoomState>.Failure(
                    "room_required",
                    "Join or create a Race room before restarting.");
            }

            if (restartState.WorldFile is null || restartState.Determinism is null)
            {
                return RaceOperationResult<RaceRoomState>.Failure(
                    "world_required",
                    "The room world or determinism package is unavailable.");
            }

            await preparation.StopAsync().ConfigureAwait(false);
            RaceOperationResult<RaceRoomState> notReady = await session.UpdatePreparationStatusAsync(
                RacePlayerFileStatus.Creating,
                RaceWorldFileStatus.Downloading,
                GetRngControlStartingStatus(restartState),
                cancellationToken: cancellationToken, packageRevision: restartState.PackageRevision);
            ApplyOperationState(notReady);
            if (!notReady.Succeeded)
            {
                return notReady;
            }

            await progress.ClearAsync().ConfigureAwait(false);
            var prepared = await worldSession.PrepareRestartAsync(cancellationToken).ConfigureAwait(false);
            if (!prepared.Succeeded && !IsTerrariaProcessUnavailable(prepared.Message))
            {
                await MarkRestartUnavailableAsync(restartState.PackageRevision, prepared.Message);
                return RaceOperationResult<RaceRoomState>.Failure("restart_prepare_failed", prepared.Message);
            }

            string? previousWorldPath = localWorldPath;
            await InvokeOwnerThreadAsync(() =>
            {
                if (IsCurrentPackage(restartState) && !cancellationToken.IsCancellationRequested) ResetRaceTimerForNewWorld();
            }).ConfigureAwait(false);
            var rebuild = await DownloadWorldForStateAsync(restartState, force: true, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!rebuild.Succeeded) return rebuild;

            RaceRoomState? current = session.State;
            if (current is null || !IsCurrentPackage(restartState))
            {
                return RaceOperationResult<RaceRoomState>.Failure(
                    "restart_failed",
                    "The Race package changed while the local reset was running.");
            }

            if (!string.IsNullOrWhiteSpace(previousWorldPath) &&
                !string.Equals(previousWorldPath, localWorldPath, WorldPathComparison))
            {
                worldFiles.Delete(previousWorldPath);
            }

            return RaceOperationResult<RaceRoomState>.Success(current);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RaceOperationResult<RaceRoomState>.Failure(
                "restart_canceled",
                "The local Race restart was canceled.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            logger.LogError(ex, "Race restart failed.");
            if (restartState is not null)
            {
                await MarkRestartUnavailableAsync(restartState.PackageRevision, ex.Message);
            }

            return RaceOperationResult<RaceRoomState>.Failure("restart_failed", ex.Message);
        }
        finally
        {
            Interlocked.CompareExchange(ref restartCancellation, null, cancellation);
            Interlocked.Exchange(ref restartActive, 0);
            restartLifecycleGate.Release();
        }
    }

    private async Task MarkRestartUnavailableAsync(long packageRevision, string error)
    {
        if (session.State?.PackageRevision != packageRevision)
        {
            return;
        }

        try
        {
            RaceOperationResult<RaceRoomState> result = await session.UpdatePreparationStatusAsync(
                RacePlayerFileStatus.Failed,
                RaceWorldFileStatus.Ready,
                GetRngControlFailureStatus(session.State),
                error);
            ApplyOperationState(result);
            LogRaceOperationFailure(result, "mark restart unavailable");
        }
        catch (Exception ex) when (IsRaceConnectionExitException(ex))
        {
            logger.LogInformation("Race restart unavailable update failed: " + ex.Message);
        }
    }

    private async Task<RaceOperationResult<RaceRoomState>> DownloadWorldForStateAsync(
        RaceRoomState state,
        bool force,
        CancellationToken cancellationToken)
    {
        RaceWorldFileInfo? worldFile = state.WorldFile;
        if (worldFile is null)
        {
            logger.LogInformation("Race room has no uploaded world yet.");
            return RaceOperationResult<RaceRoomState>.Failure("world_required", "The room has no uploaded world.");
        }

        string serverFileName = worldFiles.NormalizeFileName(worldFile.FileName);
        if (string.IsNullOrWhiteSpace(serverFileName))
        {
            logger.LogInformation("Race room world file has an empty filename.");
            return RaceOperationResult<RaceRoomState>.Failure("invalid_world_file", "The room world filename is invalid.");
        }

        if (!force && HasCurrentLocalWorld(state, worldFile))
        {
            MarkWorldReadyForAlreadyInstalledWorldIfNeeded(state);
            return RaceOperationResult<RaceRoomState>.Success(state);
        }

        string destinationPath = await worldFiles.CreateDownloadPathAsync(state, cancellationToken);
        ReportLocalPreparationStage(state, RaceLocalPreparationStage.DownloadWorld);
        var downloading = await session.UpdatePreparationStatusAsync(
            RacePlayerFileStatus.Waiting,
            RaceWorldFileStatus.Downloading,
            GetRngControlIdleStatus(state),
            cancellationToken: cancellationToken, packageRevision: state.PackageRevision);
        if (!downloading.Succeeded) return downloading;
        var download = await session.DownloadWorldFileAsync(destinationPath, cancellationToken);
        if (!download.Succeeded) cancellationToken.ThrowIfCancellationRequested();

        if (!download.Succeeded)
        {
            if (IsCurrentPackage(state))
            {
                _ = await session.UpdatePreparationStatusAsync(
                    RacePlayerFileStatus.Waiting,
                    RaceWorldFileStatus.Failed,
                    GetRngControlIdleStatus(state),
                    download.Message,
                    cancellationToken, state.PackageRevision);
            }

            AppLog.Failure("Race", "race.world.download.failed", "Could not download the race world.", download.Message);
            return RaceOperationResult<RaceRoomState>.Failure("world_download_failed", download.Message);
        }

        if (disposed || !IsCurrentPackage(state) || cancellationToken.IsCancellationRequested)
        {
            worldFiles.Delete(download.WorldPath);
            cancellationToken.ThrowIfCancellationRequested();
            return RaceOperationResult<RaceRoomState>.Failure("package_changed", "The Race package changed during download.");
        }

        await InvokeOwnerThreadAsync(() =>
        {
            if (disposed || cancellationToken.IsCancellationRequested || !IsCurrentPackage(state)) return;
            localWorldPath = download.WorldPath;
            SaveDraftState(draftState with { LocalWorldPath = download.WorldPath });
            RememberObtainedWorldFile(state, download.WorldFile, resetTimer: !force);
        });
        if (disposed || !IsCurrentPackage(state))
            return RaceOperationResult<RaceRoomState>.Failure("package_changed", "The Race package changed before preparation.");
        cancellationToken.ThrowIfCancellationRequested();
        var starting = await MarkWorldLockStartingAsync(cancellationToken, state.PackageRevision);
        if (!starting.Succeeded) return starting;
        TerrariaRaceWorldLockResult worldLockResult = await LockRaceWorldAsync(
            download.WorldPath,
            state.Determinism,
            cancellationToken,
            preparationState: state);
        if (force && worldLockResult.Succeeded && IsCurrentPackage(state))
            worldLockResult = await worldSession.ReturnToMenuAsync(cancellationToken).ConfigureAwait(false);
        RaceOperationResult<RaceRoomState> ready = await MarkWorldLockResultAsync(
            worldLockResult, cancellationToken, state.PackageRevision, state);
        ApplyOperationState(ready);
        LogRaceOperationFailure(ready, "mark world ready");
        return worldLockResult.Succeeded ? ready :
            RaceOperationResult<RaceRoomState>.Failure("world_lock_failed", worldLockResult.Message);
    }

    public Task LeaveAsync() => roomSession.ExitAsync(RoomExitReason.Leave);

    private void ClearLocalRoomStateAfterLeave()
    {
        CancelScheduledRaceStart();
        handledStartPackageRevision = 0;
        handledStartSequence = 0;
        string roomCode = session.RoomCode ?? draftState.RoomCode;
        RestoreRouteOverride();
        localWorldPath = null;
        activeWorldFileName = null;
        activeWorldRoomCode = null;
        activeWorldRevisionKey = null;
        SetLocalPreparationStage(RaceLocalPreparationStage.None);
        SaveDraftState(draftState with
        {
            RoomCode = string.Empty,
            SeedText = string.Empty,
            LocalWorldPath = string.Empty
        });
        _ = TransitionInGameMenu(RaceInGameTransition.RoomExited);
        publishSystemEvent(new RaceRosterSystemEvent(roomCode, IsInRoom: false));
    }

    private async Task CancelRestartAndWaitAsync()
    {
        CancellationTokenSource? cancellation = Volatile.Read(ref restartCancellation);
        try
        {
            cancellation?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        await restartLifecycleGate.WaitAsync().ConfigureAwait(false);
        restartLifecycleGate.Release();
    }

    private static bool IsRaceConnectionExitException(Exception exception)
    {
        return exception is InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException or ObjectDisposedException;
    }

    public void ResetReportedProgress() =>
        progress.Reset(localWorldPath, Volatile.Read(ref restartActive) != 0);

    public void QueueProgressReports(bool runStarted, bool runCompleted)
    {
        if (!session.IsInRoom || disposed) return;
        progress.Report(localWorldPath, Volatile.Read(ref restartActive) != 0,
            getViewState().DisplayStatuses, runStarted, runCompleted);
    }

    private Task StopRoomWorkAsync()
    {
        return Task.WhenAll(hostOperation.StopAsync(), CancelRestartAndWaitAsync(), preparation.StopAsync(), retry.StopAsync(),
            countdown.StopAsync(), progress.ClearAsync(), presentation.ClearAsync());
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync() => new(shutdown ??= ShutdownAsync());

    private async Task ShutdownAsync()
    {
        disposed = true;
        worldLock.HealthFailed -= HandleWorldLockHealthFailed;
        session.PackageChanged -= HandlePackageChanged;
        session.ProgressChanged -= HandleProgressChanged;
        session.GroupCompleted -= presentation.GroupCompleted;
        session.PlayerDied -= presentation.PlayerDied;
        session.PlayerProgressReset -= presentation.PlayerReset;
        session.RosterChanged -= HandleRosterChanged;
        session.ConnectionStatusChanged -= HandleConnectionStatusChanged;
        session.RoomResumeFailed -= HandleRoomResumeFailed;
        CloseWindows();
        try
        {
            await Task.WhenAll(roomSession.StopAsync(), StopRoomWorkAsync(), inGameMenuPump ?? Task.CompletedTask, menuClose)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { logger.LogWarning(ex, "Race shutdown completed with a failed operation."); }
        await progress.DisposeAsync().ConfigureAwait(false);
        await worldSession.UnlockAsync().ConfigureAwait(false);
        generator.Dispose();
        if (worldLock is IDisposable disposableWorldLock) disposableWorldLock.Dispose();
        await presentation.DisposeAsync().ConfigureAwait(false);
        try { await session.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { logger.LogWarning(ex, "Race session shutdown failed."); }
    }

    private bool ApplyRouteOverride(RaceRoutePayload route)
    {
        if (!routeOverride.TryCreatePackage(route, out SettingsRouteOverridePackage package, out string detail))
        {
            logger.LogInformation("Race route override ignored: " + detail);
            return false;
        }

        if (string.Equals(routeOverride.ActiveKey, package.Key, StringComparison.Ordinal))
        {
            return true;
        }

        try
        {
            applyRouteOverride(package);
            if (!routeOverride.MarkApplied(package))
            {
                logger.LogInformation("Race route override ignored: " + RaceRouteOverrideController.AlreadyAppliedDetail);
                clearRouteOverride();
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            try
            {
                clearRouteOverride();
            }
            finally
            {
                routeOverride.Clear();
            }

            logger.LogError(ex, "Race route override application failed.");
            return false;
        }
    }

    private void RestoreRouteOverride()
    {
        if (routeOverride.HasOverride)
        {
            try
            {
                clearRouteOverride();
            }
            finally
            {
                routeOverride.Clear();
            }
        }
    }

    private void StartLocalWorldPreparation(RaceRoomState state, string worldPath)
    {
        if (disposed || roomSession.Exiting || state.WorldFile is not {} file) return;
        CancelWorldLockRetry();
        preparation.Start(worldFiles.CreateRevisionKey(state, file),
            token => PrepareLocalWorldAsync(state, worldPath, token));
    }

    private async Task PrepareLocalWorldAsync(
        RaceRoomState state,
        string worldPath,
        CancellationToken lifetime)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(HostWorldPreparationTimeout);
        try
        {
            if (!IsCurrentPackage(state))
            {
                return;
            }

            _ = await MarkWorldLockStartingAsync(
                timeout.Token,
                state.PackageRevision).ConfigureAwait(false);
            TerrariaRaceWorldLockResult worldLockResult = await LockRaceWorldAsync(
                worldPath,
                state.Determinism,
                timeout.Token,
                preparationState: state).ConfigureAwait(false);
            if (!IsCurrentPackage(state))
            {
                return;
            }

            RaceOperationResult<RaceRoomState> preparation = await MarkWorldLockResultAsync(
                worldLockResult,
                timeout.Token,
                state.PackageRevision,
                state).ConfigureAwait(false);
            LogRaceOperationFailure(preparation, "prepare host Race world");
            if (!worldLockResult.Succeeded && IsTerrariaProcessUnavailable(worldLockResult.Message))
            {
                logger.LogInformation("Race world uploaded; waiting for Terraria to start before installing the hook.");
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            await MarkHostWorldPreparationTimedOutAsync(state).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or HttpRequestException or TimeoutException)
        {
            logger.LogError(ex, "Race world preparation failed.");
            if (IsCurrentPackage(state))
            {
                RaceOperationResult<RaceRoomState> failure = await session.UpdatePreparationStatusAsync(
                    RacePlayerFileStatus.Failed,
                    RaceWorldFileStatus.Ready,
                    GetRngControlFailureStatus(state),
                    ex.Message,
                    packageRevision: state.PackageRevision).ConfigureAwait(false);
                LogRaceOperationFailure(failure, "mark Race world preparation failed");
            }
        }
    }

    private async Task MarkHostWorldPreparationTimedOutAsync(RaceRoomState state)
    {
        if (!IsCurrentPackage(state))
        {
            return;
        }

        const string message = "Preparing the local Race environment timed out.";
        RaceOperationResult<RaceRoomState> failure = await session.UpdatePreparationStatusAsync(
            RacePlayerFileStatus.Failed,
            RaceWorldFileStatus.Ready,
            GetRngControlFailureStatus(state),
            message,
            packageRevision: state.PackageRevision).ConfigureAwait(false);
        LogRaceOperationFailure(failure, "mark host Race world preparation timed out");
    }

    private bool IsCurrentPackage(RaceRoomState state) =>
        !disposed && !roomSession.Exiting &&
        session.State is { Status: not RaceRoomStatus.Closed } current &&
        current.MatchesPackage(state.RoomCode, state.InstanceId, state.PackageRevision);

    private void ReportLocalPreparationStage(
        RaceRoomState? state,
        RaceLocalPreparationStage stage)
    {
        if (state is not null && IsCurrentPackage(state))
        {
            SetLocalPreparationStage(stage);
        }
    }

    private void SetLocalPreparationStage(RaceLocalPreparationStage stage)
    {
        if (Interlocked.Exchange(ref localPreparationStage, (int)stage) == (int)stage)
        {
            return;
        }

        MarkInGameMenuDirty();
    }

    private void SyncLocalPreparationCompletion(RaceRoomState state)
    {
        string localNickname = session.Nickname ?? draftState.Nickname;
        RacePlayerState? localPlayer = state.Players.FirstOrDefault(player =>
            string.Equals(player.Nickname, localNickname, StringComparison.OrdinalIgnoreCase));
        if (localPlayer is null || !IsPreparationReady(state, localPlayer))
        {
            return;
        }

        SetLocalPreparationStage(localPlayer.IsHost || localPlayer.IsReady
            ? RaceLocalPreparationStage.Ready
            : RaceLocalPreparationStage.WaitForManualReady);
    }

    private RacePanelDraftState CreateCurrentDraftState()
    {
        RacePanelDraftState current = draftState;
        RaceRoomState? state = session.State;
        if (state is not null)
        {
            current = current with
            {
                Nickname = session.Nickname ?? current.Nickname,
                RoomCode = state.RoomCode,
                SeedText = state.Seed?.SeedText ?? current.SeedText,
                LocalWorldPath = localWorldPath ?? current.LocalWorldPath,
                Role = IsCurrentUserHost(state) ? RacePanelRole.Host : RacePanelRole.Member
            };
        }
        else if (!string.IsNullOrWhiteSpace(localWorldPath))
        {
            current = current with { LocalWorldPath = localWorldPath };
        }

        return current.Normalize();
    }

    private void SyncDraftFromRoomState(RaceRoomState state)
    {
        SaveDraftState(draftState with
        {
            Nickname = session.Nickname ?? draftState.Nickname,
            RoomCode = state.RoomCode,
            SeedText = state.Seed?.SeedText ?? draftState.SeedText,
            LocalWorldPath = localWorldPath ?? draftState.LocalWorldPath,
            Role = IsCurrentUserHost(state) ? RacePanelRole.Host : RacePanelRole.Member
        });
    }

    private void HandlePackageChanged(object? sender, RacePackageChanged update)
    {
        if (IsOwnerUnavailable || !IsCurrentPackage(update.State)) return;
        if (DispatchOwnerThreadIfRequired(() => HandlePackageChanged(sender, update)))
        {
            return;
        }

        if (update.Kind == RacePackageChangeKind.Restarted)
        {
            _ = TransitionInGameMenu(RaceInGameTransition.RoomPrepared);
        }

        _ = presentation.ClearAsync();
        ApplyPackageToViews(update);
        MarkInGameMenuDirty();
    }

    private void HandleProgressChanged(object? sender, RaceProgressChanged update)
    {
        if (disposed || roomSession.Exiting) return;
        QueueProgressViewUpdate(update);
        MarkInGameMenuDirty();
    }

    private void HandleRosterChanged(object? sender, RaceRosterChanged update)
    {
        if (disposed || IsOwnerUnavailable || roomSession.Exiting) return;
        if (DispatchOwnerThreadIfRequired(() => HandleRosterChanged(sender, update)))
        {
            return;
        }

        if (session.State is { } current)
        {
            if (!current.MatchesPackage(update.State.RoomCode, update.State.InstanceId, update.State.PackageRevision) ||
                current.StartSequence != update.State.StartSequence) return;
            if (current.LastUpdatedAtUtc > update.State.LastUpdatedAtUtc) update = update with { State = current };
        }
        else if (update.State.RoomCode != draftState.RoomCode || !ShouldEndLocalRoomForUpdate(update)) return;

        ApplyRosterToViews(update);
        MarkInGameMenuDirty();
    }

    private void HandleConnectionStatusChanged(object? sender, EventArgs e)
    {
        if (disposed || IsOwnerUnavailable) return;
        if (DispatchOwnerThreadIfRequired(() => HandleConnectionStatusChanged(sender, e)))
        {
            return;
        }

        UpdateRacePanel(session.State);
        MarkInGameMenuDirty();
    }

    private void HandleRoomResumeFailed(object? sender, RaceRoomResumeFailed failure)
    {
        if (disposed || IsOwnerUnavailable || session.IsInRoom || roomSession.Exiting) return;
        if (DispatchOwnerThreadIfRequired(() => HandleRoomResumeFailed(sender, failure)))
        {
            return;
        }

        logger.LogInformation(
            $"Race room resume failed. Room={failure.RoomCode} " +
            $"Error={failure.ErrorCode} Message={failure.Message}.");
        UpdateRacePanel(session.State);
        MarkInGameMenuDirty();
        _ = roomSession.ExitAsync(RoomExitReason.ResumeFailed);
    }

    private void ApplyOperationState(RaceOperationResult<RaceRoomState> result)
    {
        if (result.Succeeded && result.Value is RaceRoomState state)
            HandleRosterChanged(session, new RaceRosterChanged(RaceRoomStateUpdateKind.Snapshot, state));
    }

    private void QueueProgressViewUpdate(RaceProgressChanged update)
    {
        if (IsOwnerUnavailable)
        {
            return;
        }

        lock (progressViewUpdateLock)
        {
            pendingProgressViewUpdate = update;
        }

        if (Interlocked.Exchange(ref progressViewUpdatePending, 1) != 0)
        {
            return;
        }

        if (!PostOwnerThread(FlushProgressViewUpdate))
        {
            Interlocked.Exchange(ref progressViewUpdatePending, 0);
        }
    }

    private void FlushProgressViewUpdate()
    {
        RaceProgressChanged? update;
        lock (progressViewUpdateLock)
        {
            update = pendingProgressViewUpdate;
            pendingProgressViewUpdate = null;
        }

        if (update is not null && !IsOwnerUnavailable)
        {
            ApplyProgressToViews(update);
        }

        Interlocked.Exchange(ref progressViewUpdatePending, 0);
        bool hasPendingUpdate;
        lock (progressViewUpdateLock)
        {
            hasPendingUpdate = pendingProgressViewUpdate is not null;
        }

        if (hasPendingUpdate &&
            Interlocked.Exchange(ref progressViewUpdatePending, 1) == 0 &&
            !PostOwnerThread(FlushProgressViewUpdate))
        {
            Interlocked.Exchange(ref progressViewUpdatePending, 0);
        }
    }

    private void ApplyPackageToViews(RacePackageChanged update)
    {
        RaceRoomState state = update.State;
        SyncDraftFromRoomState(state);
        if (session.IsInRoom &&
            ShouldApplyRoomPayloadForUpdate(state))
        {
            if (ApplyRouteOverride(state.Route!))
            {
                if (update.Kind == RacePackageChangeKind.Restarted)
                {
                    CancelScheduledRaceStart();
                    _ = RestartLocalAndReportAsync(state);
                }
                else
                {
                    StartMemberWorldDownloadIfNeeded(state);
                }
            }
            else
            {
                MarkPackageUnavailable(state, "The host route could not be applied.");
            }
        }

        publishSystemEvent(new RacePackageSystemEvent(
            state.RoomCode,
            update.PackageRevision,
            session.IsInRoom));
    }

    private void ApplyRosterToViews(RaceRosterChanged update)
    {
        RaceRoomState state = update.State;
        if (ShouldEndLocalRoomForUpdate(update))
        {
            _ = roomSession.ExitAsync(RoomExitReason.RemoteExit);
            return;
        }

        if (state.Status == RaceRoomStatus.Closed)
        {
            _ = presentation.ClearAsync();
        }

        SyncDraftFromRoomState(state);
        SyncLocalPreparationCompletion(state);
        ApplyScheduledRaceStart(update);
        publishSystemEvent(new RaceRosterSystemEvent(state.RoomCode, session.IsInRoom));
    }

    private void ApplyScheduledRaceStart(RaceRosterChanged update)
    {
        RaceRoomState state = update.State;
        if (state.ScheduledStartUtc is null ||
            state.StartCountdownMilliseconds <= 0 ||
            state.StartSequence <= 0)
        {
            CancelScheduledRaceStart();
            return;
        }

        // Only the live host Start broadcast may auto-enter Terraria. A later
        // snapshot or reconnect observes the run but must not replay its start.
        if (update.Kind != RaceRoomStateUpdateKind.RaceStarting)
        {
            return;
        }

        // The preparation page is only for distributing the package and
        // starting the run. Once the synchronized start is accepted, future
        // returns to Terraria's menu must show the Race room home instead.
        _ = TransitionInGameMenu(RaceInGameTransition.RaceStarted);

        if (handledStartPackageRevision == state.PackageRevision && handledStartSequence == state.StartSequence)
        {
            return;
        }

        CancelScheduledRaceStart();
        handledStartPackageRevision = state.PackageRevision;
        handledStartSequence = state.StartSequence;
        countdown.Start($"{state.InstanceId}:{state.PackageRevision}:{state.StartSequence}",
            token => RunScheduledRaceStartAsync(state, token));
    }

    private async Task RunScheduledRaceStartAsync(
        RaceRoomState scheduled,
        CancellationToken cancellation)
    {
        try
        {
            TimeSpan Remaining() => TimeSpan.FromMilliseconds(Math.Clamp(
                Math.Ceiling((scheduled.ScheduledStartUtc!.Value - session.ServerUtcNow).TotalMilliseconds),
                0, scheduled.StartCountdownMilliseconds));
            var started = await worldSession.StartAsync(Remaining,
                Localize("Race Starting in {0}"), cancellation).ConfigureAwait(false);

            if (!started.Succeeded)
            {
                AppLog.Failure("Race", "race.start.failed", "Could not complete the synchronized race start.", started.Message);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            logger.LogError(ex, "Race synchronized start failed.");
        }
    }

    private void CancelScheduledRaceStart() => _ = countdown.StopAsync();

    private void ApplyProgressToViews(RaceProgressChanged update)
    {
        var progress = update.Progress;
        if (disposed || roomSession.Exiting || session.State is not { } state ||
            !state.MatchesPackage(progress.RoomCode, progress.InstanceId, progress.PackageRevision)) return;
        publishSystemEvent(new RaceProgressSystemEvent(progress.RoomCode));
    }

    private void StartMemberWorldDownloadIfNeeded(RaceRoomState state)
    {
        RaceWorldFileInfo? worldFile = state.WorldFile;
        if (disposed || roomSession.Exiting || !session.IsInRoom ||
            worldFile is null ||
            state.Status == RaceRoomStatus.Closed ||
            IsCurrentUserHost(state))
        {
            return;
        }

        string serverFileName = worldFiles.NormalizeFileName(worldFile.FileName);
        string worldFileKey = worldFiles.CreateRevisionKey(state, worldFile);
        if (string.IsNullOrWhiteSpace(serverFileName))
        {
            return;
        }

        if (HasCurrentLocalWorld(state, worldFile))
        {
            MarkWorldReadyForAlreadyInstalledWorldIfNeeded(state);
            return;
        }

        preparation.Start(worldFileKey, token => DownloadWorldForStateInBackgroundAsync(state, token));
    }

    private void MarkWorldReadyForAlreadyInstalledWorldIfNeeded(RaceRoomState state)
    {
        string localNickname = session.Nickname ?? draftState.Nickname;
        if (string.IsNullOrWhiteSpace(localNickname))
        {
            return;
        }

        RacePlayerState? localPlayer = state.Players.FirstOrDefault(player =>
            string.Equals(player.Nickname, localNickname, StringComparison.OrdinalIgnoreCase));
        if (localPlayer is null || IsPreparationReady(state, localPlayer))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(localWorldPath) && IsCurrentPackage(state))
            StartLocalWorldPreparation(state, localWorldPath);
    }

    private bool ShouldEndLocalRoomForUpdate(RaceRosterChanged update)
    {
        if (update.Kind == RaceRoomStateUpdateKind.RoomClosed)
        {
            return true;
        }

        string localNickname = session.Nickname ?? draftState.Nickname;
        return update.Kind is RaceRoomStateUpdateKind.PlayerKicked or RaceRoomStateUpdateKind.PlayerLeft &&
            !string.IsNullOrWhiteSpace(localNickname) &&
            string.Equals(update.ActorNickname, localNickname, StringComparison.OrdinalIgnoreCase);
    }

    private async Task DownloadWorldForStateInBackgroundAsync(
        RaceRoomState state,
        CancellationToken cancellation)
    {
        try
        {
            _ = await DownloadWorldForStateAsync(state, force: false, cancellation);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException or TimeoutException)
        {
            logger.LogError(ex, "Race automatic world download failed.");
            if (IsCurrentPackage(state) && !cancellation.IsCancellationRequested)
            {
                _ = await session.UpdatePreparationStatusAsync(
                    RacePlayerFileStatus.Waiting,
                    RaceWorldFileStatus.Failed,
                    GetRngControlIdleStatus(state),
                    ex.Message, cancellation, state.PackageRevision);
            }
        }
    }

    private bool HasCurrentLocalWorld(RaceRoomState state, RaceWorldFileInfo worldFile)
    {
        string serverFileName = worldFiles.NormalizeFileName(worldFile.FileName);
        string revisionKey = worldFiles.CreateRevisionKey(state, worldFile);
        return string.Equals(activeWorldRoomCode, state.RoomCode, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(activeWorldFileName, serverFileName, WorldPathComparison) &&
            string.Equals(activeWorldRevisionKey, revisionKey, WorldPathComparison) &&
            !string.IsNullOrWhiteSpace(localWorldPath) &&
            worldFiles.Exists(localWorldPath);
    }

    private void RememberObtainedWorldFile(RaceRoomState state, RaceWorldFileInfo? worldFile, bool resetTimer)
    {
        string serverFileName = worldFiles.NormalizeFileName(worldFile?.FileName);
        if (worldFile is null || string.IsNullOrWhiteSpace(serverFileName))
        {
            return;
        }

        string revisionKey = worldFiles.CreateRevisionKey(state, worldFile);
        if (string.Equals(activeWorldRevisionKey, revisionKey, WorldPathComparison))
        {
            return;
        }

        activeWorldRoomCode = state.RoomCode;
        activeWorldFileName = serverFileName;
        activeWorldRevisionKey = revisionKey;
        if (resetTimer)
        {
            ResetRaceTimerForNewWorld();
        }
    }

    private async Task<TerrariaRaceWorldLockResult> LockRaceWorldAsync(
        string worldPath,
        RaceDeterminismPackage? determinism,
        CancellationToken cancellationToken = default,
        bool scheduleRetry = true,
        RaceRoomState? preparationState = null)
    {
        RaceRoomState? room = preparationState ?? session.State;
        if (disposed || room is null || !IsCurrentPackage(room))
            return TerrariaRaceWorldLockResult.Failure("The Race package is no longer active.");
        var draft = draftState;
        TerrariaRaceWorldLockResult result;
        try
        {
            result = await worldSession.LockAsync(worldPath, determinism, room.WorldSettings,
                session.Nickname ?? draft.Nickname, draft.PlayerTemplateCode, () => IsRaceEntryAllowed(session.State, session.ServerUtcNow),
                Localize, stage => ReportLocalPreparationStage(preparationState, stage), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            result = TerrariaRaceWorldLockResult.Failure("Could not prepare the Race world: " + ex.Message);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCurrentPackage(room))
            return TerrariaRaceWorldLockResult.Failure("The Race package changed during preparation.");
        if (!result.Succeeded)
        {
            if (!IsTerrariaProcessUnavailable(result.Message))
            {
                AppLog.Failure("Race", "race.world.lock.failed", "Could not lock the race world.", result.Message);
            }
            else if (scheduleRetry && determinism is not null)
            {
                logger.LogWarning("Race world lock deferred until Terraria is ready. Detail={Detail}", result.Message);
                ScheduleWorldLockRetry(worldPath, determinism);
            }
        }
        else
        {
            if (scheduleRetry)
            {
                CancelWorldLockRetry();
            }
            progress.WorldLocked();
        }

        return result;
    }

    private static bool IsRaceEntryAllowed(RaceRoomState? state, DateTimeOffset now)
    {
        return state is not null &&
            (state.Status == RaceRoomStatus.Running ||
                state.ScheduledStartUtc is DateTimeOffset startUtc && now >= startUtc);
    }

    private void HandleWorldLockHealthFailed(TerrariaRaceWorldLockResult failure)
    {
        logger.LogWarning("Race hook heartbeat failed; reattachment will be attempted. Detail={Detail}", failure.Message);
        if (!disposed && session.State is RaceRoomState state)
        {
            if (IsTerrariaProcessUnavailable(failure.Message) &&
                !string.IsNullOrWhiteSpace(localWorldPath) &&
                state.Determinism is not null)
            {
                ScheduleWorldLockRetry(localWorldPath, state.Determinism);
                return;
            }

            MarkPackageUnavailable(state, failure.Message);
        }
    }

    private void ScheduleWorldLockRetry(string worldPath, RaceDeterminismPackage determinism)
    {
        if (disposed || roomSession.Exiting || session.State is not {} requested) return;
        var packageRevision = requested.PackageRevision;
        retry.Start($"{requested.InstanceId}:{packageRevision}:{worldPath}", async token =>
        {
            bool enablingReported = false;
            while (!token.IsCancellationRequested && !disposed)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                    RaceRoomState? state = session.State;
                    if (state is null || !IsCurrentPackage(requested) ||
                        !string.Equals(localWorldPath, worldPath, WorldPathComparison))
                    {
                        return;
                    }

                    if (!enablingReported)
                    {
                        _ = await MarkWorldLockStartingAsync(token, packageRevision).ConfigureAwait(false);
                        enablingReported = true;
                    }

                    TerrariaRaceWorldLockResult retry = await LockRaceWorldAsync(
                        worldPath,
                        determinism,
                        token,
                        scheduleRetry: false,
                        preparationState: state).ConfigureAwait(false);
                    if (!retry.Succeeded)
                    {
                        if (IsTerrariaProcessUnavailable(retry.Message))
                        {
                            continue;
                        }

                        MarkPackageUnavailable(state, retry.Message);
                        return;
                    }

                    state = session.State;
                    if (state is null ||
                        state.PackageRevision != packageRevision ||
                        !string.Equals(localWorldPath, worldPath, WorldPathComparison))
                    {
                        return;
                    }

                    RaceOperationResult<RaceRoomState> ready = await MarkWorldLockResultAsync(
                        retry,
                        token,
                        packageRevision,
                        state).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    ApplyOperationState(ready);
                    LogRaceOperationFailure(ready, "mark world ready after Terraria started");
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (IsRaceConnectionExitException(ex))
                {
                    logger.LogInformation("Race hook retry stopped: " + ex.Message);
                    return;
                }
            }
        });
    }

    private void CancelWorldLockRetry() => _ = retry.StopAsync();

    private static bool IsTerrariaProcessUnavailable(string message)
    {
        return message.Contains("Terraria.exe must be running", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Race hook is not active", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Race menu is not attached", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Terraria process running the Race hook exited", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("pipe", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("管道", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("connection reset", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("not connected", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Terraria is still starting", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("bootstrap=0x80070015", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("payload=10", StringComparison.OrdinalIgnoreCase);
    }

    private Task UnlockRaceWorldBestEffortAsync()
    {
        CancelWorldLockRetry();
        return worldSession.UnlockAsync();
    }

    internal static bool ShouldApplyRoomPayloadForUpdate(RaceRoomState state)
    {
        if (state.Route is null ||
            state.Status == RaceRoomStatus.Closed)
        {
            return false;
        }

        return true;
    }

    private void ResetRaceTimerForNewWorld()
    {
        try
        {
            resetRaceTimer();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Race timer reset after receiving world failed.");
        }
    }

    private static void ApplyPreferencesToSettings(
        RaceSettings settings,
        RacePanelPersistentPreferences preferences)
    {
        settings.ServerUrl = preferences.ServerUrl;
        settings.Nickname = preferences.Nickname;
        settings.LastRoomCode = preferences.RoomCode;
        settings.PreferredRole = preferences.PreferredRole;
        settings.PreferredWorldSource = preferences.PreferredWorldSource;
        settings.PlayerTemplateCode = preferences.PlayerTemplateCode;
    }

    protected string? GetLeaderboardLocalNickname()
    {
        return !string.IsNullOrWhiteSpace(session.Nickname)
            ? session.Nickname
            : draftState.Nickname;
    }

    public Color? GetMainTimerRankColor(
        SplitTimerPhase timerPhase,
        IReadOnlyList<SplitStatusSnapshot> statuses)
    {
        RaceLeaderboardSettings leaderboard = getSettings().Race?.Leaderboard ?? new RaceLeaderboardSettings();
        if (!leaderboard.UseRankColorForMainTimer || !session.IsInRoom)
        {
            return null;
        }

        bool completedRun = statuses.Count > 0 && statuses[^1].Time.HasValue;
        if (timerPhase != SplitTimerPhase.Running &&
            (timerPhase != SplitTimerPhase.Paused || !completedRun))
        {
            return null;
        }

        RaceRoomState? state = session.State;
        IReadOnlyList<RaceLeaderboardEntry> rows = state?.Leaderboard ?? [];
        int rowCount = rows.Count;
        int rank = 1;
        string? localNickname = GetLeaderboardLocalNickname();
        if (!string.IsNullOrWhiteSpace(localNickname))
        {
            RaceLeaderboardEntry? entry = rows.FirstOrDefault(item =>
                string.Equals(item.Nickname, localNickname.Trim(), StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
            {
                rank = entry.Rank;
            }
        }

        return RaceLeaderboardColorMath.GetRankFillColor(
            rank,
            Math.Max(Math.Max(rowCount, rank), 1),
            leaderboard.Colors?.RankGradient);
    }

    private sealed record RacePanelPersistentPreferences(
        string ServerUrl,
        string Nickname,
        string RoomCode,
        string PreferredRole,
        string PreferredWorldSource,
        string PlayerTemplateCode)
    {
        public static RacePanelPersistentPreferences FromDraft(RacePanelDraftState draft)
        {
            RacePanelDraftState normalized = draft.Normalize();
            return new RacePanelPersistentPreferences(
                string.IsNullOrWhiteSpace(normalized.ServerUrl)
                    ? new RaceSettings().ServerUrl
                    : normalized.ServerUrl,
                normalized.Nickname,
                normalized.RoomCode,
                normalized.Role == RacePanelRole.Member ? RacePreferredRole.Member : RacePreferredRole.Host,
                normalized.WorldSource switch
                {
                    RacePanelWorldSource.CustomSeed => RacePreferredWorldSource.CustomSeed,
                    _ => RacePreferredWorldSource.Random
                },
                normalized.PlayerTemplateCode);
        }
    }

    private static IProgress<int> CreateClampedProgress(IProgress<int>? inner)
    {
        return new Progress<int>(value =>
        {
            int progress = Math.Clamp(value, 0, 100);
            inner?.Report(progress);
        });
    }

    private bool IsCurrentUserHost(RaceRoomState state)
    {
        return state.Players.Any(player =>
            player.IsHost &&
            string.Equals(player.Nickname, session.Nickname, StringComparison.OrdinalIgnoreCase));
    }

    private void LogRaceOperationFailure(RaceOperationResult<RaceRoomState> result, string operation)
    {
        if (result.Succeeded)
        {
            return;
        }

        string detail = string.IsNullOrWhiteSpace(result.Message)
            ? result.ErrorCode
            : $"{result.ErrorCode}: {result.Message}";
        AppLog.Failure("Race", "race.operation.failed", "Race operation failed: " + operation, detail);
    }

    private void MarkPackageUnavailable(RaceRoomState state, string error)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (!IsCurrentPackage(state) || disposed)
                {
                    return;
                }

                RaceOperationResult<RaceRoomState> result = await session.UpdatePreparationStatusAsync(
                    IsRngControlEnabled(state) ? RacePlayerFileStatus.Ready : RacePlayerFileStatus.Failed,
                    RaceWorldFileStatus.Ready,
                    GetRngControlFailureStatus(state),
                    error, packageRevision: state.PackageRevision).ConfigureAwait(false);
                LogRaceOperationFailure(result, "mark package unavailable");
            }
            catch (Exception ex) when (IsRaceConnectionExitException(ex))
            {
                logger.LogInformation("Race package-unavailable update failed: " + ex.Message);
            }
        });
    }

    private Task<RaceOperationResult<RaceRoomState>> MarkWorldLockStartingAsync(
        CancellationToken cancellationToken = default,
        long? packageRevision = null)
    {
        return session.UpdatePreparationStatusAsync(
            RacePlayerFileStatus.Creating,
            RaceWorldFileStatus.Ready,
            GetRngControlStartingStatus(session.State),
            cancellationToken: cancellationToken,
            packageRevision: packageRevision);
    }

    private async Task<RaceOperationResult<RaceRoomState>> MarkWorldLockResultAsync(
        TerrariaRaceWorldLockResult result,
        CancellationToken cancellationToken = default,
        long? packageRevision = null,
        RaceRoomState? preparationState = null)
    {
        Task<RaceOperationResult<RaceRoomState>> update;
        if (result.Succeeded)
        {
            ReportLocalPreparationStage(preparationState, RaceLocalPreparationStage.ConnectToServer);
            update = session.UpdatePreparationStatusAsync(
                RacePlayerFileStatus.Ready,
                RaceWorldFileStatus.Ready,
                GetRngControlReadyStatus(session.State),
                cancellationToken: cancellationToken,
                packageRevision: packageRevision);
        }
        else
        {
            bool waitingForTerraria = IsTerrariaProcessUnavailable(result.Message);
            update = session.UpdatePreparationStatusAsync(
                waitingForTerraria ? RacePlayerFileStatus.Waiting : RacePlayerFileStatus.Failed,
                RaceWorldFileStatus.Ready,
                waitingForTerraria
                    ? GetRngControlIdleStatus(session.State)
                    : GetRngControlFailureStatus(session.State),
                waitingForTerraria ? null : result.Message,
                cancellationToken,
                packageRevision);
        }

        RaceOperationResult<RaceRoomState> updated = await update.ConfigureAwait(false);
        if (result.Succeeded && updated.Succeeded && updated.Value is RaceRoomState state)
        {
            SyncLocalPreparationCompletion(state);
        }

        return updated;
    }

    private static bool IsRngControlEnabled(RaceRoomState? state)
    {
        return state?.WorldSettings?.RngControlEnabled != false;
    }

    private static RaceRngControlStatus GetRngControlIdleStatus(RaceRoomState? state)
    {
        return IsRngControlEnabled(state)
            ? RaceRngControlStatus.Closed
            : RaceRngControlStatus.NotEnabled;
    }

    private static RaceRngControlStatus GetRngControlStartingStatus(RaceRoomState? state)
    {
        return IsRngControlEnabled(state)
            ? RaceRngControlStatus.Enabling
            : RaceRngControlStatus.NotEnabled;
    }

    private static RaceRngControlStatus GetRngControlReadyStatus(RaceRoomState? state)
    {
        return IsRngControlEnabled(state)
            ? RaceRngControlStatus.Enabled
            : RaceRngControlStatus.NotEnabled;
    }

    private static RaceRngControlStatus GetRngControlFailureStatus(RaceRoomState? state)
    {
        return IsRngControlEnabled(state)
            ? RaceRngControlStatus.EnableFailed
            : RaceRngControlStatus.NotEnabled;
    }

    private static bool IsPreparationReady(RaceRoomState? state, RacePlayerState? player)
    {
        return player is not null &&
            player.PlayerFileStatus == RacePlayerFileStatus.Ready &&
            player.WorldFileStatus == RaceWorldFileStatus.Ready &&
            player.RngControlStatus == GetRngControlReadyStatus(state);
    }

}
