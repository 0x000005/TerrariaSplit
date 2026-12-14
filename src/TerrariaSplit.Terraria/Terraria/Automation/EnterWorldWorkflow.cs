namespace TerrariaSplit.Terraria.Automation;

internal sealed class EnterWorldWorkflow : IDisposable
{
    private readonly TerrariaAutomationContext automation = new("Enter world");
    private readonly WindowActivationService windowActivation;
    private TimeSpan menuActionDelay = TimeSpan.FromMilliseconds(AppSettingsDefaults.Automation.AutoCreate.MenuActionDelayMilliseconds);

    public EnterWorldWorkflow()
    {
        windowActivation = new WindowActivationService(automation, "Enter world");
    }

    public async Task<AutomationResult> RunAsync(AppSettings settings, PracticeWorldSlot slot, CancellationToken cancellationToken = default)
    {
        automation.BeginRun();
        using var sessionCancellation = automation.LinkSessionCancellation(cancellationToken);
        cancellationToken = sessionCancellation.Token;
        try
        {
            ApplyTiming(settings.Automation.AutoCreate);
            OperationResult validation = PracticeSaveSources.Resolve(slot, out _);
            if (validation.Failed)
            {
                return AutomationResult.InvalidPracticeSlot(validation);
            }

            WindowActivationResult activation = await windowActivation.ActivateAsync(cancellationToken);
            if (!activation.Succeeded)
            {
                return AutomationResult.Failure(activation.UserMessage, activation.DiagnosticMessage);
            }

            TerrariaMenuProfile menuProfile = await automation.ResolveMenuProfileAsync(cancellationToken);
            if (menuProfile.Kind == TerrariaMenuProfileKind.StateDriven)
                await automation.ConfigureModernMenuAsync(cancellationToken);
            TerrariaMenuGeometry geometry = TerrariaMenuGeometry.From(activation.ClientSize, menuProfile);
            AppLog.ForSource().LogInformation($"Enter world automation using menu profile: {menuProfile.Name}.");
            if (automation.ModernMenu is { } modern)
            {
                var workflow = new ModernCreationWorkflow<Memory.TerrariaMenuSnapshot>(modern);
                await workflow.OpenPracticeAsync(token => InstallPracticeSaveFilesAsync(slot, token), cancellationToken);
                return AutomationResult.Success("Practice saves installed; the player selection menu is ready.");
            }

            await InstallPracticeSaveFilesAsync(slot, cancellationToken);
            if (!await automation.ClickAsync("Single Player", geometry, static current => current.MainMenuSinglePlayer(), menuActionDelay, cancellationToken,
                completion: MenuExpectation.Page(TerrariaMenuPage.Main, TerrariaMenuPage.PlayerSelect), button: new(TerrariaMenuButton.SinglePlayer)))
            {
                return AutomationResult.Failure(
                    "Could not open Terraria single player menu.",
                    "Enter world automation failed to click Single Player.");
            }

            return AutomationResult.Success("Enter world automation opened the single player menu.");
        }
        catch (OperationCanceledException)
        {
            return AutomationResult.CancelledByUser("Enter world automation was cancelled.");
        }
        catch (Exception ex)
        {
            return AutomationResult.PracticeFailure(ex);
        }
        finally { automation.EndModernMenu(); }
    }

    private async Task InstallPracticeSaveFilesAsync(
        PracticeWorldSlot slot,
        CancellationToken cancellationToken)
    {
        await automation.RunStepAsync(
            "install practice save files",
            async _ =>
            {
                using var session = await WindowsSaveSession.OpenAsync(automation.Session!, cancellationToken);
                SaveOperationResult installed = await session.Files.InstallPracticeAsync(slot, cancellationToken);
                if (!installed.Succeeded) throw new IOException(installed.Diagnostic);
                return true;
            },
            cancellationToken);
    }

    private void ApplyTiming(AutoCreateWorldSettings settings)
    {
        menuActionDelay = TimeSpan.FromMilliseconds(settings.MenuActionDelayMilliseconds);
        automation.ConfigureTiming(settings);
    }

    public void Dispose()
    {
        automation.EndModernMenu();
    }
}
