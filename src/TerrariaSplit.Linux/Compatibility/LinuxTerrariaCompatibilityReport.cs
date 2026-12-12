using System.Collections.Immutable;

namespace TerrariaSplit.Linux.Compatibility;

public sealed record LinuxTerrariaCompatibilityReport(
    string AssemblyName,
    string Version,
    Guid ModuleVersionId,
    string Sha256,
    string PeMachine,
    string CorFlags,
    bool Requires32Bit,
    ImmutableArray<string> AssemblyReferences,
    LinuxRaceCompatibilityReport Race);

public sealed record LinuxRaceCompatibilityReport(
    bool VersionFamilyMatches,
    int RequiredHookCount,
    int MatchedHookCount,
    ImmutableArray<string> MissingOrInvalidHooks,
    ImmutableArray<string> MissingSupplementalMembers,
    ImmutableArray<string> LuckCallSites,
    bool LuckCallSitesMatch,
    int NaturalRainCalls,
    int NaturalSlimeRainCalls,
    int NaturalBossSpawnCalls,
    int ShimmerIngredientStores,
    int ShimmerAlchemyRolls)
{
    // Covers the shared Hook Contract plus the existing native compatibility journey's
    // supplemental member and critical IL checks, not every Payload reflection lookup.
    public bool StaticContractSatisfied => VersionFamilyMatches && MissingOrInvalidHooks.IsEmpty &&
        MissingSupplementalMembers.IsEmpty && LuckCallSitesMatch && NaturalRainCalls == 3 &&
        NaturalSlimeRainCalls == 1 && NaturalBossSpawnCalls == 7 &&
        ShimmerIngredientStores > 0 && ShimmerAlchemyRolls == 1;
}
