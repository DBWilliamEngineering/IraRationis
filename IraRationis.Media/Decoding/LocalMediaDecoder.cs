// /*
//  * @file LocalMediaDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\LocalMediaDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using IraRationis.Media.Decoding.Models;

namespace IraRationis.Media.Decoding;

/// <summary>Bounded, local-file FFmpeg adapter for standalone authorized media tests.</summary>
public static class LocalMediaDecoder
{
    public static async Task<DecodedClip> DecodeAsync(
        string ffmpegPath,
        string inputPath,
        int width = 320,
        int height = 180,
        int seconds = 2)
    {
        if (width is < 2 or > 1920
            || height is < 2 or > 1080
            || (width & 1) != 0
            || (height & 1) != 0
            || seconds is < 1 or > 5
            || (long)width * height * 45 * seconds > 128L * 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(width),
                message: "Clip exceeds the decode budget.");
        }

        var executable = Path.GetFullPath(path: ffmpegPath);
        var input = Path.GetFullPath(path: inputPath);

        if (!File.Exists(path: executable) || !File.Exists(path: input))
        {
            throw new FileNotFoundException(message: "FFmpeg executable or local clip not found.");
        }

        var directory = Directory.CreateTempSubdirectory(prefix: "irx-media-");

        try
        {
            var video = Path.Combine(
                path1: directory.FullName,
                path2: "video.nv12");

            var audio = Path.Combine(
                path1: directory.FullName,
                path2: "audio.pcm");

            var duration = seconds.ToString(provider: CultureInfo.InvariantCulture);

            await RunAsync(
                executable: executable,
                input: input,
                outputArgs:
                [
                    "-map", "0:v:0", "-an", "-t", duration, "-vf",
                    $"scale={width}:{height}:out_color_matrix=bt709:out_range=tv,fps=30,format=nv12", "-f", "rawvideo",
                    video
                ]);

            await RunAsync(
                executable: executable,
                input: input,
                outputArgs:
                [
                    "-map", "0:a:0", "-vn", "-t", duration,
                    "-ac", "2", "-ar", "48000", "-f", "s16le", audio
                ]);

            var frameBytes = checked(width * height * 3 / 2);
            var videoSize = new FileInfo(fileName: video).Length;
            var audioSize = new FileInfo(fileName: audio).Length;

            if (videoSize <= 0
                || videoSize % frameBytes != 0
                || videoSize > (long)frameBytes * 30 * seconds
                || audioSize <= 0
                || audioSize % 4 != 0
                || audioSize > 48000L * 4 * seconds)
            {
                throw new InvalidDataException(message: "Decoded payload exceeds bounds or is misaligned.");
            }

            var frames = await File.ReadAllBytesAsync(path: video);
            var bytes = await File.ReadAllBytesAsync(path: audio);
            var pcm = new short[bytes.Length / 2];

            for (var index = 0; index < pcm.Length; index++)
            {
                pcm[index] = BinaryPrimitives.ReadInt16LittleEndian(
                    source: bytes.AsSpan(
                        start: index * 2,
                        length: 2));
            }

            return new DecodedClip(
                Width: width,
                Height: height,
                Nv12: frames,
                Pcm: pcm,
                SampleRate: 48000,
                Channels: 2);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task RunAsync(
        string executable,
        string input,
        string[] outputArgs)
    {
        var start = new ProcessStartInfo(fileName: executable)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (var arg in new[]
                 {
                     "-hide_banner", "-nostdin", "-loglevel", "error", "-protocol_whitelist", "file,pipe", "-i", input
                 })
        {
            start.ArgumentList.Add(item: arg);
        }

        foreach (var arg in outputArgs)
        {
            start.ArgumentList.Add(item: arg);
        }

        using var process = Process.Start(startInfo: start)
            ?? throw new InvalidOperationException(message: "FFmpeg did not start.");

        var errors = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(delay: TimeSpan.FromSeconds(seconds: 30));

        try
        {
            await process.WaitForExitAsync(cancellationToken: timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            await process.WaitForExitAsync();

            throw new TimeoutException(message: "Media decode exceeded 30 seconds.");
        }

        var message = await errors;

        if (process.ExitCode != 0)
        {
            throw new InvalidDataException(message: $"FFmpeg exit {process.ExitCode}: {message}");
        }
    }
}
