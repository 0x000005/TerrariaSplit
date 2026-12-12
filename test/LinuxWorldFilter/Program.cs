using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Filtering;

// Native-only smoke: a missing native dependency is a failure, never a skip.
if (!OperatingSystem.IsLinux() || args.Length is < 1 or > 2)
    throw new InvalidOperationException("Usage on Linux: TerrariaSplit.LinuxWorldFilter.Smoke <ABI8-library.so> [report.json]");

string library = Path.GetFullPath(args[0]);
if (!File.Exists(library)) throw new FileNotFoundException("A real Linux ABI8 library is required.", library);
var filter = new LinuxWorldSeedFilter(library);
var settings = new AutoCreateWorldSettings
{
    EnableSeedFiltering = true,
    EnablePyramidFilter = false,
    RequireCrimsonBetweenDungeonAndSpawn = false,
    JungleRouteDepth = AutoCreateJungleRouteDepth.None,
    HookGemMask = 0,
    ResourceFilterLifeCrystalMinimum = 1,
    WorldSize = AutoCreateWorldSize.Small,
    WorldDifficulty = AutoCreateWorldDifficulty.Classic,
    WorldEvil = AutoCreateWorldEvil.Crimson
};
var metadata = new TerrariaWorldSeedMetadata("0", 1, 1, true, 0);
var checks = new List<object>();

async Task Check(string name, LinuxWorldSeedFilter target, string version,
    bool expectedAvailable, bool expectedAccepted, TerrariaWorldSeedMetadata? candidate = null)
{
    LinuxSeedFilterResult result = await target.EvaluateAsync(settings, candidate ?? metadata, version, CancellationToken.None);
    if (result.Available != expectedAvailable || result.Accepted != expectedAccepted)
        throw new InvalidDataException($"{name}: expected available={expectedAvailable}, accepted={expectedAccepted}; actual {result}");
    checks.Add(new { name, version, result.Available, result.Accepted, result.Diagnostic });
    Console.WriteLine($"PASS {name}: {result.Diagnostic}");
}

await Check("Linux-1458-outside-family", filter, "1.4.5.8", false, false);
await Check("Linux-1470-uses-1461", filter, "1.4.7.0", true, true);
await Check("Linux-150-uses-1461", filter, "1.5.0", true, true);
await Check("Linux-146-base-P97", filter, "1.4.6", true, true);
await Check("ABI8-1461-P97-accepted", filter, "1.4.6.1", true, true);
await Check("Linux-1462-P97", filter, "1.4.6.2", true, true);
await Check("Linux-unlisted-146-patch-P97", filter, "v1.4.6.99", true, true);
settings.SpecialSeeds = AutoCreateSpecialWorldSeed.Drunk;
await Check("mismatching-special-options-are-rejected", filter, "1.4.6.2", false, false);
await Check("special-seed-uses-visible-number", filter, "1.4.6.2", true, true, metadata with
{
    SeedText = "drunk|0",
    SpecialSeedMask = TerrariaWorldSeedOptions.SpecialSeedMask(settings.SpecialSeeds)
});
settings.SpecialSeeds = string.Empty;
settings.TreeScoreMinimum = int.MaxValue;
await Check("ABI8-resource-rejected", filter, "1.4.6.1", true, false);
settings.TreeScoreMinimum = 0;
await Check("unsupported-version-fails-closed", filter, "1.3.5.3", false, false);
await Check("metadata-mismatch-fails-closed", filter, "1.4.6.1", false, false, metadata with { SizeCode = 3 });
var missing = new LinuxWorldSeedFilter(Path.Combine(Path.GetDirectoryName(library)!, "missing-native-library.so"));
await Check("missing-library-fails-closed", missing, "1.4.6.1", false, false);
settings.EnableSeedFiltering = false;
await Check("disabled-filters-do-not-load-library", missing, "1.4.6.1", true, true);
settings.EnableSeedFiltering = true;
AutoCreateWorldSettings rejectedSettings = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
rejectedSettings.TreeScoreMinimum = int.MaxValue;
AutoCreateWorldSettings corruptionSettings = AppSettingsCloner.CloneAutoCreateWorldSettings(settings);
corruptionSettings.WorldEvil = AutoCreateWorldEvil.Corruption;
LinuxWorldSeedCandidate[] batch =
[
    new(rejectedSettings, metadata),
    new(AppSettingsCloner.CloneAutoCreateWorldSettings(settings), metadata),
    new(AppSettingsCloner.CloneAutoCreateWorldSettings(settings), metadata with { SizeCode = 3 }),
    new(corruptionSettings, metadata with { HasCrimson = false })
];
Stopwatch batchClock = Stopwatch.StartNew();
IReadOnlyList<LinuxSeedFilterResult> batchResults = await filter.EvaluateBatchAsync(batch, "1.4.6.1", CancellationToken.None);
bool[] expectedAvailable = [true, true, false, true];
bool[] expectedAccepted = [false, true, false, true];
if (batchResults.Count != batch.Length) throw new InvalidDataException("Batch result count did not match the candidates.");
for (int index = 0; index < batchResults.Count; index++)
{
    if (batchResults[index].Available != expectedAvailable[index] || batchResults[index].Accepted != expectedAccepted[index])
        throw new InvalidDataException($"Batch result order or candidate isolation failed at {index}: {batchResults[index]}");
}
checks.Add(new { name = "batch-order-and-resolved-evil-isolation", durationMs = batchClock.Elapsed.TotalMilliseconds, results = batchResults });
Console.WriteLine("PASS batch-order-and-resolved-evil-isolation");
if ((await filter.EvaluateBatchAsync([], "1.4.6.1", CancellationToken.None)).Count != 0)
    throw new InvalidDataException("An empty candidate batch returned results.");
checks.Add(new { name = "empty-batch" });
Console.WriteLine("PASS empty-batch");
using (var cancellation = new CancellationTokenSource())
{
    cancellation.Cancel();
    try
    {
        await filter.EvaluateAsync(settings, metadata, "1.4.6.1", cancellation.Token);
        throw new InvalidDataException("A cancelled request did not observe cancellation.");
    }
    catch (OperationCanceledException)
    {
        checks.Add(new { name = "pre-cancelled-request" });
        Console.WriteLine("PASS pre-cancelled-request");
    }
    try
    {
        await filter.EvaluateBatchAsync(batch, "1.4.6.1", cancellation.Token);
        throw new InvalidDataException("A cancelled batch did not observe cancellation.");
    }
    catch (OperationCanceledException)
    {
        checks.Add(new { name = "pre-cancelled-batch" });
        Console.WriteLine("PASS pre-cancelled-batch");
    }
}
string hash;
using (FileStream stream = File.OpenRead(library)) hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
var report = new { nativeLibrary = library, sha256 = hash,
    invariantGlobalization = Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"),
    passed = checks.Count, checks };
string json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
if (args.Length == 2)
{
    string path = Path.GetFullPath(args[1]);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, json + "\n");
}
Console.WriteLine($"PASS: {checks.Count} managed Linux world-filter checks; SHA256={hash}");
