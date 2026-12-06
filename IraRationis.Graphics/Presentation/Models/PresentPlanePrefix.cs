// /*
//  * @file PresentPlanePrefix.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\PresentPlanePrefix.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(
    layoutKind: LayoutKind.Explicit,
    Size = 24)]
internal struct PresentPlanePrefix
{
    [FieldOffset(offset: 0)] public ulong Token;

    [FieldOffset(offset: 8)] public uint ResourceCount;

    [FieldOffset(offset: 16)] public nint Resources;
}
