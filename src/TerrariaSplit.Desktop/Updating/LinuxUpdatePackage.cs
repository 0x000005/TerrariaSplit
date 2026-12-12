using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using TerrariaSplit.Client.Updating;

namespace TerrariaSplit.Desktop.Updating;

internal sealed record LinuxUpdateManifest(int SchemaVersion, string[] ManagedRoots);

internal static class LinuxUpdatePackage
{
    internal const string ExecutableName = "TerrariaSplit.Desktop";
    internal const string ManifestRelativePath = "Runtime/terrariasplit-update-manifest.json";
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private const int MaximumEntryCount = 20000;
    private static readonly Regex InstallationName = new(@"^TerrariaSplit-v\d+\.\d+\.\d+\.\d+(-beta)?-linux-x64\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ProtectedRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Settings", "Data", "Worlds", "terrariasplit.log", "Terraria.exe"
    };

    internal static string RootName(Version version) => GitHubReleaseClient.PackageName(version, ReleasePlatform.Linux);

    internal static bool IsInstallationDirectoryName(string name) => InstallationName.IsMatch(name);

    internal static void ExtractSafely(string archivePath, string workDirectory, Version version, CancellationToken cancellationToken)
    {
        string expectedRoot = RootName(version);
        string destination = Path.GetFullPath(workDirectory);
        EnsureNoLinks(destination);
        var names = new HashSet<string>(StringComparer.Ordinal);
        long totalBytes = 0;
        int entryCount = 0;
        using FileStream archive = File.OpenRead(archivePath);
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);
        while (reader.GetNextEntry(copyData: false) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++entryCount > MaximumEntryCount)
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.EntryLimit");
            string name = entry.Name.TrimEnd('/');
            string[] components = name.Split('/');
            if (components.Length == 0 || components[0] != expectedRoot ||
                components.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".." || part.Contains('\\') || part.Contains(':')) ||
                !names.Add(name) || (components.Length > 1 && ProtectedRoots.Contains(components[1])))
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.UnsafePath");
            if (entry.EntryType is not (TarEntryType.Directory or TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                (components.Length == 1 && entry.EntryType != TarEntryType.Directory))
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.UnsupportedEntry");
            string target = Path.GetFullPath(Path.Combine(destination, name));
            if (!IsWithin(target, destination))
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.OutsideStaging");
            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(target);
                continue;
            }
            if (entry.Length < 0 || entry.Length > MaximumExpandedBytes - totalBytes)
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.ExpandedSize");
            totalBytes += entry.Length;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Stream source = entry.DataStream ?? Stream.Null;
                byte[] buffer = new byte[128 * 1024];
                long copied = 0;
                int read;
                while ((read = source.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    copied += read;
                    if (copied > entry.Length) throw LinuxUpdateIssue.InvalidData("LinuxUpdate.EntrySize");
                    output.Write(buffer, 0, read);
                }
                if (copied != entry.Length) throw LinuxUpdateIssue.InvalidData("LinuxUpdate.IncompleteEntry");
            }
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(target, entry.Mode & (UnixFileMode)0x1ff);
        }
        if (entryCount == 0) throw LinuxUpdateIssue.InvalidData("LinuxUpdate.EmptyArchive");
        Validate(Path.Combine(destination, expectedRoot), version);
    }

    internal static LinuxUpdateManifest Validate(string directory, Version? expectedVersion = null)
    {
        string root = Path.GetFullPath(directory);
        EnsureNoLinks(root);
        string manifestPath = Path.Combine(root, ManifestRelativePath);
        if (!File.Exists(manifestPath) || new FileInfo(manifestPath).Length > 1024 * 1024)
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.MissingManifest");
        EnsureNoLinks(manifestPath);
        LinuxUpdateManifest? manifest = JsonSerializer.Deserialize<LinuxUpdateManifest>(File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (manifest is not { SchemaVersion: 1, ManagedRoots.Length: > 0 })
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.ManifestSchema");
        var managed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string name in manifest.ManagedRoots)
        {
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.Contains('/') || name.Contains('\\') ||
                name.Contains(':') || ProtectedRoots.Contains(name) || !managed.Add(name))
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.ManifestRoot");
        }
        string[] actualRoots = Directory.EnumerateFileSystemEntries(root).Select(path => Path.GetFileName(path)!).ToArray();
        if (!managed.SetEquals(actualRoots))
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.UnmanagedFiles");
        // The root was checked above. Validate descendants before entering each
        // directory, without walking the parent chain again for every asset.
        foreach (var _ in EnumerateTree(root)) { }
        foreach (string name in LinuxPackageFiles.RequiredPaths)
        {
            string path = Path.Combine(root, name);
            if (name.EndsWith('/'))
            {
                if (!Directory.Exists(path) || !Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any())
                    throw LinuxUpdateIssue.InvalidData("LinuxUpdate.MissingDirectory", name);
            }
            else if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.MissingFile", name);
        }
        string executable = Path.Combine(root, ExecutableName);
        Span<byte> header = stackalloc byte[20];
        using (FileStream stream = File.OpenRead(executable)) stream.ReadExactly(header);
        ReadOnlySpan<byte> elfSignature = [0x7f, (byte)'E', (byte)'L', (byte)'F', 2, 1];
        if (!header[..6].SequenceEqual(elfSignature) || header[18] != 0x3e || header[19] != 0)
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.InvalidExecutable");
        if (OperatingSystem.IsLinux() && (File.GetUnixFileMode(executable) & UnixFileMode.UserExecute) == 0)
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.ExecutePermission");
        Version? assemblyVersion = AssemblyName.GetAssemblyName(Path.Combine(root, "TerrariaSplit.Desktop.dll")).Version;
        if (assemblyVersion is null || assemblyVersion.Revision < 0 || (expectedVersion is not null && assemblyVersion != expectedVersion))
            throw LinuxUpdateIssue.InvalidData("LinuxUpdate.VersionMismatch");
        return manifest;
    }

    internal static IEnumerable<string> EnumerateTree(string root)
    {
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.Symlink");
            yield return entry.FullName;
            if (entry is DirectoryInfo)
                foreach (string child in EnumerateTree(entry.FullName)) yield return child;
        }
    }

    internal static void CopyContents(string source, string destination)
    {
        EnsureNoLinks(source);
        EnsureNoLinks(destination);
        foreach (string path in EnumerateTree(source))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, path));
            if (Directory.Exists(path)) Directory.CreateDirectory(target);
            else
            {
                File.Copy(path, target, overwrite: false);
                if (OperatingSystem.IsLinux()) File.SetUnixFileMode(target, File.GetUnixFileMode(path));
            }
        }
    }

    internal static bool IsWithin(string path, string directory) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    internal static void EnsureNoLinks(string path)
    {
        string? current = Path.GetFullPath(path);
        while (current is not null)
        {
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null || (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
                throw LinuxUpdateIssue.InvalidData("LinuxUpdate.Symlink");
            current = Path.GetDirectoryName(current);
        }
    }
}
