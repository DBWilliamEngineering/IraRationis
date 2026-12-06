// /*
//  * @file GameInputReading.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputReading.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct GameInputReading
{
    public nint Table;

    public int References;

    public nint State;
}
