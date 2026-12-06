// /*
//  * @file RenderTargetClearView.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\RenderTargetClearView.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
        new(
            Dimension: D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D,
            Mip: 0,
            FirstSlice: 0,
            SliceCount: 1);

    internal static RenderTargetClearView MultisampleTexture
    {
        get;
    } =
        new(
            Dimension: D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2DMS,
            Mip: 0,
            FirstSlice: 0,
            SliceCount: 1);

    internal bool CoversAllSubresources(
        in ResourceDescription texture)
    {
        return Mip == 0 && texture.MipLevels == 1 && FirstSlice == 0 && SliceCount == texture.DepthOrArraySize;
    }

    internal D3D12_RENDER_TARGET_VIEW_DESC CreateHostView(
        uint format)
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
