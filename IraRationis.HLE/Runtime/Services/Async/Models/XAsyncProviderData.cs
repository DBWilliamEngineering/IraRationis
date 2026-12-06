// /*
//  * @file XAsyncProviderData.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Async\Models\XAsyncProviderData.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Services.Async.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct XAsyncProviderData
{
    public XAsyncBlock* Async;

    public nuint BufferSize;

    public nint Buffer;

    public nint Context;
}
