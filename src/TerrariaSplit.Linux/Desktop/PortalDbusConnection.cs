using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace TerrariaSplit.Linux.Desktop;

// A private bus connection keeps portal sessions alive for this process and
// does not interfere with the UI toolkit's D-Bus dispatch loop.
internal sealed class PortalDbusConnection : IDisposable
{
    internal const string PortalName = "org.freedesktop.portal.Desktop";
    internal const string PortalPath = "/org/freedesktop/portal/desktop";
    internal const string ShortcutInterface = "org.freedesktop.portal.GlobalShortcuts";
    private readonly BlockingCollection<Action> commands = new();
    private readonly Dictionary<string, TaskCompletionSource<object?[]>> requests = new();
    private readonly ConcurrentDictionary<TaskCompletionSource<object?[]>, byte> pendingCalls = new();
    private readonly IntPtr connection;
    private readonly Thread thread;
    private volatile bool disposed;
    private volatile Exception? failure;

    public PortalDbusConnection()
    {
        Native.dbus_threads_init_default();
        connection = Native.dbus_bus_get_private(0, IntPtr.Zero);
        if (connection == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not connect to the desktop session D-Bus.");
        }

        try
        {
            Native.dbus_connection_set_exit_on_disconnect(connection, 0);
            object?[] version = CallCore(PortalName, PortalPath, "org.freedesktop.DBus.Properties", "Get", writer =>
            {
                writer.String(ShortcutInterface);
                writer.String("version");
            });
            if (version.Length != 1 || version[0] is not uint interfaceVersion || interfaceVersion < 1)
            {
                throw new InvalidOperationException("The desktop does not advertise the GlobalShortcuts portal.");
            }

            object?[] owner = CallCore("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", writer => writer.String(PortalName));
            PortalOwner = owner[0] as string ?? throw new InvalidOperationException("The portal has no D-Bus owner.");
            UniqueName = Marshal.PtrToStringUTF8(Native.dbus_bus_get_unique_name(connection))!;
            Native.dbus_bus_add_match(connection, $"type='signal',sender='{PortalOwner}',path_namespace='{PortalPath}'", IntPtr.Zero);
            Native.dbus_bus_add_match(connection, $"type='signal',sender='org.freedesktop.DBus',interface='org.freedesktop.DBus',member='NameOwnerChanged',arg0='{PortalName}'", IntPtr.Zero);
            Native.dbus_connection_flush(connection);
            thread = new Thread(Pump) { IsBackground = true, Name = "TerrariaSplit global shortcut portal" };
            thread.Start();
        }
        catch
        {
            Native.dbus_connection_close(connection);
            Native.dbus_connection_unref(connection);
            throw;
        }
    }

    public string UniqueName { get; }
    private string PortalOwner { get; }
    public event Action<string, string, object?[]>? Signal;
    public event Action<string>? Disconnected;

    public Task<object?[]> CallAsync(string path, string @interface, string method, Action<Writer>? arguments = null)
    {
        var completion = new TaskCompletionSource<object?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                object?[] result = CallCore(PortalOwner, path, @interface, method, arguments);
                if (@interface == "org.freedesktop.portal.Request" && method == "Close" && requests.Remove(path, out TaskCompletionSource<object?[]>? request))
                    request.TrySetCanceled();
                completion.TrySetResult(result);
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        }, completion);
        return completion.Task;
    }

    public Task<object?[]> RequestAsync(string method, Action<Writer> arguments)
    {
        var completion = new TaskCompletionSource<object?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                object?[] reply = CallCore(PortalOwner, PortalPath, ShortcutInterface, method, arguments);
                if (reply.Length != 1 || reply[0] is not string requestPath)
                {
                    throw new InvalidOperationException("The portal returned an invalid request handle.");
                }

                // Signals queued during the method call are dispatched only
                // after this request handle has been registered.
                requests.Add(requestPath, completion);
            }
            catch (Exception exception) { completion.TrySetException(exception); }
        }, completion);
        return completion.Task;
    }

    private void Enqueue(Action action, TaskCompletionSource<object?[]> completion)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (failure is not null) throw new InvalidOperationException("The global-shortcut portal is disconnected.", failure);
        pendingCalls.TryAdd(completion, 0);
        _ = completion.Task.ContinueWith(_ => pendingCalls.TryRemove(completion, out byte ignored),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try { commands.Add(action); }
        catch
        {
            completion.TrySetCanceled();
            throw;
        }
    }

    private object?[] CallCore(string destination, string path, string @interface, string method, Action<Writer>? arguments)
    {
        IntPtr message = Native.dbus_message_new_method_call(destination, path, @interface, method);
        if (message == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not allocate a desktop D-Bus request.");
        }

        IntPtr reply = IntPtr.Zero;
        try
        {
            using (var writer = new Writer(message)) { arguments?.Invoke(writer); }
            reply = Native.dbus_connection_send_with_reply_and_block(connection, message, 5000, IntPtr.Zero);
            if (reply == IntPtr.Zero)
            {
                throw new InvalidOperationException($"The desktop portal did not accept {method}. The interface may be unavailable or access may be denied.");
            }

            if (Native.dbus_message_get_type(reply) == 3)
            {
                string name = Marshal.PtrToStringUTF8(Native.dbus_message_get_error_name(reply)) ?? "D-Bus error";
                throw new InvalidOperationException($"{method} failed: {name}.");
            }

            return ReadMessage(reply);
        }
        finally
        {
            if (reply != IntPtr.Zero) Native.dbus_message_unref(reply);
            Native.dbus_message_unref(message);
        }
    }

    private void Pump()
    {
        try
        {
            while (!disposed)
            {
                while (commands.TryTake(out Action? command)) command();
                if (disposed) break;
                if (Native.dbus_connection_read_write(connection, 20) == 0)
                {
                    throw new InvalidOperationException("The desktop session D-Bus connection was closed.");
                }

                IntPtr message;
                while ((message = Native.dbus_connection_pop_message(connection)) != IntPtr.Zero)
                {
                    try
                    {
                        if (Native.dbus_message_get_type(message) != 4) continue;
                        string path = Marshal.PtrToStringUTF8(Native.dbus_message_get_path(message)) ?? "";
                        string @interface = Marshal.PtrToStringUTF8(Native.dbus_message_get_interface(message)) ?? "";
                        string member = Marshal.PtrToStringUTF8(Native.dbus_message_get_member(message)) ?? "";
                        string sender = Marshal.PtrToStringUTF8(Native.dbus_message_get_sender(message)) ?? "";
                        object?[] values = ReadMessage(message);
                        if (@interface == "org.freedesktop.DBus" && member == "NameOwnerChanged" && values.Length == 3 &&
                            Equals(values[0], PortalName) && Equals(values[1], PortalOwner))
                        {
                            throw new InvalidOperationException("The global-shortcut portal service stopped. Authorization must be requested again.");
                        }

                        if (sender != PortalOwner) continue;
                        if (@interface == "org.freedesktop.portal.Request" && member == "Response" && requests.Remove(path, out TaskCompletionSource<object?[]>? request))
                        {
                            request.TrySetResult(values);
                        }
                        else
                        {
                            Signal?.Invoke(path, member, values);
                        }
                    }
                    finally { Native.dbus_message_unref(message); }
                }
            }
        }
        catch (InvalidOperationException exception)
        {
            failure = exception;
            foreach (TaskCompletionSource<object?[]> request in pendingCalls.Keys) request.TrySetException(exception);
            requests.Clear();
            if (!disposed) Disconnected?.Invoke(exception.Message);
        }
        finally
        {
            foreach (TaskCompletionSource<object?[]> request in pendingCalls.Keys) request.TrySetCanceled();
            Native.dbus_connection_close(connection);
            Native.dbus_connection_unref(connection);
        }
    }

    internal static Dictionary<string, object?> Dictionary(object? value) =>
        value as Dictionary<string, object?> ?? throw new InvalidOperationException("The portal returned an invalid property dictionary.");

    private static object?[] ReadMessage(IntPtr message)
    {
        using var iterator = new Iterator();
        Native.dbus_message_iter_init(message, iterator.Pointer);
        return ReadItems(iterator.Pointer);
    }

    private static object?[] ReadItems(IntPtr iterator)
    {
        var values = new List<object?>();
        while (Native.dbus_message_iter_get_arg_type(iterator) != 0)
        {
            values.Add(ReadValue(iterator));
            if (Native.dbus_message_iter_next(iterator) == 0) break;
        }
        return values.ToArray();
    }

    private static object? ReadValue(IntPtr iterator)
    {
        int type = Native.dbus_message_iter_get_arg_type(iterator);
        using var child = new Iterator();
        switch (type)
        {
            case 's':
            case 'o':
            case 'g':
                Native.dbus_message_iter_get_basic(iterator, child.Pointer);
                return Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(child.Pointer));
            case 'u':
                Native.dbus_message_iter_get_basic(iterator, child.Pointer);
                return unchecked((uint)Marshal.ReadInt32(child.Pointer));
            case 't':
                Native.dbus_message_iter_get_basic(iterator, child.Pointer);
                return unchecked((ulong)Marshal.ReadInt64(child.Pointer));
            case 'b':
                Native.dbus_message_iter_get_basic(iterator, child.Pointer);
                return Marshal.ReadInt32(child.Pointer) != 0;
            case 'v':
                Native.dbus_message_iter_recurse(iterator, child.Pointer);
                return ReadValue(child.Pointer);
            case 'a':
            case 'r':
            case 'e':
                Native.dbus_message_iter_recurse(iterator, child.Pointer);
                object?[] items = ReadItems(child.Pointer);
                if (type == 'a' && Native.dbus_message_iter_get_element_type(iterator) == 'e')
                {
                    var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
                    foreach (object? item in items)
                    {
                        if (item is not object?[] { Length: 2 } entry || entry[0] is not string key)
                            throw new InvalidOperationException("The portal returned an invalid dictionary entry.");
                        if (!dictionary.TryAdd(key, entry[1]))
                            throw new InvalidOperationException("The portal returned duplicate dictionary entries.");
                    }

                    return dictionary;
                }

                return items;
            default:
                throw new InvalidOperationException($"Unsupported desktop D-Bus response type: {type}.");
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (Thread.CurrentThread != thread) thread.Join();
        commands.Dispose();
    }

    private sealed class Iterator : IDisposable
    {
        // DBusMessageIter is opaque. 128 bytes covers the public ABI's 72-byte
        // x64 structure without relying on its reserved fields.
        public IntPtr Pointer { get; } = Marshal.AllocHGlobal(128);
        public void Dispose() => Marshal.FreeHGlobal(Pointer);
    }

    internal sealed class Writer : IDisposable
    {
        private readonly Iterator iterator = new();
        private Writer(IntPtr parent, int type, string? signature)
        {
            if (Native.dbus_message_iter_open_container(parent, type, signature, iterator.Pointer) == 0)
                throw new InvalidOperationException("Could not allocate a D-Bus container.");
        }

        public Writer(IntPtr message) => Native.dbus_message_iter_init_append(message, iterator.Pointer);

        public void String(string value, bool objectPath = false)
        {
            IntPtr text = Marshal.StringToCoTaskMemUTF8(value);
            IntPtr address = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                Marshal.WriteIntPtr(address, text);
                if (Native.dbus_message_iter_append_basic(iterator.Pointer, objectPath ? 'o' : 's', address) == 0)
                    throw new InvalidOperationException("Could not append a D-Bus string.");
            }
            finally { Marshal.FreeHGlobal(address); Marshal.FreeCoTaskMem(text); }
        }

        public void Container(int type, string? signature, Action<Writer> contents)
        {
            using var child = new Writer(iterator.Pointer, type, signature);
            try { contents(child); }
            catch
            {
                Native.dbus_message_iter_abandon_container(iterator.Pointer, child.iterator.Pointer);
                throw;
            }

            if (Native.dbus_message_iter_close_container(iterator.Pointer, child.iterator.Pointer) == 0)
                throw new InvalidOperationException("Could not close a D-Bus container.");
        }

        public void Properties(IReadOnlyDictionary<string, string> properties) => Container('a', "{sv}", array =>
        {
            foreach ((string key, string value) in properties)
            {
                array.Container('e', null, entry =>
                {
                    entry.String(key);
                    entry.Container('v', "s", variant => variant.String(value));
                });
            }
        });

        public void Dispose() => iterator.Dispose();
    }

    private static class Native
    {
        private const string Library = "libdbus-1.so.3";
        [DllImport(Library)] internal static extern int dbus_threads_init_default();
        [DllImport(Library)] internal static extern IntPtr dbus_bus_get_private(int type, IntPtr error);
        [DllImport(Library)] internal static extern IntPtr dbus_bus_get_unique_name(IntPtr connection);
        [DllImport(Library)] internal static extern void dbus_bus_add_match(IntPtr connection, [MarshalAs(UnmanagedType.LPUTF8Str)] string rule, IntPtr error);
        [DllImport(Library)] internal static extern void dbus_connection_set_exit_on_disconnect(IntPtr connection, int value);
        [DllImport(Library)] internal static extern void dbus_connection_close(IntPtr connection);
        [DllImport(Library)] internal static extern void dbus_connection_unref(IntPtr connection);
        [DllImport(Library)] internal static extern void dbus_connection_flush(IntPtr connection);
        [DllImport(Library)] internal static extern int dbus_connection_read_write(IntPtr connection, int timeout);
        [DllImport(Library)] internal static extern IntPtr dbus_connection_pop_message(IntPtr connection);
        [DllImport(Library)] internal static extern IntPtr dbus_connection_send_with_reply_and_block(IntPtr connection, IntPtr message, int timeout, IntPtr error);
        [DllImport(Library)] internal static extern IntPtr dbus_message_new_method_call([MarshalAs(UnmanagedType.LPUTF8Str)] string destination, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string @interface, [MarshalAs(UnmanagedType.LPUTF8Str)] string method);
        [DllImport(Library)] internal static extern void dbus_message_unref(IntPtr message);
        [DllImport(Library)] internal static extern int dbus_message_get_type(IntPtr message);
        [DllImport(Library)] internal static extern IntPtr dbus_message_get_error_name(IntPtr message);
        [DllImport(Library)] internal static extern IntPtr dbus_message_get_path(IntPtr message);
        [DllImport(Library)] internal static extern IntPtr dbus_message_get_interface(IntPtr message);
        [DllImport(Library)] internal static extern IntPtr dbus_message_get_member(IntPtr message);
        [DllImport(Library)] internal static extern IntPtr dbus_message_get_sender(IntPtr message);
        [DllImport(Library)] internal static extern int dbus_message_iter_init(IntPtr message, IntPtr iterator);
        [DllImport(Library)] internal static extern void dbus_message_iter_init_append(IntPtr message, IntPtr iterator);
        [DllImport(Library)] internal static extern int dbus_message_iter_get_arg_type(IntPtr iterator);
        [DllImport(Library)] internal static extern int dbus_message_iter_get_element_type(IntPtr iterator);
        [DllImport(Library)] internal static extern int dbus_message_iter_next(IntPtr iterator);
        [DllImport(Library)] internal static extern void dbus_message_iter_recurse(IntPtr iterator, IntPtr child);
        [DllImport(Library)] internal static extern void dbus_message_iter_get_basic(IntPtr iterator, IntPtr value);
        [DllImport(Library)] internal static extern int dbus_message_iter_append_basic(IntPtr iterator, int type, IntPtr value);
        [DllImport(Library)] internal static extern int dbus_message_iter_open_container(IntPtr iterator, int type, [MarshalAs(UnmanagedType.LPUTF8Str)] string? signature, IntPtr child);
        [DllImport(Library)] internal static extern int dbus_message_iter_close_container(IntPtr iterator, IntPtr child);
        [DllImport(Library)] internal static extern void dbus_message_iter_abandon_container(IntPtr iterator, IntPtr child);
    }
}
