using System.IO.Compression;
using System.Net;
using System.Text;
using System.Diagnostics;
using TerrariaSplit.Client.Updating;

namespace TerrariaSplit.Tests;

internal static class UpdateFlowTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Async("update discovery accepts only a newer stable release with the exact asset and digest", TestSuite.Flow, ReleaseDiscovery);
        yield return TestCase.Sync("update package blocks traversal and protected user roots before installation", TestSuite.Flow, PackageSafety);
        yield return TestCase.Sync("update installation requires an explicit startup confirmation and preserves blocked rollback files", TestSuite.Flow, InstallationJourney);
        yield return TestCase.Sync("update waits for a confirmed child and restores the installation on launch, exit and timeout failures", TestSuite.Flow, StartupJourney);
    }

    private static async Task ReleaseDiscovery(CancellationToken cancellationToken)
    {
        const string digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        string valid = $$"""
        { "draft": false, "prerelease": false, "tag_name": "v2.0.0.0", "assets": [{
          "name": "TerrariaSplit-v2.0.0.0-win-x64.zip", "digest": "sha256:{{digest}}", "size": 42,
          "browser_download_url": "https://github.com/0x000005/TerrariaSplit/releases/download/v2.0.0.0/TerrariaSplit-v2.0.0.0-win-x64.zip"
        }] }
        """;
        using (var service = new GitHubApplicationUpdateService(new StaticResponseHandler(valid), new Version(1, 9, 0, 0)))
        {
            ApplicationUpdateCheckResult result = await service.CheckAsync(cancellationToken);
            Check.Equal(ApplicationUpdateCheckKind.UpdateAvailable, result.Kind);
            Check.Equal(new Version(2, 0, 0, 0), result.Release!.Version);
            Check.Equal(digest, result.Release.Sha256);
        }

        string[] rejected =
        [
            valid.Replace("\"draft\": false", "\"draft\": true"),
            valid.Replace("\"prerelease\": false", "\"prerelease\": true"),
            valid.Replace("TerrariaSplit-v2.0.0.0-win-x64.zip", "TerrariaSplit_v2.0.0.0.zip"),
            valid.Replace("sha256:" + digest, "")
        ];
        using (var current = new GitHubApplicationUpdateService())
        {
            var number = current.CurrentVersion;
            string label = System.Diagnostics.FileVersionInfo.GetVersionInfo(typeof(GitHubApplicationUpdateService).Assembly.Location)
                .ProductVersion!.Split('+')[0];
            Check.Equal(label, GitHubReleaseClient.DisplayVersion(number));
            var sameNumber = valid.Replace("2.0.0.0", number.ToString(4));
            using var service = new GitHubApplicationUpdateService(new StaticResponseHandler(sameNumber));
            var expected = label.EndsWith("-beta", StringComparison.Ordinal)
                ? ApplicationUpdateCheckKind.UpdateAvailable : ApplicationUpdateCheckKind.UpToDate;
            Check.Equal(expected, (await service.CheckAsync(cancellationToken)).Kind);
        }
        foreach (string json in rejected)
        {
            using var service = new GitHubApplicationUpdateService(new StaticResponseHandler(json), new Version(1, 9, 0, 0));
            await Check.ThrowsAsync<InvalidDataException>(() => service.CheckAsync(cancellationToken));
        }

        using (var service = new GitHubApplicationUpdateService(
            new StaticResponseHandler(valid.Replace("v2.0.0.0", "v1.8.0.0")), new Version(1, 9, 0, 0)))
        {
            Check.Equal(ApplicationUpdateCheckKind.UpToDate, (await service.CheckAsync(cancellationToken)).Kind);
        }
    }

    private static void PackageSafety()
    {
        using var directory = new TestDirectory();
        string archivePath = directory.Combine("unsafe.zip");
        using (ZipArchive archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using StreamWriter writer = new(archive.CreateEntry("../outside.txt").Open());
            writer.Write("unsafe");
        }
        Check.Throws<InvalidDataException>(() => ApplicationUpdatePackage.ExtractSafely(archivePath, directory.Combine("package")));
        Check.False(File.Exists(directory.Combine("outside.txt")));

        string package = directory.Combine("protected-package");
        Directory.CreateDirectory(package);
        WriteManifest(package, "TerrariaSplit.exe", "Settings");
        Check.Throws<InvalidDataException>(() => ApplicationUpdatePackage.Validate(package));
    }

    private static void InstallationJourney()
    {
        using var directory = new TestDirectory();
        string target = directory.Combine("目标 安装");
        string package = directory.Combine("更新 包");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(package);
        WriteManifest(target, "TerrariaSplit.exe", "Assets", ApplicationUpdatePackage.ManifestDirectoryName);
        File.WriteAllText(Path.Combine(target, "TerrariaSplit.exe"), "old");
        Directory.CreateDirectory(Path.Combine(target, "Assets"));
        File.WriteAllText(Path.Combine(target, "Assets", "obsolete.txt"), "obsolete");
        Directory.CreateDirectory(Path.Combine(target, "Settings"));
        File.WriteAllText(Path.Combine(target, "Settings", "settings.json"), "user-settings");
        Directory.CreateDirectory(Path.Combine(target, "Data"));
        File.WriteAllText(Path.Combine(target, "Data", "pb.json"), "user-data");

        WriteManifest(package, "TerrariaSplit.exe", "Assets", ApplicationUpdatePackage.ManifestDirectoryName);
        File.WriteAllText(Path.Combine(package, "TerrariaSplit.exe"), "new");
        Directory.CreateDirectory(Path.Combine(package, "Assets"));
        File.WriteAllText(Path.Combine(package, "Assets", "current.txt"), "current");

        Check.Throws<InvalidOperationException>(() =>
            ApplicationUpdateCommandLine.InstallFiles(package, target, Guid.NewGuid().ToString("N"), null, _ => { }));
        Check.Equal("old", File.ReadAllText(Path.Combine(target, "TerrariaSplit.exe")));
        Check.False(File.Exists(Path.Combine(target, "Assets", "current.txt")));
        Check.True(File.Exists(Path.Combine(target, "Assets", "obsolete.txt")));
        Check.Equal("user-settings", File.ReadAllText(Path.Combine(target, "Settings", "settings.json")));
        Check.Equal("user-data", File.ReadAllText(Path.Combine(target, "Data", "pb.json")));

        Check.Throws<InvalidDataException>(() => ApplicationUpdateCommandLine.InstallFiles(
            package, package, Guid.NewGuid().ToString("N"), null, _ => { }));
        string blockedId = Guid.NewGuid().ToString("N");
        string transactionDir = Path.Combine(target, ".terrariasplit-update-" + blockedId);
        Check.Throws<AggregateException>(() => ApplicationUpdateCommandLine.InstallFiles(package, target, blockedId, null,
            _ =>
            {
                File.WriteAllText(Path.Combine(transactionDir, "new", "Runtime"), "occupied");
                throw new IOException("Simulated failed restart");
            }));
        Check.Equal("occupied", File.ReadAllText(Path.Combine(transactionDir, "new", "Runtime")));
        Check.Equal("old", File.ReadAllText(Path.Combine(transactionDir, "old", "TerrariaSplit.exe")));
        Check.Equal("user-data", File.ReadAllText(Path.Combine(target, "Data", "pb.json")));
    }

    private static void StartupJourney()
    {
        using var directory = new TestDirectory();
        string target = directory.Combine("installation");
        string package = directory.Combine("package");
        string temporary = directory.Combine("temp");
        Directory.CreateDirectory(temporary);
        foreach (var root in new[] { target, package })
        {
            WriteManifest(root, "TerrariaSplit.exe", "Assets", "Runtime");
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            File.WriteAllText(Path.Combine(root, "Assets", root == target ? "obsolete.txt" : "current.txt"), "asset");
            File.WriteAllText(Path.Combine(root, "TerrariaSplit.exe"), root == target ? "old" : "new");
        }
        Directory.CreateDirectory(Path.Combine(target, "Data"));
        string sentinel = Path.Combine(target, "Data", "keep.txt");
        File.WriteAllText(sentinel, "untouched");
        Check.False(ApplicationUpdateCommandLine.TryRun(
            ["--cleanup-update", target, "--updater-pid", int.MaxValue.ToString()], out _));
        Check.True(File.Exists(sentinel));
        string? previous = Environment.GetEnvironmentVariable("TMP");
        try
        {
            Environment.SetEnvironmentVariable("TMP", temporary);
            foreach (string mode in new[] { "launch", "exit", "timeout", "ready" })
            {
                string work = UpdateWorkspace.Create();
                Check.True(Path.GetFullPath(work).StartsWith(temporary, StringComparison.OrdinalIgnoreCase));
                var startup = UpdateStartupHandshake.Create(work);
                Process? owned = null;
                Process Launch()
                {
                    if (mode == "launch") throw new IOException("Simulated launch failure.");
                    var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                    if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet")
                        start.ArgumentList.Add(typeof(Program).Assembly.Location);
                    start.ArgumentList.Add("--update-test-child");
                    start.ArgumentList.Add(mode);
                    startup.AddArguments(start, "--cleanup-update");
                    var child = Process.Start(start)!;
                    owned = Process.GetProcessById(child.Id);
                    _ = owned.Handle;
                    return child;
                }
                void Install() => ApplicationUpdateCommandLine.InstallFiles(package, target, Path.GetFileName(work), null,
                    transaction => transaction.ConfirmStartup(Launch, startup,
                        mode == "timeout" ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(5)));
                try
                {
                    if (mode == "launch") Check.Throws<IOException>(Install);
                    else if (mode == "exit") Check.Throws<InvalidOperationException>(Install);
                    else if (mode == "timeout") Check.Throws<TimeoutException>(Install);
                    else Install();
                    if (owned is not null) Check.Equal(mode == "ready", ProcessLivenessProbe.IsRunning(owned.Id));
                    Check.Equal(mode == "ready", startup.IsCommitted());
                    Check.Equal(mode == "ready" ? "new" : "old", File.ReadAllText(Path.Combine(target, "TerrariaSplit.exe")));
                    Check.Equal(mode == "ready", File.Exists(Path.Combine(target, "Assets", "current.txt")));
                    Check.Equal(mode != "ready", File.Exists(Path.Combine(target, "Assets", "obsolete.txt")));
                    Check.Equal("untouched", File.ReadAllText(sentinel));
                }
                finally
                {
                    if (owned is not null)
                    {
                        using (owned) UpdateTransaction.StopRestartedProcess(owned);
                    }
                }
            }
        }
        finally { Environment.SetEnvironmentVariable("TMP", previous); }
    }

    internal static int RunChild(string[] args)
    {
        if (args[1] == "exit") return 17;
        if (args[1] == "ready")
        {
            if (ApplicationUpdateCommandLine.TryRun(args[2..], out _)) return 2;
            ApplicationUpdateCommandLine.NotifyDesktopReady();
        }
        using var signal = Process.GetProcessById(int.Parse(args[Array.IndexOf(args, "--updater-pid") + 1]));
        signal.WaitForExit(15000);
        return 0;
    }

    private static void WriteManifest(string directory, params string[] roots)
    {
        string managed = string.Join(',', roots.Select(root => $"\"{root}\""));
        Directory.CreateDirectory(Path.Combine(directory, ApplicationUpdatePackage.ManifestDirectoryName));
        File.WriteAllText(ApplicationUpdatePackage.ManifestPath(directory),
            $"{{\"schemaVersion\":1,\"managedRoots\":[{managed}]}}", Encoding.UTF8);
    }

    private sealed class StaticResponseHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
