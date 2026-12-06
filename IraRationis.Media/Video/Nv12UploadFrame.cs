// /*
//  * @file Nv12UploadFrame.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Video\Nv12UploadFrame.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Video;

/// <summary>Owns a CPU snapshot of two NV12 planes. No native resource is owned by this type.</summary>
public sealed class Nv12UploadFrame
{
    private readonly byte[] _pixels;

    private Nv12UploadFrame(
        int width,
        int height,
        long timestamp,
        byte[] pixels)
    {
        Width = width;

        Height = height;

        Timestamp = timestamp;

        _pixels = pixels;
    }

    public int Width
    {
        get;
    }

    public int Height
    {
        get;
    }

    public long Timestamp
    {
        get;
    }

    public static Nv12UploadFrame Capture(
        ReadOnlySpan<byte> luma,
        int lumaStride,
        ReadOnlySpan<byte> chroma,
        int chromaStride,
        int width,
        int height,
        long timestamp)
    {
        if (width is < 2 or > 3840 || height is < 2 or > 2160 || (width & 1) != 0 || (height & 1) != 0)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(width),
                message: "Even positive NV12 dimensions required.");
        }

        ValidatePlane(
            length: luma.Length,
            stride: lumaStride,
            width: width,
            rows: height);

        ValidatePlane(
            length: chroma.Length,
            stride: chromaStride,
            width: width,
            rows: height / 2);

        var yBytes = checked(width * height);
        var pixels = new byte[checked(yBytes + yBytes / 2)];

        CopyRows(
            source: luma,
            sourceStride: lumaStride,
            destination: pixels.AsSpan(
                start: 0,
                length: yBytes),
            destinationStride: width,
            width: width,
            rows: height);

        CopyRows(
            source: chroma,
            sourceStride: chromaStride,
            destination: pixels.AsSpan(start: yBytes),
            destinationStride: width,
            width: width,
            rows: height / 2);

        return new Nv12UploadFrame(
            width: width,
            height: height,
            timestamp: timestamp,
            pixels: pixels);
    }

    /// <summary>Copies into independently supplied upload footprints. The caller owns native submission and fences.</summary>
    public void CopyToUpload(
        Span<byte> luma,
        int lumaPitch,
        Span<byte> chroma,
        int chromaPitch)
    {
        if ((lumaPitch & 255) != 0 || (chromaPitch & 255) != 0 || luma.Overlaps(other: chroma))
        {
            throw new ArgumentException(message: "Distinct, 256-byte-aligned row pitches required.");
        }

        var yLength = checked(lumaPitch * Height);
        var uvLength = checked(chromaPitch * (Height / 2));

        if (lumaPitch < Width || chromaPitch < Width || luma.Length < yLength || chroma.Length < uvLength)
        {
            throw new ArgumentException(message: "Upload footprint is too small.");
        }

        var yBytes = Width * Height;
        var lumaPlane = luma[..yLength];
        var chromaPlane = chroma[..uvLength];

        lumaPlane.Clear();

        chromaPlane.Clear();

        CopyRows(
            source: _pixels.AsSpan(
                start: 0,
                length: yBytes),
            sourceStride: Width,
            destination: lumaPlane,
            destinationStride: lumaPitch,
            width: Width,
            rows: Height);

        CopyRows(
            source: _pixels.AsSpan(start: yBytes),
            sourceStride: Width,
            destination: chromaPlane,
            destinationStride: chromaPitch,
            width: Width,
            rows: Height / 2);
    }

    public void ConvertToBgra(
        Span<byte> destination,
        int stride)
    {
        var yBytes = Width * Height;

        Nv12Converter.Convert(
            lumaPlane: _pixels.AsSpan(
                start: 0,
                length: yBytes),
            yStride: Width,
            chromaPlane: _pixels.AsSpan(start: yBytes),
            uvStride: Width,
            width: Width,
            height: Height,
            bgra: destination,
            outputStride: stride);
    }

    private static void ValidatePlane(
        int length,
        int stride,
        int width,
        int rows)
    {
        if (stride < width || (long)(rows - 1) * stride + width > length)
        {
            throw new ArgumentException(message: "NV12 source plane is too small.");
        }
    }

    private static void CopyRows(
        ReadOnlySpan<byte> source,
        int sourceStride,
        Span<byte> destination,
        int destinationStride,
        int width,
        int rows)
    {
        for (var row = 0; row < rows; row++)
        {
            source
                .Slice(
                    start: row * sourceStride,
                    length: width)
                .CopyTo(
                    destination: destination.Slice(
                        start: row * destinationStride,
                        length: width));
        }
    }
}
