// /*
//  * @file PipelineStreamDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\PipelineStreamDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Shaders.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct PipelineStreamDescription
{
    public nuint Size;

    public byte* Stream;
}
