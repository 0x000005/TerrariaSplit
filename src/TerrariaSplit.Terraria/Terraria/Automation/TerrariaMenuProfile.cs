using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Automation;

public enum TerrariaMenuProfileKind
{
    StateDriven,
    Legacy1449
}

public readonly record struct TerrariaMenuProfile(TerrariaMenuProfileKind Kind, string Name)
{
    public string GameVersion { get; init; } = string.Empty;

    public static TerrariaMenuProfile StateDriven { get; } = new(
        TerrariaMenuProfileKind.StateDriven, "Terraria 1.4.5+ state-driven menu") { GameVersion = "1.4.5.8" };

    public static TerrariaMenuProfile Legacy1449 { get; } = new(
        TerrariaMenuProfileKind.Legacy1449, "Terraria 1.4.4 legacy menu") { GameVersion = "1.4.4.9" };

    public static TerrariaMenuProfile FromVersion(string? fileVersion)
    {
        TerrariaFeatureMatch match = TerrariaFeatureCatalog.Resolve(TerrariaFeature.ForegroundWorldCreation, fileVersion);
        if (!match.CanAttempt) throw new InvalidOperationException("Terraria menu automation is unavailable: " + match.Diagnostic);
        TerrariaMenuProfile profile = match.Implementation switch
        {
            TerrariaImplementation.LegacyMenu => Legacy1449,
            TerrariaImplementation.StateDrivenMenu => StateDriven,
            _ => throw new InvalidOperationException("No menu implementation is registered: " + match.Diagnostic)
        };
        return profile with { GameVersion = match.Version.ToString() };
    }

    internal static async Task<TerrariaMenuProfile> ResolveSessionAsync(TerrariaGameSession session, CancellationToken token)
    {
        session.Lifetime.ThrowIfCancellationRequested();
        string? version = GetSessionVersion(session);
        if (!TerrariaFeatureCatalog.TryParseVersion(version, out _))
            version = (await TerrariaRuntimeLayoutCache.Shared.GetAsync(session.Identity, null, token).ConfigureAwait(false)).TerrariaVersion;
        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"Terraria version unavailable; pid={session.Identity.ProcessId}; path={session.Metadata.ExecutablePath}; metadataError={session.Metadata.ReadError}");
        return FromVersion(version);
    }

    internal static string? TryGetRunningTerrariaFileVersion()
    {
        TerrariaGameSession? session = TerrariaSessionManager.Shared.GetCurrent();
        return session is null ? null : GetSessionVersion(session);
    }

    internal static string? GetSessionVersion(TerrariaGameSession session, TerrariaRuntimeLayoutCache? cache = null) =>
        (cache ?? TerrariaRuntimeLayoutCache.Shared).TryGet(session.Identity, out TerrariaRuntimeMemoryLayout? layout)
            ? layout!.TerrariaVersion : session.Metadata.Version;

    internal static bool IsMainMenuUpscaleDisabled()
    {
        try
        {
            string configPath = TerrariaConfigPath();
            if (!File.Exists(configPath))
            {
                return false;
            }

            using FileStream stream = File.OpenRead(configPath);
            using JsonDocument document = JsonDocument.Parse(stream);
            return document.RootElement.TryGetProperty("SettingDontScaleMainMenuUp", out JsonElement value) &&
                value.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogWarning(ex, "Could not read the Terraria menu scale; using the default scale.");
            return false;
        }
    }

    internal static bool IsExclusiveFullscreenConfigured()
    {
        try
        {
            string configPath = TerrariaConfigPath();
            if (!File.Exists(configPath))
            {
                return false;
            }

            using FileStream stream = File.OpenRead(configPath);
            using JsonDocument document = JsonDocument.Parse(stream);
            JsonElement root = document.RootElement;
            bool fullscreen = root.TryGetProperty("Fullscreen", out JsonElement fullscreenValue) &&
                fullscreenValue.ValueKind == JsonValueKind.True;
            bool borderless = root.TryGetProperty("WindowBorderless", out JsonElement borderlessValue) &&
                borderlessValue.ValueKind == JsonValueKind.True;
            return fullscreen && !borderless;
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogWarning(ex, "Could not read Terraria fullscreen settings; using window geometry.");
            return false;
        }
    }

    private static string TerrariaConfigPath()
    {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "My Games",
            "Terraria",
            "config.json");
    }
}
