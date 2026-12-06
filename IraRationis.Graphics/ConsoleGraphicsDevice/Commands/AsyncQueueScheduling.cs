// SPDX-License-Identifier: GPL-3.0-or-later
// Independent FIFO guest-queue scheduling. Synchronous execution is an explicit comparison mode.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string AsyncQueueSchedulingVariable = "IRX_ASYNC_QUEUE_SCHEDULING";
    private const string AsyncQueueSchedulingEnabledValue = "1";
    private static readonly bool AsyncQueueSchedulingEnabled =
        Environment.GetEnvironmentVariable(AsyncQueueSchedulingVariable) is null or AsyncQueueSchedulingEnabledValue;
    private const int MaximumAsyncQueues = 64;
    private const int MaximumAsyncQueueJobs = 4096;
    private const int MaximumAsyncLists = 8192;
    private const int QueueIdleMilliseconds = 5000;
    private const int QueueLeaseTimeoutMilliseconds = 60000;
    private static readonly object QueueScheduleGate = new();
    private static readonly Dictionary<nint, AsyncQueueLane> QueueLanes = new();
    private static readonly Dictionary<nint, int> QueueObjectLeases = new();
    private static int _queuedLists;
    private static long _queuedSubmissions;
    [ThreadStatic]
    private static AsyncQueueLane? _activeQueueLane;

    private sealed class AsyncQueueLane(nint guestQueue)
    {
        internal readonly nint GuestQueue = guestQueue;
        internal readonly Queue<Action> Work = new();
        internal readonly AutoResetEvent Ready = new(false);
        internal bool Running;
        internal long Completed;
        internal ulong WaitAddress;
        internal nint WaitList;
        internal int WaitSegment;
        internal ulong WaitReference;
        internal uint WaitComparison;
        internal int WaitBytes;
    }

    // Gate is held only during admission and retirement, never across native
    // queue work, a CPU command-memory wait, a host fence, or a presentation.
    private static void EnqueueQueueWorkLocked(nint queue, Action action)
    {
        if (!QueueLanes.TryGetValue(queue, out var lane))
        {
            if (QueueLanes.Count >= MaximumAsyncQueues)
            {
                Environment.FailFast("[graphics] Async queue lane budget exhausted.");
            }

            _ = Retain(queue);
            lane = new AsyncQueueLane(queue);
            QueueLanes.Add(queue, lane);
            var workerLane = lane;
            var thread = new Thread(() => RunAsyncQueueLane(workerLane))
            {
                IsBackground = true,
                Name = $"IRX GPU queue 0x{queue:X}"
            };
            thread.Start();
        }

        if (lane.Work.Count >= MaximumAsyncQueueJobs)
        {
            Environment.FailFast("[graphics] Async queue work budget exhausted.");
        }

        lane.Work.Enqueue(action);

        if (!lane.Running && lane.Work.Count == 1)
        {
            lane.Ready.Set();
        }
    }

    private static void RunAsyncQueueLane(AsyncQueueLane lane)
    {
        _activeQueueLane = lane;

        try
        {
            for (;;)
            {
                Action? work = null;

                lock (QueueScheduleGate)
                {
                    if (lane.Work.Count != 0)
                    {
                        work = lane.Work.Dequeue();
                        lane.Running = true;
                    }
                }

                if (work is null)
                {
                    if (lane.Ready.WaitOne(QueueIdleMilliseconds))
                    {
                        continue;
                    }

                    lock (QueueScheduleGate)
                    {
                        // Admission and removal share the gate. A late arrival
                        // cannot enqueue work on a retired or disposed lane.
                        if (lane.Work.Count == 0)
                        {
                            _ = QueueLanes.Remove(lane.GuestQueue);

                            return;
                        }
                    }

                    continue;
                }

                work();

                lock (QueueScheduleGate)
                {
                    lane.Running = false;
                    lane.Completed++;
                }
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast($"[graphics] Async queue 0x{lane.GuestQueue:X} failed: {exception.Message}", exception);
        }
        finally
        {
            _activeQueueLane = null;
            lane.Ready.Dispose();
            _ = Drop(lane.GuestQueue);
        }
    }

    private static void SetAsyncQueueMemoryWait(ulong address, nint list, int segment, ulong reference,
        uint comparison, int bytes)
    {
        if (_activeQueueLane is not { } lane)
        {
            return;
        }

        lock (QueueScheduleGate)
        {
            lane.WaitAddress = address;
            lane.WaitList = list;
            lane.WaitSegment = segment;
            lane.WaitReference = reference;
            lane.WaitComparison = comparison;
            lane.WaitBytes = bytes;
        }
    }

    private static void ReportAsyncQueueState()
    {
        List<string> snapshot;

        lock (QueueScheduleGate)
        {
            snapshot = new List<string>(QueueLanes.Count + 1)
            {
                $"[graphics] IRX-QUEUE-STATE async={AsyncQueueSchedulingEnabled}; lanes={QueueLanes.Count}; " +
                $"leasedObjects={QueueObjectLeases.Count}; queuedLists={_queuedLists}."
            };

            foreach (var lane in QueueLanes.Values)
            {
                snapshot.Add($"[graphics] IRX-QUEUE-LANE guest=0x{lane.GuestQueue:X}; host=0x{Host(lane.GuestQueue):X}; running={lane.Running}; " +
                    $"pending={lane.Work.Count}; completed={lane.Completed}; waitAddress=0x{lane.WaitAddress:X}; " +
                    $"list=0x{lane.WaitList:X}; segment={lane.WaitSegment}; bytes={lane.WaitBytes}; " +
                    $"comparison={lane.WaitComparison}; reference=0x{lane.WaitReference:X}.");
            }
        }

        foreach (var line in snapshot)
        {
            Console.Error.WriteLine(line);
        }
    }

    private static void AddQueueLease(nint value)
    {
        QueueObjectLeases[value] = QueueObjectLeases.GetValueOrDefault(value) + 1;
    }

    private static void RemoveQueueLease(nint value)
    {
        var remaining = QueueObjectLeases[value] - 1;

        if (remaining == 0)
        {
            _ = QueueObjectLeases.Remove(value);
        }
        else
        {
            QueueObjectLeases[value] = remaining;
        }
    }

    private static void AwaitQueuedObject(nint value)
    {
        var started = Stopwatch.GetTimestamp();
        var blocked = false;

        lock (QueueScheduleGate)
        {
            while (QueueObjectLeases.ContainsKey(value))
            {
                blocked = true;
                var remaining = QueueLeaseTimeoutMilliseconds - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                if (remaining <= 0)
                {
                    Environment.FailFast($"[graphics] Async queue object 0x{value:X} did not retire. Reset refused.");
                }

                _ = Monitor.Wait(QueueScheduleGate, remaining);
            }
        }

        if (blocked)
        {
            RecordQueueLeaseDelay(value, started);
        }
    }

    private static void EnqueueQueueSubmission(nint queue, uint count, nint* lists)
    {
        if (!IsQueue(queue) || lists == null || count == 0 || count > MaximumAsyncLists)
        {
            Environment.FailFast("[graphics] Invalid async command submission.");
        }

        if (DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
        {
            EnqueueDetachedRecordingBatch(queue, count, lists);

            return;
        }

        // The caller's list pointer array may be stack memory. Copy it before
        // returning to the guest and retain the closed list/allocator ownership.
        var snapshot = new ReadOnlySpan<nint>(lists, checked((int)count)).ToArray();
        var allocators = new nint[snapshot.Length];
        var unique = new HashSet<nint>();

        lock (QueueScheduleGate)
        {
            if (snapshot.Length > MaximumAsyncLists - _queuedLists)
            {
                Environment.FailFast("[graphics] Async command list budget exhausted.");
            }

            for (var index = 0; index < snapshot.Length; index++)
            {
                var list = snapshot[index];

                if (!IsList(list) || *(int*)(list + ListClosed) == 0 ||
                    *(uint*)(list + 0x10) != *(uint*)(queue + 0x10) ||
                    QueueObjectLeases.ContainsKey(list) || !unique.Add(list))
                {
                    Environment.FailFast("[graphics] Async submission requires distinct, closed, idle command lists.");
                }

                var allocator = *(nint*)(list + ListAllocator);

                if (!IsAllocator(allocator))
                {
                    Environment.FailFast("[graphics] Async command allocator unavailable.");
                }

                allocators[index] = allocator;
            }

            foreach (var list in snapshot)
            {
                _ = Retain(list);
                AddQueueLease(list);
                TraceCommandDependency(CommandDependencyEvent.ListAdmitted, Host(queue), list, -1, 0, 0, 0, 0);
            }

            foreach (var allocator in allocators)
            {
                AddQueueLease(allocator); // Retained by its guest list.
            }

            _queuedLists += snapshot.Length;
            EnqueueQueueWorkLocked(queue, () => ExecuteQueuedSubmission(queue, snapshot, allocators));
        }

        var observation = Interlocked.Increment(ref _queuedSubmissions);

        if (observation <= 4 || (observation & (observation - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-ASYNC-QUEUE admitted={observation}; queue=0x{queue:X}; lists={count}.");
        }
    }

    private static void ExecuteQueuedSubmission(nint queue, nint[] lists, nint[] allocators)
    {
        var hostQueue = Host(queue);

        foreach (var list in lists)
        {
            TraceCommandDependency(CommandDependencyEvent.ListBatchStarted, hostQueue, list, -1, 0, 0, 0, 0);
        }

        // A completed tail already covers the earlier work on this host queue.
        // Otherwise, retain every guest lease through a real completion fence.
        var completed = false;

        fixed (nint* batch = lists)
        {
            completed = SubmitCore(queue, (uint)lists.Length, batch);
        }

        if (!completed)
        {
            WaitForHostCompletion(hostQueue);
        }

        lock (QueueScheduleGate)
        {
            foreach (var list in lists)
            {
                TraceCommandDependency(CommandDependencyEvent.ListRetired, hostQueue, list, -1, 0, 0, 0, 0);
                RemoveQueueLease(list);
            }

            foreach (var allocator in allocators)
            {
                RemoveQueueLease(allocator);
            }

            _queuedLists -= lists.Length;
            Monitor.PulseAll(QueueScheduleGate);
        }

        foreach (var list in lists)
        {
            _ = Drop(list);
        }
    }

    private static void EnqueueQueueFence(nint queue, nint fence, ulong value, int slot)
    {
        lock (QueueScheduleGate)
        {
            _ = Retain(fence);
            EnqueueQueueWorkLocked(queue, () =>
            {
                CheckHostResult(QueueFenceCore(queue, fence, value, slot), "async queue fence operation");
                WaitForHostCompletion(Host(queue));
                _ = ReleaseAddressableFenceCore(fence);
            });
        }
    }

    private static int RunQueuedPresentation(nint queue, nint resource, Func<int> present)
    {
        // The ABI returns an actual HRESULT. Wait for this ordered operation,
        // not for unrelated queues. Decode/copy the guest arguments beforehand.
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (QueueScheduleGate)
        {
            if (resource != 0)
            {
                _ = Retain(resource);
            }

            EnqueueQueueWorkLocked(queue, () =>
            {
                var hr = present();
                WaitForHostCompletion(Host(queue));

                if (resource != 0)
                {
                    _ = Drop(resource);
                }

                result.SetResult(hr);
            });
        }

        return result.Task.GetAwaiter().GetResult();
    }

    // Probe-only barrier. A native fence alone can overtake queued guest work.
    // Complete this FIFO item only after earlier jobs have retired their leases
    // and released their references. Never hold QueueScheduleGate while waiting.
    internal static void AwaitProbeQueueCompletion(nint queue)
    {
        if (!IsQueue(queue))
        {
            throw new ArgumentException("Invalid probe queue.", nameof(queue));
        }

        if (!AsyncQueueSchedulingEnabled)
        {
            WaitForHostCompletion(Host(queue));

            return;
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (QueueScheduleGate)
        {
            EnqueueQueueWorkLocked(queue, () =>
            {
                WaitForHostCompletion(Host(queue));
                completion.SetResult(true);
            });
        }

        // A probe may use stack-backed memory packets. Do not unwind its stack
        // while a queued command can still access that memory.
        if (!completion.Task.Wait(QueueLeaseTimeoutMilliseconds))
        {
            Environment.FailFast("[graphics-probe] Async queue retirement timed out.");
        }
    }

    // Real two-queue regression: enqueue the consumer first, then the producer
    // on the SAME caller thread. The wait may finish only after the real write.
    // Both final host fences must retire before the probe checks the sentinel.
    private static void VerifyAsyncQueueDependencyProbe(nint device)
    {
        nint consumerQueue = 0,
            producerQueue = 0,
            consumerAllocator = 0,
            producerAllocator = 0;

        nint consumerList = 0,
            producerList = 0;

        var words =
            (ulong*)System.Runtime.InteropServices.NativeMemory
                .AllocZeroed(3, (nuint)sizeof(ulong));

        var description =
            new GraphicsQueueDescription
            {
                Kind = 0,
                Nodes = 1
            };

        var queueId = QueueId;
        var allocatorId = AllocatorId;
        var listId = HostListId;

        var createAllocator =
            (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)&CreateAllocator;

        var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;

        try
        {
            CheckHostResult(
                resultCode: NewQueue(&description, &queueId, &consumerQueue),
                "async probe consumer queue");
            CheckHostResult(
                resultCode: NewQueue(&description, &queueId, &producerQueue),
                "async probe producer queue");

            CheckHostResult(
                resultCode:createAllocator(device, 0, &allocatorId, &consumerAllocator),
                "async probe consumer allocator");
            CheckHostResult(
                resultCode: createAllocator(device, 0, &allocatorId, &producerAllocator),
                "async probe producer allocator");

            CheckHostResult(
                resultCode: NewList(
                    0,
                    0, consumerAllocator,
                    0, &listId, &consumerList),
                "async probe consumer list");

            CheckHostResult(
                resultCode: NewList(
                    0,
                    0, producerAllocator,
                    0, &listId, &producerList),
                "async probe producer list");

            RecordMemoryWait(
                consumerList,
                (ulong)words,
                7,
                42,
                8);

            RecordMemoryWrite(
                self:consumerList,
                (ulong)(words + 1),
                value:99,
                8,
                0);
            RecordMemoryWrite(
                self:producerList,
                (ulong)words,
                value:42,
                8,
                0);

            RecordMemoryWait(
                self:producerList,
                (ulong)(words + 1),
                3,
                99,
                8);

            RecordMemoryWrite(producerList, (ulong)(words + 2), 123, 8, 0);

            CheckHostResult(close(consumerList), "async probe close consumer");
            CheckHostResult(close(producerList), "async probe close producer");

            EnqueueQueueSubmission(consumerQueue, 1, &consumerList);

            // Observe the unmet consumer before allowing its producer to enter.
            // The deadline is a probe assertion, not a production wait policy.
            var waitAddress = (ulong)words;
            var observedQueue = consumerQueue;

            var observedWait = SpinWait.SpinUntil(() =>
            {
                lock (QueueScheduleGate)
                {
                    return QueueLanes
                        .TryGetValue(observedQueue, out var lane)
                           && lane.WaitAddress == waitAddress;
                }
            },
            5000);

            if (observedWait && DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
            {
                var previousHost = Host(consumerList);

                CheckHostResult(ResetListCore(consumerList, producerAllocator, 0), "reset in-flight guest list");

                if (Host(consumerList) == previousHost || words[0] != 0 || words[1] != 0)
                {
                    throw new InvalidOperationException("In-flight recording was not detached or wait was bypassed.");
                }

                RecordMemoryWrite(consumerList, (ulong)words, 42, 8, 0);
                RecordMemoryWait(consumerList, (ulong)(words + 1), 3, 99, 8);
                RecordMemoryWrite(consumerList, (ulong)(words + 2), 123, 8, 0);
                CheckHostResult(close(consumerList), "close reused guest list");
                EnqueueQueueSubmission(producerQueue, 1, &consumerList);
            }
            else
            {
                EnqueueQueueSubmission(producerQueue, 1, &producerList);
            }

            AwaitQueuedObject(consumerList);
            AwaitQueuedObject(producerList);

            if (!observedWait || words[0] != 42 || words[1] != 99 || words[2] != 123)
            {
                throw new InvalidOperationException("Async queue dependency publication contract failed.");
            }

            Console.WriteLine("[graphics-probe] IRX-ASYNC-QUEUE consumer-before-producer publication passed.");
            Console.WriteLine("[graphics-probe] IRX-ASYNC-QUEUE bidirectional dependency chain passed.");

            if (DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
            {
                Console.WriteLine("[graphics-probe] Detached recording reset and same-object two-queue reuse passed.");
            }
        }
        finally
        {
            if (consumerList != 0)
            {
                AwaitQueuedObject(consumerList);
                _ = Drop(consumerList);
            }

            if (producerList != 0)
            {
                AwaitQueuedObject(producerList);
                _ = Drop(producerList);
            }

            if (consumerAllocator != 0)
            {
                _ = Drop(consumerAllocator);
            }

            if (producerAllocator != 0)
            {
                _ = Drop(producerAllocator);
            }

            if (consumerQueue != 0)
            {
                _ = Drop(consumerQueue);
            }

            if (producerQueue != 0)
            {
                _ = Drop(producerQueue);
            }

            System.Runtime.InteropServices.NativeMemory.Free(words);
        }
    }
}
