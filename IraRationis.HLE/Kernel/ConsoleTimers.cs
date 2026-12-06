// /*
//  * @file ConsoleTimers.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Kernel\ConsoleTimers.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Kernel.Models;

namespace IraRationis.HLE.Kernel;

public sealed unsafe partial class ConsoleTimers : IDisposable
{
    private const int ProcessPowerThrottling = 4;

    private const uint IgnoreTimerResolution = 0x4;

    private bool _active;

    public ConsoleTimers()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(message: "Console timers require Windows.");
        }

        var state = new ConsoleTimersPowerThrottlingState
        {
            Version = 1,
            ControlMask = IgnoreTimerResolution,
            StateMask = 0
        };

        // Older Windows releases may reject the power setting. The upstream runtime
        // continues in this case and still requests millisecond timer resolution.
        _ = SetProcessInformation(
            process: GetCurrentProcess(),
            informationClass: ProcessPowerThrottling,
            information: &state,
            informationSize: (uint)sizeof(ConsoleTimersPowerThrottlingState));

        _active = TimeBeginPeriod(period: 1) == 0;
    }

    public void Dispose()
    {
        if (!_active)
        {
            return;
        }

        _ = TimeEndPeriod(period: 1);

        _active = false;
    }

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();

    [LibraryImport(libraryName: "kernel32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int SetProcessInformation(
        nint process,
        int informationClass,
        void* information,
        uint informationSize);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "timeBeginPeriod"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint TimeBeginPeriod(
        uint period);

    [LibraryImport(
         libraryName: "winmm.dll",
         EntryPoint = "timeEndPeriod"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint TimeEndPeriod(
        uint period);
}
