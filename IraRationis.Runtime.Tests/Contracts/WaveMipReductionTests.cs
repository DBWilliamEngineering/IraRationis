// /*
//  * @file WaveMipReductionTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\WaveMipReductionTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Shaders.Compute;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class WaveMipReductionTests
{
    internal static void Run()
    {
        if (!WaveMipReductionCompiler.TryValidateExtent(
                width: 2048,
                height: 2048,
                x: 128,
                y: 128,
                z: 1)
            || !WaveMipReductionCompiler.TryValidateExtent(
                width: 32,
                height: 64,
                x: 2,
                y: 4,
                z: 1)
            || WaveMipReductionCompiler.TryValidateExtent(
                width: 2048,
                height: 2048,
                x: 127,
                y: 128,
                z: 1)
            || WaveMipReductionCompiler.TryValidateExtent(
                width: 24,
                height: 16,
                x: 1,
                y: 1,
                z: 1)
            || WaveMipReductionCompiler.TryValidateExtent(
                width: 16,
                height: 16,
                x: 1,
                y: 1,
                z: 2))
        {
            throw new InvalidOperationException(message: "R23 mip dispatch extent contract failed.");
        }

        if (WaveMipReductionCompiler.GetLevelCount(hash: WaveMipReductionCompiler.ThreeLevelContainerHash) != 3
            || WaveMipReductionCompiler.GetLevelCount(hash: WaveMipReductionCompiler.ContainerHash) != 4
            || WaveMipReductionCompiler.GetLevelCount(hash: "unknown") != 0
            || WaveMipReductionCompiler.ConstantOffset(levels: 3) != 128
            || WaveMipReductionCompiler.ConstantOffset(levels: 4) != 160)
        {
            throw new InvalidOperationException(message: "R24 wave mip variant binding contract failed.");
        }

        Span<byte> constants = stackalloc byte[WaveMipReductionCompiler.GuestConstantBytes];
        constants.Clear();

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants,
            value: 2.0f / 32);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[4..],
            value: 2.0f / 64);

        if (!WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: 32,
                height: 64)
            || WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: 64,
                height: 32))
        {
            throw new InvalidOperationException(message: "R23 mip parameter contract failed.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[8..],
            value: 1);

        if (WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: 32,
                height: 64))
        {
            throw new InvalidOperationException(message: "R23 mip nonzero LOD accepted.");
        }

        const int chainedExtent = 128;
        const uint chainedSourceMip = 4;
        const int verticalStepOffset = sizeof(float);
        const int sampleLodOffset = 2 * sizeof(float);
        var chainedStep = 2.0f / chainedExtent;

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants,
            value: chainedStep);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[verticalStepOffset..],
            value: chainedStep);

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[sampleLodOffset..],
            value: chainedSourceMip);

        if (!WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: chainedExtent,
                height: chainedExtent,
                singleViewSourceMip: chainedSourceMip)
            || WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: chainedExtent,
                height: chainedExtent)
            || WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: chainedExtent,
                height: chainedExtent,
                singleViewSourceMip: chainedSourceMip + 1))
        {
            throw new InvalidOperationException(message: "Wave mip absolute LOD must match the source subresource.");
        }

        BinaryPrimitives.WriteSingleLittleEndian(
            destination: constants[sampleLodOffset..],
            value: float.NaN);

        if (WaveMipReductionCompiler.TryReadParameters(
                bytes: constants,
                width: chainedExtent,
                height: chainedExtent,
                singleViewSourceMip: chainedSourceMip))
        {
            throw new InvalidOperationException(message: "Wave mip accepted a non-finite LOD.");
        }

        const int width = 32, height = 64;
        var input = new Vector4[width * height];

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                input[y * width + x] = new Vector4(
                    x: x,
                    y: y,
                    z: x + y,
                    w: 1);
            }
        }

        var levels = WaveMipReductionCompiler.Evaluate(
            source: input,
            width: width,
            height: height);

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

                    if (levels[level][y * w + x]
                        != new Vector4(
                            x: centerX,
                            y: centerY,
                            z: centerX + centerY,
                            w: 1))
                    {
                        throw new InvalidOperationException(
                            message: "R23 mip CPU reduction differs from analytic ramp.");
                    }
                }
            }
        }

        var three = WaveMipReductionCompiler.Evaluate(
            source: input,
            width: width,
            height: height,
            levels: 3);

        if (three.Length != 3
            || !three[2]
                .AsSpan()
                .SequenceEqual(other: levels[2]))
        {
            throw new InvalidOperationException(message: "R24 three-level reduction differs from four-level prefix.");
        }

        Console.WriteLine(value: "R24 wave mip variant and three-output CPU contracts passed.");
        Console.WriteLine(value: "R23 wave mip extent, CBV and four-level reduction contracts passed (CPU only).");
    }
}
