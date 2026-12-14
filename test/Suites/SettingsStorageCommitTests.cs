namespace TerrariaSplit.Tests;

internal static class SettingsStorageCommitTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("settings storage commit rolls back shared files and retries the same edit", TestSuite.Flow, RetryAfterProfileFailure);
        yield return TestCase.Sync("settings storage commit preserves another profile's route data on conflict", TestSuite.Flow, CompetingDataEdit);
        yield return TestCase.Sync("settings storage commit preserves later external changes during rollback", TestSuite.Flow, ExternalChanges);
        yield return TestCase.Async("settings storage commit survives process exit on either side of the commit point", TestSuite.Flow, InterruptedSave);
        yield return TestCase.Sync("storage recovery preserves later writes to installed saves", TestSuite.Flow, SaveRollback);
        yield return TestCase.Sync("dedicated backup root is pruned only after a new backup succeeds", TestSuite.Flow, BackupRetention);
        yield return TestCase.Sync("storage recovery never overwrites unreadable data if its backup cannot be created", TestSuite.Flow, BackupBlocked);
        yield return TestCase.Sync("storage recovery preserves damaged profiles and references in one backup", TestSuite.Flow, RecoverDamagedFiles);
        yield return TestCase.Sync("storage recovery rejects competing writers to the same profile", TestSuite.Flow, CompetingProfileEdit);
        yield return TestCase.Sync("profile selection preview and failures preserve the current settings path", TestSuite.Flow, ProfilePreview);
        yield return TestCase.Sync("world pool idle Race generator cannot delete another job", TestSuite.Flow, IdleGenerator);
        yield return TestCase.Sync("world pool writers keep each other's new worlds", TestSuite.Flow, PoolWriters);
        yield return TestCase.Async("world pool workspace owns one output until asynchronous release", TestSuite.Flow, Workspace);
        yield return TestCase.Sync("client user data imports old profiles routes and pool once without replacing either copy", TestSuite.Flow, UserData);
    }

    private static void ProfilePreview()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        repository.Load("other.json");
        var current = repository.Load("settings.json");
        string active = repository.SettingsPath;
        string[] before = Snapshot(directory.Path);
        var candidate = repository.ReadCandidate("other.json");
        Check.Equal(active, repository.SettingsPath);
        Check.False(repository.TryActivate(candidate, _ => false));
        Check.Equal(active, repository.SettingsPath);
        Check.Sequence(before, Snapshot(directory.Path));
        File.WriteAllText(candidate.Path, "{bad");
        var result = TerrariaSplit.Client.SettingsEditSession.SwitchProfile(repository, "other.json", _ => true, _ => true);
        Check.True(result.Failed);
        Check.Equal(active, repository.SettingsPath);
        Check.True(repository.Save(current).Succeeded);
        Check.Equal("{bad", File.ReadAllText(candidate.Path));
    }

    private static void PoolWriters()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var a = new WorldPoolStore(paths);
        a.EnsureSignature("same");
        var b = new WorldPoolStore(paths);
        var metadata = new TerrariaWorldSeedMetadata("1", 1, 1, true, 0);
        string file = directory.Combine("example.wld");
        File.WriteAllText(file, "example");
        Check.True(a.TryAdd("same", file, metadata, out _));
        Check.True(b.TryAdd("same", file, metadata, out _));
        Check.Equal(2, a.Count("same"));
        Check.Equal(2, new WorldPoolStore(paths).Count("same"));
        string sidecar = Path.Combine(paths.WorldPoolDirectory, "worlds", "sidecar.txt");
        File.WriteAllText(sidecar, "old pool");
        using (var lease = a.TryReserveInstallation())
        {
            Check.True(lease is not null);
            Check.True(b.TryReserveInstallation() is null);
            Check.False(b.EnsureSignature("other"));
            Check.True(File.Exists(sidecar));
            Check.Equal(2, a.Count("same"));
        }
        Check.True(b.EnsureSignature("other"));
        Check.False(File.Exists(sidecar));
        Check.Equal(0, a.Count("same"));
        var options = new AutoCreateWorldSettings { EnableWorldPool = true, WorldPoolTargetCount = 1 };
        Check.False(Terraria.Automation.WorldPoolFillPolicy.NeedsWorld(a, "same", options));
        Check.True(Terraria.Automation.WorldPoolFillPolicy.NeedsWorld(b, "other", options));
        bool first = false, second = false;
        Parallel.Invoke(
            () => first = a.TryAdd("other", file, metadata, out _, targetCount: 1),
            () => second = b.TryAdd("other", file, metadata, out _, targetCount: 1));
        Check.True(first != second);
        Check.Equal(1, a.Count("other"));
        Check.False(Terraria.Automation.WorldPoolFillPolicy.NeedsWorld(b, "other", options));
    }

    private static async Task Workspace(CancellationToken token)
    {
        using var directory = new TestDirectory();
        using var job = await Terraria.Automation.GenerationWorkspace.AcquireAsync(directory.Path, token);
        string output = Path.Combine(job.DirectoryPath, "world.wld");
        File.WriteAllText(output, "complete");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task waiting = Terraria.Automation.GenerationWorkspace.AcquireAsync(directory.Path, cancellation.Token);
        Check.False(waiting.IsCompleted);
        cancellation.Cancel();
        try { await waiting; throw new InvalidOperationException("Cancellation was ignored."); }
        catch (OperationCanceledException) { }
        Check.True(File.Exists(output));
        await Task.Run(job.Dispose, token);
        using var next = await Terraria.Automation.GenerationWorkspace.AcquireAsync(directory.Path, token);
        Check.False(Directory.Exists(job.DirectoryPath));
        Check.False(job.DirectoryPath == next.DirectoryPath);
    }

    private static void IdleGenerator()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        string path = Path.Combine(paths.WorldPoolScratchDirectory, "generation-other", "world.wld");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "other job");
        using (new Terraria.Automation.TerrariaRaceWorldGenerationService(paths)) { }
        Check.True(File.Exists(path));
        Check.Equal("other job", File.ReadAllText(path));
    }

    private static void SaveRollback()
    {
        using var directory = new TestDirectory();
        string target = directory.Combine("game", "Players", "player.plr");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var slot = new PracticeWorldSlot { Name = "Practice", PlayerFilePath = directory.Combine("player.plr") };
        File.WriteAllText(slot.PlayerFilePath, "installed");
        File.WriteAllText(target, "previous");
        var files = new Terraria.Automation.GameSaveFiles(directory.Combine("game"), () =>
        {
            if (File.Exists(target) && File.ReadAllText(target) == "installed")
            {
                File.WriteAllText(target, "new-write");
                throw new IOException("Session changed.");
            }
        });
        var result = files.Install(slot, CancellationToken.None);
        Check.False(result.Succeeded);
        Check.True(result.Diagnostic.Contains("Session changed.", StringComparison.Ordinal));
        Check.Equal("new-write", File.ReadAllText(target));
        Check.Equal("previous", File.ReadAllText(Path.Combine(result.BackupDirectory!, "Players", "player.plr")));
    }

    private static void BackupRetention()
    {
        using var directory = new TestDirectory();
        var files = new Terraria.Automation.GameSaveFiles(directory.Combine("saves"), () => { });
        for (int i = 0; i < 51; i++)
            Directory.CreateDirectory(Path.Combine(files.BackupDirectory, $"batch-{i:D2}"));
        Check.True(files.Prepare(false, CancellationToken.None).Succeeded);
        Check.Equal(51, Directory.GetDirectories(files.BackupDirectory).Length);
        Directory.CreateDirectory(files.WorldsDirectory);
        File.WriteAllText(Path.Combine(files.WorldsDirectory, "original.wld"), "original");
        var result = files.Prepare(false, CancellationToken.None);
        Check.True(result.Succeeded);
        Check.Equal(50, Directory.GetDirectories(files.BackupDirectory).Length);
        Check.False(Directory.Exists(Path.Combine(files.BackupDirectory, "batch-00")));
        Check.Equal("original", File.ReadAllText(Path.Combine(result.BackupDirectory!, "Worlds", "original.wld")));
    }

    private static void BackupBlocked()
    {
        using var directory = new TestDirectory();
        var repository = new AppSettingsRepository(new AppContextRuntimeDataPaths(directory.Path));
        repository.Load();
        string path = repository.SettingsPath;
        File.WriteAllText(path, "{corrupt");
        Directory.CreateDirectory(path + ".bak");
        try
        {
            repository.Load();
            throw new InvalidOperationException("Expected preservation to fail.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        Check.Equal("{corrupt", File.ReadAllText(path));
        Check.Equal(0, Directory.GetFiles(repository.SettingsDirectory, "*.tmp").Length);
    }

    private static void RecoverDamagedFiles()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        repository.Load();
        foreach (string invalid in new[] { "{bad", "null" })
        {
            File.WriteAllText(repository.SettingsPath, invalid);
            repository.Load();
            Check.Equal(invalid, File.ReadAllText(repository.SettingsPath + ".bak"));
        }
        var settings = repository.Load();
        var sets = new SplitTimeSetRepository(paths, settings.Route.ActiveRouteId);
        string reference = Path.Combine(sets.ReferenceDirectory, "defective.json");
        File.WriteAllText(reference, "{bad");
        settings = repository.Load();
        settings.Comparison.UsePersonalBestAsReferenceTime = !settings.Comparison.UsePersonalBestAsReferenceTime;
        Check.True(repository.Save(settings).Succeeded);
        Check.Equal("{bad", File.ReadAllText(reference + ".bak"));
        Check.Equal(2, Directory.GetFiles(directory.Path, "*.bak", SearchOption.AllDirectories).Length);
    }

    private static void CompetingProfileEdit()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var first = new AppSettingsRepository(paths);
        var second = new AppSettingsRepository(paths);
        var a = first.Load();
        var b = second.Load();
        a.General.AlwaysOnTop = !a.General.AlwaysOnTop;
        b.General.PracticeMode = !b.General.PracticeMode;
        Check.True(first.Save(a).Succeeded);
        Check.True(second.Save(b).Failed);
        Check.Equal(a.General.AlwaysOnTop, second.Load().General.AlwaysOnTop);
    }

    private static void UserData()
    {
        using var directory = new TestDirectory();
        var old = new AppContextRuntimeDataPaths(directory.Combine("install"));
        var user = new AppContextRuntimeDataPaths(directory.Combine("local"));
        var repo = new AppSettingsRepository(old);
        var settings = repo.Load();
        settings.Route.SplitRoute[0].DisplayName = "From old route";
        Check.True(repo.Save(settings).Succeeded);
        Directory.CreateDirectory(old.WorldPoolScratchDirectory);
        File.WriteAllText(Path.Combine(old.WorldPoolDirectory, "world-pool.json"), "{}");
        Directory.CreateDirectory(Path.GetDirectoryName(user.LogPath)!);
        File.WriteAllText(user.LogPath, "existing");
        LegacyClientData.ImportIfNeeded(directory.Combine("install"), user);
        Check.True(File.Exists(Path.Combine(user.WorldPoolDirectory, "world-pool.json")));
        Check.False(Directory.Exists(user.WorldPoolScratchDirectory));
        Check.Equal("existing", File.ReadAllText(user.LogPath));
        var migrated = new AppSettingsRepository(user);
        var loaded = migrated.Load();
        Check.Equal("From old route", loaded.Route.SplitRoute[0].DisplayName);
        loaded.Route.SplitRoute[0].DisplayName = "New route";
        Check.True(migrated.Save(loaded).Succeeded);
        LegacyClientData.ImportIfNeeded(directory.Combine("install"), user);
        Check.Equal("New route", migrated.Load().Route.SplitRoute[0].DisplayName);
        Check.Equal("From old route", repo.Load().Route.SplitRoute[0].DisplayName);

        // Resume a launch interrupted after Data was moved but before Settings was moved.
        string pending = Path.Combine(directory.Combine("local"), ".pending-import");
        Directory.CreateDirectory(pending);
        Directory.Move(user.SettingsDirectory, Path.Combine(pending, "Settings"));
        LegacyClientData.ImportIfNeeded(directory.Combine("install"), user);
        Check.False(Directory.Exists(pending));
        Check.Equal("New route", new AppSettingsRepository(user).Load().Route.SplitRoute[0].DisplayName);
    }

    private static void RetryAfterProfileFailure()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = repository.Load();
        settings.Route.SplitRoute[0].DisplayName = "After retry";
        settings.Comparison.ReferenceSplitSets = [new ReferenceSplitSet { Name = "Replacement" }];
        settings.Comparison.ActiveReferenceSplitSet = "Replacement";
        settings.General.AlwaysOnTop = !settings.General.AlwaysOnTop;
        var sets = new SplitTimeSetRepository(paths, settings.Route.ActiveRouteId);
        string replacement = Path.Combine(sets.ReferenceDirectory, "Replacement.json");
        string[] original = Directory.GetFiles(sets.ReferenceDirectory, "*.json");
        Check.True(original.Length > 0);

        // A directory occupying the profile path fails the last atomic rename on all platforms.
        File.Move(repository.SettingsPath, directory.Combine("original"));
        Directory.CreateDirectory(repository.SettingsPath);
        string[] before = Snapshot(directory.Path);
        OperationResult result = repository.Save(settings);
        Check.True(result.Failed);
        Check.True(result.Message.Contains("settings", StringComparison.OrdinalIgnoreCase));
        Check.Sequence(before, Snapshot(directory.Path));

        Directory.Delete(repository.SettingsPath);
        File.Move(directory.Combine("original"), repository.SettingsPath);
        Check.True(repository.Save(settings).Succeeded);
        Check.True(File.Exists(replacement));
        Check.False(original.Any(File.Exists));
        Check.False(Directory.EnumerateFiles(directory.Path, "*.bak", SearchOption.AllDirectories).Any());
        AppSettings saved = new AppSettingsRepository(paths).Load();
        Check.Equal("After retry", saved.Route.SplitRoute[0].DisplayName);
        Check.Equal("Replacement", saved.Comparison.ActiveReferenceSplitSet);
        Check.Equal(settings.General.AlwaysOnTop, saved.General.AlwaysOnTop);
    }

    private static void CompetingDataEdit()
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings stale = repository.Load();
        var writer = new AppSettingsRepository(paths);
        AppSettings current = writer.Load("other.json");
        current.Comparison.UsePersonalBestAsReferenceTime = !current.Comparison.UsePersonalBestAsReferenceTime;
        Check.True(writer.Save(current).Succeeded);

        stale.Route.SplitRoute[0].DisplayName = "Uncommitted";
        stale.Comparison.ReferenceSplitSets.Add(new ReferenceSplitSet { Name = "Uncommitted" });
        string[] before = Snapshot(directory.Path);
        OperationResult result = repository.Save(stale);
        Check.True(result.Failed);
        Check.True(result.Message.Contains("changed on disk", StringComparison.Ordinal));
        Check.Sequence(before, Snapshot(directory.Path));
    }

    internal static int SaveChild(string root, string stage)
    {
        var paths = new AppContextRuntimeDataPaths(root);
        using var lease = SettingsFileGuard.AcquireSettings(paths.SettingsDirectory);
        // Deliberately leave the transaction undisposed, as in a process interruption.
        var tx = new SettingsSaveTransaction(paths.SettingsDirectory);
        tx.Delete(Path.Combine(paths.SettingsDirectory, "obsolete.json"));
        Check.True(tx.Write(Path.Combine(paths.SettingsDirectory, "new.json"), new { Number = 1 }, "test").Succeeded);
        if (stage == "before")
        {
            tx.Delete(Directory.EnumerateFiles(paths.RoutesDirectory, "*.json").First());
            Check.True(tx.WriteText(Path.Combine(paths.SettingsDirectory, "settings.json"), "{}", "profile").Succeeded);
        }
        else tx.Commit();
        return 0;
    }

    private static async Task InterruptedSave(CancellationToken token)
    {
        using var directory = new TestDirectory();
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        repository.Load();
        string obsolete = Path.Combine(paths.SettingsDirectory, "obsolete.json");
        File.WriteAllText(obsolete, "original");
        string[] original = Snapshot(directory.Path);
        foreach (string stage in new[] { "before", "after" })
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
                { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(Program).Assembly.Location);
            start.ArgumentList.Add("--interrupted-save");
            start.ArgumentList.Add(directory.Path);
            start.ArgumentList.Add(stage);
            using var child = System.Diagnostics.Process.Start(start)!;
            await child.WaitForExitAsync(token);
            Check.Equal(0, child.ExitCode);
            Check.False(File.Exists(obsolete));
            new AppSettingsRepository(paths).Load();
            if (stage == "before") Check.Sequence(original, Snapshot(directory.Path));
            else
            {
                Check.False(File.Exists(obsolete));
                Check.True(File.Exists(Path.Combine(paths.SettingsDirectory, "new.json")));
            }
            Check.False(Directory.EnumerateDirectories(paths.SettingsDirectory, ".save-*").Any());
        }
    }

    private static void ExternalChanges()
    {
        using var directory = new TestDirectory();
        string settings = Directory.CreateDirectory(directory.Combine("Settings")).FullName;
        string edited = Path.Combine(settings, "edited.json");
        string recreated = Path.Combine(settings, "recreated.json");
        File.WriteAllText(edited, "original");
        File.WriteAllText(recreated, "original");
        using (var transaction = new SettingsSaveTransaction(settings))
        {
            Check.True(transaction.Write(edited, new { Value = 1 }, "fixture").Succeeded);
            transaction.Delete(recreated);
            File.WriteAllText(edited, "external");
            File.WriteAllText(recreated, "external");
        }
        Check.Equal("external", File.ReadAllText(edited));
        Check.Equal("external", File.ReadAllText(recreated));
    }

    private static string[] Snapshot(string root) => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(path => path + ":" + Convert.ToBase64String(File.ReadAllBytes(path)))
        .ToArray();
}
