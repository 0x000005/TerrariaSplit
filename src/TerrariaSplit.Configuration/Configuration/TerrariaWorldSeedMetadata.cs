namespace TerrariaSplit.Configuration;

public readonly record struct TerrariaWorldSeedMetadata(
    string SeedText,
    int SizeCode,
    int DifficultyCode,
    bool HasCrimson,
    int SpecialSeedMask)
{
    public static bool TryParseCopied(string? input, out TerrariaWorldSeedMetadata metadata)
    {
        metadata = default;
        string text = input?.Trim() ?? string.Empty;
        static bool ReadCode(ref string value, out int code)
        {
            int separator = value.IndexOf('.');
            code = 0;
            if (separator < 0 || !int.TryParse(value.AsSpan(0, separator), out code)) return false;
            value = value[(separator + 1)..];
            return true;
        }

        if (!ReadCode(ref text, out int size) || size is < 1 or > 3 ||
            !ReadCode(ref text, out int difficulty) || difficulty is < 1 or > 4 ||
            !ReadCode(ref text, out int evil) || evil is < 1 or > 2) return false;
        // The fourth code is optional. Preserve the entire secret-seed prefix and text suffix.
        ReadCode(ref text, out int mask);
        if (text.Length - text.LastIndexOf('|') - 1 > 40) return false;
        metadata = new(text, size, difficulty, evil == TerrariaWorldSeedOptions.CrimsonEvilCode,
            TerrariaWorldSeedOptions.NormalizeCopiedMask(mask));
        return true;
    }

    public string ToCopiedText() => FormattableString.Invariant(
        $"{SizeCode}.{DifficultyCode}.{(HasCrimson ? 2 : 1)}.{SpecialSeedMask}.{SeedText}");

    public bool MatchesWorldOptions(AutoCreateWorldSettings settings, bool legacy = false)
    {
        if (!legacy && TryParseCopied(settings.FixedSeed, out var copied)) return this == copied;
        if (SizeCode != TerrariaWorldSeedOptions.SizeCode(settings.WorldSize) ||
            DifficultyCode != TerrariaWorldSeedOptions.CopiedDifficultyCode(settings.WorldDifficulty) ||
            SpecialSeedMask != TerrariaWorldSeedOptions.SpecialSeedMask(settings.SpecialSeeds))
        {
            return false;
        }

        return TerrariaWorldSeedOptions.EvilMatches(settings.WorldEvil, HasCrimson);
    }

    public bool MatchesPoolRequest(AutoCreateWorldSettings settings, string? version)
    {
        bool legacy = TerrariaSplit.Compatibility.TerrariaFeatureCatalog.Resolve(
            TerrariaSplit.Compatibility.TerrariaFeature.BackgroundWorldCreation, version).Implementation ==
            TerrariaSplit.Compatibility.TerrariaImplementation.LegacyServer;
        if (!MatchesWorldOptions(settings, legacy)) return false;
        if (legacy || string.IsNullOrWhiteSpace(settings.FixedSeed) || TryParseCopied(settings.FixedSeed, out _))
            return true;
        return SeedText == string.Join("|", AutoCreateSeedList.Parse(settings.SecretSeeds).Append(settings.FixedSeed.Trim()));
    }

    public string FormatWorldOptions()
    {
        return $"size={SizeCode}, difficulty={DifficultyCode}, evil={(HasCrimson ? 2 : 1)}, special={SpecialSeedMask}";
    }

    public static string FormatExpectedWorldOptions(AutoCreateWorldSettings settings)
    {
        return $"size={TerrariaWorldSeedOptions.SizeCode(settings.WorldSize)}, " +
            $"difficulty={TerrariaWorldSeedOptions.CopiedDifficultyCode(settings.WorldDifficulty)}, " +
            $"evil={TerrariaWorldSeedOptions.FormatExpectedEvil(settings.WorldEvil)}, " +
            $"special={TerrariaWorldSeedOptions.SpecialSeedMask(settings.SpecialSeeds)}";
    }
}
