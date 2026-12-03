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
    private static void VerifyDecorationAtlasGpu(nint queue)
    {
        DecorationAtlasCompiler.VerifyContracts();
        VerifyNativeHeapArithmetic();
        var pipeline = AtlasPipeline.Value;
        RequireHostObject(pipeline.Root, "atlas probe root");
        RequireHostObject(pipeline.Pipeline, "atlas probe PSO");
        nint source = 0, target = 0, rtvs = 0, samplers = 0, readback = 0, snapshot = 0;

        try
        {
            var sourceDesc = RasterTexture(2, 2, 1);
            var targetDesc = RasterTexture(4, 4, 1);
            sourceDesc.Format = 28;
            targetDesc.Format = 29;
            targetDesc.MipLevels = 2;
            CheckHostResult(CreateHostResource(sourceDesc, 1, 0, &source), "atlas probe source");
            CheckHostResult(CreateHostResource(targetDesc, 1, 0, &target), "atlas probe target");
            RequireHostObject(source, "atlas probe source");
            RequireHostObject(target, "atlas probe target");
            rtvs = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 3);
            var sourceRtv = ((ID3D12DescriptorHeap*)rtvs)->GetCPUDescriptorHandleForHeapStart();
            var stride =
                _host->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            var baseRtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = sourceRtv.ptr + stride };
            var mipRtv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = baseRtv.ptr + stride };
            var view = new D3D12_RENDER_TARGET_VIEW_DESC
                { Format = (DXGI_FORMAT)28, ViewDimension = (D3D12_RTV_DIMENSION)4 };
            _host->CreateRenderTargetView((ID3D12Resource*)source, &view, sourceRtv);
            view.Format = (DXGI_FORMAT)29;
            _host->CreateRenderTargetView((ID3D12Resource*)target, &view, baseRtv);
            view.Anonymous.Texture2D.MipSlice = 1;
            _host->CreateRenderTargetView((ID3D12Resource*)target, &view, mipRtv);

            var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
            const int totalMaterials = 3;
            const int selectedMaterials = 2;
            var materials = new byte[totalMaterials * DecorationAtlasCompiler.MaterialBytes];
            var upload = new byte[DecorationAtlasCompiler.UploadBytes];
            BinaryPrimitives.WriteUInt32LittleEndian(constants, totalMaterials);
            BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(0x7C), selectedMaterials);

            for (var layerIndex = 0; layerIndex < totalMaterials; layerIndex++)
            {
                var layer = materials.AsSpan(layerIndex * DecorationAtlasCompiler.MaterialBytes);
                BinaryPrimitives.WriteSingleLittleEndian(layer[0xAC..], 1);
                BinaryPrimitives.WriteSingleLittleEndian(layer[0xBC..], 1);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(materials.AsSpan(0x50),
                DecorationAtlasCompiler.NoProjection | DecorationAtlasCompiler.ConstantColor);
            BinaryPrimitives.WriteUInt32LittleEndian(materials.AsSpan(4), 0xFF0000FF);
            var texturedLayer = materials.AsSpan(DecorationAtlasCompiler.MaterialBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(texturedLayer[0x50..],
                DecorationAtlasCompiler.PeriodicProjection | 0x18U);
            BinaryPrimitives.WriteUInt32LittleEndian(texturedLayer[0x80..], 0x00FF00FF);
            BinaryPrimitives.WriteUInt32LittleEndian(texturedLayer[0x84..], 0xFFFF00FF);
            BinaryPrimitives.WriteUInt32LittleEndian(texturedLayer[0x88..], 0x00FF00FF);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xA0..], 0.4f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xA4..], 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xA8..], 0.625f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xB4..], 1.0f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xBC..], 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xC8..], 1.25f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xD0..], 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xD8..], 0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xDC..], 1.0f);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xE4..], float.MaxValue);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xE8..], float.MaxValue);
            BinaryPrimitives.WriteSingleLittleEndian(texturedLayer[0xEC..], float.MaxValue);
            var maskLayer = materials.AsSpan(2 * DecorationAtlasCompiler.MaterialBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(maskLayer[0x50..],
                DecorationAtlasCompiler.FollowingMask | DecorationAtlasCompiler.NoProjection |
                DecorationAtlasCompiler.InvertMask);
            BinaryPrimitives.WriteSingleLittleEndian(maskLayer[0xAC..], 0.5f);

            if (!DecorationAtlasCompiler.TryPack(constants, materials, upload, out _, out _, out _, out var readsBase,
                    out var reason) || readsBase ||
                DecorationAtlasCompiler.GetRetainedLayerCount(upload) != totalMaterials)
            {
                throw new InvalidOperationException($"Atlas probe fixture rejected: {reason}.");
            }

            using var utility = AcquireUtilityContext((ulong)upload.Length, DecorationAtlasCompiler.DescriptorCount);

            if (!CreateIndexedUiHeap(1, DecorationAtlasCompiler.DescriptorCount, out samplers))
            {
                throw new InvalidOperationException("Atlas probe sampler heap.");
            }

            MapPlanarColorUpload(utility.Upload, upload);
            var nativeViews = (ID3D12DescriptorHeap*)utility.Heap;
            var nativeSamplers = (ID3D12DescriptorHeap*)samplers;
            var cpu = nativeViews->GetCPUDescriptorHandleForHeapStart();
            var filter = nativeSamplers->GetCPUDescriptorHandleForHeapStart();
            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var green = stackalloc float[4] { 0, 1, 0, 1 };
            var red = stackalloc float[4] { 1, 0, 0, 1 };
            var blue = stackalloc float[4] { 0, 0, 1, 1 };
            TransitionHostResource(utility.List, source, 0, ColorPassTargetState);
            commands->ClearRenderTargetView(sourceRtv, green, 0, null);
            var leftColumn = new RECT { right = 1, bottom = 2 };
            commands->ClearRenderTargetView(sourceRtv, blue, 1, &leftColumn);
            TransitionHostResource(utility.List, source, ColorPassTargetState, 0);
            ulong feedbackBytes = 0;
            snapshot = RecordAtlasFeedbackSnapshot(utility.List, source, 0, 1, 2, 2, ref feedbackBytes);
            var sourceView = new D3D12_SHADER_RESOURCE_VIEW_DESC
                { Format = (DXGI_FORMAT)28, ViewDimension = (D3D12_SRV_DIMENSION)4, Shader4ComponentMapping = 5768 };
            sourceView.Anonymous.Texture2D.MipLevels = 1;
            var sampler = AtlasPointSampler();

            for (var slot = 0; slot < DecorationAtlasCompiler.DescriptorCount; slot++)
            {
                _host->CreateShaderResourceView(slot is 2 or 3 ? (ID3D12Resource*)snapshot : null, &sourceView, cpu);
                _host->CreateSampler(&sampler, filter);
                cpu.ptr += _host->GetDescriptorHandleIncrementSize(0);
                filter.ptr += _host->GetDescriptorHandleIncrementSize((D3D12_DESCRIPTOR_HEAP_TYPE)1);
            }

            TransitionHostResource(utility.List, target, 0, ColorPassTargetState, 0);
            commands->ClearRenderTargetView(baseRtv, red, 0, null);
            TransitionHostResource(utility.List, target, ColorPassTargetState, 0, 0);
            TransitionHostResource(utility.List, target, 0, ColorPassTargetState, 1);
            commands->ClearRenderTargetView(mipRtv, blue, 0, null);
            TransitionHostResource(utility.List, target, ColorPassTargetState, 0, 1);
            RecordAtlasDraw(utility, nativeSamplers, target, mipRtv.ptr, 1,
                new D3D12_VIEWPORT { Width = 2, Height = 2, MaxDepth = 1 }, new RECT { right = 2, bottom = 2 });
            var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[2];
            var desc = ((ID3D12Resource*)target)->GetDesc();
            ulong bytes = 0;
            _host->GetCopyableFootprints(&desc, 0, 2, 0, footprints, null, null, &bytes);

            if (bytes == 0 || bytes > 65536)
            {
                throw new InvalidOperationException("Atlas probe invalid footprint.");
            }

            CheckHostResult(CreateHostResource(HostBufferDescription(bytes), 3, CopyDestination, &readback),
                "atlas probe readback");
            TransitionHostResource(utility.List, target, 0, CopySource);
            CopyEntityMaskProbePlane(commands, target, 0, readback, footprints[0]);
            CopyEntityMaskProbePlane(commands, target, 1, readback, footprints[1]);
            utility.SubmitAndWait(queue);
            var r = (ID3D12Resource*)readback;
            void* mapped = null;
            var range = new D3D12_RANGE { End = (nuint)bytes };
            CheckHostResult(r->Map(0, &range, &mapped), "atlas probe map");

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException("Atlas probe null readback.");
                }

                for (var mip = 0; mip < 2; mip++)
                {
                    var footprint = footprints[mip];
                    var extent = 4 >> mip;

                    if (footprint.Footprint.Width != extent || footprint.Footprint.Height != extent ||
                        footprint.Footprint.RowPitch < extent * 4 || footprint.Offset > bytes ||
                        (ulong)(extent - 1) * footprint.Footprint.RowPitch + (ulong)extent * 4
                        > bytes - footprint.Offset)
                    {
                        throw new InvalidOperationException("Atlas probe readback extent differs.");
                    }

                    for (var y = 0; y < extent; y++)
                    {
                        var row = (byte*)mapped + footprint.Offset + (ulong)y * footprint.Footprint.RowPitch;

                        for (var column = 0; column < extent; column++)
                        {
                            ReadOnlySpan<byte> expected = mip == 1 && y == 0 && column == 1
                                ? [255, 137, 188, 255]
                                : [255, 0, 0, 255];
                            var actual = new ReadOnlySpan<byte>(row + column * 4, 4);

                            if (!actual.SequenceEqual(expected))
                            {
                                throw new InvalidOperationException(
                                    $"Atlas probe pixel differs at mip {mip}, ({column},{y}). " +
                                    $"Expected {Convert.ToHexString(expected)} and read {Convert.ToHexString(actual)}.");
                            }
                        }
                    }
                }
            }
            finally
            {
                var empty = default(D3D12_RANGE);
                r->Unmap(0, &empty);
            }

            Console.WriteLine(
                "[graphics-probe] Atlas projection, periodic coordinates, edge clipping, secondary palette, saturation, trailing mask and selected mip passed GPU readback.");
        }
        finally
        {
            ReleaseHostObject(snapshot);
            ReleaseHostObject(readback);
            ReleaseHostObject(samplers);
            ReleaseHostObject(rtvs);
            ReleaseHostObject(target);
            ReleaseHostObject(source);
        }
    }
}
