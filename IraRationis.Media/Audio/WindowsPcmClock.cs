// SPDX-License-Identifier: GPL-3.0-or-later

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

    internal WindowsPcmClock(DecodedClip clip) : this(clip.Pcm, clip.SampleRate, clip.Channels)
    {
    }

    internal WindowsPcmClock(short[] pcm, int sampleRate, int channels)
    {
        ArgumentNullException.ThrowIfNull(pcm);

        if (sampleRate != SupportedSampleRate || channels != SupportedChannels || pcm.Length == 0 ||
            pcm.Length % channels != 0 || pcm.Length > sampleRate * channels * MaximumClipSeconds)
        {
            throw new ArgumentException("Invalid bounded PCM16 input.", nameof(pcm));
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
            var result = WaveOutOpen(out _device, WaveMapper, &format, 0, 0, 0);

            Check(result, "waveOutOpen");

            _samples = (short*)NativeMemory.Alloc((nuint)pcm.Length, PcmBytesPerSample);

            _header = (WaveHeader*)NativeMemory.AllocZeroed((nuint)sizeof(WaveHeader));

            pcm.AsSpan().CopyTo(new Span<short>(_samples, pcm.Length));

            _header->Data = (nint)_samples;

            _header->Length = (uint)(pcm.Length * PcmBytesPerSample);

            Check(WaveOutPrepareHeader(_device, _header, (uint)sizeof(WaveHeader)), "waveOutPrepareHeader");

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
            return (Volatile.Read(ref _header->Flags) & WaveHeaderDoneFlag) != 0;
        }
    }

    internal double Seconds
    {
        get
        {
            var time = new WindowsPcmClockMultimediaTime { Type = MultimediaTimeSamples }; // TIME_SAMPLES
            Check(WaveOutGetPosition(_device, &time, (uint)sizeof(WindowsPcmClockMultimediaTime)),
                "waveOutGetPosition");

            var seconds = time.Type switch
            {
                MultimediaTimeMilliseconds => time.Value / MillisecondsPerSecond, // TIME_MS
                MultimediaTimeSamples => time.Value / (double)_rate,
                MultimediaTimeBytes => time.Value / (double)(_rate * _channels * PcmBytesPerSample), // TIME_BYTES
                _ => throw new InvalidOperationException($"Unsupported audio clock format {time.Type}.")
            };

            return Math.Clamp(seconds, 0, _frames / (double)_rate);
        }
    }

    public void Dispose()
    {
        if (_device != 0)
        {
            if (_prepared)
            {
                Check(WaveOutReset(_device), "waveOutReset");
                // Never release driver-owned memory if unprepare fails.
                Check(WaveOutUnprepareHeader(_device, _header, (uint)sizeof(WaveHeader)), "waveOutUnprepareHeader");

                _prepared = false;
            }

            Check(WaveOutClose(_device), "waveOutClose");

            _device = 0;
        }

        NativeMemory.Free(_header);

        NativeMemory.Free(_samples);

        _header = null;

        _samples = null;
    }

    internal void Start()
    {
        Check(WaveOutWrite(_device, _header, (uint)sizeof(WaveHeader)), "waveOutWrite");
    }

    private static void Check(uint result, string operation)
    {
        if (result != 0)
        {
            throw new InvalidOperationException($"{operation} failed (MMRESULT {result}).");
        }
    }

    [LibraryImport("winmm.dll", EntryPoint = "waveOutOpen")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutOpen(out nint device, uint id, WaveFormat* format, nuint callback,
        nuint instance, uint flags);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutPrepareHeader")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutPrepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutWrite")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutWrite(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutGetPosition")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutGetPosition(nint device, WindowsPcmClockMultimediaTime* time, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutReset")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutReset(nint device);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutUnprepareHeader")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutUnprepareHeader(nint device, WaveHeader* header, uint size);

    [LibraryImport("winmm.dll", EntryPoint = "waveOutClose")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaveOutClose(nint device);
}
