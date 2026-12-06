// /*
//  * @file WaveMipReductionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\WaveMipReductionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file WaveMipReductionProbe.cs
 * @description Validates wave mip reduction pixels and chained writer provenance.
 * @author Damon William
 * @date 2026-12-03
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Numerics;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyWaveMipReductionGpu(
        nint queue)
    {
        VerifyWaveMipReductionVariantGpu(
            queue: queue,
            levels: 4);

        VerifyWaveMipReductionVariantGpu(
            queue: queue,
            levels: 3);

        VerifyWaveMipReductionVariantGpu(
            queue: queue,
            levels: 4,
            chained: true);
    }

    private static void VerifyWaveMipReductionVariantGpu(
        nint queue,
        int levels,
        bool chained = false)
    {
        var extent = chained
            ? 256
            : 32;

        var pitch = Math.Max(
            val1: 256,
            val2: extent * 4);

        var step = chained
            ? 16
            : 1;

        const uint format = 28;
        const uint renderTarget = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
        const uint untouchedProbeMip = 8;
        const int chainedTailLevels = 3;
        var publicationResource = nint.Zero;
        nint texture = 0, rtvHeap = 0, readback = 0;

        try
        {
            var description = new ResourceDescription
            {
                Dimension = 3, Width = (ulong)extent, Height = (uint)extent, DepthOrArraySize = 1,
                MipLevels = (ushort)(chained
                    ? 9
                    : 6),
                Format = 27, SampleCount = 1, Flags = 5
            };

            if (chained)
            {
                publicationResource = CreateTransferProbeResource(description: description);

                CheckHostResult(
                    resultCode: MaterializeHostResource(
                        value: publicationResource,
                        host: out texture),
                    operation: "Chained mip probe texture");
            }
            else
            {
                CheckHostResult(
                    resultCode: CreateHostResource(
                        description: description,
                        heapKind: 1,
                        state: 0,
                        output: &texture),
                    operation: "R23 mip probe texture");
            }

            RequireHostObject(
                value: texture,
                name: "R23 mip probe texture");

            if (chained)
            {
                MarkDecorationDiagnosticWrite(
                    queue: queue,
                    resource: publicationResource,
                    subresource: (uint)levels);

                MarkDecorationDiagnosticWrite(
                    queue: queue,
                    resource: publicationResource,
                    subresource: untouchedProbeMip);
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: (ulong)(extent * pitch)),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "R23 mip probe readback");

            RequireHostObject(
                value: readback,
                name: "R23 mip probe readback");

            rtvHeap = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 1);

            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();

            var rtvView = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)texture,
                pDesc: &rtvView,
                DestDescriptor: rtv);

            var input = new Vector4[extent * extent];

            using (var utility = AcquireUtilityContext(
                       uploadBytes: 0,
                       descriptorCount: (uint)levels + 1))
            {
                var commands = (ID3D12GraphicsCommandList*)utility.List;

                TransitionHostResource(
                    list: utility.List,
                    resource: texture,
                    before: 0,
                    after: renderTarget,
                    subresource: 0);

                var clear = stackalloc float[4];

                for (var y = 0; y < extent; y += step)
                {
                    for (var x = 0; x < extent; x += step)
                    {
                        // All source channels are exact UNORM bytes; asymmetric, nonconstant pattern.
                        var tx = x / step;
                        var ty = y / step;

                        var value = new Vector4(
                                x: (tx * 7 + ty * 3) % 256,
                                y: (tx * 5 + ty * 11) % 256,
                                z: tx * ty * 13 % 256,
                                w: 255)
                            / 255.0f;

                        for (var dy = 0; dy < step; dy++)
                        {
                            input
                                .AsSpan(
                                    start: (y + dy) * extent + x,
                                    length: step)
                                .Fill(value: value);
                        }

                        clear[0] = value.X;
                        clear[1] = value.Y;
                        clear[2] = value.Z;
                        clear[3] = value.W;
                        var rect = new RECT { left = x, top = y, right = x + step, bottom = y + step };

                        commands->ClearRenderTargetView(
                            RenderTargetView: rtv,
                            ColorRGBA: clear,
                            NumRects: 1,
                            pRects: &rect);
                    }
                }

                TransitionHostResource(
                    list: utility.List,
                    resource: texture,
                    before: renderTarget,
                    after: 0,
                    subresource: 0);

                RecordWaveMipDispatch(
                    list: utility.List,
                    heapValue: utility.Heap,
                    texture: texture,
                    mip: 0,
                    x: (uint)extent / 16,
                    y: (uint)extent / 16,
                    levels: levels);

                utility.SubmitAndWait(queue: queue);
            }

            var expected = WaveMipReductionCompiler.Evaluate(
                source: input,
                width: extent,
                height: extent,
                levels: levels);

            if (chained)
            {
                PublishCompleteColorMip(
                    queue: queue,
                    resource: publicationResource,
                    mip: 0);

                PublishWaveMipOutputs(
                    queue: queue,
                    resource: publicationResource,
                    sourceMip: 0,
                    levels: levels,
                    diagnostic: false);

                if (!TryReadDecorationProducer(
                        resource: publicationResource,
                        subresource: (uint)levels,
                        queue: queue,
                        diagnostic: out var diagnostic)
                    || diagnostic)
                {
                    throw new InvalidOperationException(
                        message: "Chained wave mip overwrite retained prior diagnostic provenance.");
                }

                // Each 16x16 tile is constant, so mip4 is exactly representable in UNORM.
                using var second = AcquireUtilityContext(
                    uploadBytes: 0,
                    descriptorCount: chainedTailLevels + 1);

                RecordWaveMipDispatch(
                    list: second.List,
                    heapValue: second.Heap,
                    texture: texture,
                    mip: (uint)levels,
                    x: 1,
                    y: 1,
                    levels: chainedTailLevels);

                second.SubmitAndWait(queue: queue);

                PublishWaveMipOutputs(
                    queue: queue,
                    resource: publicationResource,
                    sourceMip: (uint)levels,
                    levels: chainedTailLevels,
                    diagnostic: diagnostic);

                var lastWrittenMip = (uint)(levels + chainedTailLevels);

                _ = TryReadDecorationProducer(
                    resource: publicationResource,
                    subresource: untouchedProbeMip,
                    queue: queue,
                    diagnostic: out var untouchedDiagnostic);

                if (!untouchedDiagnostic
                    || !TryReadDecorationProducer(
                        resource: publicationResource,
                        subresource: lastWrittenMip,
                        queue: queue,
                        diagnostic: out var tailDiagnostic)
                    || tailDiagnostic)
                {
                    throw new InvalidOperationException(
                        message: "Chained wave mip publication touched the wrong provenance range.");
                }

                var tail = WaveMipReductionCompiler.Evaluate(
                    source: expected[levels - 1],
                    width: extent / 16,
                    height: extent / 16,
                    levels: chainedTailLevels);

                expected = [.. expected, .. tail];
            }

            for (var mip = 1U; mip <= (uint)expected.Length; mip++)
            {
                var size = extent >> (int)mip;

                using var consumer = AcquireUtilityContext(
                    uploadBytes: 0,
                    descriptorCount: 0);

                TransitionHostResource(
                    list: consumer.List,
                    resource: texture,
                    before: 0,
                    after: CopySource,
                    subresource: mip);

                RecordHostTextureTransfer(
                    list: consumer.List,
                    texture: texture,
                    buffer: readback,
                    bufferBytes: (ulong)(extent * pitch),
                    footprint: new HostTextureTransferFootprint(
                        Subresource: mip,
                        Format: format,
                        Width: (uint)size,
                        Height: (uint)size,
                        RowPitch: (uint)pitch,
                        Offset: 0),
                    upload: false);

                TransitionHostResource(
                    list: consumer.List,
                    resource: texture,
                    before: CopySource,
                    after: 0,
                    subresource: mip);

                consumer.SubmitAndWait(queue: queue);

                var actual = ReadRasterPixels(
                    readback: readback,
                    width: size,
                    height: size,
                    pitch: pitch);

                for (var i = 0; i < size * size; i++)
                {
                    for (var channel = 0; channel < 4; channel++)
                    {
                        var want = (int)MathF.Round(x: expected[mip - 1][i][index: channel] * 255);

                        if (Math.Abs(value: actual[i * 4 + channel] - want) > 1)
                        {
                            throw new InvalidOperationException(
                                message:
                                $"R23 wave mip GPU mismatch mip={mip}, texel={i}, channel={channel}; actual={actual[i * 4 + channel]}, expected={want}.");
                        }
                    }
                }
            }

            if (chained)
            {
                Console.WriteLine(
                    value: "[graphics-probe] R24 chained seven-level GPU readback and writer provenance passed.");
            }
            else
            {
                Console.WriteLine(
                    value:
                    $"[graphics-probe] R{(levels == 3 ? 24 : 23)} wave mip {(levels == 3 ? "three" : "four")}-level GPU readback passed.");
            }
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: rtvHeap);

            if (publicationResource != 0)
            {
                ReleaseProbe(value: ref publicationResource);
            }
            else
            {
                ReleaseHostObject(value: texture);
            }
        }
    }
}
