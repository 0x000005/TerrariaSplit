using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using TerrariaSplit.Infrastructure;
using Microsoft.Extensions.Logging;

namespace TerrariaSplit.Client.Updating;

internal sealed record ReleaseAsset(Version Version, string Name, Uri DownloadUri, string Sha256, long Size);
internal enum AssetIssue { Missing, InvalidDigest, InvalidSize, InvalidUrl }
internal sealed record GitHubRelease(Version Version, string Tag, string Notes, ReleaseAsset? Asset, AssetIssue? Issue);
internal enum ReleasePlatform { Windows, Linux }

internal sealed class GitHubReleaseClient : IDisposable
{
    public const string RepositoryOwner = "0x000005";
    public const string RepositoryName = "TerrariaSplit";
    public const long MaximumPackageBytes = 512L * 1024 * 1024;
    private static readonly Uri LatestReleaseUri = new($"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest");
    private static readonly Regex StableTagPattern = new(@"^v(?<version>\d+\.\d+\.\d+\.\d+)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Sha256Pattern = new(@"^[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant);
    private readonly HttpClient httpClient;
    private readonly ReleasePlatform platform;

    public GitHubReleaseClient(ReleasePlatform platform, HttpMessageHandler? handler, Version? currentVersion)
    {
        this.platform = platform;
        CurrentVersion = currentVersion ?? typeof(GitHubReleaseClient).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
        httpClient = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);
        httpClient.Timeout = Timeout.InfiniteTimeSpan;
        httpClient.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        string product = platform == ReleasePlatform.Linux ? "TerrariaSplit-Linux" : "TerrariaSplit";
        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(product, CurrentVersion.ToString()));
        httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    public Version CurrentVersion { get; }

    private static readonly string? ProductLabel = typeof(GitHubReleaseClient).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

    public static string DisplayVersion(Version current) =>
        IsBeta(current) ? ProductLabel! : current.ToString(4);

    private static bool IsBeta(Version current) => ProductLabel == $"{current}-beta";

    // Only stable tags reach this comparison. A stable build supersedes its matching beta.
    public static bool IsUpgrade(Version latest, Version current) =>
        latest > current || (latest == current && IsBeta(current));

    public async Task<GitHubRelease?> CheckAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(LatestReleaseUri, timeout.Token);
            if (platform == ReleasePlatform.Linux && response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            await using Stream content = await response.Content.ReadAsStreamAsync(timeout.Token);
            using JsonDocument document = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token);
            return ParseRelease(document.RootElement, platform, CurrentVersion);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("GitHub update check did not finish within twenty seconds.");
        }
    }

    public static string PackageName(Version version, ReleasePlatform platform) =>
        $"TerrariaSplit-v{version.ToString(4)}-{(platform == ReleasePlatform.Linux ? "linux" : "win")}-x64";

    public static GitHubRelease ParseRelease(JsonElement root, ReleasePlatform platform, Version? currentVersion = null)
    {
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
        {
            throw new InvalidDataException("GitHub latest release is not a stable release.");
        }

        string tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        Match match = StableTagPattern.Match(tag);
        if (!match.Success || !Version.TryParse(match.Groups["version"].Value, out Version? version) || version.Revision < 0)
        {
            throw new InvalidDataException($"Unsupported GitHub release tag: {tag}");
        }

        if (platform == ReleasePlatform.Windows && currentVersion is not null && !IsUpgrade(version, currentVersion))
            return new GitHubRelease(version, tag, string.Empty, null, null);

        string notes = root.TryGetProperty("body", out JsonElement body) && body.ValueKind == JsonValueKind.String
            ? body.GetString()! : string.Empty;
        JsonElement[] candidates = root.GetProperty("assets").EnumerateArray()
            .Where(asset => asset.TryGetProperty("name", out JsonElement name) &&
                name.ValueKind == JsonValueKind.String && MatchesPackage(name.GetString()!, version, platform))
            .OrderBy(asset => asset.GetProperty("name").GetString(), StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            return new GitHubRelease(version, tag, notes, null, AssetIssue.Missing);
        }

        AssetIssue? firstIssue = null;
        foreach (JsonElement candidate in candidates)
        {
            string name = candidate.GetProperty("name").GetString()!;
            string digest = candidate.TryGetProperty("digest", out JsonElement digestElement) && digestElement.ValueKind == JsonValueKind.String
                ? digestElement.GetString()! : string.Empty;
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !Sha256Pattern.IsMatch(digest[7..]))
            {
                firstIssue ??= AssetIssue.InvalidDigest;
                continue;
            }

            if (!candidate.TryGetProperty("size", out JsonElement sizeElement) || sizeElement.ValueKind != JsonValueKind.Number ||
                !sizeElement.TryGetInt64(out long size) || size <= 0 || size > MaximumPackageBytes)
            {
                firstIssue ??= AssetIssue.InvalidSize;
                continue;
            }

            string url = candidate.TryGetProperty("browser_download_url", out JsonElement urlElement) && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString()! : string.Empty;
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? downloadUri) || !IsRepositoryDownloadUri(downloadUri, version, name))
            {
                firstIssue ??= AssetIssue.InvalidUrl;
                continue;
            }

            return new GitHubRelease(version, tag, notes, new ReleaseAsset(version, name, downloadUri, digest[7..].ToLowerInvariant(), size), null);
        }

        return new GitHubRelease(version, tag, notes, null, firstIssue);
    }

    public async Task<string> DownloadAsync(
        ReleaseAsset asset,
        string destinationPath,
        Action<long, long, bool> report,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(asset);
        if (asset.Size <= 0 || asset.Size > MaximumPackageBytes || !Sha256Pattern.IsMatch(asset.Sha256) ||
            !MatchesPackage(asset.Name, asset.Version, platform) || !IsRepositoryDownloadUri(asset.DownloadUri, asset.Version, asset.Name))
        {
            throw new InvalidDataException("The update asset cannot be verified.");
        }

        string target = System.IO.Path.GetFullPath(destinationPath);
        string directory = System.IO.Path.GetDirectoryName(target) ?? throw new ArgumentException("A download directory is required.", nameof(destinationPath));
        if (!Directory.Exists(directory) || File.Exists(target) || Directory.Exists(target))
        {
            throw new IOException("Choose a new file in an existing download directory. Existing files are not overwritten.");
        }

        string temporaryPath = System.IO.Path.Combine(directory, $".terrariasplit-download-{Guid.NewGuid():N}.part");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(asset.DownloadUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long declaredLength && declaredLength != asset.Size)
            {
                throw new InvalidDataException("The update response length does not match the GitHub release asset.");
            }

            await using Stream source = await response.Content.ReadAsStreamAsync(timeout.Token);
            using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            var progressClock = Stopwatch.StartNew();
            byte[] buffer = new byte[128 * 1024];
            report(0, asset.Size, false);
            await using (var destination = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while (true)
                {
                    int read = await source.ReadAsync(buffer, timeout.Token);
                    if (read == 0) break;
                    if (read > asset.Size - received)
                    {
                        throw new InvalidDataException("The update download exceeded its declared size.");
                    }

                    received += read;
                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    if (progressClock.ElapsedMilliseconds >= 100)
                    {
                        report(received, asset.Size, false);
                        progressClock.Restart();
                    }
                }

                await destination.FlushAsync(timeout.Token);
            }

            if (received != asset.Size)
            {
                throw new InvalidDataException("The update download ended before the declared length was received.");
            }

            report(received, asset.Size, true);
            byte[] actualHash = hash.GetHashAndReset();
            if (!CryptographicOperations.FixedTimeEquals(actualHash, Convert.FromHexString(asset.Sha256)))
            {
                throw new InvalidDataException("The downloaded package SHA-256 does not match the GitHub digest.");
            }

            timeout.Token.ThrowIfCancellationRequested();
            File.Move(temporaryPath, target, overwrite: false);
            return target;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The update download did not finish within fifteen minutes.");
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Event(LogLevel.Warning, "Update", "update.download.cleanup-failed", new { temporaryPath }, exception);
            }
        }
    }

    private static bool MatchesPackage(string name, Version version, ReleasePlatform platform)
    {
        if (version.Revision < 0) return false;
        string prefix = PackageName(version, platform);
        return name == prefix + ".zip" || (platform == ReleasePlatform.Linux && name == prefix + ".tar.gz");
    }

    private static bool IsRepositoryDownloadUri(Uri uri, Version version, string assetName)
    {
        return uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
            string.Equals(uri.AbsolutePath, $"/{RepositoryOwner}/{RepositoryName}/releases/download/v{version.ToString(4)}/{assetName}", StringComparison.Ordinal);
    }

    public void Dispose() => httpClient.Dispose();
}
