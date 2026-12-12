namespace TerrariaSplit.Terraria.Automation;

internal sealed class WorldSeedFilterEvaluator(
    ResourceJudgeNativeClient? nativeClient = null,
    bool parallelCandidates = false)
    : WorldSeedFilterEngine(
        () => nativeClient ?? new ResourceJudgeNativeClient(ResourceJudgeNativeLibraryLocator.ResolvePath()),
        parallelCandidates);
