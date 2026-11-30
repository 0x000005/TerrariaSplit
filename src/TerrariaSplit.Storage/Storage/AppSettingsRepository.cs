namespace TerrariaSplit.Storage;

public sealed class AppSettingsRepository : ISettingsRepository
{
    private const string DefaultSettingsFileName = "settings.json";
    private const string ActiveSettingsFileName = "active-profile.txt";

    private readonly IRuntimeDataPaths paths;
    private readonly RouteDataRepository routeData;
    private readonly RoutePresetRepository routes;
    private string activeSettingsPath;

    public AppSettingsRepository(IRuntimeDataPaths? paths = null, SplitTimeSetRepository? splitTimeSets = null)
    {
        this.paths = paths ?? AppContextRuntimeDataPaths.Default;
        routeData = new RouteDataRepository(splitTimeSets ?? new SplitTimeSetRepository(this.paths));
        routes = new RoutePresetRepository(this.paths);
        activeSettingsPath = Path.Combine(SettingsDirectory, DefaultSettingsFileName);
    }

    public string SettingsDirectory => paths.SettingsDirectory;

    public string SettingsPath => activeSettingsPath;

    public string SettingsFileName => Path.GetFileName(SettingsPath);

    private string ActiveSettingsPath => Path.Combine(SettingsDirectory, ActiveSettingsFileName);

    public AppSettings Load()
    {
        var validatedJson = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool ValidateAndCache(string path)
        {
            if (!SettingsSerializer.TryReadValidSettingsFile(path, out string json))
            {
                return false;
            }

            validatedJson[path] = json;
            return true;
        }

        string path = SettingsProfileStore.GetRememberedSettingsPath(
            SettingsDirectory,
            ActiveSettingsPath,
            () => GetFallbackSettingsPath(ValidateAndCache),
            NormalizeSettingsPath,
            ValidateAndCache);
        return validatedJson.TryGetValue(path, out string? json)
            ? Load(path, json)
            : Load(path);
    }

    public AppSettings Load(string path)
    {
        return Load(path, validatedJson: null);
    }

    private AppSettings Load(string path, string? validatedJson)
    {
        activeSettingsPath = NormalizeSettingsPath(path);
        LoadedSettingsDocument document = validatedJson is null
            ? ReadSettingsDocument(SettingsPath)
            : ReadSettingsDocument(SettingsPath, validatedJson);
        AppSettings settings = document.Settings;
        bool importedRoute = routes.LoadInto(settings, SettingsPath, document.ShouldSaveDefaults);
        ComparisonSettings legacySelection = AppSettingsCloner.CloneComparisonSettings(settings.Comparison);
        SettingsNormalizer.Normalize(settings);
        bool importedData = routeData.LoadInto(settings, legacySelection);

        if (document.ShouldSaveDefaults || importedRoute || importedData)
        {
            OperationResult migrated = Save(settings);
            if (migrated.Failed) throw new IOException(migrated.Message, migrated.Exception);
            routes.LoadInto(settings, SettingsPath, newProfile: false);
            routeData.LoadInto(settings);
        }

        RememberActiveSettingsFile();

        return settings;
    }

    public IReadOnlyList<string> GetSettingsFiles()
    {
        return EnumerateOrderedSettingsFiles()
            .Where(SettingsSerializer.IsValidSettingsFile)
            .ToList();
    }

    public OperationResult Save(AppSettings settings)
    {
        AppSettings snapshot = AppSettingsCloner.Clone(settings);
        try
        {
            routes.PrepareSave(snapshot.Route);
            SettingsNormalizer.Normalize(snapshot);
            RouteComparisonService.Capture(snapshot);
            OperationResult routeResult = routes.Save(snapshot.Route);
            if (routeResult.Failed)
            {
                return routeResult;
            }

            OperationResult dataResult = routeData.Save(snapshot.Route);
            if (dataResult.Failed) return dataResult;

            string directory = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(directory);
            return SettingsSerializer.WriteSettings(SettingsPath, AppSettingsPersistenceProjection.Create(snapshot));
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to save settings: {SettingsPath}");
            return OperationResult.Failure("Failed to save settings.", ex);
        }
    }

    private LoadedSettingsDocument ReadSettingsDocument(string path)
    {
        AppSettings settings = SettingsSerializer.ReadSettingsWithEmbeddedDefaults(
            path,
            "settings",
            out bool shouldSaveDefaults) ?? AppSettingsDefaults.Create();
        return new LoadedSettingsDocument(settings, path, shouldSaveDefaults);
    }

    private LoadedSettingsDocument ReadSettingsDocument(string path, string validatedJson)
    {
        AppSettings settings = SettingsSerializer.ReadSettingsWithEmbeddedDefaults(
            validatedJson,
            sourceExists: true,
            "settings",
            out bool shouldSaveDefaults) ?? AppSettingsDefaults.Create();
        return new LoadedSettingsDocument(settings, path, shouldSaveDefaults);
    }

    private string GetFallbackSettingsPath(Func<string, bool> isValidSettingsFile)
    {
        return EnumerateOrderedSettingsFiles().FirstOrDefault(isValidSettingsFile)
            ?? Path.Combine(SettingsDirectory, DefaultSettingsFileName);
    }

    private IEnumerable<string> EnumerateOrderedSettingsFiles()
    {
        Directory.CreateDirectory(SettingsDirectory);
        return Directory.EnumerateFiles(SettingsDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => string.Equals(
                Path.GetFileName(path),
                DefaultSettingsFileName,
                StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
    }

    private void RememberActiveSettingsFile()
    {
        SettingsProfileStore.RememberActiveSettingsFile(SettingsDirectory, ActiveSettingsPath, SettingsFileName);
    }

    private string NormalizeSettingsPath(string path)
    {
        return SettingsProfileStore.NormalizeSettingsPath(SettingsDirectory, DefaultSettingsFileName, path);
    }

}
