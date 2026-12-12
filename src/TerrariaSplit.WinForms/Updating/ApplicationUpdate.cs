using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Forms;
using TerrariaSplit.Client.Updating;
using static TerrariaSplit.Client.Updating.UpdateStartupHandshake;

namespace TerrariaSplit.UI.Updating;

internal enum ApplicationUpdateCheckKind
{
    UpToDate,
    UpdateAvailable
}

internal sealed record ApplicationUpdateRelease(
    Version Version,
    Uri DownloadUri,
    string Sha256,
    long Size);

internal sealed record ApplicationUpdateCheckResult(
    ApplicationUpdateCheckKind Kind,
    Version CurrentVersion,
    ApplicationUpdateRelease? Release);

internal readonly record struct ApplicationUpdateProgress(long BytesReceived, long? TotalBytes, bool Verifying = false);

internal sealed record PreparedApplicationUpdate(
    ApplicationUpdateRelease Release,
    string WorkDirectory,
    string PackageDirectory)
{
    public void Discard() => UpdateWorkspace.Delete(WorkDirectory);
}

internal interface IApplicationUpdateService : IDisposable
{
    Version CurrentVersion { get; }

    Task<ApplicationUpdateCheckResult> CheckAsync(CancellationToken cancellationToken);

    Task<PreparedApplicationUpdate> PrepareAsync(
        ApplicationUpdateRelease release,
        IProgress<ApplicationUpdateProgress>? progress,
        CancellationToken cancellationToken);
}

internal sealed class GitHubApplicationUpdateService : IApplicationUpdateService
{
    private readonly GitHubReleaseClient client;

    public GitHubApplicationUpdateService(HttpMessageHandler? handler = null, Version? currentVersion = null)
    {
        client = new GitHubReleaseClient(ReleasePlatform.Windows, handler, currentVersion);
    }

    public Version CurrentVersion => client.CurrentVersion;

    public void Dispose() => client.Dispose();

    public async Task<ApplicationUpdateCheckResult> CheckAsync(CancellationToken cancellationToken)
    {
        GitHubRelease latest = await client.CheckAsync(cancellationToken)
            ?? throw new InvalidDataException("No stable GitHub release is available.");
        if (!GitHubReleaseClient.IsUpgrade(latest.Version, CurrentVersion))
        {
            return new ApplicationUpdateCheckResult(ApplicationUpdateCheckKind.UpToDate, CurrentVersion, null);
        }

        if (latest.Asset is not { } asset)
        {
            throw new InvalidDataException(latest.Issue switch
            {
                AssetIssue.InvalidDigest => "Release asset has no valid SHA-256 digest.",
                AssetIssue.InvalidSize => "Release asset size is outside the allowed range.",
                AssetIssue.InvalidUrl => "Release asset download URL is invalid.",
                _ => $"Release asset {ApplicationUpdatePackage.AssetName(latest.Version)} is missing."
            });
        }

        var release = new ApplicationUpdateRelease(asset.Version, asset.DownloadUri, asset.Sha256, asset.Size);
        return new ApplicationUpdateCheckResult(ApplicationUpdateCheckKind.UpdateAvailable, CurrentVersion, release);
    }

    public async Task<PreparedApplicationUpdate> PrepareAsync(
        ApplicationUpdateRelease release,
        IProgress<ApplicationUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        string workDirectory = UpdateWorkspace.Create();
        string archivePath = Path.Combine(workDirectory, ApplicationUpdatePackage.AssetName(release.Version));
        string packageDirectory = Path.Combine(workDirectory, "package");
        try
        {
            var asset = new ReleaseAsset(release.Version, Path.GetFileName(archivePath), release.DownloadUri, release.Sha256, release.Size);
            await client.DownloadAsync(asset, archivePath,
                (received, total, verifying) => progress?.Report(new ApplicationUpdateProgress(received, total, verifying)),
                cancellationToken);

            ApplicationUpdatePackage.ExtractSafely(archivePath, packageDirectory);
            ApplicationUpdatePackage.Validate(packageDirectory, release.Version);
            return new PreparedApplicationUpdate(release, workDirectory, packageDirectory);
        }
        catch
        {
            UpdateWorkspace.Delete(workDirectory);
            throw;
        }
    }
}

internal sealed record ApplicationUpdateManifest(int SchemaVersion, string[] ManagedRoots);

internal static class ApplicationUpdatePackage
{
    public const string ManifestDirectoryName = "Runtime";
    public const string ManifestFileName = "terrariasplit-update-manifest.json";
    public const string MainExecutableName = "TerrariaSplit.exe";
    private static readonly HashSet<string> ProtectedRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Settings", "Data", "Worlds", "terrariasplit.log", "Terraria.exe"
    };

    public static string AssetName(Version version) => GitHubReleaseClient.PackageName(version, ReleasePlatform.Windows) + ".zip";

    public static void ExtractSafely(string archivePath, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        string root = Path.GetFullPath(destinationDirectory) + Path.DirectorySeparatorChar;
        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string target = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Update archive contains an unsafe path.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    public static ApplicationUpdateManifest Validate(string packageDirectory, Version? expectedVersion = null)
    {
        UpdateWorkspace.ValidateTree(packageDirectory);
        ApplicationUpdateManifest manifest = ReadManifest(packageDirectory);

        foreach (string root in manifest.ManagedRoots)
        {
            ValidateManagedRoot(root);
            string path = Path.Combine(packageDirectory, root);
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                throw new InvalidDataException($"Managed update path is missing: {root}");
            }
        }

        if (!File.Exists(Path.Combine(packageDirectory, MainExecutableName)) ||
            !manifest.ManagedRoots.Contains(MainExecutableName, StringComparer.OrdinalIgnoreCase) ||
            !manifest.ManagedRoots.Contains(ManifestDirectoryName, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Update manifest does not manage required application files.");
        }

        if (expectedVersion is not null)
        {
            string executablePath = Path.Combine(packageDirectory, MainExecutableName);
            string? fileVersion = FileVersionInfo.GetVersionInfo(executablePath).FileVersion;
            if (!Version.TryParse(fileVersion, out Version? packageVersion) || packageVersion != expectedVersion)
            {
                throw new InvalidDataException("Update package version does not match the GitHub release.");
            }
        }

        return manifest;
    }

    public static ApplicationUpdateManifest ReadManifest(string directory)
    {
        string path = ManifestPath(directory);
        UpdateWorkspace.EnsureNoLinks(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024)
        {
            throw new InvalidDataException("Update manifest is missing.");
        }

        ApplicationUpdateManifest? manifest = JsonSerializer.Deserialize<ApplicationUpdateManifest>(
            File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (manifest is not { SchemaVersion: 1, ManagedRoots.Length: > 0 } ||
            manifest.ManagedRoots.Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.ManagedRoots.Length)
            throw new InvalidDataException("Update manifest is invalid or contains duplicate roots.");
        return manifest;
    }

    public static string ManifestPath(string directory) =>
        Path.Combine(directory, ManifestDirectoryName, ManifestFileName);

    public static void ValidateManagedRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) ||
            Path.IsPathRooted(root) ||
            root.Contains(Path.DirectorySeparatorChar) ||
            root.Contains(Path.AltDirectorySeparatorChar) ||
            root.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            root.EndsWith('.') || root.EndsWith(' ') ||
            root.StartsWith(".terrariasplit-update-", StringComparison.OrdinalIgnoreCase) ||
            root is "." or ".." ||
            ProtectedRoots.Contains(root))
        {
            throw new InvalidDataException($"Unsafe managed update root: {root}");
        }
    }
}

internal static class ApplicationUpdateLauncher
{
    public static void Launch(PreparedApplicationUpdate update, int parentProcessId, string targetDirectory)
    {
        ValidatePaths(update.WorkDirectory, update.PackageDirectory, targetDirectory);
        ApplicationUpdatePackage.Validate(update.PackageDirectory, update.Release.Version);
        VerifyTargetWritable(targetDirectory);
        string currentExecutable = Path.Combine(targetDirectory, ApplicationUpdatePackage.MainExecutableName);
        if (!File.Exists(currentExecutable))
        {
            throw new InvalidOperationException("The installed TerrariaSplit executable is unavailable.");
        }

        string helperPath = Path.Combine(update.WorkDirectory, "TerrariaSplit.Update.exe");
        File.Copy(currentExecutable, helperPath, overwrite: false);

        var startInfo = new ProcessStartInfo
        {
            FileName = helperPath,
            WorkingDirectory = update.WorkDirectory,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add("--apply-update");
        startInfo.ArgumentList.Add("--version");
        startInfo.ArgumentList.Add(update.Release.Version.ToString(4));
        startInfo.ArgumentList.Add("--parent-pid");
        startInfo.ArgumentList.Add(parentProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("--package");
        startInfo.ArgumentList.Add(update.PackageDirectory);
        startInfo.ArgumentList.Add("--target");
        startInfo.ArgumentList.Add(targetDirectory);
        startInfo.ArgumentList.Add("--work");
        startInfo.ArgumentList.Add(update.WorkDirectory);
        using Process helper = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the update helper.");
    }

    internal static void ValidatePaths(string work, string package, string target)
    {
        UpdateWorkspace.Validate(work);
        UpdateWorkspace.EnsureSeparate(work, target);
        UpdateWorkspace.EnsureSeparate(work, Path.GetDirectoryName(AppContextRuntimeDataPaths.Default.SettingsDirectory)!);
        if (!Path.IsPathFullyQualified(target) ||
            !string.Equals(Path.GetFullPath(package), Path.Combine(Path.GetFullPath(work), "package"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update package does not belong to this workspace.");
        if (!File.Exists(Path.Combine(target, ApplicationUpdatePackage.MainExecutableName)))
            throw new InvalidDataException("The target does not contain an installed timer.");
    }

    private static void VerifyTargetWritable(string targetDirectory)
    {
        string probe = Path.Combine(targetDirectory, $".terrariasplit-update-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(probe, string.Empty);
        }
        finally
        {
            if (File.Exists(probe))
            {
                File.Delete(probe);
            }
        }
    }
}

internal static class ApplicationUpdateCommandLine
{
    private static UpdateStartupHandshake? pendingStartup;

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Contains("--apply-update", StringComparer.Ordinal))
        {
            exitCode = RunApply(args);
            return true;
        }
        pendingStartup = UpdateStartupHandshake.Parse(args, "--cleanup-update");
        return false;
    }

    internal static void NotifyDesktopReady() =>
        Interlocked.Exchange(ref pendingStartup, null)?.DesktopReady();

    private static int RunApply(string[] args)
    {
        if (!TryValue(args, "--parent-pid", out var parentText) || !int.TryParse(parentText, out var parentPid) ||
            !TryValue(args, "--version", out var versionText) || !Version.TryParse(versionText, out var version) || version.Revision < 0 ||
            !TryValue(args, "--target", out var target) || !TryValue(args, "--package", out var package) ||
            !TryValue(args, "--work", out var work)) return 2;

        using var operation = AppLog.BeginOperation("Apply application update", new { version });
        bool canRestart = false;
        try
        {
            ApplicationUpdateLauncher.ValidatePaths(work!, package!, target!);
            string helperPath = Path.GetFullPath(Path.Combine(work!, "TerrariaSplit.Update.exe"));
            if (!string.Equals(Environment.ProcessPath, helperPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update helper must run from its own workspace.");
            if (!WaitForProcess(parentPid, TimeSpan.FromMinutes(2)))
                throw new TimeoutException("TerrariaSplit did not exit before the update timeout.");
            canRestart = true;
            var startup = UpdateStartupHandshake.Create(work!);
            InstallFiles(package!, target!, Path.GetFileName(work!)!, version, transaction =>
                transaction.ConfirmStartup(() => Restart(target!, startup), startup, TimeSpan.FromSeconds(45)));
            return 0;
        }
        catch (Exception ex)
        {
            var fault = AppLog.Failure("Update", "update.install.failed", "Application update failed.",
                "The updater attempted to restore the previous installation.", ex);
            SettingsMessageDialog.ShowThemed(null, "TerrariaSplit Update", fault.ToReport(), MessageBoxButtons.OK,
                MessageBoxIcon.Error, static key => key, selectableMessage: true, fault: fault);
            if (canRestart && ex is not AggregateException)
            {
                try { using Process original = Restart(target!); }
                catch (Exception restartError)
                {
                    AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning, "Update", "update.restart.failed", exception: restartError);
                }
            }
            return 1;
        }
    }

    private static Process Restart(string target, UpdateStartupHandshake? startup = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(target, ApplicationUpdatePackage.MainExecutableName),
            WorkingDirectory = target,
            UseShellExecute = false
        };
        startup?.AddArguments(start, "--cleanup-update");
        return Process.Start(start) ?? throw new InvalidOperationException("Could not restart TerrariaSplit.");
    }

    internal static void InstallFiles(string packageDirectory, string targetDirectory, string transactionId,
        Version? expectedVersion, Action<UpdateTransaction> confirm)
    {
        if (!Guid.TryParseExact(transactionId, "N", out _))
            throw new InvalidDataException("Invalid update transaction ID.");
        UpdateWorkspace.EnsureSeparate(packageDirectory, targetDirectory);
        var next = ApplicationUpdatePackage.Validate(packageDirectory, expectedVersion);
        var current = File.Exists(ApplicationUpdatePackage.ManifestPath(targetDirectory))
            ? ApplicationUpdatePackage.ReadManifest(targetDirectory)
            : next;
        var roots = current.ManagedRoots.Concat(next.ManagedRoots).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string root in roots)
        {
            ApplicationUpdatePackage.ValidateManagedRoot(root);
            string existing = Path.Combine(targetDirectory, root);
            if (Directory.Exists(existing)) UpdateWorkspace.ValidateTree(existing);
            else UpdateWorkspace.EnsureNoLinks(existing);
        }

        // The download can be on another volume. Only rename files inside the installation.
        string work = Path.Combine(targetDirectory, ".terrariasplit-update-" + transactionId);
        string staging = Path.Combine(work, "new");
        string backup = Path.Combine(work, "old");
        UpdateWorkspace.EnsureNoLinks(work);
        if (Path.Exists(work)) throw new IOException("The update transaction directory already exists.");
        Directory.CreateDirectory(work);
        bool preserve = false;
        try
        {
            Directory.CreateDirectory(backup);
            Directory.CreateDirectory(staging);
            foreach (string root in next.ManagedRoots)
                Copy(Path.Combine(packageDirectory, root), Path.Combine(staging, root));
            ApplicationUpdatePackage.Validate(staging, expectedVersion);

            UpdateTransaction.Apply(transaction =>
            {
                foreach (string root in roots)
                {
                    string existing = Path.Combine(targetDirectory, root);
                    if (Path.Exists(existing)) transaction.Move(existing, Path.Combine(backup, root));
                }
                foreach (string root in next.ManagedRoots)
                    transaction.Move(Path.Combine(staging, root), Path.Combine(targetDirectory, root));
                confirm(transaction);
            });
        }
        catch (AggregateException)
        {
            preserve = true;
            throw;
        }
        finally
        {
            if (!preserve) UpdateWorkspace.DeleteCreatedDirectory(work);
        }
    }

    private static void Copy(string source, string destination)
    {
        if (File.Exists(source))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: false);
            return;
        }

        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: false);
        }
    }
}
