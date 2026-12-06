// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\runtime-media\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.HLE.Audio.Apu.XApuModule;
using IraRationis.HLE.Runtime;
using IraRationis.Media.Audio;
using IraRationis.Media.Video;

namespace RuntimeMedia;

internal static unsafe class Program
{
    private const float Pcm16Scale = 1.0f / 32768.0f;

    private const float Tolerance = Pcm16Scale;

    private static int Main(
        string[] args)
    {
        if (args.Length > 1 || (args.Length == 1 && args[0] != "--play"))
        {
            Console.Error.WriteLine(value: "Usage: RuntimeMedia [--play]");

            return 2;
        }

        TestVideo();

        TestAudio(play: args.Length == 1);

        Console.WriteLine(value: "IRX-R40 runtime media contracts passed.");

        return 0;
    }

    private static void TestVideo()
    {
        var lumaPlane = new byte[] { 16, 16, 16, 16, 99, 99, 235, 235, 235, 235, 99, 99 };
        var chromaPlane = new byte[] { 128, 128, 128, 128, 99, 99 };

        var frame = Nv12UploadFrame.Capture(
            luma: lumaPlane,
            lumaStride: 6,
            chroma: chromaPlane,
            chromaStride: 6,
            width: 4,
            height: 2,
            timestamp: 123);

        Array.Clear(array: lumaPlane);

        Array.Clear(array: chromaPlane);

        var upload = new byte[768];

        upload
            .AsSpan()
            .Fill(value: 0xFF);

        frame.CopyToUpload(
            luma: upload.AsSpan(
                start: 0,
                length: 512),
            lumaPitch: 256,
            chroma: upload.AsSpan(start: 512),
            chromaPitch: 256);

        Require(
            condition: upload
                .AsSpan(
                    start: 0,
                    length: 4)
                .SequenceEqual(other: new byte[] { 16, 16, 16, 16 }),
            message: "Luma row zero");

        Require(
            condition: upload
                .AsSpan(
                    start: 256,
                    length: 4)
                .SequenceEqual(other: new byte[] { 235, 235, 235, 235 }),
            message: "Luma row one");

        Require(
            condition: upload
                .AsSpan(
                    start: 512,
                    length: 4)
                .SequenceEqual(other: new byte[] { 128, 128, 128, 128 }),
            message: "Chroma row");

        Require(
            condition: upload
                .AsSpan(
                    start: 4,
                    length: 252)
                .IndexOfAnyExcept(value: (byte)0)
            < 0,
            message: "Initialized padding");

        Require(
            condition: frame.Timestamp == 123,
            message: "Timestamp ownership");

        var bgra = new byte[32];

        frame.ConvertToBgra(
            destination: bgra,
            stride: 16);

        Require(
            condition: bgra
                .AsSpan(
                    start: 0,
                    length: 4)
                .SequenceEqual(other: new byte[] { 0, 0, 0, 255 }),
            message: "Black conversion");

        Require(
            condition: bgra
                .AsSpan(
                    start: 16,
                    length: 4)
                .SequenceEqual(other: new byte[] { 255, 255, 255, 255 }),
            message: "White conversion");

        Console.WriteLine(
            value: "[media] IRX-R40: NV12 snapshot ownership, pitched copy, padding and conversion passed.");
    }

    private static void TestAudio(
        bool play)
    {
        var registry = new HleRegistry(modules: [XApuModule.Create()]);

        var connect = (delegate* unmanaged[Stdcall]<uint*, nint*, nint*, int>)Export(name: "XApuConnect");
        var disconnect = (delegate* unmanaged[Stdcall]<nint, int>)Export(name: "XApuDisconnect");
        var enqueue = (delegate* unmanaged[Stdcall]<nint, byte*, uint*, int>)Export(name: "XApuEnqueueCommand");
        var dequeue = (delegate* unmanaged[Stdcall]<nint, byte*, int>)Export(name: "XApuDequeueResult");
        var input = stackalloc uint[6] { 1, 2, 2, 65536, 0, 0 };
        var output = stackalloc nint[2];
        var handle = (nint)0;

        Require(
            condition: connect(
                input,
                output,
                &handle)
            == 0
            && handle != 0,
            message: "XApu connection");

        using var monitor = play
            ? new WindowsPcmMonitor()
            : null;

        var sink = new ProgramProbeSink(monitor: monitor);

        try
        {
            Require(
                condition: !XApuModule.AttachPcmSink(
                    handle: handle,
                    stream: 2,
                    sink: sink),
                message: "Invalid voice rejected");

            Require(
                condition: XApuModule.AttachPcmSink(
                    handle: handle,
                    stream: 1,
                    sink: sink),
                message: "Sink attached");

            // Original synthetic 440 Hz Opus test packet from the repository's InteropTests.
            var packet = Convert.FromBase64String(
                s:
                "/LQGWqe14f0LvgB/+QdyhNj0C69bh6dmtpD7sail85yTi1ueGeRgTYRPqYtjhKqkjPtSY0+EOenwjqA8KAaZE8Hu/n/KnGus1EAeaHscF95RABf3LfAPgm/XglZ+p4zh+MLd5oSTnZDV8VmfNi3Y9o7JGpQxKW243UkC7OBBZ1C2zFaXpTO5pTQPCUw0kKlTr418VyfjNJP5pPBhmd7PeddQ5YuJhGRyz4OIgzM7S6hSVdEQ59J64P0Q59IjgxQ5t1eqRLbfL4r+WGH12MBXJflBkV3msKUTYhWG9DaLDBcKUF8sg6v87g4oduJtPaBqdLgT/d2QqeVb03I2Hq5m0z/iTKHpy+AuYKPZ7G2T/Tz4i7haUHF7D5DEiWzewH8hNtL9Uq2k/tVt");

            var memory = (byte*)output[0];

            packet
                .AsSpan()
                .CopyTo(
                    destination: new Span<byte>(
                        pointer: memory,
                        length: packet.Length));

            var command = stackalloc byte[64];
            var result = stackalloc byte[80];

            var commandBytes = new Span<byte>(
                pointer: command,
                length: 64);

            var resultBytes = new ReadOnlySpan<byte>(
                pointer: result,
                length: 80);

            commandBytes.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[4..],
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[24..],
                value: 2);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[40..],
                value: 1);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0,
                message: "Voice activation");

            commandBytes[24..]
                .Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 3);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[28..],
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[36..],
                value: 960);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[40..],
                value: (uint)packet.Length);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[44..],
                value: (nuint)memory);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[52..],
                value: 7680);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[56..],
                value: (nuint)(memory + 4096));

            var packets = play
                ? 50
                : 1;

            for (var index = 0; index < packets; index++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: commandBytes[8..],
                    value: (uint)(index + 1));

                Require(
                    condition: enqueue(
                        handle,
                        command,
                        null)
                    == 0
                    && dequeue(
                        handle,
                        result)
                    == 0
                    && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0
                    && BinaryPrimitives.ReadUInt32LittleEndian(source: resultBytes[48..]) == 960,
                    message: "PCM decode");

                if (play)
                {
                    Thread.Sleep(millisecondsTimeout: 20);
                }
            }

            Require(
                condition: sink.Packets == packets && sink.Frames == packets * 960 && sink.Peak > 0,
                message: "Non-silent PCM reached attached sink");

            var guest = new ReadOnlySpan<float>(
                pointer: memory + 4096,
                length: 1920);

            Require(
                condition: sink.LastPacket.Length == guest.Length,
                message: "Guest and observer lengths agree");

            for (var index = 0; index < guest.Length; index++)
            {
                Require(
                    condition: Math.Abs(value: guest[index: index] - sink.LastPacket[index] * (1.0f / 32768.0f))
                    < Tolerance,
                    message: "Guest output unchanged");
            }

            Require(
                condition: XApuModule.AttachPcmSink(
                    handle: handle,
                    stream: 1,
                    sink: null),
                message: "Sink detached");

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0
                && sink.Packets == packets,
                message: "Detached sink not called");

            Console.WriteLine(
                value: $"[audio] IRX-R40: packets={sink.Packets}; frames={sink.Frames}; peak={sink.Peak}.");
        }
        finally
        {
            Require(
                condition: disconnect(handle) == 0,
                message: "XApu disconnect");

            if (monitor is not null)
            {
                monitor.Dispose();

                Require(
                    condition: monitor.WaitForCompletion(timeout: TimeSpan.FromSeconds(seconds: 8))
                    && !monitor.Faulted
                    && monitor.CompletedPackets > 0,
                    message: "Windows PCM output completion");
            }
        }

        return;

        nuint Export(
            string name)
        {
            return registry.Lookup(
                    dll: "xapu.dll",
                    symbol: name)
                ?? throw new InvalidOperationException(message: name);
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
