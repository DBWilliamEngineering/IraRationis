// /*
//  * @file ComputeInstruction.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\ComputeInstruction.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Compute.Models;

public readonly record struct ComputeInstruction(
    ComputeOperation Operation,
    int Destination,
    int Left = -1,
    int Right = -1,
    int Mask = -1,
    ComputeVector Literal = default);
