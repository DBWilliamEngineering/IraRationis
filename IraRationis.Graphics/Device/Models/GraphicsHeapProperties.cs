// /*
//  * @file GraphicsHeapProperties.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Models\GraphicsHeapProperties.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Device.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct GraphicsHeapProperties
{
    public uint Kind;

    public uint CpuPages;

    public uint Pool;

    public uint CreationNodes;

    public uint VisibleNodes;
}
