// /*
//  * @file MovieMixerPreciseWait.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieMixerPreciseWait.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;

namespace IraRationis.HLE.Audio.Movie;

internal static partial class MovieMixerPreciseWait
{
    internal const uint MaximumMilliseconds = 2;

    private const uint HighResolutionTimer = 0x00000002;

    private const uint TimerModifyState = 0x00000002;

    private const uint Synchronize = 0x00100000;

    private const uint WaitSignaled = 0;

    private const uint WaitGraceMilliseconds = 20;

    [ThreadStatic] private static nint _timer;

    [ThreadStatic] private static bool _unavailable;

    internal static bool TryWait(
        uint milliseconds)
    {
        if (_unavailable || milliseconds is 0 or > MaximumMilliseconds)
        {
            return false;
        }

        try
        {
            if (_timer == 0)
            {
                _timer = CreateWaitableTimerEx(
                    security: 0,
                    name: 0,
                    flags: HighResolutionTimer,
                    access: Synchronize | TimerModifyState);
            }

            if (_timer != 0)
            {
                var dueTime = -milliseconds * TimeSpan.TicksPerMillisecond;
                var start = Stopwatch.GetTimestamp();
                var minimumTicks = (milliseconds * Stopwatch.Frequency + 999) / 1_000;

                if (SetWaitableTimer(
                        timer: _timer,
                        dueTime: in dueTime,
                        period: 0,
                        completionRoutine: 0,
                        completionArgument: 0,
                        resume: 0)
                    != 0
                    && WaitForSingleObject(
                        handle: _timer,
                        milliseconds: milliseconds + WaitGraceMilliseconds)
                    == WaitSignaled
                    && Stopwatch.GetTimestamp() - start >= minimumTicks)
                {
                    return true;
                }
            }
        }
        catch (EntryPointNotFoundException)
        {
        }

        Release();
        _unavailable = true;

        return false;
    }

    internal static void Release()
    {
        _unavailable = false;

        if (_timer == 0)
        {
            return;
        }

        var error = NativeErrorState.Capture();

        try
        {
            _ = CloseHandle(handle: _timer);
        }
        finally
        {
            _timer = 0;
            error.Restore();
        }
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "CreateWaitableTimerExW"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateWaitableTimerEx(
        nint security,
        nint name,
        uint flags,
        uint access);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int SetWaitableTimer(
        nint timer,
        in long dueTime,
        int period,
        nint completionRoutine,
        nint completionArgument,
        int resume);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(
        nint handle,
        uint milliseconds);

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int CloseHandle(
        nint handle);
}
