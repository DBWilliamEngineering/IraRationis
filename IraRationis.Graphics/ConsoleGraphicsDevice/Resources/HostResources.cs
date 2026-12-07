// /*
//  * @file HostResources.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\HostResources.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file HostResources.cs
 * @description Creates, retains, transitions, and releases the host resources used by console graphics commands.
 * @author Damon William
 * @date 2026-11-25
 * @details Enforces resource budgets and keeps allocation separate from backing ownership and synchronization.
 */

using System.Globalization;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int HostCreateCommittedResourceSlot = 27;

    private const int HostResourceBarrierSlot = 26;

    private const int HostCreateCommandListSlot = 12;

    private const int HostCloseCommandListSlot = 9;

    private const int HostCopyBufferRegionSlot = 15;

    private const int HostExecuteCommandListsSlot = 10;

    private const int HostMapResourceSlot = 8;

    private const int HostUnmapResourceSlot = 9;

    private const uint PrimaryNodeMask = 1;

    private const uint HostTextureResourceFlags
        = TextureGpuWriteFlags | (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE;

    //TODO: Damon William -> Replace the fixed budget with measured DXGI headroom after alias coherence and fence-safe eviction exist.
    internal const uint CopyDestination = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST;

    internal const uint CopySource = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE;

    internal const uint GenericRead = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ;

    private static readonly ulong HostResourceBudget = ReadHostBudgetMiB(
        setting: "IRX_HOST_RESOURCE_BUDGET_MIB",
        fallback: 512,
        maximum: 16384);

    private static readonly ulong MaximumHostResourceBytes = Math.Min(
        val1: HostResourceBudget,
        val2: ReadHostBudgetMiB(
            setting: "IRX_HOST_MAX_RESOURCE_MIB",
            fallback: 256,
            maximum: 4096));

    private static long _hostBudgetRefusals;

    private static readonly Lock HostResourceGate = new();

    private static ulong _hostResourceBytes;

    private static ulong ReadHostBudgetMiB(
        string setting,
        ulong fallback,
        ulong maximum)
    {
        var text = Environment.GetEnvironmentVariable(variable: setting);

        if (string.IsNullOrWhiteSpace(value: text))
        {
            return fallback << 20;
        }

        if (!ulong.TryParse(
                s: text,
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out var value)
            || value == 0
            || value > maximum)
        {
            throw new InvalidOperationException(message: $"{setting} must be an integer from 1 to {maximum} MiB.");
        }

        Console.Error.WriteLine(value: $"[graphics] {setting}={value} MiB (explicit logical allocation cap).");

        return value << 20;
    }

    internal static ResourceDescription HostBufferDescription(
        ulong bytes)
    {
        return new ResourceDescription
        {
            Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER,
            Width = bytes,
            Height = 1,
            DepthOrArraySize = 1,
            MipLevels = 1,
            SampleCount = 1,
            Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR
        };
    }

    internal static int CreateHostResource(
        ResourceDescription description,
        uint heapKind,
        uint state,
        nint* output)
    {
        // PC heap properties and resource description have the same sizes, but console swizzles/flags do not.
        var properties =
            new GraphicsHeapProperties
                { Kind = heapKind, CreationNodes = PrimaryNodeMask, VisibleNodes = PrimaryNodeMask };

        var iid = ResourceId;
        var device = (nint)_host;

        *output = 0;

        return ((delegate* unmanaged[Stdcall]<nint, GraphicsHeapProperties*, uint, ResourceDescription*, uint, void*,
            Guid*,
            nint*, int>)Slot(
            value: device,
            index: HostCreateCommittedResourceSlot))(
            device,
            &properties,
            0,
            &description,
            state,
            null,
            &iid,
            output);
    }

    // A real DEFAULT-heap allocation. The console address and CPU backing remain authoritative.
    // No implicit upload, state transition, or alias coherence is promised by allocation alone.
    private static int MaterializeHostResource(
        nint value,
        out nint host)
    {
        host = 0;

        lock (HostResourceGate)
        {
            if (_host == null || !IsResource(value: value))
            {
                return InvalidArgument;
            }

            var resource = (ResourceObject*)value;

            if (resource->HostResource != 0)
            {
                host = resource->HostResource;

                return 0;
            }

            var description = resource->Description;

            if (!ResourceFootprint(
                    description: description,
                    info: out var footprint)
                || footprint.Size == 0)
            {
                return NotImplemented;
            }

            if (description.Dimension == (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER)
            {
                description = HostBufferDescription(bytes: description.Width);

                // Buffer UAV access is the only supported host flag for this initial path.
                description.Flags = resource->Description.Flags
                    & (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            }
            else
            {
                if (description.Dimension is < (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE1D
                        or > (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D
                    || (description.SampleCount != 1 && !MultisampleColorPolicy.IsSource(description: description)))
                {
                    return NotImplemented;
                }

                description.Format = HostTextureViewFormats.BackingFormat(guest: description);
                description.Alignment = 0;

                description.Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_UNKNOWN;
                description.Flags &= HostTextureResourceFlags;
            }

            var hostCharge = footprint.Size;

            if (description.SampleCount > 1
                && !TryGetHostMultisampleCharge(
                    description: description,
                    bytes: out hostCharge))
            {
                return NotImplemented;
            }

            if (hostCharge > MaximumHostResourceBytes
                || _hostResourceBytes > HostResourceBudget
                || hostCharge > HostResourceBudget - _hostResourceBytes)
            {
                var count = Interlocked.Increment(location: ref _hostBudgetRefusals);

                if (count <= 4 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-HOST-BUDGET #{count}: charge={hostCharge}; "
                        + $"used={_hostResourceBytes}; cap={HostResourceBudget}; singleCap={MaximumHostResourceBytes}.");
                }

                return NotImplemented;
            }

            nint created = 0;

            var resultCode = CreateHostResource(
                description: description,
                heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                state: (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON,
                output: &created);

            if (resultCode < 0 || created == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] IRX-HOST-ALLOCATION-REFUSED hr=0x{resultCode:X8}; "
                    + $"guestFormat={resource->Description.Format}; hostFormat={description.Format}; "
                    + $"dimension={description.Dimension}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
                    + $"mips={description.MipLevels}; samples={description.SampleCount}; quality={description.SampleQuality}; "
                    + $"guestFlags=0x{resource->Description.Flags:X}; hostFlags=0x{description.Flags:X}; layout={description.Layout}.");

                return resultCode < 0
                    ? resultCode
                    : NotImplemented;
            }

            ReserveGpuWritableBacking(
                resource: resource,
                bytes: footprint.Size);

            resource->HostResource = created;
            resource->HostCharge = hostCharge;

            _hostResourceBytes += hostCharge;

            TraceTextureBacking(resource: resource);

            host = created;

            return 0;
        }
    }

    private static void RetainBoundTarget(
        RecordedCommandState state,
        ulong handle,
        uint kind)
    {
        if (handle == 0)
        {
            return;
        }

        DescriptorToken token = default;

        nuint transferred = 0;

        if (ReadProcessMemory(
                process: -1,
                address: (void*)(nuint)handle,
                buffer: &token,
                size: (nuint)sizeof(DescriptorToken),
                transferred: &transferred)
            == 0
            || transferred != (nuint)sizeof(DescriptorToken)
            || token.Tag != DescriptorTag
            || token.Kind != kind)
        {
            return;
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out record);
        }

        if (record == null
            || !IsResource(value: record.Resource)
            || ((ResourceObject*)record.Resource)->Generation != record.ResourceGeneration)
        {
            return;
        }

        state.RetainObject(value: record.Resource);

        TraceTextureTargetBinding(resource: (ResourceObject*)record.Resource);
    }

    private static void ReleaseHostResource(
        ResourceObject* resource)
    {
        lock (HostResourceGate)
        {
            if (resource->HostResource == 0)
            {
                return;
            }

            _ = HostRelease(value: resource->HostResource);
            RetireTextureGpuReservation(generation: resource->Generation);

            _hostResourceBytes -= resource->HostCharge;

            resource->HostResource = 0;
            resource->HostCharge = 0;
        }
    }

    internal static void CheckHostResult(
        int resultCode,
        string operation)
    {
        if (resultCode < 0)
        {
            throw new InvalidOperationException(message: $"{operation}: 0x{resultCode:X8}");
        }
    }

    internal static void TransitionHostResource(
        nint list,
        nint resource,
        uint before,
        uint after,
        uint subresource = uint.MaxValue)
    {
        var barrier = new HostTransition
        {
            Resource = resource,
            Subresource = subresource,
            Before = before,
            After = after
        };

        ((delegate* unmanaged[Stdcall]<nint, uint, HostTransition*, void>)Slot(
            value: list,
            index: HostResourceBarrierSlot))(
            list,
            1,
            &barrier);
    }

    // Test uses a real guest resource, DEFAULT memory, an upload heap and a readback heap.
    // It is intentionally separate from guest execution until VUM synchronization is implemented.
    internal static void VerifyHostResourceAbi(
        nint device,
        nint queue,
        nint allocator)
    {
        const int roundTripBytes = 4096;
        const int patternStride = 17;
        const int patternSeed = 3;
        const int probeTextureExtent = 64;
        const uint commonState = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;

        var data =
            NativeMemory.AlignedAlloc(
                byteCount: (nuint)ResourcePage,
                alignment: (nuint)ResourcePage);

        nint guest = 0, texture = 0, upload = 0, readback = 0, list = 0;

        var description = HostBufferDescription(bytes: roundTripBytes);
        var iid = ResourceId;
        var listId = HostListId;
        var hostDevice = (nint)_host;
        var hostQueue = Host(value: queue);

        try
        {
            for (var index = 0; index < roundTripBytes; index++)
            {
                ((byte*)data)[index] = (byte)(index * patternStride + patternSeed);
            }

            var create =
                (delegate* unmanaged[Stdcall]<nint, ulong, ResourceDescription*, uint, nint, Guid*, nint*, int>)Slot(
                    value: device,
                    index: CreateResourceAtAddressSlot);

            CheckHostResult(
                resultCode: create(
                    device,
                    (ulong)data,
                    &description,
                    0,
                    0,
                    &iid,
                    &guest),
                operation: "Guest buffer");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: guest,
                    host: out var local),
                operation: "DEFAULT resource");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: guest,
                    host: out var again),
                operation: "Repeated materialization");

            if (local == 0 || local != again || ((ResourceObject*)guest)->Address != (ulong)data)
            {
                throw new InvalidOperationException(message: "Host resource identity or guest address changed.");
            }

            var textureDescription = new ResourceDescription
            {
                Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D,
                Width = probeTextureExtent,
                Height = probeTextureExtent,
                DepthOrArraySize = 1,
                MipLevels = 1,
                Format = HostTextureViewFormats.Rgba8Unorm,
                SampleCount = 1,
                Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
            };

            CheckHostResult(
                resultCode: create(
                    device,
                    (ulong)data,
                    &textureDescription,
                    0,
                    0,
                    &iid,
                    &texture),
                operation: "Guest texture");

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: texture,
                    host: out var hostTexture),
                operation: "DEFAULT texture allocation");

            if (hostTexture == 0)
            {
                throw new InvalidOperationException(message: "Host texture is null.");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    state: GenericRead,
                    output: &upload),
                operation: "UPLOAD resource");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: (uint)D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    state: CopyDestination,
                    output: &readback),
                operation: "READBACK resource");

            var noRead = default(HostRange);

            void* mapped = null;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                    value: upload,
                    index: HostMapResourceSlot))(
                    upload,
                    0,
                    &noRead,
                    &mapped),
                operation: "Map upload");

            new ReadOnlySpan<byte>(
                pointer: data,
                length: roundTripBytes).CopyTo(
                destination: new Span<byte>(
                    pointer: mapped,
                    length: roundTripBytes));

            var written = new HostRange { End = roundTripBytes };

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: upload,
                index: HostUnmapResourceSlot))(
                upload,
                0,
                &written);

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint, nint, Guid*, nint*, int>)Slot(
                    value: hostDevice,
                    index: HostCreateCommandListSlot))(
                    hostDevice,
                    0,
                    (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    Host(value: allocator),
                    0,
                    &listId,
                    &list),
                operation: "Host copy list");

            var copy = (delegate* unmanaged[Stdcall]<nint, nint, ulong, nint, ulong, ulong, void>)Slot(
                value: list,
                index: HostCopyBufferRegionSlot);

            TransitionHostResource(
                list: list,
                resource: local,
                before: commonState,
                after: CopyDestination);

            copy(
                list,
                local,
                0,
                upload,
                0,
                roundTripBytes);

            TransitionHostResource(
                list: list,
                resource: local,
                before: CopyDestination,
                after: CopySource);

            copy(
                list,
                readback,
                0,
                local,
                0,
                roundTripBytes);

            TransitionHostResource(
                list: list,
                resource: local,
                before: CopySource,
                after: commonState);

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, int>)Slot(
                    value: list,
                    index: HostCloseCommandListSlot))(list),
                operation: "Close host copy list");

            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, void>)Slot(
                value: hostQueue,
                index: HostExecuteCommandListsSlot))(
                hostQueue,
                1,
                &list);

            WaitForHostCompletion(queue: hostQueue);

            mapped = null;

            var read = new HostRange { End = roundTripBytes };

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                    value: readback,
                    index: HostMapResourceSlot))(
                    readback,
                    0,
                    &read,
                    &mapped),
                operation: "Map readback");

            var same = new ReadOnlySpan<byte>(
                pointer: mapped,
                length: roundTripBytes).SequenceEqual(
                other: new ReadOnlySpan<byte>(
                    pointer: data,
                    length: roundTripBytes));

            ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: HostUnmapResourceSlot))(
                readback,
                0,
                &noRead);

            if (!same)
            {
                throw new InvalidOperationException(message: "GPU resource round-trip bytes differ.");
            }

            Console.WriteLine(
                value:
                $"[graphics-probe] DEFAULT/UPLOAD/READBACK GPU resource round trip passed ({roundTripBytes} bytes).");

            VerifyVersionedUpload(
                device: hostDevice,
                queue: hostQueue,
                allocator: Host(value: allocator),
                target: local,
                upload: upload,
                readback: readback,
                initial: new ReadOnlySpan<byte>(
                    pointer: data,
                    length: roundTripBytes));

            VerifyHostTextureTransfers(queue: hostQueue);

            VerifyHostTextureTransfers(
                queue: hostQueue,
                deferUpload: true);

            VerifyConsoleLinearTextureTransfer(queue: hostQueue);
            VerifyRetiredPrivateTextureUpload(queue: hostQueue);
            VerifyTextureUploadBatch(queue: hostQueue);
            VerifyGpuTextureCopy(queue: hostQueue);

            VerifyWorkbenchProbe(
                identity: "VerifyGpuTextureMipCopy",
                verify: () => VerifyGpuTextureMipCopy(
                    queue: hostQueue,
                    allocator: allocator));

            VerifyMultisampleResolve(
                queue: hostQueue,
                allocator: allocator);

            VerifyWorkbenchProbe(
                identity: "VerifyMeshStencilDispatchGpu",
                verify: () => VerifyMeshStencilDispatchGpu(queue: hostQueue));

            VerifySparseColorPassGpu(
                queue: hostQueue,
                allocator: allocator);

            VerifyWorkbenchProbe(
                identity: "VerifyDecorationAtlasGpu",
                verify: () => VerifyDecorationAtlasGpu(queue: hostQueue));

            VerifyWorkbenchProbe(
                identity: "VerifyDecorationMaterialGpu",
                verify: () => VerifyDecorationMaterialGpu(queue: hostQueue));

            VerifyWorkbenchProbe(
                identity: "VerifyCapturedBlockEncoderGpu",
                verify: () => VerifyCapturedBlockEncoderGpu(queue: hostQueue));

            VerifyWorkbenchProbe(
                identity: "VerifyBlockMipCopyGpu",
                verify: () => VerifyBlockMipCopyGpu(
                    queue: hostQueue,
                    allocator: allocator));

            VerifyWorkbenchProbe(
                identity: "VerifyRawBufferCoalescingReplay",
                verify: () => VerifyRawBufferCoalescingReplay(
                    queue: hostQueue,
                    allocator: allocator));

            VerifyWorkbenchProbe(
                identity: "VerifyHeapCompactionReplay",
                verify: () => VerifyHeapCompactionReplay(
                    queue: hostQueue,
                    allocator: allocator));

            VerifyWorkbenchProbe(
                identity: "VerifyNativeBufferStoreReplay",
                verify: () => VerifyNativeBufferStoreReplay(
                    queue: hostQueue,
                    allocator: allocator));

            VerifyWorkbenchProbe(
                identity: "VerifySeparableFilterReplay",
                verify: () => VerifySeparableFilterReplay(
                    queue: hostQueue,
                    allocator: allocator));

            if (Environment.GetEnvironmentVariable(variable: "IRX_MANAGED_PUBLICATION") == "1")
            {
                ResidentPublicationPolicy.VerifyContracts();
            }

            VerifyStencilDilationGpu(queue: hostQueue);

            VerifyWorkbenchProbe(
                identity: "VerifyWaveMipReductionGpu",
                verify: () => VerifyWaveMipReductionGpu(queue: hostQueue));

            VerifyTiledBc3Transfer(queue: hostQueue);

            VerifyWorkbenchProbe(
                identity: "VerifyRegionSampleContracts",
                verify: () => VerifyRegionSampleContracts(queue: hostQueue));

            VerifyWorkbenchProbe(
                identity: "VerifyLightingLookupGpu",
                verify: () => VerifyLightingLookupGpu(
                    queue: hostQueue,
                    allocator: allocator));

            if (SupportsHostTextureSampling(format: HostTextureViewFormats.A8Unorm))
            {
                VerifyHostTextureTransfers(
                    queue: hostQueue,
                    deferUpload: true,
                    storageFormat: HostTextureViewFormats.A8Unorm,
                    copyFormat: HostTextureViewFormats.A8Unorm);
            }
            else
            {
                Console.WriteLine(value: "[graphics-probe] R77 A8 sample support unavailable; A8 transfer not tested.");
            }

            if (SupportsHostTextureSampling(format: (uint)DXGI_FORMAT.DXGI_FORMAT_R8_UNORM))
            {
                VerifyHostTextureTransfers(
                    queue: hostQueue,
                    deferUpload: true,
                    storageFormat: (uint)DXGI_FORMAT.DXGI_FORMAT_R8_TYPELESS,
                    copyFormat: (uint)DXGI_FORMAT.DXGI_FORMAT_R8_UNORM);
            }
            else
            {
                Console.WriteLine(
                    value: "[graphics-probe] R77 R8 sample support unavailable; typeless R8 transfer not tested.");
            }

            VerifyCurveLutGpu(queue: hostQueue);
            VerifyColorLutInputUpload(queue: hostQueue);
        }
        finally
        {
            if (list != 0)
            {
                _ = HostRelease(value: list);
            }

            if (upload != 0)
            {
                _ = HostRelease(value: upload);
            }

            if (readback != 0)
            {
                _ = HostRelease(value: readback);
            }

            if (guest != 0)
            {
                _ = Drop(value: guest);
            }

            if (texture != 0)
            {
                _ = Drop(value: texture);
            }

            NativeMemory.AlignedFree(ptr: data);
        }
    }
}
