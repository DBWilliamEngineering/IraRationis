// /*
//  * @file ResourceProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\ResourceProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static ulong _probeAllocatedAttributes;

    private static ulong _probeFreedAttributes;

    private static int _probeAllocations;

    private static int _probeFrees;

    internal static void VerifyResourceAbi(
        nint device)
    {
        var desc = new ResourceDescription
        {
            Dimension = 1,
            Alignment = ResourcePage,
            Width = ResourcePage,
            Height = 1,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = 0,
            SampleCount = 1,
            SampleQuality = 0,
            Layout = 1,
            Flags = 0
        };

        var id = ResourceId;
        var heapId = HeapId;

        var memory = NativeMemory.AlignedAlloc(
            byteCount: (nuint)ResourcePage,
            alignment: (nuint)ResourcePage);

        var view = (nint)0;
        var heap = (nint)0;
        var placed = (nint)0;
        var alias = (nint)0;
        var committed = (nint)0;

        try
        {
            var create =
                (delegate* unmanaged[Stdcall]<nint, ulong, ResourceDescription*, uint, nint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: CreateResourceAtAddressSlot);

            CheckResource(
                resultCode: create(
                    device,
                    (ulong)memory,
                    &desc,
                    0,
                    0,
                    &id,
                    &view),
                operation: "create at address");

            var address = (delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: view,
                index: 11);

            var map = (delegate* unmanaged[Stdcall]<nint, uint, nint, nint*, int>)Slot(
                value: view,
                index: 8);

            var mapped = (nint)0;

            CheckResource(
                resultCode: map(
                    view,
                    0,
                    0,
                    &mapped),
                operation: "map borrowed address");

            if (mapped != (nint)memory || address(view) != (ulong)memory)
            {
                throw new InvalidOperationException(message: "Resource identity mismatch.");
            }

            *(uint*)mapped = 0x12345678;

            ReleaseProbe(value: ref view);

            if (*(uint*)memory != 0x12345678)
            {
                throw new InvalidOperationException(message: "Borrowed memory was not preserved.");
            }

            var info = default(AllocationInfo);

            var footprint =
                (delegate* unmanaged[Stdcall]<AllocationInfo*, nint, uint, uint, ResourceDescription*, AllocationInfo*>)
                Slot(
                    value: device,
                    index: 25);

            if (footprint(
                    &info,
                    device,
                    0,
                    1,
                    &desc)
                != &info
                || info.Size != ResourcePage
                || info.Alignment != ResourcePage)
            {
                throw new InvalidOperationException(message: "Buffer footprint mismatch.");
            }

            VerifyTextureFootprints(device: device);
            VerifyLinearTextureTransfer();

            var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };

            var heapDesc = new HeapDescription
            {
                Size = ResourcePage * 2,
                Alignment = ResourcePage,
                Properties = properties,
                Flags = 0
            };

            var createHeap = (delegate* unmanaged[Stdcall]<nint, HeapDescription*, Guid*, nint*, int>)Slot(
                value: device,
                index: 28);

            CheckResource(
                resultCode: createHeap(
                    device,
                    &heapDesc,
                    &heapId,
                    &heap),
                operation: "create heap");

            var createPlaced =
                (delegate* unmanaged[Stdcall]<nint, nint, ulong, ResourceDescription*, uint, nint, Guid*, nint*, int>)
                Slot(
                    value: device,
                    index: 29);

            CheckResource(
                resultCode: createPlaced(
                    device,
                    heap,
                    ResourcePage,
                    &desc,
                    0,
                    0,
                    &id,
                    &placed),
                operation: "placed buffer");

            CheckResource(
                resultCode: createPlaced(
                    device,
                    heap,
                    ResourcePage,
                    &desc,
                    0,
                    0,
                    &id,
                    &alias),
                operation: "placed alias");

            var first = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: placed,
                index: 11))(placed);

            var second = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: alias,
                index: 11))(alias);

            ReleaseProbe(value: ref heap);

            *(uint*)first = 0xA1B2C3D4;

            if (first != second || *(uint*)second != 0xA1B2C3D4)
            {
                throw new InvalidOperationException(message: "Heap alias or ownership mismatch.");
            }

            var createCommitted =
                (delegate* unmanaged[Stdcall]<nint, GraphicsHeapProperties*, uint, ResourceDescription*, uint, nint,
                    Guid*, nint
                    *, int>)Slot(
                    value: device,
                    index: 27);

            CheckResource(
                resultCode: createCommitted(
                    device,
                    &properties,
                    0,
                    &desc,
                    0,
                    0,
                    &id,
                    &committed),
                operation: "committed buffer");

            var committedAddress = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: committed,
                index: 11))(committed);

            if (committedAddress == 0 || committedAddress % ResourcePage != 0 || *(uint*)committedAddress != 0)
            {
                throw new InvalidOperationException(
                    message: "Committed buffer alignment or initial contents mismatch.");
            }

            VerifyResourceAllocatorHooks(
                device: device,
                description: desc,
                properties: properties,
                id: id);

            var pool = (nuint)0;

            var register = (delegate* unmanaged[Stdcall]<nint, ulong, uint, nuint*, int>)Slot(
                value: device,
                index: 74);

            var unregister = (delegate* unmanaged[Stdcall]<nint, nuint, int>)Slot(
                value: device,
                index: 75);

            CheckResource(
                resultCode: register(
                    device,
                    (ulong)memory,
                    1,
                    &pool),
                operation: "register pool");

            CheckResource(
                resultCode: unregister(
                    device,
                    pool),
                operation: "unregister pool");

            if (unregister(
                    device,
                    pool)
                >= 0)
            {
                throw new InvalidOperationException(message: "Invalid pool handle accepted.");
            }
        }
        finally
        {
            ReleaseProbe(value: ref view);

            ReleaseProbe(value: ref placed);

            ReleaseProbe(value: ref alias);

            ReleaseProbe(value: ref heap);

            ReleaseProbe(value: ref committed);

            NativeMemory.AlignedFree(ptr: memory);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void* ProbeAllocateResource(
        nuint size,
        ulong attributes)
    {
        _probeAllocatedAttributes = attributes;

        try
        {
            var memory = NativeMemory.AlignedAlloc(
                byteCount: size,
                alignment: (nuint)ResourcePage);

            if (memory != null)
            {
                *(byte*)memory = 0xFF;

                _probeAllocations++;
            }

            return memory;
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ProbeFreeResource(
        void* memory,
        ulong attributes)
    {
        _probeFreedAttributes = attributes;

        _probeFrees++;

        NativeMemory.AlignedFree(ptr: memory);
    }

    private static void VerifyResourceAllocatorHooks(
        nint device,
        ResourceDescription description,
        GraphicsHeapProperties properties,
        Guid id)
    {
        var previous = _resourceAllocator;
        var resource = (nint)0;

        _probeAllocations = 0;

        _probeFrees = 0;

        _probeAllocatedAttributes = 0;

        _probeFreedAttributes = 0;

        try
        {
            _resourceAllocator = static () => (
                (nint)(delegate* unmanaged[Stdcall]<nuint, ulong, void*>)&ProbeAllocateResource,
                (nint)(delegate* unmanaged[Stdcall]<void*, ulong, void>)&ProbeFreeResource);

            var create =
                (delegate* unmanaged[Stdcall]<nint, GraphicsHeapProperties*, uint, ResourceDescription*, uint, nint,
                    Guid*, nint
                    *, int>)Slot(
                    value: device,
                    index: 27);

            CheckResource(
                resultCode: create(
                    device,
                    &properties,
                    0,
                    &description,
                    0,
                    0,
                    &id,
                    &resource),
                operation: "hook-backed committed buffer");

            var address = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: resource,
                index: 11))(resource);

            if (address == 0
                || *(byte*)address != 0
                || _probeAllocations != 1
                || _probeAllocatedAttributes != 0x30804000UL)
            {
                throw new InvalidOperationException(
                    message: "Resource allocator hook or zero-initialization mismatch.");
            }

            if (ResourceAllocationAttributes(
                    size: 0x1FE0000,
                    alignment: ResourcePage,
                    heapKind: 1)
                != 0x30808000UL)
            {
                throw new InvalidOperationException(message: "Large graphics allocation attributes mismatch.");
            }

            // Release uses the captured owner, even if the provider has changed.
            _resourceAllocator = previous;

            ReleaseProbe(value: ref resource);

            if (_probeFrees != 1 || _probeFreedAttributes != _probeAllocatedAttributes)
            {
                throw new InvalidOperationException(message: "Resource deallocation owner or attributes mismatch.");
            }
        }
        finally
        {
            _resourceAllocator = previous;

            ReleaseProbe(value: ref resource);
        }
    }

    private static void VerifyTextureFootprints(
        nint device)
    {
        var description = new ResourceDescription
        {
            Dimension = 3,
            Width = 3840,
            Height = 2160,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = 28,
            SampleCount = 1,
            Flags = 0x300005
        };

        CheckTextureSize(
            description: description,
            expectedSize: 0x1FE0000,
            expectedAlignment: 65536);

        var info = default(AllocationInfo);

        var footprint =
            (delegate* unmanaged[Stdcall]<AllocationInfo*, nint, uint, uint, ResourceDescription*, AllocationInfo*>)
            Slot(
                value: device,
                index: 25);

        if (footprint(
                &info,
                device,
                0,
                1,
                &description)
            != &info
            || info.Size != 0x1FE0000
            || info.Alignment != 65536)
        {
            throw new InvalidOperationException(message: "4K render-target allocation ABI mismatch.");
        }

        description.Width = 64;

        description.Height = 64;

        description.Layout = 1;

        CheckTextureSize(
            description: description,
            expectedSize: 16384,
            expectedAlignment: 256);

        description.Layout = 0;

        description.Flags = 0;

        CheckTextureSize(
            description: description,
            expectedSize: 16384,
            expectedAlignment: 4096);

        description.Width = 256;

        description.Height = 256;

        description.Format = 98;

        description.Layout = 0x10A;

        CheckTextureSize(
            description: description,
            expectedSize: 65536,
            expectedAlignment: 65536);

        description.Width = 128;

        description.Height = 128;

        description.Format = 28;

        description.MipLevels = 8;

        CheckTextureSize(
            description: description,
            expectedSize: 131072,
            expectedAlignment: 65536);

        description.MipLevels = 1;

        description.Format = 45;

        description.Layout = 0;

        description.Flags = 2;

        CheckTextureSize(
            description: description,
            expectedSize: 131072,
            expectedAlignment: 65536);

        description.Format = 28;

        description.Flags = 1;

        description.SampleCount = 4;

        CheckTextureSize(
            description: description,
            expectedSize: 262144,
            expectedAlignment: 65536);

        description.SampleCount = 1;

        description.Width = 16385;

        if (TextureFootprintCalculator.TryCalculate(
                description: description,
                size: out var _,
                alignment: out var _))
        {
            throw new InvalidOperationException(message: "Out-of-range texture extent accepted.");
        }

        description.Width = 64;

        description.Height = 64;

        description.Layout = 1;

        description.Format = 0;

        if (TextureFootprintCalculator.TryCalculate(
                description: description,
                size: out var _,
                alignment: out var _))
        {
            throw new InvalidOperationException(message: "Unknown texture format accepted.");
        }

        description.Format = 28;

        description.Alignment = 3;

        if (TextureFootprintCalculator.TryCalculate(
                description: description,
                size: out var _,
                alignment: out var _))
        {
            throw new InvalidOperationException(message: "Invalid texture alignment accepted.");
        }

        description.Alignment = 0;

        var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };
        var id = ResourceId;
        var texture = (nint)0;

        var create =
            (delegate* unmanaged[Stdcall]<nint, GraphicsHeapProperties*, uint, ResourceDescription*, uint, nint, Guid*,
                nint*,
                int>)Slot(
                value: device,
                index: 27);

        try
        {
            CheckResource(
                resultCode: create(
                    device,
                    &properties,
                    0,
                    &description,
                    0,
                    0,
                    &id,
                    &texture),
                operation: "committed texture CPU backing");

            var address = ((delegate* unmanaged[Stdcall]<nint, ulong>)Slot(
                value: texture,
                index: 11))(texture);

            if (address == 0 || address % 256 != 0 || *(byte*)(address + 16383) != 0)
            {
                throw new InvalidOperationException(message: "Texture backing alignment or extent mismatch.");
            }
        }
        finally
        {
            ReleaseProbe(value: ref texture);
        }
    }

    private static void CheckTextureSize(
        ResourceDescription description,
        ulong expectedSize,
        ulong expectedAlignment)
    {
        if (!TextureFootprintCalculator.TryCalculate(
                description: description,
                size: out var size,
                alignment: out var alignment)
            || size != expectedSize
            || alignment != expectedAlignment)
        {
            throw new InvalidOperationException(
                message:
                $"Texture footprint mismatch: expected {expectedSize}/{expectedAlignment}, got {size}/{alignment}.");
        }
    }

    private static void ReleaseProbe(
        ref nint value)
    {
        if (value != 0)
        {
            _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                value: value,
                index: 2))(value);

            value = 0;
        }
    }

    private static void CheckResource(
        int resultCode,
        string operation)
    {
        if (resultCode < 0)
        {
            throw new InvalidOperationException(message: $"Resource probe {operation}: 0x{resultCode:X8}.");
        }
    }
}
