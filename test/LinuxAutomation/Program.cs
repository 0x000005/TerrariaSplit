using System.Text;
using System.Text.Json;
using TerrariaSplit.Infrastructure;

if (args.Length > 1)
    throw new ArgumentException("Usage: TerrariaSplit.Linux.Automation.Smoke [official-native-server-path]");
bool native = args.Length == 1;
if (native && (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE") != "Native"))
    throw new InvalidOperationException("Official server tests require Linux and TERRARIA_SPLIT_TEST_SUITE=Native.");

string repository = Path.GetFullPath(Directory.GetCurrentDirectory());
if (!File.Exists(Path.Combine(repository, "TerrariaSplit.slnx")))
    throw new InvalidOperationException("Run from the TerrariaSplit repository root.");
string root = Path.Combine(repository, "test", "Temp", "LinuxAutomation", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
AppLog.Initialize(new AppLogOptions { FilePath = Path.Combine(root, "smoke.log"), FallbackDirectory = root });
var checks = new SmokeChecks(root);
await SaveProtectionChecks.RunAsync(checks);
await WorldPoolChecks.RunAsync(checks);
if (native) await WorldPoolChecks.RunNativeAsync(checks, Path.GetFullPath(args[0]));
string report = Path.Combine(repository, "test", "Results", "LinuxAutomation", native ? "native-linux.json" : "managed.json");
Directory.CreateDirectory(Path.GetDirectoryName(report)!);
await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
{
    platform = Environment.OSVersion.ToString(), native, officialServer = native ? args[0] : null,
    officialServerVersion = native ? TerrariaSplit.Linux.Automation.LinuxTerrariaLocator.ReadServerVersion(args[0]) : null,
    logicalProcessors = Environment.ProcessorCount,
    artifacts = root, passed = checks.Passed.Count, checks = checks.Passed
}, new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
Console.WriteLine($"PASS: {checks.Passed.Count} Linux automation checks. Report: {report}");

sealed class SmokeChecks(string root)
{
    public string Root { get; } = root;
    public List<string> Passed { get; } = [];

    public void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidDataException(name);
        Passed.Add(name);
        Console.WriteLine("PASS " + name);
    }

    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }
}
