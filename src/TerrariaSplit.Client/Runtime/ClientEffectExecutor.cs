namespace TerrariaSplit.Client;

/// <summary>Executes durable and timer effects in order on the session's owner thread.</summary>
internal sealed class ClientEffectExecutor(
    Func<AppSettings, OperationResult> saveSettings,
    RunFinalizationPersistence finalization,
    Action<RuntimeCommand> submitRuntimeCommand,
    Action<ApplicationEffect> present)
{
    public void Apply(IReadOnlyList<ApplicationEffect> effects, Action<SystemEvent> publish, Action<OperationResult> fail)
    {
        foreach (ApplicationEffect effect in effects)
        {
            switch (effect)
            {
                case SubmitRuntimeCommandEffect submit:
                    RuntimeCommand command = submit.Command;
                    AppLog.Event(LogLevel.Debug, "Timer", "timer.command", new
                    {
                        command.Kind, command.MenuAction, command.SplitIndex, command.Time, definitions = command.Definitions.Count
                    });
                    submitRuntimeCommand(submit.Command);
                    break;
                case SaveSettingsEffect save:
                    OperationResult saved = saveSettings(save.Settings);
                    if (saved.Failed)
                    {
                        fail(saved);
                        break;
                    }
                    AppLog.Event(LogLevel.Information, "Storage", "settings.saved", new { save.Kind });
                    publish(save.Acknowledge());
                    break;
                case ShowPersistenceFailureEffect failure:
                    fail(failure.Result);
                    break;
                case RecordRunStatisticsEffect record:
                    OperationResult recorded = finalization.RecordStatistics(record.Statuses, record.RouteId, record.Route);
                    publish(new RunStatisticsResultSystemEvent(record, recorded.Succeeded));
                    if (recorded.Failed) fail(recorded);
                    break;
                case FinalizePersonalBestEffect finalize:
                    publish(new PersonalBestFinalizationSystemEvent(finalization.FinalizePersonalBest(finalize.Plan)));
                    break;
                default:
                    present(effect);
                    break;
            }
        }
    }
}
