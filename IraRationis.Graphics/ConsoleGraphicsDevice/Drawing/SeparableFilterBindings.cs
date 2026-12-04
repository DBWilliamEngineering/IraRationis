/*
 * @file SeparableFilterBindings.cs
 * @description Resolves the filter's live constant and placed structured buffer views.
 * @author Damon William
 * @date 2026-12-04
 * @details Only reads the finite, initialized tap prefix admitted by the shader and bounded by the actual view.
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Raster.SeparableFilter.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint PlacedFilterSrvKind = 70;
    private const uint DefaultFilterComponentMapping = 5768;
    private const int PlacedViewAddressOffset = 40;

    private static bool TryGatherFilterUpload(SeparableFilterDraw draw, Span<byte> upload, out int count)
    {
        count = 0;
        var program = draw.Pipeline.Program;
        Span<byte> scalar = stackalloc byte[SeparableFilterProgram.MinimumGuestParameterBytes];

        if (!TryReadConstantDescriptor(draw.Parameters, SeparableFilterProgram.MinimumGuestParameterBytes, out var cbv)
            ||
            !TryReadGuestMemory(cbv.Address, scalar) ||
            !TryReadConstantDescriptor(draw.Parameters, SeparableFilterProgram.MinimumGuestParameterBytes,
                out var liveCbv) ||
            !MatchesConstantDescriptor(cbv, liveCbv))
        {
            return false;
        }

        count = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(scalar[SeparableFilterProgram.GuestCountOffset..]),
            0, program.TapLimit);
        var step = BinaryPrimitives.ReadSingleLittleEndian(scalar[program.StepOffset..]);
        var lod = BinaryPrimitives.ReadSingleLittleEndian(scalar[SeparableFilterProgram.GuestLodOffset..]);

        if (count != 0 && (!float.IsFinite(step) || !float.IsFinite(lod) ||
                           !TryReadFilterTapView(draw.Taps, count, upload[SeparableFilterProgram.HostHeaderBytes..])))
        {
            return false;
        }

        BinaryPrimitives.WriteSingleLittleEndian(upload, step);
        BinaryPrimitives.WriteInt32LittleEndian(upload[sizeof(float)..], count);
        BinaryPrimitives.WriteSingleLittleEndian(upload[SeparableFilterProgram.HostLodOffset..], lod);

        return true;
    }

    private static bool TryReadFilterTapView(ulong handle, int count, Span<byte> destination)
    {
        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag ||
            token.Kind != PlacedFilterSrvKind)
        {
            return false;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }

        if (metadata is not
            {
                Kind: PlacedFilterSrvKind, Resource: 0, Counter: 0,
                Description: { Length: 64 } description, Extra: { Length: 56 } backing
            })
        {
            return false;
        }

        var view = MemoryMarshal.Read<D3D12_SHADER_RESOURCE_VIEW_DESC>(description);
        var resource = MemoryMarshal.Read<ResourceDescription>(backing);
        var buffer = view.Anonymous.Buffer;
        var address = BinaryPrimitives.ReadUInt64LittleEndian(description.AsSpan(PlacedViewAddressOffset));
        var byteCount = count * SeparableFilterProgram.TapBytes;

        if (view is not
            {
                Format: DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
                ViewDimension: D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
                Shader4ComponentMapping: DefaultFilterComponentMapping
            } ||
            buffer.Flags != D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_NONE ||
            buffer.StructureByteStride != SeparableFilterProgram.TapBytes || buffer.NumElements < (uint)count ||
            resource.Dimension != (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER ||
            resource.Format != (uint)DXGI_FORMAT.DXGI_FORMAT_UNKNOWN ||
            resource.Layout != (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR ||
            (ulong)buffer.NumElements * SeparableFilterProgram.TapBytes > resource.Width ||
            buffer.FirstElement > resource.Width / SeparableFilterProgram.TapBytes - buffer.NumElements ||
            address == 0 || address > (ulong)nint.MaxValue || resource.Width > (ulong)nint.MaxValue - address ||
            byteCount > destination.Length)
        {
            return false;
        }

        var taps = destination[..byteCount];
        var offset = buffer.FirstElement * SeparableFilterProgram.TapBytes;

        if (!TryReadGuestMemory(address + offset, taps) ||
            !TryReadMappingRecord(handle, out DescriptorToken current) ||
            current.Id != token.Id || current.Kind != token.Kind || current.Tag != token.Tag)
        {
            return false;
        }

        foreach (var parameter in MemoryMarshal.Cast<byte, float>(taps))
        {
            if (!float.IsFinite(parameter))
            {
                return false;
            }
        }

        return true;
    }
}
