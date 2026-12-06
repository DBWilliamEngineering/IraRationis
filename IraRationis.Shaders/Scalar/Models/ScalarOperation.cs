// /*
//  * @file ScalarOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Scalar\Models\ScalarOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Scalar.Models;

public enum ScalarOperation
{
    Nop,

    End,

    Move,

    Add,

    Subtract,

    And,

    Or,

    Xor
}
