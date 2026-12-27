using System.Collections.Concurrent;

namespace CodeSwitchLabel.Services.Common;

// Only share fully materialized, caller-independent results while the query is in flight.
// The leader owns the scoped DbContext and must await completion before releasing its scope.
public sealed class SharedQuery<TKey, TResult> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TaskCompletionSource<TResult>> pending = new();

    public async Task<TResult> RunAsync(TKey key, Func<Task<TResult>> query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var signal = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        while (true)
        {
            var current = pending.GetOrAdd(key, signal);
            if (signal == current) break;
            try { return await current.Task.WaitAsync(ct); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }

        try
        {
            var value = await query();
            pending.TryRemove(key, out _);
            signal.SetResult(value);
            return value;
        }
        catch (Exception error)
        {
            pending.TryRemove(key, out _);
            if (error is OperationCanceledException) signal.SetCanceled();
            else
            {
                signal.SetException(error);
                _ = signal.Task.Exception;
            }
            throw;
        }
    }
}
