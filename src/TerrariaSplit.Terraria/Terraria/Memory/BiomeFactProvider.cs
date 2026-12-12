namespace TerrariaSplit.Terraria.Memory;

internal sealed class BiomeFactProvider
{
    private readonly BiomeFactMatcher matcher = new();

    public TerrariaGameFacts Read(IProcessMemoryReader memory, TerrariaMemoryContext context)
    {
        return Read(memory, context, TerrariaFactReadPlan.ReadAll);
    }

    public TerrariaGameFacts Read(
        IProcessMemoryReader memory,
        TerrariaMemoryContext context,
        TerrariaFactReadPlan readPlan)
    {
        if (context.Is64Bit ||
            !readPlan.ReadsBiomeFacts ||
            context.BiomeLayout is null ||
            !TryResolveLocalPlayer(memory, context, out IntPtr localPlayerAddress))
        {
            return TerrariaGameFacts.Unknown;
        }

        Dictionary<string, byte?> zoneValues = ReadZoneValues(memory, context.BiomeLayout, localPlayerAddress, readPlan);
        return matcher.Match(zoneValues, readPlan);
    }

    private static bool TryResolveLocalPlayer(
        IProcessMemoryReader memory,
        TerrariaMemoryContext context,
        out IntPtr localPlayerAddress)
    {
        localPlayerAddress = context.LocalPlayerAddress;
        return localPlayerAddress != IntPtr.Zero ||
            (context.BiomeLayout is not null &&
                TerrariaLocalPlayerResolver.TryResolve(memory, context.BiomeLayout, out localPlayerAddress));
    }

    private static Dictionary<string, byte?> ReadZoneValues(
        IProcessMemoryReader memory,
        TerrariaBiomeMemoryLayout layout,
        IntPtr localPlayerAddress,
        TerrariaFactReadPlan readPlan)
    {
        Dictionary<string, byte?> values = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> zoneFieldNames = readPlan.ZoneFieldNames;
        var resolvedOffsets = new List<(string FieldName, int Offset)>(zoneFieldNames.Count);
        foreach (string zoneFieldName in zoneFieldNames)
        {
            if (!layout.ZoneBitsByteFieldOffsets.TryGetValue(zoneFieldName, out int offset))
            {
                values[zoneFieldName] = null;
                continue;
            }

            resolvedOffsets.Add((zoneFieldName, offset));
        }

        if (resolvedOffsets.Count == 0)
        {
            return values;
        }

        int firstOffset = resolvedOffsets.Min(field => field.Offset);
        int lastOffset = resolvedOffsets.Max(field => field.Offset);
        long byteCountValue = (long)lastOffset - firstOffset + 1;
        if (byteCountValue is <= 0 or > 256)
        {
            foreach ((string fieldName, _) in resolvedOffsets)
            {
                values[fieldName] = null;
            }

            return values;
        }

        int byteCount = (int)byteCountValue;
        if (!memory.TryReadBytes(IntPtr.Add(localPlayerAddress, firstOffset), byteCount, out byte[]? bytes) ||
            bytes.Length < byteCount)
        {
            foreach ((string fieldName, _) in resolvedOffsets)
            {
                values[fieldName] = null;
            }

            return values;
        }

        foreach ((string fieldName, int offset) in resolvedOffsets)
        {
            values[fieldName] = bytes[offset - firstOffset];
        }

        return values;
    }
}
