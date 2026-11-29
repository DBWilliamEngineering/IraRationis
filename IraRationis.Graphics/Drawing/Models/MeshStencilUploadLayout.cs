/*
 * @file MeshStencilUploadLayout.cs
 * @description Computes the byte ranges for one retained GPU upload.
 * @author Damon William
 * @date 2026-11-29
 */

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct MeshStencilUploadLayout(int GeometryLength, int UvLength)
{
    internal const int ConstantsAllocation = 256;
    private const int GeometryAlignment = 16;
    private const int RawElementAlignment = sizeof(uint);

    internal int GeometryBytes
    {
        get
        {
            return Align(GeometryLength, GeometryAlignment);
        }
    }

    internal int UvBytes
    {
        get
        {
            return Align(UvLength, RawElementAlignment);
        }
    }

    internal int UvOffset
    {
        get
        {
            return ConstantsAllocation + GeometryBytes;
        }
    }

    internal int Capacity
    {
        get
        {
            return UvOffset + UvBytes;
        }
    }

    private static int Align(int length, int alignment)
    {
        return (length + alignment - 1) & ~(alignment - 1);
    }
}
