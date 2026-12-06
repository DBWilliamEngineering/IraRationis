// /*
//  * @file PitchedPlaneCopy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Textures\PitchedPlaneCopy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Textures;

/// <summary>Copies active plane bytes without modifying destination row padding.</summary>
internal static class PitchedPlaneCopy
{
    internal static void Copy(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationOffset,
        int destinationStride,
        int rowBytes,
        int rows)
    {
        if (rows <= 0
            || rowBytes <= 0
            || sourceStride < rowBytes
            || destinationStride < rowBytes
            || destinationOffset < 0)
        {
            throw new ArgumentException(message: "Invalid pitched plane dimensions.");
        }

        var sourceEnd = (long)(rows - 1) * sourceStride + rowBytes;
        var destinationEnd = destinationOffset + (long)(rows - 1) * destinationStride + rowBytes;

        if (sourceEnd > source.Length || destinationEnd > destination.Length)
        {
            throw new ArgumentException(
                message: $"Plane copy exceeds buffer: rows={rows}; rowBytes={rowBytes}; "
                + $"sourceRequired={sourceEnd}; sourceAvailable={source.Length}; "
                + $"destinationRequired={destinationEnd}; destinationAvailable={destination.Length}.");
        }

        for (var row = 0; row < rows; row++)
        {
            var sourceOffset = row * sourceStride;
            var targetOffset = destinationOffset + row * destinationStride;

            source
                .Slice(
                    start: sourceOffset,
                    length: rowBytes)
                .CopyTo(
                    destination: destination.Slice(
                        start: targetOffset,
                        length: rowBytes));
        }
    }
}
