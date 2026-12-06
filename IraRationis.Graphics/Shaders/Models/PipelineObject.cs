// /*
//  * @file PipelineObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\PipelineObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.Shaders.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct PipelineObject
{
    public GraphicsObjectHeader Header;

    public fixed uint Packet[8];
}
