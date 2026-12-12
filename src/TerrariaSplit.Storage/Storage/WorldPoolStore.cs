using System.Globalization;

namespace TerrariaSplit.Storage;

// Persisted, thread-safe pool of generated world files for one WorldPoolSignature.
// The foreground workflow installs the first matching .wld into
// Terraria's Worlds folder instead of replaying a seed through the UI.
public sealed class WorldPoolStore : IWorldPoolStore
{
    private readonly object sync = new();
    private readonly string filePath;
    private readonly string poolRoot;
    private readonly string worldDirectory;

    public WorldPoolStore(IRuntimeDataPaths? paths = null)
    {
        paths ??= AppContextRuntimeDataPaths.Default;
        poolRoot = paths.WorldPoolDirectory;
        filePath = Path.Combine(poolRoot, "world-pool.json");
        worldDirectory = Path.Combine(poolRoot, "worlds");
    }

    private WorldPoolData ReadCurrent()
    {
        var data = File.Exists(filePath)
            ? System.Text.Json.JsonSerializer.Deserialize<WorldPoolData>(File.ReadAllText(filePath), JsonFileStore.JsonOptions)
                ?? throw new InvalidDataException("Invalid world pool index.")
            : new WorldPoolData();
        data.Signature ??= string.Empty;
        data.Worlds ??= new List<PersistedWorldPoolEntry>();
        data.Worlds.RemoveAll(entry => entry is null || TryGetEntryPath(entry.WorldFileName) is null);
        return data;
    }

    public int Count(string signature)
    {
        lock (sync)
        {
            var data = ReadCurrent();
            return data.Signature == signature ? data.Worlds.Count : 0;
        }
    }

    public IDisposable? TryReserveInstallation()
    {
        Directory.CreateDirectory(poolRoot);
        try
        {
            return new FileStream(Path.Combine(poolRoot, ".installation.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 11) { return null; }
    }

    public bool HasCapacity(string signature, int targetCount)
    {
        lock (sync)
        {
            var data = ReadCurrent();
            return data.Signature == signature && data.Worlds.Count < targetCount;
        }
    }

    public bool EnsureSignature(string signature)
    {
        if (string.IsNullOrWhiteSpace(signature)) return false;
        lock (sync)
        {
            using var write = SettingsFileGuard.Acquire(poolRoot);
            if (ReadCurrent().Signature == signature) return true;
            using var reserve = TryReserveInstallation();
            if (reserve is null) return false;
            Persist(new WorldPoolData { Signature = signature });
            DeletePoolFiles();
            return true;
        }
    }

    public bool TryAdd(
        string signature,
        string sourceWorldPath,
        TerrariaWorldSeedMetadata metadata,
        out WorldPoolItem item,
        int targetCount = WorldPoolCapacity.Maximum)
    {
        item = default;
        if (string.IsNullOrWhiteSpace(sourceWorldPath) || !File.Exists(sourceWorldPath))
        {
            return false;
        }

        lock (sync)
        {
            string? copied = null;
            try
            {
                using var write = SettingsFileGuard.Acquire(poolRoot);
                var data = ReadCurrent();
                if (data.Signature != signature || data.Worlds.Count >= targetCount) return false;
                Directory.CreateDirectory(worldDirectory);
                string fileName = CreateWorldFileName();
                string targetPath = Path.Combine(worldDirectory, fileName);
                File.Copy(sourceWorldPath, targetPath, overwrite: false);
                copied = targetPath;
                CopyBackupIfPresent(sourceWorldPath, targetPath);

                PersistedWorldPoolEntry entry = PersistedWorldPoolEntry.From(fileName, metadata);
                data.Worlds.Add(entry);
                Persist(data);
                item = entry.ToItem();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (copied is not null)
                {
                    TryDeleteFile(copied);
                    TryDeleteFile(copied + ".bak");
                }
                AppLog.ForSource().LogWarning(ex, "World pool failed to bank generated world file.");
                return false;
            }
        }
    }

    public bool TryPeekFirst(string signature, out WorldPoolItem item)
    {
        lock (sync)
        {
            var data = ReadCurrent();
            if (data.Signature == signature && data.Worlds.Count > 0)
            {
                item = data.Worlds[0].ToItem();
                return true;
            }
        }

        item = default;
        return false;
    }

    public void RemoveFirst(string signature, WorldPoolItem item)
    {
        lock (sync)
        {
            using var write = SettingsFileGuard.Acquire(poolRoot);
            var data = ReadCurrent();
            if (data.Signature == signature &&
                data.Worlds.Count > 0 &&
                string.Equals(data.Worlds[0].WorldFileName, item.WorldFileName, StringComparison.OrdinalIgnoreCase))
            {
                var removed = data.Worlds[0];
                data.Worlds.RemoveAt(0);
                Persist(data);
                DeleteEntryFiles(removed);
            }
        }
    }

    public bool TryGetWorldPath(WorldPoolItem item, out string worldPath)
    {
        lock (sync)
        {
            worldPath = TryGetEntryPath(item.WorldFileName) ?? string.Empty;
            return worldPath.Length > 0;
        }
    }

    private string? TryGetEntryPath(string? worldFileName)
    {
        if (string.IsNullOrWhiteSpace(worldFileName))
        {
            return null;
        }

        string fileName = Path.GetFileName(worldFileName);
        string path = Path.Combine(worldDirectory, fileName);
        return File.Exists(path) ? path : null;
    }

    private string CreateWorldFileName()
    {
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string fileName = $"TerrariaSplit_{timestamp}.wld";
        if (!File.Exists(Path.Combine(worldDirectory, fileName)))
        {
            return fileName;
        }

        for (int suffix = 2; suffix < 1000; suffix++)
        {
            fileName = $"TerrariaSplit_{timestamp}_{suffix.ToString(CultureInfo.InvariantCulture)}.wld";
            if (!File.Exists(Path.Combine(worldDirectory, fileName)))
            {
                return fileName;
            }
        }

        return $"TerrariaSplit_{timestamp}_{Guid.NewGuid():N}.wld";
    }

    private static void CopyBackupIfPresent(string sourcePath, string targetPath)
    {
        string sourceBackupPath = sourcePath + ".bak";
        if (File.Exists(sourceBackupPath))
        {
            try
            {
                File.Copy(sourceBackupPath, targetPath + ".bak", overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.ForSource().LogWarning(ex, "World pool failed to copy optional backup file: {Path}", sourceBackupPath);
            }
        }
    }

    private void DeletePoolFiles()
    {
        if (!Directory.Exists(worldDirectory))
        {
            return;
        }

        foreach (string file in Directory.EnumerateFiles(worldDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            TryDeleteFile(file);
        }
    }

    private void DeleteEntryFiles(PersistedWorldPoolEntry entry)
    {
        if (TryGetEntryPath(entry.WorldFileName) is string worldPath)
        {
            TryDeleteFile(worldPath);
            TryDeleteFile(worldPath + ".bak");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.ForSource().LogWarning(ex, "World pool failed to delete file: {Path}", path);
        }
    }

    private void Persist(WorldPoolData data)
    {
        OperationResult result = JsonFileStore.TryWrite(filePath, data, "world pool");
        if (result.Failed) throw new IOException(result.Message, result.Exception);
    }

    internal sealed class WorldPoolData
    {
        public string? Signature { get; set; } = string.Empty;

        public List<PersistedWorldPoolEntry> Worlds { get; set; } = new();
    }

    internal sealed class PersistedWorldPoolEntry
    {
        public string WorldFileName { get; set; } = string.Empty;

        public string SeedText { get; set; } = string.Empty;

        public int SizeCode { get; set; }

        public int DifficultyCode { get; set; }

        public bool HasCrimson { get; set; }

        public int SpecialSeedMask { get; set; }

        public static PersistedWorldPoolEntry From(
            string worldFileName,
            TerrariaWorldSeedMetadata metadata)
        {
            return new PersistedWorldPoolEntry
            {
                WorldFileName = worldFileName,
                SeedText = metadata.SeedText,
                SizeCode = metadata.SizeCode,
                DifficultyCode = metadata.DifficultyCode,
                HasCrimson = metadata.HasCrimson,
                SpecialSeedMask = metadata.SpecialSeedMask
            };
        }

        public WorldPoolItem ToItem()
        {
            return new WorldPoolItem(
                WorldFileName,
                new TerrariaWorldSeedMetadata(
                    SeedText,
                    SizeCode,
                    DifficultyCode,
                    HasCrimson,
                    SpecialSeedMask));
        }
    }
}
