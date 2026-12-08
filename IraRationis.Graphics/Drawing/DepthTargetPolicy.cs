// /*
//  * @file DepthTargetPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\DepthTargetPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Drawing;

internal static class DepthTargetPolicy
{
    private const uint DepthStencilStateKind = 21;

    private const int DepthStencilRecordBytes = 64;

    private const int DepthEnableOffset = 4;

    private const int DepthWriteMaskOffset = 8;

    private const float DefaultMinimumDepth = 0.0f;

    private const float DefaultMaximumDepth = 1.0f;

    private const float DepthBoundsEndpointTolerance = 1.0e-7f;

    internal static bool IsEffectivelyDefaultBounds(
        float minimum,
        float maximum)
    {
        return minimum >= DefaultMinimumDepth
            && minimum - DefaultMinimumDepth <= DepthBoundsEndpointTolerance
            && maximum <= DefaultMaximumDepth
            && DefaultMaximumDepth - maximum <= DepthBoundsEndpointTolerance;
    }

    internal static bool WritesDepth(
        GraphicsPipelineMetadata pipeline)
    {
        var depth = pipeline.State.SingleOrDefault(predicate: static record => record.Kind == DepthStencilStateKind);

        return depth is { Bytes.Length: DepthStencilRecordBytes }
            && BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: DepthEnableOffset)) != 0
            && BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: DepthWriteMaskOffset))
            == (uint)D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL;
    }

    // Conservative write set: a partial draw cannot establish full-plane coverage.
    internal static uint PotentialWritePlanes(GraphicsPipelineMetadata pipeline)
    {
        var depth = pipeline.State.SingleOrDefault(static record => record.Kind == DepthStencilStateKind);
        if (depth is not { Bytes.Length: DepthStencilRecordBytes })
        {
            return 0;
        }
        var bytes = depth.Bytes.AsSpan();
        var planes = WritesDepth(pipeline) ? 1u : 0u;
        // D3D12_DEPTH_STENCIL_DESC1: enable, packed read/write masks and two
        // D3D12_DEPTH_STENCILOP_DESC records. KEEP is 1; any other op may write.
        if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]) != 0 && bytes[21] != 0)
        {
            ReadOnlySpan<int> operations = [24, 28, 32, 40, 44, 48];
            foreach (var offset in operations)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]) != 1)
                {
                    planes |= 2;
                    break;
                }
            }
        }
        return planes;
    }

    internal static bool TryGetHostState(
        GraphicsPipelineMetadata guest,
        bool depthBound,
        out GraphicsPipelineMetadata host)
    {
        host = guest;

        var depth = guest.State.SingleOrDefault(predicate: static record => record.Kind == DepthStencilStateKind);
        var format = guest.State.SingleOrDefault(predicate: static record => record.Kind == 16);

        if (depth is not { Bytes.Length: DepthStencilRecordBytes }
            || format is not { Bytes.Length: 8 }
            || BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes) != DepthStencilStateKind
            || BinaryPrimitives.ReadUInt32LittleEndian(source: format.Bytes) != 16
            || BinaryPrimitives.ReadUInt32LittleEndian(source: format.Bytes.AsSpan(start: 4))
            != (depthBound
                ? 20U
                : 0U)
            || BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 56)) != 0)
        {
            return false;
        }

        if (depthBound)
        {
            return true;
        }

        var depthEnabled
            = BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: DepthEnableOffset));

        var writeMask
            = BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: DepthWriteMaskOffset));

        var comparison = BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 12));
        var stencilEnabled = BinaryPrimitives.ReadUInt32LittleEndian(source: depth.Bytes.AsSpan(start: 16));

        if (depthEnabled > 1 || writeMask > 1 || comparison is < 1 or > 8 || stencilEnabled != 0)
        {
            return false;
        }

        if (depthEnabled == 0 && writeMask == 0)
        {
            return true;
        }

        // Without a depth target the output-merger depth test passes and has no storage to update.
        var hostDepth = (byte[])depth.Bytes.Clone();

        hostDepth
            .AsSpan(
                start: DepthEnableOffset,
                length: 2 * sizeof(uint))
            .Clear();

        var state = guest
            .State.Select(
                selector: record => record.Kind == DepthStencilStateKind
                    ? new PipelineStateRecord(
                        Kind: DepthStencilStateKind,
                        Bytes: hostDepth)
                    : record)
            .ToList();

        host = guest with { State = state };

        return true;
    }
}
