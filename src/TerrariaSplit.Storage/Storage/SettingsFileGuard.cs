namespace TerrariaSplit.Storage;

internal static class SettingsFileGuard
{
    public static FileStream AcquireSettings(string directory)
    {
        var lease = Acquire(directory);
        try
        {
            SettingsSaveTransaction.Recover(directory);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    // Use the same lock for every profile and shared route in one data directory.
    // The lock file remains in place: unlinking it could create two owners on Unix.
    public static FileStream Acquire(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ".write.lock");
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(30);
            }
        }
    }

    public static void PreserveDamagedFile(string path)
    {
        string backup = path + ".bak";
        string temporary = backup + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(path, temporary);
            File.Move(temporary, backup, overwrite: true);
            AppLog.ForSource().LogWarning("Preserved unreadable user data. Backup={Backup}", backup);
        }
        finally { File.Delete(temporary); }
    }
}
