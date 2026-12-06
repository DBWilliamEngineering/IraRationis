// /*
//  * @file DepthStencilCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\DepthStencilCopyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyDepthStencilCopy(
        nint queue,
        nint allocator)
    {
        var description = new ResourceDescription
        {
            Dimension = 3, Width = 4, Height = 2, DepthOrArraySize = 1, MipLevels = 1,
            Format = HostTextureViewFormats.DepthStencilTypeless, SampleCount = 1, Flags = 2
        };

        var mismatch = description;
        mismatch.Width++;

        if (!CanCopyDepthStencil(
                source: description,
                destination: description)
            || CanCopyDepthStencil(
                source: description,
                destination: mismatch))
        {
            throw new InvalidOperationException(message: "Depth/stencil copy geometry contract failed.");
        }

        mismatch = description;
        mismatch.MipLevels = 2;

        if (CanCopyDepthStencil(
                source: description,
                destination: mismatch))
        {
            throw new InvalidOperationException(message: "Depth/stencil copy admitted untracked plane layout.");
        }

        var source = nint.Zero;
        var destination = nint.Zero;
        var list = nint.Zero;
        var wholeList = nint.Zero;
        var heap = nint.Zero;

        try
        {
            source = CreateTransferProbeResource(description: description);
            destination = CreateTransferProbeResource(description: description);

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: source,
                    host: out var sourceHost),
                operation: "depth copy probe source");

            RequireHostObject(
                value: sourceHost,
                name: "depth copy probe source");

            heap = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV,
                count: 1);

            var handle = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();

            var view = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };

            _host->CreateDepthStencilView(
                pResource: (ID3D12Resource*)sourceHost,
                pDesc: &view,
                DestDescriptor: handle);

            using (var producer = AcquireUtilityContext(
                       uploadBytes: 0,
                       descriptorCount: 0))
            {
                var depthWrite = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;

                TransitionHostResource(
                    list: producer.List,
                    resource: sourceHost,
                    before: 0,
                    after: depthWrite);

                var commands = (ID3D12GraphicsCommandList*)producer.List;

                commands->ClearDepthStencilView(
                    DepthStencilView: handle,
                    ClearFlags: D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL,
                    Depth: 0.375f,
                    Stencil: 93,
                    NumRects: 0,
                    pRects: null);

                TransitionHostResource(
                    list: producer.List,
                    resource: sourceHost,
                    before: depthWrite,
                    after: 0);

                producer.SubmitAndWait(queue: queue);
            }

            PublishDepthStencilPlanes(
                target: source,
                queue: queue,
                planes: 3,
                completeCoverage: true);

            var id = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &id,
                    output: &list),
                operation: "depth copy plane list");

            RequireHostObject(
                value: list,
                name: "depth copy plane list");

            if (!TryRecordDepthStencilTransfer(
                    self: list,
                    destination: (ResourceObject*)destination,
                    source: (ResourceObject*)source,
                    planes: new GpuTextureSubresourceCopy(
                        Source: 0,
                        Destination: 0))
                || HasDepthStencilCopyAuthority(
                    resource: destination,
                    queue: queue,
                    planes: 1,
                    requireProducer: true))
            {
                throw new InvalidOperationException(message: "Depth copy recording or premature publication.");
            }

            var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "depth copy plane close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            WaitForHostCompletion(queue: queue);

            if (!HasDepthStencilCopyAuthority(
                    resource: destination,
                    queue: queue,
                    planes: 1,
                    requireProducer: true)
                || HasDepthStencilCopyAuthority(
                    resource: destination,
                    queue: queue,
                    planes: 2,
                    requireProducer: true))
            {
                throw new InvalidOperationException(message: "Depth-only copy incorrectly published stencil.");
            }

            var destinationHost = ((ResourceObject*)destination)->HostResource;

            VerifyDepthStencilCopyPixels(
                queue: queue,
                resource: destinationHost,
                plane: 0);

            ReleaseProbe(value: ref list);

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: 0,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &id,
                    output: &wholeList),
                operation: "depth copy whole list");

            RequireHostObject(
                value: wholeList,
                name: "depth copy whole list");

            if (!TryRecordWholeGpuTextureCopy(
                    self: wholeList,
                    destination: destination,
                    source: source))
            {
                throw new InvalidOperationException(message: "Whole depth/stencil copy refused.");
            }

            CheckHostResult(
                resultCode: close(wholeList),
                operation: "depth copy whole close");

            SubmitWithCommandMemory(
                queue: queue,
                list: wholeList,
                hostList: Host(value: wholeList));

            WaitForHostCompletion(queue: queue);

            if (!HasDepthStencilCopyAuthority(
                    resource: destination,
                    queue: queue,
                    planes: 3,
                    requireProducer: true))
            {
                throw new InvalidOperationException(message: "Whole depth/stencil copy did not publish both planes.");
            }

            VerifyDepthStencilCopyPixels(
                queue: queue,
                resource: destinationHost,
                plane: 0);

            VerifyDepthStencilCopyPixels(
                queue: queue,
                resource: destinationHost,
                plane: 1);

            Console.WriteLine(
                value: "[graphics-probe] Explicit depth-only and whole depth/stencil copy GPU readback passed.");
        }
        finally
        {
            ReleaseProbe(value: ref wholeList);
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref destination);
            ReleaseProbe(value: ref source);
            ReleaseHostObject(value: heap);
        }
    }

    private static void VerifyDepthStencilCopyPixels(
        nint queue,
        nint resource,
        uint plane)
    {
        var description = ((ID3D12Resource*)resource)->GetDesc();
        var footprint = default(D3D12_PLACED_SUBRESOURCE_FOOTPRINT);
        var rowBytes = 0UL;
        var bytes = 0UL;
        uint rows = 0;

        _host->GetCopyableFootprints(
            pResourceDesc: &description,
            FirstSubresource: plane,
            NumSubresources: 1,
            BaseOffset: 0,
            pLayouts: &footprint,
            pNumRows: &rows,
            pRowSizeInBytes: &rowBytes,
            pTotalBytes: &bytes);

        var elementBytes = plane == 0
            ? sizeof(float)
            : sizeof(byte);

        if (bytes is 0 or > 65536
            || rows != 2
            || rowBytes != (ulong)(4 * elementBytes)
            || footprint.Offset != 0
            || footprint.Footprint.RowPitch < rowBytes
            || footprint.Footprint.RowPitch + rowBytes > bytes)
        {
            throw new InvalidOperationException(message: "Depth/stencil copy readback footprint invalid.");
        }

        var readback = nint.Zero;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "depth copy readback");

            RequireHostObject(
                value: readback,
                name: "depth copy readback");

            using var utility = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: utility.List,
                resource: resource,
                before: 0,
                after: CopySource,
                subresource: plane);

            CopyEntityMaskProbePlane(
                commands: (ID3D12GraphicsCommandList*)utility.List,
                resource: resource,
                plane: plane,
                readback: readback,
                footprint: footprint);

            TransitionHostResource(
                list: utility.List,
                resource: resource,
                before: CopySource,
                after: 0,
                subresource: plane);

            utility.SubmitAndWait(queue: queue);
            var native = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = (nuint)bytes };
            void* mapped = null;

            CheckHostResult(
                resultCode: native->Map(
                    Subresource: 0,
                    pReadRange: &range,
                    ppData: &mapped),
                operation: "depth copy readback map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "Depth copy readback mapping unavailable.");
                }

                for (var row = 0U; row < rows; row++)
                {
                    var pixels = (byte*)mapped + (nuint)row * footprint.Footprint.RowPitch;

                    for (var column = 0; column < 4; column++)
                    {
                        if (plane == 0
                                ? ((float*)pixels)[column] != 0.375f
                                : pixels[column] != 93)
                        {
                            throw new InvalidOperationException(message: "Depth/stencil copy GPU pixel differs.");
                        }
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);

                native->Unmap(
                    Subresource: 0,
                    pWrittenRange: &written);
            }
        }
        finally
        {
            ReleaseHostObject(value: readback);
        }
    }
}
