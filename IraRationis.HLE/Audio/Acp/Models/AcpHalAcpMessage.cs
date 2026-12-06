// /*
//  * @file AcpHalAcpMessage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Acp\Models\AcpHalAcpMessage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Audio.Acp.Models;

// 12-byte header, 16-byte payload; the command ID is unaligned.
[StructLayout(
    layoutKind: LayoutKind.Sequential,
    Pack = 1)]
internal struct AcpHalAcpMessage
{
    public uint Kind;

    public uint Dropped;

    public uint Microseconds;

    public uint Command;

    public ulong Id;

    public uint Frame;
}
