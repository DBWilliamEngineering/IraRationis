// SPDX-License-Identifier: GPL-3.0-or-later
// Independently authored streaming PCM conversion. Linear interpolation is not
// a bit-exact reproduction of the original hardware's reconstruction filter.

namespace IraRationis.HLE.Audio.Apu.Models;

internal sealed class XApuRateConverter
{
    internal const int MaximumInputFrames = 8192;
    internal const int MaximumBufferedOutputFrames = 65536;
    private const float MinimumPitch = 0.125f;
    private const float MaximumPitch = 8.0f;
    private readonly int _channels;
    private readonly float _initialPitch;
    private readonly SampleRing _input;
    private readonly SampleRing _output;
    private double _position;
    private float _pitch;

    internal XApuRateConverter(int channels, float pitch)
    {
        if (channels is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(channels));
        }

        _channels = channels;
        _initialPitch = NormalizePitch(pitch, 1.0f);
        _pitch = _initialPitch;
        _input = new SampleRing(MaximumInputFrames * channels);
        _output = new SampleRing(MaximumBufferedOutputFrames * channels);
    }

    private static float NormalizePitch(float pitch, float fallback)
    {
        return float.IsFinite(pitch) ? Math.Clamp(pitch, MinimumPitch, MaximumPitch) : fallback;
    }

    // Reserve before decoding or modifying stream state. A full stream refuses
    // the new packet instead of dropping queued audio or manufacturing output.
    internal bool Prepare(int incomingFrames, float targetPitch)
    {
        if (incomingFrames < 0 || incomingFrames > MaximumInputFrames - _input.Count / _channels)
        {
            return false;
        }

        var total = incomingFrames + _input.Count / _channels;
        var minimumStep = Math.Min(_pitch, NormalizePitch(targetPitch, _pitch));
        var extent = Math.Max(0.0, total - 1.0 - _position);
        var potential = extent == 0 ? 0 : checked((int)Math.Ceiling(extent / minimumStep) + 1);
        if (potential > MaximumBufferedOutputFrames - _output.Count / _channels)
        {
            return false;
        }

        _input.EnsureCapacity(total * _channels);
        _output.EnsureCapacity(_output.Count + potential * _channels);
        return true;
    }

    internal void Reset()
    {
        _input.Clear();
        _output.Clear();
        _position = 0;
        _pitch = _initialPitch;
    }

    internal ConversionResult Process(ReadOnlySpan<float> samples, bool planarInput, float targetPitch,
        float pitchRamp, Span<float> destination, int chunk, bool planarOutput, bool flush)
    {
        if (samples.Length % _channels != 0 || chunk <= 0 || chunk > MaximumInputFrames ||
            !Prepare(samples.Length / _channels, targetPitch))
        {
            throw new InvalidOperationException("PCM conversion extent or queue capacity exceeded.");
        }

        var frames = samples.Length / _channels;
        for (var index = 0; index < frames; index++)
        {
            if (planarInput && _channels == 2)
            {
                _input.Push(samples[index]);
                _input.Push(samples[frames + index]);
            }
            else
            {
                for (var channel = 0; channel < _channels; channel++)
                {
                    _input.Push(samples[index * _channels + channel]);
                }
            }
        }

        var target = NormalizePitch(targetPitch, _pitch);
        var ramp = float.IsFinite(pitchRamp) ? Math.Abs(pitchRamp) : 0.0f;
        var available = _input.Count / _channels;

        // Preserve fractional phase across packets. Retain the final input
        // sample until its real successor arrives; no padding or repeated tail.
        while (_position < available - 1)
        {
            var frame = (int)_position;
            var fraction = (float)(_position - frame);
            for (var channel = 0; channel < _channels; channel++)
            {
                var first = _input.Peek(frame * _channels + channel);
                var second = _input.Peek((frame + 1) * _channels + channel);
                _output.Push(first + (second - first) * fraction);
            }

            _position += _pitch;
            if (ramp == 0)
            {
                _pitch = target;
            }
            else if (_pitch < target)
            {
                _pitch = Math.Min(target, _pitch + ramp);
            }
            else
            {
                _pitch = Math.Max(target, _pitch - ramp);
            }
        }

        var consumed = Math.Min((int)_position, available);
        _input.Discard(consumed * _channels);
        _position -= consumed;

        var ready = _output.Count / _channels;
        var give = ready >= chunk ? chunk : flush ? ready : 0;
        var planar = planarOutput && _channels == 2;
        var capacity = planar ? Math.Max(0, destination.Length - chunk) : destination.Length / _channels;
        give = Math.Min(give, capacity);

        for (var frame = 0; frame < give; frame++)
        {
            if (planar)
            {
                destination[frame] = _output.Pop();
                destination[chunk + frame] = _output.Pop();
            }
            else
            {
                for (var channel = 0; channel < _channels; channel++)
                {
                    destination[frame * _channels + channel] = _output.Pop();
                }
            }
        }

        var left = _output.Count / _channels;
        var state = (give > 0 ? 1U : 0U) | (left >= chunk ? 4U : 2U);

        var data = (ulong)(ushort)Math.Min(left, ushort.MaxValue) |
                   ((ulong)(ushort)Math.Min(consumed, ushort.MaxValue) << 16) |
                   ((ulong)(ushort)Math.Min(_input.Count / _channels, ushort.MaxValue) << 48);

        var bytes = give == 0 ? 0 : (planar ? chunk + give : give * _channels) * sizeof(float);
        return new ConversionResult(give, bytes, _pitch, state, data);
    }

    internal readonly record struct ConversionResult(int Frames, int Bytes, float Pitch, uint State, ulong StateData);

    // Circular sample storage: amortized O(1) append/removal and no front
    // shifting. Allocation grows on demand, bounded by the stream contract.
    private sealed class SampleRing(int maximum)
    {
        private float[] _data = [];
        private int _head;
        private int _count;

        internal int Count
        {
            get
            {
                return _count;
            }
        }

        internal void EnsureCapacity(int required)
        {
            if (required > maximum || required < _count)
            {
                throw new InvalidOperationException("PCM ring capacity contract violated.");
            }

            if (required <= _data.Length)
            {
                return;
            }

            var replacement = new float[Math.Min(maximum, Math.Max(required, Math.Max(256, _data.Length * 2)))];
            var first = Math.Min(_count, _data.Length - _head);
            _data.AsSpan(_head, first).CopyTo(replacement);
            _data.AsSpan(0, _count - first).CopyTo(replacement.AsSpan(first));
            _data = replacement;
            _head = 0;
        }

        internal void Push(float value)
        {
            if (_count == _data.Length)
            {
                throw new InvalidOperationException("PCM ring write without reservation.");
            }

            var index = _head + _count;
            if (index >= _data.Length)
            {
                index -= _data.Length;
            }

            _data[index] = value;
            _count++;
        }

        internal float Peek(int index)
        {
            if ((uint)index >= (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            var physical = _head + index;
            return _data[physical >= _data.Length ? physical - _data.Length : physical];
        }

        internal float Pop()
        {
            var value = Peek(0);
            Discard(1);
            return value;
        }

        internal void Discard(int count)
        {
            if ((uint)count > (uint)_count)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            _count -= count;
            if (_count == 0)
            {
                _head = 0;
                return;
            }

            _head += count;
            if (_head >= _data.Length)
            {
                _head -= _data.Length;
            }
        }

        internal void Clear()
        {
            _head = 0;
            _count = 0;
        }
    }

    internal static void VerifyContracts()
    {
        var mono = new XApuRateConverter(1, 1);
        Span<float> output = stackalloc float[8];
        var first = mono.Process([0, 1, 2], false, 1, 0, output, 4, false, false);
        var second = mono.Process([3, 4, 5], false, 1, 0, output, 4, false, false);
        if (first.Frames != 0 || second.Frames != 4 || second.Bytes != 16 ||
            !output[..4].SequenceEqual(new float[] { 0, 1, 2, 3 }))
        {
            throw new InvalidOperationException("PCM chunk/continuity regression.");
        }

        var flushed = mono.Process([], false, 1, 0, output, 4, false, true);
        if (flushed.Frames != 1 || output[0] != 4)
        {
            throw new InvalidOperationException("PCM flush fabricated or lost samples.");
        }

        mono.Reset();
        var stereo = new XApuRateConverter(2, 0.5f);
        output.Fill(-99);
        var converted = stereo.Process([0, 2, 4, 10, 12, 14], true, 0.5f, 0, output, 4, true, false);
        if (converted.Frames != 4 || converted.Bytes != 32 ||
            !output.SequenceEqual(new float[] { 0, 1, 2, 3, 10, 11, 12, 13 }))
        {
            throw new InvalidOperationException("PCM planar interpolation regression.");
        }

        var slow = new XApuRateConverter(1, 0.125f);
        if (slow.Prepare(MaximumInputFrames + 1, 0.125f))
        {
            throw new InvalidOperationException("PCM oversized input accepted.");
        }

        var ring = new SampleRing(512);
        ring.EnsureCapacity(256);
        for (var index = 0; index < 256; index++)
        {
            ring.Push(index);
        }
        ring.Discard(200);
        for (var index = 256; index < 456; index++)
        {
            ring.Push(index);
        }
        ring.EnsureCapacity(400);
        for (var index = 200; index < 456; index++)
        {
            if (ring.Pop() != index)
            {
                throw new InvalidOperationException("PCM ring wrap/growth regression.");
            }
        }
    }
}
