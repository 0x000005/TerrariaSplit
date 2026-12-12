using System.Reflection.Metadata;
using TerrariaSplit.Domain;
using TerrariaSplit.Models;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Linux.Observation;

internal sealed class MonoGameFactReader
{
    private static readonly Dictionary<string, string> BossFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["boss:king-slime:defeated"] = "downedSlimeKing",
        ["boss:eye-of-cthulhu:defeated"] = "downedBoss1",
        ["boss:eater-of-worlds:defeated"] = "downedBoss2",
        ["boss:brain-of-cthulhu:defeated"] = "downedBoss2",
        ["boss:queen-bee:defeated"] = "downedQueenBee",
        ["boss:skeletron:defeated"] = "downedBoss3",
        ["boss:deerclops:defeated"] = "downedDeerclops",
        ["boss:queen-slime:defeated"] = "downedQueenSlime",
        ["boss:destroyer:defeated"] = "downedMechBoss1",
        ["boss:twins:defeated"] = "downedMechBoss2",
        ["boss:skeletron-prime:defeated"] = "downedMechBoss3",
        ["boss:plantera:defeated"] = "downedPlantBoss",
        ["boss:golem:defeated"] = "downedGolemBoss",
        ["boss:duke-fishron:defeated"] = "downedFishron",
        ["boss:empress-of-light:defeated"] = "downedEmpressOfLight",
        ["boss:lunatic-cultist:defeated"] = "downedAncientCultist",
        ["boss:moon-lord:defeated"] = "downedMoonlord"
    };

    private ItemFactStabilizer itemFacts = new();
    private readonly NpcFactMatcher npcFacts = new();
    private readonly BiomeFactMatcher biomeFacts = new();
    private readonly TerrariaFactMerger merger = new();
    private TerrariaGameFacts lastBossFacts = TerrariaGameFacts.Unknown;

    public TerrariaGameFacts Read(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, string[]? observedKeys)
    {
        using IDisposable readBatch = memory.BeginReadBatch();
        if (layout.Latest(memory) is not { } current) return TerrariaGameFacts.Unknown;
        return ReadPlan(memory, current, TerrariaFactReadPlan.FromObservedFactKeys(observedKeys));
    }

    // The watcher already validated the layout and opened a read batch for this frame.
    public TerrariaGameFacts ReadPlan(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, TerrariaFactReadPlan plan)
    {
        ulong player = plan.ReadsItemFacts || plan.ReadsBiomeFacts ? ResolveLocalPlayer(memory, layout) : 0;
        TerrariaGameFacts items = TerrariaGameFacts.Unknown;
        if (plan.ReadsItemFacts)
        {
            if (ReadItems(memory, layout, player, plan) is { } counts)
                items = itemFacts.Publish(counts, plan);
            else
                itemFacts = new ItemFactStabilizer();
        }

        TerrariaGameFacts npcs = plan.ReadsNpcFacts && ReadNpcs(memory, layout, plan) is { } present
            ? npcFacts.Match(present, plan) : TerrariaGameFacts.Unknown;
        TerrariaGameFacts biomes = plan.ReadsBiomeFacts && player != 0
            ? biomeFacts.Match(ReadZoneValues(memory, layout, player, plan), plan) : TerrariaGameFacts.Unknown;
        return merger.Merge(ReadBosses(memory, layout, plan), items, npcs, biomes);
    }

    private TerrariaGameFacts ReadBosses(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, TerrariaFactReadPlan plan)
    {
        if (!plan.ReadsBossFacts) return TerrariaGameFacts.Unknown;
        var builder = TerrariaGameFacts.CreateBuilder();
        foreach (BossFactDescriptor boss in plan.Bosses)
        {
            bool? value = boss.AddressKind == BossFactAddressKind.Hardmode
                ? ReadStaticBoolean(memory, layout, "Main", "hardMode")
                : BossFields.TryGetValue(boss.FactKey, out string? field)
                    ? ReadStaticBoolean(memory, layout, "NPC", field) : null;
            builder.SetBoolean(boss.FactKey, value);
        }
        TerrariaGameFacts facts = builder.Build();
        if (!lastBossFacts.Equals(facts)) lastBossFacts = facts;
        return lastBossFacts;
    }

    private static Dictionary<int, int>? ReadItems(
        LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, ulong player, TerrariaFactReadPlan plan)
    {
        if (player == 0) return null;
        var counts = new Dictionary<int, int>();
        var seen = new HashSet<ulong>();
        foreach (string name in new[] { "armor", "dye", "miscEquips", "miscDyes", "inventory" })
        {
            if (!ReadObjectField(memory, layout, player, "Player", name, out ulong array) ||
                !ReadItemArray(memory, layout, array, counts, seen, plan, name == "inventory" ? 58 : -1))
                return null;
        }
        foreach (string name in new[] { "bank", "bank2", "bank3", "bank4" })
        {
            if (!ReadObjectField(memory, layout, player, "Player", name, out ulong chest)) return null;
            if (chest != 0 && (!layout.IsObject(memory, chest, "Chest") ||
                !ReadObjectField(memory, layout, chest, "Chest", "item", out ulong array) ||
                !ReadItemArray(memory, layout, array, counts, seen, plan))) return null;
        }
        if (!ReadObjectField(memory, layout, player, "Player", "trashItem", out ulong trash) ||
            (trash != 0 && !ReadItem(memory, layout, trash, counts, seen, plan))) return null;
        MonoRuntimeField? mouseField = layout.Field("Main", "mouseItem");
        if (mouseField is not { StaticAddress: > 0 } ||
            !memory.TryReadPointer(mouseField.StaticAddress, out ulong mouse) ||
            (mouse != 0 && !ReadItem(memory, layout, mouse, counts, seen, plan))) return null;
        return counts;
    }

    private static bool ReadItemArray(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, ulong array,
        Dictionary<int, int> counts, HashSet<ulong> seen, TerrariaFactReadPlan plan, int excludedIndex = -1)
    {
        if (!ReadReferenceArray(memory, array, 512, out ulong[] elements)) return false;
        for (int index = 0; index < elements.Length; index++)
            if (index != excludedIndex && elements[index] != 0 && !ReadItem(memory, layout, elements[index], counts, seen, plan))
                return false;
        return true;
    }

    private static bool ReadItem(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, ulong item,
        Dictionary<int, int> counts, HashSet<ulong> seen, TerrariaFactReadPlan plan)
    {
        if (!seen.Add(item)) return true;
        if (!layout.IsObject(memory, item, "Item") ||
            !ReadIntegerField(memory, layout, item, "Item", "type", out int type) ||
            type is < 0 or > SplitCatalog.MaxItemId) return false;
        if (!SplitFactKeys.IsSupportedItemId(type) || !plan.IncludesItemId(type)) return true;
        if (!ReadIntegerField(memory, layout, item, "Item", "stack", out int stack) ||
            stack is < 0 or > 1000000) return false;
        if (stack > 0)
        {
            long sum = (long)counts.GetValueOrDefault(type) + stack;
            if (sum > int.MaxValue) return false;
            counts[type] = (int)sum;
        }
        return true;
    }

    private static HashSet<int>? ReadNpcs(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, TerrariaFactReadPlan plan)
    {
        MonoRuntimeField? field = layout.Field("Main", "npc");
        if (field is not { StaticAddress: > 0 } || !memory.TryReadPointer(field.StaticAddress, out ulong array) ||
            !ReadReferenceArray(memory, array, 1024, out ulong[] elements)) return null;
        var present = new HashSet<int>();
        foreach (ulong npc in elements)
        {
            if (npc == 0) continue;
            if (!layout.IsObject(memory, npc, "NPC")) return null;
            bool? active = ReadBooleanField(memory, layout, npc, "NPC", "active");
            if (active is null) return null;
            if (!active.Value) continue;
            bool? townNpc = ReadBooleanField(memory, layout, npc, "NPC", "townNPC");
            if (townNpc is null) return null;
            if (townNpc.Value)
            {
                if (!ReadIntegerField(memory, layout, npc, "NPC", "type", out int type)) return null;
                if (plan.ReadsAll ? TerrariaNpcCatalog.ById.ContainsKey(type) : plan.IncludesNpcId(type))
                    present.Add(type);
                if (!plan.ReadsAll && present.Count == plan.NpcIds.Count) break;
            }
        }
        return present;
    }

    private static Dictionary<string, byte?> ReadZoneValues(
        LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, ulong player, TerrariaFactReadPlan plan)
    {
        var values = new Dictionary<string, byte?>(StringComparer.OrdinalIgnoreCase);
        foreach (string zone in plan.ZoneFieldNames)
        {
            MonoRuntimeField? field = layout.Field("Player", zone);
            values[zone] = field is { IsStatic: false, Offset: >= 16, TypeName: "Terraria.BitsByte" } &&
                memory.TryReadByte(player + (ulong)field.Offset, out byte value) ? value : null;
        }
        return values;
    }

    private static ulong ResolveLocalPlayer(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout)
    {
        MonoRuntimeField? playerField = layout.Field("Main", "player");
        MonoRuntimeField? indexField = layout.Field("Main", "myPlayer");
        if (playerField is not { StaticAddress: > 0 } || indexField is not { StaticAddress: > 0 } ||
            !memory.TryReadInt32(indexField.StaticAddress, out int index) || index is < 0 or >= 255 ||
            !memory.TryReadPointer(playerField.StaticAddress, out ulong array) ||
            !ReadReferenceArray(memory, array, 256, out ulong[] elements) || index >= elements.Length ||
            !layout.IsObject(memory, elements[index], "Player")) return 0;
        return elements[index];
    }

    private static bool ReadReferenceArray(LinuxProcessMemoryReader memory, ulong address, int maxCount, out ulong[] elements)
    {
        elements = [];
        // MonoArray: two-pointer object header, bounds pointer, native-sized max_length, vector.
        if (address == 0 || !memory.TryReadPointer(address + 16, out ulong bounds) || bounds != 0 ||
            !memory.TryReadPointer(address + 24, out ulong count) || count > (ulong)maxCount) return false;
        if (count == 0) return true;
        byte[] data = new byte[(int)count * 8];
        if (!memory.TryRead(address + 32, data)) return false;
        elements = new ulong[(int)count];
        for (int index = 0; index < elements.Length; index++)
            elements[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(index * 8, 8));
        return true;
    }

    private static MonoRuntimeField? InstanceField(MonoRuntimeLayout layout, string type, string name)
    {
        MonoRuntimeField? field = layout.Field(type, name) ?? layout.Field("Entity", name);
        return field is { IsStatic: false, Offset: >= 16 } ? field : null;
    }

    private static bool ReadObjectField(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout,
        ulong instance, string type, string name, out ulong value)
    {
        value = 0;
        MonoRuntimeField? field = InstanceField(layout, type, name);
        return field is not null && field.Type is SignatureTypeCode.TypeHandle or SignatureTypeCode.SZArray &&
            memory.TryReadPointer(instance + (ulong)field.Offset, out value);
    }

    private static bool ReadIntegerField(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout,
        ulong instance, string type, string name, out int value)
    {
        value = 0;
        MonoRuntimeField? field = InstanceField(layout, type, name);
        return field?.Type == SignatureTypeCode.Int32 && memory.TryReadInt32(instance + (ulong)field.Offset, out value);
    }

    private static bool? ReadBooleanField(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout,
        ulong instance, string type, string name)
    {
        MonoRuntimeField? field = InstanceField(layout, type, name);
        return field?.Type == SignatureTypeCode.Boolean ? memory.ReadBoolean(instance + (ulong)field.Offset) : null;
    }

    private static bool? ReadStaticBoolean(LinuxProcessMemoryReader memory, MonoRuntimeLayout layout, string type, string name)
    {
        MonoRuntimeField? field = layout.Field(type, name);
        return field is { IsStatic: true, Type: SignatureTypeCode.Boolean, StaticAddress: > 0 }
            ? memory.ReadBoolean(field.StaticAddress) : null;
    }
}
