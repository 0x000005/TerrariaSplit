using System.Diagnostics;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Automation;

static class SaveProtectionChecks
{
    public static async Task RunAsync(SmokeChecks checks)
    {
        string root = Path.Combine(checks.Root, "save-protection");
        string saves = Path.Combine(root, "saves");
        string Player(string name) => Path.Combine(saves, "Players", name);
        string World(string name) => Path.Combine(saves, "Worlds", name);
        SmokeChecks.Write(Player("favorite.plr"), "favorite-player");
        SmokeChecks.Write(World("favorite.wld"), "favorite-world");
        SmokeChecks.Write(Player("practice.plr"), "old-player");
        SmokeChecks.Write(Player("practice.plr.bak"), "old-player-backup");
        SmokeChecks.Write(Player("practice/nested/old.map"), "old-map");
        SmokeChecks.Write(World("practice.wld.bak2"), "orphan-world-backup");
        SmokeChecks.Write(World("practice.twld"), "mod-world");
        SmokeChecks.Write(Path.Combine(saves, "favorites.json"), "{\"Player\":{\"favorite.plr\":true},\"World\":{\"favorite.wld\":true}}");
        var service = new LinuxSaveService(saves);
        checks.Check(service.ReadInventory() == new TerrariaSplit.Terraria.Automation.SaveInventory(2, 1, 1, 1), "save-inventory-includes-favorites");
        checks.Check((await service.PrepareAsync(true)).Succeeded && File.Exists(Player("practice.plr")), "preserve-existing-saves-does-not-move-files");
        var prepared = await service.PrepareAsync(false);
        checks.Check(prepared.Succeeded && prepared.MovedPlayers == 1 && prepared.MovedWorlds == 1, "prepare-moves-only-nonfavorite-save-families");
        checks.Check(File.Exists(Player("favorite.plr")) && File.Exists(World("favorite.wld")), "prepare-preserves-favorite-primary-files");
        checks.Check(File.ReadAllText(Path.Combine(prepared.BackupDirectory!, "Players", "practice.plr")) == "old-player" &&
            File.ReadAllText(Path.Combine(prepared.BackupDirectory!, "Players", "practice", "nested", "old.map")) == "old-map", "prepare-preserves-player-and-nested-map-bytes");
        checks.Check(File.Exists(Path.Combine(prepared.BackupDirectory!, "Worlds", "practice.wld.bak2")) && !File.Exists(World("practice.twld")), "prepare-includes-orphan-backups-and-mod-world-family");
        SmokeChecks.Write(Path.Combine(saves, "favorites.json"), "invalid-json");
        checks.Check(!(await service.PrepareAsync(false)).Succeeded && File.Exists(Player("favorite.plr")), "malformed-favorites-fails-closed");
        SmokeChecks.Write(Path.Combine(saves, "favorites.json"), "{}");

        string sourcePlayer = Path.Combine(root, "source", "practice.plr");
        string sourceWorld = Path.Combine(root, "source", "practice.wld");
        SmokeChecks.Write(sourcePlayer, "new-player");
        SmokeChecks.Write(sourcePlayer + ".bak", "new-player-backup");
        SmokeChecks.Write(sourcePlayer + ".bak2", "source-backup-not-imported");
        SmokeChecks.Write(Path.Combine(root, "source", "practice", "nested", "new.map"), "new-map");
        Directory.CreateDirectory(Path.Combine(root, "source", "practice", "empty"));
        SmokeChecks.Write(sourceWorld, "new-world");
        SmokeChecks.Write(Path.ChangeExtension(sourceWorld, ".twld"), "source-mod-world-not-imported");
        SmokeChecks.Write(Player("practice.plr"), "replaced-player");
        SmokeChecks.Write(Player("practice.plr.bak2"), "stale-backup");
        SmokeChecks.Write(Player("practice/nested/stale.map"), "stale-map");
        SmokeChecks.Write(World("practice.twld"), "retained-mod-world");
        var slot = new PracticeWorldSlot { Name = "Test", PlayerFilePath = sourcePlayer, WorldFilePath = sourceWorld };
        var installed = await service.InstallPracticeAsync(slot);
        checks.Check(installed.Succeeded && File.ReadAllText(Player("practice.plr")) == "new-player" && File.ReadAllText(World("practice.wld")) == "new-world", "practice-installs-selected-player-and-world");
        checks.Check(File.ReadAllText(Player("practice.plr.bak")) == "new-player-backup" && File.ReadAllText(Player("practice.plr.bak2")) == "stale-backup" &&
            File.Exists(Player("practice/nested/new.map")) && File.ReadAllText(Player("practice/nested/stale.map")) == "stale-map" &&
            Directory.Exists(Player("practice/empty")), "practice-overlays-imported-files-and-preserves-unmatched-backups-and-maps");
        checks.Check(File.ReadAllText(World("practice.twld")) == "retained-mod-world", "practice-does-not-import-mod-world-sidecars");
        checks.Check(File.ReadAllText(Path.Combine(installed.BackupDirectory!, "Players", "practice.plr")) == "replaced-player" &&
            File.ReadAllText(sourcePlayer) == "new-player", "practice-protects-replaced-save-and-source");
        checks.Check((await service.InstallPracticeAsync(new PracticeWorldSlot { Name = "Same", PlayerFilePath = Player("practice.plr") })).Succeeded &&
            File.Exists(Player("practice/nested/new.map")), "same-path-practice-install-preserves-source");
        var partialSlot = await service.InstallPracticeAsync(new PracticeWorldSlot
            { Name = "Player only", PlayerFilePath = sourcePlayer, WorldFilePath = Path.Combine(root, "missing.wld") });
        checks.Check(partialSlot.Succeeded && partialSlot.InstalledPlayerPath is not null && partialSlot.InstalledWorldPath is null,
            "practice-installs-valid-file-when-other-configured-source-is-missing");
        var slots = new PracticeWorldSettings();
        slots.Slots[9] = slot;
        checks.Check((await service.InstallPracticeAsync(slots, 9)).Succeeded && !(await service.InstallPracticeAsync(slots, 10)).Succeeded, "practice-slot-index-boundary");

        string failureWorld = Path.Combine(root, "source", "failure.wld");
        SmokeChecks.Write(failureWorld, "world-source");
        Directory.CreateDirectory(World("failure.wld"));
        SmokeChecks.Write(Player("practice.plr"), "rollback-player");
        var rolledBack = await service.InstallPracticeAsync(new PracticeWorldSlot
            { Name = "Failure", PlayerFilePath = sourcePlayer, WorldFilePath = failureWorld });
        checks.Check(!rolledBack.Succeeded && File.ReadAllText(Player("practice.plr")) == "rollback-player" &&
            File.ReadAllText(failureWorld) == "world-source", "failed-second-family-copy-restores-existing-player-and-source");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            try { await service.PrepareAsync(false, cancellation.Token); throw new InvalidDataException("Cancellation was ignored."); }
            catch (OperationCanceledException) { checks.Check(true, "pre-cancelled-save-preparation"); }
        }

        var retention = new LinuxSaveService(Path.Combine(root, "retention"));
        for (int index = 0; index < 51; index++)
            SmokeChecks.Write(Path.Combine(retention.BackupDirectory, $"zzzz-{index:D3}", "marker.txt"), "old-backup");
        SmokeChecks.Write(Path.Combine(retention.PlayersDirectory, "new.plr"), "player-to-protect");
        var retained = await retention.PrepareAsync(false);
        checks.Check(retained.Succeeded && Directory.EnumerateDirectories(retention.BackupDirectory).Count() == 50 &&
            File.Exists(Path.Combine(retained.BackupDirectory!, "Players", "new.plr")) &&
            !Directory.Exists(Path.Combine(retention.BackupDirectory, "zzzz-000")) &&
            !Directory.Exists(Path.Combine(retention.BackupDirectory, "zzzz-001")), "save-cleanup-keeps-fifty-backup-batches-and-protects-current-batch");

        string home = Path.Combine(root, "fixture-home");
        string steam = Path.Combine(home, ".local", "share", "Steam");
        string library = Path.Combine(root, "library with spaces");
        string game = Path.Combine(library, "steamapps", "common", "Terraria Native");
        SmokeChecks.Write(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { \"1\" { \"path\" \"" + library.Replace("\\", "\\\\") + "\" } }");
        SmokeChecks.Write(Path.Combine(library, "steamapps", "appmanifest_105600.acf"), "\"AppState\" { \"installdir\" \"Terraria Native\" }");
        SmokeChecks.Write(Path.Combine(game, "Terraria.bin.x86_64"), "fixture");
        SmokeChecks.Write(Path.Combine(game, "TerrariaServer.bin.x86_64"), "fixture");
        LinuxTerrariaDiscovery discovery = LinuxTerrariaLocator.Discover(homeDirectory: home);
        checks.Check(discovery.Installations.Any(item => item.Directory == game), "steam-library-and-manifest-discovery-with-spaces");
        checks.Check(discovery.SaveRoot == Path.Combine(home, ".local", "share", "Terraria"), "native-save-root-discovery");
        await SaveBindingChecks.RunAsync(checks, root);
        if (!OperatingSystem.IsLinux()) return;
        await CheckLinuxSafetyAsync(checks, root, sourceWorld);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task CheckLinuxSafetyAsync(SmokeChecks checks, string root, string sourceWorld)
    {
        string protectedRoot = Path.Combine(root, "protected");
        string protectedWorld = Path.Combine(protectedRoot, "saves", "Worlds", "protected.wld");
        SmokeChecks.Write(protectedWorld, "protected-world");
        string ancestorLink = Path.Combine(root, "linked-parent");
        Directory.CreateSymbolicLink(ancestorLink, protectedRoot);
        var linkedSaves = new LinuxSaveService(Path.Combine(ancestorLink, "saves"));
        checks.Check(!(await linkedSaves.PrepareAsync(false)).Succeeded && File.ReadAllText(protectedWorld) == "protected-world", "save-cleanup-refuses-symbolic-link-in-ancestor");
        checks.Check(!(await linkedSaves.InstallPracticeAsync(new PracticeWorldSlot { Name = "Linked", WorldFilePath = sourceWorld })).Succeeded &&
            !File.Exists(Path.Combine(protectedRoot, "saves", "Worlds", Path.GetFileName(sourceWorld))), "save-install-refuses-symbolic-link-in-target-ancestor");
        var targetSaves = new LinuxSaveService(Path.Combine(root, "link-source-target"));
        string sourceLink = Path.Combine(root, "linked-source-parent");
        Directory.CreateSymbolicLink(sourceLink, Path.GetDirectoryName(sourceWorld)!);
        checks.Check(!(await targetSaves.InstallPracticeAsync(new PracticeWorldSlot { Name = "Linked source", WorldFilePath = Path.Combine(sourceLink, Path.GetFileName(sourceWorld)) })).Succeeded,
            "save-install-refuses-symbolic-link-in-source-ancestor");

        string desktopDirectory = Path.Combine(root, "desktop-only");
        Directory.CreateDirectory(desktopDirectory);
        SmokeChecks.Write(Path.Combine(desktopDirectory, "Terraria.bin.x86_64"), "not-a-running-game");
        string desktopExecutable = Path.Combine(desktopDirectory, "TerrariaSplit.Desktop");
        File.Copy("/bin/sleep", desktopExecutable);
        File.SetUnixFileMode(desktopExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using Process desktop = Process.Start(new ProcessStartInfo(desktopExecutable) { ArgumentList = { "60" }, UseShellExecute = false })!;
        try
        {
            string desktopRoot = Path.Combine(root, "desktop-prefix");
            SmokeChecks.Write(Path.Combine(desktopRoot, "Worlds", "old.wld"), "old-world");
            checks.Check((await new LinuxSaveService(desktopRoot).PrepareAsync(false)).Succeeded, "terrariasplit-desktop-prefix-is-not-a-game-save-mutation-blocker");
            checks.Check(!LinuxTerrariaLocator.Discover(homeDirectory: Path.Combine(root, "discovery-home")).Installations.Any(item => item.Directory == desktopDirectory),
                "terrariasplit-desktop-prefix-is-not-a-running-game-installation");
        }
        finally
        {
            if (!desktop.HasExited) desktop.Kill();
            await desktop.WaitForExitAsync();
        }

        string fixtureExecutable = Path.Combine(root, "Terraria.bin.x86_64");
        File.Copy("/bin/sleep", fixtureExecutable);
        File.SetUnixFileMode(fixtureExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using Process fixture = Process.Start(new ProcessStartInfo(fixtureExecutable) { ArgumentList = { "60" }, UseShellExecute = false })!;
        try
        {
            string guardedRoot = Path.Combine(root, "guarded");
            string guardedWorld = Path.Combine(guardedRoot, "Worlds", "old.wld");
            SmokeChecks.Write(guardedWorld, "old-world");
            var guarded = new LinuxSaveService(guardedRoot);
            checks.Check(!(await guarded.PrepareAsync(false)).Succeeded && File.ReadAllText(guardedWorld) == "old-world", "running-native-client-blocks-save-cleanup-without-main-menu-snapshot");
            checks.Check(!(await guarded.InstallPracticeAsync(new PracticeWorldSlot { Name = "Blocked", WorldFilePath = sourceWorld })).Succeeded &&
                File.ReadAllText(guardedWorld) == "old-world", "running-native-client-blocks-save-install-without-main-menu-snapshot");
            var approved = new LinuxSaveService(guardedRoot, processId => processId == fixture.Id);
            checks.Check((await approved.PrepareAsync(false)).Succeeded && !File.Exists(guardedWorld), "session-bound-safe-main-menu-callback-allows-save-cleanup");
        }
        finally
        {
            if (!fixture.HasExited) fixture.Kill();
            await fixture.WaitForExitAsync();
        }
    }
}
