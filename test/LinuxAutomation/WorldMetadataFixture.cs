using TerrariaSplit.Configuration;

internal static class WorldMetadataFixture
{
    // A compact world-header/footer fixture for the metadata-reader contract, not a
    // playable world. Native tests above still use files produced by the official server.
    internal static void Write(string path, TerrariaWorldSeedMetadata metadata)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var writer = new BinaryWriter(stream);
        writer.Write(329);
        writer.Write(27981915666277746UL | (2UL << 56));
        writer.Write(0U);
        writer.Write(0UL);
        writer.Write((short)2);
        long sectionPointers = stream.Position;
        writer.Write(0);
        writer.Write(0);
        writer.Write((short)0);
        int header = checked((int)stream.Position);
        writer.Write("Metadata fixture");
        writer.Write(metadata.SeedText);
        writer.Write(0UL);
        writer.Write(new byte[16]);
        writer.Write(12345);
        for (int index = 0; index < 4; index++) writer.Write(0);
        writer.Write(metadata.SizeCode switch { 2 => 1800, 3 => 2400, _ => 1200 });
        writer.Write(metadata.SizeCode switch { 2 => 6400, 3 => 8400, _ => 4200 });
        writer.Write(metadata.DifficultyCode - 1);
        foreach (int bit in new[] { 1, 4, 8, 16, 2, 32, 64, 128, 256 }) writer.Write((metadata.SpecialSeedMask & bit) != 0);
        writer.Write(0L);
        writer.Write(0L);
        writer.Write((byte)0);
        for (int index = 0; index < 19; index++) writer.Write(0);
        for (int index = 0; index < 3; index++) writer.Write(0d);
        writer.Write(false);
        writer.Write(0);
        writer.Write(false);
        writer.Write(false);
        writer.Write(0);
        writer.Write(0);
        writer.Write(metadata.HasCrimson);
        int footer = checked((int)stream.Position);
        writer.Write(true);
        writer.Write("Metadata fixture");
        writer.Write(12345);
        stream.Position = sectionPointers;
        writer.Write(header);
        writer.Write(footer);
    }
}
