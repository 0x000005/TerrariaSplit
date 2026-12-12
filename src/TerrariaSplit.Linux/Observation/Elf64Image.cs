using System.Buffers.Binary;
using System.Text;

namespace TerrariaSplit.Linux.Observation;

/// <summary>Bounded ELF metadata reader. It never loads or executes target code.</summary>
internal sealed class Elf64Image
{
    private readonly byte[] data;
    private readonly Dictionary<string, (ulong Address, ulong Size)> symbols = new(StringComparer.Ordinal);
    private readonly List<(ulong Offset, ulong Address, ulong Size)> segments = [];

    public Elf64Image(string path)
    {
        long length = new FileInfo(path).Length;
        if (length is < 64 or > 64 * 1024 * 1024)
            throw new InvalidDataException("Native runtime ELF size is unsupported.");
        data = File.ReadAllBytes(path);
        if (!data.AsSpan(0, 6).SequenceEqual(new byte[] { 0x7F, 69, 76, 70, 2, 1 }) || U16(18) != 62)
            throw new InvalidDataException("Only little-endian x64 ELF runtime layouts are supported.");
        IsPositionIndependent = U16(16) == 3;
        ulong programOffset = U64(32);
        int programSize = U16(54);
        for (int index = 0; index < U16(56); index++)
        {
            ulong entry = programOffset + (ulong)(index * programSize);
            if (U32(entry) == 1)
                segments.Add((U64(entry + 8), U64(entry + 16), U64(entry + 32)));
        }

        ulong sectionOffset = U64(40);
        int sectionSize = U16(58);
        int sectionCount = U16(60);
        if (sectionSize < 64 || sectionCount > 8192)
            throw new InvalidDataException("Invalid ELF section table.");
        for (int index = 0; index < sectionCount; index++)
        {
            ulong entry = sectionOffset + (ulong)(index * sectionSize);
            if (U32(entry + 4) is not (2 or 11)) continue;
            ulong entriesOffset = U64(entry + 24);
            ulong entriesSize = U64(entry + 32);
            uint stringsIndex = U32(entry + 40);
            ulong symbolSize = U64(entry + 56);
            if (symbolSize < 24 || entriesSize / symbolSize > 1000000 || stringsIndex >= sectionCount)
                throw new InvalidDataException("Invalid ELF symbol table.");
            ulong stringsEntry = sectionOffset + stringsIndex * (ulong)sectionSize;
            ulong stringsOffset = U64(stringsEntry + 24);
            ulong stringsSize = U64(stringsEntry + 32);
            for (ulong symbolOffset = 0; symbolOffset + symbolSize <= entriesSize; symbolOffset += symbolSize)
            {
                ulong symbol = entriesOffset + symbolOffset;
                uint nameOffset = U32(symbol);
                ulong address = U64(symbol + 8);
                if (address == 0 || nameOffset >= stringsSize) continue;
                string name = ReadString(stringsOffset + nameOffset, stringsSize - nameOffset);
                if (name.Length > 0) symbols[name] = (address, U64(symbol + 16));
            }
        }
    }

    public bool IsPositionIndependent { get; }
    public ulong FirstLoadAddress => segments.Min(segment => segment.Address & ~4095UL);
    public ulong Symbol(string name) => symbols.TryGetValue(name, out var symbol) ? symbol.Address : 0;

    public bool Matches(string name, int offset, ReadOnlySpan<byte> expected)
    {
        ulong address = Symbol(name);
        if (address == 0) return false;
        address += (ulong)offset;
        foreach (var segment in segments)
        {
            if (address >= segment.Address && address - segment.Address + (ulong)expected.Length <= segment.Size)
                return Slice(segment.Offset + address - segment.Address, expected.Length).SequenceEqual(expected);
        }
        return false;
    }

    private string ReadString(ulong offset, ulong maximum)
    {
        ReadOnlySpan<byte> bytes = Slice(offset, (int)Math.Min(maximum, 4096));
        int end = bytes.IndexOf((byte)0);
        return end >= 0 ? Encoding.UTF8.GetString(bytes[..end]) : string.Empty;
    }

    private ushort U16(ulong offset) => BinaryPrimitives.ReadUInt16LittleEndian(Slice(offset, 2));
    private uint U32(ulong offset) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(offset, 4));
    private ulong U64(ulong offset) => BinaryPrimitives.ReadUInt64LittleEndian(Slice(offset, 8));
    private ReadOnlySpan<byte> Slice(ulong offset, int count)
    {
        if (offset > (ulong)data.Length || (ulong)count > (ulong)data.Length - offset)
            throw new InvalidDataException("ELF data is out of bounds.");
        return data.AsSpan((int)offset, count);
    }
}
