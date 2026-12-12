using System.Text.Json;
using TerrariaSplit.Client.Updating;

namespace TerrariaSplit.Desktop.Updating;

public sealed record LinuxUpdateAsset(Version Version, string Name, Uri DownloadUri, string Sha256, long Size);
public sealed record LinuxUpdateRelease(Version Version, string Tag, string Notes, LinuxUpdateAsset? Asset, string? AssetIssue);
public sealed record LinuxUpdateCheckResult(Version CurrentVersion, LinuxUpdateRelease? Release)
{
    public bool IsNewer => Release is not null && GitHubReleaseClient.IsUpgrade(Release.Version, CurrentVersion);
}
public readonly record struct LinuxUpdateDownloadProgress(long BytesReceived, long TotalBytes, bool Verifying = false);
public sealed record LinuxVerifiedUpdateDownload(string Path, string Sha256, long Size);

public sealed class GitHubLinuxUpdateService : IDisposable
{
    public const string RepositoryOwner = GitHubReleaseClient.RepositoryOwner;
    public const string RepositoryName = GitHubReleaseClient.RepositoryName;
    public const long MaximumPackageBytes = GitHubReleaseClient.MaximumPackageBytes;
    private readonly GitHubReleaseClient client;

    public GitHubLinuxUpdateService(HttpMessageHandler? handler = null, Version? currentVersion = null)
    {
        client = new GitHubReleaseClient(ReleasePlatform.Linux, handler, currentVersion);
    }

    public Version CurrentVersion => client.CurrentVersion;

    public async Task<LinuxUpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        GitHubRelease? release = await client.CheckAsync(cancellationToken);
        return new LinuxUpdateCheckResult(CurrentVersion, release is null ? null : ToLinuxRelease(release));
    }

    public static LinuxUpdateRelease ParseRelease(JsonElement root) =>
        ToLinuxRelease(GitHubReleaseClient.ParseRelease(root, ReleasePlatform.Linux));

    private static LinuxUpdateRelease ToLinuxRelease(GitHubRelease release)
    {
        LinuxUpdateAsset? asset = release.Asset is { } file
            ? new LinuxUpdateAsset(file.Version, file.Name, file.DownloadUri, file.Sha256, file.Size)
            : null;
        string? issue = release.Issue switch
        {
            AssetIssue.Missing => "LinuxUpdate.AssetMissing",
            AssetIssue.InvalidDigest => "LinuxUpdate.InvalidDigest",
            AssetIssue.InvalidSize => "LinuxUpdate.InvalidSize",
            AssetIssue.InvalidUrl => "LinuxUpdate.InvalidUrl",
            _ => null
        };
        return new LinuxUpdateRelease(release.Version, release.Tag, release.Notes, asset, issue);
    }

    public async Task<LinuxVerifiedUpdateDownload> DownloadAsync(
        LinuxUpdateAsset asset,
        string destinationPath,
        IProgress<LinuxUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var file = new ReleaseAsset(asset.Version, asset.Name, asset.DownloadUri, asset.Sha256, asset.Size);
        string target = await client.DownloadAsync(file, destinationPath,
            (received, total, verifying) => progress?.Report(new LinuxUpdateDownloadProgress(received, total, verifying)),
            cancellationToken);
        return new LinuxVerifiedUpdateDownload(target, asset.Sha256.ToLowerInvariant(), asset.Size);
    }

    internal async Task<PreparedLinuxApplicationUpdate> PrepareAsync(
        LinuxUpdateAsset asset,
        IProgress<LinuxUpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (asset.Name != LinuxUpdatePackage.RootName(asset.Version) + ".tar.gz")
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.InvalidPackage");
        string work = UpdateWorkspace.Create();
        try
        {
            string archive = Path.Combine(work, asset.Name);
            await DownloadAsync(asset, archive, progress, cancellationToken);
            await Task.Run(() => LinuxUpdatePackage.ExtractSafely(archive, work, asset.Version, cancellationToken), cancellationToken);
            return new PreparedLinuxApplicationUpdate(asset, work, Path.Combine(work, LinuxUpdatePackage.RootName(asset.Version)));
        }
        catch
        {
            UpdateWorkspace.Delete(work);
            throw;
        }
    }

    public void Dispose() => client.Dispose();
}
