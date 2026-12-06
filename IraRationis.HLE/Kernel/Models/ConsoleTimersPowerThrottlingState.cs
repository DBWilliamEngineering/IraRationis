// /*
//  * @file ConsoleTimersPowerThrottlingState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Kernel\Models\ConsoleTimersPowerThrottlingState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Kernel.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct ConsoleTimersPowerThrottlingState
{
    public uint Version;

    public uint ControlMask;

    public uint StateMask;
}
