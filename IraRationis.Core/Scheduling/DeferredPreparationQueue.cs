// /*
//  * @file DeferredPreparationQueue.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Scheduling\DeferredPreparationQueue.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Core.Scheduling;

/// <summary>
///     Bounded, ordered preparation with overlapping CPU work. The creating thread owns
///     admission, consumption and disposal. Workers operate only on immutable or owned
///     managed snapshots; they must not submit GPU work or access borrowed native pointers.
/// </summary>
public sealed class DeferredPreparationQueue<TInput, TPrepared> : IDisposable
{
    private readonly int _capacity;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private readonly Queue<Task<TPrepared>> _pending;

    private readonly Func<TInput, CancellationToken, TPrepared> _prepare;

    private readonly CancellationTokenSource _stop = new();

    private readonly SemaphoreSlim _workers;

    private bool _disposed;

    public DeferredPreparationQueue(
        Func<TInput, CancellationToken, TPrepared> prepare,
        int workerCount = 4,
        int capacity = 16)
    {
        ArgumentNullException.ThrowIfNull(argument: prepare);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: workerCount,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: workerCount,
            other: 32);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: capacity,
            other: workerCount);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: capacity,
            other: 256);

        _prepare = prepare;

        _capacity = capacity;

        _pending = new Queue<Task<TPrepared>>(capacity: capacity);

        _workers = new SemaphoreSlim(
            initialCount: workerCount,
            maxCount: workerCount);
    }

    public int PendingCount
    {
        get
        {
            CheckUsable();

            return _pending.Count;
        }
    }

    public void Dispose()
    {
        CheckOwner();

        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _stop.Cancel();
        }
        finally
        {
            // Join all admitted work before disposing the semaphore. Preparation must
            // cooperate with cancellation. Unconsumed managed snapshots are discarded.
            while (_pending.TryDequeue(result: out var task))
            {
                try
                {
                    _ = task
                        .GetAwaiter()
                        .GetResult();
                }
                catch (Exception)
                {
                    // Observe abandoned preparation failures during shutdown only.
                }
            }

            _workers.Dispose();
            _stop.Dispose();
        }
    }

    /// <summary>False means the caller must consume work before retrying admission.</summary>
    public bool TryEnqueue(
        TInput input)
    {
        CheckUsable();

        if (_pending.Count == _capacity)
        {
            return false;
        }

        var token = _stop.Token;

        var task = Task.Run(
            function: async () =>
            {
                await _workers
                    .WaitAsync(cancellationToken: token)
                    .ConfigureAwait(continueOnCapturedContext: false);

                try
                {
                    token.ThrowIfCancellationRequested();

                    return _prepare(
                        arg1: input,
                        arg2: token);
                }
                finally
                {
                    _ = _workers.Release();
                }
            },
            cancellationToken: token);

        _pending.Enqueue(item: task);

        return true;
    }

    /// <summary>Never blocks. Later results cannot overtake the oldest admitted item.</summary>
    public bool TryTakeNext(
        out TPrepared? result)
    {
        CheckUsable();

        if (!_pending.TryPeek(result: out var task) || !task.IsCompleted)
        {
            result = default(TPrepared);

            return false;
        }

        _ = _pending.Dequeue();

        result = task
            .GetAwaiter()
            .GetResult();

        return true;
    }

    /// <summary>Waits for the oldest item, propagating its original failure.</summary>
    public TPrepared TakeNext()
    {
        CheckUsable();

        return !_pending.TryDequeue(result: out var task)
            ? throw new InvalidOperationException(message: "No deferred preparation is pending.")
            : task
                .GetAwaiter()
                .GetResult();
    }

    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "Deferred preparation is owned by its creating thread.");
        }
    }

    private void CheckUsable()
    {
        CheckOwner();

        ObjectDisposedException.ThrowIf(
            condition: _disposed,
            instance: this);
    }
}
