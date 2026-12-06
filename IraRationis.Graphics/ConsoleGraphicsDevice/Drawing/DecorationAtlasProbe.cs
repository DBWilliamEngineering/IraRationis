// /*
//  * @file DecorationAtlasProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\DecorationAtlasProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file DecorationAtlasProbe.cs
 * @description Checks selected-mip atlas composition and material effects with GPU readback.
 * @author Damon William
 * @date 2026-12-03
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Actual native PSO, dynamic SRV/sampler selection, two material layers,
    // and selected-mip write. No synthetic success on an unsupported adapter.
    private static void VerifyDecorationAtlasGpu(
        nint queue)
    {
        DecorationAtlasCompiler.VerifyContracts();
        VerifyNativeHeapArithmetic();
        var pipeline = AtlasPipeline.Value;

        RequireHostObject(
            value: pipeline.Root,
            name: "atlas probe root");

        RequireHostObject(
            value: pipeline.Pipeline,
            name: "atlas probe PSO");

        nint source = 0, target = 0, rtvs = 0, samplers = 0, readback = 0, snapshot = 0;

        try
        {
            var sourceDesc = RasterTexture(
                width: 2,
                height: 2,
                flags: 1);

            var targetDesc = RasterTexture(
                width: 4,
                height: 4,
                flags: 1);

            sourceDesc.Format = 28;
            targetDesc.Format = 29;
            targetDesc.MipLevels = 2;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: sourceDesc,
                    heapKind: 1,
                    state: 0,
                    output: &source),
                operation: "atlas probe source");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: targetDesc,
                    heapKind: 1,
                    state: 0,
                    output: &target),
                operation: "atlas probe target");

            RequireHostObject(
                value: source,
                name: "atlas probe source");

            RequireHostObject(
                value: target,
                name: "atlas probe target");

            rtvs = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 3);

            var sourceRtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();

            var stride =
                _host->GetDescriptorHandleIncrementSize(
                    DescriptorHeapType: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);

            var baseRtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = sourceRtv.ptr + stride };
            var mipRtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = baseRtv.ptr + stride };

            var view = new D3D12_RENDER_TARGET_VIEW_DESC
                { Format = (DXGI_FORMAT)28, ViewDimension = (D3D12_RTV_DIMENSION)4 };

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)source,
                pDesc: &view,
                DestDescriptor: sourceRtv);

            view.Format = (DXGI_FORMAT)29;

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)target,
                pDesc: &view,
                DestDescriptor: baseRtv);

            view.Anonymous.Texture2D.MipSlice = 1;

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)target,
                pDesc: &view,
                DestDescriptor: mipRtv);

            var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
            const int totalMaterials = 3;
            const int selectedMaterials = 2;
            var materials = new byte[totalMaterials * DecorationAtlasCompiler.MaterialBytes];
            var upload = new byte[DecorationAtlasCompiler.UploadBytes];

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants,
                value: totalMaterials);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants.AsSpan(start: 0x7C),
                value: selectedMaterials);

            for (var layerIndex = 0; layerIndex < totalMaterials; layerIndex++)
            {
                var layer = materials.AsSpan(start: layerIndex * DecorationAtlasCompiler.MaterialBytes);

                BinaryPrimitives.WriteSingleLittleEndian(
                    destination: layer[0xAC..],
                    value: 1);

                BinaryPrimitives.WriteSingleLittleEndian(
                    destination: layer[0xBC..],
                    value: 1);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: materials.AsSpan(start: 0x50),
                value: DecorationAtlasCompiler.NoProjection | DecorationAtlasCompiler.ConstantColor);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: materials.AsSpan(start: 4),
                value: 0xFF0000FF);

            var texturedLayer = materials.AsSpan(start: DecorationAtlasCompiler.MaterialBytes);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: texturedLayer[0x50..],
                value: DecorationAtlasCompiler.PeriodicProjection | 0x18U);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: texturedLayer[0x80..],
                value: 0x00FF00FF);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: texturedLayer[0x84..],
                value: 0xFFFF00FF);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: texturedLayer[0x88..],
                value: 0x00FF00FF);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xA0..],
                value: 0.4f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xA4..],
                value: 0.5f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xA8..],
                value: 0.625f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xB4..],
                value: 1.0f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xBC..],
                value: 0.5f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xC8..],
                value: 1.25f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xD0..],
                value: 0.5f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xD8..],
                value: 0.5f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xDC..],
                value: 1.0f);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xE4..],
                value: float.MaxValue);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xE8..],
                value: float.MaxValue);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: texturedLayer[0xEC..],
                value: float.MaxValue);

            var maskLayer = materials.AsSpan(start: 2 * DecorationAtlasCompiler.MaterialBytes);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: maskLayer[0x50..],
                value: DecorationAtlasCompiler.FollowingMask
                | DecorationAtlasCompiler.NoProjection
                | DecorationAtlasCompiler.InvertMask);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: maskLayer[0xAC..],
                value: 0.5f);

            if (!DecorationAtlasCompiler.TryPack(
                    constants: constants,
                    materials: materials,
                    upload: upload,
                    begin: out var _,
                    end: out var _,
                    baseIndex: out var _,
                    readsBase: out var readsBase,
                    reason: out var reason)
                || readsBase
                || DecorationAtlasCompiler.GetRetainedLayerCount(upload: upload) != totalMaterials)
            {
                throw new InvalidOperationException(message: $"Atlas probe fixture rejected: {reason}.");
            }

            using var utility = AcquireUtilityContext(
                uploadBytes: (ulong)upload.Length,
                descriptorCount: DecorationAtlasCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap(
                    kind: 1,
                    count: DecorationAtlasCompiler.DescriptorCount,
                    heap: out samplers))
            {
                throw new InvalidOperationException(message: "Atlas probe sampler heap.");
            }

            MapPlanarColorUpload(
                host: utility.Upload,
                snapshot: upload);

            var nativeViews = (ID3D12DescriptorHeap*)utility.Heap;
            var nativeSamplers = (ID3D12DescriptorHeap*)samplers;
            var cpu = nativeViews->GetCPUDescriptorHandleForHeapStart();
            var filter = nativeSamplers->GetCPUDescriptorHandleForHeapStart();
            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            var red = stackalloc float[4] { 1, 0, 0, 1 };
            var blue = stackalloc float[4] { 0, 0, 1, 1 };

            TransitionHostResource(
                list: utility.List,
                resource: source,
                before: 0,
                after: ColorPassTargetState);

            commands->ClearRenderTargetView(
                RenderTargetView: sourceRtv,
                ColorRGBA: green,
                NumRects: 0,
                pRects: null);

            var leftColumn = new RECT { right = 1, bottom = 2 };

            commands->ClearRenderTargetView(
                RenderTargetView: sourceRtv,
                ColorRGBA: blue,
                NumRects: 1,
                pRects: &leftColumn);

            TransitionHostResource(
                list: utility.List,
                resource: source,
                before: ColorPassTargetState,
                after: 0);

            ulong feedbackBytes = 0;

            snapshot = RecordAtlasFeedbackSnapshot(
                list: utility.List,
                source: source,
                first: 0,
                count: 1,
                width: 2,
                height: 2,
                bytes: ref feedbackBytes);

            var sourceView = new D3D12_SHADER_RESOURCE_VIEW_DESC
                { Format = (DXGI_FORMAT)28, ViewDimension = (D3D12_SRV_DIMENSION)4, Shader4ComponentMapping = 5768 };

            sourceView.Anonymous.Texture2D.MipLevels = 1;
            var sampler = AtlasPointSampler();

            for (var slot = 0; slot < DecorationAtlasCompiler.DescriptorCount; slot++)
            {
                _host->CreateShaderResourceView(
                    pResource: slot is 2 or 3
                        ? (ID3D12Resource*)snapshot
                        : null,
                    pDesc: &sourceView,
                    DestDescriptor: cpu);

                _host->CreateSampler(
                    pDesc: &sampler,
                    DestDescriptor: filter);

                cpu.ptr += _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

                filter.ptr += _host->GetDescriptorHandleIncrementSize(
                    DescriptorHeapType: (D3D12_DESCRIPTOR_HEAP_TYPE)1);
            }

            TransitionHostResource(
                list: utility.List,
                resource: target,
                before: 0,
                after: ColorPassTargetState,
                subresource: 0);

            commands->ClearRenderTargetView(
                RenderTargetView: baseRtv,
                ColorRGBA: red,
                NumRects: 0,
                pRects: null);

            TransitionHostResource(
                list: utility.List,
                resource: target,
                before: ColorPassTargetState,
                after: 0,
                subresource: 0);

            TransitionHostResource(
                list: utility.List,
                resource: target,
                before: 0,
                after: ColorPassTargetState,
                subresource: 1);

            commands->ClearRenderTargetView(
                RenderTargetView: mipRtv,
                ColorRGBA: blue,
                NumRects: 0,
                pRects: null);

            TransitionHostResource(
                list: utility.List,
                resource: target,
                before: ColorPassTargetState,
                after: 0,
                subresource: 1);

            RecordAtlasDraw(
                utility: utility,
                filters: nativeSamplers,
                target: target,
                descriptor: mipRtv.ptr,
                mip: 1,
                viewport: new D3D12_VIEWPORT { Width = 2, Height = 2, MaxDepth = 1 },
                scissor: new RECT { right = 2, bottom = 2 });

            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2];
            var desc = ((ID3D12Resource*)target)->GetDesc();
            ulong bytes = 0;

            _host->GetCopyableFootprints(
                pResourceDesc: &desc,
                FirstSubresource: 0,
                NumSubresources: 2,
                BaseOffset: 0,
                pLayouts: footprints,
                pNumRows: null,
                pRowSizeInBytes: null,
                pTotalBytes: &bytes);

            if (bytes == 0 || bytes > 65536)
            {
                throw new InvalidOperationException(message: "Atlas probe invalid footprint.");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "atlas probe readback");

            TransitionHostResource(
                list: utility.List,
                resource: target,
                before: 0,
                after: CopySource);

            CopyEntityMaskProbePlane(
                commands: commands,
                resource: target,
                plane: 0,
                readback: readback,
                footprint: footprints[0]);

            CopyEntityMaskProbePlane(
                commands: commands,
                resource: target,
                plane: 1,
                readback: readback,
                footprint: footprints[1]);

            utility.SubmitAndWait(queue: queue);
            var r = (ID3D12Resource*)readback;
            void* mapped = null;
            var range = new D3D12_RANGE { End = (nuint)bytes };

            CheckHostResult(
                resultCode: r->Map(
                    Subresource: 0,
                    pReadRange: &range,
                    ppData: &mapped),
                operation: "atlas probe map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "Atlas probe null readback.");
                }

                for (var mip = 0; mip < 2; mip++)
                {
                    var footprint = footprints[mip];
                    var extent = 4 >> mip;

                    if (footprint.Footprint.Width != extent
                        || footprint.Footprint.Height != extent
                        || footprint.Footprint.RowPitch < extent * 4
                        || footprint.Offset > bytes
                        || (ulong)(extent - 1) * footprint.Footprint.RowPitch + (ulong)extent * 4
                        > bytes - footprint.Offset)
                    {
                        throw new InvalidOperationException(message: "Atlas probe readback extent differs.");
                    }

                    for (var y = 0; y < extent; y++)
                    {
                        var row = (byte*)mapped + footprint.Offset + (ulong)y * footprint.Footprint.RowPitch;

                        for (var column = 0; column < extent; column++)
                        {
                            ReadOnlySpan<byte> expected = mip == 1 && y == 0 && column == 1
                                ? [255, 137, 188, 255]
                                : [255, 0, 0, 255];

                            var actual = new ReadOnlySpan<byte>(
                                pointer: row + column * 4,
                                length: 4);

                            if (!actual.SequenceEqual(other: expected))
                            {
                                throw new InvalidOperationException(
                                    message: $"Atlas probe pixel differs at mip {mip}, ({column},{y}). "
                                    + $"Expected {Convert.ToHexString(bytes: expected)} and read {Convert.ToHexString(bytes: actual)}.");
                            }
                        }
                    }
                }
            }
            finally
            {
                var empty = default(D3D12_RANGE);

                r->Unmap(
                    Subresource: 0,
                    pWrittenRange: &empty);
            }

            Console.WriteLine(
                value:
                "[graphics-probe] Atlas projection, periodic coordinates, edge clipping, secondary palette, saturation, trailing mask and selected mip passed GPU readback.");
        }
        finally
        {
            ReleaseHostObject(value: snapshot);
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: samplers);
            ReleaseHostObject(value: rtvs);
            ReleaseHostObject(value: target);
            ReleaseHostObject(value: source);
        }
    }
}
