using System.Diagnostics;

namespace TerrariaSplit.Tests;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--update-test-child") return UpdateFlowTests.RunChild(args);
        if (args is ["--instance-probe", var name]) return ClientLifetimeJourney.Probe(name);
        if (args is ["--interrupted-save", var root, var stage]) return SettingsStorageCommitTests.SaveChild(root, stage);
        using var diagnosticDirectory = new TestDirectory("test-host-logging");
        AppLog.Initialize(new AppLogOptions
        {
            FilePath = diagnosticDirectory.Combine("terrariasplit.log"), FallbackDirectory = diagnosticDirectory.Combine("fallback")
        });
        using AppLogProvider logger = AppLog.Provider;
        TestCase[] tests = TestCatalog.All().ToArray();
        if (args.Contains("--list", StringComparer.OrdinalIgnoreCase))
        {
            foreach (TestCase test in tests)
            {
                Console.WriteLine($"{test.Suite,-8} {test.Name}");
            }

            return 0;
        }

        string? suiteText = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE");
        if (Enum.TryParse(suiteText, ignoreCase: true, out TestSuite suite))
        {
            tests = tests.Where(test => test.Suite == suite).ToArray();
        }
        else if (!string.IsNullOrWhiteSpace(suiteText))
        {
            Console.Error.WriteLine($"Unknown test suite: {suiteText}.");
            return 2;
        }
        else
        {
            tests = tests.Where(test => test.Suite is TestSuite.Core or TestSuite.Flow or TestSuite.Windows).ToArray();
        }

        string? filter = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_FILTER");
        if (!string.IsNullOrWhiteSpace(filter))
        {
            tests = tests.Where(test => test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        }

        if (tests.Length == 0)
        {
            Console.Error.WriteLine($"No tests match suite '{suiteText}' and filter '{filter}'.");
            return 2;
        }
        int failures = 0;
        var total = Stopwatch.StartNew();
        foreach (TestCase test in tests)
        {
            var elapsed = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(test.Timeout);
            // Also bound synchronous work before the first await. Never start a
            // second fixture while a timed-out one can still mutate process state.
            Task execution = Task.Run(() => test.Run(timeout.Token), timeout.Token);
            try
            {
                await execution.WaitAsync(test.Timeout);
                Console.WriteLine($"PASS [{test.Suite}] {test.Name} ({elapsed.ElapsedMilliseconds} ms)");
            }
            catch (TimeoutException) when (!execution.IsCompleted)
            {
                await timeout.CancelAsync();
                Console.Error.WriteLine($"TIMEOUT [{test.Suite}] {test.Name} after {test.Timeout}; stopping the test host.");
                return 1;
            }
            catch (Exception ex)
            {
                failures++;
                Exception detail = ex is AggregateException aggregate ? aggregate.Flatten().InnerExceptions[0] : ex;
                Console.WriteLine($"FAIL [{test.Suite}] {test.Name} ({elapsed.ElapsedMilliseconds} ms): {detail}");
            }
        }

        Console.WriteLine($"RESULT total={tests.Length} failed={failures} elapsed={total.Elapsed}");
        return failures == 0 ? 0 : 1;
    }
}

internal static class TestCatalog
{
    public static IEnumerable<TestCase> All()
    {
        return CoreAndRunTests.All()
            .Append(TestCase.Async("client lifetime excludes another process and saves before disposing services", TestSuite.Flow, ClientLifetimeJourney.Run))
            .Concat(RecordPrecisionTests.All())
            .Concat(OverlayTransitionTests.All())
            .Concat(InfrastructureFlowTests.All())
            .Concat(AtomicSaveTests.All())
            .Concat(LoggingFlowTests.All())
            .Concat(ApplicationFlowTests.All())
            .Concat(ConfigurationStorageFlowTests.All())
            .Concat(SettingsStorageCommitTests.All())
            .Concat(RoutePresetTests.All())
            .Concat(RouteDataTests.All())
            .Concat(SettingsInteractionTests.All())
            .Concat(TerrariaIntegrationTests.All())
            .Concat(WorldGenerationDiagnosticTests.All())
            .Concat(CompatibilityFlowTests.All())
            .Concat(Terraria1461CompatibilityTests.All())
            .Concat(UiScaleCompatibilityTests.All())
            .Concat(ResourceJudgeVersionTests.All())
            .Concat(ModernMenuTests.All())
            .Concat(CreationWorkflowTests.All())
            .Concat(MemorySessionTests.All())
            .Concat(MenuButtonMemoryTests.All())
            .Concat(ClipboardAutomationTests.All())
            .Concat(RaceWorldUploadFlowTests.All())
            .Concat(RaceFlowTests.All())
            .Concat(WindowsFlowTests.All())
            .Concat(WpfFoundationTests.All())
            .Concat(UpdateFlowTests.All())
            .Concat(QualityGateTests.All());
    }
}
