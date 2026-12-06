// /*
//  * @file MovieAudioFrameTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioFrameTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using IraRationis.HLE.Runtime.Diagnostics;

namespace IraRationis.HLE.Audio.Movie;

internal sealed partial class MovieAudioFrameTrace
{
    private const int TotalFramesOffset = 0x08;

    private const int FrameNumberOffset = 0x10;

    private const int RateNumeratorOffset = 0x14;

    private const int RateDivisorOffset = 0x18;

    [ThreadStatic] private static uint _currentThreadId;

    private long _decodeReady;

    private long _decodeWaitTicks;

    private long _decodeWaits;

    private long _lastAcceptedAudio;

    private uint _lastPacingThreadId;

    private long _maxDecodeWaitTicks;

    private nint _movie;

    private long _pacingPolls;

    private long _pacingWaits;

    internal void RecordAudio(
        nint movie)
    {
        if (movie == 0)
        {
            return;
        }

        Volatile.Write(
            location: ref _movie,
            value: movie);

        Volatile.Write(
            location: ref _lastAcceptedAudio,
            value: Stopwatch.GetTimestamp());
    }

    internal bool Observes(
        nint movie)
    {
        return movie != 0 && movie == Volatile.Read(location: ref _movie);
    }

    internal void RecordPacingPoll(
        bool requestedWait)
    {
        if (_currentThreadId == 0)
        {
            _currentThreadId = GetCurrentThreadId();
        }

        if (Volatile.Read(location: ref _lastPacingThreadId) != _currentThreadId)
        {
            Volatile.Write(
                location: ref _lastPacingThreadId,
                value: _currentThreadId);
        }

        Interlocked.Increment(location: ref _pacingPolls);

        if (requestedWait)
        {
            Interlocked.Increment(location: ref _pacingWaits);
        }
    }

    internal void RecordDecodeWait(
        bool ready,
        long ticks)
    {
        Interlocked.Increment(location: ref _decodeWaits);

        if (ready)
        {
            Interlocked.Increment(location: ref _decodeReady);
        }

        Interlocked.Add(
            location1: ref _decodeWaitTicks,
            value: ticks);

        for (var maximum = Volatile.Read(location: ref _maxDecodeWaitTicks);
             ticks > maximum;
             maximum = Volatile.Read(location: ref _maxDecodeWaitTicks))
        {
            if (Interlocked.CompareExchange(
                    location1: ref _maxDecodeWaitTicks,
                    value: ticks,
                    comparand: maximum)
                == maximum)
            {
                break;
            }
        }
    }

    internal string? TakeReport(
        long now)
    {
        var movie = Volatile.Read(location: ref _movie);
        var lastAccepted = Volatile.Read(location: ref _lastAcceptedAudio);

        if (movie == 0 || lastAccepted == 0 || now - lastAccepted > Stopwatch.Frequency)
        {
            return null;
        }

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler:
            $"{ReadFrame(movie: movie)}; binkLastPacingThreadId={Volatile.Read(location: ref _lastPacingThreadId)}; "
            + $"binkPacingPolls={Interlocked.Read(location: ref _pacingPolls)}; "
            + $"binkPacingWaits={Interlocked.Read(location: ref _pacingWaits)}; binkDecodeWaits={Interlocked.Read(location: ref _decodeWaits)}; "
            + $"binkDecodeReady={Interlocked.Read(location: ref _decodeReady)}; "
            + $"binkDecodeWaitMs={Milliseconds(ticks: Interlocked.Read(location: ref _decodeWaitTicks)):F2}; "
            + $"binkMaxDecodeWaitMs={Milliseconds(ticks: Interlocked.Read(location: ref _maxDecodeWaitTicks)):F2}");
    }

    private static string ReadFrame(
        nint movie)
    {
        // The verified title reads these HBINK fields to drive its own frame progression.
        Span<byte> header = stackalloc byte[RateDivisorOffset + sizeof(uint)];

        if (!RuntimeBridgeMemoryReader.TryReadSnapshot(
                address: movie,
                destination: header))
        {
            return "binkFrame=unavailable";
        }

        var total = BinaryPrimitives.ReadUInt32LittleEndian(source: header[TotalFramesOffset..]);
        var frame = BinaryPrimitives.ReadUInt32LittleEndian(source: header[FrameNumberOffset..]);
        var numerator = BinaryPrimitives.ReadUInt32LittleEndian(source: header[RateNumeratorOffset..]);
        var divisor = BinaryPrimitives.ReadUInt32LittleEndian(source: header[RateDivisorOffset..]);
        var rate = (double)numerator / divisor;

        if (total is > 0 and <= 1_000_000 && frame <= total && rate is >= 1 and <= 240)
        {
            return string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"binkFrame={frame}; binkTotalFrames={total}; binkTargetFramesPerSecond={rate:F3}");
        }

        return "binkFrame=unavailable";
    }

    private static double Milliseconds(
        long ticks)
    {
        return ticks * (1000.0 / Stopwatch.Frequency);
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint GetCurrentThreadId();
}
