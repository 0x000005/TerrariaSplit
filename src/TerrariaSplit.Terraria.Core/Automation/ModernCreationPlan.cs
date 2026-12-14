namespace TerrariaSplit.Terraria.Automation;

internal enum WorldMenuAction
{
    Bootstrap, Size, Difficulty, Evil, Advanced, Special, FixedSeed, RandomSeed, ApplySeed
}

internal readonly record struct WorldMenuStep(WorldMenuAction Action, int Index = 0, string Text = "");

internal sealed class ModernCreationPlan(AutoCreateWorldSettings settings)
{
    public int Size { get; } = TerrariaWorldSeedOptions.SizeCode(settings.WorldSize);
    public int Width { get; } = AutoCreateWorldSize.Width(settings.WorldSize);
    public int Mode { get; } = TerrariaWorldSeedOptions.CopiedDifficultyCode(settings.WorldDifficulty) - 1;
    public int Evil { get; } = AutoCreateWorldEvil.Normalize(settings.WorldEvil) switch
    {
        AutoCreateWorldEvil.Crimson => 1,
        AutoCreateWorldEvil.Corruption => 0,
        _ => -1
    };
    public string FixedSeed { get; } = settings.FixedSeed?.Trim() ?? string.Empty;
    public bool[] ExpectedSpecialSeeds { get; } = SpecialOptions(settings.SpecialSeeds);

    private static bool[] SpecialOptions(string? seeds)
    {
        var options = new bool[10];
        foreach (string seed in AutoCreateSpecialWorldSeed.ParseList(seeds))
            options[AutoCreateSpecialWorldSeed.MenuIndex(seed)] = true;
        ApplyDependencies(options);
        return options;
    }

    private static void ApplyDependencies(bool[] options)
    {
        int zenith = AutoCreateSpecialWorldSeed.MenuIndex(AutoCreateSpecialWorldSeed.Zenith);
        if (options[zenith]) Array.Fill(options, true, 1, zenith - 1);
        options[zenith] = options.Skip(1).Take(zenith - 1).All(enabled => enabled);
        options[0] = !options.Skip(1).Any(enabled => enabled);
    }

    public static int PlayerDifficulty(string difficulty) => AutoCreatePlayerDifficulty.Normalize(difficulty) switch
    {
        AutoCreatePlayerDifficulty.Journey => 3,
        AutoCreatePlayerDifficulty.Mediumcore => 1,
        AutoCreatePlayerDifficulty.Hardcore => 2,
        _ => 0
    };

    public static string PlayerName(string? name) => string.IsNullOrWhiteSpace(name) ? "1" : name.Trim();

    // Copied secret seeds reset the game's other settings. Apply overrides only after bootstrap.
    public IEnumerable<WorldMenuStep> Steps()
    {
        foreach (string seed in AutoCreateSeedList.Parse(settings.SpecialSeeds))
            if (!AutoCreateSpecialWorldSeed.TryNormalize(seed, out _)) throw new InvalidDataException("Unknown special seed: " + seed);
        string bootstrap = TerrariaCopiedSeedBuilder.BuildSecretSeedBootstrapText(settings.SecretSeeds);
        if (bootstrap.Length > 0) yield return new(WorldMenuAction.Bootstrap, Text: bootstrap);
        yield return new(WorldMenuAction.Size, Size);
        yield return new(WorldMenuAction.Difficulty, Mode);
        yield return new(WorldMenuAction.Evil, Evil);
        if (AutoCreateSeedMenuPolicy.ShouldSkip(settings)) yield break;
        yield return new(WorldMenuAction.Advanced);
        foreach (string special in AutoCreateSpecialWorldSeed.ParseList(settings.SpecialSeeds))
            yield return new(WorldMenuAction.Special, AutoCreateSpecialWorldSeed.MenuIndex(special), special);
        yield return FixedSeed.Length == 0 ? new(WorldMenuAction.RandomSeed) : new(WorldMenuAction.FixedSeed, Text: FixedSeed);
        yield return new(WorldMenuAction.ApplySeed);
    }

    public static bool SeedChanged(string? before, string? after) => !string.IsNullOrWhiteSpace(after) && after != before;

    public static bool SeedSubmissionMatches(string input, string? seed, int width, int mode, int evil,
        bool[]? options, IReadOnlyList<string>? secrets, string? layoutError = null)
    {
        string text = input.Trim();
        if (TerrariaWorldSeedMetadata.TryParseCopied(text, out var copied))
        {
            if (layoutError is not null) throw new InvalidDataException(layoutError);
            string[] serializedOrder = [AutoCreateSpecialWorldSeed.Drunk, AutoCreateSpecialWorldSeed.NotTheBees,
                AutoCreateSpecialWorldSeed.ForTheWorthy, AutoCreateSpecialWorldSeed.Celebration, AutoCreateSpecialWorldSeed.TheConstant,
                AutoCreateSpecialWorldSeed.Remix, AutoCreateSpecialWorldSeed.NoTraps, AutoCreateSpecialWorldSeed.Zenith, AutoCreateSpecialWorldSeed.Skyblock];
            var expectedOptions = new bool[serializedOrder.Length + 1];
            for (int bit = 0; bit < serializedOrder.Length; bit++)
                expectedOptions[AutoCreateSpecialWorldSeed.MenuIndex(serializedOrder[bit])] = (copied.SpecialSeedMask & (1 << bit)) != 0;
            ApplyDependencies(expectedOptions);
            return secrets is not null && seed is not null && string.Join("|", secrets.Append(seed)) == copied.SeedText &&
                options is not null && options.SequenceEqual(expectedOptions) &&
                width == (copied.SizeCode == 1 ? 4200 : copied.SizeCode == 2 ? 6400 : 8400) &&
                mode == copied.DifficultyCode - 1 && evil == (copied.HasCrimson ? 1 : 0);
        }
        return seed == text || seed == "" && secrets is not null && secrets.Contains(text, StringComparer.Ordinal);
    }
}
