// /*
//  * @file QueryHeapProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Queries\QueryHeapProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Queries.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    internal static void VerifyQueryHeapAbi(
        nint device)
    {
        var create = (delegate* unmanaged[Stdcall]<nint, QueryHeapDescription*, Guid*, nint*, int>)Slot(
            value: device,
            index: 39);

        var description = new QueryHeapDescription { Kind = 1, Count = 64, Nodes = 1 };
        var iid = QueryHeapId;
        var rejectedId = Guid.Empty;
        var heap = (nint)0;
        var queried = (nint)0;
        var parent = (nint)0;

        try
        {
            if (create(
                    device,
                    &description,
                    &iid,
                    &heap)
                != 0
                || !IsQueryHeap(value: heap))
            {
                throw new InvalidOperationException(message: "Query heap creation failed.");
            }

            description.Count = 0;

            var saved = ((QueryHeapObject*)heap)->Description;

            if (saved.Kind != 1 || saved.Count != 64 || saved.Nodes != 1)
            {
                throw new InvalidOperationException(message: "Query heap description ownership failed.");
            }

            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: heap,
                index: 0);

            var pageable = PageableId;

            if (query(
                    heap,
                    &pageable,
                    &queried)
                != 0
                || queried != heap)
            {
                throw new InvalidOperationException(message: "Query heap QueryInterface failed.");
            }

            var refs = Drop(value: queried);

            queried = 0;

            if (refs != 1)
            {
                throw new InvalidOperationException(message: "Query heap reference count failed.");
            }

            var getDevice = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: heap,
                index: 7);

            var deviceId = DeviceId;

            if (getDevice(
                    heap,
                    &deviceId,
                    &parent)
                != 0
                || parent != device)
            {
                throw new InvalidOperationException(message: "Query heap parent device failed.");
            }

            _ = Drop(value: parent);

            parent = 0;

            var rejected = (nint)123;

            if (create(
                    device,
                    null,
                    &iid,
                    &rejected)
                != InvalidArgument
                || rejected != 0)
            {
                throw new InvalidOperationException(message: "Query heap null description validation failed.");
            }

            rejected = 123;

            if (create(
                    device,
                    &description,
                    &rejectedId,
                    &rejected)
                != NoInterface
                || rejected != 0)
            {
                throw new InvalidOperationException(message: "Query heap IID validation failed.");
            }

            rejected = 123;

            if (create(
                    device,
                    &description,
                    &iid,
                    &rejected)
                != InvalidArgument
                || rejected != 0)
            {
                throw new InvalidOperationException(message: "Zero-count query heap validation failed.");
            }

            var address = heap;

            refs = Drop(value: heap);

            heap = 0;

            if (refs != 0 || IsQueryHeap(value: address))
            {
                throw new InvalidOperationException(message: "Query heap lifetime failed.");
            }
        }
        finally
        {
            if (parent != 0)
            {
                _ = Drop(value: parent);
            }

            if (queried != 0)
            {
                _ = Drop(value: queried);
            }

            if (heap != 0)
            {
                _ = Drop(value: heap);
            }
        }
    }
}
