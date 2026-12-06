// /*
//  * @file MeshStencilUploadLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\MeshStencilUploadLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file MeshStencilUploadLayout.cs
 * @description Computes the byte ranges for one retained GPU upload.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Shaders.Mesh;

namespace IraRationis.Graphics.Drawing.Models;

internal readonly record struct MeshStencilUploadLayout(
    int GeometryLength,
    int UvLength)
{
    internal const int ConstantsAllocation = 256;

    private const int GeometryAlignment = 16;

    private const int RawElementAlignment = sizeof(uint);

    internal int GeometryBytes
    {
        get
        {
            return Align(
                length: GeometryLength,
                alignment: GeometryAlignment);
        }
    }

    internal int UvBytes
    {
        get
        {
            return Align(
                length: UvLength,
                alignment: RawElementAlignment);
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

    internal bool CanFitGeometry(
        int bytes)
    {
        return bytes > 0 && bytes <= GeometryBytes;
    }

    internal bool CanFitUv(
        int bytes)
    {
        return bytes > 0 && bytes <= UvBytes;
    }

    internal static bool TryGetUvLength(
        MeshVertexStream stream,
        uint maximumReference,
        ulong root,
        int inputLimit,
        out int bytes)
    {
        bytes = 0;

        if (root == 0
            || inputLimit <= 0
            || stream.Format is not (2 or 8)
            || stream.ElementBytes
            != (stream.Format == 2
                ? 8
                : 4)
            || stream.Stride < stream.ElementBytes
            || (stream.Stride & 3U) != 0
            || !stream.TryGetExtent(
                maximumReference: maximumReference,
                end: out var extent)
            || extent > (ulong)inputLimit
            || extent <= stream.BaseOffset
            || root > ulong.MaxValue - extent)
        {
            return false;
        }

        bytes = (int)(extent - stream.BaseOffset);

        return true;
    }

    private static int Align(
        int length,
        int alignment)
    {
        return (length + alignment - 1) & ~(alignment - 1);
    }
}
