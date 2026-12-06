// /*
//  * @file HeapRelocationInterval.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\HeapRelocationInterval.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-03-2026::22:12:50
//  */

/*
 * @file HeapRelocationInterval.cs
 * @description Represents the exclusive word range occupied by a relocation input or destination.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Compute.Models;

internal readonly record struct HeapRelocationInterval(
    int Start,
    int End);
