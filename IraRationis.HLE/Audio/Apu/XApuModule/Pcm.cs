// /*
//  * @file Pcm.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuModule\Pcm.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Numerics;
using IraRationis.Media.Audio;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static partial class XApuModule
{
    internal static XApuPcmObservation? PcmObservation;

    /// <summary>
    ///     Registers a host-owned, nonblocking observer for one connection and voice.
    ///     Pass null to detach. The caller owns the sink's lifetime.
    /// </summary>
    public static bool AttachPcmSink(
        nint handle,
        uint stream,
        IPcmPacketSink? sink)
    {
        if (!Connections.TryGetValue(
                key: handle,
                value: out var connection))
        {
            return false;
        }

        lock (connection.Gate)
        {
            if (connection.Closed || stream >= (uint)connection.Voices.Length)
            {
                return false;
            }

            connection.PcmStream = stream;

            connection.PcmSink = sink;

            return true;
        }
    }

    /// <summary>
    ///     Observes one explicitly selected stream on the first connection that supplies
    ///     valid PCM. This is a diagnostic voice tap, not a mixer. Dispose before
    ///     disposing the caller-owned sink. Do not re-enter XApu from sink callbacks.
    /// </summary>
    public static IDisposable BeginPcmObservation(
        uint stream,
        IPcmPacketSink sink)
    {
        ArgumentNullException.ThrowIfNull(argument: sink);

        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            value: stream,
            other: 500U);

        var observation = new XApuPcmObservation(
            stream: stream,
            sink: sink);

        return Interlocked.CompareExchange(
            location1: ref PcmObservation,
            value: observation,
            comparand: null) is not null
            ? throw new InvalidOperationException(message: "A runtime PCM observation is already active.")
            : observation;
    }

    // Int16 -> float is exact at this power-of-two scale. Vectorize the common
    // interleaved path without changing sample count, channel order or gain.
    private static void ConvertInterleavedPcm(
        ReadOnlySpan<short> source,
        Span<float> destination)
    {
        const float scale = 1.0f / 32768.0f;
        var offset = 0;

        if (Vector.IsHardwareAccelerated)
        {
            var width = Vector<short>.Count;
            var half = Vector<int>.Count;
            var gain = new Vector<float>(value: scale);

            for (; offset <= source.Length - width; offset += width)
            {
                var packed = new Vector<short>(
                    values: source.Slice(
                        start: offset,
                        length: width));

                Vector.Widen(
                    source: packed,
                    low: out var low,
                    high: out var high);

                (Vector.ConvertToSingle(value: low) * gain).CopyTo(
                    destination: destination.Slice(
                        start: offset,
                        length: half));

                (Vector.ConvertToSingle(value: high) * gain).CopyTo(
                    destination: destination.Slice(
                        start: offset + half,
                        length: half));
            }
        }

        for (; offset < source.Length; offset++)
        {
            destination[index: offset] = source[index: offset] * scale;
        }
    }

    private static void ObservePcm(
        XApuConnection connection,
        uint stream,
        ReadOnlySpan<short> samples,
        int channels)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        var sink = connection.PcmSink;

        if (sink is null)
        {
            var observation = Volatile.Read(location: ref PcmObservation);

            if (observation is not null)
            {
                observation.Observe(
                    connection: connection,
                    index: stream,
                    samples: samples,
                    channels: channels);
            }
            else
            {
                RuntimePcmPlayback.Observe(
                    connection: connection,
                    stream: stream,
                    samples: samples,
                    channels: channels);
            }

            return;
        }

        if (connection.PcmStream != stream)
        {
            return;
        }

        try
        {
            _ = sink.TrySubmit(
                samples: samples,
                channels: channels);
        }
        catch (Exception)
        {
            // Diagnostics must not change the guest result or unwind across the unmanaged ABI.
            connection.PcmSink = null;
        }
    }
}
