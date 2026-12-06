// /*
//  * @file XApuCommandId.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Apu\Models\XApuCommandId.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Apu.Models;

[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
internal struct XApuCommandId
{
    public uint Kind;

    public uint Stream;

    public uint Sequence;

    public uint Options;

    public ulong Context;
}
