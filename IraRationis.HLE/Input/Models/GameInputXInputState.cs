// /*
//  * @file GameInputXInputState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputXInputState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct GameInputXInputState
{
    public uint Packet;

    public ushort Buttons;

    public byte LeftTrigger;

    public byte RightTrigger;

    public short LeftX;

    public short LeftY;

    public short RightX;

    public short RightY;
}
