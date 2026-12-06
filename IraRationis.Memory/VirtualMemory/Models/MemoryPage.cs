// /*
//  * @file MemoryPage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Memory\VirtualMemory\Models\MemoryPage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Memory.VirtualMemory.Models;

public readonly record struct MemoryPage(
    nuint CpuAddress,
    ulong GpuAddress,
    MemoryResidency Residency);
