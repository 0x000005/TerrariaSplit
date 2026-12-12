namespace TerrariaSplit.Client.Updating;

internal static class LinuxPackageFiles
{
    // The publisher reads the same file from the source tree. Do not trust the
    // downloaded package to declare which nested runtime files are mandatory.
    internal static IReadOnlyList<string> RequiredPaths { get; } = ReadRequiredPaths();

    private static IReadOnlyList<string> ReadRequiredPaths()
    {
        using Stream stream = typeof(LinuxPackageFiles).Assembly.GetManifestResourceStream("TerrariaSplit.LinuxPackageFiles.txt")
            ?? throw new InvalidOperationException("The Linux package file list was not embedded.");
        using var reader = new StreamReader(stream);
        return Array.AsReadOnly(reader.ReadToEnd().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }
}
