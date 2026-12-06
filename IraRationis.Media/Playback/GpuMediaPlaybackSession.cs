// /*
//  * @file GpuMediaPlaybackSession.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\GpuMediaPlaybackSession.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using IraRationis.Media.Audio;
using IraRationis.Media.Decoding.Models;
using IraRationis.Media.Playback.Models;
using IraRationis.Media.Presentation.WindowsVideoWindow;

namespace IraRationis.Media.Playback;

/// <summary>Bounded local media playback, synchronized to the PCM device clock.</summary>
public static class GpuMediaPlaybackSession
{
    public static PlaybackResult Play(
        DecodedClip clip,
        Func<nint, int, int, IGpuVideoPresenter> createPresenter)
    {
        ArgumentNullException.ThrowIfNull(argument: clip);

        ArgumentNullException.ThrowIfNull(argument: createPresenter);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        if (clip.Width is < 2 or > 1920
            || clip.Height is < 2 or > 1080
            || (clip.Width & 1) != 0
            || (clip.Height & 1) != 0
            || clip.Nv12.Length == 0
            || clip.Nv12.Length > 128 * 1024 * 1024
            || clip.Nv12.Length % clip.FrameBytes != 0
            || clip.FrameCount > 150
            || clip.SampleRate != 48000
            || clip.Channels != 2
            || clip.Pcm.Length == 0
            || clip.Pcm.Length % 2 != 0
            || clip.Pcm.Length > 48000 * 2 * 5)
        {
            throw new InvalidDataException(message: "Invalid bounded playback clip.");
        }

        var duration = clip.Pcm.Length / (double)(clip.SampleRate * clip.Channels);

        if (Math.Abs(value: duration - clip.FrameCount / 30.0) > 1.0 / 30.0)
        {
            throw new InvalidDataException(message: "Video and PCM durations disagree by more than one frame.");
        }

        var diagnostics = Environment.GetEnvironmentVariable(variable: "IRX_HOST_MEDIA_DIAGNOSTICS") == "1";

        if (diagnostics)
        {
            var peak = 0;

            foreach (var sample in clip.Pcm)
            {
                peak = Math.Max(
                    val1: peak,
                    val2: Math.Abs(value: (int)sample));
            }

            Report(
                message: $"clip accepted; frames={clip.FrameCount}; size={clip.Width}x{clip.Height}; "
                + $"pcmSamples={clip.Pcm.Length}; peak={peak}.");
        }

        var stage = "window";

        try
        {
            return PlayCore(
                clip: clip,
                createPresenter: createPresenter,
                duration: duration,
                diagnostics: diagnostics,
                stage: ref stage);
        }
        catch (Exception exception)
        {
            if (diagnostics)
            {
                Report(
                    message: $"failed; stage={stage}; error={exception.GetType().Name}; "
                    + $"HRESULT=0x{exception.HResult:X8}.");

                Report(message: exception.ToString());
            }

            throw;
        }
    }

    private static PlaybackResult PlayCore(
        DecodedClip clip,
        Func<nint, int, int, IGpuVideoPresenter> createPresenter,
        double duration,
        bool diagnostics,
        ref string stage)
    {
        using var window = new WindowsVideoWindow(
            width: clip.Width,
            height: clip.Height);

        stage = "presenter initialization";

        using var presenter = createPresenter(
            arg1: window.Handle,
            arg2: clip.Width,
            arg3: clip.Height);

        stage = "audio initialization";

        using var audio = new WindowsPcmClock(clip: clip);

        if (diagnostics)
        {
            Report(message: "window, GPU presenter and audio clock initialized.");
        }

        var timeline = new HostFrameTimeline(count: clip.FrameCount);

        stage = "first frame window pump";

        if (!window.Pump())
        {
            stage = "cancellation and disposal";

            return new PlaybackResult(
                PresentedFrames: 0,
                SkippedFrames: 0,
                Cancelled: true,
                AudioSeconds: 0);
        }

        // Keep audio stopped during the initial submission. A slow first Present
        // must not cause the opening image to be skipped by the audio clock.
        var firstStarted = Stopwatch.GetTimestamp();

        stage = "first frame timeline selection";

        if (!timeline.TrySelect(
                audioSeconds: 0,
                frame: out var first))
        {
            throw new InvalidOperationException(message: "Unable to select the opening frame.");
        }

        stage = "first frame retrieval";

        var pixels = clip.GetFrame(index: first);

        if (diagnostics)
        {
            Report(
                message: $"preroll input; index={first}; frameCount={clip.FrameCount}; "
                + $"bytes={pixels.Length}; expectedBytes={clip.FrameBytes}; "
                + $"size={clip.Width}x{clip.Height}.");
        }

        stage = "first frame GPU presenter";

        var accepted = presenter.Present(nv12: pixels);

        stage = "first frame timeline accounting";

        timeline.Record(accepted: accepted);

        if (diagnostics)
        {
            Report(
                message: FormattableString.Invariant(
                    formattable:
                    $"preroll; accepted={accepted}; index={first}; ms={Stopwatch.GetElapsedTime(startingTimestamp: firstStarted).TotalMilliseconds:F3}; content unverified."));
        }

        if (!accepted)
        {
            throw new InvalidOperationException(message: "Opening frame was not accepted; audio not started.");
        }

        stage = "post-preroll window pump";

        if (!window.Pump())
        {
            stage = "cancellation and disposal";

            return new PlaybackResult(
                PresentedFrames: timeline.Presented,
                SkippedFrames: timeline.Skipped,
                Cancelled: true,
                AudioSeconds: 0);
        }

        stage = "audio start";

        var timer = Stopwatch.StartNew();

        audio.Start();

        stage = "playback";

        var clockAdvanced = false;

        if (diagnostics)
        {
            Report(message: "audio start returned successfully after first frame acceptance.");
        }

        while (window.Pump())
        {
            if (timer.Elapsed.TotalSeconds > duration + 5)
            {
                throw new TimeoutException(message: "GPU playback exceeded its bounded deadline.");
            }

            stage = "audio clock read";

            var done = audio.Done;
            var seconds = audio.Seconds;

            stage = "playback timeline selection";

            var selected = timeline.TrySelect(
                audioSeconds: seconds,
                frame: out var index);

            if (diagnostics && !clockAdvanced && timeline.Position > 0)
            {
                clockAdvanced = true;

                Report(
                    message: FormattableString.Invariant(
                        formattable: $"audio clock advanced; seconds={timeline.Position:F3}."));
            }

            if (selected)
            {
                stage = "playback frame retrieval";

                var frame = clip.GetFrame(index: index);

                stage = "playback GPU presenter";

                var frameAccepted = presenter.Present(nv12: frame);

                stage = "playback timeline accounting";

                timeline.Record(accepted: frameAccepted);
            }

            if (done)
            {
                timeline.Finish();

                stage = "completion and disposal";

                if (diagnostics)
                {
                    Report(
                        message: FormattableString.Invariant(
                            formattable:
                            $"completed; accepted={timeline.Presented}; skipped={timeline.Skipped}; audioSeconds={timeline.Position:F3}; expectedSeconds={duration:F3}; audible output unverified."));
                }

                return new PlaybackResult(
                    PresentedFrames: timeline.Presented,
                    SkippedFrames: timeline.Skipped,
                    Cancelled: false,
                    AudioSeconds: timeline.Position);
            }

            stage = "playback window pump";

            Thread.Sleep(millisecondsTimeout: 2);
        }

        stage = "cancellation and disposal";

        if (diagnostics)
        {
            Report(
                message: FormattableString.Invariant(
                    formattable:
                    $"cancelled; accepted={timeline.Presented}; skipped={timeline.Skipped}; audioSeconds={timeline.Position:F3}."));
        }

        return new PlaybackResult(
            PresentedFrames: timeline.Presented,
            SkippedFrames: timeline.Skipped,
            Cancelled: true,
            AudioSeconds: timeline.Position);
    }

    private static void Report(
        string message)
    {
        try
        {
            Console.Error.WriteLine(value: $"[media] IRX-R48-HOST: {message}");
        }
        catch (Exception)
        {
            // Diagnostic output is best effort and cannot alter playback results.
        }
    }
}
