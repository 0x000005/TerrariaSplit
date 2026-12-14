using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class WindowsSaveSession : IDisposable
{
    private readonly List<SafeFileHandle> directories = [];
    private readonly Process process;
    private readonly ProcessMemoryReader memory;
    public GameSaveFiles Files { get; private set; } = null!;

    private WindowsSaveSession(Process process)
    {
        this.process = process;
        memory = new ProcessMemoryReader(process);
    }

    public static async Task<WindowsSaveSession> OpenAsync(TerrariaGameSession game, CancellationToken token)
    {
        var layout = await TerrariaRuntimeLayoutCache.Shared.GetAsync(game.Identity, null, token).ConfigureAwait(false);
        return await Task.Run(() => Bind(game, layout.Core, token), token).ConfigureAwait(false);
    }

    private static WindowsSaveSession Bind(TerrariaGameSession game, TerrariaCoreMemoryLayout layout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var session = new WindowsSaveSession(game.OpenProcess());
        try
        {
            GameSavePaths Read()
            {
                token.ThrowIfCancellationRequested();
                game.Lifetime.ThrowIfCancellationRequested();
                if (session.process.HasExited) throw new IOException("The bound Terraria process ended.");
                return ReadPaths(session.memory, layout);
            }

            GameSavePaths paths = Read();
            void Validate()
            {
                if (Read() != paths) throw new IOException("The bound Terraria save paths changed.");
            }
            session.directories.Add(PinDirectory(paths.SaveRoot));
            foreach (string path in new[] { paths.PlayerPath, paths.WorldPath })
            {
                Validate();
                GameSaveFiles.EnsureNoLink(path);
                Directory.CreateDirectory(path);
                session.directories.Add(PinDirectory(path));
            }
            Validate();
            session.Files = new(paths.SaveRoot, Validate);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal static GameSavePaths ReadPaths(IProcessMemoryReader memory, TerrariaCoreMemoryLayout layout)
    {
        void RequireMainMenu()
        {
            if (!memory.TryReadBool(layout.GameMenuStaticFieldAddress, out bool menu) || !menu ||
                !memory.TryReadInt32(layout.MenuMode, out int mode) || mode != 0 ||
                !memory.TryReadBool(layout.GeneratingWorld, out bool generating) || generating)
                throw new InvalidOperationException("Open the Terraria main menu before changing saves.");
        }
        RequireMainMenu();
        GameSavePaths paths = ReadBoundPaths(memory, layout);
        RequireMainMenu();
        return paths;
    }

    internal static GameSavePaths ReadBoundPaths(IProcessMemoryReader memory, TerrariaCoreMemoryLayout layout)
    {
        string ReadString(IntPtr address)
        {
            if (address == IntPtr.Zero || !memory.TryReadPointerValue(address, out IntPtr value) || value == IntPtr.Zero ||
                !ManagedObjectMemoryReader.TryReadManagedString(memory, value, out string? text, 32768) || text is null ||
                !memory.TryReadPointerValue(address, out IntPtr after) || after != value)
                throw new InvalidDataException("The live Terraria save paths could not be verified.");
            return text;
        }
        var paths = new GameSavePaths(ReadString(layout.SavePath), ReadString(layout.PlayerPath), ReadString(layout.WorldPath));
        return paths.Normalize();
    }

    // Holding directory handles without FILE_SHARE_DELETE pins their identity for the save transaction.
    internal static SafeFileHandle PinDirectory(string path)
    {
        GameSaveFiles.EnsureNoLink(path);
        const uint backupSemantics = 0x02000000;
        const uint listDirectory = 1;
        SafeFileHandle handle = CreateFileW(path, listDirectory, FileShare.ReadWrite, IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException($"Could not bind the Terraria save directory: {path}", new Win32Exception(Marshal.GetLastWin32Error()));
        try
        {
            GameSaveFiles.EnsureNoLink(path);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    public void Dispose()
    {
        foreach (SafeFileHandle directory in directories) directory.Dispose();
        process.Dispose();
    }
}
