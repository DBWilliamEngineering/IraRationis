using IraRationis.Graphics.Queries.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    internal static void VerifyNativeQueryExecution(
        nint device,
        nint queue)
    {
        // Exercise the guest ABI, real native timestamps, segmented resolve, fence,
        // authoritative readback publication and retained recording ownership.
        var createAllocator = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)&CreateAllocator;
        var createHeap = (delegate* unmanaged[Stdcall]<nint, QueryHeapDescription*, Guid*, nint*, int>)&CreateQueryHeap;
        var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;
        var allocatorId = AllocatorId;
        var listId = HostListId;
        var heapId = QueryHeapId;
        var description = new QueryHeapDescription { Kind = TimestampHeapKind, Count = 2, Nodes = 1 };
        nint allocator = 0, list = 0, heap = 0, destination = 0;
        var submitted = false;

        try
        {
            CheckHostResult(
                resultCode: createAllocator(
                    device,
                    0,
                    &allocatorId,
                    &allocator),
                operation: "native query probe allocator");

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "native query probe list");

            CheckHostResult(
                resultCode: createHeap(
                    device,
                    &description,
                    &heapId,
                    &heap),
                operation: "native query probe heap");

            destination = CreateTransferProbeResource(description: HostBufferDescription(bytes: 4 * sizeof(ulong)));
            var words = (ulong*)((ResourceObject*)destination)->Address;

            for (var index = 0; index < 4; index++)
            {
                words[index] = ulong.MaxValue;
            }

            if (TryRecordNativeQueryResolve(
                    self: list,
                    heap: heap,
                    kind: TimestampQueryKind,
                    first: 0,
                    count: 2,
                    buffer: destination,
                    offset: sizeof(ulong)))
            {
                throw new InvalidOperationException(
                    message: "Uninitialized query resolve accepted.");
            }

            if (TryRecordNativeQuery(
                    self: list,
                    heap: heap,
                    kind: TimestampQueryKind,
                    index: 0,
                    begin: true))
            {
                throw new InvalidOperationException(
                    message: "Invalid timestamp BeginQuery accepted.");
            }

            for (var index = 0U; index < 2; index++)
            {
                if (!TryRecordNativeQuery(
                        self: list,
                        heap: heap,
                        kind: TimestampQueryKind,
                        index: index,
                        begin: false))
                {
                    throw new InvalidOperationException(
                        message: $"Timestamp EndQuery rejected: index={index}.");
                }
            }

            if (TryRecordNativeQueryResolve(
                    self: list,
                    heap: heap,
                    kind: TimestampQueryKind,
                    first: 1,
                    count: 2,
                    buffer: destination,
                    offset: sizeof(ulong)))
            {
                throw new InvalidOperationException(
                    message: "Out-of-bounds query resolve accepted.");
            }

            if (!TryRecordNativeQueryResolve(
                    self: list,
                    heap: heap,
                    kind: TimestampQueryKind,
                    first: 0,
                    count: 2,
                    buffer: destination,
                    offset: sizeof(ulong)))
            {
                throw new InvalidOperationException(
                    message: "Valid timestamp query resolve rejected.");
            }

            if (words[1] != ulong.MaxValue || words[2] != ulong.MaxValue)
            {
                throw new InvalidOperationException(message: "Query data was published before submission.");
            }

            CheckHostResult(
                resultCode: close(list),
                operation: "native query probe close");

            // Guest references may be released before execution; the recording owns both.
            _ = Drop(value: heap);
            heap = 0;
            submitted = true;

            Submit(
                self: queue,
                count: 1,
                lists: &list);

            AwaitProbeQueueCompletion(queue: queue);
            submitted = false;

            if (words[0] != ulong.MaxValue
                || words[3] != ulong.MaxValue
                || words[1] == ulong.MaxValue
                || words[2] == ulong.MaxValue
                || words[1] == 0
                || words[2] < words[1])
            {
                throw new InvalidOperationException(message: "Native timestamp values or readback guards differ.");
            }

            Console.WriteLine(
                value: "[graphics-probe] Native timestamp query, GPU fence and guarded publication passed.");
        }
        finally
        {
            if (submitted)
            {
                AwaitProbeQueueCompletion(queue: queue);
            }

            if (list != 0)
            {
                _ = Drop(value: list);
            }

            if (destination != 0)
            {
                _ = Drop(value: destination);
            }

            if (heap != 0)
            {
                _ = Drop(value: heap);
            }

            if (allocator != 0)
            {
                _ = Drop(value: allocator);
            }
        }
    }
}
