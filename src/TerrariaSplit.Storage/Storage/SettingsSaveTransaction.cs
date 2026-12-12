using System.Text;
using System.Text.Json;

namespace TerrariaSplit.Storage;

// The profile is written last. Until then, keep undo information only for
// shared files that actually changed, and defer publishing their revisions.
internal sealed class SettingsSaveTransaction : IDisposable
{
    private sealed record Change(string Path, string? Backup, byte[]? Written);

    private readonly Stack<Change> changes = new();
    private readonly Stack<string> createdDirectories = new();
    private readonly List<Action> publishRevisions = [];
    private bool committed;

    public void EnsureDirectory(string directory)
    {
        if (Directory.Exists(directory)) return;
        if (Path.GetDirectoryName(directory) is { Length: > 0 } parent) EnsureDirectory(parent);
        Directory.CreateDirectory(directory);
        createdDirectories.Push(directory);
    }

    public OperationResult Write<T>(string path, T value, string description)
    {
        string json = JsonSerializer.Serialize(value, JsonFileStore.JsonOptions);
        byte[] written = Encoding.UTF8.GetBytes(json);
        string? backup = null;
        if (File.Exists(path))
        {
            if (File.ReadAllBytes(path).AsSpan().SequenceEqual(written)) return OperationResult.Success();
            backup = BackupPath(path);
            File.Copy(path, backup);
        }

        OperationResult result = JsonFileStore.TryWriteText(path, json, description);
        if (result.Succeeded) changes.Push(new Change(path, backup, written));
        else if (backup is not null) File.Delete(backup);
        return result;
    }

    public void Delete(string path)
    {
        string backup = BackupPath(path);
        File.Move(path, backup);
        changes.Push(new Change(path, backup, null));
    }

    public void OnCommit(Action publishRevision) => publishRevisions.Add(publishRevision);

    public void Commit()
    {
        committed = true;
        foreach (Action publish in publishRevisions) publish();
    }

    public void Dispose()
    {
        while (changes.TryPop(out Change? change))
        {
            try
            {
                if (!committed) Restore(change);
                if (change.Backup is not null) File.Delete(change.Backup);
            }
            catch (Exception exception)
            {
                AppLog.ForSource().LogWarning(exception,
                    "Could not finish settings transaction. Committed={Committed}; Path={Path}; Backup={Backup}",
                    committed, change.Path, change.Backup);
            }
        }

        if (committed) return;
        foreach (string directory in createdDirectories)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
            }
            catch (Exception exception)
            {
                AppLog.ForSource().LogWarning(exception, "Could not remove empty settings directory. Path={Path}", directory);
            }
        }
    }

    private static void Restore(Change change)
    {
        // Never undo a later edit by another writer, including a deletion.
        if (change.Written is null)
        {
            if (!File.Exists(change.Path)) File.Move(change.Backup!, change.Path);
        }
        else if (File.Exists(change.Path) && File.ReadAllBytes(change.Path).AsSpan().SequenceEqual(change.Written))
        {
            if (change.Backup is null) File.Delete(change.Path);
            else File.Move(change.Backup, change.Path, overwrite: true);
        }
    }

    private static string BackupPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.bak");
}
