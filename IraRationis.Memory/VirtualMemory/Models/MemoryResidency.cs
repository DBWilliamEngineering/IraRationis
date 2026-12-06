// /*
//  * @file MemoryResidency.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Memory\VirtualMemory\Models\MemoryResidency.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Memory.VirtualMemory.Models;

public enum MemoryResidency
{
    SystemUpload,

    MirroredLocal,

    GpuUpload,

    ExistingSystemHeap
}
