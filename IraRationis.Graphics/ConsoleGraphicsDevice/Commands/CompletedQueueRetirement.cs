// Independently authored IRX completed-prefix retirement. No synthetic fence progress.

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const string CompletedPrefixRetirementVariable = "IRX_RETIRE_COMPLETED_QUEUE_PREFIX";

    private const string CompletedPrefixRetirementDisabledValue = "0";

    private const int RetiredListSegment = -1;

    private static readonly bool CompletedPrefixRetirementEnabled =
        Environment.GetEnvironmentVariable(variable: CompletedPrefixRetirementVariable)
        != CompletedPrefixRetirementDisabledValue;

    private static long _earlyRetiredQueueLists;

    // The caller's real fence covers every list in [start,end). The current
    // list and its allocator remain leased until its final work completes.
    private static void RetireQueuedPrefix(
        nint queue,
        nint[] lists,
        nint[] allocators,
        int start,
        int end)
    {
        lock (QueueScheduleGate)
        {
            for (var index = start; index < end; index++)
            {
                var list = lists[index];

                TraceRetiredQueueList(
                    queue: queue,
                    list: list);

                RemoveQueueLease(value: list);
                RemoveQueueLease(value: allocators[index]);
            }

            _queuedLists -= end - start;
            Monitor.PulseAll(obj: QueueScheduleGate);
        }

        for (var index = start; index < end; index++)
        {
            _ = Drop(value: lists[index]);
        }

        if (end < lists.Length)
        {
            _ = Interlocked.Add(
                location1: ref _earlyRetiredQueueLists,
                value: end - start);
        }
    }

    private static void RetireDetachedPrefix(
        nint queue,
        QueuedRecording[] recordings,
        int start,
        int end)
    {
        lock (QueueScheduleGate)
        {
            for (var index = start; index < end; index++)
            {
                var recording = recordings[index];

                if (!QueuedRecordings.Remove(key: recording.Host))
                {
                    Environment.FailFast(message: "[graphics] Detached recording retirement lost ownership.");
                }

                TraceRetiredQueueList(
                    queue: queue,
                    list: recording.List);

                RemoveQueueLease(value: recording.List);
                RemoveQueueLease(value: recording.Allocator);
            }

            _queuedLists -= end - start;
            Monitor.PulseAll(obj: QueueScheduleGate);
        }

        // After removal, a reset cannot transfer this recording's ownership.
        // Drop only the references that this completed flight actually owns.
        for (var index = start; index < end; index++)
        {
            var recording = recordings[index];

            if (recording.OwnsRecording)
            {
                if (recording.State is { } state)
                {
                    ReleaseRecordedCommandState(
                        state: state,
                        recycleRectangleUploads: true);
                }

                _ = HostRelease(value: recording.Host);
            }

            _ = Drop(value: recording.Allocator);
            _ = Drop(value: recording.List);
        }

        if (end < recordings.Length)
        {
            _ = Interlocked.Add(
                location1: ref _earlyRetiredQueueLists,
                value: end - start);
        }
    }

    private static void TraceRetiredQueueList(
        nint queue,
        nint list)
    {
        TraceCommandDependency(
            kind: CommandDependencyEvent.ListRetired,
            queue: queue,
            list: list,
            segment: RetiredListSegment,
            address: 0,
            value: 0,
            bytes: 0,
            flags: 0);
    }

    private static void ReportCompletedQueueRetirement()
    {
        LogPerformance(
            message: $"[performance] IRX-QUEUE-RETIREMENT enabled={CompletedPrefixRetirementEnabled}; "
            + $"earlyRetiredLists={Interlocked.Read(location: ref _earlyRetiredQueueLists)}.");
    }
}
