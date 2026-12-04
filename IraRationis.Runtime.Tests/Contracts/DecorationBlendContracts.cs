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

        Write(constants, 0, layerCount);
        Write(constants, 0x10, atlasExtent);
        Write(constants, 0x20, 101);
        Write(constants, 0x40, 103);
        Write(constants, 0x7C, layerCount);

        for (var index = 0; index < layerCount; index++)
        {
            var layer = materials.AsSpan(index * DecorationBlendCompiler.MaterialBytes);
            var flags = index == 2 ? secondaryPackedColor | mirrorMaterialX | unusedMaterialTag : secondaryPackedColor;

            Write(layer, 0x50, (uint)flags);
            Write(layer, 0x64, 0xFF010203);
            Write(layer, 0xAC, BitConverter.SingleToUInt32Bits(0.75f));
            Write(layer, 0xBC, BitConverter.SingleToUInt32Bits(1.0f));
            Write(layer, 0xC8, BitConverter.SingleToUInt32Bits(1.0f));
        }

        if (!DecorationBlendCompiler.TryPack(constants, materials, upload, out var count, out var primary,
                out var secondary, out _) || count != layerCount || primary != 101 || secondary != 103 ||
            BinaryPrimitives.ReadUInt32LittleEndian(upload.AsSpan(sizeof(uint))) != atlasExtent ||
            !upload.AsSpan(16, materials.Length).SequenceEqual(materials))
        {
            throw new InvalidOperationException(
                "Decoration blend changed the verified layer order, flags or base inputs.");
        }

        // Captured sparse blend mixes packed and sampled secondary materials.
        var sampled = materials.AsSpan(DecorationBlendCompiler.MaterialBytes, DecorationBlendCompiler.MaterialBytes);
        Write(sampled, 0x50, mirrorMaterialX);
        Write(sampled, DecorationBlendCompiler.SecondaryTextureOffset, 30);
        Write(sampled, DecorationBlendCompiler.LayerSamplerOffset, 17);
        Write(sampled, 0xBC, BitConverter.SingleToUInt32Bits(0.95f));
        Write(sampled, 0xAC, BitConverter.SingleToUInt32Bits(1.25f));

        if (!DecorationBlendCompiler.NeedsSecondaryTexture(sampled) ||
            DecorationBlendCompiler.NeedsSecondaryTexture(materials.AsSpan(0, DecorationBlendCompiler.MaterialBytes)) ||
            !DecorationBlendCompiler.TryPack(constants, materials, upload, out count, out _, out _, out _) ||
            count != layerCount || !upload.AsSpan(16, materials.Length).SequenceEqual(materials))
        {
            throw new InvalidOperationException("Sparse blend sampled secondary or shared effects rejected.");
        }

        // The sparse pass has no normal output. Preserve its flags and records,
        // but do not let the normal selector affect secondary texture admission.
        // Check all packed/sampled, mirror and unused-tag combinations.
        for (var combination = 0; combination < 8; combination++)
        {
            var packed = (combination & 1) != 0;
            var flags = normalTextureFlag | (packed ? secondaryPackedColor : 0) |
                        ((combination & 2) != 0 ? mirrorMaterialX : 0) |
                        ((combination & 4) != 0 ? unusedMaterialTag : 0);
            Write(sampled, 0x50, (uint)flags);

            if (DecorationBlendCompiler.NeedsSecondaryTexture(sampled) == packed ||
                !DecorationBlendCompiler.TryPack(constants, materials, upload, out count, out _, out _, out _) ||
                count != layerCount || !upload.AsSpan(16, materials.Length).SequenceEqual(materials))
            {
                throw new InvalidOperationException($"Sparse blend inactive normal selector failed: 0x{flags:X8}.");
            }
        }

        Write(sampled, 0x50, normalTextureFlag | unexpectedBlendMode);
        upload.AsSpan().Fill(byte.MaxValue);

        if (DecorationBlendCompiler.TryPack(constants, materials, upload, out _, out _, out _, out var flagReason) ||
            !flagReason.Contains("unsupported flags=0x04000000", StringComparison.Ordinal) ||
            upload.AsSpan().IndexOfAnyExcept(byte.MaxValue) >= 0)
        {
            throw new InvalidOperationException(
                "Sparse blend inactive normal selector weakened active flag validation.");
        }

        Write(sampled, 0x50, normalTextureFlag | mirrorMaterialX);
        Write(sampled, 0xBC, BitConverter.SingleToUInt32Bits(float.NaN));
        upload.AsSpan().Fill(0xFF);

        if (DecorationBlendCompiler.TryPack(constants, materials, upload, out _, out _, out _, out _) ||
            upload.AsSpan().IndexOfAnyExcept(byte.MaxValue) >= 0)
        {
            throw new InvalidOperationException("Sparse blend admitted nonfinite saturation.");
        }

        Write(sampled, 0xBC, BitConverter.SingleToUInt32Bits(0.95f));
        Write(materials, 0x50, secondaryPackedColor | unexpectedBlendMode);
        upload.AsSpan().Fill(0xFF);

        if (DecorationBlendCompiler.TryPack(constants, materials, upload, out _, out _, out _, out _) ||
            upload.AsSpan().IndexOfAnyExcept(byte.MaxValue) >= 0)
        {
            throw new InvalidOperationException(
                "Decoration blend admitted an unsupported mode or partially wrote its upload.");
        }

        Write(materials, 0x50, secondaryPackedColor);
        Write(constants, 0x78, 1);

        if (DecorationBlendCompiler.TryPack(constants, materials, upload, out _, out _, out _, out _))
        {
            throw new InvalidOperationException(
                "Decoration blend admitted a range that needs the primary base texture.");
        }

        Console.WriteLine("Decoration blend captured-variant material and refusal contracts passed (CPU only).");
    }

    private static void Write(Span<byte> data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data[offset..], value);
    }
}
