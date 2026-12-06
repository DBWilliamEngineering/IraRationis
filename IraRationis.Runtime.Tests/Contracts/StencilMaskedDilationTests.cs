// /*
//  * @file StencilMaskedDilationTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\StencilMaskedDilationTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

        var red = new Vector4(
            x: 1,
            y: 0,
            z: 0,
            w: 1);

        var blue = new Vector4(
            x: 0,
            y: 0,
            z: 1,
            w: 1);

        var white = Vector4.One;

        for (var bit = 0U; bit < 8; bit++)
        {
            var mask = (byte)(1U << (int)bit);

            for (var radius = 1; radius <= 7; radius++)
            {
                Array.Clear(array: stencil);
                Array.Clear(array: color);

                Set(
                    x: 8 + radius,
                    y: 8,
                    mask: mask,
                    value: red);

                Set(
                    x: 8,
                    y: 8 - radius,
                    mask: mask,
                    value: blue);

                Require(
                    condition: Evaluate(
                        x: 8,
                        y: 8,
                        bit: bit,
                        output: out var actual)
                    && actual == (red + blue) / 2,
                    message: "average first occupied radius");

                Require(
                    condition: !Evaluate(
                        x: 8 + radius,
                        y: 8,
                        bit: bit,
                        output: out var _),
                    message: "marked source is preserved");

                if (radius < 7)
                {
                    Set(
                        x: 8 - radius - 1,
                        y: 8,
                        mask: mask,
                        value: white);

                    Require(
                        condition: Evaluate(
                            x: 8,
                            y: 8,
                            bit: bit,
                            output: out actual)
                        && actual == (red + blue) / 2,
                        message: "farther radius is ignored");
                }
            }
        }

        Array.Clear(array: stencil);
        Array.Clear(array: color);

        Set(
            x: 0,
            y: 1,
            mask: 1,
            value: red);

        Require(
            condition: !Evaluate(
                x: 1,
                y: 1,
                bit: 0,
                output: out var _),
            message: "zero coordinate excluded from neighborhood");

        Require(
            condition: !Evaluate(
                x: 15,
                y: 15,
                bit: 0,
                output: out var _),
            message: "empty neighborhood leaves destination unchanged");

        Require(
            condition: !Evaluate(
                x: -1,
                y: 0,
                bit: 0,
                output: out var _)
            && !Evaluate(
                x: 1,
                y: 1,
                bit: 8,
                output: out var _),
            message: "invalid coordinate or bit rejected");

        Span<byte> constants = stackalloc byte[StencilMaskedDilationCompiler.GuestConstantBytes];
        constants.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[0x10..],
            value: extent);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[0x74..],
            value: 7);

        Require(
            condition: StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: constants,
                width: extent,
                height: extent,
                groupsX: 2,
                groupsY: 2,
                groupsZ: 1,
                extent: out var bound,
                bit: out var selectedBit)
            && bound == extent
            && selectedBit == 7,
            message: "captured constant ABI normalized");

        Require(
            condition: !StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: constants,
                width: extent,
                height: extent,
                groupsX: 1,
                groupsY: 2,
                groupsZ: 1,
                extent: out var _,
                bit: out var _)
            && !StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: constants,
                width: extent,
                height: extent,
                groupsX: 2,
                groupsY: 2,
                groupsZ: 2,
                extent: out var _,
                bit: out var _)
            && !StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: constants[..143],
                width: extent,
                height: extent,
                groupsX: 2,
                groupsY: 2,
                groupsZ: 1,
                extent: out var _,
                bit: out var _),
            message: "incomplete dispatch and truncated constants rejected");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: constants[0x74..],
            value: 8);

        Require(
            condition: !StencilMaskedDilationCompiler.TryReadParameters(
                guestConstants: constants,
                width: extent,
                height: extent,
                groupsX: 2,
                groupsY: 2,
                groupsZ: 1,
                extent: out var _,
                bit: out var _),
            message: "nonphysical stencil bit rejected");

        var resource = new ResourceDescription
        {
            Dimension = 3, Width = extent, Height = extent, DepthOrArraySize = 1, MipLevels = 1,
            Format = 19, SampleCount = 1, Flags = 0x1800002
        };

        var descriptor =
            Convert.FromHexString(
                s: "16000000040000008816000000000000000000000100000001000000000000000000000000000000");

        Require(
            condition: StencilPlaneViewPolicy.TryResolve(
                storage: resource,
                descriptor: descriptor,
                subresource: out var subresource)
            && subresource == 1,
            message: "captured stencil plane resolves to subresource one");

        descriptor[24] = 0;

        Require(
            condition: !StencilPlaneViewPolicy.TryResolve(
                storage: resource,
                descriptor: descriptor,
                subresource: out var _),
            message: "depth plane not mistaken for stencil");

        descriptor[24] = 1;
        resource.Flags |= 8;

        Require(
            condition: !StencilPlaneViewPolicy.TryResolve(
                storage: resource,
                descriptor: descriptor,
                subresource: out var _),
            message: "denied shader resource rejected");

        Console.WriteLine(value: "R21 stencil-plane, dilation geometry, parameter and CPU pixel contracts passed.");

        void Set(
            int x,
            int y,
            byte mask,
            Vector4 value)
        {
            stencil[y * extent + x] = mask;
            color[y * extent + x] = value;
        }

        bool Evaluate(
            int x,
            int y,
            uint bit,
            out Vector4 output)
        {
            return StencilMaskedDilationCompiler.TryEvaluatePixel(
                stencil: stencil,
                colors: color,
                extent: extent,
                x: x,
                y: y,
                bit: bit,
                output: out output);
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"R21 dilation contract failed: {message}.");
        }
    }
}
