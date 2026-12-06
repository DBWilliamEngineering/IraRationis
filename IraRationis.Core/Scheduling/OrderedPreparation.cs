// /*
//  * @file OrderedPreparation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Scheduling\OrderedPreparation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Core.Scheduling;

/// <summary>
///     Bounded CPU-only preparation followed by ordered consumption on the calling thread.
///     Inputs must be immutable or exclusively owned; preparation must not submit GPU work.
///     Prepared results are managed snapshots, not borrowed pointers or GPU resource leases.
/// </summary>
public static class OrderedPreparation
{
    public static void Execute<TInput, TPrepared>(
        IReadOnlyList<TInput> inputs,
        Func<TInput, CancellationToken, TPrepared> prepare,
        Action<TPrepared> consume,
        int workerCount = 4,
        int capacity = 16,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(argument: inputs);
        ArgumentNullException.ThrowIfNull(argument: prepare);
        ArgumentNullException.ThrowIfNull(argument: consume);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: workerCount,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: workerCount,
            other: 32);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: capacity,
            other: 1);

        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: capacity,
            other: 256);

        cancellationToken.ThrowIfCancellationRequested();

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = workerCount,
            CancellationToken = cancellationToken
        };

        var total = inputs.Count;

        var results = new TPrepared[Math.Min(
            val1: total,
            val2: capacity)];

        var offset = 0;

        while (offset < total)
        {
            //TODO: Damon William -> Measure preparation and consumption separately before replacing this batch barrier with a pipeline.
            var count = Math.Min(
                val1: capacity,
                val2: total - offset);

            try
            {
                // Parallel.For joins all workers before consumption or cleanup.
                // A failed preparation window is never partially consumed.
                Parallel.For(
                    fromInclusive: 0,
                    toExclusive: count,
                    parallelOptions: options,
                    body: index =>
                    {
                        results[index] = prepare(
                            arg1: inputs[index: offset + index],
                            arg2: cancellationToken);
                    });

                for (var index = 0; index < count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    consume(obj: results[index]);
                }
            }
            finally
            {
                Array.Clear(
                    array: results,
                    index: 0,
                    length: count);
            }

            offset += count;
        }
    }
}
