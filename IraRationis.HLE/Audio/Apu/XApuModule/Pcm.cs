// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Media.Audio;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static partial class XApuModule
{
    internal static XApuPcmObservation? _pcmObservation;

    /// <summary>
    ///     Registers a host-owned, nonblocking observer for one connection and voice.
    ///     Pass null to detach. The caller owns the sink's lifetime.
    /// </summary>
    public static bool AttachPcmSink(nint handle, uint stream, IPcmPacketSink? sink)
    {
        if (!Connections.TryGetValue(handle, out var connection))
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
    public static IDisposable BeginPcmObservation(uint stream, IPcmPacketSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);

        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(stream, 500U);

        var observation = new XApuPcmObservation(stream, sink);

        if (Interlocked.CompareExchange(ref _pcmObservation, observation, null) is not null)
        {
            throw new InvalidOperationException("A runtime PCM observation is already active.");
        }

        return observation;
    }

    // Int16 -> float is exact at this power-of-two scale. Vectorize the common
    // interleaved path without changing sample count, channel order or gain.
    private static void ConvertInterleavedPcm(ReadOnlySpan<short> source, Span<float> destination)
    {
        const float scale = 1.0f / 32768.0f;
        var offset = 0;

        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            var width = System.Numerics.Vector<short>.Count;
            var half = System.Numerics.Vector<int>.Count;
            var gain = new System.Numerics.Vector<float>(scale);

            for (; offset <= source.Length - width; offset += width)
            {
                var packed = new System.Numerics.Vector<short>(source.Slice(offset, width));
                System.Numerics.Vector.Widen(packed, out var low,
                    out var high);
                (System.Numerics.Vector.ConvertToSingle(low) * gain).CopyTo(destination.Slice(offset, half));
                (System.Numerics.Vector.ConvertToSingle(high) * gain).CopyTo(destination.Slice(offset + half, half));
            }
        }

        for (; offset < source.Length; offset++)
        {
            destination[offset] = source[offset] * scale;
        }
    }

    private static void ObservePcm(XApuConnection connection, uint stream, ReadOnlySpan<short> samples, int channels)
    {
        if (samples.IsEmpty)
        {
            return;
        }

        var sink = connection.PcmSink;

        if (sink is null)
        {
            var observation = Volatile.Read(ref _pcmObservation);

            if (observation is not null)
            {
                observation.Observe(connection, stream, samples, channels);
            }
            else
            {
                RuntimePcmPlayback.Observe(connection, stream, samples, channels);
            }

            return;
        }

        if (connection.PcmStream != stream)
        {
            return;
        }

        try
        {
            _ = sink.TrySubmit(samples, channels);
        }
        catch (Exception)
        {
            // Diagnostics must not change the guest result or unwind across the unmanaged ABI.
            connection.PcmSink = null;
        }
    }
}
