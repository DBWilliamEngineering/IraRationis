using System.Buffers.Binary;

namespace IraRationis.Shaders.Native.Lowering;

public static class NativeRasterLaneContracts
{
    private const uint End = 0xbf810000u;

    public static string VertexSource()
    {
        // Color *= 0.5 in the vertex stage. Export color before overwriting v4;
        // the later write must not mutate the recorded export. Then export pos and UV.
        uint[] words = [Multiply(4, 4, 240), Multiply(5, 5, 240), Multiply(6, 6, 240),
            Export(32, false), Sources(4, 5, 6, 7),
            Move(4, 128), Export(12, false), Sources(0, 1, 2, 3),
            Export(33, true), Sources(8, 9, 10, 11), End];
        return NativeRasterLaneCompiler.LowerVertex(Bytes(words), 12);
    }

    public static string PixelSource()
    {
        // Add 0.5 to red and double green; preserve blue and alpha.
        uint[] words = [Add(0, 0, 240), Multiply(1, 1, 244),
            Export(0, true), Sources(0, 1, 2, 3), End];
        return NativeRasterLaneCompiler.LowerPixel(Bytes(words), 8);
    }

    public static void Verify()
    {
        var vertex = VertexSource();
        var pixel = PixelSource();
        if (!vertex.Contains("SV_Position", StringComparison.Ordinal)
            || !vertex.Contains("asfloat", StringComparison.Ordinal)
            || !pixel.Contains("SV_Target0", StringComparison.Ordinal)
            || vertex.Contains("[loop]", StringComparison.Ordinal)
            || pixel.Contains("[loop]", StringComparison.Ordinal)
            || vertex.Contains("ExecuteLane(", StringComparison.Ordinal)
            || pixel.Contains("ExecuteLane(", StringComparison.Ordinal)
            || !vertex.Contains("laneStatus=1u;", StringComparison.Ordinal)
            || !pixel.Contains("laneStatus=1u;", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Native raster stage emission failed.");
        }
        ExpectRefused([Export(0, false), Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(0, true) | 0x400u, Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(0, true) | 0x1000u, Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(0, true) & ~1u, Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(1, true), Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(0, true), Sources(0, 1, 2, 8), End]);
        ExpectRefused([Export(0, false), Sources(0, 1, 2, 3), Export(0, true), Sources(0, 1, 2, 3), End]);
        ExpectRefused([Export(0, true), Sources(0, 1, 2, 3), Move(0, 128), End]);
        ExpectRefused([0xbf820000u, Export(0, true), Sources(0, 1, 2, 3), End]);
    }

    private static void ExpectRefused(uint[] words)
    {
        try
        {
            _ = NativeRasterLaneCompiler.LowerPixel(Bytes(words), 8);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return;
        }
        throw new InvalidOperationException("Invalid native raster interface admitted.");
    }

    private static uint Multiply(uint destination, uint second, uint first)
    {
        return (8u << 25) | (destination << 17) | (second << 9) | first;
    }

    private static uint Add(uint destination, uint second, uint first)
    {
        return (3u << 25) | (destination << 17) | (second << 9) | first;
    }

    private static uint Move(uint destination, uint first)
    {
        return 0x7e000200u | (destination << 17) | first;
    }

    private static uint Export(uint target, bool done)
    {
        return 0xf800000fu | (target << 4) | (done ? 0x800u : 0u);
    }

    private static uint Sources(uint a, uint b, uint c, uint d)
    {
        return a | (b << 8) | (c << 16) | (d << 24);
    }

    private static byte[] Bytes(ReadOnlySpan<uint> words)
    {
        var result = new byte[checked(words.Length * sizeof(uint))];
        for (var index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(index * sizeof(uint)), words[index]);
        }
        return result;
    }
}
