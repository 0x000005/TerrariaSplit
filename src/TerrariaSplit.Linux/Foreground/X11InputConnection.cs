using System.Drawing;
using System.Runtime.InteropServices;

namespace TerrariaSplit.Linux.Foreground;

// Private XCB connection: no toolkit connection or process-global Xlib error handler.
internal sealed class X11InputConnection : IDisposable
{
    private const string Library = "libxcb.so.1";
    private readonly nint connection;
    private readonly byte testOpcode;
    private readonly byte resourceOpcode;
    private readonly Dictionary<string, uint> atoms = new(StringComparer.Ordinal);
    private readonly byte minimumKeyCode;
    private readonly byte maximumKeyCode;
    private readonly uint defaultRoot;
    private readonly bool wslg;
    private (int GamePid, int ServerPid)? verifiedOwner;
    private uint watchedWindow;
    private (byte Mode, byte Detail)? focusLoss;
    private bool disposed;

    public X11InputConnection()
    {
        connection = Native.xcb_connect(null, out int screenNumber);
        try
        {
            if (connection == 0 || Native.xcb_connection_has_error(connection) != 0)
                throw new InvalidOperationException("Could not connect to the X11 display; check DISPLAY and Xauthority.");
            nint setup = Native.xcb_get_setup(connection);
            minimumKeyCode = Marshal.ReadByte(setup, 34);
            maximumKeyCode = Marshal.ReadByte(setup, 35);
            ScreenIterator screens = Native.xcb_setup_roots_iterator(setup);
            for (int index = 0; index < screenNumber && screens.Remaining > 0; index++) Native.xcb_screen_next(ref screens);
            if (screens.Remaining <= 0) throw new InvalidOperationException("The X11 display has no selected screen.");
            defaultRoot = U32(screens.Data, 0);
            testOpcode = Extension("XTEST");
            resourceOpcode = Extension("X-Resource");
            if (testOpcode == 0 || resourceOpcode == 0)
                throw new InvalidOperationException("Foreground input requires XTEST and X-Resource 1.2 for verified local window ownership.");
            var version = new byte[8];
            version[4] = 1;
            version[5] = 2;
            nint reply = Reply(SendRaw(resourceOpcode, 0, version, false));
            try
            {
                ushort major = U16(reply, 8), minor = U16(reply, 10);
                if (major < 1 || major == 1 && minor < 2)
                    throw new InvalidOperationException("The X11 server cannot verify local window PIDs; X-Resource 1.2 is required.");
            }
            finally { Native.free(reply); }
            wslg = IsWslgConnection();
            // XTEST GetVersion 2.2. No global state is changed by capability probing.
            version = new byte[8];
            version[4] = 2;
            BitConverter.TryWriteBytes(version.AsSpan(6), (ushort)2);
            reply = Reply(SendRaw(testOpcode, 0, version, false));
            try
            {
                if (Marshal.ReadByte(reply, 1) < 2) throw new InvalidOperationException("XTEST 2.0 or newer is required.");
            }
            finally { Native.free(reply); }
        }
        catch { Dispose(); throw; }
    }

    public void GrabServer(int processId)
    {
        // Never wait for WSL interop while the X server is grabbed. The caller
        // rechecks focus, X-Resource and process lifetime inside the grab.
        if (wslg && verifiedOwner is null) FindProcessWindow(processId);
        Check(Native.xcb_grab_server_checked(connection));
    }
    public void UngrabServer()
    {
        Native.xcb_ungrab_server(connection);
        Native.xcb_flush(connection);
    }

    public LinuxForegroundWindow FindProcessWindow(int expectedProcessId)
    {
        var candidates = new List<uint>();
        uint[] windows = WindowProperty(defaultRoot, "_NET_CLIENT_LIST");
        if (windows.Length == 0)
        {
            var pending = new Queue<uint>();
            var seen = new HashSet<uint>();
            pending.Enqueue(defaultRoot);
            while (pending.Count > 0)
            {
                uint current = pending.Dequeue();
                if (!seen.Add(current)) continue;
                if (seen.Count > 4096) throw new InvalidOperationException("The X11 window tree exceeds its discovery bound.");
                nint tree = Reply(Native.xcb_query_tree(connection, current));
                try
                {
                    int count = U16(tree, 16);
                    for (int index = 0; index < count; index++) pending.Enqueue(U32(tree, 32 + index * 4));
                }
                finally { Native.free(tree); }
            }
            windows = seen.Where(window => window != defaultRoot).ToArray();
        }
        foreach (uint window in windows.Distinct())
        {
            if (Cardinal(window, "_NET_WM_PID", 6) != expectedProcessId) continue;
            RequireOwner(window, expectedProcessId);
            nint attributes = Reply(Native.xcb_get_window_attributes(connection, window));
            try { if (U16(attributes, 12) == 1) candidates.Add(window); }
            finally { Native.free(attributes); }
        }
        if (candidates.Count != 1) throw new InvalidOperationException("A unique native Terraria X11 client window could not be verified.");
        uint selected = candidates[0];
        nint reply = Reply(Native.xcb_get_geometry(connection, selected));
        uint root;
        Size size;
        try { root = U32(reply, 8); size = new(U16(reply, 16), U16(reply, 18)); }
        finally { Native.free(reply); }
        reply = Reply(Native.xcb_translate_coordinates(connection, selected, root, 0, 0));
        Point origin;
        try
        {
            if (Marshal.ReadByte(reply, 1) == 0) throw new InvalidOperationException("The game window belongs to another X11 screen.");
            origin = new(Marshal.ReadInt16(reply, 12), Marshal.ReadInt16(reply, 14));
        }
        finally { Native.free(reply); }
        reply = Reply(Native.xcb_get_geometry(connection, root));
        Size screen;
        try { screen = new(U16(reply, 16), U16(reply, 18)); }
        finally { Native.free(reply); }
        if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("The verified game client has no usable geometry.");
        return new LinuxForegroundWindow(selected, root, expectedProcessId, origin, size, screen);
    }

    public void RequestActivation(LinuxForegroundWindow target)
    {
        if (Cardinal(target.WindowId, "_NET_WM_PID", 6) != target.ProcessId)
            throw new InvalidOperationException("The native game window identity changed before activation.");
        RequireOwner(target.WindowId, target.ProcessId);
        var message = new byte[32];
        message[0] = 33; // EWMH ClientMessage, not a synthetic game input event.
        message[1] = 32;
        Write(message, 4, target.WindowId);
        Write(message, 8, Atom("_NET_ACTIVE_WINDOW"));
        Write(message, 12, 2); // Explicit user-triggered desktop tool activation.
        Write(message, 20, Cardinal(target.RootWindowId, "_NET_ACTIVE_WINDOW", 33) ?? 0);
        Check(Native.xcb_send_event_checked(connection, 0, target.RootWindowId, (1u << 19) | (1u << 20), message));
        Native.xcb_flush(connection);
    }

    private uint[] WindowProperty(uint window, string name)
    {
        nint reply = Reply(Native.xcb_get_property(connection, 0, window, Atom(name), 33, 0, 4096));
        try
        {
            if (U32(reply, 8) == 0) return [];
            uint count = U32(reply, 16);
            if (Marshal.ReadByte(reply, 1) != 32 || U32(reply, 8) != 33 || U32(reply, 12) != 0 || count > 4096)
                throw new InvalidOperationException("The X11 client-window list is invalid or exceeds its discovery bound.");
            return Enumerable.Range(0, (int)count).Select(index => U32(reply, 32 + index * 4)).ToArray();
        }
        finally { Native.free(reply); }
    }

    public LinuxForegroundWindow ReadFocusedWindow(int expectedProcessId)
    {
        DrainFocusEvents();
        if (focusLoss is { } loss)
            throw new InvalidOperationException($"The bound game window lost focus during this session (mode={loss.Mode}, detail={loss.Detail}); input remains stopped after focus restoration.");
        nint reply = Reply(Native.xcb_get_input_focus(connection));
        uint focus;
        try { focus = U32(reply, 8); }
        finally { Native.free(reply); }
        if (focus is 0 or 1) throw new InvalidOperationException("No real X11 client window has keyboard focus.");
        uint window = focus;
        uint root = 0;
        var ancestry = new HashSet<uint>();
        while (window != 0 && ancestry.Count < 32 && ancestry.Add(window))
        {
            uint? declaredPid = Cardinal(window, "_NET_WM_PID", 6);
            if (declaredPid is { } pid)
            {
                if (pid != expectedProcessId)
                    throw new InvalidOperationException("The focused X11 window is not owned by the bound native Terraria process.");
                RequireOwner(window, expectedProcessId);
                if (focus != window) RequireOwner(focus, expectedProcessId);
                break;
            }
            (root, uint parent) = Parent(window);
            if (parent == root || parent == 0) throw new InvalidOperationException("The focused window has no verified native Terraria PID.");
            window = parent;
        }
        if (window == 0 || ancestry.Count >= 32) throw new InvalidOperationException("The focused X11 window ancestry is invalid.");

        reply = Reply(Native.xcb_get_window_attributes(connection, window));
        try
        {
            // map_state Viewable, input_output class. Input-only or hidden targets are not usable.
            if (Marshal.ReadByte(reply, 26) != 2 || U16(reply, 12) != 1)
                throw new InvalidOperationException("The verified game window is not viewable.");
        }
        finally { Native.free(reply); }
        reply = Reply(Native.xcb_get_geometry(connection, window));
        Size clientSize;
        try { root = U32(reply, 8); clientSize = new(U16(reply, 16), U16(reply, 18)); }
        finally { Native.free(reply); }
        if (clientSize.Width <= 0 || clientSize.Height <= 0) throw new InvalidOperationException("The game client area is empty.");
        uint? active = Cardinal(root, "_NET_ACTIVE_WINDOW", 33);
        if (active is > 0 && active != window && !IsDescendant(focus, active.Value))
            throw new InvalidOperationException("X11 active-window and keyboard-focus ownership disagree.");
        reply = Reply(Native.xcb_translate_coordinates(connection, window, root, 0, 0));
        Point origin;
        try
        {
            if (Marshal.ReadByte(reply, 1) == 0) throw new InvalidOperationException("The game client belongs to another X11 screen.");
            origin = new(Marshal.ReadInt16(reply, 12), Marshal.ReadInt16(reply, 14));
        }
        finally { Native.free(reply); }
        reply = Reply(Native.xcb_get_geometry(connection, root));
        Size screenSize;
        try { screenSize = new(U16(reply, 16), U16(reply, 18)); }
        finally { Native.free(reply); }
        if (watchedWindow == 0)
        {
            // Event masks belong to this connection only. FocusOut also records a brief
            // away-and-back switch while the native filter worker is running.
            Check(Native.xcb_change_window_attributes_checked(connection, window, 1u << 11, [1u << 21]));
            watchedWindow = window;
        }
        return new LinuxForegroundWindow(window, root, expectedProcessId, origin, clientSize, screenSize);
    }

    private void DrainFocusEvents()
    {
        nint current;
        while ((current = Native.xcb_poll_for_event(connection)) != 0)
        {
            try
            {
                const byte focusOut = 10, normal = 0, ungrab = 2, inferior = 2, pointer = 5;
                if ((Marshal.ReadByte(current) & 0x7F) != focusOut || U32(current, 4) != watchedWindow)
                    continue;
                byte mode = Marshal.ReadByte(current, 8);
                byte detail = Marshal.ReadByte(current, 1);
                // Releasing our root-window hotkey while the pointer is over the
                // game generates Ungrab/Pointer on the way back to keyboard focus.
                // A real switch, including WhileGrabbed, must remain latched.
                if ((mode, detail) is (normal, inferior) or (ungrab, pointer)) continue;
                focusLoss ??= (mode, detail);
            }
            finally { Native.free(current); }
        }
    }

    public void RequirePointerTarget(uint target, Point expectedScreenPoint)
    {
        if (!PointerAtTarget(target, expectedScreenPoint, out Point actual))
            throw new InvalidOperationException($"The pointer left the verified game target before input. Expected screen={expectedScreenPoint}, actual={actual}.");
    }

    public bool PointerAtTarget(uint target, Point expectedScreenPoint, out Point actual)
    {
        uint window = target;
        (uint root, _) = Parent(target);
        nint reply = Reply(Native.xcb_query_pointer(connection, root));
        uint child;
        try
        {
            if (Marshal.ReadByte(reply, 1) == 0)
                throw new InvalidOperationException("The pointer is on a different X11 screen.");
            actual = new Point(Marshal.ReadInt16(reply, 16), Marshal.ReadInt16(reply, 18));
            if (actual != expectedScreenPoint) return false;
            child = U32(reply, 12);
        }
        finally { Native.free(reply); }
        var seen = new HashSet<uint>();
        while (child != 0 && seen.Count < 32 && seen.Add(child))
        {
            window = child;
            if (window == target) return true;
            reply = Reply(Native.xcb_query_pointer(connection, window));
            try { child = U32(reply, 12); }
            finally { Native.free(reply); }
        }
        throw new InvalidOperationException("Another window obscures the requested game point; no mouse button was sent.");
    }

    public void RequirePointTarget(uint target, uint root, Point screenPoint)
    {
        uint window = root;
        var seen = new HashSet<uint>();
        while (window != 0 && seen.Count < 32 && seen.Add(window))
        {
            if (window == target) return;
            nint reply = Reply(Native.xcb_translate_coordinates(connection, root, window, checked((short)screenPoint.X), checked((short)screenPoint.Y)));
            try { window = U32(reply, 8); }
            finally { Native.free(reply); }
        }
        throw new InvalidOperationException("Another window obscures the requested game point; no pointer motion was sent.");
    }

    public ushort PointerMask(uint root)
    {
        nint reply = Reply(Native.xcb_query_pointer(connection, root));
        try { return U16(reply, 24); }
        finally { Native.free(reply); }
    }

    public void RequireNoModifiers()
    {
        if ((PointerMask(defaultRoot) & 0xEF) != 0)
            throw new InvalidOperationException("Release keyboard modifiers and Caps Lock before typing game text.");
    }

    public bool KeyPressed(byte code)
    {
        nint reply = Reply(Native.xcb_query_keymap(connection));
        try { return (Marshal.ReadByte(reply, 8 + code / 8) & (1 << (code % 8))) != 0; }
        finally { Native.free(reply); }
    }

    public byte ResolveUnshiftedKey(uint keySym)
    {
        nint reply = KeyboardMap(out int columns);
        try
        {
            for (int index = 0; index <= maximumKeyCode - minimumKeyCode; index++)
                if (U32(reply, 32 + index * columns * 4) == keySym) return checked((byte)(minimumKeyCode + index));
        }
        finally { Native.free(reply); }
        throw new InvalidOperationException($"Keysym 0x{keySym:X} is not an unshifted key in the current X11 keyboard map.");
    }

    public (uint Symbol, bool Shift) ResolveCharacter(char value)
    {
        uint symbol = value <= 255 ? value : 0x01000000u | value;
        nint reply = KeyboardMap(out int columns);
        try
        {
            for (int index = 0; index <= maximumKeyCode - minimumKeyCode; index++)
            {
                uint primary = U32(reply, 32 + index * columns * 4);
                if (primary == symbol) return (primary, false);
                if (columns > 1 && U32(reply, 36 + index * columns * 4) == symbol && primary != 0) return (primary, true);
            }
        }
        finally { Native.free(reply); }
        throw new InvalidOperationException($"Character U+{(int)value:X4} is not represented by the current X11 keyboard layout.");
    }

    public void FakeInput(byte type, byte detail, uint root, short x = 0, short y = 0)
    {
        // XTEST 2.x FakeInput, xcb-proto/src/xtest.xml: one 36-byte fake core event.
        var request = new byte[36];
        request[4] = type;
        request[5] = detail;
        Write(request, 12, root);
        BitConverter.TryWriteBytes(request.AsSpan(24), x);
        BitConverter.TryWriteBytes(request.AsSpan(26), y);
        Check(SendRaw(testOpcode, 2, request, true));
    }

    private nint KeyboardMap(out int columns)
    {
        nint reply = Reply(Native.xcb_get_keyboard_mapping(connection, minimumKeyCode, checked((byte)(maximumKeyCode - minimumKeyCode + 1))));
        columns = Marshal.ReadByte(reply, 1);
        if (columns is <= 0 or > 32) { Native.free(reply); throw new InvalidOperationException("The X11 keyboard map is invalid."); }
        return reply;
    }

    private bool IsWslgConnection()
    {
        // WSLg's Xwayland peer is outside the distro PID namespace. Local Xvfb
        // in the same distro still has a visible peer and uses direct PID checks.
        if (!File.Exists("/mnt/wslg/versions.txt")) return false;
        const int solSocket = 1, soPeerCred = 17;
        int fd = Native.xcb_get_file_descriptor(connection);
        uint size = (uint)Marshal.SizeOf<PeerCredentials>();
        uint length = size;
        return fd >= 0 && Native.getsockopt(fd, solSocket, soPeerCred, out var peer, ref length) == 0 &&
            length == size && peer.Pid == 0 && peer.Uid == Native.geteuid();
    }

    internal void RequireOwner(uint window, int expectedProcessId)
    {
        int owner = ServerOwnerPid(window);
        if (!wslg && owner == expectedProcessId) return;
        if (wslg)
        {
            if (verifiedOwner is null && WslgWindowOwner.Matches(expectedProcessId, owner))
                verifiedOwner = (expectedProcessId, owner);
            if (verifiedOwner == (expectedProcessId, owner)) return;
        }
        throw new InvalidOperationException(
            $"The X11 window owner could not be verified (window=0x{window:x}, gamePid={expectedProcessId}, " +
            $"xResourcePid={owner}, wslg={wslg}).");
    }

    private int ServerOwnerPid(uint window)
    {
        var request = new byte[16];
        Write(request, 4, 1); // One ClientIdSpec; resource XID identifies its owning client.
        Write(request, 8, window);
        Write(request, 12, 2); // LocalClientPID, not the client's self-reported property.
        nint reply = Reply(SendRaw(resourceOpcode, 4, request, false));
        try
        {
            uint count = U32(reply, 8), words = U32(reply, 4);
            // XRes ClientIdValue.length is in bytes; one local PID occupies four bytes.
            if (count != 1 || words != 4 || U32(reply, 36) != 2 || U32(reply, 40) != 4)
                throw new InvalidOperationException($"The X11 server did not attest a unique local PID for the focused window (count={count}, replyWords={words}, mask={(words >= 3 ? U32(reply, 36) : 0)}, valueLength={(words >= 3 ? U32(reply, 40) : 0)}).");
            uint owner = U32(reply, 44);
            if (owner is 0 or > int.MaxValue) throw new InvalidOperationException("The X11 server returned no usable local PID.");
            return (int)owner;
        }
        finally { Native.free(reply); }
    }

    private bool IsDescendant(uint window, uint ancestor)
    {
        var seen = new HashSet<uint>();
        while (window != 0 && seen.Count < 32 && seen.Add(window))
        {
            if (window == ancestor) return true;
            (uint root, uint parent) = Parent(window);
            if (parent == root) return ancestor == root;
            window = parent;
        }
        return false;
    }

    private (uint Root, uint Parent) Parent(uint window)
    {
        nint reply = Reply(Native.xcb_query_tree(connection, window));
        try { return (U32(reply, 8), U32(reply, 12)); }
        finally { Native.free(reply); }
    }

    private uint? Cardinal(uint window, string name, uint type)
    {
        nint reply = Reply(Native.xcb_get_property(connection, 0, window, Atom(name), type, 0, 1));
        try
        {
            return Marshal.ReadByte(reply, 1) == 32 && U32(reply, 8) == type && U32(reply, 12) == 0 && U32(reply, 16) == 1
                ? U32(reply, 32) : null;
        }
        finally { Native.free(reply); }
    }

    private uint Atom(string name)
    {
        if (atoms.TryGetValue(name, out uint known)) return known;
        nint reply = Reply(Native.xcb_intern_atom(connection, 0, checked((ushort)name.Length), name));
        try { return atoms[name] = U32(reply, 8); }
        finally { Native.free(reply); }
    }

    private byte Extension(string name)
    {
        nint reply = Reply(Native.xcb_query_extension(connection, checked((ushort)name.Length), name));
        try { return Marshal.ReadByte(reply, 8) != 0 ? Marshal.ReadByte(reply, 9) : (byte)0; }
        finally { Native.free(reply); }
    }

    private uint SendRaw(byte opcode, byte minorOpcode, byte[] bytes, bool isVoid)
    {
        bytes[0] = opcode;
        bytes[1] = minorOpcode;
        BitConverter.TryWriteBytes(bytes.AsSpan(2), checked((ushort)(bytes.Length / 4)));
        nint payload = Marshal.AllocHGlobal(bytes.Length);
        int vectorSize = Marshal.SizeOf<IoVector>();
        nint vectors = Marshal.AllocHGlobal(vectorSize * 3);
        try
        {
            Marshal.Copy(bytes, 0, payload, bytes.Length);
            Marshal.StructureToPtr(default(IoVector), vectors, false);
            Marshal.StructureToPtr(default(IoVector), vectors + vectorSize, false);
            Marshal.StructureToPtr(new IoVector(payload, (nuint)bytes.Length), vectors + vectorSize * 2, false);
            var protocol = new ProtocolRequest { Count = 1, IsVoid = isVoid ? (byte)1 : (byte)0 };
            return Native.xcb_send_request(connection, 3, vectors + vectorSize * 2, ref protocol); // CHECKED | RAW.
        }
        finally { Marshal.FreeHGlobal(vectors); Marshal.FreeHGlobal(payload); }
    }

    private nint Reply(uint cookie)
    {
        nint reply = Native.xcb_wait_for_reply(connection, cookie, out nint error);
        if (error != 0)
        {
            string detail = Error(error);
            Native.free(error);
            if (reply != 0) Native.free(reply);
            throw new InvalidOperationException(detail);
        }
        if (reply == 0) throw new InvalidOperationException("The X11 connection closed without replying.");
        return reply;
    }

    private void Check(uint cookie)
    {
        nint error = Native.xcb_request_check(connection, cookie);
        if (error == 0)
        {
            if (Native.xcb_connection_has_error(connection) != 0) throw new InvalidOperationException("The X11 connection closed.");
            return;
        }
        try { throw new InvalidOperationException(Error(error)); }
        finally { Native.free(error); }
    }

    private static string Error(nint error) => $"X11 rejected foreground input (error {Marshal.ReadByte(error, 1)}, request {Marshal.ReadByte(error, 10)}).";
    private static uint U32(nint value, int offset) => unchecked((uint)Marshal.ReadInt32(value, offset));
    private static ushort U16(nint value, int offset) => unchecked((ushort)Marshal.ReadInt16(value, offset));
    private static void Write(byte[] data, int offset, uint value) => BitConverter.TryWriteBytes(data.AsSpan(offset), value);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (connection != 0) Native.xcb_disconnect(connection);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenIterator { public nint Data; public int Remaining; public int Index; }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct IoVector(nint Base, nuint Length);
    [StructLayout(LayoutKind.Sequential)]
    private struct ProtocolRequest { public nuint Count; public nint Extension; public byte Opcode; public byte IsVoid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PeerCredentials { public int Pid; public uint Uid; public uint Gid; }

    private static class Native
    {
        [DllImport(Library)] internal static extern nint xcb_connect([MarshalAs(UnmanagedType.LPUTF8Str)] string? display, out int screen);
        [DllImport(Library)] internal static extern void xcb_disconnect(nint connection);
        [DllImport(Library)] internal static extern int xcb_connection_has_error(nint connection);
        [DllImport(Library)] internal static extern nint xcb_get_setup(nint connection);
        [DllImport(Library)] internal static extern int xcb_get_file_descriptor(nint connection);
        [DllImport("libc.so.6")] internal static extern uint geteuid();
        [DllImport("libc.so.6")] internal static extern int getsockopt(int fd, int level, int option, out PeerCredentials peer, ref uint length);
        [DllImport(Library)] internal static extern ScreenIterator xcb_setup_roots_iterator(nint setup);
        [DllImport(Library)] internal static extern void xcb_screen_next(ref ScreenIterator iterator);
        [DllImport(Library)] internal static extern uint xcb_get_input_focus(nint connection);
        [DllImport(Library)] internal static extern uint xcb_change_window_attributes_checked(nint connection, uint window, uint mask, [In] uint[] values);
        [DllImport(Library)] internal static extern uint xcb_send_event_checked(nint connection, byte propagate, uint destination, uint mask, byte[] message);
        [DllImport(Library)] internal static extern nint xcb_poll_for_event(nint connection);
        [DllImport(Library)] internal static extern uint xcb_get_window_attributes(nint connection, uint window);
        [DllImport(Library)] internal static extern uint xcb_get_geometry(nint connection, uint window);
        [DllImport(Library)] internal static extern uint xcb_query_tree(nint connection, uint window);
        [DllImport(Library)] internal static extern uint xcb_query_pointer(nint connection, uint window);
        [DllImport(Library)] internal static extern uint xcb_translate_coordinates(nint connection, uint source, uint destination, short x, short y);
        [DllImport(Library)] internal static extern uint xcb_get_property(nint connection, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [DllImport(Library)] internal static extern uint xcb_intern_atom(nint connection, byte onlyIfExists, ushort length, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Library)] internal static extern uint xcb_query_extension(nint connection, ushort length, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Library)] internal static extern uint xcb_get_keyboard_mapping(nint connection, byte firstCode, byte count);
        [DllImport(Library)] internal static extern uint xcb_query_keymap(nint connection);
        [DllImport(Library)] internal static extern uint xcb_grab_server_checked(nint connection);
        [DllImport(Library)] internal static extern uint xcb_ungrab_server(nint connection);
        [DllImport(Library)] internal static extern nint xcb_request_check(nint connection, uint sequence);
        [DllImport(Library)] internal static extern nint xcb_wait_for_reply(nint connection, uint sequence, out nint error);
        [DllImport(Library)] internal static extern uint xcb_send_request(nint connection, int flags, nint vectors, ref ProtocolRequest request);
        [DllImport(Library)] internal static extern int xcb_flush(nint connection);
        [DllImport("libc.so.6")] internal static extern void free(nint value);
    }
}
