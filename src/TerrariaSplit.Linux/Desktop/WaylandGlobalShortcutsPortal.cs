using TerrariaSplit.Application;
using TerrariaSplit.Configuration;

namespace TerrariaSplit.Linux.Desktop;

internal sealed class WaylandGlobalShortcutsPortal : IDisposable
{
    private readonly object gate = new();
    private readonly PortalDbusConnection bus = new();
    private readonly SemaphoreSlim permissionGate = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, Shortcut> active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Shortcut> requested = new(StringComparer.Ordinal);
    private DesktopHotkeyBinding[] bindings = [];
    private string? session;
    private string? authorizedSignature;
    private string? pendingSignature;
    private CancellationTokenSource? pendingPermission;
    private string? pendingSession;
    private bool disposed;
    private int generation;

    public WaylandGlobalShortcutsPortal()
    {
        try
        {
            _ = new DesktopHotkeyChord(0xffc5, false, false, false).ToPortalTrigger();
        }
        catch
        {
            bus.Dispose();
            throw;
        }

        bus.Signal += OnSignal;
        bus.Disconnected += reason =>
        {
            lock (gate)
            {
                session = null;
                authorizedSignature = null;
                pendingSignature = null;
                active.Clear();
                requested.Clear();
                bindings = [];
                generation++;
            }

            Failed?.Invoke(reason);
        };
    }

    public event Action<HotkeyAction>? Activated;
    public event Action<IReadOnlyList<DesktopHotkeyRegistrationWarning>>? Changed;
    public event Action<string>? Failed;
    public IReadOnlyList<DesktopHotkeyBinding> Bindings { get { lock (gate) return bindings.ToArray(); } }

    public IReadOnlyList<DesktopHotkeyRegistrationWarning> Register(AppSettings settings)
    {
        (Shortcut[] shortcuts, List<DesktopHotkeyRegistrationWarning> warnings) = ReadShortcuts(settings);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            string signature = Signature(shortcuts);
            if (signature == authorizedSignature)
            {
                foreach (Shortcut shortcut in shortcuts.Where(shortcut => !active.ContainsKey(shortcut.Id)))
                    warnings.Add(Warning(shortcut, "The desktop portal has not bound this shortcut."));
            }
            else if (signature == pendingSignature)
            {
                foreach (Shortcut shortcut in shortcuts)
                    warnings.Add(Warning(shortcut, "Global shortcut authorization is pending."));
            }
            else
            {
                Unregister();
                foreach (Shortcut shortcut in shortcuts)
                    warnings.Add(Warning(shortcut, "Global shortcuts require desktop portal authorization."));
            }
        }

        return warnings.ToArray();
    }

    public async Task<IReadOnlyList<DesktopHotkeyRegistrationWarning>> RequestPermissionAsync(
        AppSettings settings, string parentWindow, CancellationToken cancellationToken)
    {
        (Shortcut[] shortcuts, List<DesktopHotkeyRegistrationWarning> warnings) = ReadShortcuts(settings);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await permissionGate.WaitAsync(cancellation.Token).ConfigureAwait(false);
        string? createdSession = null;
        string? requestToken = null;
        try
        {
            Unregister();
            int requestedGeneration;
            lock (gate)
            {
                requestedGeneration = generation;
                pendingSignature = Signature(shortcuts);
                pendingPermission = cancellation;
            }
            if (shortcuts.Length == 0) return warnings.ToArray();

            string sessionToken = "terrariasplit_" + Guid.NewGuid().ToString("N");
            requestToken = "create_" + Guid.NewGuid().ToString("N");
            // The documented handle-token convention also permits cleanup when
            // cancellation races the CreateSession response.
            createdSession = $"{PortalDbusConnection.PortalPath}/session/{SenderToken}/{sessionToken}";
            lock (gate) pendingSession = createdSession;
            object?[] creation = await bus.RequestAsync("CreateSession", writer => writer.Properties(new Dictionary<string, string>
            {
                ["handle_token"] = requestToken,
                ["session_handle_token"] = sessionToken
            })).WaitAsync(cancellation.Token).ConfigureAwait(false);
            Dictionary<string, object?> creationProperties = SuccessfulResponse(creation);
            string? returnedSession = creationProperties.GetValueOrDefault("session_handle") as string;
            if (!IsSessionPath(returnedSession))
                throw new InvalidOperationException("The shortcut portal returned an invalid session handle.");
            createdSession = returnedSession;
            lock (gate) pendingSession = createdSession;

            requestToken = "bind_" + Guid.NewGuid().ToString("N");
            object?[] binding = await bus.RequestAsync("BindShortcuts", writer =>
            {
                writer.String(createdSession!, objectPath: true);
                writer.Container('a', "(sa{sv})", array =>
                {
                    foreach (Shortcut shortcut in shortcuts)
                    {
                        array.Container('r', null, item =>
                        {
                            item.String(shortcut.Id);
                            item.Properties(new Dictionary<string, string>
                            {
                                ["description"] = shortcut.Description,
                                ["preferred_trigger"] = shortcut.Trigger
                            });
                        });
                    }
                });
                writer.String(parentWindow);
                writer.Properties(new Dictionary<string, string> { ["handle_token"] = requestToken });
            }).WaitAsync(cancellation.Token).ConfigureAwait(false);
            Dictionary<string, object?> bindingProperties = SuccessfulResponse(binding);
            Dictionary<string, string> granted = ReadBindings(bindingProperties.GetValueOrDefault("shortcuts"));
            cancellation.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (requestedGeneration != generation)
                    throw new OperationCanceledException("The shortcut configuration changed during authorization.");
                session = createdSession;
                authorizedSignature = Signature(shortcuts);
                pendingSignature = null;
                pendingSession = null;
                foreach (Shortcut shortcut in shortcuts)
                {
                    requested.Add(shortcut.Id, shortcut);
                    if (granted.ContainsKey(shortcut.Id)) active.Add(shortcut.Id, shortcut);
                    else warnings.Add(Warning(shortcut, "The desktop portal did not authorize this shortcut."));
                }

                bindings = active.Values.Select(shortcut => new DesktopHotkeyBinding(shortcut.Action, shortcut.Keys, granted[shortcut.Id])).ToArray();
                createdSession = null; // Ownership transferred to the active session.
            }

            return warnings.ToArray();
        }
        catch (Exception exception) when (exception is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            foreach (Shortcut shortcut in shortcuts) warnings.Add(Warning(shortcut, exception.Message));
            return warnings.ToArray();
        }
        finally
        {
            lock (gate)
            {
                if (pendingSignature == Signature(shortcuts)) pendingSignature = null;
                if (ReferenceEquals(pendingPermission, cancellation)) pendingPermission = null;
                pendingSession = null;
            }

            if (createdSession is not null)
            {
                if (requestToken is not null)
                    await CloseNoThrowAsync($"{PortalDbusConnection.PortalPath}/request/{SenderToken}/{requestToken}", "org.freedesktop.portal.Request").ConfigureAwait(false);
                await CloseNoThrowAsync(createdSession, "org.freedesktop.portal.Session").ConfigureAwait(false);
            }

            permissionGate.Release();
        }
    }

    public void Unregister()
    {
        string? closing;
        CancellationTokenSource? canceling;
        lock (gate)
        {
            closing = session;
            canceling = pendingPermission;
            pendingPermission = null;
            pendingSession = null;
            generation++;
            session = null;
            authorizedSignature = null;
            pendingSignature = null;
            active.Clear();
            requested.Clear();
            bindings = [];
        }

        try { canceling?.Cancel(); }
        catch (ObjectDisposedException) { }
        if (closing is not null) _ = CloseNoThrowAsync(closing, "org.freedesktop.portal.Session");
    }

    private void OnSignal(string path, string member, object?[] values)
    {
        HotkeyAction? action = null;
        IReadOnlyList<DesktopHotkeyRegistrationWarning>? warnings = null;
        string? failure = null;
        CancellationTokenSource? canceling = null;
        lock (gate)
        {
            if (disposed) return;
            if (member == "Closed" && (path == session || path == pendingSession))
            {
                canceling = pendingPermission;
                pendingPermission = null;
                pendingSession = null;
                generation++;
                session = null;
                authorizedSignature = null;
                pendingSignature = null;
                active.Clear();
                requested.Clear();
                bindings = [];
                failure = "The desktop revoked the global-shortcut session. Authorization must be requested again.";
            }
            else if (session is not null && values.Length > 1 && Equals(values[0], session))
            {
                if (member == "Activated" && values[1] is string id && active.TryGetValue(id, out Shortcut? shortcut)) action = shortcut.Action;
                else if (member == "ShortcutsChanged")
                {
                    Dictionary<string, string> granted = ReadBindings(values[1]);
                    active.Clear();
                    foreach (Shortcut requestedShortcut in requested.Values)
                    {
                        if (granted.ContainsKey(requestedShortcut.Id)) active.Add(requestedShortcut.Id, requestedShortcut);
                    }

                    bindings = active.Values.Select(shortcut => new DesktopHotkeyBinding(shortcut.Action, shortcut.Keys, granted[shortcut.Id])).ToArray();
                    warnings = requested.Values.Where(shortcut => !active.ContainsKey(shortcut.Id))
                        .Select(shortcut => Warning(shortcut, "The desktop has not bound this global shortcut.")).ToArray();
                }
            }
        }

        try { canceling?.Cancel(); }
        catch (ObjectDisposedException) { }
        if (action is not null) Activated?.Invoke(action.Value);
        if (warnings is not null) Changed?.Invoke(warnings);
        if (failure is not null) Failed?.Invoke(failure);
    }

    private string SenderToken => bus.UniqueName.TrimStart(':').Replace('.', '_');

    private static bool IsSessionPath(string? value) => value is not null &&
        value.StartsWith(PortalDbusConnection.PortalPath + "/session/", StringComparison.Ordinal) &&
        value.Split('/').Skip(1).All(element => element.Length > 0 && element.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'));

    private static Dictionary<string, object?> SuccessfulResponse(object?[] values)
    {
        if (values.Length != 2 || values[0] is not uint response)
            throw new InvalidOperationException("The shortcut portal returned an invalid response.");
        if (response != 0)
            throw new InvalidOperationException(response == 1 ? "Global shortcut authorization was canceled." : "The desktop did not authorize global shortcuts.");
        return PortalDbusConnection.Dictionary(values[1]);
    }

    private static Dictionary<string, string> ReadBindings(object? value)
    {
        if (value is not object?[] items) throw new InvalidOperationException("The portal returned an invalid shortcut list.");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (object? item in items)
        {
            if (item is not object?[] { Length: 2 } entry || entry[0] is not string id)
                throw new InvalidOperationException("The portal returned an invalid shortcut entry.");
            Dictionary<string, object?> properties = PortalDbusConnection.Dictionary(entry[1]);
            // Do not claim that the requested keys were granted: the portal may
            // let the user select a different trigger.
            if (!result.TryAdd(id, properties.GetValueOrDefault("trigger_description") as string ?? "Configured by the desktop"))
                throw new InvalidOperationException("The portal returned duplicate shortcut identifiers.");
        }

        return result;
    }

    private static (Shortcut[], List<DesktopHotkeyRegistrationWarning>) ReadShortcuts(AppSettings settings)
    {
        var warnings = new List<DesktopHotkeyRegistrationWarning>();
        var shortcuts = new List<Shortcut>();
        foreach (var binding in HotkeyBindings.Resolve(settings, DesktopHotkeyChord.Parse))
        {
            if (!DesktopHotkeyChord.TryGetChord(binding, warnings, out var chord)) continue;
            shortcuts.Add(new Shortcut(binding.Action, binding.Action.ToString(), binding.Keys,
                HotkeyBindings.GetLabel(binding.Action), chord.ToPortalTrigger()));
        }

        return (shortcuts.ToArray(), warnings);
    }

    private static string Signature(IEnumerable<Shortcut> shortcuts) => string.Join('\n', shortcuts.Select(shortcut => shortcut.Id + "=" + shortcut.Trigger));
    private static DesktopHotkeyRegistrationWarning Warning(Shortcut shortcut, string reason) =>
        new(shortcut.Action, shortcut.Keys, DesktopHotkeyWarningKind.Unavailable, reason);

    private async Task CloseNoThrowAsync(string path, string @interface)
    {
        try { await bus.CallAsync(path, @interface, "Close").ConfigureAwait(false); }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException or OperationCanceledException) { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }

        lifetime.Cancel();
        Unregister();
        bus.Dispose();
        // An in-flight permission request may still be releasing its gate.
    }

    private sealed record Shortcut(HotkeyAction Action, string Id, string Keys, string Description, string Trigger);
}
