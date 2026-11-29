/*
 * @file MeshDecorationMaterials.cs
 * @description Validates and packs the verified two-layer decoration material path.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Mesh;

public static class MeshDecorationMaterials
{
    private const int LayerCount = 2;
    private const int MaterialCountOffset = 0;
    private const int MaterialBeginOffset = 0x78;
    private const int MaterialEndOffset = 0x7C;
    private const int MaterialBytes = 304;
    private const int TextureIndexOffset = 0;
    private const int FlagsOffset = 0x50;
    private const int SamplerIndexOffset = 0x58;
    private const int FirstPaletteOffset = 0x60;
    private const int SecondPaletteOffset = 0x70;
    private const int ThirdPaletteMiddleOffset = 0x84;
    private const int MatrixRowXOffset = 0xA0;
    private const int MatrixRowYOffset = 0xB0;
    private const int MatrixRowWOffset = 0xC0;
    private const int OpacityOffset = 0xAC;
    private const int SaturationOffset = 0xBC;
    private const int EdgesOffset = 0xD0;
    private const int EdgeCount = 4;
    private const int VectorBytes = 4 * sizeof(float);
    private const int PackedFirstPaletteOffset = 3 * VectorBytes;
    private const int PackedSecondPaletteOffset = PackedFirstPaletteOffset + VectorBytes;
    private const int PackedEdgesOffset = PackedSecondPaletteOffset + VectorBytes;
    private const int PackedLayerBytes = PackedEdgesOffset + EdgeCount * VectorBytes;
    private const uint AlphaMask = 0xFF000000;

    public const int PackedBytes = LayerCount * PackedLayerBytes;

    public static bool TryPack(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials, Span<byte> destination,
        out MeshDecorationBindings bindings)
    {
        bindings = default;

        if (constants.Length != MeshStencilProjection.ConstantBytes || materials.Length < LayerCount * MaterialBytes ||
            destination.Length < PackedBytes || ReadWord(constants, MaterialBeginOffset) != 0 ||
            ReadWord(constants, MaterialEndOffset) != LayerCount)
        {
            return false;
        }

        var materialCount = ReadWord(constants, MaterialCountOffset);

        if (materialCount < LayerCount || materialCount > (uint)(materials.Length / MaterialBytes))
        {
            return false;
        }

        var first = materials[..MaterialBytes];
        var second = materials.Slice(MaterialBytes, MaterialBytes);
        var sampler = ReadWord(first, SamplerIndexOffset);

        if (sampler != ReadWord(second, SamplerIndexOffset) || !IsSupported(first) || !IsSupported(second))
        {
            return false;
        }

        bindings = new MeshDecorationBindings(ReadWord(first, TextureIndexOffset), ReadWord(second, TextureIndexOffset),
            sampler);

        PackLayer(first, destination[..PackedLayerBytes]);
        PackLayer(second, destination.Slice(PackedLayerBytes, PackedLayerBytes));

        return true;
    }

    private static bool IsSupported(ReadOnlySpan<byte> layer)
    {
        const int matrixComponents = 3;
        var opacity = ReadFloat(layer, OpacityOffset);

        // These exact values select native branches and an identity projective denominator.
        return ReadWord(layer, FlagsOffset) == 0 &&
               (ReadWord(layer, ThirdPaletteMiddleOffset) & AlphaMask) == 0 &&
               ReadFloat(layer, SaturationOffset) == 1.0f &&
               ReadFloat(layer, MatrixRowWOffset) == 0.0f &&
               ReadFloat(layer, MatrixRowWOffset + sizeof(float)) == 0.0f &&
               ReadFloat(layer, MatrixRowWOffset + 2 * sizeof(float)) == 1.0f &&
               float.IsFinite(opacity) && opacity is >= 0.0f and <= 1.0f &&
               AllFinite(layer.Slice(MatrixRowXOffset, matrixComponents * sizeof(float))) &&
               AllFinite(layer.Slice(MatrixRowYOffset, matrixComponents * sizeof(float))) &&
               AllFinite(layer.Slice(EdgesOffset, EdgeCount * VectorBytes));
    }

    private static bool AllFinite(ReadOnlySpan<byte> cells)
    {
        foreach (var cell in MemoryMarshal.Cast<byte, float>(cells))
        {
            if (!float.IsFinite(cell))
            {
                return false;
            }
        }

        return true;
    }

    private static void PackLayer(ReadOnlySpan<byte> layer, Span<byte> packed)
    {
        const int packedRowValues = 3 * sizeof(uint);

        packed.Clear();
        layer.Slice(MatrixRowXOffset, packedRowValues).CopyTo(packed);
        layer.Slice(MatrixRowYOffset, packedRowValues).CopyTo(packed[VectorBytes..]);
        layer.Slice(MatrixRowWOffset, packedRowValues).CopyTo(packed[(2 * VectorBytes)..]);
        layer.Slice(FirstPaletteOffset, packedRowValues).CopyTo(packed[PackedFirstPaletteOffset..]);
        layer.Slice(OpacityOffset, sizeof(float)).CopyTo(packed[(PackedFirstPaletteOffset + packedRowValues)..]);
        layer.Slice(SecondPaletteOffset, packedRowValues).CopyTo(packed[PackedSecondPaletteOffset..]);
        layer.Slice(EdgesOffset, EdgeCount * VectorBytes).CopyTo(packed[PackedEdgesOffset..]);
    }

    public static void VerifyContract()
    {
        const uint texture0 = 512;
        const uint texture1 = 513;
        const uint sampler = 11;
        const uint paletteMiddle = 0xFF303030;
        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> materials = stackalloc byte[LayerCount * MaterialBytes];
        Span<byte> packed = stackalloc byte[PackedBytes];

        constants.Clear();
        materials.Clear();
        packed.Fill(0xCC);

        BinaryPrimitives.WriteUInt32LittleEndian(constants[MaterialCountOffset..], LayerCount);
        BinaryPrimitives.WriteUInt32LittleEndian(constants[MaterialEndOffset..], LayerCount);

        var first = materials[..MaterialBytes];
        var second = materials[MaterialBytes..];

        WriteFixtureLayer(first, texture0, sampler, paletteMiddle, 0.75f);
        WriteFixtureLayer(second, texture1, sampler, paletteMiddle, 0.5f);

        if (!TryPack(constants, materials, packed, out var bindings) ||
            bindings != new MeshDecorationBindings(texture0, texture1, sampler) ||
            ReadWord(packed, PackedFirstPaletteOffset + sizeof(uint)) != paletteMiddle ||
            ReadFloat(packed, PackedFirstPaletteOffset + 3 * sizeof(float)) != 0.75f ||
            ReadFloat(packed, PackedLayerBytes + PackedFirstPaletteOffset + 3 * sizeof(float)) != 0.5f ||
            ReadWord(packed, PackedSecondPaletteOffset + 3 * sizeof(uint)) != 0 ||
            ReadFloat(packed, PackedEdgesOffset) != float.MaxValue)
        {
            throw new InvalidOperationException("Decoration material layout contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(second[SamplerIndexOffset..], sampler + 1);
        packed.Fill(0xCC);

        if (TryPack(constants, materials, packed, out _) || packed.IndexOfAnyExcept((byte)0xCC) >= 0)
        {
            throw new InvalidOperationException("Decoration material sampler rejection contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(second[SamplerIndexOffset..], sampler);
        BinaryPrimitives.WriteSingleLittleEndian(first[MatrixRowWOffset..], 0.25f);

        if (TryPack(constants, materials, packed, out _))
        {
            throw new InvalidOperationException("Decoration material projective row rejection contract failed.");
        }
    }

    private static void WriteFixtureLayer(Span<byte> layer, uint texture, uint sampler, uint paletteMiddle, float opacity)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(layer[TextureIndexOffset..], texture);
        BinaryPrimitives.WriteUInt32LittleEndian(layer[SamplerIndexOffset..], sampler);
        BinaryPrimitives.WriteUInt32LittleEndian(layer[(FirstPaletteOffset + sizeof(uint))..], paletteMiddle);
        BinaryPrimitives.WriteSingleLittleEndian(layer[OpacityOffset..], opacity);
        BinaryPrimitives.WriteSingleLittleEndian(layer[SaturationOffset..], 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(layer[(MatrixRowWOffset + 2 * sizeof(float))..], 1.0f);
        BinaryPrimitives.WriteSingleLittleEndian(layer[EdgesOffset..], float.MaxValue);
    }

    private static uint ReadWord(ReadOnlySpan<byte> source, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source[offset..]);
    }

    private static float ReadFloat(ReadOnlySpan<byte> source, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(source[offset..]);
    }
}
