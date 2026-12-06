// /*
//  * @file StencilPlaneViewPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\StencilPlaneViewPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources;

/// <summary>Stencil-plane view admission separate from the existing depth-plane policy.</summary>
internal static class StencilPlaneViewPolicy
{
    internal const uint Format = (uint)DXGI_FORMAT.DXGI_FORMAT_X32_TYPELESS_G8X24_UINT;

    internal const uint DefaultMapping = 5768;

    internal const uint Plane = 1;

    internal static bool TryResolve(
        in ResourceDescription storage,
        ReadOnlySpan<byte> descriptor,
        out uint subresource)
    {
        subresource = 0;

        if (storage.Format != HostTextureViewFormats.DepthStencilTypeless
            || storage.Dimension != 3
            || storage.Width is 0 or > 16384
            || storage.Height is 0 or > 16384
            || storage.DepthOrArraySize != 1
            || storage.MipLevels != 1
            || storage.SampleCount != 1
            || storage.SampleQuality != 0
            || storage.Layout != 0
            || (storage.Flags & 10U) != 2
            || descriptor.Length != 40)
        {
            return false;
        }

        if (Word(
                descriptor: descriptor,
                offset: 0)
            != Format
            || Word(
                descriptor: descriptor,
                offset: 4)
            != 4
            || Word(
                descriptor: descriptor,
                offset: 8)
            != DefaultMapping
            || Word(
                descriptor: descriptor,
                offset: 16)
            != 0
            || Word(
                descriptor: descriptor,
                offset: 20) is not (1 or uint.MaxValue)
            || Word(
                descriptor: descriptor,
                offset: 24)
            != Plane
            || Word(
                descriptor: descriptor,
                offset: 28)
            != 0)
        {
            return false;
        }

        subresource = Plane; // Single mip and slice: D3D12CalcSubresource(0,0,1,1,1).

        return true;
    }

    internal static D3D12_SHADER_RESOURCE_VIEW_DESC CreateHostView()
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = (DXGI_FORMAT)Format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = DefaultMapping
        };

        view.Anonymous.Texture2D.MipLevels = 1;
        view.Anonymous.Texture2D.PlaneSlice = Plane;

        return view;
    }

    private static uint Word(
        ReadOnlySpan<byte> descriptor,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: descriptor[offset..]);
    }
}
