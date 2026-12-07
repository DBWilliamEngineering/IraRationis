// Independently authored two-queue regression for real completed-prefix retirement.

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const ulong PrefixProbeSignal = 42;

    private const ulong PrefixProbeFirstWrite = 99;

    private const ulong PrefixProbeLastWrite = 123;

    private const uint PrefixProbeGreaterOrEqual = 7;

    private const int PrefixProbeTimeoutMilliseconds = 5000;

    private const int PrefixProbeListCount = 2;

    private static void VerifyCompletedQueuePrefix(
        nint consumerQueue,
        nint producerQueue,
        nint consumerAllocator,
        nint producerAllocator,
        nint first,
        nint second,
        ulong* words)
    {
        if (!CompletedPrefixRetirementEnabled)
        {
            return;
        }

        var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;

        CheckHostResult(
            resultCode: ResetListCore(
                self: first,
                allocator: consumerAllocator,
                pipeline: 0),
            operation: "prefix probe reset first list");

        CheckHostResult(
            resultCode: ResetListCore(
                self: second,
                allocator: producerAllocator,
                pipeline: 0),
            operation: "prefix probe reset second list");

        words[0] = 0;
        words[1] = 0;
        words[2] = 0;

        RecordMemoryWrite(
            self: first,
            address: (ulong)(words + 1),
            value: PrefixProbeFirstWrite,
            bytes: sizeof(ulong),
            flags: 0);

        RecordMemoryWait(
            self: second,
            address: (ulong)words,
            comparison: PrefixProbeGreaterOrEqual,
            reference: PrefixProbeSignal,
            bytes: sizeof(ulong));

        RecordMemoryWrite(
            self: second,
            address: (ulong)(words + 2),
            value: PrefixProbeLastWrite,
            bytes: sizeof(ulong),
            flags: 0);

        CheckHostResult(
            resultCode: close(first),
            operation: "prefix probe close first list");

        CheckHostResult(
            resultCode: close(second),
            operation: "prefix probe close second list");

        var batch = stackalloc nint[PrefixProbeListCount];
        batch[0] = first;
        batch[1] = second;

        EnqueueQueueSubmission(
            queue: consumerQueue,
            count: PrefixProbeListCount,
            lists: batch);

        var firstIdentity = first;
        var secondIdentity = second;
        var address = (ulong)words;

        var released = SpinWait.SpinUntil(
            condition: () =>
            {
                lock (QueueScheduleGate)
                {
                    return QueueLanes.TryGetValue(
                            key: consumerQueue,
                            value: out var lane)
                        && lane.WaitAddress == address
                        && !QueueObjectLeases.ContainsKey(key: firstIdentity)
                        && QueueObjectLeases.ContainsKey(key: secondIdentity)
                        && !QueueObjectLeases.ContainsKey(key: consumerAllocator);
                }
            },
            millisecondsTimeout: PrefixProbeTimeoutMilliseconds);

        if (!released || words[0] != 0 || words[1] != PrefixProbeFirstWrite || words[2] != 0)
        {
            // Do not unwind or free probe backing while a worker owns it.
            Environment.FailFast(
                message: "[graphics-probe] Completed prefix did not retire independently of the blocked suffix.");
        }

        // A real reset and submission on the other queue must now supply the
        // missing producer. No test-only completion is injected by the scheduler.
        CheckHostResult(
            resultCode: ResetListCore(
                self: first,
                allocator: consumerAllocator,
                pipeline: 0),
            operation: "prefix probe reuse retired list");

        RecordMemoryWrite(
            self: first,
            address: (ulong)words,
            value: PrefixProbeSignal,
            bytes: sizeof(ulong),
            flags: 0);

        CheckHostResult(
            resultCode: close(first),
            operation: "prefix probe close producer");

        EnqueueQueueSubmission(
            queue: producerQueue,
            count: 1,
            lists: &first);

        AwaitQueuedObject(value: first);
        AwaitQueuedObject(value: second);

        if (words[0] != PrefixProbeSignal || words[1] != PrefixProbeFirstWrite || words[2] != PrefixProbeLastWrite)
        {
            throw new InvalidOperationException(message: "Completed queue-prefix publication contract failed.");
        }

        Console.WriteLine(value: "[graphics-probe] IRX-QUEUE-RETIREMENT blocked suffix and reused prefix passed.");
    }
}
