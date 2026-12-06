// /*
//  * @file SeparableFilterBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\SeparableFilterBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file SeparableFilterBindings.cs
 * @description Resolves the filter's branch-dependent constant and structured buffer views.
 * @author Damon William
 * @date 2026-12-04
 * @details Uses shared view bounds and CPU backing authority; descriptor identity is checked after snapshot.
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster.SeparableFilter.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const uint PlacedFilterSrvKind = 70;

    private const uint OrdinaryFilterSrvKind = 18;

    private const uint DefaultFilterComponentMapping = 5768;

    private const int PlacedViewAddressOffset = 40;

    private const int FilterCountPrefix = SeparableFilterProgram.GuestCountOffset + sizeof(uint);

    // A resource-backed SRV must remain retained for the recorded boundary. Placed SRVs
    // have no resource object and are resolved under the submission-time snapshot contract.
    private static TextureSource? RetainFilterTapSource(
        RecordedCommandState state,
        ulong handle)
    {
        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != OrdinaryFilterSrvKind
            || !TryGetTextureSource(
                state: state,
                handle: handle,
                source: out var source)
            || source is null
            || source.Kind != OrdinaryFilterSrvKind
            || source.Token != token.Id)
        {
            return null;
        }

        state.RetainObject(value: source.Resource);

        return source;
    }

    private static bool TryGatherFilterUpload(
        SeparableFilterDraw draw,
        Span<byte> upload,
        out int count)
    {
        return TryGatherFilterUpload(
            draw: draw,
            upload: upload,
            count: out count,
            reason: out var _);
    }

    private static bool TryGatherFilterUpload(
        SeparableFilterDraw draw,
        Span<byte> upload,
        out int count,
        out string reason)
    {
        // Materialization and resource pointer checks share the host resource gate.
        lock (HostResourceGate)
        {
            return TryGatherFilterUploadCore(
                draw: draw,
                upload: upload,
                count: out count,
                reason: out reason);
        }
    }

    private static bool TryGatherFilterUploadCore(
        SeparableFilterDraw draw,
        Span<byte> upload,
        out int count,
        out string reason)
    {
        count = 0;
        reason = "invalid filter upload or program dimensions";
        var program = draw.Pipeline.Program;

        if (upload.Length < SeparableFilterProgram.HostUploadBytes
            || program.TapLimit is < 1 or > SeparableFilterProgram.MaximumTaps
            || program.StepOffset is not (0 or 4))
        {
            return false;
        }

        upload[..SeparableFilterProgram.HostUploadBytes]
            .Clear();

        if (!TryReadConstantDescriptor(
                address: draw.Parameters,
                minimum: FilterCountPrefix,
                descriptor: out var cbv))
        {
            reason
                = $"count CBV invalid: handle=0x{draw.Parameters:X}; tag=0x{cbv.Tag:X}; size={cbv.Size}; minimum={FilterCountPrefix}";

            return false;
        }

        Span<byte> countBytes = stackalloc byte[sizeof(uint)];

        if (!TryReadCpuShaderInput(
                address: cbv.Address + SeparableFilterProgram.GuestCountOffset,
                destination: countBytes,
                reason: out reason))
        {
            reason = $"count read: {reason}";

            return false;
        }

        var rawCount = BinaryPrimitives.ReadInt32LittleEndian(source: countBytes);

        count = Math.Clamp(
            value: rawCount,
            min: 0,
            max: program.TapLimit);

        if (count != 0)
        {
            // Native code only reaches these two loads when the clamped signed count is positive.
            if (cbv.Size < SeparableFilterProgram.MinimumGuestParameterBytes)
            {
                reason
                    = $"sampling CBV too short: size={cbv.Size}; minimum={SeparableFilterProgram.MinimumGuestParameterBytes}; rawCount={rawCount}; count={count}";

                return false;
            }

            Span<byte> stepBytes = stackalloc byte[sizeof(float)];
            Span<byte> lodBytes = stackalloc byte[sizeof(float)];

            if (!TryReadCpuShaderInput(
                    address: cbv.Address + (uint)program.StepOffset,
                    destination: stepBytes,
                    reason: out reason)
                || !TryReadCpuShaderInput(
                    address: cbv.Address + SeparableFilterProgram.GuestLodOffset,
                    destination: lodBytes,
                    reason: out reason))
            {
                reason = $"sampling parameter read: {reason}";

                return false;
            }

            var step = BinaryPrimitives.ReadSingleLittleEndian(source: stepBytes);
            var lod = BinaryPrimitives.ReadSingleLittleEndian(source: lodBytes);

            if (!float.IsFinite(f: step) || !float.IsFinite(f: lod))
            {
                reason = "nonfinite step or LOD";

                return false;
            }

            if (!TryReadFilterTapView(
                    draw: draw,
                    count: count,
                    destination: upload[SeparableFilterProgram.HostHeaderBytes..],
                    reason: out reason))
            {
                reason = $"tap read (rawCount={rawCount}; count={count}; limit={program.TapLimit}): {reason}";

                return false;
            }

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: upload,
                value: step);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: upload[SeparableFilterProgram.HostLodOffset..],
                value: lod);
        }

        // The guest owns data-race avoidance. Recheck the descriptor after all input reads,
        // including the empty branch; never infer a valid CBV from a previous frame.
        if (!TryReadConstantDescriptor(
                address: draw.Parameters,
                minimum: FilterCountPrefix,
                descriptor: out var liveCbv)
            || !MatchesConstantDescriptor(
                leftDescriptor: cbv,
                rightDescriptor: liveCbv))
        {
            reason = "constant descriptor changed during snapshot";

            return false;
        }

        BinaryPrimitives.WriteInt32LittleEndian(
            destination: upload[sizeof(float)..],
            value: count);

        reason = string.Empty;

        return true;
    }

    private static bool TryReadFilterTapView(
        SeparableFilterDraw draw,
        int count,
        Span<byte> destination,
        out string reason)
    {
        reason = "invalid tap descriptor token";
        var handle = draw.Taps;

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind is not (OrdinaryFilterSrvKind or PlacedFilterSrvKind))
        {
            reason = $"invalid tap token: handle=0x{handle:X}; tag=0x{token.Tag:X}; kind={token.Kind}; id={token.Id}";

            return false;
        }

        ResourceDescription resource;
        ulong address;
        byte[] description;

        if (token.Kind == OrdinaryFilterSrvKind)
        {
            if (draw.RetainedTaps is not { } retained
                || retained.Token != token.Id
                || retained.Description is not { Length: 40 } ordinary
                || !IsTextureSourceCurrent(source: retained))
            {
                reason = "ordinary tap SRV was not retained or changed";

                return false;
            }

            var live = (ResourceObject*)retained.Resource;

            if (live->HostResource != 0 || live->HostWriterQueue != 0)
            {
                reason = "ordinary tap SRV has host backing or a GPU writer";

                return false;
            }

            resource = live->Description;
            address = live->Address;
            description = ordinary;
        }
        else
        {
            DescriptorMetadata? metadata;

            lock (DescriptorGate)
            {
                _ = DescriptorRecords.TryGetValue(
                    key: token.Id,
                    value: out metadata);
            }

            if (metadata is not
                {
                    Kind: PlacedFilterSrvKind, Resource: 0, Counter: 0,
                    Description: { Length: 64 } placed, Extra: { Length: 56 } backing
                })
            {
                reason
                    = $"placed tap metadata unavailable: id={token.Id}; viewBytes={metadata?.Description?.Length}; backingBytes={metadata?.Extra?.Length}";

                return false;
            }

            resource = MemoryMarshal.Read<ResourceDescription>(source: backing);
            address = BinaryPrimitives.ReadUInt64LittleEndian(source: placed.AsSpan(start: PlacedViewAddressOffset));
            description = placed;
        }

        var view = MemoryMarshal.Read<D3D12_SHADER_RESOURCE_VIEW_DESC>(source: description);

        if (!StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: SeparableFilterProgram.TapBytes,
                count: (uint)count,
                prefix: out var prefix)
            || prefix.Bytes > (ulong)destination.Length)
        {
            var buffer = view.Anonymous.Buffer;

            reason
                = $"tap view invalid: kind={token.Kind}; id={token.Id}; format={view.Format}; dimension={view.ViewDimension}; mapping={view.Shader4ComponentMapping}; first={buffer.FirstElement}; elements={buffer.NumElements}; stride={buffer.StructureByteStride}; flags={buffer.Flags}; resourceWidth={resource.Width}; resourceLayout={resource.Layout}";

            return false;
        }

        var taps = destination[..(int)prefix.Bytes];

        if (!TryReadCpuShaderInput(
                address: prefix.Start,
                destination: taps,
                reason: out reason))
        {
            return false;
        }

        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken current)
            || current.Id != token.Id
            || current.Kind != token.Kind
            || current.Tag != token.Tag
            || (token.Kind == OrdinaryFilterSrvKind && !IsTextureSourceCurrent(source: draw.RetainedTaps!)))
        {
            reason = "tap descriptor changed during snapshot";

            return false;
        }

        foreach (var parameter in MemoryMarshal.Cast<byte, float>(span: taps))
        {
            if (!float.IsFinite(f: parameter))
            {
                reason = "nonfinite tap component";

                return false;
            }
        }

        return true;
    }
}
