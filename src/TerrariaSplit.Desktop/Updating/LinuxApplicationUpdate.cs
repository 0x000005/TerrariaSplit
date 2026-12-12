using System.Diagnostics;
using TerrariaSplit.Client.Updating;
using static TerrariaSplit.Client.Updating.UpdateStartupHandshake;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Desktop.Runtime;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Localization;

namespace TerrariaSplit.Desktop.Updating;

internal sealed record PreparedLinuxApplicationUpdate(LinuxUpdateAsset Asset, string WorkDirectory, string PackageDirectory)
{
    internal void Discard() => UpdateWorkspace.Delete(WorkDirectory);
}

internal sealed record LinuxUpdateInstallRequest(string Version, string TargetDirectory, int ParentProcessId);

internal sealed record LinuxUpdateIssue(string Key, string? Detail = null)
{
    public string Message => Format(Localizer.Get(Key, isChinese: false));

    public string Format(string template) => Detail is null ? template : string.Format(template, Detail);

    // Preserve the validation exception type and English diagnostic for the update helper.
    public static InvalidDataException InvalidData(string key, string? detail = null)
    {
        var issue = new LinuxUpdateIssue(key, detail);
        return new InvalidDataException(issue.Message) { Data = { [nameof(LinuxUpdateIssue)] = issue } };
    }

    public static LinuxUpdateIssue? From(Exception error) => error.Data[nameof(LinuxUpdateIssue)] as LinuxUpdateIssue;

    public InvalidOperationException InvalidOperation() =>
        new(Message) { Data = { [nameof(LinuxUpdateIssue)] = this } };
}

internal static class LinuxApplicationUpdateLauncher
{
    internal const string RequestFileName = "install-request.json";

    internal static LinuxUpdateIssue? InstallationIssue(string targetDirectory, Version currentVersion)
    {
        try
        {
            ValidateTarget(targetDirectory, currentVersion);
            if (!OperatingSystem.IsLinux()) return new LinuxUpdateIssue("LinuxUpdate.LinuxOnly");
            if (!string.Equals(Path.GetFullPath(Environment.ProcessPath ?? string.Empty),
                Path.Combine(Path.GetFullPath(targetDirectory), LinuxUpdatePackage.ExecutableName), StringComparison.Ordinal))
                return new LinuxUpdateIssue("LinuxUpdate.PublishedExecutable");
            return null;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or BadImageFormatException or JsonException)
        {
            return LinuxUpdateIssue.From(exception) ?? new LinuxUpdateIssue("LinuxUpdate.DirectoryValidation", exception.Message);
        }
    }

    internal static string BackupDirectory(string targetDirectory, string workDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory)) + ".backup-" + Path.GetFileName(workDirectory);

    internal static void Launch(PreparedLinuxApplicationUpdate update, string targetDirectory, Version currentVersion)
    {
        if (InstallationIssue(targetDirectory, currentVersion) is { } issue) throw issue.InvalidOperation();
        UpdateWorkspace.Validate(update.WorkDirectory);
        UpdateWorkspace.EnsureSeparate(update.WorkDirectory, targetDirectory);
        LinuxUpdatePackage.Validate(update.PackageDirectory, update.Asset.Version);
        string expectedPackage = Path.Combine(update.WorkDirectory, LinuxUpdatePackage.RootName(update.Asset.Version));
        if (!string.Equals(expectedPackage, Path.GetFullPath(update.PackageDirectory), StringComparison.Ordinal))
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.OutsideWorkDirectory");
        string requestPath = Path.Combine(update.WorkDirectory, RequestFileName);
        var request = new LinuxUpdateInstallRequest(update.Asset.Version.ToString(4), Path.GetFullPath(targetDirectory), Environment.ProcessId);
        using (var file = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            JsonSerializer.Serialize(file, request);
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(update.PackageDirectory, LinuxUpdatePackage.ExecutableName),
            WorkingDirectory = update.WorkDirectory,
            UseShellExecute = false
        };
        start.ArgumentList.Add("--apply-linux-update");
        start.ArgumentList.Add(requestPath);
        using Process helper = Process.Start(start) ?? throw new LinuxUpdateIssue("LinuxUpdate.StartHelper").InvalidOperation();
    }

    internal static void ValidateTarget(string targetDirectory, Version? expectedVersion = null)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        if (!LinuxUpdatePackage.IsInstallationDirectoryName(Path.GetFileName(target)))
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.DedicatedDirectory");
        LinuxUpdatePackage.EnsureNoLinks(target);
        string dataRoot = Path.GetDirectoryName(AppContextRuntimeDataPaths.Default.SettingsDirectory)!;
        dataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataRoot));
        if (target == dataRoot || LinuxUpdatePackage.IsWithin(dataRoot, target) || LinuxUpdatePackage.IsWithin(target, dataRoot))
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.UserDataOverlap");
        LinuxUpdatePackage.Validate(target, expectedVersion);
    }

}

public static class LinuxApplicationUpdateCommandLine
{
    private static UpdateStartupHandshake? pendingStartup;

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Contains("--apply-linux-update", StringComparer.Ordinal))
        {
            exitCode = Apply(args);
            return true;
        }
        pendingStartup = UpdateStartupHandshake.Parse(args, "--cleanup-linux-update");
        return false;
    }

    internal static void NotifyDesktopReady() =>
        Interlocked.Exchange(ref pendingStartup, null)?.DesktopReady();

    private static int Apply(string[] args)
    {
        string? work = null;
        LinuxUpdateInstallRequest? request = null;
        string? backup = null;
        bool mayRestartOriginal = false;
        try
        {
            if (!OperatingSystem.IsLinux() || !TryValue(args, "--apply-linux-update", out string? requestPath))
                throw new InvalidDataException("The Linux update helper command is invalid.");
            requestPath = Path.GetFullPath(requestPath!);
            string candidateWork = Path.GetDirectoryName(requestPath)!;
            UpdateWorkspace.Validate(candidateWork);
            work = candidateWork;
            if (Path.GetFileName(requestPath) != LinuxApplicationUpdateLauncher.RequestFileName || new FileInfo(requestPath).Length > 16384)
                throw new InvalidDataException("The Linux update install request is invalid.");
            LinuxUpdatePackage.EnsureNoLinks(requestPath);
            request = JsonSerializer.Deserialize<LinuxUpdateInstallRequest>(File.ReadAllText(requestPath));
            if (request is null || !Version.TryParse(request.Version, out Version? version) || version.Revision < 0 ||
                request.ParentProcessId <= 0 || request.ParentProcessId == Environment.ProcessId)
                throw new InvalidDataException("The Linux update install request has invalid fields.");
            string package = Path.Combine(work, LinuxUpdatePackage.RootName(version));
            if (!string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), package, StringComparison.Ordinal) ||
                !string.Equals(Environment.ProcessPath, Path.Combine(package, LinuxUpdatePackage.ExecutableName), StringComparison.Ordinal))
                throw new InvalidDataException("The Linux update helper must run from the verified independent package.");
            LinuxUpdatePackage.Validate(package, version);
            LinuxApplicationUpdateLauncher.ValidateTarget(request.TargetDirectory);
            UpdateWorkspace.EnsureSeparate(work, request.TargetDirectory);
            if (!WaitForProcess(request.ParentProcessId, TimeSpan.FromMinutes(2)))
                throw new TimeoutException("TerrariaSplit did not exit before the Linux update timeout.");
            mayRestartOriginal = true;
            backup = LinuxApplicationUpdateLauncher.BackupDirectory(request.TargetDirectory, work);
            var startup = UpdateStartupHandshake.Create(work);
            InstallPackage(package, request.TargetDirectory, Path.GetFileName(work), version, startup,
                TimeSpan.FromSeconds(45), target => Restart(target, startup));
            AppLog.Event(LogLevel.Information, "LinuxUpdate", "update.install.completed", new { request.TargetDirectory, backup, request.Version });
            return 0;
        }
        catch (Exception exception)
        {
            AppFault fault = AppLog.Failure("LinuxUpdate", "update.install.failed", "Linux application update failed.",
                "The updater attempted to restore the previous installation.", exception);
            Console.Error.WriteLine(fault.ToReport());
            if (work is not null)
            {
                try { File.WriteAllText(Path.Combine(work, "update-error.json"), JsonSerializer.Serialize(fault), Encoding.UTF8); }
                catch (Exception writeException) when (writeException is IOException or UnauthorizedAccessException) { }
            }
            if (mayRestartOriginal && request is not null && (backup is null || !Directory.Exists(backup)))
            {
                try { using Process restarted = Restart(request.TargetDirectory); }
                catch (Exception restartException) { Console.Error.WriteLine(restartException.Message); }
            }
            return 1;
        }
    }

    internal static void InstallPackage(string package, string targetDirectory, string transactionId, Version version,
        UpdateStartupHandshake startup, TimeSpan startupTimeout, Func<string, Process> restart)
    {
        if (!Guid.TryParseExact(transactionId, "N", out _)) throw new ArgumentException("A Linux update transaction ID is required.", nameof(transactionId));
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(restart);
        if (startupTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(startupTimeout));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
        package = Path.GetFullPath(package);
        LinuxApplicationUpdateLauncher.ValidateTarget(target);
        LinuxUpdatePackage.Validate(package, version);
        UpdateWorkspace.EnsureSeparate(package, target);
        string backup = target + ".backup-" + transactionId;
        string staging = target + ".staging-" + transactionId;
        LinuxUpdatePackage.EnsureNoLinks(backup);
        LinuxUpdatePackage.EnsureNoLinks(staging);
        if (Directory.Exists(backup) || File.Exists(backup) || Directory.Exists(staging) || File.Exists(staging))
            throw new IOException("A Linux update staging or backup path already exists.");
        Directory.CreateDirectory(staging);
        try
        {
            LinuxUpdatePackage.CopyContents(package, staging);
            LinuxUpdatePackage.Validate(staging, version);
            UpdateTransaction.Apply(transaction =>
            {
                transaction.Move(target, backup);
                transaction.Move(staging, target);
                transaction.ConfirmStartup(() => restart(target), startup, startupTimeout);
            });
        }
        catch (AggregateException) { throw; } // Keep the backup and any occupied paths for recovery.
        catch
        {
            UpdateWorkspace.DeleteCreatedDirectory(staging);
            throw;
        }
    }

    private static Process Restart(string target, UpdateStartupHandshake? startup = null)
    {
        var start = new ProcessStartInfo { FileName = Path.Combine(target, LinuxUpdatePackage.ExecutableName), WorkingDirectory = target, UseShellExecute = false };
        startup?.AddArguments(start, "--cleanup-linux-update");
        return Process.Start(start) ?? throw new InvalidOperationException("Could not restart TerrariaSplit after the Linux update.");
    }

}
