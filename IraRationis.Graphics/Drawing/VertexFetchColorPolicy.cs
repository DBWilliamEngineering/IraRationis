using System.Buffers.Binary;
using IraRationis.Graphics.Resources;

namespace IraRationis.Graphics.Drawing;

internal static class VertexFetchColorPolicy
{
    internal const uint Rgb10A2 = 24;
    internal const uint Bgra8 = 87;
    internal const uint Bgra8Srgb = 91;

    // Only four-byte float/UNORM targets with a validated output interpretation,
    // plus the existing A8 depthless path. Integer outputs need different HLSL.
    internal static bool Supports(uint format, bool depthBound)
    {
        return format is Rgb10A2 or HostTextureViewFormats.Rgb11Float
            or HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb
            or Bgra8 or Bgra8Srgb
            || (!depthBound && format == HostTextureViewFormats.A8Unorm);
    }

    internal static bool MatchesTarget(ReadOnlySpan<byte> record, uint format)
    {
        return record.Length == 40 && BinaryPrimitives.ReadUInt32LittleEndian(record) == 15
            && BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) == format
            && !record[8..36].ContainsAnyExcept((byte)0)
            && BinaryPrimitives.ReadUInt32LittleEndian(record[36..]) == 1;
    }

    // Independent readback oracle for the existing authored triangle: RGB
    // (0.25, 0.5, 0.75), alpha 1; clear RGB zero, alpha 1. This is never used
    // to generate GPU output or guest memory contents.
    internal static bool MatchesProbePixel(uint format, uint pixel, bool covered)
    {
        if (format == Rgb10A2)
        {
            if (!covered)
            {
                return pixel == 0xC0000000u;
            }
            return Near(pixel & 1023, 256u)
                && Near((pixel >> 10) & 1023, 512u)
                && Near((pixel >> 20) & 1023, 767u)
                && (pixel >> 30) == 3;
        }
        if (format == HostTextureViewFormats.Rgb11Float)
        {
            // All fixture values have exact unsigned floating-point encodings.
            const uint expected = 0x340u | (0x380u << 11) | (0x1D0u << 22);
            return pixel == (covered ? expected : 0u);
        }
        if (format is not (HostTextureViewFormats.Rgba8Unorm or HostTextureViewFormats.Rgba8Srgb or Bgra8 or Bgra8Srgb))
        {
            return false;
        }
        if (!covered)
        {
            return pixel == 0xFF000000u;
        }
        var srgb = format is HostTextureViewFormats.Rgba8Srgb or Bgra8Srgb;
        var bgra = format is Bgra8 or Bgra8Srgb;
        var red = srgb ? 137u : 64u;
        var green = srgb ? 188u : 128u;
        var blue = srgb ? 225u : 191u;
        return (pixel >> 24) == 255 && Near(pixel & 255, bgra ? blue : red)
            && Near((pixel >> 8) & 255, green) && Near((pixel >> 16) & 255, bgra ? red : blue);
    }

    private static bool Near(uint value, uint expected)
    {
        return Math.Abs((long)value - expected) <= 1;
    }
}
