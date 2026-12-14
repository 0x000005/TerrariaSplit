using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TerrariaSplit.Storage;

// The caller holds the shared settings lease from recovery through Commit.
// Each changed file gets an undo record on disk *before* it is replaced.
// The directory rename is the commit point, including the profile itself.
internal sealed class SettingsSaveTransaction(string settingsDirectory) : IDisposable
{
    private const string Pending = ".save-pending";
    private const string Completed = ".save-completed";
    private sealed record Change(string RelativePath, byte[]? Original, string? WrittenHash);

    private readonly Stack<string> createdDirectories = new();
    private readonly List<Action> publishRevisions = [];
    private int sequence;
    private bool committed;

    public void EnsureDirectory(string directory)
    {
        if (Directory.Exists(directory)) return;
        if (Path.GetDirectoryName(directory) is { Length: > 0 } parent) EnsureDirectory(parent);
        Directory.CreateDirectory(directory);
        createdDirectories.Push(directory);
    }

    public OperationResult Write<T>(string path, T value, string description) =>
        WriteText(path, JsonSerializer.Serialize(value, JsonFileStore.JsonOptions), description);

    public OperationResult WriteText(string path, string json, string description)
    {
        byte[]? before = File.Exists(path) ? File.ReadAllBytes(path) : null;
        byte[] written = Encoding.UTF8.GetBytes(json);
        if (before is not null && before.AsSpan().SequenceEqual(written)) return OperationResult.Success();
        Journal(path, before, Convert.ToHexString(SHA256.HashData(written)));
        return JsonFileStore.TryWriteText(path, json, description);
    }

    public void Delete(string path)
    {
        Journal(path, File.ReadAllBytes(path), null);
        File.Delete(path);
    }

    private void Journal(string path, byte[]? original, string? hash)
    {
        string relative = Path.GetRelativePath(Root(settingsDirectory), path);
        Resolve(settingsDirectory, relative);
        string journal = Path.Combine(settingsDirectory, Pending, $"{++sequence:D8}.undo");
        var saved = JsonFileStore.TryWrite(journal, new Change(relative, original, hash), "settings rollback journal");
        if (saved.Failed) throw new IOException(saved.Message, saved.Exception);
    }

    public void OnCommit(Action publishRevision) => publishRevisions.Add(publishRevision);

    public void Commit()
    {
        if (sequence > 0)
            Directory.Move(Path.Combine(settingsDirectory, Pending), Path.Combine(settingsDirectory, Completed));
        committed = true;
        foreach (Action publish in publishRevisions) publish();
    }

    public void Dispose()
    {
        try
        {
            if (sequence > 0) Recover(settingsDirectory);
            if (committed) return;
            foreach (string directory in createdDirectories)
                if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
        }
        catch (Exception exception)
        {
            // Leave the journal in place. The next reader must recover before loading any profile.
            AppLog.ForSource().LogWarning(exception, "Settings transaction cleanup is pending. Committed={Committed}", committed);
        }
    }

    internal static void Recover(string directory)
    {
        Finish(directory, Completed, restore: false);
        Finish(directory, Pending, restore: true);
    }

    private static void Finish(string directory, string name, bool restore)
    {
        string journal = Path.Combine(directory, name);
        if (!Directory.Exists(journal)) return;
        if (new DirectoryInfo(journal).LinkTarget is not null)
            throw new IOException("The settings journal must be a local directory.");
        foreach (string path in Directory.EnumerateFiles(journal, "*.undo").OrderDescending(StringComparer.Ordinal))
        {
            if (restore)
            {
                Change change = JsonSerializer.Deserialize<Change>(File.ReadAllBytes(path)) ??
                    throw new InvalidDataException("The settings journal is incomplete.");
                Restore(Resolve(directory, change.RelativePath), change);
            }
            File.Delete(path);
        }
        foreach (string path in Directory.EnumerateFiles(journal, "*.undo.*.tmp")) File.Delete(path);
        Directory.Delete(journal);
    }

    private static string Root(string directory) =>
        Directory.GetParent(Path.GetFullPath(directory))?.FullName ??
        throw new InvalidOperationException("Missing settings data root.");

    private static string Resolve(string directory, string relative)
    {
        string[] parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool allowed = parts is ["Settings", _] or ["Data", "routes", _] ||
            (parts is ["Data", "route-data", _, "selection.json"] or
                ["Data", "route-data", _, "reference-times" or "personal-best-times" or "personal-best-segments", _]
             && Guid.TryParseExact(parts[2], "N", out _));
        if (!allowed || !relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An invalid file was referenced by the settings journal.");

        string current = Root(directory);
        foreach (string part in parts)
        {
            if (part is "." or ".." or "" || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("The settings journal contains an invalid filename.");
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget is not null)
                throw new IOException($"Refusing to restore linked settings data: {current}");
        }
        return current;
    }

    private static void Restore(string target, Change change)
    {
        // A different value (including a later deletion) belongs to another writer.
        if (change.WrittenHash is null)
        {
            if (File.Exists(target)) return;
        }
        else if (!File.Exists(target) ||
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))) != change.WrittenHash) return;

        if (change.Original is null)
        {
            File.Delete(target);
            return;
        }

        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(change.Original);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, target, overwrite: change.WrittenHash is not null);
        }
        finally { File.Delete(temporary); }
    }
}
