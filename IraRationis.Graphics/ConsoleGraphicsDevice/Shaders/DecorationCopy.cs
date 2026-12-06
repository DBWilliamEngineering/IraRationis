// /*
//  * @file DecorationCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\DecorationCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string DecorationCopyRootHash =
        "D399D9BE39959CB1DA8E8EF936A7DA25519F9139C0DA0E78FAF4406DF1924076";

    private static bool RejectDecorationCopy(
        string reason)
    {
        Console.Error.WriteLine(value: $"[graphics] IRX-GFX-COMPUTE-R19: REFUSED identity copy: {reason}.");

        return false;
    }

    private static bool TryRecordDecorationCopy(
        nint self,
        RecordedCommandState state,
        ComputePipelineState metadata,
        uint x,
        uint y,
        uint z,
        uint flags)
    {
        if (_host == null
            || Host(value: self) == 0
            || !CanExecuteDirectCompute(list: self)
            || x is 0 or > 65535
            || y is 0 or > 65535
            || z != 1
            || flags != 0
            || state.Compute.Signature != metadata.Root
            || !IsRootSignature(value: metadata.Root)
            || state.Compute.Tables.Count != 2
            || !state.Compute.Tables.ContainsKey(key: 0)
            || !state.Compute.Tables.TryGetValue(
                key: 1,
                value: out var table)
            || table == 0
            || table > (ulong)nint.MaxValue - 64
            || state.Compute.Constants.Count != 0
            || state.Compute.Views.Count != 0)
        {
            return RejectDecorationCopy(reason: "dispatch or root binding differs from captured contract");
        }

        var root = RootSignatureBlob(value: metadata.Root);

        if (root.Length != 7600
            || Convert.ToHexString(inArray: SHA256.HashData(source: root)) != DecorationCopyRootHash)
        {
            return RejectDecorationCopy(reason: "root signature identity mismatch");
        }

        if (!TryReadMappingRecord(
                address: table,
                result: out DescriptorToken inputToken)
            || inputToken.Tag != DescriptorTag
            || inputToken.Kind != 18
            || !TryGetTextureSource(
                state: state,
                handle: table,
                source: out var input)
            || input == null
            || !TryReadMappingRecord(
                address: table + 32,
                result: out DescriptorToken outputToken)
            || outputToken.Tag != DescriptorTag
            || outputToken.Kind != 19)
        {
            return RejectDecorationCopy(reason: "ordinary SRV/UAV token unavailable");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: outputToken.Id,
                value: out record);
        }

        if (record is not { Kind: 19 } || record.Counter != 0 || !IsResource(value: record.Resource))
        {
            return RejectDecorationCopy(reason: "UAV metadata unavailable or unsupported counter");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;

        if (destination->Generation != record.ResourceGeneration || source == destination)
        {
            return RejectDecorationCopy(reason: "stale or identical resource identity");
        }

        if (!TryGetIdentityCopyMips(
                srv: input.Description,
                uav: record.Description,
                sourceMip: out var sourceMip,
                destinationMip: out var destinationMip))
        {
            return RejectDecorationCopy(reason: "SRV/UAV view is not a single linear RGBA8 mip with identity mapping");
        }

        if (!IsIdentityCopySurface(description: source->Description)
            || !IsIdentityCopySurface(description: destination->Description)
            || (destination->Description.Flags & 4U) == 0
            || !CanCopyColorMips(
                source: source->Description,
                sourceMip: sourceMip,
                destination: destination->Description,
                destinationMip: destinationMip))
        {
            return RejectDecorationCopy(
                reason: $"surface mismatch: source={source->Description.Format}/{sourceMip}, "
                + $"destination={destination->Description.Format}/{destinationMip}, "
                + $"quality={source->Description.SampleQuality}/{destination->Description.SampleQuality}");
        }

        var width = Math.Max(
            val1: 1UL,
            val2: source->Description.Width >> (int)sourceMip);

        var height = Math.Max(
            val1: 1U,
            val2: source->Description.Height >> (int)sourceMip);

        // The verified native shader does not bounds-check. Only lower complete,
        // exact-coverage dispatches; never enlarge a partial dispatch into a copy.
        if ((ulong)x * IdentityImageCopyCompiler.ThreadsX != width
            || (ulong)y * IdentityImageCopyCompiler.ThreadsY != height)
        {
            return RejectDecorationCopy(reason: $"dispatch coverage differs from selected mip: {width}x{height}");
        }

        if (!TryProveTextureTransferBacking(
                source: source,
                destination: destination,
                proof: out var backing,
                reason: out var backingReason))
        {
            return RejectDecorationCopy(
                reason: $"backing admission: {backingReason}; "
                + $"sourceGeneration={source->Generation}; destinationGeneration={destination->Generation}");
        }

        var output = new TextureSource(
            Handle: table + 32,
            Token: outputToken.Id,
            Kind: outputToken.Kind,
            Resource: record.Resource,
            Generation: destination->Generation,
            Description: record.Description);

        if (!TryRecordGpuTextureTransfer(
                self: self,
                destination: destination,
                source: source,
                subresources: new GpuTextureSubresourceCopy(
                    Source: sourceMip,
                    Destination: destinationMip),
                decorationInput: input,
                decorationOutput: output,
                backingProof: backing))
        {
            return RejectDecorationCopy(
                reason: "ordered mip transfer admission failed (list, extent, alias or boundary budget)");
        }

        TraceGraphicsSuccess(
            message: $"[graphics] IRX-GFX-COMPUTE-R19: RECORDED identity copy {width}x{height} "
            + $"RGBA8_UNORM mip {sourceMip} -> {destinationMip}; backing={backingReason}.");

        return true;
    }

    private static bool IsIdentityCopySurface(
        in ResourceDescription description)
    {
        return description.Format is HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb
            && description.Dimension == 3
            && description.DepthOrArraySize == 1
            && description.MipLevels is > 0 and <= 15
            && description.SampleCount == 1
            && description.SampleQuality == 0
            && description.Layout == 0
            && (description.Flags & 0xAU) == 0
            && (description.Flags & 5U) != 0;
    }

    private static bool TryGetIdentityCopyMips(
        byte[]? srv,
        byte[]? uav,
        out uint sourceMip,
        out uint destinationMip)
    {
        sourceMip = destinationMip = 0;

        if (srv is not { Length: 40 }
            || uav is not { Length: 40 }
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 0)
            != 28
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 4)
            != 4
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 8)
            != 5768
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 20)
            != 1
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 24)
            != 0
            || ReadDescriptorUInt32(
                bytes: srv,
                offset: 28)
            != 0
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 0)
            != 28
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 4)
            != 4
            || ReadDescriptorUInt32(
                bytes: uav,
                offset: 12)
            != 0)
        {
            return false;
        }

        sourceMip = ReadDescriptorUInt32(
            bytes: srv,
            offset: 16);

        destinationMip = ReadDescriptorUInt32(
            bytes: uav,
            offset: 8);

        return true;
    }
}
