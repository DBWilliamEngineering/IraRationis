// /*
//  * @file CpuBufferUavLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\CpuBufferUavLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
    internal static bool TryNormalize(
        in D3D12_UNORDERED_ACCESS_VIEW_DESC view,
        in ResourceDescription resource,
        ulong address,
        uint structureStride,
        DXGI_FORMAT? typedFormat,
        uint allowedAdditionalFlags,
        uint firstRecordBytes,
        out ulong start,
        out int bytes)
    {
        start = 0;
        bytes = 0;
        const uint unorderedAccess = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

        if (view.ViewDimension != D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            || resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER
            || resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN
            || resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR
            || resource.Height != 1
            || resource.DepthOrArraySize != 1
            || resource.MipLevels != 1
            || resource.SampleCount != 1
            || resource.SampleQuality != 0
            || (resource.Flags != unorderedAccess && resource.Flags != (unorderedAccess | allowedAdditionalFlags))
            || (address & (sizeof(uint) - 1)) != 0
            || (firstRecordBytes & (sizeof(uint) - 1)) != 0
            || (typedFormat.HasValue
                && (structureStride != 0 || firstRecordBytes != 0 || typedFormat != DXGI_FORMAT.DXGI_FORMAT_R32_UINT)))
        {
            return false;
        }

        var buffer = view.Anonymous.Buffer;

        if (structureStride == 0
            && firstRecordBytes != 0
            && !typedFormat.HasValue
            && view.Format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN)
        {
            structureStride = buffer.StructureByteStride;

            if (structureStride == 0)
            {
                return false;
            }
        }

        if (structureStride != 0
            && (structureStride > MaximumStructureStride
                || (structureStride & (sizeof(uint) - 1)) != 0
                || firstRecordBytes > structureStride))
        {
            return false;
        }

        var raw = structureStride == 0 && !typedFormat.HasValue;

        var elementBytes = structureStride == 0
            ? sizeof(uint)
            : structureStride;

        var expectedFormat = typedFormat
            ?? (raw
                ? DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS
                : DXGI_FORMAT.DXGI_FORMAT_UNKNOWN);

        var expectedFlags = raw
            ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
            : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;

        if (view.Format != expectedFormat
            || buffer.Flags != expectedFlags
            || buffer.StructureByteStride != structureStride
            || buffer.CounterOffsetInBytes != 0
            || !GuestBufferRange.TryCreate(
                address: address,
                allocationBytes: resource.Width,
                firstElement: buffer.FirstElement,
                elements: buffer.NumElements,
                elementBytes: elementBytes,
                range: out var range)
            || range.Bytes > MaximumViewBytes
            || range.Bytes < firstRecordBytes)
        {
            return false;
        }

        start = range.Start;
        bytes = (int)range.Bytes;

        return true;
    }
}
