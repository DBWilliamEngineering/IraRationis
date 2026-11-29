// SPDX-License-Identifier: GPL-3.0-or-later
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Shaders.Compute;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string DecorationCopyRootHash =
        "D399D9BE39959CB1DA8E8EF936A7DA25519F9139C0DA0E78FAF4406DF1924076";

    private static bool RejectDecorationCopy(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-GFX-COMPUTE-R19: REFUSED identity copy: {reason}.");

        return false;
    }

    private static bool TryRecordDecorationCopy(nint self, RecordedCommandState state, ComputePipelineState metadata,
        uint x, uint y, uint z, uint flags)
    {
        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 ||
            x is 0 or > 65535 || y is 0 or > 65535 || z != 1 || flags != 0 ||
            state.Compute.Signature != metadata.Root || !IsRootSignature(metadata.Root) ||
            state.Compute.Tables.Count != 2 || !state.Compute.Tables.ContainsKey(0) ||
            !state.Compute.Tables.TryGetValue(1, out var table) || table == 0 ||
            table > (ulong)nint.MaxValue - 64 || state.Compute.Constants.Count != 0 || state.Compute.Views.Count != 0)
        {
            return RejectDecorationCopy("dispatch or root binding differs from captured contract");
        }

        var root = RootSignatureBlob(metadata.Root);

        if (root.Length != 7600 || Convert.ToHexString(SHA256.HashData(root)) != DecorationCopyRootHash)
        {
            return RejectDecorationCopy("root signature identity mismatch");
        }

        if (!TryReadMappingRecord(table, out DescriptorToken inputToken) || inputToken.Tag != DescriptorTag ||
            inputToken.Kind != 18 || !TryGetTextureSource(state, table, out var input) || input == null ||
            !TryReadMappingRecord(table + 32, out DescriptorToken outputToken) || outputToken.Tag != DescriptorTag ||
            outputToken.Kind != 19)
        {
            return RejectDecorationCopy("ordinary SRV/UAV token unavailable");
        }

        DescriptorMetadata? record;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(outputToken.Id, out record);
        }

        if (record is not { Kind: 19 } || record.Counter != 0 || !IsResource(record.Resource))
        {
            return RejectDecorationCopy("UAV metadata unavailable or unsupported counter");
        }

        var source = (ResourceObject*)input.Resource;
        var destination = (ResourceObject*)record.Resource;

        if (destination->Generation != record.ResourceGeneration || source == destination)
        {
            return RejectDecorationCopy("stale or identical resource identity");
        }

        if (!TryGetIdentityCopyMips(input.Description, record.Description, out var sourceMip, out var destinationMip))
        {
            return RejectDecorationCopy("SRV/UAV view is not a single linear RGBA8 mip with identity mapping");
        }

        if (!IsIdentityCopySurface(source->Description) || !IsIdentityCopySurface(destination->Description) ||
            (destination->Description.Flags & 4U) == 0 ||
            !CanCopyColorMips(source->Description, sourceMip, destination->Description, destinationMip))
        {
            return RejectDecorationCopy($"surface mismatch: source={source->Description.Format}/{sourceMip}, " +
                                        $"destination={destination->Description.Format}/{destinationMip}, " +
                                        $"quality={source->Description.SampleQuality}/{destination->Description.SampleQuality}");
        }

        var width = Math.Max(1UL, source->Description.Width >> (int)sourceMip);
        var height = Math.Max(1U, source->Description.Height >> (int)sourceMip);

        // The verified native shader does not bounds-check. Only lower complete,
        // exact-coverage dispatches; never enlarge a partial dispatch into a copy.
        if ((ulong)x * IdentityImageCopyCompiler.ThreadsX != width ||
            (ulong)y * IdentityImageCopyCompiler.ThreadsY != height)
        {
            return RejectDecorationCopy($"dispatch coverage differs from selected mip: {width}x{height}");
        }

        if (!TryProveTextureTransferBacking(source, destination, out var backing, out var backingReason))
        {
            return RejectDecorationCopy($"backing admission: {backingReason}; " +
                                        $"sourceGeneration={source->Generation}; destinationGeneration={destination->Generation}");
        }

        var output = new TextureSource(table + 32, outputToken.Id, outputToken.Kind, record.Resource,
            destination->Generation, record.Description);

        if (!TryRecordGpuTextureTransfer(self, destination, source,
                subresources: new GpuTextureSubresourceCopy(sourceMip, destinationMip), decorationInput: input,
                decorationOutput: output, backingProof: backing))
        {
            return RejectDecorationCopy("ordered mip transfer admission failed (list, extent, alias or boundary budget)");
        }

        TraceGraphicsSuccess($"[graphics] IRX-GFX-COMPUTE-R19: RECORDED identity copy {width}x{height} " +
                             $"RGBA8_UNORM mip {sourceMip} -> {destinationMip}; backing={backingReason}.");

        return true;
    }

    private static bool IsIdentityCopySurface(in ResourceDescription description)
    {
        return (description.Format is HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb) &&
               description.Dimension == 3 && description.DepthOrArraySize == 1 &&
               description.MipLevels is > 0 and <= 15 && description.SampleCount == 1 &&
               description.SampleQuality == 0 && description.Layout == 0 &&
               (description.Flags & 0xAU) == 0 && (description.Flags & 5U) != 0;
    }

    private static bool TryGetIdentityCopyMips(byte[]? srv, byte[]? uav, out uint sourceMip, out uint destinationMip)
    {
        sourceMip = destinationMip = 0;

        if (srv is not { Length: 40 } || uav is not { Length: 40 } ||
            ReadDescriptorUInt32(srv, 0) != 28 || ReadDescriptorUInt32(srv, 4) != 4 ||
            ReadDescriptorUInt32(srv, 8) != 5768 || ReadDescriptorUInt32(srv, 20) != 1 ||
            ReadDescriptorUInt32(srv, 24) != 0 || ReadDescriptorUInt32(srv, 28) != 0 ||
            ReadDescriptorUInt32(uav, 0) != 28 || ReadDescriptorUInt32(uav, 4) != 4 ||
            ReadDescriptorUInt32(uav, 12) != 0)
        {
            return false;
        }

        sourceMip = ReadDescriptorUInt32(srv, 16);
        destinationMip = ReadDescriptorUInt32(uav, 8);

        return true;
    }
}
