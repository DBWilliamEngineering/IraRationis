// /*
//  * @file TextureClearCoverageContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\TextureClearCoverageContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Resources;

internal static class TextureClearCoverageContracts
{
    internal static void Verify()
    {
        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 8,
                    bottom: 16),
                Rect(
                    left: 8,
                    top: 0,
                    right: 16,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: true,
            name: "vertical split");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 16,
                    bottom: 8),
                Rect(
                    left: 0,
                    top: 8,
                    right: 16,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: true,
            name: "horizontal split");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 8,
                    bottom: 16),
                Rect(
                    left: 8,
                    top: 0,
                    right: 16,
                    bottom: 8),
                Rect(
                    left: 8,
                    top: 8,
                    right: 16,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: true,
            name: "irregular partition");

        Require(
            rectangles:
            [
                Rect(
                    left: -4,
                    top: -4,
                    right: 10,
                    bottom: 20),
                Rect(
                    left: 6,
                    top: 0,
                    right: 20,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: true,
            name: "clipped overlap");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 7,
                    bottom: 16),
                Rect(
                    left: 8,
                    top: 0,
                    right: 16,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: false,
            name: "one-pixel column gap");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 16,
                    bottom: 7),
                Rect(
                    left: 0,
                    top: 8,
                    right: 16,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: false,
            name: "one-pixel row gap");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 16,
                    bottom: 4),
                Rect(
                    left: 0,
                    top: 12,
                    right: 16,
                    bottom: 16),
                Rect(
                    left: 0,
                    top: 4,
                    right: 4,
                    bottom: 12),
                Rect(
                    left: 12,
                    top: 4,
                    right: 16,
                    bottom: 12)
            ],
            width: 16,
            height: 16,
            expected: false,
            name: "interior hole");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 8,
                    bottom: 16),
                Rect(
                    left: 0,
                    top: 0,
                    right: 8,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: false,
            name: "overlap is not extra area");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: 0,
                    bottom: 16),
                Rect(
                    left: 17,
                    top: 0,
                    right: 19,
                    bottom: 16)
            ],
            width: 16,
            height: 16,
            expected: false,
            name: "empty and outside");

        Require(
            rectangles:
            [
                Rect(
                    left: 0,
                    top: 0,
                    right: int.MaxValue,
                    bottom: 1),
                Rect(
                    left: 0,
                    top: 1,
                    right: int.MaxValue,
                    bottom: int.MaxValue)
            ],
            width: int.MaxValue,
            height: int.MaxValue,
            expected: true,
            name: "extreme extent without area overflow");

        var strips = new RECT[TextureClearCoverage.MaximumRectangles];

        for (var index = 0; index < strips.Length; index++)
        {
            strips[index] = Rect(
                left: index,
                top: 0,
                right: index + 1,
                bottom: 1);
        }

        Require(
            rectangles: strips,
            width: strips.Length,
            height: 1,
            expected: true,
            name: "maximum rectangle budget");

        Require(
            rectangles: strips.AsSpan(start: 1),
            width: strips.Length,
            height: 1,
            expected: false,
            name: "missing first strip");

        Require(
            rectangles: new RECT[TextureClearCoverage.MaximumRectangles + 1],
            width: 1,
            height: 1,
            expected: false,
            name: "budget refusal");

        // Independent per-pixel oracle for small authored rectangles. Includes
        // clipping, overlapping, empty, reversed, and nonuniform partitions.
        var random = new Random(Seed: 0x495258);
        var cases = new RECT[12];

        for (var trial = 0; trial < 2048; trial++)
        {
            var width = random.Next(
                minValue: 1,
                maxValue: 9);

            var height = random.Next(
                minValue: 1,
                maxValue: 9);

            var count = random.Next(
                minValue: 1,
                maxValue: cases.Length + 1);

            for (var index = 0; index < count; index++)
            {
                cases[index] = Rect(
                    left: random.Next(
                        minValue: -2,
                        maxValue: width + 3),
                    top: random.Next(
                        minValue: -2,
                        maxValue: height + 3),
                    right: random.Next(
                        minValue: -2,
                        maxValue: width + 3),
                    bottom: random.Next(
                        minValue: -2,
                        maxValue: height + 3));
            }

            var input = cases.AsSpan(
                start: 0,
                length: count);

            Require(
                rectangles: input,
                width: width,
                height: height,
                expected: PixelOracle(
                    rectangles: input,
                    width: width,
                    height: height),
                name: "deterministic pixel oracle");
        }
    }

    private static bool PixelOracle(
        ReadOnlySpan<RECT> rectangles,
        int width,
        int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var covered = false;

                foreach (ref readonly var rect in rectangles)
                {
                    if (rect.left <= x && rect.right > x && rect.top <= y && rect.bottom > y)
                    {
                        covered = true;

                        break;
                    }
                }

                if (!covered)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static RECT Rect(
        int left,
        int top,
        int right,
        int bottom)
    {
        return new RECT { left = left, top = top, right = right, bottom = bottom };
    }

    private static void Require(
        ReadOnlySpan<RECT> rectangles,
        int width,
        int height,
        bool expected,
        string name)
    {
        if (TextureClearCoverage.Covers(
                rectangles: rectangles,
                width: width,
                height: height)
            != expected)
        {
            throw new InvalidOperationException(message: $"Texture clear coverage contract failed: {name}.");
        }
    }
}
