namespace TerrariaSplit.Application;

public readonly record struct TerrariaWatchSnapshot(
    bool IsAttached,
    int? ProcessId,
    bool IsReady,
    bool? IsGameMenu,
    TerrariaGameFacts Facts,
    TerrariaWorldGenerationState WorldGeneration,
    bool EnteredWorld,
    string Status,
    long? ProcessStartTimeUtcTicks = null);
