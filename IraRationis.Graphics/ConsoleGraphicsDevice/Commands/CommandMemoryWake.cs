// /*
//  * @file CommandMemoryWake.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandMemoryWake.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int CommandMemoryWakeBuckets = 256;

    private const int CommandMemoryPollMilliseconds = 1;

    private static readonly CommandMemoryWakeBucket[] MemoryWakeBuckets = CreateCommandMemoryWakeBuckets();

    private static CommandMemoryWakeBucket[] CreateCommandMemoryWakeBuckets()
    {
        var buckets = new CommandMemoryWakeBucket[CommandMemoryWakeBuckets];

        for (var index = 0; index < buckets.Length; index++)
        {
            buckets[index] = new CommandMemoryWakeBucket();
        }

        return buckets;
    }

    private static CommandMemoryWakeBucket GetCommandMemoryWakeBucket(
        ulong address)
    {
        // Aligned 32-bit and 64-bit words that overlap share one bucket.
        var word = address >> 3;
        var index = (int)((word ^ (word >> 8) ^ (word >> 16) ^ (word >> 32)) & (CommandMemoryWakeBuckets - 1));

        return MemoryWakeBuckets[index];
    }

    private static void WakeCommandMemoryWaiters(
        ulong address)
    {
        var bucket = GetCommandMemoryWakeBucket(address: address);

        // Version advances even without registered waiters, closing the race
        // between the consumer's real memory read and its eventual sleep.
        Interlocked.Increment(location: ref bucket.Version);

        lock (bucket.Gate)
        {
            if (bucket.Waiters != 0)
            {
                Monitor.PulseAll(obj: bucket.Gate);
            }
        }
    }

    private static void WaitForCommandMemoryPublication(
        CommandMemoryWakeBucket bucket,
        long observed)
    {
        lock (bucket.Gate)
        {
            if (Volatile.Read(location: ref bucket.Version) != observed)
            {
                return;
            }

            bucket.Waiters++;

            try
            {
                // Direct guest stores and fence mirror updates may bypass the
                // publisher. Polling remains bounded for those producers.
                _ = Monitor.Wait(
                    obj: bucket.Gate,
                    millisecondsTimeout: CommandMemoryPollMilliseconds);
            }
            finally
            {
                bucket.Waiters--;
            }
        }
    }

    private static void VerifyCommandMemoryWakeContracts()
    {
        const ulong address = 0x12345000;
        var bucket = GetCommandMemoryWakeBucket(address: address);

        if (!ReferenceEquals(
                objA: bucket,
                objB: GetCommandMemoryWakeBucket(address: address + 4)))
        {
            throw new InvalidOperationException(message: "Command memory overlapping word wake contract failed.");
        }

        var before = Volatile.Read(location: ref bucket.Version);
        WakeCommandMemoryWaiters(address: address + 4);

        if (Volatile.Read(location: ref bucket.Version) != before + 1)
        {
            throw new InvalidOperationException(message: "Command memory publication version contract failed.");
        }

        // A notification arriving before the consumer sleeps must not be lost.
        WaitForCommandMemoryPublication(
            bucket: bucket,
            observed: before);
    }

    private sealed class CommandMemoryWakeBucket
    {
        internal readonly object Gate = new();

        internal long Version;

        internal int Waiters;
    }
}
