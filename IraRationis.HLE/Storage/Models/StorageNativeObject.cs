// /*
//  * @file StorageNativeObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\Models\StorageNativeObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Storage.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct StorageNativeObject
{
    public nint Table;

    public nint State;

    public int References;
}
