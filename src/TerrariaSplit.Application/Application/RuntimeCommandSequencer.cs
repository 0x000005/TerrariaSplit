using System.Collections.Concurrent;
using System.Diagnostics;

namespace TerrariaSplit.Application;

internal sealed class RuntimeCommandSequencer
{
    private readonly ConcurrentQueue<RuntimeProcessorCommand> pendingCommands = new();
    private readonly WatcherRuntimeProcessor runtimeProcessor;
    private readonly Func<long> timestampProvider;
    private long issuedSequence;
    private long appliedSequence;

    public RuntimeCommandSequencer(
        WatcherRuntimeProcessor runtimeProcessor,
        Func<long>? timestampProvider = null)
    {
        this.runtimeProcessor = runtimeProcessor;
        this.timestampProvider = timestampProvider ?? Stopwatch.GetTimestamp;
    }

    public long Queue(
        RuntimeCommand command,
        TaskCompletionSource<bool>? penaltyReceipt = null,
        CancellationToken cancellationToken = default)
    {
        long sequence = Interlocked.Increment(ref issuedSequence);
        pendingCommands.Enqueue(new RuntimeProcessorCommand(sequence, command, penaltyReceipt, cancellationToken));
        return sequence;
    }

    public void RejectPending()
    {
        while (pendingCommands.TryDequeue(out RuntimeProcessorCommand command))
        {
            command.PenaltyReceipt?.TrySetResult(false);
        }
    }

    public RuntimeCommandDrainResult Drain()
    {
        long latestAppliedSequence = Volatile.Read(ref appliedSequence);
        List<RunEvent>? events = null;
        while (pendingCommands.TryDequeue(out RuntimeProcessorCommand command))
        {
            latestAppliedSequence = command.Sequence;
            if (command.CancellationToken.IsCancellationRequested)
            {
                command.PenaltyReceipt?.TrySetResult(false);
                continue;
            }

            // Events and snapshot are delivered together. A reset replaces the
            // snapshot, so events belonging to the prior run cannot be forwarded.
            if (command.Command.Kind is RuntimeCommandKind.Reset or RuntimeCommandKind.SetDefinitions)
                events?.Clear();
            IReadOnlyList<RunEvent> commandEvents = runtimeProcessor.ApplyCommand(
                command.Command,
                timestampProvider(),
                command.PenaltyReceipt);
            if (commandEvents.Count > 0)
            {
                events ??= new List<RunEvent>();
                events.AddRange(commandEvents);
            }
        }

        Volatile.Write(ref appliedSequence, latestAppliedSequence);
        return new RuntimeCommandDrainResult(latestAppliedSequence, events ?? []);
    }

    private readonly record struct RuntimeProcessorCommand(
        long Sequence,
        RuntimeCommand Command,
        TaskCompletionSource<bool>? PenaltyReceipt,
        CancellationToken CancellationToken);
}
