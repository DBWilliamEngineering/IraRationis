/*
 * @file DecorationPackedChannelsCompiler.cs
 * @description Packs the decoration material pass with logical outputs 0, 2 and 4.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public static class DecorationPackedChannelsCompiler
{
    public const string PixelHash = "35C0787A9E28D9F95673294DCC94DFDCAC4E9CB2DE91C8355B0D3C86554C2EAC";
    public const string PixelSource = "#define IRX_DECORATION_PACKED_CHANNELS 1\n" + DecorationNormalCompiler.PixelSource;
    public const int UploadBytes = DecorationAtlasCompiler.UploadBytes;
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
    private const uint PackedSecond = 0x00400000;
    private const uint PackedFourth = 0x01000000;
    private const uint FollowingMask = 0x00000004;

    public static bool TryPack(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials, Span<byte> upload,
        out uint begin, out uint end, out bool readsBase, out string reason)
    {
        const int stride = DecorationAtlasCompiler.MaterialBytes;
        begin = end = 0;
        readsBase = false;
        reason = "constant, material, or upload extent";

        if (constants.Length != DecorationAtlasCompiler.ConstantBytes || materials.Length % stride != 0 ||
            upload.Length != UploadBytes)
        {
            return false;
        }

        var count = Word(constants, RecordCountOffset);
        var extent = Word(constants, BaseExtentOffset);
        begin = Word(constants, BeginOffset);
        end = Word(constants, EndOffset);

        if (begin > end || end > count || count > materials.Length / stride ||
            end - begin > DecorationAtlasCompiler.MaximumLayers)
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

        for (var index = begin; index < end; index++)
        {
            var offset = (int)index * stride;
            var layer = materials.Slice(offset, stride);

            if (!DecorationNormalCompiler.ValidateMaterialLayer(layer, packedChannels: true) ||
                index + 1 < count && (Word(materials, offset + stride + FlagsOffset) & FollowingMask) != 0)
            {
                reason = $"material {index} uses unsupported projection, dither, saturation, edge or following-mask data";

                return false;
            }
        }

        upload.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(upload, end - begin);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[sizeof(uint)..], readsBase ? 1U : 0U);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[(2 * sizeof(uint))..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[(3 * sizeof(uint))..], Word(constants, PassFlagsOffset));
        materials.Slice((int)begin * stride, (int)(end - begin) * stride).CopyTo(upload[HeaderBytes..]);
        reason = "";

        return true;
    }

    public static bool NeedsPrimaryTexture(ReadOnlySpan<byte> layer)
    {
        return DecorationAtlasCompiler.NeedsTexture(layer);
    }

    public static bool NeedsSecondTexture(ReadOnlySpan<byte> layer)
    {
        return (Word(layer, FlagsOffset) & PackedSecond) == 0;
    }

    public static bool NeedsFourthTexture(ReadOnlySpan<byte> layer)
    {
        return (Word(layer, FlagsOffset) & PackedFourth) == 0;
    }

    private static uint Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }
}
