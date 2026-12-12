using System.Drawing;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class CreateWorldWorkflow : IDisposable
{
    private readonly TerrariaSavePreparation savePreparation = new();
    private readonly TerrariaAutomationContext automation = new("Create world");
    private readonly WindowActivationService windowActivation;
    private readonly ZenithStarCatchAutomation zenithStarCatchAutomation;
    private readonly WorldPoolInstallWorkflow worldPoolInstallWorkflow;
    private readonly LegacyWorldCreationMenu menuDriver;

    public CreateWorldWorkflow(WorldPoolFillService? worldPool = null)
    {
        windowActivation = new WindowActivationService(automation, "Create world");
        zenithStarCatchAutomation = new ZenithStarCatchAutomation(automation);
        worldPoolInstallWorkflow = new WorldPoolInstallWorkflow(worldPool);
        menuDriver = new LegacyWorldCreationMenu(savePreparation, automation);
    }

    public Task<AutomationResult> RunAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync(AppSettingsDefaults.Create(), cancellationToken);
    }

    public async Task<AutomationResult> RunAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return AutomationResult.CancelledByUser();
        if (!PlayerAppearanceTemplate.TryParse(settings.Automation.AutoCreate.PlayerTemplateCode, out var template))
            return AutomationResult.Failure(PlayerAppearanceTemplate.InvalidMessage,
                "Automation.AutoCreate.PlayerTemplateCode is not a valid Terraria appearance template.",
                failureCode: PlayerAppearanceTemplate.FailureCode, stage: "validate player template");

        automation.BeginRun();
        using var sessionCancellation = automation.LinkSessionCancellation(cancellationToken);
        cancellationToken = sessionCancellation.Token;
        menuDriver.ClearFailure();
        try
        {
            AutoCreateWorldSettings autoCreate = settings.Automation.AutoCreate;
            ApplyTiming(autoCreate);
            TerrariaMenuProfile menuProfile = await automation.ResolveMenuProfileAsync(cancellationToken);
            bool modernMenus = menuProfile.Kind == TerrariaMenuProfileKind.StateDriven;
            if (modernMenus) automation.Window.WindowActivationDelayMilliseconds = 0;
            CreateWorldActivationStep activation = await ActivateTerrariaAsync(cancellationToken);
            if (!activation.Succeeded)
            {
                return AutomationResult.Failure(
                    "Could not activate the Terraria window.",
                    $"Create world automation could not activate Terraria window. {automation.LastFailureDiagnostic}");
            }

            TerrariaMenuGeometry geometry = TerrariaMenuGeometry.From(activation.ClientSize, menuProfile);
            AppLog.ForSource().LogInformation($"Create world automation using menu profile: {menuProfile.Name}.");
            if (modernMenus) await automation.ConfigureModernMenuAsync(cancellationToken);

            // Keep the same verified save binding for cleanup and pooled-world installation.
            CreateWorldCleanupStep cleanupStep = default;
            WorldPoolInstallResult poolInstall = WorldPoolInstallResult.NotInstalled();
            string worldGenSignature = WorldPoolSignature.From(settings, menuProfile.GameVersion);
            async Task<string?> PrepareAsync(CancellationToken token)
            {
                using var session = await WindowsSaveSession.OpenAsync(automation.Session!, token);
                savePreparation.SaveRoot = session.Files.SaveRoot;
                cleanupStep = await RunSaveCleanupAsync(autoCreate, session.Files, token);
                if (!cleanupStep.Succeeded) throw new IOException("Could not prepare Terraria save files.");
                poolInstall = await InstallPooledWorldAsync(autoCreate, worldGenSignature, session.Files, token);
                if (!poolInstall.Succeeded) throw new IOException(poolInstall.DiagnosticMessage);
                return poolInstall.InstalledPath;
            }
            if (automation.ModernMenu is { } modern)
            {
                using var evaluator = new WorldSeedFilterEvaluator();
                var judge = TerrariaSplit.Compatibility.TerrariaResourceJudgeBuilds.ForGameVersion(menuProfile.GameVersion);
                var workflow = new ModernCreationWorkflow<Memory.TerrariaMenuSnapshot>(modern);
                var files = await workflow.RunAsync(autoCreate, template, PrepareAsync,
                    (options, seed, token) => evaluator.EvaluateAsync(options, seed, judge.Version, token),
                    token => zenithStarCatchAutomation.RunAsync(autoCreate, token), cancellationToken);
                await HoverWorldSeedAsync(files.WorldPath, cancellationToken);
                return AutomationResult.Success("World creation completed.");
            }

            await PrepareAsync(cancellationToken);
            if (!await menuDriver.CreatePlayerAndOpenWorldSelectAsync(autoCreate, template, geometry, cleanupStep.Cleanup, cancellationToken))
            {
                return menuDriver.BuildFailure(
                    "Could not create or select the Terraria player.",
                    "Create world automation failed before world selection.");
            }

            if (poolInstall.InstalledWorld is WorldPoolItem installedWorld)
            {
                AppLog.ForSource().LogInformation(
                    $"Create world automation installed pooled world {installedWorld.WorldFileName}; " +
                    "stopped at world select.");
                return AutomationResult.Success(
                    $"Create world automation installed pooled world {installedWorld.WorldFileName}.");
            }

            return await CreateWorldAsync(autoCreate, geometry, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return AutomationResult.CancelledByUser("Create world automation was cancelled.");
        }
        catch (Exception ex)
        {
            return AutomationResult.WorldFailure(ex);
        }
        finally { automation.EndModernMenu(); }
    }

    private async Task<CreateWorldActivationStep> ActivateTerrariaAsync(CancellationToken cancellationToken)
    {
        WindowActivationResult activation = await windowActivation.ActivateAsync(cancellationToken);
        return new CreateWorldActivationStep(activation.Succeeded, activation.ClientSize);
    }

    private async Task<CreateWorldCleanupStep> RunSaveCleanupAsync(
        AutoCreateWorldSettings settings,
        GameSaveFiles files,
        CancellationToken cancellationToken)
    {
        TerrariaSaveCleanupResult cleanup = default;
        bool succeeded = await automation.RunStepAsync(
            settings.PreserveExistingSaves ? "save inventory snapshot" : "save cleanup",
            _ =>
            {
                SaveInventory inventory = files.ReadInventory();
                SaveOperationResult result = files.Prepare(settings.PreserveExistingSaves, cancellationToken);
                if (!result.Succeeded) throw new IOException(result.Diagnostic);
                cleanup = new TerrariaSaveCleanupResult(files.SaveRoot, result.BackupDirectory ?? string.Empty,
                    inventory.FavoritePlayers, inventory.FavoriteWorlds, result.MovedPlayers, result.MovedWorlds);
                return Task.FromResult(true);
            },
            cancellationToken);
        return new CreateWorldCleanupStep(succeeded, cleanup);
    }

    private async Task<WorldPoolInstallResult> InstallPooledWorldAsync(
        AutoCreateWorldSettings settings,
        string worldGenSignature,
        GameSaveFiles files,
        CancellationToken cancellationToken)
    {
        WorldPoolInstallResult installStep = WorldPoolInstallResult.NotInstalled();
        bool succeeded = await automation.RunStepAsync(
            "install pooled world",
            _ =>
            {
                installStep = worldPoolInstallWorkflow.TryInstall(settings, worldGenSignature, files, cancellationToken);
                return Task.FromResult(installStep.Succeeded);
            },
            cancellationToken);
        return succeeded
            ? installStep
            : WorldPoolInstallResult.Failed(
                installStep.UserMessage,
                installStep.DiagnosticMessage);
    }

    private async Task<AutomationResult> CreateWorldAsync(
        AutoCreateWorldSettings settings,
        TerrariaMenuGeometry geometry,
        CancellationToken cancellationToken)
    {
        automation.ThrowIfCancellationRequested(cancellationToken);
        if (!await menuDriver.CreateWorldAsync(settings, geometry, cancellationToken))
        {
            return menuDriver.BuildFailure(
                "Could not create the Terraria world.",
                "Create world automation failed while configuring or creating the world.");
        }

        AppLog.ForSource().LogInformation(
            $"Create world automation entered post-click stage; " +
            $"zenith={settings.EnableZenithStarCatch}, cheats={settings.EnableSeedFiltering}.");
        await zenithStarCatchAutomation.RunAsync(settings, cancellationToken);
        return AutomationResult.Success("Create world automation completed.");
    }

    private async Task HoverWorldSeedAsync(string? worldPath, CancellationToken cancellationToken)
    {
        if (automation.ModernMenu is not { } modern) return;
        try
        {
            await modern.HoverWorldSeedAsync(worldPath, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.ForSource().LogWarning(ex, "Create world automation could not hover the world seed button; the world was already created or installed.");
        }
    }

    private void ApplyTiming(AutoCreateWorldSettings settings)
    {
        automation.ConfigureTiming(settings);
        menuDriver.ConfigureTiming(settings);
    }

    public void Dispose()
    {
        automation.EndModernMenu();
    }
}

internal readonly record struct CreateWorldActivationStep(bool Succeeded, Size ClientSize);

internal readonly record struct CreateWorldCleanupStep(bool Succeeded, TerrariaSaveCleanupResult Cleanup);
