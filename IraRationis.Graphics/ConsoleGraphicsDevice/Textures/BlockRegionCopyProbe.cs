// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyBlockRegionContracts()
    {
        var source = RasterTexture(330, 330, 4);
        source.Format = 17;
        var destination = RasterTexture(5808, 5808, 0);
        destination.Format = 71;
        var box = new LinearCopyBox { Right = 66, Bottom = 66, Back = 1 };

        if (!BlockRegionCopyPolicy.TryPlan(source, 0, destination, 0, 5544, 5544, box, out var plan) ||
            plan.RowBytes != 528 || plan.Rows != 66 || plan.TexelWidth != 264 || plan.TexelHeight != 264 ||
            BlockRegionCopyPolicy.TryPlan(source, 0, destination, 0, 5548, 5544, box, out _) ||
            BlockRegionCopyPolicy.TryPlan(source, 0, destination, 0, 1, 0, box, out _))
        {
            throw new InvalidOperationException("Block region geometry contract failed.");
        }

        destination.Format = 77;

        if (BlockRegionCopyPolicy.TryPlan(source, 0, destination, 0, 0, 0, box, out _))
        {
            throw new InvalidOperationException("Block region accepted mismatched storage widths.");
        }

        var coverage = new PendingRegionImage(0, 0, 132, 132);
        var first = new RegionSampleCompiler.Region(0, 0, 66, 66);

        if (coverage.Add(first) || coverage.Add(first) ||
            coverage.Add(new RegionSampleCompiler.Region(66, 0, 66, 66)) ||
            coverage.Add(new RegionSampleCompiler.Region(0, 66, 66, 66)) ||
            !coverage.Add(new RegionSampleCompiler.Region(66, 66, 66, 66)))
        {
            throw new InvalidOperationException("Block region duplicate or complete coverage contract failed.");
        }

        Console.WriteLine("[graphics-probe] Packed-to-BC rectangular copy geometry and coverage contracts passed (CPU only).");
    }
}
