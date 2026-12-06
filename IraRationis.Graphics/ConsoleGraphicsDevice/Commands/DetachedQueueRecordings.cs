// SPDX-License-Identifier: GPL-3.0-or-later
// Independently authored: submission-owned recording lifetime, using the D3D12 list/allocator contract.

using System.Diagnostics;
using IraRationis.Graphics.Commands;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly bool DetachedQueueRecordingsEnabled =
        Environment.GetEnvironmentVariable("IRX_DETACH_QUEUED_LISTS") == "1";

    // Protected by QueueScheduleGate. Native list identity, not guest object identity,
    // distinguishes recordings while a guest list is reset and recorded again.
    private static readonly Dictionary<nint, QueuedRecording> QueuedRecordings = new();
    private static long _detachedRecordingResets;
    private static long _queueLeaseWaits;
    private static long _queueLeaseWaitTicks;

    private static void RecordQueueLeaseDelay(nint value, long started)
    {
        var ticks = Stopwatch.GetTimestamp() - started;
        var total = Interlocked.Add(ref _queueLeaseWaitTicks, ticks);
        var count = Interlocked.Increment(ref _queueLeaseWaits);

        if (count > 4 && (count & (count - 1)) != 0)
        {
            return;
        }

        var kind = IsAllocator(value)
            ? "allocator"
            : "list";

        var milliseconds =
            ticks * 1000.0 / Stopwatch.Frequency;

        var accumulated =
            total * 1000.0 / Stopwatch.Frequency;


        Console.Error.WriteLine($"[graphics] IRX-QUEUE-LEASE count={count}; kind={kind}; " +
                                $"lastMs={milliseconds:F3}; accumulatedMs={accumulated:F3}.");
    }

    private sealed class QueuedRecording(nint list, nint host, nint allocator, RecordedCommandState? state)
    {
        internal readonly nint List = list;
        internal readonly nint Host = host;
        internal readonly nint Allocator = allocator;
        internal readonly RecordedCommandState? State = state;
        internal bool OwnsRecording;
    }

    private static void EnqueueDetachedRecordingBatch(nint queue, uint count, nint* lists)
    {
        var recordings = new QueuedRecording[checked((int)count)];

        var unique = new HashSet<nint>();
        var hostQueue = Host(queue);

        lock (QueueScheduleGate)
        {
            if (recordings.Length > MaximumAsyncLists - _queuedLists)
            {
                Environment.FailFast("[graphics] Detached recording budget exhausted.");
            }

            // Validate the complete submission before retaining or changing any ownership.
            for (var index = 0; index < recordings.Length; index++)
            {
                var list = lists[index];

                if (!IsList(list) || *(int*)(list + ListClosed) == 0 ||
                    *(uint*)(list + 0x10) != *(uint*)(queue + 0x10))
                {
                    Environment.FailFast("[graphics] Invalid detached command list submission.");
                }

                var host = Host(list);
                var allocator = *(nint*)(list + ListAllocator);

                if (host == 0
                    || !IsAllocator(allocator)
                    || QueuedRecordings.ContainsKey(host)
                    || !unique.Add(host))
                {
                    Environment.FailFast("[graphics] Detached submission requires distinct, idle native recordings.");
                }

                _ = CommandStates.TryGetValue(list, out var state);

                recordings[index] = new QueuedRecording(list, host, allocator, state);
            }

            foreach (var recording in recordings)
            {
                _ = Retain(recording.List);

                // The guest list may switch allocators before this recording finishes.
                _ = Retain(recording.Allocator);

                AddQueueLease(recording.List);
                AddQueueLease(recording.Allocator);

                QueuedRecordings.Add(recording.Host, recording);

                TraceCommandDependency(
                    CommandDependencyEvent.ListAdmitted,
                    hostQueue,
                    recording.List,
                    -1,
                    0, 0,
                    0,
                    0);
            }

            _queuedLists += recordings.Length;

            EnqueueQueueWorkLocked(queue, () => ExecuteDetachedRecordingBatch(hostQueue, recordings));
        }

        var observation = Interlocked.Increment(ref _queuedSubmissions);

        if (observation <= 4 || (observation & (observation - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-DETACHED-QUEUE admitted={observation}; queue=0x{queue:X}; lists={count}.");
        }
    }

    // The guest must externally synchronize recording/reset/submission of the same
    // object. The worker can concurrently execute only the prior closed recording.
    // Allocator Reset still waits for leases: this is not allocator renaming.
    private static bool TryReplaceQueuedRecording(nint self, nint allocator, out int resultCode)
    {
        resultCode = 0;

        nint enhanced = 0;
        nint previousAllocator = 0;

        lock (QueueScheduleGate)
        {
            var oldHost = Host(self);

            if (!QueuedRecordings.TryGetValue(oldHost, out var recording))
            {
                return false;
            }

            if (recording.List != self || recording.OwnsRecording || *(int*)(self + ListClosed) == 0)
            {
                Environment.FailFast("[graphics] Detached recording identity invariant violated.");
            }

            // Creation is not a fence wait. Do not mutate the old recording unless
            // allocation succeeds; its host object remains valid on failure.
            var id = HostListId;

            nint replacement = 0;

            var device = (nint)_host;

            resultCode = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)
                Slot(device, HostCreateCommandListSlot))(device, 0, NativeExecutionKind(*(uint*)(self + 0x10)),
                Host(allocator), 0, &id, &replacement);

            if (resultCode < 0 || replacement == 0)
            {
                if (replacement != 0)
                {
                    _ = HostRelease(replacement);
                }

                if (resultCode >= 0)
                {
                    resultCode = unchecked((int)0x80004005);
                }

                return true;
            }

            _ = CommandStates.TryRemove(self, out var state);

            if (!ReferenceEquals(state, recording.State))
            {
                Environment.FailFast("[graphics] Detached recording state changed after submission.");
            }

            // Transfer ownership of the old host list and state to the flight.
            // It already owns independent guest-list and allocator references.
            recording.OwnsRecording = true;

            enhanced = *(nint*)(self + ListEnhancedHost);

            *(nint*)(self + ListEnhancedHost) = 0;

            previousAllocator = *(nint*)(self + ListAllocator);

            _ = Retain(allocator);

            *(nint*)(self + ListAllocator) = allocator;
            *(nint*)(self + ListHost) = replacement;
            *(int*)(self + ListClosed) = 0;
        }

        if (enhanced != 0)
        {
            _ = HostRelease(enhanced);
        }

        _ = Drop(previousAllocator);
        var resets = Interlocked.Increment(ref _detachedRecordingResets);
        if (resets <= 4 || (resets & (resets - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-DETACHED-QUEUE nonblocking list resets={resets}.");
        }

        return true;
    }

    private static void ExecuteDetachedRecordingBatch(nint queue, QueuedRecording[] recordings)
    {
        foreach (var recording in recordings)
        {
            TraceCommandDependency(CommandDependencyEvent.ListBatchStarted, queue, recording.List, -1, 0, 0, 0, 0);
        }

        // Batch adjacent plain native lists; the segmented path retains all of its
        // existing ordered preparation, publication and completion boundaries.
        var hosts = recordings.Length <= 128
            ? stackalloc nint[recordings.Length]
            : new nint[recordings.Length];

        var index = 0;
        var completed = false;

        while (index < recordings.Length)
        {
            var recording = recordings[index];

            if (recording.State is { MemoryBoundaries.Count: > 0 } state)
            {
                completed = SubmitCapturedCommandMemory(queue, recording.List, recording.Host, state);
                index++;
                continue;
            }

            var first = index;

            do
            {
                hosts[index - first] = recordings[index].Host;

                index++;

            }
            while (index < recordings.Length && recordings[index].State
                       is not
                       {
                           MemoryBoundaries.Count: > 0
                       }
                   );

            fixed (nint* batch = hosts)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(queue, HostExecuteCommandListsSlot))
                    (queue, (uint)(index - first), batch);
            }

            completed = false;

            for (var plain = first; plain < index; plain++)
            {
                if (recordings[plain].State?.AttachmentWrites is not { Count: > 0 } writes)
                {
                    continue;
                }

                if (!completed)
                {
                    WaitForHostCompletion(queue);
                    completed = true;
                }

                var nextWrite = 0;

                MarkSubmittedAttachmentWrites(queue, writes, 0, ref nextWrite);
            }
        }

        if (!completed)
        {
            WaitForHostCompletion(queue);
        }

        lock (QueueScheduleGate)
        {
            foreach (var recording in recordings)
            {
                if (!QueuedRecordings.Remove(recording.Host))
                {
                    Environment.FailFast("[graphics] Detached recording retirement lost ownership.");
                }

                TraceCommandDependency(
                    CommandDependencyEvent.ListRetired,
                    queue,
                    recording.List,
                    -1,
                    0, 0,
                    0,
                    0);

                RemoveQueueLease(recording.List);
                RemoveQueueLease(recording.Allocator);
            }

            _queuedLists -= recordings.Length;

            Monitor.PulseAll(QueueScheduleGate);
        }

        // Removal and reset share the gate. If reset transferred ownership, no
        // guest object references these old host views or state. Otherwise the
        // guest retains its closed recording for a later reset or submission.
        foreach (var recording in recordings)
        {
            if (recording.OwnsRecording)
            {
                if (recording.State is { } state)
                {
                    ReleaseRecordedCommandState(state, true);
                }

                _ = HostRelease(recording.Host);
            }

            _ = Drop(recording.Allocator);
            _ = Drop(recording.List);
        }
    }
}
