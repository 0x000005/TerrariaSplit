using System.Security.Cryptography;
using System.Text.Json;
using TerrariaSplit.Infrastructure;

namespace TerrariaSplit.Terraria.Automation;

public readonly record struct SaveInventory(int Players, int Worlds, int FavoritePlayers, int FavoriteWorlds);

public sealed record SaveOperationResult(
    bool Succeeded,
    string Diagnostic,
    string? BackupDirectory = null,
    int MovedPlayers = 0,
    int MovedWorlds = 0,
    string? InstalledPlayerPath = null,
    string? InstalledWorldPath = null)
{
    public SaveInventory Inventory { get; init; }
}

internal sealed class GameSaveFiles
{
    private const int MaxDeletedBackupFolders = 50;
    private static readonly string[] BackupSuffixes = [string.Empty, ".bak", ".bak2"];
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly Action validateBoundSession;
    private readonly Action ensureSaveMutationSafe;
    private readonly Action? validateRollbackRoot;
    private readonly SemaphoreSlim mutationGate = new(1, 1);

    internal GameSaveFiles(string saveRoot, Action validateBoundSession, Action? ensureSaveMutationSafe = null,
        Action? validateRollbackRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(saveRoot);
        SaveRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(saveRoot));
        this.validateBoundSession = validateBoundSession;
        this.ensureSaveMutationSafe = ensureSaveMutationSafe ?? validateBoundSession;
        this.validateRollbackRoot = validateRollbackRoot;
    }

    public string SaveRoot { get; }
    public string PlayersDirectory => Path.Combine(SaveRoot, "Players");
    public string WorldsDirectory => Path.Combine(SaveRoot, "Worlds");
    public string BackupDirectory => GameSavePaths.BackupFolder(SaveRoot);

    internal async Task<T> RunExclusiveAsync<T>(Func<T> operation, CancellationToken token)
    {
        await mutationGate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(operation, token).ConfigureAwait(false); }
        finally { mutationGate.Release(); }
    }

    public Task<SaveOperationResult> PrepareAsync(bool preserveExistingSaves, CancellationToken token) =>
        RunExclusiveAsync(() => Prepare(preserveExistingSaves, token), token);

    public Task<SaveOperationResult> InstallPracticeAsync(PracticeWorldSlot slot, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(slot);
        var snapshot = new PracticeWorldSlot { Name = slot.Name, PlayerFilePath = slot.PlayerFilePath, WorldFilePath = slot.WorldFilePath };
        return RunExclusiveAsync(() => Install(snapshot, token), token);
    }

    public SaveInventory ReadInventory() => ReadInventory(ReadFavorites());

    private SaveInventory ReadInventory(Favorites favorites)
    {
        string[] players = ReadPrimaryFiles(PlayersDirectory, ".plr");
        string[] worlds = ReadPrimaryFiles(WorldsDirectory, ".wld");
        return new(players.Length, worlds.Length,
            players.Count(path => favorites.Players.Contains(Path.GetFileName(path))),
            worlds.Count(path => favorites.Worlds.Contains(Path.GetFileName(path))));
    }

    internal SaveOperationResult Prepare(bool preserveExistingSaves, CancellationToken cancellationToken)
    {
        var moved = new List<(string Source, string Backup)>();
        string backup = NewBackupDirectory("prepare");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Favorites favorites = ReadFavorites();
            var inventory = ReadInventory(favorites);
            if (preserveExistingSaves)
            {
                return new(true, "Existing saves were preserved.") { Inventory = inventory };
            }
            ensureSaveMutationSafe();
            EnsureSafeSaveDirectory();
            int movedPlayers = MoveNonFavorites(PlayersDirectory, ".plr", favorites.Players, backup, moved, cancellationToken);
            int movedWorlds = MoveNonFavorites(WorldsDirectory, ".wld", favorites.Worlds, backup, moved, cancellationToken);
            validateBoundSession();
            if (moved.Count > 0) PruneDeletedBackupFolders(backup);
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "SaveFiles", "saves.prepared",
                new { saveRoot = SaveRoot, backup, movedPlayers, movedWorlds });
            return new(true, "Non-favorite saves were moved to backup.", moved.Count > 0 ? backup : null, movedPlayers, movedWorlds)
                { Inventory = inventory };
        }
        catch (Exception exception)
        {
            string? rollbackFailure = RestoreMoved(moved);
            if (exception is OperationCanceledException && rollbackFailure is null)
            {
                AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "SaveFiles", "saves.prepare.cancelled");
                throw;
            }
            string diagnostic = exception.Message + (rollbackFailure is null ? string.Empty : $" Restore failed: {rollbackFailure}. Backup: {backup}");
            return new(false, diagnostic, moved.Count > 0 ? backup : null);
        }
    }

    internal SaveOperationResult Install(PracticeWorldSlot slot, CancellationToken cancellationToken)
    {
        var moved = new List<(string Source, string Backup)>();
        var installedFiles = new List<InstalledFile>();
        var createdMaps = new List<string>();
        string backup = NewBackupDirectory("practice");
        try
        {
            OperationResult validation = PracticeSaveSources.Resolve(slot, out PracticeSaveSources sources);
            if (!validation.Succeeded) throw new InvalidDataException(validation.Message);
            ensureSaveMutationSafe();
            EnsureSafeSaveDirectory();
            cancellationToken.ThrowIfCancellationRequested();
            string? playerPath = InstallFamily(sources.Player, PlayersDirectory, backup, moved, installedFiles, createdMaps, cancellationToken);
            string? worldPath = InstallFamily(sources.World, WorldsDirectory, backup, moved, installedFiles, createdMaps, cancellationToken);
            validateBoundSession();
            cancellationToken.ThrowIfCancellationRequested();
            if (moved.Count > 0) PruneDeletedBackupFolders(backup);
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "SaveFiles", "practice.installed",
                new { slot.Name, playerPath, worldPath, backup });
            return new(true, "Practice saves were installed. Select the player and world in Terraria manually.",
                moved.Count > 0 ? backup : null, InstalledPlayerPath: playerPath, InstalledWorldPath: worldPath);
        }
        catch (Exception exception)
        {
            var failures = new List<string>();
            foreach (InstalledFile file in installedFiles.AsEnumerable().Reverse())
            {
                try { UndoInstall(file); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { failures.Add(cleanup.Message); }
            }
            foreach (string path in createdMaps.AsEnumerable().Reverse())
            {
                try
                {
                    RequireRollbackPath(path);
                    if (Directory.Exists(path)) Directory.Delete(path);
                }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { failures.Add(cleanup.Message); }
            }
            string? rollbackFailure = RestoreMoved(moved);
            if (rollbackFailure is not null) failures.Add(rollbackFailure);
            if (exception is OperationCanceledException && failures.Count == 0)
            {
                AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "SaveFiles", "practice.install.cancelled");
                throw;
            }
            string diagnostic = exception.Message + (failures.Count == 0 ? string.Empty : $" Restore failed: {string.Join("; ", failures)}. Backup: {backup}");
            return new(false, diagnostic, moved.Count > 0 ? backup : null);
        }
    }

    private int MoveNonFavorites(string directory, string extension, HashSet<string> favorites,
        string backup, List<(string Source, string Backup)> moved, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(directory)) return 0;
        string[] names = Directory.EnumerateFiles(directory).Select(Path.GetFileName).Where(static name => name is not null)
            .Select(name => PrimaryName(name!, extension)).Where(static name => name is not null)
            .Select(static name => name!).Distinct(PathComparer).ToArray();
        int count = 0;
        foreach (string name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (favorites.Contains(name)) continue;
            foreach (string path in FamilyPaths(Path.Combine(directory, name))) MoveToBackup(path, backup, moved);
            count++;
        }
        return count;
    }

    private string? InstallFamily(string source, string targetDirectory, string backup,
        List<(string Source, string Backup)> moved, List<InstalledFile> installedFiles, List<string> createdMaps, CancellationToken cancellationToken)
    {
        void CreateMapDirectory(string path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNoLink(path);
            validateBoundSession();
            if (Directory.Exists(path)) return;
            Directory.CreateDirectory(path);
            createdMaps.Add(path);
        }

        if (string.IsNullOrWhiteSpace(source)) return null;
        source = Path.GetFullPath(source);
        string target = Path.Combine(targetDirectory, Path.GetFileName(source));
        if (SamePath(source, target)) return target;
        // Validate every source before moving any destination family. Refuse links rather
        // than recursively following a map directory outside the selected save.
        string[] sources = PracticeSaveSources.Family(source).ToArray();
        foreach (string path in sources) EnsureNoLinksInTree(path);
        validateBoundSession();
        Directory.CreateDirectory(targetDirectory);
        foreach (string path in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.Combine(targetDirectory, Path.GetFileName(path));
            if (Directory.Exists(path))
            {
                CreateMapDirectory(destination);
                foreach (string directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
                    CreateMapDirectory(Path.Combine(destination, Path.GetRelativePath(path, directory)));
                foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                    InstallFile(file, Path.Combine(destination, Path.GetRelativePath(path, file)), backup, moved, installedFiles, cancellationToken);
            }
            else InstallFile(path, destination, backup, moved, installedFiles, cancellationToken);
        }
        return target;
    }

    private void InstallFile(string source, string destination, string backup, List<(string Source, string Backup)> moved,
        List<InstalledFile> installedFiles, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureNoLink(destination);
        if (File.Exists(destination)) MoveToBackup(destination, backup, moved);
        CopyFile(source, destination, installedFiles, cancellationToken);
    }

    private sealed record InstalledFile(string Path, byte[] Digest, DateTime LastWrite);

    private void CopyFile(string source, string destination, List<InstalledFile> installedFiles, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        validateBoundSession();
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            using (FileStream input = File.OpenRead(source))
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                int bytesRead;
                while ((bytesRead = input.Read(buffer)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, bytesRead);
                    digest.AppendData(buffer, 0, bytesRead);
                }
                output.Flush(flushToDisk: true);
            }
            validateBoundSession();
            var file = new InstalledFile(destination, digest.GetHashAndReset(), File.GetLastWriteTimeUtc(staging));
            File.Move(staging, destination);
            installedFiles.Add(file);
        }
        finally
        {
            if (File.Exists(staging))
            {
                RequireRollbackPath(staging);
                File.Delete(staging);
            }
        }
        validateBoundSession();
    }

    private void RequireRollbackPath(string path)
    {
        validateRollbackRoot?.Invoke();
        EnsureNoLink(path);
    }

    private void UndoInstall(InstalledFile installed)
    {
        string path = installed.Path;
        RequireRollbackPath(path);
        if (!File.Exists(path)) return;
        // Claim this directory entry before checking it, so a replacement at the original path is never deleted.
        string claimed = path + "." + Guid.NewGuid().ToString("N") + ".rollback";
        File.Move(path, claimed);
        try
        {
            using var input = new FileStream(claimed, FileMode.Open, FileAccess.Read, FileShare.Delete);
            if (File.GetLastWriteTimeUtc(claimed) != installed.LastWrite ||
                !SHA256.HashData(input).AsSpan().SequenceEqual(installed.Digest))
                throw new IOException($"The installed save changed during rollback: {path}");
            File.Delete(claimed);
        }
        catch
        {
            File.Move(claimed, path);
            throw;
        }
    }

    private IEnumerable<string> FamilyPaths(string primary)
    {
        foreach (string suffix in BackupSuffixes)
            if (File.Exists(primary + suffix)) yield return primary + suffix;
        string stemPath = Path.Combine(Path.GetDirectoryName(primary)!, Path.GetFileNameWithoutExtension(primary));
        if (Path.GetExtension(primary).Equals(".plr", StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(stemPath)) yield return stemPath;
        }
        else
        {
            foreach (string suffix in BackupSuffixes)
                if (File.Exists(stemPath + ".twld" + suffix)) yield return stemPath + ".twld" + suffix;
        }
    }

    private void MoveToBackup(string source, string backup, List<(string Source, string Backup)> moved)
    {
        EnsureNoLinksInTree(source);
        string destination = Path.Combine(backup, Path.GetRelativePath(SaveRoot, source));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        validateBoundSession();
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
        moved.Add((source, destination));
    }

    private string? RestoreMoved(List<(string Source, string Backup)> moved)
    {
        var failures = new List<string>();
        foreach ((string source, string backup) in moved.AsEnumerable().Reverse())
        {
            try
            {
                RequireRollbackPath(source);
                RequireRollbackPath(backup);
                if (Directory.Exists(backup)) Directory.Move(backup, source);
                else if (File.Exists(backup)) File.Move(backup, source);
                else throw new IOException($"Save backup disappeared during rollback: {backup}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { failures.Add(exception.Message); }
        }
        return failures.Count == 0 ? null : string.Join("; ", failures);
    }

    private Favorites ReadFavorites()
    {
        string path = Path.Combine(SaveRoot, "favorites.json");
        if (!File.Exists(path)) return new(new(PathComparer), new(PathComparer));
        // A malformed favorites file must stop cleanup, not turn every save into a non-favorite.
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
        return new(ReadFavoriteSet(json.RootElement, "Player"), ReadFavoriteSet(json.RootElement, "World"));
    }

    private static HashSet<string> ReadFavoriteSet(JsonElement root, string name)
    {
        var favorites = new HashSet<string>(PathComparer);
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Terraria favorites.json must contain an object.");
        if (!root.TryGetProperty(name, out JsonElement items)) return favorites;
        if (items.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"Terraria favorites.json has an invalid {name} section.");
        foreach (JsonProperty item in items.EnumerateObject())
        {
            if (item.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException($"Terraria favorite flag is invalid: {item.Name}");
            if (item.Value.GetBoolean()) favorites.Add(item.Name);
        }
        return favorites;
    }

    private static string[] ReadPrimaryFiles(string directory, string extension) => Directory.Exists(directory)
        ? Directory.EnumerateFiles(directory).Where(path => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase)).ToArray()
        : [];

    private static string? PrimaryName(string name, string extension)
    {
        foreach (string suffix in BackupSuffixes)
        {
            string ending = extension + suffix;
            if (name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
            if (extension == ".wld" && name.EndsWith(".twld" + suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^(5 + suffix.Length)] + ".wld";
        }
        return null;
    }

    private string NewBackupDirectory(string operation) =>
        Path.Combine(BackupDirectory, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{operation}-{Guid.NewGuid():N}");

    private void PruneDeletedBackupFolders(string currentBackup)
    {
        if (!Directory.Exists(BackupDirectory)) return;
        try
        {
            string root = Path.GetFullPath(BackupDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string[] batches = Directory.EnumerateDirectories(BackupDirectory).OrderBy(Path.GetFileName, PathComparer).ToArray();
            foreach (string batch in batches.Where(batch => !SamePath(batch, currentBackup))
                .Take(Math.Max(0, batches.Length - MaxDeletedBackupFolders)))
            {
                if (!Path.GetFullPath(batch).StartsWith(root, StringComparison.Ordinal))
                    throw new IOException("A deleted-save backup is outside its expected root.");
                EnsureNoLinksInTree(batch);
                validateBoundSession();
                Directory.Delete(batch, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "SaveFiles", "saves.backup-prune.failed", exception: exception);
        }
    }

    private void EnsureSafeSaveDirectory()
    {
        if (SamePath(SaveRoot, Path.GetPathRoot(SaveRoot)!)) throw new InvalidDataException("The filesystem root cannot be a Terraria save directory.");
        EnsureNoLink(SaveRoot);
        EnsureNoLink(PlayersDirectory);
        EnsureNoLink(WorldsDirectory);
        EnsureNoLink(BackupDirectory);
    }

    private static void EnsureNoLinksInTree(string path)
    {
        EnsureNoLink(path);
        if (!Directory.Exists(path)) return;
        foreach (string item in Directory.EnumerateFileSystemEntries(path))
        {
            EnsureNoLink(item);
            if (Directory.Exists(item)) EnsureNoLinksInTree(item);
        }
    }

    internal static void EnsureNoLink(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            if (new FileInfo(current).LinkTarget is not null)
                throw new IOException($"Save operations do not follow symbolic links: {current}");
        }
    }

    private static bool SamePath(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private sealed record Favorites(HashSet<string> Players, HashSet<string> Worlds);
}
