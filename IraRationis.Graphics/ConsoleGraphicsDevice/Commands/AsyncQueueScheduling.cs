// SPDX-License-Identifier: GPL-3.0-or-later
// Independent FIFO guest-queue scheduling. The synchronous path remains the default.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly bool AsyncQueueSchedulingEnabled =
        Environment.GetEnvironmentVariable("IRX_ASYNC_QUEUE_SCHEDULING") == "1";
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

    private sealed class AsyncQueueLane(nint guestQueue)
    {
        internal readonly nint GuestQueue = guestQueue;
        internal readonly Queue<Action> Work = new();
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
        Monitor.PulseAll(QueueScheduleGate);
    }

    private static void RunAsyncQueueLane(AsyncQueueLane lane)
    {
        try
        {
            for (;;)
            {
                Action? work = null;

                lock (QueueScheduleGate)
                {
                    var idleStarted = Stopwatch.GetTimestamp();

                    while (lane.Work.Count == 0)
                    {
                        var remaining = QueueIdleMilliseconds - (int)Stopwatch.GetElapsedTime(idleStarted).TotalMilliseconds;

                        if (remaining <= 0)
                        {
                            break;
                        }

                        _ = Monitor.Wait(QueueScheduleGate, remaining);
                    }

                    if (lane.Work.Count == 0)
                    {
                        _ = QueueLanes.Remove(lane.GuestQueue);
                    }
                    else
                    {
                        work = lane.Work.Dequeue();
                    }
                }

                if (work is null)
                {
                    return;
                }

                work();
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast($"[graphics] Async queue 0x{lane.GuestQueue:X} failed: {exception.Message}", exception);
        }
        finally
        {
            _ = Drop(lane.GuestQueue);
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

        lock (QueueScheduleGate)
        {
            while (QueueObjectLeases.ContainsKey(value))
            {
                var remaining = QueueLeaseTimeoutMilliseconds - (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                if (remaining <= 0)
                {
                    Environment.FailFast($"[graphics] Async queue object 0x{value:X} did not retire. Reset refused.");
                }

                _ = Monitor.Wait(QueueScheduleGate, remaining);
            }
        }
    }

    private static void EnqueueQueueSubmission(nint queue, uint count, nint* lists)
    {
        if (!IsQueue(queue) || lists == null || count == 0 || count > MaximumAsyncLists)
        {
            Environment.FailFast("[graphics] Invalid async command submission.");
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
        // No early retirement. The final plain host segment must also complete
        // before guest list reset can release the deferred upload allocations.
        fixed (nint* batch = lists)
        {
            SubmitCore(queue, (uint)lists.Length, batch);
        }

        WaitForHostCompletion(Host(queue));

        lock (QueueScheduleGate)
        {
            foreach (var list in lists)
            {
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
        nint consumerQueue = 0, producerQueue = 0, consumerAllocator = 0, producerAllocator = 0;
        nint consumerList = 0, producerList = 0;
        var words = (ulong*)System.Runtime.InteropServices.NativeMemory.AllocZeroed(2, (nuint)sizeof(ulong));
        var description = new GraphicsQueueDescription { Kind = 0, Nodes = 1 };
        var queueId = QueueId;
        var allocatorId = AllocatorId;
        var listId = HostListId;
        var createAllocator = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)&CreateAllocator;
        var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;

        try
        {
            CheckHostResult(NewQueue(&description, &queueId, &consumerQueue), "async probe consumer queue");
            CheckHostResult(NewQueue(&description, &queueId, &producerQueue), "async probe producer queue");
            CheckHostResult(createAllocator(device, 0, &allocatorId, &consumerAllocator), "async probe consumer allocator");
            CheckHostResult(createAllocator(device, 0, &allocatorId, &producerAllocator), "async probe producer allocator");
            CheckHostResult(NewList(0, 0, consumerAllocator, 0, &listId, &consumerList), "async probe consumer list");
            CheckHostResult(NewList(0, 0, producerAllocator, 0, &listId, &producerList), "async probe producer list");
            RecordMemoryWait(consumerList, (ulong)words, 7, 42, 8);
            RecordMemoryWrite(consumerList, (ulong)(words + 1), 99, 8, 0);
            RecordMemoryWrite(producerList, (ulong)words, 42, 8, 0);
            CheckHostResult(close(consumerList), "async probe close consumer");
            CheckHostResult(close(producerList), "async probe close producer");
            EnqueueQueueSubmission(consumerQueue, 1, &consumerList);
            EnqueueQueueSubmission(producerQueue, 1, &producerList);
            AwaitQueuedObject(consumerList);
            AwaitQueuedObject(producerList);

            if (words[0] != 42 || words[1] != 99)
            {
                throw new InvalidOperationException("Async queue dependency publication contract failed.");
            }

            Console.WriteLine("[graphics-probe] IRX-ASYNC-QUEUE consumer-before-producer publication passed.");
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
