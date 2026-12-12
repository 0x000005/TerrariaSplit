using System.Runtime.InteropServices;

namespace TerrariaSplit.Linux.Desktop;

// This connection owns only desktop input/window requests. It never shares the
// toolkit's connection or changes Xlib's process-wide error handlers.
internal sealed class XcbConnection : IDisposable
{
    private const string Library = "libxcb.so.1";
    private readonly IntPtr connection;
    private bool disposed;

    public XcbConnection()
    {
        connection = Native.xcb_connect(null, out int screenNumber);
        try
        {
            EnsureConnected();
            ScreenNumber = screenNumber;
            IntPtr setup = Native.xcb_get_setup(connection);
            MinimumKeyCode = Marshal.ReadByte(setup, 34);
            MaximumKeyCode = Marshal.ReadByte(setup, 35);
            ScreenIterator screens = Native.xcb_setup_roots_iterator(setup);
            for (int index = 0; index < screenNumber && screens.Remaining > 0; index++)
            {
                Native.xcb_screen_next(ref screens);
            }

            if (screens.Remaining == 0 || screens.Data == IntPtr.Zero)
            {
                throw new InvalidOperationException("The X11 display has no screen.");
            }

            RootWindow = unchecked((uint)Marshal.ReadInt32(screens.Data));
            ShapeOpcode = GetExtensionOpcode("SHAPE");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int ScreenNumber { get; }
    public uint RootWindow { get; }
    public byte MinimumKeyCode { get; }
    public byte MaximumKeyCode { get; }
    private byte ShapeOpcode { get; }
    public bool IsConnected => !disposed && Native.xcb_connection_has_error(connection) == 0;

    public Dictionary<uint, List<byte>> ReadKeyboardMap()
    {
        byte count = checked((byte)(MaximumKeyCode - MinimumKeyCode + 1));
        IntPtr reply = ReadReply(Native.xcb_get_keyboard_mapping(connection, MinimumKeyCode, count));
        try
        {
            int symbolsPerKeyCode = Marshal.ReadByte(reply, 1);
            var result = new Dictionary<uint, List<byte>>();
            for (int index = 0; index < count; index++)
            {
                byte keyCode = checked((byte)(MinimumKeyCode + index));
                for (int column = 0; column < symbolsPerKeyCode; column++)
                {
                    uint symbol = unchecked((uint)Marshal.ReadInt32(reply, 32 + (index * symbolsPerKeyCode + column) * 4));
                    if (symbol == 0)
                    {
                        continue;
                    }

                    if (!result.TryGetValue(symbol, out List<byte>? keyCodes))
                    {
                        keyCodes = new List<byte>();
                        result.Add(symbol, keyCodes);
                    }

                    if (!keyCodes.Contains(keyCode))
                    {
                        keyCodes.Add(keyCode);
                    }
                }
            }

            return result;
        }
        finally
        {
            Native.free(reply);
        }
    }

    public (ushort Alt, ushort IgnoredLocks) ReadModifierMasks(Dictionary<uint, List<byte>> symbols)
    {
        IntPtr reply = ReadReply(Native.xcb_get_modifier_mapping(connection));
        try
        {
            int keyCodesPerModifier = Marshal.ReadByte(reply, 1);
            ushort alt = 0;
            ushort locks = 2; // Caps Lock's X11 LockMask.
            for (int modifier = 0; modifier < 8; modifier++)
            {
                for (int index = 0; index < keyCodesPerModifier; index++)
                {
                    byte keyCode = Marshal.ReadByte(reply, 32 + modifier * keyCodesPerModifier + index);
                    if (ContainsKeyCode(0xffe9, keyCode) || ContainsKeyCode(0xffea, keyCode))
                    {
                        if (alt == 0)
                        {
                            alt = (ushort)(1 << modifier);
                        }
                    }

                    if (ContainsKeyCode(0xff7f, keyCode) || ContainsKeyCode(0xff14, keyCode))
                    {
                        locks |= (ushort)(1 << modifier);
                    }
                }
            }

            return (alt == 0 ? (ushort)8 : alt, locks);

            bool ContainsKeyCode(uint symbol, byte keyCode) =>
                keyCode != 0 && symbols.TryGetValue(symbol, out List<byte>? keys) && keys.Contains(keyCode);
        }
        finally
        {
            Native.free(reply);
        }
    }

    public string? GrabKey(byte keyCode, ushort modifiers) => CheckRequest(
        Native.xcb_grab_key_checked(connection, 0, RootWindow, modifiers, keyCode, 1, 1));

    public void UngrabKey(byte keyCode, ushort modifiers)
    {
        // Only keys successfully grabbed by this connection are passed here.
        Native.xcb_ungrab_key(connection, keyCode, RootWindow, modifiers);
    }

    public void Flush() => Native.xcb_flush(connection);

    public IntPtr PollEvent() => Native.xcb_poll_for_event(connection);

    public static void FreeEvent(IntPtr value) => Native.free(value);

    public bool SupportsTopmost()
    {
        uint state = InternAtom("_NET_WM_STATE");
        uint above = InternAtom("_NET_WM_STATE_ABOVE");
        uint supported = InternAtom("_NET_SUPPORTED");
        IntPtr reply = ReadReply(Native.xcb_get_property(connection, 0, RootWindow, supported, 4, 0, 4096));
        try
        {
            if (Marshal.ReadByte(reply, 1) != 32 || Marshal.ReadInt32(reply, 8) != 4)
            {
                return false;
            }

            int length = Marshal.ReadInt32(reply, 16);
            bool hasState = false;
            bool hasAbove = false;
            for (int index = 0; index < length; index++)
            {
                uint atom = unchecked((uint)Marshal.ReadInt32(reply, 32 + index * 4));
                hasState |= atom == state;
                hasAbove |= atom == above;
            }

            return hasState && hasAbove;
        }
        finally
        {
            Native.free(reply);
        }
    }

    public string? ValidateWindow(uint window)
    {
        try
        {
            IntPtr reply = ReadReply(Native.xcb_get_window_attributes(connection, window));
            Native.free(reply);
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    public bool HasCompositor()
    {
        uint selection = InternAtom($"_NET_WM_CM_S{ScreenNumber}");
        IntPtr reply = ReadReply(Native.xcb_get_selection_owner(connection, selection));
        try
        {
            return Marshal.ReadInt32(reply, 8) != 0;
        }
        finally
        {
            Native.free(reply);
        }
    }

    public bool SupportsInputShape()
    {
        if (ShapeOpcode == 0)
        {
            return false;
        }

        IntPtr reply = ReadReply(SendShapeRequest(0, new byte[4], false));
        try
        {
            ushort major = unchecked((ushort)Marshal.ReadInt16(reply, 8));
            ushort minor = unchecked((ushort)Marshal.ReadInt16(reply, 10));
            return major > 1 || major == 1 && minor >= 1;
        }
        finally
        {
            Native.free(reply);
        }
    }

    public DesktopOperationResult SetTopmost(uint window, bool enabled)
    {
        var message = new byte[32];
        message[0] = 33; // ClientMessage.
        message[1] = 32;
        WriteUInt32(message, 4, window);
        WriteUInt32(message, 8, InternAtom("_NET_WM_STATE"));
        WriteUInt32(message, 12, enabled ? 1u : 0u);
        WriteUInt32(message, 16, InternAtom("_NET_WM_STATE_ABOVE"));
        WriteUInt32(message, 24, 1); // Source: normal application.
        string? error = CheckRequest(Native.xcb_send_event_checked(connection, 0, RootWindow, (1u << 19) | (1u << 20), message));
        return new DesktopOperationResult(error is null, error);
    }

    public DesktopOperationResult SetClickThrough(uint window, bool enabled)
    {
        // SHAPE 1.1 Rectangles(Set, Input, empty) removes all hit-testing.
        // Mask(Set, Input, None) restores the default, resize-aware input shape.
        var request = new byte[enabled ? 16 : 20];
        request[5] = 2; // ShapeInput.
        WriteUInt32(request, 8, window);
        string? error = CheckRequest(SendShapeRequest(enabled ? (byte)1 : (byte)2, request, true));
        return new DesktopOperationResult(error is null, error);
    }

    private uint InternAtom(string name)
    {
        IntPtr reply = ReadReply(Native.xcb_intern_atom(connection, 0, checked((ushort)name.Length), name));
        try
        {
            return unchecked((uint)Marshal.ReadInt32(reply, 8));
        }
        finally
        {
            Native.free(reply);
        }
    }

    private byte GetExtensionOpcode(string name)
    {
        IntPtr reply = ReadReply(Native.xcb_query_extension(connection, checked((ushort)name.Length), name));
        try
        {
            return Marshal.ReadByte(reply, 8) != 0 ? Marshal.ReadByte(reply, 9) : (byte)0;
        }
        finally
        {
            Native.free(reply);
        }
    }

    private uint SendShapeRequest(byte minorOpcode, byte[] data, bool isVoid)
    {
        // Use SHAPE's small wire messages through core libxcb so a separate
        // libxcb-shape package is not required. Layout: xcb-proto/src/shape.xml.
        data[0] = ShapeOpcode;
        data[1] = minorOpcode;
        BitConverter.TryWriteBytes(data.AsSpan(2, 2), checked((ushort)(data.Length / 4)));
        IntPtr payload = Marshal.AllocHGlobal(data.Length);
        int vectorSize = Marshal.SizeOf<IoVector>();
        IntPtr vectors = Marshal.AllocHGlobal(vectorSize * 3);
        try
        {
            Marshal.Copy(data, 0, payload, data.Length);
            Marshal.StructureToPtr(default(IoVector), vectors, false);
            Marshal.StructureToPtr(default(IoVector), vectors + vectorSize, false);
            Marshal.StructureToPtr(new IoVector(payload, (nuint)data.Length), vectors + vectorSize * 2, false);
            var protocol = new ProtocolRequest { Count = 1, IsVoid = isVoid ? (byte)1 : (byte)0 };
            // CHECKED | RAW: the complete header is already in the payload.
            return Native.xcb_send_request(connection, 3, vectors + vectorSize * 2, ref protocol);
        }
        finally
        {
            Marshal.FreeHGlobal(vectors);
            Marshal.FreeHGlobal(payload);
        }
    }

    private IntPtr ReadReply(uint cookie)
    {
        IntPtr reply = Native.xcb_wait_for_reply(connection, cookie, out IntPtr error);
        if (error != IntPtr.Zero)
        {
            string detail = FormatError(error);
            Native.free(error);
            if (reply != IntPtr.Zero)
            {
                Native.free(reply);
            }

            throw new InvalidOperationException(detail);
        }

        if (reply == IntPtr.Zero)
        {
            throw new InvalidOperationException("The X11 server did not return a reply.");
        }

        return reply;
    }

    private string? CheckRequest(uint cookie)
    {
        IntPtr error = Native.xcb_request_check(connection, cookie);
        if (error == IntPtr.Zero)
        {
            return IsConnected ? null : "The X11 connection was closed.";
        }

        try
        {
            return FormatError(error);
        }
        finally
        {
            Native.free(error);
        }
    }

    private static string FormatError(IntPtr error)
    {
        byte code = Marshal.ReadByte(error, 1);
        string reason = code switch
        {
            3 => "The X11 window no longer exists",
            10 => "The hotkey is already registered by another application",
            _ => "The X11 server rejected the desktop request"
        };
        return $"{reason} (X11 error {code}, request {Marshal.ReadByte(error, 10)}).";
    }

    private void EnsureConnected()
    {
        if (connection == IntPtr.Zero || Native.xcb_connection_has_error(connection) != 0)
        {
            throw new InvalidOperationException("Could not connect to the X11 display. Check DISPLAY and Xauthority.");
        }
    }

    private static void WriteUInt32(byte[] data, int offset, uint value) =>
        BitConverter.TryWriteBytes(data.AsSpan(offset, 4), value);

    public void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            if (connection != IntPtr.Zero)
            {
                Native.xcb_disconnect(connection);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenIterator
    {
        public IntPtr Data;
        public int Remaining;
        public int Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct IoVector(IntPtr Base, nuint Length);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProtocolRequest
    {
        public nuint Count;
        public IntPtr Extension;
        public byte Opcode;
        public byte IsVoid;
    }

    private static class Native
    {
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr xcb_connect([MarshalAs(UnmanagedType.LPUTF8Str)] string? displayName, out int screen);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void xcb_disconnect(IntPtr connection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int xcb_connection_has_error(IntPtr connection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr xcb_get_setup(IntPtr connection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern ScreenIterator xcb_setup_roots_iterator(IntPtr setup);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void xcb_screen_next(ref ScreenIterator iterator);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_get_keyboard_mapping(IntPtr connection, byte firstKeyCode, byte count);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_get_modifier_mapping(IntPtr connection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_grab_key_checked(IntPtr connection, byte ownerEvents, uint window, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_ungrab_key(IntPtr connection, byte key, uint window, ushort modifiers);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_intern_atom(IntPtr connection, byte onlyIfExists, ushort length, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_query_extension(IntPtr connection, ushort length, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_get_property(IntPtr connection, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_get_selection_owner(IntPtr connection, uint selection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_get_window_attributes(IntPtr connection, uint window);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_send_event_checked(IntPtr connection, byte propagate, uint destination, uint eventMask, [In] byte[] data);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint xcb_send_request(IntPtr connection, int flags, IntPtr vector, ref ProtocolRequest request);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr xcb_wait_for_reply(IntPtr connection, uint sequence, out IntPtr error);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr xcb_request_check(IntPtr connection, uint sequence);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr xcb_poll_for_event(IntPtr connection);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int xcb_flush(IntPtr connection);
        [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
        internal static extern void free(IntPtr value);
    }
}
