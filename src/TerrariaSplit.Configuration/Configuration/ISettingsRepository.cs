namespace TerrariaSplit.Configuration;

public interface ISettingsRepository
{
    string SettingsDirectory { get; }

    string SettingsPath { get; }

    string SettingsFileName { get; }

    AppSettings Load();

    AppSettings Load(string path);

    SettingsProfileCandidate ReadCandidate(string path);

    bool TryActivate(SettingsProfileCandidate candidate, Func<AppSettings, bool> apply);

    IReadOnlyList<string> GetSettingsFiles();
}

public sealed record SettingsProfileCandidate(string Path, string SourceJson, AppSettings Settings);
