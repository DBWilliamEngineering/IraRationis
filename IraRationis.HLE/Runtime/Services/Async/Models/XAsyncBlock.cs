// /*
//  * @file XAsyncBlock.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Async\Models\XAsyncBlock.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Services.Async.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Size = 56)]
internal struct XAsyncBlock
{
    public nint Queue;

    public nint Context;

    public nint Callback;
}
