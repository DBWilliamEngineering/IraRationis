// /*
//  * @file DecorationBlendContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\DecorationBlendContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file DecorationBlendContracts.cs
 * @description Verifies admitted material ranges and unsupported program branches.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class DecorationBlendContracts
{
    internal static void Run()
    {
        const int layerCount = 4;
        const uint atlasExtent = 256;
        const int secondaryPackedColor = 0x00400000;
        const int mirrorMaterialX = 0x00000400;
        const int unusedMaterialTag = 0x01000000;
        const int normalTextureFlag = 0x00200000;
        const int unexpectedBlendMode = 0x04000000;
        var constants = new byte[DecorationBlendCompiler.ConstantBytes];
        var materials = new byte[layerCount * DecorationBlendCompiler.MaterialBytes];
        var upload = new byte[DecorationBlendCompiler.UploadBytes];

        Write(
            data: constants,
            offset: 0,
            value: layerCount);

        Write(
            data: constants,
            offset: 0x10,
            value: atlasExtent);

        Write(
            data: constants,
            offset: 0x20,
            value: 101);

        Write(
            data: constants,
            offset: 0x40,
            value: 103);

        Write(
            data: constants,
            offset: 0x7C,
            value: layerCount);

        for (var index = 0; index < layerCount; index++)
        {
            var layer = materials.AsSpan(start: index * DecorationBlendCompiler.MaterialBytes);

            var flags = index == 2
                ? secondaryPackedColor | mirrorMaterialX | unusedMaterialTag
                : secondaryPackedColor;

            Write(
                data: layer,
                offset: 0x50,
                value: (uint)flags);

            Write(
                data: layer,
                offset: 0x64,
                value: 0xFF010203);

            Write(
                data: layer,
                offset: 0xAC,
                value: BitConverter.SingleToUInt32Bits(value: 0.75f));

            Write(
                data: layer,
                offset: 0xBC,
                value: BitConverter.SingleToUInt32Bits(value: 1.0f));

            Write(
                data: layer,
                offset: 0xC8,
                value: BitConverter.SingleToUInt32Bits(value: 1.0f));
        }

        if (!DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var count,
                baseColorIndex: out var primary,
                baseSecondaryIndex: out var secondary,
                reason: out var _)
            || count != layerCount
            || primary != 101
            || secondary != 103
            || BinaryPrimitives.ReadUInt32LittleEndian(source: upload.AsSpan(start: sizeof(uint))) != atlasExtent
            || !upload
                .AsSpan(
                    start: 16,
                    length: materials.Length)
                .SequenceEqual(other: materials))
        {
            throw new InvalidOperationException(
                message: "Decoration blend changed the verified layer order, flags or base inputs.");
        }

        // Captured sparse blend mixes packed and sampled secondary materials.
        var sampled = materials.AsSpan(
            start: DecorationBlendCompiler.MaterialBytes,
            length: DecorationBlendCompiler.MaterialBytes);

        Write(
            data: sampled,
            offset: 0x50,
            value: mirrorMaterialX);

        Write(
            data: sampled,
            offset: DecorationBlendCompiler.SecondaryTextureOffset,
            value: 30);

        Write(
            data: sampled,
            offset: DecorationBlendCompiler.LayerSamplerOffset,
            value: 17);

        Write(
            data: sampled,
            offset: 0xBC,
            value: BitConverter.SingleToUInt32Bits(value: 0.95f));

        Write(
            data: sampled,
            offset: 0xAC,
            value: BitConverter.SingleToUInt32Bits(value: 1.25f));

        if (!DecorationBlendCompiler.NeedsSecondaryTexture(layer: sampled)
            || DecorationBlendCompiler.NeedsSecondaryTexture(
                layer: materials.AsSpan(
                    start: 0,
                    length: DecorationBlendCompiler.MaterialBytes))
            || !DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out count,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var _,
                reason: out var _)
            || count != layerCount
            || !upload
                .AsSpan(
                    start: 16,
                    length: materials.Length)
                .SequenceEqual(other: materials))
        {
            throw new InvalidOperationException(message: "Sparse blend sampled secondary or shared effects rejected.");
        }

        // The sparse pass has no normal output. Preserve its flags and records,
        // but do not let the normal selector affect secondary texture admission.
        // Check all packed/sampled, mirror and unused-tag combinations.
        for (var combination = 0; combination < 8; combination++)
        {
            var packed = (combination & 1) != 0;

            var flags = normalTextureFlag
                | (packed
                    ? secondaryPackedColor
                    : 0)
                | ((combination & 2) != 0
                    ? mirrorMaterialX
                    : 0)
                | ((combination & 4) != 0
                    ? unusedMaterialTag
                    : 0);

            Write(
                data: sampled,
                offset: 0x50,
                value: (uint)flags);

            if (DecorationBlendCompiler.NeedsSecondaryTexture(layer: sampled) == packed
                || !DecorationBlendCompiler.TryPack(
                    constants: constants,
                    materials: materials,
                    upload: upload,
                    layerCount: out count,
                    baseColorIndex: out var _,
                    baseSecondaryIndex: out var _,
                    reason: out var _)
                || count != layerCount
                || !upload
                    .AsSpan(
                        start: 16,
                        length: materials.Length)
                    .SequenceEqual(other: materials))
            {
                throw new InvalidOperationException(
                    message: $"Sparse blend inactive normal selector failed: 0x{flags:X8}.");
            }
        }

        Write(
            data: sampled,
            offset: 0x50,
            value: normalTextureFlag | unexpectedBlendMode);

        upload
            .AsSpan()
            .Fill(value: byte.MaxValue);

        if (DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var _,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var _,
                reason: out var flagReason)
            || !flagReason.Contains(
                value: "unsupported flags=0x04000000",
                comparisonType: StringComparison.Ordinal)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0)
        {
            throw new InvalidOperationException(
                message: "Sparse blend inactive normal selector weakened active flag validation.");
        }

        Write(
            data: sampled,
            offset: 0x50,
            value: normalTextureFlag | mirrorMaterialX);

        Write(
            data: sampled,
            offset: 0xBC,
            value: BitConverter.SingleToUInt32Bits(value: float.NaN));

        upload
            .AsSpan()
            .Fill(value: 0xFF);

        if (DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var _,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var _,
                reason: out var _)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0)
        {
            throw new InvalidOperationException(message: "Sparse blend admitted nonfinite saturation.");
        }

        Write(
            data: sampled,
            offset: 0xBC,
            value: BitConverter.SingleToUInt32Bits(value: 0.95f));

        Write(
            data: materials,
            offset: 0x50,
            value: secondaryPackedColor | unexpectedBlendMode);

        upload
            .AsSpan()
            .Fill(value: 0xFF);

        if (DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var _,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var _,
                reason: out var _)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0)
        {
            throw new InvalidOperationException(
                message: "Decoration blend admitted an unsupported mode or partially wrote its upload.");
        }

        Write(
            data: materials,
            offset: 0x50,
            value: secondaryPackedColor);

        Write(
            data: constants,
            offset: 0x78,
            value: 1);

        if (DecorationBlendCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                layerCount: out var _,
                baseColorIndex: out var _,
                baseSecondaryIndex: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(
                message: "Decoration blend admitted a range that needs the primary base texture.");
        }

        Console.WriteLine(value: "Decoration blend captured-variant material and refusal contracts passed (CPU only).");
    }

    private static void Write(
        Span<byte> data,
        int offset,
        uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: data[offset..],
            value: value);
    }
}
