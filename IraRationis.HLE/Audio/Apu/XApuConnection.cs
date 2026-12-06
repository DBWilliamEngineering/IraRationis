// /*
//  * @file XApuConnection.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\XApuConnection.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Audio.Apu.Models;
using IraRationis.Media.Audio;
using XApu = IraRationis.HLE.Audio.Apu.XApuModule.XApuModule;

namespace IraRationis.HLE.Audio.Apu;

internal sealed unsafe class XApuConnection : IDisposable
{
    public readonly float[]? ConversionScratch;

    public readonly EventWaitHandle? Event;

    public readonly int FramesPerOutput;

    public readonly Lock Gate = new();

    public readonly nint Memory;

    public readonly uint MemorySize;

    public readonly uint Options;

    public readonly int PerStream;

    public readonly uint Processing;

    public readonly int[] Queued;

    public readonly XApuResult[] Results;

    public readonly short[] Scratch = new short[XApu.MaxFrames * 2];

    public readonly XApuVoice?[] Voices;

    public bool Closed;

    public int Count;

    public uint Dequeued;

    public int Head;

    public IPcmPacketSink? PcmSink;

    public uint PcmStream;

    internal Queue<XApuPendingCommand>? Pending;

    public uint Submitted;

    internal AutoResetEvent? WorkReady;

    private Thread? _worker;

    public XApuConnection(
        XApuConnectInput input,
        nint memory,
        EventWaitHandle? resultEvent)
    {
        Voices = new XApuVoice?[input.Streams];

        ConversionScratch = input.Processing == 2
            ? new float[XApu.MaxFrames * 2]
            : null;

        Queued = new int[input.Streams];

        Results = new XApuResult[checked((int)(input.Streams * input.CommandsPerStream))];

        PerStream = (int)input.CommandsPerStream;

        Options = input.Options;
        Processing = input.Processing;
        FramesPerOutput = checked((int)input.FramesPerOutput);

        MemorySize = input.Memory;

        Memory = memory;

        Event = resultEvent;
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (Closed)
            {
                return;
            }

            Closed = true;
            WorkReady?.Set();
        }

        // Never join while holding the result/admission gate. Disconnect revokes
        // admission and cancels pending commands, then waits for in-flight decode
        // to stop accessing the connection-owned allocation.
        _worker?.Join();

        lock (Gate)
        {
            Pending?.Clear();
            WorkReady?.Dispose();
            PcmSink = null;
            RuntimePcmPlayback.Detach(connection: this);

            foreach (var voice in Voices)
            {
                voice?.Decoder?.Dispose();
            }

            Event?.Dispose();

            NativeMemory.AlignedFree(ptr: (void*)Memory);
        }
    }

    internal void StartWorker(
        Action<XApuConnection> run)
    {
        Pending = new Queue<XApuPendingCommand>(capacity: Results.Length);
        WorkReady = new AutoResetEvent(initialState: false);

        var worker = new Thread(start: () => run(obj: this))
        {
            IsBackground = true,
            Name = "IRX XApu decoder"
        };

        worker.Start();
        _worker = worker;
    }

    public bool Contains(
        nint address,
        uint length)
    {
        var start = (nuint)Memory;
        var value = (nuint)address;

        return value >= start && value - start <= MemorySize && length <= MemorySize - (value - start);
    }
}
