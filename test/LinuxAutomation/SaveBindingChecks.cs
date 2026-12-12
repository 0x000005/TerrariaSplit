using TerrariaSplit.Configuration;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

static class SaveBindingChecks
{
    public static async Task RunAsync(SmokeChecks checks, string root)
    {
        LinuxMenuObserver.VerifySavePathGetter(typeof(SaveBindingChecks).Assembly.Location);
        checks.Check(true, "save-binding-verifies-main-savepath-static-field-accessor-without-loading-game");
        CheckRefused(checks, () => LinuxMenuObserver.VerifySavePathGetter(typeof(GameSaveSession).Assembly.Location),
            "save-binding-rejects-unverified-main-savepath-accessor");

        var mapped = new SaveBindingFixture(Path.Combine(root, "bound-flatpak"));
        string visibleRoot = GameSaveSession.ResolveLocalRoot(mapped.Client, mapped.Paths, [mapped.DecoyRoot, mapped.LocalRoot],
            path => mapped.Identities.TryGetValue(path, out var identity) ? new(identity, false) : default);
        checks.Check(visibleRoot == mapped.LocalRoot && GameSavePaths.PrepareFolder(visibleRoot, true) ==
            Path.Combine(mapped.LocalRoot, "TerrariaSplitDeleted") && !Directory.Exists(Path.Combine(mapped.DecoyRoot, "TerrariaSplitDeleted")),
            "save-folder-opens-the-bound-flatpak-backup-instead-of-the-xdg-decoy");
        SmokeChecks.Write(Path.Combine(mapped.DecoyRoot, "Worlds", "decoy.wld"), "decoy-world");
        string mappedWorld = Path.Combine(mapped.LocalRoot, "Worlds", "actual.wld");
        SmokeChecks.Write(mappedWorld, "actual-world");
        LinuxSaveService mappedService = mapped.Open();
        checks.Check(mappedService.SaveRoot == mapped.LocalRoot, "save-binding-selects-inode-verified-flatpak-root-over-existing-xdg-decoy");
        checks.Check((await mappedService.PrepareAsync(false)).Succeeded && !File.Exists(mappedWorld) &&
            File.ReadAllText(Path.Combine(mapped.DecoyRoot, "Worlds", "decoy.wld")) == "decoy-world",
            "save-binding-cleanup-modifies-only-the-bound-native-directories");

        var missing = new SaveBindingFixture(Path.Combine(root, "unprovable-root"));
        missing.Identities.Remove(missing.LocalRoot);
        CheckRefused(checks, () => missing.Open(), "save-binding-refuses-unproven-local-root-even-when-xdg-directory-exists");

        var unavailable = new SaveBindingFixture(Path.Combine(root, "unreadable-target"));
        unavailable.Identities.Remove(GameSaveSession.TargetPath(unavailable.Client.ProcessId, unavailable.Paths.WorldPath));
        CheckRefused(checks, () => unavailable.Open(), "save-binding-refuses-unreadable-target-world-directory");

        foreach (string child in new[] { "Players", "Worlds" })
        {
            var firstInstall = new SaveBindingFixture(Path.Combine(root, "first-install-missing-" + child));
            string local = Path.Combine(firstInstall.LocalRoot, child);
            Directory.Delete(local);
            firstInstall.Identities.Remove(local);
            string target = GameSaveSession.TargetPath(firstInstall.Client.ProcessId, Path.Combine(firstInstall.Paths.SaveRoot, child));
            firstInstall.Identities.Remove(target);
            firstInstall.MissingDirectories.UnionWith([local, target]);
            checks.Check(firstInstall.Open().SaveRoot == firstInstall.LocalRoot && Directory.Exists(local),
                "save-binding-creates-first-install-" + child.ToLowerInvariant() + "-only-after-verifying-both-views");
            checks.Check(firstInstall.Identities[local] == firstInstall.Identities[target],
                "save-binding-rechecks-first-install-" + child.ToLowerInvariant() + "-identity-immediately-after-creation");
        }

        foreach (string view in new[] { "local", "target" })
        {
            var oneSided = new SaveBindingFixture(Path.Combine(root, "one-sided-missing-" + view));
            string path = view == "local" ? Path.Combine(oneSided.LocalRoot, "Players")
                : GameSaveSession.TargetPath(oneSided.Client.ProcessId, oneSided.Paths.PlayerPath);
            oneSided.Identities.Remove(path);
            oneSided.MissingDirectories.Add(path);
            CheckRefused(checks, () => oneSided.Open(), "save-binding-refuses-one-sided-missing-" + view + "-directory");
        }

        var createFailure = new SaveBindingFixture(Path.Combine(root, "first-install-mapping-changed"));
        createFailure.MakeMissing("Players");
        createFailure.OnCreate = () => createFailure.Identities[GameSaveSession.TargetPath(createFailure.Client.ProcessId, createFailure.Paths.PlayerPath)] = new(9, 9, 9);
        CheckRefused(checks, () => createFailure.Open(), "save-binding-refuses-new-directory-with-different-target-identity");

        var deniedCreation = new SaveBindingFixture(Path.Combine(root, "first-install-permission-denied"));
        deniedCreation.MakeMissing("Players");
        deniedCreation.MissingDirectories.Remove(GameSaveSession.TargetPath(deniedCreation.Client.ProcessId, deniedCreation.Paths.PlayerPath));
        CheckRefused(checks, () => deniedCreation.Open(), "save-binding-does-not-treat-unreadable-target-as-missing");
        checks.Check(!Directory.Exists(Path.Combine(deniedCreation.LocalRoot, "Players")), "save-binding-does-not-create-directory-after-unreadable-target-probe");

        var mismatched = new SaveBindingFixture(Path.Combine(root, "split-root"));
        mismatched.Paths = mismatched.Paths with { WorldPath = Path.Combine(mismatched.LocalRoot, "Worlds") };
        CheckRefused(checks, () => mismatched.Open(), "save-binding-refuses-player-world-root-disagreement");
        mismatched.Paths = mismatched.Paths with { SaveRoot = "relative-save-root" };
        CheckRefused(checks, () => mismatched.Open(), "save-binding-refuses-relative-live-save-root");

        var race = new SaveBindingFixture(Path.Combine(root, "race-client"));
        race.Client = race.Client with { ExecutablePath = Path.Combine(root, LinuxTerrariaProcessInfo.RaceExecutable) };
        CheckRefused(checks, () => race.Open(), "save-binding-refuses-private-race-client");

        foreach (string change in new[] { "exited", "menu", "path", "target-inode", "local-inode", "unreadable" })
        {
            var fixture = new SaveBindingFixture(Path.Combine(root, "changed-" + change));
            string world = Path.Combine(fixture.LocalRoot, "Worlds", "old.wld");
            SmokeChecks.Write(world, "old-world");
            LinuxSaveService service = fixture.Open();
            switch (change)
            {
                case "exited": fixture.Current = false; break;
                case "menu": fixture.Ready = false; break;
                case "path": fixture.Paths = SaveBindingFixture.PathsAt(fixture.DecoyRoot); break;
                case "target-inode":
                    fixture.Identities[GameSaveSession.TargetPath(fixture.Client.ProcessId, fixture.Paths.SaveRoot)] = new(9, 9, 9);
                    break;
                case "local-inode": fixture.Identities[fixture.LocalRoot] = new(9, 9, 9); break;
                case "unreadable":
                    fixture.Identities.Remove(GameSaveSession.TargetPath(fixture.Client.ProcessId, fixture.Paths.SaveRoot));
                    break;
            }
            checks.Check(!(await service.PrepareAsync(false)).Succeeded && File.ReadAllText(world) == "old-world" &&
                !Directory.Exists(service.BackupDirectory), "save-binding-refuses-cleanup-after-" + change);
            string source = Path.Combine(root, "changed-" + change, "source", "new.wld");
            SmokeChecks.Write(source, "new-world");
            checks.Check(!(await service.InstallPracticeAsync(new PracticeWorldSlot { Name = "Changed", WorldFilePath = source })).Succeeded &&
                !File.Exists(Path.Combine(service.WorldsDirectory, "new.wld")) && File.ReadAllText(source) == "new-world",
                "save-binding-refuses-install-after-" + change);
        }

        var changingDuringRead = new SaveBindingFixture(Path.Combine(root, "identity-race"));
        changingDuringRead.OnObserve = () => changingDuringRead.Current = false;
        CheckRefused(checks, () => changingDuringRead.Open(), "save-binding-rechecks-pid-instance-after-observation");

        var rollback = new SaveBindingFixture(Path.Combine(root, "bound-rollback"));
        string player = Path.Combine(rollback.LocalRoot, "Players", "old.plr");
        string pendingWorld = Path.Combine(rollback.LocalRoot, "Worlds", "old.wld");
        SmokeChecks.Write(player, "old-player");
        SmokeChecks.Write(pendingWorld, "old-world");
        LinuxSaveService rollbackService = rollback.Open();
        rollback.OnObserve = () =>
        {
            if (!File.Exists(player)) rollback.Paths = SaveBindingFixture.PathsAt(rollback.DecoyRoot);
        };
        checks.Check(!(await rollbackService.PrepareAsync(false)).Succeeded && File.ReadAllText(player) == "old-player" &&
            File.ReadAllText(pendingWorld) == "old-world", "save-binding-path-change-between-moves-restores-earlier-save-families");

        var installRollback = new SaveBindingFixture(Path.Combine(root, "bound-install-rollback"));
        string installedPlayer = Path.Combine(installRollback.LocalRoot, "Players", "practice.plr");
        string sourcePlayer = Path.Combine(root, "bound-install-rollback", "source", "practice.plr");
        SmokeChecks.Write(installedPlayer, "old-player");
        SmokeChecks.Write(sourcePlayer, "new-player");
        LinuxSaveService installService = installRollback.Open();
        installRollback.OnObserve = () =>
        {
            if (File.Exists(installedPlayer) && File.ReadAllText(installedPlayer) == "new-player") installRollback.Current = false;
        };
        checks.Check(!(await installService.InstallPracticeAsync(new PracticeWorldSlot { Name = "Rollback", PlayerFilePath = sourcePlayer })).Succeeded &&
            File.ReadAllText(installedPlayer) == "old-player" && File.ReadAllText(sourcePlayer) == "new-player",
            "save-binding-exit-during-copy-restores-existing-destination-and-preserves-source");

        if (OperatingSystem.IsLinux())
        {
            LinuxSaveDirectoryIdentity? direct = GameSaveSession.ReadDirectoryIdentity(mapped.LocalRoot);
            LinuxSaveDirectoryIdentity? target = GameSaveSession.ReadDirectoryIdentity(GameSaveSession.TargetPath(Environment.ProcessId, mapped.LocalRoot));
            checks.Check(direct is not null && direct == target && direct != GameSaveSession.ReadDirectoryIdentity(mapped.DecoyRoot),
                "save-binding-statx-matches-isolated-directory-through-own-proc-root-only");
            string firstRoot = Path.Combine(root, "native-statx-first-install");
            Directory.CreateDirectory(firstRoot);
            GameSavePaths firstPaths = SaveBindingFixture.PathsAt(firstRoot);
            var ownProcess = mapped.Client with { ProcessId = Environment.ProcessId };
            LinuxSaveService first = GameSaveSession.Open(ownProcess, () => true, () => new(true, firstPaths),
                [], GameSaveSession.ProbeDirectory);
            checks.Check(Directory.Exists(first.PlayersDirectory) && Directory.Exists(first.WorldsDirectory),
                "save-binding-native-statx-creates-isolated-first-install-directories");
            string dangling = Path.Combine(root, "native-statx-dangling-link");
            Directory.CreateSymbolicLink(dangling, Path.Combine(root, "nonexistent-link-target"));
            LinuxSaveDirectoryProbe danglingProbe = GameSaveSession.ProbeDirectory(dangling);
            checks.Check(danglingProbe.Identity is null && !danglingProbe.IsMissing,
                "save-binding-native-statx-does-not-treat-dangling-symbolic-link-as-missing");
        }
    }

    private static void CheckRefused(SmokeChecks checks, Action operation, string name)
    {
        try { operation(); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException)
        {
            checks.Check(true, name);
            return;
        }
        checks.Check(false, name);
    }

    private sealed class SaveBindingFixture
    {
        public SaveBindingFixture(string root)
        {
            DecoyRoot = Path.Combine(root, "host-xdg", "Terraria");
            LocalRoot = Path.Combine(root, "host-home", ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Terraria");
            Paths = PathsAt(Path.Combine(root, "target-namespace", "Terraria"));
            Client = new(424242, 1234, 5678, Path.Combine(root, "Terraria.bin.x86_64"),
                Path.Combine(root, "Terraria.exe"), "1.4.6.1", "x64", true, "Mono");
            string[] local = [LocalRoot, Path.Combine(LocalRoot, "Players"), Path.Combine(LocalRoot, "Worlds")];
            string[] decoy = [DecoyRoot, Path.Combine(DecoyRoot, "Players"), Path.Combine(DecoyRoot, "Worlds")];
            string[] target = [Paths.SaveRoot, Paths.PlayerPath, Paths.WorldPath];
            for (int index = 0; index < local.Length; index++)
            {
                Directory.CreateDirectory(local[index]);
                Directory.CreateDirectory(decoy[index]);
                var identity = new LinuxSaveDirectoryIdentity(1, 2, (ulong)index + 10);
                Identities[local[index]] = identity;
                Identities[GameSaveSession.TargetPath(Client.ProcessId, target[index])] = identity;
                Identities[decoy[index]] = identity with { Inode = (ulong)index + 100 };
            }
        }

        public string DecoyRoot { get; }
        public string LocalRoot { get; }
        public LinuxTerrariaProcessInfo Client { get; set; }
        public GameSavePaths Paths { get; set; }
        public Dictionary<string, LinuxSaveDirectoryIdentity> Identities { get; } = new(StringComparer.Ordinal);
        public HashSet<string> MissingDirectories { get; } = new(StringComparer.Ordinal);
        public bool Current { get; set; } = true;
        public bool Ready { get; set; } = true;
        public Action? OnObserve { get; set; }
        public Action? OnCreate { get; set; }

        public LinuxSaveService Open() => GameSaveSession.Open(Client, () => Current, () =>
        {
            OnObserve?.Invoke();
            return new(Ready, Paths);
        }, [DecoyRoot, LocalRoot], path => Identities.TryGetValue(path, out LinuxSaveDirectoryIdentity value)
            ? new(value, false) : new(null, MissingDirectories.Contains(path)), path =>
        {
            Directory.CreateDirectory(path);
            string target = GameSaveSession.TargetPath(Client.ProcessId, Path.Combine(Paths.SaveRoot, Path.GetFileName(path)));
            var identity = new LinuxSaveDirectoryIdentity(1, 2, 1000);
            Identities[path] = identity;
            Identities[target] = identity;
            MissingDirectories.Remove(path);
            MissingDirectories.Remove(target);
            OnCreate?.Invoke();
        });

        public void MakeMissing(string child)
        {
            string local = Path.Combine(LocalRoot, child);
            string target = GameSaveSession.TargetPath(Client.ProcessId, Path.Combine(Paths.SaveRoot, child));
            Directory.Delete(local);
            Identities.Remove(local);
            Identities.Remove(target);
            MissingDirectories.UnionWith([local, target]);
        }

        public static GameSavePaths PathsAt(string root) => new(root, Path.Combine(root, "Players"), Path.Combine(root, "Worlds"));
    }
}
