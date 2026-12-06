// /*
//  * @file BufferViewKind.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Descriptors\Models\BufferViewKind.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Descriptors.Models;

internal enum BufferViewKind
{
    Constant,

    ShaderResource,

    UnorderedAccess
}
