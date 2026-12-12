using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace TerrariaSplit.Linux.Foreground;

/// <summary>A temporary plain-text CLIPBOARD owner. Never replaces a newer clipboard owner.</summary>
internal sealed class X11ClipboardTextScope : IDisposable
{
    private const string Library = "libxcb.so.1";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly object gate = new();
    private readonly nint connection;
    private readonly uint window, clipboard, targets, utf8, text, plain, property;
    private readonly uint previousOwner;
    private readonly string? previousText;
    private readonly CancellationTokenSource lifetime = new();
    private byte[] content;
    private bool restored, closed;

    public X11ClipboardTextScope(string value)
    {
        content = Utf8.GetBytes(value);
        if (content.Length > 65536 || value.Contains('\0')) throw new InvalidDataException("Clipboard text exceeds the verified input bound or contains NUL.");
        connection = Native.xcb_connect(null, out _);
        try
        {
            if (connection == 0 || Native.xcb_connection_has_error(connection) != 0) throw new IOException("Could not connect to the X11 clipboard.");
            nint setup = Native.xcb_get_setup(connection);
            ScreenIterator screens = Native.xcb_setup_roots_iterator(setup);
            if (screens.Remaining <= 0) throw new IOException("The X11 clipboard has no screen.");
            uint root = U32(screens.Data, 0);
            window = Native.xcb_generate_id(connection);
            Check(Native.xcb_create_window_checked(connection, 0, window, root, 0, 0, 1, 1, 0, 2, 0, 0, 0));
            clipboard = Atom("CLIPBOARD"); targets = Atom("TARGETS"); utf8 = Atom("UTF8_STRING");
            text = Atom("TEXT"); plain = Atom("text/plain;charset=utf-8"); property = Atom("TERRARIASPLIT_CLIPBOARD");
            previousOwner = Owner();
            if (previousOwner != 0)
            {
                uint[] available = ReadSelection(targets, 32).Chunk(4).Select(bytes => BitConverter.ToUInt32(bytes)).ToArray();
                var allowed = new HashSet<uint>([targets, utf8, text, plain, 31, Atom("TIMESTAMP"), Atom("MULTIPLE"), Atom("SAVE_TARGETS"), Atom("text/plain"), Atom("text/plain;charset=UTF-8")]);
                if (available.Length == 0 || available.Any(target => !allowed.Contains(target)))
                    throw new InvalidOperationException("The clipboard contains formats that cannot be restored as plain text; native menu paste stopped.");
                uint format = available.Contains(utf8) ? utf8 : available.Contains(plain) ? plain : available.Contains(31u) ? 31u : 0;
                if (format == 0) throw new InvalidOperationException("The clipboard has no restorable text representation.");
                byte[] old = ReadSelection(format, 8);
                previousText = format == 31 ? Encoding.Latin1.GetString(old) : Utf8.GetString(old);
            }
            Native.xcb_grab_server(connection);
            try
            {
                if (Owner() != previousOwner) throw new InvalidOperationException("The clipboard changed before temporary paste ownership could be acquired.");
                Check(Native.xcb_set_selection_owner_checked(connection, window, clipboard, 0));
                if (Owner() != window) throw new IOException("The X11 clipboard owner could not be verified.");
            }
            finally { Native.xcb_ungrab_server(connection); Native.xcb_flush(connection); }
            _ = Task.Run(ServeAsync);
        }
        catch { if (connection != 0) Native.xcb_disconnect(connection); lifetime.Dispose(); throw; }
    }

    public void EnsureOwned()
    {
        lock (gate)
            if (closed || restored || Owner() != window) throw new InvalidOperationException("The clipboard changed during native menu paste; input stopped.");
    }

    private async Task ServeAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                lock (gate)
                {
                    nint message;
                    while ((message = Native.xcb_poll_for_event(connection)) != 0)
                    {
                        try
                        {
                            byte type = (byte)(Marshal.ReadByte(message) & 0x7F);
                            if (type == 30) ServeRequest(message);
                            if (type == 29 || type == 30) continue;
                            if (type == 0) throw new IOException("The X11 clipboard connection reported a protocol error.");
                        }
                        finally { Native.free(message); }
                    }
                    if (Owner() != window) return;
                }
                await Task.Delay(5, lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException) { }
        finally { lock (gate) { closed = true; Native.xcb_disconnect(connection); } }
    }

    private void ServeRequest(nint request)
    {
        uint requestor = U32(request, 12), selection = U32(request, 16), target = U32(request, 20), destination = U32(request, 24);
        if (destination == 0) destination = target;
        bool supported = selection == clipboard && (target == targets || target == utf8 || target == text || target == plain || target == 31);
        if (supported)
        {
            byte[] bytes = target == targets ? new[] { targets, utf8, text, plain, 31u }.SelectMany(BitConverter.GetBytes).ToArray() :
                target == 31 ? Encoding.Latin1.GetBytes(Utf8.GetString(content)) : content;
            Native.xcb_change_property(connection, 0, requestor, destination, target == targets ? 4u : target == text ? utf8 : target,
                target == targets ? (byte)32 : (byte)8, (uint)(target == targets ? bytes.Length / 4 : bytes.Length), bytes);
        }
        var reply = new byte[32];
        reply[0] = 31;
        Write(reply, 4, U32(request, 4)); Write(reply, 8, requestor); Write(reply, 12, selection); Write(reply, 16, target); Write(reply, 20, supported ? destination : 0);
        Native.xcb_send_event(connection, 0, requestor, 0, reply);
        Native.xcb_flush(connection);
    }

    private byte[] ReadSelection(uint target, byte format)
    {
        Check(Native.xcb_convert_selection_checked(connection, window, clipboard, target, property, 0));
        Native.xcb_flush(connection);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            nint message = Native.xcb_poll_for_event(connection);
            if (message == 0) { Thread.Sleep(5); continue; }
            try
            {
                if ((Marshal.ReadByte(message) & 0x7F) != 31 || U32(message, 8) != window || U32(message, 16) != target) continue;
                if (U32(message, 20) == 0) throw new InvalidOperationException("The existing clipboard owner refused a restorable text conversion.");
                nint reply = Reply(Native.xcb_get_property(connection, 1, window, property, 0, 0, 16385));
                try
                {
                    uint count = U32(reply, 16);
                    if (Marshal.ReadByte(reply, 1) != format || U32(reply, 12) != 0 || count > (format == 32 ? 256 : 65536))
                        throw new InvalidOperationException("The clipboard conversion is not bounded plain text; native paste stopped.");
                    var result = new byte[checked((int)count * format / 8)];
                    Marshal.Copy(reply + 32, result, 0, result.Length);
                    return result;
                }
                finally { Native.free(reply); }
            }
            finally { Native.free(message); }
        }
        throw new TimeoutException("The existing X11 clipboard owner did not provide a restorable selection.");
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed || restored) return;
            restored = true;
            Native.xcb_grab_server(connection);
            try
            {
                if (Owner() != window) { lifetime.Cancel(); return; }
                if (previousOwner == 0) { Check(Native.xcb_set_selection_owner_checked(connection, 0, clipboard, 0)); lifetime.Cancel(); }
                else content = Utf8.GetBytes(previousText!); // Keep serving restored text until another application copies.
            }
            finally { Native.xcb_ungrab_server(connection); Native.xcb_flush(connection); }
        }
    }

    private uint Owner() { nint reply = Reply(Native.xcb_get_selection_owner(connection, clipboard)); try { return U32(reply, 8); } finally { Native.free(reply); } }
    private uint Atom(string name) { nint reply = Reply(Native.xcb_intern_atom(connection, 0, (ushort)name.Length, name)); try { return U32(reply, 8); } finally { Native.free(reply); } }
    private nint Reply(uint cookie)
    {
        nint reply = Native.xcb_wait_for_reply(connection, cookie, out nint error);
        if (error != 0) { Native.free(error); if (reply != 0) Native.free(reply); throw new IOException("X11 rejected clipboard observation."); }
        return reply != 0 ? reply : throw new IOException("The X11 clipboard connection closed.");
    }
    private void Check(uint cookie) { nint error = Native.xcb_request_check(connection, cookie); if (error != 0) { Native.free(error); throw new IOException("X11 rejected temporary clipboard ownership."); } }
    private static uint U32(nint at, int offset) => unchecked((uint)Marshal.ReadInt32(at, offset));
    private static void Write(byte[] bytes, int offset, uint value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset), value);
    [StructLayout(LayoutKind.Sequential)] private struct ScreenIterator { public nint Data; public int Remaining; public int Index; }
    private static class Native
    {
        [DllImport(Library)] internal static extern nint xcb_connect(string? name, out int screen);
        [DllImport(Library)] internal static extern void xcb_disconnect(nint connection);
        [DllImport(Library)] internal static extern int xcb_connection_has_error(nint connection);
        [DllImport(Library)] internal static extern nint xcb_get_setup(nint connection);
        [DllImport(Library)] internal static extern ScreenIterator xcb_setup_roots_iterator(nint setup);
        [DllImport(Library)] internal static extern uint xcb_generate_id(nint connection);
        [DllImport(Library)] internal static extern uint xcb_create_window_checked(nint connection, byte depth, uint window, uint parent, short x, short y, ushort width, ushort height, ushort border, ushort @class, uint visual, uint mask, nint values);
        [DllImport(Library)] internal static extern uint xcb_intern_atom(nint connection, byte exists, ushort length, string name);
        [DllImport(Library)] internal static extern uint xcb_get_selection_owner(nint connection, uint selection);
        [DllImport(Library)] internal static extern uint xcb_set_selection_owner_checked(nint connection, uint owner, uint selection, uint time);
        [DllImport(Library)] internal static extern uint xcb_convert_selection_checked(nint connection, uint requestor, uint selection, uint target, uint property, uint time);
        [DllImport(Library)] internal static extern uint xcb_get_property(nint connection, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [DllImport(Library)] internal static extern uint xcb_change_property(nint connection, byte mode, uint window, uint property, uint type, byte format, uint count, byte[] data);
        [DllImport(Library)] internal static extern uint xcb_send_event(nint connection, byte propagate, uint destination, uint mask, byte[] message);
        [DllImport(Library)] internal static extern uint xcb_grab_server(nint connection);
        [DllImport(Library)] internal static extern uint xcb_ungrab_server(nint connection);
        [DllImport(Library)] internal static extern int xcb_flush(nint connection);
        [DllImport(Library)] internal static extern nint xcb_poll_for_event(nint connection);
        [DllImport(Library)] internal static extern nint xcb_wait_for_reply(nint connection, uint cookie, out nint error);
        [DllImport(Library)] internal static extern nint xcb_request_check(nint connection, uint cookie);
        [DllImport("libc.so.6")] internal static extern void free(nint pointer);
    }
}
