// /*
//  * @file AuthoredRuntimeAsyncHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeServices\Models\AuthoredRuntimeAsyncHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Runtime.Tests.RuntimeServices.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct AuthoredRuntimeAsyncHeader
{
    public nint Methods;

    public nint Owner;
}
