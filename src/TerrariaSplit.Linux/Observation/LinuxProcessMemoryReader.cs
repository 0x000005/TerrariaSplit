using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

namespace TerrariaSplit.Linux.Observation;

/// <summary>Reads through the kernel permission check; never changes ptrace policy or target memory.</summary>
internal sealed class LinuxProcessMemoryReader(LinuxTerrariaProcessInfo process)
{
    private int readBatchDepth;
    private bool batchIdentityIsCurrent;
    internal LinuxTerrariaProcessInfo Process => process;
    public int LastError { get; private set; }

    // Callers recheck process identity before publishing a completed batch. This avoids
    // reopening procfs identity files for every primitive field in one snapshot.
    public IDisposable BeginReadBatch()
    {
        if (readBatchDepth++ == 0)
            batchIdentityIsCurrent = LinuxTerrariaProcessDiscovery.IsCurrent(process);
        return new ReadBatch(this);
    }

    public bool TryReadPointer(ulong address, out ulong value)
    {
        Span<byte> data = stackalloc byte[8];
        bool read = TryRead(address, data);
        value = read ? BinaryPrimitives.ReadUInt64LittleEndian(data) : 0;
        return read;
    }

    public bool TryReadInt32(ulong address, out int value)
    {
        Span<byte> data = stackalloc byte[4];
        bool read = TryRead(address, data);
        value = read ? BinaryPrimitives.ReadInt32LittleEndian(data) : 0;
        return read;
    }

    public bool TryReadUInt16(ulong address, out ushort value)
    {
        Span<byte> data = stackalloc byte[2];
        bool read = TryRead(address, data);
        value = read ? BinaryPrimitives.ReadUInt16LittleEndian(data) : (ushort)0;
        return read;
    }

    public bool TryReadByte(ulong address, out byte value)
    {
        Span<byte> data = stackalloc byte[1];
        bool read = TryRead(address, data);
        value = read ? data[0] : (byte)0;
        return read;
    }

    public bool? ReadBoolean(ulong address) =>
        address != 0 && TryReadByte(address, out byte value) && value <= 1 ? value == 1 : null;

    public unsafe bool TryRead(ulong address, Span<byte> destination)
    {
        LastError = 0;
        if (!OperatingSystem.IsLinux() || address == 0 || destination.Length == 0 ||
            !(readBatchDepth > 0 ? batchIdentityIsCurrent : LinuxTerrariaProcessDiscovery.IsCurrent(process)) ||
            (!Environment.Is64BitProcess && address > uint.MaxValue))
        {
            destination.Clear();
            return false;
        }

        fixed (byte* buffer = destination)
        {
            var local = new IoVector((nuint)buffer, (nuint)destination.Length);
            var remote = new IoVector((nuint)address, (nuint)destination.Length);
            nint count;
            try
            {
                count = ProcessVmReadv(process.ProcessId, &local, 1, &remote, 1, 0);
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                LastError = 38; // ENOSYS: this runtime does not expose process_vm_readv.
                destination.Clear();
                return false;
            }
            if (count != destination.Length)
            {
                LastError = count < 0 ? Marshal.GetLastPInvokeError() : 0;
                destination.Clear();
                return false;
            }
        }

        if (readBatchDepth == 0 && !LinuxTerrariaProcessDiscovery.IsCurrent(process))
        {
            destination.Clear();
            return false;
        }

        return true;
    }

    public bool ProbeExecutableReadAccess()
    {
        try
        {
            foreach (string line in File.ReadLines($"/proc/{process.ProcessId}/maps"))
            {
                string[] fields = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 6 || !fields[1].StartsWith('r') || fields[2] != "00000000" ||
                    !string.Equals(fields[5], process.ExecutablePath, StringComparison.Ordinal))
                {
                    continue;
                }

                string firstAddress = fields[0].Split('-')[0];
                if (!ulong.TryParse(firstAddress, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong address))
                {
                    continue;
                }

                Span<byte> magic = stackalloc byte[4];
                return TryRead(address, magic) && magic.SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' });
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
            LastError = 13;
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct IoVector(nuint address, nuint length)
    {
        public readonly nuint Address = address;
        public readonly nuint Length = length;
    }

    private sealed class ReadBatch(LinuxProcessMemoryReader reader) : IDisposable
    {
        private bool disposed;
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            reader.readBatchDepth--;
        }
    }

    [DllImport("libc", EntryPoint = "process_vm_readv", SetLastError = true)]
    private static extern unsafe nint ProcessVmReadv(int processId, IoVector* local, nuint localCount,
        IoVector* remote, nuint remoteCount, nuint flags);
}
