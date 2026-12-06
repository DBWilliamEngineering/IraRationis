// /*
//  * @file MultisampleColorPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\MultisampleColorPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file MultisampleColorPolicy.cs
 * @description Validates the color resource and subresource shapes for a host multisample resolve.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources;

internal static class MultisampleColorPolicy
{
    private const uint RenderTarget = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;

    private const uint DepthStencil = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;

    private const uint UnorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

    internal static bool IsSource(
        in ResourceDescription description)
    {
        return IsSingleColorSubresource(description: description)
            && description.SampleCount is 2 or 4 or 8
            && (description.Flags & (RenderTarget | UnorderedAccess)) == RenderTarget
            && description.Layout == (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_UNKNOWN
            && HostTextureViewFormats.IsSampledColorFormat(format: description.Format);
    }

    internal static bool CanResolve(
        in ResourceDescription source,
        uint sourceSubresource,
        in ResourceDescription destination,
        uint destinationSubresource,
        uint format)
    {
        return sourceSubresource == 0
            && destinationSubresource == 0
            && IsSource(description: source)
            && IsSingleColorSubresource(description: destination)
            && destination.SampleCount == 1
            && (destination.Flags & (RenderTarget | UnorderedAccess)) != 0
            && destination.Layout == (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_UNKNOWN
            && source.Width == destination.Width
            && source.Height == destination.Height
            && source.Format == format
            && HostTextureViewFormats.IsCompatible(
                guest: destination,
                viewFormat: format);
    }

    private static bool IsSingleColorSubresource(
        in ResourceDescription description)
    {
        return description.Dimension == (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D
            && description.Width != 0
            && description.Height != 0
            && description.DepthOrArraySize == 1
            && description.MipLevels == 1
            && description.SampleQuality == 0
            && (description.Flags & DepthStencil) == 0;
    }
}
