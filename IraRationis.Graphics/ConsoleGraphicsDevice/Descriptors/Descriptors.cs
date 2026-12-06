// /*
//  * @file Descriptors.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Descriptors\Descriptors.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint DescriptorTag = 0x44585249; // IRXD: runtime-private token, not AMD hardware encoding.

    private const uint ConstantTag = 0x43585249; // IRXC

    private const int DescriptorRecordLimit = 1_000_000;

    private const ulong DescriptorByteLimit = 1UL << 30;

    private static nint _descriptorHeapTable;

    internal static readonly Guid DescriptorHeapId = new(g: "8efb471d-616c-4f49-90f7-127bb763fa51");

    private static readonly Lock DescriptorGate = new();

    private static readonly Dictionary<string, ulong> DescriptorKeys = new(comparer: StringComparer.Ordinal);

    private static readonly Dictionary<ulong, DescriptorMetadata> DescriptorRecords = new();

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "VirtualQuery"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nuint QueryDescriptorMemory(
        nint address,
        DescriptorMemoryInformation* information,
        nuint length);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "ReadProcessMemory"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int ReadDescriptorMemory(
        nint process,
        nint address,
        void* output,
        nuint size,
        nuint* read);

    private static uint DescriptorStride(
        uint kind)
    {
        return kind switch
        {
            0 => 32,
            1 => 16,
            2 or 3 => 128,
            var _ => 0
        };
    }

    private static bool IsDescriptorHeap(
        nint value)
    {
        return value != 0
            && LiveObjects.TryGetValue(
                key: value,
                value: out var table)
            && table == _descriptorHeapTable;
    }

    private static bool DescriptorRange(
        ulong address,
        ulong size,
        bool writable)
    {
        if (size == 0 || address == 0 || address > (ulong)nint.MaxValue || size > (ulong)nint.MaxValue - address)
        {
            return false;
        }

        var end = address + size;

        while (address < end)
        {
            var info = default(DescriptorMemoryInformation);

            if (QueryDescriptorMemory(
                    address: (nint)address,
                    information: &info,
                    length: (nuint)sizeof(DescriptorMemoryInformation))
                == 0
                || info.State != 0x1000
                || (info.Protect & 0x100) != 0)
            {
                return false;
            }

            var protection = info.Protect & 0xff;

            if (writable
                    ? protection is not (4 or 8)
                    : protection is not (2 or 4 or 8 or 0x20 or 0x40 or 0x80))
            {
                return false;
            }

            var next = info.BaseAddress + (ulong)info.RegionSize;

            if (next <= address)
            {
                return false;
            }

            address = next;
        }

        return true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateDescriptorHeap(
        nint self,
        DescriptorHeapDescription* description,
        Guid* iid,
        nint* output)
    {
        if (output != null)
        {
            *output = 0;
        }

        if (description == null || DescriptorStride(kind: description->Kind) == 0)
        {
            return InvalidArgument;
        }

        if (iid == null
            || (*iid != DescriptorHeapId
                && *iid != UnknownId
                && *iid != ObjectId
                && *iid != ChildId
                && *iid != PageableId))
        {
            return NoInterface;
        }

        var size = (ulong)DescriptorStride(kind: description->Kind)
            * Math.Max(
                val1: description->Count,
                val2: 1U);

        if (size > DescriptorByteLimit)
        {
            return OutOfMemory;
        }

        if (output == null)
        {
            return 1;
        }

        nint owned = 0;

        DescriptorHeapObject* heap = null;

        try
        {
            // Upstream infers extended placement by exact size. ReadProcessMemory avoids an
            // unchecked read past a legacy description; the hint is not proof of ABI version.
            var placement = default(DescriptorPlacement);

            nuint read = 0;

            var placed = _newer
                && ReadDescriptorMemory(
                    process: -1,
                    address: (nint)(description + 1),
                    output: &placement,
                    size: (nuint)sizeof(DescriptorPlacement),
                    read: &read)
                != 0
                && read == (nuint)sizeof(DescriptorPlacement)
                && placement.Address != 0
                && placement.Size == size;

            switch (placed)
            {
                case true when placement.Address % DescriptorStride(kind: description->Kind) != 0
                    || !DescriptorRange(
                        address: placement.Address,
                        size: size,
                        writable: true):

                    return InvalidArgument;

                case false:

                {
                    owned = AllocateBacking(
                        size: size,
                        alignment: 64);

                    if (owned == 0)
                    {
                        return OutOfMemory;
                    }

                    break;
                }
            }

            heap = (DescriptorHeapObject*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(DescriptorHeapObject));

            heap->Header.Table = _descriptorHeapTable;
            heap->Header.References = 1;
            heap->Description = *description;

            heap->Start = placed
                ? placement.Address
                : (ulong)owned;

            heap->OwnedMemory = owned;

            LiveObjects[key: (nint)heap] = _descriptorHeapTable;

            *output = (nint)heap;

            Console.WriteLine(
                value: $"[graphics] Descriptor heap: "
                + $"type={description->Kind}, "
                + $"count={description->Count}, "
                + $"stride={DescriptorStride(kind: description->Kind)}, {(placed ? "borrowed" : "owned")} CPU backing.");

            return 0;
        }
        catch (OutOfMemoryException)
        {
            NativeMemory.Free(ptr: heap);

            NativeMemory.AlignedFree(ptr: (void*)owned);

            return OutOfMemory;
        }
    }

    private static void ReleaseDescriptorHeap(
        nint value)
    {
        NativeMemory.AlignedFree(ptr: (void*)((DescriptorHeapObject*)value)->OwnedMemory);

        foreach (var key in ResourcePrivateData.Keys)
        {
            if (key.Item1 == value)
            {
                _ = ResourcePrivateData.TryRemove(
                    key: key,
                    value: out var _);
            }
        }

        _ = LiveObjects.TryRemove(
            key: value,
            value: out var _);

        NativeMemory.Free(ptr: (void*)value);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void DescribeDescriptorHeap(
        nint self,
        DescriptorHeapDescription* output)
    {
        if (output != null)
        {
            *output = ((DescriptorHeapObject*)self)->Description;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static ulong DescriptorHeapStart(
        nint self)
    {
        return ((DescriptorHeapObject*)self)->Start;
    }

    private static void ValidateDescriptorRange(
        ulong address,
        ulong size,
        bool writable)
    {
        if (!DescriptorRange(
                address: address,
                size: size,
                writable: writable))
        {
            Environment.FailFast(message: "[graphics] Invalid descriptor memory range.");
        }
    }

    private static long DescriptorResourceGeneration(
        nint resource)
    {
        if (resource == 0)
        {
            return 0;
        }

        if (!IsResource(value: resource))
        {
            Environment.FailFast(message: "[graphics] Descriptor references an unknown resource object.");
        }

        return ((ResourceObject*)resource)->Generation;
    }

    // Tokens survive raw byte copies. Non-CBV metadata is interned for the process lifetime.
    // The generation prevents recycled COM addresses from resolving to a different resource.
    // Nothing here emits a native AMD descriptor or a Windows GPU descriptor.
    private static void RecordDescriptor(
        uint kind,
        uint heapKind,
        ulong handle,
        nint resource,
        nint counter,
        uint* description,
        int words,
        uint* extra = null,
        int extraWords = 0)
    {
        if (handle == 0)
        {
            return;
        }

        var stride = DescriptorStride(kind: heapKind);

        ValidateDescriptorRange(
            address: handle,
            size: stride,
            writable: true);

        var generation = DescriptorResourceGeneration(resource: resource);
        var counterGeneration = DescriptorResourceGeneration(resource: counter);

        var bytes = description == null
            ? null
            : new ReadOnlySpan<byte>(
                pointer: description,
                length: words * sizeof(uint)).ToArray();

        var more = extra == null
            ? null
            : new ReadOnlySpan<byte>(
                pointer: extra,
                length: extraWords * sizeof(uint)).ToArray();

        var key =
            $"{kind}:{resource:X}:{generation}:{counter:X}:{counterGeneration}:{(bytes == null ? "-" : Convert.ToHexString(inArray: bytes))}:{(more == null ? "-" : Convert.ToHexString(inArray: more))}";

        lock (DescriptorGate)
        {
            if (!DescriptorKeys.TryGetValue(
                    key: key,
                    value: out var id))
            {
                if (DescriptorRecords.Count >= DescriptorRecordLimit)
                {
                    Environment.FailFast(
                        message:
                        "[graphics] CPU descriptor metadata limit reached; GPU descriptor lifetime management is not implemented.");
                }

                id = (ulong)DescriptorRecords.Count + 1;

                DescriptorRecords.Add(
                    key: id,
                    value: new DescriptorMetadata(
                        Kind: kind,
                        Resource: resource,
                        ResourceGeneration: generation,
                        Counter: counter,
                        CounterGeneration: counterGeneration,
                        Description: bytes,
                        Extra: more));

                DescriptorKeys.Add(
                    key: key,
                    value: id);
            }

            NativeMemory.Clear(
                ptr: (void*)handle,
                byteCount: stride);

            Unsafe.WriteUnaligned(
                destination: (void*)handle,
                value: new DescriptorToken { Tag = DescriptorTag, Kind = kind, Id = id });
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateCbv(
        nint self,
        uint* description,
        ulong handle)
    {
        if (description == null || handle == 0)
        {
            return;
        }

        ValidateDescriptorRange(
            address: handle,
            size: 32,
            writable: true);

        NativeMemory.Clear(
            ptr: (void*)handle,
            byteCount: 32);

        Unsafe.WriteUnaligned(
            destination: (void*)handle,
            value: new ConstantDescriptor
            {
                Tag = ConstantTag,
                Address = description[0] | ((ulong)description[1] << 32),
                Size = description[2]
            });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateSrv(
        nint self,
        nint resource,
        uint* description,
        ulong handle)
    {
        RecordDescriptor(
            kind: 18,
            heapKind: 0,
            handle: handle,
            resource: resource,
            counter: 0,
            description: description,
            words: 10);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateUav(
        nint self,
        nint resource,
        nint counter,
        uint* description,
        ulong handle)
    {
        RecordDescriptor(
            kind: 19,
            heapKind: 0,
            handle: handle,
            resource: resource,
            counter: counter,
            description: description,
            words: 10);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateRtv(
        nint self,
        nint resource,
        uint* description,
        ulong handle)
    {
        RecordDescriptor(
            kind: 20,
            heapKind: 2,
            handle: handle,
            resource: resource,
            counter: 0,
            description: description,
            words: 6);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateDsv(
        nint self,
        nint resource,
        uint* description,
        ulong handle)
    {
        RecordDescriptor(
            kind: 21,
            heapKind: 3,
            handle: handle,
            resource: resource,
            counter: 0,
            description: description,
            words: 6);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateSampler(
        nint self,
        uint* description,
        ulong handle)
    {
        if (description != null)
        {
            RecordDescriptor(
                kind: 22,
                heapKind: 1,
                handle: handle,
                resource: 0,
                counter: 0,
                description: description,
                words: 13);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreateSamplerX(
        nint self,
        uint* description,
        ulong handle)
    {
        if (description != null)
        {
            RecordDescriptor(
                kind: 61,
                heapKind: 1,
                handle: handle,
                resource: 0,
                counter: 0,
                description: description,
                words: 27);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreatePlacedSrv(
        nint self,
        uint* resource,
        uint* description,
        ulong handle)
    {
        if (resource != null && description != null)
        {
            RecordDescriptor(
                kind: 70,
                heapKind: 0,
                handle: handle,
                resource: 0,
                counter: 0,
                description: description,
                words: 16,
                extra: resource,
                extraWords: 14);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CreatePlacedUav(
        nint self,
        uint* resource,
        uint* description,
        ulong handle)
    {
        if (resource != null && description != null)
        {
            RecordDescriptor(
                kind: 71,
                heapKind: 0,
                handle: handle,
                resource: 0,
                counter: 0,
                description: description,
                words: 16,
                extra: resource,
                extraWords: 14);
        }
    }

    private static void CopyDescriptorBytes(
        ulong destination,
        ulong source,
        ulong length)
    {
        switch (length)
        {
            case 0:

                return;

            case > DescriptorByteLimit:

                Environment.FailFast(message: "[graphics] Descriptor copy exceeds the supported size.");

                break;
        }

        ValidateDescriptorRange(
            address: source,
            size: length,
            writable: false);

        ValidateDescriptorRange(
            address: destination,
            size: length,
            writable: true);

        new ReadOnlySpan<byte>(
            pointer: (void*)source,
            length: (int)length).CopyTo(
            destination: new Span<byte>(
                pointer: (void*)destination,
                length: (int)length));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyDescriptorsSimple(
        nint self,
        uint count,
        ulong destination,
        ulong source,
        uint kind)
    {
        var stride = DescriptorStride(kind: kind);

        if (stride == 0)
        {
            Environment.FailFast(message: "[graphics] Invalid descriptor copy type.");
        }

        CopyDescriptorBytes(
            destination: destination,
            source: source,
            length: (ulong)stride * count);
    }

    private static ulong DescriptorTotal(
        uint ranges,
        uint* sizes)
    {
        ulong count = 0;

        for (var index = 0U; index < ranges; index++)
        {
            count += sizes == null
                ? 1U
                : sizes[index];
        }

        return count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void CopyDescriptors(
        nint self,
        uint destinationRanges,
        ulong* destinations,
        uint* destinationSizes,
        uint sourceRanges,
        ulong* sources,
        uint* sourceSizes,
        uint kind)
    {
        var stride = DescriptorStride(kind: kind);

        if (stride == 0 || destinations == null || sources == null || destinationRanges > 65536 || sourceRanges > 65536)
        {
            Environment.FailFast(message: "[graphics] Invalid descriptor range copy.");
        }

        var count = DescriptorTotal(
            ranges: sourceRanges,
            sizes: sourceSizes);

        if (count
            != DescriptorTotal(
                ranges: destinationRanges,
                sizes: destinationSizes)
            || count > DescriptorByteLimit / stride)
        {
            Environment.FailFast(message: "[graphics] Descriptor range counts differ or exceed the supported size.");
        }

        if (count == 0)
        {
            return;
        }

        // Snapshot all sources before writing any destinations, including overlapping ranges.
        var length = count * stride;
        var scratch = NativeMemory.Alloc(byteCount: (nuint)length);

        try
        {
            var offset = 0UL;

            for (var index = 0U; index < sourceRanges; index++)
            {
                var bytes = (ulong)(sourceSizes == null
                        ? 1U
                        : sourceSizes[index])
                    * stride;

                CopyDescriptorBytes(
                    destination: (ulong)scratch + offset,
                    source: sources[index],
                    length: bytes);

                offset += bytes;
            }

            offset = 0;

            for (var index = 0U; index < destinationRanges; index++)
            {
                var bytes = (ulong)(destinationSizes == null
                        ? 1U
                        : destinationSizes[index])
                    * stride;

                CopyDescriptorBytes(
                    destination: destinations[index],
                    source: (ulong)scratch + offset,
                    length: bytes);

                offset += bytes;
            }
        }
        finally
        {
            NativeMemory.Free(ptr: scratch);
        }
    }

    private static void RegisterDescriptorMethods(
        nint* device)
    {
        if (sizeof(DescriptorHeapDescription) != 16
            || sizeof(DescriptorPlacement) != 16
            || sizeof(DescriptorToken) != 16
            || sizeof(DescriptorMemoryInformation) != 48)
        {
            Environment.FailFast(message: "Descriptor ABI structure size mismatch.");
        }

        device[14] =
            (nint)(delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, Guid*, nint*, int>)
            &CreateDescriptorHeap;

        device[17] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, ulong, void>)&CreateCbv;

        device[18] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint*, ulong, void>)&CreateSrv;

        device[19] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, uint*, ulong, void>)&CreateUav;

        device[20] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint*, ulong, void>)&CreateRtv;

        device[21] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint*, ulong, void>)&CreateDsv;

        device[22] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, ulong, void>)&CreateSampler;

        device[23] =
            (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong*, uint*, uint, ulong*, uint*, uint, void>)
            &CopyDescriptors;

        device[24] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, ulong, uint, void>)&CopyDescriptorsSimple;

        device[61] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, ulong, void>)&CreateSamplerX;

        device[70] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, uint*, ulong, void>)&CreatePlacedSrv;

        device[71] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, uint*, ulong, void>)&CreatePlacedUav;

        var heap = ChildTable(size: 24);

        heap[8] = (nint)(delegate* unmanaged[Stdcall]<nint, DescriptorHeapDescription*, void>)&DescribeDescriptorHeap;

        heap[9] = (nint)(delegate* unmanaged[Stdcall]<nint, ulong>)&DescriptorHeapStart;

        heap[10] = heap[9];

        _descriptorHeapTable = (nint)heap;
    }
}
