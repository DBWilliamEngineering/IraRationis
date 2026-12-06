// /*
//  * @file XApuModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuModule\XApuModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Concentus.Structs;
using IraRationis.HLE.Audio.Apu.Models;
using IraRationis.HLE.Runtime.Models;
using IraRationis.Media.Audio;

namespace IraRationis.HLE.Audio.Apu.XApuModule;

public static unsafe partial class XApuModule
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    private const int NotImplemented = unchecked((int)0x80004001);

    private const int QueueFull = unchecked((int)0x8AC81000);

    private const int PendingResults = unchecked((int)0x8AC81001);

    private const int InvalidCommand = unchecked((int)0x8AC81002);

    private const int InvalidStream = unchecked((int)0x8AC81003);

    private const int AlreadyActive = unchecked((int)0x8AC81005);

    private const int BadPacket = unchecked((int)0x8AC81008);

    private const uint DecodeOpus = 1;

    private const uint DecodeAndConvertOpus = 2;

    private const uint ConvertPcm = 3;

    private const uint Activate = 1;

    private const uint Deactivate = 2;

    private const uint Process = 3;

    private const uint Notify = 4;

    private const uint Reset = 5;

    private const uint SignalResult = 1;

    private const uint DeinterleavedOutput = 4;

    private const uint ResultEvent = 8;

    internal const int MaxFrames = 5760;

    private const uint MaxMemory = 512U * 1024 * 1024;

    private static readonly ConcurrentDictionary<nint, XApuConnection> Connections = new();

    private static long _nextHandle;

    private static readonly bool TraceAudio = Environment.GetEnvironmentVariable(variable: "IRX_AUDIO_TRACE") == "1";

    private static readonly bool AsyncAudioCommands =
        Environment.GetEnvironmentVariable(variable: "IRX_ASYNC_XAPU_COMMANDS") == "1";

    private static long _decodeAttempts, _decodeFailures, _decodedFrames;

    public static HleModule Create()
    {
        PcmChannelConversion.VerifyContracts();
        XApuRateConverter.VerifyContracts();

        if (sizeof(XApuConnectInput) != 24
            || sizeof(XApuConnectOutput) != 16
            || sizeof(XApuCommandId) != 24
            || sizeof(XApuActivateCommand) != 56
            || sizeof(XApuProcessCommand) != 64
            || sizeof(XApuResult) != 80)
        {
            throw new InvalidOperationException(message: "Unexpected XApu x64 ABI layout.");
        }

        return new HleModule(
            Name: "xapu",
            Dlls: ["xapu.dll"],
            Exports:
            [
                new HleExport(
                    Name: "XApuConnect",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<XApuConnectInput*, XApuConnectOutput*, nint*, int>)
                    &Connect),
                new HleExport(
                    Name: "XApuDisconnect",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, int>)&Disconnect),
                new HleExport(
                    Name: "XApuEnqueueCommand",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, XApuCommandId*, uint*, int>)&Enqueue),
                new HleExport(
                    Name: "XApuDequeueResult",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, XApuResult*, int>)&Dequeue),
                new HleExport(
                    Name: "XApuGetResultCount",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<nint, uint*, uint>)&ResultCount)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Connect(
        XApuConnectInput* input,
        XApuConnectOutput* output,
        nint* handle)
    {
        if (output != null)
        {
            *output = default(XApuConnectOutput);
        }

        if (handle != null)
        {
            *handle = 0;
        }

        if (input == null || output == null || handle == null)
        {
            return InvalidArgument;
        }

        var request = *input;

        if (request.Streams is < 1 or > 500
            || request.CommandsPerStream is < 1 or > 16
            || request.Memory is 0 or > MaxMemory)
        {
            return InvalidArgument;
        }

        if (request.Processing is not (DecodeOpus or DecodeAndConvertOpus or ConvertPcm))
        {
            return NotImplemented;
        }

        if (request.Processing == DecodeOpus
                ? request.FramesPerOutput != 0
                : request.FramesPerOutput is not (256 or 480 or 512 or 960 or 1024))
        {
            return InvalidArgument;
        }

        nint memory = 0;

        EventWaitHandle? resultEvent = null;

        XApuConnection? connection = null;

        try
        {
            var rounded = ((nuint)request.Memory + 15) & ~(nuint)15;

            memory = (nint)NativeMemory.AlignedAlloc(
                byteCount: rounded,
                alignment: 16);

            if (memory == 0)
            {
                return OutOfMemory;
            }

            NativeMemory.Clear(
                ptr: (void*)memory,
                byteCount: rounded);

            if ((request.Options & ResultEvent) != 0)
            {
                resultEvent = new EventWaitHandle(
                    initialState: false,
                    mode: EventResetMode.AutoReset);
            }

            var eventHandle = resultEvent?.SafeWaitHandle.DangerousGetHandle() ?? 0;

            Console.Error.WriteLine(
                value:
                $"[audio] IRX-XAPU-R8: processing={request.Processing}; framesPerOutput={request.FramesPerOutput}; streams={request.Streams}; commandsPerStream={request.CommandsPerStream}; memory={request.Memory}; options=0x{request.Options:X}.");

            connection = new XApuConnection(
                input: request,
                memory: memory,
                resultEvent: resultEvent);

            if (AsyncAudioCommands)
            {
                connection.StartWorker(run: RunAudioCommands);
                Console.Error.WriteLine(value: "[audio] IRX-XAPU: experimental independent command worker enabled.");
            }

            // Opaque, never-dereferenced connection ID; avoid GCHandle ABA/reuse.
            var token = (nint)Interlocked.Increment(location: ref _nextHandle);

            if (token <= 0
                || !Connections.TryAdd(
                    key: token,
                    value: connection))
            {
                return OutOfMemory;
            }

            *output = new XApuConnectOutput { Memory = memory, Event = eventHandle };

            *handle = token;

            connection = null;

            memory = 0;

            resultEvent = null;

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        catch (Exception exception) when (exception is IOException
                                              or UnauthorizedAccessException
                                              or PlatformNotSupportedException)
        {
            return NotImplemented;
        }
        finally
        {
            if (connection != null)
            {
                connection.Dispose();
            }
            else
            {
                resultEvent?.Dispose();

                NativeMemory.AlignedFree(ptr: (void*)memory);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Disconnect(
        nint handle)
    {
        if (!Connections.TryRemove(
                key: handle,
                value: out var connection))
        {
            return InvalidArgument;
        }

        connection.Dispose();

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Enqueue(
        nint handle,
        XApuCommandId* command,
        uint* total)
    {
        if (command == null
            || !Connections.TryGetValue(
                key: handle,
                value: out var connection))
        {
            return InvalidArgument;
        }

        lock (connection.Gate)
        {
            if (connection.Closed)
            {
                return InvalidArgument;
            }

            var id = Unsafe.ReadUnaligned<XApuCommandId>(source: command);

            if (id.Stream >= (uint)connection.Voices.Length)
            {
                return InvalidStream;
            }

            var index = (int)id.Stream;

            // Accepted commands include pending, in-flight and completed-but-not-dequeued work.
            if (connection.Queued[index] >= connection.PerStream
                || unchecked(connection.Submitted - connection.Dequeued) >= (uint)connection.Results.Length)
            {
                return QueueFull;
            }

            if (id.Kind is not (Activate or Deactivate or Process or Notify or Reset))
            {
                return InvalidCommand;
            }

            var pending = new XApuPendingCommand(
                Id: id,
                Activation: id.Kind == Activate
                    ? Unsafe.ReadUnaligned<XApuActivateCommand>(source: command)
                    : default(XApuActivateCommand),
                Process: id.Kind == Process
                    ? Unsafe.ReadUnaligned<XApuProcessCommand>(source: command)
                    : default(XApuProcessCommand));

            var result = default(XApuResult);
            var wakeRequired = false;

            if (connection.Pending is { } commands)
            {
                // The consumer drains this FIFO until empty. Only the empty-to-nonempty
                // transition needs a kernel event; both sides inspect the queue under Gate.
                wakeRequired = commands.Count == 0;
                commands.Enqueue(item: pending);
            }
            else
            {
                result = ExecuteAudioCommand(
                    connection: connection,
                    command: pending);
            }

            connection.Queued[index]++;
            connection.Submitted = unchecked(connection.Submitted + 1);

            if (total != null)
            {
                *total = connection.Submitted;
            }

            if (connection.WorkReady is { } wake)
            {
                if (wakeRequired)
                {
                    _ = wake.Set();
                }
            }
            else
            {
                PublishAudioResult(
                    connection: connection,
                    result: result);
            }

            return 0;
        }
    }

    private static int ActivateVoice(
        XApuConnection connection,
        int index,
        XApuActivateCommand command)
    {
        if (connection.Voices[index] != null)
        {
            return AlreadyActive;
        }

        if (command.Channels is < 1 or > 2)
        {
            return InvalidArgument;
        }

        try
        {
            var channels = (int)command.Channels;

            var converter = connection.Processing == DecodeOpus
                ? null
                : new XApuRateConverter(
                    channels: channels,
                    pitch: command.StartPitch);

            // Deliberately bypass the factory's optional native library probing.
            #pragma warning disable CS0618
            var decoder = connection.Processing == ConvertPcm
                ? null
                : new OpusDecoder(
                    Fs: 48_000,
                    channels: channels);
            #pragma warning restore CS0618
            connection.Voices[index] = new XApuVoice(
                decoder: decoder,
                channels: channels,
                converter: converter);

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        catch (ArgumentException)
        {
            return InvalidArgument;
        }
    }

    private static void Decode(
        XApuConnection connection,
        XApuVoice voice,
        XApuProcessCommand command,
        ref XApuResult result)
    {
        var observation = Interlocked.Increment(location: ref _decodeAttempts);
        var started = Stopwatch.GetTimestamp();

        DecodeCore(
            connection: connection,
            voice: voice,
            command: command,
            result: ref result);

        if (result.Error != 0)
        {
            var failures = Interlocked.Increment(location: ref _decodeFailures);

            if (failures <= 4 || (failures & (failures - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value:
                    $"[audio] XApu decode rejected: rate={command.TargetPitch}; ramp={command.PitchRamp}; error=0x{result.Error:X8}; failures={failures}.");
            }
        }
        else
        {
            _ = Interlocked.Add(
                location1: ref _decodedFrames,
                value: result.Frames);
        }

        if (observation <= 4 || (TraceAudio && (observation & (observation - 1)) == 0))
        {
            Console.Error.WriteLine(
                value:
                $"[audio] XApu decode: attempts={observation}; failures={Interlocked.Read(location: ref _decodeFailures)}; frames={Interlocked.Read(location: ref _decodedFrames)}; rate={command.TargetPitch}; elapsedMs={Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds:F3}.");
        }
    }

    private static void DecodeCore(
        XApuConnection connection,
        XApuVoice voice,
        XApuProcessCommand command,
        ref XApuResult result)
    {
        result.Input = command.Input;

        result.InputLength = command.InputLength;

        result.Output = command.Output;

        if (command.Input == 0
            || command.Output == 0
            || command.InputLength == 0
            || command.InputLength > int.MaxValue
            || command.OutputLength > int.MaxValue
            || !connection.Contains(
                address: command.Input,
                length: command.InputLength)
            || !connection.Contains(
                address: command.Output,
                length: command.OutputLength))
        {
            result.Error = InvalidArgument;

            return;
        }

        // The guest passes the source sample rate at +0x1C; 1.0 is retained for
        // legacy normalized-pitch callers. The decoder produces 48 kHz PCM.
        // Other rates and nonzero ramp fields require explicit conversion support.
        if (command.TargetPitch is not (1.0f or 48_000.0f) || command.PitchRamp != 0.0f)
        {
            result.Error = NotImplemented;

            return;
        }

        var channels = voice.Channels;

        var pcm = connection.Scratch.AsSpan(
            start: 0,
            length: MaxFrames * channels);

        int decoded;

        try
        {
            decoded = voice.Decoder!.Decode(
                in_data: new ReadOnlySpan<byte>(
                    pointer: (void*)command.Input,
                    length: (int)command.InputLength),
                out_pcm: pcm,
                frame_size: MaxFrames);
        }
        catch (OutOfMemoryException)
        {
            result.Error = OutOfMemory;

            return;
        }
        catch (Exception)
        {
            // A malformed packet must not unwind across the unmanaged ABI.
            result.Error = BadPacket;

            return;
        }

        if (decoded < 0 || decoded > MaxFrames)
        {
            result.Error = BadPacket;

            return;
        }

        var first = (int)Math.Min(
            val1: command.FirstFrame,
            val2: (uint)decoded);

        var frames = (int)Math.Min(
            val1: (uint)(decoded - first),
            val2: Math.Min(
                val1: command.FrameCount,
                val2: command.OutputLength / (uint)(sizeof(float) * channels)));

        var source = pcm.Slice(
            start: first * channels,
            length: frames * channels);

        var output = new Span<float>(
            pointer: (void*)command.Output,
            length: frames * channels);

        if ((connection.Options & DeinterleavedOutput) != 0 && channels == 2)
        {
            PcmChannelConversion.ConvertStereoPlanar(
                source: source,
                destination: output);
        }
        else
        {
            ConvertInterleavedPcm(
                source: source,
                destination: output);
        }

        result.Frames = (uint)frames;

        result.OutputLength = (uint)(frames * channels * sizeof(float));

        // The decoder worker owns voice state and scratch. Observation registration
        // and disconnection still use the connection gate, just as in synchronous mode.
        lock (connection.Gate)
        {
            if (!connection.Closed)
            {
                ObservePcm(
                    connection: connection,
                    stream: command.Id.Stream,
                    samples: source,
                    channels: channels);
            }
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Dequeue(
        nint handle,
        XApuResult* output)
    {
        if (output == null
            || !Connections.TryGetValue(
                key: handle,
                value: out var connection))
        {
            return InvalidArgument;
        }

        lock (connection.Gate)
        {
            if (connection.Closed)
            {
                return InvalidArgument;
            }

            if (connection.Count == 0)
            {
                return PendingResults;
            }

            var result = connection.Results[connection.Head];

            connection.Head++;

            if (connection.Head == connection.Results.Length)
            {
                connection.Head = 0;
            }

            connection.Count--;

            connection.Queued[(int)result.Id.Stream]--;

            connection.Dequeued = unchecked(connection.Dequeued + 1);

            Unsafe.WriteUnaligned(
                destination: output,
                value: result);

            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint ResultCount(
        nint handle,
        uint* total)
    {
        if (!Connections.TryGetValue(
                key: handle,
                value: out var connection))
        {
            return 0;
        }

        lock (connection.Gate)
        {
            if (connection.Closed)
            {
                return 0;
            }

            if (total != null)
            {
                *total = connection.Dequeued;
            }

            return (uint)connection.Count;
        }
    }
}
