using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TerrariaSplit.Client.Updating;
using TerrariaSplit.Desktop.Updating;
using TerrariaSplit.Infrastructure;

internal static class Program
{
    private static int assertions;
    private static string fixtureRoot = string.Empty;
    private static readonly Version FixtureVersion = typeof(Program).Assembly.GetName().Version!;
    private static readonly string[] ClientModules =
    [
        "TerrariaSplit.Client.dll", "TerrariaSplit.Presentation.dll",
        "TerrariaSplit.Terraria.Core.dll", "TerrariaSplit.Linux.dll"
    ];
    private static readonly string[] ManagedRoots =
    [
        "TerrariaSplit.Desktop", "TerrariaSplit.Desktop.dll", "TerrariaSplit.Desktop.deps.json",
        "TerrariaSplit.Desktop.runtimeconfig.json", "TerrariaSplit.WorldFilter.so", "libcoreclr.so", "Assets", "Runtime",
        .. ClientModules
    ];
    private static readonly string[] RaceFiles =
    [
        "TerrariaSplit.RaceHost.exe", "TerrariaSplit.MemoryBridge.Payload.dll", "0Harmony.dll",
        "TerrariaSplit.Race.InGame.dll", "TerrariaSplit.Compatibility.dll", "TerrariaSplit.Race.Determinism.dll"
    ];

    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--fixture-child") return RunFixtureChild(args);
        string workspace = FindWorkspace();
        fixtureRoot = Path.Combine(workspace, "test", "Temp", "LinuxUpdate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixtureRoot);
        string temporaryRoot = Path.Combine(fixtureRoot, "temporary");
        Directory.CreateDirectory(temporaryRoot);
        string[] temporaryVariables = ["TMPDIR", "TMP", "TEMP"];
        var previousVariables = temporaryVariables.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        try
        {
            foreach (string name in temporaryVariables) Environment.SetEnvironmentVariable(name, temporaryRoot);
            Assert(LinuxUpdatePackage.IsWithin(Path.GetFullPath(Path.GetTempPath()), fixtureRoot), "test temp directory stays inside test/Temp");
            AppLog.Initialize(new AppLogOptions { FilePath = Path.Combine(fixtureRoot, "update-test.log") });
            TestReleases();
            TestValidation();
            TestCleanupValidation();
            TestSuccessfulReplacement();
            TestLaunchFailure();
            TestImmediateExitRollback();
            TestStartupTimeoutRollback();
            TestRollbackFailureRetainsBackup();
            Console.WriteLine($"PASS: {assertions} Linux update assertions; fixture root: {fixtureRoot}");
            return 0;
        }
        finally
        {
            AppLog.Provider.Dispose();
            foreach (string name in temporaryVariables) Environment.SetEnvironmentVariable(name, previousVariables[name]);
        }
    }

    private static void TestReleases()
    {
        byte[] payload = [1, 2, 3];
        string digest = Convert.ToHexString(SHA256.HashData(payload));
        string[] names = ["TerrariaSplit-v2.0.0.0-linux-x64.zip", "TerrariaSplit-v2.0.0.0-win-x64.zip", "TerrariaSplit-v2.0.0.0-linux-x64.tar.gz"];
        string json = JsonSerializer.Serialize(new
        {
            draft = false, prerelease = false, tag_name = "v2.0.0.0", body = "Changes",
            assets = names.Select(name => new
            {
                name, digest = "sha256:" + digest, size = payload.Length,
                browser_download_url = "https://github.com/0x000005/TerrariaSplit/releases/download/v2.0.0.0/" + name
            })
        });
        using var linux = new GitHubLinuxUpdateService(new FixtureHandler(json, payload));
        using var windows = new GitHubReleaseClient(ReleasePlatform.Windows, new FixtureHandler(json, payload), null);
        Assert(linux.CurrentVersion == FixtureVersion && windows.CurrentVersion == FixtureVersion, "both platforms use the product version");
        Assert(LinuxUpdatePackage.IsInstallationDirectoryName($"TerrariaSplit-v{FixtureVersion}-beta-linux-x64"),
            "Linux beta installations accept stable updates");
        Assert(!LinuxUpdatePackage.IsInstallationDirectoryName($"TerrariaSplit-v{FixtureVersion}-beta-backup-linux-x64"),
            "non-installation suffixes are rejected");
        LinuxUpdateRelease release = linux.CheckAsync().GetAwaiter().GetResult().Release!;
        Assert(release.Asset?.Name == names[2] && release.Notes == "Changes", "Linux selects tar.gz over zip and keeps release notes");
        var winRelease = GitHubReleaseClient.ParseRelease(JsonSerializer.Deserialize<JsonElement>(json), ReleasePlatform.Windows);
        Assert(winRelease.Asset?.Name == names[1], "Windows selects the Windows zip from the same release");
        var invalidDigest = GitHubLinuxUpdateService.ParseRelease(JsonSerializer.Deserialize<JsonElement>(json.Replace(digest, new string('z', 64))));
        Assert(invalidDigest is { Asset: null, AssetIssue: "LinuxUpdate.InvalidDigest" }, "non-hex digest reports a structured issue");
        var invalidUrl = GitHubLinuxUpdateService.ParseRelease(JsonSerializer.Deserialize<JsonElement>(json.Replace("github.com", "example.org")));
        Assert(invalidUrl is { Asset: null, AssetIssue: "LinuxUpdate.InvalidUrl" }, "an unrelated host cannot provide Linux downloads");
        string directory = Path.Combine(fixtureRoot, "downloads");
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, "linux.tar.gz");
        LinuxUpdateAsset asset = release.Asset!;
        AssertThrows<InvalidDataException>(() => linux.DownloadAsync(asset with { Sha256 = new string('0', 64) }, target)
            .GetAwaiter().GetResult(), "incorrect download digest fails");
        AssertThrows<InvalidDataException>(() => linux.DownloadAsync(asset with { Size = 4 }, target)
            .GetAwaiter().GetResult(), "incorrect download length fails");
        Assert(!Directory.EnumerateFileSystemEntries(directory).Any(), "failed downloads leave no file or partial download");
        linux.DownloadAsync(asset, target).GetAwaiter().GetResult();
        AssertThrows<IOException>(() => linux.DownloadAsync(asset, target).GetAwaiter().GetResult(), "download refuses to overwrite an existing file");
        Assert(File.ReadAllBytes(target).SequenceEqual(payload), "verified file is saved intact");
        string winTarget = Path.Combine(directory, "windows.zip");
        windows.DownloadAsync(winRelease.Asset!, winTarget, (_, _, _) => { }, CancellationToken.None).GetAwaiter().GetResult();
        Assert(File.ReadAllBytes(winTarget).SequenceEqual(payload), "Windows verifies and saves the matching zip");
    }

    private sealed class FixtureHandler(string json, byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = request.RequestUri!.Host == "api.github.com" ? new StringContent(json) : new ByteArrayContent(payload)
            });
    }

    private static void TestValidation()
    {
        var valid = CreateFixture("validation");
        LinuxUpdatePackage.Validate(valid.Target, FixtureVersion);
        LinuxApplicationUpdateLauncher.ValidateTarget(valid.Target, FixtureVersion);
        Assert(ReadState(valid.Target) == "old", "valid dedicated installation passes validation");
        AssertThrows<InvalidDataException>(() => LinuxUpdatePackage.Validate(valid.Package, new Version(99, 0, 0, 0)), "release version mismatch is rejected");

        var incomplete = CreateFixture("incomplete-installation");
        File.Delete(Path.Combine(incomplete.Target, "libcoreclr.so"));
        var issue = LinuxApplicationUpdateLauncher.InstallationIssue(incomplete.Target, FixtureVersion);
        Assert(issue?.Key == "LinuxUpdate.UnmanagedFiles" && issue.Message == "The Linux application directory contains missing or unmanaged files.",
            "installation issue preserves the localization key and English diagnostic");
        bool restarted = false;
        AssertThrows<InvalidDataException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(incomplete.Package, incomplete.Target,
            incomplete.TransactionId, FixtureVersion, CreateStartup(), TimeSpan.FromSeconds(5), _ =>
            {
                restarted = true;
                throw new InvalidOperationException("Unexpected restart.");
            }), "incomplete installation is rejected before replacement");
        Assert(!restarted && ReadState(incomplete.Target) == "old" && !Directory.Exists(incomplete.Backup), "rejected installation stays untouched");

        var incompletePackage = CreateFixture("incomplete-package");
        File.Delete(Path.Combine(incompletePackage.Package, "TerrariaSplit.Desktop.dll"));
        AssertThrows<InvalidDataException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(incompletePackage.Package, incompletePackage.Target,
            incompletePackage.TransactionId, FixtureVersion, CreateStartup(), TimeSpan.FromSeconds(5),
            _ => throw new InvalidOperationException("Unexpected restart.")), "incomplete package is rejected");
        Assert(ReadState(incompletePackage.Target) == "old" && !Directory.Exists(incompletePackage.Backup), "incomplete package leaves the installation untouched");

        var race = CreateFixture("race-files");
        foreach (string module in ClientModules)
        {
            string path = Path.Combine(race.Package, module);
            File.WriteAllBytes(path, []);
            AssertThrows<InvalidDataException>(() => LinuxUpdatePackage.Validate(race.Package, FixtureVersion), "empty client module rejected: " + module);
            File.WriteAllBytes(path, [1]);
        }
        foreach (string file in RaceFiles)
        {
            string path = Path.Combine(race.Package, "Runtime", "Race", file);
            File.Delete(path);
            AssertThrows<InvalidDataException>(() => LinuxUpdatePackage.Validate(race.Package, FixtureVersion), "missing race artifact rejected: " + file);
            File.WriteAllBytes(path, []);
            AssertThrows<InvalidDataException>(() => LinuxUpdatePackage.Validate(race.Package, FixtureVersion), "empty race artifact rejected: " + file);
            File.WriteAllBytes(path, [1]);
        }
        Directory.Move(Path.Combine(race.Target, "Runtime", "Race"), Path.Combine(race.Target, "Runtime", "OldRace"));
        AssertThrows<InvalidDataException>(() => LinuxApplicationUpdateLauncher.ValidateTarget(race.Target, FixtureVersion), "missing Runtime/Race blocks installation");
        File.Delete(Path.Combine(race.Package, "Assets", "Icons", "fixture.png"));
        AssertThrows<InvalidDataException>(() => LinuxUpdatePackage.Validate(race.Package, FixtureVersion), "empty icon directory rejected");

        var invalidManifest = CreateFixture("invalid-manifest");
        File.WriteAllText(Path.Combine(invalidManifest.Target, LinuxUpdatePackage.ManifestRelativePath), "{", Encoding.UTF8);
        Assert(LinuxApplicationUpdateLauncher.InstallationIssue(invalidManifest.Target, FixtureVersion) is { Key: "LinuxUpdate.DirectoryValidation" },
            "invalid JSON becomes an installation issue");
    }

    private static void TestCleanupValidation()
    {
        string invalidWork = Path.Combine(fixtureRoot, "not-an-update-work-directory");
        Directory.CreateDirectory(invalidWork);
        string sentinel = Path.Combine(invalidWork, "preserved.txt");
        File.WriteAllText(sentinel, "preserved", Encoding.UTF8);
        UpdateWorkspace.Delete(invalidWork);
        Assert(File.Exists(sentinel), "invalid work directory is reported without deletion or exception");
        bool handled = LinuxApplicationUpdateCommandLine.TryRun(
            ["--cleanup-linux-update", invalidWork, "--updater-pid", int.MaxValue.ToString(), "--update-startup-token", Guid.NewGuid().ToString("N")], out int exitCode);
        Assert(!handled && exitCode == 0, "invalid cleanup request does not stop desktop startup");
        LinuxApplicationUpdateCommandLine.NotifyDesktopReady();
        Assert(!File.Exists(Path.Combine(invalidWork, "desktop-ready.json")), "invalid cleanup request cannot register a ready notification");
    }

    private static void TestSuccessfulReplacement()
    {
        var fixture = CreateFixture("success");
        var startup = CreateStartup();
        int childId = 0;
        try
        {
            LinuxApplicationUpdateCommandLine.InstallPackage(fixture.Package, fixture.Target, fixture.TransactionId, FixtureVersion,
                startup, TimeSpan.FromSeconds(15), target =>
            {
                Assert(ReadState(target) == "new", "new installation is present before restart");
                Process child = StartFixtureChild(startup, "ready");
                childId = child.Id;
                return child;
            });
            Assert(ReadState(fixture.Target) == "new", "ready desktop commits the replacement");
            Assert(ReadState(fixture.Backup) == "old", "successful replacement retains the previous installation");
            Assert(!Directory.Exists(fixture.Staging), "successful replacement consumes the staging directory");
            Assert(startup.IsCommitted(), "commit is recorded only after startup acknowledgement");
            Assert(SpinWait.SpinUntil(() => File.Exists(Path.Combine(startup.WorkDirectory, "notify-returned")), TimeSpan.FromSeconds(5)), "desktop startup and ready notification never wait for the live helper");
            Assert(!HasExited(childId), "confirmed desktop is still running");
            Assert(ReadState(fixture.Package) == "new", "source package remains intact");
        }
        finally
        {
            if (childId != 0 && !HasExited(childId))
            {
                using Process child = Process.GetProcessById(childId);
                UpdateTransaction.StopRestartedProcess(child);
            }
        }
    }

    private static void TestLaunchFailure()
    {
        var fixture = CreateFixture("launch-failure");
        AssertThrows<IOException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(fixture.Package, fixture.Target,
            fixture.TransactionId, FixtureVersion, CreateStartup(), TimeSpan.FromSeconds(5),
            _ => throw new IOException("Fixture executable could not start.")), "process launch failure is propagated");
        AssertRolledBack(fixture, "process launch failure");
    }

    private static void TestImmediateExitRollback()
    {
        var fixture = CreateFixture("immediate-exit");
        var startup = CreateStartup();
        AssertThrows<InvalidOperationException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(fixture.Package, fixture.Target,
            fixture.TransactionId, FixtureVersion, startup, TimeSpan.FromSeconds(5), _ =>
            {
                Process child = StartFixtureChild(startup, "exit");
                Assert(child.WaitForExit(15000) && child.ExitCode == 17, "isolated failed process exits immediately with its fixture code");
                return child;
            }), "exit before ready rejects the new installation");
        AssertRolledBack(fixture, "immediate startup failure");
        Assert(!startup.IsCommitted(), "early process exit cannot commit the update");
    }

    private static void TestStartupTimeoutRollback()
    {
        var fixture = CreateFixture("startup-timeout");
        var startup = CreateStartup();
        int childId = 0;
        AssertThrows<TimeoutException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(fixture.Package, fixture.Target,
            fixture.TransactionId, FixtureVersion, startup, TimeSpan.FromMilliseconds(200), _ =>
            {
                Process child = StartFixtureChild(startup, "unready");
                childId = child.Id;
                return child;
            }), "missing desktop readiness times out");
        Assert(childId != 0 && HasExited(childId), "unready restarted process is stopped before rollback");
        AssertRolledBack(fixture, "startup timeout");
        Assert(!startup.IsCommitted(), "startup timeout cannot commit the update");
    }

    private static void TestRollbackFailureRetainsBackup()
    {
        var fixture = CreateFixture("rollback-blocked");
        AssertThrows<AggregateException>(() => LinuxApplicationUpdateCommandLine.InstallPackage(fixture.Package, fixture.Target,
            fixture.TransactionId, FixtureVersion, CreateStartup(), TimeSpan.FromSeconds(5), _ =>
            {
                Directory.CreateDirectory(fixture.Staging);
                File.WriteAllText(Path.Combine(fixture.Staging, "sentinel"), "occupied", Encoding.UTF8);
                throw new IOException("Fixture restart failed with a blocked rollback destination.");
            }), "rollback failure preserves both failure causes");
        Assert(ReadState(fixture.Backup) == "old", "blocked rollback retains the complete original backup");
        Assert(ReadState(fixture.Target) == "new", "blocked rollback does not delete the replacement installation");
        Assert(File.ReadAllText(Path.Combine(fixture.Staging, "sentinel")) == "occupied", "rollback does not remove a staging path owned by another process");
    }

    private static void AssertRolledBack(UpdateFixture fixture, string label)
    {
        Assert(ReadState(fixture.Target) == "old", label + " restores the original installation");
        LinuxApplicationUpdateLauncher.ValidateTarget(fixture.Target, FixtureVersion);
        Assert(!Directory.Exists(fixture.Staging), label + " removes redundant staging after rollback");
        Assert(!Directory.Exists(fixture.Backup), label + " moves the backup back into place");
        Assert(ReadState(fixture.Package) == "new", label + " preserves the source package");
    }

    private static UpdateStartupHandshake CreateStartup()
    {
        string work = UpdateWorkspace.Create();
        Assert(LinuxUpdatePackage.IsWithin(work, fixtureRoot), "handshake work stays inside the fixture");
        return new UpdateStartupHandshake(work, Environment.ProcessId, Guid.NewGuid().ToString("N"));
    }

    private static Process StartFixtureChild(UpdateStartupHandshake startup, string mode)
    {
        var start = new ProcessStartInfo { FileName = Environment.ProcessPath!, UseShellExecute = false, WorkingDirectory = fixtureRoot };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--fixture-child");
        start.ArgumentList.Add(startup.WorkDirectory);
        start.ArgumentList.Add(startup.Token);
        start.ArgumentList.Add(startup.UpdaterProcessId.ToString());
        start.ArgumentList.Add(mode);
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start the isolated fixture process.");
    }

    private static bool HasExited(int processId)
    {
        try { using Process process = Process.GetProcessById(processId); return process.HasExited; }
        catch (ArgumentException) { return true; }
    }

    private static int RunFixtureChild(string[] args)
    {
        if (args.Length != 5) return 2;
        string work = Path.GetFullPath(args[1]);
        string allowedRoot = Path.Combine(FindWorkspace(), "test", "Temp", "LinuxUpdate");
        if (!LinuxUpdatePackage.IsWithin(work, allowedRoot)) return 3;
        if (args[4] == "exit") return 17;
        AppLog.Initialize(new AppLogOptions { FilePath = Path.Combine(work, "fixture-child.log") });
        if (LinuxApplicationUpdateCommandLine.TryRun(
            ["--cleanup-linux-update", work, "--updater-pid", args[3], "--update-startup-token", args[2]], out _)) return 4;
        if (args[4] == "ready")
        {
            LinuxApplicationUpdateCommandLine.NotifyDesktopReady();
            LinuxApplicationUpdateCommandLine.NotifyDesktopReady();
            File.WriteAllText(Path.Combine(work, "notify-returned"), "ready", Encoding.UTF8);
        }
        Thread.Sleep(TimeSpan.FromSeconds(30));
        return 0;
    }

    private static UpdateFixture CreateFixture(string label)
    {
        string root = Path.Combine(fixtureRoot, label);
        string target = Path.Combine(root, "installed", LinuxUpdatePackage.RootName(FixtureVersion));
        string package = Path.Combine(root, "package", LinuxUpdatePackage.RootName(FixtureVersion));
        WritePackage(target, "old");
        WritePackage(package, "new");
        return new UpdateFixture(target, package, Guid.NewGuid().ToString("N"));
    }

    private static void WritePackage(string directory, string state)
    {
        Directory.CreateDirectory(Path.Combine(directory, "Runtime", "Race"));
        foreach (string file in RaceFiles)
            File.WriteAllBytes(Path.Combine(directory, "Runtime", "Race", file), [1]);
        Directory.CreateDirectory(Path.Combine(directory, "Assets", "Icons"));
        File.WriteAllBytes(Path.Combine(directory, "Assets", "Icons", "fixture.png"), [1]);
        byte[] header = new byte[20];
        header[0] = 0x7f; header[1] = (byte)'E'; header[2] = (byte)'L'; header[3] = (byte)'F'; header[4] = 2; header[5] = 1; header[18] = 0x3e;
        string executable = Path.Combine(directory, LinuxUpdatePackage.ExecutableName);
        File.WriteAllBytes(executable, header);
        if (OperatingSystem.IsLinux()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Copy(typeof(Program).Assembly.Location, Path.Combine(directory, "TerrariaSplit.Desktop.dll"));
        foreach (string name in ManagedRoots.Where(name => name is not ("TerrariaSplit.Desktop" or "TerrariaSplit.Desktop.dll" or "Assets" or "Runtime")))
            File.WriteAllBytes(Path.Combine(directory, name), [1]);
        File.WriteAllText(Path.Combine(directory, "Assets", "state.txt"), state, Encoding.UTF8);
        File.WriteAllText(Path.Combine(directory, LinuxUpdatePackage.ManifestRelativePath),
            JsonSerializer.Serialize(new LinuxUpdateManifest(1, ManagedRoots)), Encoding.UTF8);
    }

    private static string ReadState(string directory) => File.ReadAllText(Path.Combine(directory, "Assets", "state.txt"));

    private static string FindWorkspace()
    {
        for (DirectoryInfo? directory = new(Environment.CurrentDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "TerrariaSplit.slnx"))) return directory.FullName;
        throw new DirectoryNotFoundException("Run the update suite from the repository or a subdirectory.");
    }

    private static void AssertThrows<TException>(Action action, string label) where TException : Exception
    {
        try { action(); }
        catch (TException) { Assert(true, label); return; }
        throw new InvalidOperationException("FAIL: " + label);
    }

    private static void Assert(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("FAIL: " + label);
        assertions++;
        Console.WriteLine("PASS: " + label);
    }

    private sealed record UpdateFixture(string Target, string Package, string TransactionId)
    {
        internal string Backup => Target + ".backup-" + TransactionId;
        internal string Staging => Target + ".staging-" + TransactionId;
    }
}
