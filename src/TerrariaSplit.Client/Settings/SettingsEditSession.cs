namespace TerrariaSplit.Client;

/// <summary>Owner-thread state for an open general settings editor, never for a profile switch.</summary>
internal sealed class SettingsEditSession(AppSettings initial)
{
    internal static bool CanSwitch(bool editorOpen, bool inRaceRoom) => !editorOpen && !inRaceRoom;

    internal static OperationResult SwitchRoute(AppSettings current, string id, Func<AppSettings, bool> confirm,
        Func<AppSettings, OperationResult> apply)
    {
        try
        {
            var next = SelectRoute(current, id);
            if (next is null) return OperationResult.Failure("The selected route does not exist.");
            return ReferenceEquals(next, current) || !confirm(next) ? OperationResult.Success() : apply(next);
        }
        catch (Exception exception)
        {
            return OperationResult.Failure("Failed to switch the route.", exception);
        }
    }

    private bool filteringAtLastApply = initial.Automation.AutoCreate.EnableSeedFiltering;
    private readonly Dictionary<string, RouteComparisonData> lastDrafts = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings Prepare(AppSettings draft, AppSettings current)
    {
        var next = AppSettingsCloner.Clone(draft);
        // Race preferences and screen position have separate editors. Neither is
        // an editable field in the general settings dialog.
        next.Race = AppSettingsCloner.CloneRaceSettings(current.Race);
        next.Overlay.WindowPositionX = current.Overlay.WindowPositionX;
        next.Overlay.WindowPositionY = current.Overlay.WindowPositionY;
        if (draft.Automation.AutoCreate.EnableSeedFiltering == filteringAtLastApply)
            next.Automation.AutoCreate.EnableSeedFiltering = current.Automation.AutoCreate.EnableSeedFiltering;

        // The view can remain open across several Apply operations. Use what
        // the editor last submitted, not the original on-disk PB, as its baseline.
        foreach (RoutePreset route in next.Route.Presets)
        {
            if (route.Data is not { } data || !lastDrafts.TryGetValue(route.Id, out var baseline)) continue;
            data.LoadedFingerprint = baseline.LoadedFingerprint;
            data.LoadedComparison = AppSettingsCloner.CloneComparisonSettings(baseline.Comparison);
        }
        return next;
    }

    public void Accept(AppSettings draft)
    {
        filteringAtLastApply = draft.Automation.AutoCreate.EnableSeedFiltering;
        var submitted = AppSettingsCloner.Clone(draft);
        RouteComparisonService.Capture(submitted);
        lastDrafts.Clear();
        foreach (RoutePreset route in submitted.Route.Presets)
        {
            if (route.Data is not { } data) continue;
            data.LoadedFingerprint = RouteComparisonService.Fingerprint(data);
            lastDrafts[route.Id] = data;
        }
    }

    internal static bool RequiresConfirmation(ApplicationController controller, AppSettings next) =>
        controller.ViewState.TimerPhase != SplitTimerPhase.NotStarted &&
        controller.ViewState.DisplayStatuses.Any(status =>
            !status.Definition.IsAttached && !status.IsCompleted && !status.IsSkipped) &&
        SettingsChangePolicy.RequiresRunReset(controller.BaseSettings, next);

    internal static OperationResult SwitchProfile(ISettingsRepository repository, string path,
        Func<AppSettings, bool> confirm, Func<AppSettings, bool> apply)
    {
        if (string.IsNullOrWhiteSpace(path)) return OperationResult.Failure("A settings file must be selected.");
        try
        {
            string selected = Path.Combine(repository.SettingsDirectory, Path.GetFileName(path));
            if (string.Equals(selected, repository.SettingsPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return OperationResult.Success();
            var candidate = repository.ReadCandidate(selected);
            if (!confirm(candidate.Settings)) return OperationResult.Success();
            return repository.TryActivate(candidate, apply)
                ? OperationResult.Success()
                : OperationResult.Failure("The settings change was not applied.");
        }
        catch (Exception exception)
        {
            return OperationResult.Failure("Failed to switch the settings file.", exception);
        }
    }

    internal static AppSettings? SelectRoute(AppSettings current, string id)
    {
        RoutePreset? selected = current.Route.Presets.FirstOrDefault(route =>
            string.Equals(route.Id, id, StringComparison.OrdinalIgnoreCase));
        if (selected is null || string.IsNullOrEmpty(selected.Id)) return null;
        if (string.Equals(current.Route.ActiveRouteId, id, StringComparison.OrdinalIgnoreCase)) return current;
        var next = AppSettingsCloner.Clone(current);
        RouteComparisonService.Capture(next);
        if (!RoutePresetService.Select(next.Route, selected.Name)) return null;
        RouteComparisonService.Select(next);
        return next;
    }
}
