// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources;

/// <summary>Normalizes buffer UAV storage independently of resource ownership and shader addressing.</summary>
internal static class CpuBufferUavLayout
{
    internal const int MaximumViewBytes = 16 * 1024 * 1024;
    internal const uint MaximumStructureStride = 2048;

    // firstRecordBytes is nonzero only for a proven single-lane unformatted store.
    // It permits raw native addressing through a structured descriptor without permitting
    // arbitrary indexed/strided instructions to reinterpret a structured element.
    internal static bool TryNormalize(in D3D12_UNORDERED_ACCESS_VIEW_DESC view, in ResourceDescription resource,
        ulong address, uint structureStride, DXGI_FORMAT? typedFormat, uint allowedAdditionalFlags,
        uint firstRecordBytes, out ulong start, out int bytes)
    {
        start = 0;
        bytes = 0;
        const uint unorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

        if (view.ViewDimension != D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER ||
            resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            resource.Height != 1 || resource.DepthOrArraySize != 1 || resource.MipLevels != 1 ||
            resource.SampleCount != 1 || resource.SampleQuality != 0 ||
            (resource.Flags != unorderedAccess && resource.Flags != (unorderedAccess | allowedAdditionalFlags)) ||
            address == 0 || (address & (sizeof(uint) - 1)) != 0 || address > (ulong)nint.MaxValue ||
            resource.Width > (ulong)nint.MaxValue - address ||
            (firstRecordBytes & (sizeof(uint) - 1)) != 0 ||
            (typedFormat.HasValue && (structureStride != 0 || firstRecordBytes != 0 ||
                                       typedFormat != DXGI_FORMAT.DXGI_FORMAT_R32_UINT)))
        {
            return false;
        }

        var buffer = view.Anonymous.Buffer;

        if (structureStride == 0 && firstRecordBytes != 0 && !typedFormat.HasValue &&
            view.Format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN)
        {
            structureStride = buffer.StructureByteStride;

            if (structureStride == 0)
            {
                return false;
            }
        }

        if (structureStride != 0 && (structureStride > MaximumStructureStride ||
                                     (structureStride & (sizeof(uint) - 1)) != 0 ||
                                     firstRecordBytes > structureStride))
        {
            return false;
        }

        var raw = structureStride == 0 && !typedFormat.HasValue;
        var elementBytes = structureStride == 0 ? (uint)sizeof(uint) : structureStride;
        var expectedFormat = typedFormat ?? (raw ? DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN);
        var expectedFlags = raw ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW :
            D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        var length = (ulong)buffer.NumElements * elementBytes;

        if (view.Format != expectedFormat || buffer.Flags != expectedFlags ||
            buffer.StructureByteStride != structureStride || buffer.CounterOffsetInBytes != 0 ||
            length is 0 or > MaximumViewBytes || length < firstRecordBytes || length > resource.Width ||
            buffer.FirstElement > (resource.Width - length) / elementBytes)
        {
            return false;
        }

        start = address + buffer.FirstElement * elementBytes;
        bytes = (int)length;

        return true;
    }
}
