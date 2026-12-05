using System.Drawing;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Race.Determinism;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.Memory;
using TerrariaSplit.Terraria.WorldGeneration;
using TerrariaSplit.Terraria.WorldGeneration.Simulation;
using TerrariaSplit.MemoryBridge.Payload;

namespace TerrariaSplit.Tests;

internal static class TerrariaIntegrationTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("pyramid seed pre-screen records the opening-side tunnel top", TestSuite.Core, PyramidTunnelTopMeasurement, timeoutSeconds: 30);
        yield return TestCase.Sync("pyramid coin piles require valid support and world-file frames count only their left half", TestSuite.Core, PyramidCoinPileMeasurement);
        yield return TestCase.Sync("pyramid pre-screen ignores depth and counts only gold coin piles", TestSuite.Core, PyramidRequirementThresholds);
        yield return TestCase.Sync("diagnostic world scanner measures the opening-side surface distance", TestSuite.Core, PyramidWorldScannerDepth);
        yield return TestCase.Async("native jungle seed judge preserves protocol and returns seed-only analysis", TestSuite.Native, JungleSeedJudgeNativeJourney, timeoutSeconds: 90);
        yield return TestCase.Async("native pyramid filters distinguish sandstorm bottle from flying carpet", TestSuite.Native, PyramidItemIdentity, timeoutSeconds: 90);
        yield return TestCase.Sync("resource judge ABI8 rejects legacy and incomplete protocol payloads", TestSuite.Core, ResourceJudgeProtocolV2);
        yield return TestCase.Sync("resource judge scales world-size thresholds and disables Crimson in Corruption", TestSuite.Core, ResourceJudgeWorldSizes);
        yield return TestCase.Async("native resource judge ABI8 accepts every world size and evil", TestSuite.Native, ResourceJudgeNativeWorldSizes, timeoutSeconds: 180);
        yield return TestCase.Sync("resource judge validates early reject metadata", TestSuite.Core, ResourceJudgeSkyProtocol);
        yield return TestCase.Sync("resource judge sizes single-world budgets by available physical cores", TestSuite.Core, ResourceJudgePhysicalCoreBudget);
        yield return TestCase.Async("resource judge forwards its reserved thread budget", TestSuite.Core, ResourceJudgeForwardsBudget);
        yield return TestCase.Async("resource judge releases partial thread budgets and charges one slot for single threading", TestSuite.Core, ResourceJudgeThreadBudget);
        yield return TestCase.Async("resource judge combines enabled filters into one generation request", TestSuite.Core, ResourceJudgeSingleGeneration);
        yield return TestCase.Async("item distance filters preserve settings and enforce inclusive horizontal limits in ordinary and Race filtering", TestSuite.Core, ItemDistanceFiltering);
        yield return TestCase.Async("resource judge selects requested prefixes and freezes pyramid measurements", TestSuite.Native, ResourceJudgePrefixes, timeoutSeconds: 90);
        yield return TestCase.Async("resource judge model decisions do not count as candidate failures", TestSuite.Core, ResourceJudgeDecisionPolicy);
        yield return TestCase.Async("world seed filter skips a seed when the native call times out", TestSuite.Native, WorldSeedFilterTimeoutJourney, timeoutSeconds: 10);
        yield return TestCase.Async("native jungle seed judge applies its timeout while waiting for a call slot", TestSuite.Core, JungleSeedJudgeGateTimeoutJourney, timeoutSeconds: 10);
        yield return TestCase.Sync("world seed filter skips candidate-local native failures", TestSuite.Core, WorldSeedFilterCandidateFailureClassification);
        yield return TestCase.Async("world seed filter classifies native generation failures as candidate failures", TestSuite.Core, WorldSeedFilterGenerationFailureJourney);
        yield return TestCase.Async("UI seed filtering skips candidate failures and stops after three consecutive failures", TestSuite.Core, UiSeedCandidateFailureJourney, timeoutSeconds: 10);
        yield return TestCase.Async("pyramid generation failure preserves diagnostics and skips candidates", TestSuite.Core, PyramidBoundaryFailureJourney, timeoutSeconds: 30);
        yield return TestCase.Async("world seed filter consumes native route decisions without treating an ordinary miss as generation failure", TestSuite.Native, WorldSeedFilterPartialRouteJourney, timeoutSeconds: 30);
        yield return TestCase.Sync("race seed filter concurrency uses eighty percent of processors", TestSuite.Core, RaceSeedFilterConcurrency);
        yield return TestCase.Async("background seed filtering uses rounded-up twenty percent concurrency and single-threaded DLL calls", TestSuite.Core, BackgroundSeedFiltering);
        yield return TestCase.Async("random evil filters preserve each candidate evil through generation without enabling dormant Crimson filters", TestSuite.Core, RandomEvilFiltering);
        yield return TestCase.Sync("world pool consumption never removes the installed world copy", TestSuite.Flow, WorldPoolCopyLifecycle);
        yield return TestCase.Sync("race seed filtering skips isolated candidate failures and preserves the failure circuit", TestSuite.Core, RaceSeedCandidateFailureBatch);
        yield return TestCase.Async("race seed filter evaluates candidate seeds as one parallel batch", TestSuite.Native, RaceSeedFilterBatchJourney, timeoutSeconds: 15);
        yield return TestCase.Async("UI seed pre-screen restarts after an empty batch or RNG drift without seed writeback", TestSuite.Flow, UiSeedBatchReplanJourney, timeoutSeconds: 30);
        yield return TestCase.Async("race world upload validates, hashes, deduplicates, locates and deletes a Terraria world", TestSuite.Flow, WorldFileTransferJourney);
        yield return TestCase.Sync("world automation settings normalize incompatible options and secret seed lists", TestSuite.Core, WorldSettingsNormalization);
        yield return TestCase.Sync("Terraria 1.4.5.8 created-player selection follows favorite and LastPlayed ordering", TestSuite.Core, CreatedPlayerSelectionOrdering);
        yield return TestCase.Sync("Terraria 1.4.5.8 menu geometry mirrors source layout at multiple client sizes", TestSuite.Core, Terraria1458MenuGeometry);
        yield return TestCase.Sync("Terraria 1.4.5.8 seed inputs separate secret bootstrap text from fixed seed", TestSuite.Core, Terraria1458SeedInputs);
        yield return TestCase.Sync("biome facts read all required zone bytes in one memory operation", TestSuite.Core, BiomeZoneBatchRead);
        yield return TestCase.Async("window coordinate transform round-trips logical and physical client centers", TestSuite.Windows, WindowCoordinateTransform);
        yield return TestCase.Sync("exclusive fullscreen automation uses the active client coordinate space", TestSuite.Core, FullscreenAutomationCoordinateSpace);
        yield return TestCase.Sync("window activation skips foreground requests and polls at 100ms within 2000ms", TestSuite.Core, ForegroundActivationWait);
        yield return TestCase.Sync("race UI reflection targets compatible runtime fields and preserves deferred failures", TestSuite.Core, RaceUiRuntimeSafety);
        yield return TestCase.Sync("item catalog identifiers remain stable while Race accepts only the current world-file version", TestSuite.Core, Terraria1458CompatibilityCatalog);
    }

    private static void Terraria1458CompatibilityCatalog()
    {
        Check.Equal(6195, SplitFactKeys.MaxItemId);
        Check.Equal("八音盒（彩虹巨石）", TerrariaItemCatalog.ById[6145].ChineseName);
        Check.Equal("八音盒（寂静）", TerrariaItemCatalog.ById[6146].ChineseName);
        Check.Equal("Trusty Foxparks", TerrariaItemCatalog.ById[6149].DisplayName);
        Check.Equal("GiantTiki", TerrariaItemCatalog.ById[6147].InternalName);
        Check.Equal("OldStyleParkourBookInactive", TerrariaItemCatalog.ById[6195].InternalName);
        Check.True(TerrariaItemCatalog.IsDeprecated(6143));
        Check.True(TerrariaItemCatalog.IsDeprecated(6160));
        Check.True(TerrariaItemCatalog.IsDeprecated(6170));
        Check.True(TerrariaItemCatalog.IsDeprecated(6171));
        Check.False(SplitCatalog.TryGetTarget("item:6143", out _));
        Check.False(SplitCatalog.TryGetTarget("item:6160", out _));
        Check.True(SplitCatalog.TryGetTarget("item:6195", out SplitTargetDefinition newestItem));
        Check.Equal("Guide to Old World Parkour (Inactive)", newestItem.DisplayName);
        Check.False(SplitCatalog.TryGetTarget("item:6196", out _));
        Check.Equal("Jack O' Lantern Launcher", TerrariaItemCatalog.ById[1784].DisplayName);
        Check.Equal("Jack O' Lantern Mask", TerrariaItemCatalog.ById[1857].DisplayName);

        byte[] currentWorld = CreateMinimalWorld();
        using var currentStream = new MemoryStream(currentWorld, writable: false);
        Check.True(RaceWorldFileValidator.TryValidateWorldStream(currentStream, out _));

        foreach (int obsoleteVersion in new[] { 319, 326 })
        {
            byte[] obsoleteWorld = (byte[])currentWorld.Clone();
            BitConverter.GetBytes(obsoleteVersion).CopyTo(obsoleteWorld, 0);
            using var obsoleteStream = new MemoryStream(obsoleteWorld, writable: false);
            Check.False(RaceWorldFileValidator.TryValidateWorldStream(obsoleteStream, out string detail));
            Check.True(detail.Contains(obsoleteVersion.ToString(), StringComparison.Ordinal));
        }
    }

    private static void BiomeZoneBatchRead()
    {
        const string jungleFact = "biome:jungle:active";
        IntPtr playerAddress = new(1_000);
        var layout = new TerrariaBiomeMemoryLayout(
            IntPtr.Zero,
            IntPtr.Zero,
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["zone1"] = 10,
                ["zone2"] = 11,
                ["zone3"] = 12,
                ["zone4"] = 13,
                ["zone5"] = 14
            },
            ManagedArrayLengthOffset: 0,
            ManagedArrayFirstElementOffset: 0,
            ObjectReferenceSize: 4);
        var context = new TerrariaMemoryContext(
            BossLayout: null,
            playerAddress,
            ItemLayout: null,
            NpcLayout: null,
            layout,
            Is64Bit: false);
        var memory = new RecordingMemoryReader(
            IntPtr.Add(playerAddress, 10),
            [(byte)(1 << 4), 0, (byte)(1 << 1)]);

        TerrariaFactReadPlan readPlan = TerrariaFactReadPlan.FromObservedFactKeys([jungleFact]);
        TerrariaGameFacts facts = new BiomeFactProvider().Read(memory, context, readPlan);

        Check.Equal(true, facts.Get(jungleFact).AsBoolean());
        Check.Equal(1, memory.ReadBytesCallCount);
        Check.Equal(IntPtr.Add(playerAddress, 10), memory.LastReadAddress);
        Check.Equal(3, memory.LastReadCount);
    }

    private static void CreatedPlayerSelectionOrdering()
    {
        DateTime now = DateTime.UtcNow;
        TerrariaPlayerSelectionEntry[] players =
        [
            new("favorite-old.plr", "Favorite Old", true, now.AddDays(-10)),
            new("existing-newer-file.plr", "Existing", false, now.AddMinutes(1)),
            new("created.plr", "Created", false, now),
            new("favorite-new.plr", "Favorite New", true, now)
        ];

        int index = TerrariaPlayerSelectionIndexResolver.ResolveCreatedPlayerIndex(
            TerrariaMenuProfile.Modern1458,
            players,
            "created.plr",
            fallbackIndex: 0);

        Check.Equal(2, index);
    }

    private static void Terraria1458MenuGeometry()
    {
        TerrariaMenuGeometry compact = TerrariaMenuGeometry.From(
            new Size(800, 626),
            TerrariaMenuProfile.Modern1458,
            mainMenuUpscaleDisabled: false);

        Check.Equal(1f, compact.Scale);
        Check.Equal(new Point(182, 296), compact.CharacterInfoCategoryButton());
        Check.Equal(new Point(230, 296), compact.CharacterClothingCategoryButton());
        Check.Equal(new Point(254, 392), compact.PlayerDifficultyButton(AutoCreatePlayerDifficulty.Journey));
        Check.Equal(new Point(254, 419), compact.PlayerDifficultyButton(AutoCreatePlayerDifficulty.Softcore));
        Check.Equal(new Point(254, 446), compact.PlayerDifficultyButton(AutoCreatePlayerDifficulty.Mediumcore));
        Check.Equal(new Point(254, 473), compact.PlayerDifficultyButton(AutoCreatePlayerDifficulty.Hardcore));

        Check.Equal(new Point(236, 321), compact.WorldSizeButton(AutoCreateWorldSize.Small));
        Check.Equal(new Point(400, 321), compact.WorldSizeButton(AutoCreateWorldSize.Medium));
        Check.Equal(new Point(564, 321), compact.WorldSizeButton(AutoCreateWorldSize.Large));
        Check.Equal(new Point(218, 369), compact.WorldDifficultyButton(AutoCreateWorldDifficulty.Journey));
        Check.Equal(new Point(340, 369), compact.WorldDifficultyButton(AutoCreateWorldDifficulty.Classic));
        Check.Equal(new Point(460, 369), compact.WorldDifficultyButton(AutoCreateWorldDifficulty.Expert));
        Check.Equal(new Point(582, 369), compact.WorldDifficultyButton(AutoCreateWorldDifficulty.Master));
        Check.Equal(new Point(236, 417), compact.WorldEvilButton(AutoCreateWorldEvil.Random));
        Check.Equal(new Point(400, 417), compact.WorldEvilButton(AutoCreateWorldEvil.Corruption));
        Check.Equal(new Point(564, 417), compact.WorldEvilButton(AutoCreateWorldEvil.Crimson));

        Check.Equal(new Point(378, 274), compact.WorldSeedFieldButton());
        Check.Equal(new Point(422, 230), compact.AdvancedSeedTextButton());
        Check.Equal(new Point(586, 287), compact.AdvancedSpecialSeedButton(AutoCreateSpecialWorldSeed.ForTheWorthy));
        Check.Equal(new Point(214, 354), compact.AdvancedSpecialSeedButton(AutoCreateSpecialWorldSeed.NoTraps));
        Check.Equal(new Point(113, 311), compact.PlayerPlayButton(0));
        Check.Equal(new Point(530, 534), compact.CreatePlayerButton());
        Check.Equal(new Point(400, 534), compact.WorldAdvancedApplyButton());

        TerrariaMenuGeometry shortWindow = TerrariaMenuGeometry.From(
            new Size(800, 500),
            TerrariaMenuProfile.Modern1458,
            mainMenuUpscaleDisabled: false);
        Check.Equal(new Point(400, 434), shortWindow.WorldAdvancedApplyButton());

        TerrariaMenuGeometry highResolution = TerrariaMenuGeometry.From(
            new Size(1920, 1080),
            TerrariaMenuProfile.Modern1458,
            mainMenuUpscaleDisabled: false);
        Check.Equal(1.2f, highResolution.Scale);
        Check.Equal(new Point(960, 294), highResolution.MainMenuSinglePlayer());
        Check.Equal(new Point(1116, 641), highResolution.CreatePlayerButton());
        Check.Equal(new Point(763, 385), highResolution.WorldSizeButton(AutoCreateWorldSize.Small));
        Check.Equal(new Point(1161, 996), highResolution.SelectMenuNewButton());

        TerrariaMenuGeometry unscaledHighResolution = TerrariaMenuGeometry.From(
            new Size(1920, 1080),
            TerrariaMenuProfile.Modern1458,
            mainMenuUpscaleDisabled: true);
        Check.Equal(1f, unscaledHighResolution.Scale);
        Check.Equal(new Point(1090, 534), unscaledHighResolution.CreatePlayerButton());
    }

    private static Task WindowCoordinateTransform(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        IntPtr previousContext = SetThreadDpiAwarenessContext(new IntPtr(-4));
        Check.True(previousContext != IntPtr.Zero);
        try
        {
            IntPtr[] dpiContexts = [new(-1), new(-2), new(-4), new(-5)];
            foreach (System.Windows.Forms.Screen screen in System.Windows.Forms.Screen.AllScreens)
            {
                foreach (IntPtr dpiContext in dpiContexts)
                {
                    VerifyWindowCoordinateTransform(screen.WorkingArea, dpiContext);
                }
            }
        }
        finally { _ = SetThreadDpiAwarenessContext(previousContext); }
    }, cancellationToken);

    private static void FullscreenAutomationCoordinateSpace()
    {
        var activeClient = new Rectangle(0, 0, 1792, 1344);
        var terrariaResolution = new Size(1792, 1344);
        var nativeMonitor = new Rectangle(0, 0, 2880, 1920);

        Check.Equal(
            Point.Empty,
            TerrariaWindowController.MapAutomationClientPoint(
                activeClient,
                terrariaResolution,
                Point.Empty));
        Check.Equal(
            new Point(896, 672),
            TerrariaWindowController.MapAutomationClientPoint(
                activeClient,
                terrariaResolution,
                new Point(896, 672)));
        Check.Equal(
            new Point(896, 366),
            TerrariaWindowController.MapAutomationClientPoint(
                activeClient,
                terrariaResolution,
                new Point(896, 366)));
        Check.Equal(
            new Point(1791, 1343),
            TerrariaWindowController.MapAutomationClientPoint(
                activeClient,
                terrariaResolution,
                new Point(1791, 1343)));

        var leftSecondaryScreen = new Rectangle(-1792, 0, 1792, 1344);
        Check.Equal(
            new Point(-896, 672),
            TerrariaWindowController.MapAutomationClientPoint(
                leftSecondaryScreen,
                terrariaResolution,
                new Point(896, 672)));

        Check.False(TerrariaWindowController.IsFullscreenCoordinateSpaceReady(
            activeClient,
            nativeMonitor,
            currentModeAvailable: true,
            new Size(2880, 1920),
            Point.Empty));
        Check.True(TerrariaWindowController.IsFullscreenCoordinateSpaceReady(
            activeClient,
            activeClient,
            currentModeAvailable: true,
            terrariaResolution,
            Point.Empty));
        Check.True(TerrariaWindowController.IsFullscreenCoordinateSpaceReady(
            leftSecondaryScreen,
            leftSecondaryScreen,
            currentModeAvailable: true,
            terrariaResolution,
            new Point(-1792, 0)));
        Check.False(TerrariaWindowController.IsFullscreenCoordinateSpaceReady(
            leftSecondaryScreen,
            leftSecondaryScreen,
            currentModeAvailable: false,
            terrariaResolution,
            new Point(-1792, 0)));
    }

    private static void ForegroundActivationWait()
    {
        IntPtr target = new(123);
        IntPtr other = new(456);
        foreach ((bool alreadyForeground, int readyAt, bool requestResult, bool expected, int expectedWait) in
                 new[]
                 {
                     (true, 0, true, true, 0),
                     (false, 0, true, true, 0),
                     (false, 300, true, true, 300),
                     (false, 100, false, true, 100),
                     (false, 2000, true, true, 2000),
                     (false, 2100, true, false, 2000),
                     (false, int.MaxValue, false, false, 2000)
                 })
        {
            var clock = new ForegroundClock();
            var waits = new List<int>();
            int requests = 0;
            bool requested = false;
            bool actual = TerrariaWindowController.TryEnsureForeground(
                target,
                () => alreadyForeground || requested && clock.Milliseconds >= readyAt ? target : other,
                handle =>
                {
                    Check.Equal(target, handle);
                    requests++;
                    requested = true;
                    return requestResult;
                },
                milliseconds =>
                {
                    waits.Add(milliseconds);
                    clock.Milliseconds += milliseconds;
                },
                clock,
                out IntPtr foregroundBefore,
                out string diagnostic);
            Check.Equal(expected, actual);
            Check.Equal(alreadyForeground ? target : other, foregroundBefore);
            Check.Equal(alreadyForeground ? 0 : 1, requests);
            Check.Equal(expectedWait, clock.Milliseconds);
            Check.True(waits.All(wait => wait == 100));
            Check.True(diagnostic.Contains("foregroundPollMs=100", StringComparison.Ordinal));
            Check.True(diagnostic.Contains("foregroundTimeoutMs=2000", StringComparison.Ordinal));
            Check.True(diagnostic.Contains(expected ? "foregroundWait=ready" : "foregroundWait=timed-out", StringComparison.Ordinal));
        }
    }

    private sealed class ForegroundClock : TimeProvider
    {
        public int Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
    }

    private static void Terraria1458SeedInputs()
    {
        const string secretSeeds = "abandoned manors|arachnophobia|beam me up|bring a towel|double daring dangers|fish mox|hocus pocus|how did i get here|i am error|invisible plane|jagged rocks|jingle all the way|mole people|monochrome|more traps please|negative infinity|night of the living dead|planetoids|pumpkin season|purify this|rainbow road|royale with cheese|does that sparkle|too easy|water park|what a horrible night to have a curse|winter is coming|x-ray vision|truck stop|sandy britches|save the rainforest|such great heights|the care bears movie|toadstool|we don't even test for that";
        Check.Equal(
            "1.1.1.0." + secretSeeds + "|",
            TerrariaCopiedSeedBuilder.BuildSecretSeedBootstrapText(secretSeeds));
        Check.Equal(string.Empty, TerrariaCopiedSeedBuilder.BuildSecretSeedBootstrapText("  "));

        var settings = new AutoCreateWorldSettings
        {
            SecretSeeds = "abandoned manors|arachnophobia",
            FixedSeed = "  123456789  "
        };
        TerrariaCopiedSeed copiedSeed = TerrariaCopiedSeedBuilder.Create(settings);
        Check.Equal("abandoned manors|arachnophobia|123456789", copiedSeed.Metadata.SeedText);

        var specialSeed = new AutoCreateWorldSettings
        {
            WorldSize = AutoCreateWorldSize.Small,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            SpecialSeeds = AutoCreateSpecialWorldSeed.NotTheBees,
            EnableCheats = true,
            EnablePyramidFilter = true
        };
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(specialSeed));

        specialSeed.SpecialSeeds = string.Empty;
        specialSeed.SecretSeeds = "abandoned manors";
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(specialSeed));

        var fixedOnly = new AutoCreateWorldSettings
        {
            WorldSize = AutoCreateWorldSize.Small,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            FixedSeed = "123456789",
            EnableCheats = true,
            EnablePyramidFilter = true,
            RequireCrimsonBetweenDungeonAndSpawn = true
        };
        Check.False(WorldSeedFilterEvaluator.IsEnabledFor(fixedOnly));
    }

    private static void VerifyWindowCoordinateTransform(Rectangle workingArea, IntPtr dpiContext)
    {
        System.Windows.Forms.Form? form = null;
        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(dpiContext);
        Check.True(previousDpiContext != IntPtr.Zero);
        try
        {
            form = new System.Windows.Forms.Form
            {
                ClientSize = new Size(800, 600),
                StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                ShowInTaskbar = false
            };
            _ = form.Handle;
        }
        finally
        {
            _ = SetThreadDpiAwarenessContext(previousDpiContext);
        }

        using (form)
        {
            Check.True(form is not null);
            // Screen.WorkingArea is physical here; positioning under the window's DPI
            // context would scale it again and can put the client outside the desktop.
            const uint noZOrder = 0x0004, noActivate = 0x0010, showWindow = 0x0040;
            IntPtr positioningContext = SetThreadDpiAwarenessContext(new IntPtr(-4));
            Check.True(positioningContext != IntPtr.Zero);
            try
            {
                Check.True(SetWindowPos(form!.Handle, IntPtr.Zero, workingArea.Left + 20, workingArea.Top + 20,
                    Math.Min(900, workingArea.Width - 40), Math.Min(650, workingArea.Height - 40),
                    noZOrder | noActivate | showWindow));
            }
            finally { _ = SetThreadDpiAwarenessContext(positioningContext); }
            bool resolved = TerrariaWindowController.TryInspectCoordinateTransform(
                form!.Handle,
                out Size logicalClientSize,
                out Rectangle physicalClientBounds,
                out Point logicalCenter,
                out Point physicalCenter,
                out string detail);

            if (!resolved)
            {
                throw new InvalidOperationException(
                    $"Coordinate transform failed for DPI context {dpiContext} at {workingArea}: {detail}");
            }
            Check.True(logicalClientSize.Width > 0 && logicalClientSize.Height > 0);
            Check.True(physicalClientBounds.Width > 0 && physicalClientBounds.Height > 0);
            Check.True(workingArea.Contains(physicalClientBounds));
            Check.True(logicalCenter.X > 0 && logicalCenter.Y > 0);
            Check.True(Math.Abs(physicalCenter.X - (physicalClientBounds.Left + physicalClientBounds.Width / 2)) <= 2);
            Check.True(Math.Abs(physicalCenter.Y - (physicalClientBounds.Top + physicalClientBounds.Height / 2)) <= 2);

            bool roundTripped = TerrariaWindowController.TryRoundTripXnaClientPoint(
                form.Handle,
                logicalCenter,
                out Point xnaScreenPoint,
                out Point actualXnaClientPoint,
                out string xnaDetail);
            if (!roundTripped)
            {
                throw new InvalidOperationException(
                    $"XNA coordinate round trip failed for DPI context {dpiContext} at {workingArea}: {xnaDetail}");
            }
            Check.True(xnaScreenPoint != Point.Empty);
            Check.True(
                Math.Abs(actualXnaClientPoint.X - logicalCenter.X) <= 1 &&
                Math.Abs(actualXnaClientPoint.Y - logicalCenter.Y) <= 1);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);


    private static void RaceUiRuntimeSafety()
    {
        var element = new DerivedRaceUiElement();
        Check.True(RaceUiReflection.TrySetPublicInstanceField(element, "Left", 12.5f));
        Check.Equal(12.5f, element.Left);

        var point = new RaceUiLinkPoint();
        Check.True(RaceUiReflection.TrySetPublicInstanceField(point, "Left", -3));
        Check.True(RaceUiReflection.TrySetPublicInstanceField(point, "Right", -4));
        Check.True(RaceUiReflection.TrySetPublicInstanceField(point, "Enabled", true));
        Check.Equal(-3, point.Left);
        Check.Equal(-4, point.Right);
        Check.True(point.Enabled);

        Check.False(RaceUiReflection.TrySetPublicInstanceField(point, "Left", 1.5f));
        Check.False(RaceUiReflection.TrySetPublicInstanceField(point, "Missing", 1));
        Check.Equal(-3, point.Left);

        Check.False(RaceUiRuntimeFailure.TryResolve(string.Empty, string.Empty, out string empty));
        Check.Equal(string.Empty, empty);
        Check.True(RaceUiRuntimeFailure.TryResolve(
            "delayed UI failure",
            "world lock failure",
            out string uiFailure));
        Check.Equal("delayed UI failure", uiFailure);
        Check.True(RaceUiRuntimeFailure.TryResolve(
            string.Empty,
            "world lock failure",
            out string worldLockFailure));
        Check.Equal("world lock failure", worldLockFailure);
    }

    private static void ResourceJudgeWorldSizes()
    {
        foreach (var (size, code, ys, stars, finches, crimson) in new[] {
            (AutoCreateWorldSize.Small, 1, new[] {550,650,750}, new[] {100,200,300}, new[] {300,500,800}, new[] {525,945,1500}),
            (AutoCreateWorldSize.Medium, 2, new[] {825,975,1125}, new[] {152,304,457}, new[] {457,761,1219}, new[] {800,1440,2285}),
            (AutoCreateWorldSize.Large, 3, new[] {1100,1300,1500}, new[] {200,400,600}, new[] {600,1000,1600}, new[] {1050,1890,3000}) })
        foreach (string evil in new[] { AutoCreateWorldEvil.Crimson, AutoCreateWorldEvil.Corruption })
        for (int tier=0; tier<3; tier++)
        {
            var settings = new AutoCreateWorldSettings { WorldSize=size, WorldEvil=evil, EnableCheats=true,
                EnablePyramidFilter=true, PyramidFilterItemMask=3, PyramidFilterCoinPileMinimum=2, PyramidMaximumDepth=15, HookGemMask=0,
                RequireCrimsonBetweenDungeonAndSpawn=true, CrimsonDistance=AutoCreateCrimsonDistance.All[tier],
                JungleRouteDepth=AutoCreateJungleRouteDepth.All[tier],
                StarfuryMaximumDistance=AutoCreateItemDistance.Starfury[tier+1],
                FinchStaffMaximumDistance=AutoCreateItemDistance.FinchStaff[tier+1], ResourceFilterLifeCrystalMinimum=3 };
            Check.True(AutoCreateAdvancedFilterEligibility.IsEligible(settings));
            Check.True(WorldSeedFilterEvaluator.IsEnabledFor(settings));
            var q=WorldSeedFilterEvaluator.RequestedRequirements(settings);q.Validate();
            Check.Equal(code,q.WorldSize);Check.Equal(evil==AutoCreateWorldEvil.Crimson?2:1,q.Evil);
            Check.Equal(ys[tier],q.JungleMinimumY);Check.Equal(stars[tier],q.StarfuryMaximumDistance);
            Check.Equal(finches[tier],q.FinchStaffMaximumDistance);
            Check.Equal(evil==AutoCreateWorldEvil.Crimson?crimson[tier]:0,q.CrimsonMaximumDistance);
            Check.Equal(20,q.PyramidMaximumDepth);Check.Equal(2,q.PyramidGoldMinimum);Check.Equal(3,q.LifeCrystalMinimum);
            Check.Equal(97,q.EndPass);
            settings.EnablePyramidFilter=false;settings.JungleRouteDepth=AutoCreateJungleRouteDepth.None;
            settings.StarfuryMaximumDistance=0;settings.FinchStaffMaximumDistance=0;settings.ResourceFilterLifeCrystalMinimum=0;
            Check.Equal(evil==AutoCreateWorldEvil.Crimson,WorldSeedFilterEvaluator.IsEnabledFor(settings));
        }
    }

    private static async Task ResourceJudgeNativeWorldSizes(CancellationToken cancellationToken)
    {
        var client=new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(),TimeSpan.FromSeconds(60));
        for(int size=1;size<=3;size++)for(int evil=1;evil<=2;evil++)
        {
            string seed=size==2 && evil==2?"492550619":"540278984";
            var q=new ResourceJudgeRequirements(PyramidItemMask:7,WorldSize:size,Evil:evil, TerrariaVersion: TerrariaResourceJudgeVersion.Version1458);
            var r=await client.AnalyzeAsync(seed,JungleSeedJudgeGameMode.Classic,cancellationToken,q,threads:1);
            Check.True(r.Complete);Check.Equal(40,r.PlannedEndPass);Check.Equal("PyramidFast",r.ExecutionPath);
            if((size==2 && evil==2) || (size==3 && evil==1))Check.Equal(JungleSeedJudgeDecision.Accepted,r.Decision!.Value);
        }
    }

    private static void ResourceJudgeProtocolV2()
    {
        var expected = CreateFilterJudgeResult("1", "protocol", JungleSeedJudgeStatus.Complete);
        string json = System.Text.Json.JsonSerializer.Serialize(expected,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(json, "protocol").Complete);
        foreach (string invalid in new[]
        {
            json.Replace("\"protocolVersion\":8", "\"protocolVersion\":7", StringComparison.Ordinal),
            json.Replace(expected.CompatibilityId, "stale-resource-filter", StringComparison.Ordinal),
            json.Replace("\"decision\":\"Accepted\"", "\"decision\":null", StringComparison.Ordinal),
            json[..^1] + ",\"metrics\":{}}"
        })
        {
            bool rejected = false;
            try { _ = JungleSeedJudgeProtocolSerializer.DeserializeResponse(invalid, "protocol"); }
            catch (InvalidDataException) { rejected = true; }
            Check.True(rejected);
        }
    }

    private static void ResourceJudgeSkyProtocol()
    {
        var expected = CreateFilterJudgeResult("1", "decision", JungleSeedJudgeStatus.Complete) with
        {
            Decision = JungleSeedJudgeDecision.Rejected, Reason = "FinchStaffDistance",
            PlannedEndPass = 97, CheckpointPassIndex = 42, EarlyRejected = true
        };
        string Serialize(JungleSeedJudgeResult value) => System.Text.Json.JsonSerializer.Serialize(value,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(expected), "decision").Complete);
        foreach (int checkpoint in new[] { 2, 29, 32 })
            Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(
                Serialize(expected with { CheckpointPassIndex = checkpoint }), "decision").Complete);
        Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(expected with {
            Decision = JungleSeedJudgeDecision.Accepted, Reason = "RequirementsSatisfied",
            PlannedEndPass = 29, CheckpointPassIndex = 29, EarlyRejected = false }), "decision").Complete);
        foreach (var invalid in new[]
        {
            expected with { Decision = null },
            expected with { Decision = JungleSeedJudgeDecision.Accepted },
            expected with { CheckpointPassIndex = 98 },
            expected with { CheckpointPassIndex = 41 },
            expected with { EarlyRejected = false }
        })
        {
            bool rejected = false;
            try { _ = JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(invalid), "decision"); }
            catch (InvalidDataException) { rejected = true; }
            Check.True(rejected);
        }
    }

    private static void ResourceJudgePhysicalCoreBudget()
    {
        foreach ((int cores, int expected) in new[] { (0, 1), (1, 1), (2, 1), (3, 2), (4, 3), (6, 4), (8, 6), (16, 6) })
            Check.Equal(expected, WorldFilterThreadPolicy.Automatic(cores));
        Check.Equal(1, WorldFilterThreadPolicy.Select(1, 16));
        Check.Equal(2, WorldFilterThreadPolicy.Select(8, 2));
        Check.Equal(6, WorldFilterThreadPolicy.Select(7, 16));
        Check.Equal(6, WorldFilterThreadPolicy.Select(8, 16));
        byte[] data = new byte[32 * 6];
        for (int index = 0; index < 6; index++)
        {
            Span<byte> cpu = data.AsSpan(index * 32, 32);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(cpu, 32);
            cpu[14] = (byte)index;
            cpu[15] = (byte)(index / 2); // Two SMT threads share each physical core.
        }
        Check.Equal(3, TerrariaSplit.Infrastructure.Windows.ProcessCpuTopology.CountPhysicalCores(data, 63, 0));
        Check.Equal(1, TerrariaSplit.Infrastructure.Windows.ProcessCpuTopology.CountPhysicalCores(data, 3, 0));
        data[4 * 32 + 19] = 2; data[5 * 32 + 19] = 2; // Allocated to another process.
        Check.Equal(2, TerrariaSplit.Infrastructure.Windows.ProcessCpuTopology.CountPhysicalCores(data, 63, 0));
        Check.Equal(1, TerrariaSplit.Infrastructure.Windows.ProcessCpuTopology.CountPhysicalCores(data, 63, 1));
    }

    private static async Task ResourceJudgeForwardsBudget(CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(2, 2);
        int actualThreads = 0;
        var client = new JungleSeedJudgeNativeClient((seed, _, id, _, threads) =>
        {
            actualThreads = threads;
            Check.Equal(0, gate.CurrentCount);
            return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete);
        }, TimeSpan.FromSeconds(1), gate, maximumLeaseThreads: 2);
        await client.AnalyzeAsync("1", JungleSeedJudgeGameMode.Classic, cancellationToken,
            new ResourceJudgeRequirements(PyramidItemMask: 7));
        Check.Equal(2, actualThreads);
        Check.Equal(2, gate.CurrentCount);
    }

    private static async Task ResourceJudgeThreadBudget(CancellationToken cancellationToken)
    {
        var gate = new SemaphoreSlim(2, 4); // Two slots already belong to another call.
        int calls = 0;
        var client = new JungleSeedJudgeNativeClient((seed, _, id, _, _) =>
        {
            calls++;
            Check.Equal(3, gate.CurrentCount); // Explicit single threading reserves one.
            return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete);
        }, TimeSpan.FromMilliseconds(100), gate, maximumLeaseThreads: 4);
        await Check.ThrowsAsync<TimeoutException>(() => client.AnalyzeAsync("1", JungleSeedJudgeGameMode.Classic, cancellationToken,
            new ResourceJudgeRequirements(PyramidItemMask: 7), threads: 4));
        Check.Equal(0, calls);
        Check.Equal(2, gate.CurrentCount); // A cancelled partial reservation leaks no slots.
        gate.Release(2);
        await client.AnalyzeAsync("1", JungleSeedJudgeGameMode.Classic, cancellationToken,
            new ResourceJudgeRequirements(PyramidItemMask: 7), threads: 1);
        Check.Equal(1, calls);
        Check.Equal(4, gate.CurrentCount);
    }

    private static async Task ResourceJudgeSingleGeneration(CancellationToken cancellationToken)
    {
        int calls = 0, requestedThreads = -1;
        ResourceJudgeRequirements? requested = null;
        string? analyzedSeed = null;
        JungleSeedJudgeDecision decision = JungleSeedJudgeDecision.Accepted;
        var client = new JungleSeedJudgeNativeClient((seed, _, id, requirements, threads) =>
        {
            calls++; requested = requirements; requestedThreads = threads; analyzedSeed = seed;
            return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete) with { Decision = decision };
        }, TimeSpan.FromSeconds(1), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(client);
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true, EnablePyramidFilter = true,
            WorldSize = AutoCreateWorldSize.Small, WorldEvil = AutoCreateWorldEvil.Crimson,
            RequireCrimsonBetweenDungeonAndSpawn = true, PyramidFilterItemMask = 1,
            PyramidFilterCoinPileMinimum = 2, PyramidMaximumDepth = 30,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium, HookGemMask = 0
        };
        settings.SpecialSeeds = AutoCreateSpecialWorldSeed.Zenith;
        settings.SecretSeeds = "abandoned manors";
        Check.True((await evaluator.EvaluateAsync(settings, "abandoned manors|540278984", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        Check.Equal("540278984", analyzedSeed); Check.Equal(1, calls); Check.Equal(1, requestedThreads);
        Check.Equal(1, requested!.PyramidItemMask); Check.Equal(2, requested.PyramidGoldMinimum);
        Check.Equal(30, requested.PyramidMaximumDepth); Check.Equal(550, requested.JungleMinimumY);
        // Previously rejected managed seeds must now reach the authoritative DLL.
        var accepted = await evaluator.EvaluateAsync(settings, "702683177", TerrariaResourceJudgeVersion.Version1458, cancellationToken);
        Check.True(accepted.AcceptSeed);
        Check.True(accepted.Judge is not null);
        Check.Equal(2, calls);
        decision = JungleSeedJudgeDecision.Rejected;
        Check.False((await evaluator.EvaluateAsync(settings, "540278984", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        Check.Equal(3, calls);
        decision = JungleSeedJudgeDecision.Accepted;
        using var race = new WorldSeedFilterEvaluator(client, parallelCandidates: true);
        int beforeRaceEvaluation = calls;
        Check.True((await race.EvaluateAsync(settings, "702683177", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        Check.Equal(beforeRaceEvaluation + 1, calls);
        Check.True((await race.EvaluateAsync(settings, "540278984", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        Check.Equal(1, requestedThreads);
        settings.EnablePyramidFilter = false;
        Check.True((await evaluator.EvaluateAsync(settings, "702683177", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        Check.Equal(0, requested!.PyramidItemMask);
        settings.EnablePyramidFilter = true;
        settings.RequireCrimsonBetweenDungeonAndSpawn = false;
        settings.JungleRouteDepth = AutoCreateJungleRouteDepth.None;
        settings.PyramidMaximumDepth = 0; settings.PyramidFilterCoinPileMinimum = 0;
        Check.True(WorldSeedFilterEvaluator.RequestedRequirements(settings).PyramidFastEligible);
        settings.EnablePyramidFilter = false; settings.PyramidMaximumDepth = 2;
        Check.False(WorldSeedFilterEvaluator.IsEnabledFor(settings));
        Check.Equal(0, WorldSeedFilterEvaluator.RequestedRequirements(settings).PyramidMaximumDepth);
        settings.EnablePyramidFilter = true;
        Check.Equal(53, WorldSeedFilterEvaluator.RequestedRequirements(settings).EndPass);
        Check.Equal(-1, WorldSeedFilterEvaluator.RequestedRequirements(settings).PyramidMaximumDepth);
        Check.False(WorldSeedFilterEvaluator.RequestedRequirements(settings).PyramidFastEligible);
        settings.WorldSize = AutoCreateWorldSize.Large;
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(settings));
    }

    private static async Task BackgroundSeedFiltering(CancellationToken cancellationToken)
    {
        foreach ((int cpu, int workers) in new[] { (1, 1), (4, 1), (5, 1), (6, 2), (8, 2), (12, 3), (16, 4), (32, 7) })
            Check.Equal(workers, WorldPoolSeedFilter.CalculateConcurrency(cpu));
        int active = 0, maximumActive = 0, sequence = 0;
        using var started = new CountdownEvent(2);
        var client = new JungleSeedJudgeNativeClient((seed, _, id, requirements, threads) =>
        {
            Check.Equal(1, threads);
            Check.Equal(7, requirements.PyramidItemMask);
            int count = Interlocked.Increment(ref active);
            Interlocked.Exchange(ref maximumActive, Math.Max(count, Volatile.Read(ref maximumActive)));
            started.Signal();
            Check.True(started.Wait(TimeSpan.FromSeconds(5)));
            Interlocked.Decrement(ref active);
            return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete) with
            {
                Decision = seed == "2" ? JungleSeedJudgeDecision.Accepted : JungleSeedJudgeDecision.Rejected
            };
        }, TimeSpan.FromSeconds(10), new SemaphoreSlim(2, 2));
        var settings = new AutoCreateWorldSettings { PyramidFilterItemMask = 7 };
        using var filter = new WorldPoolSeedFilter(8, client, () => Interlocked.Increment(ref sequence).ToString());
        var batch = await filter.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1458, cancellationToken);
        Check.Equal(2, maximumActive);
        Check.True(batch.Failure is null);
        Check.Sequence(["2"], batch.AcceptedSeeds.Select(candidate => candidate.SeedText));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(() => filter.FilterBatchAsync(settings,
            TerrariaResourceJudgeVersion.Version1458, cancelled.Token));
        Check.Equal(2, sequence);

        var failingClient = new JungleSeedJudgeNativeClient((seed, _, id, _, _) =>
            CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.GenerationFailed),
            TimeSpan.FromSeconds(1), new SemaphoreSlim(2, 2));
        using var failingFilter = new WorldPoolSeedFilter(8, failingClient, () => "1");
        Check.True((await failingFilter.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1458, cancellationToken)).Failure is null);
        Check.True((await failingFilter.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1458, cancellationToken)).Failure is not null);
        failingFilter.Reset();
        Check.True((await failingFilter.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1458, cancellationToken)).Failure is null);
    }

    private static async Task RandomEvilFiltering(CancellationToken token)
    {
        var settings = new AutoCreateWorldSettings
        {
            WorldEvil = AutoCreateWorldEvil.Random, EnableCheats = true, EnablePyramidFilter = true,
            PyramidFilterItemMask = 7, PyramidMaximumDepth = 15, PyramidFilterCoinPileMinimum = 2, HookGemMask = 0,
            RequireCrimsonBetweenDungeonAndSpawn = true, ResourceFilterLifeCrystalMinimum = 3,
            StarfuryMaximumDistance = 200, FinchStaffMaximumDistance = 500
        };
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(settings));
        foreach (int evilCode in new[] { 1, 2 })
        {
            int draws = 0;
            var resolved = TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => { draws++; return evilCode; });
            Check.Equal(1, draws);
            Check.False(ReferenceEquals(settings, resolved));
            Check.False(resolved.RequireCrimsonBetweenDungeonAndSpawn);
            var unchanged = TerrariaWorldSeedOptions.ResolveRandomEvil(resolved, () => throw new InvalidOperationException("Evil must not be drawn twice."));
            Check.True(ReferenceEquals(resolved, unchanged));
            var requirements = WorldSeedFilterEvaluator.RequestedRequirements(resolved);
            requirements.Validate();
            Check.Equal(evilCode, requirements.Evil); Check.Equal(0, requirements.CrimsonMaximumDistance);
            Check.Equal(7, requirements.PyramidItemMask); Check.Equal(20, requirements.PyramidMaximumDepth);
            Check.Equal(2, requirements.PyramidGoldMinimum); Check.Equal(3, requirements.LifeCrystalMinimum);
            Check.Equal(200, requirements.StarfuryMaximumDistance); Check.Equal(500, requirements.FinchStaffMaximumDistance);
            TerrariaCopiedSeed world = TerrariaCopiedSeedBuilder.Create(resolved, "123", requirements.Evil);
            Check.Equal(evilCode == 2, world.Metadata.HasCrimson);
            Check.True(TerrariaWorldSeedOptions.EvilMatches(settings.WorldEvil, world.Metadata.HasCrimson));
        }
        Check.Equal(AutoCreateWorldEvil.Random, settings.WorldEvil);
        Check.True(settings.RequireCrimsonBetweenDungeonAndSpawn);
        Check.Throws<InvalidOperationException>(() => WorldSeedFilterEvaluator.RequestedRequirements(settings));

        var requests = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var client = new JungleSeedJudgeNativeClient((seed, _, id, requirements, threads) =>
        {
            Check.Equal(1, threads); Check.Equal(0, requirements.CrimsonMaximumDistance);
            requests[seed] = requirements.Evil;
            return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete) with { Decision = JungleSeedJudgeDecision.Accepted };
        }, TimeSpan.FromSeconds(5), new SemaphoreSlim(2, 2));
        int sequence = 0, evilDraws = 0;
        using var filter = new WorldPoolSeedFilter(8, client, () => (++sequence).ToString(), () => ++evilDraws);
        var batch = await filter.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1458, token);
        Check.True(batch.Failure is null); Check.Equal(2, batch.AcceptedSeeds.Count);
        Check.Equal(2, evilDraws);
        foreach (WorldPoolSeedCandidate candidate in batch.AcceptedSeeds)
        {
            AutoCreateWorldSettings generation = candidate.GenerationSettings(settings);
            ResourceJudgeRequirements requirements = WorldSeedFilterEvaluator.RequestedRequirements(generation);
            Check.Equal(requests[candidate.SeedText], requirements.Evil);
            Check.Equal(candidate.HasCrimson, requirements.Evil == 2);
            Check.False(generation.RequireCrimsonBetweenDungeonAndSpawn);
            Check.Equal(candidate.HasCrimson, TerrariaCopiedSeedBuilder.Create(generation, candidate.SeedText, requirements.Evil).Metadata.HasCrimson);
        }
        Check.Equal(AutoCreateWorldEvil.Random, settings.WorldEvil);
        Check.True(settings.RequireCrimsonBetweenDungeonAndSpawn);
        settings.EnablePyramidFilter = false; settings.JungleRouteDepth = AutoCreateJungleRouteDepth.None;
        settings.ResourceFilterLifeCrystalMinimum = 0; settings.StarfuryMaximumDistance = 0; settings.FinchStaffMaximumDistance = 0;
        Check.False(WorldSeedFilterEvaluator.IsEnabledFor(settings));
    }

    private static void WorldPoolCopyLifecycle()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var store = new WorldPoolStore(paths);
        const string signature = "pool-copy-order";
        store.EnsureSignature(signature);
        string scratch = Path.Combine(directory.Path, "generated.wld");
        File.WriteAllText(scratch, "test-world", Encoding.UTF8);
        File.WriteAllText(scratch + ".bak", "test-backup", Encoding.UTF8);
        Check.True(store.TryAdd(signature, scratch, default, out var item));
        File.Delete(scratch);
        File.Delete(scratch + ".bak");
        Check.True(store.TryInstallWorld(item, Path.Combine(directory.Path, "Worlds"), out string installed, out _));
        store.RemoveFirst(signature, item);
        Check.Equal("test-world", File.ReadAllText(installed));
        Check.Equal("test-backup", File.ReadAllText(installed + ".bak"));
        Check.Equal(0, store.Count(signature));
        store.EnsureSignature("changed-filter");
        Check.True(File.Exists(installed));
    }

    private static async Task ItemDistanceFiltering(CancellationToken cancellationToken)
    {
        var settings = new AutoCreateWorldSettings
        {
            EnablePyramidFilter = false, RequireCrimsonBetweenDungeonAndSpawn = false,
            JungleRouteDepth = AutoCreateJungleRouteDepth.None, HookGemMask = 0
        };
        Check.False(WorldSeedFilterEvaluator.IsEnabledFor(settings));
        foreach (bool starfury in new[] { true, false })
        {
            int[] thresholds = starfury ? AutoCreateItemDistance.Starfury : AutoCreateItemDistance.FinchStaff;
            foreach (int maximum in thresholds.Where(value => value > 0))
            {
                settings.StarfuryMaximumDistance = starfury ? maximum : 0;
                settings.FinchStaffMaximumDistance = starfury ? 0 : maximum;
                Check.True(WorldSeedFilterEvaluator.IsEnabledFor(settings));
                var request = WorldSeedFilterEvaluator.RequestedRequirements(settings);
                Check.Equal(starfury ? maximum : 0, request.StarfuryMaximumDistance);
                Check.Equal(starfury ? 0 : maximum, request.FinchStaffMaximumDistance);
                Check.Equal(starfury ? 69 : 42, request.EndPass);
            }
        }
        settings.StarfuryMaximumDistance = 200;
        settings.FinchStaffMaximumDistance = 500;
        int calls = 0;
        foreach (bool race in new[] { false, true })
        {
            var client = new JungleSeedJudgeNativeClient((seed, _, id, requirements, threads) =>
            {
                calls++;
                Check.Equal(200, requirements.StarfuryMaximumDistance);
                Check.Equal(500, requirements.FinchStaffMaximumDistance);
                Check.Equal(1, threads);
                return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete);
            }, TimeSpan.FromSeconds(1), new SemaphoreSlim(1, 1));
            using var evaluator = new WorldSeedFilterEvaluator(client, parallelCandidates: race);
            Check.True((await evaluator.EvaluateAsync(settings, "123", TerrariaResourceJudgeVersion.Version1458, cancellationToken)).AcceptSeed);
        }
        Check.Equal(2, calls);


        var app = AppSettingsDefaults.Create();
        app.Automation.AutoCreate = settings;
        app.Race.WorldSetup.StarfuryMaximumDistance = 100;
        app.Race.WorldSetup.FinchStaffMaximumDistance = 800;
        var clone = AppSettingsCloner.Clone(app);
        Check.Equal(200, clone.Automation.AutoCreate.StarfuryMaximumDistance);
        Check.Equal(500, clone.Automation.AutoCreate.FinchStaffMaximumDistance);
        Check.Equal(100, clone.Race.WorldSetup.StarfuryMaximumDistance);
        Check.Equal(800, clone.Race.WorldSetup.FinchStaffMaximumDistance);
        using (var directory = new TestDirectory())
        {
            var repository = new AppSettingsRepository(new AppContextRuntimeDataPaths(directory.Path));
            Check.True(repository.Save(clone).Succeeded);
            AppSettings loaded = repository.Load();
            Check.Equal(200, loaded.Automation.AutoCreate.StarfuryMaximumDistance);
            Check.Equal(500, loaded.Automation.AutoCreate.FinchStaffMaximumDistance);
            Check.Equal(100, loaded.Race.WorldSetup.StarfuryMaximumDistance);
            Check.Equal(800, loaded.Race.WorldSetup.FinchStaffMaximumDistance);
            loaded.General.Language = "中文";
            Check.Equal("星怒", TerrariaSplit.Localization.Localizer.Get("Starfury", loaded));
            Check.Equal("雀杖", TerrariaSplit.Localization.Localizer.Get("Finch Staff", loaded));
            Check.Equal("非常近", TerrariaSplit.Localization.Localizer.Get("Extremely near", loaded));
            Check.Equal("很近", TerrariaSplit.Localization.Localizer.Get("Very near", loaded));
        }
        string signature = WorldPoolSignature.From(settings);
        settings.StarfuryMaximumDistance = 100;
        Check.False(signature == WorldPoolSignature.From(settings));
        settings.StarfuryMaximumDistance = 200;
        settings.FinchStaffMaximumDistance = 800;
        Check.False(signature == WorldPoolSignature.From(settings));
        settings.EnableCheats = false;
        signature = WorldPoolSignature.From(settings);
        settings.StarfuryMaximumDistance = 300;
        Check.Equal(signature, WorldPoolSignature.From(settings));
        Check.False(WorldSeedFilterEvaluator.IsEnabledFor(settings));
        settings.StarfuryMaximumDistance = 123;
        settings.FinchStaffMaximumDistance = -1;
        SettingsSectionNormalizer.NormalizeAutoCreate(settings);
        Check.Equal(0, settings.StarfuryMaximumDistance);
        Check.Equal(0, settings.FinchStaffMaximumDistance);

        var cheats = RaceCheatSettings.Disabled with { Enabled = true, StarfuryMaximumDistance = 100, FinchStaffMaximumDistance = 800 };
        var world = new RaceWorldSettings("1.4.5.8", 1, 1, true, 0, cheats);
        var wire = System.Text.Json.JsonSerializer.Deserialize<RaceWorldSettings>(System.Text.Json.JsonSerializer.Serialize(world))!;
        var converted = TerrariaSplit.Race.Client.RaceWorldSettingsFactory.ToAutoCreateWorldSettings(wire);
        Check.Equal(100, converted.StarfuryMaximumDistance);
        Check.Equal(800, converted.FinchStaffMaximumDistance);
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(converted));
    }

    private static async Task PyramidItemIdentity(CancellationToken cancellationToken)
    {
        var client = new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(), TimeSpan.FromSeconds(15));
        // Full-prefix reference generation: 540278984 has item 857; seed 8 has item 934.
        foreach ((string seed, int expectedMask) in new[] { ("540278984", 1), ("8", 2) })
        foreach (int selectedMask in new[] { 1, 2 })
        foreach (int depth in new[] { 0, 1200 })
        {
            var result = await client.AnalyzeAsync(seed, JungleSeedJudgeGameMode.Classic, cancellationToken,
                new ResourceJudgeRequirements(PyramidItemMask: selectedMask, PyramidMaximumDepth: depth,
                    TerrariaVersion: TerrariaResourceJudgeVersion.Version1458), threads: 1);
            Check.True(result.Complete);
            Check.Equal(depth == 0 ? "PyramidFast" : "FullPrefix", result.ExecutionPath);
            Check.Equal(selectedMask == expectedMask ? JungleSeedJudgeDecision.Accepted : JungleSeedJudgeDecision.Rejected,
                result.Decision!.Value);
        }
    }

    private static async Task ResourceJudgePrefixes(CancellationToken cancellationToken)
    {
        var client = new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(), TimeSpan.FromSeconds(15));
        ResourceJudgeRequirements[] requests =
        [
            new(PyramidItemMask: 7), new(PyramidGoldMinimum: 1), new(PyramidItemMask: 7, PyramidGoldMinimum: 1), new(PyramidItemMask: 7, PyramidMaximumDepth: 35),
            new(CrimsonMaximumDistance: 2100), new(CrimsonMaximumDistance: 1, LifeCrystalMinimum: 1), new(FinchStaffMaximumDistance: 2100),
            new(StarfuryMaximumDistance: 2100), new(JungleMinimumY: 1),
            new(LifeCrystalMinimum: 1), new(JungleMinimumY: 650, LifeCrystalMinimum: 1),
            new(PyramidGoldMinimum: 9999, LifeCrystalMinimum: 1),
            new(FinchStaffMaximumDistance: 2100, StarfuryMaximumDistance: 2100)
        ];
        foreach (var requirements in requests)
        {
            var result = await client.AnalyzeAsync("492550619", JungleSeedJudgeGameMode.Classic, cancellationToken, requirements);
            Check.True(result.Complete);
            Check.Equal(requirements.EndPass, result.PlannedEndPass);
            Check.True(result.CheckpointPassIndex <= result.PlannedEndPass);
            Check.Equal(requirements.PyramidFastEligible ? "PyramidFast" : "FullPrefix", result.ExecutionPath);
            if (requirements.CrimsonMaximumDistance == 1)
            {
                Check.Equal(JungleSeedJudgeDecision.Rejected, result.Decision!.Value);
                Check.Equal("CrimsonDistance", result.Reason);
                Check.Equal(29, result.CheckpointPassIndex);
                Check.True(result.EarlyRejected);
            }
            if (requirements.PyramidGoldMinimum == 9999)
            {
                Check.Equal(JungleSeedJudgeDecision.Rejected, result.Decision!.Value);
                Check.True(result.CheckpointPassIndex is 2 or 32 or 40); Check.True(result.EarlyRejected);
            }
            if (requirements == new ResourceJudgeRequirements(LifeCrystalMinimum: 1))
                Check.Equal(97, result.CheckpointPassIndex);
        }
    }

    private static async Task ResourceJudgeDecisionPolicy(CancellationToken cancellationToken)
    {
        foreach (var decision in Enum.GetValues<JungleSeedJudgeDecision>())
        {
            var client = new JungleSeedJudgeNativeClient((seed, _, id, _, _) =>
                CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete) with { Decision = decision },
                TimeSpan.FromSeconds(1), new SemaphoreSlim(1, 1));
            using var evaluator = new WorldSeedFilterEvaluator(client);
            var result = await evaluator.EvaluateAsync(CandidateFailureSettings(), "1",
                TerrariaResourceJudgeVersion.Version1458, cancellationToken);
            Check.Equal(decision == JungleSeedJudgeDecision.Accepted, result.AcceptSeed);
            Check.False(result.IsCandidateFailure);
            Check.Equal(0, WorldSeedFilterFailurePolicy.Advance(2, result));
        }
    }

    private static async Task JungleSeedJudgeNativeJourney(CancellationToken cancellationToken)
    {
        var client = new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(), TimeSpan.FromSeconds(15));
        var requirements = new ResourceJudgeRequirements(LifeCrystalMinimum: 1);
        foreach (string seed in new[] { "1527488", "1083872473", "1160429121", "1261980980" })
        {
            var result = await client.AnalyzeAsync(seed, JungleSeedJudgeGameMode.Classic, cancellationToken, requirements);
            Check.True(result.Complete); Check.Equal(seed, result.SeedText); Check.Equal(97, result.CheckpointPassIndex);
            Check.True(!string.IsNullOrEmpty(result.Reason));
        }
        var rejected = await client.AnalyzeAsync("5162020", JungleSeedJudgeGameMode.Classic, cancellationToken, requirements);
        Check.Equal(JungleSeedJudgeStatus.SpecialSeedUnsupported, rejected.Status); Check.False(rejected.Complete);
    }

    private static async Task WorldSeedFilterTimeoutJourney(CancellationToken cancellationToken)
    {
        string workerPath = JungleSeedJudgeNativeLibraryLocator.ResolvePath();

        var nativeClient = new JungleSeedJudgeNativeClient(
            workerPath,
            TimeSpan.FromMilliseconds(1));
        using var evaluator = new WorldSeedFilterEvaluator(
            nativeClient: nativeClient);
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = false,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium
        };

        WorldSeedFilterPrediction prediction = await evaluator.EvaluateAsync(
            settings,
            "1083872473",
            TerrariaResourceJudgeVersion.Version1458,
            cancellationToken);

        Check.True(prediction.CanUsePrediction);
        Check.False(prediction.AcceptSeed);
        Check.True(prediction.Detail.Contains(
            "transient failure; skip seed",
            StringComparison.Ordinal));
    }

    private static void WorldSeedFilterCandidateFailureClassification()
    {
        Check.True(WorldSeedFilterEvaluator.IsCandidateRejection(
            JungleSeedJudgeStatus.InvalidSeed));
        Check.True(WorldSeedFilterEvaluator.IsCandidateRejection(
            JungleSeedJudgeStatus.SpecialSeedUnsupported));
        Check.False(WorldSeedFilterEvaluator.IsCandidateRejection(
            JungleSeedJudgeStatus.GenerationFailed));
        Check.True(WorldSeedFilterEvaluator.IsCandidateFailure(
            JungleSeedJudgeStatus.GenerationFailed));
        Check.False(WorldSeedFilterEvaluator.IsCandidateFailure(
            JungleSeedJudgeStatus.InvalidRequest));
        Check.False(WorldSeedFilterEvaluator.IsCandidateRejection(
            JungleSeedJudgeStatus.InvalidRequest));
        Check.False(WorldSeedFilterEvaluator.IsCandidateRejection(
            JungleSeedJudgeStatus.Complete));
    }

    private static async Task JungleSeedJudgeGateTimeoutJourney(
        CancellationToken cancellationToken)
    {
        var nativeCallStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseNativeCall = new ManualResetEventSlim(false);
        var gate = new SemaphoreSlim(1, 1);
        var client = new JungleSeedJudgeNativeClient(
            (_, _, _, _, _) =>
            {
                nativeCallStarted.TrySetResult();
                releaseNativeCall.Wait();
                return null!;
            },
            TimeSpan.FromMilliseconds(50),
            gate);

        Task<JungleSeedJudgeResult> firstCall = client.AnalyzeAsync(
            "first",
            JungleSeedJudgeGameMode.Classic,
            cancellationToken, new ResourceJudgeRequirements(PyramidItemMask: 7));
        await nativeCallStarted.Task.WaitAsync(cancellationToken);
        await Check.ThrowsAsync<TimeoutException>(() => firstCall);

        try
        {
            await Check.ThrowsAsync<TimeoutException>(() => client.AnalyzeAsync(
                "second",
                JungleSeedJudgeGameMode.Classic,
                cancellationToken, new ResourceJudgeRequirements(PyramidItemMask: 7)));
        }
        finally
        {
            releaseNativeCall.Set();
        }
    }

    private static async Task WorldSeedFilterGenerationFailureJourney(
        CancellationToken cancellationToken)
    {
        var gate = new SemaphoreSlim(1, 1);
        var nativeClient = new JungleSeedJudgeNativeClient(
            (seedText, _, requestId, _, _) => CreateFilterJudgeResult(seedText, requestId, JungleSeedJudgeStatus.GenerationFailed)
                with { Detail = "native generation failed" },
            TimeSpan.FromSeconds(1),
            gate);
        using var evaluator = new WorldSeedFilterEvaluator(
            nativeClient: nativeClient);
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = false,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium
        };

        WorldSeedFilterPrediction prediction = await evaluator.EvaluateAsync(
            settings,
            "12345",
            TerrariaResourceJudgeVersion.Version1458,
            cancellationToken);

        Check.True(prediction.CanUsePrediction);
        Check.False(prediction.IsFatal);
        Check.False(prediction.AcceptSeed);
        Check.True(prediction.IsCandidateFailure);
        Check.Equal(
            WorldSeedFilterPredictionKind.CandidateFailure,
            prediction.Kind);
        Check.True(prediction.Detail.Contains(
            nameof(JungleSeedJudgeStatus.GenerationFailed),
            StringComparison.Ordinal));
        Check.True(prediction.Detail.Contains(
            "seed=12345, mode=Classic",
            StringComparison.Ordinal));
    }

    private static async Task PyramidBoundaryFailureJourney(CancellationToken cancellationToken)
    {
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = true,
            WorldSize = AutoCreateWorldSize.Small,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            WorldDifficulty = AutoCreateWorldDifficulty.Master,
            RequireCrimsonBetweenDungeonAndSpawn = true,
            PyramidFilterItemMask = 1
        };
        int nativeCalls = 0;
        var failureClient = new JungleSeedJudgeNativeClient(
            (seed, _, id, _, _) =>
            {
                nativeCalls++;
                return CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.GenerationFailed)
                    with { Detail = "Pass40: injected generation failure" };
            },
            TimeSpan.FromSeconds(1), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(nativeClient: failureClient);
        WorldSeedFilterPrediction prediction = await evaluator.EvaluateAsync(
            settings, "1320009733", TerrariaResourceJudgeVersion.Version1458, cancellationToken);
        Check.True(prediction.IsCandidateFailure);
        Check.False(prediction.IsFatal);
        Check.False(prediction.AcceptSeed);
        Check.True(prediction.Detail.Contains("1320009733", StringComparison.Ordinal));
        Check.True(prediction.Detail.Contains("Pass40: injected generation failure", StringComparison.Ordinal));
        Check.True(prediction.Judge is not null);
        Check.Equal(1, nativeCalls);

        int failures = WorldSeedFilterFailurePolicy.Advance(0, prediction);
        Check.False(WorldSeedFilterFailurePolicy.ShouldStop(failures));
        failures = WorldSeedFilterFailurePolicy.Advance(failures, prediction);
        Check.False(WorldSeedFilterFailurePolicy.ShouldStop(failures));
        failures = WorldSeedFilterFailurePolicy.Advance(failures, prediction);
        Check.True(WorldSeedFilterFailurePolicy.ShouldStop(failures));
        Check.True(WorldSeedFilterFailurePolicy.FormatLimitReached(failures, prediction)
            .Contains(prediction.Detail, StringComparison.Ordinal));
        WorldSeedFilterPrediction nativeFailure = await evaluator.EvaluateAsync(
            settings, "540278984", TerrariaResourceJudgeVersion.Version1458, cancellationToken);
        Check.True(nativeFailure.IsCandidateFailure);
        Check.True(nativeFailure.Detail.Contains("injected generation failure", StringComparison.Ordinal));
        Check.Equal(2, nativeCalls);
    }

    private static async Task UiSeedCandidateFailureJourney(
        CancellationToken cancellationToken)
    {
        var gate = new SemaphoreSlim(1, 1);
        var nativeClient = new JungleSeedJudgeNativeClient(
            (seedText, _, requestId, _, _) => CreateFilterJudgeResult(
                seedText,
                requestId,
                string.Equals(seedText, "300", StringComparison.Ordinal)
                    ? JungleSeedJudgeStatus.Complete
                    : JungleSeedJudgeStatus.GenerationFailed),
            TimeSpan.FromSeconds(1),
            gate);
        using var evaluator = new WorldSeedFilterEvaluator(
            nativeClient: nativeClient);
        var settings = CandidateFailureSettings();
        var continuingUi = new FakePredictedSeedUi(
            [new FakeSeedPlan(Array.Empty<string>(), ["100", "200", "300"])]);
        var continuingLoop = new PyramidSeedPreScreenLoop(
            evaluator,
            _ => { });

        PyramidSeedPreScreenLoopResult accepted = await continuingLoop.RunAsync(
            settings,
            TerrariaMenuProfile.Modern1458,
            continuingUi,
            continuingUi,
            cancellationToken);

        Check.True(accepted.Accepted);
        Check.Equal("300", accepted.AcceptedSeed);
        Check.Equal(3, accepted.Attempts);

        var failingClient = new JungleSeedJudgeNativeClient(
            (seedText, _, requestId, _, _) => CreateFilterJudgeResult(
                seedText,
                requestId,
                JungleSeedJudgeStatus.GenerationFailed),
            TimeSpan.FromSeconds(1),
            new SemaphoreSlim(1, 1));
        using var failingEvaluator = new WorldSeedFilterEvaluator(
            nativeClient: failingClient);
        var failingUi = new FakePredictedSeedUi(
            [new FakeSeedPlan(Array.Empty<string>(), ["400", "500", "600"])]);
        var failingLoop = new PyramidSeedPreScreenLoop(
            failingEvaluator,
            _ => { });

        PyramidSeedPreScreenLoopResult failed = await failingLoop.RunAsync(
            settings,
            TerrariaMenuProfile.Modern1458,
            failingUi,
            failingUi,
            cancellationToken);

        Check.Equal(
            PyramidSeedPreScreenLoopStatus.CandidateFailuresExceeded,
            failed.Status);
        Check.Equal(3, failed.Attempts);
        Check.True(failed.Detail.Contains(
            "3 consecutive candidate generation failures",
            StringComparison.Ordinal));
        Check.True(failed.Detail.Contains(
            "seed=600",
            StringComparison.Ordinal));
    }

    private static async Task WorldSeedFilterPartialRouteJourney(CancellationToken cancellationToken)
    {
        string workerPath = JungleSeedJudgeNativeLibraryLocator.ResolvePath();

        var nativeClient = new JungleSeedJudgeNativeClient(
            workerPath,
            TimeSpan.FromSeconds(15));
        using var evaluator = new WorldSeedFilterEvaluator(
            nativeClient: nativeClient);
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = false,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium
        };

        WorldSeedFilterPrediction prediction = await evaluator.EvaluateAsync(
            settings,
            "1160429121",
            TerrariaResourceJudgeVersion.Version1458,
            cancellationToken);

        Check.True(prediction.CanUsePrediction);
        Check.False(prediction.IsCandidateFailure);
        Check.True(prediction.Judge?.Complete == true);
        Check.Equal(prediction.Judge!.Decision == JungleSeedJudgeDecision.Accepted, prediction.AcceptSeed);
    }

    private static void RaceSeedFilterConcurrency()
    {
        Check.Equal(1, TerrariaRaceWorldGenerationService.CalculateSeedFilterConcurrency(1));
        Check.Equal(1, TerrariaRaceWorldGenerationService.CalculateSeedFilterConcurrency(2));
        Check.Equal(3, TerrariaRaceWorldGenerationService.CalculateSeedFilterConcurrency(4));
        Check.Equal(6, TerrariaRaceWorldGenerationService.CalculateSeedFilterConcurrency(8));
        Check.Equal(12, TerrariaRaceWorldGenerationService.CalculateSeedFilterConcurrency(16));
    }

    private static async Task RaceSeedFilterBatchJourney(CancellationToken cancellationToken)
    {
        _ = JungleSeedJudgeNativeLibraryLocator.ResolvePath();

        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = false,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium
        };
        string[] seeds = ["576122169", "1527488", "1083872473"];
        using var service = new TerrariaRaceWorldGenerationService();

        TerrariaRaceSeedFilterBatchResult result =
            await service.FilterSeedBatchAsync(
                settings,
                seeds,
                cancellationToken);

        Check.False(result.HasFatalError);
        Check.Equal(seeds.Length, result.EvaluatedCount);
        Check.True(result.AcceptedCandidates.Any(candidate =>
            candidate.SeedText == "1527488" &&
            candidate.BatchIndex == 1));
    }

    private static async Task UiSeedBatchReplanJourney(
        CancellationToken cancellationToken)
    {
        const int batchSize = 1;
        string[] emptyPrediction = Enumerable.Repeat("702683177", batchSize).ToArray();
        string[] driftedPrediction = Enumerable.Repeat("702683177", batchSize).ToArray();
        driftedPrediction[0] = "540278984";
        string[] acceptedPrediction = Enumerable.Repeat("702683177", batchSize).ToArray();
        acceptedPrediction[0] = "540278984";
        var ui = new FakePredictedSeedUi(
            [
                new FakeSeedPlan(
                    emptyPrediction,
                    Enumerable.Repeat("702683177", batchSize).ToArray()),
                new FakeSeedPlan(driftedPrediction, ["999999999"]),
                new FakeSeedPlan(acceptedPrediction, ["540278984"])
            ]);
        var settings = new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = true,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            PyramidFilterItemMask = AutoCreatePyramidFilterItem.SandstormInABottleMask,
            RequireCrimsonBetweenDungeonAndSpawn = false,
            JungleRouteDepth = AutoCreateJungleRouteDepth.None
        };
        var client = new JungleSeedJudgeNativeClient((seed, _, id, _, _) =>
            CreateFilterJudgeResult(seed, id, JungleSeedJudgeStatus.Complete) with
            {
                Decision = seed == "540278984" ? JungleSeedJudgeDecision.Accepted : JungleSeedJudgeDecision.Rejected
            }, TimeSpan.FromSeconds(1), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(client);
        var messages = new List<string>();
        var loop = new PyramidSeedPreScreenLoop(evaluator, messages.Add);

        PyramidSeedPreScreenLoopResult result = await loop.RunAsync(
            settings,
            TerrariaMenuProfile.Modern1458,
            ui,
            ui,
            cancellationToken);

        if (!result.Accepted)
        {
            throw new InvalidOperationException(
                $"Expected the replanned batch to be accepted, but got {result.Status}: " +
                $"{result.Detail} Logs: {string.Join(" | ", messages)}");
        }
        Check.Equal("540278984", result.AcceptedSeed);
        Check.Equal(3, result.Attempts);
        Check.Equal(3, ui.RandomizeClicks);
        Check.Equal(3, ui.PredictionReads);
        Check.Equal("540278984", ui.ReadCurrentSeed());
    }

    private static void PyramidCoinPileMeasurement()
    {
        var metadata = new WorldSeedMetadata("1", SizeCode: 1, DifficultyCode: 0, HasCrimson: true, SpecialSeedMask: 0);
        var state = new WorldGenState(WorldOptions.FromMetadata(metadata));
        const int x = 100;
        const int y = 100;
        state.Tiles[x, y + 1].SetType(TerrariaSplit.Terraria.WorldGeneration.Simulation.TileIds.SandstoneBrick);
        state.Tiles[x + 1, y + 1].SetType(TerrariaSplit.Terraria.WorldGeneration.Simulation.TileIds.SandstoneBrick);

        Check.True(PyramidsPassReplica.TryPlacePyramidCoinPile(state, x, y, pileStyle: 16, out PyramidCoinPile pile));
        Check.Equal(PyramidCoinPileKind.Copper, pile.Kind);
        Check.False(PyramidsPassReplica.TryPlacePyramidCoinPile(state, x + 1, y, pileStyle: 18, out _));

        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 576, 18, out PyramidCoinPileKind copper));
        Check.Equal(PyramidCoinPileKind.Copper, copper);
        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 612, 18, out PyramidCoinPileKind silver));
        Check.Equal(PyramidCoinPileKind.Silver, silver);
        Check.True(PyramidCoinPileFrameClassifier.TryClassify(185, 648, 18, out PyramidCoinPileKind gold));
        Check.Equal(PyramidCoinPileKind.Gold, gold);
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(185, 594, 18, out _));
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(185, 576, 0, out _));
        Check.False(PyramidCoinPileFrameClassifier.TryClassify(186, 576, 18, out _));
    }

    private static void PyramidRequirementThresholds()
    {
        foreach (int maximum in new[] { 30, 20, 10 })
        {
            Check.True(AutoCreatePyramidFilterDepth.Matches(maximum, maximum));
            Check.False(AutoCreatePyramidFilterDepth.Matches(maximum + 1, maximum));
            Check.False(AutoCreatePyramidFilterDepth.Matches(-1, maximum));
        }
        Check.True(AutoCreatePyramidFilterDepth.Matches(0, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(1, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(2, AutoCreatePyramidFilterDepth.OpenAir));
        Check.False(AutoCreatePyramidFilterDepth.Matches(-1, AutoCreatePyramidFilterDepth.OpenAir));
        Check.Equal(-1, AutoCreatePyramidFilterDepth.NativeMaximum(AutoCreatePyramidFilterDepth.OpenAir));
        Check.Equal(0, AutoCreatePyramidFilterDepth.NativeMaximum(0));
        Check.True(AutoCreatePyramidCoinPileMinimum.Matches(3, 3));
        Check.False(AutoCreatePyramidCoinPileMinimum.Matches(2, 3));
        Check.True(AutoCreatePyramidCoinPileMinimum.Matches(4, 4));
        Check.False(AutoCreatePyramidCoinPileMinimum.Matches(3, 4));

        PyramidChest itemOnly = CreateChest(
            30,
            coinPileCount: 1,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.SandstormInABottle);
        PyramidChest coinsOnly = CreateChest(
            30,
            coinPileCount: 3,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.FlyingCarpet);
        Check.False(new[] { itemOnly, coinsOnly }.Any(chest =>
            PyramidSeedPreScreen.MatchesRequirements(
                chest,
                AutoCreatePyramidFilterItem.SandstormInABottleMask,
                coinPileMinimum: 3)));

        PyramidChest matching = CreateChest(
            tunnelSurfaceDistance: 6,
            coinPileCount: 3,
            TerrariaSplit.Terraria.WorldGeneration.PyramidChestItemNames.SandstormInABottle);
        Check.True(PyramidSeedPreScreen.MatchesRequirements(
            matching,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 3));
        Check.False(PyramidSeedPreScreen.MatchesRequirements(
            matching with
            {
                CoinPiles =
                [
                    new PyramidCoinPile(0, 0, PyramidCoinPileKind.Copper),
                    new PyramidCoinPile(1, 0, PyramidCoinPileKind.Silver),
                    new PyramidCoinPile(2, 0, PyramidCoinPileKind.Copper)
                ]
            },
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 1));
        Check.True(PyramidSeedPreScreen.MatchesRequirements(
            matching with { TunnelSurfaceDistance = 36 },
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            coinPileMinimum: 3));

        static PyramidChest CreateChest(
            int tunnelSurfaceDistance,
            int coinPileCount,
            int itemType)
        {
            PyramidCoinPile[] coinPiles = Enumerable.Range(0, coinPileCount)
                .Select(index => new PyramidCoinPile(index, 0, PyramidCoinPileKind.Gold))
                .ToArray();
            return new PyramidChest(
                X: 100,
                Y: 100,
                Items: [new TerrariaSplit.Terraria.WorldGeneration.PyramidChestItem(0, itemType, 1, 0)],
                CoinPiles: coinPiles,
                TunnelTopX: 100,
                TunnelTopY: 50,
                TunnelOpeningSide: 1,
                TunnelSurfaceDistance: tunnelSurfaceDistance,
                CandidateIndex: 0,
                CandidateSourceIndex: 0,
                CandidateScanY: 40,
                CandidateSandDepth: 0,
                CandidateSandSpan: 0,
                CandidateActiveDepth: 0);
        }
    }

    private static void PyramidWorldScannerDepth()
    {
        using var directory = new TestDirectory();
        string leftPath = directory.Combine("left-depth-35.wld");
        string rightPath = directory.Combine("right-depth-36.wld");
        File.WriteAllBytes(leftPath, CreatePyramidPostFilterWorld(openingSide: -1, surfaceDistance: 35));
        File.WriteAllBytes(rightPath, CreatePyramidPostFilterWorld(openingSide: 1, surfaceDistance: 36));

        var scanner = new TerrariaWorldFilePyramidScanner();
        Check.True(scanner.TryScanCandidateItemChests(
            leftPath,
            AutoCreateWorldSize.Small,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            out PyramidChestScanResult leftScan,
            out _,
            out _));
        Check.Equal(1, leftScan.Chests.Count);
        Check.Equal(-1, leftScan.Chests[0].TunnelOpeningSide);
        Check.Equal(35, leftScan.Chests[0].TunnelSurfaceDistance);

        Check.True(scanner.TryScanCandidateItemChests(
            rightPath,
            AutoCreateWorldSize.Small,
            AutoCreatePyramidFilterItem.SandstormInABottleMask,
            out PyramidChestScanResult rightScan,
            out _,
            out _));
        Check.Equal(1, rightScan.Chests.Count);
        Check.Equal(1, rightScan.Chests[0].TunnelOpeningSide);
        Check.Equal(36, rightScan.Chests[0].TunnelSurfaceDistance);

    }

    private static void PyramidTunnelTopMeasurement()
    {
        (string Seed, int X, int Y, int OpeningSide, int SurfaceDistance)[] samples =
        [
            ("1253175960", 2558, 301, 1, 23),
            ("1909291907", 1673, 251, -1, 23),
            ("251460947", 2612, 302, 1, 32),
            ("732094897", 1665, 286, -1, 1),
            ("152392711", 1782, 257, -1, 19),
            ("468249785", 2446, 262, 1, 28),
            ("2118316111", 1641, 306, 1, 8),
            ("1165828267", 2606, 299, 1, 19),
            ("1017563744", 2554, 322, 1, 18),
            ("1182504360", 2504, 282, 1, 13),
        ];

        foreach ((string seed, int expectedX, int expectedY, int expectedOpeningSide, int expectedSurfaceDistance) in samples)
        {
            var metadata = new WorldSeedMetadata(seed, SizeCode: 1, DifficultyCode: 0, HasCrimson: true, SpecialSeedMask: 0);
            StageOneReplicaResult result = new StageOneReplicaSimulator().Generate(metadata, TerrariaWorldGenerationVersion.Modern1458);
            Check.True(result.IsComplete);
            PyramidChestSet targetChests = result.State.ScanTargetPyramidChests();
            Check.Equal(1, targetChests.Chests.Count);
            PyramidChest chest = targetChests.Chests[0];
            PyramidCandidate candidate = result.State.PyramidCandidates[chest.CandidateIndex];

            Check.Equal(expectedX, chest.TunnelTopX);
            Check.Equal(expectedY, chest.TunnelTopY);
            Check.Equal(expectedOpeningSide, chest.TunnelOpeningSide);
            Check.Equal(expectedSurfaceDistance, chest.TunnelSurfaceDistance);
            Check.Equal(expectedOpeningSide, Math.Sign(chest.TunnelTopX - candidate.X));
            Check.False(result.State.Tiles[chest.TunnelTopX, chest.TunnelTopY].Active);
        }
    }

    private static async Task WorldFileTransferJourney(CancellationToken cancellationToken)
    {
        using var directory = new TestDirectory();
        byte[] world = CreateMinimalWorld();
        string path = directory.Combine("source.wld");
        await File.WriteAllBytesAsync(path, world, cancellationToken);
        Check.True(RaceWorldFileValidator.IsValidWorldFilePath(path));
        Check.False(RaceWorldFileValidator.IsValidWorldFilePath(directory.Combine("missing.wld")));
        Check.True(RaceWorldFileValidator.TryReadWorldIdentity(path, out RaceWorldIdentity? identity, out string identityDetail));
        Check.Equal(string.Empty, identityDetail);
        Check.Equal("test-world", identity!.Name);
        Check.Equal(24680, identity.WorldId);
        Check.Equal(new Guid("5c52f5aa-80ee-40e7-a6de-afb84ff79025"), identity.UniqueId);

        const string rejectionMessage = "Only this Race world is allowed.";
        var determinism = new RaceDeterminismPackage(
            RaceDeterminismProtocol.CurrentVersion,
            "5c52f5aa80ee40e7a6deafb84ff79025",
            Convert.ToBase64String(Enumerable.Range(0, 32).Select(static value => (byte)value).ToArray()),
            RaceDeterminismProtocol.TerrariaCompatibilityId,
            RaceDeterminismCapability.WorldLock | RaceDeterminismCapability.NpcDirectDrops,
            RaceDeterminismProtocol.CurrentChancePolicyVersion);
        string lockCommand = TerrariaRaceWorldLockService.BuildLockCommand(
            new TerrariaRaceWorldLockTarget(
                path,
                identity.WorldId,
                identity.UniqueId,
                new TerrariaRaceDeterminismConfiguration(
                    determinism.ProtocolVersion,
                    determinism.EpochId,
                    determinism.EntropySeedBase64,
                    determinism.TerrariaCompatibilityId,
                    (int)determinism.EnabledCapabilities,
                    determinism.ChancePolicyVersion,
                    determinism.CreateDigest()),
                TerrariaPlanteraBulbPlan.Empty,
                EntryAllowed: false,
                BossFailurePenaltyEnabled: false,
                BossPenaltyEnabledKinds:
                    RaceBossPenaltyKinds.All & ~RaceBossPenaltyKinds.Plantera,
                BossPenaltySchedule: RaceBossPenalty.DefaultSchedule.Encode()),
            Path.Combine(directory.Path, "Race_Player.plr"),
            rejectionMessage);
        string[] lockParts = lockCommand.Split('\n');
        Check.Equal(18, lockParts.Length);
        Check.Equal("configure", lockParts[0]);
        Check.Equal(Path.GetFullPath(path), Encoding.UTF8.GetString(Convert.FromBase64String(lockParts[1])));
        Check.Equal(identity.WorldId.ToString(System.Globalization.CultureInfo.InvariantCulture), lockParts[2]);
        Check.Equal(identity.UniqueId.ToString("D"), lockParts[3]);
        Check.Equal(Path.Combine(directory.Path, "Race_Player.plr"), Encoding.UTF8.GetString(Convert.FromBase64String(lockParts[4])));
        Check.Equal(rejectionMessage, Encoding.UTF8.GetString(Convert.FromBase64String(lockParts[5])));
        Check.Equal(determinism.EpochId, lockParts[7]);
        Check.Equal(determinism.EntropySeedBase64, lockParts[8]);
        Check.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("0")), lockParts[12]);
        Check.Equal("0", lockParts[13]);
        Check.Equal("0", lockParts[14]);
        Check.Equal(
            (RaceBossPenaltyKinds.All & ~RaceBossPenaltyKinds.Plantera)
                .ToString(System.Globalization.CultureInfo.InvariantCulture),
            lockParts[15]);
        Check.Equal(RaceBossPenalty.DefaultSchedule.Encode(), lockParts[16]);
        Check.Equal(determinism.CreateDigest(), lockParts[17]);
        string[] startParts = TerrariaRaceWorldLockService.BuildStartRaceCommand(
            TimeSpan.FromSeconds(7),
            "将在 {0} 秒后开始").Split('\n');
        Check.Equal(3, startParts.Length);
        Check.Equal("start-race", startParts[0]);
        Check.Equal("7000", startParts[1]);
        Check.Equal("将在 {0} 秒后开始", Encoding.UTF8.GetString(Convert.FromBase64String(startParts[2])));
        string createPlayerCommand = TerrariaRaceWorldLockService.BuildCreatePlayerCommand(
            new TerrariaRaceInitialPlayerConfiguration("Runner", "{ template }", AutoCreatePlayerDifficulty.Hardcore));
        string[] playerParts = createPlayerCommand.Split('\n');
        Check.Equal(4, playerParts.Length);
        Check.Equal("create-player", playerParts[0]);
        Check.Equal("Runner", Encoding.UTF8.GetString(Convert.FromBase64String(playerParts[1])));
        Check.Equal("{ template }", Encoding.UTF8.GetString(Convert.FromBase64String(playerParts[2])));
        Check.Equal(AutoCreatePlayerDifficulty.Hardcore, playerParts[3]);
        Check.Equal("TerrariaSplit.RaceHook.1234", TerrariaRaceWorldLockService.CreatePipeName(1234));
        Check.Equal("TerrariaSplit.RaceHook.5678", TerrariaRaceWorldLockService.CreatePipeName(5678));
        string[] hookStart = TerrariaRaceWorldLockService.BuildStartCommand(
            "TerrariaSplit.RaceHook.1234",
            4321).Split('\n');
        Check.Equal("start", hookStart[0]);
        Check.Equal(
            "TerrariaSplit.RaceHook.1234",
            System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(hookStart[1])));
        Check.Equal("4321", hookStart[2]);

        var store = new RaceWorldFileStore(directory.Combine("server"));
        RaceStoredWorldFile first;
        await using (var stream = new MemoryStream(world))
        {
            first = await store.SaveAsync("a-b-12", " host ", "../race.wld", stream, cancellationToken);
        }
        Check.True(first.WasCreated);
        await using (var stream = new MemoryStream(world))
        {
            RaceStoredWorldFile second = await store.SaveAsync("a-b-12", "host", "race.wld", stream, cancellationToken);
            Check.Equal(first.Path, second.Path);
            Check.Equal(first.Info.Sha256, second.Info.Sha256);
            Check.False(second.WasCreated);
        }
        Check.True(store.TryGetPath("AB12", first.Info, out string storedPath));
        Check.Equal(first.Path, storedPath);
        byte[] replacementWorld = CreateMinimalWorld("replacement-world", 13579);
        RaceStoredWorldFile replacement;
        await using (var stream = new MemoryStream(replacementWorld))
        {
            replacement = await store.SaveAsync("AB12", "host", "replacement.wld", stream, cancellationToken);
        }
        store.DeleteStoredFile("AB12", first.Info);
        Check.False(File.Exists(first.Path));
        Check.True(File.Exists(replacement.Path));
        store.DeleteAllRooms();
        Check.False(File.Exists(replacement.Path));
    }

    private static void WorldSettingsNormalization()
    {
        var settings = new AutoCreateWorldSettings
        {
            WorldSize = "invalid",
            WorldDifficulty = "invalid",
            WorldEvil = "invalid",
            SpecialSeeds = "for the worthy, FOR THE WORTHY, not the bees",
            SecretSeeds = "  first ; second\nfirst  ",
            FixedSeed = "  12345  ",
            EnablePyramidFilter = true,
            PyramidFilterItemMask = int.MaxValue,
            CrimsonDistance = "invalid",
            ResourceFilterItemMask = int.MaxValue,
            ResourceFilterLifeCrystalMinimum = 16,
            ResourceFilterSpelunkerPotionMinimum = 7,
            ResourceFilterFeatherfallPotionMinimum = -1
        };
        SettingsNormalizer.Normalize(new AppSettings { Automation = { AutoCreate = settings } });
        Check.Equal(AutoCreateWorldSize.Small, settings.WorldSize);
        Check.Equal(AutoCreateWorldDifficulty.Classic, settings.WorldDifficulty);
        Check.Equal(AutoCreateWorldEvil.Crimson, settings.WorldEvil);
        Check.Equal(AutoCreateCrimsonDistance.Far, settings.CrimsonDistance);
        Check.True((settings.PyramidFilterItemMask & ~AutoCreatePyramidFilterItem.AllMask) == 0);
        Check.Equal(AutoCreateResourceFilterItem.AllMask, settings.ResourceFilterItemMask);
        Check.Equal(6, settings.ResourceFilterLifeCrystalMinimum);
        Check.Equal(0, settings.ResourceFilterSpelunkerPotionMinimum);
        Check.Equal(0, settings.ResourceFilterFeatherfallPotionMinimum);
        Check.Equal(2, AutoCreateSeedList.Parse(settings.SecretSeeds).Count);
        Check.Equal("12345", settings.FixedSeed);
        Check.True(settings.EnablePyramidFilter);
    }

    private static AutoCreateWorldSettings CandidateFailureSettings()
    {
        return new AutoCreateWorldSettings
        {
            EnableCheats = true,
            EnablePyramidFilter = false,
            PyramidMaximumDepth = 0,
            WorldSize = AutoCreateWorldSize.Small,
            WorldDifficulty = AutoCreateWorldDifficulty.Classic,
            WorldEvil = AutoCreateWorldEvil.Crimson,
            JungleRouteDepth = AutoCreateJungleRouteDepth.Medium
        };
    }

    private static JungleSeedJudgeResult CreateFilterJudgeResult(string seedText, string requestId, JungleSeedJudgeStatus status)
    {
        TerrariaResourceJudgeBuild build = TerrariaResourceJudgeBuilds.Version1461;
        return new JungleSeedJudgeResult(JungleSeedJudgeProtocol.Version, requestId, build.CompatibilityId,
            status, seedText, status == JungleSeedJudgeStatus.Complete ? JungleSeedJudgeDecision.Accepted : null,
            status == JungleSeedJudgeStatus.Complete ? "RequirementsSatisfied" : null,
            97, 97, "FullPrefix", false, 0, 1, 1, 1, 1,
            status == JungleSeedJudgeStatus.Complete ? null : "pass 34 (Beaches): candidate generation failed",
            build.TerrariaVersion, build.GenerationCompatibilityId);
    }

    private sealed record FakeSeedPlan(
        IReadOnlyList<string> PredictedSeeds,
        IReadOnlyList<string> VisibleSeedsAfterClicks);

    private sealed class FakePredictedSeedUi :
        IPyramidSeedRandomizer,
        IPyramidVisibleSeedReader
    {
        private readonly IReadOnlyList<FakeSeedPlan> plans;
        private int nextPlanIndex;
        private FakeSeedPlan? activePlan;
        private int activeClickIndex;
        private string currentSeed = "0";

        public FakePredictedSeedUi(IReadOnlyList<FakeSeedPlan> plans)
        {
            this.plans = plans;
        }

        public int RandomizeClicks { get; private set; }

        public int PredictionReads { get; private set; }

        public string? ReadCurrentSeed() => currentSeed;

        public bool TryPredictNextSeedBatch(
            int count,
            out IReadOnlyList<string> seedTexts,
            out string detail)
        {
            PredictionReads++;
            if (nextPlanIndex >= plans.Count)
            {
                seedTexts = Array.Empty<string>();
                detail = "No fake plan remains.";
                return false;
            }

            activePlan = plans[nextPlanIndex++];
            activeClickIndex = 0;
            seedTexts = activePlan.PredictedSeeds;
            detail = "fake Terraria Main.rand";
            return seedTexts.Count == count;
        }

        public Task<bool> RandomizeVisibleSeedAsync(
            int attempt,
            CancellationToken cancellationToken)
        {
            _ = attempt;
            cancellationToken.ThrowIfCancellationRequested();
            if (activePlan is null ||
                activeClickIndex >= activePlan.VisibleSeedsAfterClicks.Count)
            {
                return Task.FromResult(false);
            }

            currentSeed = activePlan.VisibleSeedsAfterClicks[activeClickIndex++];
            RandomizeClicks++;
            return Task.FromResult(true);
        }

        public Task<PyramidVisibleSeedReadResult> WaitForSeedAfterRandomizeAsync(
            string? previousSeedText,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                string.Equals(currentSeed, previousSeedText, StringComparison.Ordinal)
                    ? PyramidVisibleSeedReadResult.Failed(
                        TerrariaWorldCreationSeedStatus.Seed,
                        1,
                        currentSeed)
                    : PyramidVisibleSeedReadResult.FromSeed(currentSeed, 1));
        }
    }

    private static void RaceSeedCandidateFailureBatch()
    {
        WorldSeedFilterPrediction failed =
            WorldSeedFilterPrediction.CandidateFailure(
                "seed judge status GenerationFailed; seed=100, mode=Classic: pass 34 (Beaches): failed",
                judge: null);
        WorldSeedFilterPrediction accepted =
            WorldSeedFilterPrediction.Accepted(
                "accepted",
                judge: null);
        TerrariaRaceSeedFilterBatchResult mixed =
            TerrariaRaceWorldGenerationService.ClassifySeedFilterBatch(
                [
                    new TerrariaRaceWorldGenerationService.SeedFilterEvaluation(
                        "100",
                        0,
                        failed),
                    new TerrariaRaceWorldGenerationService.SeedFilterEvaluation(
                        "200",
                        1,
                        accepted)
                ]);

        Check.False(mixed.HasFatalError);
        Check.Equal(1, mixed.AcceptedCandidates.Count);
        Check.Equal("200", mixed.AcceptedCandidates[0].SeedText);
        Check.Equal(0, mixed.ConsecutiveCandidateFailures);

        TerrariaRaceSeedFilterBatchResult threshold =
            TerrariaRaceWorldGenerationService.ClassifySeedFilterBatch(
                [
                    new TerrariaRaceWorldGenerationService.SeedFilterEvaluation(
                        "300",
                        0,
                        failed)
                ],
                initialConsecutiveCandidateFailures: 2);

        Check.True(threshold.HasFatalError);
        Check.Equal(3, threshold.ConsecutiveCandidateFailures);
        Check.True(threshold.FatalError.Contains(
            "3 consecutive candidate generation failures",
            StringComparison.Ordinal));
    }

    private class RaceUiElement
    {
        public float Left = 0f;
    }

    private sealed class DerivedRaceUiElement : RaceUiElement
    {
    }

    private sealed class RaceUiLinkPoint
    {
        public int Left = 0;
        public int Right = 0;
        public bool Enabled = false;
    }

    private sealed class RecordingMemoryReader(IntPtr expectedAddress, byte[] expectedBytes) : IProcessMemoryReader
    {
        public bool Is64Bit => false;

        public int ReadBytesCallCount { get; private set; }

        public IntPtr LastReadAddress { get; private set; }

        public int LastReadCount { get; private set; }

        public bool TryReadBytes(IntPtr address, int count, [NotNullWhen(true)] out byte[]? bytes)
        {
            ReadBytesCallCount++;
            LastReadAddress = address;
            LastReadCount = count;
            if (address == expectedAddress && count == expectedBytes.Length)
            {
                bytes = (byte[])expectedBytes.Clone();
                return true;
            }

            bytes = null;
            return false;
        }

        public bool TryReadBool(IntPtr address, out bool value)
        {
            _ = address;
            value = false;
            return false;
        }

        public bool TryReadInt32(IntPtr address, out int value)
        {
            _ = address;
            value = 0;
            return false;
        }

        public bool TryReadDouble(IntPtr address, out double value)
        {
            _ = address;
            value = 0;
            return false;
        }

        public bool TryReadPointer(IntPtr address, out IntPtr value)
        {
            _ = address;
            value = IntPtr.Zero;
            return false;
        }

        public bool TryReadPointerValue(IntPtr address, out IntPtr value)
        {
            _ = address;
            value = IntPtr.Zero;
            return false;
        }

        public IEnumerable<MemoryPage> ExecutablePages() => [];

        public IEnumerable<MemoryPage> ExecutablePrivatePages() => [];
    }

    internal static byte[] CreateMinimalWorld(string worldName = "test-world", int worldId = 24680)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(RaceTerrariaCompatibility.WorldFileVersion);
        writer.Write(0x026369676F6C6572UL);
        writer.Write((uint)0);
        writer.Write((ulong)0);
        writer.Write((short)1);
        long pointerPosition = stream.Position;
        writer.Write(0);
        const short importanceCount = 754;
        writer.Write(importanceCount);
        writer.Write(new byte[(importanceCount + 7) / 8]);
        int headerPosition = checked((int)stream.Position);
        writer.Write(worldName);
        writer.Write("test-seed");
        writer.Write(1_395_864_371_201UL);
        writer.Write(new Guid("5c52f5aa-80ee-40e7-a6de-afb84ff79025").ToByteArray());
        writer.Write(worldId);
        long end = stream.Position;
        stream.Position = pointerPosition;
        writer.Write(headerPosition);
        stream.Position = end;
        return stream.ToArray();
    }

    private static byte[] CreatePyramidPostFilterWorld(int openingSide, int surfaceDistance)
    {
        const int version = 279;
        const int importanceCount = 753;
        const int width = 420;
        const int height = 420;
        const int centerX = 210;
        const int chestY = 130;
        const int surfaceY = 84;
        int tunnelTopY = surfaceY + surfaceDistance;
        var active = new bool[width, height];
        var type = new byte[width, height];
        var wall = new byte[width, height];

        for (int x = 0; x < width; x++)
        {
            for (int y = surfaceY; y < height; y++)
            {
                active[x, y] = true;
                type[x, y] = 53;
            }
        }

        for (int y = 70; y <= 210; y++)
        {
            int halfWidth = y - 69;
            for (int x = Math.Max(0, centerX - halfWidth); x <= Math.Min(width - 1, centerX + halfWidth); x++)
            {
                active[x, y] = true;
                type[x, y] = 151;
                wall[x, y] = 34;
            }
        }

        int normalizedSide = openingSide < 0 ? -1 : 1;
        int outerX = centerX + normalizedSide * 30;
        int innerX = centerX + normalizedSide * 10;
        for (int x = Math.Min(outerX, innerX); x <= Math.Max(outerX, innerX); x++)
        {
            for (int y = tunnelTopY; y <= tunnelTopY + 5; y++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        int pathLength = chestY - tunnelTopY;
        for (int y = tunnelTopY; y <= chestY + 6; y++)
        {
            double progress = Math.Clamp((y - tunnelTopY) / (double)Math.Max(1, pathLength), 0d, 1d);
            int pathX = (int)Math.Round(innerX + (centerX - innerX) * progress);
            for (int x = pathX - 3; x <= pathX + 3; x++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        for (int x = centerX - 15; x <= centerX + 15; x++)
        {
            for (int y = chestY - 10; y <= chestY + 10; y++)
            {
                ClearWithPyramidWall(x, y);
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(version);
        writer.Write(0x026369676F6C6572UL);
        writer.Write((uint)0);
        writer.Write((ulong)0);
        writer.Write((short)3);
        long pointersPosition = stream.Position;
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write((ushort)importanceCount);
        writer.Write(new byte[(importanceCount + 7) / 8]);

        int headerOffset = checked((int)stream.Position);
        writer.Write("pyramid-post-filter-world");
        writer.Write("12345");
        writer.Write((ulong)version);
        writer.Write(Guid.Empty.ToByteArray());
        writer.Write(12345);
        writer.Write(0);
        writer.Write(width * 16);
        writer.Write(0);
        writer.Write(height * 16);
        writer.Write(height);
        writer.Write(width);
        writer.Write(0);
        for (int index = 0; index < 8; index++) writer.Write(false);
        writer.Write(DateTime.UnixEpoch.ToBinary());
        writer.Write((byte)0);
        for (int index = 0; index < 17; index++) writer.Write(0);
        writer.Write(centerX);
        writer.Write(120);
        writer.Write(120d);
        writer.Write(250d);
        writer.Write(0d);
        writer.Write(true);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(40);
        writer.Write(120);
        writer.Write(true);

        int tileOffset = checked((int)stream.Position);
        for (int x = 0; x < width; x++)
        {
            for (int y = 0; y < height; y++)
            {
                byte header = 0;
                if (active[x, y]) header |= 2;
                if (wall[x, y] != 0) header |= 4;
                writer.Write(header);
                if (active[x, y]) writer.Write(type[x, y]);
                if (wall[x, y] != 0) writer.Write(wall[x, y]);
            }
        }

        int chestOffset = checked((int)stream.Position);
        writer.Write((short)1);
        writer.Write((short)40);
        writer.Write(centerX);
        writer.Write(chestY);
        writer.Write(string.Empty);
        writer.Write((short)1);
        writer.Write(TerrariaSplit.Terraria.Automation.PyramidChestItemNames.SandstormInABottle);
        writer.Write((byte)0);
        for (int slot = 1; slot < 40; slot++) writer.Write((short)0);

        long end = stream.Position;
        stream.Position = pointersPosition;
        writer.Write(headerOffset);
        writer.Write(tileOffset);
        writer.Write(chestOffset);
        stream.Position = end;
        return stream.ToArray();

        void ClearWithPyramidWall(int x, int y)
        {
            active[x, y] = false;
            type[x, y] = 0;
            wall[x, y] = 34;
        }
    }

    private static byte[] CreatePostFilterWorld(
        int width,
        int height,
        int spawnTileX,
        int dungeonTileX,
        int crimsonTileX)
    {
        const int version = 279;
        const int importanceCount = 753;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(version);
        writer.Write(0x026369676F6C6572UL);
        writer.Write((uint)0);
        writer.Write((ulong)0);
        writer.Write((short)3);
        long pointersPosition = stream.Position;
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write((ushort)importanceCount);
        writer.Write(new byte[(importanceCount + 7) / 8]);

        int headerOffset = checked((int)stream.Position);
        writer.Write("post-filter-world");
        writer.Write("12345");
        writer.Write((ulong)version);
        writer.Write(Guid.Empty.ToByteArray());
        writer.Write(12345);
        writer.Write(0);
        writer.Write(width * 16);
        writer.Write(0);
        writer.Write(height * 16);
        writer.Write(height);
        writer.Write(width);
        writer.Write(0); // classic
        for (int index = 0; index < 8; index++) writer.Write(false);
        writer.Write(DateTime.UnixEpoch.ToBinary());
        writer.Write((byte)0);
        for (int index = 0; index < 17; index++) writer.Write(0);
        writer.Write(spawnTileX);
        writer.Write(250);  // spawn y
        writer.Write(300d);
        writer.Write(500d);
        writer.Write(0d);
        writer.Write(true);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(dungeonTileX);
        writer.Write(250); // dungeon y
        writer.Write(true);

        int tileOffset = checked((int)stream.Position);
        for (int x = 0; x < width; x++)
        {
            if (x == crimsonTileX)
            {
                writer.Write((byte)0x82); // active tile, Int16 RLE
                writer.Write((byte)203);  // Crimstone
                writer.Write((short)(height - 1));
            }
            else
            {
                writer.Write((byte)0x80); // empty tile, Int16 RLE
                writer.Write((short)(height - 1));
            }
        }

        int chestOffset = checked((int)stream.Position);
        writer.Write((short)0);
        writer.Write((short)40);
        long end = stream.Position;
        stream.Position = pointersPosition;
        writer.Write(headerOffset);
        writer.Write(tileOffset);
        writer.Write(chestOffset);
        stream.Position = end;
        return stream.ToArray();
    }
}
