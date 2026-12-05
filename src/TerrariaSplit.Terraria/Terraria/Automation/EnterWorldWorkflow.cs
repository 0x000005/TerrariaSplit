using TerrariaSplit.Terraria.Memory;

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
            OperationResult validation = EnterWorldSaveInstaller.Validate(slot);
            if (validation.Failed)
            {
                AppLog.ForSource().LogInformation(validation.Message);
                return AutomationResult.Failure(
                    validation.Message,
                    $"Enter world automation validation failed: {validation.Message}",
                    validation.Exception);
            }

            WindowActivationResult activation = await windowActivation.ActivateAsync(cancellationToken);
            if (!activation.Succeeded)
            {
                return AutomationResult.Failure(activation.UserMessage, activation.DiagnosticMessage);
            }

            TerrariaMenuProfile menuProfile = await automation.ResolveMenuProfileAsync(cancellationToken);
            if (menuProfile.Kind == TerrariaMenuProfileKind.Modern1458)
                await automation.ConfigureModernMenuAsync(cancellationToken);
            TerrariaMenuGeometry geometry = TerrariaMenuGeometry.From(activation.ClientSize, menuProfile);
            AppLog.ForSource().LogInformation($"Enter world automation using menu profile: {menuProfile.Name}.");
            OperationResult install = await InstallPracticeSaveFilesAsync(slot, cancellationToken);
            if (install.Failed)
            {
                return AutomationResult.Failure(
                    install.Message,
                    $"Enter world automation could not install save files: {install.Message}",
                    install.Exception);
            }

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
            return AutomationResult.Failure(
                "Enter world automation failed.",
                "Enter world automation threw an unhandled exception.",
                ex);
        }
        finally { automation.EndModernMenu(); }
    }

    private async Task<OperationResult> InstallPracticeSaveFilesAsync(
        PracticeWorldSlot slot,
        CancellationToken cancellationToken)
    {
        OperationResult result = OperationResult.Success();
        return await automation.RunStepAsync(
            "install practice save files",
            _ =>
            {
                result = EnterWorldSaveInstaller.Install(slot);
                if (result.Failed)
                {
                    AppLog.ForSource().LogInformation($"Enter world automation could not install save files: {result.Message}");
                    return Task.FromResult(false);
                }

                return Task.FromResult(true);
            },
            cancellationToken)
            ? result
            : result.Failed
                ? result
                : OperationResult.Failure("Could not install practice world save files.");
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
