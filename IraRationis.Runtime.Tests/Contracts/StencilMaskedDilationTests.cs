// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class StencilMaskedDilationTests
{
    internal static void Run()
    {
        const int extent = 16;
        var stencil = new byte[extent * extent];
        var color = new Vector4[stencil.Length];
        var red = new Vector4(1, 0, 0, 1);
        var blue = new Vector4(0, 0, 1, 1);
        var white = Vector4.One;

        for (var bit = 0U; bit < 8; bit++)
        {
            var mask = (byte)(1U << (int)bit);

            for (var radius = 1; radius <= 7; radius++)
            {
                Array.Clear(stencil);
                Array.Clear(color);
                Set(8 + radius, 8, mask, red);
                Set(8, 8 - radius, mask, blue);
                Require(Evaluate(8, 8, bit, out var actual) && actual == (red + blue) / 2,
                    "average first occupied radius");
                Require(!Evaluate(8 + radius, 8, bit, out _), "marked source is preserved");

                if (radius < 7)
                {
                    Set(8 - radius - 1, 8, mask, white);
                    Require(Evaluate(8, 8, bit, out actual) && actual == (red + blue) / 2,
                        "farther radius is ignored");
                }
            }
        }

        Array.Clear(stencil);
        Array.Clear(color);
        Set(0, 1, 1, red);
        Require(!Evaluate(1, 1, 0, out _), "zero coordinate excluded from neighborhood");
        Require(!Evaluate(15, 15, 0, out _), "empty neighborhood leaves destination unchanged");
        Require(!Evaluate(-1, 0, 0, out _) && !Evaluate(1, 1, 8, out _), "invalid coordinate or bit rejected");

        Span<byte> constants = stackalloc byte[StencilMaskedDilationCompiler.GuestConstantBytes];
        constants.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(constants[0x10..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(constants[0x74..], 7);
        Require(StencilMaskedDilationCompiler.TryReadParameters(constants, extent, extent, 2, 2, 1,
                out var bound, out var selectedBit) && bound == extent && selectedBit == 7,
            "captured constant ABI normalized");
        Require(!StencilMaskedDilationCompiler.TryReadParameters(constants, extent, extent, 1, 2, 1, out _, out _) &&
                !StencilMaskedDilationCompiler.TryReadParameters(constants, extent, extent, 2, 2, 2, out _, out _) &&
                !StencilMaskedDilationCompiler.TryReadParameters(constants[..143], extent, extent, 2, 2, 1, out _,
                    out _),
            "incomplete dispatch and truncated constants rejected");
        BinaryPrimitives.WriteUInt32LittleEndian(constants[0x74..], 8);
        Require(!StencilMaskedDilationCompiler.TryReadParameters(constants, extent, extent, 2, 2, 1, out _, out _),
            "nonphysical stencil bit rejected");

        var resource = new ResourceDescription
        {
            Dimension = 3, Width = extent, Height = extent, DepthOrArraySize = 1, MipLevels = 1,
            Format = 19, SampleCount = 1, Flags = 0x1800002
        };
        var descriptor =
            Convert.FromHexString("16000000040000008816000000000000000000000100000001000000000000000000000000000000");
        Require(StencilPlaneViewPolicy.TryResolve(resource, descriptor, out var subresource) && subresource == 1,
            "captured stencil plane resolves to subresource one");
        descriptor[24] = 0;
        Require(!StencilPlaneViewPolicy.TryResolve(resource, descriptor, out _),
            "depth plane not mistaken for stencil");
        descriptor[24] = 1;
        resource.Flags |= 8;
        Require(!StencilPlaneViewPolicy.TryResolve(resource, descriptor, out _), "denied shader resource rejected");
        Console.WriteLine("R21 stencil-plane, dilation geometry, parameter and CPU pixel contracts passed.");

        void Set(int x, int y, byte mask, Vector4 value)
        {
            stencil[y * extent + x] = mask;
            color[y * extent + x] = value;
        }

        bool Evaluate(int x, int y, uint bit, out Vector4 output)
        {
            return StencilMaskedDilationCompiler.TryEvaluatePixel(stencil, color, extent, x, y, bit, out output);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"R21 dilation contract failed: {message}.");
        }
    }
}
