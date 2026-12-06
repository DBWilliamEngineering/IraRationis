// /*
//  * @file DecorationNormalContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\DecorationNormalContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

        var layer = materials.AsSpan(
            start: selectedLayer * stride,
            length: stride);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: recordCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: baseExtentOffset),
            value: baseExtent);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: primaryBaseOffset),
            value: primaryBaseIndex);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: normalBaseOffset),
            value: normalBaseIndex);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: beginOffset),
            value: selectedLayer);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: endOffset),
            value: followingLayer);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[materialFlagsOffset..],
            value: bypassProjection | texturedNormal | DecorationAtlasCompiler.ConstantColor);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[opacityOffset..],
            value: 0.5f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[saturationOffset..],
            value: 1.0f);

        if (!DecorationNormalCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                begin: out var begin,
                end: out var end,
                baseColorIndex: out var primary,
                baseNormalIndex: out var normal,
                readsBaseColor: out var readsPrimary,
                readsBaseNormal: out var readsNormal,
                reason: out var reason)
            || begin != selectedLayer
            || end != followingLayer
            || primary != primaryBaseIndex
            || normal != normalBaseIndex
            || !readsPrimary
            || !readsNormal
            || DecorationNormalCompiler.NeedsPrimaryTexture(layer: layer)
            || !DecorationNormalCompiler.NeedsNormalTexture(layer: layer)
            || !upload
                .AsSpan(
                    start: uploadHeaderBytes,
                    length: stride)
                .SequenceEqual(other: layer))
        {
            throw new InvalidOperationException(
                message: $"Decoration normal packing changed a selected input or layer: {reason}.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: materials.AsSpan(start: followingLayer * stride + materialFlagsOffset),
            value: dependentMask);

        upload
            .AsSpan()
            .Fill(value: byte.MaxValue);

        if (DecorationNormalCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                begin: out var _,
                end: out var _,
                baseColorIndex: out var _,
                baseNormalIndex: out var _,
                readsBaseColor: out var _,
                readsBaseNormal: out var _,
                reason: out var _)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0)
        {
            throw new InvalidOperationException(
                message: "Decoration normal admitted a dependent mask or partially wrote its upload.");
        }

        Console.WriteLine(
            value: "Decoration color/normal material and independent texture contracts passed (CPU only).");
    }
}
