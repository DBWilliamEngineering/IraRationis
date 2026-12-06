// /*
//  * @file ComputeBufferViewLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\ComputeBufferViewLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    internal static bool TryRead(
        in ResourceDescription resource,
        ulong address,
        in D3D12_SHADER_RESOURCE_VIEW_DESC view,
        out ComputeBufferView result)
    {
        result = default(ComputeBufferView);
        var buffer = view.Anonymous.Buffer;

        return view.ViewDimension == D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER
            && TryRead(
                resource: resource,
                address: address,
                format: view.Format,
                firstElement: buffer.FirstElement,
                elements: buffer.NumElements,
                stride: buffer.StructureByteStride,
                flags: (uint)buffer.Flags,
                writable: false,
                result: out result);
    }

    internal static bool TryRead(
        in ResourceDescription resource,
        ulong address,
        in D3D12_UNORDERED_ACCESS_VIEW_DESC view,
        out ComputeBufferView result)
    {
        result = default(ComputeBufferView);
        var buffer = view.Anonymous.Buffer;

        return view.ViewDimension == D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            && buffer.CounterOffsetInBytes == 0
            && TryRead(
                resource: resource,
                address: address,
                format: view.Format,
                firstElement: buffer.FirstElement,
                elements: buffer.NumElements,
                stride: buffer.StructureByteStride,
                flags: (uint)buffer.Flags,
                writable: true,
                result: out result);
    }

    private static bool TryRead(
        in ResourceDescription resource,
        ulong address,
        DXGI_FORMAT format,
        ulong firstElement,
        uint elements,
        uint stride,
        uint flags,
        bool writable,
        out ComputeBufferView result)
    {
        result = default(ComputeBufferView);

        (var shape, var elementBytes) = DescribeElements(
            format: format,
            stride: stride,
            flags: flags);

        if (resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER
            || resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN
            || resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR
            || resource.Height != 1
            || resource.DepthOrArraySize != 1
            || resource.MipLevels != 1
            || resource.SampleCount != 1
            || resource.SampleQuality != 0
            || address % sizeof(uint) != 0
            || (writable
                && (resource.Flags & (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS) == 0)
            || !GuestBufferRange.TryCreate(
                address: address,
                allocationBytes: resource.Width,
                firstElement: firstElement,
                elements: elements,
                elementBytes: elementBytes,
                range: out var range))
        {
            return false;
        }

        result = new ComputeBufferView(
            Range: range,
            Shape: shape,
            ElementBytes: elementBytes,
            Writable: writable);

        return true;
    }

    private static (PipelineResourceShape Shape, uint ElementBytes) DescribeElements(
        DXGI_FORMAT format,
        uint stride,
        uint flags)
    {
        const uint rawBufferFlag = (uint)D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        return (format, stride, flags) switch
        {
            (DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, 0, rawBufferFlag) =>
                (PipelineResourceShape.RawBuffer, sizeof(uint)),
            (DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, > 0 and <= MaximumStructureStride, 0) when stride % sizeof(uint) == 0 =>
                (PipelineResourceShape.StructuredBuffer, stride),
            (DXGI_FORMAT.DXGI_FORMAT_R32_UINT
                or DXGI_FORMAT.DXGI_FORMAT_R32_SINT
                or DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, 0, 0) =>
                (PipelineResourceShape.TypedBuffer, sizeof(uint)),
            var _ => default((PipelineResourceShape Shape, uint ElementBytes))
        };
    }
}
