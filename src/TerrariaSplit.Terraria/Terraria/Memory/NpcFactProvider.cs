namespace TerrariaSplit.Terraria.Memory;

internal sealed class NpcFactProvider
{
    private readonly NpcFactMatcher matcher = new();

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
            !readPlan.ReadsNpcFacts ||
            context.NpcLayout is null ||
            !TryReadPresentNpcIds(memory, context.NpcLayout, readPlan, out HashSet<int> presentNpcIds, out bool complete))
        {
            return TerrariaGameFacts.Unknown;
        }

        return matcher.Match(presentNpcIds, readPlan, complete);
    }

    private static bool TryReadPresentNpcIds(
        IProcessMemoryReader memory,
        TerrariaNpcMemoryLayout layout,
        TerrariaFactReadPlan readPlan,
        out HashSet<int> presentNpcIds, out bool complete)
    {
        complete = true;
        presentNpcIds = new HashSet<int>();
        if (!memory.TryReadPointerValue(layout.NpcArrayStaticFieldAddress, out IntPtr npcArrayAddress) ||
            npcArrayAddress == IntPtr.Zero ||
            !memory.TryReadInt32(IntPtr.Add(npcArrayAddress, layout.ManagedArrayLengthOffset), out int length) ||
            length <= 0 ||
            length > 1024)
        {
            return false;
        }

        for (int i = 0; i < length; i++)
        {
            IntPtr elementAddress = IntPtr.Add(
                npcArrayAddress,
                layout.ManagedArrayFirstElementOffset + i * layout.ObjectReferenceSize);
            if (!memory.TryReadPointerValue(elementAddress, out IntPtr npcAddress))
            {
                complete = false;
                continue;
            }

            if (npcAddress == IntPtr.Zero)
            {
                continue;
            }

            if (!memory.TryReadBool(IntPtr.Add(npcAddress, layout.NpcActiveFieldOffset), out bool active))
            {
                complete = false;
                continue;
            }

            if (!active)
            {
                continue;
            }

            if (!memory.TryReadBool(IntPtr.Add(npcAddress, layout.NpcTownNpcFieldOffset), out bool townNpc))
            {
                complete = false;
                continue;
            }

            if (!townNpc)
            {
                continue;
            }

            if (!memory.TryReadInt32(IntPtr.Add(npcAddress, layout.NpcTypeFieldOffset), out int type))
            {
                complete = false;
                continue;
            }

            if ((readPlan.ReadsAll
                    ? TerrariaNpcCatalog.ById.ContainsKey(type)
                    : readPlan.IncludesNpcId(type)))
            {
                presentNpcIds.Add(type);
                if (!readPlan.ReadsAll && presentNpcIds.Count == readPlan.NpcIds.Count)
                {
                    break;
                }
            }
        }

        return complete || presentNpcIds.Count != 0;
    }

}
