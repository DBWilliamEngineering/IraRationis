/*
 * @file ComputeBufferViewLayout.cs
 * @description Identifies bounded raw, structured and typed intervals in compute buffer descriptors.
 * @author Damon William
 * @date 2026-12-04
 * @details Byte intervals identify overlap in guest virtual addresses. Submission still proves the backing identity and queue order.
 */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Containers.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Resources;

internal static class ComputeBufferViewLayout
{
    private const uint MaximumStructureStride = 2048;

    internal static bool TryRead(in ResourceDescription resource, ulong address, in D3D12_SHADER_RESOURCE_VIEW_DESC view,
        out ComputeBufferView result)
    {
        result = default;
        var buffer = view.Anonymous.Buffer;

        return view.ViewDimension == D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER &&
               TryRead(resource, address, view.Format, buffer.FirstElement, buffer.NumElements, buffer.StructureByteStride,
                   (uint)buffer.Flags, false, out result);
    }

    internal static bool TryRead(in ResourceDescription resource, ulong address, in D3D12_UNORDERED_ACCESS_VIEW_DESC view,
        out ComputeBufferView result)
    {
        result = default;
        var buffer = view.Anonymous.Buffer;

        return view.ViewDimension == D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER &&
               buffer.CounterOffsetInBytes == 0 &&
               TryRead(resource, address, view.Format, buffer.FirstElement, buffer.NumElements, buffer.StructureByteStride,
                   (uint)buffer.Flags, true, out result);
    }

    private static bool TryRead(in ResourceDescription resource, ulong address, DXGI_FORMAT format,
        ulong firstElement, uint elements, uint stride, uint flags, bool writable, out ComputeBufferView result)
    {
        result = default;
        var (shape, elementBytes) = DescribeElements(format, stride, flags);

        if (resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            resource.Height != 1 || resource.DepthOrArraySize != 1 || resource.MipLevels != 1 ||
            resource.SampleCount != 1 || resource.SampleQuality != 0 ||
            address % sizeof(uint) != 0 ||
            (writable && (resource.Flags & (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS) == 0) ||
            !GuestBufferRange.TryCreate(address, resource.Width, firstElement, elements, elementBytes, out var range))
        {
            return false;
        }

        result = new ComputeBufferView(range, shape, elementBytes, writable);

        return true;
    }

    private static (PipelineResourceShape Shape, uint ElementBytes) DescribeElements(DXGI_FORMAT format,
        uint stride, uint flags)
    {
        const uint rawBufferFlag = (uint)D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        return (format, stride, flags) switch
        {
            (DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, 0, rawBufferFlag) =>
                (PipelineResourceShape.RawBuffer, sizeof(uint)),
            (DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, > 0 and <= MaximumStructureStride, 0) when stride % sizeof(uint) == 0 =>
                (PipelineResourceShape.StructuredBuffer, stride),
            (DXGI_FORMAT.DXGI_FORMAT_R32_UINT or DXGI_FORMAT.DXGI_FORMAT_R32_SINT or DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, 0, 0) =>
                (PipelineResourceShape.TypedBuffer, sizeof(uint)),
            _ => default
        };
    }
}
