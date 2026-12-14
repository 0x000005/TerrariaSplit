using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TerrariaSplit.Infrastructure.Windows;

namespace TerrariaSplit.Terraria.Automation;

internal interface IAutomationClipboard
{
    uint Sequence { get; }
    object? Capture();
    void SetText(string text);
    string Text { get; }
    void Restore(object? saved);
}

internal sealed class ClipboardBackupScope : IAsyncDisposable
{
    // Menu observations can resume on any thread. Keep the entire clipboard
    // transaction, including disposal of OLE snapshots, on one short-lived STA.
    private readonly BlockingCollection<Action> work = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private const int MaxAttempts = AutomationRetryPolicy.MaxAttempts;
    private static readonly TimeSpan RetryDelay = AutomationRetryPolicy.Delay;
    private readonly IAutomationClipboard clipboard;
    private readonly string text;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private object? previousData;
    private uint ownedSequence;
    private bool written;
    private bool disposed;

    private ClipboardBackupScope(string text, IAutomationClipboard clipboard, Func<TimeSpan, CancellationToken, Task> delay)
    {
        this.text = text;
        this.clipboard = clipboard;
        this.delay = delay;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (Action action in work.GetConsumingEnumerable()) action();
            }
            finally
            {
                work.Dispose();
                stopped.TrySetResult();
            }
        }) { IsBackground = true, Name = "TerrariaSplit Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private Task OnClipboardThread(Action action, CancellationToken token = default)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        work.Add(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                action();
                completion.SetResult();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { completion.SetCanceled(token); }
            catch (Exception error) { completion.SetException(error); }
        });
        return completion.Task;
    }

    public static async Task<ClipboardBackupScope> SetTextAsync(string text,
        Func<TimeSpan, CancellationToken, Task> delay, CancellationToken token, IAutomationClipboard? clipboard = null)
    {
        var scope = new ClipboardBackupScope(text, clipboard ?? SystemAutomationClipboard.Instance, delay);
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await scope.OnClipboardThread(() => scope.Prepare(recoverMismatch: attempt > 1), token);
                    return scope;
                }
                catch (ExternalException ex) when (attempt < MaxAttempts)
                {
                    AppLog.ForSource().LogDebug($"Clipboard prepare attempt {attempt}/{MaxAttempts} failed; retryDelayMs=50; {ex.Message}");
                    await delay(RetryDelay, token);
                }
            }
        }
        catch { await scope.DisposeAsync(); throw; }
    }

    private void Prepare(bool recoverMismatch)
    {
        bool recapture = !written;
        if (written)
        {
            try { Verify(); return; }
            catch (ClipboardMismatchException) when (recoverMismatch) { recapture = true; }
        }
        if (recapture || clipboard.Sequence != ownedSequence)
        {
            // If somebody copied new data during the workflow, preserve that data before reacquiring
            // the clipboard. Never restore an older backup over the user's newer clipboard.
            uint before = clipboard.Sequence;
            object? captured = clipboard.Capture();
            if (before != clipboard.Sequence)
            {
                (captured as IDisposable)?.Dispose();
                throw new ExternalException("Clipboard changed while it was being backed up.");
            }
            (previousData as IDisposable)?.Dispose();
            previousData = captured;
        }
        clipboard.SetText(text);
        written = true;
        ownedSequence = clipboard.Sequence;
        Verify();
    }

    private void Verify()
    {
        if (!written) throw new ClipboardMismatchException("Clipboard text has not been prepared.");
        uint before = clipboard.Sequence;
        string actual = clipboard.Text;
        uint after = clipboard.Sequence;
        if (before != after)
            throw new ExternalException($"Clipboard changed during verification: sequenceBefore={before}; sequenceAfter={after}.");
        if (!string.Equals(actual, text, StringComparison.Ordinal))
            throw new ClipboardMismatchException($"Clipboard text mismatch: ownedSequence={ownedSequence}; actualSequence={after}; expectedLength={text.Length}; actualLength={actual.Length}.");
        if (after != ownedSequence)
            AppLog.ForSource().LogInformation($"Clipboard sequence changed but template text still matches; ownedSequence={ownedSequence}; actualSequence={after}; restore ownership was not reclaimed.");
    }

    public async Task EnsureTextAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await OnClipboardThread(() =>
                {
                    if (attempt == 1) Verify(); else Prepare(recoverMismatch: true);
                }, token);
                return;
            }
            catch (ExternalException ex) when (attempt < MaxAttempts)
            {
                AppLog.ForSource().LogDebug($"Clipboard verification attempt {attempt}/{MaxAttempts} failed; retryDelayMs=50; {ex.Message}");
                await delay(RetryDelay, token);
            }
        }
    }

    private void Restore()
    {
        if (written && clipboard.Sequence == ownedSequence && clipboard.Text == text && clipboard.Sequence == ownedSequence)
            clipboard.Restore(previousData);
        written = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try { await OnClipboardThread(Restore); break; }
                catch (ExternalException) when (attempt < MaxAttempts) { await Task.Delay(RetryDelay); }
            }
        }
        catch (Exception ex) { AppLog.ForSource().LogError(ex, "Automation failed to restore clipboard data."); }
        finally
        {
            try { await OnClipboardThread(() => (previousData as IDisposable)?.Dispose()); }
            finally
            {
                work.CompleteAdding();
                await stopped.Task;
            }
        }
    }

    private sealed class ClipboardMismatchException(string message) : ExternalException(message);
}

internal sealed class SystemAutomationClipboard : IAutomationClipboard
{
    public static SystemAutomationClipboard Instance { get; } = new();
    public uint Sequence => WindowsClipboardSnapshot.GetClipboardSequenceNumber();
    internal static WindowsClipboardSnapshot CaptureSnapshot(IDataObject source) => WindowsClipboardSnapshot.Capture(source);
    public string Text => Clipboard.GetText(TextDataFormat.UnicodeText);

    public object? Capture()
    {
        IDataObject? source = Clipboard.GetDataObject();
        if (source is null) return null;
        return CaptureSnapshot(source);
    }

    public void SetText(string text)
    {
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        Clipboard.SetDataObject(data, copy: true, retryTimes: 0, retryDelay: 0);
    }

    public void Restore(object? saved)
    {
        if (saved is WindowsClipboardSnapshot snapshot) Clipboard.SetDataObject(snapshot.Data, copy: true, retryTimes: 0, retryDelay: 0);
        else Clipboard.Clear();
    }

}
