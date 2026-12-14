using System.Diagnostics;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Desktop;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Filtering;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

internal static class NativeAutomationScenario
{
    public static async Task RunAutomationAsync(LinuxTerrariaProcessInfo process, string saveDirectory)
    {
        var fixture = new DirectoryInfo(saveDirectory);
        bool freshFullscreen = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_FULLSCREEN") == "1" &&
            fixture.Name.StartsWith("fullscreen-", StringComparison.Ordinal) && Guid.TryParseExact(fixture.Name[11..], "N", out _);
        bool allowed = NativeClientSmoke.LiveWslg
            ? fixture.Name.StartsWith("wslg-", StringComparison.Ordinal) && Guid.TryParseExact(fixture.Name[5..], "N", out _)
            : Environment.GetEnvironmentVariable("DISPLAY") == ":149" && (fixture.Name == "client-saves" || freshFullscreen);
        if (!allowed || fixture.Parent?.FullName != Path.GetFullPath("test/Temp/LinuxObservation"))
            throw new InvalidOperationException("Native automation requires the private :149 client-saves fixture.");
        var observer = new LinuxMenuObserver(process);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            try { if (observer.Read() is { Page: TerrariaMenuPage.Main, Ready: true }) break; }
            catch (InvalidDataException) { }
            await Task.Delay(100, timeout.Token);
        }
        bool combined = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_COMBINED") == "1";
        bool installed = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_INSTALLED") == "1";
        bool filtered = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_FILTER") == "1";
        bool skip = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_SKIP") == "1";
        string? zenithStage = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_ZENITH");
        if (zenithStage is not null && !AutoCreateZenithStarCatchStage.All.Contains(zenithStage))
            throw new InvalidOperationException("Select an actual Zenith stop stage.");
        string secrets = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_SECRETS") ?? "";
        if (new[] { combined, installed, filtered, skip, zenithStage != null, secrets.Length > 0 }.Count(value => value) > 1)
            throw new InvalidOperationException("Run each native automation scenario independently.");
        NativeMenuFilterProbe? filterProbe = filtered ? new NativeMenuFilterProbe() : null;
        var creator = new LinuxForegroundWorldCreator(filterProbe);
        var settings = new AutoCreateWorldSettings
        {
            EnableSeedFiltering = filtered,
            EnablePyramidFilter = false,
            RequireCrimsonBetweenDungeonAndSpawn = false,
            JungleRouteDepth = AutoCreateJungleRouteDepth.None,
            HookGemMask = 0,
            ResourceFilterLifeCrystalMinimum = filtered ? 1 : 0,
            PlayerName = combined ? "原生测试" : installed ? "Installed Smoke" : "Native Smoke",
            PlayerTemplateCode = combined ? "{\"hairStyle\":0,\"clothingStyle\":0,\"hairColor\":\"#123456\",\"eyeColor\":\"#654321\"}" : "",
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = filtered ? AutoCreateWorldEvil.Random : AutoCreateWorldEvil.Corruption,
            FixedSeed = filtered || skip ? "" : "123456789",
            SkipAdvancedSeedMenu = skip,
            SecretSeeds = secrets,
            SpecialSeeds = zenithStage != null ? AutoCreateSpecialWorldSeed.Zenith : combined ? AutoCreateSpecialWorldSeed.Drunk : "",
            EnableZenithStarCatch = zenithStage != null,
            ZenithStarCatchStopStage = zenithStage ?? AutoCreateZenithStarCatchStage.Default
        };
        Console.WriteLine($"AUTOMATION: skip={skip}; zenithStage={zenithStage}; secretLength={secrets.Length}");
        bool prepared = false;
        bool hotkey = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_HOTKEY") == "1";
        using var desktop = hotkey ? LinuxDesktopIntegration.Create(action => action()) : null;
        bool held = false;
        void SetF7(bool down)
        {
            using var command = Process.Start(new ProcessStartInfo("xdotool", down ? "keydown F7" : "keyup F7")
                { UseShellExecute = false }) ?? throw new InvalidOperationException("Could not run xdotool.");
            if (!command.WaitForExit(2000) || command.ExitCode != 0)
                throw new InvalidOperationException("Failed to send the isolated test hotkey.");
            held = down;
        }
        async Task PrepareIsolatedSavesAsync(CancellationToken token)
        {
            if (held)
            {
                SetF7(false);
                Console.WriteLine("AUTOMATION: released the real F7 grab during main-menu save preparation.");
            }
            var saves = GameSaveSession.Open(process);
            if (saves.SaveRoot != Path.GetFullPath(saveDirectory))
                throw new InvalidOperationException("The bound game save root does not match the isolated fixture.");
            var preparation = await saves.PrepareAsync(true, token);
            if (!preparation.Succeeded) throw new IOException(preparation.Diagnostic);
            prepared = true;
            Console.WriteLine("AUTOMATION: live save root, Players and Worlds identities verified before preparation.");
        }
        LinuxForegroundWorldCreationResult result;
        var worldsDirectory = Path.Combine(saveDirectory, "Worlds");
        string[] existingWorlds = Directory.Exists(worldsDirectory) ? Directory.GetFiles(worldsDirectory, "*.wld") : [];
        if (installed)
        {
            string existingWorld = Directory.GetFiles(Path.Combine(saveDirectory, "Worlds"), "*.wld").Order(StringComparer.Ordinal).FirstOrDefault()
                ?? throw new InvalidOperationException("The isolated installed-world scenario requires an existing fixture world.");
            result = await creator.PrepareInstalledWorldAsync(process, settings, async token =>
            {
                if (observer.Read() is not { Page: TerrariaMenuPage.Main, Ready: true })
                    throw new InvalidOperationException("World installation callback ran outside the verified main menu.");
                await PrepareIsolatedSavesAsync(token);
                Console.WriteLine("AUTOMATION: verified main-menu installation callback for an existing isolated world.");
                return existingWorld;
            }, false, timeout.Token);
            if (result.Succeeded && result.WorldPath != existingWorld) throw new InvalidOperationException("Installed-world selection changed the requested exact path.");
        }
        else
        {
            try
            {
                if (desktop is not null)
                {
                    var binding = AppSettingsDefaults.Create();
                    binding.Hotkeys.CreateWorldKey = "F7";
                    var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    desktop.HotkeyPressed += action => { if (action == HotkeyAction.CreateWorld) pressed.TrySetResult(); };
                    if (desktop.RegisterConfiguredHotkeys(binding).Count != 0)
                        throw new InvalidOperationException("Could not register the isolated F7 hotkey.");
                    if (NativeClientSmoke.LiveWslg)
                    {
                        try { await LinuxForegroundWindowActivation.ActivateAsync(process, timeout.Token); }
                        catch (InvalidOperationException error)
                        {
                            Console.WriteLine("WSLg: waiting for manual activation: " + error.Message);
                        }
                        var wait = Stopwatch.StartNew();
                        while (true)
                        {
                            using var focus = new X11ForegroundInput(process);
                            if (focus.TryGetForeground(out var window, out string reason))
                            {
                                Console.WriteLine($"WSLg: focused {window}");
                                break;
                            }
                            if (wait.Elapsed >= TimeSpan.FromSeconds(55)) throw new TimeoutException("Waiting for WSLg game focus: " + reason);
                            await Task.Delay(200, timeout.Token);
                        }
                    }
                    else
                    {
                        using var pointer = new X11ForegroundInput(process);
                        var screen = observer.Read().Screen;
                        if (!pointer.TryPositionClient(new(screen.Width / 2, screen.Height / 2), screen, out var detail))
                            throw new InvalidOperationException(detail);
                    }
                    SetF7(true);
                    await pressed.Task.WaitAsync(TimeSpan.FromSeconds(2), timeout.Token);
                }
                result = await creator.CreateAsync(process, settings, false, timeout.Token, PrepareIsolatedSavesAsync);
            }
            finally { if (held) SetF7(false); }
        }
        if (!result.Succeeded || !prepared) throw new InvalidOperationException("Native creation failed: " + (result.Fault?.ToReport() ?? result.Diagnostic));
        if (!skip && !installed)
        {
            if (result.WorldPath is not null)
                throw new InvalidOperationException("Ordinary automation waited for a saved world.");
            // Only the smoke test needs to wait for a save to exercise subsequent entry.
            while (true)
            {
                await Task.Delay(100, timeout.Token);
                try
                {
                    if (observer.Read() is not { Page: TerrariaMenuPage.WorldSelect, Ready: true } list) continue;
                    var added = observer.ReadFilePaths(list, players: false).Except(existingWorlds, StringComparer.Ordinal).ToArray();
                    if (added.Length == 0) continue;
                    result = result with { WorldPath = added.Single() };
                    break;
                }
                catch (InvalidDataException) { }
            }
        }
        if (filterProbe is not null)
        {
            if (filterProbe.Calls < 2 || !filterProbe.SawNativeRejection || filterProbe.AcceptedCandidate is not { } accepted ||
                accepted.SeedText == filterProbe.RejectedSeed)
                throw new InvalidOperationException("The menu filter did not observe distinct real native rejected/accepted candidates.");
            if (!TerrariaSplit.Terraria.Automation.TerrariaWorldFileMetadataReader.TryRead(result.WorldPath!, out TerrariaWorldSeedMetadata saved, out string error) || saved != accepted)
                throw new InvalidOperationException("The saved world differs from the accepted native candidate: " + error);
            Console.WriteLine("AUTOMATION: real random button/native .so rejection/retry/acceptance and saved seed/options equality verified.");
        }
        if (!result.PlayerPath!.StartsWith(Path.GetFullPath(saveDirectory) + "/Players/", StringComparison.Ordinal) ||
            !result.WorldPath!.StartsWith(Path.GetFullPath(saveDirectory) + "/Worlds/", StringComparison.Ordinal))
            throw new InvalidOperationException("Created save paths escaped the isolated fixture.");
        if (skip)
        {
            LinuxMenuSnapshot hovered = observer.Read();
            LinuxMenuButton seed = observer.Locate(hovered, "DisplayWorldSeed", filePath: result.WorldPath);
            if (hovered.Page != TerrariaMenuPage.WorldSelect || seed.Element == 0 ||
                !hovered.Pointer.Matches(seed.Point, seed.Element, () => observer.HoverMatches(hovered, seed.Element)))
                throw new InvalidOperationException("Created world seed hover was not acknowledged.");
            Console.WriteLine("AUTOMATION: skipped advanced seeds; exact-path seed hover verified.");
        }
        result = await creator.EnterWorldAsync(process, result.PlayerPath, result.WorldPath, timeout.Token);
        if (!result.Succeeded || !result.EnteredWorld) throw new InvalidOperationException("Native exact-path world entry failed: " + result.Diagnostic);
        Console.WriteLine("AUTOMATION: exact-path player/world entry verified.");
    }
}

internal sealed class NativeMenuFilterProbe : ILinuxWorldSeedFilter
{
    private readonly LinuxWorldSeedFilter native;
    private readonly int rejectionCount;
    public int Calls { get; private set; }
    public bool SawNativeRejection { get; private set; }
    public string? RejectedSeed { get; private set; }
    private bool? selectedCrimson;
    public TerrariaWorldSeedMetadata? AcceptedCandidate { get; private set; }

    public NativeMenuFilterProbe()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("TERRARIA_SPLIT_NATIVE_REJECTIONS") ?? "1", out rejectionCount) ||
            rejectionCount is < 1 or > 100)
            throw new InvalidOperationException("Set TERRARIA_SPLIT_NATIVE_REJECTIONS to a number between 1 and 100.");
        string library = Environment.GetEnvironmentVariable("TERRARIA_WORLD_FILTER")
            ?? throw new InvalidOperationException("The native menu filtering fixture requires TERRARIA_WORLD_FILTER to name the actual ABI8 .so.");
        if (!File.Exists(library)) throw new FileNotFoundException("The real native menu filter is missing.", library);
        native = new LinuxWorldSeedFilter(library);
        Console.WriteLine("NATIVE_FILTER_LIBRARY " + Path.GetFullPath(library));
    }

    public async Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata,
        string serverVersion, CancellationToken token)
    {
        Calls++;
        selectedCrimson ??= metadata.HasCrimson;
        if (selectedCrimson != metadata.HasCrimson)
            throw new InvalidOperationException("Random evil changed between candidates in one foreground search.");
        if (Calls > rejectionCount + 5) throw new InvalidOperationException("The native filter did not accept any of five low-threshold candidates.");
        AutoCreateWorldSettings request = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
        // Two real native policies make the menu retry deterministic; no decision is invented.
        request.TreeScoreMinimum = Calls <= rejectionCount ? int.MaxValue : 0;
        LinuxSeedFilterResult result = await native.EvaluateAsync(request, metadata, serverVersion, token);
        Console.WriteLine($"NATIVE_FILTER_CANDIDATE call={Calls}; seed={metadata.SeedText}; crimson={metadata.HasCrimson}; treeMinimum={request.TreeScoreMinimum}; lifeCrystalMinimum={request.ResourceFilterLifeCrystalMinimum}; available={result.Available}; accepted={result.Accepted}; diagnostic={result.Diagnostic}");
        if (!result.Available) throw new InvalidOperationException("The real native menu filter was unavailable: " + result.Diagnostic);
        if (Calls <= rejectionCount)
        {
            if (result.Accepted) throw new InvalidOperationException("The unreachable tree threshold was unexpectedly accepted by the actual .so.");
            SawNativeRejection = true;
            RejectedSeed = metadata.SeedText;
        }
        if (result.Accepted) AcceptedCandidate = metadata;
        return result;
    }
}
