// /*
//  * @file BlockRegionCopyProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\BlockRegionCopyProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static void VerifyBlockRegionContracts()
    {
        var source = RasterTexture(
            width: 330,
            height: 330,
            flags: 4);

        source.Format = 17;

        var destination = RasterTexture(
            width: 5808,
            height: 5808,
            flags: 0);

        destination.Format = 71;
        var box = new LinearCopyBox { Right = 66, Bottom = 66, Back = 1 };

        if (!BlockRegionCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 0,
                x: 5544,
                y: 5544,
                box: box,
                plan: out var plan)
            || plan.RowBytes != 528
            || plan.Rows != 66
            || plan.TexelWidth != 264
            || plan.TexelHeight != 264
            || BlockRegionCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 0,
                x: 5548,
                y: 5544,
                box: box,
                plan: out var _)
            || BlockRegionCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 0,
                x: 1,
                y: 0,
                box: box,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Block region geometry contract failed.");
        }

        destination.Format = 77;

        if (BlockRegionCopyPolicy.TryPlan(
                source: source,
                sourceSubresource: 0,
                destination: destination,
                destinationSubresource: 0,
                x: 0,
                y: 0,
                box: box,
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Block region accepted mismatched storage widths.");
        }

        var coverage = new PendingRegionImage(
            host: 0,
            queue: 0,
            width: 132,
            height: 132);

        var first = new RegionSampleCompiler.Region(
            X: 0,
            Y: 0,
            Width: 66,
            Height: 66);

        if (coverage.Add(region: first)
            || coverage.Add(region: first)
            || coverage.Add(
                region: new RegionSampleCompiler.Region(
                    X: 66,
                    Y: 0,
                    Width: 66,
                    Height: 66))
            || coverage.Add(
                region: new RegionSampleCompiler.Region(
                    X: 0,
                    Y: 66,
                    Width: 66,
                    Height: 66))
            || !coverage.Add(
                region: new RegionSampleCompiler.Region(
                    X: 66,
                    Y: 66,
                    Width: 66,
                    Height: 66)))
        {
            throw new InvalidOperationException(
                message: "Block region duplicate or complete coverage contract failed.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Packed-to-BC rectangular copy geometry and coverage contracts passed (CPU only).");
    }
}
