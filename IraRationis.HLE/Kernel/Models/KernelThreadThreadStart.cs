// /*
//  * @file KernelThreadThreadStart.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Kernel\Models\KernelThreadThreadStart.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Kernel.Models;

internal sealed record KernelThreadThreadStart(
    nint Routine,
    nint Parameter);
