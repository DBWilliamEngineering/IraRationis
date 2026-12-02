/*
 * @file DecorationNormalContracts.cs
 * @description Verifies decoration normal bindings, material ranges, and fail-closed packing.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class DecorationNormalContracts
{
    internal static void Run()
    {
        const int recordCount = 3;
        const uint baseExtent = 256;
        const int selectedLayer = 1;
        const int followingLayer = selectedLayer + 1;
        const uint primaryBaseIndex = 101;
        const uint normalBaseIndex = 307;
        const int baseExtentOffset = 0x10;
        const int primaryBaseOffset = 0x20;
        const int normalBaseOffset = 0x30;
        const int beginOffset = 0x78;
        const int endOffset = 0x7C;
        const int materialFlagsOffset = 0x50;
        const int opacityOffset = 0xAC;
        const int saturationOffset = 0xBC;
        const uint bypassProjection = 0x40000000;
        const uint texturedNormal = 0x00200000;
        const uint dependentMask = 0x00000004;
        const int uploadHeaderBytes = 16;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var stride = DecorationAtlasCompiler.MaterialBytes;
        var materials = new byte[recordCount * stride];
        var upload = new byte[DecorationAtlasCompiler.UploadBytes];
        var layer = materials.AsSpan(selectedLayer * stride, stride);

        BinaryPrimitives.WriteUInt32LittleEndian(constants, recordCount);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(baseExtentOffset), baseExtent);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(primaryBaseOffset), primaryBaseIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(normalBaseOffset), normalBaseIndex);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(beginOffset), selectedLayer);
        BinaryPrimitives.WriteUInt32LittleEndian(constants.AsSpan(endOffset), followingLayer);
        BinaryPrimitives.WriteUInt32LittleEndian(layer[materialFlagsOffset..],
            bypassProjection | texturedNormal | DecorationAtlasCompiler.ConstantColor);
        BinaryPrimitives.WriteSingleLittleEndian(layer[opacityOffset..], 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(layer[saturationOffset..], 1.0f);

        if (!DecorationNormalCompiler.TryPack(constants, materials, upload, out var begin, out var end,
                out var primary, out var normal, out var readsPrimary, out var readsNormal, out var reason) ||
            begin != selectedLayer || end != followingLayer || primary != primaryBaseIndex || normal != normalBaseIndex
            ||
            !readsPrimary || !readsNormal || DecorationNormalCompiler.NeedsPrimaryTexture(layer) ||
            !DecorationNormalCompiler.NeedsNormalTexture(layer) ||
            !upload.AsSpan(uploadHeaderBytes, stride).SequenceEqual(layer))
        {
            throw new InvalidOperationException(
                $"Decoration normal packing changed a selected input or layer: {reason}.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(materials.AsSpan(followingLayer * stride + materialFlagsOffset),
            dependentMask);
        upload.AsSpan().Fill(byte.MaxValue);

        if (DecorationNormalCompiler.TryPack(constants, materials, upload, out _, out _, out _, out _, out _, out _,
                out _) || upload.AsSpan().IndexOfAnyExcept(byte.MaxValue) >= 0)
        {
            throw new InvalidOperationException(
                "Decoration normal admitted a dependent mask or partially wrote its upload.");
        }

        Console.WriteLine("Decoration color/normal material and independent texture contracts passed (CPU only).");
    }
}
