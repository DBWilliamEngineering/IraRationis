// /*
//  * @file XApuRateConverter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuRateConverter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private float _pitch;

    private double _position;

    internal XApuRateConverter(
        int channels,
        float pitch)
    {
        if (channels is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(channels));
        }

        _channels = channels;

        _initialPitch = NormalizePitch(
            pitch: pitch,
            fallback: 1.0f);

        _pitch = _initialPitch;
        _input = new SampleRing(maximum: MaximumInputFrames * channels);
        _output = new SampleRing(maximum: MaximumBufferedOutputFrames * channels);
    }

    private static float NormalizePitch(
        float pitch,
        float fallback)
    {
        return float.IsFinite(f: pitch)
            ? Math.Clamp(
                value: pitch,
                min: MinimumPitch,
                max: MaximumPitch)
            : fallback;
    }

    // Reserve before decoding or modifying stream state. A full stream refuses
    // the new packet instead of dropping queued audio or manufacturing output.
    internal bool Prepare(
        int incomingFrames,
        float targetPitch)
    {
        if (incomingFrames < 0 || incomingFrames > MaximumInputFrames - _input.Count / _channels)
        {
            return false;
        }

        var total = incomingFrames + _input.Count / _channels;

        var minimumStep = Math.Min(
            val1: _pitch,
            val2: NormalizePitch(
                pitch: targetPitch,
                fallback: _pitch));

        var extent = Math.Max(
            val1: 0.0,
            val2: total - 1.0 - _position);

        var potential = extent == 0
            ? 0
            : checked((int)Math.Ceiling(a: extent / minimumStep) + 1);

        if (potential > MaximumBufferedOutputFrames - _output.Count / _channels)
        {
            return false;
        }

        _input.EnsureCapacity(required: total * _channels);
        _output.EnsureCapacity(required: _output.Count + potential * _channels);

        return true;
    }

    internal void Reset()
    {
        _input.Clear();
        _output.Clear();
        _position = 0;
        _pitch = _initialPitch;
    }

    internal ConversionResult Process(
        ReadOnlySpan<float> samples,
        bool planarInput,
        float targetPitch,
        float pitchRamp,
        Span<float> destination,
        int chunk,
        bool planarOutput,
        bool flush)
    {
        if (samples.Length % _channels != 0
            || chunk <= 0
            || chunk > MaximumInputFrames
            || !Prepare(
                incomingFrames: samples.Length / _channels,
                targetPitch: targetPitch))
        {
            throw new InvalidOperationException(message: "PCM conversion extent or queue capacity exceeded.");
        }

        var frames = samples.Length / _channels;

        for (var index = 0; index < frames; index++)
        {
            if (planarInput && _channels == 2)
            {
                _input.Push(value: samples[index: index]);
                _input.Push(value: samples[index: frames + index]);
            }
            else
            {
                for (var channel = 0; channel < _channels; channel++)
                {
                    _input.Push(value: samples[index: index * _channels + channel]);
                }
            }
        }

        var target = NormalizePitch(
            pitch: targetPitch,
            fallback: _pitch);

        var ramp = float.IsFinite(f: pitchRamp)
            ? Math.Abs(value: pitchRamp)
            : 0.0f;

        var available = _input.Count / _channels;

        // Preserve fractional phase across packets. Retain the final input
        // sample until its real successor arrives; no padding or repeated tail.
        while (_position < available - 1)
        {
            var frame = (int)_position;
            var fraction = (float)(_position - frame);

            for (var channel = 0; channel < _channels; channel++)
            {
                var first = _input.Peek(index: frame * _channels + channel);
                var second = _input.Peek(index: (frame + 1) * _channels + channel);
                _output.Push(value: first + (second - first) * fraction);
            }

            _position += _pitch;

            if (ramp == 0)
            {
                _pitch = target;
            }
            else if (_pitch < target)
            {
                _pitch = Math.Min(
                    val1: target,
                    val2: _pitch + ramp);
            }
            else
            {
                _pitch = Math.Max(
                    val1: target,
                    val2: _pitch - ramp);
            }
        }

        var consumed = Math.Min(
            val1: (int)_position,
            val2: available);

        _input.Discard(count: consumed * _channels);
        _position -= consumed;

        var ready = _output.Count / _channels;

        var give = ready >= chunk
            ? chunk
            : flush
                ? ready
                : 0;

        var planar = planarOutput && _channels == 2;

        var capacity = planar
            ? Math.Max(
                val1: 0,
                val2: destination.Length - chunk)
            : destination.Length / _channels;

        give = Math.Min(
            val1: give,
            val2: capacity);

        for (var frame = 0; frame < give; frame++)
        {
            if (planar)
            {
                destination[index: frame] = _output.Pop();
                destination[index: chunk + frame] = _output.Pop();
            }
            else
            {
                for (var channel = 0; channel < _channels; channel++)
                {
                    destination[index: frame * _channels + channel] = _output.Pop();
                }
            }
        }

        var left = _output.Count / _channels;

        var state = (give > 0
                ? 1U
                : 0U)
            | (left >= chunk
                ? 4U
                : 2U);

        var data = (ushort)Math.Min(
                val1: left,
                val2: ushort.MaxValue)
            | ((ulong)(ushort)Math.Min(
                    val1: consumed,
                    val2: ushort.MaxValue)
                << 16)
            | ((ulong)(ushort)Math.Min(
                    val1: _input.Count / _channels,
                    val2: ushort.MaxValue)
                << 48);

        var bytes = give == 0
            ? 0
            : (planar
                ? chunk + give
                : give * _channels)
            * sizeof(float);

        return new ConversionResult(
            Frames: give,
            Bytes: bytes,
            Pitch: _pitch,
            State: state,
            StateData: data);
    }

    internal static void VerifyContracts()
    {
        var mono = new XApuRateConverter(
            channels: 1,
            pitch: 1);

        Span<float> output = stackalloc float[8];

        var first = mono.Process(
            samples: [0, 1, 2],
            planarInput: false,
            targetPitch: 1,
            pitchRamp: 0,
            destination: output,
            chunk: 4,
            planarOutput: false,
            flush: false);

        var second = mono.Process(
            samples: [3, 4, 5],
            planarInput: false,
            targetPitch: 1,
            pitchRamp: 0,
            destination: output,
            chunk: 4,
            planarOutput: false,
            flush: false);

        if (first.Frames != 0
            || second.Frames != 4
            || second.Bytes != 16
            || !output[..4]
                .SequenceEqual(other: new float[] { 0, 1, 2, 3 }))
        {
            throw new InvalidOperationException(message: "PCM chunk/continuity regression.");
        }

        var flushed = mono.Process(
            samples: [],
            planarInput: false,
            targetPitch: 1,
            pitchRamp: 0,
            destination: output,
            chunk: 4,
            planarOutput: false,
            flush: true);

        if (flushed.Frames != 1 || output[index: 0] != 4)
        {
            throw new InvalidOperationException(message: "PCM flush fabricated or lost samples.");
        }

        mono.Reset();

        var stereo = new XApuRateConverter(
            channels: 2,
            pitch: 0.5f);

        output.Fill(value: -99);

        var converted = stereo.Process(
            samples: [0, 2, 4, 10, 12, 14],
            planarInput: true,
            targetPitch: 0.5f,
            pitchRamp: 0,
            destination: output,
            chunk: 4,
            planarOutput: true,
            flush: false);

        if (converted.Frames != 4
            || converted.Bytes != 32
            || !output.SequenceEqual(other: new float[] { 0, 1, 2, 3, 10, 11, 12, 13 }))
        {
            throw new InvalidOperationException(message: "PCM planar interpolation regression.");
        }

        var slow = new XApuRateConverter(
            channels: 1,
            pitch: 0.125f);

        if (slow.Prepare(
                incomingFrames: MaximumInputFrames + 1,
                targetPitch: 0.125f))
        {
            throw new InvalidOperationException(message: "PCM oversized input accepted.");
        }

        var ring = new SampleRing(maximum: 512);
        ring.EnsureCapacity(required: 256);

        for (var index = 0; index < 256; index++)
        {
            ring.Push(value: index);
        }

        ring.Discard(count: 200);

        for (var index = 256; index < 456; index++)
        {
            ring.Push(value: index);
        }

        ring.EnsureCapacity(required: 400);

        for (var index = 200; index < 456; index++)
        {
            if (ring.Pop() != index)
            {
                throw new InvalidOperationException(message: "PCM ring wrap/growth regression.");
            }
        }
    }

    internal readonly record struct ConversionResult(
        int Frames,
        int Bytes,
        float Pitch,
        uint State,
        ulong StateData);

    // Circular sample storage: amortized O(1) append/removal and no front
    // shifting. Allocation grows on demand, bounded by the stream contract.
    private sealed class SampleRing(
        int maximum)
    {
        private float[] _data = [];

        private int _head;

        internal int Count
        {
            get;

            private set;
        }

        internal void EnsureCapacity(
            int required)
        {
            if (required > maximum || required < Count)
            {
                throw new InvalidOperationException(message: "PCM ring capacity contract violated.");
            }

            if (required <= _data.Length)
            {
                return;
            }

            var replacement = new float[Math.Min(
                val1: maximum,
                val2: Math.Max(
                    val1: required,
                    val2: Math.Max(
                        val1: 256,
                        val2: _data.Length * 2)))];

            var first = Math.Min(
                val1: Count,
                val2: _data.Length - _head);

            _data
                .AsSpan(
                    start: _head,
                    length: first)
                .CopyTo(destination: replacement);

            _data
                .AsSpan(
                    start: 0,
                    length: Count - first)
                .CopyTo(destination: replacement.AsSpan(start: first));

            _data = replacement;
            _head = 0;
        }

        internal void Push(
            float value)
        {
            if (Count == _data.Length)
            {
                throw new InvalidOperationException(message: "PCM ring write without reservation.");
            }

            var index = _head + Count;

            if (index >= _data.Length)
            {
                index -= _data.Length;
            }

            _data[index] = value;
            Count++;
        }

        internal float Peek(
            int index)
        {
            if ((uint)index >= (uint)Count)
            {
                throw new ArgumentOutOfRangeException(paramName: nameof(index));
            }

            var physical = _head + index;

            return _data[physical >= _data.Length
                ? physical - _data.Length
                : physical];
        }

        internal float Pop()
        {
            var value = Peek(index: 0);
            Discard(count: 1);

            return value;
        }

        internal void Discard(
            int count)
        {
            if ((uint)count > (uint)Count)
            {
                throw new ArgumentOutOfRangeException(paramName: nameof(count));
            }

            Count -= count;

            if (Count == 0)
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
            Count = 0;
        }
    }
}
