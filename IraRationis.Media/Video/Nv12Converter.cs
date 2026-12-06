// /*
//  * @file Nv12Converter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Video\Nv12Converter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Video;

/// <summary>Converts 8-bit NV12 to opaque BGRA using BT.709 limited-range coefficients.</summary>
public static class Nv12Converter
{
    public static void Convert(
        ReadOnlySpan<byte> lumaPlane,
        int yStride,
        ReadOnlySpan<byte> chromaPlane,
        int uvStride,
        int width,
        int height,
        Span<byte> bgra,
        int outputStride)
    {
        if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(width),
                message: "Even positive dimensions required.");
        }

        var rowBytes = checked(width * 4);

        Validate(
            length: lumaPlane.Length,
            stride: yStride,
            rowBytes: width,
            rows: height);

        Validate(
            length: chromaPlane.Length,
            stride: uvStride,
            rowBytes: width,
            rows: height / 2);

        Validate(
            length: bgra.Length,
            stride: outputStride,
            rowBytes: rowBytes,
            rows: height);

        if (lumaPlane.Overlaps(other: bgra) || chromaPlane.Overlaps(other: bgra))
        {
            throw new ArgumentException(message: "Input and output must not overlap.");
        }

        // O(width * height) CPU fallback; the GPU presenter should avoid this conversion when its path is usable.
        for (var row = 0; row < height; row++)
        {
            var luma = lumaPlane.Slice(
                start: row * yStride,
                length: width);

            var chroma = chromaPlane.Slice(
                start: row / 2 * uvStride,
                length: width);

            var output = bgra.Slice(
                start: row * outputStride,
                length: rowBytes);

            for (var coordinateX = 0; coordinateX < width; coordinateX++)
            {
                var lumaOffset = luma[index: coordinateX] - 16;
                var blueChromaOffset = chroma[index: coordinateX & ~1] - 128;
                var redChromaOffset = chroma[index: (coordinateX & ~1) + 1] - 128;
                var offset = coordinateX * 4;

                output[index: offset] = Clamp(value: (298 * lumaOffset + 541 * blueChromaOffset + 128) >> 8);

                output[index: offset + 1] =
                    Clamp(value: (298 * lumaOffset - 55 * blueChromaOffset - 136 * redChromaOffset + 128) >> 8);

                output[index: offset + 2] = Clamp(value: (298 * lumaOffset + 459 * redChromaOffset + 128) >> 8);

                output[index: offset + 3] = 255;
            }
        }
    }

    private static void Validate(
        int length,
        int stride,
        int rowBytes,
        int rows)
    {
        if (stride < rowBytes || (long)(rows - 1) * stride + rowBytes > length)
        {
            throw new ArgumentException(message: "Plane extent exceeds its buffer.");
        }
    }

    private static byte Clamp(
        int value)
    {
        return (byte)Math.Clamp(
            value: value,
            min: 0,
            max: 255);
    }
}
