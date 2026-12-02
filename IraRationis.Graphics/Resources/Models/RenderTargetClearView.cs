/*
 * @file RenderTargetClearView.cs
 * @description Identifies the mip and array slice range written by a color clear.
 * @author Damon William
 * @date 2026-11-29
 */

using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources.Models;

internal readonly record struct RenderTargetClearView(
    D3D12_RTV_DIMENSION Dimension,
    uint Mip,
    uint FirstSlice,
    uint SliceCount)
{
    internal static RenderTargetClearView SingleTexture
    {
        get;
    } =
        new(D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D, 0, 0, 1);

    internal static RenderTargetClearView MultisampleTexture
    {
        get;
    } =
        new(D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DMS, 0, 0, 1);

    internal bool CoversAllSubresources(in ResourceDescription texture)
    {
        return Mip == 0 && texture.MipLevels == 1 && FirstSlice == 0 && SliceCount == texture.DepthOrArraySize;
    }

    internal D3D12_RENDER_TARGET_VIEW_DESC CreateHostView(uint format)
    {
        var view = new D3D12_RENDER_TARGET_VIEW_DESC { Format = (DXGI_FORMAT)format, ViewDimension = Dimension };

        if (Dimension == D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DARRAY)
        {
            view.Anonymous.Texture2DArray = new D3D12_TEX2D_ARRAY_RTV
                { MipSlice = Mip, FirstArraySlice = FirstSlice, ArraySize = SliceCount };
        }
        else if (Dimension == D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D)
        {
            view.Anonymous.Texture2D.MipSlice = Mip;
        }

        return view;
    }
}
