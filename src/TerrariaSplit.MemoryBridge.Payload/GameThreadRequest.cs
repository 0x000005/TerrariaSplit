using System.Threading;
using System.Threading.Tasks;

namespace TerrariaSplit.MemoryBridge.Payload
{
    // A queued callback can be revoked only until the game thread claims it.
    // A timeout must not let a stale callback perform a second operation.
    internal sealed class GameThreadRequest<T>
    {
        private const int Pending = 0;
        private const int Running = 1;
        private const int Finished = 2;
        private int state;
        private readonly TaskCompletionSource<T> completion = new TaskCompletionSource<T>();

        public Task<T> Completion => completion.Task;

        public bool TryBegin() =>
            Interlocked.CompareExchange(ref state, Running, Pending) == Pending;

        public bool TryCancelBeforeStart(T result)
        {
            if (Interlocked.CompareExchange(ref state, Finished, Pending) != Pending) return false;
            completion.SetResult(result);
            return true;
        }

        public void Complete(T result)
        {
            if (Interlocked.Exchange(ref state, Finished) != Finished) completion.SetResult(result);
        }
    }
}
