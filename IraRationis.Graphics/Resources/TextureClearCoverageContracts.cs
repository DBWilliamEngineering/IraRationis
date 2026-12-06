// SPDX-License-Identifier: GPL-3.0-or-later

using TerraFX.Interop.Windows;

namespace IraRationis.Graphics.Resources;

internal static class TextureClearCoverageContracts
{
    internal static void Verify()
    {
        Require([Rect(0, 0, 8, 16), Rect(8, 0, 16, 16)], 16, 16, true, "vertical split");
        Require([Rect(0, 0, 16, 8), Rect(0, 8, 16, 16)], 16, 16, true, "horizontal split");
        Require([Rect(0, 0, 8, 16), Rect(8, 0, 16, 8), Rect(8, 8, 16, 16)],
            16, 16, true, "irregular partition");
        Require([Rect(-4, -4, 10, 20), Rect(6, 0, 20, 16)], 16, 16, true, "clipped overlap");
        Require([Rect(0, 0, 7, 16), Rect(8, 0, 16, 16)], 16, 16, false, "one-pixel column gap");
        Require([Rect(0, 0, 16, 7), Rect(0, 8, 16, 16)], 16, 16, false, "one-pixel row gap");
        Require([Rect(0, 0, 16, 4), Rect(0, 12, 16, 16), Rect(0, 4, 4, 12), Rect(12, 4, 16, 12)],
            16, 16, false, "interior hole");
        Require([Rect(0, 0, 8, 16), Rect(0, 0, 8, 16)], 16, 16, false, "overlap is not extra area");
        Require([Rect(0, 0, 0, 16), Rect(17, 0, 19, 16)], 16, 16, false, "empty and outside");
        Require([Rect(0, 0, int.MaxValue, 1), Rect(0, 1, int.MaxValue, int.MaxValue)],
            int.MaxValue, int.MaxValue, true, "extreme extent without area overflow");

        var strips = new RECT[TextureClearCoverage.MaximumRectangles];
        for (var index = 0; index < strips.Length; index++)
        {
            strips[index] = Rect(index, 0, index + 1, 1);
        }

        Require(strips, strips.Length, 1, true, "maximum rectangle budget");
        Require(strips.AsSpan(1), strips.Length, 1, false, "missing first strip");
        Require(new RECT[TextureClearCoverage.MaximumRectangles + 1], 1, 1, false, "budget refusal");

        // Independent per-pixel oracle for small authored rectangles. Includes
        // clipping, overlapping, empty, reversed, and nonuniform partitions.
        var random = new Random(0x495258);
        var cases = new RECT[12];
        for (var trial = 0; trial < 2048; trial++)
        {
            var width = random.Next(1, 9);
            var height = random.Next(1, 9);
            var count = random.Next(1, cases.Length + 1);

            for (var index = 0; index < count; index++)
            {
                cases[index] = Rect(random.Next(-2, width + 3), random.Next(-2, height + 3),
                    random.Next(-2, width + 3), random.Next(-2, height + 3));
            }

            var input = cases.AsSpan(0, count);
            Require(input, width, height, PixelOracle(input, width, height), "deterministic pixel oracle");
        }
    }

    private static bool PixelOracle(ReadOnlySpan<RECT> rectangles, int width, int height)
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

    private static RECT Rect(int left, int top, int right, int bottom)
    {
        return new RECT { left = left, top = top, right = right, bottom = bottom };
    }

    private static void Require(ReadOnlySpan<RECT> rectangles, int width, int height, bool expected, string name)
    {
        if (TextureClearCoverage.Covers(rectangles, width, height) != expected)
        {
            throw new InvalidOperationException($"Texture clear coverage contract failed: {name}.");
        }
    }
}
