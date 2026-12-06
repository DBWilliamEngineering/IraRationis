// /*
//  * @file HostTextureViews.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\HostTextureViews.cs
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
    private static void WriteHostTextureShaderView(
        TextureSource source,
        nint host,
        D3D12_CPU_DESCRIPTOR_HANDLE handle)
    {
        var guest = ((ResourceObject*)source.Resource)->Description;

        if (source.Description == null && HostTextureViewFormats.RequiresExplicitDefaultView(guest: guest))
        {
            // A null native SRV cannot inherit a typeless format. Preserve the
            // original guest's typed default and its full single-subresource extent.
            var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)guest.Format,
                ViewDimension = (D3D12_SRV_DIMENSION)4,
                Shader4ComponentMapping = 5768
            };

            view.Anonymous.Texture2D.MipLevels = guest.MipLevels;

            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)host,
                pDesc: &view,
                DestDescriptor: handle);

            return;
        }

        fixed (byte* description = source.Description)
        {
            _host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)host,
                pDesc: (D3D12_SHADER_RESOURCE_VIEW_DESC*)description,
                DestDescriptor: handle);
        }
    }
}
