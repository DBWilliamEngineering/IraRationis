// /*
//  * @file WindowsPcmClock.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\WindowsPcmClock.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.Media.Audio.Models;
using IraRationis.Media.Decoding.Models;

namespace IraRationis.Media.Audio;

/// <summary>Owns a single bounded PCM16 submission and exposes its device position.</summary>
internal sealed unsafe partial class WindowsPcmClock : IDisposable
{
    private const int SupportedSampleRate = 48_000;

    private const int SupportedChannels = 2;

    private const int MaximumClipSeconds = 30;

    private const ushort WaveFormatPcm = 1;

    private const ushort PcmBitsPerSample = 16;

    private const int PcmBytesPerSample = sizeof(short);

    private const uint WaveMapper = uint.MaxValue;

    private const uint WaveHeaderDoneFlag = 1;

    private const uint MultimediaTimeMilliseconds = 1;

    private const uint MultimediaTimeSamples = 2;

    private const uint MultimediaTimeBytes = 4;

    private const double MillisecondsPerSecond = 1000.0;

    private readonly int _channels;

    private readonly int _frames;

    private readonly int _rate;

    private nint _device;

    private WaveHeader* _header;

    private bool _prepared;

    private short* _samples;

    internal WindowsPcmClock(
        DecodedClip clip) : this(
        pcm: clip.Pcm,
        sampleRate: clip.SampleRate,
        channels: clip.Channels)
    {
    }

    internal WindowsPcmClock(
        short[] pcm,
        int sampleRate,
        int channels)
    {
        ArgumentNullException.ThrowIfNull(argument: pcm);

        if (sampleRate != SupportedSampleRate
            || channels != SupportedChannels
            || pcm.Length == 0
            || pcm.Length % channels != 0
            || pcm.Length > sampleRate * channels * MaximumClipSeconds)
        {
            throw new ArgumentException(
                message: "Invalid bounded PCM16 input.",
                paramName: nameof(pcm));
        }

        _rate = sampleRate;

        _channels = channels;

        _frames = pcm.Length / _channels;

        var format = new WaveFormat
        {
            Tag = WaveFormatPcm,
            Channels = (ushort)_channels,
            SamplesPerSecond = (uint)_rate,
            BlockAlign = (ushort)(_channels * PcmBytesPerSample),
            BitsPerSample = PcmBitsPerSample,
            AverageBytesPerSecond = (uint)(_rate * _channels * PcmBytesPerSample)
        };

        try
        {
            var result = WaveOutOpen(
                device: out _device,
                id: WaveMapper,
                format: &format,
                callback: 0,
                instance: 0,
                flags: 0);

            Check(
                result: result,
                operation: "waveOutOpen");

            _samples = (short*)NativeMemory.Alloc(
                elementCount: (nuint)pcm.Length,
                elementSize: PcmBytesPerSample);

            _header = (WaveHeader*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(WaveHeader));

            pcm
                .AsSpan()
                .CopyTo(
                    destination: new Span<short>(
                        pointer: _samples,
                        length: pcm.Length));

            _header->Data = (nint)_samples;

            _header->Length = (uint)(pcm.Length * PcmBytesPerSample);

            Check(
                result: WaveOutPrepareHeader(
                    device: _device,
                    header: _header,
                    size: (uint)sizeof(WaveHeader)),
                operation: "waveOutPrepareHeader");

            _prepared = true;
        }
        catch
        {
            Dispose();

            throw;
        }
    }

    internal bool Done
    {
        get
        {
            return (Volatile.Read(location: ref _header->Flags) & WaveHeaderDoneFlag) != 0;
        }
    }

    internal double Seconds
    {
        get
        {
            var time = new WindowsPcmClockMultimediaTime { Type = MultimediaTimeSamples }; // TIME_SAMPLES

            Check(
                result: WaveOutGetPosition(
                    device: _device,
                    time: &time,
                    size: (uint)sizeof(WindowsPcmClockMultimediaTime)),
                operation: "waveOutGetPosition");

            var seconds = time.Type switch
            {
                MultimediaTimeMilliseconds => time.Value / MillisecondsPerSecond, // TIME_MS
                MultimediaTimeSamples => time.Value / (double)_rate,
                MultimediaTimeBytes => time.Value / (double)(_rate * _channels * PcmBytesPerSample), // TIME_BYTES
                var _ => throw new InvalidOperationException(message: $"Unsupported audio clock format {time.Type}.")
            };

            return Math.Clamp(
                value: seconds,
                min: 0,
                max: _frames / (double)_rate);
        }
    }

    public void Dispose()
    {
        if (_device != 0)
        {
            if (_prepared)
            {
                Check(
                    result: WaveOutReset(device: _device),
                    operation: "waveOutReset");

                // Never release driver-owned memory if unprepare fails.
                Check(
                    result: WaveOutUnprepareHeader(
                        device: _device,
                        header: _header,
                        size: (uint)sizeof(WaveHeader)),
                    operation: "waveOutUnprepareHeader");

                _prepared = false;
            }

            Check(
                result: WaveOutClose(device: _device),
                operation: "waveOutClose");

            _device = 0;
        }

        NativeMemory.Free(ptr: _header);

        NativeMemory.Free(ptr: _samples);

        _header = null;

        _samples = null;
    }

    internal void Start()
    {
        Check(
            result: WaveOutWrite(
                device: _device,
                header: _header,
                size: (uint)sizeof(WaveHeader)),
            operation: "waveOutWrite");
    }

    private static void Check(
        uint result,
        string operation)
    {
        if (result != 0)
        {
            throw new InvalidOperationException(message: $"{operation} failed (MMRESULT {result}).");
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
         EntryPoint = "waveOutGetPosition"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutGetPosition(
        nint device,
        WindowsPcmClockMultimediaTime* time,
        uint size);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutReset"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutReset(
        nint device);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutUnprepareHeader"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutUnprepareHeader(
        nint device,
        WaveHeader* header,
        uint size);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "waveOutClose"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaveOutClose(
        nint device);
}
