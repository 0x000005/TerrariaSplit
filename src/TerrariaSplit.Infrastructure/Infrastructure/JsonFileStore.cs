using System.Text.Json;

namespace TerrariaSplit.Infrastructure;

public static class JsonFileStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static T? Read<T>(string path, string description)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
                : default;
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogWarning(ex, $"Could not read {description}; returning no data. Path={path}");
            return default;
        }
    }

    public static bool Write<T>(string path, T value, string description)
    {
        return TryWrite(path, value, description).Succeeded;
    }

    public static OperationResult TryWrite<T>(string path, T value, string description)
    {
        try
        {
            WriteTextAtomically(path, JsonSerializer.Serialize(value, JsonOptions));
            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to write {description}: {path}");
            return OperationResult.Failure($"Failed to save {description}.", ex);
        }
    }

    public static bool WriteText(string path, string value, string description)
    {
        return TryWriteText(path, value, description).Succeeded;
    }

    public static OperationResult TryWriteText(string path, string value, string description)
    {
        try
        {
            WriteTextAtomically(path, value);
            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to write {description}: {path}");
            return OperationResult.Failure($"Failed to save {description}.", ex);
        }
    }

    internal static void WriteTextAtomically(string path, string value,
        Action<string, string>? commit = null, Action<TimeSpan>? delay = null)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(directory, $"{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(value);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            CommitWithRetry(tempPath, fullPath, commit ?? ReplaceOrMove, delay ?? Thread.Sleep);
        }
        finally
        {
            TryDeleteTempFile(tempPath);
        }
    }

    private static void CommitWithRetry(string tempPath, string targetPath,
        Action<string, string> commit, Action<TimeSpan> delay)
    {
        const int maximumAttempts = 4;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                commit(tempPath, targetPath);
                return;
            }
            catch (IOException ex) when (attempt < maximumAttempts && IsTransientCommitFailure(ex) && File.Exists(tempPath))
            {
                TimeSpan retryDelay = TimeSpan.FromMilliseconds(50 * (1 << (attempt - 1)));
                AppLog.Debug("storage.commit.retry", new { path = targetPath, attempt, nativeError = ex.HResult & 0xffff,
                    delayMs = retryDelay.TotalMilliseconds });
                delay(retryDelay);
            }
        }
    }

    private static bool IsTransientCommitFailure(IOException exception) => exception.HResult is
        unchecked((int)0x80070020) or // Sharing violation.
        unchecked((int)0x80070021) or // Lock violation.
        unchecked((int)0x80070497);   // ReplaceFile could not remove the original; both names remain intact.

    private static void ReplaceOrMove(string tempPath, string targetPath)
    {
        if (File.Exists(targetPath))
        {
            File.Replace(tempPath, targetPath, null, true);
            return;
        }

        try
        {
            File.Move(tempPath, targetPath);
        }
        catch (IOException) when (File.Exists(targetPath) && File.Exists(tempPath))
        {
            File.Replace(tempPath, targetPath, null, true);
        }
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogWarning(ex, $"Could not remove temporary file: {tempPath}");
        }
    }
}
