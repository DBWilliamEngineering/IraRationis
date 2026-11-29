// SPDX-License-Identifier: GPL-3.0-or-later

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
        const int extent = 32;
        const int pitch = 256;
        const uint format = 28;
        const uint renderTarget = (uint)D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
        nint texture = 0, rtvHeap = 0, readback = 0;
        try
        {
            var description = new ResourceDescription
            {
                Dimension = 3, Width = extent, Height = extent, DepthOrArraySize = 1,
                MipLevels = 6, Format = 27, SampleCount = 1, Flags = 5
            };
            CheckHostResult(CreateHostResource(description, 1, 0, &texture), "R23 mip probe texture");
            RequireHostObject(texture, "R23 mip probe texture");
            CheckHostResult(CreateHostResource(HostBufferDescription(extent * pitch), 3, CopyDestination, &readback), "R23 mip probe readback");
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
            using (var utility = AcquireUtilityContext(0, 5))
            {
                var commands = (ID3D12GraphicsCommandList*)utility.List;
                TransitionHostResource(utility.List, texture, 0, renderTarget, subresource: 0);
                var clear = stackalloc float[4];
                for (var y = 0; y < extent; y++)
                {
                    for (var x = 0; x < extent; x++)
                    {
                        // All source channels are exact UNORM bytes; asymmetric, nonconstant pattern.
                        var value = new Vector4((x * 7 + y * 3) % 256, (x * 5 + y * 11) % 256,
                            (x * y * 13) % 256, 255) / 255.0f;
                        input[y * extent + x] = value;
                        clear[0] = value.X; clear[1] = value.Y; clear[2] = value.Z; clear[3] = value.W;
                        var rect = new RECT { left = x, top = y, right = x + 1, bottom = y + 1 };
                        commands->ClearRenderTargetView(rtv, clear, 1, &rect);
                    }
                }
                TransitionHostResource(utility.List, texture, renderTarget, 0, subresource: 0);
                RecordWaveMipDispatch(utility.List, utility.Heap, texture, 0, extent / 16, extent / 16);
                utility.SubmitAndWait(queue);
            }
            var expected = WaveMipReductionCompiler.Evaluate(input, extent, extent);
            for (var mip = 1U; mip <= WaveMipReductionCompiler.Levels; mip++)
            {
                var size = extent >> (int)mip;
                using var consumer = AcquireUtilityContext(0, 0);
                TransitionHostResource(consumer.List, texture, 0, CopySource, subresource: mip);
                RecordHostTextureTransfer(consumer.List, texture, readback, extent * pitch,
                    new HostTextureTransferFootprint(mip, format, (uint)size, (uint)size, pitch, 0), false);
                TransitionHostResource(consumer.List, texture, CopySource, 0, subresource: mip);
                consumer.SubmitAndWait(queue);
                var actual = ReadRasterPixels(readback, size, size, pitch);
                for (var i = 0; i < size * size; i++)
                {
                    for (var channel = 0; channel < 4; channel++)
                    {
                        var want = (int)MathF.Round(expected[mip - 1][i][channel] * 255);
                        if (Math.Abs(actual[i * 4 + channel] - want) > 1)
                        {
                            throw new InvalidOperationException($"R23 wave mip GPU mismatch mip={mip}, texel={i}, channel={channel}; actual={actual[i * 4 + channel]}, expected={want}.");
                        }
                    }
                }
            }
            Console.WriteLine("[graphics-probe] R23 wave mip four-level GPU readback passed.");
        }
        finally
        {
            ReleaseHostObject(readback);
            ReleaseHostObject(rtvHeap);
            ReleaseHostObject(texture);
        }
    }
}
