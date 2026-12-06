// /*
//  * @file DescriptorProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Descriptors\DescriptorProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    internal static void VerifyDescriptorAbi(
        nint device)
    {
        var create =
            (delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)Slot(
                value: device,
                index: 14);

        var increment = (delegate* unmanaged[Stdcall]<nint, uint, uint>)Slot(
            value: device,
            index: 15);

        var cbv = (delegate* unmanaged[Stdcall]<nint, uint*, ulong, void>)Slot(
            value: device,
            index: 17);

        var srv = (delegate* unmanaged[Stdcall]<nint, nint, uint*, ulong, void>)Slot(
            value: device,
            index: 18);

        var copy = (delegate* unmanaged[Stdcall]<nint, uint, ulong, ulong, uint, void>)Slot(
            value: device,
            index: 24);

        var ranges =
            (delegate* unmanaged[Stdcall]<nint, uint, ulong*, uint*, uint, ulong*, uint*, uint, void>)Slot(
                value: device,
                index: 23);

        var id = DescriptorHeapId;

        var description = new DescriptorProbeDescription
        {
            Description = new DescriptorHeapDescription { Kind = 0, Count = 8, Flags = 1, Nodes = 1 },
            Placement = default(DescriptorPlacement)
        };

        nint heap = 0;
        nint borrowed = 0;

        var memory = NativeMemory.AlignedAlloc(
            byteCount: 256,
            alignment: 64);

        try
        {
            if (increment(
                    device,
                    0)
                != 32
                || increment(
                    device,
                    1)
                != 16
                || increment(
                    device,
                    2)
                != 128
                || increment(
                    device,
                    3)
                != 128
                || increment(
                    device,
                    4)
                != 0)
            {
                throw new InvalidOperationException(message: "Descriptor stride mismatch.");
            }

            CheckResource(
                resultCode: create(
                    device,
                    &description.Description,
                    &id,
                    &heap),
                operation: "descriptor heap");

            var start = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: heap,
                index: 9))(heap);

            var gpu = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: heap,
                index: 10))(heap);

            var actual = default(DescriptorHeapDescription);

            ((delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, void>)Slot(
                value: heap,
                index: 8))(
                heap,
                &actual);

            if (start == 0 || gpu != start || start % 64 != 0 || actual.Count != 8 || *(ulong*)start != 0)
            {
                throw new InvalidOperationException(message: "Descriptor heap layout mismatch.");
            }

            var constant = stackalloc uint[4] { 0x1000, 1, 256, 0 };

            cbv(
                device,
                constant,
                start);

            srv(
                device,
                0,
                null,
                start + 32);

            srv(
                device,
                0,
                null,
                start + 64);

            var first = Unsafe.ReadUnaligned<ConstantDescriptor>(source: (void*)start);
            var second = Unsafe.ReadUnaligned<DescriptorToken>(source: (void*)(start + 32));
            var third = Unsafe.ReadUnaligned<DescriptorToken>(source: (void*)(start + 64));

            if (first.Tag != ConstantTag
                || first.Address != 0x100001000UL
                || first.Size != 256
                || second.Tag != DescriptorTag
                || second.Id == 0
                || second.Id != third.Id)
            {
                throw new InvalidOperationException(message: "Descriptor record mismatch.");
            }

            copy(
                device,
                2,
                start + 32,
                start,
                0);

            if (!new ReadOnlySpan<byte>(
                    pointer: (void*)start,
                    length: 32).SequenceEqual(
                    other: new ReadOnlySpan<byte>(
                        pointer: (void*)(start + 32),
                        length: 32))
                || Unsafe.ReadUnaligned<DescriptorToken>(source: (void*)(start + 64))
                    .Id
                != second.Id)
            {
                throw new InvalidOperationException(message: "Overlapping descriptor copy mismatch.");
            }

            var destination = start + 128;
            var source = stackalloc ulong[2] { start, start + 64 };
            var destinationCount = 2U;

            ranges(
                device,
                1,
                &destination,
                &destinationCount,
                2,
                source,
                null,
                0);

            if (Unsafe.ReadUnaligned<ConstantDescriptor>(source: (void*)destination)
                    .Address
                != first.Address
                || Unsafe.ReadUnaligned<DescriptorToken>(source: (void*)(destination + 32))
                    .Id
                != second.Id)
            {
                throw new InvalidOperationException(message: "Gather/scatter descriptor copy mismatch.");
            }

            if (!_newer)
            {
                return;
            }

            NativeMemory.Clear(
                ptr: memory,
                byteCount: 256);

            description.Placement = new DescriptorPlacement { Address = (ulong)memory, Size = 256 };

            CheckResource(
                resultCode: create(
                    device,
                    &description.Description,
                    &id,
                    &borrowed),
                operation: "borrowed descriptor heap");

            if (((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                    value: borrowed,
                    index: 9))(borrowed)
                != (ulong)memory)
            {
                throw new InvalidOperationException(message: "Borrowed descriptor address mismatch.");
            }

            cbv(
                device,
                constant,
                (ulong)memory);

            ReleaseProbe(value: ref borrowed);

            if (Unsafe.ReadUnaligned<ConstantDescriptor>(source: memory)
                    .Tag
                != ConstantTag)
            {
                throw new InvalidOperationException(message: "Borrowed descriptor data did not survive heap release.");
            }
        }
        finally
        {
            ReleaseProbe(value: ref borrowed);

            ReleaseProbe(value: ref heap);

            NativeMemory.AlignedFree(ptr: memory);
        }
    }
}
