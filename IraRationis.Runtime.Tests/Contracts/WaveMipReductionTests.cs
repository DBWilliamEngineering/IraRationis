// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Shaders.Compute;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class WaveMipReductionTests
{
    internal static void Run()
    {
        if (!WaveMipReductionCompiler.TryValidateExtent(2048, 2048, 128, 128, 1) ||
            !WaveMipReductionCompiler.TryValidateExtent(32, 64, 2, 4, 1) ||
            WaveMipReductionCompiler.TryValidateExtent(2048, 2048, 127, 128, 1) ||
            WaveMipReductionCompiler.TryValidateExtent(24, 16, 1, 1, 1) ||
            WaveMipReductionCompiler.TryValidateExtent(16, 16, 1, 1, 2))
        {
            throw new InvalidOperationException("R23 mip dispatch extent contract failed.");
        }

        if (WaveMipReductionCompiler.GetLevelCount(WaveMipReductionCompiler.ThreeLevelContainerHash) != 3 ||
            WaveMipReductionCompiler.GetLevelCount(WaveMipReductionCompiler.ContainerHash) != 4 ||
            WaveMipReductionCompiler.GetLevelCount("unknown") != 0 ||
            WaveMipReductionCompiler.ConstantOffset(3) != 128 ||
            WaveMipReductionCompiler.ConstantOffset(4) != 160)
        {
            throw new InvalidOperationException("R24 wave mip variant binding contract failed.");
        }

        Span<byte> constants = stackalloc byte[WaveMipReductionCompiler.GuestConstantBytes];
        constants.Clear();
        BinaryPrimitives.WriteSingleLittleEndian(constants, 2.0f / 32);
        BinaryPrimitives.WriteSingleLittleEndian(constants[4..], 2.0f / 64);

        if (!WaveMipReductionCompiler.TryReadParameters(constants, 32, 64) ||
            WaveMipReductionCompiler.TryReadParameters(constants, 64, 32))
        {
            throw new InvalidOperationException("R23 mip parameter contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(constants[8..], 1);

        if (WaveMipReductionCompiler.TryReadParameters(constants, 32, 64))
        {
            throw new InvalidOperationException("R23 mip nonzero LOD accepted.");
        }

        const int chainedExtent = 128;
        const uint chainedSourceMip = 4;
        const int verticalStepOffset = sizeof(float);
        const int sampleLodOffset = 2 * sizeof(float);
        var chainedStep = 2.0f / chainedExtent;
        BinaryPrimitives.WriteSingleLittleEndian(constants, chainedStep);
        BinaryPrimitives.WriteSingleLittleEndian(constants[verticalStepOffset..], chainedStep);
        BinaryPrimitives.WriteSingleLittleEndian(constants[sampleLodOffset..], chainedSourceMip);

        if (!WaveMipReductionCompiler.TryReadParameters(constants, chainedExtent, chainedExtent, chainedSourceMip) ||
            WaveMipReductionCompiler.TryReadParameters(constants, chainedExtent, chainedExtent) ||
            WaveMipReductionCompiler.TryReadParameters(constants, chainedExtent, chainedExtent, chainedSourceMip + 1))
        {
            throw new InvalidOperationException("Wave mip absolute LOD must match the source subresource.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(constants[sampleLodOffset..], float.NaN);

        if (WaveMipReductionCompiler.TryReadParameters(constants, chainedExtent, chainedExtent, chainedSourceMip))
        {
            throw new InvalidOperationException("Wave mip accepted a non-finite LOD.");
        }

        const int width = 32, height = 64;
        var input = new Vector4[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                input[y * width + x] = new Vector4(x, y, x + y, 1);
            }
        }

        var levels = WaveMipReductionCompiler.Evaluate(input, width, height);

        for (var level = 0; level < levels.Length; level++)
        {
            var scale = 1 << (level + 1);
            var w = width / scale;
            var h = height / scale;

            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    var centerX = x * scale + (scale - 1) * 0.5f;
                    var centerY = y * scale + (scale - 1) * 0.5f;

                    if (levels[level][y * w + x] != new Vector4(centerX, centerY, centerX + centerY, 1))
                    {
                        throw new InvalidOperationException("R23 mip CPU reduction differs from analytic ramp.");
                    }
                }
            }
        }

        var three = WaveMipReductionCompiler.Evaluate(input, width, height, 3);

        if (three.Length != 3 || !three[2].AsSpan().SequenceEqual(levels[2]))
        {
            throw new InvalidOperationException("R24 three-level reduction differs from four-level prefix.");
        }

        Console.WriteLine("R24 wave mip variant and three-output CPU contracts passed.");
        Console.WriteLine("R23 wave mip extent, CBV and four-level reduction contracts passed (CPU only).");
    }
}
