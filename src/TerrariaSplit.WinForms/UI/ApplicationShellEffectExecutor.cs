namespace TerrariaSplit.UI;

internal sealed class ApplicationShellEffectExecutor
{
    private readonly TerrariaSplit.Client.ClientEffectExecutor executor;
    private readonly SoundPlayerService soundPlayer;
    private readonly OverlayAnimationController overlayAnimations;
    private readonly Action toggleMouseClickThrough;
    private readonly Action clearSplitCompletionAnimation;
    private readonly Action<int> trackSegmentBestDeltaHighlight;
    private readonly Action<int> startSplitCompletionAnimation;
    private readonly Action resetUiScalePatchState;
    private readonly Action refreshTimerOverlaySettings;
    private readonly Action refreshRuntimeUi;
    private readonly Action<OperationResult> showSettingsSaveFailure;
    private readonly Action<AppSettings, int> applySettingsToShell;
    private readonly AutomationShell automationShell;
    private readonly Action resetRaceProgressReports;
    private readonly Action<bool, bool> queueRaceProgressReports;
    private readonly Action<SystemEvent> publishSystemEvent;

    public ApplicationShellEffectExecutor(
        Action<RuntimeCommand> submitRuntimeCommand,
        SoundPlayerService soundPlayer,
        OverlayAnimationController overlayAnimations,
        Action toggleMouseClickThrough,
        Action clearSplitCompletionAnimation,
        Action<int> trackSegmentBestDeltaHighlight,
        Action<int> startSplitCompletionAnimation,
        Action resetUiScalePatchState,
        Action refreshTimerOverlaySettings,
        Action refreshRuntimeUi,
        Func<AppSettings, OperationResult> saveSettings,
        Action<OperationResult> showSettingsSaveFailure,
        Action<AppSettings, int> applySettingsToShell,
        AutomationShell automationShell,
        Action resetRaceProgressReports,
        Action<bool, bool> queueRaceProgressReports,
        RunFinalizationPersistence runFinalization,
        Action<SystemEvent> publishSystemEvent)
    {
        executor = new(saveSettings, runFinalization, submitRuntimeCommand, ApplyPresentation);
        this.soundPlayer = soundPlayer;
        this.overlayAnimations = overlayAnimations;
        this.toggleMouseClickThrough = toggleMouseClickThrough;
        this.clearSplitCompletionAnimation = clearSplitCompletionAnimation;
        this.trackSegmentBestDeltaHighlight = trackSegmentBestDeltaHighlight;
        this.startSplitCompletionAnimation = startSplitCompletionAnimation;
        this.resetUiScalePatchState = resetUiScalePatchState;
        this.refreshTimerOverlaySettings = refreshTimerOverlaySettings;
        this.refreshRuntimeUi = refreshRuntimeUi;
        this.showSettingsSaveFailure = showSettingsSaveFailure;
        this.applySettingsToShell = applySettingsToShell;
        this.automationShell = automationShell;
        this.resetRaceProgressReports = resetRaceProgressReports;
        this.queueRaceProgressReports = queueRaceProgressReports;
        this.publishSystemEvent = publishSystemEvent;
    }

    public void Apply(IReadOnlyList<ApplicationEffect> effects)
    {
        executor.Apply(effects, publishSystemEvent, showSettingsSaveFailure);
    }

    private void ApplyPresentation(ApplicationEffect effect)
    {
        switch (effect)
        {
            case StopAllSoundsEffect:
                soundPlayer.StopAll();
                break;
            case PlaySoundEffect play:
                if (!string.IsNullOrWhiteSpace(play.Path))
                {
                    soundPlayer.Play(play.Path);
                }
                break;
            case ToggleMouseClickThroughEffect:
                toggleMouseClickThrough();
                break;
            case ClearOverlayAnimationEffect:
                clearSplitCompletionAnimation();
                overlayAnimations.Clear();
                break;
            case ClearSplitCompletionAnimationEffect:
                clearSplitCompletionAnimation();
                break;
            case TrackSegmentBestDeltaHighlightEffect track:
                trackSegmentBestDeltaHighlight(track.SplitIndex);
                break;
            case StartSplitCompletionAnimationEffect startSplit:
                startSplitCompletionAnimation(startSplit.SplitIndex);
                break;
            case StartCreateWorldAutomationEffect:
                automationShell.StartCreateWorld();
                break;
            case ShowPracticeWorldSelectorEffect:
                automationShell.ShowPracticeWorldSelector();
                break;
            case CancelCreateWorldAutomationEffect:
                automationShell.CancelCreateWorld();
                break;
            case CancelEnterWorldAutomationEffect:
                automationShell.CancelEnterWorld();
                break;
            case ResetUiScalePatchStateEffect:
                resetUiScalePatchState();
                break;
            case ApplySettingsToShellEffect applySettings:
                applySettingsToShell(applySettings.PreviousSettings, applySettings.SplitCount);
                break;
            case RefreshTimerOverlaySettingsEffect:
                refreshTimerOverlaySettings();
                break;
            case RefreshRuntimeUiEffect:
                refreshRuntimeUi();
                break;
            case ResetRaceProgressReportsEffect:
                resetRaceProgressReports();
                break;
            case QueueRaceProgressReportsEffect queueRaceProgress:
                if (queueRaceProgress.RunStarted || queueRaceProgress.RunCompleted)
                    AppLog.Event(LogLevel.Information, "Timer", "timer.run.state", new
                    {
                        queueRaceProgress.RunStarted, queueRaceProgress.RunCompleted
                    });
                queueRaceProgressReports(queueRaceProgress.RunStarted, queueRaceProgress.RunCompleted);
                break;
            default:
                throw new NotSupportedException($"Unsupported application effect {effect.GetType().Name}.");
        }
    }
}
