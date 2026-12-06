// /*
//  * @file DecorationMaterialFamilyContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\DecorationMaterialFamilyContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file DecorationMaterialFamilyContracts.cs
 * @description Verifies material-family identity, output configuration, and combined input packing.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Raster;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class DecorationMaterialFamilyContracts
{
    // This fixture lists native program identifiers in increasing logical output-mask order.
    private static readonly string[] ProgramFixtures =
    [
        "7701DF719F1FA351C6038DD6D467F46BAF4D5FCBE98F7484739BFEEDEAF8DA59",
        "CD0BFB80B232B13E08039EEC260798A8AADD99C927722D55542B3473B5CA3A4A",
        "EABE3F77918002BDB698FD1529F3D3D30C16334491A7C59656DD3FD521EFA1B4",
        "D6721E16B1A7932B47FF46C82BB15F7632F373B087B1D48C26D6F12889A37B29",
        "4887BCBB8C113CC1BDE762FEE92E91C1D26D7B44BC633786132C36CD7EBC2D4B",
        "63DBD9E796F39E3E7A62FCB45111E26603BA60BB2A86FBF9A64B00B58D30BFAA",
        "B018C43618D968E6CA28ADCBD1C0795BE7157D5786D0ED5EB148BC48C530599A",
        "5FB9D4AD5B86CFA0AA4FBDAB3F3F8A6F097D1D595D12A0E38FE3AD5C2B4D2E30",
        "CBC8BAA3A09CCA2AB19AA2342142EE3BAFBE4767B2C833300C913F613279E943",
        "D2F3898C989710813B173D55D8226E5946282797712E1A824CC830C7529C1633",
        "35C0787A9E28D9F95673294DCC94DFDCAC4E9CB2DE91C8355B0D3C86554C2EAC",
        "5699E5BA007B78B034B6A20ECBA02EAF8E35229F12EA5EC9C388553FC426691E",
        "987B9D7C8670F73C816BBE6916F70F979576516F1618376B5075EE237F5323ED",
        "DD23138BE92C06FE4DAE8609FE7BA91DE121241DB33069149F7746FB27D057C9",
        "413A90444D53122E9C48C07B510EEEB60F529DE49D71A2B20756CFC90E1349E1",
        "A9E8DC80FD41A80E5F8334AA11E8619E3EDEAB3629DB7895877F15FB4119DA43"
    ];

    internal static void Run()
    {
        VerifyProgramMasks();
        VerifyCombinedMaterialInputs();
        VerifySharedMaterialEffects();
        VerifySparseSampledMask();

        Console.WriteLine(value: "Decoration material-family identity, output and input contracts passed (CPU only).");
    }

    private static void VerifyProgramMasks()
    {
        const int firstMask = 0x01;
        const int lastMask = 0x1F;
        const string unknownHash = "0000000000000000000000000000000000000000000000000000000000000000";

        for (var mask = firstMask; mask <= lastMask; mask += 2)
        {
            for (var program = 0; program < ProgramFixtures.Length; program++)
            {
                if (DecorationMaterialFamily.MatchesVerifiedProgram(
                        hash: ProgramFixtures[program],
                        outputMask: (byte)mask)
                    != (program == mask >> 1))
                {
                    throw new InvalidOperationException(
                        message: $"Decoration program identity changed for mask 0x{mask:X2}.");
                }
            }

            var prefix = FormattableString.Invariant(
                formattable: $"#define IRX_DECORATION_FAMILY 1\n#define IRX_DECORATION_OUTPUTS {mask}\n");

            if (DecorationMaterialFamily.MatchesVerifiedProgram(
                    hash: unknownHash,
                    outputMask: (byte)mask)
                || !DecorationPackedChannelsCompiler
                    .CreatePixelSource(writableOutputs: (byte)mask)
                    .StartsWith(
                        value: prefix,
                        comparisonType: StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    message: $"Decoration source specialization changed for mask 0x{mask:X2}.");
            }
        }

        VerifyInvalidMask(mask: 0x02);
        VerifyInvalidMask(mask: 0x21);
    }

    private static void VerifyInvalidMask(
        byte mask)
    {
        if (DecorationMaterialFamily.MatchesVerifiedProgram(
                hash: ProgramFixtures[0],
                outputMask: mask))
        {
            throw new InvalidOperationException(message: $"Decoration admitted invalid mask 0x{mask:X2}.");
        }

        try
        {
            _ = DecorationPackedChannelsCompiler.CreatePixelSource(writableOutputs: mask);
        }
        catch (ArgumentOutOfRangeException)
        {
            return;
        }

        throw new InvalidOperationException(message: $"Decoration generated source for invalid mask 0x{mask:X2}.");
    }

    private static void VerifyCombinedMaterialInputs()
    {
        const int firstLayer = 0;
        const int layerCount = 1;
        const int uploadHeaderBytes = 16;
        const int endOffset = 0x7C;
        const int flagsOffset = 0x50;
        const int opacityOffset = 0xAC;
        const int saturationOffset = 0xBC;
        const int denominatorOffset = 0xC0;
        const int normalTransformOffset = 0x110;
        const uint primaryPacked = DecorationAtlasCompiler.ConstantColor;
        const uint secondPacked = 0x00400000;
        const byte colorAndSecond = 0x05;
        const byte colorNormalAndSecond = 0x07;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var material = new byte[DecorationAtlasCompiler.MaterialBytes];
        var upload = new byte[DecorationPackedChannelsCompiler.UploadBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: layerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: endOffset),
            value: layerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: material.AsSpan(start: flagsOffset),
            value: primaryPacked | secondPacked);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: opacityOffset),
            value: 0.5f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: saturationOffset),
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: denominatorOffset),
            value: 0.25f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: denominatorOffset + 2 * sizeof(float)),
            value: 1.0f);

        if (!DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: material,
                upload: upload,
                writableOutputs: colorNormalAndSecond,
                begin: out var begin,
                end: out var end,
                readsBase: out var readsBase,
                reason: out var reason)
            || begin != firstLayer
            || end != layerCount
            || readsBase
            || !upload
                .AsSpan(
                    start: uploadHeaderBytes,
                    length: material.Length)
                .SequenceEqual(other: material)
            || DecorationPackedChannelsCompiler.NeedsLayerTexture(
                layer: material,
                logicalSlot: 0)
            || !DecorationPackedChannelsCompiler.NeedsLayerTexture(
                layer: material,
                logicalSlot: 1)
            || DecorationPackedChannelsCompiler.NeedsLayerTexture(
                layer: material,
                logicalSlot: 2))
        {
            throw new InvalidOperationException(message: $"Decoration combined-output inputs changed: {reason}.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: material.AsSpan(start: normalTransformOffset),
            value: float.NaN);

        upload
            .AsSpan()
            .Fill(value: byte.MaxValue);

        if (DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: material,
                upload: upload,
                writableOutputs: colorNormalAndSecond,
                begin: out var _,
                end: out var _,
                readsBase: out var _,
                reason: out var _)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0
            || !DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: material,
                upload: upload,
                writableOutputs: colorAndSecond,
                begin: out var _,
                end: out var _,
                readsBase: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(
                message: "Decoration normal validation failed to follow the selected output.");
        }
    }

    private static void VerifySparseSampledMask()
    {
        const byte colorAndSecond = 0x05;
        const uint packedSecond = 0x00400000;
        const uint inactiveNormal = 0x00200000;
        const uint unconsumedFlag = 0x00000200;
        const uint maskMetadata = 0x18;
        const uint dither = 0x20000000;
        const int flags = 0x50;
        const int opacity = 0xAC;
        const int saturation = 0xBC;
        const int denominator = 0xC8;
        const int endOffset = 0x7C;
        const int headerBytes = 16;
        var stride = DecorationAtlasCompiler.MaterialBytes;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var materials = new byte[2 * stride];
        var upload = new byte[DecorationPackedChannelsCompiler.UploadBytes];

        var primary = materials.AsSpan(
            start: 0,
            length: stride);

        var mask = materials.AsSpan(start: stride);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: 0x10),
            value: 128);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: primary,
            value: 113);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: mask,
            value: 227);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: primary[flags..],
            value: packedSecond | inactiveNormal | unconsumedFlag);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: mask[flags..],
            value: DecorationAtlasCompiler.FollowingMask | maskMetadata);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: primary[opacity..],
            value: 0.8f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: mask[opacity..],
            value: 0.6f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: primary[saturation..],
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: primary[denominator..],
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: mask[denominator..],
            value: 1.0f);

        // No palette midpoint has alpha. The primary must remain texture-backed.
        // Exercise both an in-range dependent mask and a retained trailing mask.
        for (var end = 1U; end <= 2; end++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: constants.AsSpan(start: endOffset),
                value: end);

            if (!DecorationPackedChannelsCompiler.TryPack(
                    constants: constants,
                    materials: materials,
                    upload: upload,
                    writableOutputs: colorAndSecond,
                    begin: out var begin,
                    end: out var actualEnd,
                    readsBase: out var readsBase,
                    reason: out var reason)
                || begin != 0
                || actualEnd != end
                || readsBase
                || DecorationAtlasCompiler.GetRetainedLayerCount(upload: upload) != 2
                || !DecorationAtlasCompiler.IsUploadedMask(
                    upload: upload,
                    index: 1)
                || !DecorationAtlasCompiler.NeedsUploadedTexture(
                    upload: upload,
                    index: 1,
                    layer: mask)
                || !DecorationPackedChannelsCompiler.NeedsLayerTexture(
                    layer: primary,
                    logicalSlot: 0)
                || DecorationPackedChannelsCompiler.NeedsLayerTexture(
                    layer: primary,
                    logicalSlot: 2)
                || !materials
                    .AsSpan()
                    .SequenceEqual(
                        other: upload.AsSpan(
                            start: headerBytes,
                            length: materials.Length)))
            {
                throw new InvalidOperationException(message: $"Sparse sampled-mask family contract failed: {reason}.");
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: primary[flags..],
            value: packedSecond | dither);

        upload
            .AsSpan()
            .Fill(value: byte.MaxValue);

        if (DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                writableOutputs: colorAndSecond,
                begin: out var _,
                end: out var _,
                readsBase: out var _,
                reason: out var _)
            || upload
                .AsSpan()
                .IndexOfAnyExcept(value: byte.MaxValue)
            >= 0)
        {
            throw new InvalidOperationException(
                message: "Sparse family admitted unsupported dither or modified a refused upload.");
        }
    }

    private static void VerifySharedMaterialEffects()
    {
        const int flagsOffset = 0x50;
        const int opacityOffset = 0xAC;
        const int saturationOffset = 0xBC;
        const int endOffset = 0x7C;
        const uint dither = 0x20000000;
        var constants = new byte[DecorationAtlasCompiler.ConstantBytes];
        var materials = new byte[2 * DecorationAtlasCompiler.MaterialBytes];
        var upload = new byte[DecorationPackedChannelsCompiler.UploadBytes];

        var layer = materials.AsSpan(
            start: 0,
            length: DecorationAtlasCompiler.MaterialBytes);

        var mask = materials.AsSpan(start: DecorationAtlasCompiler.MaterialBytes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants,
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants.AsSpan(start: endOffset),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[flagsOffset..],
            value: DecorationAtlasCompiler.ConstantColor | DecorationAtlasCompiler.NoProjection);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[opacityOffset..],
            value: 1.25f);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: mask[flagsOffset..],
            value: DecorationAtlasCompiler.FollowingMask | DecorationAtlasCompiler.NoProjection);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: mask[opacityOffset..],
            value: 1.0f);

        foreach (var multiplier in new[] { 0.0f, 0.95f, 1.0f, 1.038f, 1.5f })
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[saturationOffset..],
                value: multiplier);

            for (var outputMask = 1; outputMask <= 31; outputMask += 2)
            {
                if (!DecorationPackedChannelsCompiler.TryPack(
                        constants: constants,
                        materials: materials,
                        upload: upload,
                        writableOutputs: (byte)outputMask,
                        begin: out var begin,
                        end: out var end,
                        readsBase: out var readsBase,
                        reason: out var reason)
                    || begin != 0
                    || end != 1
                    || readsBase
                    || DecorationAtlasCompiler.GetRetainedLayerCount(upload: upload) != 2
                    || !DecorationAtlasCompiler.IsUploadedMask(
                        upload: upload,
                        index: 1)
                    || !DecorationAtlasCompiler.NeedsUploadedTexture(
                        upload: upload,
                        index: 1,
                        layer: mask)
                    || !materials
                        .AsSpan()
                        .SequenceEqual(
                            other: upload.AsSpan(
                                start: 16,
                                length: materials.Length)))
                {
                    throw new InvalidOperationException(
                        message: $"Shared material effect refused for output {outputMask:X}: {reason}");
                }
            }
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: mask[opacityOffset..],
            value: 0.0f);

        if (!DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                writableOutputs: 0x15,
                begin: out var _,
                end: out var _,
                readsBase: out var _,
                reason: out var _)
            || DecorationAtlasCompiler.NeedsUploadedTexture(
                upload: upload,
                index: 1,
                layer: mask))
        {
            throw new InvalidOperationException(message: "Zero-opacity family mask must not bind a texture.");
        }

        foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            BinaryPrimitives.WriteSingleLittleEndian(
                destination: layer[saturationOffset..],
                value: invalid);

            if (DecorationPackedChannelsCompiler.TryPack(
                    constants: constants,
                    materials: materials,
                    upload: upload,
                    writableOutputs: 0x15,
                    begin: out var _,
                    end: out var _,
                    readsBase: out var _,
                    reason: out var _))
            {
                throw new InvalidOperationException(message: "Non-finite saturation admitted.");
            }
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[saturationOffset..],
            value: 1.0f);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[flagsOffset..],
            value: dither | DecorationAtlasCompiler.NoProjection);

        if (DecorationPackedChannelsCompiler.TryPack(
                constants: constants,
                materials: materials,
                upload: upload,
                writableOutputs: 0x15,
                begin: out var _,
                end: out var _,
                readsBase: out var _,
                reason: out var _))
        {
            throw new InvalidOperationException(message: "Unverified dither admitted.");
        }
    }
}
