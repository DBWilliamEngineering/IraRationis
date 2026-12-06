// /*
//  * @file ScalarValueNode.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Scalar\Models\ScalarValueNode.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Scalar.Models;

internal readonly record struct ScalarValueNode(
    ScalarValueKind Operation,
    int Left,
    int Right,
    uint Value);
