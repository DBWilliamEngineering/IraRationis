// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\gpu-media\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Security.Cryptography;
using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.Media.Decoding;
using IraRationis.Media.Video;

namespace GpuMedia;

internal static class Program
{
    private static int Main(
        string[] args)
    {
        if (args.Length != 0 && args is not ["--clip", var _])
        {
            Console.Error.WriteLine(value: "Usage: GpuMedia [--clip <local authorized MP4>]");

            return 2;
        }

        TestInvalidInput();

        TestPattern(
            width: 2,
            height: 2);

        TestPattern(
            width: 320,
            height: 180);

        TestPattern(
            width: 514,
            height: 34);

        if (args.Length == 2)
        {
            TestClip(path: args[1]);
        }

        Console.WriteLine(value: "IRX-R42 GPU media contracts passed.");

        return 0;
    }

    private static void TestPattern(
        int width,
        int height)
    {
        // Padded source rows are intentional, distinct from D3D12's upload pitches.
        var yStride = width + 7;
        var uvStride = width + 13;
        var lumaPlane = new byte[checked(yStride * height)];
        var chromaPlane = new byte[checked(uvStride * height / 2)];
        var random = new Random(Seed: 42 + width);

        random.NextBytes(buffer: lumaPlane);

        random.NextBytes(buffer: chromaPlane);

        // Explicit neutral black and white pixels, and a non-neutral chroma block.
        lumaPlane[0] = 16;

        lumaPlane[1] = 235;

        lumaPlane[yStride] = 81;

        lumaPlane[yStride + 1] = 145;

        chromaPlane[0] = 128;

        chromaPlane[1] = 128;

        if (width >= 4)
        {
            chromaPlane[2] = 16;

            chromaPlane[3] = 240;
        }

        var frame = Nv12UploadFrame.Capture(
            luma: lumaPlane,
            lumaStride: yStride,
            chroma: chromaPlane,
            chromaStride: uvStride,
            width: width,
            height: height,
            timestamp: 0);

        VerifyFrame(
            frame: frame,
            lumaPlane: lumaPlane,
            yStride: yStride,
            chromaPlane: chromaPlane,
            uvStride: uvStride,
            name: "synthetic");
    }

    private static void TestClip(
        string path)
    {
        var clip = MediaFoundationDecoder.Decode(inputPath: path);
        var yBytes = checked(clip.Width * clip.Height);
        var indexes = new[] { 0, clip.FrameCount / 2, clip.FrameCount - 1 };

        foreach (var index in indexes.Distinct())
        {
            var pixels = clip.GetFrame(index: index);
            var lumaPlane = pixels[..yBytes];
            var chromaPlane = pixels[yBytes..];

            var frame = Nv12UploadFrame.Capture(
                luma: lumaPlane,
                lumaStride: clip.Width,
                chroma: chromaPlane,
                chromaStride: clip.Width,
                width: clip.Width,
                height: clip.Height,
                timestamp: index * 10_000_000L / 30);

            VerifyFrame(
                frame: frame,
                lumaPlane: lumaPlane,
                yStride: clip.Width,
                chromaPlane: chromaPlane,
                uvStride: clip.Width,
                name: $"clip frame {index}");
        }
    }

    private static void VerifyFrame(
        Nv12UploadFrame frame,
        ReadOnlySpan<byte> lumaPlane,
        int yStride,
        ReadOnlySpan<byte> chromaPlane,
        int uvStride,
        string name)
    {
        var bytes = checked(frame.Width * frame.Height * 4);
        var expected = new byte[bytes];
        var actual = new byte[bytes];

        frame.ConvertToBgra(
            destination: expected,
            stride: frame.Width * 4);

        actual
            .AsSpan()
            .Fill(value: 0xCD);

        ConsoleGraphicsDevice.ConvertNv12FrameOnGpu(
            luma: lumaPlane,
            lumaStride: yStride,
            chroma: chromaPlane,
            chromaStride: uvStride,
            width: frame.Width,
            height: frame.Height,
            bgra: actual,
            report: Console.Out);

        var mismatches = 0;
        var maximumError = 0;
        var first = -1;

        for (var index = 0; index < actual.Length; index++)
        {
            var error = Math.Abs(value: actual[index] - expected[index]);

            maximumError = Math.Max(
                val1: maximumError,
                val2: error);

            if (error != 0)
            {
                if (first < 0)
                {
                    first = index;
                }

                mismatches++;
            }
        }

        Console.WriteLine(
            value: $"[media] IRX-R42: {name}; size={frame.Width}x{frame.Height}; "
            + $"channelsCompared={bytes}; mismatches={mismatches}; maxError={maximumError}; "
            + $"SHA256={Convert.ToHexString(inArray: SHA256.HashData(source: actual))}.");

        if (first >= 0)
        {
            throw new InvalidOperationException(
                message: $"GPU/CPU mismatch at byte {first}: "
                + $"expected {expected[first]}, actual {actual[first]}.");
        }
    }

    private static void TestInvalidInput()
    {
        try
        {
            ConsoleGraphicsDevice.ConvertNv12FrameOnGpu(
                luma: new byte[4],
                lumaStride: 2,
                chroma: new byte[2],
                chromaStride: 2,
                width: 3,
                height: 2,
                bgra: new byte[24],
                report: Console.Out);
        }
        catch (ArgumentOutOfRangeException)
        {
            Console.WriteLine(value: "[media] IRX-R42: invalid dimensions rejected before native submission.");

            return;
        }

        throw new InvalidOperationException(message: "Odd NV12 dimensions were accepted.");
    }
}
