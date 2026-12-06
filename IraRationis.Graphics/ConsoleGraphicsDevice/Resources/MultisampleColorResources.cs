// /*
//  * @file MultisampleColorResources.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Resources\MultisampleColorResources.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file MultisampleColorResources.cs
 * @description Queries adapter support and allocation size for color multisample resources.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool SupportsHostMultisampleColor(
        in ResourceDescription description)
    {
        if (_host == null
            || !MultisampleColorPolicy.IsSource(description: description)
            || !SupportsHostTextureAccess(
                format: description.Format,
                requiredSupport: D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_RENDER_TARGET
                | D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_MULTISAMPLE_RENDERTARGET))
        {
            return false;
        }

        var quality = new D3D12_FEATURE_DATA_MULTISAMPLE_QUALITY_LEVELS
        {
            Format = (DXGI_FORMAT)description.Format,
            SampleCount = description.SampleCount,
            Flags = D3D12_MULTISAMPLE_QUALITY_LEVEL_FLAGS.D3D12_MULTISAMPLE_QUALITY_LEVELS_FLAG_NONE
        };

        var result = (int)_host->CheckFeatureSupport(
            Feature: D3D12_FEATURE.D3D12_FEATURE_MULTISAMPLE_QUALITY_LEVELS,
            pFeatureSupportData: &quality,
            FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_MULTISAMPLE_QUALITY_LEVELS));

        return result >= 0 && description.SampleQuality < quality.NumQualityLevels;
    }

    private static bool TryGetHostMultisampleCharge(
        in ResourceDescription description,
        out ulong bytes)
    {
        bytes = 0;

        if (!SupportsHostMultisampleColor(description: description))
        {
            return false;
        }

        var hostDescription = new D3D12_RESOURCE_DESC
        {
            Dimension = (D3D12_RESOURCE_DIMENSION)description.Dimension,
            Alignment = description.Alignment,
            Width = description.Width,
            Height = description.Height,
            DepthOrArraySize = description.DepthOrArraySize,
            MipLevels = description.MipLevels,
            Format = (DXGI_FORMAT)description.Format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = description.SampleCount, Quality = description.SampleQuality },
            Layout = (D3D12_TEXTURE_LAYOUT)description.Layout,
            Flags = (D3D12_RESOURCE_FLAGS)description.Flags
        };

        const uint singleAdapterVisibility = 0;

        var visibleNodes = _host->GetNodeCount() == 1
            ? singleAdapterVisibility
            : PrimaryNodeMask;

        var allocation = _host->GetResourceAllocationInfo(
            visibleMask: visibleNodes,
            numResourceDescs: 1,
            pResourceDescs: &hostDescription);

        bytes = allocation.SizeInBytes;

        return bytes is > 0 and < ulong.MaxValue;
    }
}
