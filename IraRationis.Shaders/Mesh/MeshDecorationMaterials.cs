// /*
//  * @file MeshDecorationMaterials.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshDecorationMaterials.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

    public static bool TryPack(
        ReadOnlySpan<byte> constants,
        ReadOnlySpan<byte> materials,
        Span<byte> destination,
        out MeshDecorationBindings bindings)
    {
        bindings = default(MeshDecorationBindings);

        if (constants.Length != MeshStencilProjection.ConstantBytes
            || materials.Length < LayerCount * MaterialBytes
            || destination.Length < PackedBytes
            || ReadWord(
                source: constants,
                offset: MaterialBeginOffset)
            != 0
            || ReadWord(
                source: constants,
                offset: MaterialEndOffset)
            != LayerCount)
        {
            return false;
        }

        var materialCount = ReadWord(
            source: constants,
            offset: MaterialCountOffset);

        if (materialCount < LayerCount || materialCount > (uint)(materials.Length / MaterialBytes))
        {
            return false;
        }

        var first = materials[..MaterialBytes];

        var second = materials.Slice(
            start: MaterialBytes,
            length: MaterialBytes);

        var sampler = ReadWord(
            source: first,
            offset: SamplerIndexOffset);

        if (sampler
            != ReadWord(
                source: second,
                offset: SamplerIndexOffset)
            || !IsSupported(layer: first)
            || !IsSupported(layer: second))
        {
            return false;
        }

        bindings = new MeshDecorationBindings(
            FirstTextureIndex: ReadWord(
                source: first,
                offset: TextureIndexOffset),
            SecondTextureIndex: ReadWord(
                source: second,
                offset: TextureIndexOffset),
            SamplerIndex: sampler);

        PackLayer(
            layer: first,
            packed: destination[..PackedLayerBytes]);

        PackLayer(
            layer: second,
            packed: destination.Slice(
                start: PackedLayerBytes,
                length: PackedLayerBytes));

        return true;
    }

    private static bool IsSupported(
        ReadOnlySpan<byte> layer)
    {
        const int matrixComponents = 3;

        var opacity = ReadFloat(
            source: layer,
            offset: OpacityOffset);

        // These exact values select native branches and an identity projective denominator.
        return ReadWord(
                source: layer,
                offset: FlagsOffset)
            == 0
            && (ReadWord(
                    source: layer,
                    offset: ThirdPaletteMiddleOffset)
                & AlphaMask)
            == 0
            && ReadFloat(
                source: layer,
                offset: SaturationOffset)
            == 1.0f
            && ReadFloat(
                source: layer,
                offset: MatrixRowWOffset)
            == 0.0f
            && ReadFloat(
                source: layer,
                offset: MatrixRowWOffset + sizeof(float))
            == 0.0f
            && ReadFloat(
                source: layer,
                offset: MatrixRowWOffset + 2 * sizeof(float))
            == 1.0f
            && float.IsFinite(f: opacity)
            && opacity is >= 0.0f and <= 1.0f
            && AllFinite(
                cells: layer.Slice(
                    start: MatrixRowXOffset,
                    length: matrixComponents * sizeof(float)))
            && AllFinite(
                cells: layer.Slice(
                    start: MatrixRowYOffset,
                    length: matrixComponents * sizeof(float)))
            && AllFinite(
                cells: layer.Slice(
                    start: EdgesOffset,
                    length: EdgeCount * VectorBytes));
    }

    private static bool AllFinite(
        ReadOnlySpan<byte> cells)
    {
        foreach (var cell in MemoryMarshal.Cast<byte, float>(span: cells))
        {
            if (!float.IsFinite(f: cell))
            {
                return false;
            }
        }

        return true;
    }

    private static void PackLayer(
        ReadOnlySpan<byte> layer,
        Span<byte> packed)
    {
        const int packedRowValues = 3 * sizeof(uint);

        packed.Clear();

        layer
            .Slice(
                start: MatrixRowXOffset,
                length: packedRowValues)
            .CopyTo(destination: packed);

        layer
            .Slice(
                start: MatrixRowYOffset,
                length: packedRowValues)
            .CopyTo(destination: packed[VectorBytes..]);

        layer
            .Slice(
                start: MatrixRowWOffset,
                length: packedRowValues)
            .CopyTo(destination: packed[(2 * VectorBytes)..]);

        layer
            .Slice(
                start: FirstPaletteOffset,
                length: packedRowValues)
            .CopyTo(destination: packed[PackedFirstPaletteOffset..]);

        layer
            .Slice(
                start: OpacityOffset,
                length: sizeof(float))
            .CopyTo(destination: packed[(PackedFirstPaletteOffset + packedRowValues)..]);

        layer
            .Slice(
                start: SecondPaletteOffset,
                length: packedRowValues)
            .CopyTo(destination: packed[PackedSecondPaletteOffset..]);

        layer
            .Slice(
                start: EdgesOffset,
                length: EdgeCount * VectorBytes)
            .CopyTo(destination: packed[PackedEdgesOffset..]);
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
        packed.Fill(value: 0xCC);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[..],
            value: LayerCount);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[MaterialEndOffset..],
            value: LayerCount);

        var first = materials[..MaterialBytes];
        var second = materials[MaterialBytes..];

        WriteFixtureLayer(
            layer: first,
            texture: texture0,
            sampler: sampler,
            paletteMiddle: paletteMiddle,
            opacity: 0.75f);

        WriteFixtureLayer(
            layer: second,
            texture: texture1,
            sampler: sampler,
            paletteMiddle: paletteMiddle,
            opacity: 0.5f);

        if (!TryPack(
                constants: constants,
                materials: materials,
                destination: packed,
                bindings: out var bindings)
            || bindings
            != new MeshDecorationBindings(
                FirstTextureIndex: texture0,
                SecondTextureIndex: texture1,
                SamplerIndex: sampler)
            || ReadWord(
                source: packed,
                offset: PackedFirstPaletteOffset + sizeof(uint))
            != paletteMiddle
            || ReadFloat(
                source: packed,
                offset: PackedFirstPaletteOffset + 3 * sizeof(float))
            != 0.75f
            || ReadFloat(
                source: packed,
                offset: PackedLayerBytes + PackedFirstPaletteOffset + 3 * sizeof(float))
            != 0.5f
            || ReadWord(
                source: packed,
                offset: PackedSecondPaletteOffset + 3 * sizeof(uint))
            != 0
            || ReadFloat(
                source: packed,
                offset: PackedEdgesOffset)
            != float.MaxValue)
        {
            throw new InvalidOperationException(message: "Decoration material layout contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: second[SamplerIndexOffset..],
            value: sampler + 1);

        packed.Fill(value: 0xCC);

        if (TryPack(
                constants: constants,
                materials: materials,
                destination: packed,
                bindings: out var _)
            || packed.IndexOfAnyExcept(value: (byte)0xCC) >= 0)
        {
            throw new InvalidOperationException(message: "Decoration material sampler rejection contract failed.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: second[SamplerIndexOffset..],
            value: sampler);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: first[MatrixRowWOffset..],
            value: 0.25f);

        if (TryPack(
                constants: constants,
                materials: materials,
                destination: packed,
                bindings: out var _))
        {
            throw new InvalidOperationException(
                message: "Decoration material projective row rejection contract failed.");
        }
    }

    private static void WriteFixtureLayer(
        Span<byte> layer,
        uint texture,
        uint sampler,
        uint paletteMiddle,
        float opacity)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[..],
            value: texture);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[SamplerIndexOffset..],
            value: sampler);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: layer[(FirstPaletteOffset + sizeof(uint))..],
            value: paletteMiddle);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[OpacityOffset..],
            value: opacity);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[SaturationOffset..],
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[(MatrixRowWOffset + 2 * sizeof(float))..],
            value: 1.0f);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: layer[EdgesOffset..],
            value: float.MaxValue);
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> source,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: source[offset..]);
    }

    private static float ReadFloat(
        ReadOnlySpan<byte> source,
        int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(source: source[offset..]);
    }
}
