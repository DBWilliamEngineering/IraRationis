// /*
//  * @file FenceRetirementEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Scheduling\Models\FenceRetirementEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Core.Scheduling.Models;

internal readonly record struct FenceRetirementEntry<T>(
    ulong Fence,
    T Resource) where T : class, IDisposable;
