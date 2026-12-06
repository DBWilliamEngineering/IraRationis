// SPDX-License-Identifier: GPL-3.0-or-later
// xapu.dll ABI cross-checked against VIctory/victory-fork modules/apu.rs.

using System.Runtime.InteropServices;
using IraRationis.HLE.Audio.Apu.Models;
using IraRationis.Media.Audio;
using XApu = IraRationis.HLE.Audio.Apu.XApuModule.XApuModule;

namespace IraRationis.HLE.Audio.Apu;

internal sealed unsafe class XApuConnection : IDisposable
{
    public readonly EventWaitHandle? Event;
    public readonly Lock Gate = new();
    public readonly nint Memory;
    public readonly uint MemorySize;
    public readonly uint Options;
    public readonly uint Processing;
    public readonly int FramesPerOutput;
    public readonly int PerStream;
    public readonly int[] Queued;
    public readonly XApuResult[] Results;
    public readonly short[] Scratch = new short[XApu.MaxFrames * 2];
    public readonly float[]? ConversionScratch;
    public readonly XApuVoice?[] Voices;
    internal Queue<XApuPendingCommand>? Pending;
    internal AutoResetEvent? WorkReady;
    private Thread? _worker;
    public bool Closed;
    public int Count;
    public uint Dequeued;
    public int Head;
    public IPcmPacketSink? PcmSink;
    public uint PcmStream;
    public uint Submitted;

    public XApuConnection(XApuConnectInput input, nint memory, EventWaitHandle? resultEvent)
    {
        Voices = new XApuVoice?[input.Streams];
        ConversionScratch = input.Processing == 2 ? new float[XApu.MaxFrames * 2] : null;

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

    internal void StartWorker(Action<XApuConnection> run)
    {
        Pending = new Queue<XApuPendingCommand>(Results.Length);
        WorkReady = new AutoResetEvent(false);
        var worker = new Thread(() => run(this))
        {
            IsBackground = true,
            Name = "IRX XApu decoder"
        };
        worker.Start();
        _worker = worker;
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
            RuntimePcmPlayback.Detach(this);

            foreach (var voice in Voices)
            {
                voice?.Decoder?.Dispose();
            }

            Event?.Dispose();

            NativeMemory.AlignedFree((void*)Memory);
        }
    }

    public bool Contains(nint address, uint length)
    {
        var start = (nuint)Memory;
        var value = (nuint)address;

        return value >= start && value - start <= MemorySize && length <= MemorySize - (value - start);
    }
}
