// SPDX-License-Identifier: GPL-3.0-or-later

using System.Numerics;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.Resources;

/// <summary>Logical single-sample, non-depth 2D subresource geometry, independent of storage and writers.</summary>
internal static class Texture2DGeometry
{
    internal static bool TryGetExtent(in ResourceDescription description, uint subresource,
        out uint width, out uint height)
    {
        width = 0;
        height = 0;

        if (description.Dimension != 3 || description.Width is 0 or > 16384 ||
            description.Height is 0 or > 16384 || description.DepthOrArraySize is 0 or > 2048 ||
            description.MipLevels is 0 or > 15 || description.SampleCount != 1 || description.SampleQuality != 0 ||
            (description.Flags & 2U) != 0 || subresource >= (uint)description.MipLevels * description.DepthOrArraySize)
        {
            return false;
        }

        if (description.MipLevels > BitOperations.Log2(Math.Max(description.Width, description.Height)) + 1)
        {
            return false;
        }

        var mip = (int)(subresource % description.MipLevels);
        width = Math.Max(1U, (uint)description.Width >> mip);
        height = Math.Max(1U, description.Height >> mip);

        return true;
    }
}
