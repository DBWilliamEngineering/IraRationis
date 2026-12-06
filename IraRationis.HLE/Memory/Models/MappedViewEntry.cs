// /*
//  * @file MappedViewEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\MappedViewEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Memory.Models;

internal readonly record struct MappedViewEntry<T>(
    ulong Address,
    ulong Size,
    T? Value) where T : class;
