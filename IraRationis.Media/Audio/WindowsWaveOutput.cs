// /*
//  * @file WindowsWaveOutput.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Audio\WindowsWaveOutput.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Media.Audio;

/// <summary>Blocking native playback for short PCM samples. Not a streaming mixer or WASAPI engine.</summary>
public static unsafe partial class WindowsWaveOutput
{
    public static void Play(
        ReadOnlySpan<short> samples,
        int sampleRate,
        int channels)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }

        var wave = PcmMixer.ToWave(
            samples: samples,
            sampleRate: sampleRate,
            channels: channels);

        fixed (byte* pointer = wave)
        {
            // SND_MEMORY | SND_NODEFAULT; synchronous by default, so memory stays pinned.
            if (PlaySound(
                    sound: pointer,
                    module: 0,
                    flags: 0x0004 | 0x0002)
                == 0)
            {
                throw new InvalidOperationException(message: "Windows could not play the PCM buffer.");
            }
        }
    }

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "PlaySoundW"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static unsafe partial int PlaySound(
        byte* sound,
        nint module,
        uint flags);
}
