// /*
//  * @file Texture2DGeometry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Texture2DGeometry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Numerics;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Resources;

/// <summary>Logical single-sample, non-depth 2D subresource geometry, independent of storage and writers.</summary>
internal static class Texture2DGeometry
{
    internal static bool TryGetExtent(
        in ResourceDescription description,
        uint subresource,
        out uint width,
        out uint height)
    {
        width = 0;
        height = 0;

        if (description.Dimension != 3
            || description.Width is 0 or > 16384
            || description.Height is 0 or > 16384
            || description.DepthOrArraySize is 0 or > 2048
            || description.MipLevels is 0 or > 15
            || description.SampleCount != 1
            || description.SampleQuality != 0
            || (description.Flags & 2U) != 0
            || subresource >= (uint)description.MipLevels * description.DepthOrArraySize)
        {
            return false;
        }

        if (description.MipLevels
            > BitOperations.Log2(
                value: Math.Max(
                    val1: description.Width,
                    val2: description.Height))
            + 1)
        {
            return false;
        }

        var mip = (int)(subresource % description.MipLevels);

        width = Math.Max(
            val1: 1U,
            val2: (uint)description.Width >> mip);

        height = Math.Max(
            val1: 1U,
            val2: description.Height >> mip);

        return true;
    }
}
