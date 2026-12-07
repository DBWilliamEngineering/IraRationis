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

    private const int StereoChannels = 2;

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
        return PrepareCore(
            incomingFrames: incomingFrames,
            targetPitch: targetPitch,
            drainFrames: 0);
    }

    internal bool PrepareForOutput(
        int incomingFrames,
        float targetPitch,
        int outputSampleCapacity,
        int chunk,
        bool planarOutput)
    {
        if (chunk <= 0 || chunk > MaximumInputFrames || outputSampleCapacity < 0)
        {
            return false;
        }

        var drain = ReadyDrainFrames(
            outputSampleCapacity: outputSampleCapacity,
            chunk: chunk,
            planarOutput: planarOutput);

        return PrepareCore(
            incomingFrames: incomingFrames,
            targetPitch: targetPitch,
            drainFrames: drain);
    }

    private bool PrepareCore(
        int incomingFrames,
        float targetPitch,
        int drainFrames)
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

        var remainingOutput = _output.Count / _channels - drainFrames;

        if (remainingOutput < 0 || potential > MaximumBufferedOutputFrames - remainingOutput)
        {
            return false;
        }

        _input.EnsureCapacity(required: total * _channels);

        _output.EnsureCapacity(
            required: Math.Max(
                val1: _output.Count,
                val2: (remainingOutput + potential) * _channels));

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
            || !PrepareForOutput(
                incomingFrames: samples.Length / _channels,
                targetPitch: targetPitch,
                outputSampleCapacity: destination.Length,
                chunk: chunk,
                planarOutput: planarOutput))
        {
            throw new InvalidOperationException(message: "PCM conversion extent or queue capacity exceeded.");
        }

        if (planarInput && _channels == StereoChannels)
        {
            var frames = samples.Length / _channels;

            for (var index = 0; index < frames; index++)
            {
                _input.Push(value: samples[index: index]);
                _input.Push(value: samples[index: frames + index]);
            }
        }
        else
        {
            _input.Append(samples: samples);
        }

        // Copy all input first, even if guest input and output overlap. When a full
        // output chunk is already queued, it is exactly the prefix this call owes.
        // Draining it first creates real capacity without dropping any PCM.
        var planar = planarOutput && _channels == 2;

        var earlyGive = ReadyDrainFrames(
            outputSampleCapacity: destination.Length,
            chunk: chunk,
            planarOutput: planarOutput);

        if (earlyGive != 0)
        {
            DrainOutput(
                destination: destination,
                frames: earlyGive,
                chunk: chunk,
                planar: planar);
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

            _input.InterpolateFrameTo(
                destination: _output,
                frame: frame,
                channels: _channels,
                fraction: fraction);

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

        var give = earlyGive;

        if (give == 0)
        {
            var ready = _output.Count / _channels;

            give = ready >= chunk
                ? chunk
                : flush
                    ? ready
                    : 0;

            give = Math.Min(
                val1: give,
                val2: OutputCapacity(
                    outputSampleCapacity: destination.Length,
                    chunk: chunk,
                    planarOutput: planarOutput));

            DrainOutput(
                destination: destination,
                frames: give,
                chunk: chunk,
                planar: planar);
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

    private int OutputCapacity(
        int outputSampleCapacity,
        int chunk,
        bool planarOutput)
    {
        return planarOutput && _channels == 2
            ? Math.Max(
                val1: 0,
                val2: outputSampleCapacity - chunk)
            : outputSampleCapacity / _channels;
    }

    private int ReadyDrainFrames(
        int outputSampleCapacity,
        int chunk,
        bool planarOutput)
    {
        return _output.Count / _channels >= chunk
            ? Math.Min(
                val1: chunk,
                val2: OutputCapacity(
                    outputSampleCapacity: outputSampleCapacity,
                    chunk: chunk,
                    planarOutput: planarOutput))
            : 0;
    }

    private void DrainOutput(
        Span<float> destination,
        int frames,
        int chunk,
        bool planar)
    {
        if (!planar)
        {
            _output.Drain(destination: destination[..checked(frames * _channels)]);

            return;
        }

        for (var frame = 0; frame < frames; frame++)
        {
            destination[index: frame] = _output.Pop();
            destination[index: chunk + frame] = _output.Pop();
        }
    }

    internal static void VerifyContracts()
    {
        VerifyOutputCredit();
        VerifyBulkRing();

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

    private static void VerifyBulkRing()
    {
        const int capacity = 8;
        const int firstDrain = 4;
        var ring = new SampleRing(maximum: capacity);
        ring.EnsureCapacity(required: capacity);
        ring.Append(samples: [0, 1, 2, 3, 4, 5]);
        Span<float> prefix = stackalloc float[firstDrain];
        ring.Drain(destination: prefix);

        if (!prefix.SequenceEqual(other: [0, 1, 2, 3]))
        {
            throw new InvalidOperationException(message: "PCM bulk prefix mismatch.");
        }

        ring.Append(samples: [6, 7, 8, 9]);
        ring.Append(samples: []);
        ring.Drain(destination: []);
        Span<float> suffix = stackalloc float[6];
        ring.Drain(destination: suffix);

        if (!suffix.SequenceEqual(other: [4, 5, 6, 7, 8, 9]) || ring.Count != 0)
        {
            throw new InvalidOperationException(message: "PCM bulk wrap mismatch.");
        }

        // Both the source and destination access a wrapped ring extent.
        var destination = new SampleRing(maximum: capacity);
        destination.EnsureCapacity(required: capacity);
        ring.Append(samples: [0, 1, 2, 3, 4, 5, 6]);
        ring.Discard(count: 5);
        ring.Append(samples: [7, 8]);
        destination.Append(samples: [10, 11, 12, 13, 14, 15, 16]);
        destination.Discard(count: 5);

        ring.InterpolateFrameTo(
            destination: destination,
            frame: 0,
            channels: StereoChannels,
            fraction: 0.5f);

        Span<float> interpolated = stackalloc float[4];
        destination.Drain(destination: interpolated);

        if (!interpolated.SequenceEqual(other: [15, 16, 6, 7]) || ring.Count != 4)
        {
            throw new InvalidOperationException(message: "PCM interpolation wrap mismatch.");
        }
    }

    private static void VerifyOutputCredit()
    {
        var converter = new XApuRateConverter(
            channels: 1,
            pitch: 0.125f);

        var initial = new float[MaximumInputFrames - 1];

        initial
            .AsSpan()
            .Fill(value: 0.25f);

        _ = converter.Process(
            samples: initial,
            planarInput: false,
            targetPitch: 0.125f,
            pitchRamp: 0,
            destination: Span<float>.Empty,
            chunk: MaximumInputFrames,
            planarOutput: false,
            flush: false);

        var next = new float[32];

        next
            .AsSpan()
            .Fill(value: 0.5f);

        var output = new float[MaximumInputFrames];

        if (converter.Prepare(
                incomingFrames: next.Length,
                targetPitch: 0.125f)
            || !converter.PrepareForOutput(
                incomingFrames: next.Length,
                targetPitch: 0.125f,
                outputSampleCapacity: output.Length,
                chunk: output.Length,
                planarOutput: false))
        {
            throw new InvalidOperationException(message: "PCM output capacity credit regression.");
        }

        var result = converter.Process(
            samples: next,
            planarInput: false,
            targetPitch: 0.125f,
            pitchRamp: 0,
            destination: output,
            chunk: output.Length,
            planarOutput: false,
            flush: false);

        if (result.Frames != output.Length
            || output
                .AsSpan()
                .ContainsAnyExcept(value: 0.25f))
        {
            throw new InvalidOperationException(message: "PCM output capacity credit changed the queued prefix.");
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

        // Reserved storage only: at most two contiguous copies per packet.
        internal void Append(
            ReadOnlySpan<float> samples)
        {
            if (samples.Length > _data.Length - Count)
            {
                throw new InvalidOperationException(message: "PCM ring write without reservation.");
            }

            if (samples.IsEmpty)
            {
                return;
            }

            var tail = _head + Count;

            if (tail >= _data.Length)
            {
                tail -= _data.Length;
            }

            var first = Math.Min(
                val1: samples.Length,
                val2: _data.Length - tail);

            samples[..first]
                .CopyTo(
                    destination: _data.AsSpan(
                        start: tail,
                        length: first));

            samples[first..]
                .CopyTo(destination: _data.AsSpan(start: 0));

            Count += samples.Length;
        }

        internal void Drain(
            Span<float> destination)
        {
            if (destination.Length > Count)
            {
                throw new ArgumentOutOfRangeException(paramName: nameof(destination));
            }

            if (destination.IsEmpty)
            {
                return;
            }

            var first = Math.Min(
                val1: destination.Length,
                val2: _data.Length - _head);

            _data
                .AsSpan(
                    start: _head,
                    length: first)
                .CopyTo(destination: destination);

            _data
                .AsSpan(
                    start: 0,
                    length: destination.Length - first)
                .CopyTo(destination: destination[first..]);

            Discard(count: destination.Length);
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

        internal void InterpolateFrameTo(
            SampleRing destination,
            int frame,
            int channels,
            float fraction)
        {
            // A pair of real consecutive frames is required, including on wrap.
            // Both rings are connection-owned and capacity was reserved by PrepareCore.
            if (frame < 0
                || frame >= Count / channels - 1
                || channels > destination._data.Length - destination.Count)
            {
                throw new InvalidOperationException(message: "PCM interpolation ring extent violated.");
            }

            var first = _head + frame * channels;

            if (first >= _data.Length)
            {
                first -= _data.Length;
            }

            var second = first + channels;

            if (second >= _data.Length)
            {
                second -= _data.Length;
            }

            var tail = destination._head + destination.Count;

            if (tail >= destination._data.Length)
            {
                tail -= destination._data.Length;
            }

            for (var channel = 0; channel < channels; channel++)
            {
                var firstSample = _data[first];
                var secondSample = _data[second];
                destination._data[tail] = firstSample + (secondSample - firstSample) * fraction;

                if (++first == _data.Length)
                {
                    first = 0;
                }

                if (++second == _data.Length)
                {
                    second = 0;
                }

                if (++tail == destination._data.Length)
                {
                    tail = 0;
                }
            }

            destination.Count += channels;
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
