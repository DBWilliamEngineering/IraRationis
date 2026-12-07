// /*
//  * @file AsyncQueueScheduling.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\AsyncQueueScheduling.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string AsyncQueueSchedulingVariable = "IRX_ASYNC_QUEUE_SCHEDULING";

    private const string AsyncQueueSchedulingEnabledValue = "1";

    private const int MaximumAsyncQueues = 64;

    private const int MaximumAsyncQueueJobs = 4096;

    private const int MaximumAsyncLists = 8192;

    private const int QueueIdleMilliseconds = 5000;

    private const int QueueLeaseTimeoutMilliseconds = 60000;

    private static readonly bool AsyncQueueSchedulingEnabled =
        Environment.GetEnvironmentVariable(variable: AsyncQueueSchedulingVariable) is null
            or AsyncQueueSchedulingEnabledValue;

    private static readonly object QueueScheduleGate = new();

    private static readonly Dictionary<nint, AsyncQueueLane> QueueLanes = new();

    private static readonly Dictionary<nint, int> QueueObjectLeases = new();

    private static int _queuedLists;

    private static long _queuedSubmissions;

    [ThreadStatic] private static AsyncQueueLane? _activeQueueLane;

    // Gate is held only during admission and retirement, never across native
    // queue work, a CPU command-memory wait, a host fence, or a presentation.
    private static void EnqueueQueueWorkLocked(
        nint queue,
        Action action)
    {
        if (!QueueLanes.TryGetValue(
                key: queue,
                value: out var lane))
        {
            if (QueueLanes.Count >= MaximumAsyncQueues)
            {
                Environment.FailFast(message: "[graphics] Async queue lane budget exhausted.");
            }

            _ = Retain(value: queue);
            lane = new AsyncQueueLane(guestQueue: queue);

            QueueLanes.Add(
                key: queue,
                value: lane);

            var workerLane = lane;

            var thread = new Thread(start: () => RunAsyncQueueLane(lane: workerLane))
            {
                IsBackground = true,
                Name = $"IRX GPU queue 0x{queue:X}"
            };

            thread.Start();
        }

        if (lane.Work.Count >= MaximumAsyncQueueJobs)
        {
            Environment.FailFast(message: "[graphics] Async queue work budget exhausted.");
        }

        lane.Work.Enqueue(item: action);

        if (!lane.Running && lane.Work.Count == 1)
        {
            lane.Ready.Set();
        }
    }

    private static void RunAsyncQueueLane(
        AsyncQueueLane lane)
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
                    if (lane.Ready.WaitOne(millisecondsTimeout: QueueIdleMilliseconds))
                    {
                        continue;
                    }

                    lock (QueueScheduleGate)
                    {
                        // Admission and removal share the gate. A late arrival
                        // cannot enqueue work on a retired or disposed lane.
                        if (lane.Work.Count == 0)
                        {
                            _ = QueueLanes.Remove(key: lane.GuestQueue);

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
            Environment.FailFast(
                message: $"[graphics] Async queue 0x{lane.GuestQueue:X} failed: {exception.Message}",
                exception: exception);
        }
        finally
        {
            _activeQueueLane = null;
            lane.Ready.Dispose();
            _ = Drop(value: lane.GuestQueue);
        }
    }

    private static void SetAsyncQueueMemoryWait(
        ulong address,
        nint list,
        int segment,
        ulong reference,
        uint comparison,
        int bytes)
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
            snapshot = new List<string>(capacity: QueueLanes.Count + 1)
            {
                $"[graphics] IRX-QUEUE-STATE async={AsyncQueueSchedulingEnabled}; lanes={QueueLanes.Count}; "
                + $"leasedObjects={QueueObjectLeases.Count}; queuedLists={_queuedLists}."
            };

            foreach (var lane in QueueLanes.Values)
            {
                snapshot.Add(
                    item:
                    $"[graphics] IRX-QUEUE-LANE guest=0x{lane.GuestQueue:X}; host=0x{Host(value: lane.GuestQueue):X}; running={lane.Running}; "
                    + $"pending={lane.Work.Count}; completed={lane.Completed}; waitAddress=0x{lane.WaitAddress:X}; "
                    + $"list=0x{lane.WaitList:X}; segment={lane.WaitSegment}; bytes={lane.WaitBytes}; "
                    + $"comparison={lane.WaitComparison}; reference=0x{lane.WaitReference:X}.");
            }
        }

        foreach (var line in snapshot)
        {
            Console.Error.WriteLine(value: line);
        }
    }

    private static void AddQueueLease(
        nint value)
    {
        QueueObjectLeases[key: value] = QueueObjectLeases.GetValueOrDefault(key: value) + 1;
    }

    private static void RemoveQueueLease(
        nint value)
    {
        var remaining = QueueObjectLeases[key: value] - 1;

        if (remaining == 0)
        {
            _ = QueueObjectLeases.Remove(key: value);
        }
        else
        {
            QueueObjectLeases[key: value] = remaining;
        }
    }

    private static void AwaitQueuedObject(
        nint value)
    {
        var started = Stopwatch.GetTimestamp();
        var blocked = false;
        var timedOut = false;

        lock (QueueScheduleGate)
        {
            while (QueueObjectLeases.ContainsKey(key: value))
            {
                blocked = true;

                var remaining = QueueLeaseTimeoutMilliseconds
                    - (int)Stopwatch.GetElapsedTime(startingTimestamp: started)
                        .TotalMilliseconds;

                if (remaining <= 0)
                {
                    timedOut = true;

                    break;
                }

                _ = Monitor.Wait(
                    obj: QueueScheduleGate,
                    millisecondsTimeout: remaining);
            }
        }

        if (timedOut)
        {
            // Never emit diagnostic output while holding the scheduling gate.
            ReportAsyncQueueState();
            ReportBufferPublicationMetrics();
            ReportCompletedQueueRetirement();

            Environment.FailFast(
                message: $"[graphics] Async queue object 0x{value:X} did not retire. Reset refused.");
        }

        if (blocked)
        {
            RecordQueueLeaseDelay(
                value: value,
                started: started);
        }
    }

    private static void EnqueueQueueSubmission(
        nint queue,
        uint count,
        nint* lists)
    {
        if (!IsQueue(value: queue) || lists == null || count == 0 || count > MaximumAsyncLists)
        {
            Environment.FailFast(message: "[graphics] Invalid async command submission.");
        }

        if (DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
        {
            EnqueueDetachedRecordingBatch(
                queue: queue,
                count: count,
                lists: lists);

            return;
        }

        // The caller's list pointer array may be stack memory. Copy it before
        // returning to the guest and retain the closed list/allocator ownership.
        var snapshot = new ReadOnlySpan<nint>(
            pointer: lists,
            length: checked((int)count)).ToArray();

        var allocators = new nint[snapshot.Length];
        var unique = new HashSet<nint>();

        lock (QueueScheduleGate)
        {
            if (snapshot.Length > MaximumAsyncLists - _queuedLists)
            {
                Environment.FailFast(message: "[graphics] Async command list budget exhausted.");
            }

            for (var index = 0; index < snapshot.Length; index++)
            {
                var list = snapshot[index];

                if (!IsList(value: list)
                    || *(int*)(list + ListClosed) == 0
                    || *(uint*)(list + 0x10) != *(uint*)(queue + 0x10)
                    || QueueObjectLeases.ContainsKey(key: list)
                    || !unique.Add(item: list))
                {
                    Environment.FailFast(
                        message: "[graphics] Async submission requires distinct, closed, idle command lists.");
                }

                var allocator = *(nint*)(list + ListAllocator);

                if (!IsAllocator(value: allocator))
                {
                    Environment.FailFast(message: "[graphics] Async command allocator unavailable.");
                }

                allocators[index] = allocator;
            }

            foreach (var list in snapshot)
            {
                _ = Retain(value: list);
                AddQueueLease(value: list);

                TraceCommandDependency(
                    kind: CommandDependencyEvent.ListAdmitted,
                    queue: Host(value: queue),
                    list: list,
                    segment: -1,
                    address: 0,
                    value: 0,
                    bytes: 0,
                    flags: 0);
            }

            foreach (var allocator in allocators)
            {
                AddQueueLease(value: allocator); // Retained by its guest list.
            }

            _queuedLists += snapshot.Length;

            EnqueueQueueWorkLocked(
                queue: queue,
                action: () => ExecuteQueuedSubmission(
                    queue: queue,
                    lists: snapshot,
                    allocators: allocators));
        }

        var observation = Interlocked.Increment(location: ref _queuedSubmissions);

        if (observation <= 4 || (observation & (observation - 1)) == 0)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-ASYNC-QUEUE admitted={observation}; queue=0x{queue:X}; lists={count}.");
        }
    }

    private static void ExecuteQueuedSubmission(
        nint queue,
        nint[] lists,
        nint[] allocators)
    {
        var hostQueue = Host(value: queue);

        foreach (var list in lists)
        {
            TraceCommandDependency(
                kind: CommandDependencyEvent.ListBatchStarted,
                queue: hostQueue,
                list: list,
                segment: -1,
                address: 0,
                value: 0,
                bytes: 0,
                flags: 0);
        }

        // Retire a prefix only after a fence which really covers it. The
        // currently executing list can still need its retained state and allocator.
        var retired = 0;

        void RetirePrefix(
            int end)
        {
            if (end <= retired)
            {
                return;
            }

            RetireQueuedPrefix(
                queue: hostQueue,
                lists: lists,
                allocators: allocators,
                start: retired,
                end: end);

            retired = end;
        }

        var retireCompletedPrefix = CompletedPrefixRetirementEnabled && lists.Length > 1
            ? new Action<int>(RetirePrefix)
            : null;

        var completed = false;

        fixed (nint* batch = lists)
        {
            completed = SubmitCore(
                self: queue,
                count: (uint)lists.Length,
                lists: batch,
                retireCompletedPrefix: retireCompletedPrefix);
        }

        if (!completed)
        {
            WaitForHostCompletion(queue: hostQueue);
        }

        RetirePrefix(end: lists.Length);
    }

    private static void EnqueueQueueFence(
        nint queue,
        nint fence,
        ulong value,
        int slot)
    {
        lock (QueueScheduleGate)
        {
            _ = Retain(value: fence);

            EnqueueQueueWorkLocked(
                queue: queue,
                action: () =>
                {
                    CheckHostResult(
                        resultCode: QueueFenceCore(
                            self: queue,
                            fence: fence,
                            value: value,
                            slot: slot),
                        operation: "async queue fence operation");

                    WaitForHostCompletion(queue: Host(value: queue));
                    _ = ReleaseAddressableFenceCore(self: fence);
                });
        }
    }

    private static int RunQueuedPresentation(
        nint queue,
        nint resource,
        Func<int> present)
    {
        // The ABI returns an actual HRESULT. Wait for this ordered operation,
        // not for unrelated queues. Decode/copy the guest arguments beforehand.
        var result = new TaskCompletionSource<int>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        lock (QueueScheduleGate)
        {
            if (resource != 0)
            {
                _ = Retain(value: resource);
            }

            EnqueueQueueWorkLocked(
                queue: queue,
                action: () =>
                {
                    var hr = present();
                    WaitForHostCompletion(queue: Host(value: queue));

                    if (resource != 0)
                    {
                        _ = Drop(value: resource);
                    }

                    result.SetResult(result: hr);
                });
        }

        return result
            .Task.GetAwaiter()
            .GetResult();
    }

    // Probe-only barrier. A native fence alone can overtake queued guest work.
    // Complete this FIFO item only after earlier jobs have retired their leases
    // and released their references. Never hold QueueScheduleGate while waiting.
    internal static void AwaitProbeQueueCompletion(
        nint queue)
    {
        if (!IsQueue(value: queue))
        {
            throw new ArgumentException(
                message: "Invalid probe queue.",
                paramName: nameof(queue));
        }

        if (!AsyncQueueSchedulingEnabled)
        {
            WaitForHostCompletion(queue: Host(value: queue));

            return;
        }

        var completion
            = new TaskCompletionSource<bool>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        lock (QueueScheduleGate)
        {
            EnqueueQueueWorkLocked(
                queue: queue,
                action: () =>
                {
                    WaitForHostCompletion(queue: Host(value: queue));
                    completion.SetResult(result: true);
                });
        }

        // A probe may use stack-backed memory packets. Do not unwind its stack
        // while a queued command can still access that memory.
        if (!completion.Task.Wait(millisecondsTimeout: QueueLeaseTimeoutMilliseconds))
        {
            Environment.FailFast(message: "[graphics-probe] Async queue retirement timed out.");
        }
    }

    // Real two-queue regression: enqueue the consumer first, then the producer
    // on the SAME caller thread. The wait may finish only after the real write.
    // Both final host fences must retire before the probe checks the sentinel.
    private static void VerifyAsyncQueueDependencyProbe(
        nint device)
    {
        nint consumerQueue = 0,
            producerQueue = 0,
            consumerAllocator = 0,
            producerAllocator = 0;

        nint consumerList = 0,
            producerList = 0;

        var words =
            (ulong*)NativeMemory
                .AllocZeroed(
                    elementCount: 3,
                    elementSize: sizeof(ulong));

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
                resultCode: NewQueue(
                    description: &description,
                    iid: &queueId,
                    output: &consumerQueue),
                operation: "async probe consumer queue");

            CheckHostResult(
                resultCode: NewQueue(
                    description: &description,
                    iid: &queueId,
                    output: &producerQueue),
                operation: "async probe producer queue");

            CheckHostResult(
                resultCode: createAllocator(
                    device,
                    0,
                    &allocatorId,
                    &consumerAllocator),
                operation: "async probe consumer allocator");

            CheckHostResult(
                resultCode: createAllocator(
                    device,
                    0,
                    &allocatorId,
                    &producerAllocator),
                operation: "async probe producer allocator");

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: consumerAllocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &consumerList),
                operation: "async probe consumer list");

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: producerAllocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &producerList),
                operation: "async probe producer list");

            RecordMemoryWait(
                self: consumerList,
                address: (ulong)words,
                comparison: 7,
                reference: 42,
                bytes: 8);

            RecordMemoryWrite(
                self: consumerList,
                address: (ulong)(words + 1),
                value: 99,
                bytes: 8,
                flags: 0);

            RecordMemoryWrite(
                self: producerList,
                address: (ulong)words,
                value: 42,
                bytes: 8,
                flags: 0);

            RecordMemoryWait(
                self: producerList,
                address: (ulong)(words + 1),
                comparison: 3,
                reference: 99,
                bytes: 8);

            RecordMemoryWrite(
                self: producerList,
                address: (ulong)(words + 2),
                value: 123,
                bytes: 8,
                flags: 0);

            CheckHostResult(
                resultCode: close(consumerList),
                operation: "async probe close consumer");

            CheckHostResult(
                resultCode: close(producerList),
                operation: "async probe close producer");

            EnqueueQueueSubmission(
                queue: consumerQueue,
                count: 1,
                lists: &consumerList);

            // Observe the unmet consumer before allowing its producer to enter.
            // The deadline is a probe assertion, not a production wait policy.
            var waitAddress = (ulong)words;
            var observedQueue = consumerQueue;

            var observedWait = SpinWait.SpinUntil(
                condition: () =>
                {
                    lock (QueueScheduleGate)
                    {
                        return QueueLanes
                                .TryGetValue(
                                    key: observedQueue,
                                    value: out var lane)
                            && lane.WaitAddress == waitAddress;
                    }
                },
                millisecondsTimeout: 5000);

            if (observedWait && DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
            {
                var previousHost = Host(value: consumerList);

                CheckHostResult(
                    resultCode: ResetListCore(
                        self: consumerList,
                        allocator: producerAllocator,
                        pipeline: 0),
                    operation: "reset in-flight guest list");

                if (Host(value: consumerList) == previousHost || words[0] != 0 || words[1] != 0)
                {
                    throw new InvalidOperationException(
                        message: "In-flight recording was not detached or wait was bypassed.");
                }

                RecordMemoryWrite(
                    self: consumerList,
                    address: (ulong)words,
                    value: 42,
                    bytes: 8,
                    flags: 0);

                RecordMemoryWait(
                    self: consumerList,
                    address: (ulong)(words + 1),
                    comparison: 3,
                    reference: 99,
                    bytes: 8);

                RecordMemoryWrite(
                    self: consumerList,
                    address: (ulong)(words + 2),
                    value: 123,
                    bytes: 8,
                    flags: 0);

                CheckHostResult(
                    resultCode: close(consumerList),
                    operation: "close reused guest list");

                EnqueueQueueSubmission(
                    queue: producerQueue,
                    count: 1,
                    lists: &consumerList);
            }
            else
            {
                EnqueueQueueSubmission(
                    queue: producerQueue,
                    count: 1,
                    lists: &producerList);
            }

            AwaitQueuedObject(value: consumerList);
            AwaitQueuedObject(value: producerList);

            if (!observedWait || words[0] != 42 || words[1] != 99 || words[2] != 123)
            {
                throw new InvalidOperationException(message: "Async queue dependency publication contract failed.");
            }

            Console.WriteLine(value: "[graphics-probe] IRX-ASYNC-QUEUE consumer-before-producer publication passed.");
            Console.WriteLine(value: "[graphics-probe] IRX-ASYNC-QUEUE bidirectional dependency chain passed.");

            VerifyCompletedQueuePrefix(
                consumerQueue: consumerQueue,
                producerQueue: producerQueue,
                consumerAllocator: consumerAllocator,
                producerAllocator: producerAllocator,
                first: consumerList,
                second: producerList,
                words: words);

            if (DetachedQueueRecordingsEnabled && AsyncQueueSchedulingEnabled)
            {
                Console.WriteLine(
                    value: "[graphics-probe] Detached recording reset and same-object two-queue reuse passed.");
            }
        }
        finally
        {
            if (consumerList != 0)
            {
                AwaitQueuedObject(value: consumerList);
                _ = Drop(value: consumerList);
            }

            if (producerList != 0)
            {
                AwaitQueuedObject(value: producerList);
                _ = Drop(value: producerList);
            }

            if (consumerAllocator != 0)
            {
                _ = Drop(value: consumerAllocator);
            }

            if (producerAllocator != 0)
            {
                _ = Drop(value: producerAllocator);
            }

            if (consumerQueue != 0)
            {
                _ = Drop(value: consumerQueue);
            }

            if (producerQueue != 0)
            {
                _ = Drop(value: producerQueue);
            }

            NativeMemory.Free(ptr: words);
        }
    }

    private sealed class AsyncQueueLane(
        nint guestQueue)
    {
        internal readonly nint GuestQueue = guestQueue;

        internal readonly AutoResetEvent Ready = new(initialState: false);

        internal readonly Queue<Action> Work = new();

        internal long Completed;

        internal bool Running;

        internal ulong WaitAddress;

        internal int WaitBytes;

        internal uint WaitComparison;

        internal nint WaitList;

        internal ulong WaitReference;

        internal int WaitSegment;
    }
}
