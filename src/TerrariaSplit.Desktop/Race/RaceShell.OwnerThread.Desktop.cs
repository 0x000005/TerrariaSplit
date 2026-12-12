using Avalonia.Threading;

namespace TerrariaSplit.UI;

internal sealed partial class RaceShell
{
    protected override bool DispatchOwnerThreadIfRequired(Action action)
    {
        if (IsOwnerUnavailable || Dispatcher.UIThread.CheckAccess())
        {
            return false;
        }

        _ = PostOwnerThread(action);
        return true;
    }

    protected override bool PostOwnerThread(Action action)
    {
        if (IsOwnerUnavailable)
        {
            return false;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOwnerUnavailable)
            {
                action();
            }
        });
        return true;
    }

    protected override Task InvokeOwnerThreadAsync(Action action)
    {
        if (IsOwnerUnavailable)
        {
            return Task.FromException(new ObjectDisposedException(nameof(RaceShell)));
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return InvokeDispatchedAsync(action);
    }

    private async Task InvokeDispatchedAsync(Action action)
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            ObjectDisposedException.ThrowIf(IsOwnerUnavailable, this);
            action();
        });
    }
}
