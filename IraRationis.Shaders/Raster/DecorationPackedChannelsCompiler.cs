// /*
//  * @file DecorationPackedChannelsCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\DecorationPackedChannelsCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file DecorationPackedChannelsCompiler.cs
 * @description Packs the decoration material family with sparse logical outputs.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public static class DecorationPackedChannelsCompiler
{
    public const string PixelHash = "35C0787A9E28D9F95673294DCC94DFDCAC4E9CB2DE91C8355B0D3C86554C2EAC";

    public const string PixelSource =
        "#define IRX_DECORATION_PACKED_CHANNELS 1\n" + DecorationNormalCompiler.PixelSource;

    public const int UploadBytes = DecorationAtlasCompiler.UploadBytes;

    public const int DescriptorCount = 32;

    public const int LayerDescriptorStart = 5;

    public const int SecondTextureIndexOffset = 0x20;

    public const int FourthTextureIndexOffset = 0x40;

    public const int SecondarySamplerIndexOffset = 0x58;

    public const int FourthSamplerIndexOffset = 0x5C;

    private const int RecordCountOffset = 0x00;

    private const int BaseExtentOffset = 0x10;

    private const int BeginOffset = 0x78;

    private const int EndOffset = 0x7C;

    private const int PassFlagsOffset = 0x80;

    private const int FlagsOffset = 0x50;

    private const int HeaderWords = 4;

    private const int HeaderBytes = HeaderWords * sizeof(uint);

    private const byte BaseOutputMask = 0b00001;

    private const byte NormalOutputMask = 0b00010;

    private const byte KnownOutputMask = 0b11111;

    private const byte LegacyOutputMask = 0b10101;

    private const int TextureIndexStride = 0x10;

    private const uint PackedNormal = 0x00200000;

    private const uint PackedSecond = 0x00400000;

    private const uint PackedFourth = 0x01000000;

    private const uint FollowingMask = 0x00000004;

    public static bool TryPack(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        Span<byte> upload,
        out uint begin,
        out uint end,
        out bool readsBase,
        out string reason)
    {
        return TryPack(
            constants: constants,
            materials: materials,
            upload: upload,
            writableOutputs: LegacyOutputMask,
            begin: out begin,
            end: out end,
            readsBase: out readsBase,
            reason: out reason);
    }

    public static bool TryPack(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        Span<byte> upload,
        byte writableOutputs,
        out uint begin,
        out uint end,
        out bool readsBase,
        out string reason)
    {
        const int stride = DecorationAtlasCompiler.MaterialBytes;
        begin = end = 0;
        readsBase = false;
        reason = "constant, material, or upload extent";

        if (!IsOutputMask(writableOutputs: writableOutputs)
            || constants.Length != DecorationAtlasCompiler.ConstantBytes
            || materials.Length % stride != 0
            || upload.Length != UploadBytes)
        {
            return false;
        }

        var count = Word(
            bytes: constants,
            offset: RecordCountOffset);

        var extent = Word(
            bytes: constants,
            offset: BaseExtentOffset);

        begin = Word(
            bytes: constants,
            offset: BeginOffset);

        end = Word(
            bytes: constants,
            offset: EndOffset);

        if (begin > end
            || end > count
            || count > materials.Length / stride
            || end - begin > DecorationAtlasCompiler.MaximumLayers)
        {
            reason = "material range exceeds the retained table or upload budget";

            return false;
        }

        readsBase = begin != 0 || begin == end;

        if (readsBase && extent == 0)
        {
            reason = "base texture extent is zero";

            return false;
        }

        var readsNormal = (writableOutputs & NormalOutputMask) != 0;

        for (var index = begin; index < end; index++)
        {
            var offset = (int)index * stride;

            var layer = materials.Slice(
                start: offset,
                length: stride);

            // Normal transforms are the only extra data requirement beyond the shared atlas contract.
            // Consumed mask records are not independent color/normal layers.
            if (readsNormal
                && !DecorationNormalCompiler.ValidateMaterialLayer(
                    layer: layer,
                    packedChannels: true,
                    validateNormalTransforms: true))
            {
                reason = $"material {index} has unsupported active normal or color data";

                return false;
            }

            if (index + 1 < count
                && (Word(
                        bytes: materials,
                        offset: offset + stride + FlagsOffset)
                    & FollowingMask)
                != 0)
            {
                index++;
            }
        }

        return DecorationAtlasCompiler.TryPack(
            constants: constants,
            materials: materials,
            upload: upload,
            begin: out begin,
            end: out end,
            baseIndex: out var _,
            readsBase: out readsBase,
            reason: out reason);
    }

    public static bool NeedsPrimaryTexture(
        ReadOnlySpan<byte> layer)
    {
        return DecorationAtlasCompiler.NeedsTexture(layer: layer);
    }

    public static bool NeedsSecondTexture(
        ReadOnlySpan<byte> layer)
    {
        return (Word(
                    bytes: layer,
                    offset: FlagsOffset)
                & PackedSecond)
            == 0;
    }

    public static bool NeedsFourthTexture(
        ReadOnlySpan<byte> layer)
    {
        return (Word(
                    bytes: layer,
                    offset: FlagsOffset)
                & PackedFourth)
            == 0;
    }

    public static string CreatePixelSource(
        byte writableOutputs)
    {
        if (!IsOutputMask(writableOutputs: writableOutputs))
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(writableOutputs));
        }

        return FormattableString.Invariant(
                formattable: $"#define IRX_DECORATION_FAMILY 1\n#define IRX_DECORATION_OUTPUTS {writableOutputs}\n")
            + DecorationNormalCompiler.PixelSource;
    }

    public static bool NeedsLayerTexture(
        ReadOnlySpan<byte> layer,
        int logicalSlot)
    {
        var flags = Word(
            bytes: layer,
            offset: FlagsOffset);

        return logicalSlot switch
        {
            0 => NeedsPrimaryTexture(layer: layer),
            1 => (flags & PackedNormal) == 0,
            2 or 3 => (flags & PackedSecond) == 0,
            4 => (flags & PackedFourth) == 0,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(logicalSlot))
        };
    }

    public static int GetLayerTextureOffset(
        int logicalSlot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value: logicalSlot);

        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            value: logicalSlot,
            other: LayerDescriptorStart);

        return logicalSlot * TextureIndexStride;
    }

    public static int GetLayerSamplerOffset(
        int logicalSlot)
    {
        return logicalSlot switch
        {
            0 or 2 or 3 => SecondarySamplerIndexOffset,
            1 or 4 => FourthSamplerIndexOffset,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(logicalSlot))
        };
    }

    private static bool IsOutputMask(
        byte writableOutputs)
    {
        return (writableOutputs & BaseOutputMask) != 0 && (writableOutputs & ~KnownOutputMask) == 0;
    }

    private static uint Word(
        ReadOnlySpan<byte> bytes,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[offset..]);
    }
}
