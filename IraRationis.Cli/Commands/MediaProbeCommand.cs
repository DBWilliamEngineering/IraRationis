// /*
//  * @file MediaProbeCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\MediaProbeCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Media.Decoding;
using IraRationis.Media.Playback;

namespace IraRationis.Cli.Commands;

internal static class MediaProbeCommand
{
    internal static int Execute(
        string[] args,
        TextWriter writer)
    {
        if (args.Length is < 2 or > 3
            || (args.Length == 3 && args[2] is not ("--play" or "--stream" or "--gpu" or "--stream-gpu")))
        {
            PrintUsage(writer: writer);

            return 2;
        }

        var native = args[0] == "--mf";

        if (args.Length == 3 && args[2] is "--stream" or "--stream-gpu")
        {
            if (native)
            {
                PrintUsage(writer: writer);

                return 2;
            }

            return Stream(
                decoder: args[0],
                path: args[1],
                writer: writer,
                gpu: args[2] == "--stream-gpu");
        }

        var output = Path.Combine(
            path1: "artifacts",
            path2: "media-probe",
            path3: $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");

        var clip = native
            ? MediaFoundationDecoder.Decode(inputPath: args[1])
            : LocalMediaDecoder
                .DecodeAsync(
                    ffmpegPath: args[0],
                    inputPath: args[1])
                .GetAwaiter()
                .GetResult();

        if (args.Length == 3 && args[2] == "--gpu")
        {
            // Skip CPU thumbnail generation and inspection in this explicit GPU playback mode.
            var result =
                GpuMediaPlaybackSession.Play(
                    clip: clip,
                    createPresenter: (window, width, height) => new ProbeGpuPresenter(
                        window: window,
                        width: width,
                        height: height,
                        report: writer));

            writer.WriteLine(
                value: $"[media] IRX-R43: presented={result.PresentedFrames}; skipped={result.SkippedFrames}; "
                + $"cancelled={result.Cancelled}; audioSeconds={result.AudioSeconds:F3}; sourceFrames={clip.FrameCount}.");

            if (result.Cancelled)
            {
                return 2;
            }

            return result.PresentedFrames == 0
                ? 1
                : 0;
        }

        var report = MediaClipInspector.Inspect(
            clip: clip,
            outputDirectory: output);

        var revision = native
            ? "IRX-R37"
            : "IRX-R34";

        var backend = native
            ? "MediaFoundation"
            : "FFmpeg";

        writer.WriteLine(
            value: $"[media] {revision}: frames={report.Frames}; unique={report.DistinctFrames}; "
            + $"audioSamples={report.AudioSamples}; peak={report.Peak}; sampleRate={report.SampleRate}; "
            + $"channels={report.Channels}; backend={backend}");

        writer.WriteLine(value: $"[media] Output: {report.OutputDirectory}");

        if (args.Length != 3)
        {
            return 0;
        }

        var playback = MediaPlaybackSession.Play(clip: clip);

        writer.WriteLine(
            value: $"[media] IRX-R35: presented={playback.PresentedFrames}; skipped={playback.SkippedFrames}; "
            + $"cancelled={playback.Cancelled}; audioSeconds={playback.AudioSeconds:F3}");

        return playback.Cancelled
            ? 2
            : 0;
    }

    private static int Stream(
        string decoder,
        string path,
        TextWriter writer,
        bool gpu)
    {
        var streaming = gpu
            ? StreamingMediaSession.PlayGpu(
                ffmpeg: decoder,
                input: path,
                createPresenter: (window, width, height) => new ProbeGpuPresenter(
                    window: window,
                    width: width,
                    height: height,
                    report: writer))
            : StreamingMediaSession.Play(
                ffmpeg: decoder,
                input: path);

        writer.WriteLine(
            value: $"[media] IRX-R36: decoded={streaming.DecodedFrames}; presented={streaming.PresentedFrames}; "
            + $"skipped={streaming.SkippedFrames}; cancelled={streaming.Cancelled}; "
            + $"audioSeconds={streaming.AudioSeconds:F3}; queueCapacity={StreamingMediaSession.FrameQueueCapacity}");

        return streaming.Cancelled
            ? 2
            : streaming.PresentedFrames == 0
                ? 1
                : 0;
    }

    private static void PrintUsage(
        TextWriter writer)
    {
        writer.WriteLine(
            value: "Usage: irx media-probe <ffmpeg.exe> <local clip> [--play|--stream|--gpu|--stream-gpu]");

        writer.WriteLine(value: "       irx media-probe --mf <local MP4> [--play|--gpu]");
    }
}
