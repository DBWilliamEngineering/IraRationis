// /*
//  * @file StreamingMediaSession.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\StreamingMediaSession.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Channels;
using IraRationis.Media.Audio;
using IraRationis.Media.Playback.Models;
using IraRationis.Media.Presentation.WindowsVideoWindow;
using IraRationis.Media.Video;

namespace IraRationis.Media.Playback;

/// <summary>Bounded local playback: streamed NV12, predecoded PCM, native audio master clock.</summary>
public static class StreamingMediaSession
{
    public const int FrameQueueCapacity = 4;

    private const int FramesPerSecond = 30;

    private const int SampleRate = 48000;

    private const int Channels = 2;

    public static StreamingPlaybackResult Play(
        string ffmpeg,
        string input,
        int seconds = 30)
    {
        return PlayCore(
            ffmpeg: ffmpeg,
            input: input,
            seconds: seconds,
            createPresenter: null);
    }

    public static StreamingPlaybackResult PlayGpu(
        string ffmpeg,
        string input,
        Func<nint, int, int, IGpuVideoPresenter> createPresenter,
        int seconds = 30)
    {
        ArgumentNullException.ThrowIfNull(argument: createPresenter);

        return PlayCore(
            ffmpeg: ffmpeg,
            input: input,
            seconds: seconds,
            createPresenter: createPresenter);
    }

    private static StreamingPlaybackResult PlayCore(
        string ffmpeg,
        string input,
        int seconds,
        Func<nint, int, int, IGpuVideoPresenter>? createPresenter)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        if (seconds is < 1 or > 30)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(seconds));
        }

        // Fixed output contract until timestamped, variable-resolution sources are supported.
        const int width = 640;
        const int height = 360;
        const int frameBytes = width * height * 3 / 2;

        using var audioDeadline = new CancellationTokenSource(delay: TimeSpan.FromSeconds(seconds: 30));

        short[] pcm;

        try
        {
            pcm = DecodeAudioAsync(
                    ffmpeg: ffmpeg,
                    input: input,
                    seconds: seconds,
                    cancellationToken: audioDeadline.Token)
                .GetAwaiter()
                .GetResult();
        }
        catch (OperationCanceledException) when (audioDeadline.IsCancellationRequested)
        {
            throw new TimeoutException(message: "PCM decode exceeded its deadline.");
        }

        var duration = pcm.Length / (double)(SampleRate * Channels);

        var queue = Channel.CreateBounded<StreamingMediaSessionVideoFrame>(
            options: new BoundedChannelOptions(capacity: FrameQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait
            });

        using var stop = new CancellationTokenSource(delay: TimeSpan.FromSeconds(seconds: 60));

        var producer = ProduceAsync(
            ffmpeg: ffmpeg,
            input: input,
            seconds: seconds,
            width: width,
            height: height,
            frameBytes: frameBytes,
            writer: queue.Writer,
            cancellationToken: stop.Token);

        StreamingMediaSessionVideoFrame? pending = null;

        var decoded = 0;
        var presented = 0;
        var position = 0.0;

        try
        {
            // Prebuffer the first complete frame before starting the device clock.
            using var prebuffer = CancellationTokenSource.CreateLinkedTokenSource(token: stop.Token);

            prebuffer.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 10));

            if (!queue
                    .Reader.WaitToReadAsync(cancellationToken: prebuffer.Token)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult()
                || !queue.Reader.TryRead(item: out var first))
            {
                producer
                    .GetAwaiter()
                    .GetResult();

                throw new InvalidDataException(message: "Decoder produced no video frames.");
            }

            pending = first;

            using var window = new WindowsVideoWindow(
                width: width,
                height: height);

            using var presenter = createPresenter?.Invoke(
                arg1: window.Handle,
                arg2: width,
                arg3: height);

            using var audio = new WindowsPcmClock(
                pcm: pcm,
                sampleRate: SampleRate,
                channels: Channels);

            if (createPresenter is not null && presenter is null)
            {
                throw new InvalidOperationException(message: "GPU presenter factory returned null.");
            }

            var pixels = presenter is null
                ? new byte[width * height * 4]
                : null;

            if (!window.Pump())
            {
                return new StreamingPlaybackResult(
                    DecodedFrames: 0,
                    PresentedFrames: 0,
                    SkippedFrames: 0,
                    Cancelled: true,
                    AudioSeconds: 0);
            }

            // Submit the opening frame before starting the PCM master clock.
            if (!PresentFrame(
                    frame: first,
                    frameBytes: frameBytes,
                    width: width,
                    height: height,
                    window: window,
                    presenter: presenter,
                    pixels: pixels))
            {
                throw new InvalidOperationException(message: "Opening streamed frame was not accepted.");
            }

            ArrayPool<byte>.Shared.Return(array: first.Buffer);

            pending = null;
            decoded = 1;
            presented = 1;

            if (!window.Pump())
            {
                return new StreamingPlaybackResult(
                    DecodedFrames: decoded,
                    PresentedFrames: presented,
                    SkippedFrames: 0,
                    Cancelled: true,
                    AudioSeconds: 0);
            }

            var timer = Stopwatch.StartNew();

            audio.Start();

            while (window.Pump())
            {
                if (timer.Elapsed.TotalSeconds > duration + 10)
                {
                    throw new TimeoutException(message: "Streaming playback did not complete within its deadline.");
                }

                if (producer.IsFaulted || producer.IsCanceled)
                {
                    producer
                        .GetAwaiter()
                        .GetResult();
                }

                var done = audio.Done;

                position = Math.Max(
                    val1: position,
                    val2: audio.Seconds);

                var target = done
                    ? int.MaxValue
                    : (int)(position * FramesPerSecond);

                StreamingMediaSessionVideoFrame? selected = null;

                try
                {
                    for (;;)
                    {
                        if (pending == null)
                        {
                            if (!queue.Reader.TryRead(item: out var frame))
                            {
                                break;
                            }

                            pending = frame;
                        }

                        if (pending.Value.Index > target)
                        {
                            break;
                        }

                        if (selected is { } older)
                        {
                            ArrayPool<byte>.Shared.Return(array: older.Buffer);
                        }

                        selected = pending;

                        pending = null;

                        decoded++;
                    }

                    if (selected is { } current)
                    {
                        if (!done
                            && PresentFrame(
                                frame: current,
                                frameBytes: frameBytes,
                                width: width,
                                height: height,
                                window: window,
                                presenter: presenter,
                                pixels: pixels))
                        {
                            presented++;
                        }
                    }
                    else if (pixels is not null)
                    {
                        // Software windows need repainting; GPU frames are submitted only once.
                        window.Draw(pixels: pixels);
                    }
                }
                finally
                {
                    if (selected is { } released)
                    {
                        ArrayPool<byte>.Shared.Return(array: released.Buffer);
                    }
                }

                if (done && pending == null && queue.Reader.Completion.IsCompleted)
                {
                    producer
                        .GetAwaiter()
                        .GetResult();

                    if (decoded == 0
                        || Math.Abs(value: decoded / (double)FramesPerSecond - duration)
                        > 1.0 / FramesPerSecond + 0.000001)
                    {
                        throw new InvalidDataException(
                            message: "Decoded video and audio durations disagree by more than one frame.");
                    }

                    return new StreamingPlaybackResult(
                        DecodedFrames: decoded,
                        PresentedFrames: presented,
                        SkippedFrames: decoded - presented,
                        Cancelled: false,
                        AudioSeconds: position);
                }

                Thread.Sleep(millisecondsTimeout: 5);
            }

            return new StreamingPlaybackResult(
                DecodedFrames: decoded,
                PresentedFrames: presented,
                SkippedFrames: decoded - presented,
                Cancelled: true,
                AudioSeconds: position);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(message: "Video decoder exceeded its deadline.");
        }
        finally
        {
            stop.Cancel();

            try
            {
                producer
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                // Preserve the playback error or cancellation result while stopping the producer.
            }

            if (pending is { } remaining)
            {
                ArrayPool<byte>.Shared.Return(array: remaining.Buffer);
            }

            while (queue.Reader.TryRead(item: out var remainingFrame))
            {
                ArrayPool<byte>.Shared.Return(array: remainingFrame.Buffer);
            }
        }
    }

    private static bool PresentFrame(
        StreamingMediaSessionVideoFrame frame,
        int frameBytes,
        int width,
        int height,
        WindowsVideoWindow window,
        IGpuVideoPresenter? presenter,
        byte[]? pixels)
    {
        var data = frame.Buffer.AsSpan(
            start: 0,
            length: frameBytes);

        if (presenter is not null)
        {
            return presenter.Present(nv12: data);
        }

        var target = pixels ?? throw new InvalidOperationException(message: "Missing software pixel buffer.");
        var lumaBytes = width * height;

        Nv12Converter.Convert(
            lumaPlane: data[..lumaBytes],
            yStride: width,
            chromaPlane: data[lumaBytes..],
            uvStride: width,
            width: width,
            height: height,
            bgra: target,
            outputStride: width * 4);

        return window.Draw(pixels: target);
    }

    private static async Task<short[]> DecodeAudioAsync(
        string ffmpeg,
        string input,
        int seconds,
        CancellationToken cancellationToken)
    {
        var limit = checked(SampleRate * Channels * sizeof(short) * seconds);
        var bytes = new byte[limit];
        var count = 0;

        await LocalMediaPipe
            .ReadAsync(
                ffmpeg: ffmpeg,
                input: input,
                arguments:
                [
                    "-map", "0:a:0", "-vn", "-t", seconds.ToString(provider: CultureInfo.InvariantCulture), "-ac", "2",
                    "-ar",
                    "48000", "-f", "s16le"
                ],
                consume: async (stream, token) =>
                {
                    count = await LocalMediaPipe
                        .FillAsync(
                            stream: stream,
                            destination: bytes,
                            cancellationToken: token)
                        .ConfigureAwait(continueOnCapturedContext: false);

                    if (count == limit
                        && await stream
                            .ReadAsync(
                                buffer: new byte[1],
                                cancellationToken: token)
                            .ConfigureAwait(continueOnCapturedContext: false)
                        != 0)
                    {
                        throw new InvalidDataException(message: "Audio output exceeds the configured duration.");
                    }
                },
                cancellationToken: cancellationToken)
            .ConfigureAwait(continueOnCapturedContext: false);

        if (count == 0 || count % (Channels * sizeof(short)) != 0)
        {
            throw new InvalidDataException(message: "Missing or misaligned PCM output.");
        }

        var pcm = new short[count / sizeof(short)];

        for (var index = 0; index < pcm.Length; index++)
        {
            pcm[index] = BinaryPrimitives.ReadInt16LittleEndian(
                source: bytes.AsSpan(
                    start: index * sizeof(short),
                    length: sizeof(short)));
        }

        return pcm;
    }

    private static async Task ProduceAsync(
        string ffmpeg,
        string input,
        int seconds,
        int width,
        int height,
        int frameBytes,
        ChannelWriter<StreamingMediaSessionVideoFrame> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            await LocalMediaPipe
                .ReadAsync(
                    ffmpeg: ffmpeg,
                    input: input,
                    arguments:
                    [
                        "-map", "0:v:0", "-an", "-t", seconds.ToString(provider: CultureInfo.InvariantCulture), "-vf",
                        $"scale={width}:{height}:out_color_matrix=bt709:out_range=tv,fps=30,format=nv12", "-f",
                        "rawvideo"
                    ],
                    consume: async (stream, token) =>
                    {
                        var index = 0;

                        for (;;)
                        {
                            var buffer = ArrayPool<byte>.Shared.Rent(minimumLength: frameBytes);
                            var transferred = false;

                            try
                            {
                                var count = await LocalMediaPipe
                                    .FillAsync(
                                        stream: stream,
                                        destination: buffer.AsMemory(
                                            start: 0,
                                            length: frameBytes),
                                        cancellationToken: token)
                                    .ConfigureAwait(continueOnCapturedContext: false);

                                if (count == 0)
                                {
                                    break;
                                }

                                if (count != frameBytes || index >= seconds * FramesPerSecond)
                                {
                                    throw new InvalidDataException(
                                        message: "Truncated frame or video duration exceeds the configured limit.");
                                }

                                await writer
                                    .WriteAsync(
                                        item: new StreamingMediaSessionVideoFrame(
                                            Index: index++,
                                            Buffer: buffer),
                                        cancellationToken: token)
                                    .ConfigureAwait(continueOnCapturedContext: false);

                                transferred = true;
                            }
                            finally
                            {
                                if (!transferred)
                                {
                                    ArrayPool<byte>.Shared.Return(array: buffer);
                                }
                            }
                        }
                    },
                    cancellationToken: cancellationToken)
                .ConfigureAwait(continueOnCapturedContext: false);

            writer.TryComplete();
        }
        catch (Exception exception)
        {
            writer.TryComplete(error: exception);

            throw;
        }
    }
}
