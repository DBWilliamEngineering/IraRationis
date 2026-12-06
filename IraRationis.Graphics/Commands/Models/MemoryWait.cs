// /*
//  * @file MemoryWait.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\MemoryWait.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct MemoryWait(
    ulong Address,
    uint Comparison,
    ulong Reference,
    int Bytes);
