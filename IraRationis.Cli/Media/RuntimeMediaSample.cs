// /*
//  * @file RuntimeMediaSample.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Media\RuntimeMediaSample.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Cli.Diagnostics;
using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.Graphics.Media;
using IraRationis.HLE.Runtime.Models;
using IraRationis.Media.Decoding;
using IraRationis.Media.Playback;

namespace IraRationis.Cli.Media;

/// <summary>
///     Explicit opt-in host service for the original IRX native media sample ABI.
///     Not a console movie ABI, and not an automatic intro or title replacement.
/// </summary>
internal sealed unsafe class RuntimeMediaSample : IDisposable
{
    private static RuntimeMediaSample? _active;

    private readonly string _clipPath;

    private int _invoked;

    private RuntimeMediaSample(
        string clipPath)
    {
        _clipPath = clipPath;
    }

    public void Dispose()
    {
        _ = Interlocked.CompareExchange(
            location1: ref _active,
            value: null,
            comparand: this);
    }

    internal static RuntimeMediaSample? Begin()
    {
        var path = Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_MEDIA_CLIP");

        if (string.IsNullOrWhiteSpace(value: path))
        {
            return null;
        }

        path = Path.GetFullPath(path: path);

        if (!File.Exists(path: path)
            || !Path
                .GetExtension(path: path)
                .Equals(
                    value: ".mp4",
                    comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(message: "IRX_SAMPLE_MEDIA_CLIP must select an existing local MP4.");
        }

        var sample = new RuntimeMediaSample(clipPath: path);

        return Interlocked.CompareExchange(
            location1: ref _active,
            value: sample,
            comparand: null) is not null
            ? throw new InvalidOperationException(message: "An IRX media sample session is already active.")
            : sample;
    }

    internal static HleModule CreateModule()
    {
        var address = (nuint)(delegate* unmanaged[Stdcall]<int>)&Play;

        return new HleModule(
            Name: "IRX authored media sample",
            Dlls: ["irx-sample-media.dll"],
            Exports:
            [
                new HleExport(
                    Name: "IrxPlaySampleMedia",
                    Address: address)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Play()
    {
        var sample = Volatile.Read(location: ref _active);

        if (sample is null
            || Thread.CurrentThread.Name != "title-main"
            || Interlocked.CompareExchange(
                location1: ref sample._invoked,
                value: 1,
                comparand: 0)
            != 0)
        {
            return 1;
        }

        RuntimeStartupObservation.RecordSampleRequested();

        try
        {
            var result = sample.Run();

            RuntimeStartupObservation.RecordSampleResult(success: result == 0);

            return result;
        }
        catch (Exception exception)
        {
            RuntimeStartupObservation.RecordSampleResult(success: false);

            // No managed exception may unwind through the native sample ABI.
            try
            {
                Console.Error.WriteLine(
                    value: $"[media] IRX-R44: sample failed: {exception.GetType().Name}: {exception.Message}");
            }
            catch (Exception)
            {
                // Reporting is best-effort at the unmanaged boundary.
            }

            return 2;
        }
    }

    private int Run()
    {
        var decoder = Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_MEDIA_FFMPEG");

        if (!string.IsNullOrWhiteSpace(value: decoder))
        {
            return RunStreaming(decoder: decoder);
        }

        var clip = MediaFoundationDecoder.Decode(inputPath: _clipPath);

        using var context = new MediaGpuContext(
            report: Console.Out,
            useRuntimeDevice: true);

        // Two independent playback lifetimes prove that device and PSO reuse are real.
        // Each window, SwapChain, frame ring and fence is disposed before the next begins.
        for (var pass = 1; pass <= 2; pass++)
        {
            var result = GpuMediaPlaybackSession.Play(
                clip: clip,
                createPresenter: (window, width, height) => new RuntimeMediaPresenter(
                    window: window,
                    width: width,
                    height: height,
                    context: context));

            Console.WriteLine(
                value: $"[media] IRX-R44: pass={pass}; presented={result.PresentedFrames}; "
                + $"skipped={result.SkippedFrames}; cancelled={result.Cancelled}; "
                + $"audioSeconds={result.AudioSeconds:F3}; sourceFrames={clip.FrameCount}.");

            if (result.Cancelled || result.PresentedFrames != clip.FrameCount || result.SkippedFrames != 0)
            {
                return 3;
            }
        }

        return 0;
    }

    private int RunStreaming(
        string decoder)
    {
        using var context = new MediaGpuContext(
            report: Console.Out,
            useRuntimeDevice: true);

        if (Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_SCALAR_BATCH") == "1")
        {
            ConsoleGraphicsDevice.VerifyAuthoredScalarBatch(context: context);
        }

        if (Environment.GetEnvironmentVariable(variable: "IRX_SAMPLE_PROGRAMMABLE_RASTER") == "1")
        {
            ConsoleGraphicsDevice.VerifyAuthoredRaster(context: context);
        }

        var result = StreamingMediaSession.PlayGpu(
            ffmpeg: decoder,
            input: _clipPath,
            createPresenter: (window, width, height) => new RuntimeMediaPresenter(
                window: window,
                width: width,
                height: height,
                context: context));

        Console.WriteLine(
            value: FormattableString.Invariant(
                formattable:
                $"[media] IRX-R56: decoded={result.DecodedFrames}; presented={result.PresentedFrames}; skipped={result.SkippedFrames}; cancelled={result.Cancelled}; audioSeconds={result.AudioSeconds:F3}; queueCapacity={StreamingMediaSession.FrameQueueCapacity}."));

        return result.Cancelled || result.PresentedFrames == 0 || result.SkippedFrames != 0
            ? 3
            : 0;
    }
}
