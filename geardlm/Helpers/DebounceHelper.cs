using System;
using System.Threading;
using System.Threading.Tasks;

namespace Nexus.Helpers
{
    /// <summary>
    /// Coordinates a debounced async operation whose <see cref="CancellationTokenSource"/> lifetime
    /// is strictly owned by each execution so disposed token sources are never retained or canceled twice.
    /// </summary>
    public sealed class DebounceSlot : IDisposable
    {
        private CancellationTokenSource? _current;
        private int _disposed;

        /// <summary>
        /// Cancels any scheduled or in-flight operation and clears the active slot without
        /// prematurely disposing the underlying token source (its runner disposes it in <c>finally</c>).
        /// </summary>
        public void Cancel()
        {
            var prev = Interlocked.Exchange(ref _current, null);
            if (prev == null) return;
            try
            {
                prev.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Runner already completed and disposed the source concurrently.
            }
        }

        /// <summary>
        /// Cancels any previous operation, waits <paramref name="delayMs"/>, and executes
        /// <paramref name="work"/> if this run has not been superseded or canceled.
        /// </summary>
        public Task RunAsync(int delayMs, Func<CancellationToken, Task> work)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            if (Volatile.Read(ref _disposed) != 0)
            {
                Cancel();
                return Task.CompletedTask;
            }

            var cts = new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _current, cts);
            if (prev != null)
            {
                try
                {
                    prev.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Runner already completed and disposed the source concurrently.
                }
            }

            if (Volatile.Read(ref _disposed) != 0)
            {
                Cancel();
                try { cts.Cancel(); }
                catch (ObjectDisposedException) { }
                cts.Dispose();
                return Task.CompletedTask;
            }

            return ExecuteOwnedAsync(cts, delayMs, work);
        }

        private async Task ExecuteOwnedAsync(CancellationTokenSource cts, int delayMs, Func<CancellationToken, Task> work)
        {
            try
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs, cts.Token);
                if (!cts.IsCancellationRequested)
                    await work(cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Expected when superseded by a newer RunAsync call or Cancel()/Dispose().
            }
            finally
            {
                Interlocked.CompareExchange(ref _current, null, cts);
                cts.Dispose();
            }
        }

        /// <summary>
        /// Cancels any pending run and prevents future runs from starting.
        /// </summary>
        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Cancel();
        }
    }
}
