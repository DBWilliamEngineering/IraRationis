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
    private static void VerifyWaveMipReductionGpu(nint queue)
    {
        VerifyWaveMipReductionVariantGpu(queue, 4);
        VerifyWaveMipReductionVariantGpu(queue, 3);
        VerifyWaveMipReductionVariantGpu(queue, 4, true);
    }

    private static void VerifyWaveMipReductionVariantGpu(nint queue, int levels, bool chained = false)
    {
        var extent = chained ? 256 : 32;
        var pitch = Math.Max(256, extent * 4);
        var step = chained ? 16 : 1;
        const uint format = 28;
        const uint renderTarget = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
        const uint UntouchedProbeMip = 8;
        const int ChainedTailLevels = 3;
        var publicationResource = nint.Zero;
        nint texture = 0, rtvHeap = 0, readback = 0;

        try
        {
            var description = new ResourceDescription
            {
                Dimension = 3, Width = (ulong)extent, Height = (uint)extent, DepthOrArraySize = 1,
                MipLevels = (ushort)(chained ? 9 : 6), Format = 27, SampleCount = 1, Flags = 5
            };

            if (chained)
            {
                publicationResource = CreateTransferProbeResource(description);
                CheckHostResult(MaterializeHostResource(publicationResource, out texture), "Chained mip probe texture");
            }
            else
            {
                CheckHostResult(CreateHostResource(description, 1, 0, &texture), "R23 mip probe texture");
            }

            RequireHostObject(texture, "R23 mip probe texture");

            if (chained)
            {
                MarkDecorationDiagnosticWrite(queue, publicationResource, (uint)levels);
                MarkDecorationDiagnosticWrite(queue, publicationResource, UntouchedProbeMip);
            }

            CheckHostResult(
                CreateHostResource(HostBufferDescription((ulong)(extent * pitch)), 3, CopyDestination, &readback),
                "R23 mip probe readback");
            RequireHostObject(readback, "R23 mip probe readback");
            rtvHeap = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();
            var rtvView = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };
            _host->CreateRenderTargetView((ID3D12Resource*)texture, &rtvView, rtv);
            var input = new Vector4[extent * extent];

            using (var utility = AcquireUtilityContext(0, (uint)levels + 1))
            {
                var commands = (ID3D12GraphicsCommandList*)utility.List;
                TransitionHostResource(utility.List, texture, 0, renderTarget, 0);
                var clear = stackalloc float[4];

                for (var y = 0; y < extent; y += step)
                {
                    for (var x = 0; x < extent; x += step)
                    {
                        // All source channels are exact UNORM bytes; asymmetric, nonconstant pattern.
                        var tx = x / step;
                        var ty = y / step;
                        var value = new Vector4((tx * 7 + ty * 3) % 256, (tx * 5 + ty * 11) % 256,
                            tx * ty * 13 % 256, 255) / 255.0f;

                        for (var dy = 0; dy < step; dy++)
                        {
                            input.AsSpan((y + dy) * extent + x, step).Fill(value);
                        }

                        clear[0] = value.X;
                        clear[1] = value.Y;
                        clear[2] = value.Z;
                        clear[3] = value.W;
                        var rect = new RECT { left = x, top = y, right = x + step, bottom = y + step };
                        commands->ClearRenderTargetView(rtv, clear, 1, &rect);
                    }
                }

                TransitionHostResource(utility.List, texture, renderTarget, 0, 0);
                RecordWaveMipDispatch(utility.List, utility.Heap, texture, 0, (uint)extent / 16, (uint)extent / 16,
                    levels);
                utility.SubmitAndWait(queue);
            }

            var expected = WaveMipReductionCompiler.Evaluate(input, extent, extent, levels);

            if (chained)
            {
                PublishCompleteColorMip(queue, publicationResource, 0);
                PublishWaveMipOutputs(queue, publicationResource, 0, levels, false);

                if (!TryReadDecorationProducer(publicationResource, (uint)levels, queue, out var diagnostic) ||
                    diagnostic)
                {
                    throw new InvalidOperationException(
                        "Chained wave mip overwrite retained prior diagnostic provenance.");
                }

                // Each 16x16 tile is constant, so mip4 is exactly representable in UNORM.
                using var second = AcquireUtilityContext(0, ChainedTailLevels + 1);
                RecordWaveMipDispatch(second.List, second.Heap, texture, (uint)levels, 1, 1, ChainedTailLevels);
                second.SubmitAndWait(queue);
                PublishWaveMipOutputs(queue, publicationResource, (uint)levels, ChainedTailLevels, diagnostic);

                var lastWrittenMip = (uint)(levels + ChainedTailLevels);
                _ = TryReadDecorationProducer(publicationResource, UntouchedProbeMip, queue,
                    out var untouchedDiagnostic);

                if (!untouchedDiagnostic ||
                    !TryReadDecorationProducer(publicationResource, lastWrittenMip, queue, out var tailDiagnostic) ||
                    tailDiagnostic)
                {
                    throw new InvalidOperationException(
                        "Chained wave mip publication touched the wrong provenance range.");
                }

                var tail = WaveMipReductionCompiler.Evaluate(expected[levels - 1], extent / 16, extent / 16,
                    ChainedTailLevels);
                expected = [.. expected, .. tail];
            }

            for (var mip = 1U; mip <= (uint)expected.Length; mip++)
            {
                var size = extent >> (int)mip;
                using var consumer = AcquireUtilityContext(0, 0);
                TransitionHostResource(consumer.List, texture, 0, CopySource, mip);
                RecordHostTextureTransfer(consumer.List, texture, readback, (ulong)(extent * pitch),
                    new HostTextureTransferFootprint(mip, format, (uint)size, (uint)size, (uint)pitch, 0), false);
                TransitionHostResource(consumer.List, texture, CopySource, 0, mip);
                consumer.SubmitAndWait(queue);
                var actual = ReadRasterPixels(readback, size, size, pitch);

                for (var i = 0; i < size * size; i++)
                {
                    for (var channel = 0; channel < 4; channel++)
                    {
                        var want = (int)MathF.Round(expected[mip - 1][i][channel] * 255);

                        if (Math.Abs(actual[i * 4 + channel] - want) > 1)
                        {
                            throw new InvalidOperationException(
                                $"R23 wave mip GPU mismatch mip={mip}, texel={i}, channel={channel}; actual={actual[i * 4 + channel]}, expected={want}.");
                        }
                    }
                }
            }

            if (chained)
            {
                Console.WriteLine(
                    "[graphics-probe] R24 chained seven-level GPU readback and writer provenance passed.");
            }
            else
            {
                Console.WriteLine(
                    $"[graphics-probe] R{(levels == 3 ? 24 : 23)} wave mip {(levels == 3 ? "three" : "four")}-level GPU readback passed.");
            }
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(rtvHeap);

            if (publicationResource != 0)
            {
                ReleaseProbe(ref publicationResource);
            }
            else
            {
                ReleaseHostObject(texture);
            }
        }
    }
}
