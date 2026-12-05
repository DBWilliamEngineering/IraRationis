// SPDX-License-Identifier: GPL-3.0-or-later
// Wake hints for actual scalar memory publications. A hint never satisfies a guest wait.

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CommandMemoryWakeBuckets = 256;
    private const int CommandMemoryPollMilliseconds = 1;
    private static readonly CommandMemoryWakeBucket[] MemoryWakeBuckets = CreateCommandMemoryWakeBuckets();

    private sealed class CommandMemoryWakeBucket
    {
        internal readonly object Gate = new();
        internal long Version;
        internal int Waiters;
    }

    private static CommandMemoryWakeBucket[] CreateCommandMemoryWakeBuckets()
    {
        var buckets = new CommandMemoryWakeBucket[CommandMemoryWakeBuckets];

        for (var index = 0; index < buckets.Length; index++)
        {
            buckets[index] = new CommandMemoryWakeBucket();
        }

        return buckets;
    }

    private static CommandMemoryWakeBucket GetCommandMemoryWakeBucket(ulong address)
    {
        // Aligned 32-bit and 64-bit words that overlap share one bucket.
        var word = address >> 3;
        var index = (int)((word ^ (word >> 8) ^ (word >> 16) ^ (word >> 32)) & (CommandMemoryWakeBuckets - 1));

        return MemoryWakeBuckets[index];
    }

    private static void WakeCommandMemoryWaiters(ulong address)
    {
        var bucket = GetCommandMemoryWakeBucket(address);

        // Version advances even without registered waiters, closing the race
        // between the consumer's real memory read and its eventual sleep.
        Interlocked.Increment(ref bucket.Version);

        lock (bucket.Gate)
        {
            if (bucket.Waiters != 0)
            {
                Monitor.PulseAll(bucket.Gate);
            }
        }
    }

    private static void WaitForCommandMemoryPublication(CommandMemoryWakeBucket bucket, long observed)
    {
        lock (bucket.Gate)
        {
            if (Volatile.Read(ref bucket.Version) != observed)
            {
                return;
            }

            bucket.Waiters++;

            try
            {
                // Direct guest stores and fence mirror updates may bypass the
                // publisher. Polling remains bounded for those producers.
                _ = Monitor.Wait(bucket.Gate, CommandMemoryPollMilliseconds);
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
        var bucket = GetCommandMemoryWakeBucket(address);

        if (!ReferenceEquals(bucket, GetCommandMemoryWakeBucket(address + 4)))
        {
            throw new InvalidOperationException("Command memory overlapping word wake contract failed.");
        }

        var before = Volatile.Read(ref bucket.Version);
        WakeCommandMemoryWaiters(address + 4);

        if (Volatile.Read(ref bucket.Version) != before + 1)
        {
            throw new InvalidOperationException("Command memory publication version contract failed.");
        }

        // A notification arriving before the consumer sleeps must not be lost.
        WaitForCommandMemoryPublication(bucket, before);
    }
}
