namespace TerrariaSplit.Terraria.Automation;

// Captures the options acknowledged by the game, including overrides parsed from a copied seed.
internal sealed record WorldCreationExpectation(string Seed, bool UsesRandomSeed, int Width, int Mode, int Evil,
    bool[] SpecialSeeds, string[] SecretSeeds)
{
    public static WorldCreationExpectation Capture(ICreationSnapshot menu, (bool[] Options, string[] Secrets) seeds)
    {
        if (menu.Page != TerrariaMenuPage.World || !menu.Ready || menu.Seed is null || menu.Width is not (4200 or 6400 or 8400) ||
            menu.Mode is < 0 or > 3 || menu.Evil is < -1 or > 1 || seeds.Options.Length != 10)
            throw new InvalidDataException("The acknowledged world creation options are unavailable or invalid.");
        return new(menu.Seed, menu.Seed.Length == 0 || menu.SeedTextIsSpecial, menu.Width, menu.Mode, menu.Evil,
            (bool[])seeds.Options.Clone(), (string[])seeds.Secrets.Clone());
    }

    public bool MatchesMenu(ICreationSnapshot menu, (bool[] Options, string[] Secrets) seeds) =>
        menu.Page == TerrariaMenuPage.World && menu.Ready && menu.Seed == Seed &&
        menu.Width == Width && menu.Mode == Mode && menu.Evil == Evil &&
        (string.IsNullOrEmpty(menu.Seed) || menu.SeedTextIsSpecial) == UsesRandomSeed &&
        seeds.Options.SequenceEqual(SpecialSeeds) && seeds.Secrets.SequenceEqual(SecretSeeds, StringComparer.Ordinal);

    public bool MatchesSaved(TerrariaWorldSeedMetadata metadata)
    {
        int size = Width == 4200 ? 1 : Width == 6400 ? 2 : 3;
        string special = string.Join(",", AutoCreateSpecialWorldSeed.All.Where(seed => SpecialSeeds[AutoCreateSpecialWorldSeed.MenuIndex(seed)]));
        if (metadata.SizeCode != size || metadata.DifficultyCode != Mode + 1 ||
            Evil >= 0 && metadata.HasCrimson != (Evil == 1) || metadata.SpecialSeedMask != TerrariaWorldSeedOptions.SpecialSeedMask(special)) return false;
        string prefix = SecretSeeds.Length == 0 ? "" : string.Join("|", SecretSeeds) + "|";
        return UsesRandomSeed ? metadata.SeedText.StartsWith(prefix, StringComparison.Ordinal) && metadata.SeedText.Length > prefix.Length :
            metadata.SeedText == prefix + Seed;
    }
}
