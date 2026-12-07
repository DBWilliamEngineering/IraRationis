// /*
//  * @file RateConversion.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuModule\RateConversion.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.HLE.Audio.Apu.Models;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static unsafe partial class XApuModule
{
    private const uint DeinterleavedInput = 2;

    private const uint FlushConversion = 2;

    private static long _conversionCommands;

    private static long _conversionFrames;

    private static long _conversionRefusals;

    private static void ConvertAudio(
        XApuConnection connection,
        XApuVoice voice,
        XApuProcessCommand command,
        ref XApuResult result)
    {
        result.Input = command.Input;
        result.InputLength = command.InputLength;
        result.Output = command.Output;
        var converter = voice.Converter!;
        var channels = voice.Channels;

        var drainOnly = command.InputLength == 0 && (command.Id.Options & FlushConversion) != 0;

        if ((!drainOnly && command.Input == 0)
            || command.Output == 0
            || command.InputLength > int.MaxValue
            || command.OutputLength > int.MaxValue
            || (command.OutputLength & 3U) != 0
            || (!drainOnly
                && !connection.Contains(
                    address: command.Input,
                    length: command.InputLength))
            || !connection.Contains(
                address: command.Output,
                length: command.OutputLength))
        {
            result.Error = InvalidArgument;

            return;
        }

        try
        {
            var planarInput = false;
            ReadOnlySpan<float> samples;

            if (drainOnly)
            {
                samples = ReadOnlySpan<float>.Empty;
            }
            else if (connection.Processing == ConvertPcm)
            {
                if (command.InputLength % (uint)(sizeof(float) * channels) != 0)
                {
                    result.Error = InvalidArgument;

                    return;
                }

                var sampleCount = (int)(command.InputLength / sizeof(float));

                if (!converter.PrepareForOutput(
                        incomingFrames: sampleCount / channels,
                        targetPitch: command.TargetPitch,
                        outputSampleCapacity: (int)(command.OutputLength / sizeof(float)),
                        chunk: connection.FramesPerOutput,
                        planarOutput: (connection.Options & DeinterleavedOutput) != 0))
                {
                    result.Error = QueueFull;

                    return;
                }

                samples = new ReadOnlySpan<float>(
                    pointer: (void*)command.Input,
                    length: sampleCount);

                planarInput = (connection.Options & DeinterleavedInput) != 0;
            }
            else
            {
                if (command.InputLength == 0)
                {
                    result.Error = InvalidArgument;

                    return;
                }

                var bound = (int)Math.Min(
                    val1: command.FrameCount,
                    val2: MaxFrames);

                if (!converter.PrepareForOutput(
                        incomingFrames: bound,
                        targetPitch: command.TargetPitch,
                        outputSampleCapacity: (int)(command.OutputLength / sizeof(float)),
                        chunk: connection.FramesPerOutput,
                        planarOutput: (connection.Options & DeinterleavedOutput) != 0))
                {
                    result.Error = QueueFull;

                    return;
                }

                var pcm = connection.Scratch.AsSpan(
                    start: 0,
                    length: MaxFrames * channels);

                var decoded = voice.Decoder!.Decode(
                    in_data: new ReadOnlySpan<byte>(
                        pointer: (void*)command.Input,
                        length: (int)command.InputLength),
                    out_pcm: pcm,
                    frame_size: MaxFrames);

                if (decoded < 0 || decoded > MaxFrames)
                {
                    result.Error = BadPacket;

                    return;
                }

                var first = (int)Math.Min(
                    val1: command.FirstFrame,
                    val2: (uint)decoded);

                var frames = (int)Math.Min(
                    val1: command.FrameCount,
                    val2: (uint)(decoded - first));

                var floats = connection.ConversionScratch!.AsSpan(
                    start: 0,
                    length: frames * channels);

                ConvertInterleavedPcm(
                    source: pcm.Slice(
                        start: first * channels,
                        length: floats.Length),
                    destination: floats);

                samples = floats;
            }

            var output = new Span<float>(
                pointer: (void*)command.Output,
                length: (int)(command.OutputLength / sizeof(float)));

            var converted = converter.Process(
                samples: samples,
                planarInput: planarInput,
                targetPitch: command.TargetPitch,
                pitchRamp: command.PitchRamp,
                destination: output,
                chunk: connection.FramesPerOutput,
                planarOutput: (connection.Options & DeinterleavedOutput) != 0,
                flush: (command.Id.Options & FlushConversion) != 0);

            result.Frames = (uint)converted.Frames;
            result.OutputLength = (uint)converted.Bytes;
            result.Pitch = converted.Pitch;
            result.State = converted.State;
            result.StateData = converted.StateData;
        }
        catch (OutOfMemoryException)
        {
            result.Error = OutOfMemory;
        }
        catch (Exception)
        {
            result.Error = BadPacket;
        }
        finally
        {
            var commands = Interlocked.Increment(location: ref _conversionCommands);

            var frames = Interlocked.Add(
                location1: ref _conversionFrames,
                value: result.Frames);

            if (result.Error != 0)
            {
                Interlocked.Increment(location: ref _conversionRefusals);
            }

            if (commands <= 4 || (TraceAudio && (commands & (commands - 1)) == 0))
            {
                Console.Error.WriteLine(
                    value: $"[audio] IRX-XAPU-CONVERT: commands={commands}; frames={frames}; "
                    + $"refusals={Interlocked.Read(location: ref _conversionRefusals)}; processing={connection.Processing}; error=0x{result.Error:X8}.");
            }
        }
    }
}
