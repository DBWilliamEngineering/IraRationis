// /*
//  * @file ComputeOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Models\ComputeOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Compute.Models;

public enum ComputeOperation
{
    Constant,

    Copy,

    Bitcast,

    Add,

    Subtract,

    Multiply,

    And,

    Or,

    Xor,

    LessThan,

    Equal,

    Select,

    Swizzle
}
