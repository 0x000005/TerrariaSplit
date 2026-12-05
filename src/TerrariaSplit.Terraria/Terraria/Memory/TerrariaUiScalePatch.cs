using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using TerrariaSplit.Compatibility;

namespace TerrariaSplit.Terraria.Memory;

internal sealed class TerrariaUiScalePatch
{
    private const int ModuleReadChunkSize = 64 * 1024;

    private static readonly UIntPtr MemoryBasicInformationSize =
        (UIntPtr)Marshal.SizeOf<MemoryBasicInformation>();

    public TerrariaUiScalePatchResult TryApply(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using Process? process = TerrariaProcessFinder.FindCurrent(out TerrariaGameSession? session);
        if (process is null || session is null)
        {
            return TerrariaUiScalePatchResult.NoProcess();
        }

        try
        {
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime);
            cancellationToken = sessionCancellation.Token;
            cancellationToken.ThrowIfCancellationRequested();
            using ProcessPatchHandle handle = ProcessPatchHandle.Open(process.Id);
            if (Is64BitProcess(handle.Value))
            {
                return TerrariaUiScalePatchResult.Unsupported(process.Id, "Terraria UI scale patch currently supports x86 Terraria only.");
            }

            ProcessModule? mainModule = process.MainModule;
            if (mainModule is null)
            {
                return TerrariaUiScalePatchResult.Failed(process.Id, "Terraria main module is unavailable.");
            }

            TerrariaFeatureMatch capability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.UiScale, TerrariaMenuProfile.GetSessionVersion(session));
            if (!capability.CanAttempt)
            {
                return TerrariaUiScalePatchResult.Unsupported(
                    process.Id,
                    "Terraria UI scale patch is unavailable: " + capability.Diagnostic);
            }

            if (!ReadModuleBytes(handle.Value, mainModule, out byte[] moduleBytes, out string failure))
            {
                return TerrariaUiScalePatchResult.Failed(process.Id, failure);
            }

            TerrariaUiScalePatchPlan plan = CreatePlan(moduleBytes, mainModule.BaseAddress, isLoadedImage: true);
            if (!plan.CanApply)
            {
                return TerrariaUiScalePatchResult.Failed(process.Id, plan.Message);
            }

            if (plan.AlreadyApplied)
            {
                return TerrariaUiScalePatchResult.AlreadyApplied(process.Id, plan.Message) with { ProcessStartTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks };
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (TerrariaSessionManager.Shared.GetCurrent()?.Identity != TerrariaProcessIdentity.FromProcess(process))
                return TerrariaUiScalePatchResult.Failed(process.Id, "Terraria session changed before the UI scale patch could be applied.");
            ApplyWrites(handle.Value, plan.Writes);

            return TerrariaUiScalePatchResult.Applied(process.Id, plan.Message) with { ProcessStartTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks };
        }
        catch (Win32Exception ex)
        {
            return TerrariaUiScalePatchResult.Failed(process.Id, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return TerrariaUiScalePatchResult.Failed(process.Id, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return TerrariaUiScalePatchResult.Failed(process.Id, ex.Message);
        }
    }

    internal static TerrariaUiScalePatchPlan CreatePlan(byte[] moduleBytes, IntPtr moduleBaseAddress, bool isLoadedImage = false) =>
        TerrariaUiScaleIlPatchPlanner.CreatePlan(moduleBytes, moduleBaseAddress, isLoadedImage);

    internal static byte[] ApplyToBufferForTest(byte[] moduleBytes, bool isLoadedImage = false)
    {
        byte[] copy = (byte[])moduleBytes.Clone();
        TerrariaUiScalePatchPlan plan = CreatePlan(copy, IntPtr.Zero, isLoadedImage);
        if (!plan.CanApply)
        {
            throw new InvalidOperationException(plan.Message);
        }

        foreach (PatchWrite write in plan.Writes)
        {
            int offset = write.Address.ToInt32();
            Array.Copy(write.Bytes, 0, copy, offset, write.Bytes.Length);
        }

        return copy;
    }

    private static bool ReadModuleBytes(
        IntPtr processHandle,
        ProcessModule module,
        out byte[] bytes,
        out string failure)
    {
        bytes = [];
        failure = string.Empty;

        if (module.ModuleMemorySize <= 0)
        {
            failure = "Terraria main module has an invalid size.";
            return false;
        }

        bytes = new byte[module.ModuleMemorySize];
        int successfulReads = 0;
        int failedReads = 0;
        long moduleStart = module.BaseAddress.ToInt64();
        long moduleEnd = moduleStart + module.ModuleMemorySize;
        long address = moduleStart;

        while (address < moduleEnd)
        {
            if (NativeMethods.VirtualQueryEx(
                    processHandle,
                    new IntPtr(address),
                    out MemoryBasicInformation info,
                    MemoryBasicInformationSize) == UIntPtr.Zero)
            {
                failedReads++;
                address += Environment.SystemPageSize;
                continue;
            }

            long regionStart = info.BaseAddress.ToInt64();
            long regionSize = unchecked((long)info.RegionSize.ToUInt64());
            if (regionSize <= 0)
            {
                failedReads++;
                address += Environment.SystemPageSize;
                continue;
            }

            long regionEnd = regionStart + regionSize;
            long readStart = Math.Max(moduleStart, regionStart);
            long readEnd = Math.Min(moduleEnd, regionEnd);
            if (readStart < readEnd && IsReadableCommittedPage(info))
            {
                ReadModuleRegion(
                    processHandle,
                    bytes,
                    moduleStart,
                    readStart,
                    readEnd,
                    ref successfulReads,
                    ref failedReads);
            }

            address = Math.Max(address + Environment.SystemPageSize, regionEnd);
        }

        if (successfulReads == 0)
        {
            failure = failedReads == 0
                ? "Terraria main module did not expose readable memory pages."
                : $"Terraria main module read failed across {failedReads} page range(s).";
            return false;
        }

        return true;
    }

    private static void ReadModuleRegion(
        IntPtr processHandle,
        byte[] moduleBytes,
        long moduleStart,
        long readStart,
        long readEnd,
        ref int successfulReads,
        ref int failedReads)
    {
        for (long chunkStart = readStart; chunkStart < readEnd;)
        {
            int chunkLength = (int)Math.Min(ModuleReadChunkSize, readEnd - chunkStart);
            byte[] chunk = new byte[chunkLength];
            if (NativeMethods.ReadProcessMemory(
                    processHandle,
                    new IntPtr(chunkStart),
                    chunk,
                    (UIntPtr)chunk.Length,
                    out UIntPtr bytesRead) &&
                bytesRead == (UIntPtr)chunk.Length)
            {
                Buffer.BlockCopy(chunk, 0, moduleBytes, (int)(chunkStart - moduleStart), chunk.Length);
                successfulReads++;
            }
            else
            {
                failedReads++;
            }

            chunkStart += chunkLength;
        }
    }

    private static bool IsReadableCommittedPage(MemoryBasicInformation info)
    {
        if (info.State != MemoryPageState.Commit)
        {
            return false;
        }

        if ((info.Protect & MemoryPageProtect.PageGuard) != 0 ||
            (info.Protect & MemoryPageProtect.PageNoAccess) != 0)
        {
            return false;
        }

        const MemoryPageProtect readable =
            MemoryPageProtect.PageReadOnly |
            MemoryPageProtect.PageReadWrite |
            MemoryPageProtect.PageWriteCopy |
            MemoryPageProtect.PageExecuteRead |
            MemoryPageProtect.PageExecuteReadWrite |
            MemoryPageProtect.PageExecuteWriteCopy;

        return (info.Protect & readable) != 0;
    }

    private static void ApplyWrites(IntPtr processHandle, IReadOnlyList<PatchWrite> writes)
    {
        var appliedWrites = new List<PatchWrite>();
        try
        {
            foreach (PatchWrite write in writes)
            {
                WriteProtectedBytes(processHandle, write.Address, write.Bytes);
                appliedWrites.Add(write);
            }
        }
        catch
        {
            RollBackWrites(processHandle, appliedWrites);
            throw;
        }
    }

    private static void RollBackWrites(IntPtr processHandle, IReadOnlyList<PatchWrite> appliedWrites)
    {
        for (int index = appliedWrites.Count - 1; index >= 0; index--)
        {
            PatchWrite write = appliedWrites[index];
            try
            {
                WriteProtectedBytes(processHandle, write.Address, write.OriginalBytes);
            }
            catch (Win32Exception ex)
            {
                AppLog.ForSource().LogError(ex, "Failed to roll back Terraria UI scale patch bytes.");
            }
        }
    }

    private static bool Is64BitProcess(IntPtr processHandle)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            return false;
        }

        if (!NativeMethods.IsWow64Process(processHandle, out bool isWow64))
        {
            throw new Win32Exception();
        }

        return !isWow64;
    }

    private static void WriteProtectedBytes(IntPtr processHandle, IntPtr address, byte[] bytes)
    {
        UIntPtr size = (UIntPtr)bytes.Length;
        if (!NativeMethods.VirtualProtectEx(
                processHandle,
                address,
                size,
                MemoryPageProtect.PageExecuteReadWrite,
                out MemoryPageProtect oldProtect))
        {
            throw new Win32Exception();
        }

        try
        {
            if (!NativeMethods.WriteProcessMemory(
                    processHandle,
                    address,
                    bytes,
                    size,
                    out UIntPtr bytesWritten) ||
                bytesWritten != size)
            {
                throw new Win32Exception();
            }

            if (!NativeMethods.FlushInstructionCache(processHandle, address, size))
            {
                throw new Win32Exception();
            }
        }
        finally
        {
            NativeMethods.VirtualProtectEx(processHandle, address, size, oldProtect, out _);
        }
    }

    private sealed class ProcessPatchHandle : IDisposable
    {
        private ProcessPatchHandle(IntPtr value)
        {
            Value = value;
        }

        public IntPtr Value { get; private set; }

        public static ProcessPatchHandle Open(int processId)
        {
            const ProcessAccessRights access =
                ProcessAccessRights.QueryInformation |
                ProcessAccessRights.VirtualMemoryOperation |
                ProcessAccessRights.VirtualMemoryRead |
                ProcessAccessRights.VirtualMemoryWrite;

            IntPtr handle = NativeMethods.OpenProcess(access, inheritHandle: false, processId);
            if (handle == IntPtr.Zero)
            {
                throw new Win32Exception();
            }

            return new ProcessPatchHandle(handle);
        }

        public void Dispose()
        {
            IntPtr handle = Value;
            Value = IntPtr.Zero;
            if (handle != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(handle);
            }
        }
    }
}

internal readonly record struct TerrariaUiScalePatchPlan(
    bool CanApply,
    bool AlreadyApplied,
    IReadOnlyList<PatchWrite> Writes,
    string Message)
{
    public static TerrariaUiScalePatchPlan Failed(string message)
    {
        return new TerrariaUiScalePatchPlan(false, false, [], message);
    }

    public static TerrariaUiScalePatchPlan AlreadyAppliedPlan(string message)
    {
        return new TerrariaUiScalePatchPlan(true, true, [], message);
    }

    public static TerrariaUiScalePatchPlan Apply(IReadOnlyList<PatchWrite> writes, string message)
    {
        return new TerrariaUiScalePatchPlan(true, false, writes, message);
    }
}

internal readonly record struct PatchWrite(IntPtr Address, byte[] Bytes, byte[] OriginalBytes);
