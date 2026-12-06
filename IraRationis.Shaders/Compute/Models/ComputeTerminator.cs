// /*
//  * @file ComputeTerminator.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\ComputeTerminator.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct ComputeTerminator(
    ComputeTransfer Transfer,
    int Target = -1,
    int Alternative = -1,
    int Condition = -1);
