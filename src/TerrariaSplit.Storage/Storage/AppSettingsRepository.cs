namespace TerrariaSplit.Storage;

public sealed class AppSettingsRepository : ISettingsRepository
{
    private const string DefaultSettingsFileName = "settings.json";
    private const string ActiveSettingsFileName = "active-profile.txt";

    private readonly IRuntimeDataPaths paths;
    private readonly RouteDataRepository routeData;
    private readonly RoutePresetRepository routes;
    private string activeSettingsPath;
    private string? loadedProfileJson;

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
        using var lease = SettingsFileGuard.AcquireSettings(SettingsDirectory);
        var validatedJson = new Dictionary<string, string>(SettingsProfileStore.PathComparer);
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
        return Load(path, validatedJson.GetValueOrDefault(path));
    }

    public AppSettings Load(string path)
    {
        using var lease = SettingsFileGuard.AcquireSettings(SettingsDirectory);
        return Load(path, validatedJson: null);
    }

    public SettingsProfileCandidate ReadCandidate(string path)
    {
        using var lease = SettingsFileGuard.AcquireSettings(SettingsDirectory);
        path = NormalizeSettingsPath(path);
        if (!SettingsSerializer.TryReadValidSettingsFile(path, out string json))
            throw new InvalidDataException("The selected settings file is missing or invalid.");
        LoadedSettingsDocument document = ReadSettingsDocument(path, json);
        if (document.ShouldSaveDefaults)
            throw new InvalidDataException("Could not read the selected settings file.");
        BindRoutes(document.Settings, path, false, preview: true);
        return new(path, json, document.Settings);
    }

    public bool TryActivate(SettingsProfileCandidate candidate, Func<AppSettings, bool> apply)
    {
        string path = NormalizeSettingsPath(candidate.Path);
        if (!SettingsProfileStore.PathComparer.Equals(candidate.Path, path) || ReadProfile(path) != candidate.SourceJson)
            throw new IOException("The selected settings file changed during confirmation.");

        // A synchronous Apply may save the profile. Never hold a disk lock while calling the UI.
        var previous = (activeSettingsPath, loadedProfileJson);
        bool committed = false;
        try
        {
            activeSettingsPath = path;
            loadedProfileJson = candidate.SourceJson;
            committed = apply(candidate.Settings);
            if (committed) RememberActiveSettingsFile();
            return committed;
        }
        finally
        {
            if (!committed) (activeSettingsPath, loadedProfileJson) = previous;
        }
    }

    private bool BindRoutes(AppSettings settings, string path, bool newProfile, bool preview)
    {
        bool importedRoute = routes.LoadInto(settings, path, newProfile);
        ComparisonSettings legacySelection = AppSettingsCloner.CloneComparisonSettings(settings.Comparison);
        SettingsNormalizer.Normalize(settings);
        bool importedData = routeData.LoadInto(settings, legacySelection, preview);
        return importedRoute || importedData;
    }

    private AppSettings Load(string path, string? validatedJson)
    {
        path = NormalizeSettingsPath(path);
        string? json = validatedJson ?? ReadProfile(path);
        LoadedSettingsDocument document = ReadSettingsDocument(path, json);
        if (document.ShouldSaveDefaults && json is not null)
            SettingsFileGuard.PreserveDamagedFile(path);
        AppSettings settings = document.Settings;
        bool imported = BindRoutes(settings, path, document.ShouldSaveDefaults, preview: false);

        if (document.ShouldSaveDefaults || imported)
        {
            OperationResult migrated = SaveCore(settings, path, json, out json);
            if (migrated.Failed) throw new IOException(migrated.Message, migrated.Exception);
            routes.LoadInto(settings, path, newProfile: false);
            routeData.LoadInto(settings);
        }

        activeSettingsPath = path;
        loadedProfileJson = json;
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
        try
        {
            using var lease = SettingsFileGuard.AcquireSettings(SettingsDirectory);
            OperationResult result = SaveCore(settings, SettingsPath, loadedProfileJson, out string? saved);
            if (result.Succeeded) loadedProfileJson = saved;
            return result;
        }
        catch (Exception ex)
        {
            return OperationResult.Failure("Failed to save settings.", ex);
        }
    }

    private OperationResult SaveCore(AppSettings settings, string path, string? baseline, out string? saved)
    {
        saved = null;
        try
        {
            if (ReadProfile(path) != baseline || Directory.Exists(path))
                return OperationResult.Failure("The settings profile changed on disk. Reload the profile before saving.");
            AppSettings snapshot = AppSettingsCloner.Clone(settings);
            routes.PrepareSave(snapshot.Route);
            SettingsNormalizer.Normalize(snapshot);
            RouteComparisonService.Capture(snapshot);
            using var transaction = new SettingsSaveTransaction(SettingsDirectory);
            OperationResult routeResult = routes.Save(snapshot.Route, transaction);
            if (routeResult.Failed)
            {
                return routeResult;
            }

            OperationResult dataResult = routeData.Save(snapshot.Route, transaction);
            if (dataResult.Failed) return dataResult;

            saved = SettingsSerializer.SerializeProfile(AppSettingsPersistenceProjection.Create(snapshot));
            OperationResult result = transaction.WriteText(path, saved, "settings");
            if (result.Succeeded) transaction.Commit();
            return result;
        }
        catch (Exception ex)
        {
            return OperationResult.Failure("Failed to save settings.", ex);
        }
    }

    private static string? ReadProfile(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static LoadedSettingsDocument ReadSettingsDocument(string path, string? validatedJson)
    {
        AppSettings settings = SettingsSerializer.ReadSettingsWithEmbeddedDefaults(
            validatedJson,
            sourceExists: validatedJson is not null,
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
        return Directory.EnumerateFiles(SettingsDirectory)
            .Where(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => SettingsProfileStore.PathComparer.Equals(Path.GetFileName(path), DefaultSettingsFileName) ? 0 : 1)
            .ThenBy(Path.GetFileName, SettingsProfileStore.PathComparer);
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
