// /*
//  * @file DualMaskRectangleBindings.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\DualMaskRectangleBindings.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record DualMaskRectangleBindings(
    TextureSource First,
    nint FirstHost,
    TextureSource Second,
    nint SecondHost,
    nint Heap,
    ulong GpuTable);
