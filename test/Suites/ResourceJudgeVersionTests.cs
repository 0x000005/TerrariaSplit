using System.Runtime.InteropServices;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Localization;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.Processes;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Tests;

internal static class ResourceJudgeVersionTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("ABI8 resource filtering maps game groups and isolates generation fingerprints in world pools", TestSuite.Core, VersionAndLayoutJourney);
        yield return TestCase.Sync("ABI8 resource responses reject cross-version stale and incomplete metadata", TestSuite.Core, ResponseJourney);
        yield return TestCase.Async("ABI8 foreground and background filters forward the selected backend independently", TestSuite.Core, PipelineJourney);
        yield return TestCase.Async("native ABI8 switches both versions and preserves metadata under concurrent full-prefix calls", TestSuite.Native, NativeJourney, timeoutSeconds: 180);
        yield return TestCase.Async("ABI8 dungeon tree and hook settings survive persistence and reach foreground and background calls", TestSuite.Core, NewFilterJourney);
        yield return TestCase.Async("ABI8 dungeon entrance all and none skip filtering without changing selection or master switches", TestSuite.Core, DungeonSelectionJourney);
        yield return TestCase.Sync("ABI8 filter tiers scale extremely deep jungles and far Crimson while preserving pyramid choices", TestSuite.Core, FilterTierJourney);
        yield return TestCase.Async("native ABI8 evaluates new filters and exact-zero upward pyramid depth", TestSuite.Native, NewFilterNativeJourney, timeoutSeconds: 120);
    }

    private static void VersionAndLayoutJourney()
    {
        Check.Equal(72, Marshal.SizeOf<JungleSeedJudgeNativeClient.NativeRequirements>());
        string[] fields = ["Size", "PyramidItemMask", "PyramidGoldMinimum", "PyramidMaximumDepth", "CrimsonMaximumDistance",
            "JungleMinimumY", "JungleItemMask", "LifeCrystalMinimum", "SpelunkerPotionMinimum", "FeatherfallPotionMinimum",
            "StarfuryMaximumDistance", "FinchStaffMaximumDistance", "WorldSize", "Evil", "TerrariaVersion",
            "DungeonEntranceMask", "TreeScoreMinimum", "HookGemMask"];
        for (int index = 0; index < fields.Length; index++)
            Check.Equal(index * 4, Marshal.OffsetOf<JungleSeedJudgeNativeClient.NativeRequirements>(fields[index]).ToInt32());
        Check.Equal(TerrariaResourceJudgeVersion.Version1461, new ResourceJudgeRequirements(PyramidItemMask: 7).TargetBuild.Version);
        Check.Equal(TerrariaResourceJudgeVersion.Version1461, new ResourceJudgeRequirements(PyramidItemMask: 7,
            TerrariaVersion: TerrariaResourceJudgeVersion.Default).TargetBuild.Version);
        Check.Throws<ArgumentOutOfRangeException>(() => new ResourceJudgeRequirements(PyramidItemMask: 7,
            TerrariaVersion: (TerrariaResourceJudgeVersion)1460).Validate());

        AutoCreateWorldSettings settings = Settings();
        Check.Equal(TerrariaFeatureSupport.Supported,
            TerrariaFeatureCatalog.Resolve(TerrariaFeature.SeedFiltering, "1.4.6.2").Support);
        var signatures = new HashSet<string>();
        foreach ((string game, TerrariaResourceJudgeVersion expected) in Mappings())
        {
            TerrariaResourceJudgeBuild build = TerrariaResourceJudgeBuilds.ForGameVersion(game);
            Check.Equal(expected, build.Version);
            var q = WorldSeedFilterEvaluator.RequestedRequirements(settings, expected);
            var native = new JungleSeedJudgeNativeClient.NativeRequirements(q);
            Check.Equal(72u, native.Size);
            Check.Equal((int)expected, native.TerrariaVersion);
            string signature = WorldPoolSignature.From(settings, LanguageNames.English, game);
            Check.True(signature.Contains(build.GenerationCompatibilityId, StringComparison.Ordinal));
            Check.True(signature.Contains("resourceFilterV8", StringComparison.Ordinal));
            Check.True(signatures.Add(signature));
        }
        Check.Throws<InvalidOperationException>(() => TerrariaResourceJudgeBuilds.ForGameVersion("unreadable"));
        Check.True(WorldPoolSignature.From(settings, LanguageNames.English, "unreadable").Contains("generation=unavailable", StringComparison.Ordinal));
        string original = WorldPoolSignature.From(settings, LanguageNames.English, "1.4.6.1");
        Check.True(TerrariaResourceJudgeBuilds.Version1461.CompatibilityId.EndsWith("-v8-dungeon-tree-hook-v2-resource-union", StringComparison.Ordinal));
        Check.False(original.Contains("pyramidDepthModel=", StringComparison.Ordinal));
        AutoCreateWorldSettings depthSettings = Settings();
        depthSettings.PyramidMaximumDepth = 15;
        Check.True(WorldPoolSignature.From(depthSettings, LanguageNames.English, "1.4.6.1")
            .Contains("pyramidDepthModel=sky2x3-up-floor-v2", StringComparison.Ordinal));
        depthSettings.EnablePyramidFilter = false;
        Check.False(WorldPoolSignature.From(depthSettings, LanguageNames.English, "1.4.6.1")
            .Contains("pyramidDepthModel=", StringComparison.Ordinal));
        depthSettings.EnablePyramidFilter = true;
        depthSettings.PyramidMaximumDepth = AutoCreatePyramidFilterDepth.OpenAir;
        Check.True(WorldPoolSignature.From(depthSettings, LanguageNames.English, "1.4.6.1")
            .Contains("pyramidMaxDepth=-1;pyramidDepthModel=", StringComparison.Ordinal));
        var openAir = WorldSeedFilterEvaluator.RequestedRequirements(depthSettings);
        openAir.Validate();
        Check.Equal(-1, new JungleSeedJudgeNativeClient.NativeRequirements(openAir).PyramidMaximumDepth);
        Check.Equal(53, openAir.EndPass);
        Check.False(openAir.PyramidFastEligible);
        new ResourceJudgeRequirements(PyramidMaximumDepth: -1).Validate();
        Check.Throws<ArgumentOutOfRangeException>(() => new ResourceJudgeRequirements(PyramidMaximumDepth: -2).Validate());
        foreach (Action<AutoCreateWorldSettings> change in new Action<AutoCreateWorldSettings>[]
        {
            s => s.WorldSize = AutoCreateWorldSize.Large, s => s.WorldEvil = AutoCreateWorldEvil.Corruption,
            s => s.WorldDifficulty = AutoCreateWorldDifficulty.Master, s => s.PyramidFilterItemMask = 1,
            s => s.PyramidFilterCoinPileMinimum = 3, s => s.FixedSeed = "123",
            s => s.DungeonEntranceMask = 6, s => s.TreeScoreMinimum = 150, s => s.HookGemMask = 60
        })
        {
            AutoCreateWorldSettings changed = Settings(); change(changed);
            Check.False(original == WorldPoolSignature.From(changed, LanguageNames.English, "1.4.6.1"));
        }
    }

    private static async Task NewFilterJourney(CancellationToken token)
    {
        AutoCreateWorldSettings settings = Settings();
        settings.EnablePyramidFilter = false;
        settings.RequireCrimsonBetweenDungeonAndSpawn = false;
        settings.DungeonEntranceMask = 6;
        settings.TreeScoreMinimum = 150;
        settings.HookGemMask = AutoCreateHookGem.AtOrAbove(8);
        Check.True(WorldSeedFilterEvaluator.IsEnabledFor(settings));
        var app = new AppSettings();
        app.Automation.AutoCreate = settings;
        app.Race.WorldSetup.DungeonEntranceMask = 5;
        app.Race.WorldSetup.TreeScoreMinimum = 200;
        app.Race.WorldSetup.HookGemMask = 48;
        AppSettings clone = AppSettingsCloner.Clone(app);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(clone))!;
        SettingsSectionNormalizer.NormalizeAutoCreate(restored.Automation.AutoCreate);
        Check.Equal(150, restored.Automation.AutoCreate.TreeScoreMinimum);
        Check.Equal(6, restored.Automation.AutoCreate.DungeonEntranceMask);
        Check.Equal(56, restored.Automation.AutoCreate.HookGemMask);
        Check.Equal(5, restored.Race.WorldSetup.DungeonEntranceMask);
        Check.Equal(200, restored.Race.WorldSetup.TreeScoreMinimum);
        Check.Equal(48, restored.Race.WorldSetup.HookGemMask);
        var q = WorldSeedFilterEvaluator.RequestedRequirements(restored.Automation.AutoCreate);
        q.Validate();
        Check.Equal(93, q.EndPass);
        Check.False(q.PyramidFastEligible);
        var native = new JungleSeedJudgeNativeClient.NativeRequirements(q);
        Check.Equal(6, native.DungeonEntranceMask); Check.Equal(150, native.TreeScoreMinimum); Check.Equal(56, native.HookGemMask);
        Check.Equal(32, new ResourceJudgeRequirements(DungeonEntranceMask: 1, CrimsonMaximumDistance: 525).EndPass);
        Check.Equal(97, new ResourceJudgeRequirements(TreeScoreMinimum: 100, LifeCrystalMinimum: 1).EndPass);
        Check.Throws<ArgumentOutOfRangeException>(() => new ResourceJudgeRequirements(DungeonEntranceMask: 8).Validate());
        Check.Throws<ArgumentOutOfRangeException>(() => new ResourceJudgeRequirements(TreeScoreMinimum: -1).Validate());
        Check.Throws<ArgumentOutOfRangeException>(() => new ResourceJudgeRequirements(HookGemMask: 64).Validate());
        Check.True(new[] { 1, 2, 4, 8, 16, 32 }.Select(AutoCreateHookGem.AtOrAbove).SequenceEqual(new[] { 63, 62, 60, 56, 48, 32 }));
        int calls = 0;
        var client = new JungleSeedJudgeNativeClient((seed, _, id, requested, threads) =>
        {
            Check.Equal(q, requested); calls++;
            return Result(seed, id, requested, threads);
        }, TimeSpan.FromSeconds(5), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(client);
        Check.True((await evaluator.EvaluateAsync(settings, "0", TerrariaResourceJudgeVersion.Version1461, token)).AcceptSeed);
        using var background = new WorldPoolSeedFilter(1, client, () => "0");
        Check.Equal(1, (await background.FilterBatchAsync(settings, TerrariaResourceJudgeVersion.Version1461, token)).AcceptedSeeds.Count);
        Check.Equal(2, calls);
        var race = Race.Contracts.RaceCheatSettings.Disabled with
        { Enabled = true, DungeonEntranceMask = 6, TreeScoreMinimum = 150, HookGemMask = 56 };
        var world = new Race.Contracts.RaceWorldSettings("1.4.6.1", 1, 1, true, 0, race);
        Check.True(Race.Client.RaceWorldSettingsFactory.HasActiveFilters(world));
        var converted = Race.Client.RaceWorldSettingsFactory.ToAutoCreateWorldSettings(world);
        Check.Equal(6, converted.DungeonEntranceMask); Check.Equal(150, converted.TreeScoreMinimum); Check.Equal(56, converted.HookGemMask);
    }

    private static async Task DungeonSelectionJourney(CancellationToken token)
    {
        int calls = 0;
        var client = new JungleSeedJudgeNativeClient((seed, _, id, q, threads) =>
        {
            calls++;
            return Result(seed, id, q, threads);
        }, TimeSpan.FromSeconds(5), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(client);
        AutoCreateWorldSettings settings = Settings();
        settings.EnablePyramidFilter = false;
        settings.RequireCrimsonBetweenDungeonAndSpawn = false;
        string unfilteredSignature = WorldPoolSignature.From(settings);
        for (int mask = 0; mask <= 7; mask++)
        {
            settings.DungeonEntranceMask = mask;
            SettingsSectionNormalizer.NormalizeAutoCreate(settings);
            bool active = mask is > 0 and < 7;
            Check.True(settings.EnableCheats);
            Check.Equal(mask, settings.DungeonEntranceMask);
            Check.Equal(active, WorldSeedFilterEvaluator.IsEnabledFor(settings));
            Check.Equal(active ? mask : 0, WorldSeedFilterEvaluator.RequestedRequirements(settings).DungeonEntranceMask);
            Check.Equal(active ? UI.Rendering.CheatFilterIndicatorLevel.Terrain : UI.Rendering.CheatFilterIndicatorLevel.Pyramid,
                UI.Rendering.CheatFilterIndicator.Resolve(settings));
            int previousCalls = calls;
            Check.True((await evaluator.EvaluateAsync(settings, "0", TerrariaResourceJudgeVersion.Version1461, token)).AcceptSeed);
            Check.Equal(active ? previousCalls + 1 : previousCalls, calls);
            if (!active) Check.Equal(unfilteredSignature, WorldPoolSignature.From(settings));

            var cheats = Race.Contracts.RaceCheatSettings.Disabled with { Enabled = true, DungeonEntranceMask = mask };
            var world = new Race.Contracts.RaceWorldSettings("1.4.6.1", 1, 1, true, 0, cheats);
            Check.Equal(active, Race.Client.RaceWorldSettingsFactory.HasActiveFilters(world));
            Check.Equal(mask, Race.Client.RaceWorldSettingsFactory.ToAutoCreateWorldSettings(world).DungeonEntranceMask);
            Check.True(cheats.Enabled);
            Check.Equal(active ? UI.Rendering.CheatFilterIndicatorLevel.Terrain : UI.Rendering.CheatFilterIndicatorLevel.Pyramid,
                UI.Rendering.CheatFilterIndicator.Resolve(cheats));
        }
        settings.TreeScoreMinimum = 150;
        settings.DungeonEntranceMask = 0;
        string withTree = WorldPoolSignature.From(settings);
        settings.DungeonEntranceMask = 7;
        Check.Equal(withTree, WorldPoolSignature.From(settings));
        Check.Equal(0, WorldSeedFilterEvaluator.RequestedRequirements(settings).DungeonEntranceMask);
        Check.Equal(7, settings.DungeonEntranceMask);
        Check.Equal("Hellevator gems", AutoCreateHookGem.Label(0));
    }

    private static void FilterTierJourney()
    {
        Check.Sequence(new[] { 0, 30, 20, 10, 2 }, AutoCreatePyramidFilterDepth.All);
        Check.Sequence(new[] { 0, 1, 2, 3, 4 }, AutoCreatePyramidCoinPileMinimum.All);
        foreach (var (size, jungleY, crimsonFar) in new[]
        {
            (AutoCreateWorldSize.Small, 850, 1500),
            (AutoCreateWorldSize.Medium, 1275, 2285),
            (AutoCreateWorldSize.Large, 1700, 3000)
        })
        {
            AutoCreateWorldSettings settings = Settings();
            settings.WorldSize = size;
            settings.JungleRouteDepth = AutoCreateJungleRouteDepth.ExtremelyDeep;
            settings.RequireCrimsonBetweenDungeonAndSpawn = true;
            settings.CrimsonDistance = AutoCreateCrimsonDistance.Far;
            settings.PyramidFilterCoinPileMinimum = 4;
            settings.PyramidMaximumDepth = 10;
            SettingsSectionNormalizer.NormalizeAutoCreate(settings);
            ResourceJudgeRequirements q = WorldSeedFilterEvaluator.RequestedRequirements(settings);
            q.Validate();
            Check.Equal(jungleY, q.JungleMinimumY);
            Check.Equal(crimsonFar, q.CrimsonMaximumDistance);
            Check.Equal(4, q.PyramidGoldMinimum);
            Check.Equal(10, q.PyramidMaximumDepth);
            var cheats = Race.Contracts.RaceCheatSettings.Disabled with
            {
                Enabled = true, PyramidEnabled = true, PyramidMaximumDepth = 10, PyramidCoinPileMinimum = 4,
                JungleRouteDepth = AutoCreateJungleRouteDepth.ExtremelyDeep, CrimsonEnabled = true,
                CrimsonDistance = AutoCreateCrimsonDistance.Far
            };
            var world = new Race.Contracts.RaceWorldSettings("1.4.6.1", q.WorldSize, 1, true, 0, cheats);
            var raceSettings = Race.Client.RaceWorldSettingsFactory.ToAutoCreateWorldSettings(world);
            Check.Equal(q, WorldSeedFilterEvaluator.RequestedRequirements(raceSettings));
            Check.True(WorldPoolSignature.From(settings).Contains("maximumDistance=" + crimsonFar, StringComparison.Ordinal));
        }
        AutoCreateWorldSettings oldShallow = Settings();
        oldShallow.PyramidMaximumDepth = 15;
        SettingsSectionNormalizer.NormalizeAutoCreate(oldShallow);
        Check.Equal(20, oldShallow.PyramidMaximumDepth);
        Check.Equal(20, WorldSeedFilterEvaluator.RequestedRequirements(oldShallow).PyramidMaximumDepth);
        Check.True(AutoCreatePyramidFilterDepth.Matches(10, 10));
        Check.False(AutoCreatePyramidFilterDepth.Matches(11, 10));
        Check.True(AutoCreatePyramidFilterDepth.Matches(20, 20));
        Check.False(AutoCreatePyramidFilterDepth.Matches(21, 20));
    }

    private static async Task NewFilterNativeJourney(CancellationToken token)
    {
        var client = new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(), TimeSpan.FromSeconds(60));
        foreach (var version in new[] { TerrariaResourceJudgeVersion.Version1458, TerrariaResourceJudgeVersion.Version1461 })
            foreach (var q in new ResourceJudgeRequirements[]
            {
                new(DungeonEntranceMask: 6, TerrariaVersion: version), new(TreeScoreMinimum: 150, TerrariaVersion: version),
                new(HookGemMask: 60, TerrariaVersion: version), new(DungeonEntranceMask: 7, TreeScoreMinimum: 100, HookGemMask: 63, TerrariaVersion: version)
            })
                await CheckNative(client, q, JungleSeedJudgeGameMode.Classic, token);
        foreach (string seed in new[] { "85", "1621" })
        {
            var q = new ResourceJudgeRequirements(PyramidItemMask: 7, PyramidMaximumDepth: -1);
            var result = await client.AnalyzeAsync(seed, JungleSeedJudgeGameMode.Classic, token, q, threads: 1);
            Check.True(result.Complete);
            Check.Equal(seed == "85" ? JungleSeedJudgeDecision.Accepted : JungleSeedJudgeDecision.Rejected, result.Decision!.Value);
        }
    }

    private static void ResponseJourney()
    {
        string Serialize(JungleSeedJudgeResult result) => JsonSerializer.Serialize(result,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        foreach (TerrariaResourceJudgeVersion version in new[] { TerrariaResourceJudgeVersion.Version1458, TerrariaResourceJudgeVersion.Version1461 })
        {
            var q = new ResourceJudgeRequirements(PyramidItemMask: 7, TerrariaVersion: version);
            JungleSeedJudgeResult response = Result("0", "test", q, 1);
            Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(response), "test", version).Complete);
            TerrariaResourceJudgeBuild other = TerrariaResourceJudgeBuilds.ForVersion(version == TerrariaResourceJudgeVersion.Version1458
                ? TerrariaResourceJudgeVersion.Version1461 : TerrariaResourceJudgeVersion.Version1458);
            foreach (JungleSeedJudgeResult wrong in new[]
            {
                response with { ProtocolVersion = 6 }, response with { CompatibilityId = other.CompatibilityId },
                response with { CompatibilityId = "terraria-" + q.TargetBuild.TerrariaVersion + "-resource-judge-filter-v7-sizes-pass97" },
                response with { CompatibilityId = "terraria-" + q.TargetBuild.TerrariaVersion + "-resource-judge-filter-v7-sizes-pass97-sky2x3-floor-v1" },
                response with { CompatibilityId = "terraria-" + q.TargetBuild.TerrariaVersion + "-resource-judge-filter-v7-sizes-pass97-sky2x3-up-floor-v1" },
                response with { TerrariaVersion = other.TerrariaVersion }, response with { GenerationCompatibilityId = other.GenerationCompatibilityId },
                response with { TerrariaVersion = null }, response with { GenerationCompatibilityId = null }
            })
                Check.Throws<InvalidDataException>(() => JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(wrong), "test", version));
            Check.Throws<InvalidDataException>(() => JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(response), "different-id", version));
            JungleSeedJudgeResult failure = response with { Status = JungleSeedJudgeStatus.GenerationFailed,
                Decision = null, TerrariaVersion = null, GenerationCompatibilityId = null, Detail = "native generation failed" };
            Check.Equal(JungleSeedJudgeStatus.GenerationFailed,
                JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(failure), "test", version).Status);
            Check.True(JungleSeedJudgeProtocolSerializer.DeserializeResponse(Serialize(response with
                { RequestedThreads = 8, AvailableThreads = 16, Threads = 6 }), "test", version).Complete);
        }
    }

    private static async Task PipelineJourney(CancellationToken token)
    {
        var recorded = new List<TerrariaResourceJudgeVersion>();
        var client = new JungleSeedJudgeNativeClient((seed, _, id, q, threads) =>
        {
            recorded.Add(q.TerrariaVersion);
            return Result(seed, id, q, threads);
        }, TimeSpan.FromSeconds(5), new SemaphoreSlim(1, 1));
        using var evaluator = new WorldSeedFilterEvaluator(client);
        foreach ((string game, TerrariaResourceJudgeVersion expected) in Mappings())
        {
            var loop = new PyramidSeedPreScreenLoop(evaluator, _ => { });
            var ui = new SeedUi();
            Check.True((await loop.RunAsync(Settings(), TerrariaMenuProfile.FromVersion(game), ui, ui, token)).Accepted);
            Check.Equal(expected, recorded[^1]);
            // A foreground 1461 process must not choose the backend for a 1449/1458 server.
            var server = new TerrariaServerTarget("TerrariaServer.exe", game);
            using var background = new WorldPoolSeedFilter(1, client, () => "11");
            Check.Equal(1, (await background.FilterBatchAsync(Settings(), server.FilteringBuild.Version, token)).AcceptedSeeds.Count);
            Check.Equal(expected, recorded[^1]);
        }
        Check.Equal(Mappings().Count() * 2, recorded.Count);
    }

    private static async Task NativeJourney(CancellationToken token)
    {
        var client = new JungleSeedJudgeNativeClient(JungleSeedJudgeNativeLibraryLocator.ResolvePath(), TimeSpan.FromSeconds(60));
        foreach (TerrariaResourceJudgeVersion version in new[] { TerrariaResourceJudgeVersion.Version1458, TerrariaResourceJudgeVersion.Version1461 })
        {
            for (int size = 1; size <= 3; size++) for (int evil = 1; evil <= 2; evil++)
                await CheckNative(client, new(PyramidItemMask: 7, WorldSize: size, Evil: evil, TerrariaVersion: version), JungleSeedJudgeGameMode.Classic, token);
            foreach (JungleSeedJudgeGameMode mode in new[] { JungleSeedJudgeGameMode.Expert, JungleSeedJudgeGameMode.Master, JungleSeedJudgeGameMode.Journey })
                await CheckNative(client, new(PyramidItemMask: 7, TerrariaVersion: version), mode, token);
        }
        await CheckNative(client, new(PyramidItemMask: 7, TerrariaVersion: TerrariaResourceJudgeVersion.Default), JungleSeedJudgeGameMode.Classic, token);
        await CheckNative(client, new(PyramidItemMask: 7, TerrariaVersion: TerrariaResourceJudgeVersion.Version1458), JungleSeedJudgeGameMode.Classic, token);
        JungleSeedJudgeResult[] full = await Task.WhenAll(new[] { TerrariaResourceJudgeVersion.Version1458, TerrariaResourceJudgeVersion.Version1461 }
            .Select(version => CheckNative(client, new(LifeCrystalMinimum: 1, TerrariaVersion: version), JungleSeedJudgeGameMode.Classic, token)));
        Check.True(full.All(result => result.CheckpointPassIndex == 97));
        Check.False(full[0].GenerationCompatibilityId == full[1].GenerationCompatibilityId);
    }

    private static async Task<JungleSeedJudgeResult> CheckNative(JungleSeedJudgeNativeClient client, ResourceJudgeRequirements q,
        JungleSeedJudgeGameMode mode, CancellationToken token)
    {
        JungleSeedJudgeResult result = await client.AnalyzeAsync("0", mode, token, q, threads: 1);
        Check.True(result.Complete);
        Check.Equal(q.TargetBuild.TerrariaVersion, result.TerrariaVersion);
        Check.Equal(q.TargetBuild.GenerationCompatibilityId, result.GenerationCompatibilityId);
        Check.Equal(q.TargetBuild.CompatibilityId, result.CompatibilityId);
        Check.Equal(q.EndPass, result.PlannedEndPass);
        Check.Equal(1, result.Threads);
        return result;
    }

    private static JungleSeedJudgeResult Result(string seed, string id, ResourceJudgeRequirements q, int threads) =>
        new(JungleSeedJudgeProtocol.Version, id, q.TargetBuild.CompatibilityId, JungleSeedJudgeStatus.Complete,
            seed, JungleSeedJudgeDecision.Accepted, "RequirementsSatisfied", q.EndPass, q.EndPass,
            q.PyramidFastEligible ? "PyramidFast" : "FullPrefix", false, threads, 16, threads, 1, 1,
            TerrariaVersion: q.TargetBuild.TerrariaVersion, GenerationCompatibilityId: q.TargetBuild.GenerationCompatibilityId);

    private static AutoCreateWorldSettings Settings() => new()
    {
        EnableCheats = true, EnablePyramidFilter = true, PyramidFilterItemMask = 7, PyramidMaximumDepth = 0, HookGemMask = 0,
        WorldSize = AutoCreateWorldSize.Small, WorldEvil = AutoCreateWorldEvil.Crimson,
        WorldDifficulty = AutoCreateWorldDifficulty.Classic, JungleRouteDepth = AutoCreateJungleRouteDepth.None
    };

    private static IEnumerable<(string Game, TerrariaResourceJudgeVersion Version)> Mappings()
    {
        yield return ("1.4.4.9", TerrariaResourceJudgeVersion.Version1458);
        yield return ("1.4.5.8", TerrariaResourceJudgeVersion.Version1458);
        yield return ("1.4.6", TerrariaResourceJudgeVersion.Version1461);
        yield return ("1.4.6.1", TerrariaResourceJudgeVersion.Version1461);
        yield return ("1.4.6.2", TerrariaResourceJudgeVersion.Version1461);
    }

    private sealed class SeedUi : IPyramidSeedRandomizer, IPyramidVisibleSeedReader
    {
        private int seed = 10;
        public string ReadCurrentSeed() => seed.ToString();
        public bool TryPredictNextSeedBatch(int count, out IReadOnlyList<string> seeds, out string detail)
        {
            seeds = Enumerable.Range(seed + 1, count).Select(value => value.ToString()).ToArray(); detail = "predicted"; return true;
        }
        public Task<bool> RandomizeVisibleSeedAsync(int attempt, CancellationToken token) { seed++; return Task.FromResult(true); }
        public Task<PyramidVisibleSeedReadResult> WaitForSeedAfterRandomizeAsync(string? previous, CancellationToken token) =>
            Task.FromResult(PyramidVisibleSeedReadResult.FromSeed(seed.ToString(), 1));
    }
}
