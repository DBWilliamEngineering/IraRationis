// /*
//  * @file RuntimeServiceObjectHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Models\RuntimeServiceObjectHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Runtime.Services.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RuntimeServiceObjectHeader
{
    internal nint Table;

    internal nint Owner;
}
