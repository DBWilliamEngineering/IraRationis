// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.HLE.Audio.Apu.Models;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static unsafe partial class XApuModule
{
    private const uint DeinterleavedInput = 2;
    private const uint FlushConversion = 2;
    private static long _conversionCommands;
    private static long _conversionFrames;
    private static long _conversionRefusals;

    private static void ConvertAudio(XApuConnection connection, XApuVoice voice, XApuProcessCommand command,
        ref XApuResult result)
    {
        result.Input = command.Input;
        result.InputLength = command.InputLength;
        result.Output = command.Output;
        var converter = voice.Converter!;
        var channels = voice.Channels;

        if (command.Input == 0 || command.Output == 0 || command.InputLength > int.MaxValue ||
            command.OutputLength > int.MaxValue || (command.OutputLength & 3U) != 0 ||
            !connection.Contains(command.Input, command.InputLength) ||
            !connection.Contains(command.Output, command.OutputLength))
        {
            result.Error = InvalidArgument;
            return;
        }

        try
        {
            var planarInput = false;
            ReadOnlySpan<float> samples;

            if (connection.Processing == ConvertPcm)
            {
                if (command.InputLength % (uint)(sizeof(float) * channels) != 0)
                {
                    result.Error = InvalidArgument;
                    return;
                }

                var sampleCount = (int)(command.InputLength / sizeof(float));
                if (!converter.Prepare(sampleCount / channels, command.TargetPitch))
                {
                    result.Error = QueueFull;
                    return;
                }

                samples = new ReadOnlySpan<float>((void*)command.Input, sampleCount);
                planarInput = (connection.Options & DeinterleavedInput) != 0;
            }
            else
            {
                if (command.InputLength == 0)
                {
                    result.Error = InvalidArgument;
                    return;
                }

                var bound = (int)Math.Min(command.FrameCount, (uint)MaxFrames);
                if (!converter.Prepare(bound, command.TargetPitch))
                {
                    result.Error = QueueFull;
                    return;
                }

                var pcm = connection.Scratch.AsSpan(0, MaxFrames * channels);
                var decoded = voice.Decoder!.Decode(
                    new ReadOnlySpan<byte>((void*)command.Input, (int)command.InputLength), pcm, MaxFrames);
                if (decoded < 0 || decoded > MaxFrames)
                {
                    result.Error = BadPacket;
                    return;
                }

                var first = (int)Math.Min(command.FirstFrame, (uint)decoded);
                var frames = (int)Math.Min(command.FrameCount, (uint)(decoded - first));
                var floats = connection.ConversionScratch!.AsSpan(0, frames * channels);
                ConvertInterleavedPcm(pcm.Slice(first * channels, floats.Length), floats);
                samples = floats;
            }

            var output = new Span<float>((void*)command.Output, (int)(command.OutputLength / sizeof(float)));
            var converted = converter.Process(samples, planarInput, command.TargetPitch, command.PitchRamp,
                output, connection.FramesPerOutput, (connection.Options & DeinterleavedOutput) != 0,
                (command.Id.Options & FlushConversion) != 0);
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
            var commands = Interlocked.Increment(ref _conversionCommands);
            var frames = Interlocked.Add(ref _conversionFrames, result.Frames);
            if (result.Error != 0)
            {
                Interlocked.Increment(ref _conversionRefusals);
            }

            if (commands <= 4 || (TraceAudio && (commands & (commands - 1)) == 0))
            {
                Console.Error.WriteLine($"[audio] IRX-XAPU-CONVERT: commands={commands}; frames={frames}; " +
                    $"refusals={Interlocked.Read(ref _conversionRefusals)}; processing={connection.Processing}; error=0x{result.Error:X8}.");
            }
        }
    }
}
