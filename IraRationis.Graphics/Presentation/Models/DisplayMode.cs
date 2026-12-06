// /*
//  * @file DisplayMode.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\Models\DisplayMode.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Graphics.Presentation.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct DisplayMode
{
    public uint Width;

    public uint Height;

    public uint RefreshNumerator;

    public uint RefreshDenominator;

    public uint Format;

    public uint Scanlines;

    public uint Scaling;

    public uint Flags;
}
