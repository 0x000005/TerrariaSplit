using System.Diagnostics;

namespace TerrariaSplit.Client.Updating;

/// <summary>All moves are on the installation volume. If startup fails, undo only completed moves, in reverse.</summary>
internal sealed class UpdateTransaction
{
    private readonly Stack<(string From, string To)> moves = new();
    private Process? restarted;
    private bool committed;

    private UpdateTransaction() { }

    public static void Apply(Action<UpdateTransaction> action)
    {
        var transaction = new UpdateTransaction();
        try
        {
            action(transaction);
            if (!transaction.committed)
                throw new InvalidOperationException("The update finished without confirming desktop startup.");
        }
        catch (Exception error) when (!transaction.committed)
        {
            try
            {
                if (transaction.restarted is not null)
                    StopRestartedProcess(transaction.restarted);
                while (transaction.moves.TryPop(out var move)) Rename(move.To, move.From);
            }
            catch (Exception rollback)
            {
                throw new AggregateException("The update could not be rolled back. The previous files were retained.", error, rollback);
            }
            throw;
        }
        finally { transaction.restarted?.Dispose(); }
    }

    public void Move(string source, string destination)
    {
        if (committed) throw new InvalidOperationException("The update is already committed.");
        Rename(source, destination);
        moves.Push((source, destination));
    }

    private static void Rename(string source, string destination)
    {
        UpdateWorkspace.EnsureNoLinks(source);
        UpdateWorkspace.EnsureNoLinks(destination);
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    public void ConfirmStartup(Func<Process> restart, UpdateStartupHandshake startup, TimeSpan timeout)
    {
        if (restarted is not null) throw new InvalidOperationException("The new process has already been started.");
        restarted = restart() ?? throw new InvalidOperationException("Could not start the updated application.");
        startup.WaitForReady(restarted, timeout);
        startup.Commit();
        committed = true;
    }

    public static void StopRestartedProcess(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { return; }
        if (!process.WaitForExit(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("The application did not stop before rollback.");
    }
}
