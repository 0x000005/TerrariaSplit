namespace TerrariaSplit.Terraria.Automation;

internal static class TerrariaWorldFileMetadataReader
{
    private const ulong ReLogicMagic = 27981915666277746UL;
    private const byte WorldFileType = 2;

    // Diagnostics may inspect old or partial worlds. Generated and pooled files must also
    // have a complete section table and a footer matching the header's name and world ID.
    public static bool TryRead(string path, out TerrariaWorldSeedMetadata metadata, out string diagnostic,
        bool requireComplete = true)
    {
        metadata = default;
        diagnostic = string.Empty;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);
            if (!TryReadSectionPointers(reader, out int version, out int[] sections, out diagnostic))
                return false;
            if (sections[0] <= 0 || sections[0] >= stream.Length)
                throw new InvalidDataException("Invalid world header section offset.");
            if (requireComplete)
            {
                if (version < 267) throw new InvalidDataException($"Unsupported Terraria world format: {version}.");
                if (sections.Length < 2) throw new InvalidDataException("Invalid world section count.");
                for (int index = 1; index < sections.Length; index++)
                {
                    if (sections[index] < sections[index - 1] || sections[index] >= stream.Length)
                        throw new InvalidDataException("Incomplete world section table.");
                }
                int frameCount = reader.ReadInt16();
                if (frameCount < 0 || sections[0] < stream.Position + (frameCount + 7) / 8)
                    throw new InvalidDataException("Invalid world frame table.");
            }

            stream.Position = sections[0];
            WorldHeaderData header = ReadWorldHeaderData(reader, version);
            if (requireComplete)
            {
                if (stream.Position > sections[1]) throw new InvalidDataException("The world header exceeds its section.");
                if (header.SeedMetadata.SizeCode == 0)
                    throw new InvalidDataException($"Unexpected generated world dimensions: {header.Width}x{header.Height}.");
                if (header.SeedMetadata.DifficultyCode is < 1 or > 4)
                    throw new InvalidDataException("Invalid world difficulty.");
                stream.Position = sections[^1];
                if (!reader.ReadBoolean() || ReadBoundedString(reader) != header.Name ||
                    reader.ReadInt32() != header.WorldId || stream.Position != stream.Length)
                    throw new InvalidDataException("The generated world has no complete matching footer.");
            }

            metadata = header.SeedMetadata;
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            diagnostic = exception.Message;
            return false;
        }
    }

    private static string ReadBoundedString(BinaryReader reader)
    {
        int length;
        try { length = reader.Read7BitEncodedInt(); }
        catch (FormatException exception) { throw new InvalidDataException("Invalid world string length.", exception); }
        if (length < 0 || length > 4096) throw new InvalidDataException("Invalid world string length.");
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    internal static bool TryReadSectionPointers(BinaryReader reader, out int version, out int[] sectionPointers, out string detail)
    {
        sectionPointers = Array.Empty<int>();
        detail = string.Empty;
        version = reader.ReadInt32();
        if (version >= 135)
        {
            ulong metadata = reader.ReadUInt64();
            if ((metadata & 0x00FFFFFFFFFFFFFFUL) != ReLogicMagic)
            {
                detail = $"unexpected Terraria world metadata magic 0x{metadata:X16}";
                return false;
            }

            byte fileType = (byte)(metadata >> 56);
            if (fileType != WorldFileType)
            {
                detail = $"unexpected Terraria world file type {fileType}";
                return false;
            }

            _ = reader.ReadUInt32();
            _ = reader.ReadUInt64();
        }

        short sectionCount = reader.ReadInt16();
        if (sectionCount is < 1 or > 1024)
        {
            detail = $"unexpected world section count {sectionCount}";
            return false;
        }

        sectionPointers = new int[sectionCount];
        for (int i = 0; i < sectionPointers.Length; i++)
        {
            sectionPointers[i] = reader.ReadInt32();
        }

        return true;
    }

    // Mirrors WorldFile.LoadHeader field order up to WorldGen.crimson, gated by the file
    // version so it self-adapts to whichever world version the file was written with.
    internal static WorldHeaderData ReadWorldHeaderData(BinaryReader reader, int version)
    {
        string name = ReadBoundedString(reader);
        string seedText = string.Empty;
        if (version >= 179)
        {
            seedText = version == 179
                ? reader.ReadInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)
                : ReadBoundedString(reader);

            _ = reader.ReadUInt64(); // world generator version
        }

        if (version >= 181)
        {
            _ = reader.ReadBytes(16); // unique id
        }

        int worldId = reader.ReadInt32();
        _ = reader.ReadInt32(); // left world
        _ = reader.ReadInt32(); // right world
        _ = reader.ReadInt32(); // top world
        _ = reader.ReadInt32(); // bottom world
        int maxTilesY = reader.ReadInt32();
        int maxTilesX = reader.ReadInt32();

        int gameMode = 0;
        bool drunkWorld = false;
        bool forTheWorthy = false;
        bool celebration = false;
        bool dontStarve = false;
        bool notTheBees = false;
        bool remix = false;
        bool noTraps = false;
        bool zenith = false;
        bool skyblock = false;
        if (version >= 209)
        {
            gameMode = reader.ReadInt32();
            if (version >= 222) drunkWorld = reader.ReadBoolean();
            if (version >= 227) forTheWorthy = reader.ReadBoolean();
            if (version >= 238) celebration = reader.ReadBoolean();
            if (version >= 239) dontStarve = reader.ReadBoolean();
            if (version >= 241) notTheBees = reader.ReadBoolean();
            if (version >= 249) remix = reader.ReadBoolean();
            if (version >= 266) noTraps = reader.ReadBoolean();
            if (version >= 267) zenith = reader.ReadBoolean();
            if (version >= 302) skyblock = reader.ReadBoolean();
        }
        else
        {
            bool expert = false;
            bool master = false;
            if (version >= 112) expert = reader.ReadBoolean(); // legacy expert flag
            if (version == 208) master = reader.ReadBoolean(); // legacy master flag
            gameMode = master ? 2 : expert ? 1 : 0;
        }

        if (version >= 141) _ = reader.ReadInt64(); // creation time
        if (version >= 284) _ = reader.ReadInt64(); // last played

        _ = reader.ReadByte(); // moon type
        for (int i = 0; i < 17; i++)
        {
            // treeX[3], treeStyle[4], caveBackX[3], caveBackStyle[4], ice/jungle/hell back styles.
            _ = reader.ReadInt32();
        }

        int spawnTileX = reader.ReadInt32();
        int spawnTileY = reader.ReadInt32();

        double worldSurface = reader.ReadDouble();
        _ = reader.ReadDouble(); // rock layer
        _ = reader.ReadDouble(); // temp time
        _ = reader.ReadBoolean(); // temp day time
        _ = reader.ReadInt32(); // temp moon phase
        _ = reader.ReadBoolean(); // temp blood moon
        _ = reader.ReadBoolean(); // temp eclipse
        int dungeonX = reader.ReadInt32();
        int dungeonY = reader.ReadInt32();
        bool hasCrimson = reader.ReadBoolean();

        return new WorldHeaderData(
            new TerrariaWorldSeedMetadata(
                seedText,
                WorldSizeCode(maxTilesX, maxTilesY),
                gameMode + 1,
                hasCrimson,
                SpecialSeedMask(
                    drunkWorld,
                    notTheBees,
                    forTheWorthy,
                    celebration,
                    dontStarve,
                    remix,
                    noTraps,
                    zenith,
                    skyblock)),
            maxTilesX,
            maxTilesY,
            spawnTileX,
            spawnTileY,
            dungeonX,
            dungeonY,
            worldSurface,
            name,
            worldId);
    }

    private static int SpecialSeedMask(
        bool drunkWorld,
        bool notTheBees,
        bool forTheWorthy,
        bool celebration,
        bool dontStarve,
        bool remix,
        bool noTraps,
        bool zenith,
        bool skyblock)
    {
        int mask = 0;
        if (drunkWorld) mask += 1;
        if (notTheBees) mask += 2;
        if (forTheWorthy) mask += 4;
        if (celebration) mask += 8;
        if (dontStarve) mask += 16;
        if (remix) mask += 32;
        if (noTraps) mask += 64;
        if (zenith) mask += 128;
        if (skyblock) mask += 256;
        return mask;
    }

    private static int WorldSizeCode(int maxTilesX, int maxTilesY)
    {
        return (maxTilesX, maxTilesY) switch
        {
            (4200, 1200) => 1,
            (8400, 2400) => 3,
            (6400, 1800) => 2,
            _ => 0
        };
    }

    internal readonly record struct WorldHeaderData(
        TerrariaWorldSeedMetadata SeedMetadata,
        int Width,
        int Height,
        int SpawnTileX,
        int SpawnTileY,
        int DungeonTileX,
        int DungeonTileY,
        double WorldSurface,
        string Name,
        int WorldId);
}
