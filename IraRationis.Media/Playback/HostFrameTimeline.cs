// /*
//  * @file HostFrameTimeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\HostFrameTimeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Playback;

/// <summary>Single-owner, fixed-rate host playback accounting. Never resubmits a frame.</summary>
internal sealed class HostFrameTimeline
{
    // Fixed playback rate used by the local media path, not guest render FPS.
    private const int PlaybackFramesPerSecond = 30;

    private const int NoSelectedFrame = -1;

    private readonly int _count;

    private bool _finished;

    private int _last = NoSelectedFrame;

    private bool _pending;

    internal HostFrameTimeline(
        int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: count,
            other: 1);

        _count = count;
    }

    internal int Presented
    {
        get;

        private set;
    }

    internal int Skipped
    {
        get;

        private set;
    }

    internal double Position
    {
        get;

        private set;
    }

    internal bool TrySelect(
        double audioSeconds,
        out int frame)
    {
        if (_pending || _finished)
        {
            throw new InvalidOperationException(message: "Cannot select a frame in the current timeline state.");
        }

        if (!double.IsFinite(d: audioSeconds) || audioSeconds < 0)
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(audioSeconds));
        }

        Position = Math.Max(
            val1: Position,
            val2: audioSeconds);

        frame = (int)Math.Min(
            val1: _count - 1,
            val2: Math.Floor(d: Position * PlaybackFramesPerSecond));

        if (frame <= _last)
        {
            return false;
        }

        Skipped += frame - _last - 1;

        _last = frame;

        _pending = true;

        return true;
    }

    internal void Record(
        bool accepted)
    {
        if (!_pending)
        {
            throw new InvalidOperationException(message: "No selected frame to record.");
        }

        _pending = false;

        if (accepted)
        {
            Presented++;
        }
        else
        {
            Skipped++;
        }
    }

    internal void Finish()
    {
        if (_pending || _finished)
        {
            throw new InvalidOperationException(message: "Cannot finish the current timeline.");
        }

        Skipped += _count - _last - 1;

        _finished = true;
    }
}
