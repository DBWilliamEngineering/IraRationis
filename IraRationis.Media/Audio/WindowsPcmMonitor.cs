// /*
//  * @file WindowsPcmMonitor.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\WindowsPcmMonitor.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using IraRationis.Media.Audio.Models;

namespace IraRationis.Media.Audio;

/// <summary>
///     Diagnostic sink for one decoded voice. Copies PCM into a bounded queue and owns
///     one native output device on a worker thread. It is not a final application mixer.
/// </summary>
public sealed unsafe partial class WindowsPcmMonitor : IPcmPacketSink, IDisposable
{
    private const int MaxFrames = 5760;

    private const int QueueCapacity = 8;

    private const int NativeSlots = 4;

    private const int HeaderDone = 1;

    private readonly ConcurrentQueue<short[]> _free = new();

    private readonly Channel<PcmPacket> _queue = Channel.CreateBounded<PcmPacket>(
        options: new BoundedChannelOptions(capacity: QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

    private readonly Thread _worker;

    private long _accepted;

    private int _closed;

    private long _completed;

    private long _dropped;

    private int _faulted;

    public WindowsPcmMonitor()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        // At most QueueCapacity packets are queued plus one being copied to
        // native output. Additional producers back-pressure without allocating.
        for (var index = 0; index < QueueCapacity + 1; index++)
        {
            _free.Enqueue(item: new short[MaxFrames * 2]);
        }

        _worker = new Thread(start: Consume)
        {
            IsBackground = true,
            Name = "irx PCM monitor"
        };

        _worker.Start();
    }

    public long CompletedPackets
    {
        get
        {
            return Interlocked.Read(location: ref _completed);
        }
    }

    public bool Faulted
    {
        get
        {
            return Volatile.Read(location: ref _faulted) != 0;
        }
    }

    /// <summary>Stop accepting packets; the worker drains accepted audio without blocking the caller.</summary>
    public void Dispose()
    {
        Interlocked.Exchange(
            location1: ref _closed,
            value: 1);

        _queue.Writer.TryComplete();
    }

    public bool TrySubmit(
        ReadOnlySpan<short> samples,
        int channels)
    {
        if (channels is not (1 or 2)
            || samples.IsEmpty
            || samples.Length % channels != 0
            || samples.Length / channels > MaxFrames
            || Volatile.Read(location: ref _closed) != 0)
        {
            return false;
        }

        if (!_free.TryDequeue(result: out var stereo))
        {
            Interlocked.Increment(location: ref _dropped);

            return false;
        }

        var frames = samples.Length / channels;

        if (channels == 2)
        {
            samples.CopyTo(destination: stereo);
        }
        else
        {
            for (var index = 0; index < frames; index++)
            {
                stereo[index * 2] = samples[index: index];

                stereo[index * 2 + 1] = samples[index: index];
            }
        }

        if (!_queue.Writer.TryWrite(
                item: new PcmPacket(
                    Buffer: stereo,
                    Samples: frames * 2)))
        {
            _free.Enqueue(item: stereo);
            Interlocked.Increment(location: ref _dropped);

            return false;
        }

        Interlocked.Increment(location: ref _accepted);

        return true;
    }

    public bool WaitForCompletion(
        TimeSpan timeout)
    {
        return _worker.Join(timeout: timeout);
    }

    private void Consume()
    {
        var device = (nint)0;
        var headers = (WaveHeader*)null;
        var data = (short*)null;
        var prepared = new bool[NativeSlots];
        var active = 0;
        var safeToFree = true;

        try
        {
            var format = new WaveFormat
            {
                Tag = 1,
                Channels = 2,
                SamplesPerSecond = 48000,
                AverageBytesPerSecond = 192000,
                BlockAlign = 4,
                BitsPerSample = 16
            };

            Check(
                result: WaveOutOpen(
                    device: out device,
                    id: uint.MaxValue,
                    format: &format,
                    callback: 0,
                    instance: 0,
                    flags: 0),
                operation: "open");

            headers = (WaveHeader*)NativeMemory.AllocZeroed(
                elementCount: NativeSlots,
                elementSize: (nuint)sizeof(WaveHeader));

            data = (short*)NativeMemory.Alloc(
                elementCount: NativeSlots * MaxFrames * 2,
                elementSize: sizeof(short));

            Console.Error.WriteLine(
                value: "[audio] IRX-R40-MONITOR: Windows PCM device opened; rate=48000; channels=2.");

            var progress = Stopwatch.StartNew();

            for (;;)
            {
                for (var slot = 0; slot < NativeSlots; slot++)
                {
                    var header = headers + slot;

                    if (prepared[slot] && (Volatile.Read(location: ref header->Flags) & HeaderDone) != 0)
                    {
                        Check(
                            result: WaveOutUnprepareHeader(
                                device: device,
                                header: header,
                                size: (uint)sizeof(WaveHeader)),
                            operation: "unprepare");

                        prepared[slot] = false;

                        active--;

                        Interlocked.Increment(location: ref _completed);

                        progress.Restart();
                    }

                    if (prepared[slot] || !_queue.Reader.TryRead(item: out var samples))
                    {
                        continue;
                    }

                    var buffer = data + slot * MaxFrames * 2;

                    try
                    {
                        samples
                            .Buffer.AsSpan(
                                start: 0,
                                length: samples.Samples)
                            .CopyTo(
                                destination: new Span<short>(
                                    pointer: buffer,
                                    length: samples.Samples));
                    }
                    finally
                    {
                        _free.Enqueue(item: samples.Buffer);
                    }

                    *header = default(WaveHeader);

                    header->Data = (nint)buffer;

                    header->Length = (uint)(samples.Samples * sizeof(short));

                    Check(
                        result: WaveOutPrepareHeader(
                            device: device,
                            header: header,
                            size: (uint)sizeof(WaveHeader)),
                        operation: "prepare");

                    prepared[slot] = true;

                    active++;

                    Check(
                        result: WaveOutWrite(
                            device: device,
                            header: header,
                            size: (uint)sizeof(WaveHeader)),
                        operation: "write");

                    progress.Restart();
                }

                if (_queue.Reader.Completion.IsCompleted && active == 0)
                {
                    break;
                }

                if (active != 0 && progress.Elapsed > TimeSpan.FromSeconds(seconds: 5))
                {
                    throw new TimeoutException(message: "PCM device stopped completing buffers.");
                }

                if (active == 0)
                {
                    progress.Restart();
                }

                Thread.Sleep(millisecondsTimeout: 2);
            }
        }
        catch (Exception exception)
        {
            Interlocked.Exchange(
                location1: ref _faulted,
                value: 1);

            Console.Error.WriteLine(value: $"[audio] IRX-R40-MONITOR: output failed: {exception.Message}");
        }
        finally
        {
            Dispose();

            while (_queue.Reader.TryRead(item: out var dropped))
            {
                _free.Enqueue(item: dropped.Buffer);
                Interlocked.Increment(location: ref _dropped);
            }

            if (device != 0)
            {
                var reset = WaveOutReset(device: device);

                for (var slot = 0; slot < NativeSlots; slot++)
                {
                    if (prepared[slot])
                    {
                        var result = WaveOutUnprepareHeader(
                            device: device,
                            header: headers + slot,
                            size: (uint)sizeof(WaveHeader));

                        if (result != 0)
                        {
                            safeToFree = false;
                        }
                    }
                }

                var close = WaveOutClose(device: device);

                if (!safeToFree || reset != 0 || close != 0)
                {
                    Interlocked.Exchange(
                        location1: ref _faulted,
                        value: 1);

                    Console.Error.WriteLine(
                        value:
                        $"[audio] IRX-R40-MONITOR: cleanup reset={reset}; close={close}; buffersReleased={safeToFree}.");
                }
            }

            // A driver that still owns a header must never see freed memory.
            if (safeToFree)
            {
                NativeMemory.Free(ptr: headers);

                NativeMemory.Free(ptr: data);
            }

            Console.Error.WriteLine(
                value:
                $"[audio] IRX-R40-MONITOR: accepted={Interlocked.Read(location: ref _accepted)}; completed={Interlocked.Read(location: ref _completed)}; dropped={Interlocked.Read(location: ref _dropped)}.");
        }
    }

    private static void Check(
        uint result,
        string operation)
    {
        if (result != 0)
        {
            throw new InvalidOperationException(message: $"waveOut {operation} failed (MMRESULT {result}).");
        }
    }

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutOpen"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutOpen(
        out nint device,
        uint id,
        WaveFormat* format,
        nuint callback,
        nuint instance,
        uint flags);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutPrepareHeader"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutPrepareHeader(
        nint device,
        WaveHeader* header,
        uint size);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutWrite"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutWrite(
        nint device,
        WaveHeader* header,
        uint size);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutUnprepareHeader"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutUnprepareHeader(
        nint device,
        WaveHeader* header,
        uint size);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutReset"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutReset(
        nint device);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutClose"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutClose(
        nint device);

    private readonly record struct PcmPacket(
        short[] Buffer,
        int Samples);
}
