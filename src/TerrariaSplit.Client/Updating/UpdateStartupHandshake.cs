using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace TerrariaSplit.Client.Updating;

internal sealed record UpdateReadyNotification(int ProcessId, int UpdaterProcessId, string Token);

internal sealed record UpdateStartupHandshake(string WorkDirectory, int UpdaterProcessId, string Token)
{
    public static UpdateStartupHandshake Create(string work)
    {
        UpdateWorkspace.Validate(work);
        return new UpdateStartupHandshake(work, Environment.ProcessId, Guid.NewGuid().ToString("N"));
    }

    public void AddArguments(ProcessStartInfo start, string flag)
    {
        start.ArgumentList.Add(flag);
        start.ArgumentList.Add(WorkDirectory);
        start.ArgumentList.Add("--updater-pid");
        start.ArgumentList.Add(UpdaterProcessId.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--update-startup-token");
        start.ArgumentList.Add(Token);
    }

    internal static bool TryValue(string[] args, string key, out string? value)
    {
        int index = Array.IndexOf(args, key);
        value = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        return value is not null;
    }

    public static UpdateStartupHandshake? Parse(string[] args, string flag)
    {
        if (!TryValue(args, flag, out string? work)) return null;
        try
        {
            if (!TryValue(args, "--updater-pid", out string? text) || !int.TryParse(text, out int pid) ||
                pid <= 0 || pid == Environment.ProcessId || !TryValue(args, "--update-startup-token", out var token) ||
                !Guid.TryParseExact(token, "N", out _))
                throw new InvalidDataException("The update startup handshake is invalid.");
            UpdateWorkspace.Validate(work!);
            return new UpdateStartupHandshake(Path.GetFullPath(work!), pid, token!);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Event(LogLevel.Warning, "Update", "update.startup.handshake-invalid", exception: ex);
            return null;
        }
    }

    private string ReadyPath => Path.Combine(WorkDirectory, "desktop-ready.json");
    private string CommittedPath => Path.Combine(WorkDirectory, "install-complete");

    public static bool WaitForProcess(int processId, TimeSpan timeout)
    {
        if (processId <= 0 || processId == Environment.ProcessId)
            throw new InvalidDataException("The update parent process is invalid.");
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.WaitForExit(timeout);
        }
        catch (ArgumentException) { return true; }
    }

    public void DesktopReady()
    {
        try
        {
            NotifyReady();
            _ = Task.Run(() =>
            {
                try
                {
                    if (WaitForProcess(UpdaterProcessId, TimeSpan.FromMinutes(2)) && IsCommitted())
                        UpdateWorkspace.Delete(WorkDirectory);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    AppLog.Event(LogLevel.Warning, "Update", "update.work.cleanup-failed", exception: ex);
                }
            });
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            AppLog.Event(LogLevel.Warning, "Update", "update.startup.notification-failed", exception: ex);
        }
    }

    private void NotifyReady()
    {
        UpdateWorkspace.EnsureNoLinks(WorkDirectory);
        string temporary = Path.Combine(WorkDirectory, $"desktop-ready-{Environment.ProcessId}.tmp");
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, new UpdateReadyNotification(Environment.ProcessId, UpdaterProcessId, Token));
        File.Move(temporary, ReadyPath, overwrite: false);
    }

    internal void WaitForReady(Process restarted, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            if (restarted.HasExited)
                throw new InvalidOperationException($"The updated application exited before desktop startup completed (exit code {restarted.ExitCode}).");
            if (File.Exists(ReadyPath))
            {
                UpdateWorkspace.EnsureNoLinks(ReadyPath);
                if (new FileInfo(ReadyPath).Length > 16384) throw new InvalidDataException("The update desktop-ready notification is too large.");
                UpdateReadyNotification? ready = JsonSerializer.Deserialize<UpdateReadyNotification>(File.ReadAllText(ReadyPath));
                if (ready is null || ready.ProcessId != restarted.Id || ready.UpdaterProcessId != UpdaterProcessId || ready.Token != Token)
                    throw new InvalidDataException("The update desktop-ready notification does not match the restarted process.");
                if (restarted.HasExited)
                    throw new InvalidOperationException("The updated application exited during desktop startup confirmation.");
                return;
            }
            int remainingMilliseconds = (int)Math.Ceiling((timeout - clock.Elapsed).TotalMilliseconds);
            if (remainingMilliseconds > 0) restarted.WaitForExit(Math.Min(100, remainingMilliseconds));
        }
        throw new TimeoutException("The updated application did not confirm desktop startup within the timeout.");
    }

    internal void Commit()
    {
        UpdateWorkspace.EnsureNoLinks(CommittedPath);
        using var file = new FileStream(CommittedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(Token);
    }

    internal bool IsCommitted()
    {
        if (!File.Exists(CommittedPath)) return false;
        UpdateWorkspace.EnsureNoLinks(CommittedPath);
        return new FileInfo(CommittedPath).Length == Token.Length && File.ReadAllText(CommittedPath) == Token;
    }
}
