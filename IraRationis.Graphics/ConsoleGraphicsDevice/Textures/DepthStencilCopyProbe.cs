// SPDX-License-Identifier: GPL-3.0-or-later
// Authored depth/stencil producer and explicit copy with native GPU readback.

using System.Runtime.CompilerServices;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyDepthStencilCopy(nint queue, nint allocator)
    {
        var description = new ResourceDescription
        {
            Dimension = 3, Width = 4, Height = 2, DepthOrArraySize = 1, MipLevels = 1,
            Format = HostTextureViewFormats.DepthStencilTypeless, SampleCount = 1, Flags = 2
        };
        var mismatch = description;
        mismatch.Width++;

        if (!CanCopyDepthStencil(description, description) || CanCopyDepthStencil(description, mismatch))
        {
            throw new InvalidOperationException("Depth/stencil copy geometry contract failed.");
        }

        mismatch = description;
        mismatch.MipLevels = 2;
        if (CanCopyDepthStencil(description, mismatch))
        {
            throw new InvalidOperationException("Depth/stencil copy admitted untracked plane layout.");
        }

        var source = nint.Zero;
        var destination = nint.Zero;
        var list = nint.Zero;
        var wholeList = nint.Zero;
        var heap = nint.Zero;

        try
        {
            source = CreateTransferProbeResource(description);
            destination = CreateTransferProbeResource(description);
            CheckHostResult(MaterializeHostResource(source, out var sourceHost), "depth copy probe source");
            RequireHostObject(sourceHost, "depth copy probe source");
            heap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV, 1);
            var handle = ((ID3D12DescriptorHeap*)heap)->GetCPUDescriptorHandleForHeapStart();
            var view = new D3D12_DEPTH_STENCIL_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT_S8X24_UINT,
                ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D
            };
            _host->CreateDepthStencilView((ID3D12Resource*)sourceHost, &view, handle);

            using (var producer = AcquireUtilityContext(0, 0))
            {
                var depthWrite = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE;
                TransitionHostResource(producer.List, sourceHost, 0, depthWrite);
                var commands = (ID3D12GraphicsCommandList*)producer.List;
                commands->ClearDepthStencilView(handle,
                    D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH | D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_STENCIL,
                    0.375f, 93, 0, null);
                TransitionHostResource(producer.List, sourceHost, depthWrite, 0);
                producer.SubmitAndWait(queue);
            }

            PublishDepthStencilPlanes(source, queue, 3, true);
            var id = HostListId;
            CheckHostResult(NewList(0, 0, allocator, 0, &id, &list), "depth copy plane list");
            RequireHostObject(list, "depth copy plane list");

            if (!TryRecordDepthStencilTransfer(list, (ResourceObject*)destination, (ResourceObject*)source,
                    new GpuTextureSubresourceCopy(0, 0)) ||
                HasDepthStencilCopyAuthority(destination, queue, 1, true))
            {
                throw new InvalidOperationException("Depth copy recording or premature publication.");
            }

            var close = (delegate* unmanaged[Stdcall]<nint, int>)&CloseList;
            CheckHostResult(close(list), "depth copy plane close");
            SubmitWithCommandMemory(queue, list, Host(list));
            WaitForHostCompletion(queue);

            if (!HasDepthStencilCopyAuthority(destination, queue, 1, true) ||
                HasDepthStencilCopyAuthority(destination, queue, 2, true))
            {
                throw new InvalidOperationException("Depth-only copy incorrectly published stencil.");
            }

            var destinationHost = ((ResourceObject*)destination)->HostResource;
            VerifyDepthStencilCopyPixels(queue, destinationHost, 0);
            ReleaseProbe(ref list);
            CheckHostResult(NewList(0, 0, allocator, 0, &id, &wholeList), "depth copy whole list");
            RequireHostObject(wholeList, "depth copy whole list");

            if (!TryRecordWholeGpuTextureCopy(wholeList, destination, source))
            {
                throw new InvalidOperationException("Whole depth/stencil copy refused.");
            }

            CheckHostResult(close(wholeList), "depth copy whole close");
            SubmitWithCommandMemory(queue, wholeList, Host(wholeList));
            WaitForHostCompletion(queue);

            if (!HasDepthStencilCopyAuthority(destination, queue, 3, true))
            {
                throw new InvalidOperationException("Whole depth/stencil copy did not publish both planes.");
            }

            VerifyDepthStencilCopyPixels(queue, destinationHost, 0);
            VerifyDepthStencilCopyPixels(queue, destinationHost, 1);
            Console.WriteLine("[graphics-probe] Explicit depth-only and whole depth/stencil copy GPU readback passed.");
        }
        finally
        {
            ReleaseProbe(ref wholeList);
            ReleaseProbe(ref list);
            ReleaseProbe(ref destination);
            ReleaseProbe(ref source);
            ReleaseHostObject(heap);
        }
    }

    private static void VerifyDepthStencilCopyPixels(nint queue, nint resource, uint plane)
    {
        var description = ((ID3D12Resource*)resource)->GetDesc();
        var footprint = default(D3D12_PLACED_SUBRESOURCE_FOOTPRINT);
        var rowBytes = 0UL;
        var bytes = 0UL;
        uint rows = 0;
        _host->GetCopyableFootprints(&description, plane, 1, 0, &footprint, &rows, &rowBytes, &bytes);
        var elementBytes = plane == 0 ? sizeof(float) : sizeof(byte);

        if (bytes is 0 or > 65536 || rows != 2 || rowBytes != (ulong)(4 * elementBytes) ||
            footprint.Offset != 0 || footprint.Footprint.RowPitch < rowBytes ||
            (ulong)footprint.Footprint.RowPitch + rowBytes > bytes)
        {
            throw new InvalidOperationException("Depth/stencil copy readback footprint invalid.");
        }

        var readback = nint.Zero;

        try
        {
            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), 3, CopyDestination, &readback),
                "depth copy readback");
            RequireHostObject(readback, "depth copy readback");
            using var utility = AcquireUtilityContext(0, 0);
            TransitionHostResource(utility.List, resource, 0, CopySource, plane);
            CopyEntityMaskProbePlane((ID3D12GraphicsCommandList*)utility.List, resource, plane, readback, footprint);
            TransitionHostResource(utility.List, resource, CopySource, 0, plane);
            utility.SubmitAndWait(queue);
            var native = (ID3D12Resource*)readback;
            var range = new D3D12_RANGE { End = (nuint)bytes };
            void* mapped = null;
            CheckHostResult(native->Map(0, &range, &mapped), "depth copy readback map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("Depth copy readback mapping unavailable.");
                }

                for (var row = 0U; row < rows; row++)
                {
                    var pixels = (byte*)mapped + (nuint)row * footprint.Footprint.RowPitch;

                    for (var column = 0; column < 4; column++)
                    {
                        if (plane == 0 ? ((float*)pixels)[column] != 0.375f : pixels[column] != 93)
                        {
                            throw new InvalidOperationException("Depth/stencil copy GPU pixel differs.");
                        }
                    }
                }
            }
            finally
            {
                var written = default(D3D12_RANGE);
                native->Unmap(0, &written);
            }
        }
        finally
        {
            ReleaseHostObject(readback);
        }
    }
}
