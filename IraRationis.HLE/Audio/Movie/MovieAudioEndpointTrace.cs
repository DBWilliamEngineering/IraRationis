// /*
//  * @file MovieAudioEndpointTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioEndpointTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using IraRationis.HLE.Runtime.Diagnostics;

namespace IraRationis.HLE.Audio.Movie;

internal sealed class MovieAudioEndpointTrace
{
    private const int SpatialOutputOffset = 0x3CED0;

    private const int SpatialActiveOffset = 0x3DD84;

    private const int StreamCountOffset = 0x40;

    private const int ActivatedStreamCountOffset = 0x4FC;

    private const int FirstStreamOffset = 0x500;

    private const int FirstEventOffset = 0x518;

    private const int FirstMixRingOffset = 0x530;

    private const int MixRingCapacityOffset = 0x0C;

    private const int MixRingLaneCountOffset = 0x34;

    private const int MixRingLanesOffset = 0x38;

    private const int LaneQueuedBytesOffset = 0x08;

    private const uint WaitSignaled = 0;

    private const uint WaitTimeout = 258;

    private MovieAudioEndpointEvent? _bufferEvent;

    private long _eventGeneration;

    private long _failures;

    private long _maxSignalGapTicks;

    private nint _mixerState;

    private long _signals;

    private long _timeouts;

    internal bool TryAttach(
        nint mixerState)
    {
        return mixerState > 0
            && Interlocked.CompareExchange(
                location1: ref _mixerState,
                value: mixerState,
                comparand: 0)
            == 0;
    }

    internal void Detach(
        nint mixerState)
    {
        if (Interlocked.CompareExchange(
                location1: ref _mixerState,
                value: 0,
                comparand: mixerState)
            != mixerState)
        {
            return;
        }

        ClearObservation(state: mixerState);
    }

    internal MovieAudioEndpointEvent? ObserveWait(
        nint handle)
    {
        var observed = Volatile.Read(location: ref _bufferEvent);

        return observed is not null
            && observed.Handle == handle
            && observed.MixerState == Volatile.Read(location: ref _mixerState)
                ? observed
                : null;
    }

    internal void RecordWait(
        MovieAudioEndpointEvent observed,
        uint result)
    {
        if (result == WaitTimeout)
        {
            Interlocked.Increment(location: ref _timeouts);

            return;
        }

        if (result != WaitSignaled)
        {
            Interlocked.Increment(location: ref _failures);

            return;
        }

        var now = Stopwatch.GetTimestamp();
        var previous = observed.RecordSignal(timestamp: now);

        if (previous != 0)
        {
            var gap = now - previous;

            for (var maximum = Volatile.Read(location: ref _maxSignalGapTicks);
                 gap > maximum;
                 maximum = Volatile.Read(location: ref _maxSignalGapTicks))
            {
                if (Interlocked.CompareExchange(
                        location1: ref _maxSignalGapTicks,
                        value: gap,
                        comparand: maximum)
                    == maximum)
                {
                    break;
                }
            }
        }

        Interlocked.Increment(location: ref _signals);
    }

    internal string? TakeReport(
        long now)
    {
        var state = Volatile.Read(location: ref _mixerState);

        if (state == 0)
        {
            return null;
        }

        Span<byte> active = stackalloc byte[1];

        if (!TryReadAt(
                address: state,
                offset: SpatialActiveOffset,
                destination: active)
            || active[index: 0] > 1)
        {
            ClearObservation(state: state);

            return "spatialOutput=unavailable";
        }

        if (active[index: 0] == 0)
        {
            ClearObservation(state: state);

            return "spatialOutput=inactive";
        }

        var output = state + SpatialOutputOffset;
        Span<byte> count = stackalloc byte[sizeof(uint)];
        Span<byte> stream = stackalloc byte[FirstEventOffset - ActivatedStreamCountOffset + sizeof(long)];

        if (!TryReadAt(
                address: output,
                offset: StreamCountOffset,
                destination: count)
            || !TryReadAt(
                address: output,
                offset: ActivatedStreamCountOffset,
                destination: stream)
            || ReadUInt32(
                state: count,
                offset: 0)
            != 1
            || ReadUInt32(
                state: stream,
                offset: 0)
            != 1
            || ReadPointer(
                state: stream,
                offset: FirstStreamOffset - ActivatedStreamCountOffset)
            == 0)
        {
            ClearObservation(state: state);

            return "spatialOutput=unavailable-stream-layout";
        }

        var bufferEvent = ReadPointer(
            state: stream,
            offset: FirstEventOffset - ActivatedStreamCountOffset);

        if (bufferEvent == 0)
        {
            ClearObservation(state: state);

            return "spatialOutput=unavailable-event";
        }

        if (Volatile.Read(location: ref _mixerState) != state)
        {
            return null;
        }

        var observed = Volatile.Read(location: ref _bufferEvent);
        var eventChanged = observed is null || observed.Handle != bufferEvent || observed.MixerState != state;

        if (eventChanged)
        {
            observed = new MovieAudioEndpointEvent(
                handle: bufferEvent,
                mixerState: state,
                generation: Interlocked.Increment(location: ref _eventGeneration));

            Volatile.Write(
                location: ref _bufferEvent,
                value: observed);
        }

        var binding = observed!;
        var ring = ReadMixRing(output: output);
        var lastSignal = binding.LastSignal;

        var lastSignalAge = lastSignal == 0
            ? -1
            : Stopwatch.GetElapsedTime(
                    startingTimestamp: lastSignal,
                    endingTimestamp: Math.Max(
                        val1: lastSignal,
                        val2: now))
                .TotalMilliseconds;

        var maxGap = Stopwatch.GetElapsedTime(
                startingTimestamp: 0,
                endingTimestamp: Interlocked.Read(location: ref _maxSignalGapTicks))
            .TotalMilliseconds;

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler:
            $"spatialOutput=active; endpointSignals={Interlocked.Read(location: ref _signals)}; endpointTimeouts={Interlocked.Read(location: ref _timeouts)}; "
            + $"endpointWaitFailures={Interlocked.Read(location: ref _failures)}; endpointMaxSignalGapMs={maxGap:F2}; "
            + $"endpointEventGeneration={binding.Generation}; endpointEventChanged={eventChanged}; "
            + $"endpointEventSignals={binding.Signals}; "
            + $"endpointLastSignalAgeMs={lastSignalAge:F2}; {ring}");
    }

    private void ClearObservation(
        nint state)
    {
        var observed = Volatile.Read(location: ref _bufferEvent);

        if (observed?.MixerState == state)
        {
            _ = Interlocked.CompareExchange(
                location1: ref _bufferEvent,
                value: null,
                comparand: observed);
        }
    }

    private static string ReadMixRing(
        nint output)
    {
        Span<byte> ring = stackalloc byte[MixRingLanesOffset + sizeof(long)];
        Span<byte> lane = stackalloc byte[LaneQueuedBytesOffset + sizeof(uint)];

        if (TryReadAt(
                address: output,
                offset: FirstMixRingOffset,
                destination: ring)
            && ReadUInt32(
                state: ring,
                offset: MixRingLaneCountOffset)
            != 0
            && RuntimeBridgeMemoryReader.TryReadSnapshot(
                address: ReadPointer(
                    state: ring,
                    offset: MixRingLanesOffset),
                destination: lane))
        {
            var capacity = ReadUInt32(
                state: ring,
                offset: MixRingCapacityOffset);

            var queued = ReadUInt32(
                state: lane,
                offset: LaneQueuedBytesOffset);

            if (capacity is > 0 and <= 64 * 1024 && queued <= capacity)
            {
                return string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"mixedLane0QueuedBytes={queued}; mixedLane0CapacityBytes={capacity}");
            }
        }

        return "mixedLane0=unavailable";
    }

    private static bool TryReadAt(
        nint address,
        int offset,
        Span<byte> destination)
    {
        return address > 0
            && address <= nint.MaxValue - offset
            && RuntimeBridgeMemoryReader.TryReadSnapshot(
                address: address + offset,
                destination: destination);
    }

    private static uint ReadUInt32(
        ReadOnlySpan<byte> state,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: state[offset..]);
    }

    private static nint ReadPointer(
        ReadOnlySpan<byte> state,
        int offset)
    {
        return unchecked((nint)BinaryPrimitives.ReadUInt64LittleEndian(source: state[offset..]));
    }
}
