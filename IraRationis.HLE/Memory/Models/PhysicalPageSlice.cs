// /*
//  * @file PhysicalPageSlice.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\PhysicalPageSlice.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using Microsoft.Win32.SafeHandles;

namespace IraRationis.HLE.Memory.Models;

internal sealed record PhysicalPageSlice(
    SafeFileHandle Section,
    ulong Index);
